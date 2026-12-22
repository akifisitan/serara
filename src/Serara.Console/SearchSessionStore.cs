using System.Collections.Immutable;
using System.Diagnostics;
using Serara.Core.Search;

namespace Serara.Console;

internal abstract record SearchSessionStatus
{
    private SearchSessionStatus() { }

    public abstract string Label { get; }
    public virtual bool IsRunning => false;
    public virtual SearchSessionSnapshot? Snapshot => null;

    public sealed record Searching : SearchSessionStatus
    {
        public override string Label => "Searching";
        public override bool IsRunning => true;
    }

    public sealed record CancellationPending : SearchSessionStatus
    {
        public override string Label => "Cancellation pending";
        public override bool IsRunning => true;
    }

    public sealed record Completed(SearchSessionSnapshot Final) : SearchSessionStatus
    {
        public override string Label => "Completed";
        public override SearchSessionSnapshot Snapshot => Final;
    }

    public sealed record ResultLimitReached(SearchSessionSnapshot Final, int Limit)
        : SearchSessionStatus
    {
        public override string Label => $"Result limit reached ({Limit:N0})";
        public override SearchSessionSnapshot Snapshot => Final;
    }

    public sealed record Cancelled(SearchSessionSnapshot Final) : SearchSessionStatus
    {
        public override string Label => "Cancelled";
        public override SearchSessionSnapshot Snapshot => Final;
    }

    public sealed record Failed(SearchSessionSnapshot Final) : SearchSessionStatus
    {
        public override string Label => "Failed";
        public override SearchSessionSnapshot Snapshot => Final;
    }
}

internal abstract record SearchRunnerState
{
    private SearchRunnerState() { }

    public virtual SearchSession? ActiveSession => null;
    public virtual (
        ISearchWorkflow Provider,
        SearchWorkflowSelection Selection
    )? QueuedReplacement => null;
    public virtual bool IsStopping => false;

    public sealed record Idle : SearchRunnerState;

    public sealed record Running(SearchSession Session) : SearchRunnerState
    {
        public override SearchSession ActiveSession => Session;
    }

    public sealed record Cancelling(SearchSession Session) : SearchRunnerState
    {
        public override SearchSession ActiveSession => Session;
    }

    public sealed record Replacing(
        SearchSession Session,
        ISearchWorkflow Provider,
        SearchWorkflowSelection Selection
    ) : SearchRunnerState
    {
        public override SearchSession ActiveSession => Session;
        public override (
            ISearchWorkflow Provider,
            SearchWorkflowSelection Selection
        )? QueuedReplacement => (Provider, Selection);
    }

    public sealed record Stopping(SearchSession? Session) : SearchRunnerState
    {
        public override SearchSession? ActiveSession => Session;
        public override bool IsStopping => true;
    }
}

internal sealed class SearchSession
{
    public SearchSession(
        ISearchWorkflow provider,
        SearchWorkflowSelection selection,
        CancellationToken token
    )
    {
        Provider = provider;
        Selection = selection;
        Cancellation = new(token);
        Table = new(
            x => Path.GetFileName(x.Summary),
            x => provider.Describe(x).Application,
            "Application",
            matches: (result, filter) =>
                result.Summary.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || result.FilterText.Contains(filter, StringComparison.OrdinalIgnoreCase)
                || provider
                    .Describe(result)
                    .Application.Contains(filter, StringComparison.OrdinalIgnoreCase)
        );
    }

    public ISearchWorkflow Provider { get; }
    public SearchWorkflowSelection Selection { get; }
    public WorkCancellation Cancellation { get; }
    public ResultTable<ModuleSearchResult> Table { get; }
    public Stopwatch Clock { get; } = Stopwatch.StartNew();
    public int Count => Snapshot?.Results.Length ?? PublishedCount;
    public int PublishedCount { get; set; }
    public int Scanned { get; set; }
    public bool Details { get; set; }
    public SearchSessionStatus SessionStatus { get; internal set; } =
        new SearchSessionStatus.Searching();
    public string State => SessionStatus.Label;
    public SearchSessionSnapshot? Snapshot => SessionStatus.Snapshot;

    public string Status =>
        $"{(SessionStatus.IsRunning ? "◐◓◑◒"[(int)(Clock.ElapsedMilliseconds / 150 % 4)] + " " : "")}{SessionStatus.Label}  ·  {Count:N0} matches  ·  {Snapshot?.Scanned ?? Scanned:N0} scanned  ·  {Snapshot?.Elapsed ?? Clock.Elapsed:hh\\:mm\\:ss}";
}

internal sealed record SearchSessionSnapshot(
    ImmutableArray<ModuleSearchResult> Results,
    int Scanned,
    TimeSpan Elapsed,
    string? Message
);

internal sealed class SearchSessionStore
{
    private readonly List<SearchSession> _completed = [];

    public SearchRunnerState Runner { get; private set; } = new SearchRunnerState.Idle();
    public SearchSession? Active => Runner.ActiveSession;
    public SearchSession? Displayed { get; private set; }
    public (ISearchWorkflow Provider, SearchWorkflowSelection Selection)? Replacement =>
        Runner.QueuedReplacement;
    public bool Stopping => Runner.IsStopping;
    public IReadOnlyList<SearchSession> Completed => _completed;
    public bool Running => Active is not null;
    public string Status => Active?.Status ?? "";

    public void Begin(SearchSession session, int completedLimit)
    {
        if (Runner.IsStopping)
        {
            return;
        }
        Runner = new SearchRunnerState.Running(session);
        Displayed = session;
        Trim(completedLimit);
    }

    public void Show(SearchSession session, int completedLimit)
    {
        Displayed = session;
        Trim(completedLimit);
    }

    public void LeaveDisplayed(int completedLimit)
    {
        Displayed = null;
        Trim(completedLimit);
    }

    public void QueueReplacement(ISearchWorkflow provider, SearchWorkflowSelection selection)
    {
        if (Runner.ActiveSession is not { } active || Runner.IsStopping)
        {
            return;
        }
        Runner = new SearchRunnerState.Replacing(active, provider, selection);
        active.SessionStatus = new SearchSessionStatus.CancellationPending();
        active.Cancellation.Cancel();
    }

    public void WithdrawReplacement()
    {
        if (Runner is SearchRunnerState.Replacing replacing)
        {
            Runner = new SearchRunnerState.Cancelling(replacing.Session);
        }
    }

    public void CancelActive()
    {
        if (Runner.ActiveSession is not { } active)
        {
            return;
        }
        if (!Runner.IsStopping)
        {
            Runner = new SearchRunnerState.Cancelling(active);
        }
        active.SessionStatus = new SearchSessionStatus.CancellationPending();
        active.Cancellation.Cancel();
    }

    public void Stop()
    {
        var active = Runner.ActiveSession;
        Runner = new SearchRunnerState.Stopping(active);
        if (active is not null)
        {
            active.SessionStatus = new SearchSessionStatus.CancellationPending();
            active.Cancellation.Cancel();
        }
    }

    public (ISearchWorkflow Provider, SearchWorkflowSelection Selection)? Complete(
        SearchSession session,
        SearchSessionStatus finalStatus,
        int completedLimit
    )
    {
        if (finalStatus.IsRunning)
        {
            throw new ArgumentException("Final status must be terminal.", nameof(finalStatus));
        }
        if (!ReferenceEquals(Runner.ActiveSession, session))
        {
            return null;
        }

        session.SessionStatus = finalStatus;
        var next = Runner is SearchRunnerState.Replacing replacing
            ? (replacing.Provider, replacing.Selection)
            : ((ISearchWorkflow, SearchWorkflowSelection)?)null;
        Runner = Runner.IsStopping
            ? new SearchRunnerState.Stopping(null)
            : new SearchRunnerState.Idle();
        _completed.Insert(0, session);
        Trim(completedLimit);
        return next;
    }

    public void RemoveCompleted(SearchSession session) => _completed.Remove(session);

    public void ClearCompleted() => _completed.Clear();

    public void Trim(int completedLimit) => Trim(_completed, Displayed, completedLimit);

    internal static void Trim<T>(List<T> newestFirst, T? displayed, int limit)
        where T : class
    {
        for (var i = newestFirst.Count - 1; i >= 0 && newestFirst.Count > limit; i--)
        {
            if (ReferenceEquals(newestFirst[i], displayed))
            {
                continue;
            }
            newestFirst.RemoveAt(i);
        }
    }
}

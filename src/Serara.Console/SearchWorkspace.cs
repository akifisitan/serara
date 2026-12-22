using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using Hex1b;
using Hex1b.Widgets;
using Serara.Core.Search;
using Serara.Search;

namespace Serara.Console;

internal sealed class SearchWorkspace
{
    private readonly ISearchWorkflow[] _providers;
    private readonly ISearchRunService _service;
    private readonly IFileOpenService _files;
    private readonly ILogger<SearchWorkspace> _logger;
    private readonly int _limit;

    private abstract record SearchView
    {
        private SearchView() { }

        public sealed record Landing : SearchView;

        public sealed record Editing(ISearchWorkflow Provider) : SearchView;

        public sealed record Results(SearchSession Session) : SearchView;
    }

    private readonly SearchSessionStore _sessions = new();
    private SearchView _view = new SearchView.Landing();
    private int _landingIndex;

    public Task Completion { get; private set; } = Task.CompletedTask;
    public bool Running => _sessions.Running;
    public string Status => _sessions.Status;

    public SearchWorkspace(
        IEnumerable<ISearchWorkflow> providers,
        ISearchRunService service,
        IFileOpenService files,
        ILogger<SearchWorkspace> logger,
        IOptions<SearchExecutionOptions> options
    )
    {
        _providers = providers.ToArray();
        _service = service;
        _files = files;
        _logger = logger;
        _limit = options.Value.MaxSearchResults;
    }

    public void Cancel() => _sessions.CancelActive();

    public void Stop() => _sessions.Stop();

    public Hex1bWidget Render(UiContext ui)
    {
        var ctx = new RootContext();
        if (_sessions.Active is { } active)
        {
            ui.Command("Cancel", () =>
            {
                if (ReferenceEquals(_sessions.Active, active))
                {
                    Cancel();
                }
            });
        }
        if (_view is SearchView.Editing(var provider))
        {
            ui.Back(() =>
            {
                _view = new SearchView.Landing();
                ui.FocusContent();
            });
            return provider.Form(ui, selection => Request(ui, provider, selection));
        }
        if (_providers.Length > 0)
        {
            ui.Command("NewSearch", () => Edit(ui, _providers[0], null));
        }
        return _view switch
        {
            SearchView.Results(var session) => Results(ctx, ui, session),
            _ => Landing(ctx, ui),
        };
    }

    private void Edit(UiContext ui, ISearchWorkflow provider, SearchWorkflowSelection? selection)
    {
        _sessions.LeaveDisplayed(ui.Options.CompletedSessionLimit);
        _view = new SearchView.Editing(provider);
        provider.Edit(selection);
        ui.FocusContent();
    }

    private Hex1bWidget Landing(RootContext ctx, UiContext ui)
    {
        var choices = new List<(string Label, Action Choose, SearchSession? Session)>();
        foreach (var provider in _providers)
        {
            choices.Add(
                ($"New search   {provider.DisplayName}", () => Edit(ui, provider, null), null)
            );
        }
        if (_sessions.Active is { } active)
        {
            choices.Add(
                ($"{active.State}    {active.Selection.Display}", () => Show(ui, active), active)
            );
        }
        if (_sessions.Replacement is not null)
        {
            choices.Add(("Withdraw replacement", _sessions.WithdrawReplacement, null));
        }
        foreach (var session in _sessions.Completed)
        {
            choices.Add(
                (
                    $"{session.State}   {session.Count:N0} matches   {session.Selection.Display}",
                    () => Show(ui, session),
                    session
                )
            );
        }
        foreach (var provider in _providers)
        {
            foreach (var item in provider.History)
            {
                choices.Add(($"History    {item.Display}", () => Edit(ui, provider, item), null));
                choices.Add(
                    ($"    Rerun    {item.Display}", () => Request(ui, provider, item), null)
                );
            }
        }
        if (choices.Count == 0)
        {
            return ctx.Center(ctx.Text("No search providers available"));
        }
        _landingIndex = Math.Min(_landingIndex, choices.Count - 1);
        if (
            choices[_landingIndex].Session is { } selected
            && !ReferenceEquals(selected, _sessions.Active)
        )
        {
            ui.Command("CloseSession", () => _sessions.RemoveCompleted(selected));
        }
        if (_sessions.Completed.Count > 0)
        {
            ui.Command("ClearSessions", _sessions.ClearCompleted);
        }
        var menu = ctx.List(choices.Select(x => x.Label).ToArray())
            .FocusedIndex(_landingIndex)
            .OnFocusChanged(e => _landingIndex = e.FocusedIndex)
            .OnItemActivated(e => choices[e.ActivatedIndex].Choose());
        return ctx.Center(
            ctx.VStack(v =>
                    [
                        v.Text("Search"),
                        v.Text(""),
                        menu.FillHeight(),
                        v.Text("Enter  Open or edit    ·    Esc  Back"),
                    ]
                )
                .FixedWidth(Math.Min(88, System.Console.WindowWidth))
                .FixedHeight(
                    Math.Min(choices.Count + 4, Math.Max(5, System.Console.WindowHeight - 8))
                )
        );
    }

    private void Show(UiContext ui, SearchSession session)
    {
        _sessions.Show(session, ui.Options.CompletedSessionLimit);
        _view = new SearchView.Results(session);
        ui.FocusContent();
    }

    private Hex1bWidget Results(RootContext ctx, UiContext ui, SearchSession session)
    {
        void Leave()
        {
            _sessions.LeaveDisplayed(ui.Options.CompletedSessionLimit);
            _view = new SearchView.Landing();
            ui.FocusContent();
        }
        var table = session.Table;
        var content = table.Render(
            ui,
            items => _files.Open(items, table.Opened, table.HiddenCount),
            Leave
        );
        ui.Command("Details", () => session.Details = !session.Details);
        if (session.Details)
        {
            ui.Back(() => session.Details = false, "Close details");
        }
        var current = table.Current;
        var path = current is null ? null : session.Provider.Describe(current).Path;
        ui.SetCopy(() =>
        {
            if (table.SelectedCount > 0)
            {
                var paths = table
                    .SelectedItems.Select(item => session.Provider.Describe(item).Path)
                    .Where(item => !string.IsNullOrEmpty(item))
                    .ToArray();
                if (paths.Length > 0)
                {
                    return (
                        string.Join(Environment.NewLine, paths),
                        paths.Length == 1 ? "Copied path" : $"Copied {paths.Length} paths"
                    );
                }
            }
            return string.IsNullOrEmpty(path) ? null : (path, "Copied path");
        });
        if (path is not null)
        {
            ui.Command("OpenInExplorer", () =>
            {
                try
                {
                    Process
                        .Start(
                            new ProcessStartInfo("explorer.exe")
                            {
                                Arguments = $"/select,\"{path}\"",
                                UseShellExecute = false,
                            }
                        )
                        ?.Dispose();
                }
                catch (Exception ex)
                {
                    ui.Notify($"Could not show file: {ex.Message}");
                }
            });
        }
        var widgets = new List<Hex1bWidget>
        {
            ctx.Text(session.Selection.Display),
            ctx.Text(session.Status),
        };
        if (session.Snapshot?.Message is { } message)
        {
            widgets.Add(ctx.Text(message).Wrap());
        }
        widgets.Add(content.FillHeight());
        if (session.Details && current is not null)
        {
            widgets.Add(
                ctx.Text($"{session.Provider.Describe(current).Application}   {current.Summary}")
            );
            if (path is not null)
            {
                widgets.Add(ctx.Text(path).Wrap());
            }
        }
        if (!ReferenceEquals(session, _sessions.Active))
        {
            widgets.Add(
                ctx.Button("Rerun search")
                    .OnClick(_ => Request(ui, session.Provider, session.Selection))
            );
        }
        if (_sessions.Replacement is not null)
        {
            widgets.Add(
                ctx.Button("Withdraw replacement").OnClick(_ => _sessions.WithdrawReplacement())
            );
        }
        return ctx.VStack(_ => widgets.ToArray());
    }

    private void Request(UiContext ui, ISearchWorkflow provider, SearchWorkflowSelection selection)
    {
        if (_sessions.Stopping || ui.Token.IsCancellationRequested)
        {
            return;
        }
        if (!provider.RequestType.IsInstanceOfType(selection.Request))
        {
            Edit(ui, provider, selection);
            return;
        }
        if (_sessions.Active is null)
        {
            Begin(ui, provider, selection);
            return;
        }
        ui.Confirm("Cancel the running search and start this one?", () =>
        {
            if (_sessions.Stopping || ui.Token.IsCancellationRequested)
            {
                return;
            }
            if (_sessions.Active is null)
            {
                Begin(ui, provider, selection);
                return;
            }
            _sessions.QueueReplacement(provider, selection);
        });
    }

    private void Begin(UiContext ui, ISearchWorkflow provider, SearchWorkflowSelection selection)
    {
        var session = new SearchSession(provider, selection, ui.Token);
        _sessions.Begin(session, ui.Options.CompletedSessionLimit);
        _view = new SearchView.Results(session);
        if (ui.ActiveWorkspace == WorkspaceId.Search)
        {
            ui.FocusContent();
        }
        Completion = Task.Run(() => Execute(ui, session));
    }

    private async Task Execute(UiContext ui, SearchSession session)
    {
        var token = session.Cancellation.Token;
        var pending = new ConcurrentQueue<ModuleSearchResult>();
        var results = ImmutableArray.CreateBuilder<ModuleSearchResult>();
        var scanned = 0;
        void Flush()
        {
            var batch = new List<ModuleSearchResult>();
            while (pending.TryDequeue(out var item))
            {
                batch.Add(item);
            }
            results.AddRange(batch);
            var count = Volatile.Read(ref scanned);
            ui.Post(() =>
            {
                session.Table.Append(batch);
                session.PublishedCount += batch.Count;
                session.Scanned = count;
            });
        }
        SearchCompletionMode? completionMode = null;
        string? message = null;
        try
        {
            await session.Provider.Remember(session.Selection, token).ConfigureAwait(false);
            var run = _service.Run(
                session.Selection.Request,
                (result, _) =>
                {
                    _logger.ZLogInformation($"Match found in: {result.Summary}");
                    pending.Enqueue(result);
                    return ValueTask.CompletedTask;
                },
                progress =>
                {
                    if (progress is SearchWorkFinished)
                    {
                        Interlocked.Increment(ref scanned);
                    }
                },
                token
            );
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(150));
            while (!run.IsCompleted && await timer.WaitForNextTickAsync().ConfigureAwait(false))
            {
                Flush();
            }
            var outcome = await run.ConfigureAwait(false);
            completionMode = outcome.CompletionMode;
            if (outcome.CompletionMode == SearchCompletionMode.ResultLimitReached)
            {
                message = "Narrow your search to find more specific results.";
            }
            foreach (var failure in outcome.Failures)
            {
                _logger.ZLogError(
                    failure.Exception,
                    $"Search failed for {failure.WorkItem?.DisplayName ?? failure.DiscoveryPath}"
                );
            }
            if (outcome.FailureCount > 0)
            {
                var label = outcome.FailureCount == 1 ? "error" : "errors";
                message =
                    $"{outcome.FailureCount} {label}. {outcome.Failures[0].Exception.Message}";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            completionMode = SearchCompletionMode.Cancelled;
        }
        catch (Exception ex)
        {
            completionMode = SearchCompletionMode.Failed;
            message = ex.Message;
            _logger.ZLogError(ex, $"Search failed");
        }
        finally
        {
            session.Cancellation.Dispose();
        }
        Flush();
        session.Clock.Stop();
        var snapshot = new SearchSessionSnapshot(
            results.ToImmutable(),
            scanned,
            session.Clock.Elapsed,
            message
        );
        var finalStatus = completionMode switch
        {
            SearchCompletionMode.ResultLimitReached => (SearchSessionStatus)
                new SearchSessionStatus.ResultLimitReached(snapshot, _limit),
            SearchCompletionMode.Cancelled => new SearchSessionStatus.Cancelled(snapshot),
            SearchCompletionMode.Failed => new SearchSessionStatus.Failed(snapshot),
            _ => new SearchSessionStatus.Completed(snapshot),
        };
        ui.Post(() =>
        {
            if (!ReferenceEquals(_sessions.Active, session) || ui.Token.IsCancellationRequested)
            {
                return;
            }
            var next = _sessions.Complete(session, finalStatus, ui.Options.CompletedSessionLimit);
            ui.Finished(WorkspaceId.Search, session.Status);
            if (next is { } replacement)
            {
                Begin(ui, replacement.Provider, replacement.Selection);
            }
        });
    }

    internal static void Trim<T>(List<T> newestFirst, T? displayed, int limit)
        where T : class => SearchSessionStore.Trim(newestFirst, displayed, limit);
}

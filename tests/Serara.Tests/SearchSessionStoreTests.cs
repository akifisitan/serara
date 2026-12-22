using System.Collections.Immutable;
using Hex1b.Widgets;
using Serara.Console;
using Serara.Core.Search;

namespace Serara.Tests;

internal static class SearchSessionStoreTests
{
    private sealed record DummyRequest(string Id) : ISearchRequest;

    private sealed class StubWorkflow : ISearchWorkflow
    {
        public string Id => "stub";
        public string DisplayName => "Stub";
        public Type RequestType => typeof(DummyRequest);
        public IReadOnlyList<SearchWorkflowSelection> History => [];

        public (string Application, string? Path) Describe(ModuleSearchResult result) =>
            ("App", null);

        public void Edit(SearchWorkflowSelection? selection) { }

        public Hex1bWidget Form(UiContext ui, Action<SearchWorkflowSelection> start) =>
            throw new NotSupportedException();

        public Task Remember(SearchWorkflowSelection selection, CancellationToken token) =>
            Task.CompletedTask;
    }

    public static void Run()
    {
        QueueingReplacementCancelsActiveAndReturnsReplacementOnComplete();
        WithdrawingReplacementKeepsActiveCancellingWithoutStartingNext();
        CancelActiveCancelsRunningAndClearsQueuedReplacement();
        DisplayedCompletedSessionIsRetainedUntilLeft();
        StopPreventsReplacementAndRejectsNewSessions();
        CompleteRejectsRunningStatusAndIgnoresNonActiveSession();
        QueueReplacementIsIgnoredWhenIdle();

        System.Console.WriteLine("Passed SearchSessionStore tests.");
    }

    private static void QueueingReplacementCancelsActiveAndReturnsReplacementOnComplete()
    {
        var store = new SearchSessionStore();
        var provider = new StubWorkflow();
        var first = CreateSession(provider, "1", "First");
        var replacement = new SearchWorkflowSelection(new DummyRequest("2"), "Replacement");

        store.Begin(first, completedLimit: 1);
        store.QueueReplacement(provider, replacement);
        Check(
            first.State == "Cancellation pending"
                && first.Cancellation.Token.IsCancellationRequested
                && store.Replacement is not null,
            "Queueing a replacement should cancel the active session."
        );

        var next = store.Complete(
            first,
            new SearchSessionStatus.Cancelled(EmptySnapshot()),
            completedLimit: 1
        );
        Check(
            next is { Selection.Display: "Replacement" }
                && store.Active is null
                && first.State == "Cancelled",
            "Completing a replaced session should return the queued replacement."
        );
    }

    private static void WithdrawingReplacementKeepsActiveCancellingWithoutStartingNext()
    {
        var store = new SearchSessionStore();
        var provider = new StubWorkflow();
        var first = CreateSession(provider, "1", "First");
        var replacement = new SearchWorkflowSelection(new DummyRequest("2"), "Replacement");

        store.Begin(first, completedLimit: 1);
        store.QueueReplacement(provider, replacement);
        store.WithdrawReplacement();

        Check(
            store.Replacement is null && first.State == "Cancellation pending",
            "Withdrawing a replacement should clear the queued replacement while keeping active cancelling."
        );
        var next = store.Complete(
            first,
            new SearchSessionStatus.Cancelled(EmptySnapshot()),
            completedLimit: 1
        );
        Check(
            next is null,
            "Completing after withdrawing a replacement should not return a next search."
        );
    }

    private static void CancelActiveCancelsRunningAndClearsQueuedReplacement()
    {
        var store = new SearchSessionStore();
        var provider = new StubWorkflow();
        var first = CreateSession(provider, "1", "First");
        var replacement = new SearchWorkflowSelection(new DummyRequest("2"), "Replacement");

        // CancelActive on Idle is a safe no-op.
        store.CancelActive();
        Check(store.Active is null, "CancelActive on idle store should remain idle.");

        store.Begin(first, completedLimit: 1);
        store.QueueReplacement(provider, replacement);
        store.CancelActive();
        Check(
            store.Replacement is null
                && first.State == "Cancellation pending"
                && first.Cancellation.Token.IsCancellationRequested,
            "CancelActive should clear any queued replacement and cancel the active session."
        );
    }

    private static void DisplayedCompletedSessionIsRetainedUntilLeft()
    {
        var store = new SearchSessionStore();
        var provider = new StubWorkflow();
        var first = CreateSession(provider, "1", "First");
        var second = CreateSession(provider, "2", "Second");
        var third = CreateSession(provider, "3", "Third");

        store.Begin(first, completedLimit: 1);
        store.Complete(
            first,
            new SearchSessionStatus.Completed(EmptySnapshot()),
            completedLimit: 1
        );

        store.Begin(second, completedLimit: 1);
        store.Show(first, completedLimit: 1);
        store.Complete(
            second,
            new SearchSessionStatus.Completed(EmptySnapshot()),
            completedLimit: 1
        );
        Check(
            store.Completed.Contains(first),
            "Displayed completed session should not be evicted while visible."
        );

        store.LeaveDisplayed(completedLimit: 1);
        store.Begin(third, completedLimit: 1);
        store.Complete(
            third,
            new SearchSessionStatus.Completed(EmptySnapshot()),
            completedLimit: 1
        );
        Check(
            store.Completed.Count == 1 && store.Completed[0] == third,
            "Completing a new session should evict older non-displayed sessions past the limit."
        );
    }

    private static void StopPreventsReplacementAndRejectsNewSessions()
    {
        var store = new SearchSessionStore();
        var provider = new StubWorkflow();
        var first = CreateSession(provider, "1", "First");
        var second = CreateSession(provider, "2", "Second");
        var replacement = new SearchWorkflowSelection(new DummyRequest("3"), "Replacement");

        store.Begin(first, completedLimit: 1);
        store.QueueReplacement(provider, replacement);
        store.Stop();

        Check(
            store.Stopping && store.Replacement is null,
            "Stop should mark the store stopping and drop queued replacements."
        );
        var next = store.Complete(
            first,
            new SearchSessionStatus.Cancelled(EmptySnapshot()),
            completedLimit: 1
        );
        Check(
            next is null && store.Active is null,
            "Completing a session after Stop should not return a replacement."
        );

        store.Begin(second, completedLimit: 1);
        store.QueueReplacement(provider, replacement);
        Check(
            store.Active is null && store.Replacement is null,
            "Begin and QueueReplacement must be ignored after Stop."
        );
    }

    private static void CompleteRejectsRunningStatusAndIgnoresNonActiveSession()
    {
        var store = new SearchSessionStore();
        var provider = new StubWorkflow();
        var first = CreateSession(provider, "1", "First");
        var other = CreateSession(provider, "2", "Other");

        store.Begin(first, completedLimit: 2);
        var threw = false;
        try
        {
            store.Complete(first, new SearchSessionStatus.Searching(), completedLimit: 2);
        }
        catch (ArgumentException)
        {
            threw = true;
        }
        Check(threw, "Complete must reject a non-terminal status.");

        var ignored = store.Complete(
            other,
            new SearchSessionStatus.Completed(EmptySnapshot()),
            completedLimit: 2
        );
        Check(
            ignored is null && ReferenceEquals(store.Active, first) && store.Completed.Count == 0,
            "Complete must ignore a session that is not currently active."
        );
    }

    private static void QueueReplacementIsIgnoredWhenIdle()
    {
        var store = new SearchSessionStore();
        var provider = new StubWorkflow();
        var replacement = new SearchWorkflowSelection(new DummyRequest("1"), "Replacement");

        store.QueueReplacement(provider, replacement);
        Check(
            store.Replacement is null && store.Active is null,
            "QueueReplacement must be ignored when no search is active."
        );
    }

    private static SearchSession CreateSession(
        ISearchWorkflow provider,
        string id,
        string display
    ) =>
        new(
            provider,
            new SearchWorkflowSelection(new DummyRequest(id), display),
            CancellationToken.None
        );

    private static SearchSessionSnapshot EmptySnapshot() =>
        new(ImmutableArray<ModuleSearchResult>.Empty, 0, TimeSpan.Zero, null);

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

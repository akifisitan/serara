using Hex1b;
using Hex1b.Automation;
using Microsoft.Extensions.Logging.Abstractions;
using Serara.Console;
using Serara.Core.Search;
using Serara.Files;

namespace Serara.Tests;

internal static class ActivityTests
{
    public static async Task CancelMiddleBatch()
    {
        await CancelSingleOperation();
        await CancelIsolatedBatch();
    }

    private static async Task CancelSingleOperation()
    {
        var ui = new UiContext(
            Microsoft.Extensions.Options.Options.Create(
                new UiOptions { FileOperationConcurrency = 1 }
            )
        );
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new ModuleSearchResult("First", new ExplorerSource("first.log"));
        var sibling = new ModuleSearchResult("Sibling", new ExplorerSource("sibling.log"));
        var opened = new List<ModuleSearchResult>();
        using var activity = new ActivityWorkspace(
            ui,
            Open,
            NullLogger<ActivityWorkspace>.Instance
        );
        activity.Open([first, sibling], opened.Add);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        activity.Render(ui);
        ui.Frame["Cancel"]();
        release.SetResult();
        await activity.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Drain();
        if (!opened.SequenceEqual([sibling]))
        {
            throw new InvalidOperationException(
                "Cancelling one Activity row must leave its sibling queued to open."
            );
        }

        async Task<string> Open(SearchSourceReference source, CancellationToken token)
        {
            if (source == first.Source)
            {
                entered.SetResult();
                await release.Task;
                token.ThrowIfCancellationRequested();
            }
            return ((ExplorerSource)source).Path;
        }
    }

    private static async Task CancelIsolatedBatch()
    {
        var ui = new UiContext(
            Microsoft.Extensions.Options.Options.Create(
                new UiOptions { FileOperationConcurrency = 1 }
            )
        );
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new ModuleSearchResult("First", new ExplorerSource("first.log"));
        var middle = new ModuleSearchResult("Middle", new ExplorerSource("middle.log"));
        var last = new ModuleSearchResult("Last", new ExplorerSource("last.log"));
        var opened = new List<ModuleSearchResult>();
        using var activity = new ActivityWorkspace(
            ui,
            Open,
            NullLogger<ActivityWorkspace>.Instance
        );
        activity.Open([first], opened.Add);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        activity.Open([middle], opened.Add);
        activity.Render(ui);
        ui.Frame["CancelBatch"]();
        activity.Open([last], opened.Add);

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            do
            {
                ui.Drain();
                if (activity.Status.StartsWith("1 queued   1 opening", StringComparison.Ordinal))
                {
                    break;
                }
                await Task.Delay(10, timeout.Token);
            } while (true);
            if (activity.Completion.IsCompleted || opened.Count != 0)
            {
                throw new InvalidOperationException(
                    "Cancelling the middle batch lost earlier work."
                );
            }
        }
        finally
        {
            release.SetResult();
        }
        await activity.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Drain();
        if (
            !opened.SequenceEqual([first, last])
            || !activity.Status.EndsWith("2 opened   0 failed", StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException("The queue did not resume in order.");
        }

        async Task<string> Open(SearchSourceReference source, CancellationToken token)
        {
            if (source == first.Source)
            {
                started.SetResult();
                await release.Task;
            }
            else if (source == middle.Source || !release.Task.IsCompleted)
            {
                throw new InvalidOperationException("A queued batch ran before its predecessor.");
            }
            return ((ExplorerSource)source).Path;
        }
    }

    public static async Task Run()
    {
        DuplicateMarkOpeningDoesNotDoubleCount();
        DuplicateFinishDoesNotDecrementOpeningTwice();
        MarkOpeningIgnoresFinishedRow();
        FinishRejectsActiveStatus();
        CancellingQueuedRowKeepsOpeningAtZero();
        await CancelAndResubmit();
        await RetainFinishedAndStop();
        await RetainDefaultFinishedLimit();
        await ReportUnavailableNetwork();
    }

    private static void DuplicateMarkOpeningDoesNotDoubleCount()
    {
        var queue = new ActivityQueue(finishedLimit: 10);
        var enqueued = queue.Enqueue(
            [
                new ModuleSearchResult("First", new ExplorerSource("first.log")),
                new ModuleSearchResult("Second", new ExplorerSource("second.log")),
            ],
            _ => null,
            CancellationToken.None
        ) ?? throw new InvalidOperationException("Expected rows to be enqueued.");

        queue.MarkOpening(enqueued.Rows[0]);
        queue.MarkOpening(enqueued.Rows[0]);
        if (queue.Status != "1 queued   1 opening   0 opened   0 failed")
        {
            throw new InvalidOperationException(
                $"Duplicate MarkOpening corrupted status: {queue.Status}"
            );
        }
        enqueued.Batch.Dispose();
    }

    private static void DuplicateFinishDoesNotDecrementOpeningTwice()
    {
        var queue = new ActivityQueue(finishedLimit: 10);
        var enqueued = queue.Enqueue(
            [new ModuleSearchResult("First", new ExplorerSource("first.log"))],
            _ => null,
            CancellationToken.None
        ) ?? throw new InvalidOperationException("Expected row to be enqueued.");
        var row = enqueued.Rows[0];

        queue.MarkOpening(row);
        queue.Finish(row, new ActivityOperationStatus.Opened("first.log"));
        queue.Finish(row, new ActivityOperationStatus.Failed("late error"));
        if (
            row.Status is not ActivityOperationStatus.Opened { Path: "first.log" }
            || queue.Status != "0 queued   0 opening   1 opened   0 failed"
        )
        {
            throw new InvalidOperationException(
                $"Duplicate Finish corrupted status: {queue.Status}"
            );
        }
        enqueued.Batch.Dispose();
    }

    private static void MarkOpeningIgnoresFinishedRow()
    {
        var queue = new ActivityQueue(finishedLimit: 10);
        var enqueued = queue.Enqueue(
            [new ModuleSearchResult("First", new ExplorerSource("first.log"))],
            _ => null,
            CancellationToken.None
        ) ?? throw new InvalidOperationException("Expected row to be enqueued.");
        var row = enqueued.Rows[0];

        queue.Finish(row, new ActivityOperationStatus.Cancelled());
        queue.MarkOpening(row);
        if (
            row.Status is not ActivityOperationStatus.Cancelled
            || queue.Status != "0 queued   0 opening   0 opened   0 failed"
        )
        {
            throw new InvalidOperationException(
                $"MarkOpening on finished row corrupted status: {queue.Status}"
            );
        }
        enqueued.Batch.Dispose();
    }

    private static void FinishRejectsActiveStatus()
    {
        var queue = new ActivityQueue(finishedLimit: 10);
        var enqueued = queue.Enqueue(
            [new ModuleSearchResult("First", new ExplorerSource("first.log"))],
            _ => null,
            CancellationToken.None
        ) ?? throw new InvalidOperationException("Expected row to be enqueued.");
        var row = enqueued.Rows[0];

        var threwForQueued = false;
        try
        {
            queue.Finish(row, new ActivityOperationStatus.Queued());
        }
        catch (ArgumentException)
        {
            threwForQueued = true;
        }

        var threwForOpening = false;
        try
        {
            queue.Finish(row, new ActivityOperationStatus.Opening());
        }
        catch (ArgumentException)
        {
            threwForOpening = true;
        }

        if (!threwForQueued || !threwForOpening)
        {
            throw new InvalidOperationException("Finish must reject non-terminal statuses.");
        }
        enqueued.Batch.Dispose();
    }

    private static void CancellingQueuedRowKeepsOpeningAtZero()
    {
        var queue = new ActivityQueue(finishedLimit: 10);
        var enqueued = queue.Enqueue(
            [new ModuleSearchResult("First", new ExplorerSource("first.log"))],
            _ => null,
            CancellationToken.None
        ) ?? throw new InvalidOperationException("Expected row to be enqueued.");
        var row = enqueued.Rows[0];

        queue.Finish(row, new ActivityOperationStatus.Cancelled());
        if (
            row.Status is not ActivityOperationStatus.Cancelled
            || queue.Status != "0 queued   0 opening   0 opened   0 failed"
        )
        {
            throw new InvalidOperationException(
                $"Cancelling queued row corrupted status: {queue.Status}"
            );
        }
        enqueued.Batch.Dispose();
    }

    private static async Task ReportUnavailableNetwork()
    {
        const string original = @"\\fixture-host\missing-share\original.log";
        var ui = new UiContext(Microsoft.Extensions.Options.Options.Create(new UiOptions()));
        using var activity = new ActivityWorkspace(
            ui,
            (_, _) =>
                Task.FromException<string>(
                    new IOException("The network name cannot be found.", unchecked((int)0x80070043))
                ),
            NullLogger<ActivityWorkspace>.Instance
        );
        activity.Open([new ModuleSearchResult("original.log", new ExplorerSource(original))], _ =>
        { });
        await activity.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Drain();
        activity.Render(ui);
        ui.Frame["Details"]();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var terminal = Hex1bTerminal
            .CreateBuilder()
            .WithHex1bApp(_ => { }, (Hex1bApp _) => _ => activity.Render(ui))
            .WithHeadless()
            .WithDimensions(120, 20)
            .Build();
        var running = terminal.RunAsync(timeout.Token);
        try
        {
            await new Hex1bTerminalInputSequenceBuilder()
                .WaitUntil(
                    snapshot =>
                        snapshot.ContainsText("Network location unavailable")
                        && snapshot.ContainsText($"Original  {original}")
                        && snapshot.ContainsText("Resolved  Unavailable"),
                    TimeSpan.FromSeconds(4),
                    "separate network failure with original and unresolved path"
                )
                .Build()
                .ApplyAsync(terminal, timeout.Token);
            System.Console.WriteLine(
                "Activity network-error contract: Win32 ERROR_BAD_NET_NAME retains the original path and reports the unresolved path."
            );
        }
        finally
        {
            await timeout.CancelAsync();
            await running;
        }
    }

    private static async Task RetainDefaultFinishedLimit()
    {
        var ui = new UiContext(
            Microsoft.Extensions.Options.Options.Create(
                new UiOptions { FileOperationConcurrency = 2, OpenConfirmationThreshold = 1002 }
            )
        );
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldest = new ModuleSearchResult("Oldest", new ExplorerSource("oldest.log"));
        var active = new ModuleSearchResult("Active", new ExplorerSource("active.log"));
        using var activity = new ActivityWorkspace(
            ui,
            Open,
            NullLogger<ActivityWorkspace>.Instance,
            new FileOpeningOptions().FinishedOperationLimit
        );
        activity.Open([oldest], _ => { });
        await activity.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Drain();
        activity.Open([active], _ => { });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var finished = Enumerable
            .Range(0, 1000)
            .Select(index => new ModuleSearchResult(
                $"File {index}",
                new ExplorerSource($"new-{index}.log")
            ))
            .ToArray();
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var remaining = finished.Length;
        activity.Open(finished, _ =>
        {
            if (--remaining == 0)
            {
                opened.SetResult();
            }
        });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!opened.Task.IsCompleted)
        {
            ui.Drain();
            await Task.Delay(10, deadline.Token);
        }
        ui.Drain();
        if (activity.Status != "0 queued   1 opening   1000 opened   0 failed")
        {
            throw new InvalidOperationException(
                $"Default retention with an active row: {activity.Status}"
            );
        }
        activity.Render(ui);
        ui.Frame["ClearFinished"]();
        if (activity.Status != "0 queued   1 opening   0 opened   0 failed")
        {
            throw new InvalidOperationException(
                $"Default retention after clearing: {activity.Status}"
            );
        }
        activity.Stop();
        await activity.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Drain();
        System.Console.WriteLine(
            "Default Activity retention: 1000 finished plus one active; clear finished preserves active."
        );

        async Task<string> Open(SearchSourceReference source, CancellationToken token)
        {
            if (source == active.Source)
            {
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            if (source == oldest.Source)
            {
                throw new IOException("Oldest finished row");
            }
            return ((ExplorerSource)source).Path;
        }
    }

    private static async Task RetainFinishedAndStop()
    {
        var ui = new UiContext(
            Microsoft.Extensions.Options.Options.Create(
                new UiOptions { FileOperationConcurrency = 1 }
            )
        );
        var finished = new ModuleSearchResult("Finished", new ExplorerSource("finished.log"));
        var failed = new ModuleSearchResult("Failed", new ExplorerSource("failed.log"));
        var active = new ModuleSearchResult("Active", new ExplorerSource("active.log"));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var opened = new List<ModuleSearchResult>();
        using var activity = new ActivityWorkspace(
            ui,
            Open,
            NullLogger<ActivityWorkspace>.Instance,
            finishedLimit: 1
        );
        activity.Open([finished, failed], opened.Add);
        await activity.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Drain();
        if (!activity.Status.EndsWith("0 opened   1 failed", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Activity must retain its newest finished operation."
            );
        }

        activity.Open([active], opened.Add);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Drain();
        activity.Render(ui);
        ui.Frame["ClearFinished"]();
        if (activity.Status != "0 queued   1 opening   0 opened   0 failed")
        {
            throw new InvalidOperationException("Clear finished must keep the opening operation.");
        }

        activity.Stop();
        activity.Open([finished], opened.Add);
        await activity.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Drain();
        if (
            activity.Running
            || !opened.SequenceEqual([finished])
            || !activity.Status.StartsWith("0 queued   0 opening", StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                "Shutdown must cancel active work and reject new submissions."
            );
        }

        async Task<string> Open(SearchSourceReference source, CancellationToken token)
        {
            if (source == failed.Source)
            {
                throw new IOException("Simulated failure");
            }
            if (source == active.Source)
            {
                started.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            return ((ExplorerSource)source).Path;
        }
    }

    private static async Task CancelAndResubmit()
    {
        var ui = new UiContext(
            Microsoft.Extensions.Options.Options.Create(
                new UiOptions { FileOperationConcurrency = 2 }
            )
        );
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var attempts = 0;
        var opened = new List<ModuleSearchResult>();
        var first = new ModuleSearchResult("File", new ExplorerSource("file.log"));
        var second = new ModuleSearchResult("Other", new ExplorerSource("other.log"));
        var third = new ModuleSearchResult("Later", new ExplorerSource("later.log"));
        using var activity = new ActivityWorkspace(
            ui,
            Open,
            NullLogger<ActivityWorkspace>.Instance
        );
        activity.Open([first, first, second], opened.Add);
        activity.Open([first, third], opened.Add);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        activity.Cancel();
        await activity.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Drain();
        if (
            attempts != 2
            || opened.Count != 0
            || activity.Running
            || !activity.Status.StartsWith("0 queued   0 opening", StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                $"Failed to cancel queued and active file operations: {activity.Status}"
            );
        }

        blocked.SetResult("file.log");
        activity.Open([first, first, third], opened.Add);
        activity.Open([first], opened.Add);
        await activity.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        ui.Drain();
        if (
            attempts != 4
            || !opened.SequenceEqual([first])
            || !activity.Status.EndsWith("1 opened   1 failed", StringComparison.Ordinal)
        )
        {
            throw new InvalidOperationException(
                $"Expected one success and one failure after manual resubmission: {activity.Status}"
            );
        }

        async Task<string> Open(SearchSourceReference source, CancellationToken token)
        {
            if (Interlocked.Increment(ref attempts) == 2)
            {
                entered.TrySetResult();
            }
            if (source == third.Source)
            {
                throw new IOException("Simulated failure");
            }
            return await blocked.Task.WaitAsync(token);
        }
    }
}

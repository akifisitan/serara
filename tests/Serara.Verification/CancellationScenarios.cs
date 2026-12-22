using System.Diagnostics;
using System.Text.Json.Nodes;
using Hex1b.Input;

namespace Serara.Verification;

internal static class CancellationScenarios
{
    public static Scenario Activity { get; } =
        new(
            "ACT-005",
            "Cancel the highlighted operation and its batch",
            "full",
            VerifyActivity,
            PrepareActivity,
            RequiresNtfs: true
        );

    public static Scenario Repeat { get; } =
        new(
            "STR-003",
            "Measure repeated cancellation with partial results",
            "stress",
            Verify,
            PrepareSearch,
            RequiresNtfs: true
        );

    public static Scenario EditorSurvival { get; } =
        new(
            "ACT-006",
            "A launched editor survives cancellation and shutdown",
            "full",
            VerifyEditorSurvival,
            fixture =>
            {
                PrepareActivity(fixture);
                RecordingEditor.Configure(fixture, hold: true);
            },
            RequiresNtfs: true
        );

    private static async Task VerifyEditorSurvival(ScenarioContext context)
    {
        await ExplorerScenarios.OpenLive(context);
        var terminal = context.Terminal;
        await terminal.Key(Hex1bKey.Enter);
        var calls = await RecordingEditor.WaitFor(context.Fixture, 1);
        var call = calls.Single();
        using var editor = Process.GetProcessById(call.ProcessId);
        var workspace = context.Fixture.DirectoryPath;
        try
        {
            await terminal.Type("cancel-open-");
            await terminal.WaitForText("3 of ");
            await terminal.Key(Hex1bKey.A, Hex1bModifiers.Alt);
            await terminal.WaitForText("3 selected");
            using var held = new FixtureOplock(ActivityFile(context.Fixture, 0));
            await terminal.Key(Hex1bKey.Enter);
            await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
            var active = await terminal.WaitFor(
                "a held file operation with its cancellation command",
                screen =>
                    held.OpenIsWaiting
                    && screen.Contains("Alt+Shift+J Cancel batch", StringComparison.Ordinal)
            );
            await terminal.Key(Hex1bKey.H, Hex1bModifiers.Alt);
            var help = await terminal.WaitFor("complete Activity Help", screen =>
                screen.Contains("Cancel the highlighted file's batch", StringComparison.Ordinal)
                && screen.Contains("Toggle the details pane", StringComparison.Ordinal)
            );
            context.Check(
                "Active Activity advertises its contextual commands",
                "Footer and Help agree about cancelling a file, cancelling its batch and showing details",
                active.Text.Contains("Alt+J Cancel operation", StringComparison.Ordinal)
                    && active.Text.Contains("Alt+D Details", StringComparison.Ordinal)
                    && help.Text.Contains("Alt+Shift+J", StringComparison.Ordinal)
                    && help.Text.Contains("Toggle the details pane", StringComparison.Ordinal)
                    && !help.Text.Contains("Start a new search", StringComparison.Ordinal),
                help.Text,
                help
            );
            await terminal.Key(Hex1bKey.Escape);
            await terminal.WaitFor("active Activity after closing Help", screen =>
                screen.Contains("Alt+Shift+J Cancel batch", StringComparison.Ordinal)
                && !screen.Contains("Keyboard shortcuts", StringComparison.Ordinal)
            );
            await terminal.Key(Hex1bKey.J, Hex1bModifiers.Alt | Hex1bModifiers.Shift);
            await terminal.WaitForText("0 queued   1 opening");
            await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
            await terminal.WaitFor(
                "Explorer with Activity work running in the background",
                screen =>
                    screen.Contains("› Explorer", StringComparison.Ordinal)
                    && screen.Contains("Activity •", StringComparison.Ordinal)
                    && screen.Contains("0 queued   1 opening", StringComparison.Ordinal)
            );
            held.Dispose();
            await terminal.WaitForText("3 cancelled");
            var unread = await terminal.WaitFor(
                "unread Activity after its notification expires",
                screen =>
                    screen.Contains("› Explorer", StringComparison.Ordinal)
                    && screen.Contains("Activity •", StringComparison.Ordinal)
                    && screen.Split('\n')[^2].Trim() == "Ready"
            );
            await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
            var cancelled = await terminal.WaitFor("three cancelled Activity rows", screen =>
                screen.Contains("› Activity", StringComparison.Ordinal)
                && screen.Contains("0 queued   0 opening", StringComparison.Ordinal)
                && screen
                    .Split('\n')
                    .Count(line =>
                        line.Contains("Cancelled", StringComparison.Ordinal)
                        && line.Contains("cancel-open-", StringComparison.Ordinal)
                    ) == 3
            );
            context.Check(
                "Background file completion stays unread until visited",
                "Activity completion leaves Explorer focused, and the marker clears after visiting Activity",
                !cancelled.Text.Contains("Activity •", StringComparison.Ordinal),
                unread.Text,
                unread
            );
            context.Check(
                "Finished Activity withdraws cancellation commands",
                "The footer still advertises Details and Clear finished with no cancel action",
                cancelled.Text.Split('\n')[^1].Contains("Alt+D Details", StringComparison.Ordinal)
                    && cancelled
                        .Text.Split('\n')[^1]
                        .Contains("Alt+Shift+X Clear finished", StringComparison.Ordinal)
                    && !cancelled.Text.Split('\n')[^1].Contains("Alt+J", StringComparison.Ordinal)
                    && !cancelled
                        .Text.Split('\n')[^1]
                        .Contains("Alt+Shift+J", StringComparison.Ordinal),
                cancelled.Text,
                cancelled
            );
            var border = cancelled.Text.Split('\n').Single(line => line.StartsWith('┌')).TrimEnd();
            context.Check(
                "Activity table fills the terminal width",
                "The Activity table border spans the expanded terminal",
                border.Length == cancelled.Width,
                $"Table width {border.Length}, terminal width {cancelled.Width}",
                cancelled
            );
            context.Check(
                "Launched editor survives file cancellation",
                "The recorder opened the focused fixture, and that same process is live after the later cancellation",
                call.File == Path.Combine(workspace, Fixture.LiveRoot, Fixture.FirstEntry)
                    && !editor.HasExited
                    && RecordingEditor.Read(context.Fixture).Length == 1,
                $"Recording editor PID {call.ProcessId}, exit state {editor.HasExited}",
                cancelled
            );
            await context.ExitCleanly();
            context.Check(
                "Launched editor survives application shutdown",
                "The owned recording process continues running after Serara exits",
                !editor.HasExited,
                $"Recording editor PID {call.ProcessId}, exit state {editor.HasExited}"
            );
        }
        finally
        {
            await File.WriteAllTextAsync(Path.Combine(workspace, "dispatch", "release-editor"), "");
            await editor.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private static void PrepareSearch(Fixture fixture)
    {
        SearchScenarios.Prepare(fixture);
        RecordingEditor.Configure(fixture);
    }

    private static string ActivityFile(Fixture fixture, int index) =>
        Path.Combine(fixture.DirectoryPath, Fixture.LiveRoot, $"cancel-open-{index}.log");

    private static void PrepareActivity(Fixture fixture)
    {
        RecordingEditor.Configure(fixture);
        for (var index = 0; index < 3; index++)
        {
            File.WriteAllText(ActivityFile(fixture, index), "cancel before dispatch");
        }
        var path = Path.Combine(fixture.DirectoryPath, "config.json");
        var config = JsonNode.Parse(File.ReadAllText(path))!;
        config["Ui"]!["FileOperationConcurrency"] = 1;
        Evidence.WriteJson(path, config);
    }

    private static async Task VerifyActivity(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await ExplorerScenarios.OpenLive(context);
        using var first = new FixtureOplock(ActivityFile(context.Fixture, 0));
        await terminal.Type("cancel-open-");
        await terminal.Key(Hex1bKey.A, Hex1bModifiers.Alt);
        await terminal.WaitForText("3 selected");
        await terminal.Key(Hex1bKey.Enter);
        await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
        await terminal.WaitFor("one blocked Activity operation and two queued", screen =>
            first.OpenIsWaiting
            && screen.Contains("2 queued   1 opening", StringComparison.Ordinal)
            && screen.Contains("Alt+J Cancel operation", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.Key(Hex1bKey.D, Hex1bModifiers.Alt);
        await terminal.WaitFor("the highlighted queued operation's details", screen =>
            screen.Split('\n').Any(line => line.Trim() == "cancel-open-1.log")
            && screen.Contains("Original", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.J, Hex1bModifiers.Alt);
        var cancelled = await terminal.WaitForText("1 queued   1 opening");
        context.Check(
            "Cancel highlighted Activity operation",
            "The highlighted queued operation is cancelled and the others continue",
            cancelled
                .Text.Split('\n')
                .Any(line =>
                    line.Contains("Cancelled", StringComparison.Ordinal)
                    && line.Contains("cancel-open-1.log", StringComparison.Ordinal)
                ),
            "One cancelled, one queued and one opening",
            cancelled
        );
        context.Check(
            "Cancelled queued file retains its original path",
            "The cancelled file shows its original path and an unavailable resolved path before any dispatch",
            ActivityScenarios.HasPaths(
                cancelled.Text,
                ActivityFile(context.Fixture, 1),
                "Unavailable"
            ),
            cancelled.Text,
            cancelled
        );
        await terminal.Key(Hex1bKey.J, Hex1bModifiers.Alt | Hex1bModifiers.Shift);
        await terminal.WaitForText("0 queued   1 opening");
        first.Dispose();
        var all = await terminal.WaitForText("3 cancelled");
        context.Check(
            "Cancel Activity batch",
            "The three operations are cancelled before editor dispatch",
            RecordingEditor.Read(context.Fixture).Length == 0,
            "Three cancelled and no editor receipts",
            all
        );
        await context.ExitCleanly();
    }

    private static async Task Verify(ScenarioContext context)
    {
        var terminal = context.Terminal;
        var path = Path.Combine(
            context.Fixture.DirectoryPath,
            Fixture.LiveRoot,
            Fixture.FirstEntry
        );
        var measurements = new List<object>();
        for (var iteration = 1; iteration <= 3; iteration++)
        {
            using var oplock = new FixtureOplock(path);
            if (iteration == 1)
            {
                await SearchScenarios.StartSearch(terminal);
            }
            else
            {
                await terminal.Key(Hex1bKey.Escape);
                await terminal.WaitForText("> History");
                await terminal.Key(Hex1bKey.DownArrow);
                await terminal.WaitForText(">     Rerun");
                await terminal.Key(Hex1bKey.Enter);
            }
            await terminal.WaitFor("three streamed results while the fourth is stalled", screen =>
                oplock.OpenIsWaiting
                && screen.Contains("3 of 3", StringComparison.Ordinal)
                && screen.Contains("Alt+J Cancel operation", StringComparison.Ordinal)
            );
            if (iteration == 1)
            {
                await terminal.Key(Hex1bKey.F10);
                var confirmation = await terminal.WaitForText("Cancel work and exit");
                context.Check(
                    "F10 confirms exit during a search",
                    "The confirmation shows one search and offers Stay",
                    confirmation.Text.Contains("Searches 1", StringComparison.Ordinal)
                        && confirmation.Text.Contains("Stay", StringComparison.Ordinal),
                    "Exit confirmation with search still outstanding",
                    confirmation
                );
                await terminal.Key(Hex1bKey.Enter);
                await terminal.WaitForText("Alt+J Cancel operation");
            }
            if (iteration == 3)
            {
                await terminal.Key(Hex1bKey.H, Hex1bModifiers.Alt);
                await terminal.WaitFor("Help with its cancellation button", screen =>
                    screen.Contains("Keyboard shortcuts", StringComparison.Ordinal)
                    && screen.Contains("Cancel operation", StringComparison.Ordinal)
                );
                await terminal.Key(Hex1bKey.F6);
            }
            var start = terminal.Milliseconds;
            if (iteration == 3)
            {
                await terminal.Key(Hex1bKey.Enter);
            }
            else
            {
                await terminal.Key(Hex1bKey.J, Hex1bModifiers.Alt);
            }
            var pending = await terminal.WaitForText("Cancellation pending");
            oplock.Dispose();
            var stopped = await terminal.WaitFor(
                "cancelled search with three retained results",
                screen =>
                    screen.Contains("Cancelled", StringComparison.Ordinal)
                    && screen.Contains("3 of 3", StringComparison.Ordinal)
            );
            context.Check(
                iteration == 3 ? "Cancel search from Help" : "Cancel with partial results",
                "Cancellation preserves the three visible results and ends as Cancelled",
                true,
                "Cancelled with 3 of 3 results",
                stopped
            );
            measurements.Add(
                new
                {
                    Iteration = iteration,
                    CancelToPendingMs = pending.Milliseconds - start,
                    ReleaseToCancelledMs = stopped.Milliseconds - pending.Milliseconds,
                }
            );
        }
        Evidence.WriteJson(
            Path.Combine(context.EvidenceDirectory, "measurements.json"),
            measurements
        );
        await terminal.Type("worker.log");
        var filtered = await terminal.WaitForText("1 of 3");
        var status = SearchScenarios.ExecutionStatus(filtered, "Cancelled", 3);
        await terminal.Key(Hex1bKey.Enter);
        var calls = await RecordingEditor.WaitFor(context.Fixture, 1);
        context.Check(
            "Filter and open a cancelled search result",
            "One of the three retained results dispatches when filtered by filename",
            calls.Length == 1 && Path.GetFileName(calls[0].File) == "worker.log",
            string.Join(", ", calls.Select(call => Path.GetFileName(call.File))),
            filtered
        );
        await terminal.Key(Hex1bKey.F6);
        await terminal.Key(Hex1bKey.F6);
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitFor("the rerun completes after releasing the stalled file", screen =>
            screen.Contains("Completed  ·  4 matches", StringComparison.Ordinal)
            && screen.Contains("4 of 4", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.Escape);
        await SearchScenarios.OpenPreviousSession(terminal, "Cancelled   3 matches");
        var prior = await terminal.WaitFor(
            "the reopened cancelled results with their restored filter and row count",
            screen =>
                screen.Contains("Filter  worker.log", StringComparison.Ordinal)
                && screen.Contains("1 of 3", StringComparison.Ordinal)
        );
        context.Check(
            "Reopen the cancelled snapshot after filtering, dispatch and rerun",
            "The original cancelled status, scanned count, elapsed time and three matches survive a successful rerun",
            SearchScenarios.ExecutionStatus(prior, "Cancelled", 3) == status,
            prior.Text,
            prior
        );
        await context.ExitCleanly();
    }
}

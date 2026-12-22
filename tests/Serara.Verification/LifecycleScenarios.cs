using System.Text.Json.Nodes;
using Hex1b.Input;

namespace Serara.Verification;

internal static class LifecycleScenarios
{
    public static Scenario SafeExit { get; } =
        new("LIF-001", "Exit defaults to staying", "smoke", VerifySafeExit);
    public static Scenario Resize { get; } =
        new("LIF-002", "Resize an open form", "full", VerifyResize);
    public static Scenario CancelAuthenticationAndExit { get; } =
        new(
            "LIF-003",
            "Exit cancels a waiting credential request",
            "full",
            VerifyCancelAuthenticationAndExit,
            StartDependency: FormsScenarios.PrepareAuthentication
        );
    public static Scenario OverlappingShutdown { get; } =
        new(
            "LIF-011",
            "Cancel an active search and queued file work on shutdown",
            "full",
            VerifyOverlappingShutdown,
            PrepareOverlappingShutdown,
            RequiresNtfs: true
        );
    public static Scenario DefaultCancellation { get; } =
        new(
            "LIF-012",
            "Cancel a search with the default shortcut",
            "full",
            VerifyDefaultCancellation,
            SearchScenarios.Prepare,
            RequiresNtfs: true
        );

    private static async Task VerifyDefaultCancellation(ScenarioContext context)
    {
        var terminal = context.Terminal;
        using var oplock = new FixtureOplock(LiveFile(context.Fixture, Fixture.FirstEntry));
        await SearchScenarios.StartSearch(terminal);
        await terminal.WaitFor("partial results and the default cancellation hint", screen =>
            oplock.OpenIsWaiting
            && screen.Contains("3 of 3", StringComparison.Ordinal)
            && screen.Contains("Alt+J Cancel operation", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
        await terminal.WaitFor("Explorer picker with its own footer", screen =>
            screen.Contains("Explorer · Choose application", StringComparison.Ordinal)
            && !screen.Contains("Alt+J Cancel operation", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.Escape);
        // ConPTY sends Escape as a prefix byte. Observe the unchanged picker
        // through a search progress interval before sending the next Alt chord.
        var observeThrough = terminal.Milliseconds + 1000;
        var explorer = await terminal.WaitFor(
            "the unchanged Explorer picker through a search progress interval",
            screen =>
                terminal.Milliseconds >= observeThrough
                && screen.Contains("Explorer · Choose application", StringComparison.Ordinal)
                && screen.Split('\n').Any(line => line.Trim() == "Filter:")
        );
        await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
        var active = await terminal.WaitFor("Search result commands restored", screen =>
            screen.Contains("› Search", StringComparison.Ordinal)
            && screen.Contains("Alt+J Cancel operation", StringComparison.Ordinal)
        );
        context.Check(
            "Escape at workspace root leaves search active",
            "Escape leaves the Explorer application picker open and the stalled search can still be cancelled explicitly",
            explorer.Text.Contains("Search •", StringComparison.Ordinal)
                && oplock.OpenIsWaiting
                && !active.Text.Contains("Cancellation pending", StringComparison.Ordinal),
            active.Text,
            active
        );
        await terminal.Key(Hex1bKey.J, Hex1bModifiers.Alt);
        var pending = await terminal.WaitForText("Cancellation pending");
        context.Check(
            "Default Alt+J requests cancellation",
            "The default shortcut requests cancellation while a file read is stalled",
            oplock.OpenIsWaiting,
            pending.Text,
            pending
        );
        await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
        await terminal.WaitFor("Explorer during cancellation", screen =>
            screen.Contains("› Explorer", StringComparison.Ordinal)
            && screen.Contains("Search •", StringComparison.Ordinal)
            && screen.Contains("Explorer · Choose application", StringComparison.Ordinal)
        );
        oplock.Dispose();
        await terminal.WaitFor("background cancellation notification", screen =>
            screen.Contains("› Explorer", StringComparison.Ordinal)
            && screen.Contains("Cancelled", StringComparison.Ordinal)
            && screen.Contains("Search •", StringComparison.Ordinal)
        );
        var unread = await terminal.WaitFor(
            "unread Search after the notification expires",
            screen =>
                screen.Contains("› Explorer", StringComparison.Ordinal)
                && screen.Contains("Search •", StringComparison.Ordinal)
                && screen.Split('\n')[^2].Trim() == "Ready"
        );
        await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
        var cancelled = await terminal.WaitFor(
            "cancelled search with its three partial results",
            screen =>
                screen.Contains("Cancelled", StringComparison.Ordinal)
                && screen.Contains("3 of 3", StringComparison.Ordinal)
        );
        context.Check(
            "Background search completion stays unread until visited",
            "The Search marker survives the cancellation notification without switching from Explorer, and clears when Search opens",
            !cancelled.Text.Contains("Search •", StringComparison.Ordinal)
                && cancelled.Text.Contains("› Search", StringComparison.Ordinal),
            unread.Text,
            unread
        );
        context.Check(
            "Default cancellation retains partial results",
            "The search ends Cancelled with three results",
            true,
            cancelled.Text,
            cancelled
        );
        await context.ExitCleanly();
    }

    internal static void ConfigureSingleFileSlot(Fixture fixture)
    {
        RecordingEditor.Configure(fixture);
        var path = Path.Combine(fixture.DirectoryPath, "config.json");
        var config = JsonNode.Parse(File.ReadAllText(path))!;
        config["Ui"]!["FileOperationConcurrency"] = 1;
        File.WriteAllText(path, config.ToJsonString());
    }

    private static void PrepareOverlappingShutdown(Fixture fixture)
    {
        SearchScenarios.Prepare(fixture);
        ConfigureSingleFileSlot(fixture);
        File.WriteAllText(LiveFile(fixture, "shutdown-open-1.log"), "first");
        File.WriteAllText(LiveFile(fixture, "shutdown-open-2.log"), "second");
    }

    private static string LiveFile(Fixture fixture, string name) =>
        Path.Combine(fixture.DirectoryPath, Fixture.LiveRoot, name);

    private static async Task VerifyOverlappingShutdown(ScenarioContext context)
    {
        var terminal = context.Terminal;
        using var search = new FixtureOplock(LiveFile(context.Fixture, Fixture.FirstEntry));
        await SearchScenarios.StartSearch(terminal);
        await terminal.WaitFor("search waiting on the fixture file", _ => search.OpenIsWaiting);
        await ExplorerScenarios.OpenLive(context, fromSearchLanding: false);
        await terminal.Type("shutdown-open-");
        await terminal.WaitForText("2 of ");
        await terminal.Key(Hex1bKey.A, Hex1bModifiers.Alt);
        await terminal.WaitForText("2 selected");
        using var first = new FixtureOplock(LiveFile(context.Fixture, "shutdown-open-1.log"));
        using var second = new FixtureOplock(LiveFile(context.Fixture, "shutdown-open-2.log"));
        await terminal.Key(Hex1bKey.Enter);
        await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
        await terminal.WaitFor("one opening file and one queued file", screen =>
            (first.OpenIsWaiting || second.OpenIsWaiting)
            && screen.Contains("1 queued   1 opening", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.F10);
        var confirmation = await terminal.WaitForText("Cancel work and exit");
        context.Check(
            "Count overlapping search and file work",
            "Shutdown reports one search, one queued file and one opening file",
            confirmation.Text.Contains(
                "Searches 1 · Directory loads 0 · Authentication 0",
                StringComparison.Ordinal
            ) && confirmation.Text.Contains("1 queued   1 opening", StringComparison.Ordinal),
            confirmation.Text,
            confirmation
        );
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("Stopping operations");
        var drained = await terminal.WaitFor(
            "the queue to clear while the file remains stalled",
            screen => screen.Contains("0 queued   1 opening", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
        await terminal.Key(Hex1bKey.Enter);
        var waiting = await terminal.WaitForText("Continue waiting");
        context.Check(
            "Shutdown clears queued work and disables navigation",
            "The queued file disappears and workspace and submit keys leave shutdown active",
            drained.Text.Contains("Stopping operations", StringComparison.Ordinal)
                && waiting.Text.Contains("› Activity", StringComparison.Ordinal)
                && waiting.Text.Contains("Cancellation pending", StringComparison.Ordinal)
                && waiting.Text.Contains("Operations are still stopping", StringComparison.Ordinal)
                && waiting.Text.Contains("0 queued   1 opening", StringComparison.Ordinal),
            waiting.Text,
            waiting
        );
        search.Dispose();
        first.Dispose();
        second.Dispose();
        var code = await terminal.WaitForExit();
        using var state = terminal.Snapshot();
        var calls = RecordingEditor.Read(context.Fixture);
        context.Check(
            "Drain overlapping work without dispatch",
            "Once the stalls release, Serara exits successfully without launching either file",
            code == 0 && !state.InAlternateScreen && calls.Length == 0,
            $"Exit {code}, alternate screen {state.InAlternateScreen}, dispatches {calls.Length}."
        );
    }

    private static async Task VerifySafeExit(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await terminal.WaitForText("New search");
        await terminal.Key(Hex1bKey.F10);
        var confirmation = await terminal.WaitForText("Exit Serara");
        context.Check(
            "Explicit shutdown choices",
            "Stay and Exit are available",
            confirmation.Text.Contains("Stay", StringComparison.Ordinal)
                && confirmation
                    .Text.Split('\n')
                    .Any(line =>
                        line.Contains("Stay", StringComparison.Ordinal)
                        && line.Contains("Exit", StringComparison.Ordinal)
                    ),
            confirmation.Text,
            confirmation
        );
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("New search");
        await terminal.Key(Hex1bKey.C, Hex1bModifiers.Control);
        await terminal.WaitForText("Exit Serara");
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("New search");
        await context.ExitCleanly();
    }

    private static async Task VerifyCancelAuthenticationAndExit(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await terminal.WaitForText("Authentication required");
        await terminal.Key(Hex1bKey.F10);
        var confirm = await terminal.WaitForText("Cancel work and exit");
        context.Check(
            "Count the outstanding credential prompt",
            "One authentication request and zero searches and directory loads",
            confirm.Text.Contains(
                "Searches 0 · Directory loads 0 · Authentication 1",
                StringComparison.Ordinal
            ),
            confirm.Text,
            confirm
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("Authentication required");
        await context.ExitCleanly();
    }

    private static async Task VerifyResize(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await terminal.WaitForText("New search");
        await terminal.Key(Hex1bKey.N, Hex1bModifiers.Alt);
        await terminal.WaitForText("Start search");
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("Atlas");
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("2 selected");

        foreach (var (width, height) in new[] { (160, 45), (120, 35), (100, 30), (80, 24) })
        {
            terminal.Resize(width, height);
            var form = await terminal.WaitFor($"{width} × {height} form", screen =>
                screen.Contains("Atlas", StringComparison.Ordinal)
                && screen.Split('\n').ElementAtOrDefault(height - 2)?.Trim() == "Ready"
                && terminal.Snapshot().Width == width
                && terminal.Snapshot().Height == height
            );
            context.Check(
                $"{width} × {height}",
                "Workspace navigation, draft choice, Help and Quit remain visible",
                form.Text.Contains("Explorer", StringComparison.Ordinal)
                    && form.Text.Contains("Alt+H Help", StringComparison.Ordinal)
                    && form.Text.Contains("F10 Quit", StringComparison.Ordinal),
                form.Text,
                form
            );
        }

        terminal.Resize(45, 12);
        await terminal.WaitForText("Resize to at least");
        terminal.Resize(80, 24);
        var recovered = await terminal.WaitForText("2 selected");
        context.Check(
            "Recover from undersized terminal",
            "Atlas and its two selected servers survive",
            recovered.Text.Contains("Atlas", StringComparison.Ordinal),
            recovered.Text,
            recovered
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("New search");
        foreach (var (width, height) in new[] { (160, 45), (120, 35), (100, 30), (80, 24) })
        {
            terminal.Resize(width, height);
            await terminal.WaitFor($"{width} × {height} landing", screen =>
                screen.Contains("New search", StringComparison.Ordinal)
                && screen.Split('\n').Length == height
                && screen.Split('\n')[0].Length == width
            );
            await terminal.Key(Hex1bKey.N, Hex1bModifiers.Alt);
            await terminal.WaitForText("Application");
            for (var field = 0; field < 7; field++)
            {
                await terminal.Key(Hex1bKey.Tab);
            }
            await terminal.WaitForText("Start search");
            await terminal.Key(Hex1bKey.Enter);
            var invalid = await terminal.WaitForText("An application must be selected");
            context.Check(
                $"Reach form submit at {width} × {height}",
                "Tab reaches Start search and Enter submits the draft, revealing the application error",
                invalid.Width == width && invalid.Height == height,
                invalid.Text,
                invalid
            );
            await terminal.Key(Hex1bKey.H, Hex1bModifiers.Alt);
            await terminal.WaitForText("Keyboard shortcuts");
            await terminal.Key(Hex1bKey.Escape);
            await terminal.WaitForText("An application must be selected");
            await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
            await terminal.WaitForText("Explorer · Choose application");
            await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
            var returned = await terminal.WaitForText("An application must be selected");
            context.Check(
                $"Reach Help and workspace actions at {width} × {height}",
                "Help opens and dismisses, and switching away and back restores the validation error",
                returned.Width == width && returned.Height == height,
                returned.Text,
                returned
            );
            await terminal.Key(Hex1bKey.Escape);
            await terminal.WaitForText("New search");
        }
        await context.ExitCleanly();
    }
}

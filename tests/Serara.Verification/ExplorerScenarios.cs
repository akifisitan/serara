using Hex1b.Input;

namespace Serara.Verification;

internal static class ExplorerScenarios
{
    public static Scenario Escape { get; } =
        new("EXP-001", "Escape closes Explorer details", "full", Run);
    public static Scenario RefreshRecovery { get; } =
        new(
            "EXP-002",
            "Explorer preserves a failed listing and recovers on retry",
            "full",
            Recover
        );

    public static Scenario AdaptiveDetails { get; } =
        new("EXP-003", "Long-path details at expanded and compact widths", "full", VerifyAdaptive);
    public static Scenario DirectoryNavigation { get; } =
        new(
            "EXP-004",
            "Explorer keeps directory state and backs out one step at a time",
            "full",
            VerifyDirectoryNavigation,
            ActivityScenarios.Prepare
        );
    public static Scenario DirectoryViewport { get; } =
        new(
            "EXP-005",
            "Restore the Explorer viewport within its provider root",
            "full",
            VerifyViewport
        );

    private static async Task VerifyViewport(ScenarioContext context)
    {
        var terminal = context.Terminal;
        var root = Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot);
        var child = Path.Combine(root, "service logs");
        for (var index = 0; index < 80; index++)
        {
            await File.WriteAllTextAsync(Path.Combine(child, $"viewport-{index:D2}.log"), "");
        }
        await File.WriteAllTextAsync(Path.Combine(root, "..", "outside-root.log"), "");
        await terminal.WaitForText("New search");
        await terminal.Key(Hex1bKey.LeftArrow, Hex1bModifiers.Alt);
        var empty = await terminal.WaitFor(
            "empty Activity selected by previous workspace",
            screen =>
                screen.Contains("› Activity", StringComparison.Ordinal)
                && screen.Contains("Open files from Search or Explorer", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.RightArrow, Hex1bModifiers.Alt);
        var landing = await terminal.WaitFor("Search selected by next workspace", screen =>
            screen.Contains("› Search", StringComparison.Ordinal)
            && screen.Contains("> New search", StringComparison.Ordinal)
        );
        context.Check(
            "Workspace cycling and empty Activity hints",
            "Cycling wraps from Search to Activity and back, with only Help and Quit in the empty Activity footer",
            empty.Text.Split('\n')[^1].Trim() == "Alt+H Help   F10 Quit"
                && landing.Text.Contains("Alt+N New search", StringComparison.Ordinal),
            empty.Text,
            empty
        );
        var listing = await OpenLive(context);
        await terminal.Type("service logs");
        var filtered = await terminal.WaitForText("1 of 4");
        context.Check(
            "Provider root excludes its parent",
            "The parent directory's fixture file is excluded and the root has no parent row even when filtered",
            filtered.Text.Contains("›  Live  ›  .", StringComparison.Ordinal)
                && listing.Text.Contains("4 of 4", StringComparison.Ordinal)
                && !listing.Text.Contains("outside-root.log", StringComparison.Ordinal)
                && !filtered
                    .Text.Split('\n')
                    .Any(line =>
                        line.Contains("..", StringComparison.Ordinal)
                        && line.Contains("Directory", StringComparison.Ordinal)
                    ),
            filtered.Text,
            filtered
        );
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("viewport-00.log");
        for (var page = 0; page < 3; page++)
        {
            await terminal.Key(Hex1bKey.PageDown);
        }
        var scrolled = await terminal.WaitForText("viewport-79.log");
        var visibleRows = scrolled
            .Text.Split('\n')
            .Where(line => line.Contains("viewport-", StringComparison.Ordinal))
            .ToArray();
        var selectedRow = scrolled
            .Text.Split('\n')
            .Single(line => line.Contains("› [ ]", StringComparison.Ordinal))
            .Trim();
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("›  Live  ›  .");
        await terminal.Key(Hex1bKey.Enter);
        var restored = await terminal.WaitForText("viewport-79.log");
        var tableTop = restored.Text.Split('\n').Single(line => line.StartsWith('┌')).TrimEnd();
        context.Check(
            "Explorer table fills the terminal width",
            "The table border spans all columns of the expanded terminal",
            tableTop.Length == restored.Width,
            $"Table width {tableTop.Length}, terminal width {restored.Width}",
            restored
        );
        context.Check(
            "Restore a scrolled directory viewport",
            "Reentering the child shows the same viewport rows and highlights the final file",
            selectedRow.Contains("viewport-79.log", StringComparison.Ordinal)
                && restored.Text.Contains(selectedRow, StringComparison.Ordinal)
                && !restored.Text.Contains("viewport-00.log", StringComparison.Ordinal)
                && visibleRows.SequenceEqual(
                    restored
                        .Text.Split('\n')
                        .Where(line => line.Contains("viewport-", StringComparison.Ordinal))
                ),
            restored.Text,
            restored
        );
        await context.ExitCleanly();
    }

    private static async Task VerifyDirectoryNavigation(ScenarioContext context)
    {
        await OpenLive(context);
        var terminal = context.Terminal;
        await terminal.Type(@"logs\Atlas");
        var pathMiss = await terminal.WaitForText("0 of 4");
        context.Check(
            "Explorer filter excludes parent path matches",
            "The actual parent path segment logs\\Atlas matches no file or directory name",
            pathMiss.Text.Contains(@"Filter  logs\Atlas", StringComparison.Ordinal),
            pathMiss.Text,
            pathMiss
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("4 of 4");
        await terminal.Key(Hex1bKey.A, Hex1bModifiers.Alt);
        var selected = await terminal.WaitForText("3 selected");
        context.Check(
            "Bulk selection skips directories",
            "The three files are selected and service logs carries no selection marker",
            selected
                .Text.Split('\n')
                .Any(line =>
                    line.Contains("service logs", StringComparison.Ordinal)
                    && line.Contains("Directory", StringComparison.Ordinal)
                    && !line.Contains("[x]", StringComparison.Ordinal)
                ),
            selected.Text,
            selected
        );
        await terminal.Type("service logs");
        await terminal.WaitFor(
            "the directory is highlighted and all three files are hidden",
            screen =>
                screen.Contains("1 of 4", StringComparison.Ordinal)
                && screen.Contains("3 selected   ·   3 hidden", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.Enter);
        var child = await terminal.WaitForText("›  Live  ›  service logs");
        await terminal.WaitForText("empty.log");
        context.Check(
            "Directory activation takes precedence over selected files",
            "Enter navigates to the child and dispatches no selected file",
            RecordingEditor.Read(context.Fixture).Length == 0,
            child.Text,
            child
        );

        await terminal.Type("no-such-entry");
        var parent = await terminal.WaitFor("only the parent entry stays visible", screen =>
            screen.Contains("1 of 3", StringComparison.Ordinal)
            && screen
                .Split('\n')
                .Any(line =>
                    line.Contains("..", StringComparison.Ordinal)
                    && line.Contains("Directory", StringComparison.Ordinal)
                )
        );
        context.Check(
            "Parent remains available through a filter",
            "A filter that matches neither file leaves the parent row available",
            true,
            parent.Text,
            parent
        );
        await terminal.Key(Hex1bKey.Enter);
        var root = await terminal.WaitFor("the preserved root directory and selection", screen =>
            screen.Contains("›  Live  ›  .", StringComparison.Ordinal)
            && screen.Contains("service logs", StringComparison.Ordinal)
            && screen.Contains("3 selected   ·   3 hidden", StringComparison.Ordinal)
        );
        context.Check(
            "Restore parent filter and selected files",
            "The root restores its directory filter and all three selected files",
            root.Text.Contains("1 of 4", StringComparison.Ordinal),
            root.Text,
            root
        );
        await terminal.Key(Hex1bKey.Enter);
        var restored = await terminal.WaitForText("no-such-entry");
        context.Check(
            "Restore child filter after reentry",
            "The child retains the filter and its lone visible parent entry",
            restored.Text.Contains("1 of 3", StringComparison.Ordinal),
            restored.Text,
            restored
        );

        await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
        await terminal.WaitForText("New search");
        var childPath = Path.Combine(
            context.Fixture.DirectoryPath,
            Fixture.LiveRoot,
            "service logs"
        );
        await File.WriteAllTextAsync(Path.Combine(childPath, "added-while-away.log"), "fixture");
        await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
        await terminal.WaitForText("no-such-entry");
        await terminal.Key(Hex1bKey.D, Hex1bModifiers.Alt);
        await terminal.WaitForText("File path");
        await terminal.Key(Hex1bKey.H, Hex1bModifiers.Alt);
        await terminal.WaitForText("Keyboard shortcuts");
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitFor("details after Help closes", screen =>
            screen.Contains("File path", StringComparison.Ordinal)
            && !screen.Contains("Keyboard shortcuts", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitFor("filter after details close", screen =>
            screen.Contains("no-such-entry", StringComparison.Ordinal)
            && !screen.Contains("File path", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.Escape);
        var unchanged = await terminal.WaitForText("3 of 3");
        context.Check(
            "Switching back does not refresh the directory",
            "Clearing the filter reveals the original child listing without the newly added file",
            unchanged.Text.Contains("empty.log", StringComparison.Ordinal)
                && !unchanged.Text.Contains("added-while-away.log", StringComparison.Ordinal),
            unchanged.Text,
            unchanged
        );
        await terminal.Key(Hex1bKey.R, Hex1bModifiers.Alt);
        await terminal.WaitForText("added-while-away.log");
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("3 selected   ·   3 hidden");
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("4 of 4");
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitFor("source picker after leaving the provider root", IsSourceSelection);
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("Choose server");
        await terminal.Key(Hex1bKey.Escape);
        var application = await terminal.WaitForText("Explorer · Choose application");
        context.Check(
            "Escape dismisses Help, details and filter before leaving the provider",
            "Escape ascends through child, root, source and server to the Explorer application picker",
            application.Text.Contains("Atlas", StringComparison.Ordinal),
            application.Text,
            application
        );
        await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
        await terminal.WaitForText("New search");
        await context.ExitCleanly();
    }

    private static async Task VerifyAdaptive(ScenarioContext context)
    {
        var name = "prefix-" + new string('a', 90) + "-billing-2025.log";
        var longFile = Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot, name);
        await File.WriteAllTextAsync(longFile, "compact listing");
        await OpenLive(context);
        var terminal = context.Terminal;
        terminal.Resize(80, 24);
        var compact = await terminal.WaitFor("compact Explorer listing", screen =>
            screen.Split('\n')[0].Length == 80
            && screen.Contains("prefix-", StringComparison.Ordinal)
            && screen.Contains("F10 Quit", StringComparison.Ordinal)
        );
        context.Check(
            "Compact Explorer filename retains its suffix",
            "The listing shows prefix-, -billing-2025.log and whole Help and exit hints",
            HasPath(compact.Text, "-billing-2025.log", 80)
                && compact.Text.Contains("Alt+H Help", StringComparison.Ordinal)
                && compact.Text.Contains("F10 Quit", StringComparison.Ordinal),
            compact.Text,
            compact
        );
        var path = Path.Combine(
            context.Fixture.DirectoryPath,
            Fixture.LiveRoot,
            Fixture.FirstEntry
        );
        await terminal.Key(Hex1bKey.D, Hex1bModifiers.Alt);
        foreach (var (width, height) in new[] { (160, 45), (120, 35), (100, 30), (80, 24) })
        {
            terminal.Resize(width, height);
            var frame = await terminal.WaitFor($"full detail path at {width} columns", screen =>
                HasPath(screen, path, width)
                && screen.Contains("Alt+H Help", StringComparison.Ordinal)
            );
            context.Check(
                $"Long path at {width} columns",
                "File details preserve every path segment and Help remains visible",
                true,
                path,
                frame
            );
        }
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("Esc parent");
        await context.ExitCleanly();
    }

    private static bool HasPath(string screen, string path, int width)
    {
        var lines = screen.Split('\n');
        return lines[0].Length == width
            && string.Concat(lines.Select(line => line.Trim()))
                .Contains(path, StringComparison.Ordinal);
    }

    internal static async Task<Frame> OpenLive(
        ScenarioContext context,
        bool fromSearchLanding = true
    )
    {
        var terminal = context.Terminal;
        if (fromSearchLanding)
        {
            await terminal.WaitForText("New search");
        }
        await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
        await terminal.WaitForText("Explorer · Choose application");
        var applications = await terminal.WaitForText("Atlas");
        context.Check("Choose application", "Atlas is offered", true, "Atlas", applications);
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("Choose server");
        var servers = await terminal.WaitForText("alpha-01");
        context.Check("Choose server", "alpha-01 is offered for Atlas", true, "alpha-01", servers);
        await terminal.Key(Hex1bKey.Enter);
        var source = await terminal.WaitForText("Archive");
        context.Check(
            "Choose source",
            "Live and Archive are offered for Atlas / alpha-01",
            source.Text.Contains("Live", StringComparison.Ordinal)
                && source.Text.Contains("alpha-01", StringComparison.Ordinal),
            "Source selection",
            source
        );
        await terminal.Key(Hex1bKey.Enter);
        var directory = await terminal.WaitForText("Esc parent");
        var listing = await terminal.WaitForText(Fixture.FirstEntry);
        context.Check(
            "Open Live",
            "Live directory lists 00-focus.log",
            directory.Text.Contains("›  Live", StringComparison.Ordinal),
            "Directory listing",
            listing
        );
        return listing;
    }

    private static async Task Recover(ScenarioContext context)
    {
        await RecoverListing(context);
        await context.ExitCleanly();
    }

    internal static async Task RecoverListing(ScenarioContext context)
    {
        await OpenLive(context);
        var terminal = context.Terminal;
        var directory = Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot);
        var moved = directory + "-unavailable";
        Directory.Move(directory, moved);
        try
        {
            await terminal.Key(Hex1bKey.R, Hex1bModifiers.Alt);
            var stale = await terminal.WaitForText("Stale listing");
            context.Check(
                "Failed refresh",
                "The stale directory shows the last listing and reports the error",
                stale.Text.Contains(Fixture.FirstEntry, StringComparison.Ordinal)
                    && stale.Text.Contains("Could not load", StringComparison.Ordinal),
                stale
                    .Text.Split('\n')
                    .First(line => line.Contains("Stale listing", StringComparison.Ordinal))
                    .Trim(),
                stale
            );
        }
        finally
        {
            Directory.Move(moved, directory);
        }
        const string recovered = "02-recovered.log";
        await File.WriteAllTextAsync(Path.Combine(directory, recovered), "recovered");
        await terminal.Key(Hex1bKey.R, Hex1bModifiers.Alt);
        var refreshed = await terminal.WaitForText(recovered);
        context.Check(
            "Retry refresh",
            "The recovered listing contains the new file and clears the stale status",
            !refreshed.Text.Contains("Stale listing", StringComparison.Ordinal),
            refreshed.Text.Contains("Stale listing", StringComparison.Ordinal)
                ? "Still stale"
                : recovered,
            refreshed
        );
    }

    private static async Task Run(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await OpenLive(context);
        await terminal.Key(Hex1bKey.D, Hex1bModifiers.Alt);
        var directoryPath = Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot);
        var detailPath = Path.Combine(directoryPath, Fixture.FirstEntry);
        var details = await terminal.WaitFor("the selected file path in Explorer details", screen =>
            screen.Contains("File path", StringComparison.Ordinal)
            && string.Concat(screen.Split('\n').Select(line => line.Trim()))
                .Contains(detailPath, StringComparison.Ordinal)
        );
        context.Check(
            "Open details",
            "Selected file path appears in Explorer details",
            true,
            detailPath,
            details
        );
        await terminal.Key(Hex1bKey.Escape);
        var after = await terminal.WaitFor(
            "details to close or source selection to appear",
            screen =>
                !screen.Contains("File path", StringComparison.Ordinal)
                && (
                    screen.Contains("Esc parent", StringComparison.Ordinal)
                    || IsSourceSelection(screen)
                )
        );
        var stayed =
            after.Text.Contains("Esc parent", StringComparison.Ordinal)
            && after.Text.Contains(Fixture.FirstEntry, StringComparison.Ordinal);
        context.Check(
            "Escape with details open",
            "Details close and the Live directory stays open",
            stayed,
            stayed
                ? "Live directory with details closed"
                : "Returned to Live / Archive source selection",
            after
        );
        await context.ExitCleanly();
    }

    private static bool IsSourceSelection(string screen)
    {
        var lines = screen.Split('\n').Select(line => line.Trim()).ToArray();
        return lines.Contains("Live", StringComparer.Ordinal)
            && lines.Contains("Archive", StringComparer.Ordinal);
    }
}

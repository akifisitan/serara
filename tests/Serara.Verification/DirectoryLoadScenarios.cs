using Hex1b.Input;

namespace Serara.Verification;

internal static class DirectoryLoadScenarios
{
    public static Scenario Controlled { get; } =
        new(
            "EXP-006",
            "Directory load contract in the application terminal",
            "full",
            Verify,
            DirectoryContract: true
        );

    private static async Task Verify(ScenarioContext context)
    {
        var terminal = context.Terminal;
        var workspace = context.Fixture.DirectoryPath;
        var root = Path.Combine(workspace, Fixture.LiveRoot);
        string Marker(string name) => Path.Combine(workspace, "directory." + name);
        bool ShowsDestination(string screen)
        {
            var remaining = $"Loading {root}…";
            foreach (
                var line in screen
                    .Split('\n')
                    .SkipWhile(line => !line.StartsWith("Loading ", StringComparison.Ordinal))
            )
            {
                var fragment = line.Trim();
                if (
                    fragment.Length == 0
                    || !remaining.StartsWith(fragment, StringComparison.Ordinal)
                )
                {
                    return false;
                }
                remaining = remaining[fragment.Length..].TrimStart(' ');
                if (remaining.Length == 0)
                {
                    return true;
                }
            }
            return false;
        }

        async Task<Frame> Hold()
        {
            foreach (var name in new[] { "entered", "release", "cancelled" })
            {
                File.Delete(Marker(name));
            }
            await File.WriteAllTextAsync(Marker("hold"), "");
            await terminal.Key(Hex1bKey.R, Hex1bModifiers.Alt);
            var frame = await terminal.WaitFor("enumeration paused after yielding a row", screen =>
                File.Exists(Marker("entered"))
                && screen.Contains("Loading ", StringComparison.Ordinal)
                && screen.Contains("Alt+J Cancel operation", StringComparison.Ordinal)
            );
            var entered = await File.ReadAllTextAsync(Marker("entered"));
            if (entered != root)
            {
                throw new InvalidDataException(
                    $"The paused enumerator received {entered} instead of {root}."
                );
            }
            return frame;
        }

        await ExplorerScenarios.OpenLive(context);
        await terminal.Type("focus");
        await terminal.WaitForText("1 of 4");
        await terminal.Key(Hex1bKey.A, Hex1bModifiers.Alt);
        await terminal.WaitForText("1 selected");
        await terminal.Key(Hex1bKey.D, Hex1bModifiers.Alt);
        var held = await Hold();
        File.Copy(
            Marker("entered"),
            Path.Combine(context.EvidenceDirectory, "enumeration-entered.txt")
        );
        context.Check(
            "Loading retains the listing and shows its destination",
            "The old file, destination and cancellation hint remain visible and Refresh is unavailable",
            ShowsDestination(held.Text)
                && held.Text.Contains(Fixture.FirstEntry, StringComparison.Ordinal)
                && !held.Text.Contains("Alt+R Refresh directory", StringComparison.Ordinal),
            held.Text,
            held
        );
        await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
        await terminal.WaitForText("> New search");
        await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
        var returned = await terminal.WaitFor(
            "the same paused load after visiting Search",
            screen =>
                screen.Contains("› Explorer", StringComparison.Ordinal)
                && ShowsDestination(screen)
                && screen.Contains("Alt+J Cancel operation", StringComparison.Ordinal)
        );
        context.Check(
            "Returning during the same load preserves Explorer state",
            "The load is still paused at the same destination, with its filter, selected file and details preserved",
            returned.Text.Contains("Filter  focus", StringComparison.Ordinal)
                && returned.Text.Contains("1 selected", StringComparison.Ordinal)
                && returned.Text.Contains("File path", StringComparison.Ordinal),
            returned.Text,
            returned
        );
        await terminal.Key(Hex1bKey.Escape);
        var cancelled = await terminal.WaitFor(
            "cancelled enumeration with details still open",
            screen =>
                File.Exists(Marker("cancelled"))
                && screen.Contains("File path", StringComparison.Ordinal)
                && !screen.Contains("Alt+J Cancel operation", StringComparison.Ordinal)
        );
        context.Check(
            "Escape cancels enumeration before closing details",
            "The enumerator observes cancellation for the displayed directory, and the old listing and details survive",
            await File.ReadAllTextAsync(Marker("cancelled")) == root
                && cancelled.Text.Contains(Fixture.FirstEntry, StringComparison.Ordinal),
            cancelled.Text,
            cancelled
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("Esc parent");
        await Hold();
        await terminal.Key(Hex1bKey.H, Hex1bModifiers.Alt);
        var help = await terminal.WaitForText("Cancel directory load");
        context.Check(
            "Explorer loading Help lists only available commands",
            "The load advertises Alt+J, Details and navigation, with no Refresh or New search",
            help.Text.Contains("Alt+J", StringComparison.Ordinal)
                && help.Text.Contains("Toggle the details pane", StringComparison.Ordinal)
                && help.Text.Contains("Switch to Search", StringComparison.Ordinal)
                && !help.Text.Contains("Refresh directory", StringComparison.Ordinal)
                && !help.Text.Contains("Start a new search", StringComparison.Ordinal),
            help.Text,
            help
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitFor("Explorer load after Help closes", screen =>
            screen.Contains("Alt+J Cancel operation", StringComparison.Ordinal)
            && !screen.Contains("Keyboard shortcuts", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.J, Hex1bModifiers.Alt);
        var idle = await terminal.WaitFor("directory cancellation by its shortcut", screen =>
            File.Exists(Marker("cancelled"))
            && screen.Contains("Alt+R Refresh directory", StringComparison.Ordinal)
            && !screen.Contains("Alt+J Cancel operation", StringComparison.Ordinal)
        );
        context.Check(
            "Explorer shortcut cancels the load and restores idle commands",
            "Alt+J signals the enumerator and the listing again advertises Details and Refresh",
            await File.ReadAllTextAsync(Marker("cancelled")) == root
                && idle.Text.Contains("Alt+D Details", StringComparison.Ordinal),
            idle.Text,
            idle
        );

        foreach (
            var (release, status) in new[]
            {
                ("ok", "Directory loaded"),
                ("fail", "Directory load failed"),
            }
        )
        {
            await Hold();
            await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
            var background = await terminal.WaitFor(
                "Search while enumeration remains paused",
                screen =>
                    screen.Contains("› Search", StringComparison.Ordinal)
                    && screen.Contains("> New search", StringComparison.Ordinal)
                    && !screen.Contains("Esc parent", StringComparison.Ordinal)
            );
            context.Check(
                $"Directory progress stays visible in Search before {release}",
                "Search retains focus, with Explorer marked and the status showing directory activity without a percentage",
                background.Text.Contains("Explorer •", StringComparison.Ordinal)
                    && background
                        .Text.Split('\n')[^2]
                        .Contains("Loading directory", StringComparison.Ordinal)
                    && !background.Text.Split('\n')[^2].Contains('%'),
                background.Text,
                background
            );
            await File.WriteAllTextAsync(Marker("release"), release);
            var finished = await terminal.WaitForText(status);
            await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
            var unvisited = await terminal.WaitForText("› Activity");
            var persisted = await terminal.WaitFor(
                "the notification to expire without clearing Explorer's marker",
                screen =>
                    !screen.Contains(status, StringComparison.Ordinal)
                    && screen.Contains("Explorer •", StringComparison.Ordinal)
            );
            await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
            var visited = await terminal.WaitForText("Esc parent");
            await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
            var cleared = await terminal.WaitForText("› Activity");
            context.Check(
                $"Explorer unread indicator persists until visited after {release}",
                "Completion leaves Search focused and keeps Explorer marked until Explorer is visited",
                finished.Text.Contains("› Search", StringComparison.Ordinal)
                    && unvisited.Text.Contains("Explorer •", StringComparison.Ordinal)
                    && persisted.Text.Contains("Explorer •", StringComparison.Ordinal)
                    && visited.Text.Contains("Stale listing", StringComparison.Ordinal)
                        == (release == "fail")
                    && !cleared.Text.Contains("Explorer •", StringComparison.Ordinal),
                persisted.Text,
                persisted
            );
            await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
            await terminal.WaitForText("Esc parent");
        }

        await Hold();
        await terminal.Key(Hex1bKey.F10);
        var exit = await terminal.WaitForText("Cancel work and exit");
        context.Check(
            "Shutdown reports its outstanding directory load",
            "The exit confirmation shows exactly one load, with no search or authentication",
            exit.Text.Contains(
                "Searches 0 · Directory loads 1 · Authentication 0",
                StringComparison.Ordinal
            ),
            exit.Text,
            exit
        );
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
        var code = await terminal.WaitForExit();
        context.Check(
            "Shutdown cancels the outstanding directory enumeration",
            "The enumerator observes cancellation for the displayed directory before exit code 0",
            code == 0
                && File.Exists(Marker("cancelled"))
                && await File.ReadAllTextAsync(Marker("cancelled")) == root,
            $"Exit {code}, cancellation marker present {File.Exists(Marker("cancelled"))}."
        );
        File.Copy(
            Marker("cancelled"),
            Path.Combine(context.EvidenceDirectory, "enumeration-cancelled.txt")
        );
    }
}

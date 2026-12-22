using System.Text.Json.Nodes;
using Hex1b.Input;

namespace Serara.Verification;

internal static class StableInputScenarios
{
    private static readonly (int Width, int Height)[] Sizes = [(230, 50), (100, 30), (80, 24)];
    private const string FormTitle = "Windows server logs";
    private const string ExplorerTitle = "Explorer · Choose application";
    private const string PatternError = "Search pattern must be at least 6 characters";

    public static Scenario Form { get; } =
        new("FRM-011", "Search form position stays fixed during correction", "full", VerifyForm);

    public static Scenario Picker { get; } =
        new(
            "FRM-012",
            "Explorer filter keeps editing when matches return",
            "full",
            VerifyPicker,
            Prepare: AddPickerChoices
        );

    public static Scenario PickerLayouts { get; } =
        new(
            "FRM-013",
            "Search and Explorer picker layouts stay fixed",
            "full",
            VerifyPickerLayouts,
            Prepare: AddPickerChoices
        );

    private static async Task VerifyForm(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await terminal.WaitForText("New search");
        foreach (var (width, height) in Sizes)
        {
            await Resize(terminal, width, height);
            await terminal.Key(Hex1bKey.N, Hex1bModifiers.Alt);
            await terminal.WaitForText("Application   Choose...");
            if (width == 80)
            {
                await terminal.Key(Hex1bKey.UpArrow);
                await terminal.Key(Hex1bKey.Tab, Hex1bModifiers.Shift);
            }
            await terminal.Key(Hex1bKey.Enter);
            await terminal.WaitForText("› Atlas");
            await terminal.Key(Hex1bKey.Enter);
            var before = await terminal.WaitForText("2 selected");
            for (var field = 0; field < 6; field++)
            {
                await terminal.Key(Hex1bKey.Tab);
            }
            await terminal.Type("short");
            var editing = await terminal.WaitFor("short pattern in its input", screen =>
                HasLine(screen, "short")
            );
            await terminal.Key(Hex1bKey.Tab);
            var invalid = await terminal.WaitForText(PatternError);
            if (width == 230)
            {
                context.Check(
                    "Pattern error appears without shifting the form",
                    "The title has the same coordinates before and after the error appears",
                    Position(editing, FormTitle) == Position(invalid, FormTitle),
                    $"Title at {Position(editing, FormTitle)} before the error and {Position(invalid, FormTitle)} during it.",
                    invalid
                );
            }
            await terminal.Key(Hex1bKey.Tab, Hex1bModifiers.Shift);
            await terminal.WaitForText("› Pattern");
            await terminal.Key(Hex1bKey.End);
            await terminal.Type("er");
            var corrected = await terminal.WaitFor("corrected pattern without an error", screen =>
                HasLine(screen, "shorter")
                && !screen.Contains(PatternError, StringComparison.Ordinal)
            );
            var expected = ((width - 68) / 2, 4);
            var positions = new[] { before, editing, invalid, corrected }
                .Select(frame => Position(frame, FormTitle))
                .ToArray();
            context.Check(
                $"Pattern error keeps form coordinates at {width} × {height}",
                $"The title stays at {expected}. The error appears on blur and clears as the pattern is corrected.",
                positions.All(position => position == expected)
                    && editing.Text.Contains("At least 6 characters", StringComparison.Ordinal)
                    && !editing.Text.Contains(PatternError, StringComparison.Ordinal)
                    && invalid.Text.Contains("! " + PatternError, StringComparison.Ordinal)
                    && Position(invalid, PatternError).Row > Position(invalid, "short").Row,
                $"Title coordinates {string.Join(", ", positions)}.",
                corrected
            );
            if (width == 80)
            {
                await terminal.Key(Hex1bKey.DownArrow);
                await terminal.WaitForText("›  Start search");
                await terminal.Key(Hex1bKey.DownArrow);
                await terminal.Key(Hex1bKey.UpArrow);
                var navigation = await terminal.WaitForText("› Pattern");
                context.Check(
                    "Arrow navigation stops at both form ends",
                    "Up and Shift+Tab keep Application focused at the start, and Down keeps Start search focused at the end",
                    navigation.Text.Contains("shorter", StringComparison.Ordinal),
                    "Enter opened the application picker at the first field. Up returned from Start search to Pattern after Down at the last field.",
                    navigation
                );
                await terminal.Key(Hex1bKey.H, Hex1bModifiers.Alt);
                var help = await terminal.WaitForText("Up/Down moves between fields");
                context.Check(
                    "Explain form navigation in contextual Help",
                    "The keyboard guide includes field movement and Ctrl+Enter",
                    help.Text.Contains("Ctrl+Enter submits", StringComparison.Ordinal),
                    help.Text,
                    help
                );
                await terminal.Key(Hex1bKey.Escape);
                await terminal.WaitForText("› Pattern");
            }
            await terminal.Key(Hex1bKey.Escape);
            await terminal.WaitForText("New search");
        }
        await context.ExitCleanly();
    }

    private static async Task VerifyPicker(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await terminal.WaitForText("New search");
        await Resize(terminal, 100, 30);
        await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
        await terminal.WaitForText(ExplorerTitle);
        const string invalid = "dedwakjdhakwjdkjh";
        await terminal.Type(invalid);
        await terminal.WaitForText("No matches.");
        await terminal.Backspaces(invalid.Length - 2);
        await terminal.WaitFor("de with the returning application", screen =>
            HasLine(screen, "de") && screen.Contains("Local debug app", StringComparison.Ordinal)
        );
        await terminal.Backspaces(2);
        await terminal.Type("Bore");
        var filtered = await terminal.WaitFor("Bore in the filter", screen =>
            HasLine(screen, "Bore")
        );
        context.Check(
            "Backspace clears the filter through returning matches",
            "The filter contains Bore and Boreal is the only match",
            filtered.Text.Contains("Boreal", StringComparison.Ordinal)
                && !filtered.Text.Contains("Atlas", StringComparison.Ordinal)
                && !filtered.Text.Contains("Local debug app", StringComparison.Ordinal),
            filtered.Text,
            filtered
        );
        await context.ExitCleanly();
    }

    private static async Task VerifyPickerLayouts(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await terminal.WaitForText("New search");
        foreach (var (width, height) in Sizes)
        {
            await Resize(terminal, width, height);

            await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
            await terminal.WaitForText("› Atlas");
            await terminal.Key(Hex1bKey.UpArrow);
            await terminal.WaitForText("› Cobalt Workload 14");
            await terminal.Key(Hex1bKey.DownArrow);
            await terminal.WaitForText("› Atlas");
            await CheckPicker(ExplorerTitle, 17, "tla", "› Atlas", "Enter Choose");
            await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
            await terminal.WaitForText("New search");
            await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
            await terminal.WaitFor("the restored Explorer filter", screen =>
                HasLine(screen, "tla")
            );
            await terminal.Key(Hex1bKey.Enter);
            await CheckPicker("Choose server", 14, "alpha-02", "› alpha-02", "Enter Choose");
            await terminal.Key(Hex1bKey.Enter);
            await terminal.WaitForText("Atlas  ›  alpha-02");
            await terminal.Key(Hex1bKey.Escape);
            await terminal.WaitForText("Choose server");
            await terminal.Key(Hex1bKey.Escape);
            await terminal.WaitForText(ExplorerTitle);

            await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
            await terminal.WaitForText("New search");
            await terminal.Key(Hex1bKey.N, Hex1bModifiers.Alt);
            await terminal.WaitForText("›  Application");
            await terminal.Key(Hex1bKey.Enter);
            await CheckPicker("Choose application", 17, "Atlas", "› Atlas", "Enter Choose");
            await terminal.Key(Hex1bKey.Enter);
            await terminal.WaitForText("14 selected");
            await terminal.Key(Hex1bKey.DownArrow);
            await terminal.WaitForText("›  Servers");
            await terminal.Key(Hex1bKey.Enter);
            await CheckPicker("Select servers", 14, "alpha-02", "› [x] alpha-02", "Enter Apply");
            await terminal.Key(Hex1bKey.Tab);
            await terminal.WaitForText("[ ] alpha-02");
            await terminal.Key(Hex1bKey.Enter);
            await terminal.WaitForText("13 selected");
            await terminal.Key(Hex1bKey.Escape);
            await terminal.WaitForText("New search");

            async Task CheckPicker(
                string title,
                int total,
                string filter,
                string highlighted,
                string guidance
            )
            {
                var many = await terminal.WaitForText($"{total} of {total} choices");
                await terminal.Type(filter);
                var one = await terminal.WaitForText($"1 of {total} choices");
                await terminal.Key(Hex1bKey.Home);
                await terminal.Type("@");
                var zero = await terminal.WaitForText("No matches.");
                await terminal.Key(Hex1bKey.Delete);
                var stillZero = await terminal.WaitForText("@" + filter[1..]);
                await terminal.Key(Hex1bKey.Escape);
                await terminal.WaitForText($"{total} of {total} choices");
                await terminal.Type(filter);
                var recovered = await terminal.WaitFor("the highlighted match", screen =>
                    screen.Contains(highlighted, StringComparison.Ordinal)
                    && HasLine(screen, filter)
                );
                using var snapshot = terminal.Snapshot();
                var (column, row) = Position(recovered, highlighted);
                var matchOffset = highlighted.IndexOf(filter, StringComparison.OrdinalIgnoreCase);
                var selectedColor = snapshot.GetCell(column, row).Foreground;
                var matchColor = snapshot.GetCell(column + matchOffset, row).Foreground;
                var countRow = Position(many, $"of {total} choices").Row;
                var expectedTitleColumn = (width - 68) / 2;
                var anchors = new[] { title, "Filter:", guidance };
                var anchored = anchors.All(anchor =>
                    Position(many, anchor) == Position(one, anchor)
                    && Position(many, anchor) == Position(zero, anchor)
                    && Position(many, anchor) == Position(recovered, anchor)
                );
                context.Check(
                    $"{title} picker keeps its layout at {width} × {height}",
                    "Title, filter, count and guidance stay in place with many, one and zero matches. Home, Delete and Escape edit the filter. The match and selected-row marker have distinct colors.",
                    anchored
                        && Position(many, "Filter:") == (expectedTitleColumn, 5)
                        && new[] { one, zero, recovered }.All(frame =>
                            Position(frame, $"of {total} choices").Row == countRow
                        )
                        && selectedColor.HasValue
                        && matchColor.HasValue
                        && !selectedColor.Value.Equals(matchColor.Value)
                        && HasLine(stillZero.Text, "@" + filter[1..])
                        && one.Text.Contains(highlighted, StringComparison.Ordinal),
                    $"Title {Position(many, title)}, filter {Position(many, "Filter:")}, help {Position(many, guidance)}.",
                    recovered
                );
            }
        }
        await context.ExitCleanly();
    }

    private static void AddPickerChoices(Fixture fixture)
    {
        var path = Path.Combine(fixture.DirectoryPath, "local-metadata.json");
        var apps = JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        var atlas = apps[0]!;
        var servers = atlas["Servers"]!.AsArray();
        for (var number = 3; number <= 14; number++)
        {
            servers.Add($"alpha-{number:00}");
        }
        AddApplication("Local debug app");
        for (var number = 1; number <= 14; number++)
        {
            AddApplication($"Cobalt Workload {number:00}");
        }
        File.WriteAllText(path, apps.ToJsonString());

        void AddApplication(string name)
        {
            var app = atlas.DeepClone();
            app["Name"] = name;
            app["LogPath"] = name;
            app["ArchiveDirectoryName"] = name;
            apps.Add(app);
        }
    }

    private static async Task Resize(TerminalSession terminal, int width, int height)
    {
        terminal.Resize(width, height);
        await terminal.WaitFor($"terminal {width} × {height}", _ =>
        {
            var frame = terminal.Capture();
            return frame.Width == width && frame.Height == height;
        });
    }

    private static bool HasLine(string screen, string text) =>
        screen.Split('\n').Any(line => line.Trim() == text);

    private static (int Column, int Row) Position(Frame frame, string label)
    {
        var lines = frame.Text.Split('\n');
        var row = Array.FindIndex(lines, line => line.Contains(label, StringComparison.Ordinal));
        return row < 0 ? (-1, -1) : (lines[row].IndexOf(label, StringComparison.Ordinal), row);
    }
}

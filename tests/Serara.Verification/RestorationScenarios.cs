using Hex1b.Input;

namespace Serara.Verification;

internal static class RestorationScenarios
{
    public static Scenario Normal { get; } =
        new(
            "LIF-006",
            "Restore the parent shell after shutdown",
            "full",
            context => Verify(context, "New search", CheckMouseOff),
            Shell: true
        );

    public static Scenario MouseEnabled { get; } =
        new(
            "LIF-014",
            "Enable mouse tracking and restore the parent shell",
            "full",
            context => Verify(context, "New search", ClickWorkspace),
            SetMouseEnabled,
            Shell: true
        );

    public static Scenario Cancelled { get; } =
        new(
            "LIF-009",
            "Restore the shell after cancelling authentication",
            "full",
            context => Verify(context, "Authentication required"),
            StartDependency: FormsScenarios.PrepareAuthentication,
            Shell: true
        );

    public static Scenario Recovered { get; } =
        new(
            "LIF-010",
            "Restore the shell after a failed directory refresh",
            "full",
            context => Verify(context, "New search", ExplorerScenarios.RecoverListing),
            Shell: true
        );

    private static void SetMouseEnabled(Fixture fixture)
    {
        var path = Path.Combine(fixture.DirectoryPath, "config.json");
        var config = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
        config["Ui"]!["MouseEnabled"] = true;
        Evidence.WriteJson(path, config);
    }

    private static Task CheckMouseOff(ScenarioContext context)
    {
        using var state = context.Terminal.Snapshot();
        context.Check(
            "Keep terminal mouse reporting disabled",
            "No mouse tracking or SGR mouse encoding while MouseEnabled is false",
            !state.MouseProtocolX10Enabled
                && !state.MouseProtocolNormalEnabled
                && !state.MouseProtocolHighlightEnabled
                && !state.MouseProtocolButtonEnabled
                && !state.MouseProtocolAnyEnabled
                && !state.MouseEncodingSgrEnabled,
            ReadState(context.Terminal)
        );
        return Task.CompletedTask;
    }

    private static async Task ClickWorkspace(ScenarioContext context)
    {
        var terminal = context.Terminal;
        var landing = terminal.Capture();
        using var state = terminal.Snapshot();
        var column = landing.Text.Split('\n')[0].IndexOf("Explorer", StringComparison.Ordinal);
        await terminal.Click(column, 0);
        var explorer = await terminal.WaitForText("Explorer · Choose application");
        context.Check(
            "Mouse reporting activates the Explorer workspace",
            "Mouse tracking and SGR encoding are enabled, and clicking Explorer switches workspace",
            state.MouseProtocolAnyEnabled && state.MouseEncodingSgrEnabled,
            explorer.Text,
            explorer
        );
    }

    private static async Task Verify(
        ScenarioContext context,
        string ready,
        Func<ScenarioContext, Task>? journey = null
    )
    {
        var terminal = context.Terminal;
        await terminal.WaitForText("Launch Serara:");
        var before = ReadState(terminal);
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText(ready);
        if (journey is not null)
        {
            await journey(context);
        }
        await terminal.Key(Hex1bKey.F10);
        await terminal.WaitForText("Exit Serara");
        await terminal.WaitFor("exit confirmation footer", text =>
            text.Split('\n')
                .Any(line =>
                    line.Contains("Stay", StringComparison.Ordinal)
                    && line.Contains("Exit", StringComparison.OrdinalIgnoreCase)
                )
        );
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
        var shell = await terminal.WaitForText("SERARA-SHELL-READY-0");
        var after = ReadState(terminal);
        context.Check(
            "Restore parent terminal modes",
            "Previous shell contents survive and cursor, styles, input and mouse modes match the parent baseline",
            shell.Text.Contains("SERARA-SHELL-BEFORE", StringComparison.Ordinal) && before == after,
            System.Text.Json.JsonSerializer.Serialize(new { Before = before, After = after }),
            shell
        );
        await terminal.Type("probe-7f31");
        await terminal.Key(Hex1bKey.Enter);
        var response = await terminal.WaitForText("SERARA-SHELL-REPLY-probe-7f31");
        context.Check(
            "Parent shell accepts input after Serara",
            "Parent echoes the supplied probe and exits with code 0",
            await terminal.WaitForExit() == 0,
            "SERARA-SHELL-REPLY-probe-7f31",
            response
        );
    }

    private static string ReadState(TerminalSession terminal)
    {
        using var snapshot = terminal.Snapshot();
        var lines = snapshot.GetScreenText().Split('\n');
        var y = Array.FindIndex(lines, line =>
            line.StartsWith("SERARA-SHELL-BEFORE", StringComparison.Ordinal)
        );
        var sample = snapshot.GetCell(0, y + 1);
        return System.Text.Json.JsonSerializer.Serialize(
            new
            {
                snapshot.InAlternateScreen,
                snapshot.CursorVisible,
                snapshot.BracketedPasteEnabled,
                snapshot.ApplicationCursorKeysEnabled,
                snapshot.ApplicationKeypadEnabled,
                snapshot.FocusEventsEnabled,
                snapshot.MouseProtocolNormalEnabled,
                snapshot.MouseProtocolButtonEnabled,
                snapshot.MouseProtocolAnyEnabled,
                snapshot.MouseEncodingSgrEnabled,
                snapshot.MouseProtocolX10Enabled,
                snapshot.MouseProtocolHighlightEnabled,
                snapshot.MouseEncodingUtf8Enabled,
                snapshot.MouseEncodingUrxvtEnabled,
                sample.Foreground,
                sample.Background,
                sample.Attributes,
            }
        );
    }
}

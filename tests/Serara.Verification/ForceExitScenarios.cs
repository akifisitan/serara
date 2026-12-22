using Hex1b.Input;

namespace Serara.Verification;

internal static class ForceExitScenarios
{
    public static Scenario Stalled { get; } =
        new("LIF-004", "Force exit with a stalled file open", "full", Verify, RequiresNtfs: true);

    private static async Task Verify(ScenarioContext context)
    {
        await ExplorerScenarios.OpenLive(context);
        var terminal = context.Terminal;
        await terminal.Type(Fixture.FirstEntry);
        await terminal.WaitForText("1 of ");
        using var oplock = new FixtureOplock(
            Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot, Fixture.FirstEntry)
        );
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitFor("a competing open waiting on the NTFS oplock", _ =>
            oplock.OpenIsWaiting
        );
        await terminal.Key(Hex1bKey.F10);
        var outstanding = await terminal.WaitForText("Cancel work and exit");
        context.Check(
            "Stalled file is outstanding",
            "The exit dialog shows one opening file",
            outstanding.Text.Contains("1 opening", StringComparison.OrdinalIgnoreCase),
            outstanding.Text,
            outstanding
        );
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
        var confirm = await terminal.WaitForText("Continue waiting");
        var waited = confirm.Milliseconds - outstanding.Milliseconds;
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitFor(
            "Continue waiting dismisses the force dialog",
            screen =>
                !screen.Contains("Continue waiting", StringComparison.Ordinal)
                && !screen.Contains("Force exit", StringComparison.Ordinal),
            TimeSpan.FromSeconds(3)
        );
        var second = await terminal.WaitFor(
            "force choice is offered again after Continue waiting",
            screen =>
                screen.Contains("Continue waiting", StringComparison.Ordinal)
                && terminal.Milliseconds - confirm.Milliseconds >= 4500
        );
        context.Check(
            "Force exit waits and defaults to continuing",
            "The five-second dialog returns after Enter keeps waiting",
            waited >= 4500 && second.Text.Contains("Force exit", StringComparison.Ordinal),
            $"First confirmation after {waited} ms; repeated after {second.Milliseconds - confirm.Milliseconds} ms",
            second
        );
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
        var code = await terminal.WaitForExit();
        using var state = terminal.Snapshot();
        context.Check(
            "Force exit yields distinct status",
            "Exit 2 and alternate screen left while the fixture lock is still held",
            code == 2 && !state.InAlternateScreen,
            $"Exit {code}, alternate screen active: {state.InAlternateScreen}"
        );
    }
}

using Hex1b.Automation;
using Hex1b.Input;

namespace Serara.Verification;

internal sealed class ScenarioContext
{
    public Action? AlterEvidenceAfterRecording { get; set; }

    public Fixture Fixture { get; }
    public TerminalSession Terminal { get; }
    public string EvidenceDirectory { get; }
    public List<Check> Checks { get; } = [];
    public List<Frame> CheckpointFrames { get; } = [];

    public ScenarioContext(Fixture fixture, TerminalSession terminal, string evidenceDirectory)
    {
        Fixture = fixture;
        Terminal = terminal;
        EvidenceDirectory = evidenceDirectory;
    }

    public void Check(
        string name,
        string expected,
        bool passed,
        string observed,
        Frame? frame = null
    )
    {
        frame ??= Terminal.Capture();
        var path = $"screen-{Checks.Count + 1:D2}.txt";
        var screenshot = Path.ChangeExtension(path, ".svg");
        File.WriteAllText(Path.Combine(EvidenceDirectory, path), frame.Text);
        using var state = Terminal.Snapshot();
        File.WriteAllText(Path.Combine(EvidenceDirectory, screenshot), state.ToSvg());
        CheckpointFrames.Add(frame);
        Checks.Add(
            new Check(
                name,
                passed ? "PASS" : "FAIL",
                expected,
                observed,
                frame.Milliseconds,
                path,
                screenshot,
                frame.Width,
                frame.Height
            )
        );
    }

    public async Task ExitCleanly()
    {
        await Terminal.Key(Hex1bKey.F10);
        await Terminal.WaitForText("Exit Serara");
        var confirmation = await Terminal.WaitFor("exit confirmation actions", screen =>
            screen
                .Split('\n')
                .Any(line =>
                    line.Contains("Stay", StringComparison.Ordinal)
                    && line.Contains("Exit", StringComparison.OrdinalIgnoreCase)
                )
        );
        Check(
            "Request exit",
            "Stay and an exit action are visible",
            true,
            "Exit confirmation",
            confirmation
        );
        await Terminal.Key(Hex1bKey.Tab);
        await Terminal.Key(Hex1bKey.Enter);
        var code = await Terminal.WaitForExit();
        Check(
            "Exit Serara",
            "Exit code 0 and alternate screen left",
            code == 0 && !Terminal.Snapshot().InAlternateScreen,
            $"Exit code {code}, alternate screen active: {Terminal.Snapshot().InAlternateScreen}"
        );
    }
}

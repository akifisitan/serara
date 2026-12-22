using Hex1b.Input;

namespace Serara.Verification;

internal static class ConcurrentOpenScenarios
{
    public static Scenario Saturate { get; } =
        new(
            "STR-002",
            "Measure file-operation concurrency and queue drain",
            "stress",
            Verify,
            Prepare,
            RequiresNtfs: true
        );

    private static void Prepare(Fixture fixture)
    {
        RecordingEditor.Configure(fixture);
        for (var index = 0; index < 7; index++)
        {
            File.WriteAllText(FilePath(fixture, index), $"record {index}");
        }
    }

    private static string FilePath(Fixture fixture, int index) =>
        Path.Combine(fixture.DirectoryPath, Fixture.LiveRoot, $"stress-open-{index}.log");

    private static async Task Verify(ScenarioContext context)
    {
        await ExplorerScenarios.OpenLive(context);
        var terminal = context.Terminal;
        await terminal.Type("stress-open-");
        await terminal.WaitForText("7 of 11");
        var measurements = new List<object>();
        for (var iteration = 1; iteration <= 3; iteration++)
        {
            var locks = new List<FixtureOplock>();
            try
            {
                for (var index = 0; index < 7; index++)
                {
                    locks.Add(new FixtureOplock(FilePath(context.Fixture, index)));
                }
                await terminal.Key(Hex1bKey.A, Hex1bModifiers.Alt);
                await terminal.WaitForText("7 selected");
                var start = terminal.Milliseconds;
                await terminal.Key(Hex1bKey.Enter);
                await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
                var saturated = await terminal.WaitFor(
                    "exactly five waiting opens and two queued operations",
                    screen =>
                        locks.Count(oplock => oplock.OpenIsWaiting) == 5
                        && screen.Contains("2 queued   5 opening", StringComparison.Ordinal)
                );
                context.Check(
                    "Saturate five file-operation slots",
                    "Five dispatches wait for the fixture and two remain queued",
                    true,
                    "2 queued, 5 opening and five NTFS oplock breaks",
                    saturated
                );
                foreach (var oplock in locks.Where(oplock => oplock.OpenIsWaiting).ToArray())
                {
                    oplock.Dispose();
                    locks.Remove(oplock);
                }
                await terminal.WaitFor("the remaining two opens begin", _ =>
                    locks.All(oplock => oplock.OpenIsWaiting)
                );
                foreach (var oplock in locks)
                {
                    oplock.Dispose();
                }
                var calls = await RecordingEditor.WaitFor(context.Fixture, iteration * 7);
                var finished = await terminal.WaitForText(
                    $"0 queued   0 opening   {iteration * 7} opened"
                );
                context.Check(
                    "Drain all queued dispatches",
                    "Each fixture file dispatches once per submission",
                    calls
                        .GroupBy(call => call.File, StringComparer.OrdinalIgnoreCase)
                        .Count(group => group.Count() == iteration) == 7,
                    $"{calls.Length} recorded launches",
                    finished
                );
                measurements.Add(
                    new
                    {
                        Iteration = iteration,
                        ActiveSlots = 5,
                        QueuedAtSaturation = 2,
                        SaturationMs = saturated.Milliseconds - start,
                        DrainMs = finished.Milliseconds - saturated.Milliseconds,
                    }
                );
                await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
                await terminal.WaitForText("Alt+R Refresh directory");
            }
            finally
            {
                foreach (var oplock in locks)
                {
                    oplock.Dispose();
                }
            }
        }
        Evidence.WriteJson(
            Path.Combine(context.EvidenceDirectory, "measurements.json"),
            measurements
        );
        await context.ExitCleanly();
    }
}

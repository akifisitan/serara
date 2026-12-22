using System.Diagnostics;
using Hex1b.Input;

namespace Serara.Verification;

internal static class StressScenarios
{
    private const int FileCount = 1200;
    public static Scenario Repeated { get; } =
        new(
            "STR-001",
            "Repeated saturated searches and large Explorer listing",
            "stress",
            Verify,
            Prepare
        );
    public static Scenario Rare { get; } =
        new(
            "STR-004",
            "Repeated full scans with one match",
            "stress",
            context => VerifyFullScan(context, 1),
            fixture => PrepareFullScan(fixture, "rare-marker")
        );
    public static Scenario Zero { get; } =
        new(
            "STR-005",
            "Repeated full scans with zero matches",
            "stress",
            context => VerifyFullScan(context, 0),
            fixture => PrepareFullScan(fixture, "absent-marker")
        );

    private static void PrepareFullScan(Fixture fixture, string pattern)
    {
        Prepare(fixture);
        var history = Path.Combine(fixture.DirectoryPath, "search-history-v2.json");
        File.WriteAllText(
            history,
            File.ReadAllText(history).Replace("known-match", pattern, StringComparison.Ordinal)
        );
        var rareFile = Path.Combine(fixture.DirectoryPath, Fixture.LiveRoot, "scale-1199.log");
        File.AppendAllText(rareFile, "\nrare-marker\n");
        File.SetLastWriteTimeUtc(rareFile, new DateTime(2025, 2, 3, 12, 0, 0, DateTimeKind.Utc));
    }

    private static async Task VerifyFullScan(ScenarioContext context, int expectedMatches)
    {
        var terminal = context.Terminal;
        await terminal.WaitForText("New search");
        using var process = FindApplication(context.Fixture.Executable);
        // 1,200 scale files, five fixture logs and the dated ZIP in the live roots.
        const int expectedScanned = FileCount + 6;
        var samples = new List<FullScanMeasurement>();
        for (var iteration = 1; iteration <= 3; iteration++)
        {
            if (iteration == 1)
            {
                await terminal.WaitForText("Rerun");
                await terminal.Key(Hex1bKey.DownArrow);
                await terminal.Key(Hex1bKey.DownArrow);
            }
            else
            {
                await terminal.Key(Hex1bKey.Escape);
                await terminal.WaitForText("> History");
                await terminal.Key(Hex1bKey.DownArrow);
            }
            await terminal.WaitForText(">     Rerun");
            var start = terminal.Milliseconds;
            await terminal.Key(Hex1bKey.Enter);
            var completed = await terminal.WaitFor("the completed results pane", text =>
                text.Split('\n')
                    .ElementAtOrDefault(3)
                    ?.TrimStart()
                    .StartsWith(
                        $"Completed  ·  {expectedMatches} matches  ·",
                        StringComparison.Ordinal
                    ) == true
            );
            var status = SearchScenarios.ExecutionStatus(completed, "Completed", expectedMatches);
            var duration = completed.Milliseconds - start;
            var evidence =
                expectedMatches == 0
                    ? completed
                    : await terminal.WaitFor(
                        "the completed rare scan with its one visible result",
                        text =>
                            text.Contains("Completed  ·  1 matches", StringComparison.Ordinal)
                            && text.Contains("scale-1199.log", StringComparison.Ordinal)
                    );
            samples.Add(
                new FullScanMeasurement(
                    iteration,
                    duration,
                    expectedScanned * 1000d / Math.Max(1, duration),
                    status,
                    Sample(process)
                )
            );
            context.Check(
                "Complete full scan",
                $"Completed with {expectedMatches} matches and {expectedScanned:N0} files scanned",
                status.Contains($"{expectedScanned:N0} scanned", StringComparison.Ordinal),
                status,
                evidence
            );
        }
        await context.ExitCleanly();
        Evidence.WriteJson(
            Path.Combine(context.EvidenceDirectory, "measurements.json"),
            new
            {
                FixtureFiles = FileCount,
                ExpectedScanned = expectedScanned,
                ExpectedMatches = expectedMatches,
                Samples = samples,
                DurationMilliseconds = Distribution(samples.Select(sample => sample.DurationMs)),
            }
        );
    }

    private sealed record FullScanMeasurement(
        int Iteration,
        long DurationMs,
        double FilesPerSecond,
        string Status,
        ProcessSample Process
    );

    private static void Prepare(Fixture fixture)
    {
        SearchScenarios.Prepare(fixture);
        var path = Path.Combine(fixture.DirectoryPath, Fixture.LiveRoot);
        var rare = new string('x', 65536);
        for (var index = 0; index < FileCount; index++)
        {
            var file = Path.Combine(path, $"scale-{index:D4}.log");
            File.WriteAllText(file, index % 13 == 0 ? $"known-match\n{rare}" : rare);
            File.SetLastWriteTimeUtc(file, new DateTime(2025, 2, 3, 12, 0, 0, DateTimeKind.Utc));
        }
    }

    private static async Task Verify(ScenarioContext context)
    {
        var terminal = context.Terminal;
        var ready = await terminal.WaitForText("New search");
        using var process = FindApplication(context.Fixture.Executable);
        var idleBefore = Sample(process);
        var idle = Stopwatch.StartNew();
        await Task.Delay(TimeSpan.FromMilliseconds(750));
        var idleAfter = Sample(process);
        var idleWallMs = idle.ElapsedMilliseconds;
        var searches = new List<SearchMeasurement>();
        for (var iteration = 1; iteration <= 5; iteration++)
        {
            if (iteration > 1)
            {
                await terminal.Key(Hex1bKey.Escape);
                await terminal.WaitForText("> History");
                await terminal.Key(Hex1bKey.DownArrow);
                await terminal.WaitForText(">     Rerun");
            }
            var start = terminal.Milliseconds;
            if (iteration == 1)
            {
                await SearchScenarios.StartSearch(terminal);
            }
            else
            {
                await terminal.Key(Hex1bKey.Enter);
            }
            var first = await terminal.WaitFor("first visible match", screen =>
                screen.Contains(" of ", StringComparison.Ordinal)
                && (
                    screen.Contains("scale-", StringComparison.Ordinal)
                    || screen.Contains(Fixture.FirstEntry, StringComparison.Ordinal)
                )
            );
            var end = await terminal.WaitFor("successful limit with 50 results", screen =>
                screen.Contains("50 of 50", StringComparison.Ordinal)
                && screen.Contains("Result limit reached", StringComparison.Ordinal)
            );
            var limitMs = end.Milliseconds - start;
            var status = end
                .Text.Split('\n')
                .First(line => line.Contains("Result limit reached", StringComparison.Ordinal))
                .Trim();
            searches.Add(
                new SearchMeasurement(
                    iteration,
                    first.Milliseconds - start,
                    limitMs,
                    50_000d / Math.Max(1, limitMs),
                    status,
                    Sample(process)
                )
            );
            context.Check(
                "Repeat saturated search",
                "Result limit reached with exactly 50 results",
                true,
                status,
                end
            );
        }

        var listing = await ExplorerScenarios.OpenLive(context);
        var filterStart = terminal.Milliseconds;
        await terminal.Type("scale-1199");
        var filtered = await terminal.WaitFor("single filtered log in large listing", screen =>
            screen.Contains("scale-1199.log", StringComparison.Ordinal)
            && screen.Contains("1 of 1,204", StringComparison.Ordinal)
        );
        context.Check(
            "Filter large listing",
            "One row of 1,204 visible after filtering",
            true,
            "scale-1199.log",
            filtered
        );
        var shutdownStart = terminal.Milliseconds;
        await context.ExitCleanly();
        Evidence.WriteJson(
            Path.Combine(context.EvidenceDirectory, "measurements.json"),
            new
            {
                FixtureFiles = FileCount,
                ReadyMs = ready.Milliseconds,
                IdleWallMs = idleWallMs,
                IdleCpuMs = idleAfter.CpuMs - idleBefore.CpuMs,
                Idle = idleAfter,
                Searches = searches.Select(sample => new
                {
                    Sample = sample,
                    LimitDeltaFromFirstMs = sample.LimitMs - searches[0].LimitMs,
                    WorkingSetDeltaFromFirstBytes = sample.Process.WorkingSetBytes
                        - searches[0].Process.WorkingSetBytes,
                }),
                LimitMilliseconds = Distribution(searches.Select(sample => sample.LimitMs)),
                FirstResultMilliseconds = Distribution(
                    searches.Select(sample => sample.FirstVisibleMs)
                ),
                ListingReadyMs = listing.Milliseconds,
                FilterMs = filtered.Milliseconds - filterStart,
                ShutdownMs = terminal.Milliseconds - shutdownStart,
            }
        );
    }

    private static object Distribution(IEnumerable<long> measurements)
    {
        var sorted = measurements.Order().ToArray();
        return new
        {
            Count = sorted.Length,
            Min = sorted[0],
            Median = sorted[sorted.Length / 2],
            Max = sorted[^1],
        };
    }

    private static Process FindApplication(string executable)
    {
        var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
        try
        {
            foreach (var process in candidates)
            {
                try
                {
                    if (
                        string.Equals(
                            process.MainModule?.FileName,
                            executable,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        return Process.GetProcessById(process.Id);
                    }
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            throw new InvalidOperationException(
                "Could not identify the fixture process for resource measurements."
            );
        }
        finally
        {
            foreach (var process in candidates)
            {
                process.Dispose();
            }
        }
    }

    private sealed record ProcessSample(double CpuMs, long WorkingSetBytes, long PrivateBytes);

    private sealed record SearchMeasurement(
        int Iteration,
        long FirstVisibleMs,
        long LimitMs,
        double ResultsPerSecond,
        string Status,
        ProcessSample Process
    );

    private static ProcessSample Sample(Process process)
    {
        process.Refresh();
        return new ProcessSample(
            process.TotalProcessorTime.TotalMilliseconds,
            process.WorkingSet64,
            process.PrivateMemorySize64
        );
    }
}

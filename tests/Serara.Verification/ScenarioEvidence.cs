using System.Text.Json;
using System.Text.RegularExpressions;

namespace Serara.Verification;

internal static class ScenarioEvidence
{
    public static List<string> Validate(
        string id,
        string directory,
        string workspace,
        IReadOnlyList<Check> checks,
        string? recordedWorkspace = null
    )
    {
        var originalWorkspace = recordedWorkspace ?? workspace;
        var issues = new List<string>();
        Require(directory, "terminal.cast", ValidCast);
        Require(directory, "playback.html", ValidPlayback);
        Require(directory, "config.json");
        CheckFiles(directory, "", checks);

        switch (id)
        {
            case "EXP-001":
            case "CTL-014":
                CheckExplorerEscape();
                break;
            case "EXP-006":
                Require(directory, "enumeration-entered.txt", path =>
                    File.ReadAllText(path) == Path.Combine(originalWorkspace, Fixture.LiveRoot)
                );
                Require(directory, "enumeration-cancelled.txt", path =>
                    File.ReadAllText(path) == Path.Combine(originalWorkspace, Fixture.LiveRoot)
                );
                break;
            case "FRM-005":
                Require(directory, "form-viewport-before.txt");
                break;
            case "SRCH-003":
            case "FRM-004":
            case "CTL-007":
                var restart = Path.Combine(directory, "restart");
                Require(restart, "terminal.cast", ValidCast, "restart/");
                Require(restart, "playback.html", ValidPlayback, "restart/");
                var names =
                    id == "FRM-004"
                        ? new[]
                        {
                            "Read cached application and servers",
                            "Request exit",
                            "Exit Serara",
                        }
                        : new[]
                        {
                            "Restart Search",
                            "Rerun from history",
                            "Missing application rerun",
                            "Unavailable server rerun",
                            "Apply surviving server selection",
                            "Request exit",
                            "Exit Serara",
                        };
                Require(
                    restart,
                    "checks.json",
                    path =>
                    {
                        var restarted = Read<Check[]>(path);
                        if (
                            restarted is null
                            || restarted.Any(check => check is null || check.Verdict != "PASS")
                            || names.Any(name => restarted.Count(check => check.Name == name) != 1)
                        )
                        {
                            return false;
                        }
                        CheckFiles(restart, "restart/", restarted);
                        return true;
                    },
                    "restart/"
                );
                if (id == "FRM-004")
                {
                    Require(directory, "cached-metadata.json", ValidJsonContainer);
                }
                else
                {
                    Require(workspace, "search-history-v2.json", ValidJsonContainer, "workspace/");
                    Require(workspace, "search-history.json", ValidJsonContainer, "workspace/");
                }
                break;
            case "ACT-001":
            case "ACT-002":
            case "ACT-003":
            case "ACT-005":
            case "ACT-006":
            case "CTL-008":
            case "CTL-012":
            case "CTL-009":
            case "LIF-011":
            case "SRCH-004":
            case "STR-002":
            case "STR-003":
                var count = id switch
                {
                    "ACT-001" => 2,
                    "ACT-002" or "ACT-006" or "CTL-008" or "CTL-012" or "CTL-009" or "STR-003" => 1,
                    "ACT-003" => 3,
                    "SRCH-004" => 4,
                    "STR-002" => 21,
                    _ => 0,
                };
                var receipts = Path.Combine(workspace, "dispatch");
                if (!Directory.Exists(receipts))
                {
                    issues.Add("missing workspace/dispatch/");
                    break;
                }
                var files = Directory.GetFiles(receipts, "*.json");
                if (files.Length != count)
                {
                    issues.Add(
                        $"workspace/dispatch/ contains {files.Length} receipts, expected {count}"
                    );
                }
                var expected = ExpectedInvocations(id, workspace).ToList();
                foreach (var file in files)
                {
                    Require(
                        receipts,
                        Path.GetFileName(file),
                        path =>
                        {
                            var call = Read<RecordingEditor.Invocation>(path);
                            return ValidInvocation(
                                    call,
                                    originalWorkspace,
                                    recordedWorkspace is null
                                )
                                && expected.Remove(
                                    (call!.Kind, Path.GetRelativePath(originalWorkspace, call.File))
                                );
                        },
                        "workspace/dispatch/"
                    );
                }
                if (id is "ACT-001" or "ACT-002" or "ACT-003" or "CTL-012")
                {
                    Require(directory, "dispatch.json", path =>
                    {
                        var summary = Read<RecordingEditor.Invocation[]>(path);
                        return summary is not null
                            && summary.Length == count
                            && summary.All(invocation =>
                                ValidInvocation(
                                    invocation,
                                    originalWorkspace,
                                    recordedWorkspace is null
                                )
                            )
                            && files
                                .Select(Read<RecordingEditor.Invocation>)
                                .OrderBy(call => call?.Timestamp)
                                .SequenceEqual(summary.OrderBy(call => call.Timestamp));
                    });
                }
                if (id is "ACT-002" or "CTL-008" or "CTL-012")
                {
                    var extracted = Path.Combine(workspace, "SearchResults");
                    if (
                        !Directory.Exists(extracted)
                        || !Directory
                            .EnumerateFiles(extracted, "archived.log", SearchOption.AllDirectories)
                            .Any(file =>
                                File.ReadAllBytes(file).AsSpan().SequenceEqual("known-match\n"u8)
                            )
                    )
                    {
                        issues.Add("missing workspace/SearchResults extraction bytes");
                    }
                }
                break;
            case "LIF-005":
                Require(directory, "redirected.json", path =>
                {
                    var data = Read<JsonElement>(path);
                    return Number(data, "ExitCode", 1)
                        && data.GetProperty("Stdout").GetString() == ""
                        && data.GetProperty("Stderr")
                            .GetString()!
                            .Contains(
                                "Windows Terminal without redirection",
                                StringComparison.Ordinal
                            );
                });
                break;
        }

        if (
            id
            is "STR-001"
                or "STR-002"
                or "STR-003"
                or "STR-004"
                or "STR-005"
                or "CTL-009"
                or "CTL-013"
        )
        {
            Require(directory, "measurements.json", path =>
                ValidMeasurements(id, Read<JsonElement>(path))
            );
        }
        return issues;

        void CheckExplorerEscape()
        {
            const string assignment = "const { Frames: frames, Checks: checks } = ";
            Frame[] frames = [];
            Check[] recordedChecks = [];
            Require(directory, "playback.html", path =>
            {
                var line = File.ReadLines(path)
                    .SingleOrDefault(line =>
                        line.TrimStart().StartsWith(assignment, StringComparison.Ordinal)
                    );
                if (line is null || !line.EndsWith(';'))
                {
                    return false;
                }
                using var recording = JsonDocument.Parse(line.TrimStart()[assignment.Length..^1]);
                frames = recording.RootElement.GetProperty("Frames").Deserialize<Frame[]>() ?? [];
                recordedChecks = recording.RootElement.GetProperty("Checks").Deserialize<Check[]>()
                    ?? [];
                return frames.Length > 0 && recordedChecks.Length > 0;
            });

            var file = Path.Combine(originalWorkspace, Fixture.LiveRoot, Fixture.FirstEntry);
            Validate("Open details", screen =>
                screen.Contains("File path", StringComparison.Ordinal)
                && string.Concat(screen.Split('\n').Select(line => line.Trim()))
                    .Contains(file, StringComparison.Ordinal)
            );
            Validate("Escape with details open", screen =>
                screen.Contains("› Explorer", StringComparison.Ordinal)
                && screen.Contains("›  Live  ›  .", StringComparison.Ordinal)
                && screen.Contains("Esc parent", StringComparison.Ordinal)
                && screen.Contains(Fixture.FirstEntry, StringComparison.Ordinal)
                && !screen.Contains("File path", StringComparison.Ordinal)
            );

            void Validate(string name, Func<string, bool> matches)
            {
                var found = checks.Where(check => check.Name == name).ToArray();
                if (found.Length != 1)
                {
                    issues.Add($"expected one checkpoint named {name}");
                    return;
                }
                var check = found[0];
                Require(directory, check.Screen, path =>
                {
                    var screen = File.ReadAllText(path);
                    return recordedChecks.Count(item => item == check) == 1
                        && frames.Contains(
                            new Frame(check.Milliseconds, check.Width, check.Height, screen)
                        )
                        && (check.Verdict != "PASS" || matches(screen));
                });
            }
        }

        void CheckFiles(string folder, string prefix, IReadOnlyList<Check> checkpoints)
        {
            foreach (var check in checkpoints)
            {
                Require(folder, check.Screen, prefix: prefix);
                if (check.Screenshot is { } screenshot)
                {
                    Require(
                        folder,
                        screenshot,
                        path => File.ReadAllText(path).Contains("<svg", StringComparison.Ordinal),
                        prefix
                    );
                }
                else
                {
                    issues.Add($"missing {prefix}snapshot for {check.Name}");
                }
            }
        }

        void Require(
            string folder,
            string relative,
            Func<string, bool>? validate = null,
            string prefix = ""
        )
        {
            if (
                !Evidence.SafePath(folder, relative, out var path)
                || !File.Exists(path)
                || new FileInfo(path).Length == 0
            )
            {
                issues.Add($"missing or empty {prefix}{relative}");
                return;
            }
            try
            {
                if (validate is not null && !validate(path))
                {
                    issues.Add($"invalid {prefix}{relative}");
                }
            }
            catch (Exception ex)
                when (ex
                        is JsonException
                            or IOException
                            or InvalidOperationException
                            or KeyNotFoundException
                            or FormatException
                )
            {
                issues.Add($"invalid {prefix}{relative}: {ex.Message}");
            }
        }
    }

    private static T? Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path));

    private static bool ValidJsonContainer(string path)
    {
        var data = Read<JsonElement>(path);
        return data.ValueKind switch
        {
            JsonValueKind.Object => data.EnumerateObject().Any(),
            JsonValueKind.Array => data.GetArrayLength() > 0,
            _ => false,
        };
    }

    private static bool ValidCast(string path)
    {
        using var stream = File.OpenText(path);
        var header = JsonSerializer.Deserialize<JsonElement>(stream.ReadLine() ?? "");
        if (!Number(header, "version", 2) || !Nonnegative(header, "width", "height"))
        {
            return false;
        }

        var previous = 0d;
        var events = 0;
        while (stream.ReadLine() is { } line)
        {
            var entry = JsonSerializer.Deserialize<JsonElement>(line);
            if (
                entry.ValueKind != JsonValueKind.Array
                || entry.GetArrayLength() != 3
                || entry[0].ValueKind != JsonValueKind.Number
                || !entry[0].TryGetDouble(out var time)
                || !double.IsFinite(time)
                || time < previous
                || entry[1].GetString() is not ("o" or "r" or "m")
                || entry[2].ValueKind != JsonValueKind.String
            )
            {
                return false;
            }
            previous = time;
            events++;
        }
        var playback = Path.Combine(Path.GetDirectoryName(path)!, "playback.html");
        if (File.Exists(playback))
        {
            var length = Regex.Match(File.ReadAllText(playback), @"""CastBytes"":([0-9]+)");
            if (
                length.Success
                && (
                    !long.TryParse(length.Groups[1].Value, out var bytes)
                    || bytes != stream.BaseStream.Length
                )
            )
            {
                return false;
            }
        }
        return events > 0;
    }

    private static bool ValidPlayback(string path) =>
        File.ReadLines(path)
            .Any(line =>
                line.Contains("= {\"Frames\":[{", StringComparison.Ordinal)
                && line.Contains("\"Checks\":[{", StringComparison.Ordinal)
            );

    private static bool ValidInvocation(
        RecordingEditor.Invocation? call,
        string workspace,
        bool checkCreation
    ) =>
        call is not null
        && call.Kind is "editor" or "archive"
        && call.File is not null
        && Path.IsPathFullyQualified(call.File)
        && Evidence.SafePath(workspace, Path.GetRelativePath(workspace, call.File), out _)
        && call.Literal == RecordingEditor.LiteralArgument
        && call.Directory == workspace
        && call.Timestamp != default
        && (!checkCreation || call.Timestamp >= Directory.GetCreationTimeUtc(workspace))
        && call.Timestamp <= DateTimeOffset.UtcNow;

    private static IEnumerable<(string Kind, string Path)> ExpectedInvocations(
        string id,
        string directory
    )
    {
        var worker = Path.Combine("live", "alpha-02", "logs", "Atlas", "worker.log");
        var unicode = Path.Combine(Fixture.LiveRoot, "İzmir 日志.log");
        var focus = Path.Combine(Fixture.LiveRoot, Fixture.FirstEntry);
        var extractionRoot = Path.Combine(directory, "SearchResults");
        var extracted = Directory.Exists(extractionRoot)
            ? Directory
                .GetFiles(extractionRoot, "archived.log", SearchOption.AllDirectories)
                .Select(path => Path.GetRelativePath(directory, path))
                .ToArray()
            : [];
        return id switch
        {
            "ACT-001" =>
            [
                ("editor", unicode),
                ("archive", Path.Combine(Fixture.LiveRoot, "bundle.zip")),
            ],
            "ACT-002" or "CTL-008" or "CTL-012" when extracted.Length == 1 =>
            [
                ("editor", extracted[0]),
            ],
            "ACT-003" =>
            [
                ("editor", focus),
                ("editor", Path.Combine(Fixture.LiveRoot, "batch-1.log")),
                ("editor", Path.Combine(Fixture.LiveRoot, "batch-2.log")),
            ],
            "ACT-006" => [("editor", focus)],
            "SRCH-004" when extracted.Length == 1 =>
            [
                ("editor", focus),
                ("editor", unicode),
                ("editor", worker),
                ("editor", extracted[0]),
            ],
            "STR-002" => Enumerable
                .Range(0, 21)
                .Select(index =>
                    ("editor", Path.Combine(Fixture.LiveRoot, $"stress-open-{index % 7}.log"))
                ),
            "STR-003" or "CTL-009" => [("editor", worker)],
            _ => [],
        };
    }

    private static bool ValidMeasurements(string id, JsonElement data)
    {
        if (id is "STR-004" or "STR-005")
        {
            var fullScans = data.GetProperty("Samples").EnumerateArray().ToArray();
            var matches = id == "STR-004" ? 1 : 0;
            return Number(data, "FixtureFiles", 1200)
                && Number(data, "ExpectedScanned", 1206)
                && Number(data, "ExpectedMatches", matches)
                && fullScans.Length == 3
                && fullScans
                    .Select(
                        (sample, index) =>
                            Number(sample, "Iteration", index + 1)
                            && Nonnegative(sample, "DurationMs", "FilesPerSecond")
                            && sample.GetProperty("Status").GetString() is { Length: > 0 }
                            && ValidResources(sample.GetProperty("Process"))
                    )
                    .All(valid => valid)
                && ValidDistribution(
                    data.GetProperty("DurationMilliseconds"),
                    fullScans.Select(sample => sample.GetProperty("DurationMs").GetDouble())
                );
        }

        if (id is "STR-001" or "CTL-013")
        {
            var searches = data.GetProperty("Searches").EnumerateArray().ToArray();
            return Number(data, "FixtureFiles", 1200)
                && Nonnegative(
                    data,
                    "ReadyMs",
                    "IdleWallMs",
                    "IdleCpuMs",
                    "ListingReadyMs",
                    "FilterMs",
                    "ShutdownMs"
                )
                && ValidResources(data.GetProperty("Idle"))
                && searches.Length == 5
                && searches
                    .Select(
                        (search, index) =>
                        {
                            var sample = search.GetProperty("Sample");
                            return Number(sample, "Iteration", index + 1)
                                && Nonnegative(
                                    sample,
                                    "FirstVisibleMs",
                                    "LimitMs",
                                    "ResultsPerSecond"
                                )
                                && sample.GetProperty("Status").GetString() is { Length: > 0 }
                                && ValidResources(sample.GetProperty("Process"))
                                && Numeric(search, "LimitDeltaFromFirstMs", out _)
                                && Numeric(search, "WorkingSetDeltaFromFirstBytes", out _);
                        }
                    )
                    .All(valid => valid)
                && ValidDistribution(data.GetProperty("LimitMilliseconds"), searches, "LimitMs")
                && ValidDistribution(
                    data.GetProperty("FirstResultMilliseconds"),
                    searches,
                    "FirstVisibleMs"
                );
        }

        var samples = data.EnumerateArray().ToArray();
        return samples.Length == 3
            && samples
                .Select(
                    (sample, index) =>
                        Number(sample, "Iteration", index + 1)
                        && (
                            id == "STR-002"
                                ? Number(sample, "ActiveSlots", 5)
                                    && Number(sample, "QueuedAtSaturation", 2)
                                    && Nonnegative(sample, "SaturationMs", "DrainMs")
                                : Nonnegative(sample, "CancelToPendingMs", "ReleaseToCancelledMs")
                        )
                )
                .All(valid => valid);
    }

    private static bool ValidResources(JsonElement data) =>
        Nonnegative(data, "CpuMs", "WorkingSetBytes", "PrivateBytes");

    private static bool ValidDistribution(JsonElement data, JsonElement[] searches, string key)
    {
        return ValidDistribution(
            data,
            searches.Select(search => search.GetProperty("Sample").GetProperty(key).GetDouble())
        );
    }

    private static bool ValidDistribution(JsonElement data, IEnumerable<double> samples)
    {
        var values = samples.Order().ToArray();
        return Number(data, "Count", values.Length)
            && Number(data, "Min", values[0])
            && Number(data, "Median", values[values.Length / 2])
            && Number(data, "Max", values[^1]);
    }

    private static bool Number(JsonElement data, string key, double expected) =>
        Numeric(data, key, out var value) && value == expected;

    private static bool Nonnegative(JsonElement data, params string[] keys) =>
        keys.All(key => Numeric(data, key, out var value) && value >= 0);

    private static bool Numeric(JsonElement data, string key, out double value)
    {
        value = 0;
        return data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty(key, out var number)
            && number.ValueKind == JsonValueKind.Number
            && number.TryGetDouble(out value)
            && double.IsFinite(value);
    }
}

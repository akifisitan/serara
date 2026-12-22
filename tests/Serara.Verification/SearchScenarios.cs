using System.Text.Json.Nodes;
using Hex1b.Input;

namespace Serara.Verification;

internal static class SearchScenarios
{
    private const string Pattern = "known-match";
    private const string HistoryFile = "search-history-v2.json";
    private const string SeedHistoryId = "fixture-search";

    public static Scenario Filter { get; } =
        new("SRCH-001", "Search and filter results", "smoke", SearchAndFilter, Prepare);

    public static Scenario Limit { get; } =
        new("SRCH-002", "Stop at the default search result limit", "full", SearchToLimit, Prepare);

    public static Scenario Restart { get; } =
        new(
            "SRCH-003",
            "Rerun persisted search history after restart",
            "full",
            RestartAndRerun,
            Prepare
        );

    public static Scenario Failure { get; } =
        new(
            "SRCH-004",
            "A failed search retains actionable results",
            "full",
            RetainFailedResults,
            PrepareFailedResults
        );

    public static Scenario Retention { get; } =
        new(
            "SRCH-005",
            "Retain and close completed sessions independently of history",
            "full",
            RetainAndCloseSessions,
            Prepare
        );

    public static Scenario Replacement { get; } =
        new(
            "SRCH-006",
            "Correct or withdraw a replacement while a search drains",
            "full",
            WithdrawReplacement,
            PrepareReplacement,
            RequiresNtfs: true
        );

    public static Scenario AcceptedReplacement { get; } =
        new(
            "SRCH-007",
            "Start an accepted replacement after the original drains",
            "full",
            VerifyAcceptedReplacement,
            Prepare,
            RequiresNtfs: true
        );

    public static Scenario Streaming { get; } =
        new(
            "SRCH-008",
            "Keep the highlighted result as new matches arrive",
            "full",
            VerifyStreaming,
            PrepareFailedResults,
            RequiresNtfs: true
        );

    public static Scenario Compact { get; } =
        new(
            "SRCH-009",
            "Dispatch a long Search result and act on it in compact Activity",
            "full",
            VerifyCompact,
            PrepareCompact
        );

    private const string CompactSuffix = "-billing-2025.log";
    private static readonly string CompactName = "prefix-" + new string('a', 62) + CompactSuffix;

    private static void PrepareCompact(Fixture fixture)
    {
        PrepareFailedResults(fixture);
        var configPath = Path.Combine(fixture.DirectoryPath, "config.json");
        var config = JsonNode.Parse(File.ReadAllText(configPath))!;
        config["Ui"]!["Theme"] = new JsonObject { ["Success"] = "#32B457", ["Accent"] = "#23C4CF" };
        Evidence.WriteJson(configPath, config);
        var file = Path.Combine(fixture.DirectoryPath, Fixture.LiveRoot, CompactName);
        File.WriteAllText(file, Pattern);
        File.SetLastWriteTimeUtc(file, new DateTime(2025, 2, 3, 12, 0, 0, DateTimeKind.Utc));
    }

    private static async Task VerifyCompact(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await terminal.WaitForText("New search");
        terminal.Resize(80, 24);
        await terminal.WaitFor("compact Search landing", screen =>
            screen.Split('\n')[0].Length == 80 && Has(screen, "F10 Quit")
        );
        await StartSearch(terminal);
        var completed = await WaitForResults(terminal, "Completed", 5);
        var status = ExecutionStatus(completed, "Completed", 5);
        await terminal.Type(CompactSuffix);
        var row = await terminal.WaitForText("1 of 5");
        using (var state = terminal.Snapshot())
        {
            var nav = row.Text.Split('\n')[0];
            var green = state
                .GetCell(nav.IndexOf("SERARA", StringComparison.Ordinal), 0)
                .Foreground;
            var cyan = state.GetCell(nav.IndexOf("Search", StringComparison.Ordinal), 0).Foreground;
            var mouse =
                state.MouseProtocolX10Enabled
                || state.MouseProtocolNormalEnabled
                || state.MouseProtocolHighlightEnabled
                || state.MouseProtocolButtonEnabled
                || state.MouseProtocolAnyEnabled;
            context.Check(
                "Apply semantic overrides with mouse off and visible focus",
                "Alternate screen uses the configured green title and cyan active workspace, with a visible row marker and mouse reporting disabled",
                state.InAlternateScreen
                    && Has(nav, "› Search")
                    && Has(row.Text, "› [ ] prefix-")
                    && green is { R: 50, G: 180, B: 87 }
                    && cyan is { R: 35, G: 196, B: 207 }
                    && !mouse,
                $"Green {green}, cyan {cyan}, alternate screen {state.InAlternateScreen}, mouse reporting {mouse}. {nav.TrimEnd()}",
                row
            );
        }
        context.Check(
            "Compact Search keeps filename and commands visible",
            "The highlighted filename has its prefix and suffix, the Application column is hidden and Help and Quit fit",
            row.Text.Split('\n').Any(line => Has(line, "› [ ] prefix-") && Has(line, CompactSuffix))
                && !Has(row.Text, "│Application")
                && Has(row.Text, "Alt+H Help")
                && Has(row.Text, "F10 Quit"),
            row.Text,
            row
        );
        var border = row.Text.Split('\n').Single(line => line.StartsWith('┌')).TrimEnd();
        context.Check(
            "Search table fills the compact terminal width",
            "The Search results table spans all columns of the compact terminal",
            border.Length == row.Width,
            $"Table width {border.Length}, terminal width {row.Width}",
            row
        );
        await terminal.Key(Hex1bKey.D, Hex1bModifiers.Alt);
        var path = Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot, CompactName);
        var details = await terminal.WaitFor("the full selected Search path", screen =>
            Has(string.Concat(screen.Split('\n').Select(line => line.Trim())), path)
        );
        context.Check(
            "Compact Search details retain full path",
            "Details wrap the complete source path",
            details.Width == 80 && details.Height == 24,
            path,
            details
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitFor("closed Search details", screen =>
            !Has(string.Concat(screen.Split('\n').Select(line => line.Trim())), path)
        );
        await terminal.Key(Hex1bKey.Enter);
        var calls = await RecordingEditor.WaitFor(context.Fixture, 1);
        await terminal.Key(Hex1bKey.RightArrow, Hex1bModifiers.Alt);
        await terminal.WaitForText("Explorer · Choose application");
        await terminal.Key(Hex1bKey.RightArrow, Hex1bModifiers.Alt);
        var activity = await terminal.WaitFor(
            "compact Activity with the opened row and clear action",
            screen =>
                Has(screen, "› Activity")
                && Has(screen, "Activity    0 queued   0 opening   1 opened")
                && Has(screen, "Alt+Shift+X Clear finished")
        );
        context.Check(
            "Compact Activity keeps status and filename visible",
            "The row shows Opened and the filename suffix for the exact file sent to the editor",
            calls.Length == 1
                && calls[0].File == path
                && activity
                    .Text.Split('\n')
                    .Any(line => Has(line, "Opened") && Has(line, CompactSuffix)),
            activity.Text,
            activity
        );
        await terminal.Key(Hex1bKey.X, Hex1bModifiers.Alt | Hex1bModifiers.Shift);
        var cleared = await terminal.WaitForText("Open files from Search or Explorer");
        context.Check(
            "Clear compact Activity from the keyboard",
            "Clear finished removes the operation at 80 × 24",
            cleared.Width == 80 && cleared.Height == 24,
            cleared.Text,
            cleared
        );
        await terminal.Key(Hex1bKey.LeftArrow, Hex1bModifiers.Alt);
        await terminal.WaitForText("Explorer · Choose application");
        await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
        var restored = await terminal.WaitFor("the previously filtered Search results", screen =>
            Has(screen, $"Filter  {CompactSuffix}") && Has(screen, "1 of 5")
        );
        context.Check(
            "Restore Search filter and highlight after switching workspaces",
            "The filter and highlighted opened file return even after visiting Activity",
            restored.Text.Split('\n').Any(line => Has(line, "›") && Has(line, CompactSuffix)),
            restored.Text,
            restored
        );
        await terminal.Key(Hex1bKey.F6);
        await terminal.Key(Hex1bKey.F6);
        await terminal.Key(Hex1bKey.Enter);
        await WaitForResults(terminal, "Completed", 5);
        await terminal.Key(Hex1bKey.Escape);
        await OpenPreviousSession(terminal, "Completed   5 matches");
        var prior = await terminal.WaitForText($"Filter  {CompactSuffix}");
        context.Check(
            "Reopen the completed snapshot after filtering, dispatch and rerun",
            "The original status, scanned count, elapsed time and five matches survive rerun",
            ExecutionStatus(prior, "Completed", 5) == status && Has(prior.Text, "1 of 5"),
            prior.Text,
            prior
        );
        await context.ExitCleanly();
    }

    public static void Prepare(Fixture fixture)
    {
        var root = Path.Combine(fixture.DirectoryPath, Fixture.LiveRoot);
        File.Move(Path.Combine(root, "bundle.zip"), Path.Combine(root, "03.02.2025.zip"));
        Evidence.WriteJson(
            Path.Combine(fixture.DirectoryPath, HistoryFile),
            new Dictionary<string, object>
            {
                [SeedHistoryId] = new
                {
                    Id = SeedHistoryId,
                    Name = "Atlas fixture search",
                    CreatedAt = "2025-02-04T00:00:00+00:00",
                    CapabilityId = "win-server-search-v2",
                    Display = "Atlas fixture search",
                    Payload = new
                    {
                        ApplicationName = "Atlas",
                        SelectedServers = new[] { "alpha-01", "alpha-02" },
                        StartTime = "2025-02-03T00:00:00+00:00",
                        EndTime = "2025-02-04T00:00:00+00:00",
                        SearchPattern = Pattern,
                        ServerSearchStrategy = "LiveServersOnly",
                    },
                },
            }
        );
    }

    private static async Task SearchAndFilter(ScenarioContext context)
    {
        var terminal = context.Terminal;
        var landing = await terminal.WaitForText("Rerun");
        await terminal.Key(Hex1bKey.H, Hex1bModifiers.Alt);
        var help = await terminal.WaitForText("Keyboard shortcuts");
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitFor("closed shortcut help", screen =>
            !Has(screen, "Keyboard shortcuts")
        );
        await terminal.Key(Hex1bKey.N, Hex1bModifiers.Alt);
        var newDraft = await terminal.WaitForText("Start search");
        context.Check(
            "Advertise only available Search commands",
            "Landing advertises Help, New search and direct navigation. Help lists workspace cycling. The draft hides New search, Cancel and Details.",
            Has(landing.Text, "Alt+H Help")
                && Has(landing.Text, "Alt+N New search")
                && !Has(landing.Text, "Alt+J Cancel operation")
                && !Has(landing.Text, "Alt+D Details")
                && Has(landing.Text, "Search Alt+1")
                && Has(landing.Text, "Explorer Alt+2")
                && Has(landing.Text, "Activity Alt+3")
                && Has(help.Text, "Switch to previous workspace")
                && Has(help.Text, "Switch to next workspace")
                && Has(help.Text, "Start a new search")
                && !Has(newDraft.Text, "Alt+N New search")
                && !Has(newDraft.Text, "Alt+J Cancel operation")
                && !Has(newDraft.Text, "Alt+D Details"),
            newDraft.Text,
            newDraft
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("> New search");
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.WaitForText("> History");
        await terminal.Key(Hex1bKey.Enter);
        var draft = await terminal.WaitForText("Start search");
        context.Check(
            "Edit usable history from Search landing",
            "The editable draft has Atlas, two servers, the saved pattern and saved dates",
            Has(draft.Text, "Application   Atlas")
                && Has(draft.Text, "2 selected")
                && Has(draft.Text, Pattern)
                && Has(draft.Text, "2025-02-03 00:00:00 +00:00")
                && Has(draft.Text, "2025-02-04 00:00:00 +00:00"),
            draft.Text,
            draft
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("> History");
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.WaitForText(">     Rerun");
        await terminal.Key(Hex1bKey.Enter);
        var completed = await WaitForResults(terminal, "Completed", 4);
        context.Check(
            "Complete the fixture search",
            "Four results, including the repeated-line log and one ZIP entry",
            Has(completed.Text, "İzmir 日志.log") && Has(completed.Text, "archived.log"),
            "Result table after searching Atlas",
            completed
        );

        await terminal.Key(Hex1bKey.A, Hex1bModifiers.Alt);
        await terminal.WaitForText("4 selected");
        await terminal.Type("ALPHA-02");
        var filtered = await terminal.WaitForText("1 of 4");
        context.Check(
            "Filter selected results by server",
            "One result matches, four stay selected, and three are hidden",
            Has(filtered.Text, "4 selected") && Has(filtered.Text, "3 hidden"),
            "Selection and hidden counts after filtering",
            filtered
        );
        await terminal.Key(Hex1bKey.A, Hex1bModifiers.Alt);
        var visibleRemoved = await terminal.WaitForText("3 selected");
        context.Check(
            "Toggle only visible results",
            "Toggling the one visible match leaves all three hidden matches selected",
            Has(visibleRemoved.Text, "1 of 4") && Has(visibleRemoved.Text, "3 hidden"),
            "Three hidden matches remain selected",
            visibleRemoved
        );
        await terminal.Key(Hex1bKey.X, Hex1bModifiers.Alt);
        var cleared = await terminal.WaitForText("0 selected");
        context.Check(
            "Clear hidden search selections",
            "Clear selection empties the hidden set while the filter remains active",
            Has(cleared.Text, "1 of 4") && Has(cleared.Text, "0 hidden"),
            "The filter still shows one of four results",
            cleared
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("4 of 4");
        await terminal.Type("Atlas");
        await terminal.WaitForText("4 of 4");
        await terminal.Key(Hex1bKey.Home);
        await terminal.Type(@"logs\");
        var path = await terminal.WaitForText(@"logs\Atlas");
        await terminal.WaitForText("4 of 4");
        await terminal.Key(Hex1bKey.End);
        await terminal.Type(@"/missing");
        await terminal.WaitForText("0 of 4");
        await terminal.Key(Hex1bKey.Escape);
        var reset = await terminal.WaitForText("4 of 4");
        await terminal.Paste("İzmir 日志.log");
        var pasted = await terminal.WaitFor("the pasted Unicode filename", screen =>
            Has(screen, "1 of 4") && Has(screen, "Filter  İzmir 日志.log")
        );
        context.Check(
            "Paste a Unicode filename into the Search filter",
            "One of four results matches the complete bracketed paste",
            MarkedRow(pasted) == 0,
            pasted.Text,
            pasted
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("4 of 4");
        await terminal.Key(Hex1bKey.PageUp);
        await terminal.Key(Hex1bKey.UpArrow);
        await terminal.Key(Hex1bKey.D, Hex1bModifiers.Alt);
        var first = await terminal.WaitFor("details on the first boundary", HasSourcePath);
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitFor("details closed", screen => !HasSourcePath(screen));
        await terminal.Key(Hex1bKey.PageDown);
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.Key(Hex1bKey.D, Hex1bModifiers.Alt);
        var last = await terminal.WaitFor("details on the last boundary", HasSourcePath);
        context.Check(
            "Stop navigation at both Search table boundaries",
            "Up on the first row and Down on the last row leave those rows highlighted",
            MarkedRow(first) == 0 && MarkedRow(last) == 3,
            $"Observed indexes {MarkedRow(first)} and {MarkedRow(last)}.",
            last
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitFor("details closed", screen => !HasSourcePath(screen));
        await terminal.Key(Hex1bKey.PageUp);
        await terminal.Key(Hex1bKey.PageDown, Hex1bModifiers.Shift);
        var extended = await terminal.WaitForText("4 selected");
        await terminal.Key(Hex1bKey.PageUp, Hex1bModifiers.Shift);
        var contracted = await terminal.WaitForText("1 selected");
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.Key(Hex1bKey.DownArrow, Hex1bModifiers.Shift);
        var restarted = await terminal.WaitForText("3 selected");
        await terminal.Key(Hex1bKey.Tab, Hex1bModifiers.Shift);
        var previous = await terminal.WaitForText("2 selected");
        await terminal.Key(Hex1bKey.Tab);
        var next = await terminal.WaitForText("1 selected");
        context.Check(
            "Extend and contract page ranges, then toggle in both directions",
            "Shift+Page selects all then just the first row; Down starts a new range, and Shift+Tab and Tab toggle rows three and two",
            MarkedRow(extended) == 3
                && MarkedRow(contracted) == 0
                && MarkedRow(restarted) == 2
                && MarkedRow(previous) == 1
                && MarkedRow(next) == 2,
            next.Text,
            next
        );
        context.Check(
            "Filter search by application and path",
            "Atlas and logs\\Atlas match all four; extending the path with /missing excludes all four",
            Has(path.Text, "4 of 4"),
            reset.Text,
            reset
        );
        await context.ExitCleanly();

        bool HasSourcePath(string screen) =>
            screen
                .Split('\n')
                .Any(line =>
                    line.StartsWith(context.Fixture.DirectoryPath, StringComparison.Ordinal)
                );
    }

    private static async Task SearchToLimit(ScenarioContext context)
    {
        var root = Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot);
        for (var index = 0; index < 51; index++)
        {
            var path = Path.Combine(root, $"load-{index:D2}.log");
            await File.WriteAllTextAsync(path, $"{Pattern}\n{Pattern}\n");
            File.SetLastWriteTimeUtc(path, new DateTime(2025, 2, 3, 12, 0, 0, DateTimeKind.Utc));
        }
        await StartSearch(context.Terminal);
        var screen = await WaitForResults(context.Terminal, "Result limit reached", 50);
        context.Check(
            "Saturate the default search limit",
            "50 results, a configured limit of 50, and advice to narrow the search",
            Has(screen.Text, "(50)") && Has(screen.Text, "Narrow your search"),
            "Search status and result count at completion",
            screen
        );
        await context.ExitCleanly();
    }

    private static async Task RestartAndRerun(ScenarioContext context)
    {
        var legacy = Path.Combine(context.Fixture.DirectoryPath, "search-history.json");
        const string legacyContents = "{\"legacy\":true}";
        await File.WriteAllTextAsync(legacy, legacyContents);
        await StartSearch(context.Terminal);
        await WaitForResults(context.Terminal, "Completed", 4);
        var historyFile = Path.Combine(context.Fixture.DirectoryPath, HistoryFile);
        var history = JsonNode.Parse(await File.ReadAllTextAsync(historyFile))!.AsObject();
        var saved = history.SingleOrDefault(entry => entry.Key != SeedHistoryId).Value;
        context.Check(
            "Persist search history",
            "A new v2 record stores the search pattern and the legacy file stays intact",
            saved?["Payload"]?["SearchPattern"]?.GetValue<string>() == Pattern
                && await File.ReadAllTextAsync(legacy) == legacyContents,
            "History files after the first search"
        );
        await context.ExitCleanly();
        history.Remove(SeedHistoryId);
        AddStaleHistory(history, saved!, "MissingAtlas", ["alpha-01", "alpha-02"]);
        AddStaleHistory(history, saved!, "Atlas", ["alpha-01", "retired-server"]);
        await File.WriteAllTextAsync(historyFile, history.ToJsonString());

        var directory = Directory
            .CreateDirectory(Path.Combine(context.EvidenceDirectory, "restart"))
            .FullName;
        var restarted = new TerminalSession(context.Fixture, directory);
        var second = new ScenarioContext(context.Fixture, restarted, directory);
        try
        {
            var landing = await restarted.WaitForText("Rerun");
            second.Check(
                "Restart Search",
                "History offers the previous pattern and a rerun action without a completed session",
                Has(landing.Text, "History")
                    && Has(landing.Text, Pattern)
                    && !Has(landing.Text, "Completed"),
                "Landing after process restart",
                landing
            );
            await StartSearch(restarted);
            var results = await WaitForResults(restarted, "Completed", 4);
            second.Check("Rerun from history", "Four results", true, "Four results", results);
            await restarted.Key(Hex1bKey.Escape);
            await restarted.WaitForText("> History");
            for (var index = 0; index < 5; index++)
            {
                await restarted.Key(Hex1bKey.DownArrow);
            }
            await restarted.WaitForText(">     Rerun    MissingAtlas");
            await CheckStaleRerun(
                second,
                "Application MissingAtlas is unavailable",
                "Missing application rerun"
            );
            await restarted.Key(Hex1bKey.Escape);
            await restarted.WaitForText(">     Rerun    MissingAtlas");
            await restarted.Key(Hex1bKey.DownArrow);
            await restarted.Key(Hex1bKey.DownArrow);
            await restarted.WaitForText(">     Rerun    Atlas");
            await CheckStaleRerun(
                second,
                "Unavailable servers: retired-server",
                "Unavailable server rerun"
            );
            await ApplySurvivingServer(second);
            await second.ExitCleanly();
        }
        finally
        {
            await restarted.DisposeAsync();
            Evidence.Playback(directory, restarted.Frames, second.Checks);
            Evidence.WriteJson(Path.Combine(directory, "checks.json"), second.Checks);
        }
        context.Check(
            "Rerun after restart",
            "History and rerun checks pass in the second process",
            second.Checks.All(check => check.Verdict == "PASS"),
            "See restart/playback.html and restart/checks.json"
        );
    }

    private static void AddStaleHistory(
        JsonObject history,
        JsonNode saved,
        string application,
        string[] servers
    )
    {
        var entry = saved.DeepClone();
        var id = $"stale-{application}";
        entry["Id"] = id;
        entry["CreatedAt"] =
            application == "MissingAtlas"
                ? "2025-02-05T00:00:00+00:00"
                : "2025-02-04T00:00:00+00:00";
        entry["Payload"]!["ApplicationName"] = application;
        entry["Payload"]!["SelectedServers"] = new JsonArray(
            servers.Select(server => (JsonNode?)JsonValue.Create(server)).ToArray()
        );
        history.Add(id, entry);
    }

    private static async Task CheckStaleRerun(ScenarioContext context, string error, string check)
    {
        await context.Terminal.Key(Hex1bKey.Enter);
        var form = await context.Terminal.WaitForText(error);
        context.Check(
            check,
            "Correction form retains the pattern, dates and surviving fields",
            Has(form.Text, Pattern)
                && Has(form.Text, "2025-02-03 00:00:00 +00:00")
                && Has(form.Text, "2025-02-04 00:00:00 +00:00")
                && Has(form.Text, "Live")
                && (check != "Unavailable server rerun" || Has(form.Text, "1 selected")),
            "Correction form opened directly",
            form
        );
    }

    private static async Task ApplySurvivingServer(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
        var picker = await terminal.WaitForText("[x] alpha-01");
        await terminal.Key(Hex1bKey.Enter);
        var repaired = await terminal.WaitFor("the corrected server selection", screen =>
            Has(screen, "1 selected")
            && !Has(screen, "Select servers")
            && !Has(screen, "Unavailable servers:")
        );
        context.Check(
            "Apply surviving server selection",
            "Applying the picker keeps alpha-01, clears the stale server error and retains the pattern",
            Has(picker.Text, "[ ] alpha-02") && Has(repaired.Text, Pattern),
            "The picker retains only alpha-01 and the repaired form retains the pattern",
            repaired
        );
    }

    private static void PrepareFailedResults(Fixture fixture)
    {
        Prepare(fixture);
        RecordingEditor.Configure(fixture);
    }

    private static async Task RetainFailedResults(ScenarioContext context)
    {
        var path = Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot, "04.02.2025.zip");
        await File.WriteAllTextAsync(path, "This file is not a ZIP archive.");
        File.SetLastWriteTimeUtc(path, new DateTime(2025, 2, 3, 12, 0, 0, DateTimeKind.Utc));
        var terminal = context.Terminal;
        await StartSearch(terminal);
        var failed = await WaitForResults(terminal, "Failed", 4);
        context.Check(
            "Fail with partial results",
            "A corrupt ZIP produces a search error while four valid results remain",
            Has(failed.Text, "1 error.") && Has(failed.Text, Fixture.FirstEntry),
            "Failure reason and retained files",
            failed
        );
        await terminal.Key(Hex1bKey.F6);
        for (var index = 0; index < 3; index++)
        {
            await terminal.Key(Hex1bKey.DownArrow, Hex1bModifiers.Shift);
        }
        await terminal.WaitForText("4 selected");
        await terminal.Key(Hex1bKey.UpArrow, Hex1bModifiers.Shift);
        var contracted = await terminal.WaitForText("3 selected");
        context.Check(
            "Contract a selection range",
            "Four selected rows contract to three",
            true,
            "3 selected",
            contracted
        );
        await terminal.Key(Hex1bKey.A, Hex1bModifiers.Alt);
        await terminal.WaitForText("4 selected");
        await terminal.Key(Hex1bKey.F6, Hex1bModifiers.Shift);
        await terminal.Type("ALPHA-02");
        var filtered = await terminal.WaitForText("3 hidden");
        context.Check(
            "Filter failed results",
            "One match with three hidden selections",
            Has(filtered.Text, "1 of 4") && Has(filtered.Text, "4 selected"),
            "Filtered failed search",
            filtered
        );
        await terminal.Key(Hex1bKey.Enter);
        var calls = await RecordingEditor.WaitFor(context.Fixture, 4);
        context.Check(
            "Open hidden failed-search selections",
            "Four selected matches dispatch including the three hidden files",
            calls
                .Select(call => Path.GetFileName(call.File))
                .Order(StringComparer.Ordinal)
                .SequenceEqual(
                    new[] { Fixture.FirstEntry, "archived.log", "worker.log", "İzmir 日志.log" }
                ),
            string.Join(", ", calls.Select(call => Path.GetFileName(call.File)))
        );
        var historyPath = Path.Combine(context.Fixture.DirectoryPath, HistoryFile);
        var original = JsonNode
            .Parse(await File.ReadAllTextAsync(historyPath))!
            .AsObject()
            .Single(entry => entry.Key != SeedHistoryId);
        var afterDispatch = await terminal.WaitForText("0 selected");
        File.Delete(path);
        await terminal.Key(Hex1bKey.F6);
        await terminal.Key(Hex1bKey.F6);
        await terminal.Key(Hex1bKey.Enter);
        var rerun = await WaitForResults(terminal, "Completed", 4);
        context.Check(
            "Rerun failed search",
            "The saved request completes with four results after removal of the corrupt ZIP",
            true,
            "Completed with four results",
            rerun
        );
        var historyAfterRerun = JsonNode
            .Parse(await File.ReadAllTextAsync(historyPath))!
            .AsObject();
        var replay = historyAfterRerun.Single(entry =>
            entry.Key != SeedHistoryId && entry.Key != original.Key
        );
        var status = failed
            .Text.Split('\n')
            .First(line => Has(line, "Failed  ·  4 matches"))
            .Trim();
        context.Check(
            "Preserve prior execution snapshot across result actions and rerun",
            "Filtering and dispatch preserve the failed execution status and error, and the rerun records the same request in a new history entry",
            Has(afterDispatch.Text, status)
                && Has(afterDispatch.Text, "1 error.")
                && JsonNode.DeepEquals(original.Value, historyAfterRerun[original.Key])
                && JsonNode.DeepEquals(original.Value!["Payload"], replay.Value!["Payload"]),
            afterDispatch.Text,
            afterDispatch
        );
        await context.ExitCleanly();
    }

    private static void PrepareReplacement(Fixture fixture)
    {
        Prepare(fixture);
        var path = Path.Combine(fixture.DirectoryPath, HistoryFile);
        var history = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        AddStaleHistory(history, history[SeedHistoryId]!, "MissingAtlas", ["alpha-01"]);
        history["stale-MissingAtlas"]!["CreatedAt"] = "2025-02-02T00:00:00+00:00";
        AddStaleHistory(history, history[SeedHistoryId]!, "Atlas", ["alpha-01", "retired-server"]);
        history["stale-Atlas"]!["CreatedAt"] = "2025-02-01T00:00:00+00:00";
        Evidence.WriteJson(path, history);
    }

    private static async Task WithdrawReplacement(ScenarioContext context)
    {
        var terminal = context.Terminal;
        var historyPath = Path.Combine(context.Fixture.DirectoryPath, HistoryFile);
        using var lockFile = new FixtureOplock(
            Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot, Fixture.FirstEntry)
        );
        await StartSearch(terminal);
        await terminal.WaitFor("three results and stalled open", screen =>
            lockFile.OpenIsWaiting && Has(screen, "3 of 3")
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("> History");
        for (var index = 0; index < 5; index++)
        {
            await terminal.Key(Hex1bKey.DownArrow);
        }
        await terminal.WaitForText(">     Rerun    MissingAtlas");
        await CheckStaleRerun(
            context,
            "Application MissingAtlas is unavailable",
            "Correct stale history while a search runs"
        );
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("› Atlas");
        await terminal.Key(Hex1bKey.Enter);
        var corrected = await terminal.WaitFor("the corrected application draft", screen =>
            Has(screen, "Application   Atlas")
            && Has(screen, "2 selected")
            && !Has(screen, "MissingAtlas is unavailable")
        );
        context.Check(
            "Choose a replacement application without submitting",
            "Choosing Atlas repairs the stale application while the original search remains active",
            Has(corrected.Text, Pattern)
                && Has(corrected.Text, "Searching")
                && lockFile.OpenIsWaiting,
            "Repaired draft and original search still active",
            corrected
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText(">     Rerun    MissingAtlas");
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.WaitForText(">     Rerun    Atlas");
        await CheckStaleRerun(
            context,
            "Unavailable servers: retired-server",
            "Correct stale servers while a search runs"
        );
        await ApplySurvivingServer(context);
        await terminal.Key(Hex1bKey.Escape);
        var active = await terminal.WaitForText("Searching    Atlas");
        context.Check(
            "Stale rerun preserves the active search",
            "The original search is still running with three matches",
            Has(active.Text, "3 matches") && lockFile.OpenIsWaiting,
            "The original search remains stalled",
            active
        );
        for (var index = 0; index < 4; index++)
        {
            await terminal.Key(Hex1bKey.UpArrow);
        }
        await terminal.WaitForText(">     Rerun    Atlas");
        await terminal.Key(Hex1bKey.Enter);
        var confirm = await terminal.WaitForText("Cancel the running search and start this one?");
        context.Check(
            "Confirm replacement",
            "Replacement prompts while the original search runs",
            Has(confirm.Text, "Cancel") && Has(confirm.Text, "Confirm"),
            "Confirmation visible",
            confirm
        );
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("Cancellation pending");
        await terminal.Key(Hex1bKey.UpArrow);
        await terminal.Key(Hex1bKey.UpArrow);
        await terminal.Key(Hex1bKey.UpArrow);
        await terminal.WaitForText("> Withdraw replacement");
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitFor("withdrawal during pending cancellation", screen =>
            Has(screen, "Cancellation pending") && !Has(screen, "Withdraw replacement")
        );
        lockFile.Dispose();
        var stopped = await terminal.WaitForText("Cancelled   3 matches");
        context.Check(
            "Withdraw replacement",
            "The original search cancels with three results and only the original execution entered history",
            !Has(stopped.Text, "Searching")
                && JsonNode.Parse(await File.ReadAllTextAsync(historyPath))!.AsObject().Count == 4,
            "Original cancelled and replacement absent from history",
            stopped
        );
        await context.ExitCleanly();
    }

    private static async Task VerifyAcceptedReplacement(ScenarioContext context)
    {
        var terminal = context.Terminal;
        var historyPath = Path.Combine(context.Fixture.DirectoryPath, HistoryFile);
        using var held = HoldFirstResult(context);
        await StartSearch(terminal);
        await terminal.WaitFor("three streamed matches", screen =>
            held.OpenIsWaiting && Has(screen, "3 of 3")
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("> History");
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.WaitForText(">     Rerun");
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("Cancel the running search and start this one?");
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
        var pending = await terminal.WaitForText("Cancellation pending");
        var queued = JsonNode.Parse(await File.ReadAllTextAsync(historyPath))!.AsObject();
        context.Check(
            "Accepted replacement waits for drain",
            "The original is blocked in the file open and only the seed and original executions are in history",
            held.OpenIsWaiting && queued.Count == 2,
            pending.Text,
            pending
        );
        held.Dispose();
        var result = await WaitForResults(terminal, "Completed", 4);
        context.Check(
            "Accepted replacement runs after drain",
            "The replacement completes with four matches and has its own history entry",
            JsonNode.Parse(await File.ReadAllTextAsync(historyPath))!.AsObject().Count == 3,
            result.Text,
            result
        );
        await terminal.Key(Hex1bKey.Escape);
        var landing = await terminal.WaitForText("Cancelled   3 matches");
        context.Check(
            "Retain cancelled original alongside replacement",
            "The cancelled original and completed replacement are both visible",
            Has(landing.Text, "Completed   4 matches"),
            landing.Text,
            landing
        );
        await context.ExitCleanly();
    }

    private static FixtureOplock HoldFirstResult(ScenarioContext context) =>
        new(Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot, Fixture.FirstEntry));

    private static async Task VerifyStreaming(ScenarioContext context)
    {
        var terminal = context.Terminal;
        using var held = HoldFirstResult(context);
        await StartSearch(terminal);
        await terminal.WaitFor("three streamed matches", screen =>
            held.OpenIsWaiting && Has(screen, "3 of 3")
        );
        await terminal.Type("worker.log");
        await terminal.WaitForText("1 of 3");
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("3 of 3");
        await terminal.Type("worker.log");
        await terminal.WaitForText("1 of 3");
        await terminal.Key(Hex1bKey.Tab);
        var running = await terminal.WaitFor(
            "running scan counts and at least one elapsed second",
            screen =>
                Has(screen, "1 selected")
                && System.Text.RegularExpressions.Regex.IsMatch(
                    screen,
                    @"Searching  ·  3 matches  ·  [1-9]\d* scanned  ·  00:00:(?!00)\d\d"
                )
        );
        await terminal.Key(Hex1bKey.Escape);
        var before = await terminal.WaitForText("› [x] worker.log");
        context.Check(
            "Stream counts and elapsed time while held",
            "Three matches, positive scanned count, elapsed time and a selected worker.log while the fourth file is blocked",
            held.OpenIsWaiting,
            running.Text,
            running
        );
        held.Dispose();
        var done = await WaitForResults(terminal, "Completed", 4);
        context.Check(
            "Preserve highlight and selection across streamed append",
            "The fourth match appears unselected and worker.log remains highlighted",
            Has(before.Text, "› [x] worker.log")
                && Has(done.Text, "› [x] worker.log")
                && Has(done.Text, $"[ ] {Fixture.FirstEntry}")
                && Has(done.Text, "1 selected"),
            done.Text,
            done
        );
        await terminal.Key(Hex1bKey.Enter);
        var calls = await RecordingEditor.WaitFor(context.Fixture, 1);
        context.Check(
            "Dispatch the streamed selection",
            "Only worker.log is sent to the editor",
            calls.Length == 1 && Path.GetFileName(calls[0].File) == "worker.log",
            string.Join(", ", calls.Select(call => call.File))
        );
        await context.ExitCleanly();
    }

    internal static async Task StartSearch(TerminalSession terminal)
    {
        await terminal.WaitForText("Rerun");
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.WaitForText(">     Rerun");
        await terminal.Key(Hex1bKey.Enter);
    }

    private static async Task RetainAndCloseSessions(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await StartSearch(terminal);
        for (var session = 1; session < 6; session++)
        {
            await WaitForResults(terminal, "Completed", 4);
            await terminal.Key(Hex1bKey.Escape);
            await terminal.WaitForText("> History");
            await terminal.Key(Hex1bKey.DownArrow);
            await terminal.WaitForText(">     Rerun");
            await terminal.Key(Hex1bKey.Enter);
        }
        await WaitForResults(terminal, "Completed", 4);
        await terminal.Key(Hex1bKey.Escape);
        var landing = await terminal.WaitForText("Completed   4 matches");
        context.Check(
            "Retain the five newest completed sessions",
            "Five completed sessions after six searches",
            CompletedSessions(landing.Text) == 5,
            $"{CompletedSessions(landing.Text)} completed sessions",
            landing
        );
        await terminal.Key(Hex1bKey.UpArrow);
        await terminal.Key(Hex1bKey.UpArrow);
        await terminal.WaitForText("Alt+W Close session");
        await terminal.Key(Hex1bKey.W, Hex1bModifiers.Alt);
        var closed = await terminal.WaitFor("four completed sessions", text =>
            CompletedSessions(text) == 4
        );
        context.Check("Close one session", "Four sessions remain", true, "Four sessions", closed);
        await terminal.Key(Hex1bKey.W, Hex1bModifiers.Alt | Hex1bModifiers.Shift);
        var cleared = await terminal.WaitFor("history with no completed sessions", text =>
            Has(text, "Rerun") && CompletedSessions(text) == 0
        );
        context.Check(
            "Clear completed sessions",
            "History still offers rerun",
            true,
            "Rerun is visible",
            cleared
        );
        await context.ExitCleanly();
    }

    private static int MarkedRow(Frame frame)
    {
        var rows = frame
            .Text.Split('\n')
            .Where(line => Has(line, "[ ]") || Has(line, "[x]"))
            .ToArray();
        return Array.FindIndex(rows, line => Has(line, "›"));
    }

    private static int CompletedSessions(string screen) =>
        screen.Split('\n').Count(line => Has(line, "Completed   4 matches"));

    private static Task<Frame> WaitForResults(TerminalSession terminal, string status, int count) =>
        terminal.WaitFor($"{status} with {count} results", text =>
            Has(text, status) && Has(text, $"{count} of {count}")
        );

    internal static string ExecutionStatus(Frame frame, string state, int count) =>
        frame.Text.Split('\n').First(line => Has(line, $"{state}  ·  {count} matches")).Trim();

    internal static async Task OpenPreviousSession(TerminalSession terminal, string label)
    {
        var landing = await terminal.WaitForText("Enter  Open or edit");
        var rows = landing.Text.Split('\n');
        var focused = Array.FindIndex(rows, line =>
            line.TrimStart().StartsWith("> ", StringComparison.Ordinal)
        );
        var first = Array.FindIndex(rows, line => Has(line, "New search   Windows server logs"));
        if (focused < 0 || first < 0 || first + 2 >= rows.Length || !Has(rows[first + 2], label))
        {
            throw new InvalidDataException("The prior session is missing from the Search landing.");
        }
        var distance = first + 2 - focused;
        for (var index = 0; index < Math.Abs(distance); index++)
        {
            await terminal.Key(distance < 0 ? Hex1bKey.UpArrow : Hex1bKey.DownArrow);
        }
        await terminal.WaitFor($"the highlighted prior {label} session", screen =>
            screen
                .Split('\n')[first + 2]
                .TrimStart()
                .StartsWith($"> {label}", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.Enter);
    }

    private static bool Has(string screen, string text) =>
        screen.Contains(text, StringComparison.Ordinal);
}

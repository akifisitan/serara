using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hex1b.Input;

namespace Serara.Verification;

internal static class ActivityScenarios
{
    public static Scenario Dispatch { get; } =
        new(
            "ACT-001",
            "Activity shows a failed dispatch and accepts manual resubmission",
            "full",
            Run,
            Prepare
        );
    public static Scenario ArchiveEntry { get; } =
        new(
            "ACT-002",
            "A matching ZIP entry opens as text",
            "full",
            OpenArchiveEntry,
            PrepareArchiveEntry
        );
    public static Scenario ConfirmationAndRetention { get; } =
        new(
            "ACT-003",
            "Confirm hidden selections and retain active Activity rows",
            "full",
            VerifyConfirmationAndRetention,
            PrepareConfirmationAndRetention,
            RequiresNtfs: true
        );
    public static Scenario FailureReasons { get; } =
        new(
            "ACT-007",
            "File operation errors preserve original and resolved paths",
            "full",
            VerifyFailures,
            PrepareFailures,
            RequiresNtfs: true
        );

    private static void PrepareFailures(Fixture fixture)
    {
        PrepareArchiveEntry(fixture);
        var configPath = Path.Combine(fixture.DirectoryPath, "config.json");
        var config = JsonNode.Parse(File.ReadAllText(configPath))!;
        config["FileOpening"]!["Editor"]!["Executable"] = Path.Combine(
            fixture.DirectoryPath,
            "absent-editor.exe"
        );
        var invalid = Path.Combine(fixture.DirectoryPath, "invalid-viewer.exe");
        File.WriteAllText(invalid, "This file is deliberately not an executable.");
        config["FileOpening"]!["ArchiveViewer"]!["Executable"] = invalid;
        Evidence.WriteJson(configPath, config);
    }

    private static async Task VerifyFailures(ScenarioContext context)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException();
        }
        var terminal = context.Terminal;
        var root = Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot);
        var archive = Path.Combine(root, "03.02.2025.zip");
        await ExplorerScenarios.OpenLive(context);
        var denied = new FileInfo(Path.Combine(root, Fixture.FirstEntry));
        var restricted = denied.GetAccessControl();
        using var identity = WindowsIdentity.GetCurrent();
        var rule = new FileSystemAccessRule(
            identity.User!,
            FileSystemRights.ReadData,
            AccessControlType.Deny
        );
        restricted.AddAccessRule(rule);
        denied.SetAccessControl(restricted);
        try
        {
            await OpenInExplorer(Fixture.FirstEntry, "Access denied", denied.FullName);
        }
        finally
        {
            restricted.RemoveAccessRuleSpecific(rule);
            denied.SetAccessControl(restricted);
        }
        await OpenInExplorer(Fixture.FirstEntry, "Executable not found", denied.FullName);
        await OpenInExplorer(Path.GetFileName(archive), "Could not launch", archive);

        await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
        await terminal.WaitForText("Rerun");
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.WaitForText(">     Rerun");
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("archived.log");
        await terminal.Type("archived.log");
        await terminal.WaitForText("1 of 4");
        await File.WriteAllTextAsync(archive, "corrupt ZIP after discovering its entry");
        await terminal.Key(Hex1bKey.Enter);
        await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
        await CheckPaths("Archive extraction failed", archive, "Unavailable");
        await context.ExitCleanly();

        async Task OpenInExplorer(string name, string reason, string path)
        {
            await terminal.Type(name);
            await terminal.WaitForText("1 of ");
            await terminal.Key(Hex1bKey.Enter);
            await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
            await CheckPaths(reason, path, path);
            await terminal.Key(Hex1bKey.Escape);
            await terminal.WaitFor("closed Activity details", screen =>
                !screen.Contains("Resolved", StringComparison.Ordinal)
            );
            await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
            await terminal.WaitForText("Esc parent");
            await terminal.Key(Hex1bKey.Escape);
            await terminal.WaitFor("unfiltered Explorer listing", screen =>
                !screen.Contains("1 of ", StringComparison.Ordinal)
                && screen.Contains("Esc parent", StringComparison.Ordinal)
            );
        }

        async Task CheckPaths(string reason, string original, string resolved)
        {
            await terminal.WaitForText(reason);
            await terminal.Key(Hex1bKey.D, Hex1bModifiers.Alt);
            var details = await terminal.WaitFor("complete Activity path details", screen =>
                HasPaths(screen, original, resolved)
            );
            context.Check(
                reason,
                "The failure identifies its category and displays the original and resolved paths when available",
                details.Text.Contains(reason, StringComparison.Ordinal),
                details.Text,
                details
            );
        }
    }

    public static void Prepare(Fixture fixture) => RecordingEditor.Configure(fixture);

    public static void PrepareArchiveEntry(Fixture fixture)
    {
        SearchScenarios.Prepare(fixture);
        Prepare(fixture);
    }

    private static void PrepareConfirmationAndRetention(Fixture fixture)
    {
        LifecycleScenarios.ConfigureSingleFileSlot(fixture);
        var path = Path.Combine(fixture.DirectoryPath, "config.json");
        var config = JsonNode.Parse(File.ReadAllText(path))!;
        config["Ui"]!["OpenConfirmationThreshold"] = 2;
        config["FileOpening"]!["FinishedOperationLimit"] = 1;
        File.WriteAllText(path, config.ToJsonString());
        File.WriteAllText(BatchFile(fixture, 1), "first");
        File.WriteAllText(BatchFile(fixture, 2), "second");
    }

    private static string BatchFile(Fixture fixture, int index) =>
        Path.Combine(fixture.DirectoryPath, Fixture.LiveRoot, $"batch-{index}.log");

    private static async Task VerifyConfirmationAndRetention(ScenarioContext context)
    {
        await ExplorerScenarios.OpenLive(context);
        var terminal = context.Terminal;
        await terminal.Key(Hex1bKey.Enter);
        await RecordingEditor.WaitFor(context.Fixture, 1);
        await terminal.Type("batch-");
        await terminal.WaitForText("2 of 6");
        await terminal.Key(Hex1bKey.A, Hex1bModifiers.Alt);
        await terminal.WaitForText("2 selected");
        await terminal.Type("2");
        await terminal.WaitForText("2 selected   ·   1 hidden");
        await terminal.Key(Hex1bKey.Enter);
        var confirmation = await terminal.WaitForText("Open 2 files?");
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitFor("the cancelled confirmation to close", screen =>
            screen.Contains("2 selected   ·   1 hidden", StringComparison.Ordinal)
            && !screen.Contains("Open 2 files?", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
        var noNewRows = await terminal.WaitForText("Activity    0 queued   0 opening   1 opened");
        context.Check(
            "Confirmation counts hidden files and defaults to Cancel",
            "At the configured threshold of two, the prompt reports one hidden file and Enter submits neither file",
            confirmation.Text.Contains("1 hidden by the filter", StringComparison.Ordinal)
                && !noNewRows.Text.Contains("batch-", StringComparison.Ordinal)
                && RecordingEditor.Read(context.Fixture).Length == 1,
            confirmation.Text,
            confirmation
        );
        using var first = new FixtureOplock(BatchFile(context.Fixture, 1));
        using var second = new FixtureOplock(BatchFile(context.Fixture, 2));
        await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
        await terminal.WaitForText("2 selected   ·   1 hidden");
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("Open 2 files?");
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitFor("confirmation to close and dispatch to begin", screen =>
            !screen.Contains("Open 2 files?", StringComparison.Ordinal)
            && (first.OpenIsWaiting || second.OpenIsWaiting)
        );
        await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
        await terminal.WaitFor("one queued, one opening and one previously opened", screen =>
            screen.Contains("Activity    1 queued   1 opening   1 opened", StringComparison.Ordinal)
            && (first.OpenIsWaiting || second.OpenIsWaiting)
        );
        await terminal.Key(Hex1bKey.X, Hex1bModifiers.Alt | Hex1bModifiers.Shift);
        var active = await terminal.WaitForText("1 queued   1 opening   0 opened");
        context.Check(
            "Clear finished keeps queued and opening files",
            "The old success disappears while both active files remain",
            active.Text.Contains("batch-1.log", StringComparison.Ordinal)
                && active.Text.Contains("batch-2.log", StringComparison.Ordinal)
                && !active.Text.Contains(Fixture.FirstEntry, StringComparison.Ordinal),
            active.Text,
            active
        );
        var newest = first.OpenIsWaiting ? 2 : 1;
        var older = newest == 2 ? 1 : 2;
        first.Dispose();
        second.Dispose();
        var calls = await RecordingEditor.WaitFor(context.Fixture, 3);
        var retained = await terminal.WaitFor("only the most recent success remains", screen =>
            screen.Contains("0 queued   0 opening   1 opened", StringComparison.Ordinal)
            && screen.Contains($"batch-{newest}.log", StringComparison.Ordinal)
        );
        Evidence.WriteJson(Path.Combine(context.EvidenceDirectory, "dispatch.json"), calls);
        context.Check(
            "Keep the newest finished file at the configured limit",
            "Both selected files dispatch exactly once and only the newest finished row remains",
            !retained.Text.Contains($"batch-{older}.log", StringComparison.Ordinal)
                && calls.Length == 3
                && calls.Count(call => call.File == BatchFile(context.Fixture, 1)) == 1
                && calls.Count(call => call.File == BatchFile(context.Fixture, 2)) == 1,
            retained.Text,
            retained
        );
        await context.ExitCleanly();
    }

    private static async Task OpenArchiveEntry(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await terminal.WaitForText("Rerun");
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.Key(Hex1bKey.DownArrow);
        await terminal.WaitForText(">     Rerun");
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("archived.log");
        await terminal.Type("archived.log");
        await terminal.WaitForText("1 of 4");
        await terminal.Key(Hex1bKey.Enter);
        var calls = await RecordingEditor.WaitFor(context.Fixture, 1);
        var extracted = Directory.GetFiles(
            Path.Combine(context.Fixture.DirectoryPath, "SearchResults"),
            "archived.log",
            SearchOption.AllDirectories
        );
        var exactBytes =
            extracted.Length == 1
            && (await File.ReadAllBytesAsync(extracted[0])).SequenceEqual(
                "known-match\n"u8.ToArray()
            );
        var dispatches = JsonSerializer.Serialize(calls, Evidence.Json);
        await File.WriteAllTextAsync(
            Path.Combine(context.EvidenceDirectory, "dispatch.json"),
            dispatches
        );
        context.Check(
            "Materialize and dispatch a ZIP entry",
            "The text editor receives the extracted archived.log with the original entry bytes",
            exactBytes
                && calls.Length == 1
                && calls[0].Kind == "editor"
                && calls[0].File == extracted[0]
                && calls[0].Literal == RecordingEditor.LiteralArgument
                && calls[0].Directory == context.Fixture.DirectoryPath,
            dispatches
        );
        await context.ExitCleanly();
    }

    private static async Task Run(ScenarioContext context)
    {
        await ExplorerScenarios.OpenLive(context);
        var terminal = context.Terminal;
        var root = Path.Combine(context.Fixture.DirectoryPath, Fixture.LiveRoot);
        var log = Path.Combine(root, "İzmir 日志.log");
        var archive = Path.Combine(root, "bundle.zip");
        await Filter("zmir");
        await terminal.Key(Hex1bKey.Tab);
        await terminal.WaitForText("1 selected");
        var contents = await File.ReadAllBytesAsync(log);
        File.Delete(log);
        try
        {
            await terminal.Key(Hex1bKey.Enter);
            await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
            var failure = await terminal.WaitForText("File missing");
            context.Check(
                "Disappearing file",
                "Activity shows the missing file as failed and the editor receives no dispatch",
                failure.Text.Contains("Failed", StringComparison.Ordinal)
                    && RecordingEditor.Read(context.Fixture).Length == 0,
                "Activity reported a missing file with no recorder invocation",
                failure
            );
            var detailWidth = Math.Max(200, log.Length + 16);
            terminal.Resize(detailWidth, 45);
            await terminal.WaitFor("Activity resized for the complete Unicode path", screen =>
                screen.Split('\n')[0].Length == detailWidth
            );
            await terminal.Key(Hex1bKey.D, Hex1bModifiers.Alt);
            var details = await terminal.WaitFor("missing-file details", screen =>
                HasPaths(screen, log, log)
            );
            context.Check(
                "Missing file retains both paths",
                "The disappeared log retains its original and resolved paths in Activity details",
                details.Text.Contains("File missing", StringComparison.Ordinal),
                details.Text,
                details
            );
            await terminal.Key(Hex1bKey.Escape);
            await terminal.WaitFor("missing-file details close", screen =>
                !screen.Contains("Resolved", StringComparison.Ordinal)
            );
        }
        finally
        {
            await File.WriteAllBytesAsync(log, contents);
        }

        await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
        var selected = await terminal.WaitForText("1 selected");
        context.Check(
            "Failed selection retained",
            "The failed file remains selected for manual resubmission",
            selected.Text.Contains("zmir", StringComparison.Ordinal),
            "1 selected in the original filtered listing",
            selected
        );
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("0 selected");
        await RecordingEditor.WaitFor(context.Fixture, 1);

        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("4 of 4");
        await Filter("bundle.zip");
        await terminal.Key(Hex1bKey.Enter);
        var calls = await RecordingEditor.WaitFor(context.Fixture, 2);
        await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
        var opened = await terminal.WaitForText("2 opened");
        var dispatches = JsonSerializer.Serialize(calls, Evidence.Json);
        await File.WriteAllTextAsync(
            Path.Combine(context.EvidenceDirectory, "dispatch.json"),
            dispatches
        );
        context.Check(
            "Editor and archive arguments",
            "The editor receives the Unicode log path once and the archive viewer receives the ZIP path once",
            calls.Length == 2
                && calls[0].Kind == "editor"
                && calls[0].File == log
                && calls[1].Kind == "archive"
                && calls[1].File == archive
                && calls.All(call =>
                    call.Literal == RecordingEditor.LiteralArgument
                    && call.Directory == context.Fixture.DirectoryPath
                ),
            dispatches,
            opened
        );

        await terminal.Key(Hex1bKey.X, Hex1bModifiers.Alt | Hex1bModifiers.Shift);
        var cleared = await terminal.WaitForText("Open files from Search or Explorer");
        context.Check(
            "Clear finished Activity",
            "The finished operations disappear",
            true,
            "Activity is empty",
            cleared
        );
        await context.ExitCleanly();

        async Task Filter(string text)
        {
            await terminal.Type(text);
            await terminal.WaitFor("one filtered entry", screen =>
                screen.Contains("1 of ", StringComparison.Ordinal)
                && screen.Contains(text, StringComparison.Ordinal)
            );
        }
    }

    internal static bool HasPaths(string screen, string original, string resolved)
    {
        var content = string.Concat(screen.Split('\n').Select(line => line.Trim()))
            .Replace("Original  ", "Original", StringComparison.Ordinal)
            .Replace("Resolved  ", "Resolved", StringComparison.Ordinal);
        return content.Contains($"Original{original}", StringComparison.Ordinal)
            && content.Contains($"Resolved{resolved}", StringComparison.Ordinal);
    }
}

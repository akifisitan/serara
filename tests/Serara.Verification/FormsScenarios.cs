using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Hex1b.Input;

namespace Serara.Verification;

internal static class FormsScenarios
{
    public static Scenario Validation { get; } =
        new("FRM-001", "Invalid search form stays editable", "full", VerifyValidation);
    public static Scenario Authentication { get; } =
        new(
            "FRM-002",
            "Sequential credential rejection",
            "full",
            VerifyAuthentication,
            StartDependency: PrepareAuthentication
        );
    public static Scenario DraftPicker { get; } =
        new("FRM-003", "Server picker survives workspace changes", "full", VerifyDraftPicker);
    public static Scenario MetadataCache { get; } =
        new(
            "FRM-004",
            "Load Confluence metadata and reuse its cache after restart",
            "full",
            VerifyMetadataCache,
            StartDependency: PrepareAuthentication
        );
    public static Scenario DateValidation { get; } =
        new(
            "FRM-005",
            "Validate and correct a date while editing a compact draft",
            "full",
            VerifyDateValidation
        );
    public static Scenario MetadataFailures { get; } =
        new(
            "FRM-006",
            "Metadata timeout, delayed expiry and malformed response",
            "full",
            VerifyMetadataFailures,
            StartDependency: PrepareAuthentication
        );
    public static Scenario MetadataCancellation { get; } =
        new(
            "FRM-007",
            "Cancel an in-flight metadata request",
            "full",
            VerifyMetadataCancellation,
            StartDependency: PrepareSlowAuthentication
        );
    public static Scenario MetadataRefusal { get; } =
        new(
            "FRM-008",
            "Metadata connection refusal",
            "full",
            VerifyMetadataRefusal,
            StartDependency: PrepareSlowAuthentication
        );
    public static Scenario MetadataHttpError { get; } =
        new(
            "FRM-009",
            "Metadata HTTP server error",
            "full",
            VerifyMetadataHttpError,
            StartDependency: PrepareSlowAuthentication
        );
    public static Scenario DeferredCredentialRetry { get; } =
        new(
            "FRM-010",
            "A sequential credential retry waits for the exit confirmation",
            "full",
            VerifyDeferredCredentialRetry,
            StartDependency: PrepareSlowAuthentication
        );

    private static readonly ConditionalWeakTable<Fixture, TcpListener> AuthenticationListeners =
        new();

    public static IDisposable PrepareAuthentication(Fixture fixture) =>
        PrepareAuthentication(fixture, 1000);

    private static IDisposable PrepareSlowAuthentication(Fixture fixture) =>
        PrepareAuthentication(fixture, 8000);

    private static IDisposable PrepareAuthentication(Fixture fixture, int timeoutMs)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var path = Path.Combine(fixture.DirectoryPath, "config.json");
            var config = JsonNode.Parse(File.ReadAllText(path))!;
            config["ConfluenceOptions"]!["ConfluenceHttpClientFactoryOptions"]!["BaseUrl"] =
                $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
            config["ConfluenceOptions"]!["ConfluenceHttpClientFactoryOptions"]!["TimeoutMs"] =
                timeoutMs;
            File.WriteAllText(path, config.ToJsonString());
            File.Delete(Path.Combine(fixture.DirectoryPath, "local-metadata.json"));
            AuthenticationListeners.Add(fixture, listener);
            return listener;
        }
        catch
        {
            listener.Stop();
            throw;
        }
    }

    private static async Task VerifyValidation(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await terminal.WaitForText("New search");
        await terminal.Key(Hex1bKey.N, Hex1bModifiers.Alt);
        await terminal.WaitForText("Start search");
        for (var field = 0; field < 7; field++)
        {
            await terminal.Key(Hex1bKey.Tab);
        }
        await terminal.Key(Hex1bKey.Enter);
        var errors = await terminal.WaitForText("An application must be selected");
        context.Check(
            "Submit incomplete draft",
            "Application and pattern errors appear together",
            errors.Text.Contains("Search pattern must not be empty", StringComparison.Ordinal),
            errors.Text,
            errors
        );
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("Atlas");
        await terminal.Key(Hex1bKey.Enter);
        var updated = await terminal.WaitForText("2 selected");
        context.Check(
            "Correct application",
            "Atlas loads both default servers and clears the application error",
            updated.Text.Contains("Atlas", StringComparison.Ordinal)
                && !updated.Text.Contains(
                    "An application must be selected",
                    StringComparison.Ordinal
                ),
            updated.Text,
            updated
        );
        await context.ExitCleanly();
    }

    private static async Task VerifyDraftPicker(ScenarioContext context)
    {
        var terminal = context.Terminal;
        await terminal.WaitForText("New search");
        await terminal.Key(Hex1bKey.N, Hex1bModifiers.Alt);
        await terminal.WaitForText("Start search");
        await terminal.Type(" ");
        await terminal.WaitForText("Atlas");
        await terminal.Key(Hex1bKey.Enter);
        var strategy = await terminal.WaitForText("2 selected");
        context.Check(
            "Show small strategy choices inline",
            "Live, Archive and Both appear together in the form",
            strategy
                .Text.Split('\n')
                .Any(line =>
                    line.Contains("Live", StringComparison.Ordinal)
                    && line.Contains("Archive", StringComparison.Ordinal)
                    && line.Contains("Both", StringComparison.Ordinal)
                ),
            strategy.Text,
            strategy
        );

        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("Select servers");
        await terminal.Type("alpha-02");
        await WaitForFilteredServer(terminal);
        await terminal.Key(Hex1bKey.Tab);
        await terminal.WaitForText("[ ] alpha-02");
        await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
        await terminal.WaitForText("Explorer · Choose application");
        await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
        var restored = await terminal.WaitForText("Select servers");
        context.Check(
            "Return to the server picker",
            "The filter and uncommitted deselection survive a workspace change",
            restored.Text.Contains("[ ] alpha-02", StringComparison.Ordinal)
                && !restored.Text.Contains("alpha-01", StringComparison.Ordinal),
            restored.Text,
            restored
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("[x] alpha-01");
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitFor("the form with both committed servers", screen =>
            screen.Contains("2 selected", StringComparison.Ordinal)
            && !screen.Contains("Select servers", StringComparison.Ordinal)
        );
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("Select servers");
        await terminal.Type("alpha-02");
        await WaitForFilteredServer(terminal);
        await terminal.Key(Hex1bKey.Tab);
        await terminal.WaitForText("[ ] alpha-02");
        await terminal.Key(Hex1bKey.Enter);
        var applied = await terminal.WaitForText("1 selected");
        context.Check(
            "Discard and apply picker changes",
            "The first Escape clears the filter, the second discards the edit, and Enter applies the next edit",
            true,
            "Both servers after Escape and one server after Enter.",
            applied
        );
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.RightArrow);
        var changedStrategy = await terminal.WaitForText("[x] Archive");
        context.Check(
            "Change strategy inline with arrow keys",
            "Right selects Archive while all options stay in the form",
            changedStrategy.Text.Contains("[ ] Live", StringComparison.Ordinal)
                && changedStrategy.Text.Contains("[ ] Both", StringComparison.Ordinal),
            changedStrategy.Text,
            changedStrategy
        );
        for (var field = 0; field < 4; field++)
        {
            await terminal.Key(Hex1bKey.Tab);
        }
        await terminal.Type("draft-pattern");
        await terminal.WaitForText("draft-pattern");
        for (var field = 0; field < 6; field++)
        {
            await terminal.Key(Hex1bKey.Tab, Hex1bModifiers.Shift);
        }
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("› Atlas");
        await terminal.Key(Hex1bKey.UpArrow);
        var wrapped = await terminal.WaitForText("› Boreal");
        context.Check(
            "Wrap application picker at its first row",
            "Up from Atlas highlights Boreal",
            true,
            wrapped.Text,
            wrapped
        );
        await terminal.Key(Hex1bKey.Enter);
        var changed = await terminal.WaitForText("Application   Boreal");
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
        var boreal = await terminal.WaitForText("[x] beta-01");
        context.Check(
            "Changing application resets servers and keeps the pattern",
            "Boreal supplies its checked beta-01 server and the draft keeps the edited pattern",
            changed.Text.Contains("1 selected", StringComparison.Ordinal)
                && changed.Text.Contains("draft-pattern", StringComparison.Ordinal)
                && !boreal.Text.Contains("alpha-02", StringComparison.Ordinal),
            boreal.Text,
            boreal
        );
        await context.ExitCleanly();
    }

    private static async Task VerifyDateValidation(ScenarioContext context)
    {
        const string dateError = "Use yyyy-MM-dd HH:mm:ss";
        const string corrected = "2025-02-03 00:00:00 +00:00";
        const string toDate = "2025-02-03 01:00:00 +00:00";
        var terminal = context.Terminal;
        await terminal.WaitForText("New search");
        terminal.Resize(80, 24);
        await terminal.Key(Hex1bKey.N, Hex1bModifiers.Alt);
        await terminal.WaitForText("Application   Choose...");
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("› Atlas");
        await terminal.Key(Hex1bKey.Enter);
        await terminal.WaitForText("2 selected");
        var initial = await terminal.WaitForText("From");
        for (var field = 0; field < 4; field++)
        {
            await terminal.Key(Hex1bKey.Tab);
        }
        await ReplaceDate("invalid-date");
        var editing = await terminal.WaitFor(
            "the invalid From input while it is being edited",
            screen =>
                screen.Contains("invalid-date", StringComparison.Ordinal)
                && screen
                    .Split('\n')
                    .Any(line => line.TrimStart().StartsWith("To", StringComparison.Ordinal))
        );
        await terminal.Key(Hex1bKey.Tab);
        await ReplaceDate(toDate);
        var invalid = await terminal.WaitFor(
            "the malformed From value alongside the new To date",
            screen =>
                screen.Split('\n').Any(line => line.Trim() == "invalid-date")
                && screen.Split('\n').Any(line => line.Trim() == toDate)
        );
        var showedError = invalid.Text.Contains(dateError, StringComparison.Ordinal);
        context.Check(
            "Date validation appears on blur",
            "From starts with a date, and Tab leaves the malformed date visible with an inline format error",
            initial
                .Text.Split('\n')
                .Any(line =>
                    DateTimeOffset.TryParseExact(
                        line.Trim(),
                        "yyyy-MM-dd HH:mm:ss zzz",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out _
                    )
                )
                && !editing.Text.Contains(dateError, StringComparison.Ordinal)
                && showedError,
            invalid.Text,
            invalid
        );
        await terminal.Key(Hex1bKey.Tab, Hex1bModifiers.Shift);
        await ReplaceDate(corrected);
        var fixedDate = await terminal.WaitFor(
            "corrected date with its error cleared before blur",
            screen =>
                screen.Contains(corrected, StringComparison.Ordinal)
                && !screen.Contains(dateError, StringComparison.Ordinal)
        );
        context.Check(
            "Correct an invalid date before leaving its field",
            "The corrected date remains in view and its format error clears during editing",
            showedError && fixedDate.Width == 80 && fixedDate.Height == 24,
            fixedDate.Text,
            fixedDate
        );
        const string laterToDate = "2025-02-03 02:00:00 +00:00";
        await terminal.Key(Hex1bKey.Enter);
        await ReplaceDate(laterToDate);
        var entered = await terminal.WaitFor(
            "both dates after Enter moves from From to To",
            screen =>
                screen.Split('\n').Any(line => line.Trim() == corrected)
                && screen.Split('\n').Any(line => line.Trim() == laterToDate)
        );
        context.Check(
            "Enter advances between date inputs",
            "Enter leaves the corrected From date intact and the next edit goes into To",
            !entered.Text.Contains(dateError, StringComparison.Ordinal),
            entered.Text,
            entered
        );
        await terminal.Key(Hex1bKey.Tab, Hex1bModifiers.Shift);
        terminal.Resize(70, 14);
        await ReplaceDate("invalid-date");
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Tab);
        await terminal.WaitForText("Start search");
        await terminal.Key(Hex1bKey.Enter, Hex1bModifiers.Control);
        var scrolled = await terminal.WaitFor(
            "the focused invalid From input after submitting",
            HasFocusedDateError
        );
        context.Check(
            "Scroll the invalid field into view on Ctrl+Enter",
            "The compact form returns to the malformed From date and shows its validation error",
            scrolled.Width == 70 && scrolled.Height == 14,
            scrolled.Text,
            scrolled
        );

        await terminal.Key(Hex1bKey.Home);
        await terminal.Key(Hex1bKey.RightArrow);
        await terminal.Type("x");
        var beforeSwitch = await terminal.WaitForText("ixnvalid-date");
        await File.WriteAllTextAsync(
            Path.Combine(context.EvidenceDirectory, "form-viewport-before.txt"),
            beforeSwitch.Text
        );
        await terminal.Key(Hex1bKey.D3, Hex1bModifiers.Alt);
        await terminal.WaitForText("Open files from Search or Explorer");
        await terminal.Key(Hex1bKey.D1, Hex1bModifiers.Alt);
        var beforeViewport = beforeSwitch.Text.Split('\n').Skip(2).Take(10).ToArray();
        var returned = await terminal.WaitFor("the restored form viewport", screen =>
            beforeViewport.SequenceEqual(screen.Split('\n').Skip(2).Take(10))
        );
        context.Check(
            "Restore the compact form viewport",
            "All ten body rows return to their original screen positions after switching workspaces",
            true,
            returned.Text,
            returned
        );
        await terminal.Type("y");
        var editedAfterSwitch = await terminal.WaitForText("ixynvalid-date");
        context.Check(
            "Restore compact draft and logical focus",
            "The malformed From value, caret column and inline error survive the workspace switch",
            returned.Width == 70
                && returned.Height == 14
                && returned.Text.Contains(dateError, StringComparison.Ordinal)
                && editedAfterSwitch.Text.Contains(dateError, StringComparison.Ordinal),
            editedAfterSwitch.Text,
            editedAfterSwitch
        );
        await context.ExitCleanly();

        bool HasFocusedDateError(string screen) =>
            HasFocusedDate(screen) && screen.Contains(dateError, StringComparison.Ordinal);

        bool HasFocusedDate(string screen)
        {
            using var state = terminal.Snapshot();
            var lines = screen.Split('\n');
            return state.CursorVisible
                && state.CursorY >= 0
                && state.CursorY < lines.Length
                && lines[state.CursorY].Contains("invalid-date", StringComparison.Ordinal);
        }

        async Task ReplaceDate(string value)
        {
            await terminal.Key(Hex1bKey.Home);
            await terminal.Key(Hex1bKey.End, Hex1bModifiers.Shift);
            await terminal.Type(value);
        }
    }

    private static Task<Frame> WaitForFilteredServer(TerminalSession terminal) =>
        terminal.WaitFor("only the checked alpha-02 server", screen =>
            screen.Contains("[x] alpha-02", StringComparison.Ordinal)
            && !screen.Contains("alpha-01", StringComparison.Ordinal)
        );

    private static async Task VerifyAuthentication(ScenarioContext context)
    {
        const string username = "fixture-user";
        var terminal = context.Terminal;
        var listener = AuthenticationListeners.GetValue(context.Fixture, _ =>
            throw new InvalidOperationException("Authentication fixture was not prepared.")
        );
        await terminal.WaitForText("Authentication required");
        await terminal.Key(Hex1bKey.D2, Hex1bModifiers.Alt);
        var locked = await terminal.WaitForText("Authentication required");
        context.Check(
            "Credential prompt blocks workspace switching",
            "Search remains the foreground workspace",
            locked.Text.Contains("› Search", StringComparison.Ordinal),
            locked.Text,
            locked
        );

        await terminal.Type(username);
        await terminal.Key(Hex1bKey.Tab);
        foreach (var password in new[] { "fixture-pass-one", "fixture-pass-two" })
        {
            await terminal.Type(password + "x");
            await terminal.WaitFor("the initial password mask", screen =>
                screen.Count(character => character == '•') == password.Length + 1
            );
            await terminal.Key(Hex1bKey.Backspace);
            var masked = await terminal.WaitFor("the edited password mask", screen =>
                screen.Count(character => character == '•') == password.Length
            );
            context.Check(
                "Password stays masked after editing",
                "Username is visible and password is masked",
                masked.Text.Contains(username, StringComparison.Ordinal)
                    && !masked.Text.Contains(password, StringComparison.Ordinal),
                "Synthetic password checked against visible terminal contents.",
                masked
            );

            var request = RespondToMetadataRequest(listener, username, password);
            await terminal.Key(Hex1bKey.Tab);
            await terminal.Key(Hex1bKey.Enter);
            context.Check(
                "Explicit credential submission",
                "One request carries the expected synthetic credentials",
                await request,
                "Loopback request compared with the expected credentials."
            );
            var retry = await terminal.WaitFor(
                "a fresh credential challenge after HTTP 401",
                screen =>
                    screen.Contains("Invalid credentials", StringComparison.Ordinal)
                    && !screen.Contains('•')
            );
            context.Check(
                "Rejection reopens the credential prompt",
                "The username persists and the password is cleared",
                retry.Text.Contains(username, StringComparison.Ordinal)
                    && !retry.Text.Contains('•'),
                "Username and password mask checked after HTTP 401.",
                retry
            );
        }

        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("Try again");
        await context.ExitCleanly();
    }

    private static async Task VerifyMetadataCache(ScenarioContext context)
    {
        const string html = """
            <table>
            <tr><th>UK</th><th>ACI</th><th>ApplicationName</th><th>TeamName</th><th>Servers</th><th>LogPath</th><th>ArchiveDirectoryName</th></tr>
            <tr><td>UK-FIXTURE</td><td>ACI-FIXTURE</td><td>Cedar &amp; Pine</td><td>Fixture Team</td><td>cedar-01-03</td><td>Cedar</td><td>Cedar</td></tr>
            </table>
            """;
        var body = JsonSerializer.Serialize(new { body = new { view = new { value = html } } });
        var terminal = context.Terminal;
        var listener = AuthenticationListeners.GetValue(context.Fixture, _ =>
            throw new InvalidOperationException("Metadata fixture was not prepared.")
        );
        var cachePath = Path.Combine(context.Fixture.DirectoryPath, "cached-metadata.json");
        await terminal.WaitForText("Authentication required");
        var startedEmpty = !File.Exists(cachePath);
        var response = RespondToMetadataRequest(listener, "fixture-user", "fixture-pass", body);
        await terminal.Type("fixture-user");
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Type("fixture-pass");
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
        context.Check(
            "Request Confluence metadata",
            "Empty cache and an authenticated GET for page 1 with body.view expanded",
            await response && startedEmpty,
            "Loopback request and initial cache state checked."
        );

        var parsed = await OpenCedarServers(terminal);
        var cacheExists = File.Exists(cachePath);
        if (cacheExists)
        {
            File.Copy(cachePath, Path.Combine(context.EvidenceDirectory, "cached-metadata.json"));
        }
        context.Check(
            "Parse and persist Confluence metadata",
            "The application name is HTML-decoded, the range expands to cedar-01 through cedar-03 and a cache file is written",
            cacheExists && !listener.Pending(),
            $"Cache exists: {cacheExists}. Servers are visible in the picker.",
            parsed
        );
        await context.ExitCleanly();
        listener.Stop();

        var directory = Directory
            .CreateDirectory(Path.Combine(context.EvidenceDirectory, "restart"))
            .FullName;
        var restarted = new TerminalSession(context.Fixture, directory);
        var second = new ScenarioContext(context.Fixture, restarted, directory);
        try
        {
            var cached = await OpenCedarServers(restarted);
            second.Check(
                "Read cached application and servers",
                "The same application and three servers are available with the HTTP listener stopped",
                !cached.Text.Contains("Authentication required", StringComparison.Ordinal),
                cached.Text,
                cached
            );
            await second.ExitCleanly();
        }
        finally
        {
            await restarted.DisposeAsync();
            Evidence.Playback(directory, restarted.Frames, second.Checks);
            Evidence.WriteJson(Path.Combine(directory, "checks.json"), second.Checks);
        }
        context.Check(
            "Reuse metadata cache after restart",
            "A fresh process reads the cached metadata and exits successfully with loopback offline",
            second.Checks.All(check => check.Verdict == "PASS"),
            "See restart/playback.html and restart/checks.json."
        );

        static async Task<Frame> OpenCedarServers(TerminalSession session)
        {
            await session.WaitForText("New search");
            await session.Key(Hex1bKey.N, Hex1bModifiers.Alt);
            await session.WaitForText("Application");
            await session.Key(Hex1bKey.Enter);
            await session.WaitForText("Cedar & Pine");
            await session.Key(Hex1bKey.Enter);
            await session.WaitForText("3 selected");
            await session.Key(Hex1bKey.Tab);
            await session.Key(Hex1bKey.Enter);
            return await session.WaitFor("the three expanded Cedar servers", screen =>
                screen.Contains("Select servers", StringComparison.Ordinal)
                && screen.Contains("[x] cedar-01", StringComparison.Ordinal)
                && screen.Contains("[x] cedar-02", StringComparison.Ordinal)
                && screen.Contains("[x] cedar-03", StringComparison.Ordinal)
            );
        }
    }

    private static async Task VerifyMetadataFailures(ScenarioContext context)
    {
        var listener = AuthenticationListeners.GetValue(context.Fixture, _ =>
            throw new InvalidOperationException()
        );
        var terminal = context.Terminal;
        const string username = "fixture-user";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        TimeSpan elapsed;
        using (
            var request = await SubmitAndAccept(listener, terminal, "first-pass", deadline.Token)
        )
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            await using var stream = request.GetStream();
            var matched = await MatchesRequest(stream, username, "first-pass", deadline.Token);
            var closed = await RequestClosed(stream, deadline.Token);
            elapsed = timer.Elapsed;
            var retry = await terminal.WaitForText("The request timed out");
            context.Check(
                "Timeout closes the request",
                "One authenticated GET closes on timeout and a retry shows the username and empty password",
                matched && closed && FreshRetry(retry, listener, context),
                $"GET matched: {matched}. Connection closed: {closed}. Elapsed after accept: {elapsed.TotalMilliseconds:F0} ms.",
                retry
            );
        }
        await SubmitCredentials(terminal, "expired-pass", retry: true);
        var expired = await RespondToMetadataRequest(
            listener,
            username,
            "expired-pass",
            delay: TimeSpan.FromMilliseconds(150)
        );
        var rejected = await terminal.WaitForText("Invalid credentials");
        context.Check(
            "Delayed expiry asks for explicit replacement",
            "A delayed 401 rejects just the submitted credential and leaves the cache empty",
            expired && FreshRetry(rejected, listener, context),
            "Checked delayed HTTP 401, submitted GET, empty password and absent cache.",
            rejected
        );

        await SubmitCredentials(terminal, "replacement-pass", retry: true);
        var malformed = await RespondToMetadataRequest(listener, username, "replacement-pass", "{");
        var failure = await terminal.WaitForText("Try again");
        context.Check(
            "Malformed metadata does not populate the cache",
            "The replacement GET gets an invalid page diagnostic, no automatic request follows, and no cache is written",
            malformed
                && failure.Text.Contains("Invalid page format", StringComparison.Ordinal)
                && CacheAbsent(context)
                && !listener.Pending(),
            failure.Text,
            failure
        );
        await context.ExitCleanly();
    }

    private static async Task VerifyMetadataCancellation(ScenarioContext context)
    {
        var listener = AuthenticationListeners.GetValue(context.Fixture, _ =>
            throw new InvalidOperationException()
        );
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var request = await SubmitAndAccept(
            listener,
            context.Terminal,
            "cancel-pass",
            deadline.Token
        );
        await using var stream = request.GetStream();
        var matched = await MatchesRequest(stream, "fixture-user", "cancel-pass", deadline.Token);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var pending = !request.Client.Poll(0, SelectMode.SelectRead);
        await context.ExitCleanly();
        var closed = await RequestClosed(stream, deadline.Token);
        context.Check(
            "Exit cancels the in-flight request",
            "The authenticated GET was still awaiting a response when exit was requested, then closed with no cache or retry",
            matched
                && pending
                && closed
                && timer.Elapsed < TimeSpan.FromSeconds(6)
                && CacheAbsent(context)
                && !listener.Pending(),
            $"GET matched: {matched}. Pending before exit: {pending}. Closed after {timer.ElapsedMilliseconds} ms of an 8000 ms HTTP timeout."
        );
    }

    private static async Task VerifyMetadataRefusal(ScenarioContext context)
    {
        var listener = AuthenticationListeners.GetValue(context.Fixture, _ =>
            throw new InvalidOperationException()
        );
        await context.Terminal.WaitForText("Authentication required");
        listener.Stop();
        await SubmitCredentials(context.Terminal, "refused-pass");
        var failure = await context.Terminal.WaitForText("Try again");
        context.Check(
            "Connection refusal leaves no metadata",
            "The stopped endpoint reports a refusal without a fresh credential challenge or cache",
            failure.Text.Contains("refused", StringComparison.OrdinalIgnoreCase)
                && !failure.Text.Contains("Authentication required", StringComparison.Ordinal)
                && CacheAbsent(context),
            failure.Text,
            failure
        );
        await context.ExitCleanly();
    }

    private static async Task VerifyMetadataHttpError(ScenarioContext context)
    {
        var listener = AuthenticationListeners.GetValue(context.Fixture, _ =>
            throw new InvalidOperationException()
        );
        var response = RespondToMetadataRequest(
            listener,
            "fixture-user",
            "error-pass",
            status: "500 Internal Server Error"
        );
        await SubmitCredentials(context.Terminal, "error-pass");
        var failure = await context.Terminal.WaitForText("Try again");
        context.Check(
            "HTTP error leaves no metadata",
            "One authenticated GET reports HTTP 500 and leaves no cache or queued retry",
            await response
                && failure.Text.Contains("500", StringComparison.Ordinal)
                && CacheAbsent(context)
                && !listener.Pending(),
            failure.Text,
            failure
        );
        await context.ExitCleanly();
    }

    private static async Task VerifyDeferredCredentialRetry(ScenarioContext context)
    {
        var listener = AuthenticationListeners.GetValue(context.Fixture, _ =>
            throw new InvalidOperationException()
        );
        var terminal = context.Terminal;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var request = await SubmitAndAccept(
            listener,
            terminal,
            "deferred-pass",
            deadline.Token
        );
        await using var stream = request.GetStream();
        var matched = await MatchesRequest(stream, "fixture-user", "deferred-pass", deadline.Token);
        await terminal.Key(Hex1bKey.F10);
        await terminal.WaitForText("Exit Serara");
        await WriteMetadataResponse(stream, "401 Unauthorized", "", deadline.Token);
        var queued = await terminal.WaitForText("Authentication required · Activity");
        context.Check(
            "Sequential retry waits behind the confirmation",
            "The exit confirmation keeps focus and Activity indicates the waiting request",
            matched
                && queued.Text.Contains("Exit Serara", StringComparison.Ordinal)
                && !queued.Text.Contains("Invalid credentials", StringComparison.Ordinal),
            queued.Text,
            queued
        );
        await terminal.Key(Hex1bKey.Escape);
        var resumed = await terminal.WaitForText("Invalid credentials");
        context.Check(
            "Retry resumes after dismissing the confirmation",
            "The same foreground workflow prompts with the preserved username and an empty password",
            FreshRetry(resumed, listener, context),
            resumed.Text,
            resumed
        );
        await terminal.Key(Hex1bKey.Escape);
        await terminal.WaitForText("Try again");
        await context.ExitCleanly();
    }

    private static bool CacheAbsent(ScenarioContext context) =>
        !File.Exists(Path.Combine(context.Fixture.DirectoryPath, "cached-metadata.json"));

    private static bool FreshRetry(Frame frame, TcpListener listener, ScenarioContext context) =>
        frame.Text.Contains("fixture-user", StringComparison.Ordinal)
        && !frame.Text.Contains('•')
        && !listener.Pending()
        && CacheAbsent(context);

    private static async Task<TcpClient> SubmitAndAccept(
        TcpListener listener,
        TerminalSession terminal,
        string password,
        CancellationToken cancellationToken
    )
    {
        await SubmitCredentials(terminal, password);
        return await listener.AcceptTcpClientAsync(cancellationToken);
    }

    private static async Task SubmitCredentials(
        TerminalSession terminal,
        string password,
        bool retry = false
    )
    {
        await terminal.WaitForText("Authentication required");
        if (!retry)
        {
            await terminal.Type("fixture-user");
            await terminal.Key(Hex1bKey.Tab);
        }
        await terminal.Type(password);
        await terminal.Key(Hex1bKey.Tab);
        await terminal.Key(Hex1bKey.Enter);
    }

    private static async Task<bool> RequestClosed(
        NetworkStream stream,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await stream.ReadAsync(new byte[1], cancellationToken) == 0;
        }
        catch (IOException ex)
            when (ex.InnerException
                    is SocketException { SocketErrorCode: SocketError.ConnectionReset }
            )
        {
            return true;
        }
    }

    private static async Task<bool> RespondToMetadataRequest(
        TcpListener listener,
        string username,
        string password,
        string? body = null,
        string? status = null,
        TimeSpan delay = default
    )
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = await listener.AcceptTcpClientAsync(timeout.Token);
        await using var stream = client.GetStream();
        var matched = await MatchesRequest(stream, username, password, timeout.Token);
        await Task.Delay(delay, timeout.Token);
        status ??= body is null ? "401 Unauthorized" : "200 OK";
        await WriteMetadataResponse(stream, status, body ?? "", timeout.Token);
        return matched;
    }

    private static async Task WriteMetadataResponse(
        NetworkStream stream,
        string status,
        string body,
        CancellationToken cancellationToken
    )
    {
        var payload = Encoding.UTF8.GetBytes(body);
        var headers = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n"
        );
        await stream.WriteAsync(headers, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
    }

    private static async Task<bool> MatchesRequest(
        NetworkStream stream,
        string username,
        string password,
        CancellationToken cancellationToken
    )
    {
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        var expected =
            "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
        var requestLine = await reader.ReadLineAsync(cancellationToken);
        var matched = false;
        while (await reader.ReadLineAsync(cancellationToken) is { Length: > 0 } line)
        {
            const string header = "Authorization: ";
            if (line.StartsWith(header, StringComparison.OrdinalIgnoreCase))
            {
                matched = line[header.Length..] == expected;
            }
        }
        return matched
            && requestLine == "GET /confluence/rest/api/content/1?expand=body.view HTTP/1.1";
    }
}

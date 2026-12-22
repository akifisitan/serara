using System.IO.Compression;
using System.Runtime.CompilerServices;
using Hex1b;
using Hex1b.Automation;
using Hex1b.Input;
using Hex1b.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Serara.Console;
using Serara.Core.Search;
using Serara.Files;
using Serara.Module.WinServer;
using Serara.Search;

namespace Serara.Tests;

internal static class SearchTests
{
    public static async Task ActivateFocusedRow()
    {
        var ui = new UiContext(Microsoft.Extensions.Options.Options.Create(new UiOptions()));
        var table = new ResultTable<string>(s => s, s => s, "File");
        table.Append(["other", "first.log", "second.log"]);
        table.Filter = ".log";
        table.Move(1);
        var opened = new TaskCompletionSource<IReadOnlyList<string>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var terminal = Hex1bTerminal
            .CreateBuilder()
            .WithHex1bApp(
                _ => { },
                (Hex1bApp app) =>
                {
                    app.RequestFocus(node => node is TableNode<string>);
                    return _ =>
                        table.Render(ui, rows => opened.TrySetResult(rows), () => { }, 60, 12);
                }
            )
            .WithHeadless()
            .WithDimensions(60, 12)
            .Build();
        var running = terminal.RunAsync(timeout.Token);
        try
        {
            await new Hex1bTerminalInputSequenceBuilder()
                .WaitUntil(
                    s => s.ContainsText("second.log"),
                    TimeSpan.FromSeconds(4),
                    "result table"
                )
                .Key(Hex1bKey.Enter)
                .Build()
                .ApplyAsync(terminal, timeout.Token);
            Check(
                (await opened.Task.WaitAsync(timeout.Token)).SequenceEqual(["second.log"]),
                "Enter opened the wrong filtered row"
            );
        }
        finally
        {
            await timeout.CancelAsync();
            await running;
        }
    }

    public static void Run()
    {
        var table = new ResultTable<string>(s => s, s => s, "File", s => s != "..");
        table.Append(["..", "first", "second", "third"]);
        table.ToggleAll();
        Check(table.SelectedCount == 3, "Directory selected");
        table.Filter = "FIRST";
        Check(table.Current == "first" && table.HiddenCount == 2, "Filtered selection");
        table.ToggleAll();
        table.Append(["first.txt"]);
        Check(table.SelectedCount == 2 && table.Current == "first", "Append changed selection");
        table.Toggle(1);
        Check(table.Current == "first.txt" && table.SelectedCount == 3, "Tab did not advance");
        table.Opened("second");
        Check(table.SelectedCount == 2 && table.HiddenCount == 1, "Opened file stayed selected");
        table.Replace(["first.txt", "third"]);
        Check(table.Current == "first.txt" && table.SelectedCount == 1, "Refresh lost identity");
        table.Filter = "";
        table.Move(20, true);
        Check(table.Current == "third" && table.SelectedCount == 2, "Range past end");
        table.Filter = "unmatched";
        table.Move(1);
        table.Toggle(1);
        Check(table.Current == null && table.HiddenCount == 2, "Empty filter result");

        var range = new ResultTable<string>(s => s, s => s, "File");
        range.Append(["1", "2", "3", "4", "5", "6"]);
        range.Toggle(1);
        range.Move(1);
        range.Move(3, true);
        range.Move(-1, true);
        Check(range.Current == "5" && range.SelectedCount == 4, "Range did not contract");
        range.Filter = "2";
        Check(range.Current == "2" && range.HiddenCount == 4, "Filter lost hidden selection");
        range.Filter = "";
        Check(range.Current == "5", "Clearing filter did not restore the highlight");

        range.Filter = "5";
        Check(range.Current == "5", "Filtering out other rows changed a visible highlight");
        range.Filter = "2";
        range.Move(1);
        range.Filter = "";
        Check(
            range.Current == "2",
            "Clearing the filter after navigation restored the old highlight"
        );

        var sessionLimit = new UiOptions { CompletedSessionLimit = 3 }.CompletedSessionLimit;
        var sessions = new List<string> { "6", "5", "4", "3", "2", "1", "shown" };
        SearchWorkspace.Trim(sessions, "shown", sessionLimit);
        Check(
            sessions.SequenceEqual(["6", "5", "shown"]),
            "Expected three sessions and eviction of the oldest eligible sessions"
        );
        sessions.Insert(0, "7");
        SearchWorkspace.Trim(sessions, null, sessionLimit);
        Check(sessions.SequenceEqual(["7", "6", "5"]), "Old session stayed after leaving it");
        SearchLimits().GetAwaiter().GetResult();
        ConcurrentDiscoveryOrder().GetAwaiter().GetResult();
        WinServerResultIdentities().GetAwaiter().GetResult();
        PartialSearchOutcomes().GetAwaiter().GetResult();
    }

    private static async Task ConcurrentDiscoveryOrder()
    {
        foreach (var cancel in new[] { false, true })
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
                deadline.Token
            );
            await using var services = new ServiceCollection()
                .AddSeraraSearch()
                .AddSingleton<ISearchBackend, ParallelBackend>()
                .Configure<SearchExecutionOptions>(options =>
                {
                    options.NumConcurrentSearchOperations = 2;
                    options.MaxSearchResults = 2;
                })
                .BuildServiceProvider();
            using var scope = services.CreateScope();
            var firstStarted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var thirdAdmitted = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var matches = new List<int>();
            var run = scope
                .ServiceProvider.GetRequiredService<ISearchRunService>()
                .Run(
                    new ParallelRequest(cancel ? 2 : 3, BeforeMatch: async (id, token) =>
                    {
                        if (id == 0)
                        {
                            firstStarted.SetResult();
                            using var stop = token.Register(() => thirdAdmitted.TrySetResult());
                            await Task.Delay(Timeout.InfiniteTimeSpan, token);
                        }
                        await firstStarted.Task.WaitAsync(token);
                    }),
                    async (result, _) =>
                    {
                        var id = ((ParallelSource)result.Source).Id;
                        matches.Add(id);
                        if (id == 1)
                        {
                            if (cancel)
                            {
                                await cancellation.CancelAsync();
                            }
                            else
                            {
                                await thirdAdmitted.Task.WaitAsync(deadline.Token);
                            }
                        }
                    },
                    _ => { },
                    cancellation.Token
                );
            var outcome = await run.WaitAsync(deadline.Token);
            Check(
                matches.SequenceEqual(cancel ? [1] : [1, 2]),
                "Discoveries must stream past a held first item in admission order"
            );
            Check(
                outcome.FailureCount == 0
                    && outcome.CompletionMode
                        == (
                            cancel
                                ? SearchCompletionMode.Cancelled
                                : SearchCompletionMode.ResultLimitReached
                        ),
                "The held first item must stop at the limit or on user cancellation"
            );
        }
    }

    private static async Task SearchLimits()
    {
        Check(new SearchExecutionOptions().MaxSearchResults == 50, "Wrong default max results");
        Check(
            !(
                await new SearchExecutionOptionsValidator().ValidateAsync(
                    new SearchExecutionOptions { MaxSearchResults = 0 }
                )
            ).IsValid,
            "A zero result limit was accepted"
        );
        foreach (
            var (limit, available, expected, completion) in new[]
            {
                (1, 8, 1, SearchCompletionMode.ResultLimitReached),
                (5, 4, 4, SearchCompletionMode.Completed),
                (5, 5, 5, SearchCompletionMode.ResultLimitReached),
                (5, 6, 5, SearchCompletionMode.ResultLimitReached),
                (5, 40, 5, SearchCompletionMode.ResultLimitReached),
            }
        )
        {
            await using var services = new ServiceCollection()
                .AddSeraraSearch()
                .AddSingleton<ISearchBackend, ParallelBackend>()
                .Configure<SearchExecutionOptions>(options => options.MaxSearchResults = limit)
                .BuildServiceProvider();
            using var scope = services.CreateScope();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var matches = new List<int>();
            var outcome = await scope
                .ServiceProvider.GetRequiredService<ISearchRunService>()
                .Run(
                    new ParallelRequest(available),
                    async (result, _) =>
                    {
                        await Task.Yield();
                        matches.Add(((ParallelSource)result.Source).Id);
                    },
                    _ => { },
                    timeout.Token
                );
            Check(
                outcome.CompletionMode == completion && outcome.FailureCount == 0,
                "Wrong search outcome"
            );
            Check(matches.Count == expected, "Wrong number of published discoveries");
            Check(matches.Distinct().Count() == expected, "Published a duplicate discovery");
            Check(matches.All(id => id >= 0 && id < available), "Published an unknown discovery");
        }
    }

    private static async Task WinServerResultIdentities()
    {
        var directory = Directory.CreateTempSubdirectory("serara-search-");
        try
        {
            var root = directory
                .CreateSubdirectory(Path.Combine("alpha-01", "logs", "Atlas"))
                .FullName;
            var date = new DateTimeOffset(2025, 2, 3, 12, 0, 0, TimeSpan.Zero);
            var log = Path.Combine(root, "plain.log");
            await File.WriteAllTextAsync(log, "match\nmatch\n");
            File.SetLastWriteTimeUtc(log, date.UtcDateTime);
            var zip = Path.Combine(root, "03.02.2025.zip");
            await using (var archive = await ZipFile.OpenAsync(zip, ZipArchiveMode.Create))
            {
                foreach (var name in new[] { "first.log", "nested/second.log" })
                {
                    var entry = archive.CreateEntry(name);
                    entry.LastWriteTime = date.ToLocalTime();
                    await using var stream = await entry.OpenAsync();
                    await stream.WriteAsync("match\nmatch\n"u8.ToArray());
                }
            }

            var request = new WinServerSearchRequest(
                new WinApplicationMetadata
                {
                    Name = "Atlas",
                    TeamName = "Team One",
                    UK = "Atlas",
                    ACI = "Atlas",
                    LogPath = "Atlas",
                    SearchTerm = "",
                    Servers = ["alpha-01"],
                    LogSearchPattern = "*.log",
                    ArchiveDirectoryName = "",
                },
                ["alpha-01"],
                date.AddHours(-1),
                date.AddHours(1),
                "match",
                WinServerSearchStrategy.LiveServersOnly
            );
            foreach (
                var (stopAtFirstLine, stopAtFirstEntry, limit, expected) in new[]
                {
                    (false, false, 50, 3),
                    (true, false, 50, 3),
                    (false, true, 50, 2),
                    (true, true, 50, 2),
                    (false, false, 1, 1),
                    (true, true, 1, 1),
                }
            )
            {
                await using var services = new ServiceCollection()
                    .AddSeraraSearch()
                    .AddSeraraFiles()
                    .AddSingleton<IWinApplicationPathProvider, WinApplicationPathProvider>()
                    .AddSingleton<IFileEnumerator, WinFileEnumerator>()
                    .AddSingleton<ISearchBackend, WinServerSearchBackend>()
                    .Configure<WinServerModuleOptions>(options =>
                    {
                        options.LiveServerBasePath = directory.FullName;
                        options.LogPathPrefix = "logs";
                    })
                    .Configure<FileSearchOptions>(options =>
                        options.StopFileAfterFirstMatch = stopAtFirstLine
                    )
                    .Configure<ZipFileSearchOptions>(options =>
                        options.StopFileAfterFirstMatch = stopAtFirstLine
                    )
                    .Configure<ZipFileSearchOptions>(options =>
                        options.StopZipAfterFirstMatchingEntry = stopAtFirstEntry
                    )
                    .Configure<SearchExecutionOptions>(options => options.MaxSearchResults = limit)
                    .BuildServiceProvider();
                using var scope = services.CreateScope();
                var paths = new List<string>();
                var outcome = await scope
                    .ServiceProvider.GetRequiredService<ISearchRunService>()
                    .Run(
                        request,
                        (result, _) =>
                        {
                            paths.Add(
                                Path.GetRelativePath(root, result.Summary).Replace('\\', '/')
                            );
                            Check(
                                result.FilterText == "Atlas alpha-01",
                                "Provider filter text lost the server"
                            );
                            return ValueTask.CompletedTask;
                        },
                        _ => { },
                        CancellationToken.None
                    );

                Check(
                    outcome.CompletionMode
                        == (
                            limit == 1
                                ? SearchCompletionMode.ResultLimitReached
                                : SearchCompletionMode.Completed
                        ),
                    "Per-file and ZIP stopping changed the global completion mode"
                );
                Check(
                    paths.Count == expected,
                    "Unexpected result count for the file, ZIP and global limits"
                );
                var available = stopAtFirstEntry
                    ? new[] { "03.02.2025.zip/first.log", "plain.log" }
                    : new[]
                    {
                        "03.02.2025.zip/first.log",
                        "03.02.2025.zip/nested/second.log",
                        "plain.log",
                    };
                Check(
                    paths.Distinct().Count() == expected && paths.All(available.Contains),
                    "Expected distinct matching file or archive-entry identities despite repeated lines"
                );
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task PartialSearchOutcomes()
    {
        await using var services = new ServiceCollection()
            .AddSeraraSearch()
            .AddSingleton<ISearchBackend, ParallelBackend>()
            .Configure<SearchExecutionOptions>(options => options.NumConcurrentSearchOperations = 1)
            .BuildServiceProvider();
        using var scope = services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<ISearchRunService>();
        foreach (
            var (cancel, error) in new[]
            {
                (false, (Exception)new IOException("Unreadable fixture")),
                (false, new OperationCanceledException("Provider aborted one file")),
                (true, new OperationCanceledException()),
            }
        )
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var published = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            var matches = new List<int>();
            var run = service.Run(
                new ParallelRequest(cancel ? 2 : 3, async token =>
                {
                    await published.Task.WaitAsync(token);
                    if (cancel)
                    {
                        await Task.Delay(Timeout.InfiniteTimeSpan, token);
                    }
                    throw error;
                }),
                (result, _) =>
                {
                    matches.Add(((ParallelSource)result.Source).Id);
                    published.TrySetResult();
                    return ValueTask.CompletedTask;
                },
                _ => { },
                timeout.Token
            );
            await published.Task.WaitAsync(timeout.Token);
            if (cancel)
            {
                await timeout.CancelAsync();
            }
            var outcome = await run;
            Check(
                matches.SequenceEqual(cancel ? [0] : [0, 2]),
                "The first result should remain available and a failed item should not stop later work"
            );
            Check(
                cancel
                    ? outcome.CompletionMode == SearchCompletionMode.Cancelled
                        && outcome.FailureCount == 0
                    : outcome.CompletionMode == SearchCompletionMode.Failed
                        && ReferenceEquals(outcome.Failures.Single().Exception, error),
                "Wrong partial search outcome"
            );
        }
    }

    private sealed record ParallelRequest(
        int Count,
        Func<CancellationToken, Task>? OnSecond = null,
        Func<int, CancellationToken, Task>? BeforeMatch = null
    ) : ISearchRequest;

    private sealed record ParallelItem(int Id) : SearchWorkItem;

    private sealed record ParallelSource(int Id) : SearchSourceReference;

    private sealed class ParallelBackend
        : SearchBackend<ParallelRequest, ParallelItem, ParallelSource>
    {
        protected override async IAsyncEnumerable<ParallelItem> Discover(
            ParallelRequest request,
            Action<ModuleSearchProgress> progress,
            Action<Exception, string> failure,
            [EnumeratorCancellation] CancellationToken cancellationToken
        )
        {
            await Task.Yield();
            for (var id = 0; id < request.Count; id++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new ParallelItem(id) { DisplayName = id.ToString() };
            }
        }

        protected override async IAsyncEnumerable<ModuleSearchResult<ParallelSource>> Search(
            ParallelItem item,
            ParallelRequest request,
            Action<ModuleSearchProgress> progress,
            [EnumeratorCancellation] CancellationToken cancellationToken
        )
        {
            await Task.Delay(10, cancellationToken);
            if (item.Id == 1 && request.OnSecond != null)
            {
                await request.OnSecond(cancellationToken);
            }
            if (request.BeforeMatch is not null)
            {
                await request.BeforeMatch(item.Id, cancellationToken);
            }
            yield return new ModuleSearchResult<ParallelSource>(item.DisplayName, new(item.Id));
        }

        protected override Task<string> Materialize(
            ParallelSource source,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();
    }

    private static void Check(bool value, string message)
    {
        if (!value)
        {
            throw new InvalidOperationException(message);
        }
    }
}

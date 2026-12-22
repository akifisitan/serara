using Hex1b;
using Hex1b.Layout;
using Hex1b.Widgets;
using Serara.Core.Search;
using Serara.Files;
using Serara.Search;

namespace Serara.Console;

internal sealed class ActivityWorkspace : IFileOpenService, IDisposable
{
    private readonly UiContext _ui;
    private readonly Func<ActivityOperation, Action<string>, CancellationToken, Task> _openFile;
    private readonly Func<ModuleSearchResult, string?> _originalPath;
    private readonly ILogger<ActivityWorkspace> _logger;
    private readonly ActivityQueue _queue;
    private readonly SemaphoreSlim _openSlots;
    private readonly Lock _dispatchGate = new();
    private readonly Lock _workersGate = new();
    private readonly List<Task> _workers = [];
    private bool _stopping;
    private bool _disposed;
    private bool _details;

    public ActivityWorkspace(
        UiContext ui,
        ISearchBackendRegistry registry,
        IEnumerable<ISearchWorkflow> providers,
        FileLauncher launcher,
        IOptions<FileOpeningOptions> options,
        ILogger<ActivityWorkspace> logger
    )
        : this(
            ui,
            async (row, resolved, token) =>
            {
                var source = row.Item.Source;
                var path = source is ExplorerSource file
                    ? file.Path
                    : await registry.Get(source).Materialize(source, token).ConfigureAwait(false);
                resolved(path);
                launcher.Open(
                    path,
                    source is ExplorerSource
                        && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
                    token
                );
            },
            item =>
                item.Source is ExplorerSource file
                    ? file.Path
                    : providers
                        .Select(provider => provider.Describe(item).Path)
                        .FirstOrDefault(path => path is not null),
            logger,
            options.Value.FinishedOperationLimit
        ) { }

    internal ActivityWorkspace(
        UiContext ui,
        Func<SearchSourceReference, CancellationToken, Task<string>> openFile,
        ILogger<ActivityWorkspace> logger,
        int finishedLimit = 1000
    )
        : this(
            ui,
            async (row, resolved, token) =>
                resolved(await openFile(row.Item.Source, token).ConfigureAwait(false)),
            item => (item.Source as ExplorerSource)?.Path,
            logger,
            finishedLimit
        ) { }

    private ActivityWorkspace(
        UiContext ui,
        Func<ActivityOperation, Action<string>, CancellationToken, Task> openFile,
        Func<ModuleSearchResult, string?> originalPath,
        ILogger<ActivityWorkspace> logger,
        int finishedLimit
    )
    {
        _ui = ui;
        _openFile = openFile;
        _originalPath = originalPath;
        _logger = logger;
        _queue = new ActivityQueue(finishedLimit);
        var concurrency = ui.Options.FileOperationConcurrency;
        _openSlots = new SemaphoreSlim(concurrency, concurrency);
    }

    public bool Running
    {
        get
        {
            lock (_workersGate)
            {
                return _workers.Exists(worker => !worker.IsCompleted);
            }
        }
    }

    public Task Completion
    {
        get
        {
            lock (_workersGate)
            {
                _workers.RemoveAll(worker => worker.IsCompletedSuccessfully);
                return Task.WhenAll(_workers);
            }
        }
    }

    public string Status => _queue.Status;

    public void Open(
        IReadOnlyList<ModuleSearchResult> items,
        Action<ModuleSearchResult> onSuccess,
        int hiddenCount = 0
    )
    {
        if (_stopping || _ui.Token.IsCancellationRequested)
        {
            return;
        }

        var pending = _queue.FilterPending(items);
        if (pending.Length == 0)
        {
            _ui.Notify("No new files to open.");
            return;
        }

        if (pending.Length >= _ui.Options.OpenConfirmationThreshold)
        {
            var hidden =
                hiddenCount > 0 ? $" Selection includes {hiddenCount} hidden by the filter." : "";
            _ui.Confirm($"Open {pending.Length} files?{hidden}", () => Enqueue(pending, onSuccess));
            return;
        }

        Enqueue(pending, onSuccess);
    }

    private void Enqueue(ModuleSearchResult[] items, Action<ModuleSearchResult> onSuccess)
    {
        if (_stopping || _ui.Token.IsCancellationRequested)
        {
            return;
        }

        if (_queue.Enqueue(items, _originalPath, _ui.Token) is not { } enqueued)
        {
            return;
        }

        lock (_workersGate)
        {
            _workers.RemoveAll(worker => worker.IsCompletedSuccessfully);
            _workers.Add(RunBatch(enqueued.Rows, enqueued.Batch, onSuccess));
        }
    }

    private async Task RunBatch(
        List<ActivityOperation> rows,
        WorkCancellation batch,
        Action<ModuleSearchResult> onSuccess
    )
    {
        // Each queued row waits with its own token, so it can be cancelled
        // while every slot is still occupied.
        var workers = rows.Select(row => OpenOne(row, onSuccess)).ToArray();
        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        finally
        {
            FinishBatch(rows, batch);
        }
    }

    private void FinishBatch(List<ActivityOperation> rows, WorkCancellation batch)
    {
        batch.Dispose();
        _ui.Post(() =>
        {
            _queue.CompleteBatch(batch);
            _ui.Finished(
                WorkspaceId.Activity,
                $"File operations: {rows.Count(row => row.Status is ActivityOperationStatus.Opened)} opened, {rows.Count(row => row.Status is ActivityOperationStatus.Failed)} failed, {rows.Count(row => row.Status is ActivityOperationStatus.Cancelled)} cancelled"
            );
        });
    }

    private async Task OpenOne(ActivityOperation row, Action<ModuleSearchResult> onSuccess)
    {
        var token = row.Cancellation.Token;
        var acquired = false;
        try
        {
            await _openSlots.WaitAsync(token).ConfigureAwait(false);
            acquired = true;
            await Task.Run(() => OpenWithSlot(row, onSuccess, token), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _ui.Post(() => _queue.Finish(row, new ActivityOperationStatus.Cancelled()));
        }
        finally
        {
            row.Cancellation.Dispose();
            if (acquired)
            {
                _openSlots.Release();
            }
        }
    }

    private async Task OpenWithSlot(
        ActivityOperation row,
        Action<ModuleSearchResult> onSuccess,
        CancellationToken token
    )
    {
        lock (_dispatchGate)
        {
            token.ThrowIfCancellationRequested();
        }
        _ui.Post(() => _queue.MarkOpening(row));
        string? path = null;
        ActivityOperationStatus status;
        try
        {
            await _openFile(row, resolved => path = resolved, token).ConfigureAwait(false);
            status = new ActivityOperationStatus.Opened(path);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            status = new ActivityOperationStatus.Cancelled(path);
        }
        catch (Exception ex)
        {
            var error = DescribeFailure(row, path, ex);
            status = new ActivityOperationStatus.Failed(error, path);
            _logger.ZLogError(ex, $"Could not open {row.Item.Summary}");
        }
        _ui.Post(() =>
        {
            _queue.Finish(row, status);
            if (status is ActivityOperationStatus.Opened)
            {
                onSuccess(row.Item);
            }
            else if (status is ActivityOperationStatus.Failed failed)
            {
                _ui.Notify($"Could not open {row.Item.Summary}: {failed.Error}");
            }
        });
    }

    private static string DescribeFailure(
        ActivityOperation row,
        string? resolved,
        Exception error
    ) =>
        (error, error.HResult & 0xffff) switch
        {
            (IOException, 53 or 64 or 67 or 121 or 1201 or 1231 or 1232) =>
                $"Network location unavailable: {error.Message}",
            (UnauthorizedAccessException, _) => $"Access denied: {error.Message}",
            (FileNotFoundException or DirectoryNotFoundException, _) =>
                $"File missing: {error.Message}",
            _ when resolved is null
                    && row.Item.Source is not ExplorerSource
                    && row.OriginalPath?.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                        == true => $"Archive extraction failed: {error.Message}",
            _ => error.Message,
        };

    public Hex1bWidget Render(UiContext ui, int width = 160)
    {
        var ctx = new RootContext();
        if (_queue.Rows.Count == 0)
        {
            return ctx.Center(
                ctx.Text("Activity · Open files from Search or Explorer to see progress here.")
            );
        }

        var current = _queue.Focus ?? _queue.Rows[0];
        if (current.Status.IsActive)
        {
            ui.Command("Cancel", () =>
            {
                if (_queue.Focus is { Status.IsActive: true } operation)
                {
                    operation.Cancellation.Cancel();
                }
            });
        }
        if (_queue.IsBatchActive(current.Batch))
        {
            ui.Command("CancelBatch", () =>
            {
                if (_queue.Focus is { } operation && _queue.IsBatchActive(operation.Batch))
                {
                    operation.Batch.Cancel();
                }
            });
        }
        if (_queue.HasFinished)
        {
            ui.Command("ClearFinished", _queue.ClearFinished);
        }
        ui.Command("Details", () => _details = !_details);
        if (_details)
        {
            ui.Back(() => _details = false, "Close details");
        }
        var copyTarget = current.OriginalPath ?? current.Item.Summary;
        if (!string.IsNullOrEmpty(copyTarget))
        {
            ui.SetCopy(() => (copyTarget, "Copied path"));
        }
        if (current.OriginalPath is { } path)
        {
            ui.Command("OpenInExplorer", () =>
            {
                try
                {
                    Utils.SelectInFileExplorer(path);
                }
                catch (Exception ex)
                {
                    ui.Notify(ex.Message);
                }
            });
        }
        var wide = width >= 100;
        return ctx.VStack(v =>
            [
                v.Text($"Activity    {Status}"),
                v.Table(_queue.Rows)
                    .RowKey(item => item)
                    .Header(h =>
                        [
                            .. wide ? new[] { h.Cell("Time").Width(SizeHint.Fixed(9)) } : [],
                            h.Cell("Status").Width(SizeHint.Fixed(11)),
                            h.Cell("File").Width(SizeHint.Fill),
                        ]
                    )
                    .Row(
                        (r, item, _) =>
                            [
                                .. wide ? new[] { r.Cell(item.Time) } : [],
                                r.Cell(item.Status.Label),
                                r.Cell(
                                    TableFileName.Fit(
                                        item.Item.Summary,
                                        Math.Max(1, width - (wide ? 30 : 20))
                                    )
                                ),
                            ]
                    )
                    .Focus(current)
                    .OnFocusChanged(key =>
                    {
                        if (key is ActivityOperation op)
                        {
                            _queue.Focus = op;
                        }
                    })
                    .FillWidth()
                    .FillHeight(),
                .. _details
                    ? new Hex1bWidget[]
                    {
                        v.Text(current.Item.Summary).Wrap(),
                        v.Text($"Original  {current.OriginalPath ?? "Unavailable"}").Wrap(),
                        v.Text($"Resolved  {current.Status.ResolvedPath ?? "Unavailable"}").Wrap(),
                    }
                    : [],
                .. current.Status.FailureMessage is { } error
                    ? new Hex1bWidget[] { v.Text(error).Wrap() }
                    : [],
            ]
        );
    }

    public void Cancel()
    {
        // A released slot cannot start another batch halfway through Cancel.
        lock (_dispatchGate)
        {
            _queue.CancelAll();
        }
    }

    public void Stop()
    {
        _stopping = true;
        Cancel();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        // Force exit can dispose the workspace while a provider is still returning.
        _ = Completion.ContinueWith(
            completed =>
            {
                _ = completed.Exception;
                _openSlots.Dispose();
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
    }
}

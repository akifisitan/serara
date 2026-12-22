using Serara.Core.Search;

namespace Serara.Console;

internal abstract record ActivityOperationStatus
{
    private ActivityOperationStatus() { }

    public abstract string Label { get; }
    public virtual bool IsActive => false;
    public virtual string? ResolvedPath => null;
    public virtual string? FailureMessage => null;

    public sealed record Queued : ActivityOperationStatus
    {
        public override string Label => "Queued";
        public override bool IsActive => true;
    }

    public sealed record Opening : ActivityOperationStatus
    {
        public override string Label => "Opening";
        public override bool IsActive => true;
    }

    public sealed record Opened(string? Path) : ActivityOperationStatus
    {
        public override string Label => "Opened";
        public override string? ResolvedPath => Path;
    }

    public sealed record Failed(string Error, string? Path = null) : ActivityOperationStatus
    {
        public override string Label => "Failed";
        public override string? ResolvedPath => Path;
        public override string? FailureMessage => Error;
    }

    public sealed record Cancelled(string? Path = null) : ActivityOperationStatus
    {
        public override string Label => "Cancelled";
        public override string? ResolvedPath => Path;
    }
}

internal sealed class ActivityOperation
{
    public ActivityOperation(ModuleSearchResult item, WorkCancellation batch, string? originalPath)
    {
        Item = item;
        Batch = batch;
        Cancellation = new WorkCancellation(batch.Token);
        OriginalPath = originalPath;
    }

    public string Time { get; } = DateTime.Now.ToString("HH:mm:ss");
    public ModuleSearchResult Item { get; }
    public WorkCancellation Batch { get; }
    public WorkCancellation Cancellation { get; }
    public string? OriginalPath { get; }
    public ActivityOperationStatus Status { get; internal set; } =
        new ActivityOperationStatus.Queued();
}

internal sealed class ActivityQueue
{
    private readonly List<ActivityOperation> _rows = [];
    private readonly Queue<ActivityOperation> _finished = [];
    private readonly Dictionary<SearchSourceReference, ActivityOperation> _pending = [];
    private readonly HashSet<WorkCancellation> _batches = [];
    private readonly int _finishedLimit;
    private int _opening;

    public ActivityQueue(int finishedLimit)
    {
        _finishedLimit = finishedLimit;
    }

    public IReadOnlyList<ActivityOperation> Rows => _rows;
    public ActivityOperation? Focus { get; set; }
    public bool HasFinished => _finished.Count > 0;

    public string Status =>
        $"{_pending.Count - _opening} queued   {_opening} opening   {_finished.Count(row => row.Status is ActivityOperationStatus.Opened)} opened   {_finished.Count(row => row.Status is ActivityOperationStatus.Failed)} failed";

    public ModuleSearchResult[] FilterPending(IReadOnlyList<ModuleSearchResult> results) =>
        results
            .DistinctBy(item => item.Source)
            .Where(item => !_pending.ContainsKey(item.Source))
            .ToArray();

    public (WorkCancellation Batch, List<ActivityOperation> Rows)? Enqueue(
        IEnumerable<ModuleSearchResult> items,
        Func<ModuleSearchResult, string?> originalPath,
        CancellationToken lifetimeToken
    )
    {
        WorkCancellation? batch = null;
        var rows = new List<ActivityOperation>();
        foreach (var item in items)
        {
            if (!_pending.ContainsKey(item.Source))
            {
                batch ??= new WorkCancellation(lifetimeToken);
                var row = new ActivityOperation(item, batch, originalPath(item));
                _pending.Add(item.Source, row);
                rows.Add(row);
            }
        }
        if (batch is null)
        {
            return null;
        }

        _batches.Add(batch);
        _rows.InsertRange(0, rows);
        Focus = rows[0];
        return (batch, rows);
    }

    public void MarkOpening(ActivityOperation row)
    {
        if (row.Status is not ActivityOperationStatus.Queued)
        {
            return;
        }
        row.Status = new ActivityOperationStatus.Opening();
        _opening++;
    }

    public void Finish(ActivityOperation row, ActivityOperationStatus status)
    {
        if (status.IsActive)
        {
            throw new ArgumentException("Finished status must be terminal.", nameof(status));
        }
        if (!row.Status.IsActive)
        {
            return;
        }
        if (row.Status is ActivityOperationStatus.Opening)
        {
            _opening--;
        }
        _pending.Remove(row.Item.Source);
        row.Status = status;
        _finished.Enqueue(row);
        while (_finished.Count > _finishedLimit)
        {
            _rows.Remove(_finished.Dequeue());
        }
        ReconcileFocus();
    }

    public void CompleteBatch(WorkCancellation batch) => _batches.Remove(batch);

    public bool IsBatchActive(WorkCancellation batch) => _batches.Contains(batch);

    public void CancelAll()
    {
        foreach (var batch in _batches)
        {
            batch.Cancel();
        }
    }

    public void ClearFinished()
    {
        _rows.RemoveAll(row => !row.Status.IsActive);
        _finished.Clear();
        ReconcileFocus();
    }

    private void ReconcileFocus()
    {
        if (Focus is null || !_rows.Contains(Focus))
        {
            Focus = _rows.FirstOrDefault();
        }
    }
}

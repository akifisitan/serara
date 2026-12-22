namespace Serara.Console;

internal sealed class WorkCancellation : IDisposable
{
    private readonly Lock _gate = new();
    private CancellationTokenSource? _source;

    public WorkCancellation(CancellationToken lifetime)
    {
        _source = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        Token = _source.Token;
    }

    public CancellationToken Token { get; }

    public void Cancel()
    {
        lock (_gate)
        {
            _source?.Cancel();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _source?.Dispose();
            _source = null;
        }
    }
}

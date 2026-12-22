using System.Threading.Channels;
using Serara.Core.Search;

namespace Serara.Search;

public interface ISearchExecutor
{
    Task<SearchCompletionMode> Execute(
        ISearchRequest request,
        Func<ModuleSearchResult, CancellationToken, ValueTask> publish,
        Action<ModuleSearchProgress> progress,
        Action<Exception, SearchWorkItem?, string?> failure,
        CancellationToken cancellationToken
    );
}

internal sealed class SearchExecutor : ISearchExecutor
{
    private readonly ISearchBackendRegistry _registry;
    private readonly SearchExecutionOptions _options;

    public SearchExecutor(ISearchBackendRegistry registry, IOptions<SearchExecutionOptions> options)
    {
        _registry = registry;
        _options = options.Value;
    }

    public async Task<SearchCompletionMode> Execute(
        ISearchRequest request,
        Func<ModuleSearchResult, CancellationToken, ValueTask> publish,
        Action<ModuleSearchProgress> progress,
        Action<Exception, SearchWorkItem?, string?> failure,
        CancellationToken cancellationToken
    )
    {
        using var searchCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken
        );
        var backend = _registry.Get(request);
        var channel = Channel.CreateBounded<SearchWorkItem>(
            new BoundedChannelOptions(
                _options.NumConcurrentSearchOperations * _options.QueueCapacityMultiplier
            )
            {
                SingleReader = false,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
            }
        );
        // The result channel can hold at most MaxSearchResults items.
        var results = Channel.CreateUnbounded<ModuleSearchResult>(
            new UnboundedChannelOptions { SingleReader = true }
        );
        var admission = new Lock();
        var admitted = 0;
        async ValueTask Admit(ModuleSearchResult result, CancellationToken token)
        {
            Task stop;
            lock (admission)
            {
                if (token.IsCancellationRequested || admitted == _options.MaxSearchResults)
                {
                    return;
                }
                stop =
                    ++admitted == _options.MaxSearchResults
                        ? searchCancellation.CancelAsync()
                        : Task.CompletedTask;
                results.Writer.TryWrite(result);
            }
            await stop.ConfigureAwait(false);
        }

        var publishing = Publish(results.Reader, publish, failure, cancellationToken);
        var tasks = new Task[_options.NumConcurrentSearchOperations + 1];
        tasks[0] = Produce(
            backend,
            request,
            channel.Writer,
            progress,
            failure,
            searchCancellation.Token
        );
        for (var i = 1; i < tasks.Length; i++)
        {
            tasks[i] = Consume(
                backend,
                request,
                channel.Reader,
                Admit,
                progress,
                failure,
                searchCancellation.Token
            );
        }

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (IsCancellation(ex, searchCancellation.Token))
        { }
        finally
        {
            results.Writer.TryComplete();
            await publishing.ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        return admitted == _options.MaxSearchResults
            ? SearchCompletionMode.ResultLimitReached
            : SearchCompletionMode.Completed;
    }

    private static async Task Publish(
        ChannelReader<ModuleSearchResult> reader,
        Func<ModuleSearchResult, CancellationToken, ValueTask> publish,
        Action<Exception, SearchWorkItem?, string?> failure,
        CancellationToken cancellationToken
    )
    {
        await foreach (
            var result in reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false)
        )
        {
            try
            {
                await publish(result, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (IsCancellation(ex, cancellationToken))
            {
                // Keep draining results already admitted to the queue.
            }
            catch (Exception ex)
            {
                failure(ex, null, result.Summary);
            }
        }
    }

    private static async Task Produce(
        ISearchBackend backend,
        ISearchRequest request,
        ChannelWriter<SearchWorkItem> writer,
        Action<ModuleSearchProgress> progress,
        Action<Exception, SearchWorkItem?, string?> failure,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await foreach (
                var item in backend
                    .Discover(
                        request,
                        progress,
                        (exception, path) => failure(exception, null, path),
                        cancellationToken
                    )
                    .ConfigureAwait(false)
            )
            {
                await writer.WriteAsync(item, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (!IsCancellation(ex, cancellationToken))
        {
            failure(ex, null, null);
        }
        finally
        {
            writer.TryComplete();
        }
    }

    private static async Task Consume(
        ISearchBackend backend,
        ISearchRequest request,
        ChannelReader<SearchWorkItem> reader,
        Func<ModuleSearchResult, CancellationToken, ValueTask> publish,
        Action<ModuleSearchProgress> progress,
        Action<Exception, SearchWorkItem?, string?> failure,
        CancellationToken cancellationToken
    )
    {
        await foreach (var item in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await foreach (
                    var result in backend
                        .Search(item, request, progress, cancellationToken)
                        .ConfigureAwait(false)
                )
                {
                    await publish(result, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            catch (Exception ex) when (!IsCancellation(ex, cancellationToken))
            {
                failure(ex, item, null);
            }
        }
    }

    private static bool IsCancellation(Exception exception, CancellationToken token) =>
        exception is OperationCanceledException canceled
        && token.IsCancellationRequested
        && (canceled.CancellationToken == token || !canceled.CancellationToken.CanBeCanceled);
}

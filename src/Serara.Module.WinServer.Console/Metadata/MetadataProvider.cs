using Serara.Core.Metadata;

namespace Serara.Module.WinServer.Console;

internal sealed class MetadataProvider
{
    private const int maxAttempts = 3;

    private readonly ILogger<MetadataProvider> _logger;
    private readonly WinApplicationMetadataProvider _metadataService;
    private readonly CredentialWorkflow _credentials;

    public MetadataProvider(
        ILogger<MetadataProvider> logger,
        WinApplicationMetadataProvider metadataService,
        CredentialWorkflow credentials
    )
    {
        _logger = logger;
        _metadataService = metadataService;
        _credentials = credentials;
    }

    public async Task<IReadOnlyList<WinApplicationMetadata>> GetMetadata(
        CancellationToken cancellationToken
    )
    {
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var metadata = await _metadataService
                        .GetMetadata(cancellationToken)
                        .ConfigureAwait(false);
                    return metadata;
                }
                catch (MetadataLoadException ex) when (ex.IsRetryable && attempt < maxAttempts)
                {
                    _logger.ZLogWarning(ex, $"Failed to retrieve metadata on attempt {attempt}");
                    _credentials.Retry(ex.Message);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.ZLogError(ex, $"Failed to retrieve metadata");
            throw;
        }
        finally
        {
            _credentials.Reset();
        }
    }
}

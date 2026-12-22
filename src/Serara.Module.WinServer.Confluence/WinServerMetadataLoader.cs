using Serara.Core.Authentication;
using Serara.Infra.Confluence;

namespace Serara.Module.WinServer;

internal sealed class WinServerMetadataLoader : IWinApplicationMetadataLoader
{
    internal const int MaxAuthenticationAttempts = 3;

    private readonly ILogger<WinServerMetadataLoader> _logger;
    private readonly IWinApplicationMetadataLoader _localDebugMetadataLoader;
    private readonly IWinApplicationMetadataLoader _cachedMetadataLoader;
    private readonly IWinApplicationMetadataLoader _remoteMetadataLoader;
    private readonly Func<List<WinApplicationMetadata>, CancellationToken, Task> _storeCache;
    private readonly IAuthenticationHandler<BasicAuthCredential> _authenticationHandler;
    private readonly IConfluenceUserCredentialProvider _confluenceUserCredentialProvider;

    public WinServerMetadataLoader(
        ILogger<WinServerMetadataLoader> logger,
        CachedMetadataLoader cachedMetadataLoader,
        ConfluenceMetadataLoader confluenceMetadataLoader,
        IAuthenticationHandler<BasicAuthCredential> authenticationHandler,
        IConfluenceUserCredentialProvider confluenceUserCredentialProvider,
        LocalDebugMetadataLoader localDebugMetadataLoader
    )
        : this(
            logger,
            localDebugMetadataLoader,
            cachedMetadataLoader,
            confluenceMetadataLoader,
            cachedMetadataLoader.StoreAsync,
            authenticationHandler,
            confluenceUserCredentialProvider
        ) { }

    internal WinServerMetadataLoader(
        ILogger<WinServerMetadataLoader> logger,
        IWinApplicationMetadataLoader localDebugMetadataLoader,
        IWinApplicationMetadataLoader cachedMetadataLoader,
        IWinApplicationMetadataLoader remoteMetadataLoader,
        Func<List<WinApplicationMetadata>, CancellationToken, Task> storeCache,
        IAuthenticationHandler<BasicAuthCredential> authenticationHandler,
        IConfluenceUserCredentialProvider confluenceUserCredentialProvider
    )
    {
        _logger = logger;
        _localDebugMetadataLoader = localDebugMetadataLoader;
        _cachedMetadataLoader = cachedMetadataLoader;
        _remoteMetadataLoader = remoteMetadataLoader;
        _storeCache = storeCache;
        _authenticationHandler = authenticationHandler;
        _confluenceUserCredentialProvider = confluenceUserCredentialProvider;
    }

    public async Task<IReadOnlyList<WinApplicationMetadata>> Load(
        CancellationToken cancellationToken
    )
    {
        var localDebugMetadata = await _localDebugMetadataLoader
            .Load(cancellationToken)
            .ConfigureAwait(false);

        if (localDebugMetadata.Count > 0)
        {
            return localDebugMetadata;
        }

        var localCachedMetadata = await _cachedMetadataLoader
            .Load(cancellationToken)
            .ConfigureAwait(false);

        if (localCachedMetadata.Count > 0)
        {
            return localCachedMetadata;
        }

        string? retryMessage = null;
        for (var attempt = 1; attempt <= MaxAuthenticationAttempts; attempt++)
        {
            try
            {
                var credentials = await _authenticationHandler
                    .RequestCredentials(cancellationToken, retryMessage)
                    .ConfigureAwait(false);

                _confluenceUserCredentialProvider.Set(
                    new ConfluenceUserCredential(credentials.Username, credentials.Password)
                );

                var confluenceMetadata = await _remoteMetadataLoader
                    .Load(cancellationToken)
                    .ConfigureAwait(false);

                await CacheMetadata(confluenceMetadata, cancellationToken).ConfigureAwait(false);

                return confluenceMetadata;
            }
            catch (ConfluenceInvalidCredentialError ex) when (attempt < MaxAuthenticationAttempts)
            {
                _logger.ZLogWarning(
                    ex,
                    $"Confluence authentication failed on attempt {attempt} of {MaxAuthenticationAttempts}"
                );
                retryMessage =
                    $"Invalid credentials. Try again (attempt {attempt + 1} of {MaxAuthenticationAttempts}).";
            }
            catch (ConfluenceError ex)
            {
                _logger.ZLogError(ex, $"Confluence error during metadata load: {ex.Message}");
                throw;
            }
            catch (Exception ex)
            {
                _logger.ZLogError(
                    ex,
                    $"An unexpected error occurred while retrieving metadata from confluence"
                );
                throw;
            }
        }

        throw new ConfluenceInvalidCredentialError();
    }

    private async Task CacheMetadata(
        IReadOnlyList<WinApplicationMetadata> metadata,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await _storeCache(metadata.ToList(), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.ZLogError(ex, $"An error occurred while caching metadata");
        }
    }
}

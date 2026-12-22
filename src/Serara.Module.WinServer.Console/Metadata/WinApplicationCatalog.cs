namespace Serara.Module.WinServer.Console;

internal sealed class WinApplicationCatalog
{
    private readonly MetadataProvider _metadata;

    public WinApplicationCatalog(MetadataProvider metadata)
    {
        _metadata = metadata;
    }

    public IReadOnlyList<WinApplicationMetadata> Applications { get; private set; } = [];

    public async Task Load(CancellationToken cancellationToken) =>
        Applications = await _metadata.GetMetadata(cancellationToken).ConfigureAwait(false);
}

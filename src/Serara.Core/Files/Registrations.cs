using Microsoft.Extensions.Configuration;
using Serara.Options;

namespace Serara.Files;

public static class Registrations
{
    public static IServiceCollection AddSeraraFiles(
        this IServiceCollection services,
        IConfiguration? configuration = null
    )
    {
        services.TryAddSingleton<ZipFileSearcher>();
        services.TryAddSingleton<ILogRotation, LogRotation>();
        services.TryAddSingleton<FileSearcher>();
        services.TryAddSingleton<FileSystemEnumerator>();
        services.TryAddSingleton<ZipFileEntryExtractor>();
        services.TryAddSingleton<FileLauncher>();

        var fileOpening = services
            .AddOptions<FileOpeningOptions>()
            .WithValidator<FileOpeningOptions, FileOpeningOptionsValidator>();
        var fileSearch = services
            .AddOptions<FileSearchOptions>()
            .WithValidator<FileSearchOptions, FileSearchOptionsValidator>();
        var zipFileSearch = services
            .AddOptions<ZipFileSearchOptions>()
            .WithValidator<ZipFileSearchOptions, ZipFileSearchOptionsValidator>();
        var fileEnumerator = services.AddOptions<FileEnumeratorOptions>();

        if (configuration is not null)
        {
            fileOpening.Bind(configuration.GetSection("FileOpening"));
            fileSearch.Bind(configuration.GetSection($"SearchOptions:{nameof(FileSearchOptions)}"));
            zipFileSearch.Bind(
                configuration.GetSection($"SearchOptions:{nameof(ZipFileSearchOptions)}")
            );
            fileEnumerator.Bind(configuration.GetSection(nameof(FileEnumeratorOptions)));
        }

        services.TryAddSingleton<ITimeProvider, TimeProvider>();

        return services;
    }
}

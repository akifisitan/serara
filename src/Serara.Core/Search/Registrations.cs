using Microsoft.Extensions.Configuration;
using Serara.Options;

namespace Serara.Search;

public static class Registrations
{
    public static IServiceCollection AddSeraraSearch(
        this IServiceCollection services,
        IConfiguration? configuration = null
    )
    {
        services.AddSingleton<ISearchBackendRegistry, SearchBackendRegistry>();
        services.AddSingleton<ISearchExecutor, SearchExecutor>();
        services.AddSingleton<ISearchRunService, SearchRunService>();
        var options = services
            .AddOptions<SearchExecutionOptions>()
            .WithValidator<SearchExecutionOptions, SearchExecutionOptionsValidator>();

        if (configuration is not null)
        {
            options.Bind(
                configuration.GetSection($"SearchOptions:{nameof(SearchExecutionOptions)}")
            );
        }

        return services;
    }
}

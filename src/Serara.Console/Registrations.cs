using Serara.Files;
using Serara.Options;
using Serara.Search;

namespace Serara.Console;

public static class Registrations
{
    public static IServiceCollection AddSeraraConsole(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.AddSeraraFiles(configuration);
        services.AddSeraraSearch(configuration);

        services
            .AddOptions<SeraraConsoleAppOptions>()
            .Bind(configuration.GetSection(nameof(SeraraConsoleAppOptions)))
            .WithValidator<SeraraConsoleAppOptions, SeraraConsoleAppOptionsValidator>();
        services
            .AddOptions<UiOptions>()
            .BindConfiguration("Ui")
            .WithValidator<UiOptions, UiOptionsValidator>();

        services.AddSingleton<DialogHost>();
        services.AddSingleton<UiContext>();
        services.AddSingleton<ActivityWorkspace>();
        services.AddSingleton<IFileOpenService>(sp => sp.GetRequiredService<ActivityWorkspace>());
        services.AddSingleton<SearchWorkspace>();
        services.AddSingleton(sp => new SeraraConsoleApplication(
            sp.GetRequiredService<UiContext>(),
            sp.GetRequiredService<SearchWorkspace>(),
            sp.GetRequiredService<ActivityWorkspace>(),
            sp.GetServices<IInteractiveAction>(),
            sp.GetServices<IConsoleInitializer>()
        ));
        return services;
    }
}

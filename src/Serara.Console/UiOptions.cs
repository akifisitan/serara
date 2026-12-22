using FluentValidation;
using Serara.Tui;

namespace Serara.Console;

public sealed class UiOptions
{
    public bool MouseEnabled { get; set; }
    public int CompletedSessionLimit { get; set; } = 5;
    public int FileOperationConcurrency { get; set; } = 5;
    public int OpenConfirmationThreshold { get; set; } = 10;
    public Palette Theme { get; set; } = new();
    public Dictionary<string, string> Bindings { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    internal Dictionary<string, Shortcut> Resolve() =>
        ResolveCommands()
            .Values.Where(command => command.Shortcut != null)
            .ToDictionary(
                command => command.Definition.Id,
                command => command.Shortcut!,
                StringComparer.OrdinalIgnoreCase
            );

    internal IReadOnlyDictionary<string, ResolvedCommand> ResolveCommands() =>
        CommandCatalog.Resolve(Bindings);
}

public sealed class UiOptionsValidator : AbstractValidator<UiOptions>
{
    public UiOptionsValidator()
    {
        RuleFor(x => x.CompletedSessionLimit).GreaterThan(0);
        RuleFor(x => x.FileOperationConcurrency).InclusiveBetween(1, 128);
        RuleFor(x => x.OpenConfirmationThreshold).GreaterThan(0);
        RuleFor(x => x)
            .Custom(
                (options, context) =>
                {
                    try
                    {
                        options.Theme.Validate();
                        options.Resolve();
                    }
                    catch (FormatException ex)
                    {
                        context.AddFailure(ex.Message);
                    }
                }
            );
    }
}

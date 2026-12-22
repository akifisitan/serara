using FluentValidation;

namespace Serara.Files;

public sealed class FileOpeningOptions
{
    public FileApplicationOptions Editor { get; set; } = new();
    public FileApplicationOptions ArchiveViewer { get; set; } = new();
    public int FinishedOperationLimit { get; set; } = 1000;
}

public sealed class FileApplicationOptions
{
    public string? Executable { get; set; }
    public string[]? Arguments { get; set; }
}

internal sealed class FileOpeningOptionsValidator : AbstractValidator<FileOpeningOptions>
{
    public FileOpeningOptionsValidator()
    {
        RuleFor(options => options.FinishedOperationLimit).GreaterThanOrEqualTo(0);
        RuleFor(options => options.Editor).NotNull().SetValidator(new ApplicationValidator());
        RuleFor(options => options.ArchiveViewer)
            .NotNull()
            .SetValidator(new ApplicationValidator());
    }

    private sealed class ApplicationValidator : AbstractValidator<FileApplicationOptions>
    {
        public ApplicationValidator()
        {
            RuleFor(options => options.Executable)
                .Must(value => value is null || !string.IsNullOrWhiteSpace(value))
                .WithMessage("Executable must be omitted or name a program.");
            RuleFor(options => options.Arguments)
                .Must(args =>
                    args is null
                    || (
                        args.All(arg => arg is not null)
                        && args.Any(arg => arg.Contains("{file}", StringComparison.Ordinal))
                    )
                )
                .WithMessage("Arguments must contain a {file} placeholder.");
        }
    }
}

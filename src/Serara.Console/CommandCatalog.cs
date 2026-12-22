using Hex1b.Input;
using Serara.Tui;

namespace Serara.Console;

[Flags]
internal enum CommandScope
{
    SearchLanding = 1,
    SearchForm = 2,
    SearchResults = 4,
    Explorer = 8,
    Activity = 16,
    Table = SearchResults | Explorer,
    Global = SearchLanding | SearchForm | SearchResults | Explorer | Activity,
}

internal sealed record CommandDefinition(
    string Id,
    string Label,
    string Description,
    string DefaultShortcut,
    CommandScope Scope = CommandScope.Global,
    bool ShowInFooter = true,
    bool Required = false,
    Shortcut? FixedShortcut = null
);

internal sealed record ResolvedCommand(CommandDefinition Definition, Shortcut? Shortcut)
{
    public string Hint => $"{Shortcut} {Definition.Label}";

    public IEnumerable<Shortcut> Shortcuts
    {
        get
        {
            if (Shortcut is { } configured)
            {
                yield return configured;
            }
            if (Definition.FixedShortcut is { } fixedShortcut)
            {
                yield return fixedShortcut;
            }
            if (Definition.Id == "Quit" && Shortcut != CommandCatalog.QuitShortcut)
            {
                yield return CommandCatalog.QuitShortcut;
            }
        }
    }
}

internal static class CommandCatalog
{
    internal static readonly Shortcut ExitShortcut = Shortcut.Parse("Ctrl+C");
    private static readonly Shortcut FocusShortcut = Shortcut.Parse("F6");
    internal static readonly Shortcut QuitShortcut = Shortcut.Parse("F10");

    private static readonly CommandDefinition[] Definitions =
    [
        new("Help", "Help", "Show shortcuts available here", "Alt+H", Required: true),
        new("Quit", "Quit", "Request exit", "F10", Required: true, FixedShortcut: ExitShortcut),
        new("Search", "Search", "Switch to Search", "Alt+1", ShowInFooter: false, Required: true),
        new(
            "Explorer",
            "Explorer",
            "Switch to Explorer",
            "Alt+2",
            ShowInFooter: false,
            Required: true
        ),
        new(
            "Activity",
            "Activity",
            "Switch to Activity",
            "Alt+3",
            ShowInFooter: false,
            Required: true
        ),
        new(
            "Previous",
            "Previous workspace",
            "Switch to previous workspace",
            "Alt+LeftArrow",
            ShowInFooter: false
        ),
        new(
            "Next",
            "Next workspace",
            "Switch to next workspace",
            "Alt+RightArrow",
            ShowInFooter: false
        ),
        new(
            "NewSearch",
            "New search",
            "Start a new search",
            "Alt+N",
            CommandScope.SearchLanding | CommandScope.SearchResults
        ),
        new(
            "Cancel",
            "Cancel operation",
            "Cancel the search, directory load or highlighted file",
            "Alt+J"
        ),
        new(
            "CancelBatch",
            "Cancel batch",
            "Cancel the highlighted file's batch",
            "Alt+Shift+J",
            CommandScope.Activity
        ),
        new(
            "ClearFinished",
            "Clear finished",
            "Clear finished file operations",
            "Alt+Shift+X",
            CommandScope.Activity
        ),
        new(
            "Details",
            "Details",
            "Toggle the details pane",
            "Alt+D",
            CommandScope.Table | CommandScope.Activity
        ),
        new(
            "Refresh",
            "Refresh directory",
            "Reload the current directory",
            "Alt+R",
            CommandScope.Explorer
        ),
        new(
            "OpenInExplorer",
            "Open in Explorer",
            "Show the current directory or file in Windows Explorer",
            "Alt+O",
            CommandScope.Table | CommandScope.Activity
        ),
        new(
            "ToggleAll",
            "Toggle matches",
            "Toggle selection of all current matches",
            "Alt+A",
            CommandScope.Table
        ),
        new(
            "ClearSelection",
            "Clear selection",
            "Clear every selection, including hidden rows",
            "Alt+X",
            CommandScope.Table
        ),
        new(
            "CloseSession",
            "Close session",
            "Close the highlighted completed session",
            "Alt+W",
            CommandScope.SearchLanding
        ),
        new(
            "ClearSessions",
            "Clear completed",
            "Close all completed sessions",
            "Alt+Shift+W",
            CommandScope.SearchLanding
        ),
    ];

    public static IReadOnlyDictionary<string, ResolvedCommand> Resolve(
        IReadOnlyDictionary<string, string> bindings
    )
    {
        var definitions = Definitions.ToDictionary(
            command => command.Id,
            StringComparer.OrdinalIgnoreCase
        );
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, value) in bindings)
        {
            if (!definitions.ContainsKey(id))
            {
                throw new FormatException($"Unknown command '{id}'.");
            }
            if (!overrides.TryAdd(id, value))
            {
                throw new FormatException($"More than one shortcut override for '{id}'.");
            }
        }

        var commands = new Dictionary<string, ResolvedCommand>(StringComparer.OrdinalIgnoreCase);
        foreach (var command in Definitions)
        {
            var key = overrides.GetValueOrDefault(command.Id, command.DefaultShortcut);
            Shortcut? shortcut = null;
            if (!string.IsNullOrWhiteSpace(key))
            {
                shortcut = Parse(command.Id, key);
                foreach (var other in commands.Values)
                {
                    if (other.Shortcut == shortcut && (other.Definition.Scope & command.Scope) != 0)
                    {
                        throw new FormatException(
                            $"{other.Definition.Id} and {command.Id} both use {key}."
                        );
                    }
                }
            }
            else if (command.Required)
            {
                throw new FormatException($"{command.Id} requires a shortcut.");
            }
            commands.Add(command.Id, new ResolvedCommand(command, shortcut));
        }
        return commands;
    }

    private static Shortcut Parse(string id, string key)
    {
        Shortcut shortcut;
        try
        {
            shortcut = Shortcut.Parse(key);
        }
        catch (FormatException ex)
        {
            throw new FormatException($"{id}: {ex.Message}", ex);
        }
        if (
            shortcut == ExitShortcut
            || shortcut.Key is Hex1bKey.Escape or Hex1bKey.Tab
            || shortcut.Key == FocusShortcut.Key
            || (shortcut.Key == Hex1bKey.F10 && id != "Quit")
        )
        {
            throw new FormatException($"{id}: {key} is reserved.");
        }
        if (
            shortcut.Ctrl
            && !shortcut.Alt
            && shortcut.Key
                is Hex1bKey.A
                    or Hex1bKey.V
                    or Hex1bKey.X
                    or Hex1bKey.Backspace
                    or Hex1bKey.Delete
                    or Hex1bKey.LeftArrow
                    or Hex1bKey.RightArrow
                    or Hex1bKey.Enter
        )
        {
            throw new FormatException(
                $"{id}: {key} is reserved for text editing or form submission."
            );
        }
        return shortcut;
    }
}

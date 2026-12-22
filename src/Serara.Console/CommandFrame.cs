namespace Serara.Console;

internal sealed class CommandFrame
{
    private readonly Dictionary<string, Action> _actions = [];

    public CommandFrame(IReadOnlyDictionary<string, ResolvedCommand> commands)
    {
        Commands = commands;
    }

    public IReadOnlyDictionary<string, ResolvedCommand> Commands { get; }
    public Action? Back { get; private set; }
    public string BackLabel { get; private set; } = "";
    public IReadOnlyList<string>? KeyboardHelp { get; private set; }
    public Func<(string Text, string Label)?>? CopyProvider { get; private set; }

    public IEnumerable<(ResolvedCommand Command, Action Run)> AvailableCommands =>
        Commands
            .Values.Where(command => _actions.ContainsKey(command.Definition.Id))
            .Select(command => (command, _actions[command.Definition.Id]));

    public void Reset()
    {
        _actions.Clear();
        Back = null;
        BackLabel = "";
        KeyboardHelp = null;
        CopyProvider = null;
    }

    public void Register(string id, Action action) => _actions[Commands[id].Definition.Id] = action;

    public void SetBack(Action action, string label = "Go back")
    {
        Back = action;
        BackLabel = label;
    }

    public void SetKeyboardHelp(IReadOnlyList<string> lines) => KeyboardHelp = lines;

    public void SetCopy(Func<(string Text, string Label)?> provider) => CopyProvider = provider;

    public (string Text, string Label)? TryCopy() => CopyProvider?.Invoke();

    public bool Contains(string id) => _actions.ContainsKey(id);

    public Action this[string id] => _actions[id];
}

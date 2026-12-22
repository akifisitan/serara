using Hex1b.Input;

namespace Serara.Tui;

public sealed record Shortcut(Hex1bKey Key, bool Alt, bool Ctrl, bool Shift)
{
    public static Shortcut Parse(string value)
    {
        var parts = value.Split('+', StringSplitOptions.TrimEntries);
        var modifiers = parts[..^1].Select(x => x.ToUpperInvariant()).ToArray();
        var name = parts[^1];
        if (name.Length == 1 && char.IsAsciiDigit(name[0]))
        {
            name = "D" + name;
        }
        if (
            modifiers.Any(x => x is not ("ALT" or "CTRL" or "SHIFT"))
            || modifiers.Distinct().Count() != modifiers.Length
            || !Enum.TryParse<Hex1bKey>(name, true, out var key)
            || !Enum.IsDefined(key)
            || key == Hex1bKey.None
            || !string.Equals(name, key.ToString(), StringComparison.OrdinalIgnoreCase)
        )
        {
            throw new FormatException($"Unknown key combination '{value}'.");
        }
        var chord = new Shortcut(
            key,
            modifiers.Contains("ALT"),
            modifiers.Contains("CTRL"),
            modifiers.Contains("SHIFT")
        );
        if (!chord.Alt && !chord.Ctrl && key is not (>= Hex1bKey.F1 and <= Hex1bKey.F12))
        {
            throw new FormatException($"'{value}' conflicts with text input or navigation.");
        }
        return chord;
    }

    public void Bind(InputBindingsBuilder builder, Action run, string label) =>
        Bind(builder, _ => run(), label);

    public void Bind(
        InputBindingsBuilder builder,
        Action<InputBindingActionContext> run,
        string label
    )
    {
        var step = builder.Key(Key);
        if (Alt)
        {
            step.Alt();
        }
        if (Ctrl)
        {
            step.Ctrl();
        }
        if (Shift)
        {
            step.Shift();
        }
        step.Global().OverridesCapture().Action(run, label);
    }

    public override string ToString()
    {
        var name = Key switch
        {
            >= Hex1bKey.D0 and <= Hex1bKey.D9 => Key.ToString()[1..],
            Hex1bKey.LeftArrow => "←",
            Hex1bKey.RightArrow => "→",
            _ => Key.ToString(),
        };
        return (Ctrl ? "Ctrl+" : "") + (Alt ? "Alt+" : "") + (Shift ? "Shift+" : "") + name;
    }
}

using Hex1b.Theming;
using Hex1b.Widgets;

namespace Serara.Tui;

public sealed class Palette
{
    public string Primary { get; set; } = "#DBE8EE";
    public string Secondary { get; set; } = "#97AEBE";
    public string Accent { get; set; } = "#56D6DC";
    public string Selection { get; set; } = "#24566A";
    public string Success { get; set; } = "#93CE98";
    public string Warning { get; set; } = "#F3CB70";
    public string Error { get; set; } = "#FF8787";
    public string Border { get; set; } = "#537386";

    private static Hex1bColor Color(string value)
    {
        if (value.Length != 7 || value[0] != '#' || !value[1..].All(char.IsAsciiHexDigit))
        {
            throw new FormatException($"Expected a #RRGGBB theme color, got '{value}'.");
        }
        return Hex1bColor.FromRgb(
            Convert.ToByte(value[1..3], 16),
            Convert.ToByte(value[3..5], 16),
            Convert.ToByte(value[5..], 16)
        );
    }

    public void Validate()
    {
        foreach (
            var color in new[]
            {
                Primary,
                Secondary,
                Accent,
                Selection,
                Success,
                Warning,
                Error,
                Border,
            }
        )
        {
            Color(color);
        }
    }

    public Hex1bWidget Label(string text, string color) =>
        new ThemePanelWidget(
            t => t.Set(GlobalTheme.ForegroundColor, Color(color)),
            new TextBlockWidget(text)
        );

    public Hex1bTheme Apply(Hex1bTheme t) =>
        t.Set(GlobalTheme.ForegroundColor, Color(Primary))
            .Set(ButtonTheme.FocusedBackgroundColor, Color(Selection))
            .Set(ButtonTheme.FocusedForegroundColor, Color(Primary))
            .Set(TableTheme.BorderColor, Color(Border))
            .Set(TableTheme.FocusedBorderColor, Color(Accent));
}

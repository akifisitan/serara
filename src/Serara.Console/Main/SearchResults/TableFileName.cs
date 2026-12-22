using Hex1b;

namespace Serara.Console;

internal static class TableFileName
{
    public static string Fit(string name, int width)
    {
        var length = DisplayWidth.GetStringWidth(name);
        if (length <= width)
        {
            return name;
        }
        var suffix = (width - 1) / 2;
        var (start, _, _, _) = DisplayWidth.SliceByDisplayWidth(name, 0, width - suffix - 1);
        var (end, _, _, _) = DisplayWidth.SliceByDisplayWidth(name, length - suffix, suffix);
        return start + "…" + end;
    }
}

using Hex1b;
using Hex1b.Widgets;

namespace Serara.Tui;

public static class CenteredPane
{
    public static Hex1bWidget Create(Hex1bWidget content, int availableWidth)
    {
        var width = Math.Clamp(availableWidth - 2, 1, 68);
        var left = Math.Max(0, (availableWidth - width) / 2);
        var ctx = new RootContext();

        // HStack allocates fixed widths directly. Align measures its child at a loose width.
        return ctx.VStack(v =>
            [
                v.Text("").FixedHeight(2),
                v.HStack(h => [h.Text("").FixedWidth(left), content.FixedWidth(width)])
                    .FillHeight(),
            ]
        );
    }
}

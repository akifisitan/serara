using Hex1b;
using Hex1b.Input;
using Serara.Module.WinServer.Console;

namespace Serara.Tests;

internal static class WinServerTests
{
    public static void Run()
    {
        var root = Path.GetFullPath("Logs");
        var matchingRoot = root.ToUpperInvariant();
        var parent = WinServerFileExplorerAction.ParentWithinRoot(
            Path.Combine(matchingRoot, "child", "..", "live"),
            root + Path.DirectorySeparatorChar
        );
        if (
            parent != matchingRoot
            || WinServerFileExplorerAction.ParentWithinRoot(matchingRoot, root) != null
            || WinServerFileExplorerAction.ParentWithinRoot(root + "Backup", root) != null
            || WinServerFileExplorerAction.ParentWithinRoot(Path.GetPathRoot(root)!, root) != null
        )
        {
            throw new InvalidOperationException("Explorer parent navigation escaped its root.");
        }

        var password = new MaskedPassword();
        password.Insert("a🔒z");
        password.Mask.CursorPosition = 2;
        password.Mask.SelectionAnchor = 1;
        var bindings = new InputBindingsBuilder();
        new TextBoxNode().ConfigureDefaultBindings(bindings);
        password.BindTyping(bindings);
        bindings.CharacterBindings.First(binding => binding.Matches("•")).Execute("•");
        if (password.Value != "a•z" || password.Mask.Text != "•••")
        {
            throw new InvalidOperationException("A literal bullet did not replace the selection.");
        }
        password.Mask.SelectAll();
        password.Insert(" •\n🔒 ");
        if (password.Value != " •\n🔒 " || password.Mask.Text != "•••••")
        {
            throw new InvalidOperationException("Password input was altered or unmasked.");
        }
        password.Mask.CursorPosition = 3;
        password.Delete(1);
        if (password.Value != " •\n ")
        {
            throw new InvalidOperationException("Password deletion split a Unicode character.");
        }

        password.Clear();
        password.Insert("alpha beta_123");
        bindings.CharacterBindings.First(binding => binding.Matches("\b")).Execute("\b");
        if (password.Value != "alpha " || password.Mask.Text != "••••••")
        {
            throw new InvalidOperationException(
                "Ctrl+Backspace did not delete the previous password word."
            );
        }
        bindings.CharacterBindings.First(binding => binding.Matches("\u007f")).Execute("\u007f");
        if (password.Value != "alpha" || password.Mask.Text != "•••••")
        {
            throw new InvalidOperationException("Backspace did not delete one password character.");
        }
        if (
            bindings.Bindings.Any(binding =>
                binding.FirstStep.Key == Hex1bKey.X
                && binding.FirstStep.Modifiers == Hex1bModifiers.Control
            )
        )
        {
            throw new InvalidOperationException("Password box should not bind Ctrl+X.");
        }
    }
}

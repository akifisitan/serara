using System.ComponentModel;
using System.Runtime.InteropServices;
using Hex1b;

namespace Serara.Console;

internal sealed class WindowsKeyboardPresentation : IHex1bTerminalPresentationAdapter
{
    private const int StandardInput = -10;
    private const uint EnableMouseInput = 0x0010;
    private readonly ConsolePresentationAdapter _console = new(enableMouse: false);

    public int Width => _console.Width;
    public int Height => _console.Height;
    public TerminalCapabilities Capabilities => _console.Capabilities;
    public bool AnswersProtocolQueriesDirectly => _console.AnswersProtocolQueriesDirectly;

    public event Action<int, int>? Resized
    {
        add => _console.Resized += value;
        remove => _console.Resized -= value;
    }

    public event Action? Disconnected
    {
        add => _console.Disconnected += value;
        remove => _console.Disconnected -= value;
    }

    public async ValueTask EnterRawModeAsync(CancellationToken ct = default)
    {
        try
        {
            var input = GetStdHandle(StandardInput);
            var entering = _console.EnterRawModeAsync(ct);
            // Hex1b 0.176 sets ENABLE_MOUSE_INPUT in both Windows raw modes.
            // ConPTY translates that console flag into upstream mouse tracking.
            var updated =
                GetConsoleMode(input, out var mode)
                && SetConsoleMode(input, mode & ~EnableMouseInput);
            var error = updated ? 0 : Marshal.GetLastWin32Error();
            await entering.ConfigureAwait(false);
            if (!updated)
            {
                throw new Win32Exception(error, "Could not disable console mouse input.");
            }
        }
        catch
        {
            await _console.ExitRawModeAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public ValueTask ExitRawModeAsync(CancellationToken ct = default) =>
        _console.ExitRawModeAsync(ct);

    public ValueTask WriteOutputAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
        _console.WriteOutputAsync(data, ct);

    public ValueTask<ReadOnlyMemory<byte>> ReadInputAsync(CancellationToken ct = default) =>
        _console.ReadInputAsync(ct);

    public ValueTask FlushAsync(CancellationToken ct = default) => _console.FlushAsync(ct);

    public (int Row, int Column) GetCursorPosition() => _console.GetCursorPosition();

    public ValueTask DisposeAsync() => _console.DisposeAsync();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(nint handle, out uint mode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(nint handle, uint mode);
}

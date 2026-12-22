using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Serara.Verification;

internal sealed record OperatorWindow(
    long Handle,
    int ProcessId,
    long StartedUtcTicks,
    string Title
)
{
    public static OperatorWindow? Find(string title, string processName, int? processId = null)
    {
        OperatorWindow? result = null;
        EnumWindows(
            (handle, _) =>
            {
                var caption = new char[512];
                var length = GetWindowText(handle, caption, caption.Length);
                if (length == 0 || !caption.AsSpan(0, length).SequenceEqual(title))
                {
                    return true;
                }
                var thread = GetWindowThreadProcessId(handle, out var pid);
                if (thread == 0 || processId is not null && processId != pid)
                {
                    return true;
                }
                try
                {
                    using var process = Process.GetProcessById(pid);
                    if (
                        !string.Equals(
                            process.ProcessName,
                            processName,
                            StringComparison.OrdinalIgnoreCase
                        )
                    )
                    {
                        return true;
                    }
                    result = new OperatorWindow(
                        handle.ToInt64(),
                        pid,
                        process.StartTime.ToUniversalTime().Ticks,
                        title
                    );
                    return false;
                }
                catch (ArgumentException)
                {
                    return true;
                }
            },
            IntPtr.Zero
        );
        return result;
    }

    public bool IsCurrent(string processName) => this == Find(Title, processName, ProcessId);

    public void Close(string processName)
    {
        if (
            IsCurrent(processName)
            && !PostMessage(new IntPtr(Handle), 0x0010, IntPtr.Zero, IntPtr.Zero)
        )
        {
            throw new InvalidOperationException($"Could not close owned window {Title}.");
        }
    }

    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, [Out] char[] text, int capacity);

    [DllImport("user32.dll")]
    private static extern int GetWindowThreadProcessId(IntPtr window, out int processId);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam
    );
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Serara.Verification;

// An NTFS oplock holds a competing open until this fixture closes its handle.
internal sealed class FixtureOplock : IDisposable
{
    private const uint RequestLevelOneOplock = 0x00090000;
    private readonly SafeFileHandle _file;
    private readonly EventWaitHandle _broken = new(false, EventResetMode.ManualReset);
    private readonly IntPtr _overlapped = Marshal.AllocHGlobal(Marshal.SizeOf<Overlapped>());
    private readonly bool _pending;
    private bool _disposed;

    public FixtureOplock(string path)
    {
        // A native handle keeps this request off FileStream's managed completion port.
        _file = CreateFile(path, 0xC0000000, 7, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (_file.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            Dispose();
            throw new Win32Exception(error, "Could not open the fixture for an NTFS oplock.");
        }
        Marshal.StructureToPtr(
            new Overlapped { EventHandle = _broken.SafeWaitHandle.DangerousGetHandle() },
            _overlapped,
            false
        );
        if (
            !DeviceIoControl(
                _file,
                RequestLevelOneOplock,
                IntPtr.Zero,
                0,
                IntPtr.Zero,
                0,
                IntPtr.Zero,
                _overlapped
            )
        )
        {
            var error = Marshal.GetLastWin32Error();
            if (error == 997)
            {
                _pending = true;
                return;
            }
            Dispose();
            throw new Win32Exception(error, "Could not acquire the fixture NTFS oplock.");
        }
        Dispose();
        throw new InvalidOperationException("The fixture oplock completed synchronously.");
    }

    public bool OpenIsWaiting => _broken.WaitOne(0);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (_pending)
        {
            CancelIoEx(_file, _overlapped);
            GetOverlappedResult(_file, _overlapped, out _, true);
        }
        _file.Dispose();
        Marshal.FreeHGlobal(_overlapped);
        _broken.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Overlapped
    {
        public IntPtr Internal;
        public IntPtr InternalHigh;
        public uint Offset;
        public uint OffsetHigh;
        public IntPtr EventHandle;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device,
        uint controlCode,
        IntPtr input,
        uint inputLength,
        IntPtr output,
        uint outputLength,
        IntPtr bytesReturned,
        IntPtr overlapped
    );

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string path,
        uint access,
        uint share,
        IntPtr security,
        uint disposition,
        uint flags,
        IntPtr template
    );

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOverlappedResult(
        SafeFileHandle file,
        IntPtr overlapped,
        out uint bytes,
        [MarshalAs(UnmanagedType.Bool)] bool wait
    );
}

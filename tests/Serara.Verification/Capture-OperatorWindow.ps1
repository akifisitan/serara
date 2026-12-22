param(
    [long] $HandleValue,
    [int] $ProcessId,
    [long] $StartedUtcTicks,
    [string] $Title,
    [string] $Destination
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class OwnedCapture {
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] public static extern int GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr window, StringBuilder title, int size);
}
"@
$handle = [IntPtr]::new($HandleValue)
$actualPid = 0
$caption = [Text.StringBuilder]::new(512)
[void] [OwnedCapture]::GetWindowThreadProcessId($handle, [ref] $actualPid)
[void] [OwnedCapture]::GetWindowText($handle, $caption, $caption.Capacity)
if ($actualPid -ne $ProcessId -or $caption.ToString() -cne $Title -or
    (Get-Process -Id $actualPid).StartTime.ToUniversalTime().Ticks -ne $StartedUtcTicks) {
    throw 'Owned window identity changed.'
}
$rect = New-Object 'OwnedCapture+Rect'
if ([OwnedCapture]::IsIconic($handle) -or -not [OwnedCapture]::GetWindowRect($handle, [ref] $rect)) {
    throw 'Restore the owned window before capturing it.'
}
$bitmap = [Drawing.Bitmap]::new(($rect.Right - $rect.Left), ($rect.Bottom - $rect.Top))
try {
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $dc = $graphics.GetHdc()
        try {
            if (-not [OwnedCapture]::PrintWindow($handle, $dc, 2)) {
                throw 'Windows could not capture the owned window.'
            }
        } finally { $graphics.ReleaseHdc($dc) }
    } finally { $graphics.Dispose() }
    $bitmap.Save($Destination, [Drawing.Imaging.ImageFormat]::Png)
} finally { $bitmap.Dispose() }

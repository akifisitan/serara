using System.ComponentModel;
using System.Diagnostics;

namespace Serara.Files;

public sealed class FileLauncher
{
    private readonly FileOpeningOptions _options;

    public FileLauncher(IOptions<FileOpeningOptions> options) => _options = options.Value;

    public void Open(string path, bool archive, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
        {
            throw new FileNotFoundException(
                "Expected a file, but the path names a directory.",
                path
            );
        }
        using (
            File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)
        ) { }

        var application = archive ? _options.ArchiveViewer : _options.Editor;
        var executable = application.Executable
            ?? (archive ? Utils.ZipViewerPath : Utils.GetFileEditorPath());
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in application.Arguments ?? ["{file}"])
        {
            start.ArgumentList.Add(argument.Replace("{file}", path, StringComparison.Ordinal));
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var process = Process.Start(start)
                ?? throw new IOException($"Could not launch '{executable}'.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
        {
            throw new IOException($"Executable not found: '{executable}'.", ex);
        }
        catch (Win32Exception ex)
        {
            throw new IOException($"Could not launch '{executable}': {ex.Message}", ex);
        }
    }
}

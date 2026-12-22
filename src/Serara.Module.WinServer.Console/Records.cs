using System.IO.Enumeration;
using Serara.Files;

namespace Serara.Module.WinServer.Console;

internal sealed record LogFileExploreFilter : IFileSystemEnumerationFilter
{
    public bool RecurseIntoEntry(ref FileSystemEntry entry) => false;

    public bool IncludeEntry(ref FileSystemEntry entry) =>
        entry.IsDirectory
        || entry.FileName.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
        || entry.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
}

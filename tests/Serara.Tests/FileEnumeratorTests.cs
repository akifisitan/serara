using System.IO.Enumeration;
using Serara.Files;

namespace Serara.Tests;

internal static class FileEnumeratorTests
{
    public static void StopsAfterCancellation()
    {
        var directory = Directory.CreateTempSubdirectory("serara-enumerator-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "a.log"), "");
            File.WriteAllText(Path.Combine(directory.FullName, "b.log"), "");
            using var cancellation = new CancellationTokenSource();
            using var entries = new FileSystemEnumerator()
                .EnumerateFilesToFileSystemInfo(
                    directory.FullName,
                    new AcceptFiles(),
                    cancellation.Token
                )
                .GetEnumerator();
            if (!entries.MoveNext())
            {
                throw new InvalidOperationException("The first fixture file was not enumerated.");
            }
            cancellation.Cancel();
            try
            {
                entries.MoveNext();
            }
            catch (OperationCanceledException ex) when (ex.CancellationToken == cancellation.Token)
            {
                System.Console.WriteLine(
                    "Filesystem enumeration observes its caller's token after yielding a file."
                );
                return;
            }
            throw new InvalidOperationException("Enumeration continued after cancellation.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class AcceptFiles : IFileSystemEnumerationFilter
    {
        public bool IncludeEntry(ref FileSystemEntry entry) => !entry.IsDirectory;

        public bool RecurseIntoEntry(ref FileSystemEntry entry) => false;
    }
}

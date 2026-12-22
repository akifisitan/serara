using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serara.Files;
using Serara.Hosting;

namespace Serara.Verification;

internal static class DirectoryLoadHost
{
    public static int Run() =>
        InteractiveHost.Run(() =>
        {
            var builder = Host.CreateApplicationBuilder(
                new HostApplicationBuilderSettings
                {
                    DisableDefaults = true,
                    ContentRootPath = Environment.CurrentDirectory,
                }
            );
            builder.Configuration.AddJsonFile("config.json");
            builder.Services.AddSingleton<FileSystemEnumerator, ControlledEnumerator>();
            builder.Services.AddSeraraHosting(builder.Configuration);
            return builder.Build();
        });

    private sealed class ControlledEnumerator : FileSystemEnumerator
    {
        public override IEnumerable<FileSystemInfo> EnumerateFilesToFileSystemInfo<TFilter>(
            string rootDirectoryPath,
            TFilter filter,
            CancellationToken cancellationToken,
            bool ignoreInaccessible = true
        )
        {
            var entries = base.EnumerateFilesToFileSystemInfo(
                rootDirectoryPath,
                filter,
                cancellationToken,
                ignoreInaccessible
            );
            foreach (var entry in entries)
            {
                yield return entry;
                if (!File.Exists("directory.hold"))
                {
                    continue;
                }
                File.WriteAllText("directory.hold", rootDirectoryPath);
                File.Move("directory.hold", "directory.entered");
                if (cancellationToken.WaitHandle.WaitOne(25))
                {
                    Cancel();
                }
                var deadline = Environment.TickCount64 + 15000;
                while (!File.Exists("directory.release") && Environment.TickCount64 < deadline)
                {
                    if (cancellationToken.WaitHandle.WaitOne(25))
                    {
                        Cancel();
                    }
                }
                if (!File.Exists("directory.release"))
                {
                    throw new TimeoutException("The directory fixture was never released.");
                }
                if (File.ReadAllText("directory.release") == "fail")
                {
                    throw new IOException("Controlled directory read failure.");
                }
            }

            void Cancel()
            {
                File.WriteAllText("directory.cancelled", rootDirectoryPath);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }
}

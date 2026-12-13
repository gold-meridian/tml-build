using System;
using System.Threading.Tasks;
using CliFx;
using CliFx.Attributes;
using CliFx.Infrastructure;
using Tomat.TML.Build.Common;

namespace Tomat.TML.Build.Cli.Commands;

[Command("version cache", Description = "Invalidates and refreshes the cached tModLoader versions")]
public class VersionCacheCommand : ICommand
{
    [CommandOption("force", 'f', Description = "Forces the cache to be refreshed")]
    public bool Forced { get; set; }

    async ValueTask ICommand.ExecuteAsync(IConsole console)
    {
        var cache = VersionManager.ReadCachedVersions(VersionManager.DefaultCacheDir);

        if (VersionManager.RefreshCache(ref cache, Forced ? null : TimeSpan.FromHours(1)))
        {
            await console.Output.WriteLineAsync("Cache refreshed successfully");
            Environment.ExitCode = 0;
        }
        else
        {
            await console.Error.WriteLineAsync("Cache unchanged (already fresh or refresh unavailable)");
            Environment.ExitCode = 1;
        }
    }
}

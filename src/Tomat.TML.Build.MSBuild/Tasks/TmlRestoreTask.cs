using System.IO;
using Microsoft.Build.Framework;
using Tomat.TML.Build.Common;
using Tomat.TML.Build.Common.Utilities;

namespace Tomat.TML.Build.MSBuild.Tasks;

public sealed class TmlRestoreTask : BaseTask
{
    [Required]
    public required string TmlVersion { get; set; }

    [Required]
    public required string CacheDir { get; set; }

    [Required]
    public required string AliasPropsFile { get; set; }

    [Output]
    public string? ReleaseVersion { get; private set; }

    [Output]
    public string? TargetsPath { get; private set; }

    [Output]
    public string? GameAssembly { get; private set; }

    [Output]
    public string? GameVersion { get; private set; }

    protected override bool Run()
    {
        Log.LogMessage(MessageImportance.Normal, "TmlRestoreTask: resolving tML version '{0}'", TmlVersion);

        var log = new Logger(Log);
        var version = TmlVersion.ToLowerInvariant();
        var cache = VersionManager.ReadOrCreateVersionCache(CacheDir, version, log);
        var resolved = VersionManager.EnsureVersionReadyAsync(log, cache, version, AliasPropsFile).GetAwaiter().GetResult();
        ReleaseVersion = resolved == ModLoaderVersion.Unknown ? null : resolved.ToString();
        TargetsPath = version switch
        {
            "steam" => cache.GetLocalTargetsPath(cache.SteamPath),
            "dev" => cache.GetLocalTargetsPath(cache.DevPath),
            _ => cache.GetTargetsPath(resolved),
        };

        if (TargetsPath is not null)
        {
            GameAssembly = Path.Combine(Path.GetDirectoryName(TargetsPath)!, "tModLoader.dll");
            GameVersion = LocalBuildRevision.GetTerrariaVersion(GameAssembly);
        }

        return true;
    }
}

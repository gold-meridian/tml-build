using System.IO;

namespace Tomat.TML.ClientBootstrap.Features.AssetHotReloading;

internal readonly struct HotAssetChange(FileSystemEventArgs args)
{
    public string AssetName { get; } = GetAssetName(args.Name);

    public string? OldAssetName { get; } = args is RenamedEventArgs renamed ? GetAssetName(renamed.OldName) : null;

    public string FullPath => args.FullPath;

    public bool IsIgnored => IgnoreCompletely(AssetName) || (OldAssetName is { } old && IgnoreCompletely(old));

    private static string GetAssetName(string? name)
    {
        return name?.Replace('\\', '/') ?? string.Empty;
    }

    // ModCompile.IgnoreCompletely
    private static bool IgnoreCompletely(string path)
    {
        return path.Length == 0
            || path[0] == '.'
            || path.StartsWith("bin/")
            || path.StartsWith("obj/");
    }
}

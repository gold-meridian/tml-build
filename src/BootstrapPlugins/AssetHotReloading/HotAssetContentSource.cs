using System;
using System.Collections.Generic;
using System.IO;
using ReLogic.Content;
using ReLogic.Content.Sources;

namespace Tomat.TML.ClientBootstrap.Features.AssetHotReloading;

internal sealed class HotAssetContentSource : ContentSource
{
    public string[] AssetPaths
    {
        get => assetPaths;
        set => assetPaths = value;
    }

    private readonly string directory;
    private readonly string prefix;

    /// <summary>
    ///     Initializes the content source to read from the base directory
    ///     <paramref name="directory"/>.
    /// </summary>
    public HotAssetContentSource(string directory, string prefix = "")
    {
        this.directory = directory;
        this.prefix = prefix;
        assetPaths = [];
    }

    /// <summary>
    ///     Refreshes asset names given the current value of
    ///     <see cref="AssetPaths"/>.
    /// </summary>
    public void RefreshAssetNames()
    {
        try
        {
            SetAssetNames(AssetPaths);
        }
        catch (Exception ex)
        {
            new GameLogWrapper(HotAssetSystem.Logger).Warn("Failed to refresh asset names: " + ex);
        }
    }

    /// <summary>
    ///     Opens a stream to a file directly on disk.
    /// </summary>
    public override Stream OpenStream(string fullAssetName)
    {
        var path = fullAssetName.Replace('\\', '/');
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new FileNotFoundException($"Asset '{path}' does not belong to '{prefix}'");
        }

        return File.OpenRead(Path.Combine(directory, path[prefix.Length..]));
    }

#if CONTENT_SOURCE_REFRESH
    public override string? FileWatcherPath => null;

    public override void Refresh()
    {
        RefreshAssetNames();
    }
#endif
}

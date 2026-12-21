using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using log4net;
using ReLogic.Content;
using ReLogic.Content.Readers;
using ReLogic.Utilities;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.Assets;
using Tomat.TML.ClientBootstrap.Framework;

namespace Tomat.TML.ClientBootstrap.Features.AssetHotReloading;

internal sealed record HotReloadContext(Mod Mod, string DirectoryPath, string Prefix) : IDisposable
{
    public (string Mod, string Directory) Id => (Mod.Name, Prefix.Length == 0 ? "" : DirectoryPath);

    public FileSystemWatcher Watcher { get; } = new(DirectoryPath)
    {
        NotifyFilter = NotifyFilters.Attributes | NotifyFilters.Security | NotifyFilters.Size | NotifyFilters.CreationTime | NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.LastWrite,
        IncludeSubdirectories = true,
    };

    public HotAssetContentSource Source { get; } = new(DirectoryPath, Prefix);

    public bool NeedsReload { get; set; }

    public void Dispose()
    {
        Watcher.Dispose();
    }
}

internal static class HotAssetSystem
{
    private static readonly Dictionary<string, HotAssetReloader> reloader_by_extension = new()
    {
        { ".fx", new ShaderSourceHotReloader() },
        { ".hlsl", new ShaderSourceHotReloader() },
    };

    public static string? NativesDir { get; private set; }

    public static ILog Logger { get; private set; } = LogManager.GetLogger("AssetHotReload");

    public static bool IsReloadingAssetsRightNow { get; private set; }

    private static readonly Dictionary<(string Mod, string Directory), HotReloadContext> mods = [];
    private static string[] supportedExtensions = [];

    private static CancellationTokenSource? tokenSource;

    public static void Initialize(in LaunchContext ctx)
    {
        NativesDir = ctx.SdkNativesDirectory;

        ctx.Hooks.Add(
            typeof(PngReader).GetMethod("PreMultiplyAlpha", BindingFlags.NonPublic | BindingFlags.Static)!,
            PreMultiplyAlpha_SkipIfLoadingFromMod
        );

        ctx.Hooks.Add(
            typeof(TModContentSource).GetMethod(nameof(TModContentSource.OpenStream), BindingFlags.Public | BindingFlags.Instance)!,
            OpenStream_UseHotReloadContext
        );

        ctx.Hooks.Add(
            typeof(ModContent).GetMethod(nameof(ModContent.Load), BindingFlags.NonPublic | BindingFlags.Static)!,
            Load_HandleModListeners
        );

        ctx.Hooks.Add(
            typeof(ModContent).GetMethod(nameof(ModContent.Unload), BindingFlags.NonPublic | BindingFlags.Static)!,
            Unload_DisposeModListeners
        );

        return;

        static void PreMultiplyAlpha_SkipIfLoadingFromMod(Action<nint, int> orig, nint img, int len)
        {
            if (IsReloadingAssetsRightNow)
            {
                return;
            }

            orig(img, len);
        }

        static Stream OpenStream_UseHotReloadContext(Func<TModContentSource, string, Stream> orig, TModContentSource self, string assetName)
        {
            lock (mods)
            {
                if (mods.TryGetValue((self.file.Name, ""), out var ctx) && ctx.Source.EnumerateAssets().Contains(assetName))
                {
                    return ctx.Source.OpenStream(assetName);
                }
            }

            return orig(self, assetName);
        }

        static void Load_HandleModListeners(Action<CancellationToken> orig, CancellationToken token)
        {
            orig(token);

            try
            {
                lock (mods)
                {
                    if (mods.Count != 0)
                    {
                        throw new Exception("Mod listeners aren't cleared?!");
                    }

                    foreach (var mod in ModLoader.Mods.Where(x => !string.IsNullOrEmpty(x.SourceFolder) && Directory.Exists(x.SourceFolder)))
                    {
                        var directory = Path.GetFullPath(mod.SourceFolder);
                        {
                            mods[(mod.Name, "")] = new HotReloadContext(mod, directory, "");
                            AddAssetSources(mod, directory);
                        }
                    }

                    supportedExtensions = Main.instance.Services.Get<AssetReaderCollection>().GetSupportedExtensions();
                    foreach (var mod in mods.Values)
                    {
                        mod.Watcher.Changed += (_, args) => OnFileChanged(mod, args);
                        mod.Watcher.Created += (_, args) => OnFileChanged(mod, args);
                        mod.Watcher.Deleted += (_, args) => OnFileChanged(mod, args);
                        mod.Watcher.Renamed += (_, args) => OnFileChanged(mod, args);
                        mod.Watcher.EnableRaisingEvents = true;
                    }

                    SpinUpThread();
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Failed to load mod listeners: {e}");
            }
        }

        static void Unload_DisposeModListeners(Action orig)
        {
            try
            {
                HotReloadContext[] listeners;
                CancellationTokenSource? previous;
                lock (mods)
                {
                    listeners = mods.Values.ToArray();
                    mods.Clear();
                    previous = tokenSource;
                    tokenSource = null;
                }

                previous?.Cancel();
                previous?.Dispose();
                foreach (var mod in listeners)
                {
                    mod.Dispose();
                }
            }
            catch (Exception e)
            {
                Logger.Error($"Failed to dispose mod listeners: {e}");
            }

            orig();
        }
    }

    private static void AddAssetSources(Mod mod, string directory)
    {
        var manifest = Path.Combine(directory, "obj", mod.Name + ".tmlassets");
        if (!File.Exists(manifest))
        {
            return;
        }

        try
        {
            var assemblies = AssemblyLoadContext.GetLoadContext(mod.Code)!.Assemblies.ToArray();
            foreach (var line in File.ReadLines(manifest))
            {
                var parts = line.Split('|', 3);
                if (parts.Length != 3 || !Directory.Exists(parts[2]))
                {
                    continue;
                }

                var assembly = assemblies.FirstOrDefault(a => a.GetName().Name == parts[0]);
                if (assembly is null || assembly.GetManifestResourceNames().Length == 0)
                {
                    continue;
                }

                var getAssetKey = assembly.GetType(parts[1])?.GetMethod("GetAssetKey", BindingFlags.Static | BindingFlags.Public, [typeof(string)]);
                if (getAssetKey?.Invoke(null, [""]) is not string key || !key.StartsWith(mod.Name + "/", StringComparison.Ordinal))
                {
                    Logger.Warn($"Could not resolve the asset prefix of '{parts[0]}' in '{mod.Name}'");
                    continue;
                }

                var prefix = key[(mod.Name.Length + 1)..];
                if (!prefix.EndsWith('/') || mods.ContainsKey((mod.Name, parts[2])))
                {
                    Logger.Warn($"Invalid or duplicate asset source '{parts[2]}' in '{mod.Name}'");
                    continue;
                }

                mods.Add((mod.Name, parts[2]), new HotReloadContext(mod, parts[2], prefix));
            }
        }
        catch (Exception e)
        {
            Logger.Warn($"Could not register additional asset sources from '{manifest}': {e}");
        }
    }

    public static void LoadContent(in LaunchContext ctx)
    {
        SpinUpThread();
    }

    private static void SpinUpThread()
    {
        lock (mods)
        {
            if (tokenSource is not null)
            {
                return;
            }

            tokenSource = new CancellationTokenSource();
            var token = tokenSource.Token;
            Task.Run(() => UpdateAssetReloader(token), token);
        }

        static async Task UpdateAssetReloader(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    HotReloadContext[] pending;
                    lock (mods)
                    {
                        pending = mods.Values.Where(mod => mod.NeedsReload).ToArray();
                    }

                    foreach (var mod in pending)
                    {
                        ReloadModAssets(mod);
                    }

                    await Task.Delay(1000, token);
                }
            }
            finally
            {
                lock (mods)
                {
                    if (tokenSource?.Token == token)
                    {
                        tokenSource.Dispose();
                        tokenSource = null;
                    }
                }
            }
        }
    }

    private static void ReloadModAssets(HotReloadContext mod)
    {
        // Forcefully reload assets.
        Main.RunOnMainThread(
            () =>
            {
                HotAssetContentSource[] overrides;
                lock (mods)
                {
                    if (!mod.NeedsReload || !mods.TryGetValue(mod.Id, out var current) || !ReferenceEquals(current, mod))
                    {
                        return;
                    }

                    var sources = mods.Values.Where(x => x.Mod == mod.Mod).ToArray();
                    foreach (var source in sources)
                    {
                        source.NeedsReload = false;
                    }

                    overrides = sources.Select(x => x.Source).ToArray();
                }

                IsReloadingAssetsRightNow = true;
                try
                {
                    // First set to only the normal content source to unapply any
                    // previous hot reload changes, then apply with the hot reload
                    // source to re-apply changes.
                    // We can't just re-apply with the hot reload source already
                    // present because if a modified file is modified again, it
                    // won't be replicated in-game (without first unapplying).
                    mod.Mod.Assets.SetSources([mod.Mod.RootContentSource]);
                    mod.Mod.Assets.SetSources([.. overrides, mod.Mod.RootContentSource]);
                }
                finally
                {
                    IsReloadingAssetsRightNow = false;
                }
            }
        );
    }

    private static void OnFileChanged(HotReloadContext mod, FileSystemEventArgs args)
    {
        var change = new HotAssetChange(args);

        var assetName = mod.Prefix + change.AssetName;
        var oldName = change.OldAssetName is null ? null : mod.Prefix + change.OldAssetName;
        var add = args.ChangeType != WatcherChangeTypes.Deleted && !change.IsIgnored;
        var extension = Path.GetExtension(change.AssetName);
        if (add && reloader_by_extension.TryGetValue(extension, out var reloader))
        {
            lock (mods)
            {
                if (!mods.TryGetValue(mod.Id, out var listener) || !ReferenceEquals(listener, mod))
                {
                    return;
                }
            }

            reloader.OnWatcherUpdate(mod.DirectoryPath, change.FullPath);
            add = reloader.QueuePath(change.AssetName);
        }

        add = add && supportedExtensions.Contains(extension);
        if (!add && !supportedExtensions.Contains(Path.GetExtension(oldName ?? assetName)))
        {
            return;
        }

        lock (mods)
        {
            if (!mods.TryGetValue(mod.Id, out var current) || !ReferenceEquals(current, mod))
            {
                return;
            }

            var paths = mod.Source.AssetPaths;
            if (!add && !paths.Contains(oldName ?? assetName))
            {
                return;
            }

            var updated = paths.Where(x => x != assetName && x != oldName);
            {
                mod.Source.AssetPaths = add ? [.. updated, assetName] : [.. updated];
            }

            mod.Source.RefreshAssetNames();
            mod.NeedsReload = true;
        }
    }
}

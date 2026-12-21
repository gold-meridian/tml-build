using System.Collections.Generic;
using Tomat.TML.ClientBootstrap.Features.AssetHotReloading;
using Tomat.TML.ClientBootstrap.Framework;

[assembly: PluginEntryPoint(typeof(AssetHotReloadingSelector))]

namespace Tomat.TML.ClientBootstrap.Features.AssetHotReloading;

public sealed class AssetHotReloadingSelector : IPluginEntryPoint
{
    public IEnumerable<string> SelectPlugins(PluginSelectionContext context)
    {
        if (!context.IsRequested("tomat.assethotreloading"))
        {
            return [];
        }

        const string source = "ReLogic.Content.Sources.ContentSource";
        var reLogic = context.FindAssembly("ReLogic");
        if (reLogic?.FindType(source) is null)
        {
            return [];
        }

        return reLogic.HasMethod(source, "Refresh") && reLogic.HasProperty(source, "FileWatcherPath")
            ? ["Tomat.TML.Bootstrap.AssetHotReloading.WithRefresh.dll"]
            : ["Tomat.TML.Bootstrap.AssetHotReloading.dll"];
    }
}

using System;

namespace Tomat.TML.ClientBootstrap.Features.AssetHotReloading;

internal abstract class HotAssetReloader
{
    public abstract bool QueuePath(string path);

    public abstract void OnWatcherUpdate(string projectDirectory, string fullPath);
}

internal class ShaderSourceHotReloader : HotAssetReloader
{
    public override bool QueuePath(string path) => false;

    public override void OnWatcherUpdate(string projectDirectory, string fullPath)
    {
        var logger = new GameLogWrapper(HotAssetSystem.Logger);
        try
        {
            var compiled = Shaderc.Compile(in logger, HotAssetSystem.NativesDir, projectDirectory, fullPath);
            if (!compiled)
            {
                throw new Exception("shaderc reported error diagnostics");
            }
        }
        catch (Exception e)
        {
            logger.Warn("Shader compilation failed with exception: " + e.Message);
        }
    }
}

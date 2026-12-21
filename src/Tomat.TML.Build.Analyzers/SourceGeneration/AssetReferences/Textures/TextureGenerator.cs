using System;

namespace Tomat.TML.Build.Analyzers.SourceGeneration;

internal sealed class TextureGenerator : AssetGenerator
{
    public override bool Eligible(AssetPath path)
    {
        return path.RelativeOrFullPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            || path.RelativeOrFullPath.EndsWith(".rawimg", StringComparison.OrdinalIgnoreCase);
    }

    public override string GenerateCode(string assemblyName, AssetFile asset, string indent)
    {
        return asset.GenerateAssetAccessors("global::Microsoft.Xna.Framework.Graphics.Texture2D", indent);
    }
}

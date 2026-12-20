namespace Tomat.TML.Build.Analyzers.SourceGeneration;

internal sealed class TextureGenerator : IAssetGenerator
{
    public bool PermitsVariant(string path)
    {
        return false;
    }

    public bool Eligible(AssetPath path)
    {
        return path.RelativeOrFullPath.EndsWith(".png") ||
               path.RelativeOrFullPath.EndsWith(".rawimg");
    }

    public string GenerateCode(string assemblyName, AssetFile asset, string indent)
    {
        return asset.GenerateAssetAccessors("global::Microsoft.Xna.Framework.Graphics.Texture2D", indent);
    }
}

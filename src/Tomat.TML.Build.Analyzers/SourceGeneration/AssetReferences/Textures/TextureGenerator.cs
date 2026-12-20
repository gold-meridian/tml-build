using System.IO;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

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
        var sb = new StringBuilder();

        var assetPath = Path.ChangeExtension(asset.Path.RelativeOrFullPath.Replace('\\', '/'), null);
        var key = SymbolDisplay.FormatLiteral($"{assemblyName}/{assetPath}", true);
        sb.AppendLine($"{indent}public const string KEY = {key};");
        sb.AppendLine();
        sb.AppendLine($"{indent}public static ReLogic.Content.Asset<Microsoft.Xna.Framework.Graphics.Texture2D> Asset => lazy.Value;");
        sb.AppendLine();
        sb.AppendLine($"{indent}private static readonly System.Lazy<ReLogic.Content.Asset<Microsoft.Xna.Framework.Graphics.Texture2D>> lazy = new(() => Terraria.ModLoader.ModContent.Request<Microsoft.Xna.Framework.Graphics.Texture2D>(KEY));");

        return sb.ToString().TrimEnd();
    }
}

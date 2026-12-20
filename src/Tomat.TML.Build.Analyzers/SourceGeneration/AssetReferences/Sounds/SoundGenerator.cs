using System.IO;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Tomat.TML.Build.Analyzers.SourceGeneration;

internal sealed class SoundGenerator : IAssetGenerator
{
    public bool PermitsVariant(string path)
    {
        return !path.Contains("Music");
    }

    public bool Eligible(AssetPath path)
    {
        return path.RelativeOrFullPath.EndsWith(".wav") ||
               path.RelativeOrFullPath.EndsWith(".ogg") ||
               path.RelativeOrFullPath.EndsWith(".mp3");
    }

    public string GenerateCode(string assemblyName, AssetFile asset, string indent)
    {
        var sb = new StringBuilder();

        var assetPath = Path.ChangeExtension(asset.Path.RelativeOrFullPath.Replace('\\', '/'), null);
        var key = SymbolDisplay.FormatLiteral($"{assemblyName}/{assetPath}", true);
        sb.AppendLine($"{indent}public const string KEY = {key};");
        sb.AppendLine();

        if (asset.Path.RelativeOrFullPath.Contains("Music"))
        {
            var addMusicPath = SymbolDisplay.FormatLiteral(assetPath, true);
            sb.AppendLine($"{indent}[global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]");
            sb.AppendLine($"{indent}private sealed partial class Loader : Terraria.ModLoader.ILoadable");
            sb.AppendLine($"{indent}{{");
            sb.AppendLine($"{indent}    public void Load(Terraria.ModLoader.Mod mod)");
            sb.AppendLine($"{indent}    {{");
            sb.AppendLine($"{indent}        if (!Terraria.ModLoader.MusicLoader.MusicExists(mod, {addMusicPath}))");
            sb.AppendLine($"{indent}        {{");
            sb.AppendLine($"{indent}            Terraria.ModLoader.MusicLoader.AddMusic(mod, {addMusicPath});");
            sb.AppendLine($"{indent}        }}");
            sb.AppendLine($"{indent}    }}");
            sb.AppendLine();
            sb.AppendLine($"{indent}    public void Unload() {{ }}");
            sb.AppendLine($"{indent}}}");
            sb.AppendLine("");
            sb.AppendLine($"{indent}public static Terraria.Audio.IAudioTrack Asset => lazy.Value;");
            sb.AppendLine();
            sb.AppendLine($"{indent}public static int Slot => Terraria.ModLoader.MusicLoader.GetMusicSlot(KEY);");
            sb.AppendLine();
            sb.AppendLine($"{indent}private static readonly System.Lazy<Terraria.Audio.IAudioTrack> lazy = new(() => Terraria.ModLoader.MusicLoader.GetMusic(KEY));");
        }
        else
        {
            var variantSyntax = asset.Variants.HasValue ? $", {asset.Variants.Value.Start}, {asset.Variants.Value.Count}" : "";
            sb.AppendLine($"{indent}public static Terraria.Audio.SoundStyle Asset => new Terraria.Audio.SoundStyle(KEY{variantSyntax});");
        }

        sb.AppendLine();
        return sb.ToString().TrimEnd();
    }
}

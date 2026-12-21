using System;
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
        return path.RelativeOrFullPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
            || path.RelativeOrFullPath.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
            || path.RelativeOrFullPath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);
    }

    public string GenerateCode(string assemblyName, AssetFile asset, string indent)
    {
        var sb = new StringBuilder();

        sb.AppendLine($"{indent}public const string KEY = {asset.KeyLiteral};");
        sb.AppendLine();

        if (asset.Path.RelativeOrFullPath.Contains("Music"))
        {
            var addMusicPath = SymbolDisplay.FormatLiteral(Path.ChangeExtension(asset.Path.RelativeOrFullPath, null), true);
            sb.AppendLine($"{indent}[global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]");
            sb.AppendLine($"{indent}private sealed partial class Loader : global::Terraria.ModLoader.ILoadable");
            sb.AppendLine($"{indent}{{");
            sb.AppendLine($"{indent}    public void Load(global::Terraria.ModLoader.Mod mod)");
            sb.AppendLine($"{indent}    {{");
            sb.AppendLine($"{indent}        if (!global::Terraria.ModLoader.MusicLoader.MusicExists(mod, {addMusicPath}))");
            sb.AppendLine($"{indent}        {{");
            sb.AppendLine($"{indent}            global::Terraria.ModLoader.MusicLoader.AddMusic(mod, {addMusicPath});");
            sb.AppendLine($"{indent}        }}");
            sb.AppendLine($"{indent}    }}");
            sb.AppendLine();
            sb.AppendLine($"{indent}    public void Unload() {{ }}");
            sb.AppendLine($"{indent}}}");
            sb.AppendLine("");
            sb.AppendLine($"{indent}public static global::Terraria.Audio.IAudioTrack Asset => lazy.Value;");
            sb.AppendLine();
            sb.AppendLine($"{indent}public static int Slot => global::Terraria.ModLoader.MusicLoader.GetMusicSlot(KEY);");
            sb.AppendLine();
            sb.AppendLine($"{indent}private static readonly global::System.Lazy<global::Terraria.Audio.IAudioTrack> lazy = new(() => global::Terraria.ModLoader.MusicLoader.GetMusic(KEY));");
        }
        else
        {
            var variantSyntax = asset.Variants.HasValue ? $", {asset.Variants.Value.Start}, {asset.Variants.Value.Count}" : "";
            sb.AppendLine($"{indent}public static global::Terraria.Audio.SoundStyle Asset => new global::Terraria.Audio.SoundStyle(KEY{variantSyntax});");
        }

        sb.AppendLine();
        return sb.ToString().TrimEnd();
    }
}

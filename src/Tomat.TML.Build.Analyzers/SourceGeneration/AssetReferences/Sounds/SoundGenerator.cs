using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Tomat.TML.Build.Analyzers.SourceGeneration;

internal sealed class SoundGenerator : AssetGenerator
{
    private static readonly IReadOnlyList<string> music_member_names = [.. DefaultReservedMemberNames, "Loader", "Slot", "get_Slot"];

    public override IReadOnlyList<string> ReservedMemberNames { get; } = ["KEY", "Asset", "get_Asset"];

    public override IReadOnlyList<string> GetReservedMemberNames(AssetFile file)
    {
        return IsMusic(file.Path.RelativeOrFullPath) ? music_member_names : ReservedMemberNames;
    }

    public override bool PermitsVariant(string path)
    {
        return !IsMusic(path);
    }

    private static bool IsMusic(string path)
    {
        return path.Contains("Music");
    }

    public override bool Eligible(AssetPath path)
    {
        return path.RelativeOrFullPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
            || path.RelativeOrFullPath.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
            || path.RelativeOrFullPath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);
    }

    public override string GenerateCode(string assemblyName, AssetFile asset, string indent)
    {
        var sb = new StringBuilder();

        sb.AppendLine(asset.GenerateKeyAccessor(indent));
        sb.AppendLine();

        if (IsMusic(asset.Path.RelativeOrFullPath))
        {
            var addMusicPath = asset.Context.AssetProvider is null
                ? SymbolDisplay.FormatLiteral(Path.ChangeExtension(asset.Path.RelativeOrFullPath, null), true)
                : "KEY[(mod.Name.Length + 1)..]";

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
            var variantSyntax = asset.Variants switch
            {
                { SparseIndices: { } indices } => $", new int[] {{ {string.Join(", ", indices)} }}",
                { } range => $", {range.Start}, {range.Count}",
                null => "",
            };
            sb.AppendLine($"{indent}public static global::Terraria.Audio.SoundStyle Asset => new global::Terraria.Audio.SoundStyle(KEY{variantSyntax});");
        }

        sb.AppendLine();
        return sb.ToString().TrimEnd();
    }
}

using Microsoft.CodeAnalysis;

namespace Tomat.TML.Build.Analyzers.SourceGeneration;

[Generator]
public sealed class DefaultAssetReferencesGenerator : AssetReferencesGenerator
{
    public override IAssetGenerator[] Generators { get; } =
    [
        new TextureGenerator(),
        new SoundGenerator(),
        new EffectGenerator(),
    ];

    protected override string[] GetReservedMemberNames(AssetFile asset)
    {
        return asset.Generator switch
        {
            EffectGenerator => ["KEY", "Asset", "lazy", "Parameters"],
            TextureGenerator => ["KEY", "Asset", "lazy"],
            SoundGenerator when asset.Path.RelativeOrFullPath.Contains("Music") => ["KEY", "Asset", "lazy", "Loader", "Slot"],
            _ => ["KEY", "Asset"],
        };
    }
}

using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Tomat.TML.Build.Analyzers.SourceGeneration;

/// <summary>
///     Generates common type definitions used for the effect asset generator.
/// </summary>
[Generator]
public sealed class EffectTypesGenerator : IIncrementalGenerator
{
    void IIncrementalGenerator.Initialize(
        IncrementalGeneratorInitializationContext context
    )
    {
        var rootNamespaceProvider = AdditionalValueProviders.GetRootNamespaceOrAssemblyName(
            context.AnalyzerConfigOptionsProvider,
            context.CompilationProvider
        );

        context.RegisterSourceOutput(
            rootNamespaceProvider,
            (ctx, rootNamespace) =>
            {
                ctx.AddSource(
                    "EffectTypes.g.cs",
                    SourceText.From(GenerateShaderTypes(rootNamespace), Encoding.UTF8)
                );
            }
        );
    }

    private static string GenerateShaderTypes(string rootNamespace)
    {
        return
            $$"""
              #nullable enable

              namespace {{rootNamespace}}.Core;

              [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]
              internal partial interface IShaderParameters
              {
                  void Apply(global::Microsoft.Xna.Framework.Graphics.EffectParameterCollection parameters, string passName);
              }

              [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]
              internal sealed partial class WrapperShaderData<TParameters>(
                  global::ReLogic.Content.Asset<global::Microsoft.Xna.Framework.Graphics.Effect> shader,
                  string passName
              ) : global::Terraria.Graphics.Shaders.ShaderData(shader, passName)
                  where TParameters : IShaderParameters, new()
              {
                  public TParameters Parameters { get; } = new();
                  
                  // Avoid CS9107
                  private readonly string passName = passName;

                  public override void Apply()
                  {
                      Parameters.Apply(Shader.Parameters, passName);

                      base.Apply();
                  }
              }

              [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]
              internal readonly partial struct HlslVoid;

              [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]
              internal readonly partial struct HlslString;

              [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]
              [global::System.AttributeUsage(global::System.AttributeTargets.Property, Inherited = true, AllowMultiple = false)]
              internal sealed partial class OriginalHlslTypeAttribute(string hlslType) : global::System.Attribute
              {
                  public string HlslType => hlslType;
              }

              [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]
              internal partial struct HlslSampler
              {
                  public global::Microsoft.Xna.Framework.Graphics.Texture? Texture { get; set; }
                  
                  public global::Microsoft.Xna.Framework.Graphics.SamplerState? Sampler { get; set; }
              }

              [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]
              internal partial struct HlslSampler1D
              {
                  public global::Microsoft.Xna.Framework.Graphics.Texture? Texture { get; set; }
                  
                  public global::Microsoft.Xna.Framework.Graphics.SamplerState? Sampler { get; set; }
              }

              [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]
              internal partial struct HlslSampler2D
              {
                  public global::Microsoft.Xna.Framework.Graphics.Texture2D? Texture { get; set; }
                  
                  public global::Microsoft.Xna.Framework.Graphics.SamplerState? Sampler { get; set; }
              }

              [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]
              internal partial struct HlslSampler3D
              {
                  public global::Microsoft.Xna.Framework.Graphics.Texture3D? Texture { get; set; }
                  
                  public global::Microsoft.Xna.Framework.Graphics.SamplerState? Sampler { get; set; }
              }

              [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]
              internal partial struct HlslSamplerCube
              {
                  public global::Microsoft.Xna.Framework.Graphics.TextureCube? Texture { get; set; }
                  
                  public global::Microsoft.Xna.Framework.Graphics.SamplerState? Sampler { get; set; }
              }
              """;
    }
}

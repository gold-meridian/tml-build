using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;

namespace Tomat.TML.Build.Analyzers.SourceGeneration;

[Generator]
public sealed class AssetReferencesGenerator : IIncrementalGenerator
{
    private sealed class Node
    {
        public Dictionary<string, Node> Children { get; } = new();

        public List<(AssetFile File, string? Variant)> Files { get; } = [];

        public Dictionary<(IAssetGenerator, string), SortedSet<int>> Variants { get; } = new();

        public void Add(AssetFile file)
        {
            var path = file.Path.RelativeOrFullPath;
            var node = this;

            var start = 0;
            int slash;
            while ((slash = path.IndexOf('/', start)) >= 0)
            {
                var segment = path[start..slash];
                if (!node.Children.TryGetValue(segment, out var child))
                {
                    node.Children.Add(segment, child = new Node());
                }

                node = child;
                start = slash + 1;
            }

            // Index variants while inserting.
            string? variant = null;
            if (file.Generator.PermitsVariant(path))
            {
                var match = variant_suffix.Match(file.Name);
                if (match.Success && int.TryParse(match.Groups[2].Value, out var index) && index < int.MaxValue)
                {
                    variant = match.Groups[1].Value;
                    var key = (file.Generator, variant);
                    if (!node.Variants.TryGetValue(key, out var indices))
                    {
                        node.Variants.Add(key, indices = []);
                    }

                    indices.Add(index);
                }
            }

            node.Files.Add((file, variant));
        }
    }

    // TODO: tML doesn't supported 0-padded numbers so let's not allow it at all
    //       for now.  It'd be good to make it configurable per-generator later.
    private static readonly Regex variant_suffix = new("^(.*[^0-9])(0|[1-9][0-9]*)$", RegexOptions.Compiled);

    void IIncrementalGenerator.Initialize(IncrementalGeneratorInitializationContext context)
    {
        var assemblyName = context.CompilationProvider.Select(static (c, _) => c.AssemblyName ?? "");
        var rootNamespace = AdditionalValueProviders.GetRootNamespaceOrAssemblyName(
            context.AnalyzerConfigOptionsProvider,
            context.CompilationProvider
        );
        {
            AdditionalValueProviders.RegisterGlobalUsingStatic(context, rootNamespace, "AssetReferences");
        }

        var projectDir = context.AnalyzerConfigOptionsProvider.Select(
            static (config, _) =>
            {
                config.GlobalOptions.TryGetValue("build_property.ProjectDir", out var projectDir);
                return string.IsNullOrEmpty(projectDir) ? "" : projectDir!.TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
            }
        );

        var assetPaths =
            context.AdditionalTextsProvider.Combine(projectDir)
                   .Select(static (pair, _) => Resolve(pair.Left, pair.Right));
        var assetProvider = context.AnalyzerConfigOptionsProvider.Select(
            static (config, _) => config.GlobalOptions.TryGetValue("build_property.TmlBuildAssetProvider", out var name) && !string.IsNullOrWhiteSpace(name)
                ? name.Trim()
                : null
        );
        var projectInfo = assemblyName.Combine(rootNamespace).Combine(projectDir.Combine(assetProvider));
        var manifestPath = context.AnalyzerConfigOptionsProvider.Select(
            static (config, _) => config.GlobalOptions.TryGetValue("build_property.TmlBuildGeneratorManifest", out var path) ? path : null
        );
        var manifests =
            assetPaths.Where(static file => file.FullPath.EndsWith(".tmlgenerators", StringComparison.OrdinalIgnoreCase))
                      .Combine(manifestPath)
                      .Where(static pair => pair.Left.FullPath == pair.Right)
                      .Select(static (pair, token) => pair.Left.ReadText(token));
        var assets = assetPaths.Where(
            static file => file.RelativePath is not null && !file.FullPath.EndsWith(".tmlgenerators", StringComparison.OrdinalIgnoreCase)
        );
        context.RegisterSourceOutput(
            assets.Collect().Combine(manifests.Collect()).Combine(projectInfo),
            static (ctx, inputs) =>
            {
                var ((assets, manifests), ((assemblyName, rootNamespace), (directory, provider))) = inputs;
                Generate(ctx, assets, manifests, assemblyName, rootNamespace, directory, provider);
            }
        );
    }

    private static AssetPath Resolve(AdditionalText file, string directory)
    {
        var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var path = file.Path;
        var relative = !Path.IsPathRooted(path) ? path
            : directory.Length > 0 && path.StartsWith(directory, comparison) ? path[directory.Length..]
            : null;

        return new AssetPath(path, relative?.Replace('\\', '/'))
        {
            Source = file,
        };
    }

    private static void Generate(
        SourceProductionContext output,
        ImmutableArray<AssetPath> files,
        ImmutableArray<string> manifests,
        string assemblyName,
        string rootNamespace,
        string directory,
        string? assetProvider
    )
    {
        using var extensions = new AssetExtensions(output);
        var generators = (List<IAssetGenerator>)
        [
            .. extensions.Load(manifests),
            new TextureGenerator(),
            new SoundGenerator(),
            new EffectGenerator(),
        ];

        var token = output.CancellationToken;
        var comparer = Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(comparer);
        // Make sure identifiers are in a stable order to avoid possible
        // differences in generated stable names.
        var inputs =
            files.OrderBy(file => file.RelativeOrFullPath, StringComparer.Ordinal)
                 .Where(file => seen.Add(file.RelativeOrFullPath))
                 .ToList().AsReadOnly();
        var context = new AssetGenerationContext(assemblyName, rootNamespace, directory, inputs, token)
        {
            AssetProvider = assetProvider,
        };
        var root = new Node();
        foreach (var file in inputs)
        {
            token.ThrowIfCancellationRequested();
            foreach (var generator in generators)
            {
                try
                {
                    if (!generator.Eligible(file))
                    {
                        continue;
                    }

                    var asset = new AssetFile(Path.GetFileNameWithoutExtension(file.RelativeOrFullPath), file, generator, context);
                    {
                        root.Add(asset);
                        context.Add(asset);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    extensions.Report(generator, file, e);
                }

                break;
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("#nullable enable");
        sb.AppendLine();
        sb.AppendLine("#pragma warning disable CS8981");
        sb.AppendLine();
        sb.AppendLine($"namespace {rootNamespace}.Core;");
        sb.AppendLine();
        sb.AppendLine("[global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]");
        sb.AppendLine("internal static partial class AssetReferences");
        sb.AppendLine("{");
        {
            EmitNode(root, "    ", ["Root"], ["AssetReferences"]);
        }
        sb.AppendLine("}");

        output.AddSource("AssetReferences.g.cs", sb.ToString());
        return;

        void EmitNode(Node node, string indent, string[] segments, string[] ancestors)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);

            foreach (var (file, variant) in node.Files)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var name = AllocateName(file);
                    if (variant is not null && node.Variants.TryGetValue((file.Generator, variant), out var indices))
                    {
                        node.Variants.Remove((file.Generator, variant));

                        var data = new VariantData(indices.Min, indices.Max);
                        if (indices.Count != data.Count)
                        {
                            data = data with { SparseIndices = indices };
                        }

                        var group = file with
                        {
                            Name = variant,
                            Path = new AssetPath(StripIndex(file.Path.FullPath), StripIndex(file.Path.RelativeOrFullPath)),
                            Variants = data,
                        };
                        {
                            EmitFile(group, AllocateName(group), indent);
                        }

                        string StripIndex(string path)
                        {
                            var extension = Path.GetExtension(path);
                            return path[..^(extension.Length + file.Name.Length - variant.Length)] + extension;
                        }
                    }

                    EmitFile(file, name, indent);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    extensions.Report(file.Generator, file.Path, e);
                }
            }

            foreach (var child in node.Children)
            {
                token.ThrowIfCancellationRequested();

                var name = NameSanitizer.MakeUniqueIdentifier(child.Key, segments, used, [ancestors[^1]]);

                sb.AppendLine($"{indent}[global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]");
                sb.AppendLine($"{indent}public static partial class {name}");
                sb.AppendLine($"{indent}{{");
                {
                    EmitNode(child.Value, indent + "    ", [.. segments, child.Key], [.. ancestors, name]);
                }
                sb.AppendLine($"{indent}}}");
            }

            return;

            string AllocateName(AssetFile asset)
            {
                return NameSanitizer.MakeUniqueIdentifier(asset.Name, segments, used, [.. ancestors, .. asset.ReservedMemberNames]);
            }
        }

        void EmitFile(AssetFile file, string name, string indent)
        {
            var body = file.Generator.GenerateCode(assemblyName, file, indent + "    ");

            sb.AppendLine($"{indent}[global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]");
            sb.AppendLine($"{indent}public static partial class {name}");
            sb.AppendLine($"{indent}{{");
            {
                sb.AppendLine(body);
            }
            sb.AppendLine($"{indent}}}");
        }
    }
}

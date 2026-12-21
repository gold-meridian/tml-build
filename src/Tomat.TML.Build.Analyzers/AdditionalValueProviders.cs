using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Tomat.TML.Build.Analyzers;

/// <summary>
///     Provides more APIs for creating useful value providers.
/// </summary>
public static class AdditionalValueProviders
{
    public static void RegisterGlobalUsingStatic(
        IncrementalGeneratorInitializationContext context,
        IncrementalValueProvider<string> rootNamespace,
        string typeName
    )
    {
        var property = $"build_property.TmlBuildGlobalUsing{typeName}";
        var enabled = context.AnalyzerConfigOptionsProvider.Select(
            (config, _) => !config.GlobalOptions.TryGetValue(property, out var value)
                        || !bool.TryParse(value, out var parsed)
                        || parsed
        );

        context.RegisterSourceOutput(
            rootNamespace.Combine(enabled),
            (ctx, inputs) =>
            {
                var (ns, emit) = inputs;
                if (emit)
                {
                    ctx.AddSource($"{typeName}.GlobalUsings.g.cs", $"global using static global::{ns}.Core.{typeName};\n");
                }
            }
        );
    }

    /// <summary>
    ///     Gets the root namespace of a project, or the assembly name if the
    ///     root namespace cannot be resolved.
    /// </summary>
    public static IncrementalValueProvider<string> GetRootNamespaceOrAssemblyName(
        IncrementalValueProvider<AnalyzerConfigOptionsProvider> configProvider,
        IncrementalValueProvider<Compilation> compilationProvider
    )
    {
        return configProvider
              .Select(GetRootNamespace)
              .Combine(compilationProvider)
              .Select(GetAssemblyNameFallback);

        static string? GetRootNamespace(
            AnalyzerConfigOptionsProvider config,
            CancellationToken _
        )
        {
            return config.GlobalOptions.TryGetValue("build_property.RootNamespace", out var @namespace) ? @namespace : null;
        }

        static string GetAssemblyNameFallback(
            (string? Left, Compilation Right) tuple,
            CancellationToken _
        )
        {
            var (rootNamespace, compilation) = tuple;
            var name = string.IsNullOrWhiteSpace(rootNamespace) ? compilation.AssemblyName : rootNamespace;
            return NameSanitizer.ToValidNamespace(name ?? "_");
        }
    }
}

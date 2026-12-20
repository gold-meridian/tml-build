using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Hjson;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Newtonsoft.Json.Linq;
using Tomat.TML.Build.Common.Assets.Localization;

namespace Tomat.TML.Build.Analyzers.SourceGeneration;

/// <summary>
///     Generates strongly-typed references to localization keys.
/// </summary>
[Generator]
public sealed class LocalizationReferencesGenerator : IIncrementalGenerator
{
    private const int max_explicit_parameters = 16;

    private static readonly Regex arg_remapping_regex = new(@"(?<={\^?)(\d+)(?=(?::[^\r\n]+?)?})", RegexOptions.Compiled);

    public sealed class LocalizationNode(string name)
    {
        public string Name { get; } = name;

        public Dictionary<string, LocalizationNode> Children { get; } = new();

        public string? Value { get; set; }

        public string? FullKey { get; set; }
    }

    void IIncrementalGenerator.Initialize(IncrementalGeneratorInitializationContext context)
    {
        var rootNamespaceProvider = AdditionalValueProviders.GetRootNamespaceOrAssemblyName(
            context.AnalyzerConfigOptionsProvider,
            context.CompilationProvider
        );
        var hjsonFilesProvider = context.AdditionalTextsProvider.Where(text => text.Path.EndsWith(".hjson")).Collect();

        context.RegisterSourceOutput(
            hjsonFilesProvider.Combine(rootNamespaceProvider),
            (ctx, tuple) =>
            {
                var (additionalTexts, rootNamespace) = tuple;
                ctx.AddSource(
                    "LocalizationReferences.g.cs",
                    GenerateLocalization(additionalTexts, rootNamespace, ctx.CancellationToken)
                );
            }
        );
    }

    private static string GenerateLocalization(
        ImmutableArray<AdditionalText> texts,
        string rootNamespace,
        CancellationToken token
    )
    {
        var localizationKeys = new Dictionary<string, string>();

        foreach (var text in texts)
        {
            // Validated in a compiler pre-build step.
            /*
            if (!HjsonValidator.ValidateHjsonFile(text.FullPath))
            {
                continue;
            }
            */

            token.ThrowIfCancellationRequested();

            foreach (var localizationKey in GetKeysFromFile(text, token))
            {
                if (!localizationKeys.ContainsKey(localizationKey.Key))
                {
                    localizationKeys.Add(localizationKey.Key, localizationKey.Value);
                }
            }
        }

        var root = new LocalizationNode("");

        foreach (var kvp in localizationKeys)
        {
            var key = kvp.Key;
            var value = kvp.Value;

            var parts = key.Split('.');
            var current = root;

            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i];

                if (!current.Children.TryGetValue(part, out var node))
                {
                    node = new LocalizationNode(part);
                    current.Children.Add(part, node);
                }

                current = node;

                if (i != parts.Length - 1)
                {
                    continue;
                }

                current.Value = value;
                current.FullKey = key;
            }
        }

        var sb = new StringBuilder();

        var rootNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in root.Children.Values)
        {
            token.ThrowIfCancellationRequested();

            sb.Append(GenerateTextFromLocalizationNode(node, "", rootNames, 1, ancestors: ["LocalizationReferences"]));
        }

        return
            $$"""
              #nullable enable

              global using static {{rootNamespace}}.Core.LocalizationReferences;

              namespace {{rootNamespace}}.Core;

              // ReSharper disable MemberHidesStaticFromOuterClass
              [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]
              internal static partial class LocalizationReferences
              {
              {{sb.ToString().TrimEnd()}}
              }
              """;
    }

    private static string GenerateTextFromLocalizationNode(
        LocalizationNode node,
        string parentKey,
        HashSet<string> siblingNames,
        int depth,
        IReadOnlyList<string>? pathSegments = null,
        IReadOnlyList<string>? ancestors = null
    )
    {
        var ourKey = (parentKey + '.' + node.Name).TrimStart('.');

        pathSegments ??= [];
        ancestors ??= [];
        var usedNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "KEY",
            "GetChildText",
            "GetChildTextValue",
        };
        if (node.Value is not null)
        {
            usedNames.UnionWith(["ARG_COUNT", "GetText", "GetTextValue"]);
        }

        var sb = new StringBuilder();
        var indent = new string(' ', depth * 4);

        var nodeTypeName = NameSanitizer.MakeUniqueIdentifier(node.Name, pathSegments, siblingNames, ancestors.Concat(usedNames).ToArray());

        if (depth > 1)
        {
            sb.AppendLine();
        }

        sb.AppendLine($"{indent}[global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]");
        sb.AppendLine($"{indent}public static partial class {nodeTypeName}");
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{indent}    public const string KEY = {SymbolDisplay.FormatLiteral(ourKey, true)};");
        sb.AppendLine();
        sb.AppendLine($"{indent}    public static global::Terraria.Localization.LocalizedText GetChildText(string childKey)");
        sb.AppendLine($"{indent}    {{");
        sb.AppendLine($"{indent}        return global::Terraria.Localization.Language.GetText(KEY + '.' + childKey);");
        sb.AppendLine($"{indent}    }}");
        sb.AppendLine();
        sb.AppendLine($"{indent}    public static string GetChildTextValue(string childKey, params object?[] values)");
        sb.AppendLine($"{indent}    {{");
        sb.AppendLine($"{indent}        return global::Terraria.Localization.Language.GetTextValue(KEY + '.' + childKey, values);");
        sb.AppendLine($"{indent}    }}");

        var newPathSegments = pathSegments.Concat([node.Name]).ToArray();
        var newAncestors = ancestors.Concat([nodeTypeName]).ToArray();

        if (node.Value is not null && node.FullKey is not null)
        {
            sb.AppendLine();

            var args = GetArgumentCount(node.Value);

            sb.AppendLine($"{indent}    [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]");
            sb.AppendLine($"{indent}    public const int ARG_COUNT = {args};");
            sb.AppendLine();

            sb.AppendLine($"{indent}    public static global::Terraria.Localization.LocalizedText GetText()");
            sb.AppendLine($"{indent}    {{");
            sb.AppendLine($"{indent}        return global::Terraria.Localization.Language.GetText(KEY);");
            sb.AppendLine($"{indent}    }}");
            sb.AppendLine();

            if (args == 0)
            {
                sb.AppendLine($"{indent}    public static string GetTextValue()");
                sb.AppendLine($"{indent}    {{");
                sb.AppendLine($"{indent}        return global::Terraria.Localization.Language.GetTextValue(KEY);");
                sb.AppendLine($"{indent}    }}");
            }
            else if (args > max_explicit_parameters)
            {
                sb.AppendLine($"{indent}    public static string GetTextValue(params object?[] values)");
                sb.AppendLine($"{indent}    {{");
                sb.AppendLine($"{indent}        return global::Terraria.Localization.Language.GetTextValue(KEY, values);");
                sb.AppendLine($"{indent}    }}");
            }
            else
            {
                var argNames = Enumerable.Range(0, args).Select(i => $"arg{i}").ToArray();

                sb.AppendLine($"{indent}    public static string GetTextValue({string.Join(", ", argNames.Select(x => $"object? {x}"))})");
                sb.AppendLine($"{indent}    {{");
                sb.AppendLine($"{indent}        return global::Terraria.Localization.Language.GetTextValue(KEY, {string.Join(", ", argNames)});");
                sb.AppendLine($"{indent}    }}");
            }
        }

        foreach (var child in node.Children.Values)
        {
            sb.Append(
                GenerateTextFromLocalizationNode(
                    child,
                    ourKey,
                    usedNames,
                    depth + 1,
                    newPathSegments,
                    newAncestors
                )
            );
        }

        sb.AppendLine($"{indent}}}");

        return sb.ToString();
    }

    private static Dictionary<string, string> GetKeysFromFile(AdditionalText file, CancellationToken token)
    {
        var keys = new Dictionary<string, string>();
        var prefix = GetPrefixFromPath(file.Path);
        var text = file.GetText(token)?.ToString() ?? throw new InvalidOperationException($"Failed to read HJSON file: {file.Path}");
        var json = HjsonValue.Parse(text).ToString();
        var jsonObject = JObject.Parse(json);

        foreach (var t in jsonObject.SelectTokens("$..*"))
        {
            if (t.HasValues)
            {
                continue;
            }

            if (t is JObject { Count: 0 })
            {
                continue;
            }

            var path = "";
            var current = t;

            for (var parent = t.Parent; parent is not null; parent = parent.Parent)
            {
                path = parent switch
                {
                    JProperty property => property.Name + (path == string.Empty ? string.Empty : '.' + path),
                    JArray array => array.IndexOf(current) + (path == string.Empty ? string.Empty : '.' + path),
                    _ => path,
                };
                current = parent;
            }

            path = path.Replace(".$parentVal", "");
            if (!string.IsNullOrWhiteSpace(prefix))
            {
                path = prefix + '.' + path;
            }

            var value = t.Type switch
            {
                JTokenType.String => t.Value<string>() ?? "",
                JTokenType.Integer => t.ToString(),
                JTokenType.Boolean => t.Value<bool>().ToString(),
                JTokenType.Float => t.Value<float>().ToString(CultureInfo.InvariantCulture),
                _ => t.ToString(),
            };

            // keys.Add(path, value);
            keys[path] = value;
        }

        return keys;
    }

    private static string? GetPrefixFromPath(string path)
    {
        GameCultureParser.TryGetCultureAndPrefixFromPath(path, out _, out var prefix);
        return prefix;
    }

    private static int GetArgumentCount(string value)
    {
        var max = 0;

        var matches = arg_remapping_regex.Matches(value);
        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            if (int.TryParse(match.Groups[1].Value, out var index) && index < int.MaxValue)
            {
                max = Math.Max(max, index + 1);
            }
        }

        return max;
    }
}

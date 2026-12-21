using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Newtonsoft.Json.Linq;
using Tomat.TML.Build.Common.Assets.Localization;

namespace Tomat.TML.Build.Analyzers.SourceGeneration;

/// <summary>
///     Generates strongly-typed references to localization keys.
/// </summary>
[Generator]
public sealed class LocalizationReferencesGenerator : IIncrementalGenerator
{
    public sealed class LocalizationNode(string name)
    {
        public string Name { get; } = name;

        public Dictionary<string, LocalizationNode> Children { get; } = new();

        public string? Value { get; set; }

        public string? FullKey { get; set; }

        internal int ArgumentCount { get; set; }

        internal string? Summary { get; set; }

        internal string? MethodSummary { get; set; }
    }

    private static readonly DiagnosticDescriptor invalid_localization = new(
        "ASSETGEN002",
        "Invalid localization file",
        "{0}",
        "tml-build",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    private const int max_explicit_parameters = 16;
    private const int max_copy_depth = 64;
    private const int max_copied_characters = 1024 * 1024;

    // Custom argument regex detection to handle plural selectors ({^0:;s}) and
    // to support more accurate escaping rules.
    private static readonly Regex argument = new(
        "{{|{(?<index>[0-9]+) *(?:, *-?[0-9]+ *)?(?::[^{}]*)?}" +
        @"|{\^(?<index>[0-9]+):[^{}\r\n]+}|{\^[0-9]+:[^}]*}",
        RegexOptions.Compiled
    );

    private static readonly Regex copy = new(@"{\$([\w./]+)(?:@([0-9]+))?}", RegexOptions.Compiled);
    private static readonly Regex remapped_index = new(@"(?<={\^?)([0-9]+)(?=(?::[^{}\r\n]+)?})", RegexOptions.Compiled);

    void IIncrementalGenerator.Initialize(IncrementalGeneratorInitializationContext context)
    {
        var rootNamespaceProvider = AdditionalValueProviders.GetRootNamespaceOrAssemblyName(
            context.AnalyzerConfigOptionsProvider,
            context.CompilationProvider
        );
        {
            AdditionalValueProviders.RegisterGlobalUsingStatic(context, rootNamespaceProvider, "LocalizationReferences");
        }

        var keysByFile =
            context.AdditionalTextsProvider
                   .Where(static file => file.Path.EndsWith(".hjson", StringComparison.OrdinalIgnoreCase))
                   .Select(GetKeysFromFile);

        context.RegisterSourceOutput(
            keysByFile.Where(static x => x.Error is not null),
            static (ctx, file) => ctx.ReportDiagnostic(file.Error!)
        );

        var validFiles =
            keysByFile.Where(static x => x.Error is null)
                      .Select(static (file, _) => (file.Culture, file.Keys));
        context.RegisterSourceOutput(
            validFiles.Collect().Combine(rootNamespaceProvider),
            static (ctx, inputs) =>
            {
                var (files, rootNamespace) = inputs;
                ctx.AddSource(
                    "LocalizationReferences.g.cs",
                    GenerateLocalization(files, rootNamespace, ctx.CancellationToken)
                );
            }
        );
    }

    private static string GenerateLocalization(
        ImmutableArray<(string Culture, Dictionary<string, string> Keys)> files,
        string rootNamespace,
        CancellationToken token
    )
    {
        var localizationKeys = new SortedDictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        var fallback = new Dictionary<string, string>();
        var byCulture = files.ToLookup(file => file.Culture);
        foreach (var culture in GameCultureParser.KNOWN_CULTURES)
        {
            if (!byCulture.Contains(culture))
            {
                continue;
            }

            // Keep default template unresolved first so other languages can use
            // translated keys.
            // A pair like Name: {0} {$Other} may be untranslated while the
            // Other key is, which still affects formatting.
            var resolved = new Dictionary<string, string>(fallback);
            var explicitKeys = new HashSet<string>();
            foreach (var file in byCulture[culture])
            {
                token.ThrowIfCancellationRequested();
                foreach (var entry in file.Keys)
                {
                    resolved[entry.Key] = entry.Value;
                    explicitKeys.Add(entry.Key);
                }
            }

            if (culture == GameCultureParser.DEFAULT_CULTURE)
            {
                fallback = new Dictionary<string, string>(resolved);
            }

            ResolveCopies(resolved, token);
            foreach (var entry in resolved)
            {
                if (!localizationKeys.TryGetValue(entry.Key, out var translations))
                {
                    localizationKeys.Add(entry.Key, translations = new Dictionary<string, string>());
                }

                // Now filter out unchanged fallbacks, but keep explicit
                // translations and inherited templates whose copied text
                // differs.
                if (explicitKeys.Contains(entry.Key) || translations[GameCultureParser.DEFAULT_CULTURE] != entry.Value)
                {
                    translations.Add(culture, entry.Value);
                }
            }
        }

        var root = new LocalizationNode("");

        foreach (var kvp in localizationKeys)
        {
            token.ThrowIfCancellationRequested();

            var key = kvp.Key;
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

                current.Value = kvp.Value.Values.First();
                current.ArgumentCount = kvp.Value.Values.Max(GetArgumentCount);
                current.Summary = GetSummary(kvp.Value);
                current.MethodSummary = current.ArgumentCount == 0 ? current.Summary : GetSummary(kvp.Value, current.ArgumentCount);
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

        if (node.Summary is not null)
        {
            sb.Append(indent).AppendLine(node.Summary);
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
        sb.AppendLine($"{indent}        return values.Length == 0");
        sb.AppendLine($"{indent}            ? global::Terraria.Localization.Language.GetTextValue(KEY + '.' + childKey)");
        sb.AppendLine($"{indent}            : global::Terraria.Localization.Language.GetTextValue(KEY + '.' + childKey, values);");
        sb.AppendLine($"{indent}    }}");

        var newPathSegments = pathSegments.Concat([node.Name]).ToArray();
        var newAncestors = ancestors.Concat([nodeTypeName]).ToArray();

        if (node.Value is not null && node.FullKey is not null)
        {
            sb.AppendLine();

            var args = node.ArgumentCount;

            sb.AppendLine($"{indent}    [global::System.Runtime.CompilerServices.CompilerGeneratedAttribute]");
            sb.AppendLine($"{indent}    public const int ARG_COUNT = {args};");
            sb.AppendLine();

            sb.AppendLine($"{indent}    public static global::Terraria.Localization.LocalizedText GetText()");
            sb.AppendLine($"{indent}    {{");
            sb.AppendLine($"{indent}        return global::Terraria.Localization.Language.GetText(KEY);");
            sb.AppendLine($"{indent}    }}");
            sb.AppendLine();

            if (node.MethodSummary is not null)
            {
                sb.Append(indent).Append("    ").AppendLine(node.MethodSummary);
            }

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

    // Build XML summaries for members.
    private static string? GetSummary(IReadOnlyDictionary<string, string> translations, int argumentCount = 0)
    {
        // Short case for no translations.
        if (translations.Count == 1 && translations.TryGetValue(GameCultureParser.DEFAULT_CULTURE, out var textValue))
        {
            return string.IsNullOrWhiteSpace(textValue) ? null : $"/// <summary>{Format(textValue)}</summary>";
        }

        // Order by culture for stability.
        var paragraphs = new StringBuilder();
        foreach (var culture in GameCultureParser.KNOWN_CULTURES)
        {
            if (translations.TryGetValue(culture, out var text) && !string.IsNullOrWhiteSpace(text))
            {
                paragraphs.Append("<para>");
                if (culture != GameCultureParser.DEFAULT_CULTURE)
                {
                    paragraphs.Append("<b>").Append(culture).Append("</b> ");
                }

                paragraphs.Append(Format(text)).Append("</para>");
            }
        }

        return paragraphs.Length == 0 ? null : $"/// <summary>{paragraphs}</summary>";

        string Format(string text)
        {
            // Try to handle any multilines to remain inside a single comment.
            var clean = Regex.Replace(text, @"[\x00-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]", "\uFFFD");
            var escaped = SecurityElement.Escape(clean)!;
            if (argumentCount > 0)
            {
                escaped = argument.Replace(escaped, FormatArgument);
            }

            return Regex.Replace(escaped, @"\r\n|[\r\n\u0085\u2028\u2029]", "<br/>");
        }

        string FormatArgument(Match match)
        {
            var group = match.Groups["index"];
            if (!int.TryParse(group.Value, out var index) || index >= argumentCount)
            {
                return match.Value;
            }

            var reference = argumentCount > max_explicit_parameters
                ? $"<paramref name=\"values\"/>[{index}]"
                : $"<paramref name=\"arg{index}\"/>";

            if (match.Length == group.Length + 2)
            {
                return reference;
            }

            var start = group.Index - match.Index;
            return match.Value[..start] + reference + match.Value[(start + group.Length)..];
        }
    }

    private static (string Culture, Dictionary<string, string> Keys, Diagnostic? Error) GetKeysFromFile(
        AdditionalText file,
        CancellationToken token
    )
    {
        GameCultureParser.TryGetCultureAndPrefixFromPath(file.Path, out var culture, out var prefix);
        culture ??= GameCultureParser.DEFAULT_CULTURE;

        var keys = new Dictionary<string, string>();
        var text = file.GetText(token);
        if (text is null)
        {
            return (culture, keys, Report(new LocalizationError("Could not read the localization file.")));
        }

        var root = LocalizationHjson.Parse(text.ToString(), out var error);
        if (root is null)
        {
            return (culture, keys, Report(error!));
        }

        JObject jsonObject;
        try
        {
            jsonObject = JObject.Parse(root.ToString());
        }
        catch (Newtonsoft.Json.JsonException e)
        {
            return (culture, keys, Report(new LocalizationError(e.Message)));
        }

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

            keys[path] = value;
        }

        return (culture, keys, null);

        Diagnostic Report(LocalizationError issue)
        {
            var span = default(TextSpan);
            var positions = default(LinePositionSpan);
            if (text is not null && issue.Line > 0)
            {
                var line = text.Lines[Math.Min(issue.Line, text.Lines.Count) - 1];
                var column = Math.Max(0, Math.Min(issue.Column - 1, line.Span.Length));
                {
                    span = new TextSpan(line.Start + column, column < line.Span.Length ? 1 : 0);
                    positions = text.Lines.GetLinePositionSpan(span);
                }
            }

            return Diagnostic.Create(invalid_localization, Location.Create(file.Path, span, positions), issue.Message);
        }
    }

    private static void ResolveCopies(Dictionary<string, string> language, CancellationToken token)
    {
        var visited = new HashSet<string>();
        foreach (var key in language.Where(entry => entry.Value.Contains("{$")).Select(entry => entry.Key).ToArray())
        {
            token.ThrowIfCancellationRequested();

            Resolve(key, 0);
        }

        return;

        string Resolve(string key, int depth)
        {
            if (!language.TryGetValue(key, out var value) || depth >= max_copy_depth)
            {
                return key;
            }

            if (!value.Contains("{$") || !visited.Add(key))
            {
                return value;
            }

            language[key] = key;

            var remaining = max_copied_characters;
            language[key] = copy.Replace(
                value,
                match =>
                {
                    var replacement = Resolve(match.Groups[1].Value, depth + 1);
                    if (replacement.Length > remaining)
                    {
                        return match.Value;
                    }

                    remaining -= replacement.Length;
                    if (!int.TryParse(match.Groups[2].Value, out var offset))
                    {
                        return replacement;
                    }

                    return remapped_index.Replace(
                        replacement,
                        index =>
                            int.TryParse(index.Value, out var n) && n <= int.MaxValue - offset
                                ? (n + offset).ToString(CultureInfo.InvariantCulture)
                                : index.Value
                    );
                }
            );

            return language[key];
        }
    }

    private static int GetArgumentCount(string value)
    {
        var max = 0;

        foreach (Match match in argument.Matches(value))
        {
            if (int.TryParse(match.Groups["index"].Value, out var index) && index < int.MaxValue)
            {
                max = Math.Max(max, index + 1);
            }
        }

        return max;
    }
}

using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Tomat.TML.Build.Analyzers.SourceGeneration;

/// <summary>
///     An inclusive range shared by the numbered variants of a single asset.
/// </summary>
public readonly record struct VariantData(int Start, int End)
{
    public int Count => End - Start + 1;

    internal IReadOnlyCollection<int>? SparseIndices { get; init; }
}

/// <summary>
///     A project resource input.  Relative paths always use forward slashes.
/// </summary>
public sealed class AssetPath(string fullPath, string? relativePath)
{
    internal AdditionalText? Source { get; init; }

    public string FullPath => fullPath;

    public string? RelativePath => relativePath;

    public string RelativeOrFullPath => RelativePath ?? FullPath;

    public string ReadText(CancellationToken cancellationToken = default)
    {
        return Source?.GetText(cancellationToken)?.ToString()
            ?? throw new InvalidOperationException($"Unable to read '{FullPath}' as text");
    }
}

/// <summary>
///     The asset generation context shared by every asset generator.
///     <br />
///     Do not retain this between builds!
/// </summary>
public sealed class AssetGenerationContext
{
    public string AssemblyName { get; }

    public string RootNamespace { get; }

    /// <summary>
    ///     An optional type implementing
    ///     <c>GetAssetKey(string relativePath)</c>.  Designed for portable
    ///     assemblies.
    /// </summary>
    public string? AssetProvider { get; internal init; }

    public string ProjectDirectory { get; }

    public CancellationToken CancellationToken { get; }

    /// <summary>
    ///     All distinct, project-local file inputs.
    /// </summary>
    public IReadOnlyList<AssetPath> AdditionalFiles { get; }

    /// <summary>
    ///     All generator-matched asset files; files that may be handled by any
    ///     loaded asset generators.
    /// </summary>
    public IReadOnlyList<AssetFile> Assets { get; }

    private readonly List<AssetFile> assets = [];

    internal AssetGenerationContext(
        string assemblyName,
        string rootNamespace,
        string directory,
        IReadOnlyList<AssetPath> files,
        CancellationToken token
    )
    {
        AssemblyName = assemblyName;
        RootNamespace = rootNamespace;
        ProjectDirectory = directory;
        AdditionalFiles = files;
        Assets = assets.AsReadOnly();
        CancellationToken = token;
    }

    internal void Add(AssetFile file)
    {
        assets.Add(file);
    }
}

public readonly record struct AssetFile(
    string Name,
    AssetPath Path,
    IAssetGenerator Generator,
    AssetGenerationContext Context,
    VariantData? Variants = null
)
{
    internal IReadOnlyList<string> ReservedMemberNames
    {
        get
        {
            var names = Generator.GetReservedMemberNames(this);

            return Context.AssetProvider is null ? names : [.. names, "RELATIVE_PATH", "get_KEY"];
        }
    }

    public string Key => $"{Context.AssemblyName}/{System.IO.Path.ChangeExtension(Path.RelativeOrFullPath, null)}";

    /// <summary>
    ///     The asset key as a quoted and escaped string literal for safe code
    ///     inclusion.
    /// </summary>
    public string KeyLiteral => SymbolDisplay.FormatLiteral(Key, true);

    public string GenerateKeyAccessor(string indent)
    {
        if (Context.AssetProvider is not { } provider)
        {
            return $"{indent}public const string KEY = {KeyLiteral};";
        }

        var path = SymbolDisplay.FormatLiteral(System.IO.Path.ChangeExtension(Path.RelativeOrFullPath, null), true);
        return $"""
                {indent}public const string RELATIVE_PATH = {path};
                {indent}public static string KEY => global::{provider}.GetAssetKey(RELATIVE_PATH);
                """;
    }

    /// <summary>
    ///     Emits the default <c>KEY</c>, <c>Asset</c>, and <c>lazy</c> members
    ///     for a ReLogic <c>Asset{T}</c>.
    /// </summary>
    public string GenerateAssetAccessors(string type, string indent, bool immediateLoad = false)
    {
        var mode = immediateLoad ? ", global::ReLogic.Content.AssetRequestMode.ImmediateLoad" : "";
        return
            $"""
             {GenerateKeyAccessor(indent)}

             {indent}public static global::ReLogic.Content.Asset<{type}> Asset => lazy.Value;

             {indent}private static readonly global::System.Lazy<global::ReLogic.Content.Asset<{type}>> lazy = new(() => global::Terraria.ModLoader.ModContent.Request<{type}>(KEY{mode}));
             """;
    }
}

public interface IAssetGenerator
{
    bool Eligible(AssetPath path);

    bool PermitsVariant(string path);

    IReadOnlyList<string> GetReservedMemberNames(AssetFile file);

    string GenerateCode(string assemblyName, AssetFile asset, string indent);
}

public abstract class AssetGenerator : IAssetGenerator
{
    internal static IReadOnlyList<string> DefaultReservedMemberNames { get; } = ["KEY", "Asset", "get_Asset", "lazy"];

    public virtual IReadOnlyList<string> ReservedMemberNames => DefaultReservedMemberNames;

    public virtual IReadOnlyList<string> GetReservedMemberNames(AssetFile file)
    {
        return ReservedMemberNames;
    }

    public abstract bool Eligible(AssetPath path);

    public virtual bool PermitsVariant(string path)
    {
        return false;
    }

    public abstract string GenerateCode(string assemblyName, AssetFile asset, string indent);
}

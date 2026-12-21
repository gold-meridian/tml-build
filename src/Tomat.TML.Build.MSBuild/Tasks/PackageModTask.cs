using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Newtonsoft.Json;
using Tomat.Files.Tmod;
using Tomat.TML.Build.Common;
using Tomat.TML.Build.Common.Utilities;

namespace Tomat.TML.Build.MSBuild.Tasks;

// TODO: General things to make this procedure better.
//       1. Better errors for build property files:
//          - check TML.Mod.toml and build.txt case-invariant,
//          - check for *.Mod.toml pattern and given valid prefixes (TML)
//       2. See about supporting other forms (JSONC/JSON5, etc.),

public sealed class PackageModTask : BaseTask
{
    private static readonly string[] source_extensions = [".csproj", ".cs", ".sln"];

    // The directory of the project.
    [Required]
    public string ProjectDirectory { get; set; } = string.Empty;

    // The output path the .tmod file is written to.
    [Required]
    public string OutputPath { get; set; } = string.Empty;

    // The assembly name of the project.
    [Required]
    public string AssemblyName { get; set; } = string.Empty;

    [Required]
    public string TmlVersion { get; set; } = string.Empty;

    public string CacheDir { get; set; } = VersionManager.DefaultCacheDir;

    public string BaseIntermediateOutputPath { get; set; } = "obj";

    public string? PackageCacheFile { get; set; }

    public string? TmlVersionResolved { get; set; }

    public string TmodOutputPath { get; set; } = string.Empty;

    [Required]
    public string BuildFilePath { get; set; } = string.Empty;

    [Required]
    public string DescriptionFilePath { get; set; } = string.Empty;

    public ITaskItem[] ModReferences { get; set; } = [];

    public ITaskItem[] DllReferences { get; set; } = [];

    public ITaskItem[] ModResources { get; set; } = [];

    protected override bool Run()
    {
        var cache = VersionManager.ReadCachedVersions(CacheDir);

        if (string.IsNullOrEmpty(TmodOutputPath))
        {
            TmodOutputPath = SavePathLocator.FindSavePath(cache, TmlVersion, AssemblyName, Log);
            if (Log.HasLoggedErrors)
            {
                return false;
            }
        }

        TmodOutputPath = Path.GetFullPath(Path.Combine(ProjectDirectory, TmodOutputPath));
        Log.LogMessage($"Using path for .tmod file: {TmodOutputPath}");

        var modDllName = AssemblyName + ".dll";
        var modDllPath = Path.Combine(ProjectDirectory, OutputPath, modDllName);
        if (!File.Exists(modDllPath))
        {
            throw new FileNotFoundException($"Could not find assembly DLL to package: {modDllPath}");
        }

        Log.LogMessage($"Found assembly DLL to package: {modDllPath}");

        if (string.IsNullOrEmpty(BuildFilePath))
        {
            throw new FileNotFoundException("No build file specified (build.txt, TML.Mod.toml, etc.)");
        }

        if (!File.Exists(BuildFilePath))
        {
            throw new FileNotFoundException($"Build file not found: {BuildFilePath}");
        }

        Log.LogMessage($"Reading build file: {BuildFilePath}");
        var properties = GetModProperties(BuildFilePath);
        {
            properties.ModSource = ProjectDirectory;
        }

        if (string.IsNullOrEmpty(DescriptionFilePath))
        {
            throw new FileNotFoundException("No description file specified (description.txt)");
        }

        if (!File.Exists(DescriptionFilePath))
        {
            throw new FileNotFoundException($"Description file not found: {DescriptionFilePath}");
        }

        var description = File.ReadAllText(DescriptionFilePath);
        properties.Description = description;

        var tmlVersion = GetTmlVersion(cache, TmlVersion);
        var tmodFile = new TmodFile(TmodOutputPath, AssemblyName, properties.Version, tmlVersion);

        var assembly = File.ReadAllBytes(modDllPath);
        var modPdbPath = Path.ChangeExtension(modDllPath, ".pdb");
        byte[]? symbols = null;
        if (File.Exists(modPdbPath))
        {
            symbols = File.ReadAllBytes(modPdbPath);
            properties.EacPath = modPdbPath;
        }

        var resources = CollectResources(properties);
        var info = properties.ToBytes(tmlVersion.ToString());

        var hashes = new byte[resources.Length][];
        var outputDirectory = Path.GetDirectoryName(TmodOutputPath)!;
        var inputStamp = string.IsNullOrEmpty(PackageCacheFile) ? null : Path.Combine(ProjectDirectory, PackageCacheFile!);
        var metadata = inputStamp is null ? "" : PackageFingerprint.Metadata(info, assembly, symbols);
        var reuseResources = false;

        if (inputStamp is not null && File.Exists(inputStamp) && File.Exists(TmodOutputPath))
        {
            Parallel.For(
                0,
                resources.Length,
                i => hashes[i] = PackageFingerprint.HashFile(resources[i].Source)
            );

            reuseResources = PackageFingerprint.TryReuse(
                inputStamp,
                TmodOutputPath,
                Fingerprint(),
                metadata,
                tmodFile,
                resources.Length,
                out var unchanged
            );

            if (unchanged)
            {
                Log.LogMessage("Mod package is up to date: {0}", TmodOutputPath);
                EnableMod(AssemblyName, outputDirectory, cache.RootDirectory);
                return true;
            }
        }

        tmodFile.AddFile(modDllName, assembly);
        if (symbols is not null)
        {
            tmodFile.AddFile(Path.ChangeExtension(modDllName, ".pdb"), symbols);
        }

        tmodFile.AddFile("Info", info);
        if (reuseResources)
        {
            Log.LogMessage("Reusing compressed resources from {0}", TmodOutputPath);
        }
        else
        {
            Parallel.For(
                0,
                resources.Length,
                i =>
                {
                    var (path, relative) = resources[i];
                    var data = File.ReadAllBytes(path);
                    if (inputStamp is not null)
                    {
                        hashes[i] = PackageFingerprint.HashData(data);
                    }

                    var converted = ContentConverters.ConvertResource(ref relative, data);
                    {
                        tmodFile.AddFile(relative, converted);
                    }
                }
            );
        }

        Log.LogMessage("Writing .tmod file...");
        byte[]? digest;
        try
        {
            using var checksum = inputStamp is null ? null : SHA256.Create();
            digest = tmodFile.Save(checksum);
        }
        catch (Exception e)
        {
            Log.LogError($"Failed to write '{TmodOutputPath}', check that the mod isn't loaded if tModLoader is open: {e.Message}");
            return false;
        }

        if (inputStamp is not null && digest is not null)
        {
            try
            {
                PackageFingerprint.Record(inputStamp, digest, Fingerprint(), metadata);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.LogMessage("Could not cache package inputs: {0}", e.Message);
            }
        }

        EnableMod(AssemblyName, outputDirectory, cache.RootDirectory);
        return true;

        string Fingerprint()
        {
            return PackageFingerprint.Inputs(AssemblyName, resources, hashes);
        }
    }

    private (string Source, string Target)[] CollectResources(BuildProperties properties)
    {
        var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var references = new ModPackageReferences(properties, AssemblyName);
        foreach (var reference in ModReferences)
        {
            references.AddMod(reference);
        }

        foreach (var reference in DllReferences)
        {
            references.AddLibrary(reference);
        }

        foreach (var resource in ModResources)
        {
            references.AddResource(resource);
        }

        var ignore = properties.CreateIgnoreFilter();

        var intermediateDir = Path.GetFullPath(Path.Combine(ProjectDirectory, BaseIntermediateOutputPath)).TrimEnd(Path.DirectorySeparatorChar);
        var intermediatePrefix = intermediateDir + Path.DirectorySeparatorChar;
        var excludeIntermediate = intermediateDir.StartsWith(ProjectDirectory + Path.DirectorySeparatorChar, comparison);

        foreach (var path in Directory.EnumerateFileSystemEntries(ProjectDirectory))
        {
            var name = Path.GetFileName(path);
            if (name[0] == '.' || string.Equals(name, "bin", comparison) || string.Equals(name, "obj", comparison)
             || string.Equals(path, intermediateDir, comparison))
            {
                continue;
            }

            if (Directory.Exists(path))
            {
                foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    Add(file);
                }
            }
            else if (name is not ("build.txt" or "TML.Mod.toml"))
            {
                Add(path);
            }
        }

        return references.GetFiles();

        void Add(string path)
        {
            // Make sure we don't package the archive inside itself from old
            // builds if it's set to output to a visible directory.
            if (string.Equals(path, TmodOutputPath, comparison)
             || (excludeIntermediate && path.StartsWith(intermediatePrefix, comparison))
             || Path.GetFileName(path) == "Thumbs.db"
             || (!properties.IncludeSource && source_extensions.Contains(Path.GetExtension(path)))
             || ignore(path[(ProjectDirectory.Length + 1)..]))
            {
                return;
            }

            references.AddFile(path, path[(ProjectDirectory.Length + 1)..]);
        }
    }

    private void EnableMod(string modName, string modsDir, string cacheDirectory)
    {
        var enabledPath = Path.Combine(modsDir, "enabled.json");
        if (!File.Exists(enabledPath))
        {
            Log.LogMessage($"enabled.json not found, mod will not be enabled: {enabledPath}");
            return;
        }

        try
        {
            // Wait to write for any parallel builds.
            using var guard = CacheFiles.Acquire(Path.Combine(cacheDirectory, "enabled.json"));

            var enabled = JsonConvert.DeserializeObject<List<string>>(File.ReadAllText(enabledPath)) ?? throw new InvalidDataException($"Expected a mod list in '{enabledPath}'");
            if (enabled.Contains(modName))
            {
                Log.LogMessage("Mod already enabled, skipping...");
                return;
            }

            enabled.Add(modName);
            CacheFiles.Publish(enabledPath, x => File.WriteAllText(x, JsonConvert.SerializeObject(enabled, Formatting.Indented)), sharedReaders: true);
        }
        catch (Exception e)
        {
            Log.LogWarning($"Failed to enable mod '{modName}': {e}");
        }
    }

    private BuildProperties GetModProperties(string filePath)
    {
        var fileName = Path.GetFileName(filePath);

        if (fileName == "build.txt")
        {
            return BuildTxt();
        }

        if (fileName == "TML.Mod.toml")
        {
            throw new NotSupportedException("TML.Mod.toml is not yet supported, please use build.txt");
        }

        throw new InvalidOperationException($"Don't know how to parse build file (is it supported?): {filePath}");

        BuildProperties BuildTxt()
        {
            var properties = BuildProperties.ReadBuildInfo(filePath, out var diagnostics);

            Log.ReportDiagnostics(diagnostics);

            if (diagnostics.HasErrors)
            {
                throw new InvalidOperationException("build.txt file had fatal errors");
            }

            return properties;
        }
    }

    private Version GetTmlVersion(VersionCache cache, string tmlVersion)
    {
        if (Version.TryParse(TmlVersionResolved, out var resolved))
        {
            return resolved;
        }

        return tmlVersion.ToLowerInvariant() switch
        {
            "stable" => cache.StableVersion.ToSystemVersion(),
            "preview" => cache.PreviewVersion.ToSystemVersion(),
            "steam" => GetRevisionVersion(Log, "Steam", cache.SteamPath),
            "dev" => GetRevisionVersion(Log, "Dev", cache.DevPath),
            _ => Version.Parse(tmlVersion),
        };
    }

    private static Version GetRevisionVersion(TaskLoggingHelper log, string versionName, string? path)
    {
        log.LogMessage($"Attempting to inspect local tModLoader installation for version: {versionName}");

        if (path is null)
        {
            log.LogError($"Could not find {versionName} version path");
            throw new InvalidOperationException($"Could not find {versionName} version path");
        }

        // TODO: Use cached aliases props
        if (!LocalBuildRevision.TryGetFromModule(new Logger(log), Path.Combine(path, "tModLoader.dll"), out var revision))
        {
            log.LogError($"Could not determine {versionName} version");
            throw new InvalidOperationException($"Could not determine {versionName} version");
        }

        log.LogMessage($"Found {versionName} version: {revision.TmlVersion}");
        return revision.TmlVersion;
    }
}

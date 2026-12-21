using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Tomat.TML.Build.Common;

namespace Tomat.TML.Build.MSBuild.Tasks;

public sealed class SelectBootstrapPluginsTask : BaseTask
{
    private sealed record Implementation(string Path, string Framework, string GameVersion = "", string LoaderVersion = "")
    {
        public bool Generic => GameVersion is "" or "*" && LoaderVersion is "" or "*";
    }

    [Required]
    public required string TargetFramework { get; set; }

    public string? TerrariaVersion { get; set; }

    public string? TmlVersionResolved { get; set; }

    public ITaskItem[] Plugins { get; set; } = [];

    [Output]
    public ITaskItem[] Selected { get; private set; } = [];

    protected override bool Run()
    {
        var selected = new List<ITaskItem>();
        var gameVersion = TerrariaVersion is null or "" ? null : new NumericVersion(TerrariaVersion);
        var loaderVersion = TmlVersionResolved is null or "" ? null : new NumericVersion(TmlVersionResolved);

        // Select independently for each reference.  A plugin DLL may expose
        // multiple IDs, so do not use its auto-enabled IDs to group
        // implementations.
        foreach (var group in Plugins.GroupBy(Source))
        {
            // Standalone DLLs or old packages have no metadata to group by.
            if (group.Key.Length == 0)
            {
                selected.AddRange(group);
                continue;
            }

            try
            {
                var compatibleImplementations = group.SelectMany(ReadImplementations).Where(x => Compatible(x.Framework)).ToArray();
                var matchedImplementations = compatibleImplementations.Where(x => !x.Generic && Matches(x, gameVersion, loaderVersion)).ToArray();
                if (matchedImplementations.Length == 0)
                {
                    // Prefer the closest compatible framework version for
                    // generic builds.
                    matchedImplementations = compatibleImplementations
                                            .Where(x => x.Generic)
                                            .GroupBy(x => Runtime(x.Framework))
                                            .OrderByDescending(x => x.Key)
                                            .FirstOrDefault()?.ToArray() ?? [];
                }

                var target = $"Terraria {TerrariaVersion}, tModLoader {TmlVersionResolved}, {TargetFramework}";
                if (matchedImplementations.Length == 0)
                {
                    Log.LogWarning($"Skipping bootstrap plugin '{group.Key}': no compatible implementation for {target} (check its TmlBuildTarget constraints?).");
                }
                else if (matchedImplementations.Length > 1)
                {
                    Log.LogError($"Ambiguous bootstrap plugin implementations for {target}: {string.Join(", ", matchedImplementations.Select(x => x.Path))} (ensure TmlBuildTarget constraints don't overlap).");
                }
                else if (!File.Exists(matchedImplementations[0].Path))
                {
                    Log.LogError($"Missing bootstrap plugin '{matchedImplementations[0].Path}', rebuild the plugin or reinstall its package.");
                }
                else
                {
                    selected.Add(new TaskItem(matchedImplementations[0].Path));
                }
            }
            catch (Exception e)
            {
                Log.LogError($"Failed to resolve bootstrap plugin '{group.Key}': {e.Message}");
            }
        }

        Selected = [.. selected];
        return !Log.HasLoggedErrors;
    }

    private static string Source(ITaskItem item)
    {
        var package = item.GetMetadata("TmlPluginPackage");
        return package.Length > 0 ? package : item.GetMetadata("MSBuildSourceProjectFile");
    }

    private static IEnumerable<Implementation> ReadImplementations(ITaskItem plugin)
    {
        var path = plugin.GetMetadata("FullPath");
        var package = plugin.GetMetadata("TmlPluginPackage").Length > 0;
        var index = Path.ChangeExtension(path, ".tmlvariants");
        if (package && path != index)
        {
            // Packages expect tools/tml-build/<tfm>/<package>.dll layout, so
            // get <tfm> part.
            yield return new Implementation(path, Path.GetFileName(Path.GetDirectoryName(path))!);

            yield break;
        }

        // Intuit TargetFrameworkVersion from metadata.
        if (!package && !File.Exists(index))
        {
            yield return new Implementation(path, "net" + plugin.GetMetadata("TargetFrameworkVersion"));

            yield break;
        }

        // Resolve normally from index file.
        var directory = Path.GetDirectoryName(index)!;
        foreach (var line in File.ReadLines(index))
        {
            var fields = line.Split(['|'], 4);
            if (fields.Length != 4 || !fields[3].EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Expected framework|TerrariaVersion|TmlVersion|assembly, got '{line}'");
            }

            var assembly = Path.GetFullPath(Path.Combine(directory, fields[3].Replace('\\', '/')));
            if (package && !assembly.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Assembly '{fields[3]}' is outside the package's variants directory");
            }

            yield return new Implementation(assembly, fields[0], fields[1].Trim(), fields[2].Trim());
        }
    }

    private static bool Matches(Implementation variant, NumericVersion? game, NumericVersion? loader)
    {
        var gameMatches = variant.GameVersion is "" or "*" || game?.Matches(variant.GameVersion) == true;
        var loaderMatches = variant.LoaderVersion is "" or "*" || loader?.MatchesTml(variant.LoaderVersion) == true;
        return gameMatches && loaderMatches;
    }

    private bool Compatible(string framework)
    {
        // TODO: Platform support is kinda handled here but not very tested and
        //       I don't care about it much.
        var platform = framework.IndexOf('-');
        return (platform < 0 || TargetFramework.EndsWith(framework[platform..], StringComparison.OrdinalIgnoreCase)) && Runtime(framework) <= Runtime(TargetFramework);
    }

    private static Version Runtime(string framework)
    {
        if (!framework.StartsWith("net", StringComparison.OrdinalIgnoreCase) || !Version.TryParse(framework[3..].Split('-')[0], out var version))
        {
            throw new FormatException($"Unsupported bootstrap plugin framework '{framework}'");
        }

        return version;
    }
}

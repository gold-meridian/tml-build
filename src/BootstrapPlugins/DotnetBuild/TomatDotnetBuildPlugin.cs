using System;
using System.IO;
using System.Linq;
using System.Reflection;
using log4net.Core;
using Terraria.Localization;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;
using Terraria.ModLoader.Exceptions;
using Terraria.ModLoader.UI;
using Tomat.TML.ClientBootstrap.Framework;

namespace Tomat.TML.Bootstrap.DotnetBuild;

public sealed class TomatDotnetBuildPlugin : LaunchPlugin
{
    public override LaunchPluginMetadata Metadata { get; } = new(
        UniqueId: "tomat.dotnetbuild",
        DisplayName: "Build With Dotnet",
        Version: "1.0.0",
        Authors: "tomat",
        Description: "Builds mods from their real project fiiles using dotnet build."
    );

    public override void ApplyPatches(LaunchContext ctx)
    {
        if (ctx.LaunchMode != LaunchMode.Client)
        {
            return;
        }

        ctx.Hooks.Add(
            typeof(ModCompile).GetMethod("Build", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(ModCompile.BuildingMod)])!,
            (Action<ModCompile, ModCompile.BuildingMod> orig, ModCompile self, ModCompile.BuildingMod mod) =>
            {
                Build(orig, self, mod, ctx.TmlVersion);
            }
        );
    }

    private static void Build(Action<ModCompile, ModCompile.BuildingMod> orig, ModCompile self, ModCompile.BuildingMod mod, string version)
    {
        var project = FindProject(Path.GetFullPath(mod.path), mod.Name);
        if (project is null)
        {
            orig(self, mod);
            return;
        }

        try
        {
            var status = Language.GetTextValue("tModLoader.Building", mod.Name);
            {
                self.status.SetStatus(status);
            }

            var dotnet = UIModSources.GetSystemDotnetPath() ?? "dotnet";

            // Build first to a staging directory and then only bother ensuring
            // files are closed and we can replace them once we know the mod
            // built successfully.
            var staging = Directory.CreateDirectory(Path.Combine(ModLoader.ModPath, ".tml-build-" + Guid.NewGuid().ToString("N")));
            try
            {
                var mods = staging.CreateSubdirectory("Mods");

                DotnetBuild.Run(dotnet, project, version, staging.FullName, self.status, status);

                // SDK projects' assembly names may be different from the
                // containing folder, so we need to record it here to use.
                var result = Path.Combine(staging.FullName, "mod-name.txt");
                {
                    Install(mods, File.Exists(result) ? File.ReadAllText(result).Trim() : mod.Name);
                }
            }
            finally
            {
                try
                {
                    staging.Delete(recursive: true);
                }
                catch (Exception e)
                {
                    self.status.LogCompilerLine($"Could not delete staging directory '{staging.FullName}': {e.Message}", Level.Warn);
                }
            }
        }
        catch (Exception e)
        {
            if (e is BuildException or OperationCanceledException)
            {
                e.Data["mod"] = mod.Name;
                throw;
            }

            self.status.LogCompilerLine(e.ToString(), Level.Error);
            throw new BuildException($"{e.Message}\nFull output: {Logging.LogPath}")
            {
                Data =
                {
                    ["mod"] = mod.Name,
                },
            };
        }
    }

    private static string? FindProject(string directory, string name)
    {
        var expected = Path.Combine(directory, name + ".csproj");
        if (File.Exists(expected))
        {
            return expected;
        }

        return Directory.GetFiles(directory, "*.csproj") switch
        {
            [] => null,
            [var project] => project,
            _ => throw new BuildException($"Multiple projects found in '{directory}', expected just '{name}.csproj'.")
            {
                Data =
                {
                    ["mod"] = name,
                },
            },
        };
    }

    private static void Install(DirectoryInfo staging, string name)
    {
        var archives = staging.GetFiles("*.tmod");
        if (archives.All(file => file.Name != name + ".tmod"))
        {
            throw new BuildException($"dotnet build succeeded but did not produce package '{name}.tmod' (check the project assembly name and packaging settings?)");
        }

        // Validate archives for sanity a little :sideeye:
        foreach (var file in archives)
        {
            var mod = new TmodFile(file.FullName);

            using var _ = mod.Open();
            if (mod.Name + ".tmod" != file.Name || !mod.HasFile(mod.Name + ".dll"))
            {
                throw new BuildException($"Invalid mod archive '{file.Name}'");
            }

            if (mod.TModLoaderVersion != BuildInfo.tMLVersion)
            {
                throw new BuildException($"'{mod.Name}' was built for tModLoader {mod.TModLoaderVersion}, but this is version {BuildInfo.tMLVersion}?");
            }
        }

        // I'm pretty sure tModLoader should handle this itself, but it closes
        // the archive in ModCompile::Build so we will here as well.
        foreach (var file in archives)
        {
            if (ModLoader.TryGetMod(Path.GetFileNameWithoutExtension(file.Name), out var loaded))
            {
                loaded.Close();
            }
        }

        foreach (var file in archives)
        {
            file.MoveTo(Path.Combine(ModLoader.ModPath, file.Name), overwrite: true);
        }

        ModLoader.EnableMod(name);
        LocalizationLoader.HandleModBuilt(name);
    }
}

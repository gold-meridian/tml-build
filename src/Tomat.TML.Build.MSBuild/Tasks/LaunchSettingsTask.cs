using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Build.Framework;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Tomat.TML.Build.Common.Utilities;

namespace Tomat.TML.Build.MSBuild.Tasks;

public sealed class LaunchSettingsTask : BaseTask
{
    [Required]
    public string ProjectDirectory { get; set; } = string.Empty;

    protected override bool Run()
    {
        var propertiesDir = Path.Combine(ProjectDirectory, "Properties");
        Log.LogMessage($"Properties directory: \"{propertiesDir}\"");

        var launchSettingsPath = Path.Combine(propertiesDir, "launchSettings.json");
        Log.LogMessage($"launchSettings.json path: {launchSettingsPath}");

        if (!File.Exists(launchSettingsPath))
        {
            Log.LogMessage("Launch settings not found, will generate new file...");
        }
        else
        {
            Log.LogMessage("Launch settings found, will only add or overwrite specific profiles...");
        }

        Directory.CreateDirectory(propertiesDir);

        var launchSettingsJson = File.Exists(launchSettingsPath) ? File.ReadAllText(launchSettingsPath) : "{}";
        try
        {
            var launchSettings = JObject.Parse(launchSettingsJson);

            Log.LogMessage("Creating generated profiles...");

            var profiles = (JObject)(launchSettings["profiles"] ??= new JObject());
            {
                UpdateProfile("Terraria Client", "client");
                UpdateProfile("Terraria Server", "server");
            }

            Log.LogMessage("Writing generated profiles...");

            // Explicitly use ToString(Formatting, JsonConverter[]) overload
            // because VS references an older version of Newtonsoft.Json which
            // only has that one for formatting.
            var lsText = launchSettings.ToString(Formatting.Indented, []);
            if (lsText != launchSettingsJson)
            {
                CacheFiles.Publish(launchSettingsPath, x => File.WriteAllText(x, lsText));
            }

            return true;

            void UpdateProfile(string name, string mode)
            {
                var profile = (JObject)(profiles[name] ??= new JObject());
                profile.Merge(MakeLaunchSettings(mode));
            }
        }
        catch (Exception e)
        {
            Log.LogError($"Failed to read and write launch settings, aborting: {e}");
            return false;
        }

        JObject MakeLaunchSettings(string mode)
        {
            var settings = new List<string>
            {
                "exec", "--runtimeconfig", "\"$(tMLSteamPath)$(tMLName).runtimeconfig.json\"",
                "Tomat.TML.ClientBootstrap.dll",

                // The working directory to change to.
                "--working-directory", "\"$(tMLSteamPath).\"",

                // The name of the tModLoader assembly in the new working
                // directory.
                "--binary", "\"$(tMLPath)\"",

                // The mode (client/server).
                "--mode", mode,

                // The requesting mod.
                "--mod", "$(AssemblyName)",

                "--sdk-natives-directory", "\"$(TmlBuildNativeRoot).\"",
                "--tml-build-version", "$(TmlBuildSdkVersion)",
                "--tml-version", "$(TmlVersion)",
                "--tml-version-resolved", "$(TmlVersionResolved)",

                "--plugin-manifest", "\"$(TargetDir)$(MSBuildProjectName).tmlplugins\"",
                "--plugin-ids-file", "\"$(TargetDir)$(MSBuildProjectName).tmlpluginids\"",
            };

            return new JObject
            {
                ["commandName"] = "Executable",
                ["executablePath"] = "$(DotNetName)",
                ["commandLineArgs"] = string.Join(" ", settings),
                ["workingDirectory"] = "$(TmlBuildBootstrapRoot)",
            };
        }
    }
}

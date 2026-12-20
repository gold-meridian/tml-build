using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Build.Framework;
using Tomat.TML.Build.Common;
using Tomat.TML.Build.Common.Utilities;

namespace Tomat.TML.Build.MSBuild.Tasks;

public sealed class TerrariaVersionTask : BaseTask
{
    // Taken from the wiki by hand, I think there aren't any typos but idk rn
    private static readonly TerrariaVersion[] releases =
    [
        .. """
           1.0 1.0.1 1.0.2 1.0.3 1.0.4 1.0.5 1.0.6 1.0.6.1
           1.1 1.1.1 1.1.2
           1.2 1.2.0 1.2.0.1 1.2.0.2 1.2.0.3 1.2.0.3.1
           1.2.1 1.2.1.1 1.2.1.2 1.2.2 1.2.3 1.2.3.1 1.2.4 1.2.4.1
           1.3 1.3.0 1.3.0.1 1.3.0.2 1.3.0.3 1.3.0.4 1.3.0.5 1.3.0.6 1.3.0.7 1.3.0.8
           1.3.1 1.3.1.1 1.3.2 1.3.2.1 1.3.3 1.3.3.1 1.3.3.2 1.3.3.3
           1.3.4 1.3.4.1 1.3.4.2 1.3.4.3 1.3.4.4 1.3.5 1.3.5.1 1.3.5.2 1.3.5.3
           1.4 1.4.0 1.4.0.1 1.4.0.2 1.4.0.3 1.4.0.4 1.4.0.5
           1.4.1 1.4.1.1 1.4.1.2 1.4.2 1.4.2.1 1.4.2.2 1.4.2.3
           1.4.3 1.4.3.1 1.4.3.2 1.4.3.3 1.4.3.4 1.4.3.5 1.4.3.6
           1.4.4 1.4.4.1 1.4.4.2 1.4.4.3 1.4.4.4 1.4.4.5 1.4.4.6 1.4.4.7 1.4.4.8 1.4.4.8.1 1.4.4.9
           1.4.5 1.4.5.0 1.4.5.1 1.4.5.2 1.4.5.3 1.4.5.4 1.4.5.5 1.4.5.6 1.4.5.7 1.4.5.8
           1.4.6 1.4.6.1 1.4.6.2
           """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(x => new TerrariaVersion(x)),
    ];

    public string? GameAssembly { get; set; }

    [Output]
    public string? GameVersion { get; set; }

    public ITaskItem[] Defines { get; set; } = [];

    [Output]
    public string[] Symbols { get; private set; } = [];

    protected override bool Run()
    {
        if (GameVersion is null or "")
        {
            GameVersion = LocalBuildRevision.GetTerrariaVersion(GameAssembly!);
        }

        var current = new TerrariaVersion(GameVersion);
        var symbols = new HashSet<string>(StringComparer.Ordinal);

        // Generate every prefix for current version even if it's not recorded
        // in releases.
        var parts = current.ToString().Split('.');
        for (var count = 2; count <= parts.Length; count++)
        {
            var prefix = "TERRARIA_" + string.Join("_", parts, 0, count);
            symbols.Add(prefix);
            symbols.Add(prefix + "_OR_GREATER");
        }

        // Generate X_OR_GREATER cases for known releases below this one.
        foreach (var release in releases)
        {
            if (current.CompareTo(release) >= 0)
            {
                symbols.Add("TERRARIA_" + release.ToString().Replace('.', '_') + "_OR_GREATER");
            }
        }

        foreach (var item in Defines)
        {
            var name = item.ItemSpec;
            var constraint = item.GetMetadata("TerrariaVersion");

            // TODO: More robust check for this?
            if (name is "true" or "false" || !Regex.IsMatch(name, @"^[a-zA-Z_][a-zA-Z0-9_]*\z"))
            {
                Log.LogError($"TmlDefine '{name}' must name a valid C# preprocessor symbol");
                continue;
            }

            if (item.GetMetadata("TmlVersion").Length != 0)
            {
                Log.LogError($"TmlDefine '{name}' only supports TerrariaVersion constraints in this SDK.");
                continue;
            }

            try
            {
                if (current.Matches(constraint))
                {
                    symbols.Add(name);
                }
            }
            catch (FormatException e)
            {
                Log.LogError($"Invalid TmlDefine '{name}' with TerrariaVersion='{constraint}': {e.Message}");
            }
        }

        Symbols = [.. symbols];
        return !Log.HasLoggedErrors;
    }
}

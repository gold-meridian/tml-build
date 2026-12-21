using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.PortableExecutable;

namespace Tomat.TML.ClientBootstrap.Framework;

/// <summary>
///     Only valid during plugin selection.  Can be used to inspect relevant
///     assemblies.
/// </summary>
public sealed class PluginSelectionContext(LaunchContext launch, Func<string, string?> resolveAssemblyPath) : IDisposable
{
    public AssemblyInspector Game => Inspect(launch.GameAssembly.Location);

    private readonly Dictionary<string, PEReader> readers = new(StringComparer.Ordinal);

    public bool IsRequested(string id)
    {
        return Array.Exists(launch.RequestedFeatures, name => id.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    public AssemblyInspector? FindAssembly(string name)
    {
        var path = resolveAssemblyPath(name);
        return path is null ? null : Inspect(path);
    }

    private AssemblyInspector Inspect(string path)
    {
        if (!readers.TryGetValue(path, out var reader))
        {
            using var stream = File.OpenRead(path);
            reader = new PEReader(stream, PEStreamOptions.PrefetchMetadata | PEStreamOptions.LeaveOpen);
            {
                readers.Add(path, reader);
            }
        }

        return new AssemblyInspector(reader);
    }

    public void Dispose()
    {
        foreach (var reader in readers.Values)
        {
            reader.Dispose();
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Build.Framework;
using Tomat.Files.Tmod;

namespace Tomat.TML.Build.MSBuild.Tasks;

internal sealed class ModPackageReferences(BuildProperties properties, string modName)
{
    private readonly Dictionary<string, (string Source, string Target)> files = new(StringComparer.OrdinalIgnoreCase);

    public void AddMod(ITaskItem item)
    {
        var spec = item.ItemSpec;
        var version = item.GetMetadata("Version");
        var reference = ModReference.Parse(version.Length == 0 ? spec : $"{spec}@{version}");
        var name = reference.Mod;
        if (string.Equals(name, modName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"'{modName}' cannot reference itself.");
        }

        if (properties.WeakReferences.Any(x => string.Equals(x.Mod, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"'{name}' is both a required mod and a weak reference in '{modName}'.");
        }

        var index = properties.ModReferences.FindIndex(x => string.Equals(x.Mod, name, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            properties.ModReferences.Add(reference);

            // Append sortAfter manually since reading the build file already
            // calculates it.
            if (!properties.SortBefore.Contains(name, StringComparer.OrdinalIgnoreCase)
             && !properties.SortAfter.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                properties.SortAfter = [.. properties.SortAfter, name];
            }
        }
        else if (reference.Target is not null)
        {
            var prior = properties.ModReferences[index];
            if (prior.Target is not null && prior.Target != reference.Target)
            {
                throw new InvalidOperationException($"Conflicting mod references '{prior}' and '{reference}'.");
            }

            properties.ModReferences[index] = reference;
        }
    }

    public void AddLibrary(ITaskItem item)
    {
        var source = item.GetMetadata("FullPath");
        var target = item.GetMetadata("TargetPath").Replace('\\', '/');
        if (target.Length == 0)
        {
            target = Path.GetFileName(source);
        }

        if (!target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
         || !string.Equals(Path.GetFileName(target), Path.GetFileName(source), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"TmlDllReference '{source}' must retain its DLL name under lib/ (got '{target}').");
        }

        AddFile(source, "lib/" + target);

        var name = target[..^4];
        var existing = properties.DllReferences.FirstOrDefault(x => string.Equals(Path.GetFileName(x.Replace('\\', '/')), Path.GetFileName(name), StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            properties.AddDllReference(name);
        }
        else if (!string.Equals(existing.Replace('\\', '/'), name, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"DLL references '{existing}' and '{name}' would load the same assembly twice.");
        }
    }

    public void AddResource(ITaskItem item)
    {
        var source = item.GetMetadata("FullPath");
        var target = item.GetMetadata("TargetPath");
        {
            AddFile(source, target.Length == 0 ? Path.GetFileName(source) : target);
        }
    }

    public void AddFile(string source, string target)
    {
        target = target.Replace('\\', '/');

        if (target.Contains(":")
         || target.Split('/').Any(part => part is "" or "." or "..")
         || string.Equals(target, "Info", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(target, modName + ".dll", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(target, modName + ".pdb", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Invalid or reserved mod archive path '{target}' for '{source}'.");
        }

        var destination = ContentConverters.GetResourceName(target);
        if (files.TryGetValue(destination, out var prior))
        {
            var comparison = Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(prior.Source, source, comparison) && prior.Target == target)
            {
                return;
            }

            throw new InvalidDataException($"Both '{prior.Source}' and '{source}' would be packed as '{destination}'.");
        }

        files.Add(destination, (source, target));
    }

    public (string Source, string Target)[] GetFiles()
    {
        return [.. files.Values.OrderBy(x => x.Target, StringComparer.Ordinal)];
    }
}

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;

namespace Tomat.TML.Build.Analyzers.SourceGeneration;

internal sealed class AssetExtensions(SourceProductionContext output) : IDisposable
{
#pragma warning disable RS1035 // Explicit build-time extensions, never arbitrary AdditionalFiles.
    private sealed class ExtensionScope : IDisposable
    {
        private readonly string directory;
        private readonly Func<Stream, Assembly>? load;
        private readonly Action? unload;
        private readonly HashSet<Assembly> owned = [];

        public ExtensionScope(string path)
        {
            directory = Path.GetDirectoryName(path)!;
            var type = Type.GetType("System.Runtime.Loader.AssemblyLoadContext, System.Runtime.Loader");
            if (type is null)
            {
                AppDomain.CurrentDomain.AssemblyResolve += ResolveFramework;
                return;
            }

            var context = Activator.CreateInstance(type, path, true);
            type.GetEvent("Resolving")!.AddEventHandler(context, new Func<object, AssemblyName, Assembly?>(Resolve));
            load = (Func<Stream, Assembly>)type.GetMethod("LoadFromStream", [typeof(Stream)])!.CreateDelegate(typeof(Func<Stream, Assembly>), context);
            unload = (Action)type.GetMethod("Unload")!.CreateDelegate(typeof(Action), context);
        }

        public Assembly Load(string path)
        {
            if (load is not null)
            {
                using var stream = File.OpenRead(path);
                return load(stream);
            }

            var assembly = Assembly.Load(File.ReadAllBytes(path));
            owned.Add(assembly);
            return assembly;
        }

        private Assembly? ResolveFramework(object sender, ResolveEventArgs args)
        {
            return args.RequestingAssembly is not null && owned.Contains(args.RequestingAssembly)
                ? Resolve(sender, new AssemblyName(args.Name))
                : null;
        }

        private Assembly? Resolve(object sender, AssemblyName name)
        {
            var host = typeof(IAssetGenerator).Assembly;
            if (name.Name == host.GetName().Name)
            {
                return host;
            }

            if (string.IsNullOrEmpty(name.Name) || Path.GetFileName(name.Name) != name.Name)
            {
                return null;
            }

            var sibling = Path.Combine(directory, name.Name + ".dll");
            return File.Exists(sibling) ? Load(sibling) : null;
        }

        public void Dispose()
        {
            if (unload is not null)
            {
                unload();
            }
            else
            {
                AppDomain.CurrentDomain.AssemblyResolve -= ResolveFramework;
            }
        }
    }
#pragma warning restore RS1035

    private static readonly DiagnosticDescriptor failure = new(
        "ASSETGEN001",
        "Asset generator failed",
        "{0}: {1}",
        "tml-build",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    private readonly List<ExtensionScope> scopes = [];

    public List<IAssetGenerator> Load(ImmutableArray<string> manifests)
    {
        var handlers = new List<IAssetGenerator>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var manifest in manifests)
        {
            foreach (var entry in manifest.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                output.CancellationToken.ThrowIfCancellationRequested();

                var separator = entry.IndexOf('|');
                if (separator <= 0 || separator == entry.Length - 1)
                {
                    output.ReportDiagnostic(Diagnostic.Create(failure, Location.None, "Invalid asset generator manifest", "Rebuild the mod to regenerate it."));
                    continue;
                }

                if (!seen.Add(entry[..separator]))
                {
                    continue;
                }

                var path = entry[(separator + 1)..];
                try
                {
                    var scope = new ExtensionScope(path);
                    {
                        scopes.Add(scope);
                    }

                    var types =
                        scope.Load(path).GetTypes()
                             .Where(x => !x.IsAbstract && !x.ContainsGenericParameters && typeof(IAssetGenerator).IsAssignableFrom(x))
                             .OrderBy(x => x.FullName, StringComparer.Ordinal).ToArray();
                    if (types.Length == 0)
                    {
                        throw new InvalidOperationException("No concrete IAssetGenerator implementations found");
                    }

                    handlers.AddRange(types.Select(x => (IAssetGenerator)Activator.CreateInstance(x, nonPublic: true)!).ToArray());
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var cause = ex is ReflectionTypeLoadException load ? load.LoaderExceptions.FirstOrDefault() ?? ex : ex;
                    {
                        output.ReportDiagnostic(Diagnostic.Create(failure, Location.None, path, cause.GetBaseException().Message));
                    }
                }
            }
        }

        return handlers;
    }

    public void Report(IAssetGenerator generator, AssetPath path, Exception error)
    {
        output.ReportDiagnostic(
            Diagnostic.Create(
                failure,
                Location.None,
                $"{generator.GetType().FullName} ({path.RelativeOrFullPath})",
                error.GetBaseException().Message
            )
        );
    }

    public void Dispose()
    {
        foreach (var scope in scopes)
        {
            scope.Dispose();
        }
    }
}

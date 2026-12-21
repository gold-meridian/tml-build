using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.Versioning;

namespace Tomat.TML.ClientBootstrap.Framework;

public sealed class PluginRepository(Action<string, Exception?> report) : IDisposable
{
    private sealed class PluginLoadContext(string path) : AssemblyLoadContext(Path.GetFileName(path))
    {
        public Assembly LoadPlugin(string file)
        {
            using var stream = File.OpenRead(file);
            return LoadFromStream(stream);
        }

        public Assembly LoadSibling(string file)
        {
            return LoadPlugin(Path.Combine(Path.GetDirectoryName(path)!, file));
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var name = assemblyName.Name;
            if (name == typeof(LaunchPlugin).Assembly.GetName().Name)
            {
                return typeof(LaunchPlugin).Assembly;
            }

            if (string.IsNullOrEmpty(name)
             || Path.GetFileName(name) != name
             || name is "tModLoader" or "FNA" or "ReLogic" or "log4net"
             || name.StartsWith("MonoMod.", StringComparison.Ordinal))
            {
                return null;
            }

            var sibling = Path.Combine(Path.GetDirectoryName(path)!, name + ".dll");
            return File.Exists(sibling) ? LoadPlugin(sibling) : null;
        }
    }

    private sealed record Registration(LaunchPlugin Plugin, LaunchPluginMetadata Metadata);

    private sealed record ActivePlugin(Registration Registration, LaunchContext Context);

    private readonly Dictionary<string, Registration> plugins = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(Assembly Root, Type Type)> entryPoints = [];
    private readonly List<ActivePlugin> active = [];
    private readonly List<LaunchPluginMetadata> metadata = [];

    public PluginRepository() : this((message, error) => Console.Error.WriteLine($"{message} {error}")) { }

    public bool TryGetPlugin(string pluginName, [NotNullWhen(returnValue: true)] out LaunchPlugin? plugin)
    {
        plugin = plugins.GetValueOrDefault(pluginName)?.Plugin;
        return plugin is not null;
    }

    public void AddPlugin(LaunchPlugin plugin)
    {
        try
        {
            var info = plugin.Metadata;
            var id = info.UniqueId;
            if (string.IsNullOrWhiteSpace(id)
             || id.Any(c => !char.IsLetterOrDigit(c) && c is not ('.' or '-' or '_'))
             || string.IsNullOrWhiteSpace(info.DisplayName) || info.Authors is null || info.Description is null)
            {
                throw new InvalidDataException($"Invalid plugin metadata for '{id}': use a non-empty display name and an ID containing letters, digits, dots, underscores or hyphens!");
            }

            if (id.Equals("tml", StringComparison.OrdinalIgnoreCase) || id.Equals("tml-build", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"The ID '{id}' is reserved by the launcher");
            }

            if (!plugins.TryAdd(id, new Registration(plugin, info)))
            {
                report($"Duplicate bootstrap plugin '{id}' from {plugin.GetType().FullName}, keeping {plugins[id].Plugin.GetType().FullName}", null);
            }
        }
        catch (Exception e)
        {
            Failure(plugin.GetType().FullName!, "reading metadata", e);
        }
    }

    public void AddPluginsFromAssembly(Assembly assembly)
    {
        if (assembly.GetCustomAttribute<PluginEntryPointAttribute>() is { } entry)
        {
            entryPoints.Add((assembly, entry.Type));
            return;
        }

        DiscoverPlugins(assembly);
    }

    private void DiscoverPlugins(Assembly assembly)
    {
        IEnumerable<Type> types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            types = e.Types.OfType<Type>();
            foreach (var error in e.LoaderExceptions.OfType<Exception>())
            {
                report($"Could not load a type in bootstrap assembly '{assembly.GetName().Name}': {error.Message}", error);
            }
        }

        var pluginTypes = types.Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(LaunchPlugin))).OrderBy(t => t.FullName, StringComparer.Ordinal).ToList();
        if (pluginTypes.Count == 0)
        {
            report($"No concrete LaunchPlugin types found in '{assembly.FullName}'", null);
        }

        foreach (var type in pluginTypes)
        {
            try
            {
                AddPlugin((LaunchPlugin)Activator.CreateInstance(type)!);
            }
            catch (Exception e)
            {
                Failure(type.FullName!, "constructing plugin (a public parameterless constructor is required)", e);
            }
        }
    }

    public void AddPluginsFromThisAssembly()
    {
        AddPluginsFromAssembly(Assembly.GetCallingAssembly());
    }

    public void AddBundledPlugins()
    {
        AddBundledPlugins(game: null);
    }

    internal void AddBundledPlugins(Assembly? game)
    {
        var target = game?.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName;
        var version = target is null ? Environment.Version : new FrameworkName(target).Version;
        var framework = version.Major >= 10 ? "net10.0" : "net8.0";
        var manifest = Path.ChangeExtension(typeof(PluginRepository).Assembly.Location, ".tmlplugins");
        {
            LoadManifest(manifest, Path.Combine(Path.GetDirectoryName(manifest)!, "plugins", framework));
        }
    }

    public void AddPluginsFromManifest(string manifest)
    {
        LoadManifest(manifest, null);
    }

    private void LoadManifest(string manifest, string? bundledDirectory)
    {
        string[] paths;
        try
        {
            paths = File.ReadAllLines(manifest);
        }
        catch (Exception e)
        {
            Failure(manifest, "reading plugin manifest (rebuild the mod)", e);
            return;
        }

        foreach (var path in paths.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal))
        {
            try
            {
                if (bundledDirectory is not null)
                {
                    if (Path.GetFileName(path) != path || !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"Expected a bundled plugin filename: {path}");
                    }

                    var file = Path.Combine(bundledDirectory, path);
                    {
                        AddPluginsFromAssembly(new PluginLoadContext(file).LoadFromAssemblyPath(file));
                    }
                    continue;
                }

                if (!Path.IsPathFullyQualified(path) || !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Expected the absolute path to a plugin DLL");
                }

                var assembly = new PluginLoadContext(path).LoadPlugin(path);
                {
                    AddPluginsFromAssembly(assembly);
                }
            }
            catch (Exception e)
            {
                Failure(path, "loading plugin assembly (check target framework and dependencies)", e);
            }
        }
    }

    private void SelectPlugins(LaunchContext context, Func<string, string?> resolveAssemblyPath)
    {
        foreach (var (root, type) in entryPoints)
        {
            string[] files;
            try
            {
                if (!typeof(IPluginEntryPoint).IsAssignableFrom(type) || type.IsAbstract || type.GetConstructor(Type.EmptyTypes) is null)
                {
                    throw new InvalidDataException($"Expected a concrete {nameof(IPluginEntryPoint)} with a public parameterless constructor");
                }

                var entry = (IPluginEntryPoint)Activator.CreateInstance(type)!;
                using var selection = new PluginSelectionContext(context, resolveAssemblyPath);
                {
                    files = [.. entry.SelectPlugins(selection).Distinct(StringComparer.OrdinalIgnoreCase)];
                }
            }
            catch (Exception e)
            {
                Failure(type.FullName!, "selecting plugin assemblies", e);
                continue;
            }

            foreach (var file in files)
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(file) || file.IndexOfAny(['/', '\\', ':']) >= 0 || !file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException("Expected just a DLL filename, no full path");
                    }

                    var loader = AssemblyLoadContext.GetLoadContext(root)!;
                    var assembly = loader is PluginLoadContext plugin
                        ? plugin.LoadSibling(file)
                        : loader.LoadFromAssemblyPath(Path.Combine(Path.GetDirectoryName(root.Location)!, file));
                    DiscoverPlugins(assembly);
                }
                catch (Exception e)
                {
                    Failure(type.FullName!, $"loading selected plugin assembly '{file}'", e);
                }
            }
        }
    }

    public void Load(LaunchContext context)
    {
        Load(context, _ => null);
    }

    public void Load(LaunchContext context, Func<string, string?> resolveAssemblyPath)
    {
        if (context.RequestedFeatures.Any(id => !string.IsNullOrWhiteSpace(id)))
        {
            SelectPlugins(context, resolveAssemblyPath);
        }

        var view = metadata.AsReadOnly();
        foreach (var id in context.RequestedFeatures.Select(id => id.Trim()).Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!plugins.TryGetValue(id, out var registration))
            {
                report($"Unknown bootstrap feature '{id}'; check its ID and plugin reference?", null);
                continue;
            }

            metadata.Add(registration.Metadata);
            active.Add(new ActivePlugin(registration, context with { Hooks = new HookManager(), PluginMetadata = view }));
        }

        Run("Load", (plugin, ctx) => plugin.Load(ctx, [.. active.Select(x => x.Registration.Plugin)]));
    }

    public void ApplyPatches()
    {
        Run(
            "ApplyPatches",
            (plugin, ctx) =>
            {
                plugin.ApplyPatches(ctx);
                ctx.Hooks.Apply(inParallel: true);
            }
        );
    }

    public void LoadContent()
    {
        Run("LoadContent", (plugin, ctx) => plugin.LoadContent(ctx));
    }

    private void Run(string stage, Action<LaunchPlugin, LaunchContext> callback)
    {
        foreach (var item in active.ToArray())
        {
            try
            {
                callback(item.Registration.Plugin, item.Context);
            }
            catch (Exception e)
            {
                Failure(item.Registration.Metadata.UniqueId, stage, e);
                Disable(item);
            }
        }
    }

    private void Failure(string name, string stage, Exception e)
    {
        report($"Bootstrap plugin '{name}' failed during {stage}: {e.GetBaseException().Message}", e);
    }

    private void Disable(ActivePlugin item)
    {
        var index = active.FindIndex(x => ReferenceEquals(x, item));
        {
            active.RemoveAt(index);
            metadata.RemoveAt(index);
        }

        try
        {
            item.Context.Hooks.Dispose();
        }
        catch (Exception e)
        {
            report($"Could not remove all hooks for '{item.Registration.Metadata.UniqueId}', please restart without this plugin.", e);
        }
    }

    public void Dispose()
    {
        while (active.Count > 0)
        {
            Disable(active[^1]);
        }
    }
}

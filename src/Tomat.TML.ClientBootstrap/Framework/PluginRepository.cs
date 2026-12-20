using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Tomat.TML.ClientBootstrap.Framework;

public sealed class PluginRepository(Action<string, Exception?> report) : IDisposable
{
    private sealed record Registration(LaunchPlugin Plugin, LaunchPluginMetadata Metadata);

    private sealed record ActivePlugin(Registration Registration, LaunchContext Context);

    private readonly Dictionary<string, Registration> plugins = new(StringComparer.OrdinalIgnoreCase);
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

    public void Load(LaunchContext context)
    {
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

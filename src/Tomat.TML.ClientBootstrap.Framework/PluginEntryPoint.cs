using System;
using System.Collections.Generic;

namespace Tomat.TML.ClientBootstrap.Framework;

[AttributeUsage(AttributeTargets.Assembly)]
public sealed class PluginEntryPointAttribute(Type type) : Attribute
{
    public Type Type { get; } = type ?? throw new ArgumentNullException(nameof(type));
}

public interface IPluginEntryPoint
{
    /// <summary>
    ///     Return additional DLL names to scan for <see cref="LaunchPlugin"/>
    ///     implementations.
    /// </summary>
    IEnumerable<string> SelectPlugins(PluginSelectionContext ctx);
}

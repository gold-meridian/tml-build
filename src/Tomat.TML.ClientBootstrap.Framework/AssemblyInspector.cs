using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Tomat.TML.ClientBootstrap.Framework;

/// <summary>
///     Allows for inspecting the declared members of an assembly without
///     performing any type loading or dependency resolution.
/// </summary>
public sealed class AssemblyInspector(PEReader image)
{
    public MetadataReader Reader => image.GetMetadataReader();

    public TypeDefinition? FindType(string fullName)
    {
        var reader = Reader;
        var dot = fullName.LastIndexOf('.');
        var ns = dot < 0 ? "" : fullName[..dot];
        var name = fullName[(dot + 1)..];
        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            if (!type.IsNested && reader.StringComparer.Equals(type.Name, name) && reader.StringComparer.Equals(type.Namespace, ns))
            {
                return type;
            }
        }

        return null;
    }

    public bool HasMethod(string type, string name)
    {
        var reader = Reader;
        return FindType(type)?.GetMethods().Any(h => reader.StringComparer.Equals(reader.GetMethodDefinition(h).Name, name)) == true;
    }

    public bool HasProperty(string type, string name)
    {
        var reader = Reader;
        return FindType(type)?.GetProperties().Any(h => reader.StringComparer.Equals(reader.GetPropertyDefinition(h).Name, name)) == true;
    }

    public bool HasField(string type, string name)
    {
        var reader = Reader;
        return FindType(type)?.GetFields().Any(h => reader.StringComparer.Equals(reader.GetFieldDefinition(h).Name, name)) == true;
    }
}

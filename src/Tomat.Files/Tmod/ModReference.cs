using System;

namespace Tomat.Files.Tmod;

public readonly record struct ModReference(string Mod, Version? Target)
{
    public override string ToString()
    {
        return Target is null ? Mod : Mod + '@' + Target;
    }

    public static ModReference Parse(string spec)
    {
        var split = spec.Split('@');
        var name = split[0].Trim();
        if (name.Length != 0)
        {
            if (split.Length == 1)
            {
                return new ModReference(name, null);
            }

            if (split.Length == 2 && Version.TryParse(split[1], out var version))
            {
                return new ModReference(name, version);
            }
        }

        throw new FormatException("Invalid mod reference: " + spec);
    }
}

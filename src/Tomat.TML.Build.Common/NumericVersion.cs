using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Tomat.TML.Build.Common;

internal sealed class NumericVersion(string text)
{
    private readonly int[] parts = ParseParts(text, prefix: false);

    private static int[] ParseParts(string text, bool prefix)
    {
        var components = text.Trim().Split('.');
        if (!prefix && components.Length < 2)
        {
            throw new FormatException($"Invalid version '{text}', expected at least two dot-separated parts");
        }

        var result = new int[components.Length];
        for (var i = 0; i < components.Length; i++)
        {
            if (!int.TryParse(components[i], NumberStyles.None, CultureInfo.InvariantCulture, out result[i]))
            {
                throw new FormatException($"Invalid version component '{components[i]}'. Expected a non-negative integer.");
            }
        }

        return result;
    }

    public override string ToString()
    {
        return string.Join(".", parts);
    }

    public int CompareTo(NumericVersion other)
    {
        // Unlike System.Version, treat missing components as equal to 0.
        for (var i = 0; i < Math.Max(parts.Length, other.parts.Length); i++)
        {
            var result = parts.ElementAtOrDefault(i).CompareTo(other.parts.ElementAtOrDefault(i));
            if (result != 0)
            {
                return result;
            }
        }

        return 0;
    }

    public bool MatchesTml(string constraint)
    {
        // Permit leading 'v' for tModLoader versions.
        return Matches(Regex.Replace(constraint, @"(^|[\[(,])\s*v(?=[0-9])", "$1"));
    }

    public bool Matches(string constraint)
    {
        constraint = constraint.Trim();
        if (constraint.Length == 0)
        {
            throw new FormatException("Specify a version, a wildcard or a version range");
        }

        if (constraint[0] is '[' or '(')
        {
            return IsInRange(constraint);
        }

        if (constraint == "*")
        {
            return true;
        }

        if (!constraint.EndsWith(".*", StringComparison.Ordinal))
        {
            return CompareTo(new NumericVersion(constraint)) == 0;
        }

        var prefix = ParseParts(constraint[..^2], prefix: true);
        for (var i = 0; i < prefix.Length; i++)
        {
            if (parts.ElementAtOrDefault(i) != prefix[i])
            {
                return false;
            }
        }

        return true;
    }

    private bool IsInRange(string range)
    {
        if (range.Length < 3 || range[^1] is not (']' or ')'))
        {
            throw new FormatException("Expected a closing bracket or parenthesis for the version range");
        }

        var bounds = range[1..^1].Split(',');
        var includeMin = range[0] == '[';
        var includeMax = range[^1] == ']';
        if (bounds.Length == 1 && includeMin && includeMax)
        {
            return CompareTo(new NumericVersion(bounds[0])) == 0;
        }

        if (bounds.Length != 2)
        {
            throw new FormatException("Specify two comma-separated version bounds or one exact version in brackets");
        }

        var min = string.IsNullOrWhiteSpace(bounds[0]) ? null : new NumericVersion(bounds[0]);
        var max = string.IsNullOrWhiteSpace(bounds[1]) ? null : new NumericVersion(bounds[1]);
        if ((min is null && max is null) || (min is null && includeMin) || (max is null && includeMax))
        {
            throw new FormatException("Use an open parenthesis for an unbounded end and specify at least one bound");
        }

        if (min is not null && max is not null)
        {
            var order = min.CompareTo(max);
            if (order > 0 || (order == 0 && !(includeMin && includeMax)))
            {
                throw new FormatException("The range is empty or its bounds are reversed");
            }
        }

        return (min is null || CompareTo(min) >= (includeMin ? 0 : 1))
            && (max is null || CompareTo(max) <= (includeMax ? 0 : -1));
    }
}

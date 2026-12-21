using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Tomat.TML.Build.Common.Assets.Effects;

public static class CPreprocessor
{
    private static readonly Regex include_regex = new(
        """
        ^\s*#\s*include\b(?:\s*"([^"]+)")?
        """,
        RegexOptions.Compiled
    );

    public static bool IsOutOfDate(string compilationUnitPath, string binaryPath, string baseIntermediateOutputPath = "obj")
    {
        using var cache = ShaderCache.Open(baseIntermediateOutputPath, binaryPath);
        return !ShaderCache.IsCurrent(cache, GetInputHash(compilationUnitPath), binaryPath);
    }

    internal static byte[]? GetInputHash(string compilationUnitPath)
    {
        var comparer = Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var visited = new HashSet<string>(comparer);

        using var sha = SHA256.Create();
        using var inputs = new MemoryStream();
        using var writer = new BinaryWriter(inputs);
        writer.Write(ShaderCompiler.OPTIONS);
        writer.Write(ShaderCompiler.FALLBACK_OPTIONS);

        if (!AppendFile(Path.GetFullPath(compilationUnitPath)))
        {
            return null;
        }

        writer.Flush();
        inputs.Position = 0;
        return sha.ComputeHash(inputs);

        bool AppendFile(string path)
        {
            if (!visited.Add(path))
            {
                return true;
            }

            if (!File.Exists(path))
            {
                return false;
            }

            var bytes = File.ReadAllBytes(path);
            writer.Write(path);
            writer.Write(sha.ComputeHash(bytes));

            using var reader = new StreamReader(new MemoryStream(bytes));
            while (reader.ReadLine() is { } line)
            {
                var match = include_regex.Match(line);
                if (!match.Success)
                {
                    continue;
                }

                if (!match.Groups[1].Success)
                {
                    return false;
                }

                var include = match.Groups[1].Value.Replace('\\', Path.DirectorySeparatorChar);
                if (!AppendFile(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, include))))
                {
                    return false;
                }
            }

            return true;
        }
    }
}

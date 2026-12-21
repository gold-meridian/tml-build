using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Tomat.TML.Build.Common.Utilities;

namespace Tomat.TML.Build.Common.Assets.Effects;

internal static class ShaderCache
{
    public static FileStream Open(string baseIntermediateOutputPath, string output)
    {
        var directory = Directory.CreateDirectory(Path.Combine(baseIntermediateOutputPath, "tml-build", "shaders"));
        var path = Path.GetFullPath(output);
        if (Path.DirectorySeparatorChar == '\\')
        {
            path = path.ToUpperInvariant();
        }

        using var sha = SHA256.Create();
        var key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(path))).Replace("-", "");
        return CacheFiles.OpenExclusive(Path.Combine(directory.FullName, key + ".cache"));
    }

    public static bool IsCurrent(Stream cache, byte[]? inputs, string output)
    {
        if (inputs is null || cache.Length != 2 * inputs.Length || !File.Exists(output))
        {
            return false;
        }

        using var reader = new BinaryReader(cache, Encoding.UTF8, leaveOpen: true);
        return inputs.SequenceEqual(reader.ReadBytes(inputs.Length))
            && HashFile(output).SequenceEqual(reader.ReadBytes(inputs.Length));
    }

    public static byte[] HashFile(string path)
    {
        using var sha = SHA256.Create();
        using var file = File.OpenRead(path);
        return sha.ComputeHash(file);
    }

    public static void Record(Stream cache, byte[] inputs, byte[] output)
    {
        cache.SetLength(0);
        cache.Write(inputs, 0, inputs.Length);
        cache.Write(output, 0, output.Length);
    }
}

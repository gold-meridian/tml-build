using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Tomat.Files.Tmod;
using Tomat.TML.Build.Common.Utilities;

namespace Tomat.TML.Build.MSBuild.Tasks;

/// <summary>
///     Package caching/hashing utilities for optimizing incremental builds.
/// </summary>
internal static class PackageFingerprint
{
    public static byte[] HashFile(string path)
    {
        using var sha = SHA256.Create();
        using var file = File.OpenRead(path);
        return sha.ComputeHash(file);
    }

    public static byte[] HashData(byte[] data)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(data);
    }

    public static string Inputs(string name, (string Source, string Target)[] paths, byte[][] hashes)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        writer.Write(typeof(PackageModTask).Module.ModuleVersionId.ToByteArray());
        writer.Write(typeof(TmodFile).Module.ModuleVersionId.ToByteArray());
        writer.Write(name);

        for (var i = 0; i < paths.Length; i++)
        {
            writer.Write(paths[i].Target);
            writer.Write(hashes[i]);
        }

        writer.Flush();
        return Convert.ToBase64String(HashData(stream.ToArray()));
    }

    public static string Metadata(byte[] info, byte[] assembly, byte[]? symbols)
    {
        return Convert.ToBase64String(HashData(info))
             + Convert.ToBase64String(HashData(assembly))
             + (symbols is null ? "" : Convert.ToBase64String(HashData(symbols)));
    }

    public static bool TryReuse(string stamp, string output, string inputs, string metadata, TmodFile mod, int count, out bool unchanged)
    {
        try
        {
            return ReadCache(stamp, output, inputs, metadata, mod, count, out unchanged);
        }
        catch
        {
            unchanged = false;
            return false;
        }
    }

    private static bool ReadCache(string stamp, string output, string inputs, string metadata, TmodFile mod, int count, out bool unchanged)
    {
        unchanged = false;
        if (new FileInfo(stamp).Length > 512)
        {
            return false;
        }

        var record = File.ReadAllLines(stamp);
        if (record.Length != 3 || record[0] != inputs)
        {
            return false;
        }

        using var file = new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var sha = SHA256.Create();
        if (record[2] != Convert.ToBase64String(sha.ComputeHash(file)))
        {
            return false;
        }

        unchanged = record[1] == metadata;
        file.Position = 0;
        return unchanged || mod.TryImportResources(file, count);
    }

    public static void Record(string stamp, byte[] digest, string inputs, string metadata)
    {
        var record = (string[])[inputs, metadata, Convert.ToBase64String(digest)];
        {
            CacheFiles.Publish(stamp, x => File.WriteAllLines(x, record));
        }
    }
}

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;

namespace Tomat.Files.Tmod;

public sealed class TmodFile(
    string path,
    string name,
    Version version,
    Version modLoaderVersion
)
{
    private const uint min_compress_size = 1 << 10; //1KB
    private const float compression_tradeoff = 0.9f;

    private readonly ConcurrentBag<FileEntry> files = [];

    public Version ModLoaderVersion { get; } = modLoaderVersion;

    public string Name { get; } = name;

    public Version Version { get; } = version;

    private static string Sanitize(string path)
    {
        return path.Replace('\\', '/');
    }

    public void AddFile(string fileName, byte[] data)
    {
        fileName = Sanitize(fileName);
        var size = data.Length;

        if (size > min_compress_size && ShouldCompress(fileName))
        {
            using var ms = new MemoryStream(data.Length);
            using (var ds = new DeflateStream(ms, CompressionMode.Compress))
            {
                ds.Write(data, 0, data.Length);
            }

            var compressed = ms.ToArray();
            if (compressed.Length < size * compression_tradeoff)
            {
                data = compressed;
            }
        }

        files.Add(new FileEntry(fileName, -1, size, data.Length, data));
    }

    public byte[]? Save(HashAlgorithm? checksum)
    {
        var destination = Path.GetFullPath(path);
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        }

        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var digest = WriteArchive(temp, checksum);

            if (File.Exists(destination))
            {
                File.Replace(temp, destination, null);
            }
            else
            {
                File.Move(temp, destination);
            }

            return digest;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    private byte[]? WriteArchive(string temp, HashAlgorithm? checksum)
    {
        var entries = files.OrderBy(x => x.Name, StringComparer.Ordinal).ToArray();
        for (var i = 1; i < entries.Length; i++)
        {
            if (entries[i - 1].Name == entries[i].Name)
            {
                throw new InvalidDataException($"Duplicate file entries found: '{entries[i].Name}'");
            }
        }

        using var fileStream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var writer = new BinaryWriter(fileStream);

        writer.Write([.. "TMOD"u8]);
        writer.Write(ModLoaderVersion.ToString());

        var hashPos = (int)fileStream.Position;
        writer.Write(new byte[20 + 256 + 4]);

        var dataPos = (int)fileStream.Position;
        writer.Write(Name);
        writer.Write(Version.ToString());

        writer.Write(entries.Length);

        foreach (var f in entries)
        {
            Debug.Assert(f.CachedBytes is not null);

            if (f.CompressedLength != f.CachedBytes?.Length)
            {
                throw new Exception($"CompressedLength ({f.CompressedLength}) != cachedBytes.Length ({f.CachedBytes?.Length}): {f.Name}");
            }

            writer.Write(f.Name);
            writer.Write(f.Length);
            writer.Write(f.CompressedLength);
        }

        var offset = (int)fileStream.Position;
        foreach (var f in entries)
        {
            Debug.Assert(f.CachedBytes is not null);

            writer.Write(f.CachedBytes ?? throw new IOException("Cannot write null bytes"));

            f.Offset = offset;
            offset += f.CompressedLength;
        }

        fileStream.Position = dataPos;
        using var sha1 = SHA1.Create();
        var hash = sha1.ComputeHash(fileStream);

        fileStream.Position = hashPos;
        writer.Write(hash);

        fileStream.Seek(256, SeekOrigin.Current);

        writer.Write((int)(fileStream.Length - dataPos));
        fileStream.Position = 0;
        return checksum?.ComputeHash(fileStream);
    }

    private static bool ShouldCompress(string fileName)
    {
        return !fileName.EndsWith(".png") &&
               !fileName.EndsWith(".mp3") &&
               !fileName.EndsWith(".ogg");
    }
}

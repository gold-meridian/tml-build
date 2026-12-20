using System;
using System.IO;
using System.Reflection.PortableExecutable;
using Microsoft.Build.Framework;

namespace Tomat.TML.Build.MSBuild.Tasks;

/// <summary>
///     Krafs.Publicizer can fail to publicize an assembly but still commit an
///     invalid file to the cache.  This attempts to fix that.
/// </summary>
public sealed class RepairPublicizerCacheTask : BaseTask
{
    [Required]
    public required string CacheDirectory { get; set; }

    protected override bool Run()
    {
        if (!Directory.Exists(CacheDirectory))
        {
            return true;
        }

        foreach (var directory in Directory.EnumerateDirectories(CacheDirectory))
        {
            var name = Path.GetFileNameWithoutExtension(directory);
            var path = Path.Combine(directory, name + ".dll");

            // Should match all legal cache names?
            if (name.Length == 0
             || !Guid.TryParseExact(Path.GetExtension(directory).TrimStart('.'), "N", out _)
             || !File.Exists(path))
            {
                continue;
            }

            try
            {
                using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (file.Length == 0 || !HasMetadata(file))
                {
                    File.Delete(path);
                    Log.LogMessage(MessageImportance.High, "Removed broken Publicizer cache item: '{0}'", path);
                }
            }
            catch
            {
                // ignore
            }
        }

        return true;
    }

    private static bool HasMetadata(Stream file)
    {
        try
        {
            using var reader = new PEReader(file, PEStreamOptions.LeaveOpen);
            return reader.HasMetadata && reader.PEHeaders.MetadataStartOffset + (long)reader.PEHeaders.MetadataSize <= file.Length;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }
}

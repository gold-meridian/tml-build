using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Tomat.TML.Build.Common.Utilities;

internal static class CacheFiles
{
    public static FileStream Acquire(string path)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (IsSharingViolation(ex) && elapsed.Elapsed < TimeSpan.FromMinutes(5))
            {
                Thread.Sleep(100);
            }
        }
    }

    private static bool IsSharingViolation(IOException ex)
    {
        return RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? (ex.HResult & 0xFFFF) is 32 or 33
            : ex.HResult is 11 or 35;
    }

    public static void Publish(string path, Action<string> write)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            write(temp);
            if (File.Exists(path))
            {
                File.Replace(temp, path, null);
            }
            else
            {
                File.Move(temp, path);
            }
        }
        finally
        {
            File.Delete(temp);
        }
    }
}

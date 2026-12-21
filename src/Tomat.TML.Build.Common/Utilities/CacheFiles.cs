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
        return OpenExclusive(path + ".lock");
    }

    public static FileStream OpenExclusive(string path)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (IsSharingViolation(ex) && elapsed.Elapsed < TimeSpan.FromMinutes(5))
            {
                Thread.Sleep(elapsed.ElapsedMilliseconds < 100 ? 10 : 100);
            }
        }
    }

    private static bool IsSharingViolation(IOException ex)
    {
        return RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? (ex.HResult & 0xFFFF) is 32 or 33
            : ex.HResult is 11 or 35;
    }

    public static void Publish(string path, Action<string> write, bool sharedReaders = false)
    {
        PublishIfSuccessful(
            path,
            x =>
            {
                write(x);
                return true;
            },
            sharedReaders
        );
    }

    public static void PublishIfSuccessful(string path, Func<string, bool> write, bool sharedReaders = false)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            if (!write(temp))
            {
                return;
            }

            if (sharedReaders && WindowsFileLinks.TryPublish(temp, path))
            {
                return;
            }

            if (File.Exists(path))
            {
                // Keep readable for MSBuild.
                var elapsed = Stopwatch.StartNew();
                while (true)
                {
                    try
                    {
                        File.Replace(temp, path, null);
                        break;
                    }
                    catch (IOException ex) when (IsSharingViolation(ex) && elapsed.Elapsed < TimeSpan.FromSeconds(5))
                    {
                        Thread.Sleep(25);
                    }
                }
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

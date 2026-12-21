using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Tomat.TML.Build.Common.Utilities;

internal static class WindowsFileLinks
{
    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public nint Status;
        public nint Information;
    }

    [DllImport("ntdll.dll")]
    private static extern uint NtSetInformationFile(SafeFileHandle file, out IoStatusBlock status, byte[] info, int length, int informationClass);

    // Bypass sharing violations from File.Replace/File.Move.
    public static bool TryPublish(string source, string destination)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return false;
        }

        var path = Path.GetFullPath(destination);
        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return false;
        }

        var name = @"\??\" + path;
        var length = Encoding.Unicode.GetByteCount(name);
        var offset = 2 * IntPtr.Size;
        var info = new byte[offset + sizeof(int) + length];
        {
            info[0] = 1;
        }
        BitConverter.GetBytes(length).CopyTo(info, offset);
        Encoding.Unicode.GetBytes(name, 0, name.Length, info, offset + sizeof(int));

        using var file = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            const int file_link_information = 11;
            const uint access_denied = 0xC0000022;
            const uint sharing_violation = 0xC0000043;
            var status = NtSetInformationFile(file.SafeFileHandle, out _, info, info.Length, file_link_information);
            if (status == 0)
            {
                return true;
            }

            if (status is not (access_denied or sharing_violation))
            {
                return false;
            }

            if (elapsed.Elapsed >= TimeSpan.FromSeconds(5))
            {
                throw new IOException($"Could not publish '{destination}' (NTSTATUS 0x{status:X8})");
            }

            Thread.Sleep(25);
        }
    }
}

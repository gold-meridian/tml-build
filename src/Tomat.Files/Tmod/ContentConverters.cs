using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace Tomat.Files.Tmod;

public static class ContentConverters
{
    private const int rawimg_version = 1;

    private static readonly HashSet<string> keep_as_png = ["icon.png", "icon_small.png"];

    public static bool Convert(ref string resourceName, FileStream src, MemoryStream dst)
    {
        if (!ShouldConvertToRaw(resourceName))
        {
            if (keep_as_png.Contains(resourceName))
            {
                src.Position = 0;
            }

            return false;
        }

        var raw = ToRaw(src, resourceName);
        {
            dst.Write(raw, 0, raw.Length);
            resourceName = Path.ChangeExtension(resourceName, "rawimg");
        }
        return true;
    }

    private static bool ShouldConvertToRaw(string path)
    {
        return path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && !keep_as_png.Contains(path);
    }

    public static string GetResourceName(string path)
    {
        return ShouldConvertToRaw(path) ? Path.ChangeExtension(path, "rawimg") : path;
    }

    public static byte[] ConvertResource(ref string resourceName, byte[] data)
    {
        if (!ShouldConvertToRaw(resourceName))
        {
            return data;
        }

        using var stream = new MemoryStream(data, writable: false);
        var raw = ToRaw(stream, resourceName);
        {
            resourceName = Path.ChangeExtension(resourceName, "rawimg");
        }
        return raw;
    }

    private static byte[] ToRaw(Stream src, string resourceName)
    {
        var start = src.Position;
        if (Image.DetectFormat(src) is not PngFormat)
        {
            throw new InvalidDataException($"Expected PNG data for '{resourceName}'.");
        }

        src.Position = start;
        using var image = Image.Load<Rgba32>(src, new PngDecoder());
        var raw = new byte[12 + image.Width * image.Height * 4];
        {
            BinaryPrimitives.WriteInt32LittleEndian(raw, rawimg_version);
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(4), image.Width);
            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(8), image.Height);
            image.CopyPixelDataTo(raw.AsSpan(12));
        }

        for (var i = 12; i < raw.Length; i += 4)
        {
            if (raw[i + 3] == 0)
            {
                raw[i] = raw[i + 1] = raw[i + 2] = 0;
            }
        }

        return raw;
    }
}

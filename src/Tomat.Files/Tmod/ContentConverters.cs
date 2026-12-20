using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Tomat.Files.Tmod;

public static class ContentConverters
{
    private const int rawimg_version = 1;

    private static readonly HashSet<string> keep_as_png = ["icon.png", "icon_small.png"];

    public static bool Convert(ref string resourceName, FileStream src, MemoryStream dst)
    {
        switch (Path.GetExtension(resourceName).ToLowerInvariant())
        {
            case ".png":
                if (!keep_as_png.Contains(resourceName))
                {
                    var raw = ToRaw(src);
                    {
                        dst.Write(raw, 0, raw.Length);
                    }
                    resourceName = Path.ChangeExtension(resourceName, "rawimg");
                    return true;
                }

                src.Position = 0;
                return false;

            default:
                return false;
        }
    }

    public static byte[] ConvertResource(ref string resourceName, byte[] data)
    {
        if (!resourceName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || keep_as_png.Contains(resourceName))
        {
            return data;
        }

        using var stream = new MemoryStream(data, writable: false);
        resourceName = Path.ChangeExtension(resourceName, "rawimg");
        return ToRaw(stream);
    }

    private static byte[] ToRaw(Stream src)
    {
        using var image = Image.Load<Rgba32>(src);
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

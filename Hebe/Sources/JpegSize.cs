using System.Buffers.Binary;

namespace Hebe.Sources;

/// <summary>Reads a JPEG's size from its frame header without decoding it, so nothing else is ever handed to a decoder.</summary>
public static class JpegSize
{
    /// <summary>Null for anything that isn't a JPEG, or ends before its size.</summary>
    public static (int Width, int Height)? Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3 || data[0] != 0xFF || data[1] != 0xD8) return null;
        int at = 2;
        while (at + 4 <= data.Length && data[at] == 0xFF)
        {
            byte marker = data[at + 1];
            if (marker == 0xFF) { at++; continue; }   // padding
            if (marker is 0x00 or 0x01 or (>= 0xD0 and <= 0xDA)) return null;   // pixels, or the end, before any size
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
            if (length < 2 || at + 2 + length > data.Length) return null;
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                if (length < 8) return null;
                return (BinaryPrimitives.ReadUInt16BigEndian(data[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(at + 5)..]));
            }
            at += 2 + length;
        }
        return null;
    }
}

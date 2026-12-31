using System.Buffers.Binary;

namespace IPhoneManager.Core;

/// <summary>MOV/MP4의 moov/mvhd에서 재생 시간을 읽는다.</summary>
public static class MovieLength
{
    public static double? TryRead(string path)
    {
        try
        {
            using var s = File.OpenRead(path);
            return FindAtom(s, "moov", s.Length) is { } moov && FindAtom(s, "mvhd", moov) is { } ? ReadMvhd(s) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // 찾으면 스트림을 내용의 시작에 두고 끝 위치를 돌려준다.
    private static long? FindAtom(Stream s, string type, long end)
    {
        Span<byte> h = stackalloc byte[8];
        while (s.Position + 8 <= end)
        {
            var start = s.Position;
            s.ReadExactly(h);
            long size = BinaryPrimitives.ReadUInt32BigEndian(h);
            var found = System.Text.Encoding.ASCII.GetString(h[4..]) == type;
            if (size == 1)
            {
                s.ReadExactly(h);
                size = BinaryPrimitives.ReadInt64BigEndian(h);
            }
            else if (size == 0) size = end - start;
            if (size < s.Position - start || size > end - start) return null;
            if (found) return start + size;
            s.Position = start + size;
        }
        return null;
    }

    private static double? ReadMvhd(Stream s)
    {
        Span<byte> b = stackalloc byte[32];
        s.ReadExactly(b[..4]);
        var v1 = b[0] == 1;
        s.ReadExactly(b[..(v1 ? 28 : 16)]);
        var scale = BinaryPrimitives.ReadUInt32BigEndian(b[(v1 ? 16 : 8)..]);
        double duration = v1 ? BinaryPrimitives.ReadUInt64BigEndian(b[20..]) : BinaryPrimitives.ReadUInt32BigEndian(b[12..]);
        return scale == 0 ? null : duration / scale;
    }
}

using ImageMagick;

namespace IPhoneManager.Core;

public static class JpegCopy
{
    public static bool Applies(MediaFile f) => f.Extension is ".heic" or ".heif";

    public static void Create(string source, string target)
    {
        using var image = new MagickImage(source);
        // 색 정보와 촬영 정보는 그대로 두고, 회전은 픽셀에 반영한다.
        image.AutoOrient();
        image.Quality = 92;
        image.Write(target, MagickFormat.Jpeg);
    }
}

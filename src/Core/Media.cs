namespace IPhoneManager.Core;

public enum FileKind { Photo, Raw, Video, Sidecar }
public enum ItemKind { Photo, Video, LivePhoto }

/// <summary>아이폰 안의 파일 하나.</summary>
public sealed record MediaFile(string Path, long Size, DateTime? TakenAt)
{
    public string Name => Path[(Path.LastIndexOf('\\') + 1)..];
    public string Folder => Path[..Math.Max(0, Path.LastIndexOf('\\'))];
    public string Stem => System.IO.Path.GetFileNameWithoutExtension(Name);
    public string Extension => System.IO.Path.GetExtension(Name).ToLowerInvariant();

    public FileKind Kind => Extension switch
    {
        ".mov" or ".mp4" or ".m4v" or ".avi" or ".3gp" => FileKind.Video,
        ".dng" => FileKind.Raw,
        ".aae" => FileKind.Sidecar,
        // 모르는 형식도 빠뜨리지 않도록 사진으로 취급한다.
        _ => FileKind.Photo,
    };
}

/// <summary>화면의 한 칸. 라이브 포토나 편집본처럼 함께 움직이는 파일들의 묶음.</summary>
public sealed record MediaItem(MediaFile Primary, IReadOnlyList<MediaFile> Files, ItemKind Kind)
{
    public DateTime? TakenAt => Primary.TakenAt;
    public long Size => Files.Sum(f => f.Size);
}

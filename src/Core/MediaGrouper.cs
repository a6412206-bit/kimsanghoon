using System.Text.RegularExpressions;

namespace IPhoneManager.Core;

public static partial class MediaGrouper
{
    // 편집본은 IMG_E0001, 편집 정보는 IMG_O0001 형태다.
    [GeneratedRegex(@"^(IMG_)[EO](\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex EditedName();

    private static string BaseStem(MediaFile f) => EditedName().Replace(f.Stem, "$1$2").ToUpperInvariant();
    private static bool IsEdited(MediaFile f) => EditedName().IsMatch(f.Stem);

    public static List<MediaItem> Group(IEnumerable<MediaFile> files)
    {
        var items = new List<MediaItem>();
        foreach (var g in files.GroupBy(f => (f.Folder.ToUpperInvariant(), BaseStem(f))))
        {
            // 원본 사진이 앞에 오도록 정렬한다. RAW는 같은 이름의 일반 사진에 딸린다.
            var photos = g.Where(f => f.Kind is FileKind.Photo or FileKind.Raw)
                .OrderBy(IsEdited).ThenBy(f => f.Kind == FileKind.Raw)
                .ThenBy(f => f.Extension switch { ".heic" => 0, ".jpg" => 1, ".jpeg" => 1, _ => 2 })
                .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var videos = g.Where(f => f.Kind == FileKind.Video).OrderBy(IsEdited)
                .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var sidecars = g.Where(f => f.Kind == FileKind.Sidecar).ToList();

            if (photos.Count > 0)
            {
                var primary = photos[0];
                // 이름만 같고 형식이 다른 일반 사진은 별개의 사진이므로 따로 보여준다.
                var separate = photos.Skip(1).Where(f => f.Kind == FileKind.Photo && !IsEdited(f) && !IsEdited(primary)).ToList();
                List<MediaFile> members = [primary, .. photos.Skip(1).Except(separate), .. videos, .. sidecars];
                items.Add(new(primary, members, videos.Count > 0 ? ItemKind.LivePhoto : ItemKind.Photo));
                items.AddRange(separate.Select(f => new MediaItem(f, [f], ItemKind.Photo)));
            }
            else if (videos.Count > 0)
            {
                items.Add(new(videos[0], [.. videos, .. sidecars], ItemKind.Video));
            }
        }
        return items;
    }
}

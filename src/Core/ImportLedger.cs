using System.Text.Json;

namespace IPhoneManager.Core;

public sealed record SavedFile(string PhoneId, string PhonePath, long Size, DateTime? TakenAt,
    string PcPath, string? JpegPath = null, double? VideoSeconds = null);

/// <summary>무엇을 어디에 저장했는지의 기록. 한 줄씩 덧붙여서 중간에 꺼져도 앞의 기록이 남는다.</summary>
public sealed class ImportLedger
{
    private readonly string _path;
    private readonly Dictionary<string, SavedFile> _entries = [];
    private readonly Lock _lock = new();

    public ImportLedger(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (!File.Exists(path)) return;
        foreach (var line in File.ReadLines(path))
        {
            try
            {
                if (JsonSerializer.Deserialize<SavedFile>(line) is { PhoneId: not null, PhonePath: not null, PcPath: not null } e)
                    _entries[Key(e.PhoneId, e.PhonePath, e.Size, e.TakenAt)] = e;
            }
            catch (JsonException) { /* 쓰다 만 줄은 건너뛴다. 해당 파일은 새 항목으로 다시 보인다. */ }
        }
        // 마지막 줄이 쓰다 만 상태면 다음 기록이 그 줄에 붙지 않게 한다.
        using var s = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        if (s.Length == 0) return;
        s.Seek(-1, SeekOrigin.End);
        if (s.ReadByte() != '\n') s.WriteByte((byte)'\n');
    }

    // iOS가 폴더 이름을 바꿀 수 있어서, 촬영 시각이 있으면 폴더는 비교에 쓰지 않는다.
    private static string Key(string phoneId, string phonePath, long size, DateTime? takenAt) =>
        takenAt is { } t
            ? $"{phoneId}|{phonePath[(phonePath.LastIndexOf('\\') + 1)..]}|{size}|{t:yyyyMMddHHmmss}"
            : $"{phoneId}|{phonePath}|{size}|-";

    public void Add(SavedFile entry)
    {
        lock (_lock)
        {
            using var s = new FileStream(_path, FileMode.Append, FileAccess.Write);
            s.Write(JsonSerializer.SerializeToUtf8Bytes(entry));
            s.WriteByte((byte)'\n');
            s.Flush(flushToDisk: true);
            _entries[Key(entry.PhoneId, entry.PhonePath, entry.Size, entry.TakenAt)] = entry;
        }
    }

    /// <summary>기록이 있고, PC의 파일이 지금도 같은 크기로 있을 때만 돌려준다.</summary>
    public SavedFile? Find(string phoneId, MediaFile file)
    {
        SavedFile? e;
        lock (_lock) _entries.TryGetValue(Key(phoneId, file.Path, file.Size, file.TakenAt), out e);
        if (e is null) return null;
        var info = new FileInfo(e.PcPath);
        return info.Exists && info.Length == file.Size ? e : null;
    }

    public bool IsSaved(string phoneId, MediaItem item) => item.Files.All(f => Find(phoneId, f) is not null);
}

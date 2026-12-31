namespace IPhoneManager.Core;

/// <summary>아이폰 없이 시험하거나 화면을 볼 때 쓰는 가상 아이폰.</summary>
public sealed class SimulatedPhone(string id = "sim", string name = "시험용 iPhone") : IPhone
{
    private readonly Dictionary<string, (MediaFile File, Func<byte[]> Content)> _files = [];

    public string Id { get; } = id;
    public string Name { get; } = name;
    public Func<MediaFile, byte[]?>? Thumbnail { get; set; }
    public bool Locked { get; set; }
    /// <summary>모두 합쳐 이만큼 보낸 뒤 케이블이 뽑힌다.</summary>
    public long? DisconnectAfterBytes { get; set; }
    public Action? Disconnected { get; set; }
    public HashSet<string> Unreadable { get; } = [];
    /// <summary>한 번 읽을 때마다 기다리는 시간. 화면에서 진행률을 볼 때 쓴다.</summary>
    public TimeSpan ReadDelay { get; set; }

    public MediaFile Add(string path, byte[] content, DateTime? takenAt, long? reportedSize = null)
    {
        var f = new MediaFile(path, reportedSize ?? content.Length, takenAt);
        _files[path] = (f, () => content);
        return f;
    }

    public MediaFile AddBlank(string path, int size, DateTime? takenAt)
    {
        var f = new MediaFile(path, size, takenAt);
        _files[path] = (f, () => new byte[size]);
        return f;
    }

    public IReadOnlyList<MediaFile> ListFiles(IProgress<int>? found, CancellationToken ct)
    {
        if (Locked) throw new PhoneNotReadyException();
        found?.Report(_files.Count);
        return [.. _files.Values.Select(v => v.File)];
    }

    public Stream OpenRead(MediaFile file) =>
        Unreadable.Contains(file.Name) ? throw new PhoneReadException("읽을 수 없습니다.") : new CableStream(this, _files[file.Path].Content());

    public byte[]? ReadThumbnail(MediaFile file) => Thumbnail?.Invoke(file);
    public void Dispose() { }

    private sealed class CableStream(SimulatedPhone phone, byte[] data) : MemoryStream(data)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (phone.ReadDelay > TimeSpan.Zero) Thread.Sleep(phone.ReadDelay);
            if (phone.DisconnectAfterBytes is { } left)
            {
                if (left <= 0)
                {
                    phone.Disconnected?.Invoke();
                    throw new PhoneDisconnectedException();
                }
                count = (int)Math.Min(count, left);
            }
            var n = base.Read(buffer, offset, count);
            phone.DisconnectAfterBytes -= n;
            return n;
        }
    }
}

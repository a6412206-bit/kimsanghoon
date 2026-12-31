using System.IO;
using IPhoneManager.Core;
using MediaDevices;

namespace IPhoneManager.App;

/// <summary>윈도우 기본 연결(WPD)로 아이폰을 찾는다.</summary>
public sealed class WpdPhoneFinder : IPhoneFinder
{
    public IReadOnlyList<PhoneInfo> Find()
    {
        var result = new List<PhoneInfo>();
        // MediaDevice는 하나마다 스레드를 만들므로 반드시 정리해야 한다.
        foreach (var d in MediaDeviceManager.Instance.GetDevices() ?? [])
            using (d)
                if (IsApple(d)) result.Add(new(d.DeviceId, NameOf(d)));
        return result;
    }

    public IPhone Connect(PhoneInfo phone)
    {
        MediaDevice? match = null;
        foreach (var d in MediaDeviceManager.Instance.GetDevices() ?? [])
        {
            if (match is null && d.DeviceId == phone.DeviceId) match = d;
            else d.Dispose();
        }
        if (match is null) throw new PhoneDisconnectedException();
        try
        {
            match.Connect(MediaDeviceAccess.GenericRead);
            return new WpdPhone(match, NameOf(match), () => Find().Any(p => p.DeviceId == phone.DeviceId));
        }
        catch (Exception e)
        {
            match.Dispose();
            throw Find().Any(p => p.DeviceId == phone.DeviceId) ? new PhoneNotReadyException() : new PhoneDisconnectedException(e);
        }
    }

    private static bool IsApple(MediaDevice d) =>
        d.DeviceId.Contains("vid_05ac", StringComparison.OrdinalIgnoreCase) ||
        (d.Manufacturer ?? "").Contains("Apple", StringComparison.OrdinalIgnoreCase);

    private static string NameOf(MediaDevice d) =>
        !string.IsNullOrWhiteSpace(d.FriendlyName) ? d.FriendlyName : !string.IsNullOrWhiteSpace(d.Description) ? d.Description : "iPhone";
}

public sealed class WpdPhone(MediaDevice device, string name, Func<bool> stillThere) : IPhone
{
    private Dictionary<string, MediaFileInfo> _infos = [];

    public string Id { get; } = string.IsNullOrWhiteSpace(device.SerialNumber) ? device.DeviceId : device.SerialNumber;
    public string Name => name;

    public IReadOnlyList<MediaFile> ListFiles(IProgress<int>? found, CancellationToken ct)
    {
        var files = new List<MediaFile>();
        var infos = new Dictionary<string, MediaFileInfo>(StringComparer.OrdinalIgnoreCase);
        var folders = 0;
        try
        {
            var queue = new Queue<MediaDirectoryInfo>(device.GetRootDirectory().EnumerateDirectories());
            while (queue.TryDequeue(out var dir))
            {
                foreach (var entry in dir.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry is MediaDirectoryInfo sub) { folders++; queue.Enqueue(sub); }
                    else if (entry is MediaFileInfo f && infos.TryAdd(f.FullName, f))
                    {
                        files.Add(new(f.FullName, (long)f.Length, f.DateAuthored ?? f.CreationTime ?? f.LastWriteTime));
                        if (files.Count % 50 == 0) found?.Report(files.Count);
                    }
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw stillThere() ? new PhoneNotReadyException() : new PhoneDisconnectedException(e);
        }
        // 라이브러리는 목록을 읽다가 난 오류를 숨긴다. 도중에 뽑혔다면 이 목록은 믿을 수 없다.
        if (!stillThere()) throw new PhoneDisconnectedException();
        if (files.Count == 0 && folders == 0) throw new PhoneNotReadyException();
        _infos = infos;
        return files;
    }

    public Stream OpenRead(MediaFile file) => Guard(() => new GuardedStream(Info(file).OpenRead(), this));

    public byte[]? ReadThumbnail(MediaFile file)
    {
        try
        {
            using var s = Info(file).OpenThumbnail();
            using var m = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int n;
            while ((n = s.Read(buffer, 0, buffer.Length)) > 0) m.Write(buffer, 0, n);
            return m.ToArray();
        }
        catch (Exception) { return null; /* 미리보기가 없어도 가져오기에는 문제가 없다. */ }
    }

    private MediaFileInfo Info(MediaFile f) =>
        _infos.TryGetValue(f.Path, out var i) ? i : throw new PhoneReadException("아이폰에서 파일을 찾을 수 없습니다.");

    private T Guard<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception e) when (e is not PhoneReadException)
        {
            throw stillThere() ? new PhoneReadException("아이폰에서 읽지 못했습니다. 잠금을 풀고 다시 시도해 주세요.", e) : new PhoneDisconnectedException(e);
        }
    }

    public void Dispose()
    {
        try { device.Disconnect(); } catch (Exception) { /* 이미 뽑힌 상태 */ }
        device.Dispose();
    }

    private sealed class GuardedStream(Stream inner, WpdPhone phone) : Stream
    {
        // 라이브러리 스트림은 offset이 0일 때 가장 단순하게 동작한다.
        public override int Read(byte[] buffer, int offset, int count) => phone.Guard(() => inner.Read(buffer, offset, count));
        protected override void Dispose(bool disposing)
        {
            if (disposing) try { inner.Dispose(); } catch (Exception) { /* 연결이 끊긴 스트림 */ }
            base.Dispose(disposing);
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

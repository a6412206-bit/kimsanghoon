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
        // 삭제하려면 쓰기 권한이 필요하다. 거부하는 기기는 읽기 전용으로 열어 가져오기라도 되게 한다.
        try { return Open(phone, MediaDeviceAccess.Default); }
        catch (PhoneNotReadyException) { return Open(phone, MediaDeviceAccess.GenericRead); }
    }

    private WpdPhone Open(PhoneInfo phone, MediaDeviceAccess access)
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
            match.Connect(access);
            return new WpdPhone(match, NameOf(match), () => Find().Any(p => p.DeviceId == phone.DeviceId));
        }
        catch (Exception e)
        {
            match.Dispose();
            throw Find().Any(p => p.DeviceId == phone.DeviceId) ? new PhoneNotReadyException(e) : new PhoneDisconnectedException(e);
        }
    }

    public string MissingHint() => UsbDevices.AppleMobile().Count > 0
        ? "윈도우가 아이폰을 찾았지만 사진 연결이 아직 준비되지 않았습니다.\n아이폰의 잠금을 풀고, '신뢰' 또는 '허용'을 묻는 창이 나오면 눌러 주세요. 그래도 안 되면 케이블을 뺐다가 다시 꽂아 주세요."
        : "케이블로 연결하고 아이폰의 잠금을 풀어 주세요. 자동으로 불러옵니다.\n이미 꽂았다면 충전만 되는 케이블일 수 있습니다. 다른 케이블이나 컴퓨터의 다른 USB 단자로 바꿔 보세요.";

    public string Diagnose()
    {
        var lines = new List<string> { $"버전 {typeof(WpdPhoneFinder).Assembly.GetName().Version}, {Environment.OSVersion}" };
        try
        {
            var usb = UsbDevices.AppleMobile();
            lines.Add($"USB로 보이는 아이폰·아이패드: {usb.Count}개 {string.Join(", ", usb)}");
        }
        catch (Exception e) { lines.Add("USB 확인 실패: " + e.Message); }
        try
        {
            var count = 0;
            foreach (var d in MediaDeviceManager.Instance.GetDevices() ?? [])
                using (d)
                {
                    count++;
                    lines.Add($"휴대용 기기 {count}: 이름 '{d.FriendlyName}', 설명 '{d.Description}', 제조사 '{d.Manufacturer}', {UsbDevices.Model(d.DeviceId)}, 아이폰으로 판단: {(IsApple(d) ? "예" : "아니요")}");
                }
            if (count == 0) lines.Add("휴대용 기기: 없음");
        }
        catch (Exception e) { lines.Add("휴대용 기기 확인 실패: " + e.GetBaseException().Message); }
        return string.Join("\n", lines);
    }

    private static bool IsApple(MediaDevice d) =>
        d.DeviceId.Contains("vid_05ac", StringComparison.OrdinalIgnoreCase) ||
        new[] { d.Manufacturer, d.Description, d.FriendlyName }.Any(t =>
            t is not null && (t.Contains("Apple", StringComparison.OrdinalIgnoreCase) || t.Contains("iPhone", StringComparison.OrdinalIgnoreCase)));

    private static string NameOf(MediaDevice d) =>
        !string.IsNullOrWhiteSpace(d.FriendlyName) ? d.FriendlyName : !string.IsNullOrWhiteSpace(d.Description) ? d.Description : "iPhone";
}

public sealed class WpdPhone(MediaDevice device, string name, Func<bool> stillThere) : IPhone
{
    private Dictionary<string, (MediaFileInfo File, MediaDirectoryInfo Folder)> _infos = [];
    private Dictionary<string, MediaDirectoryInfo> _parents = [];

    public string Id { get; } = string.IsNullOrWhiteSpace(device.SerialNumber) ? device.DeviceId : device.SerialNumber;
    public string Name => name;

    public IReadOnlyList<MediaFile> ListFiles(IProgress<int>? found, CancellationToken ct)
    {
        var files = new List<MediaFile>();
        var infos = new Dictionary<string, (MediaFileInfo, MediaDirectoryInfo)>(StringComparer.OrdinalIgnoreCase);
        var parents = new Dictionary<string, MediaDirectoryInfo>();
        try
        {
            var queue = new Queue<MediaDirectoryInfo>(device.GetRootDirectory().EnumerateDirectories());
            while (queue.TryDequeue(out var dir))
            {
                foreach (var entry in dir.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if (entry is MediaDirectoryInfo sub) { parents[sub.Id] = dir; queue.Enqueue(sub); }
                    else if (entry is MediaFileInfo f && infos.TryAdd(f.FullName, (f, dir)))
                    {
                        files.Add(new(f.FullName, (long)f.Length, f.DateAuthored ?? f.CreationTime ?? f.LastWriteTime));
                        if (files.Count % 50 == 0) found?.Report(files.Count);
                    }
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw stillThere() ? new PhoneNotReadyException(e) : new PhoneDisconnectedException(e);
        }
        // 라이브러리는 목록을 읽다가 난 오류를 숨긴다. 도중에 뽑혔다면 이 목록은 믿을 수 없다.
        if (!stillThere()) throw new PhoneDisconnectedException();
        if (files.Count == 0 && parents.Count == 0) throw new PhoneNotReadyException();
        _infos = infos;
        _parents = parents;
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

    public void Delete(MediaFile file)
    {
        try
        {
            if (!Info(file).DeleteIfSame(file.Name, (ulong)file.Size))
                throw new PhoneDeleteException("목록을 읽은 뒤 아이폰의 사진이 바뀌어 지우지 않았습니다. 케이블을 다시 꽂아 목록을 새로 읽어 주세요.");
        }
        catch (Exception e) when (e is not PhoneDeleteException)
        {
            throw stillThere() ? new PhoneDeleteException("아이폰이 삭제를 받아들이지 않았습니다. " + e.GetBaseException().Message, e) : new PhoneDisconnectedException(e);
        }
    }

    public IReadOnlySet<string> StillPresent(IReadOnlyList<MediaFile> files)
    {
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var g in files.Where(f => _infos.ContainsKey(f.Path)).GroupBy(f => f.Folder, StringComparer.OrdinalIgnoreCase))
            {
                var ids = ChildIds(_infos[g.First().Path].Folder);
                present.UnionWith(g.Where(f => ids.Contains(_infos[f.Path].File.Id)).Select(f => f.Path));
            }
        }
        catch (Exception e)
        {
            throw stillThere() ? new PhoneReadException("아이폰을 다시 읽지 못했습니다.", e) : new PhoneDisconnectedException(e);
        }
        return stillThere() ? present : throw new PhoneDisconnectedException();
    }

    private HashSet<string> ChildIds(MediaDirectoryInfo folder)
    {
        try { return [.. folder.GetChildIdsStrict()]; }
        catch (Exception)
        {
            // 마지막 사진이 지워지면 아이폰이 폴더까지 없앨 수 있다. 상위 폴더에서 정말 없어졌는지 확인한다.
            if (_parents.TryGetValue(folder.Id, out var parent) && !parent.GetChildIdsStrict().Contains(folder.Id)) return [];
            throw;
        }
    }

    private MediaFileInfo Info(MediaFile f) =>
        _infos.TryGetValue(f.Path, out var i) ? i.File : throw new PhoneReadException("아이폰에서 파일을 찾을 수 없습니다.");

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

namespace IPhoneManager.Core;

public sealed record ImportOptions(string Root, bool AlsoJpeg);
public sealed record ImportProgress(int FilesDone, int FilesTotal, long BytesDone, long BytesTotal, string CurrentName);
public sealed record ImportFailure(string Name, string Reason);
public enum ImportEnd { Completed, Cancelled, Disconnected, NotEnoughSpace, PcError }

public sealed class ImportResult
{
    public ImportEnd End { get; internal set; } = ImportEnd.Completed;
    /// <summary>End가 NotEnoughSpace나 PcError일 때의 설명.</summary>
    public string? Detail { get; internal set; }
    public int Saved { get; internal set; }
    public int AlreadySaved { get; internal set; }
    public List<ImportFailure> Failures { get; } = [];
    public List<ImportFailure> JpegFailures { get; } = [];
    /// <summary>크기가 달랐던 파일이 있음. 아이폰의 '원본 유지' 설정을 안내해야 한다.</summary>
    public bool SizeMismatch { get; internal set; }
}

public sealed class Importer(ImportLedger ledger, Func<string, long>? freeSpace = null, Action<string, string>? makeJpeg = null)
{
    public const string TempSuffix = ".iphone-part";
    public const string NoDateFolder = "날짜 없음";
    private const long SpaceMargin = 200L * 1024 * 1024;

    private readonly Func<string, long> _freeSpace = freeSpace ?? (p => new DriveInfo(Path.GetFullPath(p)).AvailableFreeSpace);
    private readonly Action<string, string> _makeJpeg = makeJpeg ?? JpegCopy.Create;

    public ImportResult Import(IPhone phone, IReadOnlyList<MediaItem> items, ImportOptions options,
        IProgress<ImportProgress>? progress, CancellationToken ct)
    {
        var result = new ImportResult();
        try
        {
            Directory.CreateDirectory(options.Root);
            DeleteLeftovers(options.Root);

            var todo = items.Select(i => (Item: i, Missing: i.Files.Where(f => ledger.Find(phone.Id, f) is null).ToList())).ToList();
            result.AlreadySaved = todo.Sum(t => t.Item.Files.Count - t.Missing.Count);
            var missing = todo.SelectMany(t => t.Missing).ToList();
            var bytesTotal = missing.Sum(f => f.Size);

            // JPG는 HEIC보다 커지므로 두 배로 넉넉히 잡는다.
            var needed = bytesTotal + SpaceMargin + (options.AlsoJpeg ? missing.Where(JpegCopy.Applies).Sum(f => f.Size) * 2 : 0);
            var free = _freeSpace(options.Root);
            if (missing.Count > 0 && free < needed)
            {
                result.End = ImportEnd.NotEnoughSpace;
                result.Detail = $"필요한 공간 {Text.Size(needed)}, 남은 공간 {Text.Size(free)}";
                return result;
            }

            int filesDone = 0;
            long bytesBefore = 0;
            foreach (var (item, files) in todo)
            {
                var folder = Path.Combine(options.Root, MonthFolder(item.TakenAt));
                var suffix = files.Count > 0 ? FreeSuffix(folder, files) : "";
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var before = bytesBefore;
                    var done = filesDone;
                    void Report(long n) => progress?.Report(new(done, missing.Count, before + n, bytesTotal, file.Name));
                    Report(0);
                    try
                    {
                        SaveOne(phone, file, folder, suffix, Report, ct);
                        result.Saved++;
                    }
                    catch (PhoneReadException e) { result.Failures.Add(new(file.Name, e.Message)); }
                    catch (SizeMismatchException e)
                    {
                        result.SizeMismatch = true;
                        result.Failures.Add(new(file.Name, e.Message));
                    }
                    bytesBefore += file.Size;
                    filesDone++;
                }
                if (options.AlsoJpeg) MakeJpegs(phone, item, result, ct);
            }
            progress?.Report(new(filesDone, missing.Count, bytesTotal, bytesTotal, ""));
        }
        catch (OperationCanceledException) { result.End = ImportEnd.Cancelled; }
        catch (PhoneDisconnectedException) { result.End = ImportEnd.Disconnected; }
        // 아이폰 쪽 오류는 위에서 모두 걸러졌으므로, 여기 오는 것은 PC에 쓰지 못한 경우다.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            result.End = ImportEnd.PcError;
            result.Detail = e.Message;
        }
        return result;
    }

    private void SaveOne(IPhone phone, MediaFile file, string folder, string suffix, Action<long> report, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, TargetName(file, suffix));
        var temp = target + TempSuffix;
        try
        {
            long total = 0;
            using (var source = phone.OpenRead(file))
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[1024 * 1024];
                int n;
                while ((n = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, n);
                    total += n;
                    report(Math.Min(total, file.Size));
                }
                output.Flush(flushToDisk: true);
            }
            if (total != file.Size || new FileInfo(temp).Length != file.Size) throw new SizeMismatchException(file.Size, total);

            if (file.TakenAt is { } t)
            {
                File.SetCreationTime(temp, t);
                File.SetLastWriteTime(temp, t);
            }
            File.Move(temp, target, overwrite: false);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        ledger.Add(new(phone.Id, file.Path, file.Size, file.TakenAt, Path.GetFullPath(target),
            VideoSeconds: file.Kind == FileKind.Video ? MovieLength.TryRead(target) : null));
    }

    private void MakeJpegs(IPhone phone, MediaItem item, ImportResult result, CancellationToken ct)
    {
        foreach (var file in item.Files.Where(JpegCopy.Applies))
        {
            ct.ThrowIfCancellationRequested();
            if (ledger.Find(phone.Id, file) is not { } saved || File.Exists(saved.JpegPath)) continue;
            var temp = saved.PcPath + ".jpg" + TempSuffix;
            try
            {
                _makeJpeg(saved.PcPath, temp);
                if (file.TakenAt is { } t) File.SetLastWriteTime(temp, t);
                var basePath = Path.Combine(Path.GetDirectoryName(saved.PcPath)!, Path.GetFileNameWithoutExtension(saved.PcPath));
                var target = basePath + ".jpg";
                for (var n = 2; File.Exists(target); n++) target = $"{basePath} ({n}).jpg";
                File.Move(temp, target);
                ledger.Add(saved with { JpegPath = target });
            }
            catch (Exception e)
            {
                // 사본 실패는 원본 저장 결과에 영향을 주지 않는다.
                TryDelete(temp);
                result.JpegFailures.Add(new(file.Name, e.Message));
            }
        }
    }

    public static string MonthFolder(DateTime? t) => t is { } d ? Path.Combine($"{d:yyyy}", $"{d:yyyy-MM}") : NoDateFolder;

    // 라이브 포토의 사진과 영상이 PC에서도 같은 이름을 갖도록 번호를 묶음 단위로 정한다.
    private static string FreeSuffix(string folder, List<MediaFile> files)
    {
        for (var n = 1; ; n++)
        {
            var suffix = n == 1 ? "" : $" ({n})";
            if (!files.Any(f => File.Exists(Path.Combine(folder, TargetName(f, suffix))))) return suffix;
        }
    }

    private static string TargetName(MediaFile f, string suffix)
    {
        var stem = Clean(f.Stem);
        return (stem.Length == 0 ? "이름 없음" : stem) + suffix + Clean(Path.GetExtension(f.Name));
    }

    private static string Clean(string s) => string.Concat(s.Select(c => c < 32 || "<>:\"/\\|?*".Contains(c) ? '_' : c));

    private static void DeleteLeftovers(string root)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (var f in Directory.EnumerateFiles(root, "*" + TempSuffix, options).ToList()) TryDelete(f);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 다음 가져오기 때 다시 지운다. */ }
    }

    private sealed class SizeMismatchException(long expected, long actual)
        : Exception($"받은 크기({Text.Size(actual)})가 원본({Text.Size(expected)})과 달라 저장하지 않았습니다.");
}

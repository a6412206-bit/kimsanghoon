using System.Buffers.Binary;
using IPhoneManager.Core;
using Xunit;

public class GrouperTests
{
    private static readonly DateTime T = new(2026, 12, 25, 10, 0, 0);
    private static MediaFile F(string name, string folder = @"\Internal Storage\DCIM\100APPLE") => new($@"{folder}\{name}", 10, T);

    [Fact]
    public void Live_photo_is_one_item()
    {
        var i = Assert.Single(MediaGrouper.Group([F("IMG_0001.MOV"), F("IMG_0001.HEIC")]));
        Assert.Equal(ItemKind.LivePhoto, i.Kind);
        Assert.Equal("IMG_0001.HEIC", i.Primary.Name);
        Assert.Equal(20, i.Size);
    }

    [Fact]
    public void Edited_versions_and_sidecars_join_the_original()
    {
        var i = Assert.Single(MediaGrouper.Group([F("IMG_E0002.JPG"), F("IMG_0002.AAE"), F("IMG_O0002.AAE"), F("IMG_0002.HEIC")]));
        Assert.Equal("IMG_0002.HEIC", i.Primary.Name);
        Assert.Equal(4, i.Files.Count);
        Assert.Equal(ItemKind.Photo, i.Kind);
    }

    [Fact]
    public void Raw_joins_its_photo() => Assert.Equal(2, Assert.Single(MediaGrouper.Group([F("IMG_3.DNG"), F("IMG_3.HEIC")])).Files.Count);

    [Fact]
    public void Same_name_in_other_folder_or_other_photo_format_stays_separate()
    {
        Assert.Equal(2, MediaGrouper.Group([F("IMG_1.HEIC"), F("IMG_1.MOV", @"\Internal Storage\DCIM\101APPLE")]).Count);
        Assert.Equal(2, MediaGrouper.Group([F("IMG_1.JPG"), F("IMG_1.PNG")]).Count);
    }

    [Fact]
    public void No_file_is_lost_and_plain_video_is_video()
    {
        var items = MediaGrouper.Group([F("IMG_9.MOV"), F("clip.xyz")]);
        Assert.Equal(2, items.Count);
        Assert.Contains(items, i => i.Kind == ItemKind.Video);
    }
}

public sealed class ImportTests : IDisposable
{
    private const string D = @"\Internal Storage\DCIM\100APPLE\";
    private static readonly DateTime T = new(2026, 12, 25, 10, 0, 0);
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly SimulatedPhone _phone = new();

    public void Dispose() => Directory.Delete(_dir, true);
    private string Root => Path.Combine(_dir, "out");
    private string LedgerPath => Path.Combine(_dir, "ledger.jsonl");
    private string Pc(string name) => Path.Combine(Root, "2026", "2026-12", name);
    private static byte[] Bytes(int n, byte seed = 1) => [.. Enumerable.Range(0, n).Select(i => (byte)(i * 7 + seed))];
    private List<MediaItem> Items() => MediaGrouper.Group(_phone.ListFiles(null, default));

    private ImportResult Run(bool jpeg = false, long free = long.MaxValue, CancellationToken ct = default,
        IProgress<ImportProgress>? progress = null, Action<string, string>? makeJpeg = null) =>
        new Importer(new(LedgerPath), _ => free, makeJpeg).Import(_phone, Items(), new(Root, jpeg), progress, ct);

    private void AssertNoTempFiles() =>
        Assert.Empty(Directory.EnumerateFiles(Root, "*" + Importer.TempSuffix, SearchOption.AllDirectories));

    [Fact]
    public void Saves_exact_bytes_by_month_and_skips_next_time()
    {
        var data = Bytes(3_000_000);
        _phone.Add(D + "IMG_0001.HEIC", data, T);
        Assert.Equal(1, Run().Saved);
        Assert.Equal(data, File.ReadAllBytes(Pc("IMG_0001.HEIC")));
        Assert.Equal(T, File.GetLastWriteTime(Pc("IMG_0001.HEIC")));

        var again = Run();
        Assert.Equal((0, 1), (again.Saved, again.AlreadySaved));
        Assert.Single(Directory.GetFiles(Root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void No_date_goes_to_its_own_folder()
    {
        _phone.Add(D + "A.JPG", Bytes(5), null);
        Run();
        Assert.True(File.Exists(Path.Combine(Root, Importer.NoDateFolder, "A.JPG")));
    }

    [Fact]
    public void Name_clash_keeps_both_and_live_photo_pair_shares_a_number()
    {
        _phone.Add(D + "IMG_0001.HEIC", Bytes(10), T);
        _phone.Add(D + "IMG_0001.MOV", Bytes(11), T);
        Directory.CreateDirectory(Path.GetDirectoryName(Pc("x"))!);
        File.WriteAllText(Pc("IMG_0001.MOV"), "기존 파일");
        Run();
        Assert.Equal("기존 파일", File.ReadAllText(Pc("IMG_0001.MOV")));
        Assert.Equal(10, new FileInfo(Pc("IMG_0001 (2).HEIC")).Length);
        Assert.Equal(11, new FileInfo(Pc("IMG_0001 (2).MOV")).Length);
    }

    [Fact]
    public void Unplugging_leaves_no_partial_file_and_the_rest_continues_later()
    {
        for (var i = 0; i < 3; i++) _phone.Add($"{D}IMG_{i}.MOV", Bytes(2_000_000, (byte)i), T);
        _phone.DisconnectAfterBytes = 3_000_000;
        var r = Run();
        Assert.Equal((ImportEnd.Disconnected, 1), (r.End, r.Saved));
        AssertNoTempFiles();
        Assert.Single(Directory.GetFiles(Root, "*", SearchOption.AllDirectories));

        _phone.DisconnectAfterBytes = null;
        r = Run();
        Assert.Equal((ImportEnd.Completed, 2, 1), (r.End, r.Saved, r.AlreadySaved));
        Assert.Equal(Bytes(2_000_000, 2), File.ReadAllBytes(Pc("IMG_2.MOV")));
    }

    [Fact]
    public void Different_size_is_not_saved()
    {
        var f = _phone.Add(D + "IMG_1.MOV", Bytes(100), T, reportedSize: 150);
        var r = Run();
        Assert.True(r.SizeMismatch);
        Assert.Equal(0, r.Saved);
        Assert.Single(r.Failures);
        Assert.Empty(Directory.GetFiles(Root, "*", SearchOption.AllDirectories));
        Assert.Null(new ImportLedger(LedgerPath).Find(_phone.Id, f));
    }

    [Fact]
    public void One_unreadable_file_does_not_stop_the_others()
    {
        _phone.Add(D + "IMG_1.JPG", Bytes(10), T);
        _phone.Add(D + "IMG_2.JPG", Bytes(10), T);
        _phone.Unreadable.Add("IMG_1.JPG");
        var r = Run();
        Assert.Equal((ImportEnd.Completed, 1), (r.End, r.Saved));
        Assert.Equal("IMG_1.JPG", Assert.Single(r.Failures).Name);
    }

    [Fact]
    public void Saved_mark_disappears_when_pc_file_is_deleted_or_changed()
    {
        _phone.Add(D + "IMG_1.HEIC", Bytes(10), T);
        _phone.Add(D + "IMG_1.MOV", Bytes(10), T);
        Run();
        var ledger = new ImportLedger(LedgerPath);
        var item = Assert.Single(Items());
        Assert.True(ledger.IsSaved(_phone.Id, item));
        Assert.False(ledger.IsSaved("다른 아이폰", item));
        File.AppendAllText(Pc("IMG_1.MOV"), "x");
        Assert.False(ledger.IsSaved(_phone.Id, item));
        File.Delete(Pc("IMG_1.MOV"));
        Assert.False(ledger.IsSaved(_phone.Id, item));
        Assert.Equal(1, Run().Saved);
    }

    [Fact]
    public void Broken_last_line_does_not_lose_other_records()
    {
        var a = _phone.Add(D + "IMG_1.JPG", Bytes(10), T);
        Run();
        File.AppendAllText(LedgerPath, "{\"PhoneId\":\"si");
        var b = _phone.Add(D + "IMG_2.JPG", Bytes(12), T);
        Run();
        var ledger = new ImportLedger(LedgerPath);
        Assert.NotNull(ledger.Find(_phone.Id, a));
        Assert.NotNull(ledger.Find(_phone.Id, b));
    }

    [Fact]
    public void Not_enough_space_does_not_start()
    {
        _phone.Add(D + "IMG_1.JPG", Bytes(10), T);
        var r = Run(free: 100);
        Assert.Equal(ImportEnd.NotEnoughSpace, r.End);
        Assert.Empty(Directory.GetFiles(Root, "*", SearchOption.AllDirectories));
    }

    private sealed class Inline(Action<ImportProgress> a) : IProgress<ImportProgress> { public void Report(ImportProgress v) => a(v); }

    [Fact]
    public void Cancel_midway_cleans_up()
    {
        _phone.Add(D + "IMG_1.MOV", Bytes(3_000_000), T);
        using var cts = new CancellationTokenSource();
        var r = Run(ct: cts.Token, progress: new Inline(p => { if (p.BytesDone > 0) cts.Cancel(); }));
        Assert.Equal((ImportEnd.Cancelled, 0), (r.End, r.Saved));
        AssertNoTempFiles();
    }

    [Fact]
    public void Unwritable_root_is_reported_as_pc_error()
    {
        _phone.Add(D + "IMG_1.JPG", Bytes(10), T);
        File.WriteAllText(Root, "폴더 자리에 파일이 있음");
        Assert.Equal(ImportEnd.PcError, Run().End);
    }

    [Fact]
    public void Leftover_temp_from_a_crash_is_removed()
    {
        Directory.CreateDirectory(Root);
        File.WriteAllText(Path.Combine(Root, "IMG_0.MOV" + Importer.TempSuffix), "x");
        _phone.Add(D + "IMG_1.JPG", Bytes(10), T);
        Run();
        AssertNoTempFiles();
    }

    [Fact]
    public void Real_heic_gets_a_jpg_copy_once_even_if_option_is_enabled_later()
    {
        _phone.Add(D + "IMG_1.HEIC", File.ReadAllBytes("sample.heic"), T);
        Run();
        Assert.False(File.Exists(Pc("IMG_1.jpg")));
        for (var i = 0; i < 2; i++) Assert.Empty(Run(jpeg: true).JpegFailures);
        Assert.Equal([0xFF, 0xD8], File.ReadAllBytes(Pc("IMG_1.jpg"))[..2]);
        Assert.Equal(2, Directory.GetFiles(Root, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void Jpg_failure_keeps_the_original_saved()
    {
        _phone.Add(D + "IMG_1.HEIC", Bytes(50), T);
        var r = Run(jpeg: true);
        Assert.Equal((1, 1, 0), (r.Saved, r.JpegFailures.Count, r.Failures.Count));
        Assert.True(File.Exists(Pc("IMG_1.HEIC")));
        AssertNoTempFiles();
    }

    [Fact]
    public void Video_length_is_recorded()
    {
        static byte[] Atom(string t, byte[] body)
        {
            var b = new byte[8 + body.Length];
            BinaryPrimitives.WriteInt32BigEndian(b, b.Length);
            System.Text.Encoding.ASCII.GetBytes(t).CopyTo(b, 4);
            body.CopyTo(b, 8);
            return b;
        }
        var mvhd = new byte[100];
        BinaryPrimitives.WriteInt32BigEndian(mvhd.AsSpan(12), 600);
        BinaryPrimitives.WriteInt32BigEndian(mvhd.AsSpan(16), 600 * 75);
        var f = _phone.Add(D + "IMG_1.MOV", [.. Atom("ftyp", new byte[4]), .. Atom("mdat", new byte[99]), .. Atom("moov", Atom("mvhd", mvhd))], T);
        Run();
        Assert.Equal(75, new ImportLedger(LedgerPath).Find(_phone.Id, f)!.VideoSeconds);
        Assert.Equal("1:15", Text.Length(75));
    }
}

public sealed class DeleteTests : IDisposable
{
    private const string D = @"\Internal Storage\DCIM\100APPLE\";
    private static readonly DateTime T = new(2026, 12, 25, 10, 0, 0);
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly SimulatedPhone _phone = new();
    private readonly ImportLedger _ledger;

    public DeleteTests() => _ledger = new(Path.Combine(_dir, "ledger.jsonl"));
    public void Dispose() => Directory.Delete(_dir, true);

    private void Add(params string[] names)
    {
        foreach (var n in names) _phone.Add(D + n, new byte[10 + n.Length], T);
    }
    private List<MediaItem> Items() => [.. MediaGrouper.Group(_phone.ListFiles(null, default)).OrderBy(i => i.Primary.Name)];
    private void Save(IReadOnlyList<MediaItem> items) =>
        Assert.Equal(ImportEnd.Completed, new Importer(_ledger, _ => long.MaxValue).Import(_phone, items, new(Path.Combine(_dir, "out"), false), null, default).End);
    private DeleteResult Run(IReadOnlyList<MediaItem> items, IEnumerable<MediaItem>? allowed = null, CancellationToken ct = default) =>
        new Deleter(_ledger).Delete(_phone, items, (allowed ?? []).ToHashSet(), null, ct);

    [Fact]
    public void Deletes_only_the_chosen_saved_items_and_keeps_pc_files()
    {
        Add("IMG_1.HEIC", "IMG_1.MOV", "IMG_2.JPG");
        Save(Items());
        var r = Run([Items()[0]]);
        Assert.Equal((DeleteEnd.Completed, 1), (r.End, r.Deleted.Count));
        Assert.False(_phone.Contains("IMG_1.HEIC") || _phone.Contains("IMG_1.MOV"));
        Assert.True(_phone.Contains("IMG_2.JPG"));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(_dir, "out"), "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void Unsaved_items_are_never_deleted_without_explicit_permission()
    {
        Add("IMG_1.JPG", "IMG_2.JPG");
        var items = Items();
        var r = Run(items, allowed: [items[1]]);
        Assert.Equal((1, 1), (r.NotSaved.Count, r.Deleted.Count));
        Assert.True(_phone.Contains("IMG_1.JPG"));
        Assert.False(_phone.Contains("IMG_2.JPG"));
    }

    [Fact]
    public void Half_saved_live_photo_counts_as_unsaved()
    {
        Add("IMG_1.HEIC", "IMG_1.MOV");
        var item = Items()[0];
        Save([new(item.Primary, [item.Primary], ItemKind.Photo)]);
        Assert.Single(Run([item]).NotSaved);
        Assert.True(_phone.Contains("IMG_1.HEIC"));
    }

    [Fact]
    public void Pc_file_lost_while_deleting_protects_that_item()
    {
        Add("IMG_1.JPG", "IMG_2.JPG");
        var items = Items();
        Save(items);
        _phone.Deleting = _ => File.Delete(Path.Combine(_dir, "out", "2026", "2026-12", "IMG_2.JPG"));
        var r = Run(items);
        Assert.Equal((1, 1), (r.Deleted.Count, r.NotSaved.Count));
        Assert.True(_phone.Contains("IMG_2.JPG"));
    }

    [Fact]
    public void Pretended_success_is_reported_as_failure()
    {
        Add("IMG_1.JPG");
        Save(Items());
        _phone.PretendsToDelete.Add("IMG_1.JPG");
        var r = Run(Items());
        Assert.Empty(r.Deleted);
        Assert.Single(r.Failed);
    }

    [Fact]
    public void Pair_removed_by_the_phone_itself_is_success()
    {
        Add("IMG_1.HEIC", "IMG_1.MOV");
        Save(Items());
        _phone.DeletesPairs = true;
        var r = Run(Items());
        Assert.Empty(r.Failed);
        Assert.Single(r.Deleted);
    }

    [Fact]
    public void Unplugging_does_not_count_unverified_items_as_deleted()
    {
        Add("IMG_1.JPG", "IMG_2.JPG", "IMG_3.JPG");
        Save(Items());
        _phone.DisconnectAfterDeletes = 1;
        var r = Run(Items());
        Assert.Equal((DeleteEnd.Disconnected, 0, 2), (r.End, r.Deleted.Count, r.Unknown.Count));
        Assert.True(_phone.Contains("IMG_3.JPG"));
    }

    [Fact]
    public void Stops_when_the_phone_keeps_refusing()
    {
        var names = Enumerable.Range(1, 9).Select(i => $"IMG_{i}.JPG").ToArray();
        Add(names);
        Save(Items());
        foreach (var n in names) _phone.Undeletable.Add(n);
        var r = Run(Items());
        Assert.Equal((DeleteEnd.Refused, 5, 0), (r.End, r.Failed.Count, r.Deleted.Count));
    }

    [Fact]
    public void Cancel_stops_and_reports_what_was_deleted()
    {
        Add("IMG_1.JPG", "IMG_2.JPG");
        Save(Items());
        using var cts = new CancellationTokenSource();
        _phone.Deleting = _ => cts.Cancel();
        var r = Run(Items(), ct: cts.Token);
        Assert.Equal((DeleteEnd.Cancelled, 1), (r.End, r.Deleted.Count));
        Assert.True(_phone.Contains("IMG_2.JPG"));
    }
}

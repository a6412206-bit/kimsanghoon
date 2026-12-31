using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;
using IPhoneManager.Core;

namespace IPhoneManager.App;

public sealed record MonthChoice(string Label, Func<DateTime?, bool> Matches);

public sealed class MainViewModel : Notifier
{
    private const int MaxThumbnails = 800;
    private readonly IPhoneFinder _finder;
    private readonly ImportLedger _ledger;
    private readonly Settings _settings;
    private readonly string _settingsPath;
    // 아이폰 접근은 한 번에 하나만.
    private readonly SemaphoreSlim _phoneGate = new(1, 1);
    private readonly List<Tile> _thumbnailWaiting = [];
    private readonly Queue<Tile> _thumbnailLoaded = new();
    private bool _thumbnailLoopRunning;

    private IPhone? _phone;
    private PhoneInfo? _connected;
    private List<Tile> _all = [];
    private List<Tile> _visible = [];
    private Tile? _lastClicked;
    private (string PhoneId, HashSet<string> Paths)? _unfinished;
    private CancellationTokenSource? _work;
    private bool _bulkSelecting;

    public MainViewModel(IPhoneFinder finder, string dataFolder, string? rootOverride)
    {
        _finder = finder;
        _ledger = new(Path.Combine(dataFolder, "ledger.jsonl"));
        _settingsPath = Path.Combine(dataFolder, "settings.json");
        _settings = Settings.Load(_settingsPath);
        if (rootOverride is not null) _settings.Root = rootOverride;
        _month = Months[0];
    }

    // ── 연결 ──────────────────────────────────────────────
    public ObservableCollection<PhoneInfo> Phones { get; } = [];
    public bool HasSeveralPhones => Phones.Count > 1;

    private PhoneInfo? _selectedPhone;
    public PhoneInfo? SelectedPhone { get => _selectedPhone; set => Set(ref _selectedPhone, value); }

    private string _title = "아이폰을 케이블로 연결해 주세요", _hint = "연결하면 자동으로 사진과 영상을 불러옵니다.", _phoneText = "연결된 아이폰 없음";
    public string MessageTitle { get => _title; private set => Set(ref _title, value); }
    public string MessageHint { get => _hint; private set => Set(ref _hint, value); }
    public string PhoneText { get => _phoneText; private set => Set(ref _phoneText, value); }

    public bool HasItems => _all.Count > 0;
    public bool ShowMessage => !HasItems;

    /// <summary>창이 떠 있는 동안 2초마다 연결 상태를 확인한다.</summary>
    public async Task WatchAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (!IsBusy)
            {
                try { await CheckPhonesAsync(ct); }
                catch (OperationCanceledException) { return; }
                catch (Exception e) { _lastError = e.ToString(); Message("아이폰을 확인하지 못했습니다", "케이블을 뺐다가 다시 꽂아 주세요. 계속되면 아래 '연결 진단'을 눌러 주세요.\n\n" + e.GetBaseException().Message); }
            }
            try { await Task.Delay(2000, ct); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task CheckPhonesAsync(CancellationToken ct)
    {
        var found = await Task.Run(_finder.Find, ct);
        if (IsBusy) return;
        if (!found.SequenceEqual(Phones))
        {
            var keep = SelectedPhone;
            Phones.Clear();
            foreach (var p in found) Phones.Add(p);
            SelectedPhone = Phones.FirstOrDefault(p => p == keep) ?? Phones.FirstOrDefault();
            Raise(nameof(HasSeveralPhones));
        }
        if (_connected is not null && _connected != SelectedPhone) await DisconnectAsync();
        if (SelectedPhone is null)
        {
            Message("아이폰을 케이블로 연결해 주세요", await Task.Run(_finder.MissingHint, ct));
            PhoneText = "연결된 아이폰 없음";
            return;
        }
        if (_connected is null) await LoadAsync(SelectedPhone, ct);
    }

    private async Task LoadAsync(PhoneInfo info, CancellationToken ct)
    {
        IPhone? phone = null;
        PhoneText = info.Name;
        await _phoneGate.WaitAsync(ct);
        try
        {
            var progress = new Progress<int>(n => { if (_connected is null) Message("사진과 영상을 불러오는 중입니다", $"{n:N0}개를 찾았습니다. 사진이 많으면 몇 분 걸릴 수 있습니다."); });
            var tiles = await Task.Run(() =>
            {
                phone = _finder.Connect(info);
                return MediaGrouper.Group(phone.ListFiles(progress, ct)).Select(i =>
                {
                    var t = new Tile(i, OnSelectionChanged);
                    UpdateSaved(t, phone.Id);
                    return t;
                }).ToList();
            }, ct);
            _phone = phone;
            _connected = info;
            _all = tiles;
        }
        catch (Exception e)
        {
            phone?.Dispose();
            if (e.InnerException is not null) _lastError = e.InnerException.ToString();
            if (e is PhoneNotReadyException)
                Message("아이폰의 잠금을 풀고 '신뢰'를 눌러 주세요", "아이폰 화면에 '이 컴퓨터를 신뢰하겠습니까?'가 나오면 '신뢰'를 누르고 암호를 입력하세요. 자동으로 다시 확인합니다." +
                    (e.InnerException is { } cause ? "\n\n이미 하셨는데도 그대로라면 아래 '연결 진단'을 눌러 주세요." : ""));
            else if (e is not PhoneDisconnectedException) throw;
            return;
        }
        finally { _phoneGate.Release(); }

        if (_all.Count == 0) Message("가져올 사진이나 영상이 없습니다", "아이폰의 사진첩이 비어 있습니다.");
        RebuildMonths();
        ApplyFilter();
        RestoreUnfinished();
    }

    private void RestoreUnfinished()
    {
        if (_unfinished is not { } u || _phone?.Id != u.PhoneId) return;
        _unfinished = null;
        var rest = _all.Where(t => !t.IsSaved && u.Paths.Contains(t.Item.Primary.Path)).ToList();
        if (rest.Count == 0) return;
        Select(rest, true);
        Notice($"다시 연결됐습니다. 남은 {rest.Count:N0}개를 선택해 두었습니다. '가져오기'를 누르면 이어서 받습니다.");
    }

    private async Task DisconnectAsync()
    {
        await _phoneGate.WaitAsync();
        try
        {
            var phone = _phone;
            _phone = null;
            _connected = null;
            if (phone is not null) await Task.Run(phone.Dispose);
        }
        finally { _phoneGate.Release(); }
        _all = [];
        _lastClicked = null;
        _thumbnailWaiting.Clear();
        _thumbnailLoaded.Clear();
        RebuildMonths();
        ApplyFilter();
    }

    private string _lastError = "";
    public async Task<string> DiagnoseAsync() =>
        await Task.Run(_finder.Diagnose) + $"\n화면: {PhoneText} / {MessageTitle}" + (_lastError.Length > 0 ? "\n\n마지막 오류:\n" + _lastError : "");

    private void Message(string title, string hint) => (MessageTitle, MessageHint) = (title, hint);

    // ── 목록 ──────────────────────────────────────────────
    private List<TileRow> _rows = [];
    public List<TileRow> Rows { get => _rows; private set => Set(ref _rows, value); }

    private int _columns = 5;
    public int Columns { get => _columns; set { if (Set(ref _columns, Math.Max(1, value))) BuildRows(); } }

    private int _kind;
    /// <summary>0 전체, 1 사진, 2 영상</summary>
    public int KindIndex { get => _kind; set { if (Set(ref _kind, value)) ApplyFilter(); } }

    private int _sort;
    /// <summary>0 최신순, 1 용량순</summary>
    public int SortIndex { get => _sort; set { if (Set(ref _sort, value)) ApplyFilter(); } }

    public ObservableCollection<MonthChoice> Months { get; } = [new("전체 기간", _ => true)];
    private MonthChoice? _month;
    public MonthChoice? Month { get => _month; set { if (Set(ref _month, value) && value is not null) ApplyFilter(); } }

    private void RebuildMonths()
    {
        while (Months.Count > 1) Months.RemoveAt(1);
        foreach (var m in _all.Where(t => t.Item.TakenAt is not null).Select(t => t.Item.TakenAt!.Value).Select(d => (d.Year, d.Month)).Distinct().OrderDescending())
            Months.Add(new($"{m.Year}년 {m.Month}월", d => d is { } x && (x.Year, x.Month) == m));
        if (_all.Any(t => t.Item.TakenAt is null)) Months.Add(new("날짜 없음", d => d is null));
        _month = Months[0];
        Raise(nameof(Month));
    }

    private void ApplyFilter()
    {
        var q = _all.Where(t => KindIndex == 0 || (KindIndex == 2) == (t.Item.Kind == ItemKind.Video)).Where(t => Month?.Matches(t.Item.TakenAt) ?? true);
        _visible = [.. SortIndex == 1 ? q.OrderByDescending(t => t.Item.Size) : q.OrderByDescending(t => t.Item.TakenAt).ThenByDescending(t => t.Item.Primary.Name)];
        // 보이지 않는 항목이 선택된 채로 남지 않게 한다.
        var shown = _visible.ToHashSet();
        Select(_all.Where(t => !shown.Contains(t)), false);
        _lastClicked = null;
        BuildRows();
        Raise(nameof(HasItems));
        Raise(nameof(ShowMessage));
        RaiseCounts();
    }

    private void BuildRows() => Rows = [.. _visible.Chunk(Columns).Select(c => new TileRow(c))];

    // ── 선택 ──────────────────────────────────────────────
    public int SelectedCount => _all.Count(t => t.IsSelected);
    public string ImportText => SelectedCount == 0 ? "가져오기" : $"선택한 {SelectedCount:N0}개 가져오기";
    public string SelectedText => SelectedCount == 0 ? "가져올 항목을 선택해 주세요" : $"{SelectedCount:N0}개 선택 · {Text.Size(_all.Where(t => t.IsSelected).Sum(t => t.Item.Size))}";
    public string NewText => !HasItems ? "" : $"전체 {_all.Count:N0}개 · 새 항목 {_all.Count(t => !t.IsSaved):N0}개";
    public bool CanWork => SelectedCount > 0 && !IsBusy;

    private void OnSelectionChanged() { if (!_bulkSelecting) RaiseCounts(); }

    private void RaiseCounts()
    {
        foreach (var n in (string[])[nameof(SelectedCount), nameof(ImportText), nameof(SelectedText), nameof(NewText), nameof(CanWork)]) Raise(n);
    }

    private void Select(IEnumerable<Tile> tiles, bool on)
    {
        _bulkSelecting = true;
        foreach (var t in tiles) t.IsSelected = on;
        _bulkSelecting = false;
        RaiseCounts();
    }

    public void SelectNew() { Select(_visible, false); Select(_visible.Where(t => !t.IsSaved), true); }
    public void SelectAll() => Select(_visible, true);
    public void SelectNone() => Select(_all, false);

    /// <summary>칸을 누른 뒤 호출된다. Shift를 누르고 있으면 직전에 누른 칸부터 같은 상태로 맞춘다.</summary>
    public void Clicked(Tile tile, bool shift)
    {
        if (shift && _lastClicked is not null && _visible.IndexOf(_lastClicked) is >= 0 and var a)
        {
            var b = _visible.IndexOf(tile);
            Select(_visible.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1).ToList(), tile.IsSelected);
        }
        _lastClicked = tile;
    }

    // ── 미리보기 ──────────────────────────────────────────
    public async void RequestThumbnail(Tile tile)
    {
        if (tile.ThumbnailRequested) return;
        tile.ThumbnailRequested = true;
        _thumbnailWaiting.Add(tile);
        if (_thumbnailLoopRunning) return;
        _thumbnailLoopRunning = true;
        try
        {
            while (_thumbnailWaiting.Count > 0 && !IsBusy)
            {
                // 방금 화면에 나온 것부터 읽는다.
                var next = _thumbnailWaiting[^1];
                _thumbnailWaiting.RemoveAt(_thumbnailWaiting.Count - 1);
                await _phoneGate.WaitAsync();
                try
                {
                    if (_phone is { } phone) next.Thumbnail = await Task.Run(() => Decode(phone.ReadThumbnail(next.Item.Primary)));
                }
                finally { _phoneGate.Release(); }
                _thumbnailLoaded.Enqueue(next);
                if (_thumbnailLoaded.Count > MaxThumbnails)
                {
                    var old = _thumbnailLoaded.Dequeue();
                    old.Thumbnail = null;
                    old.ThumbnailRequested = false;
                }
            }
        }
        finally { _thumbnailLoopRunning = false; }
    }

    private static BitmapImage? Decode(byte[]? data)
    {
        if (data is null || data.Length == 0) return null;
        try
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.DecodePixelWidth = 200;
            b.StreamSource = new MemoryStream(data);
            b.EndInit();
            b.Freeze();
            return b;
        }
        catch (Exception) { return null; /* 표시할 수 없는 미리보기 */ }
    }

    // ── 가져오기 ──────────────────────────────────────────
    public string Root
    {
        get => _settings.Root;
        set { _settings.Root = value; _settings.Save(_settingsPath); Raise(); }
    }

    public bool AlsoJpeg
    {
        get => _settings.AlsoJpeg;
        set { _settings.AlsoJpeg = value; _settings.Save(_settingsPath); Raise(); }
    }

    public bool IsBusy => _work is not null;
    public bool IsIdle => !IsBusy;

    private double _percent;
    public double Percent { get => _percent; private set => Set(ref _percent, value); }
    private string _progressText = "";
    public string ProgressText { get => _progressText; private set => Set(ref _progressText, value); }

    private string _noticeText = "", _details = "";
    public string NoticeText { get => _noticeText; private set { if (Set(ref _noticeText, value)) Raise(nameof(HasNotice)); } }
    public string NoticeDetails { get => _details; private set { if (Set(ref _details, value)) Raise(nameof(HasDetails)); } }
    public bool HasNotice => NoticeText.Length > 0;
    public bool HasDetails => NoticeDetails.Length > 0;
    public void Notice(string text, string details = "") => (NoticeText, NoticeDetails) = (text, details);

    public void CancelWork() => _work?.Cancel();

    public async Task ImportAsync()
    {
        if (!CanWork || _phone is not { } phone) return;
        var tiles = _all.Where(t => t.IsSelected).ToList();
        _work = new();
        var ct = _work.Token;
        RaiseBusy();
        Notice("");
        (Percent, ProgressText) = (0, "준비하는 중입니다…");
        var clock = Stopwatch.StartNew();
        var lastShown = -1000L;
        var progress = new Progress<ImportProgress>(p =>
        {
            if (clock.ElapsedMilliseconds - lastShown < 150 && p.FilesDone < p.FilesTotal) return;
            lastShown = clock.ElapsedMilliseconds;
            Percent = p.BytesTotal == 0 ? 100 : 100.0 * p.BytesDone / p.BytesTotal;
            var eta = clock.Elapsed.TotalSeconds > 3 && p.BytesDone > 0
                ? " · 남은 시간 " + Text.Remaining(clock.Elapsed * ((double)(p.BytesTotal - p.BytesDone) / p.BytesDone)) : "";
            ProgressText = $"{Math.Min(p.FilesDone + 1, p.FilesTotal):N0} / {p.FilesTotal:N0}개 파일 · {Text.Size(p.BytesDone)} / {Text.Size(p.BytesTotal)}{eta}   {p.CurrentName}";
        });

        ImportResult? result = null;
        string? error = null;
        await _phoneGate.WaitAsync();
        try
        {
            var options = new ImportOptions(Root, AlsoJpeg);
            result = await Task.Run(() => new Importer(_ledger).Import(phone, [.. tiles.Select(t => t.Item)], options, progress, ct));
        }
        catch (Exception e) { error = e.Message; }
        finally { _phoneGate.Release(); }

        await Task.Run(() => { foreach (var t in tiles) UpdateSaved(t, phone.Id); });
        Select(tiles.Where(t => t.IsSaved), false);
        _work.Dispose();
        _work = null;
        RaiseBusy();
        if (result is null) Notice("가져오는 중 문제가 생겼습니다.", error ?? "");
        else ShowResult(result, tiles.Count(t => t.IsSaved));
        if (result?.End == ImportEnd.Disconnected)
        {
            _unfinished = (phone.Id, tiles.Where(t => !t.IsSaved).Select(t => t.Item.Primary.Path).ToHashSet());
            // 다음 확인 때 처음부터 다시 연결한다.
            await DisconnectAsync();
        }
        ResumeThumbnails();
    }

    // ── 삭제 ──────────────────────────────────────────────
    /// <summary>선택한 항목을 PC의 저장 상태로 나눈다. 화면 표시를 믿지 않고 파일을 다시 확인한다.</summary>
    public async Task<(List<MediaItem> Saved, List<MediaItem> Unsaved)> CheckSelectedAsync()
    {
        if (_phone is not { } phone) return ([], []);
        var tiles = _all.Where(t => t.IsSelected).ToList();
        await Task.Run(() => { foreach (var t in tiles) UpdateSaved(t, phone.Id); });
        RaiseCounts();
        return ([.. tiles.Where(t => t.IsSaved).Select(t => t.Item)], [.. tiles.Where(t => !t.IsSaved).Select(t => t.Item)]);
    }

    public async Task DeleteAsync(List<MediaItem> items, List<MediaItem> unsavedAllowed)
    {
        if (IsBusy || items.Count == 0 || _phone is not { } phone) return;
        _work = new();
        var ct = _work.Token;
        RaiseBusy();
        Notice("");
        (Percent, ProgressText) = (0, "삭제를 준비하는 중입니다…");
        var progress = new Progress<DeleteProgress>(p =>
        {
            Percent = 100.0 * p.Done / p.Total;
            ProgressText = $"아이폰에서 삭제하는 중 · {p.Done + 1:N0} / {p.Total:N0}   {p.CurrentName}";
        });
        DeleteResult? result = null;
        string? error = null;
        await _phoneGate.WaitAsync();
        try { result = await Task.Run(() => new Deleter(_ledger).Delete(phone, items, unsavedAllowed.ToHashSet(), progress, ct)); }
        catch (Exception e) { error = e.Message; }
        finally { _phoneGate.Release(); }

        if (result is not null)
        {
            var gone = result.Deleted.ToHashSet();
            Select(_all.Where(t => gone.Contains(t.Item)), false);
            _all = [.. _all.Where(t => !gone.Contains(t.Item))];
            if (_all.Count == 0) Message("아이폰에 남은 사진이나 영상이 없습니다", "");
            var month = Month?.Label;
            RebuildMonths();
            _month = Months.FirstOrDefault(m => m.Label == month) ?? Months[0];
            Raise(nameof(Month));
            ApplyFilter();
        }
        _work.Dispose();
        _work = null;
        RaiseBusy();
        if (result is null) Notice("삭제하는 중 문제가 생겼습니다. 아이폰의 사진첩을 확인해 주세요.", error ?? "");
        else ShowDeleteResult(result);
        if (result is null || result.End == DeleteEnd.Disconnected || result.Unknown.Count > 0) await DisconnectAsync(); // 목록을 새로 읽는다.
        ResumeThumbnails();
    }

    private void ShowDeleteResult(DeleteResult r)
    {
        var text = r.End switch
        {
            DeleteEnd.Cancelled => "취소했습니다. ",
            DeleteEnd.Disconnected => "아이폰 연결이 끊겨 멈췄습니다. ",
            DeleteEnd.Refused => "아이폰이 삭제를 계속 거부해 멈췄습니다. ",
            _ => "",
        } + $"아이폰에서 {r.Deleted.Count:N0}개를 삭제했습니다.";
        if (r.Failed.Count > 0) text += $" {r.Failed.Count:N0}개는 삭제하지 못했습니다.";
        if (r.NotSaved.Count > 0) text += $" {r.NotSaved.Count:N0}개는 컴퓨터에 저장본이 없어 지우지 않았습니다.";
        if (r.Unknown.Count > 0) text += $" {r.Unknown.Count:N0}개는 삭제됐는지 확인하지 못했습니다. 다시 연결하면 목록에서 확인할 수 있습니다.";
        var lines = new List<string>();
        if (r.Failed.Count > 0) lines.Add("아이폰의 잠금이 풀려 있는지, 설정에서 iCloud 사진이 꺼져 있는지 확인해 주세요. iCloud 사진이 켜져 있으면 케이블로 지울 수 없습니다.\n");
        lines.AddRange(r.Failed.Select(f => $"{f.Item.Primary.Name}: {f.Reason}"));
        lines.AddRange(r.NotSaved.Select(f => $"{f.Primary.Name}: 저장본이 없어 지우지 않음"));
        lines.AddRange(r.Unknown.Select(f => $"{f.Primary.Name}: 확인하지 못함"));
        Notice(text, string.Join("\n", lines));
    }

    private void ResumeThumbnails()
    {
        foreach (var t in _thumbnailWaiting.ToList()) { _thumbnailWaiting.Remove(t); t.ThumbnailRequested = false; RequestThumbnail(t); }
    }

    private void ShowResult(ImportResult r, int savedItems)
    {
        var text = r.End switch
        {
            ImportEnd.Completed => $"{savedItems:N0}개 항목이 컴퓨터에 저장돼 있습니다(새로 받은 파일 {r.Saved:N0}개).",
            ImportEnd.Cancelled => $"취소했습니다. 그 전까지 파일 {r.Saved:N0}개를 저장했습니다.",
            ImportEnd.Disconnected => $"아이폰 연결이 끊겼습니다. 파일 {r.Saved:N0}개는 저장됐습니다. 다시 연결하면 나머지를 이어서 받을 수 있습니다.",
            ImportEnd.NotEnoughSpace => $"컴퓨터에 공간이 모자라 시작하지 않았습니다. {r.Detail}",
            _ => $"컴퓨터에 저장하지 못해 멈췄습니다. 파일 {r.Saved:N0}개는 저장됐습니다. 저장 위치를 확인해 주세요.",
        };
        if (r.AlreadySaved > 0) text += $" 이미 있던 파일 {r.AlreadySaved:N0}개는 건너뛰었습니다.";
        if (r.Failures.Count > 0) text += $" 파일 {r.Failures.Count:N0}개는 저장하지 못했습니다.";
        if (r.JpegFailures.Count > 0) text += $" JPG 사본 {r.JpegFailures.Count:N0}개는 만들지 못했습니다(원본은 저장됨).";

        var lines = new List<string>();
        if (r.SizeMismatch) lines.Add("아이폰이 전송 중에 파일 형식을 바꾼 것 같습니다. 아이폰의 사진 설정에서 'Mac 또는 PC로 전송'을 '원본 유지'로 바꾸고, 케이블을 뺐다가 다시 꽂아 주세요.\n");
        if (r is { End: ImportEnd.PcError, Detail: { } d }) lines.Add(d);
        lines.AddRange(r.Failures.Select(f => $"{f.Name}: {f.Reason}"));
        lines.AddRange(r.JpegFailures.Select(f => $"{f.Name} (JPG 사본): {f.Reason}"));
        Notice(text, string.Join("\n", lines));
    }

    private void UpdateSaved(Tile t, string phoneId)
    {
        t.IsSaved = _ledger.IsSaved(phoneId, t.Item);
        if (t.IsSaved && t.Item.Kind == ItemKind.Video) t.Seconds = _ledger.Find(phoneId, t.Item.Primary)?.VideoSeconds;
    }

    private void RaiseBusy()
    {
        Raise(nameof(IsBusy));
        Raise(nameof(IsIdle));
        RaiseCounts();
    }
}

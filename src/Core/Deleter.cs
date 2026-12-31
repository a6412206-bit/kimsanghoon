namespace IPhoneManager.Core;

public enum DeleteEnd { Completed, Cancelled, Disconnected, Refused }
public sealed record DeleteProgress(int Done, int Total, string CurrentName);

public sealed class DeleteResult
{
    public DeleteEnd End { get; internal set; } = DeleteEnd.Completed;
    /// <summary>아이폰에서 사라진 것을 확인한 항목.</summary>
    public List<MediaItem> Deleted { get; } = [];
    public List<(MediaItem Item, string Reason)> Failed { get; } = [];
    /// <summary>지우려는 순간 PC에 저장본이 없어서 지우지 않은 항목.</summary>
    public List<MediaItem> NotSaved { get; } = [];
    /// <summary>삭제를 요청했지만 사라졌는지 확인하지 못한 항목.</summary>
    public List<MediaItem> Unknown { get; } = [];
}

public sealed class Deleter(ImportLedger ledger)
{
    private const int GiveUpAfter = 5;

    /// <param name="unsavedAllowed">사용자가 저장 안 된 상태로 지우겠다고 따로 확인한 항목.</param>
    public DeleteResult Delete(IPhone phone, IReadOnlyList<MediaItem> items, IReadOnlySet<MediaItem> unsavedAllowed,
        IProgress<DeleteProgress>? progress, CancellationToken ct)
    {
        var result = new DeleteResult();
        var tried = new List<(MediaItem Item, string? Error)>();
        var failuresInARow = 0;
        for (var i = 0; i < items.Count; i++)
        {
            if (ct.IsCancellationRequested) { result.End = DeleteEnd.Cancelled; break; }
            var item = items[i];
            progress?.Report(new(i, items.Count, item.Primary.Name));
            if (!unsavedAllowed.Contains(item) && !ledger.IsSaved(phone.Id, item))
            {
                result.NotSaved.Add(item);
                continue;
            }

            string? error = null;
            try
            {
                foreach (var file in item.Files)
                {
                    // 사진을 지우면 짝 영상이 저절로 사라질 수 있다. 실패인지는 끝에서 다시 읽어 판단한다.
                    try { phone.Delete(file); }
                    catch (PhoneDeleteException e) { error ??= e.Message; }
                }
            }
            catch (PhoneDisconnectedException)
            {
                tried.Add((item, error));
                result.End = DeleteEnd.Disconnected;
                break;
            }
            tried.Add((item, error));
            failuresInARow = error is null ? 0 : failuresInARow + 1;
            if (failuresInARow >= GiveUpAfter && AllRemain(phone, tried.TakeLast(GiveUpAfter).Select(t => t.Item)))
            {
                result.End = DeleteEnd.Refused;
                break;
            }
        }

        IReadOnlySet<string>? remaining = null;
        try { remaining = phone.StillPresent([.. tried.SelectMany(t => t.Item.Files)]); }
        catch (PhoneDisconnectedException) { result.End = DeleteEnd.Disconnected; }
        catch (PhoneReadException) { /* 연결은 됐지만 다시 읽지 못함 */ }

        foreach (var (item, error) in tried)
        {
            if (remaining is null) result.Unknown.Add(item);
            else if (item.Files.Any(f => remaining.Contains(f.Path))) result.Failed.Add((item, error ?? "삭제를 요청했지만 아이폰에 남아 있습니다."));
            else result.Deleted.Add(item);
        }
        return result;
    }

    private static bool AllRemain(IPhone phone, IEnumerable<MediaItem> items)
    {
        try
        {
            var list = items.ToList();
            var remaining = phone.StillPresent([.. list.SelectMany(i => i.Files)]);
            return list.All(i => i.Files.Any(f => remaining.Contains(f.Path)));
        }
        catch (Exception e) when (e is PhoneReadException or PhoneDisconnectedException) { return true; }
    }
}

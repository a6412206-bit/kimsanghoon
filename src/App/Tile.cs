using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using IPhoneManager.Core;

namespace IPhoneManager.App;

public abstract class Notifier : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public sealed class Tile(MediaItem item, Action selectionChanged) : Notifier
{
    private bool _selected, _saved;
    private double? _seconds;
    private ImageSource? _thumbnail;

    public MediaItem Item => item;
    public bool ThumbnailRequested { get; set; }
    public ImageSource? Thumbnail { get => _thumbnail; set => Set(ref _thumbnail, value); }

    public bool IsSelected
    {
        get => _selected;
        set { if (Set(ref _selected, value)) selectionChanged(); }
    }

    public bool IsSaved { get => _saved; set { if (Set(ref _saved, value)) Raise(nameof(Label)); } }
    public double? Seconds { get => _seconds; set { if (Set(ref _seconds, value)) Raise(nameof(Badge)); } }

    public string SizeText => Text.Size(item.Size);
    public string Badge => item.Kind switch
    {
        ItemKind.Video => Seconds is { } s ? "▶ " + Text.Length(s) : "▶ 영상",
        ItemKind.LivePhoto => "라이브",
        _ => "",
    };
    public string Tip => $"{item.Primary.Name}\n{(item.TakenAt is { } t ? t.ToString("yyyy년 M월 d일 HH:mm") : "날짜 없음")}\n{SizeText}";
    public string Label => $"{item.Primary.Name}, {SizeText}{(IsSaved ? ", 저장됨" : "")}";
}

public sealed record TileRow(IReadOnlyList<Tile> Tiles);

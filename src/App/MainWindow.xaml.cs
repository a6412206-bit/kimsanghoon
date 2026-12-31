using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;

namespace IPhoneManager.App;

public partial class MainWindow : Window
{
    private const double TileWidth = 188;
    private readonly MainViewModel _vm;
    private readonly CancellationTokenSource _closing = new();

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        Loaded += async (_, _) => await _vm.WatchAsync(_closing.Token);
    }

    private void ListSizeChanged(object sender, SizeChangedEventArgs e) => _vm.Columns = (int)((e.NewSize.Width - 32 - SystemParameters.VerticalScrollBarWidth) / TileWidth);

    private void TileShown(object sender, RoutedEventArgs e) => Request(sender);
    private void TileChanged(object sender, DependencyPropertyChangedEventArgs e) => Request(sender);
    private void Request(object sender)
    {
        if (sender is FrameworkElement { DataContext: Tile t }) _vm.RequestThumbnail(t);
    }

    private void TileClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Tile t }) _vm.Clicked(t, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    private void SelectNew(object sender, RoutedEventArgs e) => _vm.SelectNew();
    private void SelectAll(object sender, RoutedEventArgs e) => _vm.SelectAll();
    private void SelectNone(object sender, RoutedEventArgs e) => _vm.SelectNone();
    private async void Import(object sender, RoutedEventArgs e) => await _vm.ImportAsync();
    private async void Delete(object sender, RoutedEventArgs e)
    {
        var (saved, unsaved) = await _vm.CheckSelectedAsync();
        if (saved.Count + unsaved.Count == 0) return;
        var dialog = new DeleteDialog(saved.Count, unsaved.Count) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        if (dialog.IncludeUnsaved) await _vm.DeleteAsync([.. saved, .. unsaved], unsaved);
        else await _vm.DeleteAsync(saved, []);
    }
    private void CancelWork(object sender, RoutedEventArgs e) => _vm.CancelWork();
    private void CloseNotice(object sender, RoutedEventArgs e) => _vm.Notice("");

    private async void Diagnose(object sender, RoutedEventArgs e) => ShowText("연결 진단", await _vm.DiagnoseAsync());
    private void ShowDetails(object sender, RoutedEventArgs e) => ShowText("자세히", _vm.NoticeDetails);

    private void ShowText(string title, string text) =>
        new Window
        {
            Title = title, Owner = this, Width = 640, Height = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = FontFamily, FontSize = FontSize,
            Content = new System.Windows.Controls.TextBox
            {
                Text = text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Padding = new(16),
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
            },
        }.ShowDialog();

    private void ChangeFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "사진과 영상을 저장할 폴더", InitialDirectory = Directory.Exists(_vm.Root) ? _vm.Root : "" };
        if (dialog.ShowDialog(this) == true) _vm.Root = dialog.FolderName;
    }

    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_vm.Root);
            Process.Start(new ProcessStartInfo(_vm.Root) { UseShellExecute = true });
        }
        catch (Exception x) { _vm.Notice("저장 위치를 열지 못했습니다. 드라이브가 연결돼 있는지 확인해 주세요.", x.Message); }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_vm.IsBusy)
        {
            e.Cancel = true;
            if (MessageBox.Show(this, "아직 작업 중입니다. 멈추고 닫을까요?\n여기까지 저장하거나 삭제한 내용은 그대로 남습니다.", Title, MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            _vm.CancelWork();
            while (_vm.IsBusy) await Task.Delay(100);
            Close();
            return;
        }
        _closing.Cancel();
    }
}

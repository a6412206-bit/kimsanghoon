using System.Windows;

namespace IPhoneManager.App;

public partial class DeleteDialog : Window
{
    private readonly int _unsaved;
    public bool IncludeUnsaved { get; private set; }

    public DeleteDialog(int saved, int unsaved)
    {
        InitializeComponent();
        _unsaved = unsaved;
        Question.Text = $"아이폰에서 {saved + unsaved:N0}개를 삭제할까요?";
        SavedLine.Text = $"컴퓨터에 저장됨  {saved:N0}개";
        SavedLine.Visibility = Show(saved > 0);
        UnsavedLine.Text = $"아직 저장 안 됨  {unsaved:N0}개";
        UnsavedLine.Visibility = Show(unsaved > 0);
        SavedButton.Content = unsaved > 0 ? $"저장된 {saved:N0}개만 삭제" : $"{saved:N0}개 삭제";
        SavedButton.Visibility = Show(saved > 0);
        AllButton.Content = "모두 삭제…";
        AllButton.Visibility = Show(unsaved > 0);
        // 엔터를 잘못 눌러 지워지지 않도록 취소에서 시작한다.
        Loaded += (_, _) => CancelButton.Focus();
    }

    private static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    private void DeleteSaved(object sender, RoutedEventArgs e) => DialogResult = true;

    // 저장 안 된 항목까지 지우려면 한 번 더 확인한다.
    private void DeleteAll(object sender, RoutedEventArgs e)
    {
        if (Sure.IsChecked == true) { IncludeUnsaved = true; DialogResult = true; return; }
        Sure.Content = $"저장 안 된 {_unsaved:N0}개가 완전히 사라지는 것을 이해했습니다";
        Sure.Visibility = Visibility.Visible;
        AllButton.IsEnabled = false;
        Sure.Focus();
    }

    private void SureChanged(object sender, RoutedEventArgs e)
    {
        AllButton.IsEnabled = Sure.IsChecked == true;
        AllButton.Content = "모두 삭제";
    }
}

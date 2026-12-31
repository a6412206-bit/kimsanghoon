using System.IO;
using System.Windows;

namespace IPhoneManager.App;

public partial class App : Application
{
    private Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var demo = e.Args.Any(a => a.StartsWith("--demo"));
        _single = new Mutex(true, demo ? "IPhoneManager.Demo" : "IPhoneManager", out var first);
        if (!first)
        {
            MessageBox.Show("프로그램이 이미 실행 중입니다.", "아이폰 사진 관리");
            Shutdown();
            return;
        }
        DispatcherUnhandledException += (_, a) =>
        {
            MessageBox.Show("예상하지 못한 문제가 생겼습니다.\n\n" + a.Exception.Message, "아이폰 사진 관리");
            a.Handled = true;
        };
        // 시험 실행은 실제 기록과 섞이지 않도록 임시 폴더만 쓴다.
        var data = demo ? Directory.CreateTempSubdirectory("iphone-demo").FullName
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IPhoneManager");
        var vm = new MainViewModel(demo ? new DemoFinder(e.Args.Contains("--demo-unplug")) : new WpdPhoneFinder(), data, demo ? Path.Combine(data, "아이폰사진") : null);
        new MainWindow(vm).Show();
    }
}

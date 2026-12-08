using System.Windows;

namespace WPods.Widget;

public partial class App : Application
{
    private Mutex? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _singleInstance = new Mutex(initiallyOwned: true, "WPodsWidget.SingleInstance", out bool first);
        if (!first)
        {
            Shutdown();
            return;
        }
        new MainWindow().Show();
    }
}

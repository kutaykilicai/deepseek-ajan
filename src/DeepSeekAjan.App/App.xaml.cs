using System.Windows;

namespace DeepSeekAjan.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        Theme.Apply();
        base.OnStartup(e);
    }
}

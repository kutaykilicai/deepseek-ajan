using System.Windows;
using System.Windows.Threading;

namespace DeepSeekAjan.App;

public partial class App : Application
{
    string _lastShown = "";
    DateTime _lastShownAt = DateTime.MinValue;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Last line of defence: an exception must be logged and shown in the chat, never close the app.
        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
            AppLog.Write(a.IsTerminating ? "AppDomain.UnhandledException (terminating)" : "AppDomain.UnhandledException",
                a.ExceptionObject as Exception ?? new Exception(a.ExceptionObject?.ToString()));
        TaskScheduler.UnobservedTaskException += (_, a) =>
        {
            AppLog.Write("TaskScheduler.UnobservedTaskException", a.Exception);
            a.SetObserved();
            Dispatcher.BeginInvoke(() => ShowInChat(a.Exception.GetBaseException()));
        };
        Theme.Apply();
        base.OnStartup(e);
    }

    void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Write("DispatcherUnhandledException", e.Exception);
        e.Handled = true;
        ShowInChat(e.Exception);
    }

    void ShowInChat(Exception ex)
    {
        try
        {
            var text = "Beklenmeyen hata: " + ex.Message + "  (ayrıntı: " + AppLog.FilePath + ")";
            // Same error firing in a loop (e.g. a timer) must not flood the chat.
            if (text == _lastShown && DateTime.UtcNow - _lastShownAt < TimeSpan.FromSeconds(10)) return;
            _lastShown = text;
            _lastShownAt = DateTime.UtcNow;
            (MainWindow as MainWindow)?.ShowError(text);
        }
        catch (Exception inner) { AppLog.Write("ShowInChat", inner); }
    }
}

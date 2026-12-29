using System.Globalization;
using System.Windows;

namespace PS5_Duplicate_Finder;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("en-US");
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        base.OnStartup(e);
#if DEBUG
        if (e.Args.Length == 2 && e.Args[0] is "--test" or "--preview" or "--check-live")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            RunChecks(e.Args[0], e.Args[1]);
            return;
        }
#endif
        new MainWindow(true).Show();
    }
#if DEBUG
    async void RunChecks(string action, string destination)
    {
        Shutdown(await Checks.Run(action, destination));
    }
#endif
}

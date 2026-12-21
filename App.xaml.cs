// Start a single instance of Ruun Panel and choose between the dashboard and recovery. Recovery must
// remain usable when normal settings cannot load.

using AIControlPanel.Services;
using System.Windows;
using System.Windows.Threading;

namespace AIControlPanel;

public partial class App : Application
{
    public App() => UiLanguage.Install();

    private EventWaitHandle? _activate;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(350) };

    // Route startup to the existing instance, recovery view or dashboard.
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Embedded WPF hosts create their own windows and can pump a DispatcherFrame.
        if (System.Reflection.Assembly.GetEntryAssembly() != typeof(App).Assembly) return;
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        _activate = new(false, EventResetMode.AutoReset, @"Local\RuunPanel." + identity.User, out var first);
        if (!first)
        {
            _activate.Set();
            _activate.Dispose();
            _activate = null;
            Shutdown();
            return;
        }
        try { Services.PanelPaths.Prepare(); }
        catch(Exception ex)
        {
            UiDialog.Show("Не удалось создать папки данных. Распакуйте панель в доступную для записи папку.\n"+ex.Message,"Ruun Panel");
            Shutdown(1);
            return;
        }
        // Recovery can open before the main window. Read only the interface preference.
        try
        {
            var path=System.IO.Path.Combine(PanelPaths.Config,"desktop.json");
            if(System.IO.File.Exists(path))
                UiLanguage.Select(ConfigurationFile.Parse<DesktopOptions>(System.IO.File.ReadAllText(path),DesktopOptions.Validate).InterfaceLanguage);
        }
        catch(Exception) { /* A damaged profile must not prevent recovery. */ }
        var store=new PanelMaintenance(PanelPaths.Config,PanelPaths.Backups);
        if(!PanelPaths.Safe && (store.Interrupted || e.Args.Contains("--recover",StringComparer.OrdinalIgnoreCase) ||
            System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift)))
        {
            OpenRecovery(store);
            return;
        }
        MainWindow window;
        try { window=new MainWindow(); }
        catch(Exception ex)
        {
            UiDialog.Show("Не удалось открыть главное окно. Проверьте конфигурацию.\n"+ex.Message,"Ruun Panel");
            OpenRecovery(store);
            return;
        }
        MainWindow = window;
        _poll.Tick += (_,_) => { if (_activate?.WaitOne(0)==true) window.RestoreDesktop(); };
        _poll.Start();
        window.Show();
    }

    // Recovery must remain usable without loading dashboard configuration or starting its timers.
    private void OpenRecovery(PanelMaintenance store)
    {
        var host=new Window {Title="Ruun Panel · аварийное восстановление",Width=850,Height=670,
            MinWidth=560,MinHeight=420,WindowStartupLocation=WindowStartupLocation.CenterScreen,FontSize=14};
        host.Content=new RecoveryPage(store,_=>null,host.Close,host.Close,true);
        MainWindow=host;
        _poll.Tick+=(_,_)=>{
            if(_activate?.WaitOne(0)!=true) return;
            if(host.WindowState==WindowState.Minimized) host.WindowState=WindowState.Normal;
            host.Activate();
        };
        _poll.Start();
        host.Show();
    }

    // Clean up resources and stop the polling timer on application exit.
    protected override void OnExit(ExitEventArgs e)
    {
        _poll.Stop();
        _activate?.Dispose();
        base.OnExit(e);
    }
}


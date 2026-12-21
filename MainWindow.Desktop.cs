// Coordinate the full window, compact launcher and notification area. Window preferences and startup
// registration have separate persistence paths.

using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using AIControlPanel.Models;
using AIControlPanel.Services;
using Forms = System.Windows.Forms;

namespace AIControlPanel;

public partial class DesktopView : UserControl
{
    public DesktopView() => InitializeComponent();
    internal Action<object,RoutedEventArgs>? Run, Halt;
    internal Action<string,bool>? Mark;
    // Change whether this module appears in favorites.
    private void Favorite(object s,RoutedEventArgs e) => Mark?.Invoke((string)((Button)s).Tag,true);
    // Change module visibility on the dashboard.
    private void ToggleHidden(object s,RoutedEventArgs e) => Mark?.Invoke((string)((Button)s).Tag,false);
    private void Start(object s,RoutedEventArgs e) => Run?.Invoke(s,e);
    private void Stop(object s,RoutedEventArgs e) => Halt?.Invoke(s,e);
}

internal sealed class DesktopOptions
{
    public string InterfaceLanguage {get;set;}="ru";
    public HashSet<string> PinnedCharts {get;set;} = [];
    public HashSet<string> Favorites {get;set;} = [];
    public HashSet<string> Hidden {get;set;} = [];
    public double Width {get;set;} = 1320;
    public double Height {get;set;} = 920;
    public double SmallWidth {get;set;} = 590;
    public double SmallHeight {get;set;} = 560;
    public bool Compact {get;set;}
    public bool Dense {get;set;}
    public bool Folded {get;set;}
    public bool ShowMetrics {get;set;}=true;
    public bool RememberTab {get;set;}
    public string LastTab {get;set;}="Home";
    public double ConsoleHeight {get;set;}=128;
    // Validate desktop options by checking for invalid or out-of-range values and throwing an exception if any
    // are found.
    public static void Validate(DesktopOptions d)
    {
        if (!double.IsFinite(d.ConsoleHeight) || d.ConsoleHeight<80 || d.Favorites==null || d.Hidden==null || d.PinnedCharts==null ||
            new[]{d.Width,d.Height,d.SmallWidth,d.SmallHeight}.Any(v=>!double.IsFinite(v)||v<=0))
            throw new InvalidDataException("Проверьте параметры окна.");
    }
}

public partial class MainWindow
{
    private DesktopOptions _desktop = new();
    private bool _canSaveDesktop;
    private string DesktopPath => Path.Combine(Path.GetDirectoryName(CatalogPath)!,"desktop.json");
    // Initialize the desktop by configuring it and attempting to create a tray icon, disabling it on failure.
    private void InitializeDesktop()
    {
        ConfigureDesktop();
        try { CreateTray(); }
        catch(Exception ex) { Desk.Tray.IsEnabled=false; Desk.Tray.ToolTip=ex.Message; AddActivity(ex.Message); }
    }

    // Load and configure the desktop from a file, set language, bind UI actions, and rebuild sections.
    private void ConfigureDesktop()
    {
        try
        {
            _desktop=ConfigurationFile.Load(DesktopPath,()=>new DesktopOptions(),DesktopOptions.Validate,out var warning);
            _canSaveDesktop=warning==null;
            if(warning!=null) AddActivity(warning);
        }
        catch(Exception ex) { AddActivity(ex.Message); }
        UiLanguage.Select(_desktop.InterfaceLanguage);
        ConfigureView();
        Desk.Run=StartModule_Click;
        Desk.Halt=StopModule_Click;
        Desk.Mark=MarkModule;
        Desk.Query.TextChanged+=(_,_)=>RefreshDesktop();
        Desk.Hidden.Click+=(_,_)=>RefreshDesktop();
        Desk.Stars.Click+=(_,_)=>RefreshDesktop();
        Desk.Back.Click+=(_,_)=>SetDesktopMode(false,false);
        Desk.Small.Click+=(_,_)=>SetDesktopMode(true,true);
        Desk.Startup.Click+=(_,_)=>StartupOption(true);
        StartupOption(false);
        RebuildSections();
        SetDesktopMode(_desktop.Compact,_desktop.Compact,true);
    }

    // Change the interface language, update the UI, and save the new setting to the desktop configuration.
    private void ChangeLanguage(string code)
    {
        _desktop.InterfaceLanguage=code;
        UiLanguage.Select(code);
        if(SectionsNav.FirstOrDefault(tab=>tab.IsChecked==true) is {} selected)
            ActiveTitle.Text=selected==Home?"Ruun Panel":selected.Content.ToString();
        SaveDesktop();
    }

    // Toggle a module between favorites and hidden lists, rebuild sections, and save the updated
    // configuration.
    private void MarkModule(string id,bool favorite)
    {
        var set=favorite?_desktop.Favorites:_desktop.Hidden;
        if(!set.Add(id)) set.Remove(id);
        RebuildSections();
        SaveDesktop();
    }

    // Filter and display modules based on visibility, favorites, and search query, updating the UI with
    // results.
    private void RefreshDesktop()
    {
        if(Desk?.Visibility!=Visibility.Visible) return;
        var q=Desk.Query.Text.Trim();
        var rows=Modules.Where(m=>(Desk.Hidden.IsChecked==true || !_desktop.Hidden.Contains(m.Id))
            && (Desk.Stars.IsChecked!=true || _desktop.Favorites.Contains(m.Id))
            && UiLanguage.Matches($"{m.Title} {m.Id} {m.Subtitle}",q))
            .OrderByDescending(m=>_desktop.Favorites.Contains(m.Id))
            .Select(m=>new { Module=m, Star=_desktop.Favorites.Contains(m.Id)?"★":"☆",
                Toggle=_desktop.Hidden.Contains(m.Id)?"Вернуть":"Скрыть" }).ToList();
        Desk.Rows.ItemsSource=rows;
        Desk.Count.Text=$"Показано {rows.Count} из {Modules.Count}   ·   Скрыто {Modules.Count(m=>_desktop.Hidden.Contains(m.Id))}";
        var shell=_catalog.Active;
        var engine=_engines.Active;
        string Labels(IEnumerable<string> ids)=>string.Join(", ",ids.Select(id=>id==ShellProfile.ActiveEngine
            ? engine.Name : ShellProfile.Shared.GetValueOrDefault(id,id)).DefaultIfEmpty("нет дополнительных зависимостей"));
        Desk.Map.Text=$"{shell.Name} → {Labels(shell.Dependencies)}\n{engine.Name} → {Labels(engine.Dependencies)}"
            +(shell.Services.Length>0?"\nСлужбы оболочки → "+string.Join(", ",shell.Services):"");
    }

    // Open the desktop preferences page.
    private void OpenDesktop(object s,RoutedEventArgs e)=>SetDesktopMode(true,false);
    // Save window dimensions only if the window is in normal state and not in compact mode.
    private void RememberSize()
    {
        if(WindowState!=WindowState.Normal) return;
        if(_desktop.Compact) (_desktop.SmallWidth,_desktop.SmallHeight)=(Width,Height);
        else (_desktop.Width,_desktop.Height)=(Width,Height);
    }
    // Save desktop settings if allowed, including size, mode, and other state, handling exceptions on failure.
    private void SaveDesktop()
    {
        if(!_canSaveDesktop) return;
        RememberSize();
        _desktop.Folded=_folded;
        _desktop.ConsoleHeight=_consoleHeight;
        _desktop.LastTab=_desktop.RememberTab ? SectionsNav.FirstOrDefault(t=>t.IsChecked==true)?.Name ?? "Home" : "Home";
        try { ConfigurationFile.Save(DesktopPath,_desktop,DesktopOptions.Validate); }
        catch(Exception ex) { AddActivity("Не удалось сохранить параметры окна. "+ex.Message); }
    }

    // Set the desktop to compact or normal mode, adjusting window size, visibility, and UI elements
    // accordingly.
    private void SetDesktopMode(bool menu,bool compact,bool initial=false)
    {
        if(initial || compact!=_desktop.Compact)
        {
            if(!initial) RememberSize();
            WindowState=WindowState.Normal;
            _desktop.Compact=compact;
            var area=SystemParameters.WorkArea;
            MinWidth=Math.Min(compact?500:980,area.Width);
            MinHeight=Math.Min(compact?350:720,area.Height);
            Width=Math.Clamp(compact?_desktop.SmallWidth:_desktop.Width,MinWidth,area.Width);
            Height=Math.Clamp(compact?_desktop.SmallHeight:_desktop.Height,MinHeight,area.Height);
            Left=area.Left+(area.Width-Width)/2;
            Top=area.Top+(area.Height-Height)/2;
        }
        DismissNavigation(this,new RoutedEventArgs());
        FullPanel.Visibility=menu?Visibility.Collapsed:Visibility.Visible;
        Desk.Visibility=menu?Visibility.Visible:Visibility.Collapsed;
        Desk.Preferences.Visibility=Desk.Small.Visibility=Desk.Startup.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        RefreshDesktop();
        if(menu) Desk.Query.Focus();
    }

    // Restore the desktop window by showing it, normalizing its state, and bringing it to focus.
    internal void RestoreDesktop()
    {
        Show();
        if(WindowState==WindowState.Minimized) WindowState=WindowState.Normal;
        Activate();
    }

    // Create a system tray icon with context menu, handling disposal on window closure and translating labels.
    private void CreateTray()
    {
        using var stream=Application.GetResourceStream(new Uri("/AIControlPanel;component/Assets/RuunPanel.ico",UriKind.Relative)).Stream;
        var icon=new System.Drawing.Icon(stream,32,32);
        var menu=new Forms.ContextMenuStrip();
        var tray=new Forms.NotifyIcon { Icon=icon,Text="Ruun Panel",ContextMenuStrip=menu };
        Closed+=(_,_)=>{tray.Dispose();menu.Dispose();icon.Dispose();};
        menu.Items.Add("Открыть",null,(_,_)=>RestoreDesktop());
        menu.Items.Add("Уведомления",null,(_,_)=>{RestoreDesktop();OpenInbox(this,new RoutedEventArgs());});
        menu.Items.Add("Компактно",null,(_,_)=>{RestoreDesktop();SetDesktopMode(true,true);});
        menu.Items.Add("Выход",null,(_,_)=>{RestoreDesktop();Close();});
        // Update the tray menu item labels with the current language settings.
        void TranslateTray()
        {
            string[] labels=["Открыть","Уведомления","Компактно","Выход"];
            for(int i=0;i<labels.Length;i++) menu.Items[i].Text=UiLanguage.Text(labels[i]);
        }
        TranslateTray();
        UiLanguage.Changed+=TranslateTray;
        Closed+=(_,_)=>UiLanguage.Changed-=TranslateTray;
        tray.DoubleClick+=(_,_)=>RestoreDesktop();
        tray.Visible=true;
        Desk.Tray.Click+=(_,_)=>Hide();
    }

    // Modify the Windows startup registry entry to enable or disable the application at boot.
    private void StartupOption(bool change)
    {
        const string key=@"Software\Microsoft\Windows\CurrentVersion\Run", name="RuunPanel";
        var exe=Environment.ProcessPath;
        var command="\""+exe+"\"";
        try
        {
            using var read=Registry.CurrentUser.OpenSubKey(key);
            var current=read?.GetValue(name);
            bool enabled=Equals(current,command);
            bool allowed=string.Equals(Path.GetFileName(exe),"AIControlPanel.exe",StringComparison.OrdinalIgnoreCase)
                && (current==null || enabled);
            Desk.Startup.Content=enabled?"Отключить автозапуск":"Включить автозапуск";
            Desk.Startup.IsEnabled=allowed;
            Desk.Startup.ToolTip=allowed?"При входе в Windows открывается только панель. "+exe:
                "Нужен запуск через AIControlPanel.exe и свободная запись RuunPanel либо запись этой сборки.";
            if(!allowed || !change || UiDialog.Show(this,$"{Desk.Startup.Content} при входе в Windows?\n{exe}",
                "Ruun Panel",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            using var write=Registry.CurrentUser.CreateSubKey(key);
            if(!Equals(write.GetValue(name),current)) throw new InvalidOperationException("Запись изменилась.");
            if(enabled) write.DeleteValue(name); else write.SetValue(name,command);
            StartupOption(false);
        }
        catch(Exception ex) { Desk.Startup.IsEnabled=false; Desk.Startup.ToolTip=ex.Message; AddActivity(ex.Message); }
    }
}

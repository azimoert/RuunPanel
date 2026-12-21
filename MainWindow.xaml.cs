// Coordinate navigation, dashboard polling and user commands in one window. The other MainWindow partial
// files handle individual features and share this session's state.

using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Documents;
using System.Windows.Threading;
using AIControlPanel.Models;
using AIControlPanel.Services;

namespace AIControlPanel;

public partial class MainWindow : Window
{
    private readonly AppSettingsStore _settingsStore = new();
    private readonly StackManager _manager = new();
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, string> _lastIssues = new();
    private bool _refreshInProgress;
    private bool _actionInProgress;
    private DashboardSnapshot? _lastSnapshot;
    private readonly MonitorHistory _history=new();
    // Refresh monitor page if it is visible and active.
    private void ShowHistory()
    {
        if(MonitorTab.IsChecked==true && MonitorHost.Content is MonitorPage page) page.Refresh();
    }
    // Log operation duration and refresh history display.
    internal void RecordDuration(string operation,double seconds)
    {
        _history.Record(operation,seconds);
        ShowHistory();
    }
    private DateTimeOffset _lastActivity = DateTimeOffset.Now;
    private readonly string? _settingsLoadWarning;

    public ObservableCollection<ModuleViewModel> Modules { get; } = [];

    public sealed class ModuleSection : System.ComponentModel.INotifyPropertyChanged
    {
        public string Title { get; }
        public string Hint { get; }
        public ModuleViewModel[] Items { get; }
        public Visibility Controls => (Items[0].Id == "profile" || ShellGroup.LibreChat.Contains(Items[0].Id)) ? Visibility.Visible : Visibility.Collapsed;
        public string Summary => Items[0].Id=="profile" ? Items[0].State : Items.Any(m=>m.Restarting) ? "Сбой запуска" : Items.All(m => m.IsKnown)
            ? $"Запущено {Items.Count(m => m.IsRunning)}/{Items.Length}" : "Нет данных";
        public bool CanStart => Items.All(m => m.IsKnown && !m.Restarting) && Items.Any(m => m.CanStart);
        public bool CanStop => Items.Any(m => m.CanStop);
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public ModuleViewModel[] DisplayItems { get; }
        // Initialize module section with title, hint, and event handlers for status changes.
        public ModuleSection(string title, string hint, ModuleViewModel[] items, ModuleViewModel[] display)
        {
            Title = title;
            Hint = hint;
            Items = items;
            DisplayItems = display;
            if (Controls == Visibility.Visible)
                foreach (var item in items)
                    System.ComponentModel.PropertyChangedEventManager.AddHandler(item,OnStatus,nameof(ModuleViewModel.IsRunning));
        }
        private void OnStatus(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            => PropertyChanged?.Invoke(this,new(string.Empty));
    }
    public ObservableCollection<ModuleSection> Sections { get; } = [];
    private ShellCatalog _catalog = ShellCatalog.Defaults();
    private string CatalogPath => Path.Combine(Path.GetDirectoryName(_settingsStore.FilePath)!, "shells.json");
    // Update UI line showing selected catalog, engine, and model profile.
    private void UpdateProfileLine()
    {
        ProfileLine.Text=$"Выбрано · {_catalog.Active.Name} → {_engines.Active.Name}"+
            (_manager.Preferred is {} model?" → "+Path.GetFileName(model.Key):"");
    }
    // Mark module as favorite if it is in the current modules list.
    private void OverviewStar(object sender,RoutedEventArgs e)
    {
        if(sender is FrameworkElement {DataContext:ModuleViewModel m} && Modules.Contains(m)) MarkModule(m.Id,true);
    }
    // Rebuild module sections and scroll to top after filtering.
    private void FilterOverview(object sender,RoutedEventArgs e)
    {
        if(ModuleScroll==null) return;
        RebuildSections();
        ModuleScroll.ScrollToTop();
    }
    // Reset filter options and rebuild sections to refresh module overview.
    private void ResetOverview(object sender,RoutedEventArgs e)
    {
        OnlyStars.IsChecked=OnlyIssues.IsChecked=false;
        ModuleQuery.Clear();
        FilterOverview(sender,e);
    }
    // Rebuild module sections with filtering, favorites, and issue indicators.
    private void RebuildSections()
    {
        RefreshDesktop();
        Sections.Clear();
        var query=ModuleQuery.Text.Trim();
        var filtered=query.Length>0 || OnlyStars.IsChecked==true || OnlyIssues.IsChecked==true;
        UpdateProfileLine();
        foreach(var m in Modules) m.Star=_desktop.Favorites.Contains(m.Id)?"★":"☆";
        foreach (var group in Modules.GroupBy(module => SectionFor(module.Id)).OrderBy(group=>group.Key.Order))
        {
            var display=group.Where(m=>!_desktop.Hidden.Contains(m.Id)
                && (OnlyStars.IsChecked!=true || _desktop.Favorites.Contains(m.Id))
                && (OnlyIssues.IsChecked!=true || m.HasIssue)
                && UiLanguage.Matches($"{m.Title} {m.Id} {m.Subtitle} {group.Key.Title} {group.Key.Hint}",query))
                .OrderByDescending(m=>_desktop.Favorites.Contains(m.Id)).ToArray();
            if(display.Length>0 || !filtered && group.Any(m=>m.Id=="profile" || ShellGroup.LibreChat.Contains(m.Id)))
                Sections.Add(new ModuleSection(group.Key.Title,group.Key.Hint,group.ToArray(),display));
        }
        int count=Sections.Sum(g=>g.DisplayItems.Length);
        ModuleCount.Text=(count==0?"Нет совпадений":$"{count} из {Modules.Count}")+
            (Modules.Any(m=>m.HasIssue && _desktop.Hidden.Contains(m.Id))?" · есть скрытые проблемы":"");
        ModuleCount.ToolTip="Скрытые модули можно вернуть через меню панели. Групповые команды действуют на всю оболочку.";
    }
    // Save active shell catalog and refresh UI after changes are committed.
    private async Task CommitShellAsync(ShellCatalog catalog)
    {
        if (_saving || _actionInProgress || _updates?.Writing == true) throw new InvalidOperationException("Дождитесь окончания операции.");
        if (ReferenceEquals(_catalog.Active,catalog.Active))
        {
            catalog.Save(CatalogPath);
            _catalog=catalog;
            return;
        }
        _saving=true;
        Nav.IsEnabled=ShellHost.IsEnabled=false;
        _refreshTimer.Stop();
        try
        {
            while (_refreshInProgress) await Task.Delay(80);
            var active=_catalog.Active;
            if (active.Id==catalog.ActiveId &&
                (active.FilePath!=catalog.Active.FilePath || active.Kind!=catalog.Active.Kind ||
                 active.Port!=catalog.Active.Port || active.Data!=catalog.Active.Data ||
                 !active.Services.SequenceEqual(catalog.Active.Services)) &&
                Modules.Any(m=>(m.Id=="profile" || ShellGroup.LibreChat.Contains(m.Id)) && m.IsRunning))
                throw new InvalidOperationException("Сначала остановите оболочку или сохраните параметры в отдельном профиле.");
            catalog.Save(CatalogPath);
            UseShell(catalog);
            AddActivity("Активная оболочка · "+catalog.Active.Name+". Работающие процессы сохранены.");
            OverallSummary.Text="Проверяю выбранную оболочку…";
            OverallDetail.Text=catalog.Active.Name;
            _ = RefreshAsync();
        }
        finally
        {
            _saving=false;
            Nav.IsEnabled=ShellHost.IsEnabled=true;
            _refreshTimer.Start();
        }
    }

    // Group modules into sections based on their ID and provide titles and hints.
    private (int Order, string Title, string Hint) SectionFor(string id) => id switch
    {
        "engine" or "koboldcpp" or "comfyui" or "stt-local" => (1, "Локальные модели", "Текст, изображения, видео и распознавание речи"),
        _ when id=="profile" || ShellGroup.LibreChat.Contains(id) => (2, "LLM-оболочка", _catalog.Active.Name),
        "n8n" or "omniroute" => (3, "Автоматизация и интеграции", "Сценарии n8n и доступ к внешним моделям через OmniRoute"),
        _ => (6, "Другие сервисы", "Дополнительные модули стека")
    };

    // Initialize main window with settings, load shell catalog, and set up UI components.
    public MainWindow()
    {
        var loadedSettings = _settingsStore.Load();
        HostConfiguration.Apply(loadedSettings.Settings);
        var warnings=new List<string?> { loadedSettings.Warning };
        try { _catalog=ShellCatalog.LoadChecked(CatalogPath,out var warning); warnings.Add(warning); }
        catch (Exception ex) { warnings.Add("Ошибка shells.json. Выбран LibreChat. "+ex.Message); }
        _manager.Profile=_catalog.Active;
        try { _engines=EngineCatalog.LoadChecked(EnginePath,out var warning); warnings.Add(warning); }
        catch (Exception ex) { warnings.Add("Ошибка engines.json. Выбран KoboldCpp. "+ex.Message); }
        _manager.Engine=_engines.Active;
        try { _manager.GpuVae=GenerationCatalog.Load(GenerationPath,out var warning).GpuVae; warnings.Add(warning); }
        catch(Exception ex) { warnings.Add("generation.json · VAE на CPU · "+ex.Message); }
        try { _library=ModelLibrary.Load(ModelPath,out var problem); warnings.Add(problem); }
        catch(Exception ex) { warnings.Add("models.json · "+ex.Message); }
        InitializeComponent();
        foreach (var status in CreateInitialStatuses())
            Modules.Add(new ModuleViewModel(status));
        warnings.Add(RestoreLaunchChoices());
        _settingsLoadWarning=warnings.Any(w=>w!=null) ? string.Join(" · ",warnings.OfType<string>()) : null;
        ScanKoboldPresets();
        SyncModel();
        RebuildSections();
        DataContext = this;
        // Preserve the four-part file version and expose the release channel in the UI.
        var assembly=typeof(MainWindow).Assembly;
        var product=assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0];
        var version="v"+(product??assembly.GetName().Version?.ToString());
        VersionText.Text=version;
        SetupNotifications();
        FullPanel.SizeChanged+=(_,_)=>LayoutNavigation();
        LayoutNavigation();
        AddResources();
        Home.IsChecked = true;
        Dashboard.SizeChanged += (_,_) => AdjustMetrics();
        LogPanel.Expanded += (_,_) => AdjustMetrics();
        LogPanel.Collapsed += (_,_) => AdjustMetrics();
        _refreshTimer.Tick += RefreshTimer_Tick;
        _manager.EngineOutput += RecordEvent;
        LogLevel.ItemsSource=new[]{"Все уровни","Ошибки","Предупреждения","Ошибки + предупреждения","Информация"};
        LogLevel.SelectedIndex=0;
        LogSource.Items.Add("Все источники");
        LogSource.SelectedIndex=0;
        LogSource.SelectionChanged+=ConsoleFilterChanged;
        LogLevel.SelectionChanged+=ConsoleFilterChanged;
        LogSearch.TextChanged+=ConsoleFilterChanged;
        _consoleTimer.Tick += RenderConsole;
        LogPanel.Expanded += RenderConsole;
        _consoleTimer.Start();
        Retention.ItemsSource = SessionLog.Options;
        Retention.SelectedIndex = _session.Index;
        Retention.SelectionChanged += RetentionChanged;
        _cleanupTimer.Tick += (_, _) => CleanSessions(false);
        _cleanupTimer.Start();
    }

    private bool _maxConsole;
    private double _consoleHeight=128;
    // Adjust visibility of dashboard elements based on console height and panel expansion state.
    private void AdjustMetrics()
    {
        if(!LogPanel.IsExpanded) _maxConsole=false;
        var height=Dashboard.ActualHeight;
        foreach(UIElement child in Dashboard.Children)
            if(child!=LogPanel && child!=MetricsPanel)
                child.Visibility=_maxConsole || LogPanel.IsExpanded && height-_consoleHeight<495 && System.Windows.Controls.Grid.GetRow(child)==1
                    ? Visibility.Collapsed : Visibility.Visible;
        MetricsPanel.Visibility=!_desktop.ShowMetrics || _maxConsole || LogPanel.IsExpanded && height-_consoleHeight<632 ? Visibility.Collapsed : Visibility.Visible;
        Dashboard.RowDefinitions[3].Height=_maxConsole ? new GridLength(0) : new GridLength(1,GridUnitType.Star);
        Dashboard.RowDefinitions[4].Height=_maxConsole ? new GridLength(1,GridUnitType.Star) : GridLength.Auto;
        LogView.Height=_maxConsole ? double.NaN : Math.Clamp(_consoleHeight,80,Math.Max(128,height-380));
        ConsoleGrip.Visibility=_maxConsole ? Visibility.Collapsed : Visibility.Visible;
        MaxConsole.Content=_maxConsole ? "Восстановить" : "Развернуть";
    }
    // Update console height during drag and reapply layout adjustments.
    private void ConsoleDrag(object sender,System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        _consoleHeight=Math.Clamp(LogView.Height-e.VerticalChange,80,Math.Max(128,Dashboard.ActualHeight-380));
        AdjustMetrics();
    }
    // Toggle full console mode and reapply layout adjustments.
    private void MaxConsole_Click(object sender,RoutedEventArgs e)
    {
        _maxConsole=!_maxConsole;
        AdjustMetrics();
    }

    // Initialize application state, check for first run, and start refresh timer.
    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var firstRun=ProfileDiscovery.FirstRun(_settingsStore.FilePath,DesktopPath);
        InitializeDesktop();
        if(firstRun)
        {
            SetDesktopMode(false,false);
            Paths.IsChecked=true;
            if(SettingsHost.Content is SettingsWindow form) form.BeginSetup(true);
        }
        if(PanelPaths.Safe)
        {
            Title="Ruun Panel · временный профиль";
            AddActivity("Временный профиль · приложения и службы общие. Данные останутся в "+PanelPaths.Data);
        }
        else if(PanelPaths.Portable && PanelPaths.Root!=PanelPaths.Data)
            UiDialog.Show(this,"Каталог программы недоступен для записи. Данные этого пользователя хранятся в "+PanelPaths.Data,
                "Ruun Panel",MessageBoxButton.OK,MessageBoxImage.Information);
        CleanSessions(false);
        CheckPaths();
        if(_settingsLoadWarning!=null) PostNotice("Настройки панели","Проверьте конфигурацию и резервные копии",NoticeRoute.Updates,true);
        AddActivity(_settingsLoadWarning ?? (File.Exists(_settingsStore.FilePath)
            ? "Пути загружены из локального settings.json. Проверяю модули."
            : "Использую стандартные пути. Модули проверяются, ничего автоматически не запускаю."));
        await RefreshAsync();
        if (!_lifetime.IsCancellationRequested) _refreshTimer.Start();
    }

    // Cancel closing if operations are ongoing, save state, and clean up resources.
    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if(SettingsHost.Content is SettingsWindow { DownloadBusy:true } setup)
        {
            e.Cancel=true;
            Paths.IsChecked=true;
            setup.ShowDownloadNotice();
            return;
        }
        if (_updates?.Writing == true || _saving || _actionInProgress)
        {
            e.Cancel = true;
            UiDialog.Show(this, "Дождитесь окончания текущей операции.", "Ruun Panel");
            return;
        }
        if(!_restored && GenerationHost.Content is GenerationPage page && !page.ConfirmWorkClose())
        { e.Cancel=true; return; }
        if (!_restored && PendingProfileEdits
            && UiDialog.Show(this,"Есть несохранённые изменения. Закрыть панель и отбросить черновики?",
                "Ruun Panel",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)
        { e.Cancel=true; return; }
        try { if(!_restored) SaveLaunchChoices(); }
        catch (Exception ex)
        {
            if (UiDialog.Show(this, $"Не удалось сохранить выбор. {ex.Message} Закрыть без сохранения?",
                "Ruun Panel", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            { e.Cancel = true; return; }
        }
        if(!_restored) SaveDesktop();
        _refreshTimer.Stop();
        _cleanupTimer.Stop();
        RecordEvent("Ruun", "Сеанс завершён.");
        _session.Dispose();
        _consoleTimer.Stop();
        _manager.EngineOutput -= RecordEvent;
        _lifetime.Cancel();
        _lifetime.Dispose();
        // The dashboard closing must not stop background AI modules.
    }

    internal sealed record Choice(int Mode, string Preset);
    private string ChoicesPath => Path.Combine(Path.GetDirectoryName(_settingsStore.FilePath)!, "launch-options.json");
    private bool _choicesUnreadable;

    // Throw exception if launch configuration choices are invalid.
    internal static void ValidateChoices(Dictionary<string,Choice> choices)
    {
        if (choices.Values.Any(c=>c==null || c.Mode is <0 or >1 || c.Preset==null))
            throw new InvalidDataException("Повреждены параметры запуска.");
    }

    // Load and apply launch configuration choices from file or return error.
    private string? RestoreLaunchChoices()
    {
        try
        {
            _choices=ConfigurationFile.Load<Dictionary<string,Choice>>(ChoicesPath,()=>new(),ValidateChoices,out var warning);
            foreach (var m in Modules.Where(x => x.HasLaunchOptions))
            {
                if (!_choices.TryGetValue(m.IsKobold ? _engines.Active.Id : m.Id, out var item) || item is null) continue;
                m.LaunchMode = item.Mode == 1 ? 1 : 0;
                if (!string.IsNullOrWhiteSpace(item.Preset) && (m.IsKobold || m.Presets.Contains(item.Preset)))
                    m.SelectedPreset = item.Preset;
            }
            return warning;
        }
        catch (Exception)
        {
            _choicesUnreadable=true;
            return "Не удалось прочитать параметры запуска. Исходные файлы сохранены без изменений.";
        }
    }

    // Save launch configuration choices if they are readable.
    private void SaveLaunchChoices()
    {
        if (_choicesUnreadable) return;
        RememberChoices();
        ConfigurationFile.Save(ChoicesPath,_choices,ValidateChoices);
    }

    // Scan for Kobold presets and report count to activity log.
    private void FindPresets_Click(object sender, RoutedEventArgs e)
    {
        ScanKoboldPresets();
        var count = Modules.Single(m => m.IsKobold).Presets.Count(x => x.EndsWith(".kcpps", StringComparison.OrdinalIgnoreCase));
        AddActivity($"Найдено файлов .kcpps — {count}. Папка — {Path.GetDirectoryName(_manager.Engine.Location)}");
    }

    // Schedule the next dashboard status refresh.
    private async void RefreshTimer_Tick(object? sender, EventArgs e) => await RefreshAsync();
    // Refresh available presets for the current model library.
    private void ScanKoboldPresets() =>
        Modules.FirstOrDefault(m => m.IsKobold)?.ScanPresets(_manager.Engine.Location);

    // Check module paths for validity and record any issues.
    private void CheckPaths()
    {
        var q = Modules.FirstOrDefault(m => m.IsKobold);
        var preset = q?.SelectedPreset ?? q?.MissingName;
        var kobold = PathDiagnostics.Check(_manager.Engine.Name, _manager.Engine.Location);
        if (_manager.Preferred==null && kobold == null && preset != null && preset.EndsWith(".kcpps", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(preset) == preset)
            kobold = PathDiagnostics.Preset(Path.Combine(Path.GetDirectoryName(_manager.Engine.Location)!, preset));
        string?[] issues = [kobold, PathDiagnostics.Comfy(), PathDiagnostics.Docker(),
            _catalog.Active.Problem(),
            PathDiagnostics.Check("OmniRoute", HostConfiguration.OmniRouteComposeFile),
            PathDiagnostics.Check("n8n", Path.Combine(StackManager.N8nDirectory, "compose.yaml"))];
        foreach (var issue in issues.OfType<string>()) RecordEvent("Проверка путей", issue);
    }

    // Capture launch options for Kobold and ComfyUI modules.
    private void CaptureLaunchOptions()
    {
        var q = Modules.FirstOrDefault(m => m.IsKobold);
        var c = Modules.Single(m => m.Id == "comfyui");
        if (q!=null) _manager.KoboldLaunch = (q.LaunchMode == 1, q.SelectedPreset);
        _manager.ComfyLaunch = (c.LaunchMode == 1, c.Preset);
    }

    // Refresh module status and update UI with result or error.
    private async void RefreshModule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ModuleViewModel module } button || _actionInProgress) return;
        if (!Modules.Contains(module)) return;
        if (module.Id == "koboldcpp") ScanKoboldPresets();
        button.IsEnabled = false;
        try
        {
            var status = await _manager.ReadModuleAsync(module.Id, _lifetime.Token);
            if (_actionInProgress || !Modules.Contains(module)) return;
            module.Update(status);
            AddActivity($"{module.Title} · {status.State} · {status.Detail}");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AddActivity(ex.Message, Level.Error); }
        finally { button.IsEnabled = true; }
    }

    private bool _restored;
    private bool PendingEdits => PendingProfileEdits || GenerationHost.Content is GenerationPage {PendingInput:true};
    private bool PendingProfileEdits => SettingsHost.Content is SettingsWindow { HasChanges:true } || TasksHost.Content is TasksPage { Dirty:true } || AddonsHost.Content is AddonsPage { HasChanges:true } || GenerationHost.Content is GenerationPage { HasChanges:true } or GenerationPage { PendingVae:true } || EngineHost.Content is EnginesPage { HasChanges:true } || ShellHost.Content is ShellsPage { HasChanges:true };
    private UpdatesWindow? _updates;
    private bool _saving;

    private bool _folded, _drawer;
    // Adjust layout based on window width and navigation state.
    private void LayoutNavigation()
    {
        bool pinned=FullPanel.ActualWidth>=1160 && !_folded;
        if(pinned) _drawer=false;
        Workspace.Margin=new Thickness(pinned?192:0,0,0,0);
        CompactBar.Visibility=pinned?Visibility.Collapsed:Visibility.Visible;
        Sidebar.Visibility=pinned || _drawer?Visibility.Visible:Visibility.Collapsed;
        Shade.Visibility=_drawer?Visibility.Visible:Visibility.Collapsed;
        Workspace.IsEnabled=!_drawer;
    }
    // Toggle navigation drawer or fold state and update layout.
    private void ToggleNavigation(object sender,RoutedEventArgs e)
    {
        if(FullPanel.ActualWidth>=1160) _folded=!_folded;
        else _drawer=!_drawer;
        LayoutNavigation();
        if(_drawer) Nav.Children.OfType<System.Windows.Controls.RadioButton>().FirstOrDefault(b=>b.IsChecked==true)?.Focus();
    }
    // Close navigation drawer and update layout.
    private void DismissNavigation(object sender,RoutedEventArgs e)
    {
        _drawer=false;
        LayoutNavigation();
    }
    private void NavClicked(object sender,RoutedEventArgs e)=>DismissNavigation(sender,e);
    // Switch the visible page and synchronize the navigation selection.
    private void Navigate(object sender, RoutedEventArgs e)
    {
        if(sender is System.Windows.Controls.RadioButton tab) ActiveTitle.Text=tab==Home?"Ruun Panel":tab.Content.ToString();
        if(_drawer) DismissNavigation(sender,e);
        if (sender == Versions && _updates == null)
        {
            _updates = new UpdatesWindow(message => AddActivity(message));
            _updates.Completed+=(title,state,error)=>PostNotice(title,state,NoticeRoute.Updates,error);
            _updates.ConfigureMaintenance(Path.GetDirectoryName(_settingsStore.FilePath)!,
                restore => _saving || _actionInProgress || Jobs.Busy ? "Дождитесь завершения операций и очереди." :
                    restore && (PendingEdits || SettingsHost.Content is SettingsWindow {DownloadBusy:true}) ? "Сохраните или отмените правки и завершите загрузки мастера." : null,
                () => { _restored=true; Close(); });
            _updates.WritingChanged += writing =>
            {
                Desk.Rows.IsEnabled = Dashboard.IsEnabled = VramHost.IsEnabled = TasksHost.IsEnabled = AddonsHost.IsEnabled = GalleryHost.IsEnabled = GenerationHost.IsEnabled = ModelsHost.IsEnabled = EngineHost.IsEnabled = ShellHost.IsEnabled = SettingsHost.IsEnabled = !writing;
                if (!writing) ScanKoboldPresets();
            };
            UpdateHost.Content = _updates;
        }
        if (sender == Paths && SettingsHost.Content == null)
        {
            var form = new SettingsWindow(HostConfiguration.Current, _settingsStore.FilePath);
            form.ConfigureLanguages(()=>_desktop.InterfaceLanguage,ChangeLanguage);
            form.ValidationFailed += message => WriteEvent("Настройки", message, Level.Error);
            form.TransferFinished+=(title,state,error)=>PostNotice(title,state,NoticeRoute.Setup,error);
            form.CancelRequested += CloseSettings;
            form.ConfigureExistingProfiles(_engines,_catalog,StageExistingProfile);
            form.SaveRequested += () => SaveSettings(form);
            SettingsHost.Content = form;
        }
        if (sender==ShellTab && ShellHost.Content==null) ShellHost.Content=new ShellsPage(_catalog,CommitShellAsync);
        if (sender==EngineTab && EngineHost.Content==null) EngineHost.Content=new EnginesPage(_engines,CommitEngineAsync);
        InspectionHost.Visibility=sender==InspectionTab ? Visibility.Visible : Visibility.Collapsed;
        if(sender==InspectionTab) InspectionHost.Content??=new InspectionPage(this);
        OperationsHost.Visibility=sender==OperationsTab ? Visibility.Visible : Visibility.Collapsed;
        if(sender==OperationsTab)
        {
            OperationsTab.Content="Очередь";
            OperationsTab.ToolTip="Центр задач · выполнение, отмена и результаты";
            OperationsHost.Content??=new OperationsPage(this);
            ((OperationsPage)OperationsHost.Content).LoadHistory();
        }
        MonitorHost.Visibility=sender==MonitorTab ? Visibility.Visible : Visibility.Collapsed;
        if(sender==MonitorTab)
        {
            MonitorHost.Content??=new MonitorPage(_history,_desktop.PinnedCharts,SaveDesktop);
            ShowHistory();
        }
        VramHost.Visibility=sender==VramTab ? Visibility.Visible : Visibility.Collapsed;
        if(sender==VramTab) ReadVramProfiles();
        TasksHost.Visibility=sender==TasksTab ? Visibility.Visible : Visibility.Collapsed;
        if(sender==TasksTab)
        {
            TasksHost.Content??=new TasksPage(this);
            ((TasksPage)TasksHost.Content).Reload();
        }
        AddonsHost.Visibility=sender==AddonsTab ? Visibility.Visible : Visibility.Collapsed;
        if(sender==AddonsTab)
        {
            AddonsHost.Content??=new AddonsPage(this);
            ((AddonsPage)AddonsHost.Content).RefreshContext();
        }
        GalleryHost.Visibility=sender==GalleryTab ? Visibility.Visible : Visibility.Collapsed;
        if(sender==GalleryTab)
        {
            GalleryHost.Content??=new GalleryPage(this);
            ((GalleryPage)GalleryHost.Content).Refresh();
        }
        else if(GalleryHost.Content is GalleryPage oldGallery) oldGallery.Stop();
        GenerationHost.Visibility=sender==GenerationTab ? Visibility.Visible : Visibility.Collapsed;
        if(sender==GenerationTab)
        {
            GenerationHost.Content??=new GenerationPage(this);
            ((GenerationPage)GenerationHost.Content).RefreshStatus();
        }
        ModelsHost.Visibility=sender==ModelsTab ? Visibility.Visible : Visibility.Collapsed;
        if(sender==ModelsTab)
        {
            var page=new ModelsPage(this);
            ModelsHost.Content=page;
            page.Reload();
        }
        else if(ModelsHost.Content is ModelsPage oldPage) oldPage.Cancel();
        EngineHost.Visibility=sender==EngineTab ? Visibility.Visible : Visibility.Collapsed;
        ShellHost.Visibility=sender==ShellTab ? Visibility.Visible : Visibility.Collapsed;
        Dashboard.Visibility = sender == Home ? Visibility.Visible : Visibility.Collapsed;
        SettingsHost.Visibility = sender == Paths ? Visibility.Visible : Visibility.Collapsed;
        UpdateHost.Visibility = sender == Versions ? Visibility.Visible : Visibility.Collapsed;
        Links.Visibility = sender == ResourcesTab ? Visibility.Visible : Visibility.Collapsed;
    }

    // Close settings window and return to home tab.
    private void CloseSettings()
    {
        SettingsHost.Content = null;
        Home.IsChecked = true;
    }

    // Trigger preset scan, path check, and full refresh.
    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        ScanKoboldPresets();
        CheckPaths();
        await RefreshAsync(force: true);
    }

    // Save updated settings after validation and handle errors.
    private async void SaveSettings(SettingsWindow dialog)
    {
        if (_saving || _actionInProgress || _updates?.Writing == true || dialog.UpdatedSettings is not { } settings) return;
        using var savingPaths=dialog.Banner.Begin("Сохраняю пути…");
        _saving = true;
        Nav.IsEnabled = SettingsHost.IsEnabled = false;
        _refreshTimer.Stop();
        try
        {
            while (_refreshInProgress) await Task.Delay(80);
            var current = HostConfiguration.Current;
            var koboldPathChanged = !PathsEqual(current.KoboldExecutable, settings.KoboldExecutable);
            var comfyPathChanged = !PathsEqual(current.ComfyPython, settings.ComfyPython);
            var runningEngineNames = new List<string>();
            if (koboldPathChanged && _engines.Active.Id=="koboldcpp" && _engines.Active.FilePath=="" && _lastSnapshot?.Modules.FirstOrDefault(x => x.Id == "koboldcpp")?.IsRunning == true)
                runningEngineNames.Add("KoboldCpp");
            if (comfyPathChanged && _lastSnapshot?.Modules.FirstOrDefault(x => x.Id == "comfyui")?.IsRunning == true)
                runningEngineNames.Add("ComfyUI");
            if (!PathsEqual(current.LibreChatDirectory,settings.LibreChatDirectory) &&
                Modules.Any(m=>(m.Id=="stt-local" || ShellGroup.LibreChat.Contains(m.Id)) && m.IsRunning))
                throw new InvalidOperationException("Перед сменой проекта остановите службы LibreChat и STT.");
            if (runningEngineNames.Count > 0 && UiDialog.Show(this,
                    $"Сейчас работают {string.Join(" и ", runningEngineNames)}. После смены EXE панель может не распознать уже запущенный процесс по старому пути. Сохранить новые пути всё равно?",
                    "Изменение пути работающего модуля", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            _settingsStore.Save(settings);
            HostConfiguration.Apply(settings);
            if (EngineHost.Content is EnginesPage enginePage) enginePage.RefreshLocation();
            if (ShellHost.Content is ShellsPage page) page.RefreshLocation();
            CloseSettings();
            ScanKoboldPresets();
            await RefreshAsync();
            AddActivity("Рабочие пути сохранены; настройки применены к последующим проверкам и запускам.");
        }
        catch (Exception ex)
        {
            dialog.Banner.Error(ex.Message);
            AddActivity($"Не удалось сохранить рабочие пути: {ex.Message}");
            UiDialog.Show(this, ex.Message, "Не удалось сохранить настройки", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _saving = false;
            Nav.IsEnabled = SettingsHost.IsEnabled = true;
            _refreshTimer.Start();
        }
    }

    // Fetch dashboard snapshot, update UI, and handle refresh errors.
    private async Task RefreshAsync(bool force = false)
    {
        if (_refreshInProgress || _lifetime.IsCancellationRequested)
            return;
        _refreshInProgress = true;
        try
        {
            var snapshot = await _manager.ReadDashboardAsync(_lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            if(_refreshFailed) PostNotice("Мониторинг","Связь восстановлена",NoticeRoute.Inspection);
            _refreshFailed=false;
            _lastSnapshot = snapshot;
            _history.Add(snapshot);
            ShowHistory();
            var statuses = snapshot.Modules.ToDictionary(x => x.Id, StringComparer.OrdinalIgnoreCase);
            bool issuesChanged=false;
            foreach (var module in Modules)
            {
                if (statuses.TryGetValue(module.Id, out var status))
                {
                    if (status.Health is ModuleHealth.Warning or ModuleHealth.Unknown || status.Detail.StartsWith("[CONTAINER_MISSING]"))
                    {
                        var issue = status.ContainerOnly ? status.State : $"{status.State} · {status.Detail}";
                        if (!_lastIssues.TryGetValue(module.Id, out var previous) || previous != issue)
                            WriteEvent(module.Title, issue, Classify(issue) == Level.Info ? (status.Health == ModuleHealth.Unknown ? Level.Error : Level.Warning) : null);
                        _lastIssues[module.Id] = issue;
                    }
                    else if (_lastIssues.Remove(module.Id) && status.Health is ModuleHealth.Online or ModuleHealth.Busy)
                        RecordEvent(module.Title, "[RECOVERED] Связь восстановлена.");
                    bool priorIssue=module.HasIssue;
                    module.Update(status);
                    issuesChanged |= priorIssue!=module.HasIssue && (OnlyIssues.IsChecked==true || _desktop.Hidden.Contains(module.Id));
                }
            }
            if(issuesChanged) RebuildSections();
            if(AddonsHost.Content is AddonsPage addons && AddonsTab.IsChecked==true) addons.RefreshContext();
            if(GenerationHost.Content is GenerationPage generation) generation.RefreshStatus();
            OverallSummary.Text = snapshot.Summary;
            OverallDetail.Text = snapshot.SummaryDetail;
            OverallDot.Fill = snapshot.Summary switch
            {
                "Ядро ИИ работает" => (Brush)FindResource("GreenBrush"),
                "Нет готовых основных модулей" => (Brush)FindResource("RedBrush"),
                _ => (Brush)FindResource("AmberBrush"),
            };
            LastRefresh.Text = $"Обновлено {snapshot.System.CapturedAt:HH:mm:ss}";
            UpdateSystemMetrics(snapshot.System);
            if(VramTab.IsChecked==true) UpdateVram();
            if(ModelsTab.IsChecked==true && ModelsHost.Content is ModelsPage models) models.UpdateBudget();
            if (force)
                AddActivity("Состояние модулей обновлено.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if(VramTab.IsChecked==true) UpdateVram();
            if(!_refreshFailed) PostNotice("Мониторинг","Не удалось прочитать состояние",NoticeRoute.Inspection,true);
            _refreshFailed=true;
            _history.Gap(DateTimeOffset.Now);
            ShowHistory();
            OverallSummary.Text = "Не удалось прочитать состояние";
            OverallDetail.Text = ex.Message;
            OverallDot.Fill = (Brush)FindResource("AmberBrush");
            LastRefresh.Text = $"Проверка {DateTime.Now:HH:mm:ss}";
            if ((DateTimeOffset.Now - _lastActivity).TotalSeconds > 8)
                AddActivity($"Ошибка проверки состояния: {ex.Message}");
        }
        finally
        {
            _refreshInProgress = false;
        }
    }

    // Update system metrics display with GPU, disk, and memory usage.
    private void UpdateSystemMetrics(SystemSnapshot system)
    {
        var gpuUtil = system.GpuPercent is { } utilization ? $"{utilization:0}%" : "—";
        GpuValue.Text = FreeGpu is double available
            ? $"Свободно {available:0.00} GiB"
            : gpuUtil;
        GpuDetail.Text = string.Join(" · ", new[]
        {
            system.GpuName,
            system.GpuMemoryUsedBytes is { } taken && system.GpuMemoryTotalBytes is { } capacity ? $"VRAM {FormatGiB(taken)} / {FormatGiB(capacity)} GiB" : null,
            $"нагрузка {gpuUtil}",
            system.GpuTemperatureC is { } temp ? $"{temp:0} °C" : null
        }.Where(x => !string.IsNullOrWhiteSpace(x)));

        CpuValue.Text = system.CpuPercent is { } cpu ? $"{cpu:0}%" : "Собираю данные…";
        RamValue.Text = system.MemoryUsedBytes is { } memoryUsed && system.MemoryTotalBytes is { } memoryTotal
            ? $"{FormatGiB(memoryUsed)} / {FormatGiB(memoryTotal)} GiB"
            : "—";
        RamDetail.Text = system.MemoryUsedBytes is { } ramUsed && system.MemoryTotalBytes is { } ramTotal
            ? $"Свободно {FormatGiB(ramTotal - ramUsed)} GiB"
            : "Физическая память";
        DiskValue.Text = $"{PanelPaths.SystemDrive} {FormatFree(system.CDriveFreeBytes)}";
        if(!PanelPaths.SystemDrive.Equals(PanelPaths.ProjectDrive,StringComparison.OrdinalIgnoreCase))
            DiskValue.Text+=$"\n{PanelPaths.ProjectDrive} {FormatFree(system.FDriveFreeBytes)}";
    }

    // Delegate startup to the selected frontend group.
    private async void StartShell_Click(object sender, RoutedEventArgs e) =>
        await RunModuleActionAsync(_catalog.Active.Group.Id, ModuleAction.Start);

    // Use the group shutdown path for the active frontend.
    private async void StopShell_Click(object sender, RoutedEventArgs e) =>
        await RunModuleActionAsync(_catalog.Active.Group.Id, ModuleAction.Stop);

    // Start the selected module if the sender is valid and the module exists.
    private async void StartModule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id, DataContext: ModuleViewModel vm } && Modules.Contains(vm))
            await RunModuleActionAsync(id, ModuleAction.Start);
    }

    // Stop the selected module after confirming if it might interrupt ComfyUI.
    private async void StopModule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id, DataContext: ModuleViewModel vm } || !Modules.Contains(vm))
            return;
        var interrupt = id == "comfyui" && IsComfyBusy();
        if (interrupt && UiDialog.Show(this,
                "Очередь ComfyUI занята или недоступна. Остановка может прервать задание. Остановить ComfyUI?",
                "Подтвердите остановку", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        await RunModuleActionAsync(id, ModuleAction.Stop, interrupt);
    }

    // Restart the selected module after confirming if it might interrupt ComfyUI.
    private async void RestartModule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string id, DataContext: ModuleViewModel vm } || !Modules.Contains(vm))
            return;
        var interrupt = id == "comfyui" && IsComfyBusy();
        if (interrupt && UiDialog.Show(this,
                "Очередь ComfyUI занята или недоступна. Перезапуск может прервать задание. Продолжить?",
                "Подтвердите перезапуск", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        await RunModuleActionAsync(id, ModuleAction.Restart, interrupt);
    }

    // Release ComfyUI memory if the user confirms and the queue is empty.
    private async void ReleaseMemory_Click(object sender, RoutedEventArgs e)
    {
        if(AskMemory("Выгрузить модели ComfyUI при пустой очереди? При следующем запросе потребуется повторная загрузка.\n"+ProfileLinks("comfyui")))
            await RunModuleActionAsync("comfyui", ModuleAction.ReleaseMemory);
    }

    internal string AddonPath=>Path.Combine(Path.GetDirectoryName(_settingsStore.FilePath)!,"modules.json");
    // Execute an addon action after checking compatibility and permissions.
    internal async Task<string> ExecuteAddonAsync(AddonCatalog catalog,string id,string action)
    {
        CheckModelAction();
        var p=catalog.Get(id);
        if(action is not ("check" or "chosen") && p.BuiltIn)
        {
            if(!p.Managed || (p.LibreOnly && (!_manager.Profile.Libre || action=="restart")))
                throw new InvalidOperationException("Команда недоступна для выбранной оболочки.");
            await RunModuleActionAsync(id,action switch
            {
                "start"=>ModuleAction.Start,"stop"=>ModuleAction.Stop,"restart"=>ModuleAction.Restart,
                _=>throw new InvalidOperationException("Неизвестная команда.")
            });
            return await _manager.CheckAddonsAsync(catalog,id,_lifetime.Token);
        }
        _actionInProgress=true;
        Nav.IsEnabled=false;
        try
        {
            if(action is "check" or "chosen") return await _manager.CheckAddonsAsync(catalog,action=="chosen" ? null : id,_lifetime.Token);
            var result=await _manager.ChangeAddonAsync(catalog,id,action,_lifetime.Token);
            AddActivity(result);
            return result;
        }
        finally { Nav.IsEnabled=true; _actionInProgress=false; }
    }

    internal string GenerationPath=>Path.Combine(Path.GetDirectoryName(_settingsStore.FilePath)!,"generation.json");
    // Repeat a generation job using the active generation page.
    internal async Task<bool> RepeatGenerationAsync(GenerationJob job,string? prompt=null,Dictionary<string,string>? parameters=null)
    {
        CheckModelAction();
        GenerationHost.Content??=new GenerationPage(this);
        return await ((GenerationPage)GenerationHost.Content).RepeatAsync(job,prompt,parameters);
    }

    // Refresh the gallery if the gallery tab is active and the page exists.
    internal void RefreshGallery()
    {
        if(GalleryTab.IsChecked==true && GalleryHost.Content is GalleryPage page) page.Refresh();
    }

    internal Task StartGenerationServerAsync()=>RunModuleActionAsync("comfyui",ModuleAction.Start);
    // Queue a generation plan after confirming memory availability.
    internal async Task<string> QueueGenerationAsync(GenerationPlan plan)
    {
        CheckModelAction();
        if(!ConfirmGenerationMemory(plan)) throw new InvalidOperationException("Отправка отменена до загрузки моделей.");
        _actionInProgress=true;
        Nav.IsEnabled=false;
        SetModulesBusy(true);
        try
        {
            var id=await _manager.SubmitGenerationAsync(plan,_lifetime.Token);
            AddActivity("ComfyUI · принято задание "+id);
            return id;
        }
        finally
        {
            SetModulesBusy(false);
            Nav.IsEnabled=true;
            _actionInProgress=false;
        }
    }

    // Run a module action if no action is in progress and conditions are met.
    private async Task RunModuleActionAsync(string id, ModuleAction action, bool interruptComfyQueue = false)
    {
        if (_actionInProgress)
            return;
        if(action is ModuleAction.Start or ModuleAction.Restart &&
            (id==_manager.Engine.ModuleId || id==_catalog.Active.Group.Id && _catalog.Active.Dependencies.Contains(ShellProfile.ActiveEngine)) &&
            !ConfirmEngineBudget()) return;
        if(action is ModuleAction.Stop or ModuleAction.Restart)
        {
            var key=id=="engine" ? ShellProfile.ActiveEngine : id;
            if(ShellProfile.Shared.TryGetValue(key,out var name))
            {
                var links=ProfileLinks(key,out var warn);
                if(warn &&
                   !AskMemory($"{name} · {links}\nСвязанные клиенты могут прервать запросы. Продолжить?")) return;
            }
        }
        CaptureLaunchOptions();
        _actionInProgress = true;
        UpdateHost.IsEnabled = VramHost.IsEnabled = TasksHost.IsEnabled = AddonsHost.IsEnabled = GalleryHost.IsEnabled = GenerationHost.IsEnabled = ModelsHost.IsEnabled = EngineHost.IsEnabled = ShellHost.IsEnabled = SettingsHost.IsEnabled = false;
        var module = Modules.FirstOrDefault(x => x.Id == id);
        module?.SetActionRunning(true);
        SetModulesBusy(true);
        AddActivity(GetActionProgress(id, action));
        var operation=new Operation((action switch {ModuleAction.Start=>"Запуск",ModuleAction.Stop=>"Остановка",ModuleAction.Restart=>"Перезапуск",_=>"Выгрузка"})+
            " · "+(module?.Title??_catalog.Active.Name),""){State="Выполнение"};
        Track(operation);
        try
        {
            if(action is ModuleAction.Stop or ModuleAction.Restart &&
                (id==_catalog.Active.Group.Id || Addon.Standard().Any(a=>a.Id==id)))
            {
                var addons=AddonCatalog.Load(AddonPath,out _);
                foreach(var target in Addon.Standard().Where(a=>a.Id==id ||
                    (a.LibreOnly && _catalog.Active.Libre && id==_catalog.Active.Group.Id)))
                    await _manager.GuardAddonConsumersAsync(addons,target.Id,_lifetime.Token);
            }
            var result = action switch
            {
                ModuleAction.Start => await _manager.StartModuleAsync(id, _lifetime.Token),
                ModuleAction.Stop => await _manager.StopModuleAsync(id, interruptComfyQueue, _lifetime.Token),
                ModuleAction.Restart => await _manager.RestartModuleAsync(id, interruptComfyQueue, _lifetime.Token),
                ModuleAction.ReleaseMemory => await _manager.ReleaseComfyMemoryAsync(_lifetime.Token),
                _ => throw new ArgumentOutOfRangeException(nameof(action))
            };
            operation.State="Готово";
            operation.Detail=result;
            AddActivity(result);
        }
        catch (Exception ex)
        {
            operation.State="Ошибка";
            operation.Detail=Diagnostics.Explain(ex);
            AddActivity($"{id} · {action} · {Diagnostics.Explain(ex)}", Level.Error);
            UiDialog.Show(this, Diagnostics.Explain(ex), "Ruun Panel", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            operation.Finished=DateTime.UtcNow;
            NotifyOperation(operation);
            module?.SetActionRunning(false);
            while (_refreshInProgress) await Task.Delay(80);
            _actionInProgress = false;
            UpdateHost.IsEnabled = VramHost.IsEnabled = TasksHost.IsEnabled = AddonsHost.IsEnabled = GalleryHost.IsEnabled = GenerationHost.IsEnabled = ModelsHost.IsEnabled = EngineHost.IsEnabled = ShellHost.IsEnabled = SettingsHost.IsEnabled = true;
            SetModulesBusy(false);
            await RefreshAsync();
        }
    }

    // Check if ComfyUI is running and busy based on its status.
    private bool IsComfyBusy()
    {
        var status = _lastSnapshot?.Modules.FirstOrDefault(x => x.Id == "comfyui");
        return status is { IsRunning: true, Health: ModuleHealth.Busy or ModuleHealth.Warning };
    }

    // Set all modules to busy or not based on the provided state.
    private void SetModulesBusy(bool busy)
    {
        foreach (var item in Modules)
            item.SetActionRunning(busy);
    }

    // Generate a progress message for a module action based on its type.
    private string GetActionProgress(string id, ModuleAction action)
    {
        var module = Modules.FirstOrDefault(x => x.Id == id);
        if (id == _catalog.Active.Group.Id)
            return $"Оболочка · {_catalog.Active.Name} · {action}";
        var name = module?.Title ?? id;
        return action switch
        {
            ModuleAction.Start when id is "koboldcpp" or "engine" => $"Запускаю {_manager.Engine.Name}, затем проверю API модели.",
            ModuleAction.Start when id == "comfyui" => "Запускаю ComfyUI и проверю его API.",
            ModuleAction.Start when id == "omniroute" => "Запускаю OmniRoute и его Redis-контейнер через отдельный Compose-проект.",
            ModuleAction.Start => $"Запускаю Docker-сервис «{name}» через Compose, без пересоздания контейнера.",
            ModuleAction.Stop when id == "omniroute" => "Останавливаю OmniRoute и Redis. Данные провайдеров остаются в локальном хранилище.",
            ModuleAction.Stop => $"Останавливаю только модуль «{name}».",
            ModuleAction.Restart => $"Перезапускаю модуль «{name}».",
            ModuleAction.ReleaseMemory => "Проверяю очередь ComfyUI и прошу выгрузить его модели из VRAM.",
            _ => "Выполняю выбранное действие."
        };
    }

    private static readonly string SessionFolder = Path.Combine(HostConfiguration.LogDirectory, "sessions");
    private readonly SessionLog _session = new(SessionFolder);
    private readonly DispatcherTimer _cleanupTimer = new() { Interval = TimeSpan.FromHours(1) };

    // Change log retention settings after confirming deletion of old logs.
    private void RetentionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var index = Retention.SelectedIndex;
        if (index < 0 || index == _session.Index) return;
        try
        {
            if (index != 0 && UiDialog.Show(this,
                $"Удалять завершённые журналы старше выбранного срока ({Retention.SelectedItem})? Первая очистка пройдёт сразу.",
                "Хранение журналов", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            _session.SetPolicy(index);
            AddActivity($"Хранение журналов · {Retention.SelectedItem}");
            CleanSessions(false);
        }
        catch (Exception ex) { AddActivity($"Не удалось сохранить срок хранения · {ex.Message}"); }
        finally { Retention.SelectedIndex = _session.Index; }
    }

    // Open the session folder in the file explorer.
    private void OpenLogs_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(SessionFolder) { UseShellExecute = true }); }
        catch (Exception ex) { AddActivity(ex.Message, Level.Error); }
    }

    // Delete all session logs after confirming the action.
    private void DeleteLogs_Click(object sender, RoutedEventArgs e)
    {
        if (UiDialog.Show(this, "Удалить безвозвратно все доступные журналы сеансов Ruun, включая текущий? Экран консоли очистится, запись продолжится в новом файле. Старые отдельные логи движков останутся.",
            "Удаление журналов", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        CleanSessions(true);
    }

    // Serialize cleanup with log writes and reset the console for a full purge.
    private void CleanSessions(bool all)
    {
        try
        {
            lock (_entries)
            {
                var result = _session.Clean(all);
                if (all) { ResetConsole(); }
                if (all || result.Deleted + result.Skipped > 0)
                    AddActivity($"Журналы сеансов · удалено {result.Deleted}, пропущено {result.Skipped}.");
            }
        }
        catch (Exception ex) { AddActivity($"Ошибка очистки журналов · {ex.Message}"); }
    }

    private readonly DispatcherTimer _consoleTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private enum Level { Info, Warning, Error }
    private sealed record Entry(long Number, string Text, Level Level,string Source);
    private readonly Queue<Entry> _entries = new();
    private long _number, _errors, _warnings, _rendered;
    private bool _countsDirty;
    private static readonly Brush WarningColor = new SolidColorBrush(Color.FromRgb(255, 215, 92));

    // Classify a log message into an error, warning, or info level.
    private static Level Classify(string message)
    {
        if (message.StartsWith("[RECOVERED]")) return Level.Info;
        if (message.Contains("[MODEL_NOT_READY]") || message.Contains("[QUEUE_BUSY]") || message.Contains("[HTTP_429]"))
            return Level.Warning;
        if (System.Text.RegularExpressions.Regex.IsMatch(message, @"\[(?:[A-Z]+_[A-Z0-9_]+|TIMEOUT)\]|(?i:\b(error|fatal|critical|failed|exception|traceback|ошибка|сбой)\b|\w+(?:Error|Exception):|не удалось|не завершён)"))
            return Level.Error;
        if (System.Text.RegularExpressions.Regex.IsMatch(message, @"(?i)\b(warn|warning|предупреждение|внимание)\b|\w+Warning:|дождитесь|индексация не проверена"))
            return Level.Warning;
        return Level.Info;
    }

    // Reset the console by clearing entries and counters.
    private void ResetConsole()
    {
        _entries.Clear();
        _errors = _warnings = 0;
        _consoleDirty = _countsDirty = true;
    }
    private bool _consoleDirty;

    private void RecordEvent(string source, string message) => WriteEvent(source, message, null);

    // Write a log event with classification and formatting.
    private void WriteEvent(string source, string message, Level? severity)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        var line = message.Length > 2000 ? message[..2000] + "…" : message;
        var level = severity ?? Classify(line);
        if (System.Text.RegularExpressions.Regex.IsMatch(line, @"(?i)authorization|bearer\s|api[-_ ]?key|password|token[\s""']*[:=]|api[-_ ]?token|private[-_ ]?key|passwd|secret|cookie|sk-[\w-]{12,}|://[^/\s]+@"))
            line = "[Скрыто потенциально конфиденциальное сообщение]";
        lock (_entries)
        {
            if (_entries.Count >= 500) _entries.Dequeue();
            var entry = $"{DateTime.Now:HH:mm:ss} [{source}] {line.TrimEnd()}";
            _entries.Enqueue(new Entry(++_number, entry, level,source));
            if (level == Level.Error) _errors++;
            if (level == Level.Warning) _warnings++;
            _countsDirty = true;
            _session.Write(entry);
            _consoleDirty = true;
        }
    }

    private bool _filterChanged;
    // Mark the console as dirty when filters change.
    private void ConsoleFilterChanged(object sender,RoutedEventArgs e)
    {
        _filterChanged=true;
        lock(_entries) _consoleDirty=true;
    }
    // Reset log filters to default and re-render the console.
    private void ResetFilters_Click(object sender,RoutedEventArgs e)
    {
        LogLevel.SelectedIndex=LogSource.SelectedIndex=0;
        LogSearch.Clear();
        RenderConsole(sender,e);
    }
    // Render the console with filtered entries and update UI elements.
    private void RenderConsole(object? sender, EventArgs e)
    {
        if (_session.Error is string error)
        {
            LogFailure.Text = "Ошибка записи журнала";
            LogPanel.ToolTip = error;
        }
        Entry[] pending,buffer;
        long first;
        lock (_entries)
        {
            if (_countsDirty)
            {
                ErrorBadge.Text = $"Ошибки · {_errors}";
                WarningBadge.Text = $"Предупреждения · {_warnings}";
                _countsDirty = false;
            }
            if (!LogPanel.IsExpanded || !_consoleDirty) return;
            first = _entries.TryPeek(out var oldest) ? oldest.Number : _number + 1;
            buffer=_entries.ToArray();
            _consoleDirty = false;
        }
        var sources=buffer.Select(x=>x.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for(int i=LogSource.Items.Count-1;i>0;i--)
            if(i!=LogSource.SelectedIndex && !sources.Contains((string)LogSource.Items[i])) LogSource.Items.RemoveAt(i);
        foreach(var name in sources)
            if(!LogSource.Items.Contains(name)) LogSource.Items.Add(name);
        var source=LogSource.SelectedIndex>0 ? LogSource.SelectedItem as string : null;
        var query=LogSearch.Text.Trim();
        var level=LogLevel.SelectedIndex;
        var matches=buffer.Where(x=>(source==null || x.Source.Equals(source,StringComparison.OrdinalIgnoreCase)) &&
            (level switch {1=>x.Level==Level.Error,2=>x.Level==Level.Warning,3=>x.Level!=Level.Info,4=>x.Level==Level.Info,_=>true}) &&
            x.Text.Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        LogCount.Text=$"{matches.Length} / {buffer.Length}";
        pending=_filterChanged ? matches : matches.Where(x=>x.Number>_rendered).ToArray();
        var offset = LogView.VerticalOffset;
        var blocks = LogView.Document.Blocks;
        LogView.BeginChange();
        try
        {
            if(_filterChanged){blocks.Clear();_filterChanged=false;}
            while (blocks.FirstBlock is { } block && (block.Tag is not long id || id < first))
                blocks.Remove(block);
            foreach (var item in pending)
            {
                var color = item.Level switch
                {
                    Level.Error => (Brush)FindResource("RedBrush"),
                    Level.Warning => WarningColor,
                    _ => LogView.Foreground
                };
                blocks.Add(new Paragraph(new Run(item.Text))
                {
                    Tag = item.Number, Foreground = color, Margin = new Thickness(0, 0, 0, 2)
                });
                _rendered = item.Number;
            }
        }
        finally { LogView.EndChange(); }
        if (AutoScroll.IsChecked == true && LogView.Selection.IsEmpty) LogView.ScrollToEnd();
        else LogView.ScrollToVerticalOffset(offset);
    }

    // Clear the console entries and trigger rendering after a click event.
    private void ClearConsole_Click(object sender, RoutedEventArgs e)
    {
        lock (_entries) { ResetConsole(); }
        RenderConsole(sender, e);
    }

    // Log an activity message with optional level and update the activity display.
    private void AddActivity(string message, Level? level = null)
    {
        WriteEvent("Ruun", message, level);
        _lastActivity = DateTimeOffset.Now;
        ActivityText.Text = $"{DateTime.Now:HH:mm:ss} · {message}";
    }

    // Generate a list of initial module statuses with default unknown health and messages.
    private IReadOnlyList<ModuleStatus> CreateInitialStatuses()
    {
        var items = new List<ModuleStatus>
        {
            InitialEngineStatus(),
            new("comfyui", "Генерация изображений и видео", "ComfyUI · локальные workflow", ModuleHealth.Unknown, "Проверяю…", "Порт 8188 · локальные workflow", false),
            new("n8n", "Автоматизация", "n8n · отдельный запуск", ModuleHealth.Unknown, "Проверяю…", "localhost:5678", false),
            new("omniroute", "Внешние модели", "OmniRoute · выбор провайдера вручную", ModuleHealth.Unknown, "Проверяю…", "Порт 20128 · API защищён ключом", false),
        };
        if (!_catalog.Active.Libre) items.Add(new("profile",_catalog.Active.Name,_catalog.Active.Kind,ModuleHealth.Unknown,"Проверяю…","",false));
        items.AddRange(HostConfiguration.DockerModules.Where(x=>_catalog.Active.Libre || x.Id=="stt-local").Select(x =>
            new ModuleStatus(x.Id, x.Title, x.Subtitle, ModuleHealth.Unknown, "Проверяю…", $"Docker Compose · {x.Service}", false)));
        return items;
    }

    private static string FormatGiB(ulong bytes) => (bytes / (1024d * 1024d * 1024d)).ToString("0.0", CultureInfo.InvariantCulture);
    private static string FormatFree(long? bytes) => bytes is { } value ? $"{value / (1024d * 1024d * 1024d):0.0} GiB" : "—";
    // Compare local paths using Windows case rules.
    private static bool PathsEqual(string left, string right) => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private enum ModuleAction { Start, Stop, Restart, ReleaseMemory }
    // Replace the current module list with new statuses from the provided catalog.
    private void UseShell(ShellCatalog catalog)
    {
        _catalog=catalog;
        _manager.Profile=catalog.Active;
        foreach (var old in Modules.Where(m => m.Id=="profile" || ShellGroup.LibreChat.Contains(m.Id)).ToList())
        {
            _lastIssues.Remove(old.Id);
            Modules.Remove(old);
        }
        foreach (var item in CreateInitialStatuses().Where(m => m.Id=="profile" || ShellGroup.LibreChat.Contains(m.Id)))
            Modules.Add(new ModuleViewModel(item));
        RebuildSections();
    }
}


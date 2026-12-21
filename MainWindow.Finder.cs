// Route keyboard commands and search results to existing panel views. Respect modal overlays, active edits
// and controls that own keyboard input.

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AIControlPanel;

public partial class MainWindow
{
    public static readonly DependencyProperty DenseRowsProperty =
        DependencyProperty.Register(nameof(DenseRows),typeof(bool),typeof(MainWindow),new PropertyMetadata(false));
    public bool DenseRows { get => (bool)GetValue(DenseRowsProperty); set => SetValue(DenseRowsProperty,value); }

    private IEnumerable<RadioButton> SectionsNav => Nav.Children.OfType<RadioButton>();
    private sealed record Hit(string Label,string Kind,string Keywords,Action Open,string? Id=null);
    private IInputElement? _previousFocus;
    private List<Hit> _hits=[];

    // Open the finder panel, populate it with searchable items, and focus on the search input.
    private void OpenFinder(object sender,RoutedEventArgs e)
    {
        if(Finder.Visibility==Visibility.Visible) return;
        _previousFocus=Keyboard.FocusedElement;
        _hits=SectionsNav.Select(tab=>new Hit(tab.Content.ToString()!,"Раздел",$"{tab.Name} {tab.ToolTip}",()=>Jump(tab))).ToList();
        _hits.Add(new("Язык / Language","Languages","English Russian русский английский language",()=>{
            Jump(Paths);
            if(SettingsHost.Content is SettingsWindow page) page.InterfaceLanguage.Focus();
        }));
        _hits.Add(new("Справка","F1","помощь начало работы",()=>OpenAbout(0)));
        _hits.Add(new("Ссылки на проекты","О программе","сайты GitHub зависимости",()=>OpenAbout(1)));
        _hits.Add(new("История версий","О программе","журнал изменений changelog",()=>OpenAbout(2)));
        _hits.Add(new("Лицензия MIT","О программе","автор azimoert",()=>OpenAbout(3)));
        foreach(var profile in _engines.Profiles)
            _hits.Add(new(profile.Name,"Профиль движка",profile.Kind,()=>{
                Jump(EngineTab);
                if(EngineHost.Content is EnginesPage page) ShowProfile(page.Profiles,profile);
            }));
        foreach(var profile in _catalog.Profiles)
            _hits.Add(new(profile.Name,"Профиль оболочки",profile.Kind,()=>{
                Jump(ShellTab);
                if(ShellHost.Content is ShellsPage page) ShowProfile(page.Profiles,profile);
            }));
        _hits.Add(new("Интерфейс и клавиши","Настройка","персонализация вид плотность показатели последняя вкладка горячие клавиши",()=>{
            SetDesktopMode(true,false);
            Desk.Preferences.IsExpanded=true;
            Desk.Dense.Focus();
        }));
        _hits.Add(new("Меню панели","Переход","трей автозапуск скрытые избранное справка зависимости",()=>SetDesktopMode(true,false)));
        _hits.Add(new("Компактный режим","Переход","малое окно",()=>SetDesktopMode(true,true)));
        _hits.Add(new("Уведомления","Ctrl+J","центр событий непрочитанные ошибки результаты",()=>OpenInbox(this,new RoutedEventArgs())));
        _hits.Add(new("Консоль","Ctrl+L","журнал логи события ошибки",OpenConsole));
        foreach(var m in Modules)
            _hits.Add(new($"{m.Title} · {m.Id}",_desktop.Hidden.Contains(m.Id)?"Скрытый модуль":"Модуль",$"{m.Id} {m.Subtitle} {m.State}",()=>{
                SetDesktopMode(true,_desktop.Compact);
                Desk.Stars.IsChecked=false;
                Desk.Hidden.IsChecked=_desktop.Hidden.Contains(m.Id);
                Desk.Query.Text=m.Id;
                RefreshDesktop();
                Desk.Query.SelectAll();
            },m.Id));
        Finder.Visibility=Visibility.Visible;
        FinderQuery.Clear();
        FindMatches(this,e);
        FinderQuery.Focus();
    }

    // Select and scroll to a specific profile item in the list box if it exists.
    private static void ShowProfile(ListBox list,object profile)
    {
        if(!list.Items.Contains(profile)) return;
        list.SelectedItem=profile;
        list.ScrollIntoView(profile);
    }

    // Search for matches in the finder based on the query, updating the UI with results and hints.
    private void FindMatches(object sender,RoutedEventArgs e)
    {
        if(Matches==null) return;
        var q=FinderQuery.Text.Trim();
        var words=q.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        var found=_hits.Where(h=>words.All(word=>UiLanguage.Matches($"{h.Label} {h.Kind} {h.Keywords}",word)))
            .OrderByDescending(h=>h.Label.Equals(q,StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(h=>string.Equals(h.Id,q,StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(h=>h.Label.StartsWith(q,StringComparison.OrdinalIgnoreCase)).ToList();
        Matches.ItemsSource=found;
        Matches.SelectedIndex=found.Count>0?0:-1;
        if(found.Count>0) Matches.ScrollIntoView(found[0]);
        FinderHint.Text=found.Count==0?"Нет совпадений. Попробуйте другое название.":
            $"Найдено {found.Count}   ·   ↑ ↓ выбор   ·   Enter открыть   ·   Без запуска и смены профиля";
    }

    // Close the finder panel and return focus to the previously focused UI element.
    private void CancelFinder(object sender,RoutedEventArgs e)
    {
        Finder.Visibility=Visibility.Collapsed;
        if(_previousFocus is UIElement {IsVisible:true,IsEnabled:true} target) target.Focus();
        _previousFocus=null;
        e.Handled=true;
    }

    // Close search and invoke the selected command.
    private void ChooseHit(object sender,RoutedEventArgs e)
    {
        if(!Nav.IsEnabled || _actionInProgress || _saving || _updates?.Writing==true)
        {
            FinderHint.Text="Дождитесь завершения операции.";
            return;
        }
        var hit=(sender as ListBoxItem)?.Content as Hit ?? Matches.SelectedItem as Hit;
        if(hit==null) return;
        CancelFinder(sender,e);
        hit.Open();
    }

    // Reveal the selected desktop tab and move focus to it.
    private void Jump(RadioButton tab)
    {
        if(Desk.Visibility==Visibility.Visible) SetDesktopMode(false,false);
        DismissNavigation(this,new RoutedEventArgs());
        tab.IsChecked=true;
        if(tab.IsVisible) tab.BringIntoView();
    }

    // Open the console if navigation is enabled and no operations are in progress.
    private void OpenConsole()
    {
        if(!Nav.IsEnabled || _updates?.Writing==true || _actionInProgress || _saving) return;
        Jump(Home);
        LogPanel.IsExpanded=true;
        // Materialize the newly visible input before routing the first keystroke.
        LogPanel.UpdateLayout();
        LogSearch.Focus();
        LogSearch.SelectAll();
    }

    // Return the appropriate search box based on the visible panel and context.
    private TextBox? LocalSearch()
    {
        if(Desk.Visibility==Visibility.Visible) return Desk.Query;
        if(ResourcesTab.IsChecked==true && AboutQuery.IsVisible) return AboutQuery;
        if(Home.IsChecked==true) return _maxConsole ? LogSearch : ModuleQuery;
        foreach(var host in new[]{ModelsHost,GalleryHost,InspectionHost,OperationsHost})
            if(host.Visibility==Visibility.Visible && host.Content is FrameworkElement page)
                return page.FindName(host==OperationsHost?"Search":"Query") as TextBox;
        return null;
    }

    // Forward key events to the shortcut handler for navigation and actions.
    private void NavigationKey(object sender,KeyEventArgs e)
    {
        HandleShortcut(sender,e,e.Key,Keyboard.Modifiers,e.IsRepeat);
    }

    // Handle escape and control-j shortcuts for navigation and panel toggling.
    private void HandleShortcut(object sender,RoutedEventArgs e,Key key,ModifierKeys mods,bool repeat)
    {
        if(StackOverlay.Visibility==Visibility.Visible)
        {
            if(key==Key.Escape) { e.Handled=true; CancelStackReview(); }
            return;
        }
        if(Inbox.Visibility==Visibility.Visible)
        {
            if(!repeat && (key==Key.Escape || mods==ModifierKeys.Control && key==Key.J))
            {
                if(Inbox.Mode.IsDropDownOpen) Inbox.Mode.IsDropDownOpen=false;
                else CloseInbox();
            }
            else if(mods==ModifierKeys.Control && key==Key.F) { Inbox.Query.Focus(); Inbox.Query.SelectAll(); }
            else return;
            e.Handled=true;
            return;
        }
        if(Finder.Visibility==Visibility.Visible)
        {
            if(!repeat && (key==Key.Escape || mods==ModifierKeys.Control && key==Key.K))
                CancelFinder(sender,e);
            else if(key==Key.Enter && !repeat && Keyboard.FocusedElement is not Button)
                ChooseHit(sender,e);
            else if(key is Key.Up or Key.Down && Matches.Items.Count>0)
            {
                Matches.SelectedIndex=Math.Clamp(Matches.SelectedIndex+(key==Key.Up?-1:1),0,Matches.Items.Count-1);
                Matches.ScrollIntoView(Matches.SelectedItem);
            }
            else return;
            e.Handled=true;
            return;
        }
        if(repeat || Keyboard.FocusedElement is ComboBox { IsDropDownOpen:true } or ComboBoxItem) return;
        if(mods==ModifierKeys.Control && key==Key.K) OpenFinder(sender,e);
        else if(mods==ModifierKeys.Control && key==Key.J) OpenInbox(sender,e);
        else if(mods==ModifierKeys.Control && key==Key.L) OpenConsole();
        else if(mods==ModifierKeys.Control && key==Key.F && !_drawer && LocalSearch() is {} box)
        { box.Focus(); box.SelectAll(); }
        else if(mods!=ModifierKeys.None) return;
        else if(key==Key.F1 && Nav.IsEnabled) OpenAbout(0);
        else if(key==Key.F6 && FullPanel.Visibility==Visibility.Visible) ToggleNavigation(sender,e);
        else if(_drawer && key==Key.Escape) DismissNavigation(sender,e);
        else if(key==Key.Escape && Desk.Visibility==Visibility.Visible) SetDesktopMode(false,false);
        else return;
        e.Handled=true;
    }

    // Configure the UI layout based on desktop settings and bind event handlers.
    private void ConfigureView()
    {
        DenseRows=_desktop.Dense;
        _folded=_desktop.Folded;
        _consoleHeight=_desktop.ConsoleHeight;
        Desk.Dense.IsChecked=DenseRows;
        Desk.Metrics.IsChecked=_desktop.ShowMetrics;
        Desk.ResumeTab.IsChecked=_desktop.RememberTab;
        Desk.Find.Click+=OpenFinder;
        Desk.Dense.Click+=ChangeView;
        Desk.Metrics.Click+=ChangeView;
        Desk.ResumeTab.Click+=ChangeView;
        Desk.Defaults.Click+=(_,e)=>{
            Desk.Dense.IsChecked=Desk.ResumeTab.IsChecked=false;
            Desk.Metrics.IsChecked=true;
            _folded=false;
            _consoleHeight=128;
            _desktop.PinnedCharts.Clear();
            if(MonitorHost.Content is MonitorPage charts) charts.ArrangeCharts();
            ChangeView(this,e);
        };
        LayoutNavigation();
        AdjustMetrics();
        if(_desktop.RememberTab && SectionsNav.FirstOrDefault(b=>b.Name==_desktop.LastTab) is {} last)
            last.IsChecked=true;
    }

    // Update desktop settings and save them after user interface changes.
    private void ChangeView(object sender,RoutedEventArgs e)
    {
        DenseRows=_desktop.Dense=Desk.Dense.IsChecked==true;
        _desktop.ShowMetrics=Desk.Metrics.IsChecked==true;
        _desktop.RememberTab=Desk.ResumeTab.IsChecked==true;
        LayoutNavigation();
        AdjustMetrics();
        SaveDesktop();
    }
}

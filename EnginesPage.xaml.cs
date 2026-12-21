// Edit local inference backends and their dependencies. The active engine is a saved choice independent of
// the row being edited.

using AIControlPanel.Services;
using System.Windows.Controls;

namespace AIControlPanel;

public partial class EnginesPage : UserControl
{
    private readonly ProfileDrafts _drafts;
    internal bool HasChanges => _drafts.HasChanges;
    private EngineCatalog _catalog;
    private EngineProfile _editing;
    private readonly Func<EngineCatalog,Task> _commit;
    private bool _filling;

    // Initialize the engines page with the catalog and set up UI elements for editing.
    internal EnginesPage(EngineCatalog catalog,Func<EngineCatalog,Task> commit)
    {
        InitializeComponent();
        _drafts=new(Kind,Choices,Label,Location,Port);
        Banner.Track(this,()=>_drafts.Hint);
        _catalog=catalog;
        _editing=catalog.Active;
        _commit=commit;
        foreach (var (id,title) in ShellProfile.Shared.Where(x=>x.Key!="koboldcpp"))
            Choices.Children.Add(new CheckBox { Content=title, Tag=id, Margin=new Thickness(0,4,22,10),
                Foreground=Foreground, ToolTip="Запросить запуск перед движком · "+title });
        Kind.ItemsSource=EngineProfile.Kinds;
        Reload(catalog.ActiveId);
    }

    // Update the active engine label and populate the engine profile list.
    private void Reload(string id)
    {
        ActiveLabel.Text="Активный · "+_catalog.Active.Name;
        Profiles.ItemsSource=_catalog.Profiles;
        Profiles.SelectedItem=_catalog.Profiles.Single(p=>p.Id==id);
    }

    // Save the current draft and populate the UI with the selected engine profile.
    private void Selected(object sender,SelectionChangedEventArgs e)
    {
        if (Profiles.SelectedItem is EngineProfile p)
        {
            _drafts.Remember();
            Fill(p);
        }
    }

    // Populate the UI with the selected engine profile and restore any saved drafts.
    private void Fill(EngineProfile p)
    {
        Banner.ClearError();
        _filling=true;
        _editing=p;
        Label.Text=p.Name;
        Kind.SelectedItem=p.Kind;
        Kind.IsEnabled=p.Id is not ("koboldcpp" or "ollama" or "studio");
        Location.Text=p.Location;
        Port.Text=p.Port.ToString();
        foreach(CheckBox box in Choices.Children) box.IsChecked=p.Dependencies.Contains((string)box.Tag);
        Notice.Text=File.Exists(p.Location) ? "Файл найден. Нажмите «Проверить» для проверки API." : "Файл не найден. Укажите путь через «Обзор…».";
        _filling=false;
        if (_drafts.Restore(Profiles.SelectedItem==null ? "" : p.Id))
            Notice.Text="Восстановлен черновик. Сохраните изменения или нажмите «Отмена».";
    }

    // Update the location field for KoboldCpp if no file path is set and no changes exist.
    internal void RefreshLocation()
    {
        if (_editing.Id=="koboldcpp" && _editing.FilePath=="" && !_drafts.HasChanges) Location.Text=_editing.Location;
    }

    // Update UI labels and default values based on the selected engine kind.
    private void KindChanged(object sender,SelectionChangedEventArgs e)
    {
        if (Kind.SelectedItem is not string kind) return;
        PathLabel.Text=kind switch {
            EngineProfile.Studio=>"Путь к lms.exe · командная строка LM Studio",
            EngineProfile.Ollama=>"Путь к ollama.exe",
            _=>"Путь к KoboldCpp"
        };
        Description.Text=kind switch {
            EngineProfile.Studio=>"Управление локальным сервером через lms. Остановка сервера прервёт запросы. Модели выбираются в LM Studio.",
            EngineProfile.Ollama=>"Запуск ollama serve. Панель останавливает только свой процесс текущего сеанса. Внешний сервер остановите в трее или исходной консоли.",
            _=>"Пресет .kcpps и режим запуска выбираются в обзоре. Файлы пресетов ищутся рядом с EXE."
        };
        if (!_filling)
        {
            Location.Text=EngineProfile.DefaultPath(kind);
            Port.Text=EngineProfile.DefaultPort(kind).ToString();
            Notice.Text=File.Exists(Location.Text) ? "Файл найден." : "Укажите путь к EXE.";
        }
    }

    // Update the API endpoint text based on the entered port number.
    private void PortChanged(object sender,TextChangedEventArgs e)
    {
        if (Endpoint!=null) Endpoint.Text=int.TryParse(Port.Text,out var n) && n is >0 and <=65535 ? $"http://127.0.0.1:{n}/v1" : "";
    }

    // Copy the API endpoint to the clipboard or show an error if it's invalid.
    private void CopyUrl(object sender,RoutedEventArgs e)
    {
        if (Endpoint.Text=="") { Notice.Text="Проверьте порт."; return; }
        try { Clipboard.SetText(Endpoint.Text); Notice.Text="Адрес скопирован."; }
        catch (Exception ex) { Notice.Text=Banner.Error(ex.Message); }
    }

    // Open a file dialog to select an executable and update the location field.
    private void PickFile(object sender,RoutedEventArgs e)
    {
        var picker=new Microsoft.Win32.OpenFileDialog { Filter="Программа Windows|*.exe" };
        if (UiDialog.Pick(picker,Window.GetWindow(this))==true)
        {
            Location.Text=picker.FileName;
            Notice.Text="Файл выбран. Сохраните изменения.";
        }
    }

    // Save draft, clear selection, and fill with new profile data for adding an engine.
    private void Add(object sender,RoutedEventArgs e)
    {
        _drafts.Remember();
        Profiles.SelectedItem=null;
        Fill(new(Guid.NewGuid().ToString("N"),"",EngineProfile.Kobold,HostConfiguration.KoboldExecutable,5001,[]));
        Label.Focus();
    }
    // Clear error, reset draft, and restore or reload selected profile data.
    private void Reset(object sender,RoutedEventArgs e)
    {
        Banner.ClearError();
        _drafts.Clear();
        if (Profiles.SelectedItem is EngineProfile p) Fill(p);
        else Reload(_catalog.ActiveId);
    }

    // Create a draft profile with trimmed inputs, adjusted paths, and selected dependencies.
    private EngineProfile Draft()
    {
        var path=Location.Text.Trim();
        if (_editing.Id=="koboldcpp" && path.Equals(HostConfiguration.KoboldExecutable,StringComparison.OrdinalIgnoreCase)) path="";
        var p=_editing with { Name=Label.Text.Trim(),Kind=(string)Kind.SelectedItem,FilePath=path,
            Port=int.TryParse(Port.Text,out var n) ? n : 0,
            Dependencies=Choices.Children.Cast<CheckBox>().Where(c=>c.IsChecked==true).Select(c=>(string)c.Tag).ToArray() };
        p.Validate();
        return p;
    }

    // Validate draft, check API status, and update UI with result or error.
    private async void Check(object sender,RoutedEventArgs e)
    {
        using var progressScope=Banner.Begin("Проверяю API…");
        try
        {
            var profile=Draft();
            IsEnabled=false;
            Notice.Text="Проверяю локальный API…";
            var status=await new StackManager { Engine=profile }.ReadEngineAsync(CancellationToken.None);
            Notice.Text=(File.Exists(profile.Location) ? "EXE найден" : "Нет EXE")+" · "+status.State+" · "+status.Detail;
        }
        catch(Exception ex) { Notice.Text=Banner.Error(ex.Message); }
        finally { IsEnabled=true; }
    }

    // Apply the selected profile as the active choice.
    private void Activate(object sender,RoutedEventArgs e) => Commit(true);
    private void Save(object sender,RoutedEventArgs e) => Commit(false);
    // Save or update profile, validate, and reload with active engine if needed.
    private async void Commit(bool activate)
    {
        using var progressScope=Banner.Begin("Сохраняю движок…");
        try
        {
            var p=Draft();
            if (activate || _catalog.ActiveId==p.Id) p.RequireFile();
            var list=_catalog.Profiles.ToList();
            var index=list.FindIndex(x=>x.Id==p.Id);
            if (index<0) list.Add(p); else list[index]=p;
            var next=new EngineCatalog(activate ? p.Id : _catalog.ActiveId,list.ToArray());
            next.Validate();
            Notice.Text="Сохраняю профиль…";
            await _commit(next);
            _catalog=next;
            _drafts.Clear();
            Reload(p.Id);
            Notice.Text="Сохранено. Активный движок · "+next.Active.Name;
        }
        catch(Exception ex) { Notice.Text=Banner.Error(ex.Message); }
    }
}

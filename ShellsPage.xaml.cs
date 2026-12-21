// Manage chat frontend profiles and their dependencies. Check a proposed configuration before choosing
// which frontend the dashboard controls.

using AIControlPanel.Services;
using System.Windows.Controls;

namespace AIControlPanel;

public partial class ShellsPage : UserControl
{
    private readonly ProfileDrafts _drafts;
    internal bool HasChanges => _drafts.HasChanges;
    private ShellCatalog _catalog;
    private ShellProfile _editing;
    private readonly Func<ShellCatalog,Task> _commit;
    // Initialize the ShellsPage with catalog data, populate UI elements, and set up event tracking and profile
    // choices.
    internal ShellsPage(ShellCatalog catalog, Func<ShellCatalog,Task> commit)
    {
        InitializeComponent();
        _drafts=new(Kind,Choices,Label,Location,Port,Members,DataFolder);
        Banner.Track(this,()=>_drafts.Hint);
        _catalog = catalog;
        _editing = catalog.Active;
        _commit = commit;
        foreach (var (id,title) in ShellProfile.Shared)
            Choices.Children.Add(new CheckBox { Content=title, Tag=id, Margin=new Thickness(0,4,22,10),
                Foreground=Foreground, ToolTip="Запрашивать запуск вместе с оболочкой · "+title });
        Reload(catalog.ActiveId);
    }

    // Update the UI with the active shell profile's name and populate the profiles list with selected item.
    private void Reload(string id)
    {
        ActiveLabel.Text = "Активная · "+_catalog.Active.Name;
        Profiles.ItemsSource = _catalog.Profiles;
        Profiles.SelectedItem = _catalog.Profiles.Single(p => p.Id == id);
    }
    // Save current edits to a draft and populate the UI with the selected shell profile's data.
    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (Profiles.SelectedItem is ShellProfile p)
        {
            _drafts.Remember();
            Fill(p);
        }
    }
    // Populate the UI with the selected shell profile's details, including settings, visibility, and notices.
    private void Fill(ShellProfile p)
    {
        Banner.ClearError();
        _editing = p;
        Label.Text=p.Name;
        Kind.ItemsSource=p.Libre ? new[]{"LibreChat"} : new[]{"Desktop","Open WebUI","Compose"};
        Kind.SelectedItem=p.Kind;
        Kind.IsEnabled=Browse.IsEnabled=!p.Libre;
        Location.IsReadOnly=p.Libre;
        Location.Text=p.Location;
        Members.Text=string.Join(", ",p.Services);
        DataFolder.Text=p.Data;
        Port.Text=(p.Port > 0 ? p.Port : 8080).ToString();
        foreach (CheckBox box in Choices.Children) box.IsChecked=p.Dependencies.Contains((string)box.Tag);
        Notice.Text=p.Problem() ?? "Файл найден. Выбор профиля не запускает программу.";
        if (_drafts.Restore(Profiles.SelectedItem==null ? "" : p.Id))
            Notice.Text="Восстановлен черновик. Сохраните изменения или нажмите «Отмена».";
    }
    // Adjust UI visibility and labels based on the selected shell type, enabling or disabling relevant fields.
    private void KindChanged(object sender,SelectionChangedEventArgs e)
    {
        var type = Kind.SelectedItem as string;
        ServerFields.Visibility=type=="Open WebUI" ? Visibility.Visible : Visibility.Collapsed;
        ComposeFields.Visibility=type is "LibreChat" or "Compose" ? Visibility.Visible : Visibility.Collapsed;
        Members.IsReadOnly=type=="LibreChat";
        PathLabel.Text=type is "LibreChat" or "Compose" ? "Файл Docker Compose" : "Исполняемый файл Windows";
        Description.Text=type switch {
            "LibreChat"=>"Путь задаётся в настройках. Состав базовой группы LibreChat фиксирован.",
            "Compose"=>"Включите все зависимости depends_on. Запускаются только уже созданные контейнеры. При остановке выключается вся указанная группа.",
            "Open WebUI"=>"Запуск через serve на 127.0.0.1. Панель может остановить только сервер, который запустила в этом сеансе.",
            _=>"Прямой запуск EXE без аргументов. Если приложение свернётся в трей, завершите его через меню приложения."
        };
    }
    // Update the location text field if the editing profile is libre and has a location.
    internal void RefreshLocation()
    {
        if (_editing.Libre) Location.Text=_editing.Location;
    }
    // Open a file dialog to select a file based on the selected shell type and update the location field.
    private void PickFile(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.OpenFileDialog { Filter=Kind.SelectedItem as string=="Compose" ?
            "Compose|*.yml;*.yaml" : "Приложение Windows|*.exe" };
        if (UiDialog.Pick(dialog,Window.GetWindow(this))==true)
        {
            Location.Text=dialog.FileName;
            Notice.Text="Выбран файл. Сохраните изменения.";
        }
    }
    // Open a folder dialog to select a directory and update the data folder field.
    private void PickDirectory(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.OpenFolderDialog();
        if (UiDialog.Pick(dialog,Window.GetWindow(this))==true) DataFolder.Text=dialog.FolderName;
    }
    // Create a new shell profile with default values, clear selection, and prompt for name and type.
    private void Add(object sender,RoutedEventArgs e)
    {
        _drafts.Remember();
        Profiles.SelectedItem=null;
        Fill(new(Guid.NewGuid().ToString("N"),"","Desktop","","",0,[],[]));
        if (Label.Text=="") Notice.Text="Введите название и выберите тип запуска.";
        Label.Focus();
    }
    // Clear any draft data, reset the UI, and reload the active profile or selected profile.
    private void Reset(object sender,RoutedEventArgs e)
    {
        Banner.ClearError();
        _drafts.Clear();
        if (Profiles.SelectedItem is ShellProfile p) Fill(p);
        else Reload(_catalog.ActiveId);
    }
    // Apply the selected profile as the active choice.
    private void Activate(object sender,RoutedEventArgs e) => Commit(true);
    private void Save(object sender,RoutedEventArgs e) => Commit(false);
    private void Check(object sender,RoutedEventArgs e) => Commit(false,true);
    // Validate and save the current shell profile, updating the active profile and showing any issues.
    private async void Commit(bool activate, bool checkOnly=false)
    {
        using var progressScope=Banner.Begin("Проверяю профиль…");
        try
        {
            Notice.Text="Проверяю настройки…";
            var kind=(string)Kind.SelectedItem;
            var p=_editing with {
                Name=Label.Text.Trim(), Kind=kind, FilePath=_editing.Libre ? "" : Location.Text.Trim(),
                Data=DataFolder.Text.Trim(), Port=int.TryParse(Port.Text,out var port) ? port : 0,
                Dependencies=Choices.Children.Cast<CheckBox>().Where(c=>c.IsChecked==true).Select(c=>(string)c.Tag).ToArray(),
                Services=Members.Text.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
            };
            p.Validate();
            if ((checkOnly || activate || p.Id==_catalog.ActiveId) && p.Problem() is string problem)
                throw new InvalidOperationException(problem);
            if (checkOnly)
            {
                IsEnabled=false;
                var manager=new StackManager { Profile=p };
                var lines=new List<string>();
                if (p.Libre || p.Compose)
                {
                    var steps=await manager.PlanShellAsync(true,CancellationToken.None);
                    lines.Add(steps.Length==0 ? "Контейнеры запущены" : "Порядок запуска · "+string.Join(" → ",steps));
                }
                else
                {
                    var status=await manager.ProfileStatusAsync(CancellationToken.None);
                    lines.Add(p.Name+" · "+status.State);
                }
                foreach (var id in p.Dependencies)
                {
                    var status=await manager.ReadModuleAsync(id,CancellationToken.None);
                    lines.Add(ShellProfile.Shared[id]+" · "+status.State);
                }
                Notice.Text=string.Join("   /   ",lines);
                return;
            }
            var profiles=_catalog.Profiles.ToList();
            var index=profiles.FindIndex(x=>x.Id==p.Id);
            if (index<0) profiles.Add(p); else profiles[index]=p;
            var next=new ShellCatalog(activate ? p.Id : _catalog.ActiveId,profiles.ToArray());
            await _commit(next);
            _catalog=next;
            _drafts.Clear();
            Reload(p.Id);
            Notice.Text="Сохранено. Активная оболочка · "+next.Active.Name+(p.Problem() is string issue ? " · "+issue : "");
        }
        catch (Exception ex) { Notice.Text=Banner.Error(ex.Message); }
        finally { if (checkOnly) IsEnabled=true; }
    }
}

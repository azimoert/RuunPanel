// Manage optional integrations by role. Users can inspect dependencies, test a profile or choose which
// variant the panel should operate.

using System.Windows;
using System.Windows.Controls;
using AIControlPanel.Services;

namespace AIControlPanel;

public partial class AddonsPage : UserControl
{
    private readonly MainWindow owner;
    private AddonCatalog catalog=AddonCatalog.Defaults();
    private Addon? current;
    private bool filling;
    internal bool HasChanges {get;private set;}

    // Initialize the page with the main window and load the add-on catalog, displaying any warnings.
    internal AddonsPage(MainWindow window)
    {
        owner=window;
        InitializeComponent();
        Banner.Track(this,()=>HasChanges?"Есть несохранённые изменения":null);
        filling=true;
        Kind.ItemsSource=Addon.Kinds;
        string? warning;
        try {catalog=AddonCatalog.Load(owner.AddonPath,out warning);}
        catch(Exception ex) {warning="modules.json · "+ex.Message;}
        Reset(catalog.Active(Addon.Roles[0]).Id);
        if(warning!=null) Report.Text=warning;
    }

    // Reset the profile list and select the active profile based on the provided ID.
    private void Reset(string id)
    {
        Banner.ClearError();
        filling=true;
        Profiles.ItemsSource=catalog.All.OrderBy(p=>Array.IndexOf(Addon.Roles,p.Role))
            .ThenByDescending(p=>catalog.Active(p.Role).Id==p.Id).ToArray();
        Profiles.SelectedItem=Profiles.Items.Cast<Addon>().First(p=>p.Id==id);
        Profiles.ScrollIntoView(Profiles.SelectedItem);
        Fill((Addon)Profiles.SelectedItem,false);
    }

    // Populate the UI with the selected add-on's details and set up dependency checkboxes.
    private void Fill(Addon p,bool draft)
    {
        Banner.ClearError();
        filling=true;
        current=p;
        HasChanges=draft;
        Title.Text=draft ? "Новый профиль · "+p.Role : p.Caption;
        SelectedRole.Text="Выбор для роли · "+catalog.Active(p.Role).Name;
        ActiveLabel.Text=$"{Addon.Roles.Length} направлений · {catalog.All.Length} профилей";
        Summary.Text=p.BuiltIn ? p.Description : "Настройте подключение и сохраните профиль перед проверкой.";
        Method.Text=p.BuiltIn ? p.Target : "";
        Editor.Visibility=p.BuiltIn ? Visibility.Collapsed : Visibility.Visible;
        Label.Text=p.Name;
        Description.Text=p.Description;
        Kind.SelectedItem=p.Kind;
        Target.Text=p.Target;
        TargetHint();
        Dependencies.Children.Clear();
        if(!p.BuiltIn)
        foreach(var dep in catalog.All.Where(x=>x.Id!=p.Id))
        {
            var box=new CheckBox { Content=dep.Name,Tag=dep.Id,ToolTip=dep.Caption,Foreground=Foreground,
                Margin=new Thickness(0,5,14,5),IsChecked=p.Dependencies.Contains(dep.Id) };
            box.Click+=Edited;
            Dependencies.Children.Add(box);
        }
        filling=false;
        Report.Text=draft ? "Профиль пока не сохранён." : "Нажмите «Проверить» для получения текущего состояния.";
        RefreshContext();
    }

    // Update UI controls based on the current add-on's status and dependencies.
    internal void RefreshContext()
    {
        if(current is not {} p) return;
        var available=!p.LibreOnly || owner.Runtime.Profile.Libre;
        var consumers=catalog.All.Where(x=>x.Dependencies.Contains(p.Id)).Select(x=>x.Name).ToList();
        if(owner.Runtime.Profile.Dependencies.Contains(p.Id)) consumers.Add(owner.Runtime.Profile.Name);
        if(owner.Runtime.Engine.Dependencies.Contains(p.Id)) consumers.Add(owner.Runtime.Engine.Name);
        var needs=p.Dependencies.Select(d=>catalog.Get(d).Name).ToList();
        if(p.Id=="mcp-comfy") needs.Add("ComfyUI");
        if(p.Id=="omniroute") needs.Add("Redis");
        if(p.Id=="meilisearch") consumers.Add("LibreChat API");
        if(p.Id=="rag-api") consumers.Add("LibreChat API");
        Relations.Text=(available ? "" : "Управление доступно при активной оболочке LibreChat.\n")+
            "Зависимости · "+(needs.Count>0 ? string.Join(", ",needs) : "нет")+
            "\nИспользуют · "+(consumers.Count>0 ? string.Join(", ",consumers) : "нет известных связей");
        Probe.IsEnabled=CheckChosen.IsEnabled=!HasChanges;
        if(!HasChanges && p.BuiltIn && p.Managed && available &&
            owner.Modules.FirstOrDefault(x=>x.Id==p.Id) is {} live)
            Method.Text=p.Target+"\n"+live.State+" · "+live.Detail;
        Start.IsEnabled=Stop.IsEnabled=!HasChanges && available && p.Managed;
        Restart.IsEnabled=Start.IsEnabled && !p.LibreOnly;
        Remove.IsEnabled=!HasChanges && !p.BuiltIn;
        Undo.IsEnabled=HasChanges;
        Choose.IsEnabled=HasChanges || p.Id!=catalog.Active(p.Role).Id;
        if(!HasChanges && p.Managed && p.BuiltIn && available &&
            owner.Modules.FirstOrDefault(x=>x.Id==p.Id) is {} module)
        {
            Start.IsEnabled=module.IsKnown && module.CanStart;
            Stop.IsEnabled=module.CanStop;
            Restart.IsEnabled=!p.LibreOnly && module.CanRestart;
        }
    }

    // Set the target hint text based on the selected add-on kind.
    private void TargetHint()
    {
        TargetLabel.Text=(Kind.SelectedItem as string) switch
        {
            Addon.FileCheck=>"Полный путь к локальному файлу",
            Addon.Container=>"Точное имя отдельного контейнера вне Compose",
            Addon.LocalApi=>"Адрес проверки · http://127.0.0.1:порт/health",
            _=>"Как проверить вручную"
        };
    }

    // Update the target hint and clear the target field when the add-on kind changes.
    private void KindChanged(object s,SelectionChangedEventArgs e)
    {
        if(filling) return;
        TargetHint();
        Target.Text="";
        Edited(s,e);
    }
    // Mark the profile as edited and update the UI with a change warning.
    private void Edited(object s,RoutedEventArgs e)
    {
        if(filling || current==null) return;
        HasChanges=true;
        Report.Text="Несохранённые изменения.";
        RefreshContext();
    }
    // Check for pending edits before replacing the current selection.
    private bool Discard()=>!HasChanges || UiDialog.Show(owner,"Отбросить изменения профиля?","Модули",
        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;

    // Load the selected profile or discard changes if there are unsaved edits.
    private void Selected(object s,SelectionChangedEventArgs e)
    {
        if(filling || Profiles.SelectedItem is not Addon p) return;
        if(Discard()) Fill(p,false);
        else
        {
            filling=true;
            Profiles.SelectedItem=current;
            filling=false;
        }
    }

    // Create a new add-on profile with a generated ID and set it as the current selection.
    private void Add(object s,RoutedEventArgs e)
    {
        if(!Discard()) return;
        var role=current!.Role;
        Profiles.SelectedIndex=-1;
        Fill(new(Guid.NewGuid().ToString("N"),role,"","",Addon.LocalApi,"",[]),true);
        Label.Focus();
    }

    // Save the current profile's settings, updating the catalog and resetting the UI.
    private void Save(object s,RoutedEventArgs e)
    {
        Banner.ClearError();
        if(current is not {} p) return;
        try
        {
            if(!p.BuiltIn) p=p with {Name=Label.Text.Trim(),Description=Description.Text.Trim(),
                Kind=(string)Kind.SelectedItem,Target=Target.Text.Trim(),
                Dependencies=Dependencies.Children.OfType<CheckBox>().Where(b=>b.IsChecked==true).Select(b=>(string)b.Tag).ToArray()};
            var next=catalog.Choose(p);
            next.Save(owner.AddonPath);
            catalog=next;
            Reset(p.Id);
            Report.Text="Выбран профиль · "+p.Name;
        }
        catch(Exception ex) { Report.Text=Banner.Error(ex.Message); }
    }

    private void Cancel(object s,RoutedEventArgs e)=>Reset(catalog.Active(current!.Role).Id);

    // Remove the selected non-built-in profile from the catalog after user confirmation.
    private void Delete(object s,RoutedEventArgs e)
    {
        if(current is not {BuiltIn:false} p) return;
        try
        {
            var next=catalog.Remove(p.Id);
            if(UiDialog.Show(owner,"Убрать профиль «"+p.Name+"» из каталога? Сервис продолжит работать.",
                "Модули",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            next.Save(owner.AddonPath);
            catalog=next;
            Reset(catalog.Active(p.Role).Id);
        }
        catch(Exception ex) { Report.Text=Banner.Error(ex.Message); }
    }

    // Execute a command on the selected add-on, showing progress and handling errors.
    private async void Command(object s,RoutedEventArgs e)
    {
        using var progressScope=Banner.Begin("Выполняю команду…");
        if(current is not {} p || HasChanges) return;
        var action=s==CheckChosen ? "chosen" : s==Start ? "start" : s==Stop ? "stop" : s==Restart ? "restart" : "check";
        if(action is not ("check" or "chosen") && UiDialog.Show(owner,$"{((Button)s).Content} · {p.Name}?\n{p.Target}\n{Relations.Text}",
            "Модули",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        IsEnabled=false;
        Report.Text="Выполняю проверку…";
        try { Report.Text=await owner.ExecuteAddonAsync(catalog,p.Id,action); }
        catch(Exception ex) { Report.Text=Banner.Error(ex.Message); }
        finally { IsEnabled=true; RefreshContext(); }
    }
}

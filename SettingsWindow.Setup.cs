// Let users combine detected tools with manually selected paths.
// First-run and manual setup share the existing path editor and its save guards.
using AIControlPanel.Services;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

namespace AIControlPanel;

public partial class SettingsWindow
{
    private readonly Dictionary<string,(CheckBox Check,ComboBox Options)> _picks=[];
    private readonly Dictionary<string,StackPanel> _suggestions=[];
    private string? _scanRoot,_downloaded;
    private bool _welcome,_scanning;
    private CancellationTokenSource? _transfer;
    private SetupRelease? _release;
    internal event Action<string,string,bool>? TransferFinished;
    internal bool DownloadBusy=>_transfer!=null;
    // Display download feedback in the setup page.
    internal void ShowDownloadNotice()=>WizardNotice.Text="Дождитесь загрузки или нажмите «Отменить загрузку», затем закройте панель.";

    // Reopen guided setup from settings.
    private void OpenWizard(object sender,RoutedEventArgs e)=>BeginSetup(false);
    // Begin setup wizard if download or scan is active, otherwise show welcome or package selection.
    internal void BeginSetup(bool welcome)
    {
        if(DownloadBusy) return;
        if(_scanning) { _welcome=welcome; WizardExit.Content="Вернуться без изменений"; Wizard.Visibility=Visibility.Visible; PathEditor.Visibility=Visibility.Collapsed; return; }
        _welcome=welcome;
        WizardExit.Content=welcome?"Пропустить":"Вернуться без изменений";
        PackageList.ItemsSource=SetupPackage.Catalog;
        if(PackageList.SelectedIndex<0) PackageList.SelectedIndex=0;
        PathEditor.Visibility=Visibility.Collapsed;
        Wizard.Visibility=Visibility.Visible;
        ShowStep(false);
        _picks.Clear();
        RescanSetup(this,new RoutedEventArgs());
    }

    // Update wizard step text, visibility, and instructions based on whether packages are being selected.
    private void ShowStep(bool packages)
    {
        WizardStep.Text=packages?"2 из 3   ·   Инструменты":"1 из 3   ·   Поиск компонентов";
        DiscoveryPane.Visibility=packages?Visibility.Collapsed:Visibility.Visible;
        PackagePane.Visibility=WizardBack.Visibility=packages?Visibility.Visible:Visibility.Collapsed;
        LocalReview.Visibility=packages?Visibility.Collapsed:Visibility.Visible;
        WizardNext.Content=packages?"Проверить пути":"К загрузкам";
        WizardNotice.Text=packages?"Можно перейти к проверке без скачивания.":"Изменения вступят в силу после сохранения рабочих путей.";
        WizardScroll.ScrollToTop();
    }

    private void BackWizard(object sender,RoutedEventArgs e)=>ShowStep(false);
    // Hide wizard and show path editor, trigger cancel if this is a welcome setup.
    private void ExitWizard(object sender,RoutedEventArgs e)
    {
        Wizard.Visibility=Visibility.Collapsed;
        PathEditor.Visibility=Visibility.Visible;
        if(_welcome) CancelRequested?.Invoke();
    }

    // Proceed to next wizard step if not busy, otherwise show package selection.
    private void NextWizard(object sender,RoutedEventArgs e)
    {
        if(DownloadBusy || _scanning) return;
        if(DiscoveryPane.Visibility==Visibility.Visible) { ShowStep(true); return; }
        ReviewExisting(sender,e);
    }

    // Apply selected paths to fields, hide wizard, show path editor, and focus on setup.
    private void ReviewExisting(object sender,RoutedEventArgs e)
    {
        if(DownloadBusy || _scanning) return;
        // Only explicitly checked suggestions may replace an existing value or unsaved edit.
        foreach(var (key,row) in _picks)
            if(row.Check.IsChecked==true && row.Options.SelectedItem is string path &&
                FindName(key+"Path") is TextBox field) field.Text=path;
        Wizard.Visibility=Visibility.Collapsed;
        PathEditor.Visibility=Visibility.Visible;
        EditorHeading.Text="3 из 3   ·   Проверьте пути";
        ProfileSetup.Focus();
    }

    // Open folder dialog to select setup root, update scan path if confirmed.
    private void PickSetupRoot(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFolderDialog {Title="Выберите каталог программы или папку с инструментами"};
        if(UiDialog.Pick(dialog,Window.GetWindow(this))!=true) return;
        _scanRoot=dialog.FolderName;
        RescanSetup(sender,e);
    }

    // Scan selected paths for setup matches, disable UI during scan, update status.
    private async void RescanSetup(object sender,RoutedEventArgs e)
    {
        if(_scanning) return;
        _scanning=true;
        PickRoot.IsEnabled=Rescan.IsEnabled=LocalReview.IsEnabled=WizardNext.IsEnabled=false;
        ScanPath.Text="Проверяю локальные папки…";
        var selected=_picks.Where(x=>x.Value.Check.IsChecked==true && x.Value.Options.SelectedItem is string)
            .ToDictionary(x=>x.Key,x=>(string)x.Value.Options.SelectedItem);
        SetupRows.Children.Clear();
        _suggestions.Clear();
        _matches.Clear();
        _picks.Clear();
        var paths=new AppSettings {
            KoboldExecutable=KoboldExecutablePath.Text,QwenModel=QwenModelPath.Text,
            ComfyRoot=ComfyRootPath.Text,ComfyPython=ComfyPythonPath.Text,
            LibreChatDirectory=LibreChatDirectoryPath.Text,OmniRouteDirectory=OmniRouteDirectoryPath.Text,
            DockerExecutable=DockerExecutablePath.Text };
        try
        {
            var results=await Task.Run(()=>ProfileDiscovery.Scan(paths,_scanRoot));
            ScanPath.Text=(_scanRoot??"Стандартные папки и PATH")+"   ·   найдено "+results.Count(r=>r.Options.Length>0)+" из "+results.Length;
            foreach(var row in results)
            {
                if(selected.TryGetValue(row.Key,out var value) && (File.Exists(value) || Directory.Exists(value)))
                {
                    AddSuggestion(row with {Options=row.Options.Prepend(value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()});
                    _picks[row.Key].Check.IsChecked=true;
                }
                else AddSuggestion(row);
            }
        }
        catch(Exception ex){ScanPath.Text="Поиск не завершён · "+ex.Message;}
        finally { _scanning=false; PickRoot.IsEnabled=Rescan.IsEnabled=LocalReview.IsEnabled=WizardNext.IsEnabled=true; }
    }

    // Add setup match suggestion to UI, update status and position in list.
    private void AddSuggestion(SetupMatch match)
    {
        if(match.Key!="") _matches[match.Key]=match;
        var box=new StackPanel {Margin=new Thickness(0,12,0,3)};
        var found=match.Options.Length>0;
        var editable=found && match.Key.Length>0;
        var status=!found?"не найдено":match.Configured?"путь подтверждён":"найдено";
        var label=match.Label+"   ·   "+status;
        var muted=(System.Windows.Media.Brush)FindResource("MutedBrush");
        var header=new DockPanel();
        box.Children.Add(header);
        if(match.Key!="")
        {
            var browse=new Button { Content="Указать путь…",Tag=match,ToolTip=match.Hint,Margin=new Thickness(10,0,0,0) };
            DockPanel.SetDock(browse,Dock.Right);
            browse.Click+=BrowseExisting;
            header.Children.Add(browse);
        }
        if(editable)
        {
            var check=new CheckBox { Content=label,ToolTip="Подставить выбранный путь на последнем шаге",Foreground=Foreground };
            var list=new ComboBox { ItemsSource=match.Options,SelectedIndex=0,Margin=new Thickness(0,4,0,0) };
            list.SelectionChanged+=(_,_)=>{check.IsChecked=true;list.ToolTip=list.SelectedItem;};
            list.ToolTip=list.SelectedItem;
            _picks[match.Key]=(check,list);
            header.Children.Add(check);
            box.Children.Add(list);
        }
        else header.Children.Add(new TextBlock {Text=label,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
        var info=match.Key=="" && found?match.Options[0]+"\n":!match.Configured && match.Current!=""?"Сейчас · "+match.Current+"\n":"";
        box.Children.Add(new TextBlock {Text=info+match.Hint,TextWrapping=TextWrapping.Wrap,Foreground=muted});
        if(match.Key!="" && _suggestions.TryGetValue(match.Key,out var previous))
        {
            var index=SetupRows.Children.IndexOf(previous);
            SetupRows.Children.RemoveAt(index);
            SetupRows.Children.Insert(index,box);
        }
        else SetupRows.Children.Add(box);
        if(match.Key!="") _suggestions[match.Key]=box;
    }

    // Update package info text when a package is selected in the list.
    private void PackageChanged(object sender,SelectionChangedEventArgs e)
    {
        if(PackageList.SelectedItem is not SetupPackage p) return;
        _release=null;
        RevealPackage.Visibility=Visibility.Collapsed;
        GetRelease.IsEnabled=false;
        PackageInfo.Text="github.com/"+p.Repo+"   ·   "+p.File+"\n"+p.Help;
        ReleaseStatus.Text="";
    }

    // Cancel the current download request.
    private void AbortPackage(object sender,RoutedEventArgs e)=>_transfer?.Cancel();
    // Validate the selected package before continuing.
    private async void CheckPackage(object sender,RoutedEventArgs e)=>await TransferAsync(false);
    // Request the selected release asset.
    private async void GetPackage(object sender,RoutedEventArgs e)=>await TransferAsync(true);
    // Transfer selected package for download or install, disable UI during transfer.
    private async Task TransferAsync(bool download)
    {
        if(DownloadBusy || PackageList.SelectedItem is not SetupPackage package) return;
        var item=_release;
        if(download && (item==null || item.Package!=package || UiDialog.Show(Window.GetWindow(this),
            $"Скачать {package.Title} · {item.Tag} · {item.Size/1048576d:N1} МиБ?\n{item.Source}\n\n{item.Destination}\n\nАвтоматического запуска нет.",
            "Загрузка с GitHub",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)) return;
        using var cts=new CancellationTokenSource();
        _transfer=cts;
        WizardNext.IsEnabled=WizardBack.IsEnabled=WizardExit.IsEnabled=PackageList.IsEnabled=CheckRelease.IsEnabled=GetRelease.IsEnabled=false;
        AbortRelease.Visibility=SetupProgress.Visibility=Visibility.Visible;
        RevealPackage.Visibility=Visibility.Collapsed;
        SetupProgress.Value=0;
        SetupProgress.IsIndeterminate=!download;
        ReleaseStatus.Text=download?"Загрузка…":"Проверка релиза…";
        try
        {
            if(!download)
            {
                _release=null;
                _release=await SetupRelease.CheckAsync(package,cts.Token);
                ReleaseStatus.Text=$"{_release.Tag}   ·   {_release.Size/1048576d:N1} МиБ\n{_release.Destination}\nSHA-256 · {_release.Hash}";
            }
            else
            {
                var progress=new Progress<int>(n=>{
                    if(_transfer!=cts) return;
                    SetupProgress.Value=n;
                    ReleaseStatus.Text=$"Загрузка · {n}%";
                });
                await item!.DownloadAsync(progress,cts.Token);
                _downloaded=item.Destination;
                TransferFinished?.Invoke(package.Title,"Загружено · SHA-256 проверен",false);
                RevealPackage.Visibility=Visibility.Visible;
                ReleaseStatus.Text="SHA-256 совпадает · "+_downloaded+"\n"+package.Help;
                _release=null;
                if(IsVisible && package.File=="koboldcpp.exe" && UiDialog.Show(Window.GetWindow(this),
                    "Подставить загруженный KoboldCpp в рабочие пути для проверки? Текущий путь в форме будет заменён.",
                    "Настройка профиля",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                {
                    if(_picks.TryGetValue("KoboldExecutable",out var old))
                    {
                        old.Options.ItemsSource=old.Options.Items.Cast<string>().Prepend(_downloaded).Distinct().ToArray();
                        old.Options.SelectedIndex=0;
                    }
                    else AddSuggestion(new("KoboldExecutable","Загруженный KoboldCpp","",[_downloaded],"Выбран для проверки"));
                    _picks["KoboldExecutable"].Check.IsChecked=true;
                }
            }
        }
        catch(OperationCanceledException){ReleaseStatus.Text=cts.IsCancellationRequested?"Отменено.":"Время ожидания истекло.";}
        catch(Exception ex)
        {
            ReleaseStatus.Text="Загрузка недоступна · "+ex.Message;
            TransferFinished?.Invoke(package.Title,download?"Загрузка не удалась":"Не удалось проверить релиз",true);
        }
        finally
        {
            _transfer=null;
            WizardNext.IsEnabled=WizardBack.IsEnabled=WizardExit.IsEnabled=PackageList.IsEnabled=CheckRelease.IsEnabled=true;
            GetRelease.IsEnabled=_release!=null;
            AbortRelease.Visibility=SetupProgress.Visibility=Visibility.Collapsed;
            WizardNotice.Text="Перейдите к проверке путей или выберите другой инструмент.";
        }
    }

    // Open downloaded file's directory if available, show error if failed.
    private void RevealDownload(object sender,RoutedEventArgs e)
    {
        if(_downloaded==null) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.GetDirectoryName(_downloaded)!){UseShellExecute=true}); }
        catch(Exception ex){ReleaseStatus.Text=ex.Message;}
    }
}

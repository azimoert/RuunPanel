// Map each choice to the field expected by the setup editor.
// Manual setup stages individual files and directories without touching installed software.
using AIControlPanel.Services;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

namespace AIControlPanel;

internal sealed record ExistingTarget(string Id,string Label,bool Engine,string Filter);

public partial class SettingsWindow
{
    private readonly Dictionary<string,SetupMatch> _matches=[];
    private Action<ExistingTarget,string>? _stageProfile;
    private const string ExeFilter="Программа Windows|*.exe";

    // Populate existing profile options with engine and shell configurations.
    internal void ConfigureExistingProfiles(EngineCatalog engines,ShellCatalog shells,Action<ExistingTarget,string> stage)
    {
        _stageProfile=stage;
        var choices=engines.Profiles.Where(p=>p.Id!="koboldcpp" || p.FilePath!="")
            .Select(p=>new ExistingTarget(p.Id,"Движок · "+p.Name,true,p.Kind switch {
                EngineProfile.Ollama=>"Ollama CLI|ollama.exe",EngineProfile.Studio=>"LM Studio CLI|lms.exe",_=>ExeFilter}))
            .Concat(shells.Profiles.Where(p=>!p.Libre).Select(p=>new ExistingTarget(p.Id,"Оболочка · "+p.Name,false,
                p.Compose?"Docker Compose|*.yml;*.yaml":ExeFilter))).ToArray();
        ExistingProfile.ItemsSource=choices;
        ExistingProfile.SelectedIndex=choices.Length==0?-1:0;
        ExistingProfiles.Visibility=choices.Length==0?Visibility.Collapsed:Visibility.Visible;
    }

    // Open file dialog to select a profile path and stage it if valid.
    private void BrowseProfile(object sender,RoutedEventArgs e)
    {
        if(ExistingProfile.SelectedItem is not ExistingTarget target) return;
        var dialog=new OpenFileDialog { Title=target.Label,Filter=target.Filter,CheckFileExists=true };
        if(UiDialog.Pick(dialog,Window.GetWindow(this))!=true) return;
        try { _stageProfile?.Invoke(target,dialog.FileName); }
        catch(Exception ex) { WizardNotice.Text=ex.Message; }
    }

    // Open dialog to select a folder or file based on setup match and update settings.
    private void BrowseExisting(object sender,RoutedEventArgs e)
    {
        if(sender is not Button {Tag:SetupMatch match}) return;
        string path;
        if(match.Key is "ComfyRoot" or "LibreChatDirectory" or "OmniRouteDirectory")
        {
            var dialog=new OpenFolderDialog {Title=match.Label+" · "+match.Hint};
            if(UiDialog.Pick(dialog,Window.GetWindow(this))!=true) return;
            path=dialog.FolderName;
        }
        else
        {
            var dialog=new OpenFileDialog {Title=match.Label,CheckFileExists=true,
                Filter=match.Key=="QwenModel"?"Модель GGUF|*.gguf":ExeFilter};
            if(UiDialog.Pick(dialog,Window.GetWindow(this))!=true) return;
            path=dialog.FileName;
        }
        try { SelectExisting(match.Key,path); }
        catch(Exception ex) { WizardNotice.Text=ex.Message; }
    }

    // Set selected path for a setup match, adjusting for ComfyUI and suggesting Python.
    private void SelectExisting(string key,string path)
    {
        var match=_matches[key];
        path=Path.GetFullPath(path);
        if(key=="ComfyRoot" && !File.Exists(Path.Combine(path,"main.py")) &&
            File.Exists(Path.Combine(path,"ComfyUI","main.py"))) path=Path.Combine(path,"ComfyUI");
        string[] required=key switch {
            "ComfyRoot"=>["main.py"],"LibreChatDirectory"=>["docker-compose.yml","docker-compose.override.yml"],
            "OmniRouteDirectory"=>["compose.yaml"],_=>[]};
        foreach(var file in required)
            if(!File.Exists(Path.Combine(path,file))) throw new InvalidDataException($"{match.Label} · отсутствует {file}.");
        if(required.Length==0 && (!File.Exists(path) ||
            !Path.GetExtension(path).Equals(key=="QwenModel"?".gguf":".exe",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException(match.Label+" · проверьте тип и наличие файла.");
        AddSuggestion(match with {Options=match.Options.Prepend(path).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()});
        _picks[key].Check.IsChecked=true;
        WizardNotice.Text=match.Label+" · путь выбран. Проверьте его перед сохранением.";
        if(key!="ComfyRoot") return;

        // A Python from another installation must never silently replace the user's choice.
        var python=_matches["ComfyPython"];
        var candidates=new[]{@".venv\Scripts\python.exe",@"venv\Scripts\python.exe",@"..\python_embeded\python.exe"}
            .Select(name=>Path.GetFullPath(name,path)).Where(File.Exists).ToArray();
        if(candidates.Length>0 && (!_picks.TryGetValue(python.Key,out var old) || old.Check.IsChecked!=true))
            AddSuggestion(python with {Options=candidates.Concat(python.Options).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()});
        WizardNotice.Text="ComfyUI выбран. Отдельно отметьте Python именно этой установки.";
    }
}

public partial class MainWindow
{
    // Use the existing profile editors so saving and activation keep their normal safeguards.
    private void StageExistingProfile(ExistingTarget target,string path)
    {
        if(_saving || _actionInProgress || _updates?.Writing==true) throw new InvalidOperationException("Дождитесь окончания операции.");
        if(target.Engine)
        {
            var profile=_engines.Profiles.FirstOrDefault(p=>p.Id==target.Id)
                ?? throw new InvalidOperationException("Профиль изменился. Откройте раздел «Движки».");
            if(EngineHost.Content is EnginesPage {HasChanges:true})
                throw new InvalidOperationException("Сначала завершите правки в разделе «Движки».");
            (profile with {FilePath=path}).RequireFile();
            EngineTab.IsChecked=true;
            var page=(EnginesPage)EngineHost.Content;
            page.Profiles.SelectedItem=profile;
            page.Location.Text=path;
            page.Notice.Text="Проверьте путь и нажмите «Сохранить». Для продолжения вернитесь в «Настройки».";
        }
        else
        {
            var profile=_catalog.Profiles.FirstOrDefault(p=>p.Id==target.Id && !p.Libre)
                ?? throw new InvalidOperationException("Профиль изменился. Откройте раздел «Оболочки».");
            if(ShellHost.Content is ShellsPage {HasChanges:true})
                throw new InvalidOperationException("Сначала завершите правки в разделе «Оболочки».");
            (profile with {FilePath=path}).Validate();
            ShellTab.IsChecked=true;
            var page=(ShellsPage)ShellHost.Content;
            page.Profiles.SelectedItem=profile;
            page.Location.Text=path;
            page.Notice.Text="Проверьте путь и нажмите «Сохранить». Для продолжения вернитесь в «Настройки».";
        }
    }
}

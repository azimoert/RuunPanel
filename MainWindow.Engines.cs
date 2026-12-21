// Apply engine selections across the running panel. Coordinate profile persistence with the current
// runtime and model choice.

using AIControlPanel.Models;
using AIControlPanel.Services;

namespace AIControlPanel;

public partial class MainWindow
{
    private EngineCatalog _engines=EngineCatalog.Defaults();
    private string EnginePath => Path.Combine(Path.GetDirectoryName(_settingsStore.FilePath)!,"engines.json");
    private Dictionary<string,Choice> _choices=new();

    private ModuleStatus InitialEngineStatus() =>
        new(_manager.Engine.ModuleId,"LLM-движок",_manager.Engine.Name+" · "+_manager.Engine.Port,
            ModuleHealth.Unknown,"Проверяю…",_manager.Engine.BaseUrl,false);

    // Save module launch options and presets for later use when switching engines.
    private void RememberChoices()
    {
        foreach (var m in Modules.Where(m=>m.HasLaunchOptions))
            _choices[m.IsKobold ? _engines.Active.Id : m.Id]=new Choice(m.LaunchMode,m.SelectedPreset ?? m.MissingName ?? "");
    }

    // Commit a new engine configuration, ensuring no concurrent operations are in progress.
    private async Task CommitEngineAsync(EngineCatalog next)
    {
        if (_saving || _actionInProgress || _updates?.Writing==true)
            throw new InvalidOperationException("Дождитесь окончания операции.");
        if (ReferenceEquals(next.Active,_engines.Active))
        {
            next.Save(EnginePath);
            _engines=next;
            return;
        }
        _saving=true;
        Nav.IsEnabled=EngineHost.IsEnabled=false;
        _refreshTimer.Stop();
        try
        {
            while (_refreshInProgress) await Task.Delay(80);
            var old=Modules.Single(m=>m.Id==_manager.Engine.ModuleId);
            if (old.IsRunning && next.ActiveId==_engines.ActiveId &&
                (next.Active.Port!=_manager.Engine.Port || !PathsEqual(next.Active.Location,_manager.Engine.Location)))
                throw new InvalidOperationException("Перед сменой порта или EXE остановите движок либо создайте отдельный профиль.");
            if (old.IsRunning && (next.ActiveId!=_engines.ActiveId ||
                next.Active.Port!=_manager.Engine.Port || !PathsEqual(next.Active.Location,_manager.Engine.Location)) &&
                UiDialog.Show(this,$"{_manager.Engine.Name} продолжит работать. Для остановки понадобятся прежние параметры подключения. Сменить профиль?",
                    "Работающий движок",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)
                throw new InvalidOperationException("Смена профиля отменена.");
            next.Save(EnginePath);
            UseEngine(next,old);
            AddActivity($"Активный LLM-движок · {next.Active.Name} · {next.Active.BaseUrl}");
            OverallSummary.Text="Проверяю выбранный движок…";
            OverallDetail.Text=next.Active.Name;
            _=RefreshAsync();
        }
        finally
        {
            Nav.IsEnabled=EngineHost.IsEnabled=true;
            _saving=false;
            _refreshTimer.Start();
        }
    }
    // Replace an old module with a new one based on the selected engine, updating launch settings and UI.
    private void UseEngine(EngineCatalog next,ModuleViewModel old)
    {
        RememberChoices();
        _engines=next;
        _manager.Engine=next.Active;
        _lastIssues.Remove(old.Id);
        var replacement=new ModuleViewModel(InitialEngineStatus());
        if (replacement.IsKobold && _choices.TryGetValue(next.ActiveId,out var choice) && choice!=null)
        {
            replacement.LaunchMode=choice.Mode;
            replacement.SelectedPreset=choice.Preset;
        }
        Modules[Modules.IndexOf(old)]=replacement;
        ScanKoboldPresets();
        SyncModel();
        RebuildSections();
    }
}

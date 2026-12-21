// Apply saved combinations of profiles to the panel. Check unsaved work before replacing the active
// selection and refreshing dependent views.

using AIControlPanel.Services;
using System.Windows;

namespace AIControlPanel;

public partial class MainWindow
{
    internal string TasksPath=>Path.Combine(Path.GetDirectoryName(ModelPath)!,"tasks.json");
    // Read the full task state and reject an unreadable generation catalog.
    internal TaskState TaskStateNow()
    {
        var generation=GenerationCatalog.Load(GenerationPath,out var warning);
        if(warning!=null) throw new InvalidDataException(warning+" Сохраните настройки генерации перед переключением.");
        return new(_catalog,_engines,_library,generation);
    }

    // Block task switching while profiles have pending edits or generation is active.
    internal async Task ApplyTaskAsync(TaskState before,TaskState next,TaskBook book)
    {
        CheckModelAction();
        if(ShellHost.Content is ShellsPage {HasChanges:true} || EngineHost.Content is EnginesPage {HasChanges:true} ||
           GenerationHost.Content is GenerationPage {HasChanges:true} or GenerationPage {Tracking:true})
            throw new InvalidOperationException("Сохраните черновики оболочки, движка и генерации и дождитесь завершения задания.");
        if(before.Generation!=next.Generation && GenerationHost.Content is GenerationPage {PendingInput:true} &&
           UiDialog.Show(this,"Смена профиля генерации очистит текст запроса и ссылку на исходник. Продолжить?",
               "Задачи",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)
            throw new InvalidOperationException("Смена отменена.");
        _saving=true;
        Nav.IsEnabled=TasksHost.IsEnabled=false;
        _refreshTimer.Stop();
        try
        {
            while(_refreshInProgress) await Task.Delay(80);
            if(before.Shells!=_catalog || before.Engines!=_engines || before.Library!=_library)
                throw new InvalidOperationException("Настройки изменились. Откройте задачи заново.");
            var old=Modules.Single(m=>m.Id==_manager.Engine.ModuleId);
            before.Commit(Path.GetDirectoryName(ModelPath)!,next,book);
            _library=next.Library;
            if(_engines.ActiveId!=next.Engines.ActiveId) UseEngine(next.Engines,old);
            if(_catalog.ActiveId!=next.Shells.ActiveId) UseShell(next.Shells);
            _manager.GpuVae=next.Generation.GpuVae;
            if(before.Shells.ActiveId!=next.Shells.ActiveId) ShellHost.Content=null;
            if(before.Engines.ActiveId!=next.Engines.ActiveId) EngineHost.Content=null;
            if(before.Generation!=next.Generation) GenerationHost.Content=null;
            SyncModel();
            AddActivity("Задачи · "+next.Shells.Active.Name+" · "+next.Engines.Active.Name+" · "+next.Generation.Active.Name);
            if(IsLoaded) _=RefreshAsync();
        }
        finally
        {
            _saving=false;
            Nav.IsEnabled=TasksHost.IsEnabled=true;
            if(IsLoaded) _refreshTimer.Start();
        }
    }
}

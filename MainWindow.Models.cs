// Connect the model library to the active engine. Check the requested operation and available memory
// before loading or unloading a model.

using AIControlPanel.Services;

namespace AIControlPanel;

public partial class MainWindow
{
    private ModelLibrary _library=ModelLibrary.Defaults();
    private string ModelPath=>Path.Combine(Path.GetDirectoryName(_settingsStore.FilePath)!,"models.json");
    internal ModelLibrary Library=>_library;
    internal StackManager Runtime=>_manager;
    internal CancellationToken SessionToken=>_lifetime.Token;
    internal double? FreeGpu=>_lastSnapshot!=null && (DateTimeOffset.Now-_lastSnapshot.System.CapturedAt).TotalSeconds is >=0 and <=30
        ? VramBudget.Available(_lastSnapshot.System.GpuMemoryTotalBytes,_lastSnapshot.System.GpuMemoryUsedBytes) : null;

    // Update the model label based on the selected model and engine type.
    private void SyncModel()
    {
        var p=_manager.Engine;
        var choice=_library.Selected.GetValueOrDefault(p.Id);
        _manager.Preferred=choice?.Source==(p.Kind==EngineProfile.Kobold ? "GGUF" : p.Kind) ? choice : null;
        var module=Modules.FirstOrDefault(m=>m.Id==p.ModuleId);
        UpdateProfileLine();
        if(module!=null) module.ModelLabel=_manager.Preferred is {} c ? "При запуске · "+Path.GetFileName(c.Key) : null;
    }

    // Throw an exception if an operation is already in progress or saving.
    private void CheckModelAction()
    {
        if (_saving || _actionInProgress || _updates?.Writing==true) throw new InvalidOperationException("Дождитесь окончания операции.");
    }

    // Save the model library configuration and update the UI with a log entry.
    internal void SaveLibrary(ModelLibrary next)
    {
        CheckModelAction();
        next.Save(ModelPath);
        _library=next;
        SyncModel();
        AddActivity("Сохранены настройки каталога моделей · "+_manager.Engine.Name);
    }

    // Run or load a model asynchronously, updating the UI and tracking progress.
    internal async Task<string> RunModelAsync(ModelChoice choice,bool load)
    {
        CheckModelAction();
        CaptureLaunchOptions();
        _actionInProgress=true;
        Nav.IsEnabled=ModelsHost.IsEnabled=false;
        SetModulesBusy(true);
        var operation=new Operation((load?"Загрузка · ":"Выгрузка · ")+_manager.Engine.Kind,""){State="Выполнение"};
        Track(operation);
        try
        {
            var result=await _manager.ChangeModelAsync(choice,load,_lifetime.Token);
            if(load && _manager.ConfirmedLoadTime is {} elapsed)
                RecordDuration("Загрузка · "+_manager.Engine.Kind,elapsed.TotalSeconds);
            operation.State="Готово";
            operation.Detail=result;
            AddActivity(result);
            return result;
        }
        catch(Exception ex) { operation.State="Ошибка"; operation.Detail=ex.Message; AddActivity("Модели · "+Diagnostics.Explain(ex)); throw; }
        finally
        {
            operation.Finished=DateTime.UtcNow;
            NotifyOperation(operation);
            try { await RefreshAsync(); }
            finally
            {
                _actionInProgress=false;
                Nav.IsEnabled=ModelsHost.IsEnabled=true;
                SetModulesBusy(false);
            }
        }
    }
}

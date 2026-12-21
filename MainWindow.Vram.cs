// Explain current GPU memory use and the impact of releasing models. Budget estimates depend on recent
// measurements and the selected workloads.

using AIControlPanel.Services;
using System.Windows;

namespace AIControlPanel;

public partial class MainWindow
{
    private ModelEntry? _vramModel;
    private string _vramModelNote="",_vramGeneration="";
    private bool Running(string id)=>Modules.Any(m=>m.Id==id && m.IsRunning);
    private string ProfileLinks(string key)=>ProfileLinks(key,out _);
    // Check profile dependencies and warn if there are conflicts or missing links.
    private string ProfileLinks(string key,out bool warn)
    {
        warn=true;
        try
        {
            var book=TaskBook.Load(TasksPath,out var warning);
            var uses=VramBudget.Dependencies(key,_catalog,_engines,book);
            warn=warning!=null || uses.Length>0;
            return (warning==null ? "" : warning+"\n")+(uses.Length==0 ? "Связи в профилях не указаны." :
                "Связи · "+string.Join(", ",uses.Take(8))+(uses.Length>8 ? $" и ещё {uses.Length-8}" : ""));
        }
        catch(Exception ex){return "Не удалось проверить связи · "+ex.Message;}
    }

    // Load VRAM model details and display warnings or links related to profile usage.
    private void ReadVramProfiles()
    {
        _vramModel=null;
        _vramModelNote=_manager.Engine.Name+" · ";
        try
        {
            var choice=_manager.Preferred;
            if(choice is {Source:"GGUF"})
            {
                _vramModel=Gguf.Read(choice.Key);
                _vramModelNote+=Path.GetFileName(choice.Key)+" · "+choice.Context+" токенов";
            }
            else _vramModelNote+=choice==null ? "Нет явного выбора модели. Для прогноза сохраните GGUF в «Моделях»." :
                choice.Key+" · размещением управляет сервер.";
        }
        catch(Exception ex){_vramModelNote+=ex.Message;}
        try
        {
            var catalog=GenerationCatalog.Load(GenerationPath,out var warning);
            var p=catalog.Active;
            var plan=GenerationPlan.Configure(p.Workflow,HostConfiguration.ComfyRoot,"","",p.Models,p.Parameters);
            _vramGeneration=p.Name+" · VAE "+(catalog.GpuVae ? "авто" : "CPU")+"\n"+
                (plan.WeightBytes is long bytes ? $"Файлы весов · {bytes/VramBudget.GiB:0.00} GiB" : "Размер весов неизвестен")+
                ". Пик VRAM зависит от размеров, кадров и выгрузки на CPU."+(warning==null?"":"\n"+warning);
        }
        catch(Exception ex){_vramGeneration=ex.Message;}
        VramLlmLinks.Text=ProfileLinks(ShellProfile.ActiveEngine);
        VramGenLinks.Text=ProfileLinks("comfyui");
        UpdateVram();
    }

    // Update VRAM usage display based on available GPU memory and running processes.
    private void UpdateVram()
    {
        var free=FreeGpu;
        var system=_lastSnapshot?.System;
        var llm=Running(_manager.Engine.ModuleId);
        var comfy=Running("comfyui");
        VramUsage.Visibility=free.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if(free is double available && system?.GpuMemoryTotalBytes is ulong total)
        {
            var capacity=total/VramBudget.GiB;
            VramSummary.Text=$"{system.GpuName} · свободно {available:0.00} из {capacity:0.00} GiB";
            VramUsage.Value=Math.Clamp(100*(1-available/capacity),0,100);
        }
        else VramSummary.Text="Нет свежих данных VRAM · обновите показатели";
        var budget=_vramModel!=null && _manager.Preferred is { } p ?
            VramBudget.Estimate(_vramModel.Bytes,_vramModel.KvBytesPerToken,p.Context,p.Cpu,free) : null;
        VramLlm.Text=(llm?"Движок запущен":"Движок не подтверждён как запущенный")+"\n"+_vramModelNote+
            (budget==null ? "" : "\n"+budget.Detail);
        VramGen.Text=(comfy?"Сервер запущен":"Запуск сервера не подтверждён")+"\n"+_vramGeneration;
        VramRelease.IsEnabled=!_actionInProgress && Modules.Any(m=>m.Id=="comfyui" && m.CanReleaseMemory);
        VramAdvice.Foreground=(System.Windows.Media.Brush)FindResource(
            free<VramBudget.Margin || budget?.Warn==true || llm && comfy ? "AmberBrush" : "TextBrush");
        VramAdvice.Text=(llm && comfy ? "Движок и ComfyUI работают одновременно и могут конкурировать за память. " : "")+
            (free<VramBudget.Margin ? "Свободно меньше 1 GiB. Проверьте очередь и выгрузите ненужные модели." :
             budget?.Warn==true ? "Для GGUF мало запаса или оценка неполная. Уменьшите контекст, выберите CPU или меньшую модель." :
             "Перед загрузкой оставьте запас для рабочих буферов и других программ.");
    }
    // Refresh VRAM data and re-read model profiles after user request.
    private async void RefreshVram_Click(object sender,RoutedEventArgs e)
    {
        await RefreshAsync(true);
        ReadVramProfiles();
    }
    // Open the model controls from the memory overview.
    private void VramModels_Click(object sender,RoutedEventArgs e)=>ModelsTab.IsChecked=true;
    // Open generation settings from the memory overview.
    private void VramGeneration_Click(object sender,RoutedEventArgs e)=>GenerationTab.IsChecked=true;

    // Ask the user to review memory pressure before continuing.
    private bool AskMemory(string detail)=>UiDialog.Show(this,detail,"Память и общие службы",
        MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    // Request confirmation before freeing a loaded model.
    internal bool ConfirmUnload(string text)=>AskMemory(text+"\n"+ProfileLinks(ShellProfile.ActiveEngine)+
        "\nСвязанные клиенты могут прервать запросы.");
    // Confirm if VRAM budget allows model loading with context size and warn if needed.
    internal bool ConfirmBudget(ModelEntry model,int context)
    {
        var budget=VramBudget.Estimate(model.Bytes,model.KvBytesPerToken,context,false,FreeGpu);
        return !budget.Warn || AskMemory(Path.GetFileName(model.Key)+"\n"+budget.Detail+
            "\nОценка без рабочих буферов. Можно уменьшить контекст или выбрать CPU. Продолжить?");
    }
    // Check if preferred GGUF model fits VRAM budget and warn if not.
    private bool ConfirmEngineBudget()
    {
        if(_manager.Preferred is not {Source:"GGUF",Cpu:false} choice) return true;
        try {return ConfirmBudget(Gguf.Read(choice.Key),choice.Context);}
        catch(Exception ex){UiDialog.Show(this,ex.Message,"Не удалось проверить GGUF");return false;}
    }
    // Confirm if generation plan fits available VRAM and warn if there is risk.
    private bool ConfirmGenerationMemory(GenerationPlan plan)
    {
        if(FreeGpu is not double free) return true;
        var concurrent=Running(_manager.Engine.ModuleId);
        if(!VramBudget.GenerationRisk(free,plan.WeightBytes,concurrent)) return true;
        return AskMemory($"Свободно {free:0.00} GiB."+(concurrent?" LLM-движок запущен.":"")+
            (plan.WeightBytes is long bytes ? $" Файлы весов занимают {bytes/VramBudget.GiB:0.00} GiB на диске." : "")+
            "\nПиковое потребление неизвестно. Возможна нехватка памяти. Отправить задание?");
    }
}

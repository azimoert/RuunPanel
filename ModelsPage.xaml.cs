// Browse GGUF files and models exposed by the active server. Distinguish the saved preference from the
// model currently loaded in memory.

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using AIControlPanel.Services;
using Microsoft.Win32;

namespace AIControlPanel;

public partial class ModelsPage : UserControl
{
    private readonly MainWindow owner;
    private readonly EngineProfile engine;
    private bool Local=>engine.Kind==EngineProfile.Kobold;
    private ModelLibrary Library=>owner.Library;
    private ModelEntry? Row=>Rows.SelectedItem as ModelEntry;
    private List<ModelEntry> items=[];
    private CancellationTokenSource? scan;

    // Initialize the models page with visibility settings based on local or remote mode.
    internal ModelsPage(MainWindow window)
    {
        owner=window;
        engine=owner.Runtime.Engine;
        InitializeComponent();
        Directories.Visibility=Stop.Visibility=Local ? Visibility.Visible : Visibility.Collapsed;
        Unload.Visibility=Local ? Visibility.Collapsed : Visibility.Visible;
        ShowDefault();
    }
    // Set the default model display text based on runtime preferences and mode.
    private void ShowDefault()
    {
        Reset.IsEnabled=owner.Runtime.Preferred!=null;
        DefaultInfo.Text=owner.Runtime.Preferred is {} c ? "При запуске · "+c.Key+
            (Local ? $" · {c.Context} · {(c.Cpu?"CPU":"GPU")}" : "") :
            Local ? "При запуске · пресет из обзора" : "При запуске · только сервер";
    }
    internal void Cancel() => scan?.Cancel();
    private void RefreshList(object s,RoutedEventArgs e) { Feedback.Text=""; Reload(); }
    // Reload model data from the library with progress tracking and cancellation support.
    internal async void Reload()
    {
        using var progressScope=Banner.Begin("Читаю каталог моделей…");
        Cancel();
        using var source=CancellationTokenSource.CreateLinkedTokenSource(owner.SessionToken);
        scan=source;
        var token=source.Token;
        var id=Row?.Id ?? (owner.Runtime.Preferred is {} c ? c.Source+"|"+c.Key : null);
        items=[];
        Filter(this,null);
        Stop.IsEnabled=false;
        Folders.ItemsSource=Library.Folders;
        Folders.SelectedIndex=0;
        Server.Text=engine.Name+" · проверка…";
        Notice.Text="";
        try
        {
            var state=await owner.Runtime.ReadEngineAsync(token);
            token.ThrowIfCancellationRequested();
            Server.Text=engine.Name+" · "+state.State+" · "+state.Detail;
            Stop.IsEnabled=state.IsRunning;
            var library=Library;
            var (models,issues)=Local ? await Task.Run(()=>library.Scan(token),token)
                : (await owner.Runtime.ServerModelsAsync(token),new List<string>());
            token.ThrowIfCancellationRequested();
            items=models.OrderByDescending(m=>m.Instance!=null).ThenBy(m=>m.Name).ToList();
            Notice.Text=(items.Count==0 ? Local ? "Добавьте папку с GGUF." : "Проверьте запуск сервера и наличие моделей." :
                $"Найдено · {items.Count}  |  Поиск по имени, пути или задаче")+" "+string.Join(" · ",issues.Take(3));
            Filter(this,null);
            if (Rows.Items.Cast<ModelEntry>().FirstOrDefault(m=>m.Id==id) is {} match) Rows.SelectedItem=match;
        }
        catch(Exception ex) { if(!token.IsCancellationRequested) Notice.Text=Banner.Error(ex.Message); }
        finally { if(scan==source) scan=null; }
    }
    // Filter displayed models based on the search query text.
    private void Filter(object s,TextChangedEventArgs? e)
    {
        if(Rows==null) return;
        var q=Query.Text.Trim();
        Rows.ItemsSource=items.Where(m=>$"{m.Name} {m.Key} {m.Architecture} {m.Quant} {Library.Tasks.GetValueOrDefault(m.Id)}".Contains(q,StringComparison.OrdinalIgnoreCase)).ToList();
        Rows.SelectedIndex=0;
        Details.Visibility=Row==null ? Visibility.Collapsed : Visibility.Visible;
    }
    // Update UI elements with selected model details and enable/disable controls accordingly.
    private void Pick(object s,SelectionChangedEventArgs e)
    {
        if(Row is not {} m) return;
        Title.Text=m.Name;
        FileKey.Text=m.Key;
        TaskLabel.Text=Library.Tasks.GetValueOrDefault(m.Id) ?? "";
        var valid=m.Problem==null && !m.Embedding;
        var status=m.Problem ?? (m.Embedding ? "Эмбеддинги · для чата недоступна" :
            Local ? "Кандидат для KoboldCpp · поддержка зависит от версии" : m.Instance!=null ? "Загружена · "+m.Instance : "В каталоге сервера");
        Description.Text=$"{m.Architecture} · {m.Summary} · контекст {(m.Context>0 ? m.Context.ToString() : "неизвестен")}\n{status}";
        DevicePanel.Visibility=Local && valid ? Visibility.Visible : Visibility.Collapsed;
        var choice=owner.Runtime.Preferred;
        if(choice?.Key!=m.Key) choice=null;
        Cpu.IsChecked=choice?.Cpu ?? true;
        Tokens.Text=(choice?.Context ?? (m.Context>0 ? Math.Min(m.Context,2048) : 2048)).ToString();
        Estimate(this,null);
        Choose.IsEnabled=valid;
        Start.IsEnabled=valid && m.Instance==null;
        Unload.IsEnabled=valid && m.Instance!=null;
    }
    // Refresh the model editor for the selected device.
    private void DeviceChanged(object sender,RoutedEventArgs e)=>Estimate(this,null);
    // Refresh the displayed memory estimate.
    internal void UpdateBudget()=>Estimate(this,null);
    // Estimate memory usage based on tokens, context, and hardware selection.
    private void Estimate(object s,TextChangedEventArgs? e)
    {
        if(Row is not {} m || Memory==null) return;
        if(!Local){Memory.Text="Размещение и контекст определяет сервер. Прогноз VRAM недоступен.";return;}
        if(!int.TryParse(Tokens.Text,out var n) || n<=0){Memory.Text="Введите число токенов";return;}
        Memory.Text=Cpu.IsChecked==true ? "CPU · "+m.Estimate(n) :
            VramBudget.Estimate(m.Bytes,m.KvBytesPerToken,n,false,owner.FreeGpu).Detail;
    }
    // Create a model choice object with selected parameters and direct arguments.
    private ModelChoice Choice()
    {
        var m=Row ?? throw new InvalidOperationException("Выберите модель.");
        var c=new ModelChoice(m.Key,m.Source,Local && int.TryParse(Tokens.Text,out var n) ? n : Local ? 0 : 2048,Cpu.IsChecked==true);
        if(Local) StackManager.DirectArguments(engine,c);
        return c;
    }
    // Confirm memory allocation based on local mode, CPU selection, and budget check.
    private bool ConfirmMemory(ModelChoice choice)
    {
        return !Local || choice.Cpu || Row is not {} m || owner.ConfirmBudget(m,choice.Context);
    }
    // Save the selected model choice to the library and update the default display.
    private void SaveChoice(object s,RoutedEventArgs e)
    {
        try
        {
            var selected=new Dictionary<string,ModelChoice>(Library.Selected);
            if(s==Reset) selected.Remove(engine.Id);
            else
            {
                var choice=Choice();
                if(!ConfirmMemory(choice)) return;
                selected[engine.Id]=choice;
            }
            owner.SaveLibrary(Library with { Selected=selected });
            ShowDefault();
            Feedback.Text="Сохранено. Работающий сервер не изменён.";
        }
        catch(Exception ex) { Feedback.Text=Banner.Error(ex.Message); }
    }
    // Save a custom task label for the selected model in the library.
    private void SaveTask(object s,RoutedEventArgs e)
    {
        Banner.ClearError();
        if(Row is not {} m) return;
        try
        {
            var tasks=new Dictionary<string,string>(Library.Tasks);
            if(TaskLabel.Text.Trim() is { Length:>0 } tag) tasks[m.Id]=tag; else tasks.Remove(m.Id);
            owner.SaveLibrary(Library with { Tasks=tasks });
            Feedback.Text="Метка сохранена.";
        }
        catch(Exception ex) { Feedback.Text=Banner.Error(ex.Message); }
    }
    // Add or remove a folder from the library's folder list and save changes.
    private void Folder(object s,RoutedEventArgs e)
    {
        try
        {
            var paths=Library.Folders.ToList();
            if(s==AddFolder)
            {
                var dlg=new OpenFolderDialog();
                if(UiDialog.Pick(dlg,owner)!=true || paths.Contains(dlg.FolderName,StringComparer.OrdinalIgnoreCase)) return;
                paths.Add(dlg.FolderName);
            }
            else if(Folders.SelectedItem is string folder) paths.Remove(folder); else return;
            owner.SaveLibrary(Library with { Folders=paths.ToArray() });
            Feedback.Text="Список папок сохранён. Выбор для запуска сохранён отдельно.";
            Reload();
        }
        catch(Exception ex) { Feedback.Text=Banner.Error(ex.Message); }
    }
    // Start or stop a model with confirmation and update the UI based on engine response.
    private async void Change(object s,RoutedEventArgs e)
    {
        using var progressScope=Banner.Begin("Ожидаю ответа движка…");
        try
        {
            if(s!=Start && !owner.ConfirmUnload(s==Stop ? "Остановить KoboldCpp и выгрузить текущую модель независимо от выделения?" :
                "Выгрузить модель "+Row?.Name+" из "+engine.Name+"?")) return;
            var c=s==Stop ? new ModelChoice("","GGUF",2048,true) : Choice();
            if(s==Start && !ConfirmMemory(c)) return;
            Feedback.Text="Ожидаю подтверждения движка…";
            Feedback.Text=await owner.RunModelAsync(c,s==Start);
        }
        catch(Exception ex) { Feedback.Text=Banner.Error(ex.Message); }
        if(owner.ModelsHost.Content==this && IsVisible) Reload();
    }
    // Open a web link to the Hugging Face model page for the selected model.
    private void Link(object s,RoutedEventArgs e)
    {
        try
        {
            if(Row is {} m) Process.Start(new ProcessStartInfo("https://huggingface.co/models?search="+Uri.EscapeDataString(m.Name)){ UseShellExecute=true });
        }
        catch(Exception ex) { Feedback.Text=Banner.Error(ex.Message); }
    }
}

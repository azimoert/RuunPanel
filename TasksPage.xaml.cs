// Compose reusable tasks from engine, frontend, model and generation choices. Show the changes before
// applying a task or undoing the previous selection.

using AIControlPanel.Services;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace AIControlPanel;

public partial class TasksPage : UserControl
{
    private readonly MainWindow owner;
    private TaskState state=null!;
    private TaskBook book=null!;
    private bool filling;
    private string slot=TaskBook.Names[0];
    internal bool Dirty {get;private set;}
    private sealed record Option(ModelChoice? Value,string Label);
    // Initialize the TasksPage with the main window, set up tracking for unsaved changes, and populate task
    // slots.
    internal TasksPage(MainWindow window)
    {
        owner=window;
        InitializeComponent();
        Banner.Track(this,()=>Dirty?"Есть несохранённые изменения":null);
        Slot.ItemsSource=TaskBook.Names;
    }
    private IEnumerable<ModelChoice> Known()=>state.Library.Selected.Values
        .Concat(book.Slots.Values.Select(x=>x.Model).OfType<ModelChoice>()).Distinct();
    private static string Label(ModelChoice? c)=>c==null ? "Без выбора модели" :
        c.Source=="GGUF" ? Path.GetFileName(c.Key)+" · "+c.Context+(c.Cpu?" · CPU":" · GPU") : c.Key;
    // Populate the model selection dropdown with options based on the selected engine and source.
    private void Models(ModelChoice? selected)
    {
        var engine=(EngineProfile?)Engine.SelectedItem;
        var source=engine?.Kind==EngineProfile.Kobold ? "GGUF" : engine?.Kind;
        var options=Known().Cast<ModelChoice?>().Append(selected).Where(c=>c?.Source==source && c!=null)
            .Distinct().Prepend(null).Select(x=>new Option(x,Label(x))).ToArray();
        Model.ItemsSource=options;
        Model.SelectedItem=options.FirstOrDefault(x=>x.Value==selected);
    }
    // Reload task data from disk, update the UI, and show any warnings or errors encountered.
    internal void Reload()
    {
        try
        {
            TaskProfile? draft=null;
            if(Dirty) try { draft=Read(); } catch(InvalidDataException) { Dirty=false; }
            state=owner.TaskStateNow();
            book=TaskBook.Load(owner.TasksPath,out var warning);
            IsEnabled=true;
            ShowProfile(draft??Default(),draft!=null);
            if(warning!=null) Notice.Text=warning;
        }
        catch(Exception ex){IsEnabled=false;Notice.Text=Banner.Error(ex.Message);}
    }
    // Generate a default task profile based on the selected slot and current state, adjusting for specific
    // cases.
    private TaskProfile Default()
    {
        if(book.Slots.TryGetValue(slot,out var saved)) return saved;
        var p=state.Current;
        var gen=slot=="Видео" ? "wan-image" : slot=="Графика" ? "moss" : p.Generation;
        if(!state.Generation.Profiles.Any(x=>x.Id==gen)) gen=p.Generation;
        return slot=="Экономичный" ? p with {GpuVae=false,Model=p.Model is {Source:"GGUF"} c ?
            c with {Cpu=true,Context=Math.Min(c.Context,2048)} : p.Model} : p with {Generation=gen};
    }
    // Populate the UI with the selected task profile's settings, including shells, engines, and models.
    private void ShowProfile(TaskProfile p,bool dirty)
    {
        filling=true;
        try
        {
            Slot.SelectedItem=slot;
            Shell.ItemsSource=state.Shells.Profiles;
            Engine.ItemsSource=state.Engines.Profiles;
            Generation.ItemsSource=state.Generation.Profiles;
            Shell.SelectedItem=state.Shells.Profiles.FirstOrDefault(x=>x.Id==p.Shell);
            Engine.SelectedItem=state.Engines.Profiles.FirstOrDefault(x=>x.Id==p.Engine);
            Generation.SelectedItem=state.Generation.Profiles.FirstOrDefault(x=>x.Id==p.Generation);
            Models(p.Model);
            Gpu.IsChecked=p.GpuVae;
        }
        finally {filling=false;}
        UpdatePreview(dirty);
    }
    // Read the current task profile from the UI, ensuring all required selections are made.
    private TaskProfile Read()
    {
        if(Shell.SelectedItem is not ShellProfile s || Engine.SelectedItem is not EngineProfile e ||
           Generation.SelectedItem is not GenerationProfile g || Model.SelectedItem is not Option m)
            throw new InvalidDataException("Укажите все связи. Удалённые профили нужно выбрать заново.");
        return new(s.Id,e.Id,m.Value,g.Id,Gpu.IsChecked==true);
    }
    // Compare the current and new task states, listing any changes in shells, engines, models, or settings.
    private string Difference(TaskState n)
    {
        string Vae(bool gpu)=>gpu?"авто":"CPU";
        var changes=new List<string>();
        var before=state.Current;
        var after=n.Current;
        if(before.Shell!=after.Shell) changes.Add($"Оболочка · {state.Shells.Active.Name} → {n.Shells.Active.Name}");
        if(before.Engine!=after.Engine) changes.Add($"Движок · {state.Engines.Active.Name} → {n.Engines.Active.Name}");
        if(before.Model!=after.Model)
        {
            var left=Label(before.Model);
            var right=Label(after.Model);
            if(left==right) { left=before.Model?.ToString(); right=after.Model?.ToString(); }
            changes.Add($"Модель · {left} → {right}");
        }
        if(before.Generation!=after.Generation) changes.Add($"Генерация · {state.Generation.Active.Name} → {n.Generation.Active.Name}");
        if(before.GpuVae!=after.GpuVae) changes.Add($"VAE · {Vae(before.GpuVae)} → {Vae(after.GpuVae)}");
        return changes.Count==0?"Изменений нет.":string.Join("\n",changes);
    }
    // Set preview state and enable/disable buttons based on profile changes and validity.
    private void UpdatePreview(bool dirty)
    {
        Dirty=dirty;
        Banner.ClearError();
        ApplyButton.IsEnabled=false;
        UndoButton.IsEnabled=!dirty && book.Undo!=null;
        try
        {
            var p=Read();
            var next=state.Select(p);
            Preview.Text=Difference(next);
            var saved=!dirty && book.Slots.ContainsKey(slot);
            Notice.Text=!saved ? "Черновик · сохраните набор перед применением." :
                p==state.Current ? "Совпадает с текущим выбором." : "Набор сохранён.";
            var deps=next.Shells.Active.Dependencies.Concat(next.Engines.Active.Dependencies)
                .Select(id=>id==ShellProfile.ActiveEngine ? next.Engines.Active.Name : ShellProfile.Shared.GetValueOrDefault(id,id))
                .Distinct().ToArray();
            if(deps.Length>0) Preview.Text+="\nОбщие зависимости · "+string.Join(", ",deps);
            Model.ToolTip=p.Model?.Key??"Сохраните нужную модель и контекст в разделе «Модели».";
            var problem=next.Shells.Active.Problem();
            if(problem!=null) Notice.Text+="\n"+problem;
            if(!File.Exists(next.Engines.Active.Location)) Notice.Text+="\nФайл движка не найден.";
            if(!File.Exists(next.Generation.Active.Workflow)) Notice.Text+="\nWorkflow не найден.";
            if(p.Model is {Source:"GGUF"} c && !File.Exists(c.Key)) throw new InvalidDataException("Нет файла модели. Выберите другую.");
            ApplyButton.IsEnabled=saved && p!=state.Current;
        }
        catch(Exception ex){Preview.Text=Banner.Error(ex.Message);Notice.Text="Проверьте связи профиля.";}
    }
    // Check for pending edits before replacing the current selection.
    private bool Discard()=>!Dirty || UiDialog.Show(owner,"Отбросить правки задачи?","Задачи",
        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    // Restore the previous slot if the user declines to discard edits.
    private void Switch(object s,SelectionChangedEventArgs e)
    {
        if(filling || Slot.SelectedItem is not string key) return;
        if(!Discard()){filling=true;Slot.SelectedItem=slot;filling=false;return;}
        slot=key;
        ShowProfile(Default(),false);
    }
    // Update model selection and trigger preview update when engine profile changes.
    private void Changed(object s,SelectionChangedEventArgs e)
    {
        if(filling || state==null) return;
        if(s==Engine && Engine.SelectedItem is EngineProfile engine)
        {
            filling=true;
            Models(state.Library.Selected.GetValueOrDefault(engine.Id));
            filling=false;
        }
        UpdatePreview(true);
    }
    private void Edited(object s,RoutedEventArgs e)=>UpdatePreview(true);
    private void Reset(object s,RoutedEventArgs e)=>ShowProfile(Default(),false);
    // Take a snapshot of the form for later comparison.
    private void Capture(object s,RoutedEventArgs e)=>ShowProfile(state.Current,true);
    // Save current profile to the task slot and update preview after successful save.
    private void Save(object s,RoutedEventArgs e)
    {
        Banner.ClearError();
        try
        {
            var p=Read();
            state.Select(p);
            var next=book with {Slots=new(book.Slots){[slot]=p}};
            next.Save(owner.TasksPath);
            book=next;
            UpdatePreview(false);
        }
        catch(Exception ex){Notice.Text=Banner.Error(ex.Message);}
    }
    // Apply selected profile to the system, handle undo, and notify user of result.
    private async void Apply(object s,RoutedEventArgs e)
    {
        using var progressScope=Banner.Begin("Применяю профиль…");
        try
        {
            var undo=s==UndoButton ? book.Undo : null;
            var p=undo?.Previous??book.Slots[slot];
            var next=state.Select(p,undo);
            if(undo==null && p.Model is {Source:"GGUF"} c) StackManager.DirectArguments(next.Engines.Active,c);
            var text=Difference(next);
            if(undo!=null && undo.ChangedEngine!=p.Engine)
                text+="\nТакже вернуть модель для "+state.Engines.Profiles.Single(x=>x.Id==undo.ChangedEngine).Name+" · "+Label(undo.PreviousModel);
            if(UiDialog.Show(owner,text+"\n\nРаботающие службы останутся запущенными. Переключить выбор?",
               "Задачи",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            await owner.ApplyTaskAsync(state,next,book with {Undo=undo==null ? state.Snapshot(p.Engine) : null});
            Reload();
            Notice.Text=undo==null ? "Применено · "+slot : "Предыдущий выбор восстановлен.";
        }
        catch(Exception ex){Notice.Text=Banner.Error(ex.Message);}
    }
    // Import a profile from a file if it's valid and not too large, then display it.
    private void Import(object s,RoutedEventArgs e)
    {
        try
        {
            var d=new OpenFileDialog{Filter="Профиль Ruun|*.json"};
            if(UiDialog.Pick(d,owner)!=true || !Discard()) return;
            if(new FileInfo(d.FileName).Length>4096) throw new InvalidDataException("Слишком большой файл.");
            ShowProfile(TaskProfile.Import(File.ReadAllText(d.FileName),state,Known()),true);
        }
        catch(Exception ex){Notice.Text=Banner.Error(ex.Message);}
    }
    // Export current profile to a file outside the task directory with sanitized data.
    private void Export(object s,RoutedEventArgs e)
    {
        Banner.ClearError();
        try
        {
            var json=Read().Export();
            var d=new SaveFileDialog{Filter="Профиль Ruun|*.json",FileName="Ruun-"+slot+".json"};
            if(UiDialog.Pick(d,owner)!=true) return;
            if(Path.GetDirectoryName(d.FileName)!.Equals(Path.GetDirectoryName(owner.TasksPath),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Выберите папку вне рабочих настроек.");
            File.WriteAllText(d.FileName,json);
            Notice.Text="Экспортировано без путей и ключей.";
        }
        catch(Exception ex){Notice.Text=Banner.Error(ex.Message);}
    }
}

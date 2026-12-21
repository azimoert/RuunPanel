// Prepare a generation request for ComfyUI. The editor combines a workflow, model overrides and parameters
// before handing the job to the local queue.

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using AIControlPanel.Services;
using Microsoft.Win32;

namespace AIControlPanel;

public partial class GenerationPage : UserControl
{
    private readonly MainWindow owner;
    private GenerationCatalog catalog=GenerationCatalog.Defaults();
    private GenerationProfile? current;
    private bool filling;
    internal bool PendingVae=>VaeMode.SelectedIndex>=0 && (VaeMode.SelectedIndex==1)!=catalog.GpuVae;
    internal bool Tracking=>owner.Jobs.Busy;
    internal bool HasInput=>Prompt.Text.Length>0 || Reference.Text.Length>0;
    private int revision;
    private string? result;
    internal bool HasChanges {get; private set;}

    // Initialize generation page, load catalog, and set initial UI state and notices.
    internal GenerationPage(MainWindow window)
    {
        owner=window;
        InitializeComponent();
        Banner.Track(this,()=>HasChanges?"Есть несохранённые изменения":PendingVae?"Режим VAE не сохранён":PendingInput?"Есть неотправленный запрос":null);
        try
        {
            catalog=GenerationCatalog.Load(owner.GenerationPath,out var warning);
            ProfileNotice.Text=warning ?? "";
        }
        catch(Exception ex) { ProfileNotice.Text=Banner.Error("generation.json · "+ex.Message); }
        VaeMode.SelectedIndex=catalog.GpuVae ? 1 : 0;
        VaeMode.SelectionChanged+=(_,_)=>ShowVae();
        ShowVae();
        ResetList();
        DraftStatus();
    }

    // Update VAE mode notice with current setting and instructions for changing it.
    private void ShowVae()
    {
        var saved=catalog.GpuVae ? "GPU · авто" : "CPU";
        VaeNotice.Text="Сохранено · "+saved+((VaeMode.SelectedIndex==1)!=catalog.GpuVae
            ? " · нажмите «Сохранить VAE» для смены режима."
            : " · для всех профилей со следующего запуска сервера.");
    }

    // Save selected VAE mode to catalog and update runtime configuration.
    private void SaveVae(object sender,RoutedEventArgs e)
    {
        Banner.ClearError();
        try
        {
            var next=catalog with {GpuVae=VaeMode.SelectedIndex==1};
            next.Save(owner.GenerationPath);
            catalog=next;
            owner.Runtime.GpuVae=next.GpuVae;
            ShowVae();
        }
        catch(Exception ex) { VaeNotice.Text=Banner.Error(ex.Message); }
    }

    // Refresh profile list and set active profile in UI.
    private void ResetList()
    {
        filling=true;
        Profiles.ItemsSource=catalog.Profiles;
        Profiles.SelectedItem=catalog.Active;
        filling=false;
        ActiveLabel.Text="Активен · "+catalog.Active.Name;
        Fill(catalog.Active);
    }

    // Populate UI with selected profile data and reset parameter and asset views.
    private void Fill(GenerationProfile? p)
    {
        filling=true;
        current=p;
        parameterEdits=new(p?.Parameters ?? new());
        selection=p?.Models ?? new();
        Label.Text=p?.Name ?? "";
        Workflow.Text=p?.Workflow ?? "";
        Reference.Text="";
        filling=false;
        HasChanges=p==null;
        ResetParameterView();
        ResetAssets();
        ShowPlan();
    }

    // Enable or disable run button based on changes and active profile status.
    internal void UpdateRun()
    {
        Run.IsEnabled=!HasChanges && current?.Id==catalog.ActiveId;
        Run.Content=Tracking ? "В очередь" : "Создать";
    }

    // Clear parameters and reset views when workflow or other text changes.
    private void Edited(object sender,TextChangedEventArgs e)
    {
        if(filling || Run==null) return;
        if(sender==Workflow)
        {
            selection=new();
            parameterEdits.Clear();
            ResetParameterView();
            ResetAssets();
        }
        HasChanges=true;
        revision++;
        Report.Text="Проверьте изменения и сохраните профиль перед запуском.";
        ProfileNotice.Text="";
        UpdateRun();
    }

    // Confirm that the current edits can be abandoned.
    private bool CanDiscard()=>!(HasChanges || PendingInput && Reference.Text.Length>0) || UiDialog.Show(owner,"Сбросить правки профиля и ссылку на исходник? Текст запроса останется.","Генерация",
        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;

    // Load selected profile into UI after confirming user can discard current changes.
    private void Selected(object s,SelectionChangedEventArgs e)
    {
        if(filling || Profiles.SelectedItem is not GenerationProfile p) return;
        if(!CanDiscard())
        {
            filling=true;
            Profiles.SelectedItem=current;
            filling=false;
            return;
        }
        ProfileNotice.Text=p.Id==catalog.ActiveId ? "" : "Чтобы использовать этот профиль, нажмите «Сохранить и выбрать».";
        Fill(p);
    }

    // Add new profile by clearing UI and prompting for name and workflow.
    private void Add(object s,RoutedEventArgs e)
    {
        if(!CanDiscard()) return;
        Profiles.SelectedIndex=-1;
        ProfileNotice.Text="Укажите имя и доверенный API workflow.";
        Fill(null);
        Label.Focus();
    }

    // Undo changes and reset UI to last saved state.
    private void Undo(object s,RoutedEventArgs e)
    {
        if(PendingInput && Reference.Text.Length>0 && !CanDiscard()) return;
        Banner.ClearError();
        ProfileNotice.Text="";
        ResetList();
    }

    // Save updated catalog and refresh profile list with success notice.
    private void Commit(GenerationCatalog next)
    {
        next.Save(owner.GenerationPath);
        catalog=next;
        ResetList();
        ProfileNotice.Text="Сохранено · "+catalog.Active.Name;
    }

    // Save current profile with new name and workflow to catalog.
    private void Save(object s,RoutedEventArgs e)
    {
        Banner.ClearError();
        try
        {
            var previousReference=Reference.Text;
            var p=new GenerationProfile(current?.Id ?? Guid.NewGuid().ToString("N"),Label.Text.Trim(),Workflow.Text.Trim()) { Models=selection, Parameters=new(parameterEdits) };
            _=ReadPlan();
            var entries=catalog.Profiles.ToList();
            if(current==null) entries.Add(p); else entries[entries.IndexOf(current)]=p;
            Commit(catalog with {ActiveId=p.Id,Profiles=entries.ToArray()});
            Reference.Text=previousReference;
            ShowPlan();
        }
        catch(Exception ex) { ProfileNotice.Text=Banner.Error(ex.Message); }
    }

    // Remove selected profile from catalog after user confirmation.
    private void Remove(object s,RoutedEventArgs e)
    {
        if(current==null || current.Id==catalog.ActiveId)
        {
            ProfileNotice.Text="Выберите неактивный сохранённый профиль для удаления.";
            return;
        }
        if(!CanDiscard()) return;
        if(UiDialog.Show(owner,"Убрать профиль «"+current.Name+"» из списка? Файлы останутся на диске.",
            "Генерация",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        try { Commit(catalog with {Profiles=catalog.Profiles.Where(p=>p.Id!=current.Id).ToArray()}); }
        catch(Exception ex) { ProfileNotice.Text=Banner.Error(ex.Message); }
    }

    // Open file dialog to select image or workflow file and update reference.
    private void Browse(object s,RoutedEventArgs e)
    {
        try
        {
            var input=Path.Combine(HostConfiguration.ComfyRoot,"input");
            var image=s==PickImage;
            var dlg=new OpenFileDialog { Filter=image ? "Изображения|*.png;*.jpg;*.jpeg;*.webp" : "Workflow API|*.json" };
            if(image) dlg.InitialDirectory=input;
            if(UiDialog.Pick(dlg,owner)!=true) return;
            if(image)
            {
                var relative=Path.GetRelativePath(input,dlg.FileName);
                GenerationPlan.Under(input,relative);
                Reference.Text=relative.Replace('\\','/');
            }
            else Workflow.Text=dlg.FileName;
            ShowPlan();
        }
        catch(Exception ex) { ProfileNotice.Text=Banner.Error(ex.Message); }
    }

    private GenerationPlan ReadPlan()=>GenerationPlan.Configure(Workflow.Text.Trim(),HostConfiguration.ComfyRoot,
        Reference.Text.Trim().Replace('\\','/'),Prompt.Text.Trim(),selection,parameterEdits);

    // Parse workflow and display plan details or error message.
    private GenerationPlan? ShowPlan()
    {
        revision++;
        UpdateRun();
        if(string.IsNullOrWhiteSpace(Workflow.Text))
        {
            Report.Text="Выберите JSON в формате API.";
            ImageFields.Visibility=Visibility.Collapsed;
            return null;
        }
        try
        {
            var plan=ReadPlan();
            ImageFields.Visibility=plan.Reference ? Visibility.Visible : Visibility.Collapsed;
            var info=plan.Reference && plan.Nodes.Contains("Wan22ImageToVideoLatent")
                ? "Видео из изображения · для ускорения VAE выберите GPU до запуска ComfyUI.\n" : "";
            Report.Text=info+string.Join("\n",plan.Errors.Prepend(PathDiagnostics.Comfy()).OfType<string>()
                .Concat(plan.Notes).Append("Файлы · "+plan.Files.Length).Concat(plan.Files)
                .Append("Узлы · "+string.Join(", ",plan.Nodes))
                .Append("Наличие узлов на сервере проверяется кнопкой «Проверить» и перед отправкой."));
            return plan;
        }
        catch(Exception ex) { Report.Text=Banner.Error(ex.Message); return null; }
    }

    // Update server status and detail text from module information.
    internal void RefreshStatus()
    {
        DraftStatus(false);
        var module=owner.Modules.Single(m=>m.Id=="comfyui");
        State.Text=module.State+" · "+module.Detail;
    }
    // Start generation server and update status with progress banner.
    private async void Boot(object s,RoutedEventArgs e)
    {
        using var progressScope=Banner.Begin("Запускаю ComfyUI…");
        await owner.StartGenerationServerAsync();
        RefreshStatus();
    }

    // Display availability of generation nodes or missing dependencies after validation.
    private async void Check(object s,RoutedEventArgs e)
    {
        using var progressScope=Banner.Begin("Проверяю узлы…");
        var plan=ShowPlan();
        if(plan==null) return;
        var version=revision;
        try
        {
            var missing=await owner.Runtime.CheckGenerationAsync(plan,owner.SessionToken);
            if(version==revision) Report.Text=(missing.Length==0 ? "Все узлы доступны." : "Не хватает зависимостей · "+string.Join(", ",missing))+"\n"+Report.Text;
        }
        catch(Exception ex) { if(version==revision) Report.Text=Banner.Error(ex.Message)+"\n"+Report.Text; }
    }

    // Validate input and submit a generation job if user confirms adding to queue.
    private async void Generate(object s,RoutedEventArgs e)
    {
        if(!Run.IsEnabled) return;
        if(string.IsNullOrWhiteSpace(Prompt.Text)) { Job.Text="Введите запрос."; return; }
        var plan=ShowPlan();
        if(plan==null || plan.Errors.Length>0) { Job.Text="Исправьте ошибки проверки."; return; }
        if(UiDialog.Show(owner,$"Добавить «{current!.Name}» в очередь панели для автоматической отправки в ComfyUI? Используйте только доверенные workflow. Запрос и параметры сохранятся в локальной истории. Возможна высокая нагрузка на GPU.\n{current.Workflow}\n{string.Join("\n",plan.Notes)}",
            "Генерация",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        await SubmitAsync(plan,GenerationJob.Capture(current,Prompt.Text.Trim(),Reference.Text.Trim(),plan),true);
    }

    // Rebuild and resubmit a generation job with optional parameters if user confirms.
    internal async Task<bool> RepeatAsync(GenerationJob job,string? prompt,Dictionary<string,string>? parameters)
    {
        var plan=job.Rebuild(catalog,HostConfiguration.ComfyRoot);
        if(parameters!=null)
        {
            job=job.Variant(prompt??"",parameters,HostConfiguration.ComfyRoot);
            plan=job.Rebuild(catalog,HostConfiguration.ComfyRoot);
        }
        var text=job.Prompt.Length>400 ? job.Prompt[..400]+"…" : job.Prompt;
        if(MessageBox.Show(owner,UiLanguage.ConfirmRepeat(job.Profile.Name,text,job.Reference,string.Join("\n",plan.Notes)),
            UiLanguage.Text("Повтор генерации"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return false;
        owner.GenerationTab.IsChecked=true;
        return await SubmitAsync(plan,GenerationJob.Capture(job.Profile,job.Prompt,job.Reference,plan));
    }

    // Enqueue a generation job, update UI, and return success or failure status.
    private async Task<bool> SubmitAsync(GenerationPlan plan,GenerationJob request,bool fromEditor=false)
    {
        try
        {
            if(plan.Errors.Length>0) throw new InvalidOperationException(string.Join("\n",plan.Errors));
            var op=owner.Jobs.Enqueue(request.WithReferenceHash(HostConfiguration.ComfyRoot));
            if(fromEditor) op.EditorInput=Input;
            owner.Track(op);
            UpdateRun();
            if(owner.Jobs.Current!=null || owner.Jobs.Paused)
            {
                Job.Text="Добавлено в очередь панели · "+op.Title;
                return true;
            }
            await PumpAsync();
            return true;
        }
        catch(Exception ex){Job.Text=Banner.Error(ex.Message);return false;}
    }

    // Process queued requests in order and pause when recovery needs a decision.
    internal async Task PumpAsync()
    {
        var token=owner.SessionToken;
        while(!token.IsCancellationRequested && !owner.Jobs.Paused && owner.Jobs.Current==null)
        {
            // Validate saved work before consuming its local ID.
            if(owner.Jobs.Waiting.FirstOrDefault() is {Checkpoint:not null} head)
            {
                try { head.Request!.Rebuild(catalog,HostConfiguration.ComfyRoot); }
                catch(Exception ex) { owner.Jobs.Pause("Проверьте сохранённое задание · "+ex.Message); break; }
            }
            if(owner.Jobs.Start() is not {} op) break;
            UpdateRun();
            owner.ShowOperations();
            try { await ExecuteOneAsync(op,token); }
            catch(Exception ex)
            {
                op.State="Ошибка";
                op.Detail=ex.Message;
                Job.Text=Banner.Error(ex.Message);
            }
            finally
            {
                owner.Jobs.Complete(op);
                UpdateRun();
                if(!token.IsCancellationRequested) owner.NotifyOperation(op);
            }
        }
        if(!token.IsCancellationRequested)
        {
            if(owner.Jobs.Paused && owner.Jobs.Waiting.FirstOrDefault()?.Detail is {Length:>0} reason)
            {
                Job.Text=Banner.Error(reason);
                owner.NotifyPause(owner.Jobs.Waiting.First());
            }
            DraftStatus();
            owner.ShowOperations();
        }
    }

    // Rebuild the request and track its server ID through completion or failure.
    private async Task ExecuteOneAsync(Operation op,CancellationToken token)
    {
        var original=op.Request!;
        var plan=original.Rebuild(catalog,HostConfiguration.ComfyRoot);
        var request=GenerationJob.Capture(original.Profile,original.Prompt,original.Reference,plan)
            with {Created=original.Created,ReferenceHash=original.ReferenceHash};
        var history=GenerationHistory.Current();
        string warning="";
        // Save job status to history or mark failure if saving fails.
        void Record(string status)
        {
            try { history.Save(request with {State=status,FinishedUtc=status=="Принято" ? null : DateTime.UtcNow}); warning=""; }
            catch(Exception) { warning=" · Не удалось сохранить историю."; }
        }
        Open.IsEnabled=false;
        using var watch=CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            Job.Foreground=(System.Windows.Media.Brush)FindResource("GreenBrush");
            Job.Text="Проверяю узлы и очередь…";
            // Associate the accepted request with the server ID used for progress and history.
            var id=await owner.QueueGenerationAsync(plan);
            var started=Stopwatch.GetTimestamp();
            op.ServerId=id;
            if(op.EditorInput is {} input) submittedInput=input;
            request=request with {Id=id};
            Record("Принято");
            op.State="В ComfyUI";
            _=StackManager.WatchProgressAsync(op,plan.ClientId,watch.Token);
            Job.Text=request.Profile.Name+" · задание принято · "+id+warning;
            owner.ShowOperations();
            // Poll for a final result even when progress events are unavailable.
            for(var i=0;i<900;i++)
            {
                await Task.Delay(2000,token);
                var path=await StackManager.GenerationResultAsync(id,token);
                if(path==null)
                {
                    if(op.RemovedPending) throw new JobStoppedException("Сервер подтвердил удаление из очереди.");
                    continue;
                }
                op.File=result=path;
                owner.RecordDuration("ComfyUI · "+(Path.GetExtension(path).Equals(".mp4",StringComparison.OrdinalIgnoreCase) ? "видео" : "изображение"),
                    Stopwatch.GetElapsedTime(started).TotalSeconds);
                Open.IsEnabled=true;
                op.State="Готово";
                op.Detail=Job.Text="Готово · "+path;
                return;
            }
            op.State="Ожидание завершено";
            op.Detail=Job.Text="Проверьте историю ComfyUI · "+id;
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested)
        { op.State="Статус неизвестен"; }
        catch(JobStoppedException ex)
        {
            op.State="Отменено";
            op.Detail=Job.Text=Banner.Error(ex.Message);
        }
        catch(Exception ex)
        {
            op.State="Ошибка";
            Job.Foreground=System.Windows.Media.Brushes.LightSalmon;
            op.Detail=Job.Text=Banner.Error(ex.Message);
        }
        finally
        {
            watch.Cancel();
            if(op.ServerId!=null)
            {
                Record(op.State);
                if(warning!="" && !Job.Text.EndsWith(warning)) Job.Text+=warning;
                if(!token.IsCancellationRequested) owner.RefreshGallery();
            }
        }
    }

    // Open file explorer to selected result file or show error if file is missing.
    private void Reveal(object s,RoutedEventArgs e)
    {
        try
        {
            if(!File.Exists(result)) throw new FileNotFoundException("Результат перемещён или удалён.");
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList={"/select,",result!} });
        }
        catch(Exception ex) { Job.Text=Banner.Error(ex.Message); }
    }
}

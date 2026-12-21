// Recheck shared dependencies after the user reviews a shutdown.
// Keep stack review, explicit approval and the step report in the main window.
using System.Windows;
using AIControlPanel.Services;

namespace AIControlPanel;

public partial class MainWindow
{
    private TaskCompletionSource<bool>? _stackChoice;
    // Route startup through the stack review before running commands.
    private async void StartAll_Click(object sender,RoutedEventArgs e)=>await ReviewStackAsync(true);
    // Review shutdown dependencies before stopping any service.
    private async void StopAll_Click(object sender,RoutedEventArgs e)=>await ReviewStackAsync(false);
    private CancellationTokenSource? _stackInspection;
    // Cancel the stack inspection and reject the stack choice task.
    private void CancelStackReview()
    {
        _stackInspection?.Cancel();
        _stackChoice?.TrySetResult(false);
    }
    // Accept or reject the stack choice based on the clicked button.
    private void StackChoice(object sender,RoutedEventArgs e)
    {
        if(sender==StackConfirm) _stackChoice?.TrySetResult(true);
        else CancelStackReview();
    }

    // Display the stack review panel with plan details and user confirmation.
    private Task<bool> ShowStackReview(StackPlan plan,string links)
    {
        _stackChoice=new(TaskCreationOptions.RunContinuationsAsynchronously);
        StackHeading.Text=plan.Start?"План запуска стека":"План остановки стека";
        StackHint.Text=plan.Issues.Length>0?"Команды заблокированы. Исправьте ошибки и повторите проверку.":
            plan.Allowed?"Изменений пока нет. Перед выполнением панель ещё раз сверит план.":"Стек уже в нужном состоянии.";
        StackBody.Text=plan.Describe()+links;
        StackScroll.ScrollToTop();
        StackConfirm.Content=plan.Start?"Запустить":"Остановить";
        StackConfirm.Visibility=plan.Allowed?Visibility.Visible:Visibility.Collapsed;
        StackCancel.Content=plan.Allowed?"Отмена":"Закрыть";
        StackOverlay.Visibility=Visibility.Visible;
        StackCancel.Focus();
        return _stackChoice.Task;
    }

    // Check for paused or busy jobs and validate add-on dependencies.
    private async Task GuardStackStopAsync(CancellationToken token)
    {
        if(Jobs.Busy && !Jobs.Paused) throw new InvalidOperationException("Сначала завершите или снимите задания в разделе «Очередь».");
        var addons=AddonCatalog.Load(AddonPath,out var warning);
        if(warning!=null) throw new InvalidOperationException(warning);
        foreach(var target in Addon.Standard().Where(a=>a.LibreOnly && _catalog.Active.Libre || a.Id=="omniroute"))
            await _manager.GuardAddonConsumersAsync(addons,target.Id,token);
    }

    // Review the planned stack changes and recheck shutdown dependencies before execution.
    private async Task ReviewStackAsync(bool start)
    {
        if(_actionInProgress || _saving || _updates?.Writing==true) return;
        if(Jobs.Busy && !Jobs.Paused)
        {
            UiDialog.Show(this,"Дождитесь завершения заданий или отмените их в разделе «Очередь».","Управление стеком");
            return;
        }
        var title=start?"Запуск стека":"Остановка стека";
        var token=_lifetime.Token;
        using var inspection=CancellationTokenSource.CreateLinkedTokenSource(token);
        Operation? op=null;
        _actionInProgress=true;
        FullPanel.IsEnabled=false;
        SetModulesBusy(true);
        try
        {
            CaptureLaunchOptions();
            AddActivity(title+" · проверяю службы и зависимости");
            StackHeading.Text=title;
            StackHint.Text="Проверяю состояние служб, порты и зависимости…";
            StackBody.Text="Команды ещё не выполняются.";
            _stackInspection=inspection;
            StackConfirm.Visibility=Visibility.Collapsed;
            StackCancel.Content="Отмена";
            StackOverlay.Visibility=Visibility.Visible;
            StackCancel.Focus();
            // Build a preview from observed service state before asking for approval.
            var plan=await _manager.PlanStackAsync(start,inspection.Token);
            var links=Jobs.Paused?"\nЛокальная очередь останется на паузе.":"";
            if(!start)
            {
                try { await GuardStackStopAsync(inspection.Token); }
                catch(Exception ex) when(!inspection.IsCancellationRequested)
                { plan=plan with {Issues=[..plan.Issues,ex.Message]}; }
                foreach(var key in new[]{ShellProfile.ActiveEngine,"comfyui","omniroute"})
                {
                    var text=ProfileLinks(key,out var warn);
                    if(warn) links+="\n"+ShellProfile.Shared[key]+" · "+text;
                }
            }
            inspection.Token.ThrowIfCancellationRequested();
            _stackInspection=null;
            if(!await ShowStackReview(plan,links) || !plan.Allowed) return;
            _stackChoice=null;
            StackOverlay.Visibility=Visibility.Collapsed;
            if(start && plan.Steps.Any(s=>s.Id=="engine" && s.Changes) && !ConfirmEngineBudget()) return;
            // Recheck consumers after confirmation because the preview can go stale.
            if(!start) await GuardStackStopAsync(token);
            StackHeading.Text=title;
            StackHint.Text="Повторно проверяю план…";
            StackBody.Text="";
            StackConfirm.Visibility=StackCancel.Visibility=Visibility.Collapsed;
            StackOverlay.Visibility=Visibility.Visible;
            op=new Operation(title,""){State="Выполнение"};
            Track(op);
            var log=new List<string>();
            // Update UI with progress message and log details for the stack operation.
            void Progress(string message)
            {
                log.Add(message);
                op.Detail=string.Join("\n",log);
                StackHint.Text=message;
                StackBody.Text=op.Detail;
                StackScroll.ScrollToEnd();
                AddActivity(message);
            }
            try
            {
                // Report progress as each approved step completes.
                Progress(await _manager.ExecuteStackAsync(plan,Progress,token));
                op.State="Готово";
            }
            catch(Exception ex)
            {
                op.State="Ошибка";
                Progress(ex.Message);
                UiDialog.Show(this,ex.Message,title,MessageBoxButton.OK,MessageBoxImage.Warning);
            }
        }
        catch(Exception) when(inspection.IsCancellationRequested) { AddActivity(title+" · проверка отменена"); }
        catch(Exception ex) { AddActivity(title+" · "+ex.Message); UiDialog.Show(this,ex.Message,title); }
        finally
        {
            _stackInspection=null;
            _stackChoice=null;
            StackCancel.Visibility=Visibility.Visible;
            StackOverlay.Visibility=Visibility.Collapsed;
            FullPanel.IsEnabled=true;
            _actionInProgress=false;
            SetModulesBusy(false);
            if(op!=null)
            {
                op.Finished=DateTime.UtcNow;
                NotifyOperation(op);
                await RefreshAsync();
            }
        }
    }
}

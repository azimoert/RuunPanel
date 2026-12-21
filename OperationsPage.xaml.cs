// Combine current operations with saved generation history. Only eligible live jobs expose queue actions,
// while older entries remain available for inspection.

using AIControlPanel.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AIControlPanel;

public partial class OperationsPage : UserControl
{
    private readonly MainWindow owner;
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    private List<Operation> past=[];
    private int revision;
    private Operation? Row=>Rows.SelectedItem as Operation;
    // Initialize operations page with filter options and start background updates.
    internal OperationsPage(MainWindow window)
    {
        owner=window;
        InitializeComponent();
        Filter.ItemsSource=new[]{"Все","Очередь","В работе","Готовые","Отменённые","Ошибки и прочее"};
        Filter.SelectedIndex=0;
        timer.Tick+=(_,_)=>Display();
        IsVisibleChanged+=(_,_)=>{if(IsVisible) timer.Start();else timer.Stop();};
    }
    private void Reload(object s,RoutedEventArgs e)=>LoadHistory();
    // Load generation history asynchronously and update UI with results.
    internal async void LoadHistory()
    {
        using var progressScope=Banner.Begin("Читаю историю…");
        var current=++revision;
        Refresh();
        var token=owner.SessionToken;
        var path=owner.GenerationPath;
        try
        {
            var history=GenerationHistory.Current();
            var items=await Task.Run(()=>history.Scan(GenerationCatalog.Load(path,out _),token),token);
            if(current!=revision || token.IsCancellationRequested) return;
            past=items.Select(e=>new Operation(e.Title,e.Prompt){
                Local=false,Created=e.Job?.Created??e.Created,ServerId=e.Job?.Id,File=e.FilePath,
                Finished=e.Job?.FinishedUtc,State=e.Status=="Принято"?"Статус неизвестен":e.Status,
                Detail=e.FilePath??"История предыдущего запуска. Активность не подтверждена."
            }).ToList();
            Refresh();
        }
        catch(Exception ex){if(!token.IsCancellationRequested) Notice.Text=Banner.Error(ex.Message);}
    }
    private void Changed(object s,RoutedEventArgs e)=>Refresh();
    private void Selected(object s,SelectionChangedEventArgs e)=>Display();
    // Refresh displayed operations based on filter, search, and session state.
    internal void Refresh()
    {
        if(Rows==null || Filter.SelectedItem is not string filter) return;
        var selected=Row;
        var ids=owner.SessionOperations.Select(x=>x.ServerId).OfType<string>().ToHashSet();
        var all=owner.SessionOperations.Concat(past.Where(x=>x.ServerId==null || !ids.Contains(x.ServerId)));
        var shown=all.Where(x=>x.Matches(filter,Search.Text.Trim())).OrderBy(x=>x.Finished==null && x.Local ? 0 : 1)
            .ThenBy(x=>x.Finished==null && x.Local ? x.Created.Ticks : -x.Created.Ticks).ToList();
        Rows.ItemsSource=shown;
        Rows.SelectedItem=shown.FirstOrDefault(x=>x==selected || selected!=null && !x.Local && x.ServerId==selected.ServerId && x.File==selected.File)??shown.FirstOrDefault();
        var q=owner.Jobs;
        Summary.Text=$"Показано {shown.Count}   ·   ожидают {q.Waiting.Count()}   ·   "+
            (q.Paused?"На паузе · проверьте задания перед продолжением":q.Current!=null?"Выполняется · "+q.Current.Title:"Очередь панели свободна");
        Display();
    }
    // A deep link must remain reachable even if the old filter hid this operation.
    internal void RevealOperation(Operation op,bool missing)
    {
        Filter.SelectedIndex=0;
        Search.Clear();
        Refresh();
        Rows.SelectedItem=op;
        Rows.ScrollIntoView(op);
        Notice.Text=missing?"Файл результата больше не найден. Проверьте путь в подробностях.":"";
        Display();
    }

    // Update UI with current operation details and enable/disable controls.
    private void Display()
    {
        var item=Row;
        var queue=owner.Jobs;
        Title.Text=item?.Title??"Нет подходящих операций";
        Status.Text=item==null?"":$"{item.State}   ·   время {item.Duration}"+
            $"\nСоздано · {item.Created.ToLocalTime():dd.MM HH:mm:ss}"+
            (item.Started is {} start?$"   ·   запуск {start.ToLocalTime():HH:mm:ss}":"")+
            (item.Finished is {} finish?$"   ·   конец {finish.ToLocalTime():HH:mm:ss}":"")+
            (item.ServerId is {Length:>0} ? "\nID · "+item.ServerId : "");
        Detail.Text=item?.Dispatched==true && item.Finished==null ? "Ожидаю подтверждения остановки…" : item?.Detail??"";
        if(Prompt.Text!=(item?.Query??"")) Prompt.Text=item?.Query??"";
        Prompt.Visibility=Prompt.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        Bar.Visibility=item is {Local:true,Finished:null} && !queue.Waiting.Contains(item)?Visibility.Visible:Visibility.Collapsed;
        Bar.IsIndeterminate=Bar.Visibility==Visibility.Visible && item?.Progress==null;
        Bar.Value=item?.Progress??0;
        Open.IsEnabled=item?.File!=null;
        Continue.Visibility=queue.Paused?Visibility.Visible:Visibility.Collapsed;
        Cancel.IsEnabled=item is {Local:true,Finished:null,Cancelling:false,Dispatched:false} &&
            (queue.Waiting.Contains(item) || queue.Current==item && item.ServerId!=null);
    }
    // Request cancellation of selected operation and handle user confirmation.
    private async void CancelClick(object sender,RoutedEventArgs e)
    {
        using var progressScope=Banner.Begin("Ожидаю отмены…");
        if(Row is not {} op || !Cancel.IsEnabled) return;
        var queue=owner.Jobs;
        var pending=queue.Waiting.Contains(op);
        if(UiDialog.Show(owner,$"{(pending?"Снять из очереди":"Запросить остановку в ComfyUI")} · {op.Title}?\n{op.ServerId}",
            "Отмена задания",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        if(pending)
        {
            if(queue.Remove(op))
            {
                if(owner.GenerationHost.Content is GenerationPage page) page.UpdateRun();
                owner.NotifyOperation(op);
            }
            else Notice.Text=op.Detail!=""?op.Detail:"Задание уже перешло к выполнению. Проверьте статус.";
            return;
        }
        if(queue.Current!=op || op.ServerId==null || op.Cancelling || op.Dispatched) return;
        op.Cancelling=true;
        Notice.Text="Проверяю ID и состояние задания…";
        Display();
        try
        {
            await StackManager.CancelJobAsync(queue,op,owner.SessionToken);
            Notice.Text="Команда принята. Итоговый статус показан в карточке.";
        }
        catch(Exception ex){Notice.Text="Отмена не подтверждена · "+ex.Message;}
        finally {op.Cancelling=false;Display();}
    }
    // Resume paused job queue and synchronize with generation page.
    private async void Resume(object sender,RoutedEventArgs e)
    {
        if(!owner.Jobs.Paused || owner.GenerationHost.Content is not GenerationPage page) return;
        if(UiDialog.Show(owner,"Продолжить отправку ожидающих заданий в ComfyUI? Проверьте запросы и доверенные workflow. Возможна нагрузка на GPU. Запросы сохранятся в истории.",
            "Очередь",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        owner.Jobs.Resume();
        await page.PumpAsync();
    }
    // Open output file if it exists or notify user if it is missing.
    private void OpenClick(object sender,RoutedEventArgs e)
    {
        if(Row?.File is not string path) return;
        if(File.Exists(path)) owner.OpenOutput(path);
        else Notice.Text="Файл отсутствует. Обновите историю.";
    }
}

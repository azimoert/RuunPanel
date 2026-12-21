// Present diagnostic findings and follow their links to the affected controls. Local details and the
// shareable report have different privacy requirements.

using AIControlPanel.Services;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;

namespace AIControlPanel;

public partial class InspectionPage : UserControl
{
    private readonly MainWindow owner;
    private Inspection? report;
    private CancellationTokenSource? active;
    // Initialize inspection page with filter options and UI setup.
    internal InspectionPage(MainWindow window)
    {
        owner=window;
        InitializeComponent();
        Filter.ItemsSource=new[]{"Все","Проверить","Нет данных","Остановлено","Готово"};
        Filter.SelectedIndex=0;
    }

    // Run system inspection, cancel previous runs, and handle timeout or errors.
    private async void RunClick(object sender,RoutedEventArgs e)
    {
        using var progressScope=Banner.Begin("Проверяю систему…");
        if(active!=null){active.Cancel();return;}
        using var source=CancellationTokenSource.CreateLinkedTokenSource(owner.SessionToken);
        active=source;
        var token=source.Token;
        source.CancelAfter(TimeSpan.FromSeconds(90));
        Run.Content="Отменить";
        Busy.Visibility=Visibility.Visible;
        Busy.IsIndeterminate=true;
        Export.IsEnabled=false;
        Notice.Text="";
        try
        {
            var dir=Path.GetDirectoryName(owner.TasksPath)!;
            var result=await Task.Run(()=>new StackManager().InspectAsync(dir,token),token);
            token.ThrowIfCancellationRequested();
            Present(result);
            Notice.Text="";
        }
        catch(OperationCanceledException){Notice.Text=Banner.Error("Проверка отменена или истекло время ожидания. Снимок не обновлён.");}
        catch(Exception){Notice.Text=Banner.Error("Не удалось завершить проверку. Сверьте настройки и повторите опрос.");}
        finally
        {
            Busy.IsIndeterminate=false;
            Busy.Visibility=Visibility.Collapsed;
            Run.Content="Проверить";
            active=null;
            Export.IsEnabled=report!=null;
        }
    }

    // Update inspection page with results and enable export option.
    internal void Present(Inspection result)
    {
        report=result;
        Filter.SelectedIndex=0;
        Query.Clear();
        Changed(this,new RoutedEventArgs());
        Export.IsEnabled=true;
    }
    // Filter and display inspection rows based on status and search query.
    private void Changed(object sender,RoutedEventArgs e)
    {
        if(report==null || Filter.SelectedItem is not string filter) return;
        var all=report.Rows;
        var query=Query.Text.Trim();
        var rows=all.Where(r=>(filter=="Все" || r.Status==filter) &&
            UiLanguage.Matches((r.Heading+" "+r.Explanation),query)).ToArray();
        Rows.ItemsSource=rows;
        Rows.SelectedIndex=rows.Length>0?0:-1;
        Summary.Text=$"{report.Created:HH:mm:ss}   ·   показано {rows.Length} из {all.Length}   ·   "+
            string.Join("   ·   ",all.GroupBy(r=>r.Status).Select(g=>$"{g.Key} {g.Count()}"));
        SelectRow(this,null);
    }

    // Highlight selected inspection row and show navigation options to related tabs.
    private void SelectRow(object sender,SelectionChangedEventArgs? e)
    {
        var row=Rows.SelectedItem as CheckRow;
        Title.Text=row?.Heading??"Нет совпадений";
        Result.Text=row?.Message??"Измените фильтр или поисковый запрос.";
        Advice.Text=row?.Advice??"";
        Local.Text=row?.Local??"";
        if(row==null){Jump.Visibility=Visibility.Collapsed;return;}
        var tab=(row.Area,row.Label) switch
        {
            ("Связи задач",_) or ("Настройки","Задачи")=>owner.TasksTab,
            ("Модули",_) or ("Зависимости",_) or ("Настройки","Модули")=>owner.AddonsTab,
            ("Ускорение",_)=>owner.VramTab,
            ("Функции","Выбранная модель") or ("Настройки","Модели")=>owner.ModelsTab,
            ("Функции",_) or ("Настройки","Генерация")=>owner.GenerationTab,
            ("Настройки","Движки") or ("Порты","LLM-движок") or ("Программы","LLM-движок")=>owner.EngineTab,
            ("Настройки","Оболочки") or ("Программы","Оболочка")=>owner.ShellTab,
            ("Настройки","Пути") or ("Программы",_)=>owner.Paths,
            _=>owner.Home
        };
        Jump.Content="Открыть · "+tab.Content;
        Jump.Tag=tab;
        Jump.Visibility=Visibility.Visible;
    }

    // Navigate to selected tab based on inspection row context.
    private void JumpClick(object sender,RoutedEventArgs e)
    {
        if(Jump.Tag is RadioButton tab) tab.IsChecked=true;
    }

    // Save inspection report as Markdown file or show error if save fails.
    private void ExportClick(object sender,RoutedEventArgs e)
    {
        if(report==null) return;
        var dialog=new SaveFileDialog { InitialDirectory=Directory.Exists(PanelPaths.Reports)?PanelPaths.Reports:"", Filter="Markdown|*.md", DefaultExt=".md",FileName=$"Ruun-{report.Created:yyyyMMdd-HHmmss}.md" };
        if(UiDialog.Pick(dialog,owner)!=true) return;
        try
        {
            if(!Path.GetExtension(dialog.FileName).Equals(".md",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            File.WriteAllText(dialog.FileName,report.Markdown());
            Notice.Text="Отчёт сохранён.";
        }
        catch(Exception){Notice.Text=Banner.Error("Не удалось сохранить отчёт. Выберите доступную папку и расширение .md.");}
    }
}

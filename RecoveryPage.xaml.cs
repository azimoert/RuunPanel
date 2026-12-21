// Keep preview and commit separate. No import is applied merely by opening a file.
using System.Windows;
using System.Windows.Controls;
using AIControlPanel.Services;
using Microsoft.Win32;

namespace AIControlPanel;

public partial class RecoveryPage : UserControl
{
    private readonly PanelMaintenance store;
    private readonly Func<bool,string?> blocked;
    private readonly Action leave,restored;
    private PanelMaintenance.Transfer? plan;
    private bool exporting;
    private static readonly Dictionary<string,string> Labels=new()
    {
        ["settings.json"]="Рабочие пути",["desktop.json"]="Окно и навигация",["launch-options.json"]="Параметры запуска",
        ["shells.json"]="Оболочки",["engines.json"]="Движки",["generation.json"]="Профили генерации",
        ["tasks.json"]="Задачи",["modules.json"]="Модули",["models.json"]="Каталоги и выбор моделей"
    };

    // Initialize recovery UI with maintenance data, guard function, and emergency mode settings.
    internal RecoveryPage(PanelMaintenance maintenance,Func<bool,string?> guard,Action back,Action close,bool emergency=false)
    {
        InitializeComponent();
        store=maintenance;
        blocked=guard;
        leave=back;
        restored=close;
        Leave.Content=emergency?"Закрыть":"К обновлениям";
        Intro.Text=emergency?"Аварийный режим. Основное окно и мониторинг не запускались. После восстановления откройте панель заново.":
            "При сбое удерживайте Shift при запуске или используйте --recover. Для отдельного временного профиля используйте --safe.";
        RootPath.Text="Настройки · "+Path.GetDirectoryName(store.PendingPath);
        SkipPending.Visibility=Pending.Visibility=store.Interrupted?Visibility.Visible:Visibility.Collapsed;
        Heading.Text=store.Interrupted?"Предыдущая запись прервана":"Выберите действие";
        Notes.Text="Переносятся только настройки с диска. Модели, история, черновики, программы и журналы в пакет не входят.";
        try
        {
            Backups.ItemsSource=store.History().Where(e=>e.Component==null).ToArray();
            Backups.SelectedIndex=0;
        }
        catch(Exception ex) { Feedback.Text="История недоступна · "+ex.Message; }
        OpenBackup.IsEnabled=Backups.Items.Count>0;
        if(store.Interrupted) Preview("Прерванная запись",store.ForPending);
    }

    // Exit the recovery view.
    private void LeaveClick(object s,RoutedEventArgs e)=>leave();
    // Start an export of the selected configuration.
    private void ExportClick(object s,RoutedEventArgs e)=>Preview("Экспорт",store.ForExport,true);
    // Run the selected recovery action.
    private void RepairClick(object s,RoutedEventArgs e)=>Preview("Исправление",()=>store.ForRepair(false));
    // Start the reset flow from recovery.
    private void ResetClick(object s,RoutedEventArgs e)=>Preview("Сброс выбранных настроек",()=>store.ForRepair(true));
    // Review a pending recovery operation.
    private void PendingClick(object s,RoutedEventArgs e)=>Preview("Прерванная запись",store.ForPending);
    // Set aside the pending plan without reversing files that were already written.
    private void SkipClick(object sender,RoutedEventArgs e)
    {
        if(UiDialog.Show(Window.GetWindow(this),"Сохранить план как .skipped и закрыть окно? Часть изменений уже могла записаться. Текущие настройки останутся без изменений.",
            "Отложить восстановление",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        try { store.SetAside(); leave(); }
        catch(Exception ex) { Feedback.Text=ex.Message; }
    }

    // Preview backup entry if selected, using its ID to load data for review.
    private void BackupClick(object s,RoutedEventArgs e)
    {
        if(Backups.SelectedItem is PanelMaintenance.Entry entry) Preview(entry.Label,()=>store.ForBackup(entry.Id));
    }
    // Open file dialog to select a .ruunconfig file for import and preview it.
    private void ImportClick(object s,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Title="Проверить пакет настроек",Filter="Настройки Ruun|*.ruunconfig"};
        if(UiDialog.Pick(dialog,Window.GetWindow(this))==true)
            Preview("Импорт · "+Path.GetFileName(dialog.FileName),()=>store.ForImport(dialog.FileName));
    }

    // Load and display a transfer plan, enabling selection of files for apply or export.
    private void Preview(string title,Func<PanelMaintenance.Transfer> read,bool export=false)
    {
        plan=null;
        Scroll.ScrollToTop();
        exporting=export;
        Heading.Text=title;
        Rows.Children.Clear();
        Feedback.Text=Notes.Text="";
        Apply.IsEnabled=All.IsEnabled=false;
        All.Content="Выбрать все";
        try
        {
            plan=read();
            Notes.Text=$"Ruun Panel {plan.Source.Version} · "+(export?"Отметьте файлы. Пакет не зашифрован и может содержать личные пути и параметры.":
                "Будут изменены только отмеченные файлы. Проверьте связанные профили и внешние пути после переноса.")+
                (plan.Issues.Length==0?"":"\n"+string.Join("\n",plan.Issues));
            foreach(var (name,bytes) in plan.Source.Files)
            {
                var state=!plan.Before.TryGetValue(name,out var old)?"создать":old.SequenceEqual(bytes)?"без изменений":"заменить";
                var box=new CheckBox { Content=Labels[name]+" · "+name+" · "+(export?$"{bytes.Length:N0} Б":state),
                    Tag=name,Foreground=Foreground,Margin=new Thickness(0,6,0,6),ToolTip=name,
                    IsEnabled=export || state!="без изменений" || store.Interrupted };
                box.Checked+=SelectionChanged;
                box.Unchecked+=SelectionChanged;
                var preview=new Expander {Header="Содержимое · "+name,Foreground=Foreground,Margin=new Thickness(20,0,0,6)};
                preview.Expanded+=(_,_)=>{
                    if(preview.Content!=null) return;
                    preview.Content=new TextBox {Text=System.Text.Encoding.UTF8.GetString(bytes),IsReadOnly=true,
                        FontFamily=new System.Windows.Media.FontFamily("Consolas"),FontSize=12,MaxHeight=180,
                        TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                        Foreground=Foreground,Background=Background};
                };
                Rows.Children.Add(box);
                Rows.Children.Add(preview);
            }
            All.IsEnabled=Rows.Children.OfType<CheckBox>().Any(b=>b.IsEnabled);
            Apply.Content=export?"Сохранить пакет…":"Применить…";
            Feedback.Text=All.IsEnabled?"Отметьте нужные файлы.":export?"Нет сохранённых настроек для экспорта.":"Изменений не требуется.";
        }
        catch(Exception ex) { plan=null; Rows.Children.Clear(); Feedback.Text="Проверка не пройдена · "+ex.Message; }
    }
    private string[] Selected()=>Rows.Children.OfType<CheckBox>().Where(b=>b.IsEnabled && b.IsChecked==true).Select(b=>(string)b.Tag).ToArray();
    // Update UI based on selected files, enabling apply and toggling "Select All" text.
    private void SelectionChanged(object sender,RoutedEventArgs e)
    {
        var count=Selected().Length;
        Apply.IsEnabled=count>0;
        All.Content=count>0 && count==Rows.Children.OfType<CheckBox>().Count(b=>b.IsEnabled)?"Снять все":"Выбрать все";
        Feedback.Text="Выбрано файлов · "+count;
    }
    // Toggle all checkboxes to selected or unselected state based on current selections.
    private void SelectAll(object sender,RoutedEventArgs e)
    {
        var items=Rows.Children.OfType<CheckBox>().Where(b=>b.IsEnabled).ToArray();
        var select=items.Any(b=>b.IsChecked!=true);
        foreach(var box in items) box.IsChecked=select;
    }
    // Export selected sections or request confirmation before applying the recovery plan.
    private void ApplyClick(object s,RoutedEventArgs e)
    {
        var selected=Selected();
        if(plan==null || selected.Length==0) return;
        try
        {
            if(blocked(!exporting) is {} reason) { Feedback.Text=reason; return; }
            var owner=Window.GetWindow(this);
            if(exporting)
            {
                var picker=new SaveFileDialog { Filter="Настройки Ruun|*.ruunconfig",DefaultExt=".ruunconfig",
                    FileName=$"Ruun-{DateTime.Now:yyyyMMdd-HHmmss}",Title="Сохранить новый пакет настроек",OverwritePrompt=false };
                if(UiDialog.Pick(picker,owner)!=true) return;
                store.Export(plan,selected,picker.FileName);
                Feedback.Text="Сохранено · "+picker.FileName;
                return;
            }
            var note=Heading.Text+"\n"+string.Join(", ",selected)+
                "\nИспользуйте только свои доверенные копии. Настройки могут указывать на исполняемые файлы и проекты Compose."+
                "\nТекущие файлы сохранятся в резервной копии. Несохранённые параметры окна и запуска будут потеряны."+
                (store.Interrupted?"\nПредыдущий незавершённый план будет заменён.":"")+
                "\nПрименить выбор и закрыть панель? Откройте её снова вручную.";
            if(UiDialog.Show(owner,note,"Подтверждение восстановления",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            if(blocked(true) is {} changed) { Feedback.Text=changed; return; }
            store.Commit(plan,selected);
            restored();
        }
        catch(Exception ex) { Feedback.Text="Операция остановлена · "+ex.Message; }
    }
}

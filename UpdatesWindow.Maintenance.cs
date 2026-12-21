// Expose configuration backups, transfer, recovery and cache maintenance inside the updates view. Guard
// writes against conflicting operations.

using System.IO;
using System.Text.Json;
using System.Windows;
using AIControlPanel.Services;

namespace AIControlPanel;

public partial class UpdatesWindow
{
    private PanelMaintenance _maintenance=null!;
    private Func<bool,string?> _blocked=null!;
    private Action _closeRestored=null!;
    private bool _cached;
    private static string Store=>PanelPaths.Backups;

    // Initialize maintenance system with directory and callback functions.
    internal void ConfigureMaintenance(string directory,Func<bool,string?> blocked,Action closeRestored)
    {
        _maintenance=new(directory,Store);
        _blocked=blocked;
        _closeRestored=closeRestored;
    }
    // Switch UI to recovery page for transferring updates or restoring state.
    private void TransferClick(object sender,RoutedEventArgs e)=>Local(()=>
    {
        // Return to normal update view after transferring or restoring.
        void Back()
        {
            TransferHost.Content=null;
            TransferHost.Visibility=Visibility.Collapsed;
            NormalUpdates.Visibility=Visibility.Visible;
        }
        TransferHost.Content=new RecoveryPage(_maintenance,_blocked,Back,_closeRestored);
        NormalUpdates.Visibility=Visibility.Collapsed;
        TransferHost.Visibility=Visibility.Visible;
    });

    // Check if a maintenance action is allowed based on the provided condition.
    private bool Allowed(bool restore)
    {
        var reason=_blocked(restore);
        if(reason==null) return true;
        Report(reason);
        return false;
    }
    private bool Ask(string text)=>UiDialog.Show(Window.GetWindow(this),text,Title,
        MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;

    // Prevent concurrent operations by checking if a task is already running.
    private void Local(Action action)
    {
        if(_busy) return;
        try { action(); }
        catch(Exception ex) { Report("Операция остановлена. "+ex.Message); }
    }

    // Display backup history entries and adjust UI visibility based on available data.
    private void ShowHistory(string? select=null)
    {
        var entries=_maintenance.History();
        Copies.ItemsSource=entries;
        Copies.SelectedItem=entries.FirstOrDefault(e=>e.Id==select) ?? entries.FirstOrDefault();
        HistoryBar.Visibility=entries.Length>0?Visibility.Visible:Visibility.Collapsed;
        Report($"Копий в истории · {entries.Length}. Каталог {Store}");
    }
    // Open the maintenance history for review.
    private void HistoryClick(object sender,RoutedEventArgs e)=>Local(()=>ShowHistory());
    // Save a backup of current settings if user confirms and the operation is allowed.
    private void BackupClick(object sender,RoutedEventArgs e)=>Local(()=>
    {
        if(!Allowed(false) || !Ask($"Сохранить настройки с диска в {Store}\\panel?\nВ копию войдут пути и профили. Черновики, базы, модели и история генераций не копируются.")) return;
        var id=_maintenance.Backup();
        ShowHistory(id);
        Report("Копия сохранена. "+Summary(id));
    });
    // Generate a summary of backup details including version and verified files.
    private string Summary(string id)
    {
        var data=_maintenance.Verify(id);
        return $"Панель {data.Version} · файлы проверены · "+string.Join(", ",data.Files.Keys);
    }
    // Update UI elements based on selected backup entry's properties and capabilities.
    private void CopyChanged(object sender,System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if(Copies.SelectedItem is not PanelMaintenance.Entry item) return;
        var panel=item.Component==null;
        InspectCopy.Visibility=panel?Visibility.Visible:Visibility.Collapsed;
        ApplyCopy.Content=panel?"Восстановить":"Откатить версию";
        ApplyCopy.IsEnabled=panel || item.CanRollback;
        ApplyCopy.ToolTip=panel?"Проверить и восстановить сохранённые настройки":item.CanRollback?
            "Вернуть предыдущую версию после проверки совместимости":"Доступна только последняя неиспользованная копия. Для Meilisearch требуется отдельная миграция.";
    }
    // Report a summary of the selected backup entry's details to the user.
    private void VerifyClick(object sender,RoutedEventArgs e)=>Local(()=>
    {
        if(Copies.SelectedItem is PanelMaintenance.Entry item) Report(Summary(item.Id));
    });
    // Restore a backup or rollback a version if user confirms and conditions are met.
    private async void ApplyClick(object sender,RoutedEventArgs e)
    {
        if(_busy || Copies.SelectedItem is not PanelMaintenance.Entry item) return;
        if(item.Component!=null)
        {
            if(item.CanRollback && Ask($"{item.Label}\nВернуть предыдущую версию из {item.Id}?\nОстановите нативный движок. Контейнер Docker будет пересоздан. Возможен перерыв в работе. Базы и пользовательские данные не откатываются."))
                await Run("rollback",null,item.Id,item.Component);
            return;
        }
        Local(()=>
        {
            if(!Allowed(true)) return;
            var summary=Summary(item.Id);
            if(!Ask($"{summary}\nЗаменить перечисленные файлы? Текущие файлы сохранятся отдельной копией. Несохранённые размеры окна и выбор пресетов будут потеряны. Панель закроется. Откройте её снова.") || !Allowed(true)) return;
            _maintenance.Restore(item.Id);
            _closeRestored();
        });
    }
    // Remove old cache and temporary files if user confirms and files are found.
    private void CleanClick(object sender,RoutedEventArgs e)=>Local(()=>
    {
        var files=_maintenance.Preview();
        if(files.Length==0) { Report("Кеш версий и старые временные файлы не найдены."); return; }
        var names=string.Join("\n",files.Take(10).Select(f=>f.Name));
        if(files.Length>10) names+=$"\n… и ещё {files.Length-10}";
        if(!Ask($"Удалить кеш версий и временные файлы настроек старше суток?\n{files.Length} файлов · {files.Sum(f=>f.Size):N0} Б\n{names}\nКопии, модели и данные приложений сохранятся.")) return;
        _maintenance.Clean(files);
        if(_cached) { _items.Clear(); _cached=false; }
        Report($"Очищено · {files.Sum(f=>f.Size):N0} Б");
    });

    // Save version cache data to disk if serialization is successful.
    private void StoreCache()
    {
        try
        {
            _maintenance.CacheVersions(JsonSerializer.SerializeToUtf8Bytes(_items));
        }
        catch(Exception ex) { Report("Проверка завершена. Кеш недоступен. "+ex.Message); }
    }
    // Load cached version data from file and update UI for viewing only.
    private void CacheClick(object sender,RoutedEventArgs e)=>Local(()=>
    {
        var path=_maintenance.Cache;
        if(!File.Exists(path)) { Report("Нет кеша. Сначала проверьте версии."); return; }
        var rows=JsonSerializer.Deserialize<Package[]>(_maintenance.ReadVersions()) ?? throw new InvalidDataException();
        _cached=true;
        _items.Clear();
        foreach(var row in rows) _items.Add(row with {Ready=false,Rollback=false});
        Buttons();
        Report($"Кеш от {File.GetLastWriteTime(path):g} · только просмотр. Для обновления проверьте версии заново.");
    });
}

// Coordinate version checks and maintenance commands with the worker. Keep the user informed while
// long-running updates restrict other actions.

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AIControlPanel.Services;

namespace AIControlPanel;

public partial class UpdatesWindow : System.Windows.Controls.UserControl
{
    public sealed record Package(string Id,string Name,string Installed,string Local,string Target,string Status,bool Ready,bool Rollback)
    {
        public string? Backup { get; init; }
        private static string Short(string value) => value.StartsWith("sha256:") ? value[..Math.Min(value.Length,19)] : value;
        public string Here => Short(Local);
        public string There => Short(Target);
    }
    private readonly ObservableCollection<Package> _items = new();
    private readonly Action<string> _log;
    private Package? Selected => Table.SelectedItem as Package;
    private bool _busy, _checking;

    // Initialize the window with logging and set initial UI state for version checks.
    public UpdatesWindow(Action<string> log)
    {
        _log = log;
        InitializeComponent();
        Table.ItemsSource = _items;
        Status.Text = "Нажмите «Проверить версии» для проверки через интернет.";
    }
    private const string Title = "Обновления";
    public bool Writing => _busy && !_checking;
    public event Action<bool>? WritingChanged;
    internal event Action<string,string,bool>? Completed;
    // Enable or disable UI buttons based on current state and selected package.
    private void Buttons()
    {
        Tools.IsEnabled = Scan.IsEnabled = Installer.IsEnabled = !_busy;
        Update.IsEnabled = !_busy && Selected?.Ready == true;
        Create.Visibility = !_cached && !_busy && Selected is { Installed: "Не найден", Id: not ("kobold" or "comfy") } ? Visibility.Visible : Visibility.Collapsed;
        Rollback.IsEnabled = !_busy && Selected?.Rollback == true;
        Progress.IsIndeterminate = _busy;
    }
    // Update selection status text and button states when a row is selected.
    private void SelectionChangedRow(object sender,System.Windows.Controls.SelectionChangedEventArgs e)
    {
        Choice.Text = Selected is Package row ? $"{row.Name} · {row.Here} → {row.There}   {row.Status}" : "Выберите модуль в таблице.";
        Buttons();
    }
    // Request an update check from the maintenance worker.
    private async void ScanClick(object sender,RoutedEventArgs e) => await Run("scan");
    private async void UpdateClick(object sender,RoutedEventArgs e) => await Confirm(false);
    // Start the rollback flow for a previous version.
    private async void RollbackClick(object sender,RoutedEventArgs e) => await Confirm(true);
    // Prompt user for confirmation before rolling back or updating a selected package.
    private async Task Confirm(bool rollback)
    {
        if (_busy || Selected is not Package p || (rollback ? !p.Rollback : !p.Ready)) return;
        var text = rollback ? $"Вернуть {p.Name} к версии из последней копии?" : $"Обновить только {p.Name} с {p.Here} до {p.There}?";
        text += p.Id is "kobold" or "comfy"
            ? "\nСначала остановите движок. Он останется выключенным."
            : "\nКонтейнер будет пересоздан. Возможен перерыв в работе зависимых сервисов. Остановленный сервис останется выключенным.";
        if (!rollback) text += $"\nПеред заменой будет создана резервная копия в {Store}. Потребуется свободное место.";
        text += "\nОткат версии не отменяет миграции баз и не восстанавливает пользовательские данные.";
        if (UiDialog.Show(Window.GetWindow(this),text,Title,MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes)
            await Run(rollback ? "rollback" : "update",p);
    }
    // Open a folder dialog to let user select a destination directory.
    private void BrowseClick(object sender,RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title="Выберите родительскую папку для новой установки" };
        if (UiDialog.Pick(dialog,Window.GetWindow(this))==true) Destination.Text = dialog.FolderName;
    }
    // Create a new package instance if user confirms and conditions are met.
    private async void CreateClick(object sender,RoutedEventArgs e)
    {
        if (_busy || _cached || Selected is not Package p || p.Installed!="Не найден") return;
        var project = p.Id switch
        {
            "omni" or "redis" => HostConfiguration.OmniRouteDirectory,
            "n8n" => StackManager.N8nDirectory,
            _ => HostConfiguration.LibreChat
        };
        if (UiDialog.Show(Window.GetWindow(this),$"Создать {p.Name} без запуска из проекта {project}?\nDocker может загрузить образ или собрать его из проекта. Данные размещаются согласно Compose.",
            Title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            await Run("create",p);
    }
    // Install a new package if destination is valid and user confirms setup.
    private async void InstallClick(object sender,RoutedEventArgs e)
    {
        if (Destination.Text.Length==0) { BrowseClick(sender,e); if (Destination.Text.Length==0) return; }
        var kobold = Product.SelectedIndex==0;
        var folder = Path.Combine(Destination.Text,kobold ? "KoboldCpp" : "ComfyUI");
        if (Directory.Exists(folder) || File.Exists(folder)) { Status.Text="Путь уже занят. Выберите другую папку."; return; }
        if (UiDialog.Show(Window.GetWindow(this),$"Загрузить и установить стабильную версию в новую папку?\n{folder}\n"+
            (kobold ? "Будет проверена контрольная сумма EXE." : "Нужны Git и Python 3.13. Будут загружены PyTorch CUDA 13.0 и зависимости в отдельное окружение."),
            Title,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
            await Run("install",null,folder,kobold ? "kobold" : "comfy");
    }
    // Update status and error banners based on the message content.
    private void Report(string message)
    {
        const string prefix="Ошибка · ";
        if(message.StartsWith(prefix)) Banner.Error(message[prefix.Length..]);
        else if(message.StartsWith("Операция остановлена.")) Banner.Error(message);
        else Banner.ClearError();
        Status.Text = message;
        _log(message);
    }
    // Run a background task for scanning, updating, or rolling back packages.
    private async Task Run(string action,Package? package=null,string? folder=null,string? product=null)
    {
        if (_busy) return;
        if(action!="scan" && !Allowed(false)) return;
        _cached=false;
        _busy = true;
        Buttons();
        _checking = action=="scan";
        if (Writing) WritingChanged?.Invoke(true);
        _items.Clear();
        var label = action switch { "scan"=>"Проверка версий", "update"=>"Обновление", "rollback"=>"Откат", _=>"Установка" };
        Report(_checking ? "Проверяю модули и доступные версии…" : $"{label} · {package?.Name ?? product}");
        try
        {
            var psi = new ProcessStartInfo(PanelPaths.WorkerPython()) {
                CreateNoWindow=true,UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,
                RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8 };
            foreach (var arg in new[]{"-I","-B","-X","utf8",Path.Combine(AppContext.BaseDirectory,"maintenance.py")}) psi.ArgumentList.Add(arg);
            using var worker = Process.Start(psi) ?? throw new InvalidOperationException();
            var stderr = worker.StandardError.ReadToEndAsync();
            await worker.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new {Action=action,Id=package?.Id ?? product,
                Local=package?.Local,Target=package?.Target,Folder=folder,Backup=action=="rollback" ? package?.Backup ?? folder : null,BackupRoot=PanelPaths.Backups,Integrations=PanelPaths.Integrations,Config=HostConfiguration.Current}));
            worker.StandardInput.Close();
            bool done=false;
            string? error=null;
            string? last=null;
            while (await worker.StandardOutput.ReadLineAsync() is string line)
            {
                if (!IsLoaded) continue;
                using var msg=JsonDocument.Parse(line);
                var data=msg.RootElement;
                if (data.TryGetProperty("Row",out var row))
                {
                    _items.Add(row.Deserialize<Package>()!);
                    Status.Text=$"Проверено модулей · {_items.Count} из 12";
                }
                if (data.TryGetProperty("Progress",out var progress)) Report(last=progress.GetString()!);
                if (data.TryGetProperty("Error",out var failure)) error=failure.GetString();
                if (data.TryGetProperty("Done",out _)) done=true;
            }
            await worker.WaitForExitAsync();
            await stderr;
            if (!IsLoaded) return;
            if (!done || worker.ExitCode!=0)
            {
                _items.Clear();
                Completed?.Invoke(label,"Ошибка",true);
                Report("Ошибка · "+(error ?? "Проверка прервана.")+" Повторите проверку версий.");
            }
            else if (_checking)
            {
                var count=_items.Count(x=>x.Ready);
                Report($"Проверено · {_items.Count}. Доступно обновлений · {count}. Программы не изменялись.");
                StoreCache();
                Completed?.Invoke(label,$"Доступно обновлений · {count}",false);
            }
            else
            {
                Report((action=="rollback" ? "Версия восстановлена." : last)+" Повторите проверку версий.");
                Completed?.Invoke(label,"Готово",false);
            }
        }
        catch (Exception ex) { _items.Clear(); if (IsLoaded) { Report("Ошибка · "+ex.Message); Completed?.Invoke(label,"Ошибка",true); } }
        finally { _busy=false; Buttons(); if (!_checking) { WritingChanged?.Invoke(false); HistoryBar.Visibility=Visibility.Collapsed; } }
    }
}

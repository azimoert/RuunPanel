// Adapt a module's runtime status to dashboard controls. Track available presets and user choices while
// status updates arrive.

using System.ComponentModel;
using System.Windows.Media;

namespace AIControlPanel.Models;

public sealed class ModuleViewModel : INotifyPropertyChanged
{
    private bool _isActionRunning;
    private ModuleStatus _status;

    public ModuleViewModel(ModuleStatus status) => _status = status;

    public event PropertyChangedEventHandler? PropertyChanged;

    private string? _modelLabel;
    // Update model label and notify property changes for related properties.
    public string? ModelLabel
    {
        get=>_modelLabel;
        set { _modelLabel=value; PropertyChanged?.Invoke(this,new(nameof(ModelLabel))); PropertyChanged?.Invoke(this,new(nameof(DirectModel))); }
    }
    public bool DirectModel=>ModelLabel!=null;
    public bool HasLaunchOptions => Id is "koboldcpp" or "comfyui";
    public const string Manual = "Без пресета · окно KoboldCpp";
    public bool IsKobold => Id == "koboldcpp";
    public int LaunchMode { get; set; }
    public string[] Presets { get; private set; } = ["Стандартный", "Экономия VRAM", "Минимум VRAM"];
    private string? _selected = "Стандартный";
    // Update selected preset and notify property changes for related properties.
    public string? SelectedPreset
    {
        get => _selected;
        set
        {
            _selected = value;
            PropertyChanged?.Invoke(this, new(nameof(SelectedPreset)));
            PropertyChanged?.Invoke(this, new(nameof(ManualLaunch)));
            PropertyChanged?.Invoke(this, new(nameof(MissingPreset)));
        }
    }
    public bool ManualLaunch => IsKobold && SelectedPreset == Manual;
    public bool MissingPreset => IsKobold && SelectedPreset is null;
    public string? MissingName { get; private set; }
    public int Preset => Array.IndexOf(Presets, SelectedPreset);

    // Scan for presets in the executable directory, updating available presets and selection.
    public void ScanPresets(string executable)
    {
        if (Id != "koboldcpp") return;
        var previous = SelectedPreset ?? MissingName;
        var initial = previous == "Стандартный" || (previous?.StartsWith("Контекст ", StringComparison.Ordinal) == true && !previous.EndsWith(".kcpps", StringComparison.OrdinalIgnoreCase));
        var folder = System.IO.Path.GetDirectoryName(executable);
        string[] files = [];
        try
        {
            if (System.IO.Directory.Exists(folder))
                files = System.IO.Directory.GetFiles(folder, "*.kcpps")
                    .Select(path => System.IO.Path.GetFileName(path))
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        Presets = [Manual, .. files];
        var choice = initial ? "Config_Backup.kcpps" : previous;
        var selected = Presets.FirstOrDefault(x => string.Equals(x, choice, StringComparison.OrdinalIgnoreCase))
            ?? (initial ? Manual : null);
        PropertyChanged?.Invoke(this, new(nameof(Presets)));
        MissingName = selected == null ? previous : null;
        SelectedPreset = selected;
    }
    public bool Expanded { get; set; }
    public string Star { get; set; } = "☆";
    public bool HasIssue => _status.Health is ModuleHealth.Warning or ModuleHealth.Unknown ||
        _status.PartialGroup || Restarting || _status.Detail.StartsWith("[CONTAINER_MISSING]");
    public System.Windows.Visibility StartVisibility => !IsRunning || _status.PartialGroup ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public System.Windows.Visibility StopVisibility => IsRunning ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public string Id => _status.Id;
    public string Title => _status.Title;
    public string Subtitle => _status.Subtitle;
    public string State => _isActionRunning ? "Выполняю действие…" : _status.State;
    public string Detail => _isActionRunning ? "Пульт выполняет выбранную операцию." : _status.Detail;
    public bool IsKnown => _status.Health != ModuleHealth.Unknown;
    public bool Restarting => _status.Restarting;
    public bool IsRunning => _status.IsRunning;
    public bool CanReleaseMemory => _status.CanReleaseMemory && !_isActionRunning;
    public bool ShowReleaseMemory => _status.Id == "comfyui";
    public string StartHint => CanStart ? "Запустить с текущими параметрами" : _isActionRunning ? Detail : IsRunning ? "Уже запущен" : "Дождитесь проверки состояния";
    public string StopHint => CanStop ? "Остановить модуль. Связанные функции могут стать недоступны." : _isActionRunning ? Detail : "Нет работающего процесса";
    public bool CanStart => (!_status.IsRunning || _status.PartialGroup) && !_isActionRunning && (Id is not ("profile" or "engine") || IsKnown);
    public bool CanStop => _status.IsRunning && !_isActionRunning;
    public string RestartHint => CanRestart ? "Остановить и заново запустить модуль" : Restarting ? "Перезапуск уже выполняется" : StopHint;
    public bool CanRestart => _status.IsRunning && !_status.Restarting && !_isActionRunning;
    // Return a brush color based on module status, using predefined resources or fallback colors.
    public Brush StatusBrush => _status.Health switch
    {
        ModuleHealth.Online => Application.Current.FindResource("GreenBrush") as Brush ?? Brushes.MediumSeaGreen,
        ModuleHealth.Busy => Application.Current.FindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue,
        ModuleHealth.Warning => Application.Current.FindResource("AmberBrush") as Brush ?? Brushes.Goldenrod,
        ModuleHealth.Offline when HasIssue => Application.Current.FindResource("AmberBrush") as Brush ?? Brushes.Goldenrod,
        _ => Application.Current.FindResource("MutedBrush") as Brush ?? Brushes.Gray,
    };

    // Update module status and notify all related properties of the change.
    public void Update(ModuleStatus status)
    {
        _status = status;
        RaiseAll();
    }

    // Set the action running state and notify property changes.
    public void SetActionRunning(bool running)
    {
        _isActionRunning = running;
        RaiseAll();
    }

    // Trigger property change notifications for multiple module properties.
    private void RaiseAll()
    {
        foreach (var name in new[] { nameof(StartVisibility), nameof(StopVisibility), nameof(IsRunning), nameof(Restarting), nameof(State), nameof(Detail), nameof(StatusBrush), nameof(RestartHint), nameof(StartHint), nameof(StopHint), nameof(CanStart), nameof(CanStop), nameof(CanRestart), nameof(CanReleaseMemory), nameof(ShowReleaseMemory) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}



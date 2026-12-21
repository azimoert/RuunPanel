// Edit local paths and the interface language. Language changes take effect immediately while working
// paths require validation and an explicit save.

using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using AIControlPanel.Services;

namespace AIControlPanel;

public partial class SettingsWindow : System.Windows.Controls.UserControl
{
    public event Action? SaveRequested, CancelRequested;
    private void Cancel_Click(object sender, RoutedEventArgs e) => CancelRequested?.Invoke();
    private readonly AppSettings _defaults = AppSettings.CreateDefaults();

    public event Action<string>? ValidationFailed;
    public AppSettings? UpdatedSettings { get; private set; }

    // Initialize settings window, bind paths to settings, track changes.
    public SettingsWindow(AppSettings current, string settingsFilePath)
    {
        InitializeComponent();
        Populate(current);
        var paths=new[]{ KoboldExecutablePath,QwenModelPath,ComfyRootPath,ComfyPythonPath,LibreChatDirectoryPath,OmniRouteDirectoryPath,DockerExecutablePath };
        var baseline=paths.Select(t=>t.Text).ToArray();
        _changed=()=>!baseline.SequenceEqual(paths.Select(t=>t.Text));
        Banner.Track(this,()=>HasChanges?"Есть несохранённые изменения":null);
        SettingsFileText.Text = $"Файл: {settingsFilePath}";
    }

    // Rebuilding the list must not save a fallback over a temporarily missing language.
    internal void ConfigureLanguages(Func<string> preference,Action<string> choose)
    {
        bool binding=false;
        // Report language package status, errors, and missing translations.
        void Status()
        {
            var pack=UiLanguage.Current;
            var lines=new List<string>();
            if(!string.Equals(pack.Code,preference(),StringComparison.OrdinalIgnoreCase))
                lines.Add("Пакет недоступен. Используется английский.");
            if(pack.Code is not ("ru" or "en"))
                lines.Add($"Отличаются от английского · {pack.Strings.Count}/{UiLanguage.Count}   ·   Неизвестные ключи · {pack.Unknown}");
            if(UiLanguage.Packs.Errors.Count!=0)
                lines.Add("Ошибки пакетов · "+string.Join("\n",UiLanguage.Packs.Errors));
            LanguageStatus.Text=string.Join("\n",lines);
        }
        // Bind language selection to UI, update status after binding.
        void Bind()
        {
            binding=true;
            InterfaceLanguage.ItemsSource=UiLanguage.Packs.Items;
            InterfaceLanguage.SelectedItem=UiLanguage.Current;
            binding=false;
            Status();
        }
        InterfaceLanguage.SelectionChanged+=(_,_)=>{
            if(binding || InterfaceLanguage.SelectedItem is not LanguagePack selected) return;
            choose(selected.Code);
            Status();
        };
        ReloadLanguages.Click+=(_,_)=>{UiLanguage.Reload(LanguagePacks.Folder,preference());Bind();};
        LanguageFolder.Click+=(_,_)=>{
            try { UiLanguage.OpenFolder(); }
            catch(Exception ex){ LanguageStatus.Text=Banner.Error(ex.Message); }
        };
        Bind();
    }

    private readonly Func<bool> _changed;
    internal bool HasChanges=>_changed();
    // Populate UI fields with settings values and clear validation errors.
    private void Populate(AppSettings settings)
    {
        KoboldExecutablePath.Text = settings.KoboldExecutable;
        QwenModelPath.Text = settings.QwenModel;
        ComfyRootPath.Text = settings.ComfyRoot;
        ComfyPythonPath.Text = settings.ComfyPython;
        LibreChatDirectoryPath.Text = settings.LibreChatDirectory;
        OmniRouteDirectoryPath.Text = settings.OmniRouteDirectory;
        DockerExecutablePath.Text = settings.DockerExecutable;
        ValidationText.Text = "";
        Banner.ClearError();
    }

    // Open folder dialog to select directory, set initial path based on current value.
    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var target = GetTargetTextBox(sender);
        if (target is null)
            return;

        var current = target.Text.Trim();
        var initialDirectory = Directory.Exists(current)
            ? current
            : Directory.Exists(Path.GetDirectoryName(current)) ? Path.GetDirectoryName(current) : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dialog = new OpenFolderDialog { Title = "Выберите рабочую папку", InitialDirectory = initialDirectory };
        if (UiDialog.Pick(dialog,Window.GetWindow(this)) == true)
            target.Text = dialog.FolderName;
    }

    // Open file dialog to select executable, filter by .exe files.
    private void BrowseExecutable_Click(object sender, RoutedEventArgs e)
    {
        BrowseFile(sender, "Исполняемый файл Windows (*.exe)|*.exe", "exe");
    }

    // Open file dialog to select model file, filter by .gguf or all files.
    private void BrowseModel_Click(object sender, RoutedEventArgs e)
    {
        BrowseFile(sender, "Модель GGUF (*.gguf)|*.gguf|Все файлы (*.*)|*.*", "gguf");
    }

    // Open file dialog to select file, set initial path and filter based on input.
    private void BrowseFile(object sender, string filter, string extension)
    {
        var target = GetTargetTextBox(sender);
        if (target is null)
            return;

        var current = target.Text.Trim();
        var initialDirectory = File.Exists(current)
            ? Path.GetDirectoryName(current)
            : Directory.Exists(Path.GetDirectoryName(current)) ? Path.GetDirectoryName(current) : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dialog = new OpenFileDialog
        {
            Title = extension == "gguf" ? "Выберите файл модели" : "Выберите исполняемый файл",
            Filter = filter,
            InitialDirectory = initialDirectory,
            CheckFileExists = true,
            CheckPathExists = true,
        };
        if (UiDialog.Pick(dialog,Window.GetWindow(this)) == true)
            target.Text = dialog.FileName;
    }

    // Reset UI fields to default settings values.
    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        Populate(_defaults);
    }

    // Save settings to host configuration, validate paths, and trigger save event.
    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var errors = new List<string>();
        var current = HostConfiguration.Current;
        // A missing installation must not prevent changes to unrelated modules.
        string ChangedFile(string value,string old,string label,string extension=".exe") =>
            value==old ? old : NormalizeFile(value,label,extension,errors);
        // Validate and normalize a directory path, checking for existence of required files and adding errors if
        // missing.
        string ChangedDirectory(string value,string old,string label,params string[] files)
        {
            if (value==old) return old;
            var folder=NormalizeDirectory(value,label,errors);
            foreach (var file in files)
                if (folder.Length>0 && !File.Exists(Path.Combine(folder,file)))
                    errors.Add($"В папке {label} не найден {file}.");
            return folder;
        }

        var kobold=ChangedFile(KoboldExecutablePath.Text,current.KoboldExecutable,"KoboldCpp");
        var model=ChangedFile(QwenModelPath.Text,current.QwenModel,"Файл GGUF",".gguf");
        var comfyRoot=ChangedDirectory(ComfyRootPath.Text,current.ComfyRoot,"ComfyUI","main.py");
        var comfyPython=ChangedFile(ComfyPythonPath.Text,current.ComfyPython,"Python ComfyUI");
        var libreChat=ChangedDirectory(LibreChatDirectoryPath.Text,current.LibreChatDirectory,"LibreChat","docker-compose.yml","docker-compose.override.yml");
        var omniRoute=ChangedDirectory(OmniRouteDirectoryPath.Text,current.OmniRouteDirectory,"OmniRoute","compose.yaml");
        var docker=string.IsNullOrWhiteSpace(DockerExecutablePath.Text) ? "" :
            ChangedFile(DockerExecutablePath.Text,current.DockerExecutable,"Docker EXE");

        if (errors.Count > 0)
        {
            foreach (var error in errors) ValidationFailed?.Invoke(error);
            ValidationText.Text = string.Join(Environment.NewLine, errors.Select(x => $"• {x}"));
            Banner.Error(ValidationText.Text);
            return;
        }

        ValidationText.Text="";
        Banner.ClearError();
        UpdatedSettings = new AppSettings
        {
            SchemaVersion = 1,
            KoboldExecutable = kobold,
            QwenModel = model,
            ComfyRoot = comfyRoot,
            ComfyPython = comfyPython,
            LibreChatDirectory = libreChat,
            OmniRouteDirectory = omniRoute,
            DockerExecutable = docker,
        };
        SaveRequested?.Invoke();
    }

    // Retrieve a TextBox by name from the sender's tag, returning null if the tag is invalid or not found.
    private TextBox? GetTargetTextBox(object sender)
    {
        if (sender is not FrameworkElement { Tag: string name })
            return null;
        return FindName(name) as TextBox;
    }

    // Validate and normalize a file path, ensuring it has the correct extension and no issues are present.
    private static string NormalizeFile(string value, string label, string extension, ICollection<string> errors)
    {
        var path = NormalizePath(value, label, errors);
        if (path.Length == 0)
            return path;
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            errors.Add($"{label}: ожидается файл с расширением {extension}.");
        else if (PathDiagnostics.Check(label, path) is string issue)
            errors.Add(issue);
        return path;
    }

    // Validate and normalize a directory path, checking for any issues and adding errors if found.
    private static string NormalizeDirectory(string value, string label, ICollection<string> errors)
    {
        var path = NormalizePath(value, label, errors);
        if (path.Length > 0 && PathDiagnostics.Check(label, path, true) is string issue)
            errors.Add(issue);
        return path;
    }

    // Normalize a path by trimming, resolving it to a full path, and adding errors for empty or invalid
    // inputs.
    private static string NormalizePath(string value, string label, ICollection<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"[PATH_EMPTY] Не задан путь: {label}.");
            return "";
        }
        try { return Path.GetFullPath(value.Trim(),PanelPaths.Root); }
        catch (Exception ex)
        {
            errors.Add($"Некорректный путь для «{label}»: {ex.Message}");
            return "";
        }
    }
}

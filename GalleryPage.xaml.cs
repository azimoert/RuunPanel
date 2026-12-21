// Browse local image and video results alongside generation history. A repeat can reuse the saved request
// or a temporary edit without overwriting the original.

using AIControlPanel.Services;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AIControlPanel;

internal sealed class GalleryRow(GalleryEntry entry) : INotifyPropertyChanged
{
    internal GalleryEntry Entry=>entry;
    public string? FilePath=>entry.FilePath;
    public string Kind=>entry.Kind;
    public string Title=>entry.Title;
    public string Caption=>entry.Caption;
    public string Summary=>entry.Prompt.Length>0 ? entry.Prompt.ReplaceLineEndings(" ") : entry.Status;
    public BitmapSource? Thumb {get;private set;}
    public event PropertyChangedEventHandler? PropertyChanged;
    // Set thumbnail image and notify property change for gallery display.
    public void SetThumbnail(BitmapSource image)
    {
        Thumb=image;
        PropertyChanged?.Invoke(this,new(nameof(Thumb)));
    }
}

public partial class GalleryPage : UserControl
{
    private readonly MainWindow owner;
    private readonly DispatcherTimer timer=new() {Interval=TimeSpan.FromMilliseconds(150)};
    private List<GalleryRow> entries=[];
    private CancellationTokenSource? scan;
    private bool playing;
    private int version;
    private GalleryEntry? Selected=>(Rows.SelectedItem as GalleryRow)?.Entry;

    // Initialize gallery page with window reference and start clock updates.
    internal GalleryPage(MainWindow window)
    {
        owner=window;
        InitializeComponent();
        timer.Tick+=(_,_)=>UpdateClock();
        IsVisibleChanged+=(_,_)=>{ if(!IsVisible) Stop(); };
    }

    private string? requestedOutput;
    // Cancel current edit, set requested output path, and filter gallery entries.
    internal void SelectOutput(string path)
    {
        if(editing!=null) CancelEdit(this,new RoutedEventArgs());
        requestedOutput=path;
        Kind.SelectedIndex=0;
        Query.Text=Path.GetFileName(path);
        Filter(null,null);
        if(Selected?.FilePath==path) requestedOutput=null;
    }
    private void Reload(object s,RoutedEventArgs e)=>Refresh();
    // Load gallery entries from generation history with cancellation support.
    internal async void Refresh()
    {
        using var progressScope=Banner.Begin("Загружаю галерею…");
        Stop();
        var source=scan=CancellationTokenSource.CreateLinkedTokenSource(owner.SessionToken);
        var token=source.Token;
        var history=GenerationHistory.Current();
        var config=owner.GenerationPath;
        var previous=Selected;
        entries=[];
        Filter(null,null);
        Count.Text="";
        try
        {
            var results=await Task.Run(()=>history.Scan(GenerationCatalog.Load(config,out _),token),token);
            if(token.IsCancellationRequested) return;
            entries=results.Select(r=>new GalleryRow(r)).ToList();
            Filter(null,null);
            if(requestedOutput!=null)
            {
                var wanted=requestedOutput;
                requestedOutput=null;
                Rows.SelectedItem=Rows.Items.Cast<GalleryRow>().FirstOrDefault(r=>r.Entry.FilePath==wanted);
            }
            else if(previous!=null && Rows.Items.Cast<GalleryRow>().FirstOrDefault(r=>r.Entry.FilePath==previous.FilePath &&
                r.Entry.Job?.Id==previous.Job?.Id) is {} match) Rows.SelectedItem=match;
            foreach(var row in entries)
            {
                if(token.IsCancellationRequested) break;
                if(row.FilePath==null) continue;
                try
                {
                    var image=await Task.Run(()=>row.Entry.Video ? VideoThumbnail(row.FilePath) : Decode(row.FilePath,128),token);
                    if(image!=null && !token.IsCancellationRequested) row.SetThumbnail(image);
                }
                catch(Exception) { /* A missing codec or corrupt file must not hide other results. */ }
            }
        }
        catch(Exception ex) { if(!token.IsCancellationRequested) Count.Text=Banner.Error(ex.Message); }
        finally { if(scan==source) scan=null; source.Dispose(); }
    }

    // Cancel ongoing scan and close any media playback.
    internal void Stop()
    {
        scan?.Cancel();
        CloseMedia();
    }

    // Filter gallery entries by query and type, updating count and selection.
    private void Filter(object? sender,RoutedEventArgs? e)
    {
        if(Rows==null) return;
        var q=Query.Text.Trim();
        var type=Kind.SelectedIndex;
        var old=Rows.SelectedItem;
        Rows.ItemsSource=entries.Where(r=>(type switch {
            1=>r.FilePath!=null && !r.Entry.Video, 2=>r.Entry.Video,3=>r.FilePath==null,_=>true }) &&
            $"{r.Title} {r.Summary} {r.FilePath} {r.Entry.Job?.Id}".Contains(q,StringComparison.OrdinalIgnoreCase)).ToList();
        Count.Text=$"Найдено · {Rows.Items.Count} из {entries.Count}";
        if(old!=null && Rows.Items.Contains(old)) Rows.SelectedItem=old;
        else Rows.SelectedIndex=0;
        if(Rows.Items.Count==0) Clear();
    }

    // Reset media playback state and hide controls for gallery display.
    private void CloseMedia()
    {
        version++;
        timer.Stop();
        playing=false;
        Movie.Close();
        Movie.Source=null;
        Picture.Source=null;
        Playback.Visibility=Visibility.Collapsed;
        Play.Content="Воспроизвести";
        Clock.Text="";
    }

    // Clear gallery display and disable controls when no results are found.
    private void Clear()
    {
        CloseMedia();
        Edit.IsEnabled=Repeat.IsEnabled=Reveal.IsEnabled=false;
        Heading.Text="Результаты генерации";
        Info.Text=Prompt.Text=Notice.Text="";
        Placeholder.Text=entries.Count==0 ? "Здесь появятся результаты из output/ruun." : "Нет совпадений";
    }

    // Load and display selected gallery entry with image or error handling.
    private async void SelectEntry(object sender,SelectionChangedEventArgs e)
    {
        Clear();
        if(Selected is not {} item) return;
        var expected=version;
        Heading.Text=item.Title;
        Heading.ToolTip=item.FilePath;
        Prompt.Text=item.Prompt;
        Edit.IsEnabled=Repeat.IsEnabled=item.Job!=null;
        if(item.Job is {} job)
        {
            var profile=job.Profile;
            var details=new List<string> {profile.Workflow};
            if(job.Reference!="") details.Add("Исходник · "+job.Reference);
            details.AddRange(profile.Parameters.Select(p=>p.Key+" = "+p.Value));
            details.AddRange(profile.Models.Replacements.Select(p=>p.Key+" = "+p.Value));
            if(profile.Models.Adapter!=null) details.Add($"LoRA · {profile.Models.Adapter} · {profile.Models.Strength}");
            Info.ToolTip=string.Join("\n",details);
        }
        else Info.ToolTip=null;
        Reveal.IsEnabled=File.Exists(item.FilePath);
        Info.Text=item.Caption+(item.Job is {} j && j.Reference!="" ? " · "+j.Reference : "");
        Notice.Text=item.Job==null ? item.Status : item.Job.Id.Length>0 ? "Задание · "+item.Job.Id : "Запрос восстановлен из файла";
        Placeholder.Text=item.FilePath==null ? item.Status : "Открываю…";
        if(item.FilePath==null) return;
        try
        {
            if(item.Video)
            {
                Movie.Source=new Uri(item.FilePath);
                Movie.Pause();
                Movie.Position=TimeSpan.Zero;
            }
            else
            {
                var image=await Task.Run(()=>Decode(item.FilePath,2048));
                if(version!=expected) return;
                Placeholder.Text="";
                Picture.Source=image;
            }
        }
        catch(Exception ex){if(version==expected) Placeholder.Text="Ошибка просмотра · "+ex.Message;}
    }

    // Show playback controls if video is available and loaded.
    private void Opened(object sender,RoutedEventArgs e)
    {
        if(Movie.Source==null || Selected?.Video!=true) return;
        Placeholder.Text="";
        Playback.Visibility=Visibility.Visible;
        UpdateClock();
    }
    // Handle video load failure by closing media and showing error.
    private void Failed(object sender,ExceptionRoutedEventArgs e)
    {
        if(Selected?.Video!=true || Movie.Source==null) return;
        CloseMedia();
        Placeholder.Text="Видео не удалось открыть. Проверьте кодек или откройте файл из папки.";
    }
    // Update playback clock with current and total video time.
    private void UpdateClock()
    {
        if(Movie.NaturalDuration.HasTimeSpan)
            Clock.Text=$"{Movie.Position.TotalSeconds:0.0} / {Movie.NaturalDuration.TimeSpan.TotalSeconds:0.0} с";
    }
    // Toggle video playback between play and pause states.
    private void Toggle(object sender,RoutedEventArgs e)
    {
        if(playing) { Movie.Pause(); timer.Stop(); }
        else { Movie.Play(); timer.Start(); }
        playing=!playing;
        Play.Content=playing ? "Пауза" : "Воспроизвести";
    }
    // Restart video playback from beginning.
    private void Restart(object s,RoutedEventArgs e)
    {
        Movie.Position=TimeSpan.Zero;
        if(!playing) Toggle(s,e);
    }
    // Pause video playback and reset position on end.
    private void Ended(object s,RoutedEventArgs e)
    {
        if(playing) Toggle(s,e);
        Movie.Position=TimeSpan.Zero;
        UpdateClock();
    }

    // Open file explorer to selected gallery file location.
    private void ShowFile(object s,RoutedEventArgs e)
    {
        try
        {
            if(!File.Exists(Selected?.FilePath)) throw new FileNotFoundException("Файл не найден.");
            Process.Start(new ProcessStartInfo("explorer.exe"){ArgumentList={"/select,",Selected.FilePath}});
        }
        catch(Exception ex) { Notice.Text=Banner.Error(ex.Message); }
    }

    // A one-shot edit owns its values even if a background scan replaces the selected row.
    private GenerationJob? editing;
    private readonly Dictionary<string,string> overrides=new();

    // Load and prepare job for editing with parameters and workflow.
    private void EditJob(object sender,RoutedEventArgs e)
    {
        if(Selected?.Job is not {} job) return;
        try
        {
            job.Rebuild(GenerationCatalog.Load(owner.GenerationPath,out _),HostConfiguration.ComfyRoot);
            var fields=GenerationParameters.Describe(GenerationPlan.ReadGraph(job.Profile.Workflow));
            overrides.Clear();
            foreach(var pair in job.Profile.Parameters) overrides.Add(pair.Key,pair.Value);
            EditFields.Children.Clear();
            GenerationPage.BuildFields(EditFields,fields,overrides,new(),(field,value)=>{
                if(value==field.Original) overrides.Remove(field.Key);
                else overrides[field.Key]=value;
            });
            if(playing) Toggle(sender,e);
            editing=job;
            EditTitle.Text="Повтор · "+job.Profile.Name;
            EditPrompt.Text=job.Prompt;
            EditError.Text="";
            Browser.IsEnabled=false;
            PreviewPane.Visibility=Visibility.Collapsed;
            Editor.Visibility=Visibility.Visible;
            EditPrompt.Focus();
        }
        catch(Exception ex) { Notice.Text=Banner.Error(ex.Message); }
    }

    // Cancel editing mode and restore gallery view.
    private void CancelEdit(object sender,RoutedEventArgs e)
    {
        editing=null;
        overrides.Clear();
        EditFields.Children.Clear();
        EditPrompt.Clear();
        Editor.Visibility=Visibility.Collapsed;
        PreviewPane.Visibility=Visibility.Visible;
        Browser.IsEnabled=true;
    }

    // Close the same edit session only after the repeat request succeeds.
    private async void RunEdit(object sender,RoutedEventArgs e)
    {
        if(editing is not {} job) return;
        try
        {
            if(await owner.RepeatGenerationAsync(job,EditPrompt.Text,new(overrides)) && editing==job)
                CancelEdit(sender,e);
        }
        catch(Exception ex) { EditError.Text=ex.Message; }
    }

    // Repeat selected job generation with error handling.
    private async void RepeatJob(object sender,RoutedEventArgs e)
    {
        if(Selected?.Job is not {} job) return;
        try { await owner.RepeatGenerationAsync(job); }
        catch(Exception ex) { Notice.Text=Banner.Error(ex.Message); }
    }

    // Decode and scale image from file for gallery thumbnail display.
    private static BitmapImage Decode(string path,int width)
    {
        using var stream=File.OpenRead(path);
        // Cap the longer edge without expanding small files or distorting portraits.
        var frame=BitmapFrame.Create(stream,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
        var longest=Math.Max(frame.PixelWidth,frame.PixelHeight);
        stream.Position=0;
        var image=new BitmapImage();
        image.BeginInit();
        image.CacheOption=BitmapCacheOption.OnLoad;
        image.StreamSource=stream;
        if(longest>width)
        {
            if(frame.PixelWidth>=frame.PixelHeight) image.DecodePixelWidth=width;
            else image.DecodePixelHeight=width;
        }
        image.EndInit();
        image.Freeze();
        return image;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelSize { public int Width,Height; }
    [ComImport,Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IThumbnailFactory { void GetImage(PixelSize size,uint flags,out IntPtr bitmap); }
    // Create a Windows Shell item for the local preview source.
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
    private static extern void SHCreateItemFromParsingName(string path,IntPtr context,ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IThumbnailFactory factory);
    // Release the native bitmap after WPF has copied the preview.
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr bitmap);
    // Generate a thumbnail from a video file using COM interop and return it as a frozen BitmapSource.
    private static BitmapSource VideoThumbnail(string path)
    {
        var iid=typeof(IThumbnailFactory).GUID;
        SHCreateItemFromParsingName(path,IntPtr.Zero,ref iid,out var factory);
        IntPtr bitmap=IntPtr.Zero;
        try
        {
            factory.GetImage(new PixelSize {Width=128,Height=128},8,out bitmap);
            var image=Imaging.CreateBitmapSourceFromHBitmap(bitmap,IntPtr.Zero,Int32Rect.Empty,BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { if(bitmap!=IntPtr.Zero) DeleteObject(bitmap); Marshal.ReleaseComObject(factory); }
    }
}

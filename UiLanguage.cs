// Translations are a presentation layer. The queue, profiles and serialized states retain their original values.
using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace AIControlPanel;

internal static class UiLanguage
{
    private static readonly Dictionary<string,string> EnglishText=ReadCatalog();
    private static readonly Dictionary<char,string[]> Prefixes=EnglishText.Keys
        .GroupBy(s=>s[0]).ToDictionary(g=>g.Key,g=>g.OrderByDescending(s=>s.Length).ToArray());
    private static readonly HashSet<FrameworkElement> Loaded=[];
    private static readonly Dictionary<FrameworkElement,List<DisplayValue>> Watched=[];
    internal static LanguagePacks Packs {get;private set;}=new(LanguagePacks.Folder,EnglishText);
    internal static LanguagePack Current {get;private set;}=Packs.Items[0];
    internal static int Count=>EnglishText.Count;
    private static bool Translated=>Current.Code!="ru";
    private static string Lookup(string key)=>Current.Strings.GetValueOrDefault(key)??EnglishText[key];
    internal static event Action? Changed;

    // Read and parse the English language catalog from embedded resources.
    private static Dictionary<string,string> ReadCatalog()
    {
        using var reader=new System.IO.StreamReader(typeof(App).Assembly.GetManifestResourceStream("Ruun.English")!);
        var map=new Dictionary<string,string>(StringComparer.Ordinal);
        while(reader.ReadLine() is {} line)
        {
            if(line.Length==0) continue;
            var pair=line.Split('\t',2);
            map.Add(pair[0].Replace("\\n","\n"),pair[1].Replace("\\n","\n"));
        }
        return map;
    }

    // Prefer a complete caption. For composed messages match the longest known literal at a word boundary.
    internal static string Text(string value)
    {
        if(value is "Язык / Language" or "RU · Русский" or "Русский / English") return value;
        if(!Translated || !value.Any(c=>c is >= '\u0400' and <= '\u04ff')) return value;
        if(EnglishText.ContainsKey(value)) return Lookup(value);
        var result=new StringBuilder(value.Length);
        for(int i=0;i<value.Length;)
        {
            if(i+2<value.Length && (value[i+1]==':' && value[i+2]=='\\' || value[i]=='\\' && value[i+1]=='\\'))
            {
                var end=value.IndexOfAny(['\r','\n','»','"'],i);
                if(end<0) end=value.Length;
                result.Append(value,i,end-i);
                i=end;
                continue;
            }
            string? found=null;
            if((i==0 || !char.IsLetter(value[i-1]) || !char.IsLetter(value[i])) && Prefixes.TryGetValue(value[i],out var choices))
                foreach(var key in choices)
                {
                    if(!value.AsSpan(i).StartsWith(key,StringComparison.Ordinal)) continue;
                    if(i+key.Length<value.Length && char.IsLetter(key[^1]) && char.IsLetter(value[i+key.Length])) continue;
                    found=key;
                    break;
                }
            if(found==null) result.Append(value[i++]);
            else {result.Append(Lookup(found));i+=found.Length;}
        }
        return result.ToString();
    }

    // A repeat confirmation includes the original user prompt verbatim.
    internal static string ConfirmRepeat(string profile,string prompt,string reference,string notes)=>
        Text("Добавить повтор «")+profile+Text("» в очередь панели?")+"\n"+
        prompt+"\n"+reference+"\n"+Text(notes)+"\n"+Text("Будет создан новый файл. Возможна высокая нагрузка на GPU.");

    internal static bool Matches(string value,string query)=>value.Contains(query,StringComparison.OrdinalIgnoreCase) ||
        Translated && (Text(value).Contains(query,StringComparison.OrdinalIgnoreCase) ||
            EnglishText.TryGetValue(value,out var fallback) && fallback.Contains(query,StringComparison.OrdinalIgnoreCase));

    // Register event handlers to detect UI element loading and resizing.
    internal static void Install()
    {
        EventManager.RegisterClassHandler(typeof(FrameworkElement),FrameworkElement.LoadedEvent,new RoutedEventHandler(OnLoad));
        // WPF can skip Loaded on leaf controls with no instance handlers. First layout covers these too.
        EventManager.RegisterClassHandler(typeof(FrameworkElement),FrameworkElement.SizeChangedEvent,
            new SizeChangedEventHandler((sender,args)=>OnLoad(sender,args)));
    }

    // Reload language packs from a folder and set the selected language code.
    internal static void Reload(string folder,string code)
    {
        Packs=new LanguagePacks(folder,EnglishText);
        Select(code);
    }

    // Switch active language pack and update UI elements with new translations.
    internal static void Select(string? code)
    {
        var next=Packs.Find(code);
        if(ReferenceEquals(Current,next)) return;
        // Restore the Russian source before applying a different dictionary, including a hot reload.
        Current=Packs.Items[0];
        foreach(var element in Watched.Keys.ToArray()) Release(element);
        Current=next;
        if(Translated) foreach(var element in Loaded.ToArray()) Observe(element);
        Changed?.Invoke();
    }

    // Create a template language file and open the language folder in the file system.
    internal static void OpenFolder()
    {
        Directory.CreateDirectory(LanguagePacks.Folder);
        var path=Path.Combine(LanguagePacks.Folder,"template.json");
        if(!File.Exists(path))
        {
            using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            System.Text.Json.JsonSerializer.Serialize(file,new {name="English",strings=EnglishText},
                new System.Text.Json.JsonSerializerOptions {WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(LanguagePacks.Folder){UseShellExecute=true});
    }

    // Attach load event to UI elements and start observing for translation.
    private static void OnLoad(object sender,RoutedEventArgs args)
    {
        var element=(FrameworkElement)sender;
        if(Loaded.Contains(element)) return;
        if(!element.IsLoaded)
        {
            element.Loaded-=OnLoad;
            element.Loaded+=OnLoad;
            return;
        }
        element.Loaded-=OnLoad;
        if(element is not (TextBlock or ContentControl or HeaderedItemsControl or Window or TextBox) &&
           element.ToolTip==null && string.IsNullOrEmpty(AutomationProperties.GetName(element))) return;
        if(!Loaded.Add(element)) return;
        element.Unloaded+=OnUnload;
        if(Translated) Observe(element);
    }

    // Detach unload event and stop observing UI elements when they are removed.
    private static void OnUnload(object sender,RoutedEventArgs args)
    {
        var element=(FrameworkElement)sender;
        element.Unloaded-=OnUnload;
        element.Loaded+=OnLoad;
        Loaded.Remove(element);
        Release(element);
    }

    // Release and dispose of any watched properties on a UI element.
    private static void Release(FrameworkElement element)
    {
        if(Watched.Remove(element,out var values))
            foreach(var value in values) value.Dispose();
    }

    // Watch specific properties on UI elements for translation updates.
    private static void Observe(FrameworkElement element)
    {
        if(!Loaded.Contains(element) || Watched.ContainsKey(element)) return;
        var values=Watched[element]=[];
        // Add a watched property to the list if it contains a string value.
        void Watch(DependencyProperty property)
        {
            if(element.GetValue(property) is string) values.Add(new(element,property));
        }
        if(element.ToolTip is string && !BindingOperations.IsDataBound(element,FrameworkElement.ToolTipProperty))
            Watch(FrameworkElement.ToolTipProperty);
        if(!string.IsNullOrEmpty(AutomationProperties.GetName(element))) Watch(AutomationProperties.NameProperty);
        switch(element)
        {
            case Window: Watch(Window.TitleProperty); break;
            case HeaderedContentControl: Watch(HeaderedContentControl.HeaderProperty); break;
            case HeaderedItemsControl: Watch(HeaderedItemsControl.HeaderProperty); break;
            case TextBox {IsReadOnly:true,Name:"Report" or "Table"}: Watch(TextBox.TextProperty); break;
            case TextBlock block:
                // Keep prompts, filenames, custom profile names and editable fields out of translation.
                var path=BindingOperations.GetBinding(block,TextBlock.TextProperty)?.Path?.Path;
                if(block.DataContext is LanguagePack || block.Name=="Snippet" || block.DataContext is GalleryRow && path is not ("Kind" or "Caption" or "Title")) break;
                if(path is "FilePath" or "Prompt" or "Query" or "Key" or "Path") break;
                if(path=="Name" && block.DataContext is not Services.GenerationProfile) break;
                if(path==null && block.TemplatedParent is ContentPresenter presenter && presenter.Content is not string && block.DataContext is not string) break;
                if(block.TemplatedParent is ContentPresenter cp && cp.TemplatedParent is Button or CheckBox or RadioButton) break;
                if(block.Name.Length!=0 || block.Text.Length!=0 || path!=null) Watch(TextBlock.TextProperty);
                break;
            case ContentControl control when control is not ListBoxItem || control is ComboBoxItem:
                Watch(ContentControl.ContentProperty);
                break;
        }
    }

    // SetCurrentValue preserves WPF bindings. Drop subscriptions on unload, including recycled list rows.
    private sealed class DisplayValue : IDisposable
    {
        private readonly FrameworkElement target;
        private readonly DependencyProperty property;
        private readonly DependencyPropertyDescriptor descriptor;
        private string? original,translated;
        private bool writing;
        // Set up a listener for property changes on a UI element for translation.
        internal DisplayValue(FrameworkElement target,DependencyProperty property)
        {
            this.target=target;
            this.property=property;
            descriptor=DependencyPropertyDescriptor.FromProperty(property,target.GetType());
            descriptor.AddValueChanged(target,Update);
            Update(null,EventArgs.Empty);
        }
        // Update UI text with translated value if it differs from original.
        private void Update(object? sender,EventArgs args)
        {
            if(writing || target.GetValue(property) is not string current) return;
            original=current;
            // Gallery titles can be filenames or user-defined profiles. Only localize built-in names.
            if(target.DataContext is GalleryRow && property==TextBlock.TextProperty &&
               BindingOperations.GetBinding(target,property)?.Path?.Path=="Title" ||
               target.DataContext is Services.GenerationProfile && property==TextBlock.TextProperty)
                translated=current is "MOSS · изображение" or "FLUX Klein · правка" or "Wan 2.2 · из картинки" or "Wan 2.2 · из текста"
                    ? Text(current) : current;
            else translated=Text(current);
            if(current==translated) return;
            writing=true;
            try {target.SetCurrentValue(property,translated);}
            finally {writing=false;}
        }
        // Revert UI text to original value and remove change listener on disposal.
        public void Dispose()
        {
            descriptor.RemoveValueChanged(target,Update);
            if(original!=null && original!=translated && Equals(target.GetValue(property),translated))
                target.SetCurrentValue(property,original);
        }
    }
}

internal static class UiDialog
{
    // Translate dialog titles and filters before showing file dialogs.
    internal static bool? Pick(Microsoft.Win32.CommonItemDialog picker,Window owner)
    {
        picker.Title=UiLanguage.Text(picker.Title??"");
        if(picker is Microsoft.Win32.FileDialog file) file.Filter=UiLanguage.Text(file.Filter??"");
        return picker.ShowDialog(owner);
    }

    public static MessageBoxResult Show(Window owner,string message,string caption,MessageBoxButton buttons=MessageBoxButton.OK,
        MessageBoxImage icon=MessageBoxImage.None,MessageBoxResult result=MessageBoxResult.None)=>
        MessageBox.Show(owner,UiLanguage.Text(message),UiLanguage.Text(caption),buttons,icon,result);
    public static MessageBoxResult Show(string message,string caption,MessageBoxButton buttons=MessageBoxButton.OK,
        MessageBoxImage icon=MessageBoxImage.None,MessageBoxResult result=MessageBoxResult.None)=>
        MessageBox.Show(UiLanguage.Text(message),UiLanguage.Text(caption),buttons,icon,result);
}


// Use a pending record to recover interrupted writes.
// Strictly allowlisted, integrity-checked settings exchange and emergency repair.
using System.Text;
using System.Text.Json;

namespace AIControlPanel.Services;

internal sealed partial class PanelMaintenance
{
    internal sealed record Transfer(Snapshot Source,Dictionary<string,byte[]> Before,string[] Issues);
    private sealed record Packet(string Format,string Sha256,byte[] Content);
    private const int Limit=32*1024*1024;
    private static readonly UTF8Encoding Strict=new(false,true);
    private static readonly string Revision=typeof(PanelMaintenance).Assembly.GetName().Version!.ToString();
    public string PendingPath=>Path.Combine(root,"recovery.pending");
    public bool Interrupted=>File.Exists(PendingPath);
    private static string Text(byte[] data)=>Strict.GetString(data).TrimStart('\uFEFF');

    // Pack snapshot data into a packet with version and checksum for transfer.
    private static byte[] Pack(Snapshot data)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(data);
        var packet=JsonSerializer.SerializeToUtf8Bytes(new Packet("RuunConfig/1",Digest(bytes),bytes));
        if(packet.Length>Limit) throw new InvalidDataException("Пакет настроек превышает 32 МиБ.");
        return packet;
    }

    // Extract and validate a snapshot from a file path, ensuring it meets size and format constraints.
    private static Snapshot Unpack(string path)
    {
        CheckPath(path);
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>Limit) throw new InvalidDataException("Пакет настроек превышает 32 МиБ.");
        var packet=JsonSerializer.Deserialize<Packet>(stream);
        if(packet is not {Format:"RuunConfig/1",Content:not null} || Digest(packet.Content)!=packet.Sha256)
            throw new InvalidDataException("Формат или контрольная сумма пакета не совпадает.");
        var data=JsonSerializer.Deserialize<Snapshot>(packet.Content);
        if(data is not {Schema:1,Files:{Count:>0}} || !Version.TryParse(data.Version,out var version) ||
            version>Version.Parse(Revision) || data.Files.Keys.Any(k=>!Rules.ContainsKey(k)))
            throw new InvalidDataException("Неподдерживаемая версия или состав пакета.");
        return data;
    }

    // Select specific files from a snapshot, ensuring they exist and are valid according to rules.
    private static Snapshot Selected(Snapshot snapshot,string[] names)
    {
        if(names.Length==0 || names.Any(n=>!snapshot.Files.ContainsKey(n) || !Rules.ContainsKey(n)))
            throw new InvalidDataException("Выберите файлы из списка.");
        var result=snapshot with {Files=names.ToDictionary(n=>n,n=>snapshot.Files[n])};
        Validate(result);
        return result;
    }

    // Prepare files for export, validating each and collecting issues with corrupted files.
    public Transfer ForExport()
    {
        var files=Current();
        var issues=new List<string>();
        var usable=new Dictionary<string,byte[]>();
        foreach(var (name,bytes) in files)
        {
            try { Rules[name](Text(bytes)); usable.Add(name,bytes); }
            catch(Exception) { issues.Add(name+" · повреждён, исключён из экспорта"); }
        }
        return new(new(1,Revision,usable),files,issues.ToArray());
    }

    // Convert snapshot files using rules, ensuring all files are known and processed correctly.
    private static Snapshot ConvertFiles(Snapshot data,bool importing)
    {
        var files=new Dictionary<string,byte[]>();
        foreach(var (name,bytes) in data.Files)
        {
            if(!Rules.ContainsKey(name)) throw new InvalidDataException("Неизвестный файл.");
            files.Add(name,name is "desktop.json" or "launch-options.json" ? bytes :
                Strict.GetBytes(PortableConfig.Exchange(Text(bytes),importing)));
        }
        return data with {Files=files};
    }

    // Export selected snapshot files to a path, validating and replacing existing files safely.
    public void Export(Transfer plan,string[] names,string path)
    {
        if(!path.EndsWith(".ruunconfig",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Нужно расширение .ruunconfig.");
        CheckPath(path);
        var source=Selected(plan.Source,names);
        foreach(var (name,bytes) in source.Files)
        {
            var current=Path.Combine(root,name);
            CheckPath(current);
            if(!File.ReadAllBytes(current).SequenceEqual(bytes))
                throw new IOException("Настройки изменились. Обновите список экспорта.");
        }
        var data=Pack(ConvertFiles(source,false));
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            Write(temp,data);
            Validate(ConvertFiles(Unpack(temp),true));
            File.Move(temp,path,false);
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }

    // Import a snapshot, validate settings, and check if local paths in settings are valid.
    public Transfer ForImport(string path)
    {
        var snapshot=ConvertFiles(Unpack(path),true);
        if(snapshot.Files.TryGetValue("settings.json",out var settings))
        {
            var data=ConfigurationFile.Parse<AppSettings>(Text(settings),AppSettingsStore.Validate);
            foreach(var value in new[]{data.KoboldExecutable,data.DockerExecutable,data.ComfyPython,data.QwenModel,
                data.ComfyRoot,data.LibreChatDirectory,data.OmniRouteDirectory})
                if(!string.IsNullOrEmpty(value) && !ModelLibrary.Local(value))
                    throw new InvalidDataException("Проверьте локальные пути в settings.json.");
        }
        Validate(snapshot);
        return new(snapshot,Current(),[]);
    }

    // Backup a snapshot, checking each file for validity and collecting issues with corrupted files.
    public Transfer ForBackup(string id)
    {
        // A pre-repair snapshot may contain broken primaries. Still offer its healthy sections.
        var data=ReadSnapshot(id);
        var issues=new List<string>();
        // Exclude damaged sections without losing the remaining recovery data.
        foreach(var (name,bytes) in data.Files.ToArray())
        {
            try { Rules[name](Text(bytes)); }
            catch(Exception) { data.Files.Remove(name); issues.Add(name+" · повреждён, пропущен"); }
        }
        return new(data,Current(),issues.ToArray());
    }

    // Move a pending file to a skipped location with a unique identifier to avoid conflicts.
    public void SetAside()
    {
        CheckPath(PendingPath);
        File.Move(PendingPath,PendingPath+"."+Guid.NewGuid().ToString("N")+".skipped",false);
    }
    // Load and validate a pending snapshot from a file path for use in the application.
    public Transfer ForPending()
    {
        var data=Unpack(PendingPath);
        Validate(data);
        return new(data,Current(),[]);
    }

    // Reject a stale preview if any configuration file changed before commit.
    public void Commit(Transfer plan,string[] names)
    {
        var data=Selected(plan.Source,names);
        var current=Current();
        if(current.Count!=plan.Before.Count || current.Any(p=>!plan.Before.TryGetValue(p.Key,out var old) || !old.SequenceEqual(p.Value)))
            throw new IOException("Настройки изменились после просмотра. Повторите проверку.");
        Apply(data,current);
    }

    // Generate default configuration content for a given file name using predefined templates.
    private static byte[] Factory(string name)
    {
        object value=name switch
        {
            "settings.json"=>AppSettings.CreateDefaults(),
            "desktop.json"=>new DesktopOptions(),
            "launch-options.json"=>new Dictionary<string,MainWindow.Choice>(),
            "shells.json"=>ShellCatalog.Defaults(),
            "engines.json"=>EngineCatalog.Defaults(),
            "generation.json"=>GenerationCatalog.Defaults(),
            "tasks.json"=>new TaskBook(new(),null),
            "modules.json"=>AddonCatalog.Defaults(),
            "models.json"=>ModelLibrary.Defaults(),
            _=>throw new InvalidDataException()
        };
        var json=JsonSerializer.Serialize(value,new JsonSerializerOptions{IgnoreReadOnlyProperties=true,WriteIndented=true});
        return Strict.GetBytes(PortableConfig.Exchange(PortableConfig.Exchange(json,false),true));
    }

    // Repair only broken primaries. Never rotate damaged bytes over a valid .bak.
    public Transfer ForRepair(bool reset)
    {
        var prior=Current();
        var changes=new Dictionary<string,byte[]>();
        var issues=new List<string>();
        // Use the section allowlist to determine which files can be restored.
        foreach(var (name,rule) in Rules)
        {
            var bak=Path.Combine(root,name+".bak");
            if(!prior.ContainsKey(name) && !File.Exists(bak)) continue;
            if(!reset)
            {
                if(prior.TryGetValue(name,out var original))
                {
                    try { rule(Text(original)); continue; }
                    catch(Exception) { }
                }
                CheckPath(bak);
                if(File.Exists(bak))
                {
                    try
                    {
                        var copy=File.ReadAllBytes(bak);
                        rule(Text(copy));
                        changes[name]=copy;
                        issues.Add(name+" ← проверенная .bak");
                        continue;
                    }
                    catch(Exception) { }
                }
            }
            changes[name]=Factory(name);
            rule(Text(changes[name]));
            issues.Add(name+" ← стандартные настройки");
        }
        return new(new(1,Revision,changes),prior,issues.ToArray());
    }
}

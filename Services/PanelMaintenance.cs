// Manage configuration snapshots, restoration and cleanup. Validate the selected files and retain recovery
// information across interrupted writes.

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIControlPanel.Services;

internal sealed partial class PanelMaintenance(string root,string backups)
{
    internal sealed record Snapshot(int Schema,string Version,Dictionary<string,byte[]> Files);
    internal sealed record Candidate(string Name,long Size,long Modified);
    internal sealed record Entry(string Id,string Label,string? Component=null,bool CanRollback=false);
    private string Archive => Path.Combine(backups,"panel");
    private string ItemRoot=>CacheFolder==root?root:PanelPaths.Data;
    private string CacheFolder=>PanelPaths.Portable && root.Equals(PanelPaths.Config,StringComparison.OrdinalIgnoreCase)
        ? Path.Combine(PanelPaths.Data,"cache") : root;
    public string Cache => Path.Combine(CacheFolder,"versions.cache.json");
    private static readonly Dictionary<string,Action<string>> Rules = new()
    {
        ["settings.json"]=s=>ConfigurationFile.Parse<AppSettings>(s,AppSettingsStore.Validate),
        ["desktop.json"]=s=>ConfigurationFile.Parse<DesktopOptions>(s,DesktopOptions.Validate),
        ["launch-options.json"]=s=>ConfigurationFile.Parse<Dictionary<string,MainWindow.Choice>>(s,MainWindow.ValidateChoices),
        ["shells.json"]=s=>ConfigurationFile.Parse<ShellCatalog>(s,c=>c.Validate()),
        ["engines.json"]=s=>ConfigurationFile.Parse<EngineCatalog>(s,c=>c.Validate()),
        ["generation.json"]=s=>ConfigurationFile.Parse<GenerationCatalog>(s,GenerationCatalog.Validate),
        ["tasks.json"]=s=>ConfigurationFile.Parse<TaskBook>(s,TaskBook.Validate),
        ["modules.json"]=s=>ConfigurationFile.Parse<AddonCatalog>(s,AddonCatalog.Validate),
        ["models.json"]=s=>ConfigurationFile.Parse<ModelLibrary>(s,ModelLibrary.Validate)
    };

    // Throw exception if path contains symbolic links to prevent unsafe operations.
    private static void CheckPath(string path)
    {
        for(var p=Path.GetFullPath(path);p!=null;p=Path.GetDirectoryName(p))
            if(new FileInfo(p).LinkTarget!=null || new DirectoryInfo(p).LinkTarget!=null)
                throw new IOException("Ссылка в пути. Операция отменена. "+p);
    }

    private static string Digest(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static readonly Regex SnapshotName=new(@"^\d{8}-\d{6}-\d{7}-(manual|before)-[A-F0-9]{64}\.json$");
    // Validate snapshot data format and ensure all files match defined rules.
    private static void Validate(Snapshot data)
    {
        if(data.Schema!=1 || data.Files is not {Count:>0}) throw new InvalidDataException("Неверный формат копии.");
        foreach(var (name,bytes) in data.Files)
        {
            if(!Rules.TryGetValue(name,out var rule)) throw new InvalidDataException("Неизвестный файл в копии.");
            try { rule(new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF')); }
            catch(Exception e) { throw new InvalidDataException("Несовместимые настройки в "+name,e); }
        }
    }

    // Collect current configuration files from the root path after checking for links.
    private Dictionary<string,byte[]> Current()
    {
        var files=new Dictionary<string,byte[]>();
        foreach(var name in Rules.Keys)
        {
            var path=Path.Combine(root,name);
            CheckPath(path);
            if(File.Exists(path)) files.Add(name,File.ReadAllBytes(path));
        }
        return files;
    }

    public string Backup()=>Save(Current(),"manual");
    // Serialize and save configuration files as a snapshot with version and checksum.
    private string Save(Dictionary<string,byte[]> files,string kind)
    {
        if(files.Count==0) throw new InvalidOperationException("Нет сохранённых настроек.");
        var data=new Snapshot(1,typeof(PanelMaintenance).Assembly.GetName().Version!.ToString(),files);
        if(kind=="manual") Validate(data);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(data);
        var id=$"{DateTime.Now:yyyyMMdd-HHmmss-fffffff}-{kind}-{Digest(bytes)}.json";
        CheckPath(Archive);
        Directory.CreateDirectory(Archive);
        var path=Path.Combine(Archive,id);
        using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write)) { stream.Write(bytes); stream.Flush(true); }
        if(!File.ReadAllBytes(path).SequenceEqual(bytes)) throw new IOException("Ошибка проверки записи копии.");
        return id;
    }

    // Read and verify a snapshot file's name, checksum, and supported format.
    private Snapshot ReadSnapshot(string id)
    {
        if(!SnapshotName.IsMatch(id)) throw new InvalidDataException("Неверное имя копии.");
        var path=Path.Combine(Archive,id);
        CheckPath(path);
        var bytes=File.ReadAllBytes(path);
        if(!id.EndsWith("-"+Digest(bytes)+".json",StringComparison.Ordinal)) throw new InvalidDataException("Контрольная сумма копии не совпадает.");
        var data=JsonSerializer.Deserialize<Snapshot>(bytes) ?? throw new InvalidDataException();
        if(data.Schema!=1 || data.Files is not {Count:>0} || data.Files.Keys.Any(k=>!Rules.ContainsKey(k)))
            throw new InvalidDataException("Состав снимка не поддерживается.");
        return data;
    }

    // Validate and return a snapshot after reading it from the archive.
    public Snapshot Verify(string id)
    {
        var data=ReadSnapshot(id);
        Validate(data);
        return data;
    }

    // Write data to a file using a temporary file to ensure atomic operation.
    private static void Write(string path,byte[] bytes)
    {
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write)) { stream.Write(bytes); stream.Flush(true); }
            File.Move(temp,path,true);
        }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }

    // Apply verified snapshot data to current configuration files.
    public void Restore(string id)
    {
        Apply(Verify(id),Current());
    }

    // Keep an on-disk recovery plan until all selected writes have been verified.
    private void Apply(Snapshot data,Dictionary<string,byte[]> prior)
    {
        Validate(data);
        Directory.CreateDirectory(root);
        CheckPath(PendingPath);
        if(File.Exists(PendingPath) && new FileInfo(PendingPath).Length>Limit)
            throw new InvalidDataException("Сначала отложите повреждённый план восстановления.");
        var previous=File.Exists(PendingPath)?File.ReadAllBytes(PendingPath):null;
        var packet=Pack(data);
        // Save the previous configuration before persisting the recovery plan.
        if(prior.Count>0) Save(prior,"before");
        Write(PendingPath,packet);
        var changed=new Stack<string>();
        try
        {
            foreach(var (name,bytes) in data.Files)
            {
                var path=Path.Combine(root,name);
                CheckPath(path);
                if(prior.TryGetValue(name,out var old) ? !File.ReadAllBytes(path).SequenceEqual(old) : File.Exists(path))
                    throw new IOException("Настройки изменились во время восстановления.");
                Write(path,bytes);
                changed.Push(name);
                if(!File.ReadAllBytes(path).SequenceEqual(bytes)) throw new IOException("Ошибка проверки "+name);
            }
            File.Delete(PendingPath);
        }
        catch
        {
            var failed=new List<string>();
            // Undo changes in reverse order, removing files that did not previously exist.
            foreach(var name in changed)
            {
                var path=Path.Combine(root,name);
                try
                {
                    if(prior.TryGetValue(name,out var old)) Write(path,old);
                    else File.Delete(path);
                }
                catch { failed.Add(name); }
            }
            if(failed.Count>0) throw new IOException("Не удалось вернуть файлы. Проверьте копию before и "+string.Join(", ",failed));
            if(previous==null) File.Delete(PendingPath);
            else Write(PendingPath,previous);
            throw;
        }
    }

    // List all available configuration snapshots with metadata and status.
    public Entry[] History()
    {
        var rows=new List<Entry>();
        if(!Directory.Exists(backups)) return [];
        CheckPath(backups);
        if(Directory.Exists(Archive))
        {
            CheckPath(Archive);
            foreach(var file in new DirectoryInfo(Archive).GetFiles("*.json").OrderByDescending(f=>f.Name))
                if(SnapshotName.IsMatch(file.Name))
                    rows.Add(new(file.Name,$"{file.LastWriteTime:g} · Панель · "+(file.Name.Contains("-before-")?"перед восстановлением":"вручную")+$" · {file.Length:N0} Б"));
        }
        var seen=new HashSet<string>();
        foreach(var dir in new DirectoryInfo(backups).GetDirectories().OrderByDescending(d=>d.Name))
        {
            if(!Regex.IsMatch(dir.Name,@"^(kobold|comfy|n8n|omni|redis|api|admin|rag|stt|mongo|vector|search)-\d{8}-\d{6}-\d{6}$")) continue;
            var key=dir.Name.Split('-')[0];
            var path=Path.Combine(dir.FullName,"state.json");
            if(!File.Exists(path)) continue;
            var done=File.Exists(Path.Combine(dir.FullName,"restored"));
            var latest=!done && seen.Add(key) && key!="search";
            try
            {
                CheckPath(path);
                using var doc=JsonDocument.Parse(File.ReadAllBytes(path));
                var state=doc.RootElement;
                if(state.GetProperty("key").GetString()!=key) throw new InvalidDataException();
                string Tag(string name) { var s=state.GetProperty(name).GetString()!; return s.Length>22?s[..19]+"…":s; }
                var status=done?"откачено":latest?"последняя копия":"архив";
                rows.Add(new(dir.Name,$"{File.GetLastWriteTime(path):g} · {key} · {Tag("old")} → {Tag("new")} · {status}",key,latest));
            }
            catch(Exception) { rows.Add(new(dir.Name,dir.Name+" · ошибка чтения",key)); }
        }
        return rows.ToArray();
    }

    // Store the version cache separately from restorable settings.
    public void CacheVersions(byte[] bytes)
    {
        CheckPath(Cache);
        Write(Cache,bytes);
    }

    // Read version cache data from the cache file.
    public byte[] ReadVersions()
    {
        CheckPath(Cache);
        return File.ReadAllBytes(Cache);
    }

    // List the version cache and stale temporary files belonging to known settings.
    public Candidate[] Preview()
    {
        CheckPath(root);
        var list=new List<Candidate>();
        CheckPath(CacheFolder);
        foreach(var dir in new[]{root,CacheFolder}.Distinct())
        foreach(var f in new DirectoryInfo(dir).GetFiles())
        {
            if((f.Attributes&FileAttributes.ReparsePoint)!=0) continue;
            var match=Regex.Match(f.Name,@"^(.+\.json)\.[0-9a-f]{32}\.tmp$");
            if(f.FullName==Cache || match.Success && f.LastWriteTimeUtc<DateTime.UtcNow.AddDays(-1)
                && (dir==root && Rules.ContainsKey(match.Groups[1].Value) ||
                    dir==CacheFolder && match.Groups[1].Value=="versions.cache.json"))
                list.Add(new(Path.GetRelativePath(ItemRoot,f.FullName),f.Length,f.LastWriteTimeUtc.Ticks));
        }
        return list.OrderBy(x=>x.Name).ToArray();
    }

    // Delete only approved files after checking that the cleanup preview has not changed.
    public void Clean(Candidate[] approved)
    {
        if(!Preview().SequenceEqual(approved)) throw new IOException("Список изменился. Повторите просмотр.");
        foreach(var f in approved) File.Delete(Path.Combine(ItemRoot,f.Name));
    }
}

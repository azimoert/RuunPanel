// An opt-in local checkpoint. Only jobs still waiting in the panel can be recovered.
using System.Text.Json;

namespace AIControlPanel.Services;

internal sealed record SavedJob(Guid Key, GenerationJob Request);
internal sealed record GenerationDraft(int Version, string ProfileId, string Prompt, string Reference, SavedJob[] Waiting)
{
    public static string Location => GenerationHistory.Current().DraftPath;

    // Read and validate a generation draft file for size and structure.
    public static GenerationDraft Read(string path)
    {
        if(new FileInfo(path).Length>8*1024*1024) throw new InvalidDataException("Слишком большой файл черновика.");
        var data=JsonSerializer.Deserialize<GenerationDraft>(PortableConfig.Map<GenerationDraft>(File.ReadAllText(path),true));
        if(data is not {Version:1, ProfileId:not null, Prompt:not null, Reference:not null, Waiting:{Length:<=20}} ||
           data.Waiting.Any(j=>j is not {Request:{Id:"",Profile:{Id:not null,Name:not null,Workflow:not null},Prompt:not null,Reference:not null}}
               || j.Key==Guid.Empty || string.IsNullOrWhiteSpace(j.Request.Prompt) ||
               (j.Request.Reference.Length>0 && string.IsNullOrEmpty(j.Request.ReferenceHash))) ||
           data.Waiting.DistinctBy(j=>j.Key).Count()!=data.Waiting.Length)
            throw new InvalidDataException("Недопустимый черновик или повтор ID задания.");
        return data;
    }

    // Serialize updates across panel instances and replace only a verified file.
    private static void Change(string path, Func<GenerationDraft?> change)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var guard=new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        var next=change();
        if(next==null) { File.Delete(path); return; }
        var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(tmp,PortableConfig.Map<GenerationDraft>(JsonSerializer.Serialize(next),false));
            Read(tmp);
            File.Move(tmp,path,true);
        }
        finally { File.Delete(tmp); }
    }

    // Delete a draft file if its saved queue hasn't changed externally.
    public static void Delete(string path,Guid[] existing)=>Change(path,()=>{
        if(existing.Length>0 && existing.Except(Read(path).Waiting.Select(j=>j.Key)).Any())
            throw new IOException("Сохранённая очередь изменилась в другом окне.");
        return null;
    });

    // Save a draft file if its saved queue hasn't changed externally.
    public void Save(string path,Guid[] existing)=>Change(path,()=>{
        if(existing.Length>0 && existing.Except(Read(path).Waiting.Select(j=>j.Key)).Any())
            throw new IOException("Сохранённая очередь изменилась в другом окне.");
        return this;
    });

    // Claim before dispatch. A crash after this point must never replay a server request.
    public static void Claim(string path,Guid key,bool removing=false)=>Change(path,()=>{
        var data=Read(path);
        var rest=data.Waiting.Where(j=>j.Key!=key).ToArray();
        if(!removing && rest.Length==data.Waiting.Length) throw new IOException("Задание уже снято или отправлено в другом окне.");
        return rest.Length==0 && data.Prompt=="" && data.Reference=="" ? null : data with {Waiting=rest};
    });
}

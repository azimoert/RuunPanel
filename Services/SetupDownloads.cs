// Fetch only named release assets. A downloaded file never starts or installs itself.
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIControlPanel.Services;

internal sealed record SetupPackage(string Title,string Repo,string File,string Help)
{
    public static readonly SetupPackage[] Catalog=[
        new("KoboldCpp · Windows x64","LostRuins/koboldcpp","koboldcpp.exe","Выберите файл в рабочих путях. Для работы нужна модель GGUF."),
        new("Ollama · Windows x64","ollama/ollama","ollama-windows-amd64.zip","Распакуйте ZIP и выберите ollama.exe в разделе «Движки»."),
        Comfy("NVIDIA","nvidia"),Comfy("AMD","amd"),Comfy("Intel","intel")
    ];
    private static SetupPackage Comfy(string gpu,string suffix)=>new("ComfyUI · "+gpu,"Comfy-Org/ComfyUI",
        "ComfyUI_windows_portable_"+suffix+".7z","Распакуйте 7z и укажите папку ComfyUI_windows_portable для поиска. Проверьте драйверы и модели.");
}

internal sealed record SetupRelease(SetupPackage Package,string Tag,long Size,string Hash,Uri Source)
{
    private static readonly HttpClient Client=new(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false})
        {Timeout=TimeSpan.FromMinutes(60),MaxResponseContentBufferSize=4*1024*1024};
    public string Destination=>Path.Combine(PanelPaths.Data,"downloads",Package.Repo.Split('/')[1],Tag,Package.File);

    // Parse a GitHub release JSON to validate and extract data for a setup package.
    public static SetupRelease Parse(SetupPackage package,string json)
    {
        if(!SetupPackage.Catalog.Contains(package)) throw new InvalidDataException("Неизвестный пакет.");
        using var doc=JsonDocument.Parse(json);
        var release=doc.RootElement;
        var tag=release.GetProperty("tag_name").GetString()??"";
        if(!Regex.IsMatch(tag,@"\Av?[0-9][A-Za-z0-9._-]{0,79}\z") || tag.EndsWith('.') ||
            release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException("Нет стабильного релиза с подходящей версией.");
        var file=release.GetProperty("assets").EnumerateArray().SingleOrDefault(x=>x.GetProperty("name").GetString()==package.File);
        if(file.ValueKind!=JsonValueKind.Object) throw new InvalidDataException("В релизе отсутствует "+package.File);
        var size=file.GetProperty("size").GetInt64();
        var digest=file.TryGetProperty("digest",out var d)?d.GetString()??"":"";
        var url=$"https://github.com/{package.Repo}/releases/download/{tag}/{package.File}";
        if(size is <=0 or > 16L*1024*1024*1024 || !Regex.IsMatch(digest,@"\Asha256:[0-9a-fA-F]{64}\z") ||
            file.GetProperty("browser_download_url").GetString()!=url)
            throw new InvalidDataException("Нельзя проверить источник, размер или SHA-256 файла.");
        return new(package,tag,size,digest[7..],new Uri(url));
    }

    // Create an HTTP request with a user agent identifying RuunPanel and its version.
    private static HttpRequestMessage Request(Uri uri)
    {
        var request=new HttpRequestMessage(HttpMethod.Get,uri);
        request.Headers.UserAgent.ParseAdd("RuunPanel/"+typeof(SetupRelease).Assembly.GetName().Version);
        return request;
    }

    // Fetch the latest GitHub release data for a package and parse it into a SetupRelease object.
    public static async Task<SetupRelease> CheckAsync(SetupPackage package,CancellationToken token)
    {
        if(!SetupPackage.Catalog.Contains(package)) throw new InvalidDataException("Неизвестный пакет.");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request=Request(new Uri($"https://api.github.com/repos/{package.Repo}/releases/latest"));
        using var response=await Client.SendAsync(request,timeout.Token);
        response.EnsureSuccessStatusCode();
        return Parse(package,await response.Content.ReadAsStringAsync(timeout.Token));
    }

    internal static bool Allowed(Uri uri)=>uri.IsAbsoluteUri && uri.Scheme=="https" && uri.IsDefaultPort && uri.UserInfo=="" &&
        uri.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    // Stage the download and verify its size and SHA-256 before moving it into place.
    public async Task DownloadAsync(IProgress<int> progress,CancellationToken token)
    {
        var uri=Source;
        for(int i=0;i<5 && Allowed(uri);i++)
        {
            using var request=Request(uri);
            using var response=await Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
            if((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is {} next)
            {
                uri=new Uri(uri,next);
                continue;
            }
            if(response.StatusCode!=System.Net.HttpStatusCode.OK || response.Content.Headers.ContentLength is long n && n!=Size)
                throw new IOException("Сервер не подтвердил загрузку · HTTP "+(int)response.StatusCode);
            using var stream=await response.Content.ReadAsStreamAsync(token);
            await SaveAsync(stream,Destination,progress,token);
            return;
        }
        throw new IOException("Перенаправление за пределы разрешённых адресов GitHub.");
    }

    // Commit only after verifying all bytes, preserving any existing installation.
    internal async Task SaveAsync(Stream source,string target,IProgress<int>? progress,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(File.Exists(target)) throw new IOException("Файл уже существует. Выберите его вручную или перенесите в другую папку.");
        if(new DriveInfo(Path.GetPathRoot(target)!).AvailableFreeSpace<Size) throw new IOException("Недостаточно места для загрузки.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp=target+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true))
            {
                var buffer=new byte[131072];
                long total=0;
                int last=-1;
                while(true)
                {
                    int read=await source.ReadAsync(buffer,token).ConfigureAwait(false);
                    if(read==0) break;
                    total+=read;
                    if(total>Size) throw new InvalidDataException("Превышен размер файла.");
                    hash.AppendData(buffer,0,read);
                    await file.WriteAsync(buffer.AsMemory(0,read),token).ConfigureAwait(false);
                    int percent=(int)(total*100/Size);
                    if(percent!=last) progress?.Report(last=percent);
                }
                // Reject incomplete or altered content before exposing it under the requested name.
                if(total!=Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(Hash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Размер или SHA-256 не совпадает. Файл отклонён.");
            }
            token.ThrowIfCancellationRequested();
            if(new DriveInfo(Path.GetPathRoot(target)!).DriveFormat=="NTFS")
                File.WriteAllText(temp+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");
            File.Move(temp,target,false);
        }
        finally { File.Delete(temp); }
    }
}

// Query upstream release information for supported tools. Report version availability independently of the
// maintenance actions that install updates.

using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIControlPanel.Services;

internal static class VersionCheck
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(8) };

    // Fetch JSON data from a URL, ensuring a valid response and parsing it into a JSON element.
    private static async Task<JsonElement> GetAsync(string url, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("RuunPanel/0.4");
        using var response = await Client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        return doc.RootElement.Clone();
    }

    // Get local version of a tool, using file parsing or Docker inspection, and remote version from a URL.
    private static async Task<string> LocalAsync(string name, CancellationToken token)
    {
        if (name == "ComfyUI")
            return Regex.Match(await File.ReadAllTextAsync(Path.Combine(HostConfiguration.ComfyRoot, "comfyui_version.py"), token), @"__version__\s*=\s*['""]([\d.]+)").Groups[1].Value;
        if (name == "KoboldCpp")
            return (await GetAsync("http://127.0.0.1:5001/api/extra/version", token)).GetProperty("version").ToString();
        var container = name switch { "n8n" => "ruun-n8n-n8n-1", "LibreChat" => "LibreChat", _ => "omniroute" };
        var result = await ProcessRunner.RunAsync(HostConfiguration.DockerExecutable,
            ["inspect", "--type", "container", "--format", "{{.Config.Image}}", container],
            timeout: TimeSpan.FromSeconds(6), cancellationToken: token);
        return result.Succeeded ? result.StandardOutput.Trim().Split(':').Last() : "";
    }

    // Compare local and remote versions of a tool, formatting the result with status and notes.
    private static async Task<string> CheckAsync(string name, string repo, CancellationToken token)
    {
        string local = "", remote = "", note = "";
        try { local = await LocalAsync(name, token); }
        catch (Exception) when (!token.IsCancellationRequested) { }
        try
        {
            if (name == "n8n")
                remote = (await GetAsync("https://registry.npmjs.org/n8n/latest", token)).GetProperty("version").ToString();
            else
            {
                var url = $"https://api.github.com/repos/{repo}/releases";
                if (name == "LibreChat")
                {
                    var releases = await GetAsync(url, token);
                    var item = releases.EnumerateArray().First(x => Regex.IsMatch(x.GetProperty("tag_name").ToString(), @"^v?\d+\.\d+\.\d+$"));
                    remote = item.GetProperty("tag_name").ToString();
                    if (item.GetProperty("prerelease").GetBoolean()) note = " · предварительная";
                }
                else remote = (await GetAsync(url + "/latest", token)).GetProperty("tag_name").ToString();
            }
        }
        catch (Exception) when (!token.IsCancellationRequested) { }
        static string Clean(string value) => Regex.IsMatch(value, @"^v?\d+(\.\d+){1,3}$") ? value.TrimStart('v') : "нет данных";
        local = Clean(local);
        remote = Clean(remote);
        var status = Version.TryParse(local, out var a) && Version.TryParse(remote, out var b)
            ? (b > a ? "новее" : b == a ? "совпадают" : "локальная новее") : "сравнение недоступно";
        return $"{name}    {local}  →  {remote}{note}  ·  {status}";
    }

    // Generate a version report comparing local and remote versions of multiple tools.
    public static async Task<string> ReportAsync(CancellationToken token)
    {
        var results = await Task.WhenAll(CheckAsync("KoboldCpp", "LostRuins/koboldcpp", token),
            CheckAsync("ComfyUI", "Comfy-Org/ComfyUI", token), CheckAsync("n8n", "", token),
            CheckAsync("LibreChat", "danny-avila/LibreChat", token), CheckAsync("OmniRoute", "diegosouzapw/omniroute", token));
        return "Локальная версия  →  версия на GitHub или npm\n\n" + string.Join("\n\n", results)
            + "\n\nKoboldCpp сообщает версию при работе. Для Docker показаны теги образов.\nОбновления не устанавливались.";
    }
}

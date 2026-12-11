using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using ReadRead.Services;

namespace ReadRead.Cli;

public sealed class GuiClient : IDisposable
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(120) };
    private readonly int _port;

    public GuiClient(int port = 17865)
    {
        _port = port;
    }

    private string BaseUrl => $"http://127.0.0.1:{_port}";

    public async Task<bool> IsRunningAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var resp = await _http.GetAsync($"{BaseUrl}/api/health", cts.Token);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> EnsureGuiRunningAsync(string? startupFile = null, bool autoPlay = false)
    {
        if (await IsRunningAsync()) return true;

        string root = NaturalVoiceEngine.ResolvePortableRoot();
        string guiExe = Path.Combine(root, "ReadRead.exe");
        if (!File.Exists(guiExe))
            throw new FileNotFoundException($"未找到桌面主程序：{guiExe}");

        var psi = new ProcessStartInfo
        {
            FileName = guiExe,
            UseShellExecute = true,
            WorkingDirectory = root
        };

        var argParts = new List<string> { $"--port {_port}" };
        if (!string.IsNullOrWhiteSpace(startupFile))
            argParts.Add($"\"{Path.GetFullPath(startupFile)}\"");
        if (autoPlay)
            argParts.Add("--autoplay");
        psi.Arguments = string.Join(" ", argParts);

        Process.Start(psi);

        var deadline = DateTime.UtcNow.AddSeconds(12);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(300);
            if (await IsRunningAsync()) return true;
        }
        return false;
    }

    public async Task<(int StatusCode, string Json)> GetAsync(string path)
    {
        using var resp = await _http.GetAsync($"{BaseUrl}{path}");
        string body = await resp.Content.ReadAsStringAsync();
        return ((int)resp.StatusCode, body);
    }

    public async Task<(int StatusCode, string Json)> PostAsync(string path, object? payload = null)
    {
        string json = payload == null ? "{}" : JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await _http.PostAsync($"{BaseUrl}{path}", content);
        string body = await resp.Content.ReadAsStringAsync();
        return ((int)resp.StatusCode, body);
    }

    public void Dispose() => _http.Dispose();
}

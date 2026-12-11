using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;

namespace ReadRead.Services;

public sealed record ApiResponse(int StatusCode, object Body);

/// <summary>
/// 仅监听本机回环 (127.0.0.1) 的轻量级 HTTP JSON 控制接口，方便 AI / CLI 直接控制正在运行的阅读器。
/// </summary>
public sealed class LocalControlServer : IDisposable
{
    public const int DefaultPort = 17865;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private readonly Func<string, string, JsonElement?, Task<ApiResponse>> _handler;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;

    public int Port { get; private set; }
    public bool IsRunning => _listener?.IsListening == true;

    public LocalControlServer(Func<string, string, JsonElement?, Task<ApiResponse>> handler)
    {
        _handler = handler;
    }

    public bool TryStart(int port = DefaultPort)
    {
        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            listener.Start();

            _listener = listener;
            Port = port;
            _cts = new CancellationTokenSource();
            _ = AcceptLoopAsync(_cts.Token);
            return true;
        }
        catch
        {
            // 端口已被占用（例如已有另一个实例运行）时静默跳过，不影响桌面窗口正常使用
            return false;
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener?.IsListening == true)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync();
            }
            catch
            {
                break;
            }

            _ = HandleRequestAsync(ctx);
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        try
        {
            string method = ctx.Request.HttpMethod.ToUpperInvariant();
            string path = (ctx.Request.Url?.AbsolutePath ?? "/").TrimEnd('/').ToLowerInvariant();
            if (path.Length == 0) path = "/";

            JsonElement? payload = null;
            if (ctx.Request.HasEntityBody)
            {
                using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
                string bodyStr = await reader.ReadToEndAsync();
                if (!string.IsNullOrWhiteSpace(bodyStr))
                {
                    using var doc = JsonDocument.Parse(bodyStr);
                    payload = doc.RootElement.Clone();
                }
            }

            var response = await _handler(method, path, payload);
            await WriteJsonAsync(ctx.Response, response.StatusCode, response.Body);
        }
        catch (Exception ex)
        {
            try
            {
                await WriteJsonAsync(ctx.Response, 500, new { ok = false, error = ex.Message });
            }
            catch { }
        }
    }

    private static async Task WriteJsonAsync(HttpListenerResponse resp, int statusCode, object body)
    {
        resp.StatusCode = statusCode;
        resp.ContentType = "application/json; charset=utf-8";
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body, JsonOptions));
        resp.ContentLength64 = bytes.Length;
        await resp.OutputStream.WriteAsync(bytes);
        resp.OutputStream.Close();
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        try { _listener?.Close(); } catch { }
        _cts?.Dispose();
    }
}

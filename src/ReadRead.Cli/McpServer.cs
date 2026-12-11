using System.IO;
using System.Text;
using System.Text.Json;
using ReadRead.Models;
using ReadRead.Services;
using NAudio.Wave;

namespace ReadRead.Cli;

/// <summary>
/// 极简零依赖 Model Context Protocol (MCP) Server (JSON-RPC 2.0 over stdio)。
/// 任意支持 MCP 的 AI 客户端配置 command="D:\Software\ReadRead\readread-cli.exe", args=["mcp"] 即可直接调用。
/// </summary>
public sealed class McpServer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly NaturalVoiceEngine _engine;
    private readonly int _guiPort;

    public McpServer(NaturalVoiceEngine engine, int guiPort = 17865)
    {
        _engine = engine;
        _guiPort = guiPort;
    }

    public async Task RunAsync()
    {
        using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };

        string? line;
        while ((line = await reader.ReadLineAsync()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(line);
            }
            catch
            {
                continue;
            }

            using (doc)
            {
                var root = doc.RootElement;
                string method = root.TryGetProperty("method", out var m) ? (m.GetString() ?? "") : "";
                bool hasId = root.TryGetProperty("id", out var idElem);
                JsonElement? paramsElem = root.TryGetProperty("params", out var p) ? p : null;

                if (method.StartsWith("notifications/", StringComparison.Ordinal))
                    continue;

                object? result = null;
                object? error = null;

                try
                {
                    result = method switch
                    {
                        "initialize" => new
                        {
                            protocolVersion = "2024-11-05",
                            capabilities = new { tools = new { } },
                            serverInfo = new { name = "readread", version = "1.0.0" }
                        },
                        "ping" => new { },
                        "tools/list" => new { tools = BuildToolList() },
                        "tools/call" => await HandleToolCallAsync(paramsElem),
                        _ => throw new InvalidOperationException($"Unsupported method: {method}")
                    };
                }
                catch (Exception ex)
                {
                    error = new { code = -32603, message = ex.Message };
                }

                if (hasId)
                {
                    object envelope = error != null
                        ? new { jsonrpc = "2.0", id = idElem, error }
                        : new { jsonrpc = "2.0", id = idElem, result };
                    await writer.WriteLineAsync(JsonSerializer.Serialize(envelope, JsonOptions));
                }
            }
        }
    }

    private static object[] BuildToolList() => new object[]
    {
        new
        {
            name = "list_voices",
            description = "列出本机可用的完全离线中文自然语音（如晓晓、云希）和系统 SAPI5 语音。",
            inputSchema = new { type = "object", properties = new { } }
        },
        new
        {
            name = "extract_document",
            description = "完全离线解析任意本地中文 PDF（文字版及扫描图片版自动本地 OCR）、EPUB、DOCX、TXT、Markdown、HTML，返回章节目录和干净分句文本。",
            inputSchema = new
            {
                type = "object",
                required = new[] { "path" },
                properties = new
                {
                    path = new { type = "string", description = "本地文档绝对路径" },
                    ocr = new { type = "boolean", description = "扫描版 PDF 是否自动启用本地离线中文 OCR（默认 true）" },
                    maxSentences = new { type = "integer", description = "最多返回多少句（默认 200，0 表示全部）" },
                    startSentence = new { type = "integer", description = "起始句索引（默认 0）" }
                }
            }
        },
        new
        {
            name = "speak_text",
            description = "使用本地离线中文自然语音（默认晓晓）直接朗读一段文本。mode='gui' 会通过桌面阅读器播放（用户可随时暂停），mode='headless' 在后台直接播完。",
            inputSchema = new
            {
                type = "object",
                required = new[] { "text" },
                properties = new
                {
                    text = new { type = "string", description = "要朗读的文本内容" },
                    title = new { type = "string", description = "GUI 模式显示的标题（默认 AI 实时播报）" },
                    voice = new { type = "string", description = "音色 ID 或关键词（如 embedded:Xiaoxiao、embedded:Yunxi、晓晓、云希）" },
                    speed = new { type = "number", description = "语速倍率 0.5~2.5（默认 1.0）" },
                    volume = new { type = "integer", description = "音量 0~100（默认 90）" },
                    mode = new { type = "string", description = "'gui'（推荐，可视化且用户可暂停）或 'headless'（无界面直读）" }
                }
            }
        },
        new
        {
            name = "open_in_reader",
            description = "在桌面阅读器窗口中打开本地文档（PDF/EPUB/DOCX/TXT/MD 等），并可选立即开始离线朗读。",
            inputSchema = new
            {
                type = "object",
                required = new[] { "path" },
                properties = new
                {
                    path = new { type = "string", description = "本地文档绝对路径" },
                    autoPlay = new { type = "boolean", description = "打开后是否立即开读（默认 true）" },
                    sentenceIndex = new { type = "integer", description = "从第几句开始（可选，默认恢复上次进度）" },
                    voice = new { type = "string", description = "可选切换音色" },
                    speed = new { type = "number", description = "可选设置语速 0.5~2.5" }
                }
            }
        },
        new
        {
            name = "control_reader",
            description = "控制正在运行的桌面阅读器：查询状态、暂停、继续、停止、上下句、调节音色/语速/音量。",
            inputSchema = new
            {
                type = "object",
                required = new[] { "action" },
                properties = new
                {
                    action = new { type = "string", description = "可选值：status | play | pause | resume | toggle | stop | next | prev | config" },
                    sentenceIndex = new { type = "integer", description = "action=play 时可指定跳转句索引" },
                    voice = new { type = "string", description = "action=config 时设置音色" },
                    speed = new { type = "number", description = "action=config 时设置语速 0.5~2.5" },
                    volume = new { type = "integer", description = "action=config 时设置音量 0~100" }
                }
            }
        },
        new
        {
            name = "export_audio",
            description = "将文本或本地文档完全离线合成为标准本地 WAV 音频文件。",
            inputSchema = new
            {
                type = "object",
                required = new[] { "outPath" },
                properties = new
                {
                    text = new { type = "string", description = "要合成的文本（与 filePath 二选一）" },
                    filePath = new { type = "string", description = "要合成的文档路径（与 text 二选一）" },
                    outPath = new { type = "string", description = "输出 .wav 文件绝对路径" },
                    voice = new { type = "string", description = "音色 ID 或关键词（默认晓晓）" },
                    speed = new { type = "number", description = "语速 0.5~2.5（默认 1.0）" },
                    ocr = new { type = "boolean", description = "文档为扫描 PDF 时是否自动 OCR（默认 true）" }
                }
            }
        }
    };

    private async Task<object> HandleToolCallAsync(JsonElement? paramsElem)
    {
        if (paramsElem == null || !paramsElem.Value.TryGetProperty("name", out var nameEl))
            throw new ArgumentException("Missing tool name");

        string toolName = nameEl.GetString() ?? "";
        JsonElement? args = paramsElem.Value.TryGetProperty("arguments", out var a) ? a : null;

        try
        {
            object payload = toolName switch
            {
                "list_voices" => HandleListVoices(),
                "extract_document" => await HandleExtractDocumentAsync(args),
                "speak_text" => await HandleSpeakTextAsync(args),
                "open_in_reader" => await HandleOpenInReaderAsync(args),
                "control_reader" => await HandleControlReaderAsync(args),
                "export_audio" => await HandleExportAudioAsync(args),
                _ => throw new ArgumentException($"Unknown tool: {toolName}")
            };

            return new
            {
                content = new[] { new { type = "text", text = JsonSerializer.Serialize(payload, JsonOptions) } },
                isError = false
            };
        }
        catch (Exception ex)
        {
            return new
            {
                content = new[] { new { type = "text", text = JsonSerializer.Serialize(new { ok = false, error = ex.Message }, JsonOptions) } },
                isError = true
            };
        }
    }

    private object HandleListVoices()
    {
        var voices = _engine.DiscoverVoices()
            .Select(v => new { id = v.Id, name = v.DisplayName, engine = v.EngineType.ToString(), locale = v.Locale })
            .ToList();
        return new { ok = true, voices };
    }

    private async Task<object> HandleExtractDocumentAsync(JsonElement? args)
    {
        string path = GetString(args, "path") ?? throw new ArgumentException("path is required");
        bool ocr = GetBool(args, "ocr") ?? true;
        int start = Math.Max(0, GetInt(args, "startSentence") ?? 0);
        int max = GetInt(args, "maxSentences") ?? 200;

        var doc = await DocumentLoader.LoadAsync(path, ocr, null, CancellationToken.None);
        var slice = doc.Sentences.Skip(start);
        if (max > 0) slice = slice.Take(max);
        var items = slice.Select(s => new { index = s.Index, section = s.SectionTitle, text = s.Text }).ToList();

        return new
        {
            ok = true,
            filePath = doc.FilePath,
            fileName = doc.FileName,
            format = doc.Format,
            sectionCount = doc.Sections.Count,
            totalSentences = doc.Sentences.Count,
            ocrPages = doc.OcrPageCount,
            returnedStart = start,
            returnedCount = items.Count,
            hasMore = start + items.Count < doc.Sentences.Count,
            sections = doc.Sections.Select(s => new { index = s.Index, title = s.DisplayTitle, firstSentenceIndex = s.FirstSentenceIndex, sentenceCount = s.SentenceCount }),
            sentences = items
        };
    }

    private async Task<object> HandleSpeakTextAsync(JsonElement? args)
    {
        string text = GetString(args, "text") ?? throw new ArgumentException("text is required");
        string title = GetString(args, "title") ?? "AI 实时播报";
        string? voiceQuery = GetString(args, "voice");
        double speed = GetDouble(args, "speed") ?? 1.0;
        int volume = GetInt(args, "volume") ?? 90;
        string mode = (GetString(args, "mode") ?? "gui").ToLowerInvariant();

        if (mode == "headless")
        {
            var voice = CliHelpers.ResolveVoice(_engine, voiceQuery);
            var sentences = SentenceSplitter.SplitToSentences(text);
            int played = 0;
            foreach (var s in sentences)
            {
                var audio = await _engine.SynthesizeAsync(voice, s, speed, CancellationToken.None);
                await CliHelpers.PlayPcmAsync(audio, volume, CancellationToken.None);
                played++;
            }
            return new { ok = true, mode = "headless", voice = voice.Id, sentencesPlayed = played };
        }

        using var gui = new GuiClient(_guiPort);
        bool ready = await gui.EnsureGuiRunningAsync();
        if (!ready) throw new InvalidOperationException("无法启动桌面阅读器本地服务");

        var (_, respJson) = await gui.PostAsync("/api/speak", new { text, title, voice = voiceQuery, speed, volume, autoPlay = true });
        return JsonDocument.Parse(respJson).RootElement.Clone();
    }

    private async Task<object> HandleOpenInReaderAsync(JsonElement? args)
    {
        string path = GetString(args, "path") ?? throw new ArgumentException("path is required");
        bool autoPlay = GetBool(args, "autoPlay") ?? true;
        int? sentenceIndex = GetInt(args, "sentenceIndex");
        string? voice = GetString(args, "voice");
        double? speed = GetDouble(args, "speed");

        using var gui = new GuiClient(_guiPort);
        bool ready = await gui.EnsureGuiRunningAsync();
        if (!ready) throw new InvalidOperationException("无法启动桌面阅读器本地服务");

        var (_, respJson) = await gui.PostAsync("/api/open", new { path = Path.GetFullPath(path), autoPlay, sentenceIndex, voice, speed });
        return JsonDocument.Parse(respJson).RootElement.Clone();
    }

    private async Task<object> HandleControlReaderAsync(JsonElement? args)
    {
        string action = (GetString(args, "action") ?? "status").ToLowerInvariant();
        using var gui = new GuiClient(_guiPort);
        if (!await gui.IsRunningAsync())
            return new { ok = false, running = false, error = "桌面阅读器当前未运行" };

        (int _, string respJson) = action switch
        {
            "status" => await gui.GetAsync("/api/status"),
            "play" => await gui.PostAsync("/api/play", new { sentenceIndex = GetInt(args, "sentenceIndex") }),
            "pause" => await gui.PostAsync("/api/pause"),
            "resume" => await gui.PostAsync("/api/resume"),
            "toggle" => await gui.PostAsync("/api/toggle"),
            "stop" => await gui.PostAsync("/api/stop"),
            "next" => await gui.PostAsync("/api/next"),
            "prev" => await gui.PostAsync("/api/prev"),
            "config" => await gui.PostAsync("/api/config", new
            {
                voice = GetString(args, "voice"),
                speed = GetDouble(args, "speed"),
                volume = GetInt(args, "volume")
            }),
            _ => throw new ArgumentException($"未知操作：{action}")
        };

        return JsonDocument.Parse(respJson).RootElement.Clone();
    }

    private async Task<object> HandleExportAudioAsync(JsonElement? args)
    {
        string outPath = GetString(args, "outPath") ?? throw new ArgumentException("outPath is required");
        string? text = GetString(args, "text");
        string? filePath = GetString(args, "filePath");
        string? voiceQuery = GetString(args, "voice");
        double speed = GetDouble(args, "speed") ?? 1.0;
        bool ocr = GetBool(args, "ocr") ?? true;

        var voice = CliHelpers.ResolveVoice(_engine, voiceQuery);
        List<string> sentences;
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            var doc = await DocumentLoader.LoadAsync(filePath, ocr, null, CancellationToken.None);
            sentences = doc.Sentences.Select(s => s.Text).ToList();
        }
        else if (!string.IsNullOrWhiteSpace(text))
        {
            sentences = SentenceSplitter.SplitToSentences(text);
        }
        else
        {
            throw new ArgumentException("需要提供 text 或 filePath");
        }

        var (bytes, seconds) = await CliHelpers.ExportToWavAsync(_engine, voice, sentences, speed, outPath, CancellationToken.None);
        return new { ok = true, outPath = Path.GetFullPath(outPath), voice = voice.Id, sentenceCount = sentences.Count, fileSizeBytes = bytes, durationSeconds = Math.Round(seconds, 2) };
    }

    private static string? GetString(JsonElement? el, string prop)
        => el.HasValue && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool? GetBool(JsonElement? el, string prop)
        => el.HasValue && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(prop, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) ? v.GetBoolean() : null;
    private static int? GetInt(JsonElement? el, string prop)
        => el.HasValue && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : null;
    private static double? GetDouble(JsonElement? el, string prop)
        => el.HasValue && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) ? d : null;
}

public static class CliHelpers
{
    public static VoiceOption ResolveVoice(NaturalVoiceEngine engine, string? query)
    {
        var voices = engine.DiscoverVoices();
        if (voices.Count == 0)
            throw new InvalidOperationException("未检测到可用的本地离线语音。");

        if (!string.IsNullOrWhiteSpace(query))
        {
            var matched = voices.FirstOrDefault(v =>
                v.Id.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                v.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                v.SapiVoiceName.Equals(query, StringComparison.OrdinalIgnoreCase));
            if (matched != null) return matched;
        }

        return voices.FirstOrDefault(v => v.EngineType == VoiceEngineType.EmbeddedNatural && v.Id.Contains("Xiaoxiao", StringComparison.OrdinalIgnoreCase))
            ?? voices.FirstOrDefault(v => v.EngineType == VoiceEngineType.EmbeddedNatural)
            ?? voices.FirstOrDefault(v => v.Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            ?? voices[0];
    }

    public static async Task PlayPcmAsync(SynthesizedAudio audio, int volumePercent, CancellationToken ct)
    {
        if (audio.PcmBytes.Length == 0) return;

        using var ms = new MemoryStream(audio.PcmBytes, writable: false);
        var fmt = new WaveFormat(audio.SampleRate, audio.BitsPerSample, audio.Channels);
        using var stream = new RawSourceWaveStream(ms, fmt);
        using var waveOut = new WaveOutEvent { DesiredLatency = 120, Volume = Math.Clamp(volumePercent, 0, 100) / 100f };

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        waveOut.PlaybackStopped += (_, _) => tcs.TrySetResult(true);
        waveOut.Init(stream);
        waveOut.Play();

        using var reg = ct.Register(() =>
        {
            try { waveOut.Stop(); } catch { }
            tcs.TrySetCanceled(ct);
        });

        await tcs.Task;
    }

    public static async Task<(long FileSize, double DurationSeconds)> ExportToWavAsync(
        NaturalVoiceEngine engine,
        VoiceOption voice,
        IReadOnlyList<string> sentences,
        double speed,
        string outPath,
        CancellationToken ct)
    {
        if (sentences.Count == 0)
            throw new InvalidOperationException("没有可合成的文本内容。");

        string? dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        WaveFileWriter? writer = null;
        long totalPcmBytes = 0;
        int bytesPerSec = 48000;

        try
        {
            foreach (var s in sentences)
            {
                ct.ThrowIfCancellationRequested();
                var audio = await engine.SynthesizeAsync(voice, s, speed, ct);
                if (audio.PcmBytes.Length == 0) continue;

                if (writer == null)
                {
                    var fmt = new WaveFormat(audio.SampleRate, audio.BitsPerSample, audio.Channels);
                    bytesPerSec = fmt.AverageBytesPerSecond;
                    writer = new WaveFileWriter(outPath, fmt);
                }

                writer.Write(audio.PcmBytes, 0, audio.PcmBytes.Length);
                totalPcmBytes += audio.PcmBytes.Length;

                // 句间加入 180ms 自然停顿静音
                int pauseBytes = (int)(bytesPerSec * 0.18);
                pauseBytes -= pauseBytes % (audio.BitsPerSample / 8 * audio.Channels);
                if (pauseBytes > 0)
                {
                    writer.Write(new byte[pauseBytes], 0, pauseBytes);
                    totalPcmBytes += pauseBytes;
                }
            }
        }
        finally
        {
            writer?.Dispose();
        }

        long size = File.Exists(outPath) ? new FileInfo(outPath).Length : 0;
        return (size, bytesPerSec > 0 ? (double)totalPcmBytes / bytesPerSec : 0);
    }
}

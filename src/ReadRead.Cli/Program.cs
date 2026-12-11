using System.IO;
using System.Text;
using System.Text.Json;
using ReadRead.Models;
using ReadRead.Services;

namespace ReadRead.Cli;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonPretty = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions JsonCompact = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [STAThread]
    private static async Task<int> Main(string[] args)
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);

        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintHelp();
            return 0;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        string cmd = args[0].ToLowerInvariant();
        string[] rest = args.Skip(1).ToArray();
        bool jsonMode = HasFlag(rest, "--json");
        int guiPort = GetIntOpt(rest, "--port") ?? 17865;

        try
        {
            using var engine = new NaturalVoiceEngine();

            return cmd switch
            {
                "voices" => CmdVoices(engine, jsonMode),
                "extract" => await CmdExtractAsync(rest, jsonMode, cts.Token),
                "speak" => await CmdSpeakAsync(engine, rest, jsonMode, cts.Token),
                "export" => await CmdExportAsync(engine, rest, jsonMode, cts.Token),
                "gui" => await CmdGuiAsync(rest, guiPort),
                "mcp" => await CmdMcpAsync(engine, guiPort),
                "schema" => CmdSchema(),
                _ => Fail($"未知命令：{cmd}。运行 readread-cli --help 查看用法。", jsonMode)
            };
        }
        catch (OperationCanceledException)
        {
            if (jsonMode) Console.WriteLine(JsonSerializer.Serialize(new { ok = false, cancelled = true }, JsonCompact));
            return 130;
        }
        catch (Exception ex)
        {
            return Fail(ex.Message, jsonMode);
        }
    }

    private static int CmdVoices(NaturalVoiceEngine engine, bool jsonMode)
    {
        var voices = engine.DiscoverVoices();
        if (jsonMode)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                ok = true,
                voices = voices.Select(v => new { id = v.Id, name = v.DisplayName, engine = v.EngineType.ToString(), locale = v.Locale })
            }, JsonPretty));
        }
        else
        {
            foreach (var v in voices)
                Console.WriteLine($"{v.Id}\t{v.DisplayName}");
        }
        return 0;
    }

    private static async Task<int> CmdExtractAsync(string[] args, bool jsonMode, CancellationToken ct)
    {
        string? file = GetPositionalOrOpt(args, "--file");
        if (string.IsNullOrWhiteSpace(file))
            return Fail("请提供要提取的文件路径：readread-cli extract <file> [--json]", jsonMode);

        bool ocr = !HasFlag(args, "--no-ocr");
        int start = Math.Max(0, GetIntOpt(args, "--start") ?? 0);
        int max = GetIntOpt(args, "--max-sentences") ?? 0;

        var doc = await DocumentLoader.LoadAsync(file, ocr, null, ct);
        IEnumerable<ReaderSentence> seq = doc.Sentences.Skip(start);
        if (max > 0) seq = seq.Take(max);
        var items = seq.ToList();

        if (jsonMode)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                ok = true,
                filePath = doc.FilePath,
                fileName = doc.FileName,
                format = doc.Format,
                sectionCount = doc.Sections.Count,
                totalSentences = doc.Sentences.Count,
                ocrPages = doc.OcrPageCount,
                returnedCount = items.Count,
                sections = doc.Sections.Select(s => new { index = s.Index, title = s.DisplayTitle, firstSentenceIndex = s.FirstSentenceIndex, sentenceCount = s.SentenceCount }),
                sentences = items.Select(s => new { index = s.Index, section = s.SectionTitle, text = s.Text })
            }, JsonPretty));
        }
        else
        {
            foreach (var s in items)
                Console.WriteLine(s.Text);
        }

        return 0;
    }

    private static async Task<int> CmdSpeakAsync(NaturalVoiceEngine engine, string[] args, bool jsonMode, CancellationToken ct)
    {
        string? voiceQuery = GetOpt(args, "--voice");
        double speed = GetDoubleOpt(args, "--speed") ?? 1.0;
        int volume = GetIntOpt(args, "--volume") ?? 90;
        bool ocr = !HasFlag(args, "--no-ocr");
        int start = Math.Max(0, GetIntOpt(args, "--start") ?? 0);
        int max = GetIntOpt(args, "--max-sentences") ?? 0;

        var voice = CliHelpers.ResolveVoice(engine, voiceQuery);
        var sentences = await ResolveInputSentencesAsync(args, ocr, ct);
        if (sentences.Count == 0)
            return Fail("未提供可朗读文本。请使用 --text \"...\"、--file <path> 或 --stdin。", jsonMode);

        IEnumerable<string> seq = sentences.Skip(start);
        if (max > 0) seq = seq.Take(max);
        var toPlay = seq.ToList();

        int played = 0;
        foreach (var s in toPlay)
        {
            ct.ThrowIfCancellationRequested();
            var audio = await engine.SynthesizeAsync(voice, s, speed, ct);
            await CliHelpers.PlayPcmAsync(audio, volume, ct);
            played++;
        }

        if (jsonMode)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                ok = true,
                voice = voice.Id,
                speed,
                volume,
                sentencesPlayed = played
            }, JsonCompact));
        }
        return 0;
    }

    private static async Task<int> CmdExportAsync(NaturalVoiceEngine engine, string[] args, bool jsonMode, CancellationToken ct)
    {
        string? outPath = GetOpt(args, "--out");
        if (string.IsNullOrWhiteSpace(outPath))
            return Fail("请指定输出 WAV 路径：--out <output.wav>", jsonMode);

        string? voiceQuery = GetOpt(args, "--voice");
        double speed = GetDoubleOpt(args, "--speed") ?? 1.0;
        bool ocr = !HasFlag(args, "--no-ocr");

        var voice = CliHelpers.ResolveVoice(engine, voiceQuery);
        var sentences = await ResolveInputSentencesAsync(args, ocr, ct);
        if (sentences.Count == 0)
            return Fail("未提供可合成文本。请使用 --text \"...\"、--file <path> 或 --stdin。", jsonMode);

        var (bytes, seconds) = await CliHelpers.ExportToWavAsync(engine, voice, sentences, speed, outPath, ct);
        if (jsonMode)
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                ok = true,
                outPath = Path.GetFullPath(outPath),
                voice = voice.Id,
                sentenceCount = sentences.Count,
                fileSizeBytes = bytes,
                durationSeconds = Math.Round(seconds, 2)
            }, JsonCompact));
        }
        else
        {
            Console.WriteLine($"已导出：{Path.GetFullPath(outPath)} ({bytes} bytes, {seconds:F2}s)");
        }
        return 0;
    }

    private static async Task<int> CmdGuiAsync(string[] args, int port)
    {
        if (args.Length == 0)
            return Fail("用法：readread-cli gui <launch|status|open|speak|play|pause|resume|toggle|stop|next|prev|config> [参数]", true);

        string sub = args[0].ToLowerInvariant();
        string[] rest = args.Skip(1).ToArray();
        using var gui = new GuiClient(port);

        if (sub == "launch")
        {
            string? file = GetPositionalOrOpt(rest, "--file");
            bool autoPlay = HasFlag(rest, "--autoplay");
            bool ok = await gui.EnsureGuiRunningAsync(file, autoPlay);
            if (!ok) return Fail("启动桌面阅读器超时", true);
            var (_, st) = await gui.GetAsync("/api/status");
            Console.WriteLine(st);
            return 0;
        }

        if (sub == "open")
        {
            string? file = GetPositionalOrOpt(rest, "--file");
            if (string.IsNullOrWhiteSpace(file)) return Fail("请提供文件路径：readread-cli gui open <file>", true);
            if (!await gui.EnsureGuiRunningAsync()) return Fail("无法启动桌面阅读器", true);
            var (code, body) = await gui.PostAsync("/api/open", new
            {
                path = Path.GetFullPath(file),
                autoPlay = !HasFlag(rest, "--no-autoplay"),
                sentenceIndex = GetIntOpt(rest, "--sentence"),
                voice = GetOpt(rest, "--voice"),
                speed = GetDoubleOpt(rest, "--speed"),
                volume = GetIntOpt(rest, "--volume")
            });
            Console.WriteLine(body);
            return code is >= 200 and < 300 ? 0 : 1;
        }

        if (sub == "speak")
        {
            string? text = HasFlag(rest, "--stdin") ? await Console.In.ReadToEndAsync() : GetOpt(rest, "--text");
            if (string.IsNullOrWhiteSpace(text)) return Fail("请提供文本：readread-cli gui speak --text \"...\" 或 --stdin", true);
            if (!await gui.EnsureGuiRunningAsync()) return Fail("无法启动桌面阅读器", true);
            var (code, body) = await gui.PostAsync("/api/speak", new
            {
                text,
                title = GetOpt(rest, "--title") ?? "AI 实时播报",
                voice = GetOpt(rest, "--voice"),
                speed = GetDoubleOpt(rest, "--speed"),
                volume = GetIntOpt(rest, "--volume"),
                autoPlay = !HasFlag(rest, "--no-autoplay")
            });
            Console.WriteLine(body);
            return code is >= 200 and < 300 ? 0 : 1;
        }

        if (!await gui.IsRunningAsync())
            return Fail($"桌面阅读器未运行（127.0.0.1:{port} 未监听）。可先运行 readread-cli gui launch。", true);

        (int statusCode, string respBody) = sub switch
        {
            "status" => await gui.GetAsync("/api/status"),
            "voices" => await gui.GetAsync("/api/voices"),
            "play" => await gui.PostAsync("/api/play", new { sentenceIndex = GetIntOpt(rest, "--sentence") }),
            "pause" => await gui.PostAsync("/api/pause"),
            "resume" => await gui.PostAsync("/api/resume"),
            "toggle" => await gui.PostAsync("/api/toggle"),
            "stop" => await gui.PostAsync("/api/stop"),
            "next" => await gui.PostAsync("/api/next"),
            "prev" => await gui.PostAsync("/api/prev"),
            "config" => await gui.PostAsync("/api/config", new
            {
                voice = GetOpt(rest, "--voice"),
                speed = GetDoubleOpt(rest, "--speed"),
                volume = GetIntOpt(rest, "--volume")
            }),
            _ => (400, JsonSerializer.Serialize(new { ok = false, error = $"未知 gui 子命令：{sub}" }, JsonCompact))
        };

        Console.WriteLine(respBody);
        return statusCode is >= 200 and < 300 ? 0 : 1;
    }

    private static async Task<int> CmdMcpAsync(NaturalVoiceEngine engine, int guiPort)
    {
        var server = new McpServer(engine, guiPort);
        await server.RunAsync();
        return 0;
    }

    private static int CmdSchema()
    {
        var schema = new
        {
            app = "ReadRead",
            version = "1.0.0",
            offline = true,
            cliExecutable = "readread-cli.exe",
            guiExecutable = "ReadRead.exe",
            localHttpApi = "http://127.0.0.1:17865",
            mcpServer = new { transport = "stdio", command = "readread-cli.exe", args = new[] { "mcp" } },
            cliCommands = new object[]
            {
                new { name = "voices", usage = "readread-cli voices --json", description = "列出离线语音（晓晓/云希/系统语音）" },
                new { name = "extract", usage = "readread-cli extract <file> [--no-ocr] [--start N] [--max-sentences N] --json", description = "离线解析 PDF(含扫描OCR)/EPUB/DOCX/TXT/MD/HTML" },
                new { name = "speak", usage = "readread-cli speak (--text \"...\"|--stdin|--file <path>) [--voice embedded:Xiaoxiao] [--speed 1.0] [--volume 90] --json", description = "无界面直接离线朗读" },
                new { name = "export", usage = "readread-cli export (--text \"...\"|--stdin|--file <path>) --out <out.wav> [--voice ...] [--speed 1.0] --json", description = "离线导出 24kHz WAV 音频" },
                new { name = "gui", usage = "readread-cli gui <launch|status|open|speak|play|pause|resume|toggle|stop|next|prev|config>", description = "启动或遥控桌面阅读器窗口" },
                new { name = "mcp", usage = "readread-cli mcp", description = "作为标准 stdio MCP Server 运行" }
            }
        };
        Console.WriteLine(JsonSerializer.Serialize(schema, JsonPretty));
        return 0;
    }

    private static async Task<List<string>> ResolveInputSentencesAsync(string[] args, bool ocr, CancellationToken ct)
    {
        string? file = GetOpt(args, "--file");
        if (!string.IsNullOrWhiteSpace(file))
        {
            var doc = await DocumentLoader.LoadAsync(file, ocr, null, ct);
            return doc.Sentences.Select(s => s.Text).ToList();
        }

        string? text = HasFlag(args, "--stdin") ? await Console.In.ReadToEndAsync(ct) : GetOpt(args, "--text");
        if (!string.IsNullOrWhiteSpace(text))
            return SentenceSplitter.SplitToSentences(text);

        return new List<string>();
    }

    private static bool HasFlag(string[] args, string flag)
        => args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

    private static string? GetOpt(string[] args, string opt)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(opt, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static string? GetPositionalOrOpt(string[] args, string opt)
    {
        string? explicitOpt = GetOpt(args, opt);
        if (!string.IsNullOrWhiteSpace(explicitOpt)) return explicitOpt;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--"))
            {
                if (args[i] is "--file" or "--text" or "--out" or "--voice" or "--speed" or "--volume" or "--start" or "--max-sentences" or "--sentence" or "--title" or "--port")
                    i++;
                continue;
            }
            return args[i];
        }
        return null;
    }

    private static int? GetIntOpt(string[] args, string opt)
        => int.TryParse(GetOpt(args, opt), out int v) ? v : null;

    private static double? GetDoubleOpt(string[] args, string opt)
        => double.TryParse(GetOpt(args, opt), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : null;

    private static int Fail(string message, bool jsonMode)
    {
        if (jsonMode)
            Console.WriteLine(JsonSerializer.Serialize(new { ok = false, error = message }, JsonCompact));
        else
            Console.Error.WriteLine($"错误：{message}");
        return 1;
    }

    private static void PrintHelp()
    {
        Console.WriteLine(@"ReadRead CLI / MCP 工具 (readread-cli.exe) - 完全本地离线中文阅读与语音引擎

无头命令（AI / 脚本直接调用，加 --json 输出结构化结果）：
  readread-cli voices [--json]                                  列出可用本地离线语音
  readread-cli extract <file> [--no-ocr] [--max-sentences N] [--json]
                                                       离线提取 PDF(含扫描OCR)/EPUB/DOCX/TXT/MD 文本
  readread-cli speak (--text ""..."" | --stdin | --file <path>) [--voice 晓晓] [--speed 1.0] [--volume 90]
                                                       直接离线朗读
  readread-cli export (--text ""..."" | --stdin | --file <path>) --out <out.wav> [--voice 晓晓] [--speed 1.0]
                                                       离线导出 WAV 音频文件
  readread-cli schema                                           输出面向 AI 的 JSON 能力描述

遥控桌面窗口（自动通过 127.0.0.1:17865 本地接口交互）：
  readread-cli gui launch [file] [--autoplay]                   启动桌面窗口
  readread-cli gui open <file> [--sentence N] [--voice ...]     在窗口打开文档并朗读
  readread-cli gui speak --text ""..."" [--voice ...]             在窗口直接朗读 AI 文本（可随时暂停）
  readread-cli gui status | play | pause | resume | stop | next | prev
  readread-cli gui config [--voice ...] [--speed 1.2] [--volume 85]

MCP Server 模式（标准 JSON-RPC 2.0 over stdio）：
  readread-cli mcp                                              供 Claude / Cindy / Cursor 等直接接入");
    }
}

# ReadRead — AI 直接调用说明

**简体中文** | [English](AI_USAGE.en.md)

本目录同时提供 **桌面阅读器 (`ReadRead.exe`)** 与 **AI/命令行/MCP 入口 (`readread-cli.exe`)**，完全本地离线运行，无需联网、无需管理员权限。

---

## 方式一：命令行直接调用 (`readread-cli.exe`，全命令支持 `--json`)

```bash
# 1. 自省全部能力与参数 Schema
D:\Software\ReadRead\readread-cli.exe schema

# 2. 列出可用本地离线语音（晓晓、云希、系统语音）
D:\Software\ReadRead\readread-cli.exe voices --json

# 3. 离线解析任意中文 PDF（含扫描版自动本地 OCR）/ EPUB / DOCX / TXT / MD
D:\Software\ReadRead\readread-cli.exe extract "D:\docs\book.pdf" --max-sentences 50 --json

# 4. 直接离线朗读一段文本（也支持 --stdin / --file）
D:\Software\ReadRead\readread-cli.exe speak --text "你好，我是 ReadRead 本地离线语音。" --voice embedded:Xiaoxiao --speed 1.1 --json

# 5. 离线导出为 WAV 音频文件
D:\Software\ReadRead\readread-cli.exe export --file "D:\docs\book.pdf" --out "D:\out\book.wav" --voice embedded:Yunxi --json
```

---

## 方式二：遥控桌面阅读器窗口 (`readread-cli.exe gui ...` 或 HTTP `127.0.0.1:17865`)

当 `ReadRead.exe` 运行时，自动在仅本机回环地址 **`http://127.0.0.1:17865`** 提供 JSON HTTP API，也可直接用 `readread-cli.exe gui` 遥控（未开窗口时 `open` / `speak` / `launch` 会自动启动窗口）：

```bash
# 打开文档并自动开始朗读（用户可随时在界面暂停）
D:\Software\ReadRead\readread-cli.exe gui open "D:\docs\book.pdf" --voice embedded:Xiaoxiao --speed 1.0

# 直接让窗口朗读一段 AI 生成的文本
D:\Software\ReadRead\readread-cli.exe gui speak --text "这是 AI 发来的实时播报内容。" --title "AI 播报"

# 实时播控与查询
D:\Software\ReadRead\readread-cli.exe gui status
D:\Software\ReadRead\readread-cli.exe gui pause
D:\Software\ReadRead\readread-cli.exe gui resume
D:\Software\ReadRead\readread-cli.exe gui next
D:\Software\ReadRead\readread-cli.exe gui prev
D:\Software\ReadRead\readread-cli.exe gui stop
D:\Software\ReadRead\readread-cli.exe gui config --voice embedded:Yunxi --speed 1.2 --volume 85
```

HTTP 端点清单（均返回 UTF-8 JSON）：
- `GET  /api/health`、`GET  /api/status`、`GET  /api/voices`
- `POST /api/open` `{"path":"...", "autoPlay":true, "sentenceIndex":0, "ocr":true}`
- `POST /api/speak` `{"text":"...", "title":"AI 播报", "voice":"embedded:Xiaoxiao", "speed":1.0, "volume":90}`
- `POST /api/play`、`POST /api/pause`、`POST /api/resume`、`POST /api/toggle`、`POST /api/stop`、`POST /api/next`、`POST /api/prev`
- `POST /api/config` `{"voice":"...", "speed":1.2, "volume":85}`

---

## 方式三：作为标准 MCP Server 接入 (`readread-cli.exe mcp`)

配置参考同目录 [mcp-config-example.json](mcp-config-example.json)：

```json
{
  "mcpServers": {
    "readread": {
      "command": "D:\\Software\\ReadRead\\readread-cli.exe",
      "args": ["mcp"]
    }
  }
}
```

提供的 6 个 MCP 工具：
1. `list_voices` — 列出离线可用语音
2. `extract_document` — 离线提取任意中文 PDF（含扫描版 OCR）/ EPUB / DOCX / TXT / MD
3. `speak_text` — 本地离线朗读文本（支持 `gui` 可暂停模式或 `headless` 无界面模式）
4. `open_in_reader` — 在桌面窗口打开文档并可选开读
5. `control_reader` — 暂停 / 继续 / 停止 / 上下句 / 切音色调速 / 查状态
6. `export_audio` — 离线导出本地 WAV 音频

# ReadRead — AI Integration Guide

[简体中文](AI_USAGE.md) | **English**

ReadRead ships both a desktop reader (`ReadRead.exe`) and a dedicated headless CLI / remote-control / MCP binary (`readread-cli.exe`). Everything runs 100% locally and offline with no admin privileges required.

---

## 1. Headless CLI (`readread-cli.exe`, supports `--json`)

```bash
# Discover all commands, HTTP endpoints, and MCP schema
D:\Software\ReadRead\readread-cli.exe schema

# List available local offline voices
D:\Software\ReadRead\readread-cli.exe voices --json

# Extract structured chapters & sentences offline (supports scanned PDF via Windows OCR)
D:\Software\ReadRead\readread-cli.exe extract "D:\docs\book.pdf" --max-sentences 50 --json

# Speak text directly without opening a window (also supports --stdin and --file)
D:\Software\ReadRead\readread-cli.exe speak --text "Hello from ReadRead." --voice embedded:Xiaoxiao --speed 1.1 --json

# Export text or a document to a 24kHz WAV file offline
D:\Software\ReadRead\readread-cli.exe export --file "D:\docs\book.pdf" --out "D:\out\book.wav" --voice embedded:Yunxi --json
```

---

## 2. Desktop Window Remote Control (`readread-cli.exe gui` or `http://127.0.0.1:17865`)

Whenever `ReadRead.exe` is running, it exposes a loopback-only JSON HTTP API on **`http://127.0.0.1:17865`**. You can also drive it via `readread-cli.exe gui` (automatically launches the window on `open` / `speak` / `launch`):

```bash
D:\Software\ReadRead\readread-cli.exe gui open "D:\docs\book.pdf" --voice embedded:Xiaoxiao --speed 1.0
D:\Software\ReadRead\readread-cli.exe gui speak --text "Live announcement from AI." --title "AI Speech"
D:\Software\ReadRead\readread-cli.exe gui status
D:\Software\ReadRead\readread-cli.exe gui pause
D:\Software\ReadRead\readread-cli.exe gui resume
D:\Software\ReadRead\readread-cli.exe gui next
D:\Software\ReadRead\readread-cli.exe gui prev
D:\Software\ReadRead\readread-cli.exe gui stop
D:\Software\ReadRead\readread-cli.exe gui config --voice embedded:Yunxi --speed 1.2 --volume 85
```

HTTP Endpoints (all return UTF-8 JSON):
- `GET  /api/health`, `GET /api/status`, `GET /api/voices`
- `POST /api/open` `{"path":"...", "autoPlay":true, "sentenceIndex":0, "ocr":true}`
- `POST /api/speak` `{"text":"...", "title":"AI Speech", "voice":"embedded:Xiaoxiao", "speed":1.0, "volume":90}`
- `POST /api/play`, `POST /api/pause`, `POST /api/resume`, `POST /api/toggle`, `POST /api/stop`, `POST /api/next`, `POST /api/prev`
- `POST /api/config` `{"voice":"...", "speed":1.2, "volume":85}`

---

## 3. MCP Server (`readread-cli.exe mcp`, JSON-RPC 2.0 over stdio)

See [mcp-config-example.json](mcp-config-example.json):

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

Exposed tools:
1. `list_voices` — List offline neural & SAPI5 voices
2. `extract_document` — Extract text & sentences offline from PDF (with OCR), EPUB, DOCX, TXT, MD, HTML
3. `speak_text` — Speak arbitrary text offline (`mode: "gui"` or `"headless"`)
4. `open_in_reader` — Open a local document in the GUI window and optionally start playback
5. `control_reader` — Query status or run `play` / `pause` / `resume` / `toggle` / `stop` / `next` / `prev` / `config`
6. `export_audio` — Synthesize text or a document offline to a WAV file

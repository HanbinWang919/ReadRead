<p align="center">
  <img src="src/ReadRead/Assets/logo.png" width="108" alt="ReadRead Logo" />
</p>

<h1 align="center">ReadRead</h1>

<p align="center">
  <a href="README.md">简体中文</a> | <b>English</b>
</p>

<p align="center">
  A lightweight, 100% offline Windows multi-format TTS document reader with built-in scanned-PDF offline OCR and first-class AI integration (CLI / Local HTTP API / MCP Server).
</p>

<p align="center">
  <b>Windows 10 (1809+) &amp; Windows 11 · Portable · No Admin Required · Zero Cloud Calls</b>
</p>

---

## Features

- **Multi-Format Local Parsing**
  - **PDF**: Smart CJK line-break merging for text-based PDFs; automatic **Windows native offline OCR** fallback for scanned/image-only PDF pages.
  - **EPUB / DOCX / TXT / Markdown / HTML / SRT / LOG**: Automatic UTF-8 / UTF-16 / GBK (GB18030) encoding detection and automatic chapter outline extraction.
- **High-Quality Offline Neural Voices (Low Memory)**
  - In-process, registration-free COM loader for Microsoft's offline neural voices (**Xiaoxiao** &amp; **Yunxi**, or any unpacked Narrator MSIX voice pack) — no registry edits, no admin rights required. Also supports any installed Windows SAPI5 voices.
  - Virtualized sentence list + single-sentence lookahead synthesis for gapless playback with minimal RAM usage.
- **Smooth Playback & Reading Controls**
  - Instant in-place **Pause / Resume** (`Space`), Stop, Previous/Next sentence (`←` / `→`), Previous/Next chapter or page, double-click any sentence to play immediately, `0.5x–2.5x` speed, volume, sleep timer, light/dark themes, and automatic reading-progress persistence.
- **Built for AI Agents** (see [AI_USAGE.en.md](AI_USAGE.en.md))
  - **Headless CLI** (`readread-cli.exe`): Structured `--json` output across all commands for offline document extraction, direct speech, and WAV audio export.
  - **Local Loopback HTTP API** (`127.0.0.1:17865`): Remote-control the desktop reader window (open docs, speak arbitrary AI text, pause/resume, adjust voice/speed/volume).
  - **Native MCP Server** (`readread-cli.exe mcp`): Zero-dependency JSON-RPC 2.0 over stdio, ready to plug into Claude Desktop, Cursor, Cindy, Antigravity, or any MCP-compatible host.

---

## Quick Start (Windows 10 / 11)

1. Download `ReadRead-v1.0.0-win-x64.zip` from the **Releases** page and extract it to an **ASCII-only path** (e.g. `D:\Software\ReadRead`).
2. *(Recommended)* Run `scripts/setup-voices.ps1` (or double-click `一键下载离线晓晓云希语音.bat`) to fetch and unpack Microsoft's offline neural voices (**Xiaoxiao** &amp; **Yunxi**). Without this step, ReadRead still works immediately using your built-in Windows SAPI5 voices.
3. Launch **`ReadRead.exe`** and drag-and-drop any PDF, EPUB, DOCX, TXT, or Markdown file into the window.

> **Note**: Keep the installation folder path strictly ASCII (no non-ASCII characters), as Microsoft's embedded speech runtime requires ASCII model paths.

---

## AI Integration

### 1. MCP Server (Recommended)

Add this entry to your MCP client configuration (see [mcp-config-example.json](mcp-config-example.json)):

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

Exposed MCP tools: `list_voices`, `extract_document`, `speak_text`, `open_in_reader`, `control_reader`, `export_audio`.

### 2. CLI / Script Usage

```bash
# Inspect all capabilities and schemas
readread-cli.exe schema

# Extract text & sentences offline from any PDF (including scanned OCR), EPUB, DOCX, TXT, or MD
readread-cli.exe extract "D:\docs\paper.pdf" --max-sentences 50 --json

# Speak text via the desktop reader window (user can pause anytime)
readread-cli.exe gui speak --text "Hello from ReadRead offline voice engine." --voice embedded:Xiaoxiao
readread-cli.exe gui pause
readread-cli.exe gui resume

# Export a document or text to a 24kHz WAV file offline
readread-cli.exe export --file "D:\docs\book.epub" --out "D:\out\book.wav" --json
```

Full AI reference: [AI_USAGE.en.md](AI_USAGE.en.md).

---

## Build from Source

Requires [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (or .NET 9 SDK) on Windows:

```powershell
# Optional: download offline neural voice components
powershell -ExecutionPolicy Bypass -File .\scripts\setup-voices.ps1

# Publish desktop GUI (self-contained single file)
dotnet publish .\src\ReadRead\ReadRead.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\dist

# Publish CLI & MCP server (self-contained single file)
dotnet publish .\src\ReadRead.Cli\ReadRead.Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\dist
```

---

## Acknowledgements & License

- Offline neural voice bridging builds upon [NaturalVoiceSAPIAdapter](https://github.com/gexgd0419/NaturalVoiceSAPIAdapter). Voice packs are downloaded locally on demand by user-run scripts and are not bundled in this repository.
- Powered by [PdfPig](https://github.com/UglyToad/PdfPig), [VersOne.Epub](https://github.com/vers-one/EpubReader), [NAudio](https://github.com/naudio/NAudio), and Windows native offline OCR APIs.
- Released under the [MIT License](LICENSE).

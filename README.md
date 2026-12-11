<p align="center">
  <img src="src/ReadRead/Assets/logo.png" width="108" alt="ReadRead Logo" />
</p>

<h1 align="center">ReadRead</h1>

<p align="center">
  <b>简体中文</b> | <a href="README.en.md">English</a>
</p>

<p align="center">
  完全本地离线、低内存占用的 Windows 多格式中文语音阅读器，原生支持扫描版 PDF 离线 OCR 与 AI 直接调用（CLI / HTTP / MCP）。
</p>

<p align="center">
  <b>支持 Windows 10 (1809+) / Windows 11 · 免安装 · 免管理员 · 零联网</b>
</p>

---

## 核心特性

- **全格式本地解析**
  - **PDF**：文字版自动合并中文硬断行；遇到**纯图片扫描版 PDF** 自动调用 Windows 原生离线中文 OCR 识别文字。
  - **EPUB / DOCX / TXT / Markdown / HTML / SRT / LOG**：自动识别 UTF-8 / UTF-16 / GBK (GB18030) 中文编码不乱码，长文本自动识别章节目录。
- **完全离线高质量中文自然语音（低内存）**
  - 进程内免注册 COM 加载微软官方离线神经语音（**晓晓 · 女声** / **云希 · 男声**），无需改系统注册表、无需管理员权限；同时自动兼容本机 SAPI5 语音。
  - 虚拟化长文列表 + 单句预合成缓冲，句间零停顿且内存占用低。
- **丝滑播控体验**
  - 毫秒级原地**暂停 / 继续**（`Space`）、停止、上下句（`←` / `→`）、上下章/页、双击任意句即读、语速 `0.5x–2.5x`、音量、定时关闭、浅色护眼 / 深色模式、自动保存阅读进度。
- **原生为 AI 调用设计**（详见 [AI_USAGE.md](AI_USAGE.md)）
  - **无头 CLI**（`readread-cli.exe`）：全命令支持 `--json`，支持离线解析文档、直读文本、导出 WAV 音频。
  - **本机 HTTP 控制接口**（`127.0.0.1:17865`）：AI 可随时打开文档、播报文本、暂停/继续、调速切音色。
  - **标准 MCP Server**（`readread-cli.exe mcp`）：零依赖 JSON-RPC 2.0 over stdio，直接接入 Claude / Cursor / Cindy / Antigravity 等 MCP 客户端。

---

## 快速开始（Windows 10 / 11）

1. 前往本仓库 **Releases** 页面下载 `ReadRead-v1.0.0-win-x64.zip`，解压到**纯英文路径**（例如 `D:\Software\ReadRead`）。
2. *(推荐)* 双击运行 **`一键下载离线晓晓云希语音.bat`**，自动获取并配置离线微软自然中文语音（晓晓、云希）；不执行也可直接使用 Windows 系统自带语音。
3. 双击 **`ReadRead.exe`**，直接把 PDF / EPUB / DOCX / TXT / MD 拖进窗口即可听读。

> **注意**：存放路径请保持**纯英文**（不含中文字符），否则微软离线神经语音引擎可能无法加载模型文件。

---

## AI 快速接入

### 1. MCP Server（推荐）

将以下配置添加到你的 MCP 客户端（见 [mcp-config-example.json](mcp-config-example.json)）：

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

开箱暴露 6 个工具：`list_voices`、`extract_document`、`speak_text`、`open_in_reader`、`control_reader`、`export_audio`。

### 2. 命令行 / 脚本调用

```bash
# 查看能力 Schema
readread-cli.exe schema

# 离线提取任意中文 PDF（含扫描版 OCR）
readread-cli.exe extract "D:\docs\paper.pdf" --max-sentences 50 --json

# 离线直读或遥控桌面窗口
readread-cli.exe gui speak --text "你好，我是 ReadRead 本地离线语音。" --voice embedded:Xiaoxiao
readread-cli.exe gui pause
readread-cli.exe gui resume

# 离线导出 WAV 音频
readread-cli.exe export --file "D:\docs\book.epub" --out "D:\out\book.wav" --json
```

完整文档见 [AI_USAGE.md](AI_USAGE.md)。

---

## 从源码构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（或 .NET 9 SDK），在 Windows 上运行：

```powershell
# 下载离线语音组件（可选）
powershell -ExecutionPolicy Bypass -File .\scripts\setup-voices.ps1

# 发布桌面主程序
dotnet publish .\src\ReadRead\ReadRead.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\dist

# 发布 CLI / MCP 工具
dotnet publish .\src\ReadRead.Cli\ReadRead.Cli.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o .\dist
```

---

## 致谢与声明

- 离线神经语音适配基于开源项目 [NaturalVoiceSAPIAdapter](https://github.com/gexgd0419/NaturalVoiceSAPIAdapter)；语音包文件由脚本直接从公开社区镜像按需下载至用户本地，不包含在本仓库源码中。
- 文档解析与音频播放使用 [PdfPig](https://github.com/UglyToad/PdfPig)、[VersOne.Epub](https://github.com/vers-one/EpubReader)、[NAudio](https://github.com/naudio/NAudio) 与 Windows 原生离线 OCR API。
- 本项目代码以 [MIT License](LICENSE) 开源。

using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ReadRead.Models;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using VersOne.Epub;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;
using PdfDocumentPig = UglyToad.PdfPig.PdfDocument;
using WinPdfDocument = Windows.Data.Pdf.PdfDocument;

namespace ReadRead.Services;

public sealed record LoadProgress(int Current, int Total, string Message);

public static partial class DocumentLoader
{
    static DocumentLoader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static string SupportedExtensionsFilter =>
        "支持的文档 (*.pdf;*.epub;*.docx;*.txt;*.md;*.html;*.htm;*.srt;*.log)|*.pdf;*.epub;*.docx;*.txt;*.md;*.markdown;*.html;*.htm;*.srt;*.log;*.csv|" +
        "PDF 文档 (*.pdf)|*.pdf|" +
        "EPUB 电子书 (*.epub)|*.epub|" +
        "Word 文档 (*.docx)|*.docx|" +
        "纯文本 / Markdown (*.txt;*.md)|*.txt;*.md;*.markdown|" +
        "所有文件 (*.*)|*.*";

    public static async Task<ParsedDocument> LoadAsync(
        string filePath,
        bool autoOcrScannedPdf,
        IProgress<LoadProgress>? progress,
        CancellationToken ct)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("找不到文件", filePath);

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => await LoadPdfAsync(filePath, autoOcrScannedPdf, progress, ct),
            ".epub" => await Task.Run(() => LoadEpub(filePath, progress, ct), ct),
            ".docx" => await Task.Run(() => LoadDocx(filePath, progress, ct), ct),
            ".html" or ".htm" => await Task.Run(() => LoadHtmlFile(filePath, progress, ct), ct),
            ".md" or ".markdown" => await Task.Run(() => LoadMarkdownFile(filePath, progress, ct), ct),
            _ => await Task.Run(() => LoadPlainTextFile(filePath, progress, ct), ct)
        };
    }

    private static async Task<ParsedDocument> LoadPdfAsync(
        string filePath,
        bool autoOcrScannedPdf,
        IProgress<LoadProgress>? progress,
        CancellationToken ct)
    {
        var sections = new List<DocumentSection>();
        var sentences = new List<ReaderSentence>();
        int ocrPages = 0;
        int emptyScannedPages = 0;

        WinPdfDocument? winPdf = null;
        OcrEngine? ocrEngine = null;
        bool ocrInitTried = false;

        using var pdf = PdfDocumentPig.Open(filePath);
        int totalPages = pdf.NumberOfPages;

        for (int pageNum = 1; pageNum <= totalPages; pageNum++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new LoadProgress(pageNum, totalPages, $"正在解析 PDF 第 {pageNum} / {totalPages} 页..."));

            var page = pdf.GetPage(pageNum);
            string rawText = "";
            try
            {
                rawText = ContentOrderTextExtractor.GetText(page) ?? "";
            }
            catch
            {
                try { rawText = page.Text ?? ""; } catch { rawText = ""; }
            }

            bool usedOcr = false;
            int meaningful = SentenceSplitter.CountMeaningfulChars(rawText);

            // 检测到扫描页（无文字层或几乎无文字），按需启用 Windows 原生离线中文 OCR
            if (meaningful < 15)
            {
                if (autoOcrScannedPdf)
                {
                    if (!ocrInitTried)
                    {
                        ocrInitTried = true;
                        ocrEngine = CreateBestChineseOcrEngine();
                        if (ocrEngine != null)
                        {
                            try
                            {
                                var storageFile = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(filePath));
                                winPdf = await WinPdfDocument.LoadFromFileAsync(storageFile);
                            }
                            catch
                            {
                                winPdf = null;
                            }
                        }
                    }

                    if (winPdf != null && ocrEngine != null && pageNum - 1 < winPdf.PageCount)
                    {
                        progress?.Report(new LoadProgress(pageNum, totalPages, $"第 {pageNum}/{totalPages} 页为扫描图片，本地离线 OCR 识别中..."));
                        string ocrText = await RecognizePdfPageWithWinOcrAsync(winPdf, (uint)(pageNum - 1), ocrEngine, ct);
                        if (SentenceSplitter.CountMeaningfulChars(ocrText) > meaningful)
                        {
                            rawText = ocrText;
                            usedOcr = true;
                            ocrPages++;
                        }
                        else
                        {
                            emptyScannedPages++;
                        }
                    }
                    else
                    {
                        emptyScannedPages++;
                    }
                }
                else
                {
                    emptyScannedPages++;
                }
            }

            string normalized = SentenceSplitter.NormalizePdfPageText(rawText);
            var pageSentences = SentenceSplitter.SplitToSentences(normalized);
            if (pageSentences.Count == 0) continue;

            int sectionIdx = sections.Count;
            string title = $"第 {pageNum} 页";
            int firstSentIdx = sentences.Count;

            sections.Add(new DocumentSection
            {
                Index = sectionIdx,
                Title = title,
                FirstSentenceIndex = firstSentIdx,
                SentenceCount = pageSentences.Count,
                IsOcrRecognized = usedOcr
            });

            for (int i = 0; i < pageSentences.Count; i++)
            {
                sentences.Add(new ReaderSentence
                {
                    Index = sentences.Count,
                    SectionIndex = sectionIdx,
                    SectionTitle = title,
                    Text = pageSentences[i],
                    IsFirstInSection = i == 0
                });
            }
        }

        return new ParsedDocument
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            Format = "PDF",
            Sections = sections,
            Sentences = sentences,
            OcrPageCount = ocrPages,
            EmptyScannedPageCount = emptyScannedPages
        };
    }

    private static OcrEngine? CreateBestChineseOcrEngine()
    {
        try
        {
            var langs = OcrEngine.AvailableRecognizerLanguages;
            var zhHans = langs.FirstOrDefault(l => l.LanguageTag.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase))
                      ?? langs.FirstOrDefault(l => l.LanguageTag.StartsWith("zh", StringComparison.OrdinalIgnoreCase));
            if (zhHans != null)
                return OcrEngine.TryCreateFromLanguage(zhHans);

            return OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string> RecognizePdfPageWithWinOcrAsync(
        WinPdfDocument winPdf,
        uint zeroBasedPageIndex,
        OcrEngine ocrEngine,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var pdfPage = winPdf.GetPage(zeroBasedPageIndex);
            using var memStream = new InMemoryRandomAccessStream();

            var renderOptions = new PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Clamp(pdfPage.Size.Width * 2.0, 900, 2000)
            };
            await pdfPage.RenderToStreamAsync(memStream, renderOptions);
            memStream.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(memStream);
            using var softwareBitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            var ocrResult = await ocrEngine.RecognizeAsync(softwareBitmap);

            var sb = new StringBuilder();
            foreach (var line in ocrResult.Lines)
            {
                string lineText = CleanWinOcrChineseSpaces(line.Text);
                if (!string.IsNullOrWhiteSpace(lineText))
                    sb.AppendLine(lineText);
            }
            return sb.ToString();
        }
        catch
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Windows OCR 识别中文时会在汉字与标点之间插入多余空格，这里将其合并回正常中文排版。
    /// </summary>
    private static string CleanWinOcrChineseSpaces(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        // 连续替换：汉字/中文标点两侧的空格去除，保留纯英文词间空格
        return CjkSpaceRegex().Replace(text, "").Trim();
    }

    private static ParsedDocument LoadEpub(string filePath, IProgress<LoadProgress>? progress, CancellationToken ct)
    {
        var book = EpubReader.ReadBook(filePath);
        var sections = new List<DocumentSection>();
        var sentences = new List<ReaderSentence>();

        var navTitles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void CollectNav(IEnumerable<EpubNavigationItem>? items)
        {
            if (items == null) return;
            foreach (var item in items)
            {
                string? linkFile = item.Link?.ContentFilePath;
                if (!string.IsNullOrWhiteSpace(linkFile) && !string.IsNullOrWhiteSpace(item.Title))
                    navTitles.TryAdd(Path.GetFileName(linkFile), item.Title.Trim());
                CollectNav(item.NestedItems);
            }
        }
        CollectNav(book.Navigation);

        var readingOrder = book.ReadingOrder;
        int total = readingOrder.Count;
        for (int idx = 0; idx < total; idx++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new LoadProgress(idx + 1, total, $"正在解析 EPUB 章节 {idx + 1} / {total}..."));

            var contentFile = readingOrder[idx];
            string plain = StripHtmlToParagraphs(contentFile.Content);
            var chapterSentences = SentenceSplitter.SplitToSentences(plain);
            if (chapterSentences.Count == 0) continue;

            string fileNameKey = Path.GetFileName(contentFile.FilePath ?? "");
            string title = navTitles.TryGetValue(fileNameKey, out var navTitle)
                ? navTitle
                : (chapterSentences[0].Length <= 30 ? chapterSentences[0] : $"第 {sections.Count + 1} 节");

            AddSection(sections, sentences, title, chapterSentences);
        }

        return new ParsedDocument
        {
            FilePath = filePath,
            FileName = string.IsNullOrWhiteSpace(book.Title) ? Path.GetFileName(filePath) : book.Title.Trim(),
            Format = "EPUB",
            Sections = sections,
            Sentences = sentences
        };
    }

    private static ParsedDocument LoadDocx(string filePath, IProgress<LoadProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new LoadProgress(1, 2, "正在解析 DOCX 文档..."));
        var paragraphs = new List<(string Text, bool IsHeading)>();

        using (var zip = ZipFile.OpenRead(filePath))
        {
            var entry = zip.GetEntry("word/document.xml")
                ?? throw new InvalidDataException("无效的 DOCX 文件（缺少 word/document.xml）");

            using var stream = entry.Open();
            var xdoc = XDocument.Load(stream);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

            foreach (var p in xdoc.Descendants(w + "p"))
            {
                ct.ThrowIfCancellationRequested();
                var sb = new StringBuilder();
                foreach (var node in p.Descendants())
                {
                    if (node.Name == w + "t") sb.Append(node.Value);
                    else if (node.Name == w + "tab") sb.Append(' ');
                    else if (node.Name == w + "br") sb.Append('\n');
                }

                string txt = sb.ToString().Trim();
                if (txt.Length == 0) continue;

                string? style = p.Element(w + "pPr")?.Element(w + "pStyle")?.Attribute(w + "val")?.Value;
                bool isHeading = style != null && (
                    style.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) ||
                    style.StartsWith("Title", StringComparison.OrdinalIgnoreCase) ||
                    style.Contains("标题", StringComparison.OrdinalIgnoreCase) ||
                    style is "1" or "2" or "3");

                paragraphs.Add((txt, isHeading));
            }
        }

        progress?.Report(new LoadProgress(2, 2, "正在整理段落与分句..."));

        var sections = new List<DocumentSection>();
        var sentences = new List<ReaderSentence>();
        var currentBuffer = new List<string>();
        string currentTitle = "正文";

        void Flush()
        {
            if (currentBuffer.Count == 0) return;
            var sents = SentenceSplitter.SplitToSentences(string.Join("\n", currentBuffer));
            if (sents.Count > 0) AddSection(sections, sentences, currentTitle, sents);
            currentBuffer.Clear();
        }

        foreach (var (text, isHeading) in paragraphs)
        {
            if (isHeading && text.Length <= 50)
            {
                Flush();
                currentTitle = text;
                currentBuffer.Add(text);
            }
            else
            {
                currentBuffer.Add(text);
            }
        }
        Flush();

        return new ParsedDocument
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            Format = "DOCX",
            Sections = sections,
            Sentences = sentences
        };
    }

    private static ParsedDocument LoadHtmlFile(string filePath, IProgress<LoadProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new LoadProgress(1, 2, "正在读取 HTML 文件..."));
        string raw = ReadTextWithAutoEncoding(filePath);
        string plain = StripHtmlToParagraphs(raw);
        var sents = SentenceSplitter.SplitToSentences(plain);

        var sections = new List<DocumentSection>();
        var sentences = new List<ReaderSentence>();
        if (sents.Count > 0)
            AddSection(sections, sentences, Path.GetFileNameWithoutExtension(filePath), sents);

        return new ParsedDocument
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            Format = "HTML",
            Sections = sections,
            Sentences = sentences
        };
    }

    private static ParsedDocument LoadMarkdownFile(string filePath, IProgress<LoadProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new LoadProgress(1, 2, "正在读取 Markdown 文件..."));
        string raw = ReadTextWithAutoEncoding(filePath);
        var lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        var sections = new List<DocumentSection>();
        var sentences = new List<ReaderSentence>();
        var currentBuffer = new List<string>();
        string currentTitle = "导语";
        bool inCodeBlock = false;

        void Flush()
        {
            if (currentBuffer.Count == 0) return;
            var sents = SentenceSplitter.SplitToSentences(string.Join("\n", currentBuffer));
            if (sents.Count > 0) AddSection(sections, sentences, currentTitle, sents);
            currentBuffer.Clear();
        }

        foreach (var rawLine in lines)
        {
            ct.ThrowIfCancellationRequested();
            string trimmed = rawLine.Trim();
            if (trimmed.StartsWith("```"))
            {
                inCodeBlock = !inCodeBlock;
                continue;
            }
            if (inCodeBlock) continue;

            var mdHeading = MdHeadingRegex().Match(trimmed);
            if (mdHeading.Success)
            {
                Flush();
                currentTitle = CleanMarkdownInline(mdHeading.Groups[1].Value);
                currentBuffer.Add(currentTitle);
                continue;
            }

            string cleaned = CleanMarkdownInline(trimmed);
            if (!string.IsNullOrWhiteSpace(cleaned))
                currentBuffer.Add(cleaned);
        }
        Flush();

        return new ParsedDocument
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            Format = "Markdown",
            Sections = sections,
            Sentences = sentences
        };
    }

    private static ParsedDocument LoadPlainTextFile(string filePath, IProgress<LoadProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new LoadProgress(1, 2, "正在检测编码并读取文本..."));
        string raw = ReadTextWithAutoEncoding(filePath);
        var lines = raw.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        var sections = new List<DocumentSection>();
        var sentences = new List<ReaderSentence>();
        var currentBuffer = new List<string>();
        string currentTitle = "正文";

        void Flush()
        {
            if (currentBuffer.Count == 0) return;
            var sents = SentenceSplitter.SplitToSentences(string.Join("\n", currentBuffer));
            if (sents.Count > 0) AddSection(sections, sentences, currentTitle, sents);
            currentBuffer.Clear();
        }

        progress?.Report(new LoadProgress(2, 2, "正在识别章节与分句..."));

        foreach (var rawLine in lines)
        {
            ct.ThrowIfCancellationRequested();
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0) continue;

            if (trimmed.Length <= 42 && TxtChapterRegex().IsMatch(trimmed))
            {
                Flush();
                currentTitle = trimmed;
                currentBuffer.Add(trimmed);
                continue;
            }

            currentBuffer.Add(trimmed);
            // 如果无章节标记且特别长，每 200 段切一个导航块方便跳转
            if (currentBuffer.Count >= 200)
            {
                Flush();
                currentTitle = $"第 {sections.Count + 1} 部分";
            }
        }
        Flush();

        return new ParsedDocument
        {
            FilePath = filePath,
            FileName = Path.GetFileName(filePath),
            Format = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant(),
            Sections = sections,
            Sentences = sentences
        };
    }

    private static void AddSection(
        List<DocumentSection> sections,
        List<ReaderSentence> sentences,
        string title,
        List<string> sectionSentences)
    {
        int sectionIdx = sections.Count;
        int firstIdx = sentences.Count;
        sections.Add(new DocumentSection
        {
            Index = sectionIdx,
            Title = title,
            FirstSentenceIndex = firstIdx,
            SentenceCount = sectionSentences.Count
        });

        for (int i = 0; i < sectionSentences.Count; i++)
        {
            sentences.Add(new ReaderSentence
            {
                Index = sentences.Count,
                SectionIndex = sectionIdx,
                SectionTitle = title,
                Text = sectionSentences[i],
                IsFirstInSection = i == 0
            });
        }
    }

    private static string ReadTextWithAutoEncoding(string filePath)
    {
        byte[] bytes = File.ReadAllBytes(filePath);
        if (bytes.Length == 0) return string.Empty;

        // BOM 检测
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        // 严格 UTF-8 校验，不合法则回退 GB18030 (兼容 GBK / GB2312)
        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding("GB18030").GetString(bytes);
        }
    }

    private static string StripHtmlToParagraphs(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return string.Empty;
        string s = ScriptStyleRegex().Replace(html, " ");
        s = BlockTagRegex().Replace(s, "\n");
        s = AnyHtmlTagRegex().Replace(s, "");
        s = WebUtility.HtmlDecode(s);
        return s;
    }

    private static string CleanMarkdownInline(string line)
    {
        string s = MdImageRegex().Replace(line, "$1");
        s = MdLinkRegex().Replace(s, "$1");
        s = MdPrefixRegex().Replace(s, "");
        s = s.Replace("**", "").Replace("__", "").Replace("~~", "").Replace("`", "");
        return s.Trim();
    }

    [GeneratedRegex(@"(?<=[\u4E00-\u9FFF\u3000-\u303F\uFF00-\uFFEF])\s+(?=[\u4E00-\u9FFF\u3000-\u303F\uFF00-\uFFEF])")]
    private static partial Regex CjkSpaceRegex();

    [GeneratedRegex(@"<(script|style|head)[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex(@"</?(p|div|br|li|tr|h[1-6]|blockquote|section|article)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockTagRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex AnyHtmlTagRegex();

    [GeneratedRegex(@"^#{1,6}\s+(.+)$")]
    private static partial Regex MdHeadingRegex();

    [GeneratedRegex(@"!\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MdImageRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex MdLinkRegex();

    [GeneratedRegex(@"^(\s*>\s*|\s*[-*+]\s+)")]
    private static partial Regex MdPrefixRegex();

    [GeneratedRegex(@"^(第[0-9一二三四五六七八九十百千万零两]+[章节回卷篇部].*|Chapter\s+\d+.*|序章.*|楔子.*|尾声.*|前言.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex TxtChapterRegex();
}

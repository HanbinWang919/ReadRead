using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ReadRead.Models;
using ReadRead.Services;
using Microsoft.Win32;

namespace ReadRead;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly NaturalVoiceEngine _voiceEngine = new();
    private readonly AudioPlayerService _player;
    private readonly LocalControlServer _controlServer;
    private readonly AppState _state;
    private readonly DispatcherTimer _statusTimer;

    private ParsedDocument? _currentDoc;
    private CancellationTokenSource? _loadCts;
    private int _highlightedIndex = -1;
    private bool _isUserDraggingProgress;
    private bool _isInitializing = true;
    private bool _suppressSectionSelection;
    private DateTime? _sleepDeadlineUtc;
    private double _readerFontSize = 17.0;

    public ObservableCollection<RecentBook> RecentBooks { get; } = new();

    public double ReaderFontSize
    {
        get => _readerFontSize;
        set
        {
            if (Math.Abs(_readerFontSize - value) < 0.01) return;
            _readerFontSize = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;

        _state = StateStore.Load();
        _player = new AudioPlayerService(_voiceEngine);
        _player.SentenceChanged += OnPlayerSentenceChanged;
        _player.StatusChanged += OnPlayerStatusChanged;
        _player.ErrorOccurred += OnPlayerError;

        _controlServer = new LocalControlServer(HandleApiRequestAsync);
        _controlServer.TryStart(App.ApiPort);

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _statusTimer.Tick += StatusTimer_Tick;
        _statusTimer.Start();

        InitializeUiFromState();
        _isInitializing = false;

        Loaded += async (_, _) =>
        {
            UpdateMemoryIndicator();
            if (!string.IsNullOrEmpty(App.StartupFilePath))
            {
                await OpenDocumentAsync(App.StartupFilePath, App.StartupSentenceIndex, App.StartupAutoPlay);
            }
        };
    }

    private void InitializeUiFromState()
    {
        ReaderFontSize = Math.Clamp(_state.FontSize, 13.0, 30.0);
        ChkAutoOcr.IsChecked = _state.AutoOcrScannedPdf;
        SldSpeed.Value = Math.Clamp(_state.SpeedMultiplier, 0.5, 2.5);
        TxtSpeed.Text = $"{SldSpeed.Value:0.0}x";
        SldVolume.Value = Math.Clamp(_state.Volume, 0, 100);
        TxtVolume.Text = $"{(int)SldVolume.Value}%";

        _player.SetSpeed(SldSpeed.Value);
        _player.SetVolume((int)SldVolume.Value);

        ApplyTheme(_state.IsDarkTheme);
        ApplySidebarVisibility(_state.ShowSidebar);

        var voices = _voiceEngine.DiscoverVoices();
        CmbVoice.ItemsSource = voices;

        if (voices.Count > 0)
        {
            var saved = voices.FirstOrDefault(v => v.Id == _state.SelectedVoiceId);
            var preferred = saved
                ?? voices.FirstOrDefault(v => v.EngineType == VoiceEngineType.EmbeddedNatural && v.Id.Contains("Xiaoxiao", StringComparison.OrdinalIgnoreCase))
                ?? voices.FirstOrDefault(v => v.EngineType == VoiceEngineType.EmbeddedNatural)
                ?? voices.FirstOrDefault(v => v.Locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                ?? voices[0];

            CmbVoice.SelectedItem = preferred;
            _player.SetVoice(preferred);
            _state.SelectedVoiceId = preferred.Id;
            TxtStatus.Text = $"就绪 · 当前离线语音：{preferred.DisplayName}";
        }
        else
        {
            TxtStatus.Text = "未检测到可用本地语音，请检查 voices 文件夹或系统语音设置。";
        }

        RefreshRecentBooksList();
        UpdateControlsEnabled(false);
    }

    private void RefreshRecentBooksList()
    {
        RecentBooks.Clear();
        foreach (var book in _state.RecentBooks)
            RecentBooks.Add(book);
        LstRecent.ItemsSource = RecentBooks;
    }

    private void ApplyTheme(bool dark)
    {
        _state.IsDarkTheme = dark;
        var res = Application.Current.Resources;
        if (dark)
        {
            res["BgWindow"] = new SolidColorBrush(Color.FromRgb(24, 26, 31));
            res["BgSurface"] = new SolidColorBrush(Color.FromRgb(32, 35, 42));
            res["BgSidebar"] = new SolidColorBrush(Color.FromRgb(28, 30, 36));
            res["BgReader"] = new SolidColorBrush(Color.FromRgb(22, 24, 28));
            res["BgHover"] = new SolidColorBrush(Color.FromRgb(42, 48, 60));
            res["BgPlaying"] = new SolidColorBrush(Color.FromRgb(30, 58, 95));
            res["BorderSubtle"] = new SolidColorBrush(Color.FromRgb(54, 59, 70));
            res["TextPrimary"] = new SolidColorBrush(Color.FromRgb(230, 234, 240));
            res["TextSecondary"] = new SolidColorBrush(Color.FromRgb(152, 162, 179));
            res["AccentBrush"] = new SolidColorBrush(Color.FromRgb(79, 148, 255));
            res["AccentHoverBrush"] = new SolidColorBrush(Color.FromRgb(59, 130, 246));
            BtnTheme.Content = "☀ 浅色";
        }
        else
        {
            res["BgWindow"] = new SolidColorBrush(Color.FromRgb(246, 247, 249));
            res["BgSurface"] = new SolidColorBrush(Color.FromRgb(255, 255, 255));
            res["BgSidebar"] = new SolidColorBrush(Color.FromRgb(240, 242, 245));
            res["BgReader"] = new SolidColorBrush(Color.FromRgb(250, 249, 245));
            res["BgHover"] = new SolidColorBrush(Color.FromRgb(234, 239, 247));
            res["BgPlaying"] = new SolidColorBrush(Color.FromRgb(227, 240, 255));
            res["BorderSubtle"] = new SolidColorBrush(Color.FromRgb(224, 228, 235));
            res["TextPrimary"] = new SolidColorBrush(Color.FromRgb(31, 36, 48));
            res["TextSecondary"] = new SolidColorBrush(Color.FromRgb(95, 107, 122));
            res["AccentBrush"] = new SolidColorBrush(Color.FromRgb(37, 99, 235));
            res["AccentHoverBrush"] = new SolidColorBrush(Color.FromRgb(29, 78, 216));
            BtnTheme.Content = "🌙 深色";
        }
    }

    private void ApplySidebarVisibility(bool show)
    {
        _state.ShowSidebar = show;
        SidebarColumn.Width = show ? new GridLength(260) : new GridLength(0);
        SidebarBorder.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateControlsEnabled(bool hasDoc)
    {
        BtnPlayPause.IsEnabled = hasDoc;
        BtnStop.IsEnabled = hasDoc;
        BtnPrev.IsEnabled = hasDoc;
        BtnNext.IsEnabled = hasDoc;
        BtnPrevSection.IsEnabled = hasDoc;
        BtnNextSection.IsEnabled = hasDoc;
        SldProgress.IsEnabled = hasDoc;
    }

    private async Task<bool> OpenDocumentAsync(string filePath, int? overrideSentenceIndex = null, bool autoPlay = false, bool? overrideOcr = null, bool silentOnError = false)
    {
        if (!File.Exists(filePath))
        {
            if (!silentOnError)
                MessageBox.Show($"文件不存在：\n{filePath}", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        _player.Stop();
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        LoadingOverlay.Visibility = Visibility.Visible;
        TxtLoadingTitle.Text = $"正在读取：{Path.GetFileName(filePath)}";
        TxtLoadingDetail.Text = "准备解析...";
        ProgLoading.Value = 0;

        var progress = new Progress<LoadProgress>(p =>
        {
            TxtLoadingDetail.Text = p.Message;
            ProgLoading.Value = p.Total > 0 ? p.Current * 100.0 / p.Total : 0;
        });

        try
        {
            bool useOcr = overrideOcr ?? _state.AutoOcrScannedPdf;
            var doc = await DocumentLoader.LoadAsync(filePath, useOcr, progress, ct);
            if (doc.Sentences.Count == 0)
            {
                if (!silentOnError)
                {
                    string hint = doc.EmptyScannedPageCount > 0
                        ? "该 PDF 为纯图片扫描版且未能识别出文字。请勾选“扫描PDF自动OCR”，并确认 Windows 已安装简体中文语言/OCR 组件。"
                        : "该文档中未提取到可朗读的文字内容。";
                    MessageBox.Show(hint, "未找到可朗读文字", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return false;
            }

            ApplyLoadedDocument(doc, overrideSentenceIndex ?? StateStore.GetSavedSentenceIndex(_state, filePath), recordRecent: true);
            if (autoPlay)
                _player.PlayFrom(_player.CurrentIndex);
            return true;
        }
        catch (OperationCanceledException)
        {
            TxtStatus.Text = "已取消文档加载";
            return false;
        }
        catch (Exception ex)
        {
            if (!silentOnError)
                MessageBox.Show($"打开文档失败：\n{ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            TxtStatus.Text = $"打开失败：{ex.Message}";
            return false;
        }
        finally
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
            UpdateMemoryIndicator();
        }
    }

    private void ApplyLoadedDocument(ParsedDocument doc, int startIndex, bool recordRecent)
    {
        _currentDoc = doc;
        _highlightedIndex = -1;

        EmptyPlaceholder.Visibility = Visibility.Collapsed;
        DocHeaderBar.Visibility = Visibility.Visible;
        TxtDocTitle.Text = doc.FileName;

        string ocrNote = doc.OcrPageCount > 0 ? $" · 本地OCR {doc.OcrPageCount} 页" : "";
        TxtDocMeta.Text = $"{doc.Format} · {doc.Sections.Count} 节/页 · 共 {doc.Sentences.Count} 句{ocrNote}";
        Title = $"{doc.FileName} - ReadRead";

        LstSections.ItemsSource = doc.Sections;
        LstSentences.ItemsSource = doc.Sentences;
        SidebarTabs.SelectedIndex = 0;

        SldProgress.Minimum = 0;
        SldProgress.Maximum = Math.Max(0, doc.Sentences.Count - 1);

        int safeIdx = Math.Clamp(startIndex, 0, doc.Sentences.Count - 1);
        _player.LoadSentences(doc.Sentences, safeIdx);
        HighlightSentence(safeIdx, scrollIntoView: true);
        UpdateControlsEnabled(true);

        if (recordRecent && !string.IsNullOrWhiteSpace(doc.FilePath))
        {
            StateStore.RecordBookProgress(_state, doc.FilePath, doc.FileName, safeIdx, doc.Sentences.Count);
            RefreshRecentBooksList();
        }

        TxtStatus.Text = safeIdx > 0
            ? $"已打开《{doc.FileName}》，已恢复至第 {safeIdx + 1} 句（双击任意句或按空格开始朗读）"
            : $"已打开《{doc.FileName}》，共 {doc.Sentences.Count} 句（双击任意句或按空格开始朗读）";
    }

    private void LoadDirectTextForSpeech(string text, string title, bool autoPlay)
    {
        var split = SentenceSplitter.SplitToSentences(text);
        if (split.Count == 0) return;

        var sections = new List<DocumentSection>
        {
            new() { Index = 0, Title = title, FirstSentenceIndex = 0, SentenceCount = split.Count }
        };
        var sentences = split.Select((t, i) => new ReaderSentence
        {
            Index = i,
            SectionIndex = 0,
            SectionTitle = title,
            Text = t,
            IsFirstInSection = i == 0
        }).ToList();

        var doc = new ParsedDocument
        {
            FilePath = "",
            FileName = title,
            Format = "AI文本",
            Sections = sections,
            Sentences = sentences
        };

        ApplyLoadedDocument(doc, 0, recordRecent: false);
        if (autoPlay)
            _player.PlayFrom(0);
    }

    #region Local AI HTTP Control API

    private async Task<ApiResponse> HandleApiRequestAsync(string method, string path, JsonElement? payload)
    {
        if (method == "GET" && path == "/api/health")
        {
            using var proc = Process.GetCurrentProcess();
            return new ApiResponse(200, new
            {
                ok = true,
                app = "ReadRead",
                version = "1.0.0",
                pid = proc.Id,
                port = _controlServer.Port,
                memoryMb = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1)
            });
        }

        return await Dispatcher.InvokeAsync(async () =>
        {
            switch (path)
            {
                case "/api/status" when method == "GET":
                    return new ApiResponse(200, BuildStatusObject());

                case "/api/voices" when method == "GET":
                {
                    var voices = (CmbVoice.ItemsSource as IEnumerable<VoiceOption> ?? Array.Empty<VoiceOption>())
                        .Select(v => new { id = v.Id, name = v.DisplayName, engine = v.EngineType.ToString(), locale = v.Locale })
                        .ToList();
                    return new ApiResponse(200, new { ok = true, currentVoiceId = (CmbVoice.SelectedItem as VoiceOption)?.Id ?? "", voices });
                }

                case "/api/open" when method == "POST":
                {
                    string? filePath = GetString(payload, "path");
                    if (string.IsNullOrWhiteSpace(filePath))
                        return new ApiResponse(400, new { ok = false, error = "缺少参数 path" });

                    bool autoPlay = GetBool(payload, "autoPlay") ?? true;
                    int? sentIdx = GetInt(payload, "sentenceIndex");
                    bool? ocr = GetBool(payload, "ocr");
                    ApplyOptionalConfig(payload);

                    bool ok = await OpenDocumentAsync(filePath, sentIdx, autoPlay, ocr, silentOnError: true);
                    if (!ok)
                        return new ApiResponse(400, new { ok = false, error = $"无法打开文档或未提取到文字：{filePath}" });

                    return new ApiResponse(200, BuildStatusObject());
                }

                case "/api/speak" when method == "POST":
                {
                    string? text = GetString(payload, "text");
                    if (string.IsNullOrWhiteSpace(text))
                        return new ApiResponse(400, new { ok = false, error = "缺少参数 text" });

                    string title = GetString(payload, "title") ?? "AI 实时播报";
                    bool autoPlay = GetBool(payload, "autoPlay") ?? true;
                    ApplyOptionalConfig(payload);
                    LoadDirectTextForSpeech(text, title, autoPlay);
                    return new ApiResponse(200, BuildStatusObject());
                }

                case "/api/play" when method == "POST":
                {
                    int? idx = GetInt(payload, "sentenceIndex");
                    if (idx.HasValue) _player.PlayFrom(idx.Value);
                    else _player.Resume();
                    return new ApiResponse(200, BuildStatusObject());
                }

                case "/api/pause" when method == "POST":
                    _player.Pause();
                    return new ApiResponse(200, BuildStatusObject());

                case "/api/resume" when method == "POST":
                    _player.Resume();
                    return new ApiResponse(200, BuildStatusObject());

                case "/api/toggle" when method == "POST":
                    _player.TogglePlayPause();
                    return new ApiResponse(200, BuildStatusObject());

                case "/api/stop" when method == "POST":
                    _player.Stop();
                    return new ApiResponse(200, BuildStatusObject());

                case "/api/next" when method == "POST":
                    _player.NextSentence();
                    return new ApiResponse(200, BuildStatusObject());

                case "/api/prev" when method == "POST":
                    _player.PreviousSentence();
                    return new ApiResponse(200, BuildStatusObject());

                case "/api/config" when method == "POST":
                    ApplyOptionalConfig(payload);
                    return new ApiResponse(200, BuildStatusObject());

                default:
                    return new ApiResponse(404, new { ok = false, error = $"未知接口：{method} {path}" });
            }
        }).Task.Unwrap();
    }

    private void ApplyOptionalConfig(JsonElement? payload)
    {
        if (payload == null) return;

        string? voiceQuery = GetString(payload, "voice");
        if (!string.IsNullOrWhiteSpace(voiceQuery) && CmbVoice.ItemsSource is IEnumerable<VoiceOption> voices)
        {
            var matched = voices.FirstOrDefault(v =>
                v.Id.Equals(voiceQuery, StringComparison.OrdinalIgnoreCase) ||
                v.DisplayName.Contains(voiceQuery, StringComparison.OrdinalIgnoreCase) ||
                v.SapiVoiceName.Equals(voiceQuery, StringComparison.OrdinalIgnoreCase));
            if (matched != null)
                CmbVoice.SelectedItem = matched;
        }

        double? speed = GetDouble(payload, "speed");
        if (speed.HasValue)
            SldSpeed.Value = Math.Clamp(speed.Value, 0.5, 2.5);

        int? vol = GetInt(payload, "volume");
        if (vol.HasValue)
            SldVolume.Value = Math.Clamp(vol.Value, 0, 100);
    }

    private object BuildStatusObject()
    {
        using var proc = Process.GetCurrentProcess();
        var curVoice = CmbVoice.SelectedItem as VoiceOption;
        var curSent = (_currentDoc != null && _player.CurrentIndex >= 0 && _player.CurrentIndex < _currentDoc.Sentences.Count)
            ? _currentDoc.Sentences[_player.CurrentIndex]
            : null;

        return new
        {
            ok = true,
            status = _player.Status.ToString().ToLowerInvariant(),
            filePath = _currentDoc?.FilePath ?? "",
            fileName = _currentDoc?.FileName ?? "",
            format = _currentDoc?.Format ?? "",
            sentenceIndex = _currentDoc != null ? _player.CurrentIndex : -1,
            totalSentences = _currentDoc?.Sentences.Count ?? 0,
            sectionTitle = curSent?.SectionTitle ?? "",
            currentText = curSent?.Text ?? "",
            voiceId = curVoice?.Id ?? "",
            voiceName = curVoice?.DisplayName ?? "",
            speed = Math.Round(SldSpeed.Value, 2),
            volume = (int)Math.Round(SldVolume.Value),
            memoryMb = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1),
            apiPort = _controlServer.Port
        };
    }

    private static string? GetString(JsonElement? el, string prop)
        => el.HasValue && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;

    private static bool? GetBool(JsonElement? el, string prop)
        => el.HasValue && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(prop, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False)
            ? v.GetBoolean() : null;

    private static int? GetInt(JsonElement? el, string prop)
        => el.HasValue && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i)
            ? i : null;

    private static double? GetDouble(JsonElement? el, string prop)
        => el.HasValue && el.Value.ValueKind == JsonValueKind.Object && el.Value.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d)
            ? d : null;

    #endregion

    private void OnPlayerSentenceChanged(int index)
    {
        Dispatcher.BeginInvoke(() =>
        {
            HighlightSentence(index, scrollIntoView: true);
            if (_currentDoc != null && !string.IsNullOrWhiteSpace(_currentDoc.FilePath))
            {
                StateStore.RecordBookProgress(_state, _currentDoc.FilePath, _currentDoc.FileName, index, _currentDoc.Sentences.Count);
            }
        });
    }

    private void OnPlayerStatusChanged(PlaybackStatus status)
    {
        Dispatcher.BeginInvoke(() =>
        {
            var voiceName = (CmbVoice.SelectedItem as VoiceOption)?.DisplayName ?? "本地语音";
            switch (status)
            {
                case PlaybackStatus.Playing:
                    BtnPlayPause.Content = "⏸ 暂停";
                    TxtStatus.Text = $"正在本地离线朗读 · {voiceName}";
                    break;
                case PlaybackStatus.Synthesizing:
                    BtnPlayPause.Content = "⏸ 暂停";
                    TxtStatus.Text = $"正在合成语音... · {voiceName}";
                    break;
                case PlaybackStatus.Paused:
                    BtnPlayPause.Content = "▶ 继续";
                    TxtStatus.Text = "已暂停（按空格键原地继续）";
                    break;
                default:
                    BtnPlayPause.Content = "▶ 朗读";
                    TxtStatus.Text = "已停止";
                    break;
            }
        });
    }

    private void OnPlayerError(string msg)
    {
        Dispatcher.BeginInvoke(() =>
        {
            TxtStatus.Text = $"朗读出错：{msg}";
            MessageBox.Show($"语音朗读出错：\n{msg}", "朗读异常", MessageBoxButton.OK, MessageBoxImage.Warning);
        });
    }

    private void HighlightSentence(int index, bool scrollIntoView)
    {
        if (_currentDoc == null || _currentDoc.Sentences.Count == 0) return;
        index = Math.Clamp(index, 0, _currentDoc.Sentences.Count - 1);

        if (_highlightedIndex >= 0 && _highlightedIndex < _currentDoc.Sentences.Count)
            _currentDoc.Sentences[_highlightedIndex].IsPlaying = false;

        var sentence = _currentDoc.Sentences[index];
        sentence.IsPlaying = true;
        _highlightedIndex = index;

        if (!_isUserDraggingProgress)
            SldProgress.Value = index;

        TxtProgress.Text = $"{index + 1} / {_currentDoc.Sentences.Count} 句";

        // 同步左侧目录选中项
        if (sentence.SectionIndex >= 0 && sentence.SectionIndex < _currentDoc.Sections.Count)
        {
            _suppressSectionSelection = true;
            LstSections.SelectedIndex = sentence.SectionIndex;
            LstSections.ScrollIntoView(_currentDoc.Sections[sentence.SectionIndex]);
            _suppressSectionSelection = false;
        }

        if (scrollIntoView)
        {
            LstSentences.SelectedIndex = index;
            LstSentences.ScrollIntoView(sentence);
        }
    }

    private void StatusTimer_Tick(object? sender, EventArgs e)
    {
        UpdateMemoryIndicator();

        if (_sleepDeadlineUtc.HasValue)
        {
            var remaining = _sleepDeadlineUtc.Value - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                _sleepDeadlineUtc = null;
                TxtSleepRemaining.Text = "";
                CmbSleepTimer.SelectedIndex = 0;
                _player.Pause();
                TxtStatus.Text = "定时时间到，已自动暂停朗读";
            }
            else
            {
                TxtSleepRemaining.Text = $"定时剩余 {(int)Math.Ceiling(remaining.TotalMinutes)} 分钟";
            }
        }
    }

    private void UpdateMemoryIndicator()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            double mb = proc.WorkingSet64 / (1024.0 * 1024.0);
            TxtMemory.Text = $"内存: {mb:0} MB";
        }
        catch { }
    }

    #region UI Events

    private async void BtnOpenFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择要朗读的本地文档",
            Filter = DocumentLoader.SupportedExtensionsFilter
        };
        if (dlg.ShowDialog(this) == true)
        {
            await OpenDocumentAsync(dlg.FileName);
        }
    }

    private void BtnCancelLoad_Click(object sender, RoutedEventArgs e)
    {
        _loadCts?.Cancel();
    }

    private void BtnToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        ApplySidebarVisibility(!_state.ShowSidebar);
        StateStore.Save(_state);
    }

    private void BtnTheme_Click(object sender, RoutedEventArgs e)
    {
        ApplyTheme(!_state.IsDarkTheme);
        StateStore.Save(_state);
    }

    private void BtnFontSmaller_Click(object sender, RoutedEventArgs e)
    {
        ReaderFontSize = Math.Max(13.0, ReaderFontSize - 1.5);
        _state.FontSize = ReaderFontSize;
        StateStore.Save(_state);
    }

    private void BtnFontLarger_Click(object sender, RoutedEventArgs e)
    {
        ReaderFontSize = Math.Min(30.0, ReaderFontSize + 1.5);
        _state.FontSize = ReaderFontSize;
        StateStore.Save(_state);
    }

    private void ChkAutoOcr_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        _state.AutoOcrScannedPdf = ChkAutoOcr.IsChecked == true;
        StateStore.Save(_state);
    }

    private void CmbVoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbVoice.SelectedItem is VoiceOption voice)
        {
            _player.SetVoice(voice);
            _state.SelectedVoiceId = voice.Id;
            StateStore.Save(_state);
            TxtStatus.Text = $"已切换语音：{voice.DisplayName}";
        }
    }

    private void LstSections_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSectionSelection || _currentDoc == null) return;
        if (LstSections.SelectedItem is DocumentSection section)
        {
            int targetIdx = section.FirstSentenceIndex;
            if (_player.Status is PlaybackStatus.Playing or PlaybackStatus.Synthesizing)
                _player.PlayFrom(targetIdx);
            else
            {
                _player.Stop();
                _player.LoadSentences(_currentDoc.Sentences, targetIdx);
                HighlightSentence(targetIdx, scrollIntoView: true);
            }
        }
    }

    private async void LstRecent_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LstRecent.SelectedItem is RecentBook book)
        {
            await OpenDocumentAsync(book.FilePath);
        }
    }

    private void LstSentences_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_currentDoc == null) return;
        if (LstSentences.SelectedItem is ReaderSentence sent)
        {
            _player.PlayFrom(sent.Index);
        }
    }

    private void BtnPlayPause_Click(object sender, RoutedEventArgs e) => _player.TogglePlayPause();
    private void BtnStop_Click(object sender, RoutedEventArgs e) => _player.Stop();
    private void BtnPrev_Click(object sender, RoutedEventArgs e) => _player.PreviousSentence();
    private void BtnNext_Click(object sender, RoutedEventArgs e) => _player.NextSentence();

    private void BtnPrevSection_Click(object sender, RoutedEventArgs e)
    {
        if (_currentDoc == null || _currentDoc.Sections.Count == 0) return;
        int curSec = _currentDoc.Sentences[_player.CurrentIndex].SectionIndex;
        int targetSec = Math.Max(0, curSec - 1);
        JumpToSentence(_currentDoc.Sections[targetSec].FirstSentenceIndex);
    }

    private void BtnNextSection_Click(object sender, RoutedEventArgs e)
    {
        if (_currentDoc == null || _currentDoc.Sections.Count == 0) return;
        int curSec = _currentDoc.Sentences[_player.CurrentIndex].SectionIndex;
        int targetSec = Math.Min(_currentDoc.Sections.Count - 1, curSec + 1);
        JumpToSentence(_currentDoc.Sections[targetSec].FirstSentenceIndex);
    }

    private void JumpToSentence(int targetIdx)
    {
        if (_currentDoc == null) return;
        if (_player.Status is PlaybackStatus.Playing or PlaybackStatus.Synthesizing)
            _player.PlayFrom(targetIdx);
        else
        {
            _player.LoadSentences(_currentDoc.Sentences, targetIdx);
            HighlightSentence(targetIdx, scrollIntoView: true);
        }
    }

    private void SldProgress_DragStarted(object sender, MouseButtonEventArgs e)
    {
        _isUserDraggingProgress = true;
    }

    private void SldProgress_DragCompleted(object sender, MouseButtonEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _isUserDraggingProgress = false;
            if (_currentDoc == null) return;
            int target = (int)Math.Round(SldProgress.Value);
            JumpToSentence(target);
        }, DispatcherPriority.Input);
    }

    private void SldSpeed_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        double speed = Math.Round(e.NewValue, 1);
        TxtSpeed.Text = $"{speed:0.0}x";
        _player.SetSpeed(speed);
        _state.SpeedMultiplier = speed;
        StateStore.Save(_state);
    }

    private void SldVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isInitializing) return;
        int vol = (int)Math.Round(e.NewValue);
        TxtVolume.Text = $"{vol}%";
        _player.SetVolume(vol);
        _state.Volume = vol;
        StateStore.Save(_state);
    }

    private void CmbSleepTimer_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (CmbSleepTimer.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out int minutes))
        {
            if (minutes <= 0)
            {
                _sleepDeadlineUtc = null;
                TxtSleepRemaining.Text = "";
            }
            else
            {
                _sleepDeadlineUtc = DateTime.UtcNow.AddMinutes(minutes);
                TxtSleepRemaining.Text = $"定时剩余 {minutes} 分钟";
            }
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
            if (files != null && files.Length > 0)
            {
                await OpenDocumentAsync(files[0]);
            }
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            BtnOpenFile_Click(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        if (_currentDoc == null) return;
        if (CmbVoice.IsDropDownOpen || CmbSleepTimer.IsDropDownOpen) return;

        switch (e.Key)
        {
            case Key.Space:
                _player.TogglePlayPause();
                e.Handled = true;
                break;
            case Key.Left:
                _player.PreviousSentence();
                e.Handled = true;
                break;
            case Key.Right:
                _player.NextSentence();
                e.Handled = true;
                break;
            case Key.Enter when LstSentences.SelectedItem is ReaderSentence sent:
                _player.PlayFrom(sent.Index);
                e.Handled = true;
                break;
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _statusTimer.Stop();
        _loadCts?.Cancel();
        _controlServer.Dispose();
        if (_currentDoc != null && !string.IsNullOrWhiteSpace(_currentDoc.FilePath))
        {
            StateStore.RecordBookProgress(_state, _currentDoc.FilePath, _currentDoc.FileName, _player.CurrentIndex, _currentDoc.Sentences.Count);
        }
        else
        {
            StateStore.Save(_state);
        }
        _player.Dispose();
        _voiceEngine.Dispose();
    }

    #endregion
}

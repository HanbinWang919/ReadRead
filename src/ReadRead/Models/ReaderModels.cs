using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ReadRead.Models;

public enum VoiceEngineType
{
    EmbeddedNatural,
    SystemSapi
}

public sealed class VoiceOption
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required VoiceEngineType EngineType { get; init; }
    public string VoicePath { get; init; } = "";
    public string SapiVoiceName { get; init; } = "";
    public string Locale { get; init; } = "zh-CN";
    public string LangHex { get; init; } = "804";

    public override string ToString() => DisplayName;
}

public sealed class DocumentSection
{
    public int Index { get; init; }
    public required string Title { get; init; }
    public int FirstSentenceIndex { get; init; }
    public int SentenceCount { get; set; }
    public bool IsOcrRecognized { get; init; }

    public string DisplayTitle => IsOcrRecognized ? $"{Title} [OCR]" : Title;
}

public sealed class ReaderSentence : INotifyPropertyChanged
{
    private bool _isPlaying;

    public int Index { get; init; }
    public int SectionIndex { get; init; }
    public required string SectionTitle { get; init; }
    public required string Text { get; init; }
    public bool IsFirstInSection { get; init; }

    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (_isPlaying == value) return;
            _isPlaying = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ParsedDocument
{
    public required string FilePath { get; init; }
    public required string FileName { get; init; }
    public required string Format { get; init; }
    public required List<DocumentSection> Sections { get; init; }
    public required List<ReaderSentence> Sentences { get; init; }
    public int OcrPageCount { get; init; }
    public int EmptyScannedPageCount { get; init; }
}

public sealed class RecentBook
{
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public int LastSentenceIndex { get; set; }
    public int TotalSentences { get; set; }
    public DateTime LastOpenedUtc { get; set; }

    public string ProgressText => TotalSentences > 0
        ? $"{Math.Min(LastSentenceIndex + 1, TotalSentences)} / {TotalSentences} 句 ({Math.Min(100, (int)Math.Round((LastSentenceIndex + 1) * 100.0 / TotalSentences))}%)"
        : "未开始";
}

public sealed class AppState
{
    public string SelectedVoiceId { get; set; } = "";
    public double SpeedMultiplier { get; set; } = 1.0;
    public int Volume { get; set; } = 90;
    public double FontSize { get; set; } = 17.0;
    public bool IsDarkTheme { get; set; } = false;
    public bool AutoOcrScannedPdf { get; set; } = true;
    public bool ShowSidebar { get; set; } = true;
    public List<RecentBook> RecentBooks { get; set; } = new();
}

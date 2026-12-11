using System.IO;
using System.Text.Json;
using ReadRead.Models;

namespace ReadRead.Services;

public static class StateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private static string DataDir => Path.Combine(AppContext.BaseDirectory, "data");
    private static string StatePath => Path.Combine(DataDir, "state.json");

    public static AppState Load()
    {
        try
        {
            if (File.Exists(StatePath))
            {
                string json = File.ReadAllText(StatePath);
                var state = JsonSerializer.Deserialize<AppState>(json, JsonOptions);
                if (state != null)
                {
                    state.RecentBooks ??= new();
                    return state;
                }
            }
        }
        catch
        {
            // 配置损坏时安全回退默认配置
        }

        return new AppState();
    }

    public static void Save(AppState state)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            string json = JsonSerializer.Serialize(state, JsonOptions);
            File.WriteAllText(StatePath, json);
        }
        catch
        {
            // 忽略磁盘只读等异常，避免影响主流程
        }
    }

    public static void RecordBookProgress(AppState state, string filePath, string fileName, int sentenceIndex, int totalSentences)
    {
        var existing = state.RecentBooks.FirstOrDefault(b => string.Equals(b.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.FileName = fileName;
            existing.LastSentenceIndex = sentenceIndex;
            existing.TotalSentences = totalSentences;
            existing.LastOpenedUtc = DateTime.UtcNow;
            state.RecentBooks.Remove(existing);
            state.RecentBooks.Insert(0, existing);
        }
        else
        {
            state.RecentBooks.Insert(0, new RecentBook
            {
                FilePath = filePath,
                FileName = fileName,
                LastSentenceIndex = sentenceIndex,
                TotalSentences = totalSentences,
                LastOpenedUtc = DateTime.UtcNow
            });
        }

        if (state.RecentBooks.Count > 20)
            state.RecentBooks.RemoveRange(20, state.RecentBooks.Count - 20);

        Save(state);
    }

    public static int GetSavedSentenceIndex(AppState state, string filePath)
    {
        var existing = state.RecentBooks.FirstOrDefault(b => string.Equals(b.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        return existing?.LastSentenceIndex ?? 0;
    }
}

using System.IO;
using System.Windows;
using ReadRead.Services;

namespace ReadRead;

public partial class App : Application
{
    public static string? StartupFilePath { get; private set; }
    public static bool StartupAutoPlay { get; private set; }
    public static int? StartupSentenceIndex { get; private set; }
    public static int ApiPort { get; private set; } = LocalControlServer.DefaultPort;

    protected override void OnStartup(StartupEventArgs e)
    {
        for (int i = 0; i < e.Args.Length; i++)
        {
            string arg = e.Args[i];
            if (arg.Equals("--autoplay", StringComparison.OrdinalIgnoreCase))
            {
                StartupAutoPlay = true;
            }
            else if (arg.Equals("--sentence", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length && int.TryParse(e.Args[++i], out int idx))
            {
                StartupSentenceIndex = Math.Max(0, idx);
            }
            else if (arg.Equals("--port", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length && int.TryParse(e.Args[++i], out int port))
            {
                ApiPort = port;
            }
            else if (!arg.StartsWith("--") && File.Exists(arg))
            {
                StartupFilePath = Path.GetFullPath(arg);
            }
        }
        base.OnStartup(e);
    }
}

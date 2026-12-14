using System.Diagnostics;
using System.IO;
using System.Text;

namespace FaderDeck.App;

internal sealed class StartupLog
{
    internal static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GG FaderDeck", "Logs");
    internal static string CurrentFile => Path.Combine(DefaultFolder, "startup.log");
    private readonly string _folder;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly object _gate = new();

    internal StartupLog(string? folder = null) => _folder = folder ?? DefaultFolder;

    internal void Write(string message)
    {
        // Write immediately so the last probe remains visible even if an audio call hangs.
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_folder);
                var file = new FileInfo(Path.Combine(_folder, "startup.log"));
                if (file.Exists && file.Length >= 512 * 1024)
                    file.MoveTo(Path.Combine(_folder, "startup.previous.log"), overwrite: true);
                var line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [PID {Environment.ProcessId}] " +
                    $"+{_clock.Elapsed.TotalSeconds:F3}s {message}{Environment.NewLine}";
                File.AppendAllText(Path.Combine(_folder, "startup.log"), line, new UTF8Encoding(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // A read-only profile or locked log must not interfere with startup.
            }
        }
    }
}

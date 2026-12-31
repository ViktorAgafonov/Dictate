using System.Diagnostics;
using System.Text;

namespace Dictate.Diagnostics;

/// <summary>
/// Shared application logger. Prefer a logs directory beside the executable;
/// use LocalAppData only when the installation directory is not writable.
/// </summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static string _logDirectory = FindWritableDirectory();

    public static string LogDirectory
    {
        get { lock (Gate) return _logDirectory; }
    }

    public static string? WriteApp(string message)
    {
        string fileName = $"app-{DateTime.Now:yyyyMMdd}.log";
        string line = $"[{DateTimeOffset.Now:O}] {message}";
        lock (Gate)
        {
            foreach (string directory in GetWriteOrder())
            {
                string path = Path.Combine(directory, fileName);
                try
                {
                    AppendLine(path, line);
                    if (!string.Equals(directory, _logDirectory, StringComparison.OrdinalIgnoreCase))
                    {
                        _logDirectory = directory;
                        AppendLine(path, $"[{DateTimeOffset.Now:O}] Log directory fallback selected: {directory}");
                    }
                    return path;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"AppLog write failed for {path}: {ex}");
                }
            }
        }
        return null;
    }

    public static FileStream? CreateRunLog(string fileName, out string path)
    {
        lock (Gate)
        {
            foreach (string directory in GetWriteOrder())
            {
                string candidate = Path.Combine(directory, fileName);
                try
                {
                    Directory.CreateDirectory(directory);
                    var stream = new FileStream(candidate, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                    path = candidate;
                    _logDirectory = directory;
                    return stream;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"AppLog create failed for {candidate}: {ex}");
                }
            }
        }
        path = "";
        return null;
    }

    private static IEnumerable<string> GetWriteOrder()
    {
        string besideApp = Path.Combine(AppContext.BaseDirectory, "logs");
        string localAppData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dictate", "logs");
        if (string.Equals(_logDirectory, localAppData, StringComparison.OrdinalIgnoreCase))
            return new[] { localAppData, besideApp }.Distinct(StringComparer.OrdinalIgnoreCase);
        return new[] { _logDirectory, besideApp, localAppData }.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static string FindWritableDirectory()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "logs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dictate", "logs"),
        };

        foreach (string directory in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string probe = Path.Combine(directory, $".write-check-{Guid.NewGuid():N}.tmp");
            try
            {
                Directory.CreateDirectory(directory);
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                File.Delete(probe);
                return directory;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"AppLog directory is not writable ({directory}): {ex.Message}");
                try { if (File.Exists(probe)) File.Delete(probe); } catch { }
            }
        }

        return candidates[0];
    }

    private static void AppendLine(string path, string line)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.WriteLine(line);
    }
}

namespace Dictate;

/// <summary>
/// Daily transcript files under %LOCALAPPDATA%\Dictate\transcripts.
/// Used for "save the last recognized text on stop".
/// </summary>
public static class TranscriptStore
{
    public static string Dir => Path.Combine(Asr.ModelFiles.AppDataDir, "transcripts");

    public static string Save(string text, DateTime? when = null)
    {
        text = text.Trim();
        if (text.Length == 0)
            return string.Empty;

        var t = when ?? DateTime.Now;
        Directory.CreateDirectory(Dir);
        string file = Path.Combine(Dir, $"{t:yyyy-MM-dd}.txt");
        File.AppendAllText(file, $"[{t:HH:mm:ss}] {text}{Environment.NewLine}");
        return file;
    }
}

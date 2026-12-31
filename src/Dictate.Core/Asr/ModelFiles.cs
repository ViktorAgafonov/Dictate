using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace Dictate.Asr;

/// <summary>
/// Shared Hugging Face download helpers for model assets: retries with backoff,
/// .part temp files, percent progress, optional SHA-256 pin verification and
/// gzip unpacking (TinyASR ships .gz archives). Also owns the app data and
/// model root paths shared by all model descriptors and the app.
/// </summary>
public static class ModelFiles
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(60) };

    // Serializes concurrent downloads of the same destination. An orphaned
    // first-run task (settings changed mid-download) can still be running when
    // a retry starts; without the gate both would write the same .part file.
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DestGates = new(StringComparer.OrdinalIgnoreCase);

    private static SemaphoreSlim GateFor(string dest) =>
        DestGates.GetOrAdd(dest, _ => new SemaphoreSlim(1, 1));

    /// <summary>App data directory (%LOCALAPPDATA%\Dictate): settings, logs, transcripts.</summary>
    public static string AppDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dictate");

    /// <summary>Model root: DICTATE_MODEL_ROOT override or %LOCALAPPDATA%\Dictate\models.</summary>
    public static string ModelRoot => Path.GetFullPath(
        Environment.GetEnvironmentVariable("DICTATE_MODEL_ROOT") ?? Path.Combine(AppDataDir, "models"));

    /// <summary>
    /// Downloads repo/file to dest unless present; verifies sha256 (lowercase hex)
    /// after a fresh download. Existing files are trusted as-is (the .part+move
    /// pattern makes torn writes unlikely).
    /// </summary>
    public static void Download(string repo, string file, string dest,
        Action<string>? log = null, Action<string, int, int>? progress = null, string? sha256 = null)
    {
        if (SkipExisting(dest, log, file))
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        string url = $"https://huggingface.co/{repo}/resolve/main/{file}";
        const int attempts = 3;
        SemaphoreSlim gate = GateFor(dest);
        gate.Wait();
        try
        {
            if (SkipExisting(dest, log, file)) // finished by a concurrent task while we waited
                return;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    DownloadOnce(url, dest, log, progress);
                    if (sha256 is not null)
                        VerifySha256(dest, sha256, file);
                    return;
                }
                catch (Exception ex) when (attempt < attempts)
                {
                    int delay = attempt * 5;
                    log?.Invoke($"  {file}: attempt {attempt} failed ({ex.Message}); retrying in {delay}s...");
                    Thread.Sleep(delay * 1000);
                }
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Downloads repo/file.gz and unpacks it to dest (dest must not end with .gz).</summary>
    public static void DownloadGzip(string repo, string file, string dest,
        Action<string>? log = null, Action<string, int, int>? progress = null)
    {
        if (SkipExisting(dest, log, file))
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        string gzPart = dest + ".gz.part";
        string outPart = dest + ".part";
        SemaphoreSlim gate = GateFor(dest);
        gate.Wait();
        try
        {
            if (SkipExisting(dest, log, file)) // finished by a concurrent task while we waited
                return;
            DownloadOnce($"https://huggingface.co/{repo}/resolve/main/{file}", gzPart, log, progress);
            using (var compressed = File.OpenRead(gzPart))
            using (var target = File.Create(outPart))
            using (var gzip = new GZipStream(compressed, CompressionMode.Decompress))
                gzip.CopyTo(target);
            if (File.Exists(dest))
                File.Delete(dest);
            File.Move(outPart, dest);
            log?.Invoke($"  {Path.GetFileName(dest)}: downloaded+unpacked ({new FileInfo(dest).Length / 1048576L} MB)");
        }
        finally
        {
            TryDelete(gzPart);
            TryDelete(outPart);
            gate.Release();
        }
    }

    private static bool SkipExisting(string dest, Action<string>? log, string file)
    {
        if (File.Exists(dest) && new FileInfo(dest).Length > 0)
        {
            log?.Invoke($"  {file}: present ({new FileInfo(dest).Length / 1048576L} MB)");
        }
        return File.Exists(dest) && new FileInfo(dest).Length > 0;
    }

    private static void VerifySha256(string path, string expected, string file)
    {
        string actual = Convert.ToHexString(SHA256.HashData(File.OpenRead(path))).ToLowerInvariant();
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                $"SHA-256 mismatch for {file}: expected {expected}, got {actual}. " +
                "The file may be corrupted or the repo was revised (update the pin in GigaAmV4Int8Model).");
    }

    private static void DownloadOnce(string url, string dest, Action<string>? log, Action<string, int, int>? progress)
    {
        // ResponseHeadersRead is essential: the default (ResponseContentRead)
        // buffers the whole body into memory before returning, so the progress
        // callback only fired after the download finished — the UI progress bar
        // appeared dead (0% for minutes, then a 0→100% jump).
        using var resp = Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? -1;

        string tmp = dest + ".part";
        using (var fs = File.Create(tmp))
        using (var stream = resp.Content.ReadAsStream())
        {
            var buf = new byte[1 << 16];
            long got = 0;
            int n;
            while ((n = stream.Read(buf, 0, buf.Length)) > 0)
            {
                fs.Write(buf, 0, n);
                got += n;
                progress?.Invoke(Path.GetFileName(dest), total > 0 ? (int)(got * 100 / total) : -1, (int)got);
            }
        }
        if (File.Exists(dest))
            File.Delete(dest);
        File.Move(tmp, dest);
        log?.Invoke($"  {Path.GetFileName(dest)}: downloaded ({new FileInfo(dest).Length / 1048576L} MB)");
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
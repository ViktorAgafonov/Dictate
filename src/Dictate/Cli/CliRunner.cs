using System.Diagnostics;
using NAudio.Wave;
using Dictate.Asr;
using Dictate.Audio;

namespace Dictate.Cli;

public static class CliRunner
{
    public static int Run(string[] args)
    {
        string? file = null;
        string model = GigaAmV4Int8Model.Id;
        string device = "auto";
        string? language = null;
        bool download = false;
        bool listMics = false;
        int repeat = 1;

        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--help" or "-h":
                        PrintHelp();
                        return 0;
                    case "--transcribe-file":
                        file = Next(args, ref i, "--transcribe-file");
                        break;
                    case "--model":
                        model = Next(args, ref i, "--model");
                        break;
                    case "--device":
                        device = Next(args, ref i, "--device");
                        break;
                    case "--backend":
                        device = Next(args, ref i, "--backend");
                        break;
                    case "--language":
                        language = Next(args, ref i, "--language");
                        break;
                    case "--download":
                        download = true;
                        break;
                    case "--list-mics":
                        listMics = true;
                        break;
                    case "--repeat":
                        if (!int.TryParse(Next(args, ref i, "--repeat"), out repeat) || repeat < 1 || repeat > 100)
                            throw new ArgumentOutOfRangeException("--repeat", "Ожидается число от 1 до 100");
                        break;
                    default:
                        Console.Error.WriteLine($"Неизвестный параметр: {args[i]}");
                        PrintHelp();
                        return 2;
                }
            }
        }
        catch (ArgumentException ex)
        {
            // User input errors (missing value, bad --repeat) get a clean message
            // and exit code 2 instead of surfacing as a fatal exception in Program.
            Console.Error.WriteLine($"Ошибка аргумента: {ex.Message}");
            return 2;
        }

        try
        {
            if (listMics)
                return ListMics();
            if (download && file == null)
                return Download(model);
            if (file != null)
                return TranscribeFile(file, model, device, language, repeat);
            PrintHelp();
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Ошибка: {ex}");
            return 1;
        }
    }

    private static string Next(string[] args, ref int i, string name)
    {
        if (i + 1 >= args.Length)
            throw new ArgumentException($"Параметр {name} требует значения");
        return args[++i];
    }

    private static int ListMics()
    {
        int count = WaveInEvent.DeviceCount;
        Console.WriteLine($"Микрофоны ({count}):");
        for (int i = 0; i < count; i++)
            Console.WriteLine($"  [{i}] {WaveInEvent.GetCapabilities(i).ProductName}");
        return 0;
    }

    private static int Download(string model)
    {
        if (model.Trim().Equals(GigaAmV4Int8Model.Id, StringComparison.OrdinalIgnoreCase) ||
            model.Trim().Equals("gigaamv4-int8", StringComparison.OrdinalIgnoreCase))
        {
            var gigaamV4Int8 = new GigaAmV4Int8Model();
            int lastInt8Pct = -1;
            gigaamV4Int8.EnsureDownloaded(Console.WriteLine, (name, pct, _) =>
            {
                if (pct >= 0 && pct != lastInt8Pct && pct % 5 == 0)
                {
                    lastInt8Pct = pct;
                    Console.WriteLine($"  {name}: {pct}%");
                }
            });
            Console.WriteLine($"GigaAM-v4 INT8 assets ready: {gigaamV4Int8.ModelDir}");
            return 0;
        }
        if (model.Trim().Equals(TinyAsrModel.Id, StringComparison.OrdinalIgnoreCase) ||
            model.Trim().Equals("tinyasr", StringComparison.OrdinalIgnoreCase))
        {
            var tinyAsr = new TinyAsrModel();
            int lastTinyPct = -1;
            tinyAsr.EnsureDownloaded(Console.WriteLine, (name, pct, _) =>
            {
                if (pct >= 0 && pct != lastTinyPct && pct % 5 == 0)
                {
                    lastTinyPct = pct;
                    Console.WriteLine($"  {name}: {pct}%");
                }
            });
            Console.WriteLine($"TinyASR assets ready: {tinyAsr.ModelDir}");
            return 0;
        }
        Console.Error.WriteLine($"Неизвестная модель: {model}");
        return 2;
    }

    private static int TranscribeFile(string file, string model, string device, string? language, int repeat)
    {
        if (!File.Exists(file))
            throw new FileNotFoundException($"Файл не найден: {file}");

        string d = device.ToLowerInvariant();
        AsrDevice dev = d switch
        {
            "auto" => AsrDevice.Auto,
            "cpu" => AsrDevice.Cpu,
            _ => throw new ArgumentException($"Неизвестный backend '{device}' (ожидалось auto|cpu)"),
        };

        Console.WriteLine($"Загрузка модели {model} (device={dev}, lang={language ?? "auto"}) ...");
        var swAll = Stopwatch.StartNew();
        float[] samples = WavFile.Load16kMono(file);
        Console.WriteLine($"Аудио: {file} — {samples.Length / 16000f:F2} c @ 16 кГц (чтение {swAll.ElapsedMilliseconds} мс)");

        using var tr = TranscriptionBackendFactory.Create(model, dev.ToString(), language,
            line => Console.WriteLine(line));

        for (int run = 1; run <= repeat; run++)
        {
            var r = tr.Transcribe(samples);
            Console.WriteLine();
            Console.WriteLine($"Распознание ({run}/{repeat}): {r.Text}");
            Console.WriteLine($"  backend={r.Backend} model={r.Model} ep={r.Device} audio={r.AudioSeconds:F2} c " +
                              $"total={r.TotalMs} мс encode={r.EncodeMs} мс decode={r.DecodeMs} мс " +
                              $"tokens={r.TokenCount} RTF={r.Rtf:F3}");
        }
        return 0;
    }

    private static void PrintHelp()
    {
        Console.WriteLine(
            "Dictate — локальная транскрибация русской речи (GigaAM-v4 INT8 CTC / TinyASR, CPU)\n" +
            "\n" +
            "Использование:\n" +
            "  Dictate.exe                          запуск WPF-приложения\n" +
            $"  Dictate.exe --transcribe-file <wav> [--model {GigaAmV4Int8Model.Id}|tinyasr]\n" +
            "                 [--device/--backend auto|cpu] [--language ru] [--repeat N]\n" +
            $"  Dictate.exe --download [--model {GigaAmV4Int8Model.Id}|tinyasr]\n" +
            "  Dictate.exe --list-mics\n" +
            "  Dictate.exe --help\n");
    }
}

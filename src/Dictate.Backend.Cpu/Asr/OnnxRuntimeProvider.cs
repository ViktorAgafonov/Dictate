using Microsoft.ML.OnnxRuntime;

namespace Dictate.Asr;

/// <summary>ONNX Runtime session options for CPU inference.</summary>
public static class OnnxRuntimeProvider
{
    public const string CpuEpName = "CPUExecutionProvider";

    /// <summary>
    /// Creates SessionOptions with optional process-local tuning overrides for
    /// reproducible CPU EP benchmarks. Unset variables preserve ORT defaults.
    /// </summary>
    public static SessionOptions BuildCpuSessionOptions(Action<string>? log = null)
    {
        var so = new SessionOptions();
        var applied = new List<string>();

        if (TryReadInt("DICTATE_ORT_INTRA_OP_THREADS", out int intraThreads))
        {
            so.IntraOpNumThreads = intraThreads;
            applied.Add($"intra={intraThreads}");
        }
        if (TryReadInt("DICTATE_ORT_INTER_OP_THREADS", out int interThreads))
        {
            so.InterOpNumThreads = interThreads;
            applied.Add($"inter={interThreads}");
        }
        if (Environment.GetEnvironmentVariable("DICTATE_ORT_EXECUTION_MODE") is { Length: > 0 } mode)
        {
            if (!Enum.TryParse(mode, ignoreCase: true, out ExecutionMode parsedMode) ||
                !Enum.IsDefined(parsedMode))
                throw new ArgumentException("DICTATE_ORT_EXECUTION_MODE must be ORT_SEQUENTIAL or ORT_PARALLEL.");
            so.ExecutionMode = parsedMode;
            applied.Add($"execution={parsedMode}");
        }
        if (Environment.GetEnvironmentVariable("DICTATE_ORT_CPU_ARENA") is { Length: > 0 } arena)
        {
            if (!bool.TryParse(arena, out bool enabled))
                throw new ArgumentException("DICTATE_ORT_CPU_ARENA must be true or false.");
            so.EnableCpuMemArena = enabled;
            applied.Add($"cpuArena={enabled}");
        }
        if (Environment.GetEnvironmentVariable("DICTATE_ORT_GRAPH_OPT") is { Length: > 0 } graphOpt)
        {
            if (!Enum.TryParse(graphOpt, ignoreCase: true, out GraphOptimizationLevel parsedLevel) ||
                !Enum.IsDefined(parsedLevel))
                throw new ArgumentException(
                    "DICTATE_ORT_GRAPH_OPT must be ORT_DISABLE_ALL, ORT_ENABLE_BASIC, ORT_ENABLE_EXTENDED, or ORT_ENABLE_ALL.");
            so.GraphOptimizationLevel = parsedLevel;
            applied.Add($"graph={parsedLevel}");
        }

        if (applied.Count > 0)
            log?.Invoke("  ORT session overrides: " + string.Join(", ", applied));
        return so;
    }

    private static bool TryReadInt(string name, out int value)
    {
        string? raw = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = 0;
            return false;
        }
        if (!int.TryParse(raw, out value) || value < 1 || value > 128)
            throw new ArgumentException($"{name} must be an integer from 1 to 128.");
        return true;
    }
}

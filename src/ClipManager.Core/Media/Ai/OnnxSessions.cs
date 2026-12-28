using Microsoft.ML.OnnxRuntime;

namespace ClipManager.Core.Media.Ai;

/// <summary>
/// Öffnet KI-Modelle (ONNX). Zuerst auf der Grafikkarte per DirectML (Windows: NVIDIA, AMD, Intel),
/// geht das nicht (Linux/Tests, alter Treiber), auf dem Prozessor.
/// </summary>
public static class OnnxSessions
{
    /// <summary>Wo das zuletzt geöffnete Modell rechnet („Grafikkarte“ / „Prozessor“), fürs Log und die Anzeige.</summary>
    public static string LastDevice { get; private set; } = Tr("Prozessor", "Processor");

    public static InferenceSession Open(string path, bool gpu = true)
    {
        if (gpu && OperatingSystem.IsWindows())
        {
            try
            {
                var options = new SessionOptions
                {
                    // DirectML verlangt das so
                    EnableMemoryPattern = false,
                    ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                };
                options.AppendExecutionProvider_DML(0);
                var session = new InferenceSession(path, options);
                LastDevice = Tr("Grafikkarte", "Graphics card");
                return session;
            }
            catch (Exception ex) when (ex is OnnxRuntimeException or EntryPointNotFoundException or DllNotFoundException or NotSupportedException)
            {
                // weiter mit dem Prozessor
            }
        }

        var cpu = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        LastDevice = Tr("Prozessor", "Processor");
        return new InferenceSession(path, cpu);
    }
}

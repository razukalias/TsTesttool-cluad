using System.Text.Json;

namespace LoadTestingTool.Execution.LocalAi;

/// <summary>What the local AI does on this PC: nothing (the default), helps link values, or also explains failures.</summary>
public enum LocalAiMode { Off, Linking, LinkingAndExplanations }

/// <summary>Where Explain in words runs: the model built into the app (installed in Tools → Local AI), or a model server on this PC or in the own network.</summary>
public enum ModelSource { BuiltIn, Server }

/// <summary>
/// The local AI setting of this PC (Tools → Local AI), in its own small file so the runner and agents read it too. Everything runs on this PC; nothing is sent anywhere.
/// </summary>
public sealed class LocalAiSettings
{
    public LocalAiMode Mode { get; set; } = LocalAiMode.Off;
    /// <summary>Keep the linked values of the runs as examples the classifier learns from (in each instance's LocalAI folder).</summary>
    public bool KeepExamples { get; set; } = true;

    /// <summary>Built into the app (default) or a model server (Ollama, Foundry Local, LM Studio).</summary>
    public ModelSource Source { get; set; } = ModelSource.BuiltIn;

    /// <summary>The address of the language model server on this PC or in your own network (OpenAI-style: Ollama, Foundry Local, LM Studio). Used only by Explain in words.</summary>
    public string ModelAddress { get; set; } = LocalLanguageModel.DefaultAddress;

    /// <summary>The model the server runs, e.g. phi4-mini (Ollama) or Phi-4-mini-instruct-generic-cpu (Foundry Local).</summary>
    public string ModelName { get; set; } = LocalLanguageModel.DefaultModel;

    /// <summary>Learn from Use / Keep on the noise suggestions of a hybrid recording (in each instance's LocalAI folder).</summary>
    public bool LearnNoise { get; set; } = true;

    public static string FilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TSLoadTestingTool", "local-ai.json");

    private static LocalAiSettings? _cached;
    private static DateTime _cachedStamp;

    /// <summary>The setting as saved now (read again when the file changed).</summary>
    public static LocalAiSettings Current
    {
        get
        {
            try
            {
                var stamp = File.Exists(FilePath) ? File.GetLastWriteTimeUtc(FilePath) : DateTime.MinValue;
                if (_cached is not null && stamp == _cachedStamp) return _cached;
                _cached = stamp == DateTime.MinValue ? new LocalAiSettings() : JsonSerializer.Deserialize<LocalAiSettings>(File.ReadAllText(FilePath)) ?? new LocalAiSettings();
                _cachedStamp = stamp;
                return _cached;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new LocalAiSettings(); }
        }
    }

    public bool Linking => Mode != LocalAiMode.Off;
    public bool Explanations => Mode == LocalAiMode.LinkingAndExplanations;

    public LocalAiSettings Copy() => new() { Mode = Mode, Source = Source, KeepExamples = KeepExamples, ModelAddress = ModelAddress, ModelName = ModelName, LearnNoise = LearnNoise };

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        _cached = null;
    }
}

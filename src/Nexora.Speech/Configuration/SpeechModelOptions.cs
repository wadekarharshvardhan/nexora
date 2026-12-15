namespace Nexora.Speech.Configuration;

/// <summary>
/// Configurable paths and verified checksums for local Silero VAD and Whisper models.
/// </summary>
public sealed class SpeechModelOptions
{
    public const string DefaultSileroVadUrl =
        "https://github.com/snakers4/silero-vad/raw/master/src/silero_vad/data/silero_vad.onnx";

    public const string DefaultSileroVadSha256 =
        "F6F4407B41E05E277E7F5CFD9B9AE957B1DFE763C6076A934734C0B448E09B31";

    public const string DefaultWhisperTinyEnUrl =
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-tiny.en.bin";

    public const string DefaultWhisperTinyEnSha256 =
        "921E4CF8686FDD993DCD081A5DA5B6C365BFDE1162E72B08D75AC75289920B1F";

    public string ModelsDirectory { get; set; } = GetDefaultModelsDirectory();
    public string? SileroVadModelPath { get; set; }
    public string? WhisperModelPath { get; set; }

    public string ResolvedSileroVadPath =>
        string.IsNullOrWhiteSpace(SileroVadModelPath)
            ? Path.Combine(ModelsDirectory, "silero_vad.onnx")
            : SileroVadModelPath;

    public string ResolvedWhisperPath =>
        string.IsNullOrWhiteSpace(WhisperModelPath)
            ? Path.Combine(ModelsDirectory, "ggml-tiny.en.bin")
            : WhisperModelPath;

    public bool IsSileroModelAvailable =>
        File.Exists(ResolvedSileroVadPath) && new FileInfo(ResolvedSileroVadPath).Length > 0;

    public bool IsWhisperModelAvailable =>
        File.Exists(ResolvedWhisperPath) && new FileInfo(ResolvedWhisperPath).Length > 0;

    private static string GetDefaultModelsDirectory()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "Nexora", "models");
    }
}

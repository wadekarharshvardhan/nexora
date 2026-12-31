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

    public const string DefaultWhisperBaseUrl =
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin";

    public const string DefaultWhisperBaseSha256 =
        "60ED5BC3DD14EEA856493D334349B405782DDCAF0028D4B5DF4088345FBA2EFE";

    public const string DefaultWhisperLargeV3TurboQ5Url =
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin";

    public const string DefaultWhisperLargeV3TurboQ5Sha256 =
        "394221709CD5AD1F40C46E6031CA61BCE88931E6E088C188294C6D5A55FFA7E2";

    private static readonly string[] PreferredWhisperModelFiles =
    [
        "ggml-large-v3-turbo-q5_0.bin",
        "ggml-large-v3-turbo.bin",
        "ggml-large-v3-q5_0.bin",
        "ggml-large-v3.bin",
        "ggml-medium.bin",
        "ggml-medium.en.bin",
        "ggml-small.bin",
        "ggml-small.en.bin",
        "ggml-base.bin",
        "ggml-base.en.bin",
        "ggml-tiny.bin",
        "ggml-tiny.en.bin"
    ];

    public string ModelsDirectory { get; set; } = GetDefaultModelsDirectory();
    public string? SileroVadModelPath { get; set; }
    public string? WhisperModelPath { get; set; }

    /// <summary>
    /// Preferred transcription language for Whisper ("auto", "en", "hi", or "mr").
    /// Defaults to "auto" (multilingual auto-detection across English, Hindi, Marathi, etc.).
    /// </summary>
    public string SpeechLanguageCode
    {
        get => _speechLanguageCode;
        set => _speechLanguageCode = NormalizeLanguageCode(value);
    }

    private string _speechLanguageCode = "auto";

    public static string NormalizeLanguageCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "auto";
        }

        string trimmed = code.Trim().ToLowerInvariant();
        return trimmed switch
        {
            "auto" => "auto",
            "en" or "english" => "en",
            "hi" or "hindi" => "hi",
            "mr" or "marathi" => "mr",
            _ => trimmed
        };
    }

    public bool IsActiveModelMultilingual =>
        !Path.GetFileName(ResolvedWhisperPath).EndsWith(".en.bin", StringComparison.OrdinalIgnoreCase);

    public string ResolvedSileroVadPath =>
        string.IsNullOrWhiteSpace(SileroVadModelPath)
            ? Path.Combine(ModelsDirectory, "silero_vad.onnx")
            : SileroVadModelPath;

    public string ResolvedWhisperPath =>
        !string.IsNullOrWhiteSpace(WhisperModelPath)
            ? WhisperModelPath
            : ResolveBestInstalledWhisperPath();

    private string ResolveBestInstalledWhisperPath()
    {
        foreach (string fileName in PreferredWhisperModelFiles)
        {
            string candidate = Path.Combine(ModelsDirectory, fileName);
            if (File.Exists(candidate) && new FileInfo(candidate).Length > 0)
            {
                return candidate;
            }
        }

        return Path.Combine(ModelsDirectory, "ggml-large-v3-turbo-q5_0.bin");
    }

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

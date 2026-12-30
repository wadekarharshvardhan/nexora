using System.Security.Cryptography;
using Nexora.Core.Models;
using Nexora.Speech.Configuration;

namespace Nexora.Speech.Models;

/// <summary>
/// Downloads local speech model files with progress reporting and mandatory SHA-256 verification.
/// </summary>
public sealed class ModelDownloadHelper : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;

    public ModelDownloadHelper(HttpClient? httpClient = null)
    {
        _ownsHttpClient = httpClient is null;
        _httpClient = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
    }

    public async Task DownloadAndVerifyAsync(
        string modelName,
        string downloadUrl,
        string destinationPath,
        string expectedSha256,
        IProgress<ModelDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelName);
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedSha256);

        if (File.Exists(destinationPath))
        {
            string existingHash = await ComputeFileSha256Async(destinationPath, cancellationToken).ConfigureAwait(false);
            if (string.Equals(existingHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                long existingLength = new FileInfo(destinationPath).Length;
                progress?.Report(new ModelDownloadProgress(modelName, existingLength, existingLength, 100.0));
                return;
            }
        }

        string? directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using HttpResponseMessage response = await _httpClient
                .GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            response.EnsureSuccessStatusCode();
            long? totalBytes = response.Content.Headers.ContentLength;

            await using (Stream contentStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (FileStream fileStream = File.Create(tempPath))
            {
                byte[] buffer = new byte[81920];
                long totalDownloaded = 0;

                while (true)
                {
                    int read = await contentStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    totalDownloaded += read;

                    double? percent = totalBytes > 0
                        ? Math.Clamp((totalDownloaded * 100.0) / totalBytes.Value, 0.0, 100.0)
                        : null;

                    progress?.Report(new ModelDownloadProgress(modelName, totalDownloaded, totalBytes, percent));
                }
            }

            string actualHash = await ComputeFileSha256Async(tempPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Checksum verification failed for '{modelName}'. Expected {expectedSha256}, got {actualHash}.");
            }

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    public async Task EnsureDefaultSpeechModelsAsync(
        SpeechModelOptions options,
        IProgress<ModelDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        await DownloadAndVerifyAsync(
            "Silero VAD",
            SpeechModelOptions.DefaultSileroVadUrl,
            options.ResolvedSileroVadPath,
            SpeechModelOptions.DefaultSileroVadSha256,
            progress,
            cancellationToken).ConfigureAwait(false);

        await DownloadAndVerifyAsync(
            "Whisper Large v3 Turbo (Q5_0 Multilingual)",
            SpeechModelOptions.DefaultWhisperLargeV3TurboQ5Url,
            Path.Combine(options.ModelsDirectory, "ggml-large-v3-turbo-q5_0.bin"),
            SpeechModelOptions.DefaultWhisperLargeV3TurboQ5Sha256,
            progress,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using FileStream stream = File.OpenRead(filePath);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }
}

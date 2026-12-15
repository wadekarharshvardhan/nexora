using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Retrieval.Embeddings;

/// <summary>
/// Caches generated embeddings in SQLite by SHA-256 text hash so identical text is never embedded twice.
/// </summary>
public sealed class CachedEmbeddingService
{
    private const string CachePrefix = "embed:v1";

    private readonly IEmbeddingProvider _provider;
    private readonly ICacheRepository _cacheRepository;

    public CachedEmbeddingService(
        IEmbeddingProvider provider,
        ICacheRepository cacheRepository)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _cacheRepository = cacheRepository ?? throw new ArgumentNullException(nameof(cacheRepository));
    }

    public string ModelName => _provider.ModelName;

    public async Task<float[]?> GetOrCreateEmbeddingAsync(string text, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string normalized = text.Trim();
        string cacheKey = BuildCacheKey(ModelName, normalized);

        CacheEntry? cached = await _cacheRepository.GetAsync(cacheKey, cancellationToken).ConfigureAwait(false);
        if (cached is not null && !string.IsNullOrWhiteSpace(cached.PayloadJson))
        {
            byte[] bytes = Convert.FromBase64String(cached.PayloadJson);
            return BytesToFloats(bytes);
        }

        float[]? vector = await _provider.EmbedAsync(normalized, cancellationToken).ConfigureAwait(false);
        if (vector is null || vector.Length == 0)
        {
            return null;
        }

        string base64 = Convert.ToBase64String(FloatsToBytes(vector));
        await _cacheRepository.SetAsync(
            new CacheEntry(cacheKey, base64, DateTimeOffset.UtcNow, ExpiresAtUtc: null),
            cancellationToken).ConfigureAwait(false);

        return vector;
    }

    public static byte[] FloatsToBytes(ReadOnlySpan<float> vector)
    {
        byte[] bytes = new byte[vector.Length * sizeof(float)];
        MemoryMarshal.AsBytes(vector).CopyTo(bytes);
        return bytes;
    }

    public static float[] BytesToFloats(ReadOnlySpan<byte> bytes)
    {
        int floatCount = bytes.Length / sizeof(float);
        float[] vector = new float[floatCount];
        MemoryMarshal.Cast<byte, float>(bytes.Slice(0, floatCount * sizeof(float))).CopyTo(vector);
        return vector;
    }

    public static double CosineSimilarity(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        if (left.Length == 0 || left.Length != right.Length)
        {
            return 0.0;
        }

        double dot = 0.0;
        double leftNorm = 0.0;
        double rightNorm = 0.0;

        for (int i = 0; i < left.Length; i++)
        {
            double l = left[i];
            double r = right[i];
            dot += l * r;
            leftNorm += l * l;
            rightNorm += r * r;
        }

        double denominator = Math.Sqrt(leftNorm) * Math.Sqrt(rightNorm);
        return denominator <= 1e-12 ? 0.0 : Math.Clamp(dot / denominator, -1.0, 1.0);
    }

    private static string BuildCacheKey(string modelName, string normalizedText)
    {
        byte[] inputBytes = Encoding.UTF8.GetBytes($"{modelName}\n{normalizedText}");
        string hash = Convert.ToHexString(SHA256.HashData(inputBytes));
        return $"{CachePrefix}:{modelName}:{hash}";
    }
}

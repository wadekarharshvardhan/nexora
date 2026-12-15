using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Nexora.Speech.Vad;

/// <summary>
/// Evaluates speech probability on a single 32 ms (512 samples at 16 kHz) audio frame.
/// </summary>
public interface ISileroVadEngine : IDisposable
{
    float PredictSpeechProbability(ReadOnlySpan<float> frame512Samples);
    void ResetState();
}

/// <summary>
/// ONNX Runtime wrapper for Silero VAD (supports both v5 combined state and v4 h/c state).
/// </summary>
public sealed class SileroOnnxEngine : ISileroVadEngine
{
    private const int SampleRate = 16000;
    private const int ContextSamples = 64;
    private const int FrameSamples = 512;

    private readonly InferenceSession _session;
    private readonly bool _usesCombinedState;
    private float[] _stateV5 = new float[2 * 1 * 128];
    private float[] _hV4 = new float[2 * 1 * 64];
    private float[] _cV4 = new float[2 * 1 * 64];
    private readonly float[] _context = new float[ContextSamples];
    private bool _disposed;

    public SileroOnnxEngine(string onnxModelPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(onnxModelPath);
        _session = new InferenceSession(onnxModelPath);
        _usesCombinedState = _session.InputMetadata.ContainsKey("state");
    }

    public float PredictSpeechProbability(ReadOnlySpan<float> frame512Samples)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (frame512Samples.Length != FrameSamples)
        {
            throw new ArgumentException($"Silero VAD requires {FrameSamples} samples (32 ms at 16 kHz).", nameof(frame512Samples));
        }

        return _usesCombinedState
            ? RunV5(frame512Samples)
            : RunV4(frame512Samples);
    }

    public void ResetState()
    {
        Array.Clear(_stateV5);
        Array.Clear(_hV4);
        Array.Clear(_cV4);
        Array.Clear(_context);
    }

    private float RunV5(ReadOnlySpan<float> frame512Samples)
    {
        float[] inputWithContext = new float[ContextSamples + FrameSamples];
        _context.CopyTo(inputWithContext, 0);
        frame512Samples.CopyTo(inputWithContext.AsSpan(ContextSamples));

        // Update trailing 64-sample context for the next frame as required by Silero VAD v5.
        frame512Samples.Slice(FrameSamples - ContextSamples, ContextSamples).CopyTo(_context);

        DenseTensor<float> inputTensor = new(inputWithContext, [1, inputWithContext.Length]);
        DenseTensor<float> stateTensor = new(_stateV5, [2, 1, 128]);
        DenseTensor<long> srTensor = new(new[] { (long)SampleRate }, [1]);

        List<NamedOnnxValue> inputs =
        [
            NamedOnnxValue.CreateFromTensor("input", inputTensor),
            NamedOnnxValue.CreateFromTensor("state", stateTensor),
            NamedOnnxValue.CreateFromTensor("sr", srTensor)
        ];

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results = _session.Run(inputs);
        float probability = results[0].AsTensor<float>().GetValue(0);
        if (results.Count > 1)
        {
            _stateV5 = results[1].AsTensor<float>().ToArray();
        }

        return Math.Clamp(probability, 0f, 1f);
    }

    private float RunV4(ReadOnlySpan<float> frame512Samples)
    {
        float[] input = frame512Samples.ToArray();
        DenseTensor<float> inputTensor = new(input, [1, FrameSamples]);
        DenseTensor<long> srTensor = new(new[] { (long)SampleRate }, [1]);
        DenseTensor<float> hTensor = new(_hV4, [2, 1, 64]);
        DenseTensor<float> cTensor = new(_cV4, [2, 1, 64]);

        List<NamedOnnxValue> inputs =
        [
            NamedOnnxValue.CreateFromTensor("input", inputTensor),
            NamedOnnxValue.CreateFromTensor("sr", srTensor),
            NamedOnnxValue.CreateFromTensor("h", hTensor),
            NamedOnnxValue.CreateFromTensor("c", cTensor)
        ];

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results = _session.Run(inputs);
        float probability = results[0].AsTensor<float>().GetValue(0);
        if (results.Count > 2)
        {
            _hV4 = results[1].AsTensor<float>().ToArray();
            _cV4 = results[2].AsTensor<float>().ToArray();
        }

        return Math.Clamp(probability, 0f, 1f);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _session.Dispose();
        _disposed = true;
    }
}

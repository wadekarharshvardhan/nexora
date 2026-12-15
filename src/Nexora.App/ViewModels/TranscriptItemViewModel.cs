using CommunityToolkit.Mvvm.ComponentModel;
using Nexora.Core.Models;

namespace Nexora.App.ViewModels;

/// <summary>
/// Presentation item for a single live or finalized utterance in the virtualized Transcript panel.
/// </summary>
public sealed partial class TranscriptItemViewModel : ObservableObject
{
    public TranscriptItemViewModel(
        Guid segmentId,
        AudioSourceKind source,
        DateTimeOffset timestampUtc,
        string text,
        bool isFinal,
        SpeakerDiarizationHint? diarization = null)
    {
        SegmentId = segmentId;
        Source = source;
        TimestampText = timestampUtc.ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.CurrentCulture);
        _text = text;
        _isFinal = isFinal;
        DiarizationDisplay = FormatDiarization(diarization);
    }

    public Guid SegmentId { get; }
    public AudioSourceKind Source { get; }
    public string TimestampText { get; }

    public string SourceLabel => Source switch
    {
        AudioSourceKind.Microphone => "Mic",
        AudioSourceKind.SystemAudio => "System audio",
        _ => "Unknown"
    };

    public bool IsMicrophone => Source == AudioSourceKind.Microphone;
    public bool HasDiarizationHint => !string.IsNullOrEmpty(DiarizationDisplay);

    [ObservableProperty]
    private string _text;

    [ObservableProperty]
    private bool _isFinal;

    public string DiarizationDisplay { get; private set; }

    public void UpdateFrom(TranscriptUpdate update)
    {
        Text = update.Text;
        IsFinal = update.IsFinal;
        DiarizationDisplay = FormatDiarization(update.Diarization);
        OnPropertyChanged(nameof(DiarizationDisplay));
        OnPropertyChanged(nameof(HasDiarizationHint));
    }

    private static string FormatDiarization(SpeakerDiarizationHint? diarization)
    {
        if (diarization is null || string.IsNullOrWhiteSpace(diarization.SpeakerCluster))
        {
            return string.Empty;
        }

        return diarization.Confidence.HasValue
            ? $"{diarization.SpeakerCluster} ({diarization.Confidence.Value:P0})"
            : diarization.SpeakerCluster;
    }
}

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.App.ViewModels;

/// <summary>
/// Allows inspecting retrieved profile/job-description evidence chunks and question classification.
/// </summary>
public sealed partial class ContextViewModel : ObservableObject
{
    private readonly IContextRetriever _retriever;
    private readonly IContextIndexer _indexer;
    private readonly ISettingsRepository _settingsRepository;

    [ObservableProperty]
    private string _queryText = string.Empty;

    [ObservableProperty]
    private string _questionCategoryText = "Not classified yet";

    [ObservableProperty]
    private string _searchModeText = "Ready";

    [ObservableProperty]
    private string _statusMessage = "Enter a question or click Re-index Profile to inspect matching evidence.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchContextCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReindexProfileCommand))]
    private bool _isBusy;

    public ContextViewModel(
        IContextRetriever retriever,
        IContextIndexer indexer,
        ISettingsRepository settingsRepository)
    {
        _retriever = retriever ?? throw new ArgumentNullException(nameof(retriever));
        _indexer = indexer ?? throw new ArgumentNullException(nameof(indexer));
        _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
    }

    public ObservableCollection<RetrievedContextChunk> EvidenceChunks { get; } = [];

    private bool CanExecute() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private async Task ReindexProfileAsync(CancellationToken cancellationToken)
    {
        IsBusy = true;
        try
        {
            CandidateProfile? profile = await _settingsRepository.GetProfileAsync(cancellationToken);
            if (profile is null)
            {
                StatusMessage = "No saved candidate profile found yet. Import or save a profile first.";
                return;
            }

            int count = await _indexer.IndexProfileAsync(profile, cancellationToken);
            StatusMessage = $"Indexed {count} profile & job-description chunks into local search.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecute))]
    private async Task SearchContextAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(QueryText))
        {
            StatusMessage = "Enter an interview question to retrieve matching context.";
            return;
        }

        IsBusy = true;
        try
        {
            RetrievalResult result = await _retriever.RetrieveAsync(QueryText, topK: 5, cancellationToken);

            QuestionCategoryText = $"{result.Classification.Category} ({result.Classification.Confidence:P0})";
            SearchModeText = result.UsedVectorSearch
                ? "Hybrid (SQLite FTS5 + Ollama Vectors)"
                : "Keyword (SQLite FTS5)";

            EvidenceChunks.Clear();
            foreach (RetrievedContextChunk chunk in result.Chunks)
            {
                EvidenceChunks.Add(chunk);
            }

            if (result.Chunks.Count == 0)
            {
                StatusMessage = "No matching evidence found in your local profile or job description (low confidence).";
            }
            else if (result.Chunks[0].Confidence < 0.30)
            {
                StatusMessage = $"Found {result.Chunks.Count} weak matches (top confidence {result.Chunks[0].Confidence:P0}). Details may be missing from your profile.";
            }
            else
            {
                StatusMessage = $"Found {result.Chunks.Count} grounded evidence chunks (top confidence {result.Chunks[0].Confidence:P0}).";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }
}

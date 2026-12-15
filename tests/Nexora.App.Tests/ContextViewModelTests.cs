using FluentAssertions;
using Nexora.App.ViewModels;
using Nexora.Core.Abstractions;
using Nexora.Core.Models;
using NSubstitute;

namespace Nexora.App.Tests;

public sealed class ContextViewModelTests
{
    [Fact]
    public async Task SearchContext_ShouldPopulateEvidenceChunksCategoryAndSearchMode()
    {
        IContextRetriever retriever = Substitute.For<IContextRetriever>();
        IContextIndexer indexer = Substitute.For<IContextIndexer>();
        ISettingsRepository settings = Substitute.For<ISettingsRepository>();

        RetrievalResult expected = new(
            "Tell me about Nexora",
            new QuestionClassification(QuestionCategory.ProjectDeepDive, 0.85, ["project"]),
            [
                new RetrievedContextChunk(
                    Guid.NewGuid(),
                    "Nexora - Local-first WPF interview assistant using NAudio and SQLite.",
                    "Resume • Projects",
                    "Projects",
                    "Nexora",
                    "2026 - Present",
                    0.9,
                    0.85,
                    0.87,
                    0.87)
            ],
            UsedVectorSearch: true);

        retriever.RetrieveAsync("Tell me about Nexora", 5, Arg.Any<CancellationToken>())
            .Returns(expected);

        ContextViewModel vm = new(retriever, indexer, settings)
        {
            QueryText = "Tell me about Nexora"
        };

        await vm.SearchContextCommand.ExecuteAsync(null);

        vm.EvidenceChunks.Should().ContainSingle();
        vm.EvidenceChunks[0].ProjectName.Should().Be("Nexora");
        vm.QuestionCategoryText.Should().Contain("ProjectDeepDive");
        vm.SearchModeText.Should().Contain("Hybrid");
    }
}

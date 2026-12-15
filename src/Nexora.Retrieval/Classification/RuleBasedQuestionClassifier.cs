using Nexora.Core.Abstractions;
using Nexora.Core.Models;

namespace Nexora.Retrieval.Classification;

/// <summary>
/// Rule-based question classifier covering behavioural, technical, project deep-dive, HR, coding, and system design.
/// </summary>
public sealed class RuleBasedQuestionClassifier : IQuestionClassifier
{
    private static readonly (QuestionCategory Category, string[] Signals, double Weight)[] Rules =
    [
        (QuestionCategory.ProjectDeepDive,
            ["project", "you built", "walk me through", "your architecture", "deep dive", "deep-dive", "challenges in", "trade-off", "tradeoff"],
            1.2),
        (QuestionCategory.SystemDesign,
            ["system design", "design a", "scale", "high availability", "throughput", "latency", "load balancer", "sharding", "rate limiter", "distributed", "cache"],
            1.15),
        (QuestionCategory.Coding,
            ["write a function", "implement a", "algorithm", "time complexity", "space complexity", "big o", "binary tree", "linked list", "dynamic programming", "array", "leetcode"],
            1.15),
        (QuestionCategory.Behavioural,
            ["tell me about a time", "conflict", "disagree", "mistake", "failure", "leadership", "deadline", "pressure", "challenging situation", "teamwork", "stakeholder"],
            1.1),
        (QuestionCategory.Hr,
            ["salary", "compensation", "notice period", "relocate", "why do you want", "why this company", "strengths", "weaknesses", "where do you see yourself", "work authorization"],
            1.1),
        (QuestionCategory.Technical,
            ["explain", "how does", "difference between", "what is", "async", "await", "sqlite", "index", "garbage collection", "dependency injection", "thread", "http", "sql"],
            1.0)
    ];

    /// <inheritdoc />
    public QuestionClassification Classify(string question)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return new QuestionClassification(QuestionCategory.General, 0.0, []);
        }

        string lower = question.Trim().ToLowerInvariant();
        QuestionCategory bestCategory = QuestionCategory.General;
        double bestScore = 0.0;
        List<string> bestSignals = [];

        foreach ((QuestionCategory category, string[] signals, double weight) in Rules)
        {
            List<string> matched = [.. signals.Where(s => lower.Contains(s, StringComparison.Ordinal))];
            if (matched.Count == 0)
            {
                continue;
            }

            double score = matched.Count * weight;
            if (score > bestScore)
            {
                bestScore = score;
                bestCategory = category;
                bestSignals = matched;
            }
        }

        if (bestCategory == QuestionCategory.General)
        {
            return new QuestionClassification(QuestionCategory.General, 0.25, []);
        }

        double confidence = Math.Clamp(0.45 + (bestSignals.Count * 0.2), 0.0, 0.98);
        return new QuestionClassification(bestCategory, confidence, bestSignals);
    }
}

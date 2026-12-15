using System.Text.RegularExpressions;

namespace Nexora.Speech.Evaluation;

/// <summary>
/// Computes normalized Word Error Rate (WER) for speech-to-text quality benchmarks.
/// </summary>
public static partial class WordErrorRateCalculator
{
    [GeneratedRegex(@"[^\w\s]")]
    private static partial Regex PunctuationRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    public static double CalculateWer(string referenceText, string hypothesisText)
    {
        string[] referenceWords = Tokenize(referenceText);
        string[] hypothesisWords = Tokenize(hypothesisText);

        if (referenceWords.Length == 0)
        {
            return hypothesisWords.Length == 0 ? 0.0 : 1.0;
        }

        int n = referenceWords.Length;
        int m = hypothesisWords.Length;
        int[,] dp = new int[n + 1, m + 1];

        for (int i = 0; i <= n; i++)
        {
            dp[i, 0] = i;
        }

        for (int j = 0; j <= m; j++)
        {
            dp[0, j] = j;
        }

        for (int i = 1; i <= n; i++)
        {
            for (int j = 1; j <= m; j++)
            {
                int cost = string.Equals(referenceWords[i - 1], hypothesisWords[j - 1], StringComparison.Ordinal) ? 0 : 1;
                dp[i, j] = Math.Min(
                    Math.Min(dp[i - 1, j] + 1, dp[i, j - 1] + 1),
                    dp[i - 1, j - 1] + cost);
            }
        }

        return (double)dp[n, m] / n;
    }

    private static string[] Tokenize(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        string noPunct = PunctuationRegex().Replace(text.ToLowerInvariant(), " ");
        string collapsed = WhitespaceRegex().Replace(noPunct, " ").Trim();
        return collapsed.Length == 0 ? [] : collapsed.Split(' ');
    }
}

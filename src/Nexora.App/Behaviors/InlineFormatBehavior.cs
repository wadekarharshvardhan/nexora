using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Nexora.App.Models;

namespace Nexora.App.Behaviors;

/// <summary>
/// Renders inline <see cref="TextRun"/> spans (bold keywords and inline code) inside a selectable borderless <see cref="RichTextBox"/>.
/// </summary>
public static class InlineFormatBehavior
{
    public static readonly DependencyProperty InlinesProperty = DependencyProperty.RegisterAttached(
        "Inlines",
        typeof(IReadOnlyList<TextRun>),
        typeof(InlineFormatBehavior),
        new PropertyMetadata(null, OnContentChanged));

    public static readonly DependencyProperty FallbackTextProperty = DependencyProperty.RegisterAttached(
        "FallbackText",
        typeof(string),
        typeof(InlineFormatBehavior),
        new PropertyMetadata(null, OnContentChanged));

    private static readonly DependencyProperty LastSignatureProperty = DependencyProperty.RegisterAttached(
        "LastSignature",
        typeof(string),
        typeof(InlineFormatBehavior),
        new PropertyMetadata(null));

    private static readonly FontFamily InlineCodeFont = new("Cascadia Mono, Consolas, Courier New");

    public static IReadOnlyList<TextRun>? GetInlines(DependencyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return (IReadOnlyList<TextRun>?)obj.GetValue(InlinesProperty);
    }

    public static void SetInlines(DependencyObject obj, IReadOnlyList<TextRun>? value)
    {
        ArgumentNullException.ThrowIfNull(obj);
        obj.SetValue(InlinesProperty, value);
    }

    public static string? GetFallbackText(DependencyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return (string?)obj.GetValue(FallbackTextProperty);
    }

    public static void SetFallbackText(DependencyObject obj, string? value)
    {
        ArgumentNullException.ThrowIfNull(obj);
        obj.SetValue(FallbackTextProperty, value);
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBox richTextBox)
        {
            return;
        }

        IReadOnlyList<TextRun>? inlines = GetInlines(richTextBox);
        string? fallback = GetFallbackText(richTextBox);
        string signature = BuildSignature(inlines, fallback);

        if (string.Equals((string?)richTextBox.GetValue(LastSignatureProperty), signature, StringComparison.Ordinal))
        {
            return;
        }

        richTextBox.SetValue(LastSignatureProperty, signature);
        richTextBox.IsUndoEnabled = false;
        richTextBox.UndoLimit = 0;

        Paragraph paragraph;
        if (richTextBox.Document is { Blocks.FirstBlock: Paragraph existingParagraph })
        {
            existingParagraph.Inlines.Clear();
            paragraph = existingParagraph;
        }
        else
        {
            FlowDocument document = new()
            {
                PagePadding = new Thickness(0)
            };
            paragraph = new Paragraph
            {
                Margin = new Thickness(0),
                LineHeight = 22
            };
            document.Blocks.Add(paragraph);
            richTextBox.Document = document;
        }

        if (inlines is { Count: > 0 })
        {
            foreach (TextRun span in inlines)
            {
                Run run = new(span.Text);
                if (span.IsBold)
                {
                    run.FontWeight = FontWeights.Bold;
                }

                if (span.IsCode)
                {
                    run.FontFamily = InlineCodeFont;
                    run.FontWeight = FontWeights.SemiBold;
                    run.SetResourceReference(TextElement.ForegroundProperty, "AccentPrimaryBrush");
                }

                paragraph.Inlines.Add(run);
            }
        }
        else if (!string.IsNullOrEmpty(fallback))
        {
            paragraph.Inlines.Add(new Run(fallback));
        }
    }

    private static string BuildSignature(IReadOnlyList<TextRun>? inlines, string? fallback)
    {
        if (inlines is null || inlines.Count == 0)
        {
            return fallback ?? string.Empty;
        }

        return string.Join("\u0001", inlines.Select(r => $"{(r.IsBold ? 'B' : '-')}{(r.IsCode ? 'C' : '-')}:{r.Text}"));
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Nexora.App.Models;
using Nexora.App.ViewModels;

namespace Nexora.App.Behaviors;

/// <summary>
/// Renders syntax-highlighted <see cref="CodeToken"/> runs into a read-only <see cref="RichTextBox"/>.
/// </summary>
public static class SyntaxHighlightBehavior
{
    public static readonly DependencyProperty CodeTextProperty = DependencyProperty.RegisterAttached(
        "CodeText",
        typeof(string),
        typeof(SyntaxHighlightBehavior),
        new PropertyMetadata(null, OnCodePropertyChanged));

    public static readonly DependencyProperty LanguageProperty = DependencyProperty.RegisterAttached(
        "Language",
        typeof(string),
        typeof(SyntaxHighlightBehavior),
        new PropertyMetadata(null, OnCodePropertyChanged));

    private static readonly Brush PlainBrush = CreateFrozenBrush(0xE4, 0xE6, 0xEB);
    private static readonly Brush CommentBrush = CreateFrozenBrush(0x6A, 0x99, 0x55);
    private static readonly Brush KeywordBrush = CreateFrozenBrush(0xC5, 0x86, 0xC0);
    private static readonly Brush StringBrush = CreateFrozenBrush(0xCE, 0x91, 0x78);
    private static readonly Brush NumberBrush = CreateFrozenBrush(0xB5, 0xCE, 0xA8);
    private static readonly Brush FunctionBrush = CreateFrozenBrush(0xDC, 0xDC, 0xAA);
    private static readonly Brush TypeBrush = CreateFrozenBrush(0x4E, 0xC9, 0xB0);

    public static string? GetCodeText(DependencyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return (string?)obj.GetValue(CodeTextProperty);
    }

    public static void SetCodeText(DependencyObject obj, string? value)
    {
        ArgumentNullException.ThrowIfNull(obj);
        obj.SetValue(CodeTextProperty, value);
    }

    public static string? GetLanguage(DependencyObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        return (string?)obj.GetValue(LanguageProperty);
    }

    public static void SetLanguage(DependencyObject obj, string? value)
    {
        ArgumentNullException.ThrowIfNull(obj);
        obj.SetValue(LanguageProperty, value);
    }

    private static readonly DependencyProperty LastRenderedSignatureProperty = DependencyProperty.RegisterAttached(
        "LastRenderedSignature",
        typeof(string),
        typeof(SyntaxHighlightBehavior),
        new PropertyMetadata(null));

    private static void OnCodePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RichTextBox richTextBox)
        {
            return;
        }

        string? code = GetCodeText(richTextBox);
        string? language = GetLanguage(richTextBox);
        string signature = $"{language}\u0000{code}";
        if (string.Equals((string?)richTextBox.GetValue(LastRenderedSignatureProperty), signature, StringComparison.Ordinal))
        {
            return;
        }

        richTextBox.SetValue(LastRenderedSignatureProperty, signature);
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
                PagePadding = new Thickness(0),
                PageWidth = 4000
            };
            paragraph = new Paragraph
            {
                Margin = new Thickness(0),
                LineHeight = 20
            };
            document.Blocks.Add(paragraph);
            richTextBox.Document = document;
        }

        foreach (CodeToken token in CodeSyntaxHighlighter.Tokenize(code, language))
        {
            Run run = new(token.Text)
            {
                Foreground = ResolveBrush(token.Kind)
            };
            paragraph.Inlines.Add(run);
        }
    }

    private static Brush ResolveBrush(CodeTokenKind kind) => kind switch
    {
        CodeTokenKind.Comment => CommentBrush,
        CodeTokenKind.Keyword => KeywordBrush,
        CodeTokenKind.StringLiteral => StringBrush,
        CodeTokenKind.Number => NumberBrush,
        CodeTokenKind.Function => FunctionBrush,
        CodeTokenKind.TypeOrBuiltin => TypeBrush,
        _ => PlainBrush
    };

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        SolidColorBrush brush = new(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

using System.Windows;
using System.Windows.Controls;
using Nexora.App.Models;

namespace Nexora.App.Controls;

/// <summary>
/// Selects a single lightweight visual template per <see cref="AnswerBlockKind"/>
/// so streaming prose, code blocks, and tables avoid inflating hidden containers.
/// </summary>
public sealed class AnswerBlockTemplateSelector : DataTemplateSelector
{
    public DataTemplate? HeadingTemplate { get; set; }
    public DataTemplate? BulletTemplate { get; set; }
    public DataTemplate? ParagraphTemplate { get; set; }
    public DataTemplate? CodeBlockTemplate { get; set; }
    public DataTemplate? TableTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object? item, DependencyObject container)
    {
        if (item is not AnswerBlock block)
        {
            return base.SelectTemplate(item, container);
        }

        return block.Kind switch
        {
            AnswerBlockKind.Heading => HeadingTemplate ?? ParagraphTemplate,
            AnswerBlockKind.BulletItem => BulletTemplate ?? ParagraphTemplate,
            AnswerBlockKind.CodeBlock => CodeBlockTemplate ?? ParagraphTemplate,
            AnswerBlockKind.Table => TableTemplate ?? ParagraphTemplate,
            _ => ParagraphTemplate
        };
    }
}

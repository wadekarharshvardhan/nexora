using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Nexora.Documents.Tests;

internal static class SamplePdfGenerator
{
    public static void CreateTextPdf(string outputPath, IReadOnlyList<string> lines)
    {
        PdfDocumentBuilder builder = new();
        PdfPageBuilder page = builder.AddPage(PageSize.A4);
        PdfDocumentBuilder.AddedFont font = builder.AddStandard14Font(Standard14Font.Helvetica);

        double y = 780;
        foreach (string line in lines)
        {
            if (line.Length > 0)
            {
                page.AddText(line, 11, new PdfPoint(50, y), font);
            }

            y -= 18;
            if (y < 60)
            {
                page = builder.AddPage(PageSize.A4);
                y = 780;
            }
        }

        byte[] pdfBytes = builder.Build();
        File.WriteAllBytes(outputPath, pdfBytes);
    }

    public static void CreateBlankPdf(string outputPath)
    {
        PdfDocumentBuilder builder = new();
        builder.AddPage(PageSize.A4);
        File.WriteAllBytes(outputPath, builder.Build());
    }
}

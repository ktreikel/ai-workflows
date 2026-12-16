using System.Globalization;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace InvoiceCollector.EArveldaja;

/// <summary>
/// Väljamõeldud näidisarve demokeskkonna jaoks. RIK-i tingimuste järgi on e-arveldaja demo andmed
/// kõigile nähtavad, seega sinna ei saadeta ühtegi päris arvet, nime ega kontonumbrit – ainult see.
/// </summary>
public static class DemoSample
{
    public const string Supplier = "Näidis Tarnija OÜ";
    public const decimal Net = 100m;

    public static string Number(DateTimeOffset now) => "DEMO-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    /// <summary>Lihtne üheleheküljeline PDF (ainult väljamõeldud andmed).</summary>
    public static byte[] Pdf(string number, DateOnly date, decimal net, decimal vat)
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(PageSize.A4);
        var bold = builder.AddStandard14Font(Standard14Font.HelveticaBold);
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var et = CultureInfo.GetCultureInfo("et-EE");

        page.AddText(Ascii("NÄIDISARVE (väljamõeldud, ainult testimiseks)"), 16, new PdfPoint(50, 780), bold);
        string[] lines =
        [
            Supplier,
            $"Arve nr: {number}",
            $"Kuupäev: {date:dd.MM.yyyy}",
            "Ostja: Test Ostja OÜ",
            "",
            $"Testteenus                         {net.ToString("N2", et)} EUR",
            $"Käibemaks                          {vat.ToString("N2", et)} EUR",
            $"Kokku                              {(net + vat).ToString("N2", et)} EUR",
        ];
        var y = 740.0;
        foreach (var line in lines)
        {
            page.AddText(Ascii(line), 11, new PdfPoint(50, y), font);
            y -= 18;
        }
        return builder.Build();
    }

    /// <summary>PDF-i standardfondid ei sisalda kõiki täpitähti – näidisarvel piisab ilma nendeta (ä → a).</summary>
    static string Ascii(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s.Normalize(System.Text.NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c is '\u00A0' or '\u202F' ? ' ' : c);
        }
        return sb.ToString();
    }
}

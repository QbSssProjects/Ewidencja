using EwidencjaHomeLab.Models;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using ZXing;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.Pdf;

public static partial class KartaPdf
{
    static KartaPdf()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public static Document Utworz(KartaDane d)
    {
        return Document.Create(kontener =>
        {
            kontener.Page(strona => Strona(strona, d));

            // szczegóły komponentów: każdy na osobnej stronie, z własnym numerem i kodem kreskowym w nagłówku
            foreach (var komponent in d.Komponenty)
                kontener.Page(strona => Strona(strona, komponent));
        });
    }

    private static void Strona(PageDescriptor strona, KartaDane d)
    {
        strona.Size(PageSizes.A4);
        strona.Margin(30);
        strona.DefaultTextStyle(t => t.FontSize(10.5f));

        strona.Header().Element(g => Naglowek(g, d));
        strona.Content().PaddingVertical(14).Element(c => Tresc(c, d));
        strona.Footer().Element(Stopka);
    }


    // ---------- nagłówek: numer U/Z + kod kreskowy ----------

    private static void Naglowek(IContainer c, KartaDane d)
    {
        c.PaddingBottom(8).BorderBottom(1).BorderColor(Colors.Grey.Medium).Row(row =>
        {
            row.RelativeItem().Column(col =>
            {
                col.Item().Text(d.Id).FontSize(26).Bold();
                col.Item().Text(d.Rodzaj).FontSize(11).FontColor(Colors.Grey.Darken2);
                col.Item().PaddingTop(2).Text(d.Nazwa).FontSize(13).SemiBold();
            });

            row.ConstantItem(260).Column(col =>
            {
                col.Item().Element(k => Kreski(k, d.Id, 46));
                col.Item().PaddingTop(2).AlignCenter().Text(d.Id).FontSize(9);
            });
        });
    }

    /// <summary>
    /// Code 128 rysowany jako wektorowy rząd pasków. ZXing podaje ciąg modułów (ciemny/jasny),
    /// a kolejne takie same moduły łączymy w jeden pasek o odpowiedniej szerokości względnej.
    /// </summary>
    private static void Kreski(IContainer c, string tekst, float wysokosc)
    {
        var moduly = ModulyKodu128(tekst);

        c.PaddingHorizontal(12).Row(row =>
        {
            var i = 0;
            while (i < moduly.Length)
            {
                var ciemny = moduly[i];
                var j = i;
                while (j < moduly.Length && moduly[j] == ciemny) j++;

                row.RelativeItem(j - i)
                    .Height(wysokosc)
                    .Background(ciemny ? Colors.Black : Colors.White);

                i = j;
            }
        });
    }

    private static bool[] ModulyKodu128(string tekst)
    {
        var hints = new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0 };
        var macierz = new MultiFormatWriter().encode(tekst, BarcodeFormat.CODE_128, 1, 1, hints);

        var wynik = new bool[macierz.Width];
        for (var x = 0; x < macierz.Width; x++)
            wynik[x] = macierz[x, 0];

        return wynik;
    }

    // ---------- treść ----------

    private static void Tresc(IContainer c, KartaDane d)
    {
        c.Column(col =>
        {
            col.Spacing(16);

            col.Item().Element(x => Sekcja(x, Loc.T("lbl_info"), d.Pola));
            col.Item().Element(x => Sekcja(x, Loc.T("lbl_params"), d.Parametry, Loc.T("pdf_no_params")));

            if (d.Czlonkowie.Count > 0)
                col.Item().Element(x => Czlonkowie(x, d.Czlonkowie));
        });
    }

    /// <summary>Blok komponentu: gruba linia, numer + kod kreskowy, potem informacje i parametry.</summary>
    private static IContainer Komorka(IContainer c)
    {
        return c.BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).PaddingVertical(4);
    }

    private static void Sekcja(
        IContainer c, string tytul, IReadOnlyList<PoleKarty> pola, string? puste = null, float rozmiar = 14)
    {
        c.Column(col =>
        {
            col.Item().PaddingBottom(4).Text(tytul).FontSize(rozmiar).Bold();

            if (pola.Count == 0)
            {
                col.Item().Text(puste ?? "—").FontColor(Colors.Grey.Darken1);
                return;
            }

            col.Item().Table(t =>
            {
                t.ColumnsDefinition(k =>
                {
                    k.ConstantColumn(170);
                    k.RelativeColumn();
                });

                foreach (var p in pola)
                {
                    t.Cell().Element(Komorka).Text(p.Etykieta).SemiBold();
                    t.Cell().Element(Komorka).Text(p.Wartosc);
                }
            });
        });
    }

    private static void Czlonkowie(IContainer c, IReadOnlyList<Urzadzenie> lista)
    {
        c.Column(col =>
        {
            col.Item().PaddingBottom(4).Text(Loc.T("hdr_devices_in_set")).FontSize(14).Bold();

            col.Item().Table(t =>
            {
                t.ColumnsDefinition(k =>
                {
                    k.ConstantColumn(120);
                    k.RelativeColumn();
                    k.ConstantColumn(90);
                    k.ConstantColumn(110);
                });

                t.Header(h =>
                {
                    foreach (var naglowek in new[]
                                 { Loc.T("lbl_id"), Loc.T("lbl_name"), Loc.T("lbl_kind"), Loc.T("pdf_col_sn") })
                        h.Cell().Element(Komorka).Text(naglowek).SemiBold();
                });

                foreach (var u in lista)
                {
                    t.Cell().Element(Komorka).Text(u.Id);
                    t.Cell().Element(Komorka).Text(u.Nazwa);
                    t.Cell().Element(Komorka).Text(u.RodzajNazwa ?? "—");
                    t.Cell().Element(Komorka).Text(u.NumerSeryjny ?? "—");
                }
            });
        });
    }

    private static void Stopka(IContainer c)
    {
        c.Row(row =>
        {
            row.RelativeItem()
                .Text(Loc.T("pdf_generated_at", DateTime.Now))
                .FontSize(8).FontColor(Colors.Grey.Darken1);

            row.RelativeItem().AlignRight().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(8).FontColor(Colors.Grey.Darken1));
                t.Span(Loc.T("pdf_page"));
                t.CurrentPageNumber();
                t.Span(" / ");
                t.TotalPages();
            });
        });
    }
}
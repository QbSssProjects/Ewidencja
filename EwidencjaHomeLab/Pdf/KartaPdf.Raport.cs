using EwidencjaHomeLab.Models;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.Pdf;

public static partial class KartaPdf
{
    public static Document UtworzRaport(RaportDane r)
    {
        return Document.Create(kontener =>
        {
            kontener.Page(strona =>
            {
                strona.Size(PageSizes.A4);
                strona.Margin(30);
                strona.DefaultTextStyle(t => t.FontSize(10.5f));

                // nagłówek: numer raportu R/... i jego kod kreskowy, ten sam układ co w kartach
                var naglowek = new KartaDane(
                    r.Raport.Numer ?? "", r.Raport.Tytul, Loc.T("pdf_report_hdr", r.Raport.TypNazwa),
                    Array.Empty<PoleKarty>(), Array.Empty<PoleKarty>(), Array.Empty<Urzadzenie>());

                strona.Header().Element(g => Naglowek(g, naglowek));
                strona.Content().PaddingVertical(14).Element(c => TrescRaportu(c, r));
                strona.Footer().Element(Stopka);
            });
        });
    }

    private static void TrescRaportu(IContainer c, RaportDane r)
    {
        c.Column(col =>
        {
            col.Spacing(16);

            var rap = r.Raport;

            col.Item().Element(x => Sekcja(x, Loc.T("pdf_report"), new[]
            {
                new PoleKarty(Loc.T("lbl_type"), rap.TypNazwa),
                new PoleKarty(Loc.T("lbl_object"), $"{rap.ObiektId}  {rap.ObiektNazwa ?? Loc.T("deleted_obj")}"),
                new PoleKarty(Loc.T("lbl_contractor"), string.IsNullOrWhiteSpace(rap.Wykonawca) ? "—" : rap.Wykonawca),
                new PoleKarty(Loc.T("pdf_generated"), r.Wygenerowano.ToString("dd.MM.yyyy HH:mm")),
                new PoleKarty(Loc.T("pdf_available_until"), r.Wygenerowano.AddDays(30).ToString("dd.MM.yyyy"))
            }));

            if (!string.IsNullOrWhiteSpace(rap.Opis))
                col.Item().Element(x => Akapit(x, Loc.T("lbl_desc"), rap.Opis));

            if (!string.IsNullOrWhiteSpace(rap.Uwagi))
                col.Item().Element(x => Akapit(x, Loc.T("lbl_notes"), rap.Uwagi));

            col.Item().Element(x => ListaZmian(x, rap.ObiektId, r.Zmiany));

            if (r.Obiekt is { } obiekt)
                col.Item().Element(x => BlokObiektu(x, obiekt));
            else
                col.Item().Text(Loc.T("pdf_object_deleted", rap.ObiektId))
                    .FontColor(Colors.Grey.Darken1);
        });
    }

    private static void Akapit(IContainer c, string tytul, string tekst)
    {
        c.Column(col =>
        {
            col.Item().PaddingBottom(4).Text(tytul).FontSize(14).Bold();
            col.Item().Text(tekst);
        });
    }

    /// <summary>Lista zmian w stylu git: nagłówki ---/+++, bloki @@ pole @@, linie - (stara) i + (nowa).</summary>
    private static void ListaZmian(IContainer c, string obiektId, IReadOnlyList<Zmiana> zmiany)
    {
        c.Column(col =>
        {
            col.Item().PaddingBottom(4).Text(Loc.T("pdf_changes_n", zmiany.Count)).FontSize(14).Bold();

            if (zmiany.Count == 0)
            {
                col.Item().Text(Loc.T("pdf_no_changes")).FontColor(Colors.Grey.Darken1);
                return;
            }

            col.Item().Text(Loc.T("pdf_diff_before", obiektId)).FontSize(9).FontColor(Colors.Red.Darken2);
            col.Item().Text(Loc.T("pdf_diff_after", obiektId)).FontSize(9).FontColor(Colors.Green.Darken2);

            foreach (var z in zmiany)
            {
                col.Item().PaddingTop(6).Text($"@@ {z.Pole} @@").SemiBold().FontColor(Colors.Blue.Darken2);

                if (z.Stara is not null)
                    col.Item().Background(Colors.Red.Lighten4).PaddingHorizontal(4)
                        .Text($"- {z.Stara}").FontColor(Colors.Red.Darken3);

                if (z.Nowa is not null)
                    col.Item().Background(Colors.Green.Lighten4).PaddingHorizontal(4)
                        .Text($"+ {z.Nowa}").FontColor(Colors.Green.Darken3);
            }
        });
    }

    /// <summary>Aktualny stan obiektu: jego numer z kodem kreskowym, informacje, parametry (i urządzenia zestawu).</summary>
    private static void BlokObiektu(IContainer c, KartaDane k)
    {
        c.BorderTop(1.5f).BorderColor(Colors.Grey.Darken1).PaddingTop(8).Column(col =>
        {
            col.Spacing(10);
            col.Item().Text(Loc.T("pdf_object_state")).FontSize(14).Bold();

            col.Item().ShowEntire().Row(row =>
            {
                row.RelativeItem().Column(info =>
                {
                    info.Item().Text(k.Id).FontSize(16).Bold();
                    info.Item().Text(k.Rodzaj).FontSize(10).FontColor(Colors.Grey.Darken2);
                    info.Item().Text(k.Nazwa).FontSize(11).SemiBold();
                });

                row.ConstantItem(220).Column(kod =>
                {
                    kod.Item().Element(x => Kreski(x, k.Id, 34));
                    kod.Item().PaddingTop(2).AlignCenter().Text(k.Id).FontSize(8);
                });
            });

            col.Item().Element(x => Sekcja(x, Loc.T("lbl_info"), k.Pola, rozmiar: 11));
            col.Item().Element(x => Sekcja(x, Loc.T("lbl_params"), k.Parametry, Loc.T("pdf_no_params"), 11));

            if (k.Czlonkowie.Count > 0)
                col.Item().Element(x => CzlonkowieZKodami(x, k.Czlonkowie));
        });
    }

    /// <summary>Urządzenia zestawu, każde z własnym kodem kreskowym.</summary>
    private static void CzlonkowieZKodami(IContainer c, IReadOnlyList<Urzadzenie> lista)
    {
        c.Column(col =>
        {
            col.Item().PaddingBottom(4).Text(Loc.T("hdr_devices_in_set")).FontSize(14).Bold();

            col.Item().Table(t =>
            {
                t.ColumnsDefinition(k =>
                {
                    k.ConstantColumn(100);
                    k.RelativeColumn();
                    k.ConstantColumn(70);
                    k.ConstantColumn(220);
                });

                t.Header(h =>
                {
                    foreach (var naglowek in new[]
                                 { Loc.T("lbl_id"), Loc.T("lbl_name"), Loc.T("lbl_kind"), Loc.T("pdf_col_barcode") })
                        h.Cell().Element(Komorka).Text(naglowek).SemiBold();
                });

                foreach (var u in lista)
                {
                    t.Cell().Element(Komorka).Text(u.Id);
                    t.Cell().Element(Komorka).Text(u.Nazwa);
                    t.Cell().Element(Komorka).Text(u.RodzajNazwa ?? "—");
                    t.Cell().Element(Komorka).Element(x => Kreski(x, u.Id, 20));
                }
            });
        });
    }
}
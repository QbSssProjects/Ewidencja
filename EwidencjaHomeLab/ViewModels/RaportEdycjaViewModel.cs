using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Pdf;
using QuestPDF.Fluent;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Jedna linia podglądu listy zmian w stylu git.</summary>
public sealed record ZmianaLinia(string Tekst, IBrush Kolor);

/// <summary>Formularz raportu: opis informacji, podgląd zmian i trzy wyjścia: generuj, przełóż, odrzuć.</summary>
public partial class RaportEdycjaViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;
    private readonly long _id;

    public ObservableCollection<ZmianaLinia> Linie { get; } = new();
    public Pozycja[] Typy { get; } = TypyRaportu.Wszystkie;

    public event Action<RaportWynik>? Zamknij;

    [ObservableProperty] private string _naglowek = "";
    [ObservableProperty] private Pozycja? _typ;
    [ObservableProperty] private string _tytul = "";
    [ObservableProperty] private string _opis = "";
    [ObservableProperty] private string _wykonawca = "";
    [ObservableProperty] private string _uwagi = "";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Wolny))]
    private bool _zajety;

    public bool Wolny => !Zajety;

    public RaportEdycjaViewModel(InwentarzRepository repo, long raportId)
    {
        _repo = repo;
        _id = raportId;
    }

    public Task WczytajAsync()
    {
        return RunAsync(async () =>
        {
            var r = await _repo.RaportAsync(_id) ?? throw new InvalidOperationException(Loc.T("err_report_not_found"));
            var zmiany = await _repo.ZmianyRaportuAsync(_id);

            var nazwa = r.ObiektNazwa ?? Loc.T("deleted_obj");
            Naglowek = $"{r.ObiektId}  {nazwa}";
            Typ = Typy.FirstOrDefault(t => t.Kod == r.Typ) ?? Typy[^1];
            Tytul = r.Tytul.Length > 0 ? r.Tytul : $"{TypyRaportu.Nazwa(r.Typ)}: {nazwa}";
            Opis = r.Opis ?? "";
            Wykonawca = r.Wykonawca ?? "";
            Uwagi = r.Uwagi ?? "";

            Linie.Clear();
            foreach (var z in zmiany)
            {
                Linie.Add(new ZmianaLinia($"@@ {z.Pole} @@", Brushes.DodgerBlue));
                if (z.Stara is not null) Linie.Add(new ZmianaLinia($"- {z.Stara}", Brushes.IndianRed));
                if (z.Nowa is not null) Linie.Add(new ZmianaLinia($"+ {z.Nowa}", Brushes.MediumSeaGreen));
            }

            if (zmiany.Count == 0)
                Linie.Add(new ZmianaLinia(Loc.T("report_no_changes"), Brushes.Gray));
        });
    }

    /// <summary>Wykonuje akcję i mówi, czy się udała (błąd trafia do paska statusu).</summary>
    private async Task<bool> ProbujAsync(Func<Task> akcja)
    {
        var blad = false;

        await RunAsync(async () =>
        {
            try
            {
                await akcja();
            }
            catch
            {
                blad = true;
                throw;
            }
        });

        return !blad;
    }

    private Task ZapiszPolaAsync()
    {
        return _repo.ZapiszSzkicAsync(
            _id, Typ?.Kod ?? "zmiana", Tytul.Trim(), Nz(Opis), Nz(Wykonawca), Nz(Uwagi));
    }

    /// <summary>Zapisuje wpisane pola jako szkic (używane też przy zamknięciu okna krzyżykiem).</summary>
    public Task<bool> ProbujZapisacSzkicAsync()
    {
        return ProbujAsync(ZapiszPolaAsync);
    }

    [RelayCommand]
    private async Task Przeloz()
    {
        if (await ProbujZapisacSzkicAsync())
            Zamknij?.Invoke(RaportWynik.Przelozono);
    }

    [RelayCommand]
    private async Task Odrzuc()
    {
        if (await ProbujAsync(() => _repo.OdrzucSzkicAsync(_id)))
            Zamknij?.Invoke(RaportWynik.Odrzucono);
    }

    [RelayCommand]
    private async Task Generuj()
    {
        if (string.IsNullOrWhiteSpace(Tytul))
        {
            Status = Loc.T("st_enter_report_title");
            return;
        }

        Zajety = true;
        try
        {
            var ok = await ProbujAsync(async () =>
            {
                await ZapiszPolaAsync();
                await _repo.RezerwujNumerAsync(_id); // numer R/... potrzebny już w nagłówku PDF-a

                var raport = await _repo.RaportAsync(_id)
                             ?? throw new InvalidOperationException(Loc.T("err_report_not_found"));
                var zmiany = await _repo.ZmianyRaportuAsync(_id);
                var obiekt = await _repo.KartaObiektuAsync(raport.ObiektId);

                var dane = new RaportDane(raport, zmiany, obiekt, DateTime.Now);

                var pdf = await Task.Run(() =>
                {
                    using var strumien = new MemoryStream();
                    KartaPdf.UtworzRaport(dane).GeneratePdf(strumien);
                    return strumien.ToArray();
                });

                await _repo.ZakonczRaportAsync(_id, pdf);
            });

            if (ok) Zamknij?.Invoke(RaportWynik.Wygenerowano);
        }
        finally
        {
            Zajety = false;
        }
    }
}
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Panel raportów: przełożone szkice do uzupełnienia i gotowe PDF-y dostępne przez 30 dni.</summary>
public partial class RaportyViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;

    public ObservableCollection<Raport> Szkice { get; } = new();
    public ObservableCollection<Raport> Gotowe { get; } = new();

    [ObservableProperty] private Raport? _wybranySzkic;
    [ObservableProperty] private Raport? _wybranyGotowy;

    /// <summary>"Raporty (3)", gdy czekają przełożone szkice.</summary>
    public string NaglowekZakladki => Szkice.Count > 0 ? Loc.T("tab_reports_n", Szkice.Count) : Loc.T("tab_reports");

    public object Raporty { get; }

    public RaportyViewModel(InwentarzRepository repo)
    {
        _repo = repo;
        Loc.Instance.PropertyChanged +=
            (_, _) => OnPropertyChanged(nameof(NaglowekZakladki)); // nagłówek zakładki po zmianie języka
    }

    public Task OdswiezAsync()
    {
        return RunAsync(async () =>
        {
            var lista = await _repo.RaportyAsync();

            Szkice.Clear();
            Gotowe.Clear();
            foreach (var r in lista)
                (r.Gotowy ? Gotowe : Szkice).Add(r);

            OnPropertyChanged(nameof(NaglowekZakladki));
        });
    }

    [RelayCommand]
    private Task Odswiez()
    {
        return OdswiezAsync();
    }

    [RelayCommand]
    private Task OdrzucSzkic()
    {
        return RunAsync(async () =>
        {
            if (WybranySzkic is null) return;

            await _repo.OdrzucSzkicAsync(WybranySzkic.Id);
            await OdswiezAsync();
            Status = Loc.T("st_report_discarded");
        });
    }

    [RelayCommand]
    private Task UsunGotowy()
    {
        return RunAsync(async () =>
        {
            if (WybranyGotowy is null) return;

            await _repo.UsunRaportAsync(WybranyGotowy.Id);
            await OdswiezAsync();
            Status = Loc.T("st_report_deleted");
        });
    }

    /// <summary>PDF gotowego raportu z bazy; null, gdy raport wygasł lub nie istnieje.</summary>
    public async Task<(string Numer, byte[] Pdf)?> PobierzPdfAsync(long id)
    {
        (string Numer, byte[] Pdf)? wynik = null;

        await RunAsync(async () =>
        {
            wynik = await _repo.PdfRaportuAsync(id);
            if (wynik is null) Status = Loc.T("st_report_expired");
        });

        return wynik;
    }
}
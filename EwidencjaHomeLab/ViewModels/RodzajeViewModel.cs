using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>
/// Reprezentuje pojedynczy parametr wyświetlany na liście przypisań do rodzaju urządzenia.
/// Wiersz przechowuje identyfikator i etykietę parametru oraz obserwowalny stan zaznaczenia.
/// </summary>
/// <remarks>
/// Typ jest używany przez <see cref="RodzajeViewModel.Parametry"/>. Zmiana właściwości
/// <see cref="Przypisany"/> jest zgłaszana przez <see cref="ObservableObject"/>, dzięki czemu
/// interfejs powiązany z wierszem może odświeżyć zaznaczenie.
/// </remarks>
/// <example>
/// Utworzenie zaznaczonego wiersza parametru:
/// <code>
/// var wiersz = new ParametrPrzypisanieViewModel(12, "Pojemność [GB]", przypisany: true);
/// wiersz.Przypisany = false;
/// </code>
/// </example>
public partial class ParametrPrzypisanieViewModel : ObservableObject
{
    /// <summary>Pobiera identyfikator definicji parametru w repozytorium.</summary>
    public long ParametrId { get; }

    /// <summary>Pobiera etykietę parametru prezentowaną w interfejsie.</summary>
    public string Etykieta { get; }

    /// <summary>
    /// Określa, czy parametr jest przypisany do edytowanego rodzaju.
    /// CommunityToolkit.Mvvm generuje publiczną właściwość <c>Przypisany</c> oraz powiadomienia
    /// o zmianie jej wartości na podstawie tego pola.
    /// </summary>
    [ObservableProperty] private bool _przypisany;

    /// <summary>Tworzy wiersz listy przypisań parametru.</summary>
    /// <param name="parametrId">Identyfikator definicji parametru.</param>
    /// <param name="etykieta">Tekst widoczny dla użytkownika.</param>
    /// <param name="przypisany"><see langword="true"/>, jeśli parametr jest aktualnie przypisany.</param>
    /// <example>
    /// <code>var wiersz = new ParametrPrzypisanieViewModel(5, "Producent (Tekst)", false);</code>
    /// </example>
    public ParametrPrzypisanieViewModel(long parametrId, string etykieta, bool przypisany)
    {
        ParametrId = parametrId;
        Etykieta = etykieta;
        Przypisany = przypisany;
    }
}

/// <summary>
/// ViewModel ekranu zarządzania rodzajami urządzeń i przypisanymi do nich parametrami.
/// Udostępnia listę rodzajów, bieżący wybór, edytowaną nazwę, listę przypisań oraz polecenia
/// odświeżania, tworzenia, zapisywania i usuwania.
/// </summary>
/// <remarks>
/// Wbudowany rodzaj „Zestawy” można edytować wyłącznie w zakresie przypisanych parametrów;
/// jego nazwa jest zablokowana, a sam rodzaj nie może zostać usunięty. Operacje bazodanowe
/// są wykonywane przez <see cref="InwentarzRepository"/>, a błędy są prezentowane w odziedziczonej
/// właściwości <see cref="ViewModelBase.Status"/>.
/// </remarks>
/// <example>
/// Typowy przepływ: utworzenie ViewModelu z repozytorium skonfigurowanym przez aplikację,
/// wczytanie danych, wybranie trybu nowego rodzaju i zapis przez polecenie MVVM:
/// <code>
/// var viewModel = new RodzajeViewModel(repozytorium);
/// await viewModel.OdswiezAsync();
/// viewModel.NowyCommand.Execute(null);
/// viewModel.Nazwa = "Karta graficzna";
/// await viewModel.ZapiszCommand.ExecuteAsync(null);
/// </code>
/// </example>
public partial class RodzajeViewModel : ViewModelBase
{
    /// <summary>Repozytorium odpowiedzialne za odczyt i zapis rodzajów oraz ich parametrów.</summary>
    private readonly InwentarzRepository _repo;

    /// <summary>
    /// Numer najnowszego żądania wczytania parametrów. Starsze odpowiedzi asynchroniczne są
    /// pomijane, aby nie nadpisały listy odpowiadającej nowszemu wyborowi.
    /// </summary>
    private int _wersja;

    /// <summary>Pobiera obserwowalną listę rodzajów dostępnych do wyboru i edycji.</summary>
    public ObservableCollection<RodzajUrzadzenia> Lista { get; } = new();

    /// <summary>
    /// Pobiera listę edytowalnych parametrów dla wybranego rodzaju. Parametry z wbudowaną rolą
    /// (na przykład „Status”) nie są umieszczane na liście, ponieważ są obsługiwane niezależnie.
    /// </summary>
    public ObservableCollection<ParametrPrzypisanieViewModel> Parametry { get; } = new();

    /// <summary>
    /// Występuje po pomyślnym zapisaniu lub usunięciu rodzaju, aby odbiorcy mogli odświeżyć
    /// powiązane dane (na przykład listę rodzajów w innym ekranie).
    /// </summary>
    public event Action? Zmieniono;

    /// <summary>
    /// Pobiera lub ustawia aktualnie wybrany rodzaj. Zmiana wyboru aktualizuje nazwę edytora
    /// i rozpoczyna asynchroniczne wczytywanie przypisań parametrów.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NazwaZablokowana))]
    [NotifyPropertyChangedFor(nameof(MoznaUsunac))]
    private RodzajUrzadzenia? _wybrany;

    /// <summary>
    /// Pobiera lub ustawia nazwę edytowanego rodzaju. Dla nowego rodzaju wartość jest
    /// przycinana z białych znaków przed zapisem.
    /// </summary>
    [ObservableProperty] private string _nazwa = "";

    /// <summary>
    /// Określa, czy edytor nazwy powinien być zablokowany. Zwraca <see langword="true"/>
    /// wyłącznie dla wybranego rodzaju wbudowanego.
    /// </summary>
    public bool NazwaZablokowana => Wybrany is { Wbudowany: true };

    /// <summary>
    /// Określa, czy można usunąć wybrany rodzaj. Zwraca <see langword="false"/> dla braku
    /// wyboru i dla rodzaju wbudowanego.
    /// </summary>
    public bool MoznaUsunac => Wybrany is { Wbudowany: false };

    public object Rodzaje { get; }

    /// <summary>Tworzy ViewModel i przypisuje repozytorium używane przez jego operacje.</summary>
    /// <param name="repo">Skonfigurowane repozytorium inwentarza; nie może być <see langword="null"/>.</param>
    /// <example>
    /// <code>
    /// var viewModel = new RodzajeViewModel(repozytorium);
    /// await viewModel.OdswiezAsync();
    /// </code>
    /// </example>
    public RodzajeViewModel(InwentarzRepository repo)
    {
        _repo = repo;
    }

    /// <summary>
    /// Callback generowany przez CommunityToolkit.Mvvm, uruchamiany po zmianie właściwości
    /// <see cref="Wybrany"/>. Synchronizuje nazwę edytora i zleca wczytanie parametrów nowego wyboru.
    /// </summary>
    /// <param name="value">Nowo wybrany rodzaj lub <see langword="null"/> dla pustego wyboru.</param>
    partial void OnWybranyChanged(RodzajUrzadzenia? value)
    {
        Nazwa = value?.Nazwa ?? "";
        _ = LadujParametryAsync(value?.Id);
    }

    /// <summary>
    /// Ponownie wczytuje listę przypisań dla bieżącego wyboru. Należy wywołać tę metodę
    /// po dodaniu lub usunięciu definicji parametru, aby odzwierciedlić aktualny katalog.
    /// </summary>
    /// <returns>Zadanie kończące się po zakończeniu wczytywania.</returns>
    /// <example>
    /// <code>await viewModel.PrzeladujParametryAsync();</code>
    /// </example>
    public Task PrzeladujParametryAsync()
    {
        return LadujParametryAsync(Wybrany?.Id);
    }

    /// <summary>
    /// Pobiera definicje parametrów i przypisania wskazanego rodzaju, a następnie odtwarza
    /// kolekcję wierszy widoku. Wynik starszego, równolegle rozpoczętego odczytu jest pomijany.
    /// Parametry wbudowane, oznaczone niepustą rolą, są wykluczane z listy zaznaczeń.
    /// </summary>
    /// <param name="rodzajId">Identyfikator rodzaju do odczytu albo <see langword="null"/> dla pustego wyboru.</param>
    /// <returns>Zadanie reprezentujące odczyt; błędy obsługuje <see cref="ViewModelBase.RunAsync(Func{Task}, string?)"/>.</returns>
    private Task LadujParametryAsync(long? rodzajId)
    {
        return RunAsync(async () =>
        {
            var wersja = ++_wersja;
            var definicje = await _repo.DefinicjeAsync();
            var przypisane = rodzajId is { } id ? await _repo.ParametryRodzajuAsync(id) : new HashSet<long>();

            if (wersja != _wersja) return;

            Parametry.Clear();

            // parametr wbudowany (Status) jest zawsze włączony, więc nie ma go na liście zaznaczeń
            foreach (var d in definicje.Where(d => d.Rola is null))
                Parametry.Add(new ParametrPrzypisanieViewModel(d.Id, d.Etykieta, przypisane.Contains(d.Id)));
        });
    }

    /// <summary>
    /// Pobiera rodzaje z repozytorium, odtwarza <see cref="Lista"/>, opcjonalnie zaznacza
    /// rodzaj o podanym identyfikatorze i wczytuje jego parametry.
    /// </summary>
    /// <param name="wybierzId">Identyfikator rodzaju do zaznaczenia; <see langword="null"/> czyści wybór.</param>
    /// <returns>Zadanie kończące się po odświeżeniu listy i parametrów.</returns>
    /// <example>
    /// <code>
    /// await viewModel.OdswiezAsync();            // wczytaj listę bez zaznaczenia
    /// await viewModel.OdswiezAsync(rodzajId);    // wczytaj i zaznacz wskazany rodzaj
    /// </code>
    /// </example>
    public Task OdswiezAsync(long? wybierzId = null)
    {
        return RunAsync(async () =>
        {
            var rodzaje = await _repo.RodzajeAsync();

            Lista.Clear();
            foreach (var r in rodzaje) Lista.Add(r);

            Wybrany = wybierzId is null ? null : Lista.FirstOrDefault(r => r.Id == wybierzId);
            await LadujParametryAsync(Wybrany?.Id);
        });
    }

    /// <summary>
    /// Implementacja polecenia <c>OdswiezCommand</c>. Odświeża dane i próbuje zachować
    /// identyfikator aktualnie wybranego rodzaju.
    /// </summary>
    /// <returns>Zadanie wykonania odświeżenia.</returns>
    [RelayCommand]
    private Task Odswiez()
    {
        return OdswiezAsync(Wybrany?.Id);
    }

    /// <summary>
    /// Implementacja polecenia <c>NowyCommand</c>. Czyści wybór, nazwę i komunikat statusu
    /// oraz przygotowuje pustą listę przypisań do utworzenia nowego rodzaju.
    /// </summary>
    [RelayCommand]
    private void Nowy()
    {
        Wybrany = null;
        Nazwa = "";
        Status = "";
        _ = LadujParametryAsync(null);
    }

    /// <summary>
    /// Implementacja polecenia <c>ZapiszCommand</c>. Tworzy rodzaj, aktualizuje jego nazwę
    /// (z wyjątkiem rodzaju wbudowanego), zapisuje zaznaczone parametry i odświeża widok.
    /// Pusta nazwa powoduje wyświetlenie komunikatu w <see cref="ViewModelBase.Status"/>
    /// bez wykonania zapisu. Po udanym zapisie występuje zdarzenie <see cref="Zmieniono"/>.
    /// </summary>
    /// <returns>Zadanie zapisu; błędy bazy są przechwytywane przez <see cref="ViewModelBase.RunAsync(Func{Task}, string?)"/>.</returns>
    /// <example>
    /// <code>
    /// viewModel.NowyCommand.Execute(null);
    /// viewModel.Nazwa = "Pamięć RAM";
    /// await viewModel.ZapiszCommand.ExecuteAsync(null);
    /// </code>
    /// </example>
    [RelayCommand]
    private Task Zapisz()
    {
        return RunAsync(async () =>
        {
            var wbudowany = Wybrany is { Wbudowany: true };
            var nazwa = wbudowany ? Wybrany!.Nazwa : Nazwa.Trim();

            if (nazwa.Length == 0)
            {
                Status = Loc.T("st_enter_kind_name");
                return;
            }

            long id;
            if (Wybrany is null)
            {
                id = await _repo.DodajRodzajAsync(nazwa);
            }
            else
            {
                id = Wybrany.Id;
                if (!wbudowany) await _repo.ZmienRodzajAsync(id, nazwa); // wbudowanemu zmieniamy tylko parametry
            }

            var zaznaczone = Parametry.Where(p => p.Przypisany).Select(p => p.ParametrId).ToList();
            await _repo.UstawParametryRodzajuAsync(id, zaznaczone);

            await OdswiezAsync(id);
            Zmieniono?.Invoke();
            Status = Loc.T("st_kind_saved", nazwa);
        });
    }

    /// <summary>
    /// Implementacja polecenia <c>UsunCommand</c>. Usuwa wyłącznie wybrany rodzaj niebędący
    /// rodzajem wbudowanym, odświeża listę i zgłasza <see cref="Zmieniono"/>. Usunięcie rodzaju
    /// nie usuwa urządzeń, które były do niego przypisane.
    /// </summary>
    /// <returns>Zadanie wykonania usunięcia; gdy nie można usunąć bieżącego wyboru, kończy się bez zmian.</returns>
    /// <example>
    /// <code>await viewModel.UsunCommand.ExecuteAsync(null);</code>
    /// </example>
    [RelayCommand]
    private Task Usun()
    {
        return RunAsync(async () =>
        {
            if (Wybrany is not { Wbudowany: false } rodzaj) return;

            await _repo.UsunRodzajAsync(rodzaj.Id); // urządzenia zostają, tracą tylko rodzaj
            await OdswiezAsync();
            Zmieniono?.Invoke();
            Status = Loc.T("st_kind_deleted", rodzaj.Nazwa);
        });
    }
}
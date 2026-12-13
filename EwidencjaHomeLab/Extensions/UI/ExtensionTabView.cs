using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.Manager;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.Extensions.UI;

/// <summary>
/// Widok zakładki rozszerzenia: tabela z własnej tabeli rozszerzenia (kolumny, paski, próbki koloru i plakietki wg manifestu),
/// zaznaczanie wiersza, dwuklik = akcja z rolą "edit", stronicowanie i przyciski akcji. Błąd zostaje w tej zakładce.
/// </summary>
public sealed class ExtensionTabView : UserControl
{
    private const int PageSize = 100;
    private static readonly IBrush SelectedBrush = new SolidColorBrush(Color.FromArgb(70, 0x2F, 0x80, 0xED));
    private static readonly Regex IsoTimestamp = new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}", RegexOptions.Compiled);

    private readonly ExtensionTabRegistration _tab;
    private readonly Func<string, ExtensionQueryRequest, Task<ExtensionRowsDto?>> _load;
    private readonly Func<string, string, IReadOnlyDictionary<string, JsonElement>?, Task<ActionResult>> _run;
    private readonly TextBlock _info = new() { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 };
    private readonly Button _prev = new() { Content = "◀" };
    private readonly Button _next = new() { Content = "▶" };
    private readonly ContentControl _body = new();
    private readonly List<(ExtensionActionDefinition Action, Button Button)> _actions = new();
    private readonly List<Border> _rowBorders = new();
    private ExtensionRowsDto? _rows;
    private int _offset;
    private int _selected = -1;
    private bool _busy;
    private readonly Button _all = new() { Content = Loc.T("ext_tab_show_all"), IsVisible = false };

    /// <summary>Filtr po rekordzie znalezionym wyszukiwarką; null = pełna lista.</summary>
    private IReadOnlyList<QueryFilter>? _focus;


    public ExtensionTabView(
        ExtensionTabRegistration tab,
        Func<string, ExtensionQueryRequest, Task<ExtensionRowsDto?>> load,
        Func<string, string, IReadOnlyDictionary<string, JsonElement>?, Task<ActionResult>> runAction)
    {
        _tab = tab;
        _load = load;
        _run = runAction;

        var refresh = new Button { Content = Loc.T("btn_refresh") };
        refresh.Click += async (_, _) => await LoadAsync();
        _all.Click += async (_, _) =>
        {
            _focus = null;
            _offset = 0;
            await LoadAsync();
        };

        _prev.Click += async (_, _) =>
        {
            _offset = Math.Max(0, _offset - PageSize);
            await LoadAsync();
        };
        _next.Click += async (_, _) =>
        {
            _offset += PageSize;
            await LoadAsync();
        };

        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };

        void AddToBar(Control c)
        {
            c.Margin = new Thickness(0, 0, 8, 4);
            bar.Children.Add(c);
        }

        AddToBar(refresh);
        AddToBar(_all);
        AddToBar(_prev);
        AddToBar(_next);
        foreach (var action in tab.Actions)
        {
            var captured = action;
            var button = new Button { Content = ExtensionLoc.Instance.Resolve(_tab.OwnerId, action.Title) };
            button.Click += async (_, _) => await RunAsync(captured);
            _actions.Add((action, button));
            AddToBar(button);
        }

        AddToBar(_info);

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        dock.Children.Add(
            new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _body });
        Content = dock;

        UpdateButtons();
        AttachedToVisualTree += async (_, _) => await LoadAsync();
    }

    /// <summary>
    /// Pokazuje wyłącznie rekord o podanym identyfikatorze (wynik wyszukiwarki); przycisk „Pokaż wszystkie” przywraca listę.
    /// Gdy zakładka jest już widoczna, wczytuje się od razu; w przeciwnym razie zrobi to zdarzenie dołączenia do drzewa.
    /// </summary>
    public void ShowRecord(string column, string value)
    {
        _focus = new[] { new QueryFilter(column, QueryOps.Eq, JsonSerializer.SerializeToElement(value)) };
        _offset = 0;
        if (VisualRoot is not null) _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        _info.Text = Loc.T("st_loading");
        try
        {
            var rows = await _load(_tab.OwnerId,
                new ExtensionQueryRequest(_tab.Table, _focus, _tab.OrderBy, PageSize, _offset));
            _rows = rows;
            _selected = -1;

            if (rows is null)
            {
                Show(Loc.T("ext_tab_no_table", _tab.Table));
                return;
            }

            _body.Content = BuildTable(rows);
            _all.IsVisible = _focus is not null;
            if (_focus is not null && rows.Rows.Count == 1) Select(0); // akcje wiersza (np. edycja) od razu dostępne

            _prev.IsEnabled = _offset > 0;
            _next.IsEnabled = rows.Rows.Count == PageSize;
            _info.Text = Loc.T("ext_tab_info", _tab.OwnerName, _offset + (rows.Rows.Count == 0 ? 0 : 1),
                _offset + rows.Rows.Count);
        }
        catch (Exception ex)
        {
            _rows = null;
            Show(Loc.T("ext_tab_error", ex.Message == "no_database" ? Loc.T("st_no_conn") : ex.Message));
        }
        finally
        {
            UpdateButtons();
        }
    }

    private async Task RunAsync(ExtensionActionDefinition action)
    {
        if (_busy) return;

        IReadOnlyDictionary<string, JsonElement>? key = null;
        if (action.Scope == "row")
        {
            key = SelectedKey();
            if (key is null) return;
        }

        _busy = true;
        UpdateButtons();
        string? message = null;
        try
        {
            var result = await _run(_tab.OwnerId, action.Id, key);
            if (result.ErrorCode != "cancelled")
                message = result.Success
                    ? result.Message
                    : Loc.T("ext_action_failed", result.Message ?? result.ErrorCode);
            if (result.Success && result.Refresh) await LoadAsync();
        }
        catch (Exception ex)
        {
            message = Loc.T("ext_action_failed", ex.Message);
        }
        finally
        {
            _busy = false;
            UpdateButtons();
        }

        if (message is not null) _info.Text = message;
    }

    private void UpdateButtons()
    {
        foreach (var (action, button) in _actions)
            button.IsEnabled = !_busy && _rows is not null && (action.Scope != "row" || _selected >= 0);
    }

    private IReadOnlyDictionary<string, JsonElement>? SelectedKey()
    {
        if (_rows is null || _selected < 0 || _selected >= _rows.Rows.Count ||
            _rows.PrimaryKey is not { Count: > 0 } pk) return null;

        var row = _rows.Rows[_selected];
        var key = new Dictionary<string, JsonElement>();
        foreach (var column in pk)
        {
            if (!row.TryGetValue(column, out var value)) return null;
            key[column] = value;
        }

        return key;
    }

    private void Select(int index)
    {
        _selected = index;
        for (var i = 0; i < _rowBorders.Count; i++)
            _rowBorders[i].Background = i == index ? SelectedBrush : Brushes.Transparent;
        UpdateButtons();
    }

    private void Show(string message)
    {
        _body.Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        _info.Text = "";
        _prev.IsEnabled = _next.IsEnabled = false;
    }

    private Control BuildTable(ExtensionRowsDto rows)
    {
        _rowBorders.Clear();
        if (rows.Rows.Count == 0) return new TextBlock { Text = Loc.T("ext_tab_empty"), Margin = new Thickness(4) };

        var shown = _tab.Columns is { Count: > 0 } configured
            ? configured.Where(c => rows.Columns.Contains(c.Column)).ToList()
            : rows.Columns.Select(c => new ExtensionTabColumn(c)).ToList();

        var grid = new Grid();
        foreach (var _ in shown) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (var i = 0; i <= rows.Rows.Count; i++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        // warstwa tła wiersza: klik = zaznaczenie, dwuklik = akcja z rolą "edit"
        for (var r = 0; r < rows.Rows.Count; r++)
        {
            var index = r;
            var back = new Border { Background = Brushes.Transparent };
            Grid.SetRow(back, r + 1);
            Grid.SetColumnSpan(back, Math.Max(1, shown.Count));
            back.PointerPressed += (_, _) => Select(index);
            back.DoubleTapped += (_, _) =>
            {
                Select(index);
                if (_actions.FirstOrDefault(a => a.Action.Role == "edit") is { Action: { } edit }) _ = RunAsync(edit);
            };
            grid.Children.Add(back);
            _rowBorders.Add(back);
        }

        for (var c = 0; c < shown.Count; c++)
        {
            var header = new TextBlock
            {
                Text = ExtensionLoc.Instance.Resolve(_tab.OwnerId, shown[c].Header ?? shown[c].Column),
                Margin = new Thickness(6, 3), IsHitTestVisible = false
            };
            Grid.SetRow(header, 0);
            Grid.SetColumn(header, c);
            grid.Children.Add(header);
        }

        for (var r = 0; r < rows.Rows.Count; r++)
        for (var c = 0; c < shown.Count; c++)
        {
            var cell = BuildCell(shown[c], rows.Rows[r]);
            cell.IsHitTestVisible = false;
            Grid.SetRow(cell, r + 1);
            Grid.SetColumn(cell, c);
            grid.Children.Add(cell);
        }

        return grid;
    }

    private static Control BuildCell(ExtensionTabColumn col, IReadOnlyDictionary<string, JsonElement> row)
    {
        row.TryGetValue(col.Column, out var value);
        var text = Format(value, col.Format);

        switch (col.Render)
        {
            case ColumnRenders.Progress:
            {
                var percent = value.ValueKind == JsonValueKind.Number ? Math.Clamp(value.GetDouble(), 0, 100) : 0;
                var label = col.TextColumn is not null && row.TryGetValue(col.TextColumn, out var t)
                    ? Format(t, null)
                    : $"{percent:0}%";
                var bar = new ProgressBar
                {
                    Minimum = 0, Maximum = 100, Value = percent, Width = 110, Height = 12,
                    Foreground = ResolveBrush(col, row, col.ColorBy, "#43A047"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var panel = new StackPanel
                    { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(6, 3) };
                panel.Children.Add(bar);
                panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                return panel;
            }
            case ColumnRenders.Color:
            {
                var label = col.TextColumn is not null && row.TryGetValue(col.TextColumn, out var t)
                    ? Format(t, null)
                    : text;
                var swatch = new Border
                {
                    Width = 16, Height = 16, CornerRadius = new CornerRadius(3), BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(1),
                    Background = Color.TryParse(text, out var color) ? new SolidColorBrush(color) : Brushes.Transparent
                };
                var panel = new StackPanel
                    { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(6, 3) };
                panel.Children.Add(swatch);
                panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                return panel;
            }
            case ColumnRenders.Badge:
                return new Border
                {
                    Margin = new Thickness(6, 3), Padding = new Thickness(8, 2), CornerRadius = new CornerRadius(8),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Background = ResolveBrush(col, row, col.ColorBy ?? col.Column, "#757575"),
                    Child = new TextBlock { Text = text, Foreground = Brushes.White, FontSize = 12 }
                };
            default:
                return new TextBlock
                {
                    Text = text.Length > 200 ? text[..200] + "…" : text, Margin = new Thickness(6, 3), MaxWidth = 360,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
        }
    }

    private static IBrush ResolveBrush(ExtensionTabColumn col, IReadOnlyDictionary<string, JsonElement> row,
        string? keyColumn, string fallback)
    {
        var key = keyColumn is not null && row.TryGetValue(keyColumn, out var k) ? Format(k, null) : null;
        string? hex = null;
        if (col.Colors is not null)
        {
            if (key is not null && col.Colors.TryGetValue(key, out var exact)) hex = exact;
            else if (col.Colors.TryGetValue("*", out var any)) hex = any;
        }

        return Color.TryParse(hex ?? fallback, out var color) ? new SolidColorBrush(color) : Brushes.Gray;
    }

    private static string Format(JsonElement v, string? format)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return "";
            case JsonValueKind.True:
                return "✓";
            case JsonValueKind.False:
                return "—";
            case JsonValueKind.Number:
                return format is not null && v.TryGetDecimal(out var d)
                    ? d.ToString(format, CultureInfo.CurrentCulture)
                    : v.GetRawText();
            case JsonValueKind.String:
            {
                var s = v.GetString() ?? "";
                if (IsoTimestamp.IsMatch(s) && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var dto))
                    return dto.TimeOfDay == TimeSpan.Zero
                        ? dto.ToString(format ?? "yyyy-MM-dd", CultureInfo.InvariantCulture) // kolumna typu date
                        : dto.ToLocalTime().ToString(format ?? "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                return s;
            }
            default:
                return v.GetRawText();
        }
    }
}

using System.Text.Json;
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
/// Widok zakładki rozszerzenia budowany w całości przez hosta: tabela z własnej tabeli rozszerzenia, zaznaczanie wiersza,
/// stronicowanie oraz przyciski akcji zadeklarowanych w manifeście. Błąd zostaje w tej zakładce.
/// </summary>
public sealed class ExtensionTabView : UserControl
{
    private const int PageSize = 100;
    private static readonly IBrush SelectedBrush = new SolidColorBrush(Color.FromArgb(70, 0x2F, 0x80, 0xED));

    private readonly ExtensionTabRegistration _tab;
    private readonly Func<string, ExtensionRowsRequest, Task<ExtensionRowsDto?>> _load;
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

    public ExtensionTabView(
        ExtensionTabRegistration tab,
        Func<string, ExtensionRowsRequest, Task<ExtensionRowsDto?>> load,
        Func<string, string, IReadOnlyDictionary<string, JsonElement>?, Task<ActionResult>> runAction)
    {
        _tab = tab;
        _load = load;
        _run = runAction;

        var refresh = new Button { Content = Loc.T("btn_refresh") };
        refresh.Click += async (_, _) => await LoadAsync();
        _prev.Click += async (_, _) => { _offset = Math.Max(0, _offset - PageSize); await LoadAsync(); };
        _next.Click += async (_, _) => { _offset += PageSize; await LoadAsync(); };

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(refresh);
        bar.Children.Add(_prev);
        bar.Children.Add(_next);

        foreach (var action in tab.Actions)
        {
            var captured = action;
            var button = new Button { Content = ExtensionLoc.Instance.Resolve(tab.OwnerId, action.Title) };
            button.Click += async (_, _) => await RunAsync(captured);
            _actions.Add((action, button));
            bar.Children.Add(button);
        }

        bar.Children.Add(_info);

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        dock.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _body
        });
        Content = dock;

        UpdateButtons();
        AttachedToVisualTree += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _info.Text = Loc.T("st_loading");
        try
        {
            var rows = await _load(_tab.OwnerId, new ExtensionRowsRequest(_tab.Table, PageSize, _offset, _tab.OrderBy));
            _rows = rows;
            _selected = -1;

            if (rows is null)
            {
                Show(Loc.T("ext_tab_no_table", _tab.Table));
                return;
            }

            _body.Content = BuildTable(rows);
            _prev.IsEnabled = _offset > 0;
            _next.IsEnabled = rows.Rows.Count == PageSize;
            _info.Text = Loc.T("ext_tab_info", _tab.OwnerName, _offset + (rows.Rows.Count == 0 ? 0 : 1), _offset + rows.Rows.Count);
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
                message = result.Success ? result.Message : Loc.T("ext_action_failed", result.Message ?? result.ErrorCode);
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
        if (_rows is null || _selected < 0 || _selected >= _rows.Rows.Count || _rows.PrimaryKey is not { Count: > 0 } pk) return null;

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
        for (var i = 0; i < _rowBorders.Count; i++) _rowBorders[i].Background = i == index ? SelectedBrush : Brushes.Transparent;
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

        var grid = new Grid();
        foreach (var _ in rows.Columns) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (var i = 0; i <= rows.Rows.Count; i++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        // warstwa tła wiersza (klik = zaznaczenie); teksty są nad nią i nie przechwytują kliknięć
        for (var r = 0; r < rows.Rows.Count; r++)
        {
            var index = r;
            var back = new Border { Background = Brushes.Transparent };
            Grid.SetRow(back, r + 1);
            Grid.SetColumnSpan(back, Math.Max(1, rows.Columns.Count));
            back.PointerPressed += (_, _) => Select(index);
            grid.Children.Add(back);
            _rowBorders.Add(back);
        }

        for (var c = 0; c < rows.Columns.Count; c++)
            Cell(grid, 0, c, rows.Columns[c], FontWeight.SemiBold);

        for (var r = 0; r < rows.Rows.Count; r++)
        for (var c = 0; c < rows.Columns.Count; c++)
            Cell(grid, r + 1, c, rows.Rows[r].TryGetValue(rows.Columns[c], out var v) ? Text(v) : "", FontWeight.Normal);

        return grid;
    }

    private static void Cell(Grid grid, int row, int col, string text, FontWeight weight)
    {
        var t = new TextBlock
        {
            Text = text.Length > 200 ? text[..200] + "…" : text, FontWeight = weight, Margin = new Thickness(6, 3), MaxWidth = 360,
            TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false
        };
        Grid.SetRow(t, row);
        Grid.SetColumn(t, col);
        grid.Children.Add(t);
    }

    private static string Text(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        JsonValueKind.String => v.GetString() ?? "",
        _ => v.GetRawText()
    };
}
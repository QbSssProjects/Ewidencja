using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.Extensions.UI;

/// <summary>
/// Widok zakładki rozszerzenia budowany w całości przez hosta: tabela tylko do odczytu z własnej tabeli rozszerzenia,
/// stronicowanie i odświeżanie. Błąd ładowania danych zostaje w tej zakładce (nie wpływa na resztę okna).
/// </summary>
public sealed class ExtensionTabView : UserControl
{
    private const int PageSize = 100;

    private readonly ExtensionTabRegistration _tab;
    private readonly Func<string, ExtensionRowsRequest, Task<ExtensionRowsDto?>> _load;
    private readonly TextBlock _info = new() { VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 };
    private readonly Button _prev = new() { Content = "◀" };
    private readonly Button _next = new() { Content = "▶" };
    private readonly ContentControl _body = new();
    private int _offset;

    public ExtensionTabView(ExtensionTabRegistration tab, Func<string, ExtensionRowsRequest, Task<ExtensionRowsDto?>> load)
    {
        _tab = tab;
        _load = load;

        var refresh = new Button { Content = Loc.T("btn_refresh") };
        refresh.Click += async (_, _) => await LoadAsync();
        _prev.Click += async (_, _) => { _offset = Math.Max(0, _offset - PageSize); await LoadAsync(); };
        _next.Click += async (_, _) => { _offset += PageSize; await LoadAsync(); };

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        bar.Children.Add(refresh);
        bar.Children.Add(_prev);
        bar.Children.Add(_next);
        bar.Children.Add(_info);

        var dock = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);
        dock.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = _body
        });
        Content = dock;

        AttachedToVisualTree += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _info.Text = Loc.T("st_loading");
        try
        {
            var rows = await _load(_tab.OwnerId, new ExtensionRowsRequest(_tab.Table, PageSize, _offset));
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
            Show(Loc.T("ext_tab_error", ex.Message == "no_database" ? Loc.T("st_no_conn") : ex.Message));
        }
    }

    private void Show(string message)
    {
        _body.Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        _info.Text = "";
        _prev.IsEnabled = _next.IsEnabled = false;
    }

    private static Control BuildTable(ExtensionRowsDto rows)
    {
        if (rows.Rows.Count == 0) return new TextBlock { Text = Loc.T("ext_tab_empty"), Margin = new Thickness(4) };

        var grid = new Grid();
        foreach (var _ in rows.Columns) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (var i = 0; i <= rows.Rows.Count; i++) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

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
            TextTrimming = TextTrimming.CharacterEllipsis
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

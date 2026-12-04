using System.Collections;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.Extensions.UI;

/// <summary>
/// Siatka rysowana z <see cref="ExtensionGrid"/>: nagłówek + lista wierszy, kolumny pochodzą z modelu.
/// Kontrolki komórek tworzy WYŁĄCZNIE host, na podstawie dozwolonych rendererów (tekst, kod kreskowy).
/// </summary>
public sealed class SiatkaRozszerzalna : UserControl
{
    public static readonly StyledProperty<ExtensionGrid?> ModelProperty =
        AvaloniaProperty.Register<SiatkaRozszerzalna, ExtensionGrid?>(nameof(Model));

    public static readonly StyledProperty<IEnumerable?> WierszeProperty =
        AvaloniaProperty.Register<SiatkaRozszerzalna, IEnumerable?>(nameof(Wiersze));

    public static readonly StyledProperty<GridRow?> WybranyProperty =
        AvaloniaProperty.Register<SiatkaRozszerzalna, GridRow?>(nameof(Wybrany),
            defaultBindingMode: BindingMode.TwoWay);

    private readonly StackPanel _header = new() { Orientation = Orientation.Horizontal };
    private readonly ListBox _list = new();
    private bool _sync;

    public SiatkaRozszerzalna()
    {
        // wiersz bez wewnętrznego odstępu: kolumny nagłówka i komórek zaczynają się w tym samym miejscu
        _list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(PaddingProperty, new Thickness(0)) }
        });

        _list.SelectionChanged += (_, _) =>
        {
            if (_sync) return;

            _sync = true;
            try
            {
                Wybrany = _list.SelectedItem as GridRow;
            }
            finally
            {
                _sync = false;
            }
        };

        var frame = new Border
            { BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = Brushes.Gray, Child = _header };
        var layout = new DockPanel();
        DockPanel.SetDock(frame, Dock.Top);
        layout.Children.Add(frame);
        layout.Children.Add(_list);

        Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = layout
        };
    }

    public ExtensionGrid? Model
    {
        get => GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public IEnumerable? Wiersze
    {
        get => GetValue(WierszeProperty);
        set => SetValue(WierszeProperty, value);
    }

    public GridRow? Wybrany
    {
        get => GetValue(WybranyProperty);
        set => SetValue(WybranyProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ModelProperty)
        {
            if (change.OldValue is ExtensionGrid old) old.ColumnsChanged -= Rebuild;
            if (change.NewValue is ExtensionGrid current) current.ColumnsChanged += Rebuild;
            Rebuild();
        }
        else if (change.Property == WierszeProperty)
        {
            _list.ItemsSource = change.NewValue as IEnumerable;
            Select(Wybrany); // kolejność wiązań w XAML-u nie jest gwarantowana
        }
        else if (change.Property == WybranyProperty && !_sync)
        {
            Select(change.NewValue as GridRow);
        }
    }

    private void Select(GridRow? row)
    {
        _sync = true;
        try
        {
            _list.SelectedItem = row;
        }
        finally
        {
            _sync = false;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Loc.Instance.PropertyChanged += OnLanguageChanged;
        Rebuild();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Loc.Instance.PropertyChanged -= OnLanguageChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(Rebuild);
    }

    private void Rebuild()
    {
        var model = Model;
        var columns = model?.Columns ?? Array.Empty<GridColumn>();

        _header.Children.Clear();
        foreach (var c in columns)
        {
            string header;
            try
            {
                header = c.Header() ?? "";
            }
            catch
            {
                header = "?";
            }

            _header.Children.Add(new Border
            {
                Width = c.Width,
                Padding = new Thickness(6, 4),
                Child = new TextBlock
                    { Text = header, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }
            });
        }

        // nowy szablon = kontenery wierszy powstają od nowa z aktualnym zestawem kolumn
        _list.ItemTemplate = new FuncDataTemplate<GridRow>((row, _) =>
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            if (row is null || model is null) return line;

            foreach (var c in columns)
                line.Children.Add(new Border
                {
                    Width = c.Width,
                    Padding = new Thickness(6, 3),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = Cell(model, c, row)
                });

            return line;
        });
    }

    private static Control Cell(ExtensionGrid model, GridColumn column, GridRow row)
    {
        var text = model.CellText(column, row);

        if (column.Renderer == CellRenderer.Barcode)
            try
            {
                var panel = new StackPanel { Spacing = 2 };
                panel.Children.Add(new KodKreskowyControl(Kod128.Moduly(text))
                {
                    Width = Math.Max(40, column.Width - 12),
                    Height = column.BarcodeHeight,
                    HorizontalAlignment = HorizontalAlignment.Left
                });

                if (column.ShowText)
                    panel.Children.Add(new TextBlock
                        { Text = text, FontSize = 10, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });

                return panel;
            }
            catch
            {
                // wartość, której CODE_128 nie potrafi zakodować: pokazujemy sam tekst
            }

        return new TextBlock
        {
            Text = text, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        };
    }
}
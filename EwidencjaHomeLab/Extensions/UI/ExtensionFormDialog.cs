using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.Manager;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.Extensions.UI;

/// <summary>Formularz budowany z deklaracji rozszerzenia. Zwraca ExtensionFormSubmission albo null (anulowano).</summary>
public sealed class ExtensionFormDialog : Window
{
    private readonly record struct FieldResult(JsonElement? Value, string? Error);

    private static readonly string[] Palette =
    {
        "#000000", "#FFFFFF", "#808080", "#E53935", "#FB8C00", "#FDD835", "#43A047", "#1E88E5", "#8E24AA", "#6D4C41"
    };

    private readonly ExtensionFormRequest _request;
    private readonly List<(ResolvedField Field, TextBlock Error, Func<FieldResult> Read)> _fields = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly Button _ok;

    public ExtensionFormDialog(ExtensionFormRequest request)
    {
        _request = request;
        Title = $"{request.Form.Title} — {request.ExtensionName}";
        Width = 480;
        MaxHeight = 760;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var panel = new StackPanel { Spacing = 10, Margin = new Thickness(16) };
        foreach (var field in request.Fields) panel.Children.Add(BuildField(field));

        _ok = new Button { Content = request.Form.SubmitLabel ?? Loc.T("ext_form_submit"), IsDefault = true };
        _ok.Click += (_, _) => Submit();
        var cancel = new Button { Content = Loc.T("btn_cancel"), IsCancel = true };
        cancel.Click += (_, _) => Close(null);

        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8,
            Children = { cancel, _ok }
        });

        Content = new ScrollViewer { Content = panel };
        Closed += (_, _) => _cts.Cancel();
    }

    private void Submit()
    {
        var values = new Dictionary<string, JsonElement>();
        var valid = true;
        foreach (var (field, error, read) in _fields)
        {
            var result = read();
            if (result.Error is not null)
            {
                Show(error, result.Error);
                valid = false;
                continue;
            }

            error.IsVisible = false;
            if (result.Value is { } value) values[field.Field.Id] = value;
        }

        if (valid) Close(new ExtensionFormSubmission(values));
    }

    private static void Show(TextBlock error, string message)
    {
        error.Text = message;
        error.IsVisible = true;
    }

    private Control BuildField(ResolvedField resolved)
    {
        var f = resolved.Field;
        var error = new TextBlock
            { Foreground = Brushes.IndianRed, FontSize = 12, IsVisible = false, TextWrapping = TextWrapping.Wrap };

        var (editor, read) = f.Type switch
        {
            FormFieldTypes.TextArea => TextEditor(f, true),
            FormFieldTypes.Number => NumberEditor(f, false),
            FormFieldTypes.Integer => NumberEditor(f, true),
            FormFieldTypes.Date => DateEditor(f),
            FormFieldTypes.Select => SelectEditor(resolved),
            FormFieldTypes.Checkbox => CheckEditor(f),
            FormFieldTypes.Color => ColorEditor(f),
            FormFieldTypes.File => FileEditor(f, error),
            _ => TextEditor(f, false)
        };

        _fields.Add((resolved, error, read));

        var box = new StackPanel { Spacing = 3 };
        box.Children.Add(new TextBlock { Text = f.Label + (f.Required ? " *" : ""), FontWeight = FontWeight.SemiBold });
        box.Children.Add(editor);
        if (!string.IsNullOrWhiteSpace(f.Help))
            box.Children.Add(new TextBlock
                { Text = f.Help, FontSize = 12, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        box.Children.Add(error);
        return box;
    }

    private static string DefaultString(FormFieldDefinition f)
    {
        return f.Default switch
        {
            null => "",
            { ValueKind: JsonValueKind.Null } => "",
            { ValueKind: JsonValueKind.String } d => d.GetString() ?? "",
            { } d => d.GetRawText()
        };
    }

    private static FieldResult Empty(FormFieldDefinition f)
    {
        return f.Required ? new FieldResult(null, Loc.T("ext_form_required")) : new FieldResult(null, null);
    }

    private static (Control Editor, Func<FieldResult> Read) TextEditor(FormFieldDefinition f, bool multiline)
    {
        var box = new TextBox
        {
            Text = DefaultString(f), AcceptsReturn = multiline, MaxLength = f.MaxLength ?? 2000,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = multiline ? 80 : 0
        };

        return (box, () =>
        {
            var text = (box.Text ?? "").Trim();
            return text.Length == 0 ? Empty(f) : new FieldResult(JsonSerializer.SerializeToElement(text), null);
        });
    }

    private static (Control Editor, Func<FieldResult> Read) NumberEditor(FormFieldDefinition f, bool integer)
    {
        var box = new TextBox { Text = DefaultString(f) };
        return (box, () =>
        {
            var text = (box.Text ?? "").Trim().Replace(',', '.');
            if (text.Length == 0) return Empty(f);

            if (integer)
            {
                if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
                    return new FieldResult(null, Loc.T("ext_form_invalid_number"));
                if ((f.Min is { } min && n < min) || (f.Max is { } max && n > max))
                    return new FieldResult(null, Loc.T("ext_form_range"));
                return new FieldResult(JsonSerializer.SerializeToElement(n), null);
            }

            if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var d))
                return new FieldResult(null, Loc.T("ext_form_invalid_number"));
            if ((f.Min is { } lo && (double)d < lo) || (f.Max is { } hi && (double)d > hi))
                return new FieldResult(null, Loc.T("ext_form_range"));
            return new FieldResult(JsonSerializer.SerializeToElement(d), null);
        });
    }

    private static (Control Editor, Func<FieldResult> Read) DateEditor(FormFieldDefinition f)
    {
        var picker = new CalendarDatePicker
        {
            SelectedDate = DateTimeOffset.TryParse(DefaultString(f), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed.UtcDateTime.Date
                : (DateTime?)null
        };

        return (picker, () => picker.SelectedDate is { } date
            ? new FieldResult(
                JsonSerializer.SerializeToElement(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), null)
            : Empty(f));
    }

    private static (Control Editor, Func<FieldResult> Read) SelectEditor(ResolvedField resolved)
    {
        var f = resolved.Field;
        var items = new List<ComboBoxItem>();
        if (!f.Required) items.Add(new ComboBoxItem { Content = "—", Tag = null });
        items.AddRange(resolved.Options.Select(o => new ComboBoxItem { Content = o.Label, Tag = o.Value }));

        var box = new ComboBox { ItemsSource = items, HorizontalAlignment = HorizontalAlignment.Stretch };
        var wanted = DefaultString(f);
        box.SelectedIndex = Math.Max(0, items.FindIndex(i => i.Tag as string == wanted && wanted.Length > 0));

        return (box, () => (box.SelectedItem as ComboBoxItem)?.Tag is string value
            ? new FieldResult(JsonSerializer.SerializeToElement(value), null)
            : Empty(f));
    }

    private static (Control Editor, Func<FieldResult> Read) CheckEditor(FormFieldDefinition f)
    {
        var box = new CheckBox { IsChecked = f.Default is { ValueKind: JsonValueKind.True } };
        return (box, () => new FieldResult(JsonSerializer.SerializeToElement(box.IsChecked == true), null));
    }

    private static (Control Editor, Func<FieldResult> Read) ColorEditor(FormFieldDefinition f)
    {
        var initial = DefaultString(f);
        var box = new TextBox { Text = initial.Length > 0 ? initial : "#808080", Width = 110, MaxLength = 7 };
        var swatch = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(4), BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1)
        };

        void Refresh()
        {
            swatch.Background =
                Color.TryParse(box.Text ?? "", out var c) ? new SolidColorBrush(c) : Brushes.Transparent;
        }

        box.TextChanged += (_, _) => Refresh();
        Refresh();

        var presets = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var hex in Palette)
        {
            var button = new Button
            {
                Width = 24, Height = 24, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 4),
                Background = new SolidColorBrush(Color.Parse(hex))
            };
            button.Click += (_, _) => box.Text = hex;
            presets.Children.Add(button);
        }

        var panel = new StackPanel();
        panel.Children.Add(new StackPanel
            { Orientation = Orientation.Horizontal, Spacing = 8, Children = { swatch, box } });
        panel.Children.Add(presets);

        return (panel, () =>
        {
            var text = (box.Text ?? "").Trim().ToUpperInvariant();
            if (text.Length == 0) return Empty(f);
            return Regex.IsMatch(text, "^#[0-9A-F]{6}$")
                ? new FieldResult(JsonSerializer.SerializeToElement(text), null)
                : new FieldResult(null, Loc.T("ext_form_bad_color"));
        });
    }

    private (Control Editor, Func<FieldResult> Read) FileEditor(FormFieldDefinition f, TextBlock error)
    {
        string? fileId = null;
        var name = new TextBlock
            { Text = Loc.T("ext_action_none"), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.75 };
        var pick = new Button { Content = Loc.T("ext_form_pick_file") };

        pick.Click += async (_, _) =>
        {
            error.IsVisible = false;
            var options = new FilePickerOpenOptions { AllowMultiple = false };
            if (f.Accept is { Count: > 0 } accept)
                options.FileTypeFilter = new[]
                    { new FilePickerFileType(f.Label) { Patterns = accept.Select(a => "*" + a).ToList() } };

            var files = await StorageProvider.OpenFilePickerAsync(options);
            if (files.Count == 0) return;

            var file = files[0];
            if (f.Accept is { Count: > 0 } allowed &&
                !allowed.Any(a => file.Name.EndsWith(a, StringComparison.OrdinalIgnoreCase)))
            {
                Show(error, Loc.T("ext_form_bad_file"));
                return;
            }

            pick.IsEnabled = false;
            _ok.IsEnabled = false;
            try
            {
                await using var stream = await file.OpenReadAsync();
                fileId = await _request.ImportFile(stream, file.Name, f.MaxBytes, _cts.Token);
                name.Text = file.Name;
            }
            catch (Exception ex)
            {
                Show(error, ex.Message);
            }
            finally
            {
                pick.IsEnabled = true;
                _ok.IsEnabled = true;
            }
        };

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { pick, name } };
        return (row,
            () => fileId is null ? Empty(f) : new FieldResult(JsonSerializer.SerializeToElement(fileId), null));
    }
}
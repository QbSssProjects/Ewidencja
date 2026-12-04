using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace EwidencjaHomeLab.Extensions.UI;

/// <summary>Kod kreskowy rysowany przez HOSTA (wektorowo, białe tło i ciche pola), więc skanuje się także w ciemnym motywie.</summary>
public sealed class KodKreskowyControl : Control
{
    private const double QuietZone = 4;
    private readonly bool[] _modules;

    public KodKreskowyControl(bool[] modules)
    {
        _modules = modules;
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Brushes.White, null, new Rect(0, 0, Bounds.Width, Bounds.Height));

        var module = (Bounds.Width - 2 * QuietZone) / _modules.Length;
        if (module <= 0) return;

        var i = 0;
        while (i < _modules.Length)
        {
            var dark = _modules[i];
            var j = i;
            while (j < _modules.Length && _modules[j] == dark) j++;

            if (dark)
                context.DrawRectangle(Brushes.Black, null,
                    new Rect(QuietZone + i * module, 0, (j - i) * module, Bounds.Height));

            i = j;
        }
    }
}
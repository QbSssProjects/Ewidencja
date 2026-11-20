/*using System.Text.RegularExpressions;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.UI;

/// <summary>Przycisk zarejestrowany przez rozszerzenie (dane opisowe; kontrolkę tworzy host).</summary>
public sealed class ActionButton
{
    public required string Owner { get; init; }
    public required string ActionId { get; init; }
    public required string Label { get; init; }
    public required string Placement { get; init; }
    public string? ToolTip { get; init; }
    public bool RequiresSelection { get; init; }
}

/// <summary>
/// Rejestr przycisków rozszerzeń. Rozszerzenie może tylko zadeklarować tekst i jedno z dozwolonych miejsc;
/// nie dostaje kontrolki, więc nie może zmienić wyglądu ani zachowania przycisków aplikacji.
/// </summary>
public sealed class ExtensionActions
{
    private static readonly Regex IdRegex = new("^[a-z0-9][a-z0-9-]{1,39}$", RegexOptions.Compiled);

    private readonly object _lock = new();
    private IReadOnlyList<ActionButton> _buttons = Array.Empty<ActionButton>();

    public IReadOnlyList<ActionButton> Buttons => _buttons;

    /// <summary>Zmiana listy przycisków; zgłaszana w wątku UI.</summary>
    public event Action? Changed;

    /// <returns>Komunikat błędu albo null, gdy przycisk został zarejestrowany.</returns>
    internal string? Register(string owner, ActionDefinition def, int maxPerOwner)
    {
        if (def is null) return "Incomplete action definition.";
        if (!IdRegex.IsMatch(def.Id ?? "")) return "Invalid action id.";

        if (string.IsNullOrWhiteSpace(def.Label) || def.Label.Length > 30 || def.Label.Any(char.IsControl))
            return "Invalid label (1-30 characters, no control characters).";

        if (def.ToolTip is { } tip && (tip.Length > 120 || tip.Any(char.IsControl))) return "Invalid tooltip.";
        if (!ActionPlacements.IsSupported(def.Placement)) return "Unsupported placement.";

        string? error = null;
        Change(list =>
        {
            if (list.Any(b => b.Owner == owner && b.ActionId == def.Id)) error = "Action id already exists.";
            else if (list.Count(b => b.Owner == owner) >= maxPerOwner) error = "Action limit reached.";
            else
                list.Add(new ActionButton
                {
                    Owner = owner, ActionId = def.Id, Label = def.Label, Placement = def.Placement,
                    ToolTip = def.ToolTip, RequiresSelection = def.RequiresSelection
                });
        });

        return error;
    }

    internal bool Unregister(string owner, string actionId)
    {
        var removed = false;
        Change(list => removed = list.RemoveAll(b => b.Owner == owner && b.ActionId == actionId) > 0);
        return removed;
    }

    internal void RemoveOwner(string owner) => Change(list => list.RemoveAll(b => b.Owner == owner));

    private void Change(Action<List<ActionButton>> change)
    {
        lock (_lock)
        {
            var copy = _buttons.ToList();
            change(copy);
            _buttons = copy;
        }

        Dispatcher.UIThread.Post(() => Changed?.Invoke());
    }
}

/// <summary>Widok przycisku: dostępność zależy od zaznaczenia i od trwającej akcji (jedno kliknięcie naraz).</summary>
public sealed partial class ActionButtonViewModel : ObservableObject
{
    private readonly Func<ActionButton, Task> _run;
    private bool _hasSelection;
    private bool _busy;

    public ActionButtonViewModel(ActionButton model, Func<ActionButton, Task> run)
    {
        Model = model;
        _run = run;
        Command = new AsyncRelayCommand(RunAsync);
    }

    public ActionButton Model { get; }
    public string Label => Model.Label;
    public string? ToolTip => Model.ToolTip;
    public IAsyncRelayCommand Command { get; }

    [ObservableProperty] private bool _isEnabled;

    public void Refresh(bool hasSelection)
    {
        _hasSelection = hasSelection;
        IsEnabled = !_busy && (!Model.RequiresSelection || hasSelection);
    }

    private async Task RunAsync()
    {
        _busy = true;
        Refresh(_hasSelection);

        try
        {
            await _run(Model);
        }
        finally
        {
            _busy = false;
            Refresh(_hasSelection);
        }
    }
}*/
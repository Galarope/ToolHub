using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;
using Wpf.Ui.Controls;

namespace ToolHub.Features.Macros;

public enum MacroStepType { Touche, ToucheEnfoncee, ToucheRelachee, Clic, BoutonEnfonce, BoutonRelache, Deplacer, Attendre, Texte, Molette }

/// <summary>Famille d'étape : détermine l'éditeur affiché dans la ligne.</summary>
public enum StepCategory { Clavier, Souris, Deplacement, Pause, Texte, Molette }

public enum RepeatMode { UneFois, PlusieursFois, EnBoucle }

public sealed partial class MacroStep : ObservableObject
{
    [ObservableProperty] private MacroStepType _type = MacroStepType.Touche;
    [ObservableProperty] private Hotkey _combo = new();
    [ObservableProperty] private MouseButtonKind _button = MouseButtonKind.Gauche;
    [ObservableProperty] private bool _useCurrentPosition = true;
    [ObservableProperty] private int _x;
    [ObservableProperty] private int _y;
    [ObservableProperty] private int _delayMs = 100;
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private int _amount = -3;

    [JsonIgnore]
    public string Description => Type switch
    {
        MacroStepType.Touche => $"Appuyer sur {Combo}",
        MacroStepType.ToucheEnfoncee => $"Enfoncer {Combo}",
        MacroStepType.ToucheRelachee => $"Relâcher {Combo}",
        MacroStepType.Clic => $"Clic {ButtonName}" + Pos,
        MacroStepType.BoutonEnfonce => $"Enfoncer le bouton {ButtonName}" + Pos,
        MacroStepType.BoutonRelache => $"Relâcher le bouton {ButtonName}",
        MacroStepType.Deplacer => $"Déplacer la souris en {X}, {Y}",
        MacroStepType.Attendre => DelayMs >= 1000 ? $"Attendre {DelayMs / 1000.0:0.##} s" : $"Attendre {DelayMs} ms",
        MacroStepType.Texte => $"Taper « {(Text.Length > 40 ? Text[..40] + "…" : Text).Replace("\n", " ⏎ ")} »",
        MacroStepType.Molette => Amount < 0 ? $"Molette vers le bas ({-Amount} crans)" : $"Molette vers le haut ({Amount} crans)",
        _ => Type.ToString(),
    };

    [JsonIgnore]
    public SymbolRegular Icon => Type switch
    {
        MacroStepType.Touche or MacroStepType.ToucheEnfoncee or MacroStepType.ToucheRelachee => SymbolRegular.Keyboard24,
        MacroStepType.Clic or MacroStepType.BoutonEnfonce or MacroStepType.BoutonRelache => SymbolRegular.CursorClick24,
        MacroStepType.Deplacer => SymbolRegular.ArrowMove24,
        MacroStepType.Attendre => SymbolRegular.Timer24,
        MacroStepType.Texte => SymbolRegular.TextT24,
        _ => SymbolRegular.ArrowSort24,
    };

    private string ButtonName => Button switch { MouseButtonKind.Droit => "droit", MouseButtonKind.Milieu => "du milieu", _ => "gauche" };
    private string Pos => UseCurrentPosition ? "" : $" en {X}, {Y}";

    [JsonIgnore]
    public StepCategory Category => Type switch
    {
        MacroStepType.Touche or MacroStepType.ToucheEnfoncee or MacroStepType.ToucheRelachee => StepCategory.Clavier,
        MacroStepType.Clic or MacroStepType.BoutonEnfonce or MacroStepType.BoutonRelache => StepCategory.Souris,
        MacroStepType.Deplacer => StepCategory.Deplacement,
        MacroStepType.Attendre => StepCategory.Pause,
        MacroStepType.Texte => StepCategory.Texte,
        _ => StepCategory.Molette,
    };

    /// <summary>Numéro affiché (1, 2, 3…), tenu à jour par la page.</summary>
    [JsonIgnore] public int Number { get => _number; set { if (_number != value) { _number = value; base.OnPropertyChanged(new PropertyChangedEventArgs(nameof(Number))); } } }
    private int _number;

    [JsonIgnore] public string PositionText => UseCurrentPosition ? "à la position actuelle de la souris" : $"au point {X}, {Y}";
    [JsonIgnore] public string MoveText => $"vers le point {X}, {Y}";

    [JsonIgnore]
    public bool WheelDown
    {
        get => Amount < 0;
        set => Amount = (value ? -1 : 1) * Math.Max(1, Math.Abs(Amount));
    }

    [JsonIgnore]
    public int WheelNotches
    {
        get => Math.Abs(Amount);
        set => Amount = (Amount < 0 ? -1 : 1) * Math.Max(1, value);
    }

    private static readonly string[] Derived =
        [nameof(Description), nameof(Icon), nameof(Category), nameof(PositionText), nameof(MoveText), nameof(WheelDown), nameof(WheelNotches)];

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (!Derived.Contains(e.PropertyName))
            foreach (var d in Derived) base.OnPropertyChanged(new PropertyChangedEventArgs(d));
    }

    public MacroStep Clone() => new()
    {
        Type = Type, Combo = Combo.Clone(), Button = Button, UseCurrentPosition = UseCurrentPosition,
        X = X, Y = Y, DelayMs = DelayMs, Text = Text, Amount = Amount,
    };
}

public sealed partial class Macro : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [ObservableProperty] private string _name = "Nouvelle macro";
    [ObservableProperty] private Hotkey _hotkey = new();
    /// <summary>0 = répéter jusqu'à un nouvel appui sur le raccourci.</summary>
    [ObservableProperty] private int _repeatCount = 1;
    [ObservableProperty] private int _speedPercent = 100;
    /// <summary>Pause ajoutée automatiquement après chaque étape (hors pauses), en millisecondes.</summary>
    [ObservableProperty] private int _stepDelayMs;
    public ObservableCollection<MacroStep> Steps { get; set; } = [];

    [JsonIgnore] public string Summary => $"{Steps.Count} étape(s)" + (Hotkey.IsEmpty ? "" : $" • {Hotkey}");
    public void NotifySummary() => OnPropertyChanged(nameof(Summary));

    [JsonIgnore]
    public RepeatMode RepeatMode
    {
        get => RepeatCount == 0 ? RepeatMode.EnBoucle : RepeatCount == 1 ? RepeatMode.UneFois : RepeatMode.PlusieursFois;
        set => RepeatCount = value switch { RepeatMode.EnBoucle => 0, RepeatMode.UneFois => 1, _ => Math.Max(2, RepeatCount) };
    }

    [JsonIgnore]
    public string LaunchHint => Hotkey.IsEmpty
        ? "Choisissez un raccourci pour lancer la macro depuis n'importe où (jeu, navigateur…). Sans raccourci, utilisez « Tester »."
        : RepeatCount == 0
            ? $"Appuyez sur {Hotkey} n'importe où pour la lancer ; elle tourne en boucle jusqu'au prochain appui sur {Hotkey}."
            : $"Appuyez sur {Hotkey} n'importe où pour la lancer ; un nouvel appui l'arrête en cours de route.";

    partial void OnRepeatCountChanged(int value) { OnPropertyChanged(nameof(RepeatMode)); OnPropertyChanged(nameof(LaunchHint)); }
    partial void OnHotkeyChanged(Hotkey value) => OnPropertyChanged(nameof(LaunchHint));
}

public sealed class MacroLibrary
{
    public List<Macro> Macros { get; set; } = [];
}

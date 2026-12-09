using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;

namespace DeskDashboard.Core.UI;

/// <summary>
/// An on-screen keyboard for the touch panel (plan/phases/phase-10-wifi-recovery.md): four rows, full width,
/// letters plus two pages of symbols, so any printable ASCII character can be typed (what Wi-Fi passwords allow).
/// It edits <see cref="Text"/> at the end only; there's no caret to move.
/// Shift: one tap = the next letter, a second tap = caps lock, a third = off.
/// </summary>
public sealed class TouchKeyboard : Grid
{
    public static readonly StyledProperty<string> TextProperty =
        AvaloniaProperty.Register<TouchKeyboard, string>(nameof(Text), "", defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<int> MaxLengthProperty =
        AvaloniaProperty.Register<TouchKeyboard, int>(nameof(MaxLength), 64);

    public static readonly StyledProperty<ICommand?> EnterCommandProperty =
        AvaloniaProperty.Register<TouchKeyboard, ICommand?>(nameof(EnterCommand));

    public static readonly StyledProperty<string> EnterLabelProperty =
        AvaloniaProperty.Register<TouchKeyboard, string>(nameof(EnterLabel), "Done");

    public string Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public int MaxLength { get => GetValue(MaxLengthProperty); set => SetValue(MaxLengthProperty, value); }
    public ICommand? EnterCommand { get => GetValue(EnterCommandProperty); set => SetValue(EnterCommandProperty, value); }
    public string EnterLabel { get => GetValue(EnterLabelProperty); set => SetValue(EnterLabelProperty, value); }

    public enum Layer { Letters, Symbols, MoreSymbols }
    public enum ShiftState { Off, Once, Locked }

    private enum Kind { Char, Space, Shift, Backspace, Layer, Enter, Gap }

    private sealed record Key(Kind Kind, string Label, double Width = 1, string? Text = null, Layer Target = Layer.Letters);

    private static Key[] Chars(string s) => s.Select(c => new Key(Kind.Char, c.ToString(), Text: c.ToString())).ToArray();

    private static Key[][] Rows(Layer layer) => layer switch
    {
        Layer.Letters =>
        [
            Chars("qwertyuiop"),
            [new(Kind.Gap, "", 0.5), .. Chars("asdfghjkl"), new(Kind.Gap, "", 0.5)],
            [new(Kind.Shift, "⇧", 1.5), .. Chars("zxcvbnm"), new(Kind.Backspace, "⌫", 1.5)],
            [new(Kind.Layer, "?123", 1.5, Target: Layer.Symbols), new(Kind.Space, "space", 5.5), new(Kind.Char, ".", Text: "."), new(Kind.Enter, "", 2)],
        ],
        Layer.Symbols =>
        [
            Chars("1234567890"),
            Chars("@#$%&*-+()"),
            [new(Kind.Layer, "=\\<", 1.5, Target: Layer.MoreSymbols), .. Chars("!\"':;,?"), new(Kind.Backspace, "⌫", 1.5)],
            [new(Kind.Layer, "ABC", 1.5, Target: Layer.Letters), new(Kind.Space, "space", 5.5), new(Kind.Char, "/", Text: "/"), new(Kind.Enter, "", 2)],
        ],
        _ =>
        [
            Chars("[]{}<>^_~`"),
            Chars("\\|=.,:;!?'"),
            [new(Kind.Layer, "?123", 1.5, Target: Layer.Symbols), .. Chars("\"@#$%&*"), new(Kind.Backspace, "⌫", 1.5)],
            [new(Kind.Layer, "ABC", 1.5, Target: Layer.Letters), new(Kind.Space, "space", 5.5), new(Kind.Char, "-", Text: "-"), new(Kind.Enter, "", 2)],
        ],
    };

    private Layer _layer = Layer.Letters;
    private ShiftState _shift = ShiftState.Off;

    public TouchKeyboard()
    {
        RowSpacing = 6;
        for (var i = 0; i < 4; i++) RowDefinitions.Add(new RowDefinition(GridLength.Star));
        Build();
    }

    public Layer CurrentLayer => _layer;
    public ShiftState Shift => _shift;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == EnterLabelProperty) Build();
    }

    /// <summary>What a key press does (public for tests; the buttons call it).</summary>
    public void Press(string label)
    {
        var key = Rows(_layer).SelectMany(r => r).FirstOrDefault(k => k.Label == label || k.Kind == Kind.Enter && label == "enter")
                  ?? Rows(_layer).SelectMany(r => r).FirstOrDefault(k => k.Kind == Kind.Char && string.Equals(k.Label, label, StringComparison.OrdinalIgnoreCase));
        if (key is not null) Press(key);
    }

    private void Press(Key key)
    {
        switch (key.Kind)
        {
            case Kind.Char:
                var text = key.Text!;
                if (_layer == Layer.Letters && _shift != ShiftState.Off) text = text.ToUpperInvariant();
                Append(text);
                if (_shift == ShiftState.Once) SetShift(ShiftState.Off);
                break;
            case Kind.Space:
                Append(" ");
                break;
            case Kind.Backspace:
                if (Text.Length > 0) Text = Text[..^1];
                break;
            case Kind.Shift:
                SetShift(_shift switch { ShiftState.Off => ShiftState.Once, ShiftState.Once => ShiftState.Locked, _ => ShiftState.Off });
                break;
            case Kind.Layer:
                _layer = key.Target;
                _shift = ShiftState.Off;
                Build();
                break;
            case Kind.Enter:
                if (EnterCommand?.CanExecute(null) == true) EnterCommand.Execute(null);
                break;
        }
    }

    private void Append(string s)
    {
        if (Text.Length + s.Length <= MaxLength) Text += s;
    }

    private void SetShift(ShiftState state)
    {
        _shift = state;
        Build();
    }

    private void Build()
    {
        Children.Clear();
        var rows = Rows(_layer);
        for (var r = 0; r < rows.Length; r++)
        {
            var row = new Grid { ColumnSpacing = 6 };
            foreach (var key in rows[r])
            {
                row.ColumnDefinitions.Add(new ColumnDefinition(key.Width, GridUnitType.Star));
                if (key.Kind == Kind.Gap) continue;
                var button = KeyButton(key);
                SetColumn(button, row.ColumnDefinitions.Count - 1);
                row.Children.Add(button);
            }
            SetRow(row, r);
            Children.Add(row);
        }
    }

    private Button KeyButton(Key key)
    {
        var label = key.Kind switch
        {
            Kind.Char when _layer == Layer.Letters && _shift != ShiftState.Off => key.Label.ToUpperInvariant(),
            Kind.Enter => EnterLabel,
            _ => key.Label,
        };
        var special = key.Kind is not (Kind.Char or Kind.Space);
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = label,
                FontSize = key.Kind is Kind.Char ? 24 : 18,
                FontWeight = key.Kind is Kind.Enter ? FontWeight.SemiBold : FontWeight.Normal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(10),
            Focusable = false,
        };
        var brush = key.Kind switch
        {
            Kind.Enter => "InfoBrush",
            Kind.Shift when _shift != ShiftState.Off => "InfoBrush",
            _ when special => "Surface3Brush",
            _ => "Surface2Brush",
        };
        button.Bind(Button.BackgroundProperty, this.GetResourceObservable(brush));
        if (key.Kind == Kind.Shift && _shift == ShiftState.Locked)
            ((TextBlock)button.Content).TextDecorations = TextDecorations.Underline; // caps lock
        button.Click += (_, _) => Press(key);
        return button;
    }
}

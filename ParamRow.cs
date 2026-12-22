using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace VideoEditor;

/// Label + slider + editable value box. Double-click the label = back to default.
public class ParamRow : Grid
{
    public string Label { get; set; } = "";
    public double Min { get; set; } = 0;
    public double Max { get; set; } = 1;
    public double Default { get; set; } = 0;
    public double Step { get; set; } = 0.01;
    public double Scale { get; set; } = 1;      // display factor (e.g. 1.0 → 100%)
    public string Format { get; set; } = "0.00";
    public bool Unbounded { get; set; }          // the box accepts values outside the slider range
    /// −100…+100 display, middle (0) is the default (UX round 1: color settings like CapCut; the underlying value is unchanged)
    public bool Centered { get; set; }

    /// Displayed value: with Centered the default is 0, Min −100, Max +100 (each side scaled separately)
    public double ToDisp(double v) => !Centered ? v * Scale
        : v >= Default ? (Max - Default < 1e-9 ? 0 : (v - Default) / (Max - Default) * 100) : (Default - Min < 1e-9 ? 0 : -(Default - v) / (Default - Min) * 100);
    public double FromDisp(double d) => !Centered ? d / Scale
        : d >= 0 ? Default + Math.Min(d, 100) / 100 * (Max - Default) : Default + Math.Max(d, -100) / 100 * (Default - Min);

    public event Action<double> ValueChanged;
    /// The user is about to change the value (slider, box, wheel, reset): the value is still the old one. For the undo record.
    public event Action BeforeChange;

    Slider _s; TextBox _t; TextBlock _l;
    double _v; bool _sync;

    public double Value { get => _v; set => Set(value, false); }

#if MAC
    // the parts are made when the properties are set: at the end of the XAML element, or when code adds the row to a panel
    bool _xaml;
    public override void BeginInit() { _xaml = true; base.BeginInit(); }
    protected override void OnInitialized() { base.OnInitialized(); Build(); }
    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs c) { base.OnPropertyChanged(c); if (c.Property == ParentProperty && !_xaml && Parent != null) Build(); }
#else
    protected override void OnInitialized(EventArgs e) { base.OnInitialized(e); Build(); }
#endif

    void Build()
    {
        if (_s != null) return;
        Margin = new Thickness(0, 0, 0, 10);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _l = new TextBlock { Text = Label, Style = (Style)Application.Current.FindResource("Label"), ToolTip = Loc.T("insp.param.reset_tip"), Cursor = PressCursor };
        _l.MouseLeftButtonDown += (s, ev) => { if (ev.ClickCount == 2) Set(Default, true); };
        _t = new TextBox { Width = 64, Height = Hit(24), FontSize = 12, HorizontalContentAlignment = HorizontalAlignment.Right };
        _t.KeyDown += (s, ev) => { if (ev.Key == Key.Enter) { Commit(); Keyboard.ClearFocus(); } if (ev.Key == Key.Escape) { Set(_v, false); Keyboard.ClearFocus(); } };
        _t.LostKeyboardFocus += (s, ev) => Commit();
        _s = Centered ? new Slider { Minimum = -100, Maximum = 100, Margin = new Thickness(0, 4, 0, 0), SmallChange = 1, LargeChange = 10 }
                      : new Slider { Minimum = Min, Maximum = Max, Margin = new Thickness(0, 4, 0, 0), SmallChange = Step, LargeChange = Step * 10 };
        _s.ValueChanged += (s, ev) =>
        {
            if (_sync) return;
            if (Centered)
            {
                double d = Math.Round(ev.NewValue);
                if (Math.Abs(d) < 2) d = 0;   // slight snap to the middle
                Set(d == 0 ? Default : FromDisp(d), true);
                return;
            }
            double v = Math.Round(ev.NewValue / Step) * Step;
            if (Math.Abs(v - Default) < Step * 0.6) v = Default; // slight snap to the default
            Set(v, true);
        };
        _s.MouseRightButtonUp += (s, ev) => { Set(Default, true); ev.Handled = true; };

        SetColumn(_t, 1);
        SetRow(_s, 1); SetColumnSpan(_s, 2);
        _sync = true;   // Avalonia moves the slider into its range at this point: not a change by the user
        Children.Add(_l); Children.Add(_t); Children.Add(_s);
        _sync = false;
        Set(Default, false);
    }

    /// Multi-selection with differing values: the box shows "—" (slider at the first value). If the user changes it, all get it.
    public void ShowMixed(double first)
    {
        Set(first, false);
        if (_t != null) _t.Text = "—";
    }

    /// The box (number input): for tests and focus
    public TextBox Box => _t;

    public void SetRange(double min, double max)
    {
        Min = min; Max = max;
        if (_s == null) return;
        _sync = true;
        if (Centered) _s.Value = ToDisp(Math.Clamp(_v, min, max));
        else { _s.Minimum = min; _s.Maximum = max; _s.Value = Math.Clamp(_v, min, max); }
        _sync = false;
    }

    void Commit()
    {
        var txt = _t.Text.Replace(',', '.').Replace("%", "").Trim();
        if (double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
        {
            double v = Centered ? FromDisp(Math.Clamp(d, -100, 100)) : d / Scale;
            if (!Unbounded) v = Math.Clamp(v, Min, Max);
            if (Math.Abs(v - _v) > 1e-9) Set(v, true); else Set(_v, false);
        }
        else Set(_v, false);
    }

    void Set(double v, bool raise)
    {
        if (raise && Math.Abs(v - _v) > 1e-12) BeforeChange?.Invoke();
        _v = v;
        if (_s == null) return;
        _sync = true;
        _s.Value = Centered ? ToDisp(Math.Clamp(v, Min, Max)) : Math.Clamp(v, Min, Max);
        _t.Text = Centered ? Math.Round(ToDisp(v)).ToString("+0;-0;0", CultureInfo.InvariantCulture) : (v * Scale).ToString(Format, CultureInfo.InvariantCulture);
        _sync = false;
        if (raise) ValueChanged?.Invoke(v);
    }
}

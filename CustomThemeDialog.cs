using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace LightWeb;

/// <summary>Selettore di colore di Windows (quello di Paint), con la tavolozza completa aperta.</summary>
public static class ColorPicker
{
    [StructLayout(LayoutKind.Sequential)]
    struct CHOOSECOLOR
    {
        public int lStructSize;
        public IntPtr hwndOwner, hInstance;
        public int rgbResult;
        public IntPtr lpCustColors;
        public int Flags;
        public IntPtr lCustData, lpfnHook, lpTemplateName;
    }

    [DllImport("comdlg32.dll", EntryPoint = "ChooseColorW")]
    static extern bool ChooseColor(ref CHOOSECOLOR cc);

    const int CC_RGBINIT = 0x1, CC_FULLOPEN = 0x2;
    static readonly int[] CustomColors = new int[16];

    public static string? Pick(Window owner, string currentHex)
    {
        var c = Themes.Parse(currentHex);
        var custom = GCHandle.Alloc(CustomColors, GCHandleType.Pinned);
        try
        {
            var cc = new CHOOSECOLOR
            {
                lStructSize = Marshal.SizeOf<CHOOSECOLOR>(),
                hwndOwner = new WindowInteropHelper(owner).Handle,
                rgbResult = c.R | (c.G << 8) | (c.B << 16),
                lpCustColors = custom.AddrOfPinnedObject(),
                Flags = CC_RGBINIT | CC_FULLOPEN,
            };
            if (!ChooseColor(ref cc)) return null;
            int r = cc.rgbResult & 0xFF, g = (cc.rgbResult >> 8) & 0xFF, b = (cc.rgbResult >> 16) & 0xFF;
            return $"#{r:X2}{g:X2}{b:X2}";
        }
        finally { custom.Free(); }
    }
}

/// <summary>Crea o modifica un tema personalizzato: nome, colore di sfondo e colore d'accento, con anteprima.</summary>
public sealed class CustomThemeDialog : Window
{
    readonly CustomTheme _theme;
    readonly TextBox _name;
    readonly Border _bgSwatch, _accentSwatch, _preview;
    readonly TextBox _bgHex, _accentHex;

    public CustomTheme Result => _theme;

    public CustomThemeDialog(Window owner, CustomTheme? existing)
    {
        _theme = existing == null
            ? new CustomTheme { Background = Themes.Css("WindowBg"), Accent = Themes.Css("Accent") }
            : new CustomTheme { Id = existing.Id, Name = existing.Name, Background = existing.Background, Accent = existing.Accent };

        Owner = owner;
        Title = existing == null ? "Nuovo tema" : "Modifica tema";
        Width = 420; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "WindowBg");
        FontFamily = (FontFamily)FindResource("UiFont");
        if (AppIcon.Current != null) Icon = AppIcon.Current;
        SourceInitialized += (_, _) => Themes.ApplyTitleBar(this);

        var root = new StackPanel { Margin = new Thickness(22) };

        root.Children.Add(Label("Nome"));
        _name = new TextBox { Text = _theme.Name, MaxLength = 40, Style = (Style)FindResource("Field") };
        root.Children.Add(_name);

        root.Children.Add(Label("Colore di sfondo", "Chiaro o scuro: testi e barre si adattano da soli."));
        root.Children.Add(ColorRow(out _bgSwatch, out _bgHex, () => _theme.Background, v => _theme.Background = v));

        root.Children.Add(Label("Colore d'accento"));
        root.Children.Add(ColorRow(out _accentSwatch, out _accentHex, () => _theme.Accent, v => _theme.Accent = v));

        root.Children.Add(Label("Anteprima"));
        _preview = new Border { Height = 92, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), ClipToBounds = true };
        _preview.SetResourceReference(Border.BorderBrushProperty, "Line");
        root.Children.Add(_preview);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = new Button { Content = "Annulla", Style = (Style)FindResource("FlatButton"), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var ok = new Button { Content = "Salva", Style = (Style)FindResource("PrimaryButton"), IsDefault = true };
        ok.Click += (_, _) =>
        {
            _theme.Name = _name.Text.Trim() is { Length: > 0 } n ? n : "Il mio tema";
            DialogResult = true;
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);

        Content = root;
        Refresh();
        Loaded += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }

    static TextBlock Label(string text, string? desc = null)
    {
        var tb = new TextBlock { Margin = new Thickness(0, 14, 0, 6), FontSize = 13, TextWrapping = TextWrapping.Wrap };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
        tb.Inlines.Add(new System.Windows.Documents.Run(text) { FontWeight = FontWeights.SemiBold });
        if (desc != null)
        {
            var r = new System.Windows.Documents.Run("  " + desc) { FontSize = 12 };
            r.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextDim");
            tb.Inlines.Add(r);
        }
        return tb;
    }

    FrameworkElement ColorRow(out Border swatch, out TextBox hex, Func<string> get, Action<string> set)
    {
        var row = new DockPanel();
        var sw = new Border { Width = 36, Height = 32, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 10, 0) };
        sw.SetResourceReference(Border.BorderBrushProperty, "Line");
        var box = new TextBox { Width = 110, Style = (Style)FindResource("Field"), Margin = new Thickness(0, 0, 10, 0) };
        var pick = new Button { Content = "Scegli…", Style = (Style)FindResource("FlatButton") };

        void Choose()
        {
            if (ColorPicker.Pick(this, get()) is { } v) { set(v); Refresh(); }
        }
        sw.MouseLeftButtonUp += (_, _) => Choose();
        pick.Click += (_, _) => Choose();
        box.LostKeyboardFocus += (_, _) => ApplyHex(box, get, set);
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) ApplyHex(box, get, set); };

        DockPanel.SetDock(sw, Dock.Left);
        DockPanel.SetDock(box, Dock.Left);
        row.Children.Add(sw);
        row.Children.Add(box);
        row.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { pick } });
        swatch = sw;
        hex = box;
        return row;
    }

    void ApplyHex(TextBox box, Func<string> get, Action<string> set)
    {
        var v = box.Text.Trim();
        if (!v.StartsWith('#')) v = "#" + v;
        try
        {
            var c = Themes.Parse(v);
            set($"#{c.R:X2}{c.G:X2}{c.B:X2}");
        }
        catch { /* colore non valido: si torna a quello di prima */ }
        Refresh();
    }

    static Brush B(string hex) => new SolidColorBrush(Themes.Parse(hex));

    void Refresh()
    {
        _bgSwatch.Background = B(_theme.Background);
        _accentSwatch.Background = B(_theme.Accent);
        _bgHex.Text = _theme.Background;
        _accentHex.Text = _theme.Accent;

        // Anteprima: barra delle schede con una scheda attiva, barra indirizzi e un pulsante d'accento
        var p = Themes.Derive("preview", "", _theme.Background);
        var tab = new Border
        {
            Width = 120, Height = 26, Margin = new Thickness(10, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(8, 8, 0, 0), Background = B(p.ToolbarBg),
            Child = new TextBlock { Text = "Nuova scheda", FontSize = 11.5, Foreground = B(p.TextMain), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) },
        };
        var title = new Border { Height = 34, Background = B(p.TitleBg), Child = tab };
        var field = new Border
        {
            Height = 28, CornerRadius = new CornerRadius(14), Background = B(p.FieldBg), Margin = new Thickness(10, 0, 10, 0),
            Child = new TextBlock { Text = "Cerca o inserisci un indirizzo", FontSize = 11.5, Foreground = B(p.TextDim), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) },
        };
        var accentBtn = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = B(_theme.Accent), Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(accentBtn, Dock.Right);
        var toolbar = new DockPanel { Background = B(p.ToolbarBg), Height = 56, LastChildFill = true };
        toolbar.Children.Add(accentBtn);
        toolbar.Children.Add(field);
        var stack = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(title, Dock.Top);
        stack.Children.Add(title);
        stack.Children.Add(toolbar);
        _preview.Background = B(p.ToolbarBg);
        _preview.Child = stack;
    }
}

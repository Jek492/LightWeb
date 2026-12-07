using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace LightWeb;

/// <summary>
/// Anteprima che segue il mouse quando una scheda viene trascinata fuori dalla barra:
/// la scheda e, sotto, una miniatura della pagina. Sopra la barra di un'altra finestra resta solo la scheda.
/// Il mouse la "attraversa": non copre le finestre su cui si può lasciare la scheda.
/// </summary>
sealed class TabDragGhost : Window
{
    const double Pad = 14;          // spazio per l'ombra
    const double PreviewWidth = 320;
    const double ShownOpacity = 1;

    readonly Border _root;
    readonly Border _preview;
    readonly Image _image;
    bool _compact, _visible;

    public TabDragGhost(BrowserTab tab, double tabWidth, bool isPrivate)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        IsHitTestVisible = false;
        Focusable = false;
        if (Application.Current.TryFindResource("UiFont") is FontFamily font) FontFamily = font;

        var bg = Themes.Brush(isPrivate ? "PrivateBg" : "ToolbarBg");

        // --- La scheda ---
        var dock = new DockPanel { LastChildFill = true };
        FrameworkElement icon = tab.Favicon != null
            ? new Image { Source = tab.Favicon, Width = 16, Height = 16 }
            : new TextBlock
            {
                Text = "", FontSize = 14, Foreground = Themes.Brush("TextDim"),
                FontFamily = Application.Current.TryFindResource("Icons") as FontFamily,
            };
        icon.Margin = new Thickness(0, 0, 9, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        dock.Children.Add(new TextBlock
        {
            Text = tab.Title, FontSize = 12, Foreground = Themes.Brush("TextMain"),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var chip = new Border
        {
            Width = tabWidth, Height = 34, Padding = new Thickness(12, 0, 10, 0),
            CornerRadius = new CornerRadius(9, 9, 0, 0), Background = bg,
            HorizontalAlignment = HorizontalAlignment.Left, Child = dock,
        };

        // --- Miniatura della pagina (arriva qualche millisecondo dopo) ---
        _image = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        _preview = new Border
        {
            Width = Math.Max(PreviewWidth, tabWidth), Background = bg, Padding = new Thickness(4),
            CornerRadius = new CornerRadius(0, 8, 8, 8), Child = new Border
            {
                CornerRadius = new CornerRadius(5), ClipToBounds = true, Child = _image,
            },
            Visibility = Visibility.Collapsed,
        };

        var stack = new StackPanel();
        stack.Children.Add(chip);
        stack.Children.Add(_preview);
        _root = new Border
        {
            Margin = new Thickness(Pad), Child = stack, Opacity = 0,
            Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.35, Direction = 270 },
        };
        Content = _root;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Trasparente al mouse (WindowFromPoint la salta), niente attivazione, niente Alt+Tab.
        var hwnd = new WindowInteropHelper(this).Handle;
        const int GwlExStyle = -20, Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000, Layered = 0x80000;
        SetWindowLong(hwnd, GwlExStyle, GetWindowLong(hwnd, GwlExStyle) | Transparent | ToolWindow | NoActivate | Layered);
    }

    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    public void SetPreview(BitmapSource bmp)
    {
        _image.Source = bmp;
        _preview.Visibility = Visibility.Visible;
        _preview.Opacity = _compact ? 0 : 1;
    }

    /// <summary>Posiziona l'anteprima: <paramref name="tabTopLeft"/> è dove deve stare la scheda (DIP).</summary>
    public void MoveTo(Point tabTopLeft, bool compact)
    {
        Left = tabTopLeft.X - Pad;
        Top = tabTopLeft.Y - Pad;
        if (compact == _compact) return;
        _compact = compact;
        _preview.BeginAnimation(OpacityProperty, new DoubleAnimation(compact ? 0 : 1, TimeSpan.FromMilliseconds(140)));
    }

    public void Appear()
    {
        if (!IsVisible) Show();
        if (_visible) return;
        _visible = true;
        Fade(ShownOpacity, 0.96);
    }

    public void Disappear()
    {
        if (!_visible) return;
        _visible = false;
        Fade(0, 0.96);
    }

    public void FadeOutAndClose()
    {
        if (!IsVisible) { Close(); return; }
        _visible = false;
        Fade(0, 1.0, Close);
    }

    void Fade(double to, double scaleFrom, Action? done = null)
    {
        var d = TimeSpan.FromMilliseconds(150);
        var a = new DoubleAnimation(to, d) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        // va agganciato prima di avviare l'animazione: WPF ne usa una copia
        if (done != null) a.Completed += (_, _) => done();
        _root.BeginAnimation(OpacityProperty, a);
        // un leggero "zoom" all'apparire
        if (to > 0)
        {
            var st = new ScaleTransform(scaleFrom, scaleFrom);
            _root.RenderTransformOrigin = new Point(0, 0);
            _root.RenderTransform = st;
            var s = new DoubleAnimation(1, d) { EasingFunction = a.EasingFunction };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, s);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, s);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using LandBar.Plugins;

namespace LandBar.Presentation;

/// <summary>Renders the bounded plugin view model without loading plugin code or XAML into WPF.</summary>
public sealed class PluginViewPresenter : Border, IDisposable
{
    private PluginView? _view;
    private double _maximumWidth, _maximumHeight;
    private readonly List<PluginSpriteImage> _sprites = [];
    public event Action<string>? ActionRequested;
    public PluginView? View => _view;

    public void Present(PluginView? view, double maximumWidth, double maximumHeight)
    {
        if (ReferenceEquals(view, _view) && maximumWidth == _maximumWidth && maximumHeight == _maximumHeight) return;
        DisposeSprites();
        _view = view; _maximumWidth = maximumWidth; _maximumHeight = maximumHeight;
        MaxWidth = maximumWidth;
        MaxHeight = maximumHeight <= 36 ? maximumHeight : double.PositiveInfinity;
        ClipToBounds = true;
        Background = Brushes.Transparent;
        if (view is not null && maximumHeight <= 36 && view.Root.DualRing is null)
        {
            string? tip = !string.IsNullOrEmpty(view.Root.Text) ? view.Root.Text : view.Title;
            ToolTip = string.IsNullOrEmpty(tip) ? null : tip;
        }
        else ToolTip = null;
        Child = view is null ? null : Build(view.Root, maximumWidth, maximumHeight <= 36 ? maximumHeight : 420);
    }

    private FrameworkElement Build(PluginNode node, double availableWidth, double availableHeight)
    {
        double width = Math.Min(node.Width ?? availableWidth, availableWidth);
        FrameworkElement element;
        switch (node.Type)
        {
            case "column":
                var column = new StackPanel();
                foreach (var child in node.Children)
                {
                    var item = Build(child, Math.Max(1, width - node.Padding * 2), availableHeight);
                    if (column.Children.Count > 0) item.Margin = new Thickness(0, node.Spacing, 0, 0);
                    column.Children.Add(item);
                }
                element = column;
                break;
            case "row":
                var row = new Grid();
                for (int i = 0; i < node.Children.Count; i++)
                {
                    var child = node.Children[i];
                    double leadingSpace = i > 0 ? node.Spacing : 0;
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = child.Width is { } childWidth
                        ? new GridLength(Math.Min(childWidth, width) + leadingSpace)
                        : child.Type is "ring" or "sprite" or "button" ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
                    var item = Build(child, Math.Max(1, width - node.Padding * 2), availableHeight);
                    if (i > 0) item.Margin = new Thickness(leadingSpace, 0, 0, 0);
                    Grid.SetColumn(item, i); row.Children.Add(item);
                }
                element = row;
                break;
            case "text":
                element = new TextBlock { Text = node.Text, FontSize = node.FontSize,
                    FontWeight = node.Weight == "semibold" ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = ColorBrush(node.Color, "#F2F2F4"), TextWrapping = TextWrapping.Wrap,
                    TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = node.FontSize * 1.45 };
                break;
            case "button":
                var button = new Button { Content = new TextBlock { Text = node.Text, TextTrimming = TextTrimming.CharacterEllipsis },
                    FontSize = node.FontSize, MinHeight = 34, Padding = new Thickness(12, 5, 12, 5),
                    Foreground = ColorBrush(node.Color, "#F2F2F4"), ToolTip = node.Text };
                System.Windows.Automation.AutomationProperties.SetName(button, node.Text);
                button.Click += (_, args) => { args.Handled = true; if (node.ActionId is { } action) ActionRequested?.Invoke(action); };
                element = button;
                break;
            case "ring":
                if (node.DualRing is { } dual)
                {
                    double dualWidth = node.Width ?? 30;
                    double dualHeight = Math.Min(node.Height ?? node.Width ?? 30, availableHeight);
                    var dualGrid = new Grid
                    {
                        Width = dualWidth, Height = dualHeight,
                        Background = Brushes.Transparent, ToolTip = dual.Tooltip
                    };
                    System.Windows.Automation.AutomationProperties.SetName(dualGrid, dual.Tooltip);
                    dualGrid.Children.Add(new PluginDualRing
                    {
                        LeftValue = dual.LeftValue, RightValue = dual.RightValue, Thickness = node.Thickness,
                        LeftForeground = ColorBrush(dual.LeftColor, "#BEDDC9"),
                        LeftTrack = ColorBrush(dual.LeftTrackColor, "#292D30"),
                        RightForeground = ColorBrush(dual.RightColor, "#B7C8FF"),
                        RightTrack = ColorBrush(dual.RightTrackColor, "#292D38")
                    });
                    dualGrid.Children.Add(new PluginDualRingLabel
                    {
                        TopText = dual.LeftText, BottomText = dual.RightText,
                        TopForeground = ColorBrush(dual.LeftColor, "#BEDDC9"),
                        BottomForeground = ColorBrush(dual.RightColor, "#B7C8FF"),
                        AccessibleText = dual.Tooltip
                    });
                    element = dualGrid;
                    break;
                }
                var ring = new Grid { Width = node.Width ?? 32, Height = Math.Min(node.Height ?? node.Width ?? 32, availableHeight) };
                ring.Children.Add(new PluginRing { Value = node.Value ?? 0, Thickness = node.Thickness,
                    Foreground = ColorBrush(node.Color, "#BEDDC9"), Track = ColorBrush(node.TrackColor, "#292D30") });
                ring.Children.Add(new PluginRingLabel { Text = node.Text, FontSize = node.FontSize,
                    FontWeight = node.Weight == "semibold" ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = ColorBrush(node.Color, "#BEDDC9") });
                element = ring;
                break;
            case "sprite":
                var sprite = new PluginSpriteImage(node.Sprite!);
                sprite.Width = Math.Min(sprite.Width, availableWidth);
                sprite.Height = Math.Min(sprite.Height, availableHeight);
                _sprites.Add(sprite); element = sprite;
                break;
            default:
                element = new Border { Width = node.Width ?? 1, Height = node.Height ?? 1 };
                break;
        }
        element.MaxWidth = Math.Max(1, availableWidth - node.Padding * 2);
        if (node.Width is { } explicitWidth) element.Width = Math.Max(1, Math.Min(explicitWidth, availableWidth) - node.Padding * 2);
        if (node.Height is { } explicitHeight) element.Height = Math.Max(1, Math.Min(explicitHeight, availableHeight) - node.Padding * 2);
        element.VerticalAlignment = VerticalAlignment.Center;
        element.HorizontalAlignment = node.Align switch { "center" => HorizontalAlignment.Center, "end" => HorizontalAlignment.Right,
            "stretch" => HorizontalAlignment.Stretch, _ => HorizontalAlignment.Left };
        if (node.Background is not null || node.Padding > 0 || node.CornerRadius > 0)
            return new Border { Background = ColorBrush(node.Background, "#00000000"), Padding = new Thickness(node.Padding),
                CornerRadius = new CornerRadius(node.CornerRadius), Child = element, MaxWidth = Math.Max(1, availableWidth),
                Width = node.Width.HasValue ? Math.Min(node.Width.Value, availableWidth) : double.NaN,
                Height = node.Height.HasValue ? Math.Min(node.Height.Value, availableHeight) : double.NaN,
                HorizontalAlignment = element.HorizontalAlignment, VerticalAlignment = VerticalAlignment.Center };
        return element;
    }

    private static SolidColorBrush ColorBrush(string? text, string fallback)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(text ?? fallback));
        brush.Freeze(); return brush;
    }
    private void DisposeSprites() { foreach (var sprite in _sprites) sprite.Dispose(); _sprites.Clear(); }
    public void Dispose() { DisposeSprites(); _view = null; Child = null; }
}

/// <summary>Centers the visible glyphs, independently of the font's line-box leading.</summary>
public sealed class PluginRingLabel : FrameworkElement
{
    public string Text { get; init; } = "";
    public double FontSize { get; init; } = 12;
    public FontWeight FontWeight { get; init; } = FontWeights.Normal;
    public Brush Foreground { get; init; } = Brushes.White;

    protected override void OnRender(DrawingContext context)
    {
        if (string.IsNullOrEmpty(Text)) return;
        var typeface = new Typeface(TextElement.GetFontFamily(this), TextElement.GetFontStyle(this),
            FontWeight, TextElement.GetFontStretch(this));
        var text = new FormattedText(Text, CultureInfo.CurrentUICulture, FlowDirection, typeface,
            FontSize, Foreground, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var ink = text.BuildGeometry(new Point()).Bounds;
        if (ink.IsEmpty) return;
        var origin = new Point((ActualWidth - ink.Width) / 2 - ink.X,
            (ActualHeight - ink.Height) / 2 - ink.Y);
        context.DrawText(text, origin);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateVisual();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new RingLabelAutomationPeer(this);

    private sealed class RingLabelAutomationPeer(PluginRingLabel owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(PluginRingLabel);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        protected override string GetNameCore() => ((PluginRingLabel)Owner).Text;
    }
}

public sealed class PluginRing : FrameworkElement
{
    public double Value { get; init; }
    public double Thickness { get; init; } = 3;
    public Brush Foreground { get; init; } = Brushes.White;
    public Brush Track { get; init; } = Brushes.DimGray;
    protected override void OnRender(DrawingContext context)
    {
        double radius = Math.Max(0, (Math.Min(ActualWidth, ActualHeight) - Thickness) / 2);
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var track = new Pen(Track, Thickness); track.Freeze();
        context.DrawEllipse(null, track, center, radius, radius);
        if (Value <= 0 || radius <= 0) return;
        var pen = new Pen(Foreground, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; pen.Freeze();
        if (Value >= 1) { context.DrawEllipse(null, pen, center, radius, radius); return; }
        double angle = Value * Math.PI * 2;
        var geometry = new StreamGeometry();
        using (var drawing = geometry.Open())
        {
            drawing.BeginFigure(new Point(center.X, center.Y - radius), false, false);
            drawing.ArcTo(new Point(center.X + Math.Sin(angle) * radius, center.Y - Math.Cos(angle) * radius),
                new Size(radius, radius), 0, Value > 0.5, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze(); context.DrawGeometry(null, pen, geometry);
    }
}

/// <summary>Renders left and right semi-arcs with top/bottom gaps so two quotas share one compact ring.</summary>
public sealed class PluginDualRing : FrameworkElement
{
    public double LeftValue { get; init; }
    public double RightValue { get; init; }
    public double Thickness { get; init; } = 2.6;
    public Brush LeftForeground { get; init; } = Brushes.White;
    public Brush LeftTrack { get; init; } = Brushes.DimGray;
    public Brush RightForeground { get; init; } = Brushes.White;
    public Brush RightTrack { get; init; } = Brushes.DimGray;

    protected override void OnRender(DrawingContext context)
    {
        double radius = Math.Max(0, (Math.Min(ActualWidth, ActualHeight) - Thickness) / 2.0);
        if (radius <= 0) return;
        var center = new Point(ActualWidth / 2.0, ActualHeight / 2.0);
        DrawArc(context, center, radius, 195.0, 345.0, SweepDirection.Clockwise, LeftTrack);
        DrawArc(context, center, radius, 165.0, 15.0, SweepDirection.Counterclockwise, RightTrack);
        double left = Math.Clamp(LeftValue, 0, 1);
        if (left > 0) DrawArc(context, center, radius, 195.0, 195.0 + Math.Max(3.0, 150.0 * left), SweepDirection.Clockwise, LeftForeground);
        double right = Math.Clamp(RightValue, 0, 1);
        if (right > 0) DrawArc(context, center, radius, 165.0, 165.0 - Math.Max(3.0, 150.0 * right), SweepDirection.Counterclockwise, RightForeground);
    }

    private void DrawArc(DrawingContext context, Point center, double radius, double startDeg, double endDeg,
        SweepDirection direction, Brush brush)
    {
        var pen = new Pen(brush, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        var geometry = new StreamGeometry();
        using (var drawing = geometry.Open())
        {
            drawing.BeginFigure(PointAt(center, radius, startDeg), false, false);
            drawing.ArcTo(PointAt(center, radius, endDeg), new Size(radius, radius), 0, false, direction, true, false);
        }
        geometry.Freeze();
        context.DrawGeometry(null, pen, geometry);
    }

    private static Point PointAt(Point center, double radius, double degrees)
    {
        double radians = degrees * Math.PI / 180.0;
        return new Point(center.X + radius * Math.Sin(radians), center.Y - radius * Math.Cos(radians));
    }
}

/// <summary>Stacks two ink-centered numerals vertically inside a merged dual ring.</summary>
public sealed class PluginDualRingLabel : FrameworkElement
{
    public string TopText { get; init; } = "";
    public string BottomText { get; init; } = "";
    public Brush TopForeground { get; init; } = Brushes.White;
    public Brush BottomForeground { get; init; } = Brushes.White;
    public double BaseFontSize { get; init; } = 8.6;
    public double CompactFontSize { get; init; } = 7.8;
    public double LineGap { get; init; } = 2.0;
    public string AccessibleText { get; init; } = "";

    protected override void OnRender(DrawingContext context)
    {
        double side = Math.Min(ActualWidth, ActualHeight);
        double scale = side > 0 ? side / 30.0 : 1.0;
        var typeface = new Typeface(TextElement.GetFontFamily(this), TextElement.GetFontStyle(this),
            FontWeights.SemiBold, TextElement.GetFontStretch(this));
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var topText = BuildText(TopText, typeface, TopForeground, scale, ppd);
        var bottomText = BuildText(BottomText, typeface, BottomForeground, scale, ppd);
        var topInk = topText is null ? Rect.Empty : topText.BuildGeometry(new Point()).Bounds;
        var bottomInk = bottomText is null ? Rect.Empty : bottomText.BuildGeometry(new Point()).Bounds;
        bool hasTop = topText is not null && !topInk.IsEmpty;
        bool hasBottom = bottomText is not null && !bottomInk.IsEmpty;
        if (hasTop && hasBottom)
        {
            double gap = LineGap * scale;
            double totalHeight = topInk.Height + gap + bottomInk.Height;
            double topY = (ActualHeight - totalHeight) / 2.0;
            context.DrawText(topText!, new Point((ActualWidth - topInk.Width) / 2.0 - topInk.X, topY - topInk.Y));
            context.DrawText(bottomText!, new Point((ActualWidth - bottomInk.Width) / 2.0 - bottomInk.X, topY + topInk.Height + gap - bottomInk.Y));
        }
        else if (hasTop)
        {
            context.DrawText(topText!, new Point((ActualWidth - topInk.Width) / 2.0 - topInk.X, (ActualHeight - topInk.Height) / 2.0 - topInk.Y));
        }
        else if (hasBottom)
        {
            context.DrawText(bottomText!, new Point((ActualWidth - bottomInk.Width) / 2.0 - bottomInk.X, (ActualHeight - bottomInk.Height) / 2.0 - bottomInk.Y));
        }
    }

    private FormattedText? BuildText(string value, Typeface typeface, Brush foreground, double scale, double ppd)
    {
        if (string.IsNullOrEmpty(value)) return null;
        double fontSize = (value.Length >= 3 ? CompactFontSize : BaseFontSize) * scale;
        return new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection, typeface, fontSize, foreground, ppd);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateVisual();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new DualRingLabelAutomationPeer(this);

    private sealed class DualRingLabelAutomationPeer(PluginDualRingLabel owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(PluginDualRingLabel);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        protected override string GetNameCore() => ((PluginDualRingLabel)Owner).AccessibleText;
    }
}

public sealed class PluginSpriteImage : Image, IDisposable
{
    private readonly IReadOnlyList<BitmapSource> _frames;
    private readonly DispatcherTimer _timer;
    private int _frame;
    public int FrameIndex => _frame;
    public bool IsAnimating => _timer.IsEnabled;
    public PluginSpriteImage(PluginSprite sprite)
    {
        var frames = new List<BitmapSource>();
        foreach (string frame in sprite.Frames)
        {
            var pixels = new byte[sprite.PixelWidth * sprite.PixelHeight * 4];
            for (int i = 0; i < frame.Length; i++)
            {
                int index = Convert.ToInt32(frame[i].ToString(), 16);
                var color = (Color)ColorConverter.ConvertFromString(sprite.Palette[index]);
                pixels[i * 4] = (byte)(color.B * color.A / 255); pixels[i * 4 + 1] = (byte)(color.G * color.A / 255);
                pixels[i * 4 + 2] = (byte)(color.R * color.A / 255); pixels[i * 4 + 3] = color.A;
            }
            var bitmap = BitmapSource.Create(sprite.PixelWidth, sprite.PixelHeight, 96, 96, PixelFormats.Pbgra32, null,
                pixels, sprite.PixelWidth * 4); bitmap.Freeze(); frames.Add(bitmap);
        }
        _frames = frames; Source = frames[0]; Width = sprite.PixelWidth * 2; Height = sprite.PixelHeight * 2;
        Stretch = Stretch.Uniform; RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1 / sprite.Fps) };
        _timer.Tick += (_, _) => { _frame = (_frame + 1) % _frames.Count; Source = _frames[_frame]; };
        Loaded += (_, _) => UpdateAnimation(); Unloaded += (_, _) => _timer.Stop();
        IsVisibleChanged += (_, _) => UpdateAnimation();
    }
    private void UpdateAnimation()
    {
        if (IsLoaded && IsVisible && _frames.Count > 1 && SystemParameters.ClientAreaAnimation) _timer.Start(); else _timer.Stop();
    }
    public void Dispose() => _timer.Stop();
}

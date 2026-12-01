using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Aether.Apps;
using Aether.Interop;
using Aether.Shell;

namespace Aether.Dock;

/// <summary>
/// Hover preview above a Dock icon: one live thumbnail per window (drawn by DWM itself, so it
/// costs Aether almost nothing), click to switch, × to close. Like the Windows taskbar.
/// </summary>
public sealed class WindowPreview : Window
{
    private const double CardW = 220, ThumbMaxW = 204, ThumbMaxH = 124;

    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal };
    private readonly List<(TaskWindow Win, Border Slot, IntPtr Thumb)> _cards = new();
    private IntPtr _hwnd;
    private FrameworkElement? _anchor;
    private Func<List<TaskWindow>>? _source;

    public FrameworkElement? Anchor => _anchor;

    public WindowPreview()
    {
        Title = "Aether Preview";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x1C, 0x1C, 0x22));
        Content = new Border { Padding = new Thickness(6), Child = _row };
        MouseEnter += (_, _) => PreviewHost.CancelClose();
        MouseLeave += (_, _) => PreviewHost.CloseSoon();
        SizeChanged += (_, _) => { Place(); Dispatcher.BeginInvoke(UpdateThumbs, DispatcherPriority.Render); };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        WindowEffects.AddExStyle(_hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE, Native.WS_EX_APPWINDOW);
        WindowEffects.MakeTransparent(this);
        WindowEffects.SetBlur(_hwnd, true);
        WindowEffects.SetCorners(_hwnd, Native.DWMWCP_ROUND);
        WindowEffects.SetBorderColor(_hwnd, Native.DWMWA_COLOR_NONE);
        HwndSource.FromHwnd(_hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == Native.WM_MOUSEACTIVATE) { handled = true; return new IntPtr(Native.MA_NOACTIVATE); }
            return IntPtr.Zero;
        });
    }

    /// <summary>Show (or switch to) the windows of one Dock icon.</summary>
    public void ShowFor(FrameworkElement anchor, Func<List<TaskWindow>> source)
    {
        _anchor = anchor;
        _source = source;
        Rebuild();
        if (!IsVisible) Show();
        Place();
    }

    /// <summary>Window list changed (opened / closed / renamed).</summary>
    public void Refresh()
    {
        if (!IsVisible || _source is null) return;
        if (_source().Count == 0) { PreviewHost.Close(); return; }
        Rebuild();
    }

    private void Rebuild()
    {
        ClearThumbs();
        _row.Children.Clear();
        var wins = _source?.Invoke() ?? new List<TaskWindow>();
        foreach (var w in wins.Take(8)) _row.Children.Add(Card(w));
        Dispatcher.BeginInvoke(UpdateThumbs, DispatcherPriority.Render);
    }

    private Border Card(TaskWindow w)
    {
        var icon = WindowIcon(w);
        var title = new TextBlock
        {
            Text = w.Title, Foreground = Brushes.White, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0),
        };
        var close = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Background = Brushes.Transparent, Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10,
                Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
            Visibility = Visibility.Hidden,
        };
        close.MouseEnter += (_, _) => close.Background = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C));
        close.MouseLeave += (_, _) => close.Background = Brushes.Transparent;
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; TaskWindows.Close(w); };
        close.MouseLeftButtonDown += (_, e) => e.Handled = true;

        var head = new DockPanel { Height = 24, LastChildFill = true };
        DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
        head.Children.Add(close);
        if (icon is not null)
        {
            var img = new Image { Source = icon, Width = 16, Height = 16 };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            head.Children.Add(img);
        }
        head.Children.Add(title);

        // The thumbnail is painted by DWM over this slot; minimized windows have no live image,
        // so the slot shows the app icon instead.
        var slot = new Border { Width = ThumbMaxW, Height = ThumbMaxH, Margin = new Thickness(0, 6, 0, 0) };
        if (Native.IsIconic(w.Hwnd) && icon is not null)
            slot.Child = new Image { Source = icon, Width = 48, Height = 48, Opacity = 0.85 };

        var card = new Border
        {
            Width = CardW, Padding = new Thickness(8, 6, 8, 8), Margin = new Thickness(2), CornerRadius = new CornerRadius(8),
            Background = Brushes.Transparent, Cursor = Cursors.Hand,
            Child = new StackPanel { Children = { head, slot } },
        };
        if (w.Hwnd == TaskWindows.Foreground) card.Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        card.MouseEnter += (_, _) => { card.Background = new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)); close.Visibility = Visibility.Visible; };
        card.MouseLeave += (_, _) =>
        {
            card.Background = w.Hwnd == TaskWindows.Foreground ? new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)) : Brushes.Transparent;
            close.Visibility = Visibility.Hidden;
        };
        card.MouseLeftButtonUp += (_, _) => { PreviewHost.Close(); Native.Activate(w.Hwnd); };
        card.MouseUp += (_, e) => { if (e.ChangedButton == MouseButton.Middle) { e.Handled = true; TaskWindows.Close(w); } };
        _cards.Add((w, slot, IntPtr.Zero));
        return card;
    }

    private static ImageSource? WindowIcon(TaskWindow w)
    {
        var path = w.AppId is not null && w.ExePath?.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase) != false
            ? "shell:AppsFolder\\" + w.AppId : w.ExePath ?? "";
        return ShellIcons.Get(path, 48) ?? (w.ExePath is null ? null : ShellIcons.Get(w.ExePath, 48));
    }

    // ---------------- placement ----------------
    private void Place()
    {
        if (_anchor is null || PresentationSource.FromVisual(_anchor) is null) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var p = _anchor.PointToScreen(new Point(_anchor.ActualWidth / 2, 0));
        double cx = p.X / dpi.DpiScaleX, top = p.Y / dpi.DpiScaleY;
        double screenW = SystemParameters.PrimaryScreenWidth;
        Left = Math.Round(Math.Clamp(cx - ActualWidth / 2, 8, Math.Max(8, screenW - ActualWidth - 8)));
        Top = Math.Round(top - ActualHeight - 12);
    }

    // ---------------- DWM thumbnails ----------------
    private void UpdateThumbs()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        for (int i = 0; i < _cards.Count; i++)
        {
            var (win, slot, thumb) = _cards[i];
            if (Native.IsIconic(win.Hwnd)) continue;
            if (thumb == IntPtr.Zero)
            {
                if (DwmRegisterThumbnail(_hwnd, win.Hwnd, out thumb) != 0) continue;
                _cards[i] = (win, slot, thumb);
            }
            if (PresentationSource.FromVisual(slot) is null) continue;
            DwmQueryThumbnailSourceSize(thumb, out var src);
            if (src.cx <= 0 || src.cy <= 0) continue;
            var o = slot.TranslatePoint(new Point(0, 0), this);
            double fit = Math.Min(ThumbMaxW / src.cx * dpi.DpiScaleX, ThumbMaxH / src.cy * dpi.DpiScaleY);
            double w = src.cx * fit / dpi.DpiScaleX, h = src.cy * fit / dpi.DpiScaleY;
            double x = o.X + (ThumbMaxW - w) / 2, y = o.Y + (ThumbMaxH - h) / 2;
            var props = new DWM_THUMBNAIL_PROPERTIES
            {
                dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_VISIBLE | DWM_TNP_OPACITY | DWM_TNP_SOURCECLIENTAREAONLY,
                rcDestination = new Native.RECT
                {
                    Left = (int)Math.Round(x * dpi.DpiScaleX), Top = (int)Math.Round(y * dpi.DpiScaleY),
                    Right = (int)Math.Round((x + w) * dpi.DpiScaleX), Bottom = (int)Math.Round((y + h) * dpi.DpiScaleY),
                },
                opacity = 255, fVisible = 1, fSourceClientAreaOnly = 0,
            };
            DwmUpdateThumbnailProperties(thumb, ref props);
        }
    }

    private void ClearThumbs()
    {
        foreach (var c in _cards) if (c.Thumb != IntPtr.Zero) DwmUnregisterThumbnail(c.Thumb);
        _cards.Clear();
    }

    public void HideNow()
    {
        ClearThumbs();
        _row.Children.Clear();
        _anchor = null;
        _source = null;
        Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        ClearThumbs();
        base.OnClosed(e);
    }

    private const int DWM_TNP_RECTDESTINATION = 0x1, DWM_TNP_OPACITY = 0x4, DWM_TNP_VISIBLE = 0x8, DWM_TNP_SOURCECLIENTAREAONLY = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public Native.RECT rcDestination;
        public Native.RECT rcSource;
        public byte opacity;
        public int fVisible;
        public int fSourceClientAreaOnly;
    }

    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }

    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumb);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);
}

/// <summary>One shared preview window with hover delays (open after a short rest, close after leaving).</summary>
public static class PreviewHost
{
    private static WindowPreview? _win;
    private static readonly DispatcherTimer OpenTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(380) };
    private static readonly DispatcherTimer CloseTimer = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(260) };
    private static FrameworkElement? _pendingAnchor;
    private static Func<List<TaskWindow>>? _pendingSource;

    static PreviewHost()
    {
        OpenTimer.Tick += (_, _) =>
        {
            OpenTimer.Stop();
            if (_pendingAnchor is null || _pendingSource is null || !_pendingAnchor.IsMouseOver) return;
            if (_pendingSource().Count == 0) return;
            DockWindow.HideLabel(_pendingAnchor);
            _win ??= new WindowPreview();
            _win.ShowFor(_pendingAnchor, _pendingSource);
        };
        CloseTimer.Tick += (_, _) => { CloseTimer.Stop(); Close(); };
        TaskWindows.Changed += () => Application.Current?.Dispatcher.BeginInvoke(() => _win?.Refresh(), DispatcherPriority.Background);
    }

    public static bool IsOpen => _win is { IsVisible: true };

    /// <summary>Mouse entered a Dock icon that may have windows.</summary>
    public static void Hover(FrameworkElement anchor, Func<List<TaskWindow>> source)
    {
        CloseTimer.Stop();
        _pendingAnchor = anchor;
        _pendingSource = source;
        if (IsOpen)
        {
            // Already showing another icon's windows: switch right away.
            if (_win!.Anchor != anchor)
            {
                if (source().Count == 0) { Close(); return; }
                _win.ShowFor(anchor, source);
            }
            return;
        }
        OpenTimer.Stop();
        OpenTimer.Start();
    }

    public static void Leave(FrameworkElement anchor)
    {
        if (_pendingAnchor == anchor) OpenTimer.Stop();
        if (IsOpen) CloseSoon();
    }

    public static bool ShowsFor(FrameworkElement anchor) => IsOpen && _win!.Anchor == anchor;

    public static void CloseSoon() { CloseTimer.Stop(); CloseTimer.Start(); }
    public static void CancelClose() => CloseTimer.Stop();

    public static void Close()
    {
        OpenTimer.Stop();
        CloseTimer.Stop();
        _win?.HideNow();
    }
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

namespace XtreamLive.Views;

/// <summary>
/// Hosts the mpv video surface (a native child window, navy when nothing is drawn) and shows
/// WPF content on top of it. A native window always paints over WPF ("airspace"), so the
/// overlay content lives in a small transparent window that follows this control on screen.
/// </summary>
[ContentProperty(nameof(OverlayContent))]
public sealed class VideoView : Border
{
    private readonly VideoHost _host = new();
    private Window? _overlay;
    private Window? _parent;

    public VideoView()
    {
        Child = _host;
        _host.HandleCreated += h => HandleReady?.Invoke(h);
        Loaded += OnLoaded;
        Unloaded += (_, _) => CloseOverlay();
        IsVisibleChanged += (_, _) => UpdateOverlay();
    }

    /// <summary>WPF content shown on top of the video.</summary>
    public object? OverlayContent { get; set; }

    /// <summary>The native window mpv draws into (IntPtr.Zero until created).</summary>
    public IntPtr VideoHandle => _host.Hwnd;

    /// <summary>Raised once the native video window exists.</summary>
    public event Action<IntPtr>? HandleReady;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _parent = Window.GetWindow(this);
        if (_parent is null || _overlay is not null) return;

        _overlay = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            Owner = _parent,
            Content = OverlayContent,
            Focusable = false,
        };
        _overlay.SetBinding(DataContextProperty, new System.Windows.Data.Binding(nameof(DataContext)) { Source = this });
        _overlay.SourceInitialized += (_, _) =>
        {
            // Clicking on-video controls must not steal focus from the main window.
            var hwnd = new WindowInteropHelper(_overlay).Handle;
            const int GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x80;
            var style = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(style | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW));
        };

        _parent.LocationChanged += (_, _) => UpdateOverlay();
        _parent.SizeChanged += (_, _) => UpdateOverlay();
        _parent.StateChanged += (_, _) => UpdateOverlay();
        _parent.Closed += (_, _) => CloseOverlay();
        LayoutUpdated += (_, _) => UpdateOverlay();

        UpdateOverlay();
    }

    private Rect _lastBounds;

    private void UpdateOverlay()
    {
        if (_overlay is null || _parent is null) return;

        bool show = IsVisible && _parent.IsVisible && _parent.WindowState != WindowState.Minimized
                    && ActualWidth > 0 && ActualHeight > 0 && PresentationSource.FromVisual(this) is not null;
        if (!show)
        {
            if (_overlay.IsVisible) _overlay.Hide();
            return;
        }

        var source = PresentationSource.FromVisual(this)!;
        var topLeftPx = PointToScreen(new Point(0, 0));
        var toDip = source.CompositionTarget!.TransformFromDevice;
        var topLeft = toDip.Transform(topLeftPx);
        var bounds = new Rect(topLeft.X, topLeft.Y, ActualWidth, ActualHeight);

        if (bounds != _lastBounds)
        {
            _lastBounds = bounds;
            _overlay.Left = bounds.X;
            _overlay.Top = bounds.Y;
            _overlay.Width = bounds.Width;
            _overlay.Height = bounds.Height;
        }
        if (!_overlay.IsVisible) _overlay.Show();
    }

    private void CloseOverlay()
    {
        if (_overlay is null) return;
        var o = _overlay;
        _overlay = null;
        try { o.Content = null; o.Close(); } catch { }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
}

/// <summary>Native child window that mpv renders into. Its own background is navy.</summary>
internal sealed class VideoHost : HwndHost
{
    private const string ClassName = "XtreamLiveVideoSurface";
    private static bool _registered;

    public IntPtr Hwnd { get; private set; }
    public event Action<IntPtr>? HandleCreated;

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        RegisterClassOnce();
        const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000, WS_CLIPSIBLINGS = 0x04000000;
        Hwnd = CreateWindowEx(0, ClassName, "", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | WS_CLIPSIBLINGS,
                              0, 0, 1, 1, hwndParent.Handle, IntPtr.Zero, GetModuleHandle(null), IntPtr.Zero);
        if (Hwnd == IntPtr.Zero) throw new InvalidOperationException("Could not create the video window.");
        var h = Hwnd;
        Dispatcher.BeginInvoke(() => HandleCreated?.Invoke(h));
        return new HandleRef(this, Hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        DestroyWindow(hwnd.Handle);
        Hwnd = IntPtr.Zero;
    }

    private static void RegisterClassOnce()
    {
        if (_registered) return;
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            style = 0x0003, // CS_HREDRAW | CS_VREDRAW
            lpfnWndProc = GetProcAddress(GetModuleHandle("user32.dll"), "DefWindowProcW"),
            hInstance = GetModuleHandle(null),
            hCursor = LoadCursor(IntPtr.Zero, 32512), // IDC_ARROW
            hbrBackground = CreateSolidBrush(0x002E1A0E), // navy #0E1A2E (COLORREF is 0x00BBGGRR)
            lpszClassName = ClassName,
        };
        if (RegisterClassEx(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410 /* already exists */)
            throw new InvalidOperationException("Could not register the video window class.");
        _registered = true;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr instance, int cursorName);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint color);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Point = System.Drawing.Point;

namespace WritingToolkit;

internal sealed class RightClickMenu : IDisposable
{
    private const int LeftDown = 0x0201, LeftUp = 0x0202, RightDown = 0x0204, RightUp = 0x0205;
    private const int MiddleDown = 0x0207, MouseWheel = 0x020A;
    private readonly Func<bool> canShow;
    private readonly Action<IntPtr> open;
    private readonly Window window;
    private readonly Dispatcher dispatcher;
    private readonly Dispatcher hookDispatcher;
    private readonly MouseHook hook;
    private readonly DispatcherTimer showTimer, dismissTimer;
    private IntPtr source, pressedWindow, visibleHandle;
    private Point anchor, pressedAt;
    private long expires, checkPositionThrough;
    private bool pressedOnCompanion, disposed, windowClosed;

    internal RightClickMenu(Func<bool> canShow, Action<IntPtr> open)
    {
        this.canShow = canShow;
        this.open = open;
        dispatcher = Dispatcher.CurrentDispatcher;
        var button = new Button { Content = "Open in Spofix", MinWidth = 134 };
        button.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryButton");
        button.Click += (_, _) => Choose();
        window = new Window
        {
            Title = "Open in Spofix",
            Content = button,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Background = Brushes.Transparent,
            AllowsTransparency = true,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true
        };
        window.SourceInitialized += (_, _) =>
        {
            IntPtr handle = new WindowInteropHelper(window).Handle;
            SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x08000000);
        };
        window.Closed += (_, _) => windowClosed = true;
        showTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
        showTimer.Tick += (_, _) => ShowPending();
        dismissTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        dismissTimer.Tick += (_, _) =>
        {
            IntPtr foreground = WindowsIntegration.GetForegroundWindow();
            long now = Environment.TickCount64;
            if (now >= expires || (foreground != source && foreground != visibleHandle) || GetAsyncKeyState(0x1B) < 0 ||
                (now < checkPositionThrough && !Volatile.Read(ref pressedOnCompanion) &&
                 !WindowsIntegration.PlaceRightClickMenu(window, anchor, source, keepIfClear: true)))
                Dismiss();
        };

        hook = ObserveMouse;
        var started = new TaskCompletionSource<Dispatcher?>();
        var thread = new Thread(() =>
        {
            Dispatcher worker = Dispatcher.CurrentDispatcher;
            IntPtr handle = SetWindowsHookEx(14, hook, GetModuleHandle(null), 0);
            started.SetResult(handle == IntPtr.Zero ? null : worker);
            if (handle == IntPtr.Zero)
                return;
            try { Dispatcher.Run(); }
            finally { UnhookWindowsHookEx(handle); }
        }) { IsBackground = true, Name = "Spofix mouse input" };
        thread.Start();
        if (started.Task.GetAwaiter().GetResult() is not { } workerDispatcher)
        {
            window.Close();
            throw new InvalidOperationException("Windows could not enable the right-click panel.");
        }
        hookDispatcher = workerDispatcher;
    }

    private IntPtr ObserveMouse(int code, IntPtr message, IntPtr data)
    {
        int kind = message.ToInt32();
        bool handled = false;
        if (code == 0 && kind is LeftDown or LeftUp or RightDown or RightUp or MiddleDown or MouseWheel)
        {
            // MSLLHOOKSTRUCT starts with a POINT in screen pixels.
            var point = new Point(Marshal.ReadInt32(data), Marshal.ReadInt32(data, sizeof(int)));
            if (kind == RightDown)
            {
                pressedAt = point;
                pressedWindow = GetAncestor(WindowFromPoint(point), 2);
            }
            IntPtr target = kind == RightUp &&
                            Math.Abs(point.X - pressedAt.X) <= 8 && Math.Abs(point.Y - pressedAt.Y) <= 8
                ? pressedWindow : IntPtr.Zero;
            if (kind == RightUp)
                pressedWindow = IntPtr.Zero;
            IntPtr companion = Volatile.Read(ref visibleHandle);
            bool onCompanion = (kind is LeftDown or LeftUp) && companion != IntPtr.Zero && WindowFromPoint(point) == companion;
            if (kind == LeftDown)
                handled = pressedOnCompanion = onCompanion;
            if (kind == LeftUp)
            {
                handled = pressedOnCompanion;
                pressedOnCompanion = false;
            }
            bool companionClick = handled && onCompanion;
            dispatcher.BeginInvoke(DispatcherPriority.Input, () => HandleMouse(kind, point, target, companionClick));
        }
        return handled ? new IntPtr(1) : CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private void HandleMouse(int kind, Point point, IntPtr target, bool companionClick)
    {
        if (disposed)
            return;
        if (kind == RightUp)
        {
            Dismiss();
            if (canShow() && IsSupportedWindow(target))
            {
                source = target;
                anchor = point;
                showTimer.Start();
            }
        }
        else if (kind == LeftUp && companionClick)
            Choose();
        else if (!companionClick)
            Dismiss();
    }

    private void ShowPending()
    {
        showTimer.Stop();
        if (!canShow() || WindowsIntegration.GetForegroundWindow() != source)
            return;
        window.Opacity = 0;
        window.Show();
        if (!WindowsIntegration.PlaceRightClickMenu(window, anchor, source))
        {
            Dismiss();
            return;
        }
        window.Opacity = 1;
        Volatile.Write(ref visibleHandle, new WindowInteropHelper(window).Handle);
        long shown = Environment.TickCount64;
        expires = shown + 20000;
        checkPositionThrough = shown + 600;
        dismissTimer.Start();
    }

    private static bool IsSupportedWindow(IntPtr window)
    {
        GetWindowThreadProcessId(window, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId || window == GetShellWindow())
            return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return !process.ProcessName.Equals("notepad", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private void Choose()
    {
        if (!window.IsVisible)
            return;
        IntPtr target = source;
        WindowsIntegration.FinishContextMenu(target, visibleHandle);
        Dismiss();
        open(target);
    }

    internal void Dismiss()
    {
        showTimer.Stop();
        dismissTimer.Stop();
        Volatile.Write(ref visibleHandle, IntPtr.Zero);
        source = IntPtr.Zero;
        if (window.IsVisible)
            window.Hide();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        Dismiss();
        if (!windowClosed)
            window.Close();
        hookDispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
    }

    private delegate IntPtr MouseHook(int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? module);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SetWindowsHookEx(int id, MouseHook callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int value);
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace WritingToolkit;

internal sealed class Hotkey : IDisposable
{
    private const int Id = 1;
    private readonly HwndSource source = new(new HwndSourceParameters("Spofix hotkey") { ParentWindow = new IntPtr(-3) });
    private bool registered;
    public event Action? Invoked;

    public Hotkey() => source.AddHook(HandleMessage);

    public bool Set(string shortcut)
    {
        var (modifiers, key) = Parse(shortcut);
        if (registered)
            UnregisterHotKey(source.Handle, Id);
        registered = RegisterHotKey(source.Handle, Id, modifiers | 0x4000, key);
        return registered;
    }

    internal static (uint Modifiers, uint Key) Parse(string shortcut)
    {
        string[] parts = shortcut.Split('+', StringSplitOptions.TrimEntries);
        uint modifiers = 0;
        foreach (string part in parts.SkipLast(1))
        {
            uint modifier = part.ToUpperInvariant() switch { "ALT" => 1, "CTRL" => 2, "SHIFT" => 4, "WIN" => 8, _ => 0 };
            if (modifier == 0 || (modifiers & modifier) != 0)
                throw InvalidShortcut();
            modifiers |= modifier;
        }
        string token = parts[^1].ToUpperInvariant();
        uint key = token is [>= 'A' and <= 'Z'] or [>= '0' and <= '9'] ? token[0] : 0u;
        if (token.StartsWith('F') && int.TryParse(token.AsSpan(1), out int number) && number is >= 1 and <= 24)
            key = (uint)(0x6F + number);
        return modifiers != 0 && IsSupportedKey(key) ? (modifiers, key) : throw InvalidShortcut();
    }

    internal static string? Format(Key key, ModifierKeys modifiers)
    {
        uint virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (modifiers == ModifierKeys.None || !IsSupportedKey(virtualKey))
            return null;

        var parts = new List<string>(5);
        if (modifiers.HasFlag(ModifierKeys.Control))
            parts.Add("Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt))
            parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Shift))
            parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Windows))
            parts.Add("Win");
        parts.Add(virtualKey >= 0x70 ? $"F{virtualKey - 0x6F}" : ((char)virtualKey).ToString());
        return string.Join('+', parts);
    }

    private static bool IsSupportedKey(uint key) =>
        key is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or (>= 0x70 and <= 0x87 and not 0x7B);

    private static ArgumentException InvalidShortcut() =>
        new("Use a shortcut such as Ctrl+Alt+W. Add at least one modifier and a letter, number or function key.");

    private IntPtr HandleMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0312 && wParam.ToInt32() == Id)
        {
            handled = true;
            Invoked?.Invoke();
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (registered)
            UnregisterHotKey(source.Handle, Id);
        source.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}

internal sealed record TextSelection(IntPtr Window, int[] Control, string Text, bool Editable);

internal static class WindowsIntegration
{
    internal const int TextLimit = 16_000;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private sealed record SelectionProbe(int[] Control, bool Editable, string? Text = null);

    internal static void SetAutoStart(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
            key.SetValue("WritingToolkit", $"\"{Environment.ProcessPath}\" --background");
        else
            key.DeleteValue("WritingToolkit", false);
    }

    internal static void RemoveLegacyBrowserIntegration()
    {
        string installFolder = Path.GetDirectoryName(SettingsStore.Folder)!;
        if (!string.Equals(Environment.ProcessPath, Path.Combine(installFolder, "Spofix.exe"), StringComparison.OrdinalIgnoreCase))
            return;

        // Older installers still register the browser host before starting the updated app.
        try
        {
            Registry.CurrentUser.DeleteSubKey(@"Software\Google\Chrome\NativeMessagingHosts\com.writingtoolkit.desktop", false);
            Registry.CurrentUser.DeleteSubKey(@"Software\Microsoft\Edge\NativeMessagingHosts\com.writingtoolkit.desktop", false);
            File.Delete(Path.Combine(installFolder, "native-messaging.json"));
            var folder = new DirectoryInfo(Path.Combine(installFolder, "BrowserExtension"));
            if (!folder.Exists || (folder.Attributes & FileAttributes.ReparsePoint) != 0)
                return;
            foreach (string file in new[] { "manifest.json", "background.js", "icon.png" })
                File.Delete(Path.Combine(folder.FullName, file));
            if (!folder.EnumerateFileSystemInfos().Any())
                folder.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException)
        {
            System.Diagnostics.Trace.TraceWarning("Spofix could not remove the previous browser integration: {0}", ex.Message);
        }
    }

    internal static async Task<TextSelection?> ReadSelectionAsync(IntPtr window, bool allowClipboard = false)
    {
        if (window == IntPtr.Zero)
            return null;
        try
        {
            SelectionProbe? probe = await Task.Run(() => ProbeSelection(window)).WaitAsync(TimeSpan.FromMilliseconds(650));
            if (probe is null || GetForegroundWindow() != window)
                return null;
            string? text = probe.Text;
            if (text is null && allowClipboard)
                text = await CopySelectionAsync(window);
            return string.IsNullOrWhiteSpace(text) || GetForegroundWindow() != window
                ? null : new(window, probe.Control, text, probe.Editable);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    private static SelectionProbe? ProbeSelection(IntPtr window)
    {
        if (GetForegroundWindow() != window)
            return null;
        SelectionProbe? probe = null;
        try
        {
            AutomationElement? focused = AutomationElement.FocusedElement;
            if (focused is null || focused.Current.IsPassword || focused.GetRuntimeId() is not { Length: > 0 } control)
                return null;
            bool editable = focused.TryGetCurrentPattern(ValuePattern.Pattern, out var value) &&
                            !((ValuePattern)value).Current.IsReadOnly;
            probe = new(control, editable);
            AutomationElement? element = focused;
            for (int level = 0; element is not null && level < 6; level++)
            {
                if (element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
                {
                    var ranges = ((TextPattern)pattern).GetSelection();
                    if (ranges is not { Length: 1 })
                        return probe;
                    var range = ranges[0];
                    string? text = range.GetText(TextLimit + 1);
                    editable |= range.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is false;
                    return new(control, editable, string.IsNullOrWhiteSpace(text) ? null : text);
                }
                element = TreeWalker.RawViewWalker.GetParent(element);
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException) { }
        return probe;
    }

    private static async Task<string?> CopySelectionAsync(IntPtr window)
    {
        uint copied = 0;
        IDataObject? prior = null;
        try
        {
            for (int attempt = 0; ModifiersHeld() && attempt < 20; attempt++)
                await Task.Delay(15);
            if (GetForegroundWindow() != window || ModifiersHeld())
                return null;

            uint sequence = GetClipboardSequenceNumber();
            prior = Clipboard.GetDataObject();
            if (GetWindowThreadProcessId(window, out uint sourceProcess) == 0 ||
                GetForegroundWindow() != window || !SendControlKey(0x43))
                return null;
            for (int attempt = 0; attempt < 16 && GetForegroundWindow() == window; attempt++)
            {
                await Task.Delay(15);
                IntPtr owner = GetClipboardOwner();
                if (owner == IntPtr.Zero || GetWindowThreadProcessId(owner, out uint ownerProcess) == 0 ||
                    ownerProcess != sourceProcess)
                    continue;
                // Delayed clipboard formats may update the sequence only when rendered.
                string text = Clipboard.GetText();
                uint candidate = GetClipboardSequenceNumber();
                if (candidate == sequence || GetClipboardOwner() != owner)
                    continue;
                copied = candidate;
                return text.Length > TextLimit ? text[..(TextLimit + 1)] : text;
            }
        }
        catch (ExternalException) { }
        finally
        {
            if (copied != 0 && GetClipboardSequenceNumber() == copied)
            {
                try
                {
                    if (prior is null)
                        Clipboard.Clear();
                    else
                        Clipboard.SetDataObject(prior, copy: true);
                }
                catch (ExternalException) { }
            }
        }
        return null;
    }

    internal static async Task<bool> ReplaceAsync(TextSelection original, string replacement)
    {
        if (!original.Editable || !SetForegroundWindow(original.Window))
            return false;
        TextSelection? now = await ReadSelectionAsync(original.Window, allowClipboard: true);
        if (now is null || !now.Editable || !original.Control.SequenceEqual(now.Control) ||
            now.Text != original.Text || GetForegroundWindow() != original.Window)
            return false;

        Clipboard.SetText(replacement);
        if (GetForegroundWindow() != original.Window)
            return false;
        return SendControlKey(0x56);
    }

    private static bool SendControlKey(ushort key)
    {
        Input[] keys = [Key(0x11), Key(key), Key(key, true), Key(0x11, true)];
        return SendInput((uint)keys.Length, keys, Marshal.SizeOf<Input>()) == keys.Length;
    }

    private static bool ModifiersHeld() =>
        GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x12) < 0 ||
        GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0;

    internal static void PlaceAtCursor(Window window)
    {
        var cursor = Forms.Cursor.Position;
        var handle = new WindowInteropHelper(window).EnsureHandle();
        const uint flags = 0x0001 | 0x0004 | 0x0010;
        SetWindowPos(handle, IntPtr.Zero, cursor.X + 12, cursor.Y + 18, 0, 0, flags);
        FitToWorkArea(window);
    }

    internal static void FinishContextMenu(IntPtr original, IntPtr companion)
    {
        if (GetForegroundWindow() == companion)
            SetForegroundWindow(original);
        if (GetForegroundWindow() == original)
            PostMessage(original, 0x001F, IntPtr.Zero, IntPtr.Zero);
    }

    internal static void PlaceRightClickMenu(Window window, System.Drawing.Point point)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(handle, out var bounds))
            return;
        var screen = Forms.Screen.FromPoint(point).WorkingArea;
        int width = bounds.Right - bounds.Left;
        int height = bounds.Bottom - bounds.Top;
        const int gap = 10;
        int x = point.X - width - gap;
        int y = point.Y - height / 2;
        if (point.X > screen.Right - width * 2 || x < screen.Left)
        {
            x = Math.Clamp(point.X + gap, screen.Left, Math.Max(screen.Left, screen.Right - width));
            y = point.Y - height - gap;
            if (y < screen.Top)
                y = point.Y + gap;
        }
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
        FitToWorkArea(window);
    }

    internal static void FitToWorkArea(Window window)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        if (!GetWindowRect(handle, out var rectangle))
            return;
        var screen = Forms.Screen.FromHandle(handle).WorkingArea;
        int x = Math.Max(screen.Left, Math.Min(rectangle.Left, screen.Right - (rectangle.Right - rectangle.Left)));
        int y = Math.Max(screen.Top, Math.Min(rectangle.Top, screen.Bottom - (rectangle.Bottom - rectangle.Top)));
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);
    }

    private static Input Key(ushort key, bool released = false) => new()
    {
        Type = 1,
        Data = new() { Keyboard = new() { Key = key, Flags = released ? 2u : 0u } }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Rectangle { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Input { internal uint Type; internal InputData Data; }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] internal KeyboardInput Keyboard;
        [FieldOffset(0)] internal MouseInput Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput { internal ushort Key, Scan; internal uint Flags, Time; internal UIntPtr Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { internal int X, Y; internal uint Data, Flags, Time; internal UIntPtr Extra; }

    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rectangle rectangle);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

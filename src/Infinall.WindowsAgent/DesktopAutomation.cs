using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace Infinall.WindowsAgent;

public sealed record DesktopScreenshot(string Path, string MimeType, int Width, int Height, long Bytes, object Foreground);

/// <summary>
/// Automazione desktop Windows eseguita nella sessione interattiva dell'utente.
/// Screenshot, mouse e tastiera sono tool distinti per evitare il costo di avviare PowerShell.
/// </summary>
public sealed class DesktopAutomation
{
    private readonly WorkspaceGuard _guard;
    private readonly AuditLog _audit;
    private static readonly SemaphoreSlim InputGate = new(1, 1);

    public DesktopAutomation(WorkspaceGuard guard, AuditLog audit)
    {
        _guard = guard;
        _audit = audit;
    }

    public object GetDesktopState()
    {
        EnsureWindows();
        var point = GetCursorPosition();
        var foreground = GetForegroundWindowInfo();
        return new
        {
            cursor = new { x = point.X, y = point.Y },
            foreground,
            displays = GetVirtualScreen(),
            interactive = Environment.UserInteractive
        };
    }

    public DesktopScreenshot CaptureScreenshot(string? path, bool includeCursor)
    {
        EnsureWindows();
        if (!Environment.UserInteractive)
            throw new InvalidOperationException("Lo screenshot richiede una sessione Windows interattiva e sbloccata.");

        var screen = GetVirtualScreen();
        var target = string.IsNullOrWhiteSpace(path)
            ? Path.Combine(Path.GetTempPath(), $"infinall-screen-{DateTime.Now:yyyyMMdd-HHmmssfff}.jpg")
            : _guard.Resolve(path);

        var directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

        var format = ExtensionFormat(target);
        using var bitmap = new Bitmap(screen.Width, screen.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(screen.Left, screen.Top, 0, 0, new Size(screen.Width, screen.Height), CopyPixelOperation.SourceCopy);
            if (includeCursor) DrawCursor(graphics, screen.Left, screen.Top);
        }

        if (format == ImageFormat.Jpeg)
            SaveJpeg(bitmap, target, 82L);
        else
            bitmap.Save(target, format);

        var info = new FileInfo(target);
        _audit.Add("screenshot", $"Schermata salvata in {target}", "ok");
        return new DesktopScreenshot(
            target,
            format == ImageFormat.Jpeg ? "image/jpeg" : "image/png",
            screen.Width,
            screen.Height,
            info.Length,
            GetForegroundWindowInfo());
    }

    public async Task<object> MoveMouseAsync(int x, int y, int durationMs, CancellationToken cancellationToken)
    {
        EnsureWindows();
        durationMs = Math.Clamp(durationMs, 0, 5000);
        await InputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var start = GetCursorPosition();
            if (durationMs == 0)
            {
                SetCursorPos(x, y);
            }
            else
            {
                var steps = Math.Clamp(durationMs / 12, 2, 240);
                for (var i = 1; i <= steps; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var progress = (double)i / steps;
                    SetCursorPos(
                        start.X + (int)Math.Round((x - start.X) * progress),
                        start.Y + (int)Math.Round((y - start.Y) * progress));
                    await Task.Delay(Math.Max(1, durationMs / steps), cancellationToken).ConfigureAwait(false);
                }
            }

            _audit.Add("mouse_move", $"Mouse spostato a {x},{y}", "ok");
            return new { moved = true, x, y, durationMs };
        }
        finally
        {
            InputGate.Release();
        }
    }

    public async Task<object> ClickMouseAsync(string button, int? x, int? y, int clicks, CancellationToken cancellationToken)
    {
        EnsureWindows();
        clicks = Math.Clamp(clicks, 1, 3);
        await InputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (x.HasValue != y.HasValue)
                throw new InvalidOperationException("Per indicare una posizione servono sia x sia y.");
            if (x.HasValue) SetCursorPos(x.Value, y!.Value);

            var normalized = string.IsNullOrWhiteSpace(button) ? "left" : button.Trim().ToLowerInvariant();
            var (down, up) = normalized switch
            {
                "left" => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
                "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
                "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
                _ => throw new InvalidOperationException("Pulsante mouse non valido. Usa left, right o middle.")
            };

            for (var i = 0; i < clicks; i++)
            {
                SendMouse(down);
                await Task.Delay(35, cancellationToken).ConfigureAwait(false);
                SendMouse(up);
                if (i + 1 < clicks) await Task.Delay(90, cancellationToken).ConfigureAwait(false);
            }

            var point = GetCursorPosition();
            _audit.Add("mouse_click", $"{normalized} click x{clicks} a {point.X},{point.Y}", "ok");
            return new { clicked = true, button = normalized, clicks, x = point.X, y = point.Y };
        }
        finally
        {
            InputGate.Release();
        }
    }

    public async Task<object> ScrollAsync(int delta, CancellationToken cancellationToken)
    {
        EnsureWindows();
        await InputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var input = new INPUT
            {
                type = INPUT_MOUSE,
                U = new InputUnion { mi = new MOUSEINPUT { mouseData = unchecked((uint)delta), dwFlags = MOUSEEVENTF_WHEEL } }
            };
            SendInputs([input]);
            _audit.Add("mouse_scroll", $"Scroll {delta}", "ok");
            return new { scrolled = true, delta };
        }
        finally
        {
            InputGate.Release();
        }
    }

    public async Task<object> TypeTextAsync(string text, int intervalMs, bool paste, CancellationToken cancellationToken)
    {
        EnsureWindows();
        if (text.Length > 100_000) throw new InvalidOperationException("Testo troppo lungo (limite 100.000 caratteri).");
        intervalMs = Math.Clamp(intervalMs, 0, 1000);

        await InputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (paste)
            {
                if (!TrySetClipboardText(text, out var error))
                    throw new InvalidOperationException("Impossibile copiare il testo negli appunti: " + error);
                SendKeyChord([VK_CONTROL, (ushort)'V']);
            }
            else
            {
                foreach (var rune in text.EnumerateRunes())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var value = rune.Value;
                    if (value <= ushort.MaxValue)
                    {
                        SendUnicode((ushort)value);
                    }
                    else
                    {
                        value -= 0x10000;
                        SendUnicode((ushort)(0xD800 + (value >> 10)));
                        SendUnicode((ushort)(0xDC00 + (value & 0x3FF)));
                    }
                    if (intervalMs > 0) await Task.Delay(intervalMs, cancellationToken).ConfigureAwait(false);
                }
            }

            _audit.Add("type_text", $"Digitati {text.Length} caratteri", "ok");
            return new { typed = true, characters = text.Length, mode = paste ? "clipboard" : "unicode", intervalMs };
        }
        finally
        {
            InputGate.Release();
        }
    }

    public async Task<object> PressKeysAsync(IReadOnlyList<string> keys, int repeat, CancellationToken cancellationToken)
    {
        EnsureWindows();
        if (keys.Count == 0) throw new InvalidOperationException("Indica almeno un tasto.");
        repeat = Math.Clamp(repeat, 1, 20);
        var virtualKeys = keys.Select(ParseVirtualKey).ToArray();

        await InputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var i = 0; i < repeat; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SendKeyChord(virtualKeys);
                if (i + 1 < repeat) await Task.Delay(60, cancellationToken).ConfigureAwait(false);
            }

            _audit.Add("press_keys", $"Tasti {string.Join('+', keys)} x{repeat}", "ok");
            return new { pressed = true, keys, repeat };
        }
        finally
        {
            InputGate.Release();
        }
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("L'automazione desktop è disponibile solo su Windows.");
    }

    private static object GetForegroundWindowInfo()
    {
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero) return new { processId = 0, process = "", title = "" };

        var length = GetWindowTextLength(handle);
        var builder = new StringBuilder(Math.Max(256, length + 1));
        _ = GetWindowText(handle, builder, builder.Capacity);
        _ = GetWindowThreadProcessId(handle, out var processId);
        string processName;
        try { processName = Process.GetProcessById((int)processId).ProcessName; }
        catch { processName = string.Empty; }
        return new { processId, process = processName, title = builder.ToString() };
    }

    private static Rectangle GetVirtualScreen() => new(
        GetSystemMetrics(SM_XVIRTUALSCREEN),
        GetSystemMetrics(SM_YVIRTUALSCREEN),
        Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN)),
        Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN)));

    private static Point GetCursorPosition()
    {
        if (!GetCursorPos(out var point)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return new Point(point.X, point.Y);
    }

    private static void DrawCursor(Graphics graphics, int offsetX, int offsetY)
    {
        var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref info) || (info.flags & CURSOR_SHOWING) == 0 || info.hCursor == IntPtr.Zero) return;

        var iconInfo = new ICONINFO();
        try
        {
            if (!GetIconInfo(info.hCursor, out iconInfo)) return;
            var x = info.ptScreenPos.X - offsetX - (int)iconInfo.xHotspot;
            var y = info.ptScreenPos.Y - offsetY - (int)iconInfo.yHotspot;
            DrawIconEx(graphics.GetHdc(), x, y, info.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL);
            graphics.ReleaseHdc();
        }
        finally
        {
            if (iconInfo.hbmColor != IntPtr.Zero) DeleteObject(iconInfo.hbmColor);
            if (iconInfo.hbmMask != IntPtr.Zero) DeleteObject(iconInfo.hbmMask);
        }
    }

    private static ImageFormat ExtensionFormat(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".jpg" or ".jpeg") return ImageFormat.Jpeg;
        if (extension == ".png") return ImageFormat.Png;
        throw new InvalidOperationException("Lo screenshot deve avere estensione .jpg, .jpeg o .png.");
    }

    private static void SaveJpeg(Bitmap bitmap, string path, long quality)
    {
        var codec = ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
        if (codec is null)
        {
            bitmap.Save(path, ImageFormat.Jpeg);
            return;
        }
        using var parameters = new EncoderParameters(1);
        // Qualifica esplicitamente per evitare ambiguita' con System.Text.Encoder
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        bitmap.Save(path, codec, parameters);
    }

    private static void SendMouse(uint flag)
    {
        var input = new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = flag } } };
        SendInputs([input]);
    }

    private static void SendUnicode(ushort codeUnit)
    {
        SendInputs([
            KeyInput(codeUnit, KEYEVENTF_UNICODE),
            KeyInput(codeUnit, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP)
        ]);
    }

    private static void SendKeyChord(IReadOnlyList<ushort> keys)
    {
        var inputs = new List<INPUT>(keys.Count * 2);
        foreach (var key in keys) inputs.Add(KeyInput(key, 0));
        for (var i = keys.Count - 1; i >= 0; i--) inputs.Add(KeyInput(keys[i], KEYEVENTF_KEYUP));
        SendInputs(inputs.ToArray());
    }

    private static INPUT KeyInput(ushort key, uint flags) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = (flags & KEYEVENTF_UNICODE) != 0 ? (ushort)0 : key, wScan = (flags & KEYEVENTF_UNICODE) != 0 ? key : (ushort)0, dwFlags = flags } }
    };

    private static void SendInputs(INPUT[] inputs)
    {
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length) throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows non ha accettato tutti gli input richiesti.");
    }

    private static ushort ParseVirtualKey(string key)
    {
        var normalized = key.Trim().ToUpperInvariant();
        if (normalized.Length == 1)
        {
            var vk = VkKeyScan(normalized[0]);
            if (vk != -1) return (ushort)(vk & 0xFF);
        }

        return normalized switch
        {
            "CTRL" or "CONTROL" => VK_CONTROL,
            "ALT" => VK_MENU,
            "SHIFT" => VK_SHIFT,
            "WIN" or "WINDOWS" => VK_LWIN,
            "ENTER" or "RETURN" => VK_RETURN,
            "TAB" => VK_TAB,
            "ESC" or "ESCAPE" => VK_ESCAPE,
            "SPACE" => VK_SPACE,
            "BACKSPACE" => VK_BACK,
            "DELETE" or "DEL" => VK_DELETE,
            "INSERT" or "INS" => VK_INSERT,
            "HOME" => VK_HOME,
            "END" => VK_END,
            "PAGEUP" or "PGUP" => VK_PRIOR,
            "PAGEDOWN" or "PGDN" => VK_NEXT,
            "UP" => VK_UP,
            "DOWN" => VK_DOWN,
            "LEFT" => VK_LEFT,
            "RIGHT" => VK_RIGHT,
            "F1" => VK_F1,
            "F2" => VK_F1 + 1,
            "F3" => VK_F1 + 2,
            "F4" => VK_F1 + 3,
            "F5" => VK_F1 + 4,
            "F6" => VK_F1 + 5,
            "F7" => VK_F1 + 6,
            "F8" => VK_F1 + 7,
            "F9" => VK_F1 + 8,
            "F10" => VK_F1 + 9,
            "F11" => VK_F1 + 10,
            "F12" => VK_F1 + 11,
            _ => throw new InvalidOperationException($"Tasto non riconosciuto: {key}.")
        };
    }

    private static bool TrySetClipboardText(string text, out string error)
    {
        error = string.Empty;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(25);
                continue;
            }

            try
            {
                if (!EmptyClipboard()) { error = new Win32Exception(Marshal.GetLastWin32Error()).Message; return false; }
                var bytes = Encoding.Unicode.GetBytes(text + '\0');
                var handle = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes.Length);
                if (handle == IntPtr.Zero) { error = "Memoria insufficiente."; return false; }
                var pointer = GlobalLock(handle);
                if (pointer == IntPtr.Zero) { GlobalFree(handle); error = "GlobalLock non riuscito."; return false; }
                Marshal.Copy(bytes, 0, pointer, bytes.Length);
                GlobalUnlock(handle);
                if (SetClipboardData(CF_UNICODETEXT, handle) == IntPtr.Zero)
                {
                    GlobalFree(handle);
                    error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                    return false;
                }
                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }

        error = "Appunti occupati da un'altra applicazione.";
        return false;
    }

    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;
    private const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004, MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010, MOUSEEVENTF_MIDDLEDOWN = 0x0020, MOUSEEVENTF_MIDDLEUP = 0x0040, MOUSEEVENTF_WHEEL = 0x0800;
    private const uint KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_UNICODE = 0x0004;
    private const int CURSOR_SHOWING = 0x00000001, DI_NORMAL = 0x0003;
    private const uint GMEM_MOVEABLE = 0x0002, CF_UNICODETEXT = 13;
    private const ushort VK_BACK = 0x08, VK_TAB = 0x09, VK_RETURN = 0x0D, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_ESCAPE = 0x1B, VK_SPACE = 0x20, VK_PRIOR = 0x21, VK_NEXT = 0x22, VK_END = 0x23, VK_HOME = 0x24, VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_INSERT = 0x2D, VK_DELETE = 0x2E, VK_LWIN = 0x5B, VK_F1 = 0x70;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct CURSORINFO { public int cbSize; public int flags; public IntPtr hCursor; public POINT ptScreenPos; }
    [StructLayout(LayoutKind.Sequential)] private struct ICONINFO { [MarshalAs(UnmanagedType.Bool)] public bool fIcon; public uint xHotspot; public uint yHotspot; public IntPtr hbmMask; public IntPtr hbmColor; }
    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public InputUnion U; }
    [StructLayout(LayoutKind.Explicit)] private struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)] private struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public UIntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public UIntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint numberOfInputs, INPUT[] inputs, int sizeOfInputStructure);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int maxCount);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr handle);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CURSORINFO cursorInfo);
    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out ICONINFO iconInfo);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int width, int height, int step, IntPtr brush, int flags);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern short VkKeyScan(char character);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalFree(IntPtr memory);
}

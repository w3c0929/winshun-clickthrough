// Click-through · ClickThrough.exe
// A resident WinShun plugin (JSON-RPC 2.0 on stdin/stdout, one line each).
// It reproduces AltSnap's ClickThrough: a window gets WS_EX_TRANSPARENT (clicks
// fall through) plus WS_EX_LAYERED with a faded alpha, stays on top, and is
// restored by toggling again, on shutdown, or (after a crash) on the next start.
//
// The exe declares the "elevated" permission, so when WinShun itself runs as
// administrator it also runs as administrator (from WinShun's confirmed copy)
// and can drive windows owned by elevated processes, which a normal-rights
// process cannot (UIPI). Build:
//   csc.exe /nologo /target:exe /codepage:65001 /out:ClickThrough.exe ClickThrough.cs

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace ClickThrough
{
    // ---- a small JSON reader/writer (the SDK's wire format needs no more) ----
    static class Json
    {
        public static object Parse(string text)
        {
            var p = new Parser(text);
            object value = p.ReadValue();
            p.SkipSpace();
            return value;
        }

        public static string Stringify(object value)
        {
            var b = new StringBuilder();
            Write(b, value);
            return b.ToString();
        }

        static void Write(StringBuilder b, object v)
        {
            if (v == null) { b.Append("null"); return; }
            string s = v as string;
            if (s != null) { WriteString(b, s); return; }
            if (v is bool) { b.Append((bool)v ? "true" : "false"); return; }
            if (v is int || v is long || v is uint || v is short || v is byte)
            {
                b.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
                return;
            }
            if (v is double || v is float || v is decimal)
            {
                double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) b.Append("null");
                else b.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            var map = v as IDictionary<string, object>;
            if (map != null)
            {
                b.Append('{');
                bool first = true;
                foreach (var pair in map)
                {
                    if (!first) b.Append(',');
                    first = false;
                    WriteString(b, pair.Key);
                    b.Append(':');
                    Write(b, pair.Value);
                }
                b.Append('}');
                return;
            }
            var list = v as System.Collections.IEnumerable;
            if (list != null)
            {
                b.Append('[');
                bool first = true;
                foreach (object item in list)
                {
                    if (!first) b.Append(',');
                    first = false;
                    Write(b, item);
                }
                b.Append(']');
                return;
            }
            WriteString(b, Convert.ToString(v, CultureInfo.InvariantCulture));
        }

        static void WriteString(StringBuilder b, string s)
        {
            b.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    case '\b': b.Append("\\b"); break;
                    case '\f': b.Append("\\f"); break;
                    default:
                        if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4"));
                        else b.Append(c);
                        break;
                }
            }
            b.Append('"');
        }

        sealed class Parser
        {
            readonly string s;
            int i;
            public Parser(string text) { s = text; i = 0; }

            public void SkipSpace()
            {
                while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            }

            public object ReadValue()
            {
                SkipSpace();
                if (i >= s.Length) throw new FormatException("unexpected end");
                char c = s[i];
                if (c == '{') return ReadObject();
                if (c == '[') return ReadArray();
                if (c == '"') return ReadString();
                if (c == 't') { Expect("true"); return true; }
                if (c == 'f') { Expect("false"); return false; }
                if (c == 'n') { Expect("null"); return null; }
                return ReadNumber();
            }

            void Expect(string word)
            {
                if (i + word.Length > s.Length || s.Substring(i, word.Length) != word)
                    throw new FormatException("bad literal");
                i += word.Length;
            }

            Dictionary<string, object> ReadObject()
            {
                var map = new Dictionary<string, object>();
                i++; // {
                SkipSpace();
                if (i < s.Length && s[i] == '}') { i++; return map; }
                while (true)
                {
                    SkipSpace();
                    string key = ReadString();
                    SkipSpace();
                    if (i >= s.Length || s[i] != ':') throw new FormatException("expected :");
                    i++;
                    map[key] = ReadValue();
                    SkipSpace();
                    if (i >= s.Length) throw new FormatException("unexpected end");
                    char c = s[i++];
                    if (c == '}') return map;
                    if (c != ',') throw new FormatException("expected , or }");
                }
            }

            List<object> ReadArray()
            {
                var list = new List<object>();
                i++; // [
                SkipSpace();
                if (i < s.Length && s[i] == ']') { i++; return list; }
                while (true)
                {
                    list.Add(ReadValue());
                    SkipSpace();
                    if (i >= s.Length) throw new FormatException("unexpected end");
                    char c = s[i++];
                    if (c == ']') return list;
                    if (c != ',') throw new FormatException("expected , or ]");
                }
            }

            string ReadString()
            {
                if (i >= s.Length || s[i] != '"') throw new FormatException("expected string");
                i++;
                var b = new StringBuilder();
                while (i < s.Length)
                {
                    char c = s[i++];
                    if (c == '"') return b.ToString();
                    if (c != '\\') { b.Append(c); continue; }
                    if (i >= s.Length) break;
                    char e = s[i++];
                    switch (e)
                    {
                        case '"': b.Append('"'); break;
                        case '\\': b.Append('\\'); break;
                        case '/': b.Append('/'); break;
                        case 'b': b.Append('\b'); break;
                        case 'f': b.Append('\f'); break;
                        case 'n': b.Append('\n'); break;
                        case 'r': b.Append('\r'); break;
                        case 't': b.Append('\t'); break;
                        case 'u':
                            if (i + 4 > s.Length) throw new FormatException("bad \\u");
                            b.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber));
                            i += 4;
                            break;
                        default: throw new FormatException("bad escape");
                    }
                }
                throw new FormatException("unterminated string");
            }

            object ReadNumber()
            {
                int start = i;
                if (i < s.Length && (s[i] == '-' || s[i] == '+')) i++;
                bool real = false;
                while (i < s.Length)
                {
                    char c = s[i];
                    if (c >= '0' && c <= '9') { i++; continue; }
                    if (c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-') { real = true; i++; continue; }
                    break;
                }
                string text = s.Substring(start, i - start);
                if (!real)
                {
                    long l;
                    if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return l;
                }
                return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }
    }

    // ---- Win32 ----
    static class Native
    {
        public delegate bool EnumProc(IntPtr h, IntPtr l);

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr p);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder b, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder b, int n);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] public static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
        [DllImport("user32.dll", SetLastError = true)] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint color, byte alpha, uint flags);
        [DllImport("user32.dll")] public static extern bool GetLayeredWindowAttributes(IntPtr h, out uint color, out byte alpha, out uint flags);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr p, uint flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")] public static extern void SetLastError(uint error);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X; public int Y; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

        // The faded look is a separate click-through overlay showing a DWM
        // thumbnail of the tracked window; the tracked window itself becomes
        // fully transparent (alpha 0), so the system routes clicks to the
        // window below and its controls (a layered alpha > 0 would only
        // activate it).
        [StructLayout(LayoutKind.Sequential)]
        public struct DWM_THUMBNAIL_PROPERTIES
        {
            public uint dwFlags; public RECT rcDestination; public RECT rcSource;
            public byte opacity; public bool fVisible; public bool fSourceClientAreaOnly;
        }
        [DllImport("dwmapi.dll")] public static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);
        [DllImport("dwmapi.dll")] public static extern int DwmUnregisterThumbnail(IntPtr thumb);
        [DllImport("dwmapi.dll")] public static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT value, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmFlush();

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr h, bool altTab);
        [DllImport("user32.dll")] public static extern bool PeekMessage(out MSG msg, IntPtr hWnd, uint min, uint max, uint remove);
        [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] public static extern IntPtr DispatchMessage(ref MSG msg);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT rect);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("shcore.dll")] public static extern int SetProcessDpiAwareness(int value);

        // Focus hook: before the click is routed, activate the top-level
        // window below the click-through window, so the first click also
        // gives that window (and its control) keyboard focus.
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        public delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData; public uint flags; public uint time; public UIntPtr dwExtraInfo; }
        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint threadId);
        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        public static extern int GetMessage(out MSG msg, IntPtr hWnd, uint min, uint max);
        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
        [DllImport("user32.dll")]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")]
        public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int vKey);
        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO
        {
            public int cbSize; public int flags;
            public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
            public RECT rcCaret;
        }
        [DllImport("user32.dll")]
        public static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);
        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public IntPtr hwnd; public uint message; public UIntPtr wParam; public IntPtr lParam;
            public uint time; public POINT pt; public uint lPrivate;
        }
    }

    sealed class CtWindow
    {
        public long Hwnd;
        public string Title = "";
        public string Process = "";
        public string Path = "";
        public bool Transparent;
        public bool Foreground;
        public bool Minimized;
    }

    sealed class CtApplied
    {
        public string Error = "";
        public int ErrorCode;
        public long Hwnd;
        public long ExStyle;
        public int OldAlpha = 255;
        public bool AlphaChanged;
        public int AppliedAlpha;
        public string Class = "";
        public string Title = "";
        public uint OwnerPid;
        public string Owner = "";
    }

    static class Ct
    {
        const int GWL_EXSTYLE = -20;
        const long WS_EX_TOPMOST = 0x8;
        const long WS_EX_TRANSPARENT = 0x20;
        const long WS_EX_TOOLWINDOW = 0x80;
        const long WS_EX_LAYERED = 0x80000;
        const uint LWA_ALPHA = 2;
        const uint SWP_NOSIZE = 1;
        const uint SWP_NOMOVE = 2;
        const uint SWP_NOACTIVATE = 0x10;
        const uint SWP_NOOWNERZORDER = 0x200;
        static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

        public static long Style(IntPtr h) { return Native.GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64(); }

        public static bool WindowExists(long hwnd) { return Native.IsWindow(new IntPtr(hwnd)); }
        public static string ClassName(long hwnd) { return ClassOf(new IntPtr(hwnd)); }
        public static string ProcessPath(uint pid) { return PathOf(pid); }

        static string ClassOf(IntPtr h)
        {
            var b = new StringBuilder(256);
            Native.GetClassName(h, b, b.Capacity);
            return b.ToString();
        }

        static string TitleOf(IntPtr h)
        {
            int n = Native.GetWindowTextLength(h);
            if (n <= 0) return "";
            var b = new StringBuilder(n + 1);
            Native.GetWindowText(h, b, b.Capacity);
            return b.ToString();
        }

        static string PathOf(uint pid)
        {
            IntPtr p = Native.OpenProcess(0x1000, false, pid);
            if (p == IntPtr.Zero) return "";
            try
            {
                var b = new StringBuilder(1024);
                int size = b.Capacity;
                return Native.QueryFullProcessImageName(p, 0, b, ref size) ? b.ToString() : "";
            }
            finally { Native.CloseHandle(p); }
        }

        public static bool Cloaked(IntPtr h)
        {
            int v;
            return Native.DwmGetWindowAttribute(h, 14, out v, sizeof(int)) == 0 && v != 0;
        }

        public static CtWindow[] Snapshot()
        {
            var list = new List<CtWindow>();
            uint me = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
            IntPtr fg = Native.GetForegroundWindow();
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h)) return true;
                string cls = ClassOf(h);
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return true;
                if (Cloaked(h)) return true;
                string title = TitleOf(h);
                if (title.Length == 0) return true;
                long ex = Style(h);
                if ((ex & WS_EX_TOOLWINDOW) != 0) return true;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == me) return true;
                string path = PathOf(pid);
                string program = path.Length > 0 ? System.IO.Path.GetFileName(path) : "";
                if (string.Equals(program, "WinShun.exe", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(program, "WinShunPluginHost.exe", StringComparison.OrdinalIgnoreCase))
                    return true;
                var w = new CtWindow();
                w.Hwnd = h.ToInt64();
                w.Title = title;
                w.Process = program;
                w.Path = path;
                w.Transparent = (ex & WS_EX_TRANSPARENT) != 0;
                w.Foreground = h == fg;
                w.Minimized = Native.IsIconic(h);
                list.Add(w);
                return true;
            }, IntPtr.Zero);
            list.Sort(delegate(CtWindow a, CtWindow b)
            {
                if (a.Foreground != b.Foreground) return a.Foreground ? -1 : 1;
                return string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
            });
            return list.ToArray();
        }

        // Adds WS_EX_TRANSPARENT|WS_EX_LAYERED, fades the window (unless it is
        // already see-through), and keeps it on top. CtApplied.Error is empty
        // on success; the saved fields are what Restore needs.
        public static CtApplied Apply(long hwndLong, int transparency)
        {
            var r = new CtApplied();
            IntPtr h = new IntPtr(hwndLong);
            if (!Native.IsWindow(h)) { r.Error = "window is gone"; return r; }
            IntPtr root = Native.GetAncestor(h, 2);
            if (root != IntPtr.Zero) h = root;

            long ex = Style(h);
            uint color;
            byte alpha = 255;
            uint flags = 0;
            bool haveAlpha = (ex & WS_EX_LAYERED) != 0
                && Native.GetLayeredWindowAttributes(h, out color, out alpha, out flags) && (flags & LWA_ALPHA) != 0;
            bool alreadyTransparent = haveAlpha && alpha != 255;

            r.Hwnd = h.ToInt64();
            r.ExStyle = ex;
            r.OldAlpha = haveAlpha ? alpha : 255;
            r.AlphaChanged = !alreadyTransparent;
            r.Class = ClassOf(h);
            r.Title = TitleOf(h);
            Native.GetWindowThreadProcessId(h, out r.OwnerPid);
            r.Owner = PathOf(r.OwnerPid);

            long newEx = ex | WS_EX_LAYERED | WS_EX_TRANSPARENT;
            int setError = 0;
            if (newEx != ex)
            {
                Native.SetLastError(0);
                Native.SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(newEx));
                setError = Marshal.GetLastWin32Error();
            }

            int transp = Math.Max(0, Math.Min(100, transparency));
            int a = (255 * (100 - transp) + 50) / 100;
            r.AppliedAlpha = alreadyTransparent ? 0 : a;
            if (!alreadyTransparent) Native.SetLayeredWindowAttributes(h, 0, (byte)a, LWA_ALPHA);

            Native.SetWindowPos(h, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);

            if ((Style(h) & WS_EX_TRANSPARENT) == 0)
            {
                // Refused (usually a window of another user, or elevated).
                Native.SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex));
                if (!alreadyTransparent && haveAlpha) Native.SetLayeredWindowAttributes(h, 0, alpha, LWA_ALPHA);
                r.ErrorCode = setError;
                r.Error = "cannot change this window";
            }
            return r;
        }

        // Returns "" when done (or the window is gone / is not the one saved).
        public static string Restore(long hwndLong, long origExStyle, int oldAlpha, bool alphaChanged, string savedClass)
        {
            IntPtr h = new IntPtr(hwndLong);
            if (!Native.IsWindow(h)) return "";
            if (savedClass.Length > 0 && !string.Equals(ClassOf(h), savedClass, StringComparison.OrdinalIgnoreCase)) return "";
            long ex = Style(h);
            long newEx = ex & ~WS_EX_TRANSPARENT;
            if ((origExStyle & WS_EX_LAYERED) != 0) newEx |= WS_EX_LAYERED;
            else newEx &= ~WS_EX_LAYERED;
            if (newEx != ex) Native.SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(newEx));
            if (alphaChanged && (origExStyle & WS_EX_LAYERED) != 0)
                Native.SetLayeredWindowAttributes(h, 0, (byte)oldAlpha, LWA_ALPHA);
            IntPtr after = (origExStyle & WS_EX_TOPMOST) != 0 ? HWND_TOPMOST : HWND_NOTOPMOST;
            Native.SetWindowPos(h, after, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            return "";
        }

        public static long TargetHwnd(bool useCursor)
        {
            IntPtr h;
            if (useCursor)
            {
                Native.POINT p;
                if (!Native.GetCursorPos(out p)) return 0;
                h = Native.WindowFromPoint(p);
            }
            else h = Native.GetForegroundWindow();
            if (h == IntPtr.Zero) return 0;
            IntPtr root = Native.GetAncestor(h, 2);
            return (root != IntPtr.Zero ? root : h).ToInt64();
        }

        public static string WindowTitle(long hwnd) { return TitleOf(new IntPtr(hwnd)); }

        // Undo a modifier + wheel tint: take our WS_EX_LAYERED off again, or
        // put the alpha back a window that was already layered had.
        public static void RestoreTint(long hwndLong, long origExStyle, int oldAlpha, string savedClass)
        {
            IntPtr h = new IntPtr(hwndLong);
            if (!Native.IsWindow(h)) return;
            if (savedClass.Length > 0 && !string.Equals(ClassOf(h), savedClass, StringComparison.OrdinalIgnoreCase)) return;
            long ex = Style(h);
            long newEx = ex & ~WS_EX_LAYERED;
            if ((origExStyle & WS_EX_LAYERED) != 0) newEx |= WS_EX_LAYERED;
            if (newEx != ex) Native.SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(newEx));
            if ((origExStyle & WS_EX_LAYERED) != 0)
                Native.SetLayeredWindowAttributes(h, 0, (byte)oldAlpha, LWA_ALPHA);
        }
    }

    // ---- the plugin ----
    // The semi-transparent visual: a native borderless, click-through,
    // topmost popup showing a live DWM thumbnail of the (now invisible)
    // tracked window. A native window has client size == window size, so the
    // thumbnail maps 1:1 on every window; no WinForms/DPI frame to offset it.
    sealed class NativeOverlay
    {
        readonly object m_lock = new object();
        long m_target;
        int m_alpha = 255;
        IntPtr m_hwnd;
        IntPtr m_thumb;
        long m_thumbTarget;
        bool m_failedLogged;
        int m_lastAlpha = -1;
        bool m_bringToFront = true;
        Thread m_thread;
        ManualResetEventSlim m_ready;

        // Returns true only when the thumbnail is actually registered: the
        // caller then makes the real window invisible. On failure the window
        // keeps its faded alpha, so it never ends up fully invisible.
        public bool Attach(long target, int alpha)
        {
            lock (m_lock) { m_target = target; m_alpha = Math.Max(0, Math.Min(255, alpha)); m_failedLogged = false; m_bringToFront = true; }
            if (!Ensure()) return false;
            for (int i = 0; i < 50; i++)
            {
                bool ok;
                lock (m_lock) ok = m_thumb != IntPtr.Zero && m_thumbTarget == target;
                if (ok) return true;
                if (!Native.IsWindow(new IntPtr(target)) || Native.IsIconic(new IntPtr(target))) break;
                Thread.Sleep(10);
            }
            Detach();
            return false;
        }

        public void SetAlpha(int alpha)
        {
            lock (m_lock) m_alpha = Math.Max(0, Math.Min(255, alpha));
        }

        // Same, applied at once on the caller's thread: the swap to the
        // thumbnail has to happen in the frame the real window disappears.
        public void SetAlphaNow(int alpha)
        {
            alpha = Math.Max(0, Math.Min(255, alpha));
            IntPtr h;
            lock (m_lock) { m_alpha = alpha; h = m_hwnd; }
            if (h != IntPtr.Zero) Native.SetLayeredWindowAttributes(h, 0, (byte)alpha, 2);
        }

        public void Detach()
        {
            lock (m_lock) m_target = 0;
        }

        bool Ensure()
        {
            if (m_thread != null) return m_hwnd != IntPtr.Zero;
            m_ready = new ManualResetEventSlim(false);
            m_thread = new Thread(Run);
            m_thread.IsBackground = true;
            m_thread.Start();
            m_ready.Wait(2500);
            return m_hwnd != IntPtr.Zero;
        }

        void Run()
        {
            try
            {
                // The predefined STATIC class is enough for a borderless popup
                // that only shows a DWM thumbnail; no custom class/non-client
                // frame to misalign it.
                m_hwnd = Native.CreateWindowExW(0x080800A8u, "STATIC", "", 0x80000000u,
                    0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(null), IntPtr.Zero);
                if (m_hwnd == IntPtr.Zero)
                {
                    Console.Error.WriteLine("clickthrough: overlay window failed: " + Marshal.GetLastWin32Error());
                    m_ready.Set();
                    return;
                }
                Native.SetLayeredWindowAttributes(m_hwnd, 0, 0, 2);
                Native.ShowWindow(m_hwnd, 4); // SW_SHOWNOACTIVATE
                Update(m_hwnd);               // register the thumbnail before returning
                m_ready.Set();
                Native.MSG msg;
                while (true)
                {
                    while (Native.PeekMessage(out msg, IntPtr.Zero, 0, 0, 1))
                    {
                        Native.TranslateMessage(ref msg);
                        Native.DispatchMessage(ref msg);
                    }
                    Update(m_hwnd);
                    Thread.Sleep(25);
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("clickthrough: overlay thread failed: " + e.Message);
                m_ready.Set();
            }
        }

        void Update(IntPtr h)
        {
            long target;
            int alpha;
            lock (m_lock) { target = m_target; alpha = m_alpha; }
            IntPtr t = new IntPtr(target);
            if (target == 0 || !Native.IsWindow(t) || !Native.IsWindowVisible(t) || Native.IsIconic(t))
            {
                if (Native.IsWindowVisible(h)) Native.ShowWindow(h, 0); // SW_HIDE
                lock (m_lock) m_bringToFront = true;
                return;
            }
            int cloaked;
            if (Native.DwmGetWindowAttribute(t, 14, out cloaked, sizeof(int)) == 0 && cloaked != 0)
            {
                // On another virtual desktop: do not show its thumbnail here.
                if (Native.IsWindowVisible(h)) Native.ShowWindow(h, 0);
                lock (m_lock) m_bringToFront = true;
                return;
            }
            Native.RECT r;
            int size = Marshal.SizeOf(typeof(Native.RECT));
            if (Native.DwmGetWindowAttribute(t, 9, out r, size) != 0) // DWMWA_EXTENDED_FRAME_BOUNDS
            {
                if (!Native.GetWindowRect(t, out r)) return;
            }
            int w = r.Right - r.Left, ht = r.Bottom - r.Top;
            if (w <= 0 || ht <= 0)
            {
                if (Native.IsWindowVisible(h)) Native.ShowWindow(h, 0);
                lock (m_lock) m_bringToFront = true;
                return;
            }
            // Bring the overlay to the top once per show; on later frames only
            // move/resize it and leave the Z order alone. Re-asserting topmost
            // every 25 ms would push it above popup menus and dialogs that are
            // drawn over the click-through surface.
            bool bring;
            lock (m_lock) { bring = m_bringToFront; m_bringToFront = false; }
            Native.SetWindowPos(h, new IntPtr(-1), r.Left, r.Top, w, ht, bring ? 0x10u : 0x14u); // SWP_NOACTIVATE, + SWP_NOZORDER after the first frame

            IntPtr thumb;
            long thumbTarget;
            lock (m_lock) { thumb = m_thumb; thumbTarget = m_thumbTarget; }
            if (thumb != IntPtr.Zero && thumbTarget != target)
            {
                Native.DwmUnregisterThumbnail(thumb);
                lock (m_lock) { m_thumb = IntPtr.Zero; m_thumbTarget = 0; }
                thumb = IntPtr.Zero;
            }
            if (thumb == IntPtr.Zero)
            {
                int hr = Native.DwmRegisterThumbnail(h, t, out thumb);
                if (hr != 0)
                {
                    thumb = IntPtr.Zero;
                    if (!m_failedLogged)
                    {
                        Console.Error.WriteLine("clickthrough: DWM thumbnail failed: " + hr);
                        m_failedLogged = true;
                    }
                }
                lock (m_lock) { m_thumb = thumb; m_thumbTarget = thumb != IntPtr.Zero ? target : 0; }
            }
            if (thumb != IntPtr.Zero)
            {
                var p = new Native.DWM_THUMBNAIL_PROPERTIES();
                p.dwFlags = 0x1 | 0x4 | 0x8; // dest, opacity, visible
                p.rcDestination = new Native.RECT { Left = 0, Top = 0, Right = w, Bottom = ht };
                p.opacity = 255;
                p.fVisible = true;
                p.fSourceClientAreaOnly = false;
                Native.DwmUpdateThumbnailProperties(thumb, ref p);
            }
            if (alpha != m_lastAlpha)
            {
                Native.SetLayeredWindowAttributes(h, 0, (byte)alpha, 2);
                m_lastAlpha = alpha;
            }
            if (!Native.IsWindowVisible(h)) Native.ShowWindow(h, 4);
        }
    }

    sealed class Plugin
    {
        TextReader m_in;
        StreamWriter m_out;
        readonly Queue<string> m_queued = new Queue<string>();
        Dictionary<string, object> m_settings = new Dictionary<string, object>();
        Dictionary<string, object> m_tracked;
        // Windows this plugin made see-through with the modifier + wheel, in
        // the order they were tinted: what a restore puts back, and what a
        // click-through of one of them keeps as its visual opacity.
        readonly List<Dictionary<string, object>> m_tints = new List<Dictionary<string, object>>();
        int m_visualTint = -1; // the overlay's opacity (%), while a click-through is shown

        // All window changes run on one background thread, in order: the mouse
        // hook and the hotkey handler only look and post. A window API sent to
        // a busy window otherwise freezes the hook (the wait cursor) and lets
        // the state be changed from two threads at once.
        readonly Queue<Action> m_work = new Queue<Action>();
        readonly AutoResetEvent m_workSignal = new AutoResetEvent(false);
        Thread m_worker;
        int m_workSeq;
        readonly object m_outLock = new object();
        string m_dataDir = "";
        string m_locale = "zh";
        bool m_hostHotkeys;
        string m_hotkey = "";
        string m_restoreKey = "";
        bool m_shuttingDown;
        int m_toolSeq = 1;

        NativeOverlay m_overlay;
        int m_lastHotkeyTick;

        readonly object m_focusLock = new object();
        IntPtr m_focusHook;
        Thread m_focusThread;
        Native.HookProc m_focusProc;
        long m_focusTarget;
        bool m_focusActive;
        int m_lastHoverTick;
        const int WH_MOUSE_LL = 14;
        const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207;
        const int WM_MOUSEMOVE = 0x0200;
        const int WM_MOUSEWHEEL = 0x020A, WM_MOUSEHWHEEL = 0x020E;

        static void Log(string text)
        {
            Console.Error.WriteLine("clickthrough: " + text);
            // Tests read the decisions from a file: CLICKTHROUGH_LOG names one.
            // Set by the test harness only; nothing in WinShun sets it.
            try
            {
                string path = Environment.GetEnvironmentVariable("CLICKTHROUGH_LOG");
                if (!string.IsNullOrEmpty(path)) File.AppendAllText(path, "clickthrough: " + text + "\r\n");
            }
            catch { }
        }

        // For a test driving the hook only: written to CLICKTHROUGH_LOG alone,
        // so a click never costs the journal an entry otherwise.
        static void LogDrill(string text)
        {
            try
            {
                string path = Environment.GetEnvironmentVariable("CLICKTHROUGH_LOG");
                if (!string.IsNullOrEmpty(path)) File.AppendAllText(path, "clickthrough: " + text + "\r\n");
            }
            catch { }
        }

        public int Run()
        {
            m_in = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            m_out = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false));
            m_out.AutoFlush = true;
            while (!m_shuttingDown)
            {
                string line = m_queued.Count > 0 ? m_queued.Dequeue() : m_in.ReadLine();
                if (line == null) break;
                if (line.Trim().Length == 0) continue;
                Dictionary<string, object> message;
                try { message = Json.Parse(line) as Dictionary<string, object>; }
                catch (Exception e) { Log("not JSON: " + e.Message); continue; }
                if (message != null) Handle(message);
            }
            return 0;
        }

        static string Str(object v) { return v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture); }
        static Dictionary<string, object> Obj(object v) { return v as Dictionary<string, object>; }

        static long Long(object v)
        {
            if (v == null) return 0;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); }
            catch { return 0; }
        }

        static int Int(object v, int fallback)
        {
            if (v == null) return fallback;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        static bool Bool(object v, bool fallback)
        {
            if (v == null) return fallback;
            if (v is bool) return (bool)v;
            return string.Equals(Str(v), "true", StringComparison.OrdinalIgnoreCase);
        }

        static Dictionary<string, object> Make(params object[] pairs)
        {
            var map = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2) map[Str(pairs[i])] = pairs[i + 1];
            return map;
        }

        void Send(Dictionary<string, object> message)
        {
            lock (m_outLock)
            {
                try
                {
                    m_out.WriteLine(Json.Stringify(message));
                    m_out.Flush();
                }
                catch { }
            }
        }

        void StartWorker()
        {
            if (m_worker != null) return;
            m_worker = new Thread(delegate()
            {
                while (true)
                {
                    Action work = null;
                    lock (m_work) { if (m_work.Count > 0) work = m_work.Dequeue(); }
                    if (work == null) { m_workSignal.WaitOne(1000); continue; }
                    int started = Environment.TickCount;
                    int seq = ++m_workSeq;
                    Log("work begin #" + seq.ToString(CultureInfo.InvariantCulture));
                    try { work(); }
                    catch (Exception e) { Log("work failed #" + seq.ToString(CultureInfo.InvariantCulture) + ": " + e.Message); }
                    int spent = unchecked(Environment.TickCount - started);
                    if (spent >= 100) Log("work slow #" + seq.ToString(CultureInfo.InvariantCulture) + ": " + spent + " ms");
                }
            });
            m_worker.IsBackground = true;
            m_worker.Start();
        }

        // One serial queue for every window change: no two of them race for
        // the state or for the same window.
        void Post(Action work)
        {
            lock (m_work) { m_work.Enqueue(work); }
            m_workSignal.Set();
        }

        void PostAndWait(Action work)
        {
            if (m_worker == null) { work(); return; }
            var done = new ManualResetEventSlim(false);
            Post(delegate()
            {
                try { work(); }
                finally { done.Set(); }
            });
            done.Wait(5000);
        }

        void Reply(object id, Dictionary<string, object> result)
        {
            Send(Make("jsonrpc", "2.0", "id", id, "result", result ?? new Dictionary<string, object>()));
        }

        void ReplyError(object id, int code, string text)
        {
            Send(Make("jsonrpc", "2.0", "id", id, "error", Make("code", code, "message", text)));
        }

        void Notify(string method, Dictionary<string, object> parameters)
        {
            Send(Make("jsonrpc", "2.0", "method", method, "params", parameters));
        }

        void DebugLog(string text)
        {
            Notify("winshun/log", Make("level", "info", "text", text));
        }

        void Handle(Dictionary<string, object> message)
        {
            string method = Str(message.ContainsKey("method") ? message["method"] : null);
            object id = message.ContainsKey("id") ? message["id"] : null;
            var p = Obj(message.ContainsKey("params") ? message["params"] : null) ?? new Dictionary<string, object>();
            switch (method)
            {
                case "initialize":
                {
                    m_settings = Obj(p.ContainsKey("settings") ? p["settings"] : null) ?? new Dictionary<string, object>();
                    m_locale = Str(p.ContainsKey("locale") ? p["locale"] : null);
                    if (m_locale.Length == 0) m_locale = "zh";
                    m_dataDir = Str(p.ContainsKey("dataDir") ? p["dataDir"] : null);
                    if (m_dataDir.Length == 0) m_dataDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data");
                    var caps = Obj(p.ContainsKey("capabilities") ? p["capabilities"] : null);
                    m_hostHotkeys = caps != null && Bool(caps.ContainsKey("hostHotkeys") ? caps["hostHotkeys"] : null, false);
                    Reply(id, Make("protocolVersion", "1", "name", "ClickThrough"));
                    StartWorker();
                    Log("startup: dataDir=" + m_dataDir);
                    Post(delegate()
                    {
                        Log("startup restore begin");
                        RestoreTracked(true);
                        RestoreAllTints();
                        Log("startup restore end; tints=" + m_tints.Count.ToString(CultureInfo.InvariantCulture));
                    });
                    EnsureFocusHook();
                    SyncHotkey();
                    break;
                }
                case "query":
                    DoQuery(id, p);
                    break;
                case "action":
                    DoAction(id, p);
                    break;
                case "settingsChanged":
                    m_settings = Obj(p.ContainsKey("settings") ? p["settings"] : null) ?? m_settings;
                    SyncHotkey();
                    if (m_tracked != null)
                    {
                        m_visualTint = CurrentOverlayTint();
                        UpdateOverlayAlpha(TintAlphaOf(m_visualTint));
                    }
                    break;
                case "hotkey":
                    DoHotkey(p);
                    break;
                case "cancel":
                    break;
                case "shutdown":
                    PostAndWait(delegate() { RestoreTracked(false); RestoreAllTints(); });
                    Reply(id, new Dictionary<string, object>());
                    m_shuttingDown = true;
                    break;
                default:
                    if (id != null) ReplyError(id, -32601, "Method not found: " + method);
                    break;
            }
        }

        object CallTool(string name, Dictionary<string, object> arguments)
        {
            string id = "ct" + (m_toolSeq++).ToString(CultureInfo.InvariantCulture);
            Send(Make("jsonrpc", "2.0", "id", id, "method", "winshun/tool",
                "params", Make("name", name, "arguments", arguments)));
            while (true)
            {
                string line = m_in.ReadLine();
                if (line == null) return null;
                if (line.Trim().Length == 0) continue;
                Dictionary<string, object> message;
                try { message = Json.Parse(line) as Dictionary<string, object>; }
                catch { continue; }
                if (message == null) continue;
                if (!message.ContainsKey("method") && message.ContainsKey("id") && Str(message["id"]) == id)
                {
                    if (message.ContainsKey("error")) return Make("error", message["error"]);
                    return message.ContainsKey("result") ? message["result"] : new Dictionary<string, object>();
                }
                m_queued.Enqueue(line);
            }
        }

        void SyncHotkey()
        {
            string toggle = Str(m_settings.ContainsKey("toggleHotkey") ? m_settings["toggleHotkey"] : null).Trim();
            string restore = Str(m_settings.ContainsKey("restoreHotkey") ? m_settings["restoreHotkey"] : null).Trim();
            if (toggle == m_hotkey && restore == m_restoreKey) return;
            m_hotkey = toggle;
            m_restoreKey = restore;
            if (!m_hostHotkeys)
            {
                if (toggle.Length > 0 || restore.Length > 0)
                    Log("this WinShun does not register plugin hotkeys; use the ct command");
                return;
            }
            var keys = new List<object>();
            if (toggle.Length > 0) keys.Add(toggle);
            if (restore.Length > 0 && restore != toggle) keys.Add(restore);
            try
            {
                Notify("winshun/hotkeys", Make("keys", keys.ToArray()));
                object answer = CallTool("register_hotkeys", Make("keys", keys.ToArray()));
                var result = Obj(answer);
                string problem = null;
                if (result != null && result.ContainsKey("error"))
                {
                    var error = Obj(result["error"]);
                    problem = Str(error != null && error.ContainsKey("message") ? error["message"] : result["error"]);
                    Log("hotkey registration failed: " + problem);
                }
                else
                {
                    var errors = Obj(result != null && result.ContainsKey("errors") ? result["errors"] : null);
                    if (errors != null)
                    {
                        foreach (var pair in errors)
                        {
                            Log("hotkey not registered: " + pair.Key + "=" + Str(pair.Value));
                            problem = pair.Key + " (" + Str(pair.Value) + ")";
                        }
                    }
                }
                if (problem != null)
                    Notify("winshun/notify", Make("text",
                        L(m_locale == "en", "快捷键未注册：" + problem, "Hotkey not registered: " + problem)));
            }
            catch (Exception e) { Log("hotkey registration failed: " + e.Message); }
        }
        int VisualAlpha()
        {
            int transparency = Int(m_settings.ContainsKey("transparency") ? m_settings["transparency"] : null, 80);
            transparency = Math.Max(0, Math.Min(100, transparency));
            return (255 * (100 - transparency) + 50) / 100;
        }

        static int TintAlphaOf(int percent)
        {
            int t = Math.Max(0, Math.Min(100, percent));
            return (255 * (100 - t) + 50) / 100;
        }

        static int TintPercentOf(int alpha)
        {
            int t = (int)Math.Round(100 - (alpha * 100 - 50) / 255.0);
            return Math.Max(0, Math.Min(100, t));
        }

        // The tint modifier may be one key or a combination ("Ctrl+Shift"):
        // all of its parts have to be held down for the wheel to be the
        // tint's. A lone Alt is not offered: it opens the menu bar of most
        // apps when released, and the wheel then stops scrolling.
        bool ModifierDown()
        {
            string m = Str(m_settings.ContainsKey("tintModifier") ? m_settings["tintModifier"] : null).Trim();
            if (m.Length == 0 || m == "Alt") m = "Ctrl+Alt";
            bool any = false;
            foreach (string part in m.Split('+'))
            {
                string key = part.Trim();
                int vk = key == "Ctrl" ? 0x11 : key == "Shift" ? 0x10 : key == "Alt" ? 0x12 : 0;
                if (vk == 0) continue;
                any = true;
                if ((Native.GetAsyncKeyState(vk) & 0x8000) == 0) return false;
            }
            return any;
        }

        int TintStep()
        {
            int step = Int(m_settings.ContainsKey("tintStep") ? m_settings["tintStep"] : null, 5);
            return Math.Max(1, Math.Min(50, step));
        }

        Dictionary<string, object> FindTint(long hwnd)
        {
            foreach (var t in m_tints)
                if (Long(t["hwnd"]) == hwnd) return t;
            return null;
        }

        // The top-level window under the pointer the tint wheel may change:
        // not the desktop, the taskbar, the shell or this plugin's own windows.
        long WindowUnderPoint(Native.POINT pt)
        {
            IntPtr h = Native.WindowFromPoint(pt);
            if (h == IntPtr.Zero) return 0;
            IntPtr root = Native.GetAncestor(h, 2);
            if (root != IntPtr.Zero) h = root;
            if (OwnWindow(h)) return 0;
            string cls = Ct.ClassName(h.ToInt64());
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return 0;
            if (!HotkeyTargetEligible(h.ToInt64())) return 0;
            return h.ToInt64();
        }

        void TintNotice(string text)
        {
            bool feedback = Bool(m_settings.ContainsKey("feedback") ? m_settings["feedback"] : null, true);
            if (feedback) Notify("winshun/notify", Make("text", text));
        }

        int CurrentOverlayTint()
        {
            // A window the user tinted keeps its opacity through click-through;
            // one never tinted (or wheeled back to 0 %) uses the setting.
            if (m_tracked != null)
            {
                var tint = FindTint(Long(m_tracked["hwnd"]));
                if (tint != null && Int(tint["t"], 0) > 0)
                    return Int(tint["t"], Int(m_settings.ContainsKey("transparency") ? m_settings["transparency"] : null, 85));
            }
            return Int(m_settings.ContainsKey("transparency") ? m_settings["transparency"] : null, 85);
        }

        // The wheel with the tint modifier over a window: +-5 %, written to the
        // window and remembered. True when the wheel belonged to the tint (it
        // must then not scroll the window).
        bool AdjustTintUnderPointer(Native.POINT pt, int step)
        {
            long hwnd = WindowUnderPoint(pt);
            if (hwnd == 0) return false;
            return AdjustTint(hwnd, step);
        }

        bool AdjustTint(long hwnd, int step)
        {
            IntPtr h = new IntPtr(hwnd);
            if (!Native.IsWindow(h)) return false;
            bool en = m_locale == "en";
            var entry = FindTint(hwnd);
            if (entry != null)
            {
                int now = Int(entry["t"], 0);
                int next = Math.Max(0, Math.Min(100, now + step));
                if (next == now) return true; // at 0 or 100: the wheel is still ours
                if (next == 0)
                {
                    // Wheeled back to opaque: the window is where it started.
                    // Forget the tint, so a later F2 uses the setting's
                    // transparency instead of an opaque overlay that looks
                    // like "nothing happened".
                    Ct.RestoreTint(hwnd, Long(entry["exStyle"]), Int(entry["oldAlpha"], 255), Str(entry["class"]));
                    m_tints.Remove(entry);
                    SaveState();
                    TintNotice(L(en, "已恢复不透明度", "Opacity restored"));
                    return true;
                }
                // Alpha 0 would make Windows stop hit-testing the window (a
                // click would fall behind it); keep one step above it, which
                // looks the same but stays the window's own click target.
                int nextAlpha = Math.Max(1, TintAlphaOf(next));
                entry["t"] = next;
                entry["alpha"] = nextAlpha;
                Native.SetLayeredWindowAttributes(h, 0, (byte)nextAlpha, 2);
                SaveState();
                TintNotice(L(en, "透明度 " + next + "%", "Opacity " + next + "%"));
                return true;
            }
            long ex = Ct.Style(h);
            uint color; byte alpha = 255; uint flags = 0;
            bool haveAlpha = (ex & 0x80000) != 0
                && Native.GetLayeredWindowAttributes(h, out color, out alpha, out flags) && (flags & 2) != 0;
            int baseT = haveAlpha && alpha < 255 ? TintPercentOf(alpha) : 0;
            int want = Math.Max(0, Math.Min(100, baseT + step));
            int wantAlpha = Math.Max(1, TintAlphaOf(want)); // never alpha 0: it would stop hit-testing
            long newEx = ex | 0x80000; // WS_EX_LAYERED; not TRANSPARENT: clicks still reach it
            if (newEx != ex) Native.SetWindowLongPtr(h, -20, new IntPtr(newEx));
            Native.SetLayeredWindowAttributes(h, 0, (byte)wantAlpha, 2);
            if ((Ct.Style(h) & 0x80000) == 0) return false; // refused, usually elevated
            var tint = Make(
                "hwnd", hwnd.ToString(CultureInfo.InvariantCulture),
                "exStyle", ex.ToString(CultureInfo.InvariantCulture),
                "oldAlpha", haveAlpha ? (int)alpha : 255,
                "t", want,
                "alpha", wantAlpha,
                "class", Ct.ClassName(hwnd),
                "title", Ct.WindowTitle(hwnd));
            m_tints.Add(tint);
            SaveState();
            Log("tint applied: " + Str(tint["title"]) + " " + want + "%");
            TintNotice(L(en, "透明度 " + want + "%", "Opacity " + want + "%"));
            return true;
        }

        // The restore hotkey with no click-through window: put the opacity of
        // the window under the pointer back the way it was. Returns its title,
        // or null when there was nothing to restore.
        string RestoreTintAtCursor()
        {
            Native.POINT p;
            if (!Native.GetCursorPos(out p)) return null;
            long hwnd = WindowUnderPoint(p);
            Dictionary<string, object> entry = hwnd != 0 ? FindTint(hwnd) : null;
            if (entry == null)
            {
                // A window tinted to (nearly) nothing is not hit-tested; a
                // leftover 100 % tint of an older build is not either. Find
                // the remembered window by its rectangle instead.
                foreach (var t in m_tints)
                {
                    long h = Long(t["hwnd"]);
                    Native.RECT r;
                    if (Native.IsWindow(new IntPtr(h)) && Native.GetWindowRect(new IntPtr(h), out r)
                        && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom)
                    {
                        entry = t;
                        hwnd = h;
                        break;
                    }
                }
            }
            if (entry == null) return null;
            string title = Str(entry["title"]);
            Ct.RestoreTint(hwnd, Long(entry["exStyle"]), Int(entry["oldAlpha"], 255), Str(entry["class"]));
            m_tints.Remove(entry);
            SaveState();
            Log("tint restored: " + title);
            return title;
        }

        void RestoreAllTints()
        {
            if (m_tints.Count == 0) return;
            var copy = new List<Dictionary<string, object>>(m_tints);
            foreach (var entry in copy)
            {
                if (!Ct.WindowExists(Long(entry["hwnd"]))) { m_tints.Remove(entry); continue; }
                Ct.RestoreTint(Long(entry["hwnd"]), Long(entry["exStyle"]), Int(entry["oldAlpha"], 255), Str(entry["class"]));
                m_tints.Remove(entry);
            }
            SaveState();
        }

        bool ShowOverlay(long hwnd, int visualAlpha)
        {
            if (m_overlay == null) m_overlay = new NativeOverlay();
            return m_overlay.Attach(hwnd, visualAlpha);
        }

        void UpdateOverlayAlpha(int visualAlpha) { if (m_overlay != null) m_overlay.SetAlphaNow(visualAlpha); }

        void HideOverlay() { if (m_overlay != null) m_overlay.Detach(); }

        void SetFocusTarget(long hwnd)
        {
            // Always on: whenever a click-through window is tracked, the
            // window below it becomes current on hover, click or wheel.
            lock (m_focusLock) { m_focusTarget = hwnd; m_focusActive = hwnd != 0; }
            if (hwnd != 0) EnsureFocusHook();
        }

        void EnsureFocusHook()
        {
            if (m_focusThread != null) return;
            m_focusProc = FocusCallback;
            m_focusThread = new Thread(FocusHookThread);
            m_focusThread.IsBackground = true;
            m_focusThread.Start();
        }

        void FocusHookThread()
        {
            m_focusHook = Native.SetWindowsHookEx(WH_MOUSE_LL, m_focusProc, Native.GetModuleHandle(null), 0);
            if (m_focusHook == IntPtr.Zero)
            {
                Log("focus hook failed: " + Marshal.GetLastWin32Error());
                return;
            }
            Native.MSG msg;
            while (Native.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                Native.TranslateMessage(ref msg);
                Native.DispatchMessage(ref msg);
            }
        }

        IntPtr FocusCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            int started = Environment.TickCount;
            try
            {
                if (nCode >= 0)
                {
                    int msg = wParam.ToInt32();
                    bool down = msg == WM_LBUTTONDOWN || msg == WM_RBUTTONDOWN || msg == WM_MBUTTONDOWN;
                    bool wheel = msg == WM_MOUSEWHEEL || msg == WM_MOUSEHWHEEL;
                    bool move = msg == WM_MOUSEMOVE;
                    if (wheel && ModifierDown())
                    {
                        var wi = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                        int delta = (short)((wi.mouseData >> 16) & 0xFFFF);
                        int amount = TintStep();
                        int step = delta > 0 ? amount : -amount;
                        long tintTarget;
                        bool tintActive;
                        lock (m_focusLock) { tintTarget = m_focusTarget; tintActive = m_focusActive; }
                        if (tintActive && tintTarget != 0)
                        {
                            Native.RECT tr;
                            if (Native.IsWindow(new IntPtr(tintTarget)) && Native.GetWindowRect(new IntPtr(tintTarget), out tr)
                                && wi.pt.X >= tr.Left && wi.pt.X < tr.Right
                                && wi.pt.Y >= tr.Top && wi.pt.Y < tr.Bottom)
                            {
                                // Over the click-through surface: adjust what the
                                // overlay shows; the window itself is invisible.
                                if (m_visualTint < 0) m_visualTint = CurrentOverlayTint();
                                m_visualTint = Math.Max(0, Math.Min(100, m_visualTint + step));
                                UpdateOverlayAlpha(TintAlphaOf(m_visualTint));
                                TintNotice(L(m_locale == "en", "透明度 " + m_visualTint + "%", "Opacity " + m_visualTint + "%"));
                                return (IntPtr)1;
                            }
                        }
                        // The window work can block on a busy window: post it
                        // and swallow the wheel at once (the tint owns it).
                        var tintPt = wi.pt;
                        int tintStep = step;
                        Post(delegate() { AdjustTintUnderPointer(tintPt, tintStep); });
                        return (IntPtr)1; // above the posting, not "if it worked": a busy
                                          // window must not make the pointer wait
                    }
                    if (down || wheel || move)
                    {
                        long target;
                        bool active;
                        lock (m_focusLock) { target = m_focusTarget; active = m_focusActive; }
                        if (active && target != 0)
                        {
                            var info = (Native.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(Native.MSLLHOOKSTRUCT));
                            IntPtr th = new IntPtr(target);
                            Native.RECT r;
                            if (Native.IsWindow(th) && Native.GetWindowRect(th, out r)
                                && info.pt.X >= r.Left && info.pt.X < r.Right
                                && info.pt.Y >= r.Top && info.pt.Y < r.Bottom)
                            {
                                // Only act while the real window is fully invisible;
                                // the overlay is the visual then.
                                uint color;
                                byte alpha = 255;
                                uint flags = 0;
                                bool clickThrough = (Native.GetWindowLongPtr(th, -20).ToInt64() & 0x80000) != 0
                                    && Native.GetLayeredWindowAttributes(th, out color, out alpha, out flags)
                                    && (flags & 2) != 0 && alpha == 0;
                                if (!clickThrough) { if (down) LogDrill("drill: down over surface, not transparent (alpha/layered off)"); return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam); }
                                if (move)
                                {
                                    int now = Environment.TickCount;
                                    if (m_lastHoverTick != 0 && unchecked(now - m_lastHoverTick) < 50)
                                        return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
                                    m_lastHoverTick = now;
                                }
                                IntPtr below = WindowBelow(target, info.pt);
                                if (down) LogDrill("drill: down at " + info.pt.X + "," + info.pt.Y + " below=" + (below == IntPtr.Zero ? "zero" : Ct.ClassName(below.ToInt64())));
                                if (below != IntPtr.Zero)
                                {
                                    // A popup menu belongs to the window below:
                                    // activating anything now closes it. Leave the
                                    // menu in charge until it is dismissed.
                                    if (MenuOpen() || LeavePointerAlone(below))
                                        return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
                                    // The desktop neither: a click that reaches it
                                    // activates it on its own. Taking the foreground
                                    // here, between the two clicks of a double click
                                    // or during a rubber-band drag, made Explorer drop
                                    // the press (icons never selected, This PC not
                                    // opened; it worked only when the desktop was
                                    // current already, so it came and went).
                                    if (IsDesktop(below))
                                    {
                                        if (down) Log("hook: the desktop is below, its own click activates it");
                                        return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
                                    }
                                    // Mouse, wheel or hover: the window below becomes
                                    // current, so clicks, typing and scrolling all act
                                    // on it without a preliminary focus click. The wheel
                                    // itself is let through: the system routes it to the
                                    // window under the pointer (the click-through surface
                                    // is transparent), so every app scrolls as usual.
                                    long belowHwnd = below.ToInt64();
                                    Post(delegate() { ActivateWindow(new IntPtr(belowHwnd)); });
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                int spent = unchecked(Environment.TickCount - started);
                if (spent >= 50) Log("hook slow: " + spent + " ms msg=" + wParam.ToInt32());
            }
            return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        // While a popup menu is open, moving the mouse must not change the
        // foreground or the menu closes. GetGUIThreadInfo reports the window
        // that owns the active menu; #32768 is the native menu class.
        static bool MenuOpen()
        {
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            uint tid = Native.GetWindowThreadProcessId(fg, out pid);
            if (tid == 0) return false;
            var info = new Native.GUITHREADINFO();
            info.cbSize = Marshal.SizeOf(typeof(Native.GUITHREADINFO));
            return Native.GetGUIThreadInfo(tid, ref info) && info.hwndMenuOwner != IntPtr.Zero;
        }

        static bool IsMenuWindow(IntPtr h)
        {
            var b = new System.Text.StringBuilder(64);
            Native.GetClassName(h, b, 64);
            return b.ToString() == "#32768";
        }

        // Any popup layer the pointer is over: menus (classic #32768 or drawn
        // by the app itself), drop-down lists, tooltips. They are top-level
        // owned windows without a caption, usually WS_POPUP. Activating one or
        // the window below dismisses it, so the pointer must be left to the
        // popup until it closes. Dialogs carry a caption and stay ordinary;
        // windows that cannot take the foreground are never useful targets.
        static bool LeavePointerAlone(IntPtr h)
        {
            if (h == IntPtr.Zero || IsMenuWindow(h)) return true;
            long ex = Native.GetWindowLongPtr(h, -20).ToInt64();
            if ((ex & 0x08000000L) != 0) return true;         // WS_EX_NOACTIVATE
            long style = Native.GetWindowLongPtr(h, -16).ToInt64();
            if ((style & 0x80000000L) == 0 || (style & 0x00C00000L) != 0)
                return false;                                 // not a captionless popup
            if (Native.GetAncestor(h, 3) != h) return true;   // GA_ROOTOWNER: owned popup
            return (ex & 0x00000080L) != 0;                   // WS_EX_TOOLWINDOW popup (app-drawn menu etc.)
        }

        static bool IsDesktop(IntPtr h)
        {
            string cls = Ct.ClassName(Native.GetAncestor(h, 2).ToInt64());
            return cls == "Progman" || cls == "WorkerW";
        }

        // The window directly below the click-through window at `pt`, or zero
        // when another window is above the click-through surface (do not steal
        // its focus). Top-level windows are walked in Z order; the overlay and
        // the tracked window mark the click-through surface. Cloaked windows
        // are not there as far as the mouse goes — the shell keeps full-screen
        // hosts (Windows.UI.Core.CoreWindow) visible but cloaked above the
        // desktop, and taking one for the window below meant activating a
        // window that takes no click, mid-click, over the desktop.
        IntPtr WindowBelow(long target, Native.POINT pt)
        {
            IntPtr th = new IntPtr(target);
            if (Native.IsIconic(th)) return IntPtr.Zero;
            var hits = new List<IntPtr>();
            Native.EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h)) return true;
                if (Ct.Cloaked(h)) return true;
                Native.RECT r;
                if (!Native.GetWindowRect(h, out r)) return true;
                if (pt.X >= r.Left && pt.X < r.Right && pt.Y >= r.Top && pt.Y < r.Bottom) hits.Add(h);
                return true;
            }, IntPtr.Zero);
            bool surface = false;
            foreach (IntPtr h in hits)
            {
                if (h == th || OwnWindow(h)) { surface = true; continue; }
                if (!surface) return IntPtr.Zero; // another window sits above the click-through surface
                IntPtr below = Native.GetAncestor(h, 2);
                if (below == IntPtr.Zero) below = h;
                if (below == th || OwnWindow(below)) continue;
                return below;
            }
            return IntPtr.Zero;
        }

        static bool OwnWindow(IntPtr h)
        {
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            return pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        }

        static void ActivateWindow(IntPtr h)
        {
            if (Native.GetForegroundWindow() == h) return;
            Native.SetForegroundWindow(h);
            if (Native.GetForegroundWindow() == h) return;
            // No injected Alt tap here: a synthetic Alt press/release reaches
            // the foreground app and opens its menu bar (Sublime, others),
            // which then swallows the wheel. Thread input only.
            uint fgPid, targetPid;
            uint fgThread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out fgPid);
            uint targetThread = Native.GetWindowThreadProcessId(h, out targetPid);
            uint current = Native.GetCurrentThreadId();
            if (fgThread != 0 && targetThread != 0 && current != 0 && fgThread != current
                && Native.AttachThreadInput(fgThread, current, true))
            {
                Native.SetForegroundWindow(h);
                Native.AttachThreadInput(fgThread, current, false);
            }
        }

        // Hand the keyboard to the window below as soon as click-through is
        // applied: otherwise focus stays on the (now invisible) target until
        // the pointer first moves over it. The mouse hook keeps hover, click
        // and wheel going there. Popup layers are not activated (that would
        // close them) and neither is the desktop.
        void ActivateBelowNow(long target)
        {
            IntPtr t = new IntPtr(target);
            Native.RECT r;
            Native.POINT c;
            if (!Native.GetWindowRect(t, out r)) return;
            int x, y;
            if (Native.GetCursorPos(out c) && c.X >= r.Left && c.X < r.Right && c.Y >= r.Top && c.Y < r.Bottom)
            {
                x = c.X; y = c.Y;
            }
            else
            {
                x = (r.Left + r.Right) / 2; y = (r.Top + r.Bottom) / 2;
            }
            var pt = new Native.POINT();
            pt.X = x; pt.Y = y;
            IntPtr below = WindowBelow(target, pt);
            if (below == IntPtr.Zero || LeavePointerAlone(below) || IsDesktop(below)) return;
            ActivateWindow(below);
        }

        bool HotkeyTargetEligible(long hwnd)
        {
            IntPtr h = new IntPtr(hwnd);
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id) return false;
            string path = Ct.ProcessPath(pid);
            string program = path.Length > 0 ? Path.GetFileName(path) : "";
            if (string.Equals(program, "explorer.exe", StringComparison.OrdinalIgnoreCase)
                || string.Equals(program, "WinShun.exe", StringComparison.OrdinalIgnoreCase)
                || string.Equals(program, "WinShunPluginHost.exe", StringComparison.OrdinalIgnoreCase)
                || string.Equals(program, "ClickThrough.exe", StringComparison.OrdinalIgnoreCase))
                return false;
            string cls = Ct.ClassName(hwnd);
            if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd")
                return false;
            return true;
        }

        void DoHotkey(Dictionary<string, object> p)
        {
            string key = Str(p.ContainsKey("key") ? p["key"] : null);
            Log("hotkey event: [" + key + "] len=" + key.Length + " registered=[" + m_hotkey + "/" + m_restoreKey + "]");
            bool isToggle = key.Length > 0 && key == m_hotkey;
            bool isRestore = key.Length > 0 && key == m_restoreKey;
            if (!isToggle && !isRestore)
            {
                Log("hotkey ignored: not the registered key");
                return;
            }
            // Auto-repeat guard: repeated notifications of the same press
            // arrive tens of milliseconds apart; 60 ms is below perception
            // for normal presses and drops those repeats.
            int nowTick = Environment.TickCount;
            if (m_lastHotkeyTick != 0 && unchecked(nowTick - m_lastHotkeyTick) < 60)
            {
                Log("hotkey ignored: repeat");
                return;
            }
            m_lastHotkeyTick = nowTick;
            bool en = m_locale == "en";
            bool feedback = Bool(m_settings.ContainsKey("feedback") ? m_settings["feedback"] : null, true);

            // The window work is slow when a target is busy; keep the hotkey
            // handler free and let the worker do it in order.
            Post(delegate()
            {

            // A restore-only hotkey never applies click-through somewhere else.
            if (isRestore && !isToggle)
            {
                LoadState();
                Log("hotkey state: " + (m_tracked == null ? "no click-through" : "tracked " + Str(m_tracked["title"])));
                if (m_tracked != null)
                {
                    long tracked = Long(m_tracked["hwnd"]);
                    string title = Str(m_tracked["title"]);
                    if (tracked != 0 && Ct.WindowExists(tracked))
                    {
                        RestoreTracked(false);
                        Log("hotkey restored: " + title);
                        if (feedback) Notify("winshun/notify", Make("text", L(en, "已恢复：" + title, "Restored: " + title)));
                        return;
                    }
                    ClearState();
                }
                string tinted = RestoreTintAtCursor();
                if (tinted != null)
                {
                    Log("hotkey restored tint: " + tinted);
                    if (feedback) Notify("winshun/notify", Make("text", L(en, "已恢复透明度：" + tinted, "Opacity restored: " + tinted)));
                    return;
                }
                Log("hotkey: no click-through or tint to restore");
                if (feedback) Notify("winshun/notify", Make("text", L(en, "现在没有穿透或调整过透明度的窗口", "No click-through window and no adjusted opacity")));
                return;
            }

            // As AltSnap's toggle mode: a press restores the window we made
            // click-through, wherever the pointer is; it never applies to a
            // different window while one is still tracked.
            LoadState();
            Log("hotkey state: " + (m_tracked == null ? "no click-through" : "tracked " + Str(m_tracked["title"])));
            if (m_tracked != null)
            {
                long tracked = Long(m_tracked["hwnd"]);
                string title = Str(m_tracked["title"]);
                if (tracked != 0 && Ct.WindowExists(tracked))
                {
                    RestoreTracked(false);
                    Log("hotkey restored: " + title);
                    if (feedback) Notify("winshun/notify", Make("text", L(en, "已恢复：" + title, "Restored: " + title)));
                    return;
                }
                ClearState(); // the tracked window is gone
            }
            bool useCursor = Bool(m_settings.ContainsKey("useCursor") ? m_settings["useCursor"] : null, false);
            long hwnd = Ct.TargetHwnd(useCursor);
            if (hwnd == 0) { Log("hotkey: no target window"); return; }
            if (!HotkeyTargetEligible(hwnd))
            {
                Log("hotkey: skipped shell/host window class=" + Ct.ClassName(hwnd));
                return;
            }
            var r = ApplyTo(hwnd);
            if (!r.ok)
            {
                Log("hotkey failed: " + r.text + "; hwnd=0x" + hwnd.ToString("X") + " class=" + r.cls
                    + " owner=" + r.owner + " code=" + r.code + " title=" + r.title);
                if (feedback) Notify("winshun/notify", Make("text", L(en, "无法穿透该窗口：" + r.title, "Cannot make it click-through: " + r.title)));
            }
            else
            {
                Log("hotkey applied: " + r.title + " hwnd=0x" + r.hwnd.ToString("X") + " class=" + r.cls);
                if (feedback) Notify("winshun/notify", Make("text", L(en, "已穿透：" + r.title, "Click-through: " + r.title)));
            }
            });
        }

        struct ToggleResult
        {
            public bool ok;
            public long hwnd;
            public string text;
            public string title;
            public string cls;
            public string owner;
            public int code;
        }

        static string L(bool en, string zh, string eg) { return en ? eg : zh; }

        // Apply click-through to `hwnd` and remember what to restore. The
        // caller decides whether to restore first; as AltSnap, only one
        // click-through window exists at a time and a toggle restores instead
        // of moving the effect to another window.
        ToggleResult ApplyTo(long hwnd)
        {
            var result = new ToggleResult();
            if (hwnd == 0) { result.text = "no window"; return result; }
            int transparency = Int(m_settings.ContainsKey("transparency") ? m_settings["transparency"] : null, 80);
            CtApplied applied;
            try { applied = Ct.Apply(hwnd, transparency); }
            catch (Exception e) { result.text = e.Message; return result; }
            if (applied.Error.Length > 0)
            {
                result.text = applied.Error;
                result.title = applied.Title;
                result.cls = applied.Class;
                result.owner = applied.Owner;
                result.code = applied.ErrorCode;
                return result;
            }
            m_tracked = Make(
                "hwnd", applied.Hwnd.ToString(CultureInfo.InvariantCulture),
                "exStyle", applied.ExStyle.ToString(CultureInfo.InvariantCulture),
                "oldAlpha", applied.OldAlpha,
                // The target ends at alpha 0 behind the overlay, so restore
                // always has to put the original alpha back.
                "alphaChanged", true,
                "appliedAlpha", applied.AppliedAlpha,
                "class", applied.Class,
                "title", applied.Title);
            SaveState();
            // Visual: an overlay showing a thumbnail at the configured
            // opacity. Input: the real window becomes fully transparent, so
            // clicks reach the window below's controls (address bar etc.).
            m_visualTint = CurrentOverlayTint();
            // The overlay shows its thumbnail at alpha 1 while the real window
            // is still there (imperceptible), then is flushed. The swap below
            // lands in one frame: no blank frame, no doubled one.
            if (ShowOverlay(applied.Hwnd, 1))
            {
                // One frame for the thumbnail to reach the screen. Not
                // DwmFlush: on a busy DWM it can block for seconds, which
                // shows as the wait cursor while the hotkey seems stuck.
                Thread.Sleep(30);
                Native.SetLayeredWindowAttributes(new IntPtr(applied.Hwnd), 0, 0, 2);
                UpdateOverlayAlpha(TintAlphaOf(m_visualTint));
            }
            else
                Log("DWM thumbnail unavailable; leaving the window faded (clicks may only activate the window below)");
            SetFocusTarget(applied.Hwnd);
            // Keyboard goes to the window below right away, not only after the
            // first mouse move over the click-through surface.
            ActivateBelowNow(applied.Hwnd);
            result.ok = true;
            result.hwnd = applied.Hwnd;
            result.title = applied.Title;
            result.cls = applied.Class;
            return result;
        }

        string StatePath()
        {
            return Path.Combine(m_dataDir, "clickthrough.json");
        }

        bool m_stateRead;

        void LoadState()
        {
            if (m_stateRead) return;
            m_stateRead = true;
            try
            {
                string file = StatePath();
                if (!File.Exists(file)) return;
                var parsed = Json.Parse(File.ReadAllText(file, Encoding.UTF8)) as Dictionary<string, object>;
                if (parsed == null) return;
                if (parsed.ContainsKey("tracked") || parsed.ContainsKey("tints"))
                {
                    var tracked = Obj(parsed.ContainsKey("tracked") ? parsed["tracked"] : null);
                    if (tracked != null && tracked.ContainsKey("hwnd") && Long(tracked["hwnd"]) != 0) m_tracked = tracked;
                    var tints = parsed.ContainsKey("tints") ? parsed["tints"] as List<object> : null;
                    if (tints != null)
                        foreach (var item in tints)
                        {
                            var tint = Obj(item);
                            if (tint != null && tint.ContainsKey("hwnd") && Long(tint["hwnd"]) != 0) m_tints.Add(tint);
                        }
                }
                else if (parsed.ContainsKey("hwnd") && Long(parsed["hwnd"]) != 0)
                {
                    m_tracked = parsed; // a 1.5 state file: one click-through window
                }
            }
            catch (Exception e) { Log("state read failed: " + e.Message); }
        }

        void SaveState()
        {
            try
            {
                if (m_tracked == null && m_tints.Count == 0)
                {
                    if (File.Exists(StatePath())) File.Delete(StatePath());
                    return;
                }
                if (!Directory.Exists(m_dataDir)) Directory.CreateDirectory(m_dataDir);
                string path = StatePath();
                string temp = path + ".tmp";
                var tints = new List<object>();
                foreach (var tint in m_tints) tints.Add(tint);
                var state = Make("tracked", m_tracked, "tints", tints);
                File.WriteAllText(temp, Json.Stringify(state), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception e) { Log("state write failed: " + e.Message); }
        }

        void ClearState()
        {
            HideOverlay();
            SetFocusTarget(0);
            if (m_tracked != null) Log("state cleared: " + Str(m_tracked["title"]));
            m_tracked = null;
            m_visualTint = -1;
            SaveState();
        }

        bool RestoreTracked(bool load)
        {
            if (load) LoadState();
            if (m_tracked == null) return false;
            long hwnd = Long(m_tracked["hwnd"]);
            if (hwnd == 0 || !Ct.WindowExists(hwnd)) { ClearState(); return false; }
            if (load)
            {
                // Only undo what still looks like our leftover, as AltSnap's
                // RecoverClickThrough does.
                string cls = Str(m_tracked["class"]);
                if (cls.Length > 0 && !string.Equals(Ct.ClassName(hwnd), cls, StringComparison.OrdinalIgnoreCase))
                {
                    Log("state: window class changed, not restoring");
                    ClearState();
                    return false;
                }
                bool achanged = Bool(m_tracked["alphaChanged"], false);
                int applied = Int(m_tracked["appliedAlpha"], 0);
                long ex = Ct.Style(new IntPtr(hwnd));
                bool ours = (ex & 0x20) != 0;
                if (!ours && achanged && applied != 0 && (ex & 0x80000) != 0)
                {
                    uint color; byte alpha; uint flags;
                    ours = Native.GetLayeredWindowAttributes(new IntPtr(hwnd), out color, out alpha, out flags)
                        && (flags & 2) != 0 && alpha == (byte)applied;
                }
                if (!ours) { Log("state: leftover no longer matches, not restoring"); ClearState(); return false; }
            }
            long origEx = 0;
            try
            {
                origEx = Long(m_tracked["exStyle"]);
                int oldAlpha = Int(m_tracked["oldAlpha"], 255);
                bool alphaChanged = Bool(m_tracked["alphaChanged"], false);
                string cls = Str(m_tracked["class"]);
                Ct.Restore(hwnd, origEx, oldAlpha, alphaChanged, cls);
            }
            catch (Exception e) { Log("restore failed: " + e.Message); }
            try
            {
                // After the click-through the window below may be the active
                // one (the user clicked its controls). Put the restored window
                // back on top and make it current again.
                IntPtr h = new IntPtr(hwnd);
                if (Native.IsIconic(h)) Native.ShowWindow(h, 9); // SW_RESTORE
                IntPtr after = (origEx & 0x8) != 0 ? new IntPtr(-1) : IntPtr.Zero; // HWND_TOPMOST / HWND_TOP
                Native.SetWindowPos(h, after, 0, 0, 0, 0, 0x1 | 0x2 | 0x40); // NOMOVE, NOSIZE, SHOWWINDOW
                Native.BringWindowToTop(h);
                // A hotkey restore has no click to give the foreground: take
                // it back the way the hover does, with the shell as the last
                // resort, so typing goes to the window without a click first.
                ActivateWindow(h);
            }
            catch { }
            ClearState();
            return true;
        }

        void DoQuery(object id, Dictionary<string, object> p)
        {
            var items = new List<object>();
            bool en = m_locale == "en";
            CtWindow[] windows;
            try { windows = Ct.Snapshot(); }
            catch (Exception e)
            {
                Log("snapshot failed: " + e.Message);
                items.Add(Make("id", "error", "title", L(en, "无法枚举窗口", "Cannot list windows"),
                    "subtitle", e.Message, "icon", "glyph:U+E783", "valid", false));
                Reply(id, Make("items", items.ToArray()));
                return;
            }
            string[] tokens = Str(p.ContainsKey("text") ? p["text"] : null).Trim()
                .Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int max = Int(m_settings.ContainsKey("maxRows") ? m_settings["maxRows"] : null, 30);
            if (max <= 0) max = 30;
            LoadState();
            long tracked = m_tracked == null ? 0 : Long(m_tracked["hwnd"]);
            int n = 0;
            foreach (var w in windows)
            {
                if (tokens.Length > 0)
                {
                    string hay = w.Title + " " + w.Process;
                    bool match = true;
                    foreach (string token in tokens)
                    {
                        if (hay.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0) { match = false; break; }
                    }
                    if (!match) continue;
                }
                if (n >= max) break;
                bool marked = tracked != 0 && w.Hwnd == tracked;
                string stateText = marked ? L(en, "已穿透", "click-through")
                    : w.Transparent ? L(en, "已穿透（其他工具）", "click-through (another tool)")
                    : L(en, "可穿透", "ready");
                string sub = w.Process.Length > 0 ? w.Process + " · " + stateText : stateText;
                if (w.Minimized) sub += L(en, " · 已最小化", " · minimized");
                string icon = w.Path.Length > 0 ? "file:" + w.Path : "glyph:U+E7F4";
                var actions = new object[]
                {
                    Make("id", "toggle", "title", L(en, "穿透 / 恢复", "Toggle"), "key", "Enter"),
                    Make("id", "restore", "title", L(en, "恢复穿透的窗口", "Restore"), "key", "Ctrl+Enter")
                };
                items.Add(Make(
                    "id", "hwnd-" + w.Hwnd.ToString("x"),
                    "title", w.Title,
                    "subtitle", sub,
                    "icon", icon,
                    "score", 95 - n,
                    "match", w.Title + " " + w.Process,
                    "copy", w.Title,
                    "actions", actions,
                    "data", Make("hwnd", w.Hwnd)));
                n++;
            }
            if (items.Count == 0)
            {
                string text = Str(p.ContainsKey("text") ? p["text"] : null).Trim();
                string why = text.Length > 0 ? L(en, "没有匹配的窗口：" + text, "No window matches: " + text)
                    : L(en, "没有可穿透的窗口", "No window to make click-through");
                items.Add(Make("id", "none", "title", why,
                    "subtitle", L(en, "只列出有标题的普通窗口；管理员权限的窗口只有以管理员运行的插件才能修改",
                        "Only captioned, ordinary windows are listed; elevated windows need the elevated plugin"),
                    "icon", "glyph:U+E7F4", "valid", false));
            }
            Reply(id, Make("items", items.ToArray(), "rerun", 0, "cache", 0));
        }

        void DoAction(object id, Dictionary<string, object> p)
        {
            bool en = m_locale == "en";
            string action = Str(p.ContainsKey("action") ? p["action"] : null);
            if (action == "restore")
            {
                Post(delegate()
                {
                    bool restored = RestoreTracked(true);
                    string tinted = restored ? null : RestoreTintAtCursor();
                    string text = restored ? L(en, "已恢复点击穿透的窗口", "Click-through restored")
                        : tinted != null ? L(en, "已恢复透明度：" + tinted, "Opacity restored: " + tinted)
                        : L(en, "现在没有穿透或调整过透明度的窗口", "No click-through window and no adjusted opacity");
                    Reply(id, Make("effects", new object[]
                    {
                        Make("type", "notify", "text", text),
                        Make("type", "hide")
                    }));
                });
                return;
            }
            if (action != "toggle")
            {
                Reply(id, Make("effects", new object[]
                {
                    Make("type", "notify", "text", L(en, "未知操作", "Unknown action")),
                    Make("type", "keep")
                }));
                return;
            }
            long hwnd = 0;
            var item = Obj(p.ContainsKey("item") ? p["item"] : null);
            var data = item != null ? Obj(item.ContainsKey("data") ? item["data"] : null) : null;
            if (data != null && data.ContainsKey("hwnd")) hwnd = Long(data["hwnd"]);
            Post(delegate()
            {
            LoadState();
            if (m_tracked != null)
            {
                long tracked = Long(m_tracked["hwnd"]);
                if (tracked != 0 && Ct.WindowExists(tracked))
                {
                    // AltSnap: a listed action on the tracked window restores
                    // it; a request for another window is ignored while one is
                    // tracked. It never moves the effect to another window.
                    if (tracked == hwnd)
                    {
                        string title = Str(m_tracked["title"]);
                        RestoreTracked(false);
                        Log("action restored: " + title);
                        Reply(id, Make("effects", new object[]
                        {
                            Make("type", "notify", "text", L(en, "已恢复：" + title, "Restored: " + title)),
                            Make("type", "hide")
                        }));
                    }
                    else
                    {
                        Reply(id, Make("effects", new object[]
                        {
                            Make("type", "notify", "text", L(en, "已有穿透的窗口，请先恢复它", "One window is already click-through; restore it first")),
                            Make("type", "keep")
                        }));
                    }
                    return;
                }
                ClearState(); // the tracked window is gone
            }
            var r = ApplyTo(hwnd);
            if (r.ok)
            {
                Reply(id, Make("effects", new object[]
                {
                    Make("type", "notify", "text", L(en, "已穿透：" + r.title, "Click-through: " + r.title)),
                    Make("type", "hide")
                }));
                return;
            }
            string failure = r.text == "no window" ? L(en, "没有选中窗口", "No window selected")
                : L(en, "无法修改该窗口：" + r.title + "（可能以管理员运行）", "Cannot change " + r.title + " (elevated?)");
            Log("action failed: " + r.text + "; hwnd=0x" + hwnd.ToString("X") + " class=" + r.cls
                + " owner=" + r.owner + " code=" + r.code + " title=" + r.title);
            Reply(id, Make("effects", new object[]
            {
                Make("type", "notify", "text", failure),
                Make("type", "keep")
            }));
            });
        }
    }

    static class Program
    {
        static int Main(string[] args)
        {
            // The overlay is native and uses physical pixels; keep the plugin
            // per-monitor DPI aware so GetWindowRect/DWM bounds agree. Older
            // Win10 builds only have SetProcessDpiAwareness (shcore).
            try
            {
                if (!Native.SetProcessDpiAwarenessContext(new IntPtr(-4)))
                    Native.SetProcessDpiAwareness(2); // PER_MONITOR_AWARE
            }
            catch
            {
                try { Native.SetProcessDpiAwareness(2); } catch { }
            }
            return new Plugin().Run();
        }
    }
}

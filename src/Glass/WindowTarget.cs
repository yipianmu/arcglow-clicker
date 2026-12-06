using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace GlassClicker
{
    internal static class Windows
    {
        internal static readonly uint OwnProcess = (uint)Process.GetCurrentProcess().Id;
        private static readonly uint ThreadInfoSize = (uint)Marshal.SizeOf(typeof(ThreadInfo));
        private static readonly int RectangleSize = Marshal.SizeOf(typeof(Rectangle));
        private static readonly uint CursorInfoSize = (uint)Marshal.SizeOf(typeof(CursorInfo));
        private static volatile bool dpiAvailable = true;
        private static readonly object catalogLock = new object();
        private static readonly Dictionary<IntPtr, WeakReference<WindowLife>> observedWindows =
            new Dictionary<IntPtr, WeakReference<WindowLife>>();
        private static int observations;
        private static List<IntPtr> candidates;
        private static long catalogExpires;
        internal const uint Place = 0x0010 | 0x0200;
        internal const uint KeepOrder = Place | 0x0004;
        internal const int ToolWindow = 0x80, NoActivate = 0x08000000, ClickThrough = 0x20;
        internal const int RightToLeftLayout = 0x00400000;

        [StructLayout(LayoutKind.Sequential)]
        internal struct Rectangle
        {
            public int Left, Top, Right, Bottom;
            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }

            public bool SameBounds(Rectangle other)
            {
                return Left == other.Left && Top == other.Top && Right == other.Right && Bottom == other.Bottom;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ThreadInfo
        {
            public uint Size, Flags;
            public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            public Rectangle CaretRect;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileTime { public uint Low, High; }

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorInfo { public uint Size, Flags; public IntPtr Cursor; public ScreenPoint Position; }
        [StructLayout(LayoutKind.Sequential)]
        private struct LastInput { public uint Size, Tick; }

        internal static IntPtr Root(IntPtr handle) { return GetAncestor(handle, 2); }
        internal static uint Thread(IntPtr handle, out uint pid) { return NativeMouse.GetWindowThreadProcessId(handle, out pid); }

        internal static string Title(IntPtr handle)
        {
            var result = new StringBuilder(512);
            GetWindowText(handle, result, result.Capacity);
            return result.ToString().Trim();
        }

        internal static string Class(IntPtr handle)
        {
            var result = new StringBuilder(256);
            GetClassName(handle, result, result.Capacity);
            return result.ToString();
        }

        internal static string StableClass(IntPtr handle)
        {
            var name = Class(handle);
            var split = name.StartsWith("HwndWrapper[", StringComparison.Ordinal) ? name.IndexOf(';') :
                name.StartsWith("WindowsForms", StringComparison.Ordinal) ? name.IndexOf(".app.", StringComparison.Ordinal) : -1;
            return split > 0 ? name.Substring(0, split) : name;
        }

        internal static bool Eligible(IntPtr handle, bool allowPopup = false)
        {
            if (handle == IntPtr.Zero || handle == GetShellWindow() || handle == GetDesktopWindow()) return false;
            uint pid;
            if (Thread(handle, out pid) == 0 || pid == OwnProcess) return false;
            var style = Style(handle);
            if ((!allowPopup && (style & ToolWindow) != 0) || (style & (ClickThrough | 0x80000)) == (ClickThrough | 0x80000)) return false;
            var name = Class(handle);
            return name != "Shell_TrayWnd" && name != "Shell_SecondaryTrayWnd" && name != "Progman" &&
                name != "WorkerW" && (allowPopup || name != "#32768") && name != "tooltips_class32";
        }

        private static Func<IntPtr> foregroundWindow = GetForegroundWindow;

        internal static IntPtr CurrentForeground() { return foregroundWindow(); }

        internal static IntPtr ForegroundTarget()
        {
            var handle = Root(CurrentForeground());
            return Eligible(handle) ? handle : IntPtr.Zero;
        }

        internal static bool IsForeground(IntPtr window) { return window != IntPtr.Zero && Root(CurrentForeground()) == window; }

        internal static bool UserIdle(int seconds)
        {
            var info = new LastInput { Size = 8 };
            return GetLastInputInfo(ref info) && IdleDuration(info.Tick, unchecked((uint)Environment.TickCount)) >= seconds * 1000;
        }

        internal static long IdleDuration(uint lastInput, uint now)
        {
            var duration = unchecked(now - lastInput);
            return duration <= Int32.MaxValue ? duration : 0;
        }

        internal static bool IsFullscreen(IntPtr handle)
        {
            Rectangle frame, client;
            if (!Frame(handle, out frame) || !GetClientRect(handle, out client)) return false;
            SetLastError(0);
            if (MapWindowPoints(handle, IntPtr.Zero, ref client, 2) == 0 && Marshal.GetLastWin32Error() != 0) return false;
            var bounds = Forms.Screen.FromRectangle(new Drawing.Rectangle(frame.Left, frame.Top, frame.Width, frame.Height)).Bounds;
            const int tolerance = 3;
            return frame.Width >= bounds.Width - tolerance && frame.Height >= bounds.Height - tolerance &&
                Math.Abs(client.Left - bounds.Left) <= tolerance && Math.Abs(client.Top - bounds.Top) <= tolerance &&
                Math.Abs(client.Width - bounds.Width) <= tolerance && Math.Abs(client.Height - bounds.Height) <= tolerance;
        }

        internal static bool IsMinecraft(IntPtr handle)
        {
            return IsMinecraft(Class(handle), Title(handle));
        }

        internal static bool IsMinecraft(string windowClass, string title)
        {
            return windowClass.StartsWith("GLFW", StringComparison.OrdinalIgnoreCase) &&
                (title.IndexOf("Minecraft", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 title.IndexOf("我的世界", StringComparison.Ordinal) >= 0);
        }

        internal static IntPtr RecognizeGameWindow(IntPtr foreground)
        {
            if (VisibleMinecraft(foreground)) return foreground;
            var match = IntPtr.Zero;
            foreach (var handle in TopWindows())
            {
                if (!VisibleMinecraft(handle)) continue;
                if (match != IntPtr.Zero) return IntPtr.Zero;
                match = handle;
            }
            return match;
        }

        private static bool VisibleMinecraft(IntPtr handle)
        {
            Rectangle area;
            return Eligible(handle) && IsMinecraft(handle) && Frame(handle, out area);
        }

        internal static bool CursorCaptured()
        {
            var info = new CursorInfo { Size = CursorInfoSize };
            Rectangle clip;
            return (GetCursorInfo(ref info) && (info.Flags & 1) == 0) ||
                (GetClipCursor(out clip) && clip.Width <= 16 && clip.Height <= 16);
        }

        internal static IntPtr TargetAt(ScreenPoint point)
        {
            var handle = Root(NativeMouse.WindowFromPoint(point));
            bool awaitingFrame;
            if (PickableAt(handle, point, out awaitingFrame)) return handle;
            if (awaitingFrame) return IntPtr.Zero;
            foreach (var candidate in TopWindows())
            {
                if (candidate == handle) continue;
                if (PickableAt(candidate, point, out awaitingFrame)) return candidate;
                if (awaitingFrame) return IntPtr.Zero;
            }
            return IntPtr.Zero;
        }

        private static Func<ScreenPoint, IntPtr> pointWindow = NativeMouse.WindowFromPoint;

        internal static IntPtr RootAt(ScreenPoint point) { return Root(pointWindow(point)); }

        internal static IntPtr DirectTargetAt(ScreenPoint point)
        {
            var handle = RootAt(point);
            bool awaitingFrame;
            return PickableAt(handle, point, out awaitingFrame) ? handle : IntPtr.Zero;
        }

        internal struct ClickSurface : IDisposable
        {
            private readonly Rectangle bounds;
            private readonly ScreenPoint regionOrigin;
            private readonly IntPtr region;
            private readonly bool mirrored;

            internal ClickSurface(Rectangle bounds, ScreenPoint regionOrigin, IntPtr region, bool mirrored)
            {
                this.bounds = bounds;
                this.regionOrigin = regionOrigin;
                this.region = region;
                this.mirrored = mirrored;
            }

            public bool Contains(ScreenPoint point)
            {
                return Windows.Contains(bounds, point) && (region == IntPtr.Zero ||
                    PtInRegion(region, mirrored ? regionOrigin.X - point.X : point.X - regionOrigin.X,
                        point.Y - regionOrigin.Y));
            }

            public void Dispose()
            {
                if (region != IntPtr.Zero) DeleteObject(region);
            }
        }

        internal static bool TryCaptureClickSurface(IntPtr window, ScreenPoint first, out ClickSurface surface)
        {
            surface = default(ClickSurface);
            Rectangle bounds;
            bool awaitingFrame;
            if (!TryPickableFrame(window, first, out bounds, out awaitingFrame)) return false;
            surface = ReadClickSurface(window, bounds);
            if (surface.Contains(first)) return true;
            surface.Dispose();
            surface = default(ClickSurface);
            return false;
        }

        private static bool TryPickableFrame(IntPtr handle, ScreenPoint point, out Rectangle bounds, out bool awaitingFrame)
        {
            awaitingFrame = false;
            bounds = default(Rectangle);
            if (!Eligible(handle, true) || !IsWindowEnabled(handle) || !NativeFrame(handle, out bounds) || !Contains(bounds, point)) return false;
            if (!ShellMenu.Frame(handle, bounds, out bounds)) { awaitingFrame = true; return false; }
            return Contains(bounds, point);
        }

        private static ClickSurface ReadClickSurface(IntPtr handle, Rectangle frame)
        {
            var region = CreateRectRgn(0, 0, 0, 0);
            if (region != IntPtr.Zero)
            {
                Rectangle bounds;
                if (GetWindowRgn(handle, region) != 0 && GetWindowRect(handle, out bounds))
                {
                    var mirrored = (Style(handle) & RightToLeftLayout) != 0;
                    var origin = new ScreenPoint(mirrored ? bounds.Right - 1 : bounds.Left, bounds.Top);
                    return new ClickSurface(frame, origin, region, mirrored);
                }
                DeleteObject(region);
            }
            return new ClickSurface(frame, default(ScreenPoint), IntPtr.Zero, false);
        }

        private static bool PickableAt(IntPtr handle, ScreenPoint point, out bool awaitingFrame)
        {
            Rectangle bounds;
            if (!TryPickableFrame(handle, point, out bounds, out awaitingFrame)) return false;
            using (var surface = ReadClickSurface(handle, bounds)) return surface.Contains(point);
        }

        internal static bool Contains(Rectangle rect, ScreenPoint point)
        {
            return point.X >= rect.Left && point.X < rect.Right && point.Y >= rect.Top && point.Y < rect.Bottom;
        }

        internal static bool TryMapPoint(IntPtr from, IntPtr to, ref ScreenPoint point)
        {
            SetLastError(0);
            return MapWindowPoints(from, to, ref point, 1) != 0 || Marshal.GetLastWin32Error() == 0;
        }

        internal static bool TryMapPoints(IntPtr from, IntPtr to, ScreenPoint[] points, int count)
        {
            // Two points can be interpreted as a mirrored RECT by User32.
            if (count == 2) return TryMapPoint(from, to, ref points[0]) && TryMapPoint(from, to, ref points[1]);
            SetLastError(0);
            return MapWindowPoints(from, to, points, count) != 0 || Marshal.GetLastWin32Error() == 0;
        }

        internal static List<IntPtr> TopWindows()
        {
            var handles = new List<IntPtr>();
            EnumWindows((handle, unused) => { handles.Add(handle); return true; }, IntPtr.Zero);
            return handles;
        }

        internal static IEnumerable<IntPtr> RecoveryCandidates()
        {
            lock (catalogLock)
            {
                var now = Stopwatch.GetTimestamp();
                if (candidates == null || now >= catalogExpires)
                {
                    candidates = TopWindows();
                    catalogExpires = now + Stopwatch.Frequency / 10;
                }
                return candidates;
            }
        }

        internal sealed class WindowLife
        {
            public readonly uint Process, Thread;
            public readonly ulong ObservedAt = GetTickCount64();
            public volatile bool Destroyed;

            public WindowLife(uint process, uint thread) { Process = process; Thread = thread; }
        }

        internal static WindowLife ObserveWindow(IntPtr window, uint process, uint thread)
        {
            lock (observedWindows)
            {
                WeakReference<WindowLife> reference;
                WindowLife life;
                if (observedWindows.TryGetValue(window, out reference) && reference.TryGetTarget(out life))
                {
                    if (life.Process == process && life.Thread == thread) return life;
                    life.Destroyed = true;
                }
                if (++observations >= 64)
                {
                    observations = 0;
                    var expired = new List<IntPtr>();
                    foreach (var item in observedWindows)
                        if (!item.Value.TryGetTarget(out life)) expired.Add(item.Key);
                    foreach (var handle in expired) observedWindows.Remove(handle);
                }
                life = new WindowLife(process, thread);
                observedWindows[window] = new WeakReference<WindowLife>(life);
                return life;
            }
        }

        internal static bool RetireWindow(IntPtr window, uint thread, uint tick)
        {
            lock (observedWindows)
            {
                WeakReference<WindowLife> reference;
                WindowLife life;
                if (!observedWindows.TryGetValue(window, out reference)) return false;
                if (!reference.TryGetTarget(out life)) { observedWindows.Remove(window); return false; }
                var now = GetTickCount64();
                var age = unchecked((uint)now - tick);
                if (life.Thread != thread || age > now || now - age < life.ObservedAt) return false;
                life.Destroyed = true;
                observedWindows.Remove(window);
            }
            lock (catalogLock) catalogExpires = 0;
            return true;
        }

        internal static bool Frame(IntPtr handle, out Rectangle bounds)
        {
            return NativeFrame(handle, out bounds) && ShellMenu.Frame(handle, bounds, out bounds);
        }

        private static bool NativeFrame(IntPtr handle, out Rectangle bounds)
        {
            bounds = default(Rectangle);
            if (!VisibleSurface(handle)) return false;
            if (DwmBounds(handle, 9, out bounds, RectangleSize) != 0 && !GetWindowRect(handle, out bounds))
                return false;
            return bounds.Width > 0 && bounds.Height > 0;
        }

        internal static bool VisibleSurface(IntPtr handle)
        {
            int cloaked;
            return handle != IntPtr.Zero && IsWindowVisible(handle) && !IsIconic(handle) &&
                (DwmNumber(handle, 14, out cloaked, sizeof(int)) != 0 || cloaked == 0);
        }

        internal static bool IsPopup(IntPtr handle, string image)
        {
            return !Eligible(handle) || GetWindow(handle, 4) != IntPtr.Zero ||
                ShellMenu.IsMenuProcess(image);
        }

        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern void SetLastError(uint error);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int MapWindowPoints(IntPtr from, IntPtr to, ref ScreenPoint point, int count);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int MapWindowPoints(IntPtr from, IntPtr to, ref Rectangle rectangle, int count);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern int MapWindowPoints(IntPtr from, IntPtr to, [In, Out] ScreenPoint[] points, int count);
        [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr handle, IntPtr region);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
        [DllImport("gdi32.dll")] private static extern bool PtInRegion(IntPtr region, int x, int y);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);

        internal static int CornerPreference(IntPtr handle)
        {
            int value;
            return DwmNumber(handle, 33, out value, sizeof(int)) == 0 ? value : 1;
        }

        internal static IntPtr Focused(IntPtr root, uint rootThread, uint process)
        {
            var info = new ThreadInfo { Size = ThreadInfoSize };
            uint pid;
            return GetGUIThreadInfo(rootThread, ref info) && info.Focus != IntPtr.Zero &&
                Thread(info.Focus, out pid) != 0 && pid == process && Root(info.Focus) == root ? info.Focus : IntPtr.Zero;
        }

        internal static void Identity(uint pid, out string image, out ulong created)
        {
            image = null;
            created = 0;
            if (pid == 0) return;
            var process = OpenProcess(0x1000, false, pid);
            if (process == IntPtr.Zero) return;
            try
            {
                FileTime start, exit, kernel, user;
                if (GetProcessTimes(process, out start, out exit, out kernel, out user))
                    created = ((ulong)start.High << 32) | start.Low;
                for (var capacity = 512; capacity <= 32768; capacity *= 2)
                {
                    var text = new StringBuilder(capacity);
                    var length = capacity;
                    if (QueryFullProcessImageName(process, 0, text, ref length))
                    {
                        image = text.ToString();
                        break;
                    }
                    if (Marshal.GetLastWin32Error() != 122) break;
                }
            }
            finally { CloseHandle(process); }
        }

        internal static bool ProcessStillRunning(uint pid, ulong started)
        {
            if (pid == 0 || started == 0) return false;
            var process = OpenProcess(0x101000, false, pid);
            if (process == IntPtr.Zero) return false;
            try
            {
                FileTime created, exited, kernel, user;
                return GetProcessTimes(process, out created, out exited, out kernel, out user) &&
                    (((ulong)created.High << 32) | created.Low) == started && WaitForSingleObject(process, 0) == 258;
            }
            finally { CloseHandle(process); }
        }

        internal static int Style(IntPtr hwnd) { return GetWindowLong(hwnd, -20); }
        internal static void AddStyle(IntPtr hwnd, int flags) { SetWindowLong(hwnd, -20, Style(hwnd) | flags); }
        internal static void SetNoActivate(IntPtr hwnd, bool value)
        {
            var old = Style(hwnd);
            var next = value ? old | NoActivate : old & ~NoActivate;
            if (old != next) SetWindowLong(hwnd, -20, next);
        }

        internal static uint Dpi(IntPtr handle)
        {
            if (!dpiAvailable) return 96;
            try { var dpi = GetDpiForWindow(handle); return dpi == 0 ? 96u : dpi; }
            catch (EntryPointNotFoundException) { dpiAvailable = false; return 96; }
        }

        internal static ScreenPoint Cursor()
        {
            ScreenPoint point;
            GetCursorPos(out point);
            return point;
        }

        private delegate bool Enumerator(IntPtr handle, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumWindows(Enumerator callback, IntPtr data);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr handle, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr handle, uint relation);
        [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr handle);
        [DllImport("user32.dll")] internal static extern bool IsZoomed(IntPtr handle);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr handle);
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr handle, out Rectangle rect);
        [DllImport("user32.dll")] internal static extern bool GetClientRect(IntPtr handle, out Rectangle rect);
        [DllImport("user32.dll")] internal static extern bool ClientToScreen(IntPtr handle, ref ScreenPoint point);
        [DllImport("user32.dll")] internal static extern bool ScreenToClient(IntPtr handle, ref ScreenPoint point);
        [DllImport("user32.dll")] internal static extern IntPtr ChildWindowFromPointEx(IntPtr handle, ScreenPoint point, uint flags);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr handle, IntPtr after, int left, int top, int width, int height, uint flags);
        [DllImport("user32.dll")] internal static extern IntPtr BeginDeferWindowPos(int count);
        [DllImport("user32.dll")] internal static extern IntPtr DeferWindowPos(IntPtr batch, IntPtr handle, IntPtr after,
            int left, int top, int width, int height, uint flags);
        [DllImport("user32.dll")] internal static extern bool EndDeferWindowPos(IntPtr batch);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out ScreenPoint point);
        [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
        [DllImport("user32.dll")] private static extern bool GetClipCursor(out Rectangle rect);
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref ThreadInfo info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder text, int capacity);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr handle);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmBounds(IntPtr handle, int id, out Rectangle rect, int size);
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmNumber(IntPtr handle, int id, out int value, int size);
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint process);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr handle, out FileTime created, out FileTime exited,
            out FileTime kernel, out FileTime user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags,
            StringBuilder path, ref int length);
    }

    internal sealed class TargetBinding
    {
        internal bool ObservesWindow(IntPtr window, bool retired = false)
        {
            var observed = handle;
            return window != IntPtr.Zero && observed != null && observed.Window == window &&
                observed.Life != null && observed.Life.Destroyed == retired;
        }

        internal sealed class Handle
        {
            public readonly IntPtr Window;
            public readonly uint Process, Thread;
            public readonly ulong Created;
            public readonly string Image;
            internal readonly Windows.WindowLife Life;

            public Handle(IntPtr window)
            {
                Window = window;
                Thread = Windows.Thread(window, out Process);
                if (Thread != 0) Life = Windows.ObserveWindow(window, Process, Thread);
                Windows.Identity(Process, out Image, out Created);
            }

            internal Handle(IntPtr window, Windows.WindowLife life, bool identifyProcess)
            {
                Window = window;
                Thread = life.Thread;
                Process = life.Process;
                Life = life;
                if (identifyProcess && IsCurrent) Windows.Identity(Process, out Image, out Created);
            }

            public Handle(SavedTarget saved)
            {
                Process = saved.Process;
                Created = saved.Created;
                Image = saved.Image;
            }

            public bool IsCurrent
            {
                get
                {
                    uint pid;
                    return Life != null && !Life.Destroyed && Windows.Thread(Window, out pid) == Thread && pid == Process;
                }
            }

            public bool Owns(IntPtr child)
            {
                if (Life == null || Life.Destroyed) return false;
                if (child == Window) return IsCurrent;
                uint pid;
                return child != IntPtr.Zero && Windows.Thread(child, out pid) != 0 && pid == Process && Windows.Root(child) == Window;
            }
        }

        private volatile Handle handle;
        private readonly object resolution = new object();
        private readonly string identityTitle, identityClass;
        private readonly bool restartAllowed, sameProcessAllowed, popup;
        private IntPtr focusedChild, mouseChild;
        private ScreenPoint mousePoint;
        private Dictionary<StepAnchor, MouseLocation> explicitAnchors;
        private Dictionary<StepAnchor, LearnedMouseLocation> acceptedAnchors;
        private Handle endpointOwner;
        private IntPtr namedWindow;
        private string shownName, lastTitle;
        private long renameAt;
        public readonly double X, Y;
        public readonly bool HasAnchor;

        internal struct MouseLocation
        {
            public IntPtr Child;
            public ScreenPoint Point;
        }

        internal struct LearnedMouseLocation
        {
            public MouseLocation Destination;
            public Windows.WindowLife Life;

            public bool Matches(MouseLocation location)
            {
                return Life != null && !Life.Destroyed && Destination.Child == location.Child &&
                    Destination.Point.X == location.Point.X && Destination.Point.Y == location.Point.Y;
            }
        }

        private TargetBinding(Handle handle, double x, double y, bool hasAnchor, bool recover = true)
        {
            this.handle = handle;
            X = x;
            Y = y;
            HasAnchor = hasAnchor;
            identityTitle = Windows.Title(handle.Window);
            lastTitle = identityTitle;
            identityClass = Windows.StableClass(handle.Window);
            popup = Windows.IsPopup(handle.Window, handle.Image);
            if (recover && !popup)
            {
                var siblings = Windows.TopWindows().FindAll(other => other != handle.Window && Matches(other));
                sameProcessAllowed = !siblings.Exists(other => IsSameProcess(handle, other));
                restartAllowed = !String.IsNullOrWhiteSpace(identityTitle) && handle.Created != 0 && handle.Image != null &&
                    !siblings.Exists(other => SameImage(handle, other));
            }
            InitializeEndpoints(handle);
        }

        internal TargetBinding(Handle observed, double x, double y, string title, string windowClass)
        {
            handle = observed;
            X = x;
            Y = y;
            HasAnchor = true;
            identityTitle = lastTitle = title;
            identityClass = windowClass;
            var current = observed.IsCurrent;
            popup = current && Windows.IsPopup(observed.Window, observed.Image);
            if (current) InitializeEndpoints(observed);
        }

        private TargetBinding(SavedTarget saved)
        {
            X = saved.X;
            Y = saved.Y;
            HasAnchor = saved.HasAnchor || X != .5 || Y != .5;
            lastTitle = saved.Title;
            identityTitle = String.IsNullOrWhiteSpace(saved.RecoveryTitle) ? saved.Title : saved.RecoveryTitle;
            identityClass = saved.WindowClass;
            handle = new Handle(saved);
            popup = saved.Popup;
            var previousWindow = new IntPtr(saved.Window);
            if (saved.Created != 0 && MatchesClass(previousWindow))
            {
                var candidate = new Handle(previousWindow);
                if (candidate.IsCurrent && candidate.Process == saved.Process && candidate.Created == saved.Created)
                {
                    handle = candidate;
                    popup |= Windows.IsPopup(candidate.Window, candidate.Image);
                    InitializeEndpoints(candidate);
                }
            }
            if (saved.LearnedClicks != null)
            {
                foreach (var click in saved.LearnedClicks)
                    RememberReceiver(new StepAnchor(click.X, click.Y, false, false), new IntPtr(click.Receiver),
                        new ScreenPoint(click.ReceiverX, click.ReceiverY));
            }
            else
            {
                sameProcessAllowed = !popup && saved.SameProcessAllowed;
                restartAllowed = !popup && saved.RestartAllowed && !String.IsNullOrEmpty(saved.Image) && saved.Created != 0;
            }
        }

        internal TargetBinding PinForRun(Handle expected)
        {
            lock (resolution)
            {
                if (handle != expected || !expected.IsCurrent) return null;
                var pinned = new TargetBinding(expected, X, Y, HasAnchor, false);
                if (acceptedAnchors != null)
                    pinned.acceptedAnchors = new Dictionary<StepAnchor, LearnedMouseLocation>(acceptedAnchors);
                if (endpointOwner == expected)
                {
                    pinned.focusedChild = focusedChild;
                    pinned.mouseChild = mouseChild;
                    pinned.mousePoint = mousePoint;
                    if (explicitAnchors != null)
                        pinned.explicitAnchors = new Dictionary<StepAnchor, MouseLocation>(explicitAnchors);
                }
                return pinned;
            }
        }

        public static TargetBinding Restore(SavedTarget saved)
        {
            if (saved == null || String.IsNullOrWhiteSpace(saved.Title) || String.IsNullOrWhiteSpace(saved.WindowClass) ||
                (IntPtr.Size == 4 && (saved.Window < Int32.MinValue || saved.Window > Int32.MaxValue)) ||
                !(saved.X >= 0 && saved.X < 1) || !(saved.Y >= 0 && saved.Y < 1) ||
                !SavedTarget.ValidLearnedClicks(saved)) return null;
            var restored = new TargetBinding(saved);
            restored.Resolve();
            return restored;
        }

        public SavedTarget Export()
        {
            var current = handle;
            var caption = current.IsCurrent ? Windows.Title(current.Window) : lastTitle;
            return new SavedTarget { Title = String.IsNullOrWhiteSpace(caption) ? identityClass : caption,
                RecoveryTitle = caption == identityTitle ? null : identityTitle,
                WindowClass = identityClass, Window = current.Window.ToInt64(), X = X, Y = Y,
                Image = current.Image, Process = current.Process, Created = current.Created, RestartAllowed = restartAllowed,
                SameProcessAllowed = sameProcessAllowed, HasAnchor = HasAnchor, Popup = popup,
                LearnedClicks = ExportLearnedClicks() };
        }

        private SavedLearnedClick[] ExportLearnedClicks()
        {
            if (acceptedAnchors == null) return null;
            lock (resolution)
            {
                var result = new SavedLearnedClick[acceptedAnchors.Count];
                var index = 0;
                foreach (var item in acceptedAnchors)
                {
                    var destination = item.Value.Destination;
                    result[index++] = new SavedLearnedClick { X = (int)item.Key.X, Y = (int)item.Key.Y,
                        Receiver = destination.Child.ToInt64(), ReceiverX = destination.Point.X, ReceiverY = destination.Point.Y };
                }
                return result;
            }
        }

        public IntPtr Window { get { var current = handle; return IsAvailable(current) ? current.Window : IntPtr.Zero; } }
        public bool RemembersGame { get { return Windows.IsMinecraft(identityClass, identityTitle); } }
        public string Name { get { return NameFor(Window); } }
        internal bool CanRecover { get { return !popup && (sameProcessAllowed || restartAllowed); } }
        internal string UnavailableStatus { get { return CanRecover ? "等待重连" : "窗口不可用"; } }
        internal bool NeedsVisibilityCheck
        {
            get
            {
                var current = handle;
                return popup && current.Life != null && !current.Life.Destroyed;
            }
        }

        internal void InvalidateName() { renameAt = 0; }

        public string NameFor(IntPtr window, string observedTitle = null)
        {
            var now = Stopwatch.GetTimestamp();
            if (observedTitle != null || shownName == null || window != namedWindow || now >= renameAt)
            {
                if (window != IntPtr.Zero)
                {
                    var name = observedTitle ?? Windows.Title(window);
                    if (!String.IsNullOrWhiteSpace(name)) lastTitle = name;
                }
                shownName = String.IsNullOrWhiteSpace(lastTitle) ? identityClass : lastTitle;
                namedWindow = window;
                renameAt = now + Stopwatch.Frequency / 3;
            }
            return shownName;
        }

        public static TargetBinding Create(IntPtr window, ScreenPoint? screen = null, bool recover = true)
        {
            if (!Windows.Eligible(window, true)) return null;
            var entity = new Handle(window);
            if (!entity.IsCurrent) return null;
            double x = 0.5, y = 0.5;
            if (screen.HasValue)
            {
                var pt = screen.Value;
                Windows.Rectangle rect;
                if (!Windows.TryMapPoint(IntPtr.Zero, window, ref pt) || !Windows.GetClientRect(window, out rect) || !Windows.Contains(rect, pt)) return null;
                x = (pt.X + 0.5) / rect.Width;
                y = (pt.Y + 0.5) / rect.Height;
            }
            return new TargetBinding(entity, x, y, screen.HasValue, recover);
        }

        public TargetBinding ReconnectGame(IntPtr window)
        {
            if (!RemembersGame || !Windows.Eligible(window) || !Windows.IsMinecraft(window)) return null;
            var candidate = new Handle(window);
            return candidate.IsCurrent ? new TargetBinding(candidate, X, Y, HasAnchor) : null;
        }

        private bool MatchesClass(IntPtr window)
        {
            return Windows.Eligible(window, true) && String.Equals(Windows.StableClass(window), identityClass, StringComparison.Ordinal);
        }

        private bool Matches(IntPtr window)
        {
            return MatchesClass(window) && String.Equals(Windows.Title(window), identityTitle, StringComparison.Ordinal);
        }

        private static bool SameImage(Handle previous, IntPtr candidate)
        {
            uint process;
            if (Windows.Thread(candidate, out process) == 0) return false;
            if (process == previous.Process) return true;
            string image;
            ulong created;
            Windows.Identity(process, out image, out created);
            return String.Equals(previous.Image, image, StringComparison.OrdinalIgnoreCase) && image != null;
        }

        private static bool IsSameProcess(Handle previous, IntPtr window)
        {
            uint process;
            return Windows.Thread(window, out process) != 0 && process == previous.Process;
        }

        public Handle Resolve()
        {
            var previous = handle;
            if (IsAvailable(previous)) return previous;
            if (!CanRecover) return null;
            lock (resolution)
            {
                previous = handle;
                if (IsAvailable(previous)) return previous;
                return Recover(previous);
            }
        }

        private Handle Recover(Handle previous)
        {
            Handle sameProcess = null;
            Handle nextProcess = null;
            var ambiguousRestart = false;
            foreach (var window in Windows.RecoveryCandidates())
            {
                if (!Matches(window)) continue;
                var candidate = new Handle(window);
                if (!candidate.IsCurrent) continue;
                var sameInstance = sameProcessAllowed && candidate.Process == previous.Process && candidate.Created != 0 && candidate.Created == previous.Created;
                var restarted = restartAllowed && candidate.Created > previous.Created && candidate.Image != null &&
                    String.Equals(candidate.Image, previous.Image, StringComparison.OrdinalIgnoreCase);
                if (sameInstance)
                {
                    if (sameProcess != null) return null;
                    sameProcess = candidate;
                }
                else if (restarted)
                {
                    ambiguousRestart |= nextProcess != null;
                    nextProcess = candidate;
                }
            }
            var found = sameProcess;
            if (found == null && nextProcess != null && !ambiguousRestart &&
                !Windows.ProcessStillRunning(previous.Process, previous.Created)) found = nextProcess;
            if (found == null) return null;
            InitializeEndpoints(found);
            handle = found;
            return found;
        }

        private void InitializeEndpoints(Handle current)
        {
            endpointOwner = current;
            focusedChild = Windows.Focused(current.Window, current.Thread, current.Process);
            mouseChild = IntPtr.Zero;
            if (explicitAnchors != null) explicitAnchors.Clear();
            RefreshMouse(current);
        }

        private bool IsAvailable(Handle current)
        {
            if (!current.IsCurrent || popup && !Windows.VisibleSurface(current.Window)) return false;
            if (!popup || !ShellMenu.IsMenuProcess(current.Image)) return true;
            Windows.Rectangle frame;
            ScreenPoint point;
            return Windows.Frame(current.Window, out frame) && (!HasAnchor || ClientAnchor(current.Window, out point) &&
                Windows.ClientToScreen(current.Window, ref point) && Windows.Contains(frame, point));
        }

        public bool Destinations(Handle current, ActionSequence.Step step, out IntPtr keyboard, out IntPtr mouse, out ScreenPoint point)
        {
            keyboard = mouse = IntPtr.Zero;
            point = default(ScreenPoint);
            lock (resolution)
            {
                if (current != handle || !current.IsCurrent) return false;
                if (current != endpointOwner) InitializeEndpoints(current);
                var anchored = IntPtr.Zero;
                if (step.HasMouse || step.HasKeyboard && HasAnchor)
                {
                    var iconic = Windows.IsIconic(current.Window);
                    MouseLocation location;
                    bool available;
                    if (step.Anchor.HasValue)
                        available = ExplicitMouse(current, step.Anchor.Value, iconic, out location);
                    else
                    {
                        available = (iconic || RefreshMouse(current)) && current.Owns(mouseChild);
                        location = new MouseLocation { Child = mouseChild, Point = mousePoint };
                    }
                    if (step.HasMouse)
                    {
                        if (!available) return false;
                        mouse = location.Child;
                        point = location.Point;
                    }
                    if (available && (HasAnchor || step.Anchor.HasValue)) anchored = location.Child;
                }
                if (step.HasKeyboard) keyboard = KeyDestination(current, anchored);
                return true;
            }
        }

        private bool ExplicitMouse(Handle current, StepAnchor anchor, bool iconic, out MouseLocation location)
        {
            location = default(MouseLocation);
            var learned = default(LearnedMouseLocation);
            var guarded = acceptedAnchors != null && acceptedAnchors.TryGetValue(anchor, out learned);
            if (iconic) return explicitAnchors != null && explicitAnchors.TryGetValue(anchor, out location) &&
                current.Owns(location.Child) && (!guarded || learned.Matches(location));
            if (!LocateMouse(current, (double)(anchor.RelativeX ? anchor.X / 100 : anchor.X),
                (double)(anchor.RelativeY ? anchor.Y / 100 : anchor.Y), anchor.RelativeX, anchor.RelativeY, out location)) return false;
            if (guarded && !learned.Matches(location)) return false;
            if (explicitAnchors == null) explicitAnchors = new Dictionary<StepAnchor, MouseLocation>();
            else if (explicitAnchors.Count >= ActionSequence.MaxSteps && !explicitAnchors.ContainsKey(anchor)) explicitAnchors.Clear();
            explicitAnchors[anchor] = location;
            return true;
        }

        internal Windows.WindowLife RememberReceiver(StepAnchor anchor, IntPtr child, ScreenPoint point)
        {
            lock (resolution)
            {
                var learned = ObserveMouseLocation(handle, new MouseLocation { Child = child, Point = point });
                StoreReceiver(anchor, learned);
                return learned.Life;
            }
        }

        internal void RememberReceiver(StepAnchor anchor, LearnedMouseLocation receiver)
        {
            lock (resolution)
            {
                StoreReceiver(anchor, receiver);
                if (explicitAnchors == null) explicitAnchors = new Dictionary<StepAnchor, MouseLocation>();
                explicitAnchors[anchor] = receiver.Destination;
            }
        }

        private void StoreReceiver(StepAnchor anchor, LearnedMouseLocation receiver)
        {
            if (acceptedAnchors == null) acceptedAnchors = new Dictionary<StepAnchor, LearnedMouseLocation>();
            acceptedAnchors[anchor] = receiver;
        }

        internal static bool CaptureMouseLocation(Handle observed, ScreenPoint client, out MouseLocation location)
        {
            location = LocateMouse(observed, client);
            return location.Point.X >= Int16.MinValue && location.Point.X <= Int16.MaxValue &&
                location.Point.Y >= Int16.MinValue && location.Point.Y <= Int16.MaxValue;
        }

        internal static Windows.WindowLife ObserveCapturedReceiver(Handle observed, MouseLocation location)
        {
            return Windows.IsWindowVisible(location.Child) ? ObserveMouseLocation(observed, location).Life : null;
        }

        private static LearnedMouseLocation ObserveMouseLocation(Handle observed, MouseLocation location)
        {
            var child = location.Child;
            uint process;
            var thread = Windows.Thread(child, out process);
            var life = thread != 0 && process == observed.Process && Windows.Root(child) == observed.Window ?
                Windows.ObserveWindow(child, process, thread) : null;
            return new LearnedMouseLocation { Destination = location, Life = life };
        }

        public bool DragEndpoint(Handle current, IntPtr captured, StepAnchor anchor, out ScreenPoint point)
        {
            point = default(ScreenPoint);
            lock (resolution)
            {
                if (current != handle || !current.Owns(captured)) return false;
                MouseLocation location;
                if (!ExplicitMouse(current, anchor, Windows.IsIconic(current.Window), out location)) return false;
                point = location.Point;
                return location.Child == captured || Windows.TryMapPoint(location.Child, captured, ref point);
            }
        }

        private IntPtr KeyDestination(Handle current, IntPtr anchored)
        {
            // A reticle placed on a native text field continues to select that field while its window is inactive.
            if (anchored != IntPtr.Zero && anchored != current.Window)
            {
                var control = Windows.Class(anchored);
                if (String.Equals(control, "Edit", StringComparison.OrdinalIgnoreCase) ||
                    control.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase) ||
                    control.StartsWith("WindowsForms10.EDIT", StringComparison.OrdinalIgnoreCase)) return anchored;
            }

            var focus = Windows.Focused(current.Window, current.Thread, current.Process);
            if (focus != IntPtr.Zero)
            {
                focusedChild = focus;
                return focus;
            }
            return focusedChild != current.Window && current.Owns(focusedChild) ? focusedChild : current.Window;
        }

        public bool ScreenAnchor(out ScreenPoint point)
        {
            point = default(ScreenPoint);
            var window = Window;
            return window != IntPtr.Zero && !Windows.IsIconic(window) && ClientAnchor(window, out point) &&
                Windows.TryMapPoint(window, IntPtr.Zero, ref point);
        }

        private bool ClientAnchor(IntPtr window, out ScreenPoint point)
        {
            return ClientAnchor(window, X, Y, true, true, out point);
        }

        private static bool ClientAnchor(IntPtr window, double x, double y, bool relativeX, bool relativeY, out ScreenPoint point)
        {
            point = default(ScreenPoint);
            Windows.Rectangle rect;
            if (!Windows.GetClientRect(window, out rect) || rect.Width <= 0 || rect.Height <= 0) return false;
            var left = relativeX ? Math.Min(rect.Width - 1, (int)(rect.Width * x)) : (int)x;
            var top = relativeY ? Math.Min(rect.Height - 1, (int)(rect.Height * y)) : (int)y;
            point = new ScreenPoint(left, top);
            if (!Windows.Contains(rect, point) || left > Int16.MaxValue || top > Int16.MaxValue) return false;
            return true;
        }

        private bool RefreshMouse(Handle current)
        {
            MouseLocation location;
            if (!LocateMouse(current, X, Y, true, true, out location)) return false;
            mouseChild = location.Child;
            mousePoint = location.Point;
            return true;
        }

        private static bool LocateMouse(Handle current, double x, double y, bool relativeX, bool relativeY, out MouseLocation location)
        {
            ScreenPoint point;
            if (!ClientAnchor(current.Window, x, y, relativeX, relativeY, out point))
            {
                location = default(MouseLocation);
                return false;
            }
            location = LocateMouse(current, point);
            return true;
        }

        private static MouseLocation LocateMouse(Handle current, ScreenPoint point)
        {
            var child = current.Window;
            for (var depth = 0; depth < 12; depth++)
            {
                // Hidden top-level windows keep their controls and last client positions.
                var next = Windows.ChildWindowFromPointEx(child, point, 0x0002 | 0x0004);
                if (next == child || !current.Owns(next)) break;
                var mapped = point;
                Windows.Rectangle bounds;
                if (!Windows.TryMapPoint(child, next, ref mapped) ||
                    !Windows.GetClientRect(next, out bounds) || !Windows.Contains(bounds, mapped)) break;
                child = next;
                point = mapped;
            }
            return new MouseLocation { Child = child, Point = point };
        }
    }

    internal sealed class SavedTarget
    {
        private const int MaximumLearnedClicks = 12;
        public bool Popup { get; set; }
        public string Title { get; set; }
        public string RecoveryTitle { get; set; }
        public string WindowClass { get; set; }
        public long Window { get; set; }
        public string Image { get; set; }
        public uint Process { get; set; }
        public ulong Created { get; set; }
        public bool RestartAllowed { get; set; }
        public bool SameProcessAllowed { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public bool HasAnchor { get; set; }
        public SavedLearnedClick[] LearnedClicks { get; set; }

        public static bool ValidLearnedClicks(SavedTarget target)
        {
            var clicks = target == null ? null : target.LearnedClicks;
            if (clicks == null) return true;
            if (clicks.Length == 0 || clicks.Length > MaximumLearnedClicks) return false;
            for (var index = 0; index < clicks.Length; index++)
            {
                var click = clicks[index];
                if (click == null || (uint)click.X > Int16.MaxValue || (uint)click.Y > Int16.MaxValue ||
                    click.Receiver == 0 || IntPtr.Size == 4 && (click.Receiver < Int32.MinValue || click.Receiver > Int32.MaxValue) ||
                    click.ReceiverX < Int16.MinValue || click.ReceiverX > Int16.MaxValue ||
                    click.ReceiverY < Int16.MinValue || click.ReceiverY > Int16.MaxValue)
                    return false;
                for (var other = 0; other < index; other++)
                    if (clicks[other].X == click.X && clicks[other].Y == click.Y) return false;
            }
            return true;
        }
    }

    internal sealed class SavedLearnedClick
    {
        public int X { get; set; }
        public int Y { get; set; }
        public long Receiver { get; set; }
        public int ReceiverX { get; set; }
        public int ReceiverY { get; set; }
    }
}

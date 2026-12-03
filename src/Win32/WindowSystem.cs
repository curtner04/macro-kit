using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using MacroKit.Core;

namespace MacroKit.Win32
{
    /// <summary>What the Alt+Tab filter needs to know about a window. Plain data, so the filter can be tested on fake windows.</summary>
    internal sealed class WindowFacts
    {
        public IntPtr Handle;
        public bool Visible;
        public string Title;
        public bool Cloaked;
        public bool HasOwner;
        public long ExStyle;
        public string ClassName;
        public bool OwnProcess;
    }

    /// <summary>The "would Alt+Tab list this window" rule, as a pure predicate.</summary>
    internal static class WindowFilter
    {
        // Shell surfaces that are visible, titled in some cases, and never in Alt+Tab (including the Windows 11 task switcher itself).
        static readonly HashSet<string> shellClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Progman", "WorkerW",
            "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "ForegroundStaging",
        };

        public static bool IsSwitchable(WindowFacts f)
        {
            if (f == null || f.OwnProcess || !f.Visible || string.IsNullOrEmpty(f.Title)) return false;
            // Suspended Store apps and windows on other virtual desktops stay "visible" but are cloaked by the compositor.
            if (f.Cloaked) return false;
            if (f.ClassName != null && shellClasses.Contains(f.ClassName)) return false;
            bool appWindow = (f.ExStyle & Native.WS_EX_APPWINDOW) != 0;
            if (appWindow) return true;
            if ((f.ExStyle & Native.WS_EX_TOOLWINDOW) != 0) return false;
            if ((f.ExStyle & Native.WS_EX_NOACTIVATE) != 0) return false;   // floating palettes such as our Deck
            return !f.HasOwner;   // owned dialogs ride along with their owner's entry
        }
    }

    /// <summary>
    /// The real window layer: what is on screen, who owns it, and bringing a window to the front.
    /// Give it the InputHook to follow focus changes as they happen; without one it still works, it just notices a focus
    /// change the next time it is asked.
    /// </summary>
    public sealed class WindowSystem : IWindowSystem, IWindowProbe
    {
        const string UwpFrameClass = "ApplicationFrameWindow";
        const string UwpCoreClass = "Windows.UI.Core.CoreWindow";

        readonly object gate = new object();
        readonly uint ownProcessId = Native.GetCurrentProcessId();
        IntPtr lastExternal;
        IntPtr nameCacheWindow;
        uint nameCacheProcess;
        string nameCacheValue = "";
        readonly Dictionary<uint, string> programByProcess = new Dictionary<uint, string>();   // for WindowAt, which runs on every recorded click

        public WindowSystem() { }

        /// <summary>Follows hook.ForegroundChanged so LastExternalForeground is exact even when focus flips quickly.</summary>
        public WindowSystem(InputHook hook)
        {
            if (hook != null) hook.ForegroundChanged += NotifyForeground;
        }

        /// <summary>Feed focus changes here (the hook thread calls it). Cheap; remembers the window when Alt+Tab would list it and it is not ours.</summary>
        public void NotifyForeground(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            // Never one of ours (they are not switchable anyway), and checked before the title is read: GetWindowText on a window of
            // this process sends WM_GETTEXT to its thread, and from the hook thread that waits on a busy UI thread while Windows
            // times out the keyboard hook.
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            if (pid == ownProcessId) return;
            if (!WindowFilter.IsSwitchable(ReadFacts(hwnd))) return;
            lock (gate) lastExternal = hwnd;
        }

        public IntPtr Foreground { get { return Native.GetForegroundWindow(); } }

        /// <summary>
        /// True when the keyboard focus is in a classic Windows password box (an Edit or RichEdit control with ES_PASSWORD).
        /// Only reads window data, never sends a message, so it cannot hang the keyboard hook. Browsers and most modern apps
        /// draw their own boxes and are not seen here. Never throws.
        /// </summary>
        public bool FocusIsPasswordEdit()
        {
            try
            {
                uint pid;
                uint thread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out pid);
                if (thread == 0) return false;
                var info = new Native.GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(Native.GUITHREADINFO)) };
                if (!Native.GetGUIThreadInfo(thread, ref info) || info.hwndFocus == IntPtr.Zero) return false;
                if (!IsEditClass(ClassOf(info.hwndFocus))) return false;
                return (Native.GetWindowLongPtr(info.hwndFocus, Native.GWL_STYLE).ToInt64() & Native.ES_PASSWORD) != 0;
            }
            catch (Exception ex)
            {
                Log.Warn("Could not check the focused box for a password: " + ex.Message);
                return false;
            }
        }

        /// <summary>The classes where the ES_PASSWORD style bit means a password box ("Edit", "RichEdit20W", a WinForms text box).</summary>
        internal static bool IsEditClass(string className)
        {
            if (string.IsNullOrEmpty(className)) return false;
            return string.Equals(className, "Edit", StringComparison.OrdinalIgnoreCase)
                || className.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase)
                || className.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase);
        }

        public IntPtr LastExternalForeground
        {
            get
            {
                NotifyForeground(Native.GetForegroundWindow());   // covers a missed event, and the no-hook case
                IntPtr remembered;
                lock (gate) remembered = lastExternal;
                if (remembered != IntPtr.Zero && Native.IsWindow(remembered)) return remembered;
                IList<WindowInfo> windows = ListSwitchableWindows();   // it closed: the topmost remaining window is the best guess
                return windows.Count > 0 ? windows[0].Handle : IntPtr.Zero;
            }
        }

        /// <summary>The program name of the focused window ("notepad.exe", or "" when unknown). Cached per window, so it is cheap enough for a keyboard hook.</summary>
        public string ForegroundProcessName
        {
            get
            {
                IntPtr hwnd = Native.GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return "";
                uint pid;
                Native.GetWindowThreadProcessId(hwnd, out pid);
                lock (gate)
                {
                    if (hwnd == nameCacheWindow && pid == nameCacheProcess) return nameCacheValue;
                }
                string name = ProcessNameFor(hwnd, ClassOf(hwnd)) ?? "";
                lock (gate)
                {
                    nameCacheWindow = hwnd;
                    nameCacheProcess = pid;
                    nameCacheValue = name;
                }
                return name;
            }
        }

        public WindowInfo Describe(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return null;
            return BuildInfo(hwnd, ClassOf(hwnd), new Dictionary<uint, bool>());
        }

        public IList<WindowInfo> ListSwitchableWindows()
        {
            var handles = new List<IntPtr>();
            Native.EnumWindowsProc collect = (hwnd, lParam) => { handles.Add(hwnd); return true; };   // EnumWindows walks top-level windows in Z-order, topmost first
            Native.EnumWindows(collect, IntPtr.Zero);
            GC.KeepAlive(collect);

            var result = new List<WindowInfo>();
            var elevationByProcess = new Dictionary<uint, bool>();
            foreach (IntPtr hwnd in handles)
            {
                WindowFacts facts = ReadFacts(hwnd);
                if (WindowFilter.IsSwitchable(facts)) result.Add(BuildInfo(hwnd, facts.ClassName, elevationByProcess));
            }
            return result;
        }

        public WindowInfo Find(WindowMatch match)
        {
            if (match == null || match.IsEmpty) return null;
            foreach (WindowInfo window in ListSwitchableWindows())
            {
                if (match.Matches(window)) return window;
            }
            return null;
        }

        /// <summary>True when Alt+Tab would list the window and it does not belong to this process.</summary>
        public bool IsSwitchable(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return false;
            return WindowFilter.IsSwitchable(ReadFacts(hwnd));
        }

        public bool IsOwnWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            return pid == ownProcessId;
        }

        /// <summary>
        /// Brings a window to the front: restores it if minimised, asks Windows politely, and if the focus lock refuses,
        /// borrows the foreground thread's input state (AttachThreadInput). It never taps Alt (that would show Excel's key tips).
        /// Returns true once the window really is the foreground window, or false after timeoutMs.
        /// </summary>
        public bool Activate(IntPtr hwnd, int timeoutMs)
        {
            if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return false;
            var watch = Stopwatch.StartNew();
            Func<int> remaining = () => (int)Math.Max(0, timeoutMs - watch.ElapsedMilliseconds);

            if (Native.IsIconic(hwnd))
            {
                // The Async variant posts the request: a plain ShowWindow would block this thread for as long as a busy or hung window takes to answer.
                Native.ShowWindowAsync(hwnd, Native.SW_RESTORE);
                PollUntil(() => !Native.IsIconic(hwnd), Math.Min(500, remaining()));
            }
            if (Native.GetForegroundWindow() == hwnd) return true;

            Native.SetForegroundWindow(hwnd);
            if (PollUntil(() => Native.GetForegroundWindow() == hwnd, Math.Min(100, remaining()))) return true;

            // Windows only lets the process that last received input take the foreground. Attached to the current foreground thread we share its input state, so the call is allowed.
            AttachAndForce(hwnd);
            return PollUntil(() => Native.GetForegroundWindow() == hwnd, remaining());
        }

        static void AttachAndForce(IntPtr hwnd)
        {
            uint foregroundProcess;
            uint foregroundThread = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out foregroundProcess);
            uint thisThread = Native.GetCurrentThreadId();
            bool attached = foregroundThread != 0 && foregroundThread != thisThread && Native.AttachThreadInput(thisThread, foregroundThread, true);
            try
            {
                Native.BringWindowToTop(hwnd);
                Native.SetForegroundWindow(hwnd);
            }
            finally
            {
                if (attached) Native.AttachThreadInput(thisThread, foregroundThread, false);
            }
        }

        /// <summary>
        /// Waits until the window's program has caught up: its thread answers a do-nothing message (so it is not busy with
        /// earlier keys or a switch) and, after a window switch, something in it has keyboard focus. Windows has no signal for
        /// "the keys were handled", so this is the closest check there is. Gives up after timeoutMs and returns false.
        /// </summary>
        public bool WaitUntilReady(IntPtr hwnd, int timeoutMs)
        {
            if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return false;
            var watch = Stopwatch.StartNew();
            Func<uint> remaining = () => (uint)Math.Max(1, timeoutMs - watch.ElapsedMilliseconds);
            IntPtr ignored;
            // Two round trips: the first can be answered just before the thread picks up waiting input, the second after it.
            for (int i = 0; i < 2; i++)
            {
                if (Native.SendMessageTimeout(hwnd, Native.WM_NULL, IntPtr.Zero, IntPtr.Zero, Native.SMTO_ABORTIFHUNG | Native.SMTO_BLOCK, remaining(), out ignored) == IntPtr.Zero)
                    return false;
            }
            uint pid;
            uint thread = Native.GetWindowThreadProcessId(hwnd, out pid);
            if (thread == 0) return false;
            return PollUntil(() =>
            {
                var info = new Native.GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(Native.GUITHREADINFO)) };
                // Focus inside it, or at least the window active (some programs, such as games, never focus a child).
                return Native.GetGUIThreadInfo(thread, ref info) && (info.hwndFocus != IntPtr.Zero || info.hwndActive != IntPtr.Zero);
            }, Math.Min(FocusWaitMs, (int)remaining()));
        }

        const int FocusWaitMs = 300;

        // Checks the condition, then every 10 ms until it holds or ms have passed. One check always happens, even for 0 ms.
        static bool PollUntil(Func<bool> condition, int ms)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                if (condition()) return true;
                if (watch.ElapsedMilliseconds >= ms) return false;
                Thread.Sleep(10);
            }
        }

        // ---------------- reading windows ----------------

        WindowFacts ReadFacts(IntPtr hwnd)
        {
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            return new WindowFacts
            {
                Handle = hwnd,
                Visible = Native.IsWindowVisible(hwnd),
                Title = TitleOf(hwnd),
                Cloaked = IsCloaked(hwnd),
                HasOwner = Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero,
                ExStyle = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64(),
                ClassName = ClassOf(hwnd),
                OwnProcess = pid == ownProcessId,
            };
        }

        WindowInfo BuildInfo(IntPtr hwnd, string className, Dictionary<uint, bool> elevationByProcess)
        {
            uint frameProcess;
            Native.GetWindowThreadProcessId(hwnd, out frameProcess);
            uint pid = RealProcessId(hwnd, className, frameProcess);
            bool elevated;
            if (!elevationByProcess.TryGetValue(pid, out elevated))
            {
                elevated = Elevation.IsProcessElevated(pid);
                elevationByProcess[pid] = elevated;
            }
            var info = new WindowInfo
            {
                Handle = hwnd,
                Title = TitleOf(hwnd),
                ProcessName = ImageNameOf(pid),
                ProcessId = (int)pid,
                ClassName = className,
                IsElevated = elevated,
            };
            ReadBounds(hwnd, info);
            return info;
        }

        static void ReadBounds(IntPtr hwnd, WindowInfo info)
        {
            Native.RECT r;
            if (!Native.GetWindowRect(hwnd, out r)) return;
            info.Left = r.Left;
            info.Top = r.Top;
            info.Width = r.Right - r.Left;
            info.Height = r.Bottom - r.Top;
        }

        /// <summary>
        /// The top-level window under a point, for the recorder. Sends no messages (it runs inside the mouse hook) and skips the
        /// elevation check; the program name is cached per process.
        /// </summary>
        public WindowInfo WindowAt(int x, int y, out bool switchable)
        {
            switchable = false;
            IntPtr child = Native.WindowFromPoint(new Native.POINT { X = x, Y = y });
            IntPtr hwnd = child == IntPtr.Zero ? IntPtr.Zero : Native.GetAncestor(child, Native.GA_ROOT);
            if (hwnd == IntPtr.Zero) return null;
            WindowFacts facts = ReadFacts(hwnd);
            switchable = WindowFilter.IsSwitchable(facts);
            uint framePid;
            Native.GetWindowThreadProcessId(hwnd, out framePid);
            uint pid = RealProcessId(hwnd, facts.ClassName, framePid);
            string program;
            lock (gate)
            {
                if (!programByProcess.TryGetValue(pid, out program))
                {
                    if (programByProcess.Count > 200) programByProcess.Clear();
                    program = ImageNameOf(pid);
                    programByProcess[pid] = program;
                }
            }
            var info = new WindowInfo { Handle = hwnd, Title = facts.Title, ProcessName = program, ProcessId = (int)pid, ClassName = facts.ClassName };
            ReadBounds(hwnd, info);
            return info;
        }

        string ProcessNameFor(IntPtr hwnd, string className)
        {
            uint pid;
            Native.GetWindowThreadProcessId(hwnd, out pid);
            return ImageNameOf(RealProcessId(hwnd, className, pid));
        }

        // Store apps live inside a frame window owned by ApplicationFrameHost.exe; the app's own process owns the CoreWindow child.
        static uint RealProcessId(IntPtr hwnd, string className, uint frameProcess)
        {
            if (!string.Equals(className, UwpFrameClass, StringComparison.Ordinal)) return frameProcess;
            IntPtr core = Native.FindWindowExW(hwnd, IntPtr.Zero, UwpCoreClass, null);
            if (core == IntPtr.Zero) return frameProcess;
            uint corePid;
            Native.GetWindowThreadProcessId(core, out corePid);
            return corePid != 0 ? corePid : frameProcess;
        }

        static string ImageNameOf(uint pid)
        {
            IntPtr process = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (process == IntPtr.Zero) return "";
            try
            {
                for (int capacity = 1024; capacity <= 32768; capacity *= 4)
                {
                    var path = new StringBuilder(capacity);
                    int size = capacity;
                    if (Native.QueryFullProcessImageNameW(process, 0, path, ref size)) return Path.GetFileName(path.ToString());
                }
                return "";
            }
            finally { Native.CloseHandle(process); }
        }

        // GetWindowText reads the caption of another process's window directly; sending WM_GETTEXT instead would hang on a frozen app.
        static string TitleOf(IntPtr hwnd)
        {
            int length = Native.GetWindowTextLengthW(hwnd);
            if (length <= 0) return "";
            var text = new StringBuilder(length + 1);
            Native.GetWindowTextW(hwnd, text, text.Capacity);
            return text.ToString();
        }

        static string ClassOf(IntPtr hwnd)
        {
            var name = new StringBuilder(256);
            return Native.GetClassNameW(hwnd, name, name.Capacity) > 0 ? name.ToString() : "";
        }

        static bool IsCloaked(IntPtr hwnd)
        {
            int cloaked;
            try { return Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out cloaked, sizeof(int)) == 0 && cloaked != 0; }
            catch (DllNotFoundException) { return false; }
            catch (EntryPointNotFoundException) { return false; }
        }
    }
}

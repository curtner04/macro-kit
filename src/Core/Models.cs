using System;
using System.Collections.Generic;
using System.Globalization;

namespace MacroKit.Core
{
    public enum RepeatMode { Once, Times, Continuous }
    public enum TargetKind { PreviousWindow, SpecificWindow }
    public enum ExpandWhen { Immediately, AfterDelimiter }
    public enum InsertMethod { Type, Paste }
    public enum RunOrigin { MainWindow, Deck, Hotkey, Tray, Schedule }
    public enum ScheduleKind { Off, Daily, Every, Once }
    public enum ScheduleAction { Run, Wait, Skip }

    /// <summary>
    /// When a macro runs by itself (Macro Kit Pro). Runs happen only while Macro Kit is running; a time missed while it was
    /// closed is not made up later. Times are local. Daily keeps "HH:mm" and a weekday mask (bit 0 = Sunday); Once keeps
    /// "yyyy-MM-dd HH:mm".
    /// </summary>
    public sealed class MacroSchedule
    {
        public const int EveryDay = 127;
        public const int MinMinutes = 1, MaxMinutes = 1440;

        public ScheduleKind Kind { get; set; }
        public string Time { get; set; }
        public int Days { get; set; }
        public int EveryMinutes { get; set; }
        public string At { get; set; }
        // The last time a scheduled run came due, as "yyyy-MM-dd HH:mm", and how it ended ("finished", "stopped", "skipped: ...").
        // Not part of the schedule itself: changing the schedule keeps them.
        public string LastRun { get; set; }
        public string LastResult { get; set; }

        public MacroSchedule()
        {
            Kind = ScheduleKind.Off;
            Time = "09:00";
            Days = EveryDay;
            EveryMinutes = 30;
            At = "";
            LastRun = "";
            LastResult = "";
        }

        /// <summary>"Last run Tue 17 Nov at 09:00: finished." or an empty text when it never ran.</summary>
        public string DescribeLastRun()
        {
            DateTime when;
            if (!DateTime.TryParseExact(LastRun ?? "", "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) return "";
            string result = (LastResult ?? "").Trim();
            return "Last run " + when.ToString("ddd d MMM 'at' HH:mm", CultureInfo.InvariantCulture) + (result.Length == 0 ? "." : ": " + result + ".");
        }

        /// <summary>Notes how a scheduled run went, for <see cref="DescribeLastRun"/>.</summary>
        public void NoteRun(DateTime when, string result)
        {
            LastRun = when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            LastResult = result ?? "";
        }

        public static bool TryParseTime(string text, out TimeSpan time)
        {
            DateTime parsed;
            bool ok = DateTime.TryParseExact((text ?? "").Trim(), new[] { "H:mm", "HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed);
            time = ok ? parsed.TimeOfDay : TimeSpan.Zero;
            return ok;
        }

        public static bool TryParseAt(string text, out DateTime at)
        {
            return DateTime.TryParseExact((text ?? "").Trim(), new[] { "yyyy-MM-dd HH:mm", "yyyy-MM-dd H:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out at);
        }

        /// <summary>The first run strictly after the given time, or null (off, nothing set up, or a one-off already past).</summary>
        public DateTime? NextRun(DateTime after)
        {
            switch (Kind)
            {
                case ScheduleKind.Daily:
                    TimeSpan time;
                    int days = Days & EveryDay;
                    if (!TryParseTime(Time, out time) || days == 0) return null;
                    for (int i = 0; i <= 7; i++)
                    {
                        DateTime candidate = after.Date.AddDays(i) + time;
                        if (candidate > after && (days & (1 << (int)candidate.DayOfWeek)) != 0) return candidate;
                    }
                    return null;
                case ScheduleKind.Every:
                    int minutes = Math.Max(MinMinutes, Math.Min(MaxMinutes, EveryMinutes));
                    return after.AddMinutes(minutes);
                case ScheduleKind.Once:
                    DateTime at;
                    if (!TryParseAt(At, out at)) return null;
                    return at > after ? at : (DateTime?)null;
                default:
                    return null;
            }
        }

        /// <summary>"Every day at 09:00", "Weekdays at 17:30", "Every 30 minutes", "Once on 18 Nov 2026 at 08:00".</summary>
        public string Describe()
        {
            switch (Kind)
            {
                case ScheduleKind.Daily:
                    TimeSpan time;
                    string clock = TryParseTime(Time, out time) ? time.ToString(@"hh\:mm", CultureInfo.InvariantCulture) : "?";
                    return DaysText(Days) + " at " + clock;
                case ScheduleKind.Every:
                    int minutes = Math.Max(MinMinutes, Math.Min(MaxMinutes, EveryMinutes));
                    return minutes == 1 ? "Every minute" : "Every " + minutes.ToString(CultureInfo.InvariantCulture) + " minutes";
                case ScheduleKind.Once:
                    DateTime at;
                    return TryParseAt(At, out at) ? "Once on " + at.ToString("d MMM yyyy 'at' HH:mm", CultureInfo.InvariantCulture) : "Once (pick a date and time)";
                default:
                    return "Not scheduled";
            }
        }

        /// <summary>
        /// What to do with a run that is due: run it, wait (Macro Kit is busy, try again on the next check) or skip it. A run more
        /// than <paramref name="grace"/> late is skipped even when Macro Kit is free, so a macro due at 09:00 never types into
        /// whatever window is in front when the PC wakes up at 17:00.
        /// </summary>
        public static ScheduleAction Decide(DateTime now, DateTime due, bool busy, TimeSpan grace)
        {
            if (now < due) return ScheduleAction.Wait;
            if (now - due > grace) return ScheduleAction.Skip;
            return busy ? ScheduleAction.Wait : ScheduleAction.Run;
        }

        static readonly string[] DayNames = { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };

        public static string DaysText(int days)
        {
            days &= EveryDay;
            if (days == EveryDay) return "Every day";
            if (days == 62) return "Weekdays";
            if (days == 65) return "Weekends";
            if (days == 0) return "No days";
            var names = new List<string>();
            for (int i = 0; i < 7; i++) if ((days & (1 << i)) != 0) names.Add(DayNames[i]);
            return string.Join(", ", names);
        }
    }

    /// <summary>
    /// Outcome of a macro run or a recording playback. Lives in Core (not in the Macros module) because
    /// both the macro runner and the recording player return it.
    /// </summary>
    public sealed class RunResult
    {
        public bool Completed;
        public bool Cancelled;
        public string Error;
        public int PassesDone;
    }

    public sealed class MacroDef
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Script { get; set; }
        public string Plain { get; set; }                 // the plain-language text last typed; used while it still translates to Script
        public RepeatMode Repeat { get; set; }
        public int RepeatTimes { get; set; }
        public int RepeatDelayMs { get; set; }
        public int KeyDelayMs { get; set; }               // pause after every command that sends input
        public bool NewLineIsEnter { get; set; }          // Super Macro default; off = line breaks are ignored
        public bool PasteText { get; set; }               // longer text goes in with one paste (Ctrl+V) instead of key by key
        public TargetKind Target { get; set; }
        public WindowMatch TargetWindow { get; set; }
        public WindowMatch AltTabPartner { get; set; }    // empty = normal Windows Alt+Tab
        public bool StopIfFocusLeaves { get; set; }       // applies when Target = SpecificWindow
        public string Hotkey { get; set; }                // "" = none
        public bool ShowOnDeck { get; set; }
        public string DeckColor { get; set; }             // "" = none, or Blue, Green, Orange, Red, Purple: a stripe on its Deck button
        public string DeckIcon { get; set; }              // "" = none, or a short emoji or symbol shown before the name on the Deck
        public MacroSchedule Schedule { get; set; }      // Pro; Off by default
        public bool Enabled { get; set; }                 // off = its hotkey and schedule do nothing (it still runs from its button, the Deck or another macro)

        public MacroDef()
        {
            Id = Guid.NewGuid().ToString("N");
            Name = "New macro";
            Script = "";
            Plain = "";
            Repeat = RepeatMode.Once;
            RepeatTimes = 5;
            RepeatDelayMs = 0;
            KeyDelayMs = 10;
            NewLineIsEnter = true;
            Target = TargetKind.PreviousWindow;
            TargetWindow = new WindowMatch();
            AltTabPartner = new WindowMatch();
            StopIfFocusLeaves = true;
            Hotkey = "";
            ShowOnDeck = true;
            DeckColor = "";
            DeckIcon = "";
            Schedule = new MacroSchedule();
            Enabled = true;
        }
    }

    public sealed class PhraseDef
    {
        public string Id { get; set; }
        public string Trigger { get; set; }
        public string Replacement { get; set; }
        public bool Enabled { get; set; }
        public bool MatchCase { get; set; }
        public ExpandWhen When { get; set; }
        public InsertMethod Method { get; set; }
        public string Group { get; set; }                 // "" = not in a group; the Phrases list shows phrases under their group

        public PhraseDef()
        {
            Id = Guid.NewGuid().ToString("N");
            Group = "";
            Trigger = "";
            Replacement = "";
            Enabled = true;
            MatchCase = false;
            When = ExpandWhen.Immediately;
            Method = InsertMethod.Type;
        }
    }

    public sealed class PlaybackSettings
    {
        public double Speed { get; set; }
        public RepeatMode Repeat { get; set; }
        public int RepeatTimes { get; set; }
        public int RepeatDelayMs { get; set; }
        /// <summary>Clicks follow the window they were made in: playback finds it, brings it forward and allows for where it moved.</summary>
        public bool FollowWindows { get; set; }

        public PlaybackSettings()
        {
            Speed = 1.0;
            Repeat = RepeatMode.Once;
            RepeatTimes = 2;
            RepeatDelayMs = 0;
            FollowWindows = true;
        }

        public PlaybackSettings Copy()
        {
            return new PlaybackSettings { Speed = Speed, Repeat = Repeat, RepeatTimes = RepeatTimes, RepeatDelayMs = RepeatDelayMs, FollowWindows = FollowWindows };
        }
    }

    /// <summary>One recording's own hotkey, Deck button and playback (kept in the settings, by recording id).</summary>
    public sealed class RecordingOptions
    {
        public string Id { get; set; }
        public string Hotkey { get; set; }
        public bool ShowOnDeck { get; set; }
        public PlaybackSettings Playback { get; set; }  // its speed and repeat

        public RecordingOptions()
        {
            Id = "";
            Hotkey = "";
            ShowOnDeck = false;
            this.Playback = new PlaybackSettings();
        }
    }

    public sealed class AppSettings
    {
        public int Schema { get; set; }
        public string RecordHotkey { get; set; }
        public string PlayHotkey { get; set; }
        public string StopHotkey { get; set; }
        public string DeckHotkey { get; set; }
        public bool EscStops { get; set; }                // a physical Esc stops playback and macro runs (never recording)
        public bool RecordMouseMoves { get; set; }
        public bool AutoSaveRecordings { get; set; }
        public PlaybackSettings Playback { get; set; }      // how a recording plays until it has its own (and what new ones start with)
        public List<RecordingOptions> RecordingSettings { get; set; }   // each recording's own hotkey, Deck button, speed and repeat
        public string SelectedRecordingId { get; set; }
        public bool ExpansionEnabled { get; set; }
        public List<string> ExcludedPrograms { get; set; }   // "game.exe"
        public bool DeckVisible { get; set; }
        public double DeckLeft { get; set; }
        public double DeckTop { get; set; }
        public int DeckColumns { get; set; }
        public bool DeckCompact { get; set; }              // the Deck shows smaller buttons in one row
        public bool ExamplesAdded { get; set; }            // the example phrases and macros were added once (new installs start with them)
        public bool ProSamplesAdded { get; set; }          // 1.13.2: the Pro samples were added once (to a setup that already had the others)
        // Where the status popup was dragged to (its outer edges, physical pixels); NaN = bottom-right of the screen being worked on.
        public double PillLeft { get; set; }
        public double PillTop { get; set; }
        public double PillRight { get; set; }
        public double PillBottom { get; set; }
        // 1.13.2: the corner of the dragged place that stays put as the popup's size changes ("TopLeft", "TopRight", "BottomLeft",
        // "BottomRight"); "" = the corner nearest the screen's edges where it was dropped.
        public string PillAnchor { get; set; }
        // Where the recorder bar was dragged to (top-left, physical pixels); NaN = the top middle of the main window or screen.
        public double RecorderBarLeft { get; set; }
        public double RecorderBarTop { get; set; }
        public double WindowLeft { get; set; }
        public double WindowTop { get; set; }
        public double WindowWidth { get; set; }
        public double WindowHeight { get; set; }
        public int SelectedTab { get; set; }
        public string Theme { get; set; }                 // System | Light | Dark
        public bool CloseToTray { get; set; }
        public bool ShowWindowAfterRun { get; set; }
        public bool StartWithWindows { get; set; }        // the Run value is the truth; this mirrors it
        public List<string> OpenCommandGroups { get; set; } // the Macros tab's command groups that are open ("keys", "multi"...)
        public string MacroEditor { get; set; }           // "" = not chosen yet (asked once), "Text" = type it, "Tiles" = key tiles
        public bool ShowStreamDeckCode { get; set; }      // the Macros tab shows the Super Macro text for Stream Deck
        public bool ShowAllCommands { get; set; }         // the Macros tab shows the full command palette
        public bool ShowMacroOptions { get; set; }        // before 1.10.0: the Macros tab showed all four option cards (now unused, kept so older versions read the file)
        public string MacroOptionsSection { get; set; }   // the Macros tab option card that is open: repeat, window, start, schedule, or "" for none
        public string RecordKeyDelays { get; set; }       // Record keystrokes: "None", "Standard" (50 ms) or "Real" (the pauses as pressed)
        public bool TrayCloseNoticeShown { get; set; }    // the first close to the tray said where Macro Kit went (shown once)
        public bool WindowMaximized { get; set; }         // the main window was maximized when last used (the size above is the normal one)
        public bool HotkeysChosen { get; set; }           // false only on a brand-new setup, until the Recorder's "Pick your hotkeys" card is answered
        public double UiScale { get; set; }               // 1.15.0: Macro Kit's own size on top of Windows' scaling (1 = 100%, 0.8 to 2)

        public AppSettings()
        {
            Schema = 1;
            HotkeysChosen = true;   // a settings file from before 1.9.0 has no such field: its owner already has their keys
            RecordHotkey = "Ctrl+Shift+Alt+R";
            PlayHotkey = "Ctrl+Shift+Alt+P";
            StopHotkey = "Ctrl+Shift+Alt+S";
            DeckHotkey = "Ctrl+Shift+Alt+D";
            EscStops = true;
            RecordMouseMoves = true;
            AutoSaveRecordings = false;
            Playback = new PlaybackSettings();
            RecordingSettings = new List<RecordingOptions>();
            SelectedRecordingId = "";
            ExpansionEnabled = true;
            ExcludedPrograms = new List<string>();
            DeckVisible = false;
            DeckLeft = double.NaN;
            DeckTop = double.NaN;
            DeckColumns = 3;
            PillLeft = double.NaN;
            PillTop = double.NaN;
            PillRight = double.NaN;
            PillBottom = double.NaN;
            PillAnchor = "";
            RecorderBarLeft = double.NaN;
            RecorderBarTop = double.NaN;
            WindowLeft = double.NaN;
            WindowTop = double.NaN;
            WindowWidth = 1040;
            WindowHeight = 720;
            SelectedTab = 0;
            Theme = "System";
            CloseToTray = true;
            ShowWindowAfterRun = true;
            StartWithWindows = false;
            OpenCommandGroups = new List<string> { "keys", "multi" };
            MacroEditor = "";
            ShowStreamDeckCode = false;
            ShowAllCommands = false;
            ShowMacroOptions = false;
            RecordKeyDelays = "Standard";
            UiScale = 1.0;
        }
    }

    public enum RecKind { Move = 0, ButtonDown = 1, ButtonUp = 2, Wheel = 3, HWheel = 4, KeyDown = 5, KeyUp = 6, Window = 7 }

    /// <summary>
    /// One recorded input event. Move: A=x, B=y (physical virtual-desktop pixels).
    /// ButtonDown/ButtonUp: A=(int)MouseButton, B=0 (buttons carry no position: the recorder writes a Move to the click point first).
    /// Wheel/HWheel: A=delta. KeyDown/KeyUp: A=vk, B=scan | (extended ? 0x10000 : 0).
    /// Window (recording format 2): the clicks after it were made in Recording.Windows[A]; A=-1 means on the screen itself
    /// (the taskbar or the desktop), not in a window. B=0. Older versions skip it, so they play the clicks where they were.
    /// </summary>
    public struct RecEvent
    {
        public int T;
        public RecKind Kind;
        public int A;
        public int B;

        public RecEvent(int t, RecKind kind, int a, int b)
        {
            T = t;
            Kind = kind;
            A = a;
            B = b;
        }
    }

    /// <summary>A window a recording clicked in: its program and title, and where it was (physical pixels) when the click was made.</summary>
    public sealed class RecWindow
    {
        public string Program { get; set; }   // "EXCEL.EXE"
        public string Title { get; set; }     // "Book1 - Excel"
        public int Left { get; set; }
        public int Top { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }

        public RecWindow()
        {
            Program = "";
            Title = "";
        }

        /// <summary>“Book1 - Excel” (EXCEL.EXE), or just the program when the window has no title.</summary>
        public override string ToString()
        {
            string title = (Title ?? "").Trim(), program = (Program ?? "").Trim();
            if (title.Length == 0) return program.Length == 0 ? "the window" : program;
            return "“" + title + "”" + (program.Length == 0 ? "" : " (" + program + ")");
        }
    }

    public sealed class Recording
    {
        /// <summary>1 = events only; 2 = it also says which window each click was made in (Windows and RecKind.Window events).</summary>
        public int Schema { get; set; }
        /// <summary>The newest format this version writes and reads; Import refuses a file above it.</summary>
        public const int NewestSchema = 2;
        public string Id { get; set; }
        public string Name { get; set; }
        public string Created { get; set; }      // ISO 8601, local time with offset
        public int DurationMs { get; set; }
        public List<RecEvent> Events { get; set; }
        public List<RecWindow> Windows { get; set; }

        public Recording()
        {
            Schema = 1;
            Id = Guid.NewGuid().ToString("N");
            Name = "";
            Created = "";
            DurationMs = 0;
            Events = new List<RecEvent>();
            Windows = new List<RecWindow>();
        }

        /// <summary>True when the recording knows the windows its clicks were made in.</summary>
        public bool KnowsWindows { get { return Windows != null && Windows.Count > 0; } }

        /// <summary>Local time with offset, for example 2026-11-12T08:41:00-05:00.</summary>
        public static string NowIso()
        {
            return DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        }

        /// <summary>"Recording 2026-11-12 08:41".</summary>
        public static string DefaultName(DateTime when)
        {
            return "Recording " + when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// A recording's name as a Deck button reads it: the default "Recording 2026-11-12 08:41" becomes "Replay 11-12 08:41", so
        /// it cannot be taken for a button that records. A name the person chose is left alone.
        /// </summary>
        public static string DeckName(string name)
        {
            DateTime when;
            const string prefix = "Recording ";
            if (name == null || !name.StartsWith(prefix, StringComparison.Ordinal)) return name;
            if (!DateTime.TryParseExact(name.Substring(prefix.Length), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) return name;
            return "Replay " + when.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
    }

    public sealed class RecordingInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Created { get; set; }
        public int DurationMs { get; set; }
        public int EventCount { get; set; }

        public RecordingInfo()
        {
            Id = "";
            Name = "";
            Created = "";
        }
    }

    /// <summary>An app the person added to the Global Keybinds tab by hand, with the shortcuts they typed in (keybinds.json).</summary>
    public sealed class KeybindAppDef
    {
        public string Id { get; set; }
        public string Name { get; set; }
        /// <summary>Process name without .exe (such as obs64), so the tab can say whether the app is running; "" = unknown.</summary>
        public string Program { get; set; }
        public List<KeybindDef> Shortcuts { get; set; }

        public KeybindAppDef()
        {
            Id = Guid.NewGuid().ToString("N");
            Name = "";
            Program = "";
            Shortcuts = new List<KeybindDef>();
        }
    }

    public sealed class KeybindDef
    {
        /// <summary>Keys as text, such as Ctrl+Shift+M.</summary>
        public string Keys { get; set; }
        public string Action { get; set; }
        /// <summary>True when the shortcut only works while the app is the active window.</summary>
        public bool OnlyWhenActive { get; set; }

        public KeybindDef()
        {
            Keys = "";
            Action = "";
        }
    }
}

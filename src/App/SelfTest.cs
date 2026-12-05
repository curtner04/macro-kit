using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppShared;
using MacroKit.Core;
using MacroKit.Keybinds;
using Rec = MacroKit.Core.Recording;

namespace MacroKit.App
{
    /// <summary>
    /// --self-test-ui &lt;dir&gt;: builds every window with synthetic data, renders each to a PNG and checks the UI logic that can run
    /// without a person (palette insertion, parse preview, settings round trip, no-activate styles). It installs no hooks or hotkeys,
    /// sends no input, touches no clipboard and never changes focus. Results go to self-test.txt; the exit code is the number of failures.
    /// </summary>
    public static class SelfTest
    {
        static readonly List<string> report = new List<string>();
        static int failures;

        public static int Run(string folder)
        {
            Directory.CreateDirectory(folder);
            foreach (string old in Directory.GetFiles(folder, "*.png")) File.Delete(old);
            // Synthetic data always goes into a fresh folder of its own: the --data folder when given, otherwise the temp folder.
            // Nothing is ever deleted, and the real data folder is never used.
            string parent = HasDataOverride() ? Paths.DataRoot : Path.Combine(Path.GetTempPath(), "MacroKit-selftest");
            string data = Path.Combine(parent, "run-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(data);
            Paths.Override(data);

            try { RunChecks(folder, data); }
            catch (Exception ex) { Fail("self test", ex.ToString()); }
            File.WriteAllLines(Path.Combine(folder, "self-test.txt"), report.Concat(new[] { failures == 0 ? "All checks passed." : failures + " check(s) failed." }), new UTF8Encoding(false));
            return failures;
        }

        static bool HasDataOverride()
        {
            string[] args = Environment.GetCommandLineArgs();
            return Array.IndexOf(args, "--data") >= 0;
        }

        static void Pass(string name) { report.Add("PASS " + name); }
        static void Fail(string name, string why) { failures++; report.Add("FAIL " + name + ": " + why); }

        static void Check(string name, Func<bool> test)
        {
            try { if (test()) Pass(name); else Fail(name, "the check returned false"); }
            catch (Exception ex) { Fail(name, ex.Message); }
        }

        static void Step(string name, Action action)
        {
            try { action(); Pass(name); }
            catch (Exception ex) { Fail(name, ex.ToString()); }
        }

        // ------------------------------------------------------------------ synthetic data

        static void SeedData(Storage storage)
        {
            storage.SavePhrases(new List<PhraseDef>
            {
                new PhraseDef { Trigger = "/shrug", Replacement = "¯\\_(ツ)_/¯" },
                new PhraseDef { Trigger = "/sig", Replacement = "Best regards,\nSam\nSent from my desk", When = ExpandWhen.AfterDelimiter },
                new PhraseDef { Trigger = ";addr", Replacement = "1 Example Street, Springfield", Method = InsertMethod.Paste },
                new PhraseDef { Trigger = "/ty", Replacement = "Thank you so much for your help!", Enabled = false },
                new PhraseDef { Trigger = "BTW", Replacement = "by the way", MatchCase = true, When = ExpandWhen.AfterDelimiter }
            });

            MacroDef copy = Storage.SeedMacros()[0];
            copy.Repeat = RepeatMode.Times;
            copy.RepeatTimes = 25;
            copy.Target = TargetKind.SpecificWindow;
            copy.TargetWindow = new WindowMatch { ProcessName = "EXCEL.EXE", TitleContains = "Book1" };
            copy.AltTabPartner = new WindowMatch { ProcessName = "Chrome.exe", TitleContains = "Orders" };
            copy.Hotkey = "Ctrl+Alt+1";
            copy.DeckColor = "Blue";
            copy.DeckIcon = "📋";
            var broken = new MacroDef { Name = "Broken example", Script = "{{CTRL}{C}}{{PAUSE:fifty}}{{ALT}{TAB}}{{FOO}}\n{{INPUT}}", ShowOnDeck = true };
            var paste = new MacroDef { Name = "Paste ten times", Script = "{{KEYPRESS:DOWN:10:100}}{{CTRL}{V}}", Repeat = RepeatMode.Continuous, Hotkey = "Ctrl+Alt+2" };
            var note = new MacroDef { Name = "Sign the form", Script = "{{//}} fills the last page\nSam Example{{TAB}}{{MLEFTDBLCLICK}}", ShowOnDeck = true };
            storage.SaveMacros(new List<MacroDef> { copy, broken, paste, note });

            var login = new Rec { Name = "Login steps", Created = "2026-11-11T16:20:00-05:00", DurationMs = 8400 };
            for (int i = 0; i < 40; i++) login.Events.Add(new RecEvent(i * 210, RecKind.Move, 100 + i * 8, 200 + i * 3));
            storage.SaveRecording(login);
            var rows = new Rec { Name = "Copy table rows", Created = "2026-11-12T08:05:00-05:00", DurationMs = 31200 };
            for (int i = 0; i < 90; i++) rows.Events.Add(new RecEvent(i * 340, i % 3 == 0 ? RecKind.KeyDown : RecKind.Move, i % 3 == 0 ? 67 : 300 + i, 400));
            storage.SaveRecording(rows);

            AppSettings settings = storage.LoadSettings();
            settings.SelectedRecordingId = login.Id;
            settings.ExamplesAdded = true;
            settings.ProSamplesAdded = true;
            settings.DeckVisible = true;
            settings.ExcludedPrograms = new List<string> { "game.exe", "obs64.exe" };
            settings.Playback.Speed = 2;
            settings.Playback.Repeat = RepeatMode.Times;
            settings.Playback.RepeatTimes = 3;
            storage.SaveSettings(settings);
        }

        // ------------------------------------------------------------------ the run

        static void RunChecks(string folder, string data)
        {
            var storage = new Storage(data);
            SeedData(storage);
            storage = new Storage(data);

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var controller = new AppController(app.Dispatcher, storage, false);
            Theme.Initialize(app, "Light");
            var shell = new AppShell(controller, false);
            MainWindow main = shell.Main;
            UseKeybindFixtures(main.Keybinds, controller);
            controller.Pending = new Rec { Name = "Recording 2026-11-12 09:30", Created = "2026-11-12T09:30:00-05:00", DurationMs = 5600 };
            for (int i = 0; i < 120; i++)
            {
                // Mostly moves, with a few clicks and key presses, so the Trim strip has something to show.
                RecKind kind = i % 30 == 5 ? RecKind.ButtonDown : i % 30 == 6 ? RecKind.ButtonUp : i % 20 == 12 ? RecKind.KeyDown : i % 20 == 13 ? RecKind.KeyUp : RecKind.Move;
                int a = kind == RecKind.Move ? 50 + i : kind == RecKind.KeyDown || kind == RecKind.KeyUp ? 'A' : 0;
                controller.Pending.Events.Add(new RecEvent(i * 40, kind, a, kind == RecKind.Move ? 80 : 0));
            }
            controller.Pending.DurationMs = 4760;
            controller.SelectRecording(controller.Pending.Id);
            controller.RefreshRecordings();

            Prepare(main, 1040, 720);
            main.Show();
            Settle(main);

            // ---- logic checks, headless
            string firstScript = controller.Macros[0].Script, firstPlain = controller.Macros[0].Plain;
            RunLogicChecks(controller, shell, main, data);
            // The pictures show the seeded macros, so a check that edits one must use its own.
            Check("the logic checks leave the seeded first macro as it was", () => controller.Macros[0].Script == firstScript && controller.Macros[0].Plain == firstPlain);

            // ---- pictures
            foreach (string theme in new[] { "Light", "Dark" })
            {
                string suffix = theme.ToLowerInvariant();
                Theme.Apply(theme);
                Settle(main);
                PhrasesTab.PhraseExpressRunning = () => theme == "Light";
                main.Phrases.RefreshWarning();
                string[] tabs = { "recorder", "phrases", "macros", "settings", "keybinds" };
                for (int i = 0; i < tabs.Length; i++)
                {
                    int tab = i;
                    if (tab == 4) main.Keybinds.SetSearch("");
                    Step("render " + tabs[i] + " (" + suffix + ")", () =>
                    {
                        if (tab == 2) main.Macros.SelectMacro(0);
                        main.SelectTab(tab);
                        Settle(main);
                        Capture(main, Path.Combine(folder, (tab + 1) + "-" + tabs[tab] + "-" + suffix + ".png"));
                    });
                    if (theme == "Light") AuditPage(main, "the " + tabs[tab] + " tab");
                }
                PhrasesTab.PhraseExpressRunning = () => false;
                Step("render macros with errors (" + suffix + ")", () =>
                {
                    main.SelectTab(2);
                    main.Macros.SelectMacro(1);
                    Settle(main);
                    Capture(main, Path.Combine(folder, "3-macros-errors-" + suffix + ".png"));
                });
                Step("render macros, whole editor (" + suffix + ")", () =>
                {
                    main.Macros.SelectMacro(0);
                    main.Macros.ToggleStreamDeck(true);
                    main.Macros.ToggleOptions(true);
                    main.Height = 2100;
                    Settle(main);
                    Capture(main, Path.Combine(folder, "3-macros-full-" + suffix + ".png"));
                    if (theme == "Light")
                        foreach (string section in MacrosTab.OptionSections)
                        {
                            main.Macros.ToggleOptions(true, section);
                            Settle(main);
                            AuditPage(main, "the macro editor with the code and the " + section + " card");
                        }
                    main.Macros.ToggleStreamDeck(false);
                    main.Macros.ToggleOptions(false);
                    main.Height = 720;
                    Settle(main);
                });
                Step("render macros as key tiles (" + suffix + ")", () =>
                {
                    controller.Settings.MacroEditor = EditorKinds.Tiles;
                    controller.MarkDirty(SaveParts.Settings);
                    main.Macros.SelectMacro(0);
                    Settle(main);
                    Capture(main, Path.Combine(folder, "3-macros-tiles-" + suffix + ".png"));
                    main.Macros.TileEditor.SelectTile(0);
                    Settle(main);
                    Capture(main, Path.Combine(folder, "3-macros-tiles-edit-" + suffix + ".png"));
                    main.Macros.SelectMacro(1);
                    Settle(main);
                    Capture(main, Path.Combine(folder, "3-macros-tiles-errors-" + suffix + ".png"));
                    controller.Settings.MacroEditor = EditorKinds.Text;
                    controller.MarkDirty(SaveParts.Settings);
                    main.Macros.SelectMacro(0);
                    Settle(main);
                });
                Step("render the key recorder (" + suffix + ")", () =>
                {
                    var rec = new KeyRecorderWindow(null);
                    Prepare(rec, 560, 360);
                    rec.SizeToContent = SizeToContent.Height;
                    rec.Show();
                    Settle(rec);
                    rec.Press(System.Windows.Input.Key.LeftCtrl, System.Windows.Input.Key.C);
                    rec.Press(System.Windows.Input.Key.LeftAlt, System.Windows.Input.Key.Tab);
                    rec.Press(System.Windows.Input.Key.LeftCtrl, System.Windows.Input.Key.V);
                    rec.Press(System.Windows.Input.Key.Enter);
                    Settle(rec);
                    Capture(rec, Path.Combine(folder, "7-key-recorder-" + suffix + ".png"));
                    if (suffix == "light") AuditPage(rec, "the key recorder");
                    rec.Close();
                });
                Step("render macros, every command group (" + suffix + ")", () =>
                {
                    main.Macros.SelectMacro(0);
                    string before = main.Macros.ScriptText;
                    main.Macros.SetScript("{{RUN:notepad}}{{WAITWINDOW:Notepad}}{{LOOP:3}}{{CTRL}{C}}{{SWITCH}}{{VOLUME:20}}{{OR}}{{VOLUME:80}}{{ENDSWITCH}}{{ENDLOOP}}{{MACRO:No such macro}}");
                    main.Macros.OpenAllCommandGroups();
                    main.Height = 2300;
                    Settle(main);
                    Capture(main, Path.Combine(folder, "3-macros-commands-" + suffix + ".png"));
                    main.Macros.SearchCommands("");
                    main.Macros.SetScript(before);
                    main.Height = 720;
                    Settle(main);
                });
                // The app screenshot in the Macro Kit Pro promo picture (C:\dev\Macro Kit License Tools\marketing): Pro on, so
                // no Upgrade button, and a made-up macro that uses a loop, a condition and a picture step. Twice the size, dark only.
                if (suffix == "dark") Step("render the promo screenshot", () =>
                {
                    LicenseInfo license = Edition.License;
                    Edition.Set(new LicenseInfo { Serial = 1, Issued = new DateTime(2026, 11, 17), Name = "Sample" });
                    main.Macros.SelectMacro(0);
                    string before = main.Macros.ScriptText;
                    try
                    {
                        main.Macros.SetScript("{{LOOP:50}}{{IF:$clip~http}}{{CTRL}{V}}{{ENTER}}{{ELSE}}{{CLICKIMAGE:Next button}}{{ENDIF}}{{DOWN}}{{PAUSE:80}}{{ENDLOOP}}");
                        main.Macros.ToggleAllCommands(false);
                        main.Macros.ToggleOptions(false);
                        Settle(main);
                        Capture(main, Path.Combine(folder, "9-promo-macros-dark.png"), null, 2);
                    }
                    finally { main.Macros.SetScript(before); Edition.Set(license); Settle(main); }
                });
                Step("render the how-to pictures (" + suffix + ")", () => RenderHowToPictures(main, Path.Combine(folder, "how-to"), suffix));
                Step("render macros at the minimum size (" + suffix + ")", () =>
                {
                    main.Width = MainWindow.MinimumWidth;
                    main.Height = MainWindow.MinimumHeight;
                    main.Macros.SelectMacro(0);
                    Settle(main);
                    Capture(main, Path.Combine(folder, "3-macros-min-" + suffix + ".png"));
                    main.SelectTab(0);
                    Settle(main);
                    Capture(main, Path.Combine(folder, "1-recorder-min-" + suffix + ".png"));
                    main.Width = 1040;
                    main.Height = 720;
                    Settle(main);
                });

                Step("render keybinds checking keys (" + suffix + ")", () =>
                {
                    main.SelectTab(4);
                    main.Keybinds.SetSearch("ctrl+shift+c");
                    Settle(main);
                    Capture(main, Path.Combine(folder, "5-keybinds-check-" + suffix + ".png"));
                    main.Keybinds.SetSearch("");
                    main.Width = MainWindow.MinimumWidth;
                    main.Height = MainWindow.MinimumHeight;
                    Settle(main);
                    Capture(main, Path.Combine(folder, "5-keybinds-min-" + suffix + ".png"));
                    main.Width = 1040;
                    main.Height = 720;
                    Settle(main);
                });
                Step("render deck (" + suffix + ")", () => { RenderFloating(shell.Deck, Path.Combine(folder, "5-deck-" + suffix + ".png")); if (suffix == "light") AuditPage(shell.Deck, "the Deck"); });
                RenderPills(shell, controller, folder, suffix);
                Step("render the add-an-app editor (" + suffix + ")", () =>
                {
                    KeybindAppDef chat = controller.KeybindApps.First(a => a.Name == "Chat App");
                    var editor = new KeybindAppEditor(chat, main.Keybinds.TakenNames(chat));
                    editor.AddRow("ctrl-banana", "Something", false);
                    var host = new Window { Content = editor.Root };
                    Theme.Style(host);
                    Prepare(host, 780, 600);
                    host.Show();
                    Settle(host);
                    Capture(host, Path.Combine(folder, "5-keybinds-editor-" + suffix + ".png"));
                    if (suffix == "light") AuditPage(host, "the shortcut editor");
                    host.Content = null;
                    host.Close();
                });
                Step("render changelog (" + suffix + ")", () =>
                {
                    var log = new ChangelogWindow(null);
                    Prepare(log, 640, 520);
                    log.MinWidth = 0; log.MinHeight = 0;
                    log.Show();
                    Settle(log);
                    Capture(log, Path.Combine(folder, "6-changelog-" + suffix + ".png"));
                    log.Close();
                });
            }

            Check("a saved recording is read from disk once and again after a rename", () =>
            {
                RecordingInfo info = controller.Recordings.FirstOrDefault(r => r.Name == "Copy table rows");
                if (info == null) return false;
                Rec first = controller.LoadRecording(info.Id), again = controller.LoadRecording(info.Id);
                controller.RenameRecording(info.Id, "Copy table rows (renamed)");
                Rec renamed = controller.LoadRecording(info.Id);
                controller.RenameRecording(info.Id, "Copy table rows");
                return first != null && ReferenceEquals(first, again) && renamed != null && !ReferenceEquals(first, renamed)
                    && renamed.Name == "Copy table rows (renamed)" && controller.LoadRecording(info.Id).Name == "Copy table rows";
            });

            Check("floating windows are no-activate tool windows", () =>
            {
                long deck = NativeUi.ExStyle(shell.Deck), pill = NativeUi.ExStyle(shell.Pill);
                const long need = NativeUi.WS_EX_NOACTIVATE | NativeUi.WS_EX_TOOLWINDOW;
                return (deck & need) == need && (pill & need) == need && (deck & NativeUi.WS_EX_APPWINDOW) == 0 && (pill & NativeUi.WS_EX_APPWINDOW) == 0
                    && !shell.Deck.ShowActivated && !shell.Pill.ShowActivated && shell.Deck.Topmost && shell.Pill.Topmost;
            });

            Check("the changelog window shows bold and code as formatting, not as markers", () =>
            {
                var log = new ChangelogWindow(null);
                var texts = new List<string>();
                var groups = new List<string>();
                Action<object> walk = null;
                walk = node =>
                {
                    var tb = node as System.Windows.Controls.TextBlock;
                    if (tb != null)
                    {
                        // The text as drawn: every run of the block, whether it was built from plain text or from formatted pieces.
                        string shown = string.Concat(tb.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));
                        texts.Add(shown);
                        if (tb.Tag as string == "Group") groups.Add(shown);
                    }
                    var d = node as DependencyObject;
                    if (d != null) foreach (object child in LogicalTreeHelper.GetChildren(d)) walk(child);
                };
                walk(log.Content);
                log.Close();
                // A line that is only bold (a group such as Recorder inside a version) is drawn as a group title.
                return texts.Count > 5 && !texts.Any(t => t.Contains("**") || t.Contains("`")) && groups.Contains("Recorder");
            });
            Check("a new phrase shows even while the phrase search hides everything, and each delete has its own undo", () =>
            {
                int n = controller.Phrases.Count;
                main.Phrases.ListSearch = "";
                main.Phrases.Select(0);
                PhraseDef a = controller.Phrases[0];
                main.Phrases.DeleteSelected();
                main.Phrases.Select(0);
                PhraseDef b = controller.Phrases[0];
                main.Phrases.DeleteSelected();
                bool twoGone = controller.Phrases.Count == n - 2;
                main.Phrases.Undo();
                bool secondBack = controller.Phrases.Count == n - 1 && ReferenceEquals(controller.Phrases[0], b);
                main.Phrases.Undo();
                bool bothBack = controller.Phrases.Count == n && ReferenceEquals(controller.Phrases[0], a) && ReferenceEquals(controller.Phrases[1], b);
                main.Phrases.ListSearch = "no such phrase qqq";
                main.Phrases.AddNew();
                bool shown = main.Phrases.ListSearch == "" && main.Phrases.SelectionShown && controller.Phrases.Count == n + 1;
                main.Phrases.DeleteSelected();
                if (!(twoGone && secondBack && bothBack && shown && controller.Phrases.Count == n))
                    throw new Exception(string.Join(",", twoGone, secondBack, bothBack, shown, controller.Phrases.Count == n));
                return true;
            });
            Check("Is it free? narrows the list to the keys, Clear lifts that, and a lone F key gets an answer", () =>
            {
                main.SelectTab(4);
                Settle(main);
                main.Keybinds.SetSearch("");
                int everything = main.Keybinds.ShownRows.Count;
                main.Keybinds.Check(new Hotkey(HotkeyModifiers.Ctrl | HotkeyModifiers.Shift | HotkeyModifiers.Alt, 0x4B), true);
                bool narrowed = main.Keybinds.ShownRows.Count == 0 && main.Keybinds.VerdictText.Length > 0;
                main.Keybinds.ClearCheck();
                bool cleared = main.Keybinds.ShownRows.Count > 0 && main.Keybinds.VerdictText.Length == 0;
                main.Keybinds.SetSearch("prtsc");
                main.Keybinds.ClearCheck();
                bool kept = main.Keybinds.ShownRows.Count > 0 && main.Keybinds.ShownRows.Count < everything;   // the person's own search survives Clear
                main.Keybinds.SetSearch("f9");
                Settle(main);
                bool fKey = main.Keybinds.VerdictText.Length > 0;
                main.Keybinds.SetSearch("");
                if (!(narrowed && cleared && kept && fKey)) throw new Exception(string.Join(",", narrowed, cleared, kept, fKey));
                return true;
            });

            Check("a short Immediately trigger warns about a longer one that starts with it, and the preview shows placeholders", () =>
            {
                var shortOne = new PhraseDef { Trigger = "/sig", Replacement = "a" };
                var longOne = new PhraseDef { Trigger = "/sig2", Replacement = "b" };
                var all = new List<PhraseDef> { shortOne, longOne };
                string forLong = PhrasesTab.OverlapNote(longOne, all), forShort = PhrasesTab.OverlapNote(shortOne, all);
                bool warns = forLong != null && forLong.Contains("first expand") && forShort != null && forShort.Contains("/sig2");
                shortOne.When = ExpandWhen.AfterDelimiter;
                bool quiet = PhrasesTab.OverlapNote(longOne, all) == null && PhrasesTab.OverlapNote(shortOne, all) == null;
                shortOne.When = ExpandWhen.Immediately;
                shortOne.Enabled = false;
                bool offQuiet = PhrasesTab.OverlapNote(longOne, all) == null;
                string preview = PhrasesTab.PreviewOf("Hi {fill:Name}, {clipboard}{cursor} on {date:yyyy}", new DateTime(2030, 5, 6));
                bool filled = preview != null && preview.Contains("{Name}") && preview.Contains("(clipboard)") && preview.Contains("|") && preview.Contains("2030");
                bool plain = PhrasesTab.PreviewOf("no placeholders", DateTime.Now) == null;
                var bt = new PhraseDef { Trigger = "bt", Replacement = "a" };
                var inside = new PhraseDef { Trigger = "/abtx", Replacement = "b" };
                bool middle = PhrasesTab.OverlapNote(inside, new List<PhraseDef> { bt, inside }) != null;
                var sig = new PhraseDef { Trigger = "sig", Replacement = "a" };
                var slashSig = new PhraseDef { Trigger = "/sig", Replacement = "b", When = ExpandWhen.AfterDelimiter };
                bool atEnd = PhrasesTab.OverlapNote(slashSig, new List<PhraseDef> { sig, slashSig }) != null;
                slashSig.When = ExpandWhen.Immediately;
                bool longerWins = PhrasesTab.OverlapNote(slashSig, new List<PhraseDef> { sig, slashSig }) == null;
                if (!(warns && quiet && offQuiet && filled && plain && middle && atEnd && longerWins)) throw new Exception(string.Join(",", warns, quiet, offQuiet, filled, plain, middle, atEnd, longerWins) + " " + preview);
                return true;
            });
            Check("the recording list searches and duplicates, and the next button to press is blue", () =>
            {
                string before = controller.Settings.SelectedRecordingId;
                var one = new Rec { Name = "Zed alpha" };
                var two = new Rec { Name = "Zed beta" };
                controller.Storage.SaveRecording(one);
                controller.Storage.SaveRecording(two);
                controller.RefreshRecordings();
                bool ok = false;
                string detail = "";
                try
                {
                    main.Recorder.ListSearch = "beta";
                    bool searched = main.Recorder.ShownRecordings.SequenceEqual(new[] { "Zed beta" });
                    main.Recorder.ListSearch = "";
                    controller.SelectRecording(one.Id);
                    controller.RefreshRecordings();
                    bool play = main.Recorder.PrimaryButtons == "Play";
                    int count = controller.Recordings.Count;
                    controller.EditPlayback(one.Id, p => p.Speed = 2);
                    main.Recorder.DuplicateSelected();
                    RecordingInfo copy = controller.Recordings.FirstOrDefault(r => r.Name == "Zed alpha copy");
                    bool duplicated = copy != null && controller.Recordings.Count == count + 1 && controller.Settings.SelectedRecordingId == copy.Id
                        && controller.PlaybackFor(copy.Id).Speed == 2 && string.IsNullOrEmpty(controller.OptionsFor(copy.Id).Hotkey) && !controller.OptionsFor(copy.Id).ShowOnDeck;
                    if (copy != null) controller.DeleteRecording(copy.Id);
                    var taken = new Rec { Name = "Zed gamma" };
                    main.Recorder.ListSearch = "beta";
                    controller.Pending = taken;
                    controller.Settings.SelectedRecordingId = taken.Id;
                    controller.RefreshRecordings();
                    bool shown = main.Recorder.ListSearch == "" && controller.Settings.SelectedRecordingId == taken.Id && main.Recorder.PrimaryButtons.Contains("+Save");
                    ok = searched && play && duplicated && shown;
                    detail = string.Join(",", searched, play, duplicated, shown);
                }
                finally
                {
                    controller.Pending = null;
                    main.Recorder.ListSearch = "";
                    controller.DeleteRecording(one.Id);
                    controller.DeleteRecording(two.Id);
                    controller.SelectRecording(before);
                    controller.RefreshRecordings();
                }
                if (!ok) throw new Exception(detail);
                return true;
            });
            Check("Delete takes a recording away without asking, and Undo delete puts it back with its hotkey", () =>
            {
                string before = controller.Settings.SelectedRecordingId;
                var doomed = new Rec { Name = "Zed undo" };
                controller.Storage.SaveRecording(doomed);
                controller.RefreshRecordings();
                string detail = "";
                try
                {
                    controller.SetRecordingHotkey(doomed.Id, "Ctrl+Alt+F9");
                    controller.SelectRecording(doomed.Id);
                    controller.RefreshRecordings();
                    bool undoShown = main.Recorder.DeleteSelected();
                    bool gone = controller.Recordings.All(r => r.Id != doomed.Id) && controller.OptionsFor(doomed.Id) == null;
                    bool listed = main.Recorder.ListButtons.Contains("Undo delete");
                    main.Recorder.UndoLastDelete();
                    RecordingOptions back = controller.OptionsFor(doomed.Id);
                    bool restored = controller.Recordings.Any(r => r.Id == doomed.Id) && back != null && back.Hotkey == "Ctrl+Alt+F9"
                        && controller.Settings.SelectedRecordingId == doomed.Id && !main.Recorder.ListButtons.Contains("Undo delete");
                    detail = string.Join(",", undoShown, gone, listed, restored);
                    if (undoShown && gone && listed && restored) return true;
                }
                finally
                {
                    controller.DeleteRecording(doomed.Id);
                    controller.SelectRecording(before);
                    controller.RefreshRecordings();
                }
                throw new Exception(detail);
            });
            Check("the Trim card cuts the start and end, shortens pauses, and Undo puts the recording back", () =>
            {
                string before = controller.Settings.SelectedRecordingId;
                var rec = new Rec { Name = "Zed trim", DurationMs = 10000 };
                rec.Events.AddRange(new[]
                {
                    new RecEvent(1000, RecKind.KeyDown, 'A', 0), new RecEvent(1050, RecKind.KeyUp, 'A', 0),
                    new RecEvent(6000, RecKind.KeyDown, 'B', 0), new RecEvent(6050, RecKind.KeyUp, 'B', 0),
                    new RecEvent(8000, RecKind.Move, 20, 20), new RecEvent(8000, RecKind.ButtonDown, 0, 0), new RecEvent(8020, RecKind.ButtonUp, 0, 0),
                });
                controller.Storage.SaveRecording(rec);
                controller.SelectRecording(rec.Id);
                controller.RefreshRecordings();
                var trim = main.Recorder.Trim;
                string detail = "";
                try
                {
                    trim.Load();
                    bool shown = trim.Shown && trim.RangeStart == 0 && trim.RangeEnd == 10000 && trim.RangeText.StartsWith("All", StringComparison.Ordinal) && !trim.TrimEnabled;
                    trim.PressKeyOnStartHandleForTest(System.Windows.Input.Key.Right, true);
                    bool keys = trim.RangeStart == 1000 && trim.TrimEnabled;
                    trim.SetRangeForTest(500, 7000);
                    trim.TrimForTest();
                    Rec cut = controller.LoadRecording(rec.Id);
                    bool trimmed = cut.DurationMs == 6500 && cut.Events[0].T == 500 && trim.CanUndo && trim.RangeEnd == 6500;
                    bool pauses = trim.PauseText.StartsWith("1 pause", StringComparison.Ordinal);
                    trim.ShortenForTest();
                    bool shorter = controller.LoadRecording(rec.Id).DurationMs == 2050;
                    trim.UndoForTest();
                    bool undone1 = controller.LoadRecording(rec.Id).DurationMs == 6500;
                    trim.UndoForTest();
                    bool undone2 = controller.LoadRecording(rec.Id).DurationMs == 10000 && controller.LoadRecording(rec.Id).Events.Count == 7 && !trim.CanUndo;
                    bool follow = main.Recorder.FollowWindowsShown && controller.PlaybackFor(rec.Id).FollowWindows;
                    detail = string.Join(",", shown, keys, trimmed, pauses, shorter, undone1, undone2, follow) + " " + trim.RangeText + " / " + trim.PauseText;
                    if (shown && keys && trimmed && pauses && shorter && undone1 && undone2 && follow) return true;
                }
                finally
                {
                    controller.DeleteRecording(rec.Id);
                    controller.SelectRecording(before);
                    controller.RefreshRecordings();
                }
                throw new Exception(detail);
            });
            Check("the recording list's buttons fit on one line at the smallest window, with the rest behind ⋯", () =>
            {
                var probe = new Rec { Name = "Zed row" };
                controller.Storage.SaveRecording(probe);
                controller.SelectRecording(probe.Id);
                controller.RefreshRecordings();
                try
                {
                    main.SelectTab(0);
                    main.Width = MainWindow.MinimumWidth;
                    main.Height = MainWindow.MinimumHeight;
                    Settle(main);
                    List<string> names = main.Recorder.ListButtons;
                    var row = (System.Windows.Controls.Panel)main.Recorder.ListButtonRow;
                    var tops = row.Children.OfType<FrameworkElement>().Where(b => b.Visibility == Visibility.Visible)
                        .Select(b => Math.Round(b.TranslatePoint(new Point(0, 0), row).Y)).Distinct().ToList();
                    if (!names.Contains("More") || names.Contains("Duplicate") || names.Contains("Export file…") || tops.Count != 1)
                        throw new Exception(string.Join("|", names) + " rows=" + tops.Count);
                    return true;
                }
                finally
                {
                    main.Width = 1040;
                    main.Height = 720;
                    Settle(main);
                    controller.DeleteRecording(probe.Id);
                    controller.RefreshRecordings();
                }
            });
            Check("Ctrl+number and Ctrl+Tab switch tabs, and Ctrl+F is taken on a page with a search", () =>
            {
                var C = System.Windows.Input.ModifierKeys.Control;
                var CS = System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift;
                try
                {
                    bool two = main.Shortcut(System.Windows.Input.Key.D2, C) && main.CurrentPage == 1;
                    bool next = main.Shortcut(System.Windows.Input.Key.Tab, C) && main.CurrentPage == 2;
                    bool back = main.Shortcut(System.Windows.Input.Key.Tab, CS) && main.CurrentPage == 1;
                    bool find = main.Shortcut(System.Windows.Input.Key.F, C);
                    bool one = main.Shortcut(System.Windows.Input.Key.D1, C) && main.CurrentPage == 0;
                    bool plain = !main.Shortcut(System.Windows.Input.Key.F, System.Windows.Input.ModifierKeys.None);   // typing an f is left alone
                    if (!(two && next && back && find && one && plain)) throw new Exception(string.Join(",", two, next, back, find, one, plain));
                    return true;
                }
                finally { main.SelectTab(0); }
            });
            Check("the first-run hotkey card sets all four hotkeys and goes away; an older settings file never shows it", () =>
            {
                string[] was = { controller.Settings.RecordHotkey, controller.Settings.PlayHotkey, controller.Settings.StopHotkey, controller.Settings.DeckHotkey };
                bool wasChosen = controller.Settings.HotkeysChosen;
                try
                {
                    bool shownMatches = main.Recorder.HotkeyCardShown == !wasChosen;
                    bool oldFile = new AppSettings().HotkeysChosen;
                    main.Recorder.ChooseHotkeyPreset(1);
                    bool set = controller.Settings.RecordHotkey == "F13" && controller.Settings.PlayHotkey == "F14" && controller.Settings.StopHotkey == "F15"
                        && controller.Settings.DeckHotkey == "F16" && controller.Settings.HotkeysChosen && !main.Recorder.HotkeyCardShown;
                    bool valid = RecorderTab.HotkeyPresets.All(p => p.All(k => { Hotkey h; return Hotkey.TryParse(k, out h) && h.IsValidGlobal && h.ToString() == k; }));
                    if (!(shownMatches && oldFile && set && valid)) throw new Exception(string.Join(",", shownMatches, oldFile, set, valid));
                    return true;
                }
                finally
                {
                    controller.Settings.RecordHotkey = was[0];
                    controller.Settings.PlayHotkey = was[1];
                    controller.Settings.StopHotkey = was[2];
                    controller.Settings.DeckHotkey = was[3];
                    controller.Settings.HotkeysChosen = wasChosen;
                    controller.MarkDirty(SaveParts.Settings);
                }
            });
            Check("About shows the whole data folder path, wrapped rather than cut off", () =>
            {
                string root = controller.Storage.DataRoot ?? "";
                string shown = main.Settings.DataPathShown;
                string tail = root.Length > 20 ? root.Substring(root.Length - 20) : root;
                if (shown.Length == 0 || !shown.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) throw new Exception(shown);
                return true;
            });

            Step("the status popup goes where it was dragged and back to the corner on reset", () =>
            {
                RunPill pill = shell.Pill;
                System.Drawing.Rectangle work = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(main).EnsureHandle()).WorkingArea;
                pill.ShowForMoving(main);
                Settle(pill);
                Rect r;
                if (!pill.IsShownForMoving || !NativeUi.TryGetRect(pill, out r)) throw new Exception("the popup did not show for moving");
                if (Math.Abs(r.Right - (work.Right - 18)) > 1 || Math.Abs(r.Bottom - (work.Bottom - 18)) > 1) throw new Exception("default place " + r + " in " + work);
                double w = r.Width, h = r.Height;
                // Dropped near the top-left: the top-left corner stays put.
                controller.Settings.PillLeft = work.Left + 40; controller.Settings.PillTop = work.Top + 30; controller.Settings.PillRight = work.Left + 40 + w + 60; controller.Settings.PillBottom = work.Top + 30 + h;
                pill.ShowForMoving(main);
                Settle(pill);
                NativeUi.TryGetRect(pill, out r);
                if (Math.Abs(r.Left - (work.Left + 40)) > 1 || Math.Abs(r.Top - (work.Top + 30)) > 1) throw new Exception("top-left place gave " + r);
                // Dropped near the bottom-right and narrower than now: the right and bottom edges stay put, so it grows to the left.
                controller.Settings.PillLeft = work.Right - 300; controller.Settings.PillTop = work.Bottom - 120; controller.Settings.PillRight = work.Right - 100; controller.Settings.PillBottom = work.Bottom - 80;
                pill.ShowForMoving(main);
                Settle(pill);
                NativeUi.TryGetRect(pill, out r);
                if (Math.Abs(r.Right - (work.Right - 100)) > 1 || Math.Abs(r.Bottom - (work.Bottom - 80)) > 1) throw new Exception("bottom-right place gave " + r);
                // Saved hanging past the screen edge (its middle still on this screen): it is kept fully on this screen.
                controller.Settings.PillLeft = work.Right - 200; controller.Settings.PillTop = work.Top + 10; controller.Settings.PillRight = work.Right + 100; controller.Settings.PillBottom = work.Top + 10 + h;
                pill.ShowForMoving(main);
                Settle(pill);
                NativeUi.TryGetRect(pill, out r);
                if (r.Right > work.Right + 1 || r.Left < work.Left - 1) throw new Exception("off-screen place gave " + r);
                // 1.13.2: a chosen fixed corner wins over the nearest one, and the popup never leaves the screen.
                var area = new Rect(0, 0, 1920, 1040);
                Point p1 = RunPill.PlaceIn(new Rect(1500, 900, 300, 60), new Size(400, 80), area, "");
                Point p2 = RunPill.PlaceIn(new Rect(1500, 900, 300, 60), new Size(400, 80), area, "TopLeft");
                Point p3 = RunPill.PlaceIn(new Rect(100, 50, 300, 60), new Size(400, 80), area, "BottomRight");
                Point p4 = RunPill.PlaceIn(new Rect(1700, 900, 200, 60), new Size(400, 80), area, "TopLeft");
                if (p1 != new Point(1400, 880) || p2 != new Point(1500, 900) || p3 != new Point(0, 30) || p4 != new Point(1520, 900))
                    throw new Exception("fixed corners gave " + p1 + " " + p2 + " " + p3 + " " + p4);
                // A longer message keeps the bottom-right corner where it was dropped (it grows up and to the left), in one move.
                controller.Settings.PillLeft = work.Right - 500; controller.Settings.PillTop = work.Bottom - 120; controller.Settings.PillRight = work.Right - 100; controller.Settings.PillBottom = work.Bottom - 60;
                pill.ShowForMoving(main);
                Settle(pill);
                Rect narrow;
                NativeUi.TryGetRect(pill, out narrow);
                pill.Render(new ActivityInfo(), "Could not find the window “Order sheet - Excel”. The macro stopped at step 4 of 12, before it typed anything. "
                    + "Open the order sheet, click the first row, and run it again.", true, "Stopped");
                NativeUi.TryGetRect(pill, out r);
                if (Math.Abs(r.Right - (work.Right - 100)) > 1 || Math.Abs(r.Bottom - (work.Bottom - 60)) > 1 || r.Height <= narrow.Height)
                    throw new Exception("a longer message gave " + r + " (was " + narrow + ")");
                Settle(pill);
                NativeUi.TryGetRect(pill, out r);
                if (Math.Abs(r.Right - (work.Right - 100)) > 1 || Math.Abs(r.Bottom - (work.Bottom - 60)) > 1) throw new Exception("after layout the longer message moved to " + r);
                // Fixed corner top left: the same message now grows to the right from the left edge.
                controller.Settings.PillAnchor = "TopLeft";
                pill.PlaceChanged();
                NativeUi.TryGetRect(pill, out r);
                // (Where the bigger popup would reach past the screen's right or bottom edge, it is kept on the screen instead.)
                double wantLeft = Math.Min(work.Right - 500, work.Right - r.Width), wantTop = Math.Min(work.Bottom - 120, work.Bottom - r.Height);
                if (Math.Abs(r.Left - wantLeft) > 1 || Math.Abs(r.Top - wantTop) > 1 || r.Right > work.Right + 1 || r.Bottom > work.Bottom + 1) throw new Exception("fixed corner top left gave " + r + " in " + work);
                // Fixed corner bottom right, dropped in the top-left of the screen: the bottom-right corner stays put there.
                controller.Settings.PillLeft = work.Left + 500; controller.Settings.PillTop = work.Top + 240; controller.Settings.PillRight = work.Left + 1000; controller.Settings.PillBottom = work.Top + 300;
                controller.Settings.PillAnchor = "BottomRight";
                pill.PlaceChanged();
                NativeUi.TryGetRect(pill, out r);
                if (Math.Abs(r.Right - (work.Left + 1000)) > 1 || Math.Abs(r.Bottom - (work.Top + 300)) > 1) throw new Exception("fixed corner bottom right gave " + r + " in " + work);
                controller.Settings.PillAnchor = "";
                pill.ShowForMoving(main);
                Settle(pill);
                controller.MarkDirty(SaveParts.Settings);
                if (!controller.Flush()) throw new Exception("saving failed: " + controller.LastStatus);
                AppSettings saved = new Storage(data).LoadSettings();
                if (saved.PillLeft != controller.Settings.PillLeft || saved.PillBottom != controller.Settings.PillBottom) throw new Exception("the popup place did not round-trip");
                pill.ResetPlace();
                Settle(pill);
                NativeUi.TryGetRect(pill, out r);
                if (!double.IsNaN(controller.Settings.PillLeft) || Math.Abs(r.Right - (work.Right - 18)) > 1 || Math.Abs(r.Bottom - (work.Bottom - 18)) > 1) throw new Exception("reset gave " + r);
                controller.Flush();
                if (!double.IsNaN(new Storage(data).LoadSettings().PillLeft)) throw new Exception("the reset place did not round-trip");
                pill.EndMoving();
                if (pill.IsVisible) throw new Exception("Done did not hide the popup");
            });
            Step("the status popup keeps its size and places while a macro's steps change", () =>
            {
                // 1.15.1: the name, status and step stay where they are, so the popup must not resize as the step text changes.
                RunPill pill = shell.Pill;
                pill.ShowForMoving(main);
                var steps = new[]
                {
                    new ActivityInfo { Kind = ActivityKind.Macro, Name = "Dec 2 cookies by tab", Pass = 1, TotalPasses = 1, StepIndex = 1, StepCount = 9, Message = "Press Ctrl+Tab" },
                    new ActivityInfo { Kind = ActivityKind.Macro, Name = "Dec 2 cookies by tab", Pass = 1, TotalPasses = 1, StepIndex = 8, StepCount = 9, Message = "Clear Tab Data: Wait 100 ms, then type a much longer line of text than fits" },
                    new ActivityInfo { Kind = ActivityKind.Macro, Name = "Dec 2 cookies by tab", Pass = 1, TotalPasses = 1, StepIndex = 9, StepCount = 9 },
                    new ActivityInfo { Kind = ActivityKind.Macro, Name = "A macro with a very long name that cannot fit on one line", Pass = 12, TotalPasses = 0, StepIndex = 10, StepCount = 12, Message = "Wait 1 s" },
                    // 1.15.3: a pause counts down on the step's line without changing the popup's size.
                    new ActivityInfo { Kind = ActivityKind.Macro, Name = "Dec 2 cookies by tab", Pass = 1, TotalPasses = 1, StepIndex = 4, StepCount = 9, Message = "Clear Tab Data: Wait 3600000 ms, a long step text that runs past the countdown", WaitEndsUtc = DateTime.UtcNow.AddHours(1) },
                    new ActivityInfo { Kind = ActivityKind.Macro, Name = "Dec 2 cookies by tab", Pass = 1, TotalPasses = 1, StepIndex = 5, StepCount = 9, Message = "Wait 5000 ms", WaitEndsUtc = DateTime.UtcNow.AddSeconds(5) }
                };
                Rect first = Rect.Empty, r;
                foreach (ActivityInfo a in steps)
                {
                    pill.Render(a, null, false);
                    Settle(pill);
                    if (!NativeUi.TryGetRect(pill, out r)) throw new Exception("the popup is not on screen");
                    if (first.IsEmpty) first = r;
                    else if (Math.Abs(r.X - first.X) > 1 || Math.Abs(r.Y - first.Y) > 1 || Math.Abs(r.Width - first.Width) > 1 || Math.Abs(r.Height - first.Height) > 1)
                        throw new Exception("step " + a.StepIndex + " moved the popup from " + first + " to " + r);
                }
                pill.EndMoving();
            });
            Step("the main window returns quietly after a run (minimized stays minimized)", () =>
            {
                main.Hide();
                main.RestoreQuietly(true, false);
                Settle(main);
                if (!main.IsVisible || main.WindowState != WindowState.Minimized) throw new Exception("minimized restore gave " + main.WindowState + ", visible " + main.IsVisible);
                main.WindowState = WindowState.Normal;
                main.Hide();
                main.RestoreQuietly(false, true);
                Settle(main);
                if (!main.IsVisible || main.WindowState != WindowState.Normal) throw new Exception("normal restore gave " + main.WindowState + ", visible " + main.IsVisible);
            });
            Step("a maximized main window returns maximized after a recording, without taking the focus", () =>
            {
                // WPF throws when a maximized window is shown with ShowActivated false (1.7.0 crashed here after a recording).
                var front = new Window { Width = 200, Height = 120, Left = 40, Top = 40, ShowInTaskbar = false, Title = "front" };
                front.Show();
                front.Activate();
                Settle(front);
                main.WindowState = WindowState.Maximized;
                Settle(main);
                main.Hide();
                Settle(main);
                front.Activate();
                Settle(front);
                main.RestoreQuietly(false, true);
                Settle(main);
                string got = main.WindowState + ", native maximized " + NativeUi.IsMaximized(main) + ", visible " + main.IsVisible + ", active " + main.IsActive + ", front active " + front.IsActive;
                bool ok = main.IsVisible && main.WindowState == WindowState.Maximized && NativeUi.IsMaximized(main) && !main.IsActive;
                main.Hide();
                main.Reveal(false);
                Settle(main);
                got += "; reveal: " + main.WindowState + ", native maximized " + NativeUi.IsMaximized(main) + ", visible " + main.IsVisible + ", active " + main.IsActive;
                ok = ok && main.IsVisible && main.WindowState == WindowState.Maximized && NativeUi.IsMaximized(main) && !main.IsActive;
                main.WindowState = WindowState.Normal;
                Settle(main);
                front.Close();
                if (!ok) throw new Exception(got);
            });
            Step("a damaged recording found after startup is reported in the status line", () =>
            {
                string bad = Path.Combine(data, "recordings", "0123456789abcdef0123456789abcdef.json");
                File.WriteAllText(bad, "{ damaged");
                controller.SetStatus("", false);
                controller.RefreshRecordings();   // the index no longer matches the folder, so it is rebuilt and the file is set aside
                Pump();
                string status = controller.LastStatus;
                bool reported = controller.LastStatusIsError && status.Contains("0123456789abcdef0123456789abcdef.json could not be read") && status.Contains("set aside");
                bool aside = !File.Exists(bad) && Directory.GetFiles(Path.Combine(data, "recordings"), "0123456789abcdef*.unreadable-*").Length == 1;
                controller.SetStatus("", false);
                controller.RefreshRecordings();
                Pump();
                bool once = controller.LastStatus == "";
                if (!(reported && aside && once)) throw new Exception(string.Join(",", reported, aside, once) + " " + status);
            });
            Check("Exit asks about changes to files that were in use at startup, and only then", () =>
                AppShell.BlockedChangesQuestion(new List<string>()) == null
                && AppShell.BlockedChangesQuestion(new[] { "phrases.json" }) == "Changes to phrases.json made this session can't be saved because the file was in use when Macro Kit started. Exit anyway?"
                && AppShell.BlockedChangesQuestion(new[] { "macros.json", "phrases.json", "settings.json" }).StartsWith("Changes to macros.json, phrases.json and settings.json made this session can't be saved because the files were"));
            Check("Restart asks about them too, in its own words", () =>
                AppShell.BlockedChangesQuestion(new[] { "phrases.json" }, "Restart").EndsWith(" in use when Macro Kit started. Restart anyway?")
                && AppShell.BlockedChangesQuestion(new[] { "phrases.json" }).EndsWith(" Exit anyway?")
                && AppShell.BlockedChangesQuestion(new List<string>(), "Restart") == null);
            Step("the startup storage warnings keep a hotkey error that was already showing", () =>
            {
                const string hotkeys = "Some hotkeys could not be set up (another program may use them). See Settings.";
                const string warning = "phrases.json is in use or can't be opened right now.";
                controller.SetStatus(hotkeys, true);
                controller.SetStatus(AppShell.StartupStatus(new[] { warning }, controller.LastStatus, controller.LastStatusIsError), true);
                bool both = main.StatusText.Contains(warning) && main.StatusText.Contains(hotkeys);
                bool plain = AppShell.StartupStatus(new[] { warning }, "Imported “Login steps”.", false) == warning;
                bool once = AppShell.StartupStatus(new[] { warning, hotkeys }, hotkeys, true) == warning + " " + hotkeys;
                controller.SetStatus("", false);
                if (!(both && plain && once)) throw new Exception(string.Join(",", both, plain, once) + " " + main.StatusText);
            });
            Step("the status line clears an ordinary message after a while and keeps an error", () =>
            {
                controller.SetStatus("Imported “Login steps”.", false);
                bool shown = main.StatusText == "Imported “Login steps”.";
                main.ExpireStatusForTest();
                bool cleared = main.StatusText == "" && controller.LastStatus == "Imported “Login steps”.";
                controller.SetStatus("Could not save your changes: the disk is full.", true);
                main.ExpireStatusForTest();
                bool kept = main.StatusText == "Could not save your changes: the disk is full.";
                controller.SetStatus("", false);
                if (!(shown && cleared && kept)) throw new Exception(string.Join(",", shown, cleared, kept));
            });
            Step("the popup says where Macro Kit went when the window closes to the tray", () =>
            {
                if (!shell.Pill.Flash("Still running", MainWindow.TrayCloseNotice, "Warn", 15)) throw new Exception("the notice was not shown while nothing ran");
                Settle(shell.Pill);
                bool shown = shell.Pill.IsVisible;
                shell.Pill.Hide();
                if (!shown) throw new Exception("the popup did not show");
                if (new AppSettings().TrayCloseNoticeShown) throw new Exception("a new setup should get the notice");
            });
            Step("leaving saves the last edits, window moves included, without waiting for the save timer", () =>
            {
                string other = Path.Combine(data, "leave-check");
                Directory.CreateDirectory(other);
                var quick = new AppController(app.Dispatcher, new Storage(other), false);
                int edited = 0;
                quick.Edited += parts => edited++;
                quick.Flush();
                quick.Settings.WindowLeft = 321;
                quick.MarkPlacementDirty();
                bool quiet = edited == 0;
                quick.Settings.DeckColumns = 5;
                quick.MarkDirty(SaveParts.Settings);
                quick.Dispose();
                AppSettings saved = new Storage(other).LoadSettings();
                if (!(quiet && saved.WindowLeft == 321 && saved.DeckColumns == 5)) throw new Exception(string.Join(",", quiet, saved.WindowLeft, saved.DeckColumns));
            });
            Step("starting while phrases.json is in use neither adds the examples nor marks them added", () =>
            {
                string other = Path.Combine(data, "locked-examples-check");
                Directory.CreateDirectory(other);
                var seed = new Storage(other);
                seed.SaveSettings(new AppSettings());
                seed.SavePhrases(new[] { new PhraseDef { Trigger = "/mine", Replacement = "kept" } });
                bool flagged;
                using (new FileStream(Path.Combine(other, "phrases.json"), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var quick = new AppController(app.Dispatcher, new Storage(other), false);
                    flagged = quick.Settings.ExamplesAdded;
                    quick.Dispose();
                }
                bool saved = new Storage(other).LoadSettings().ExamplesAdded;
                if (flagged || saved) throw new Exception(string.Join(",", flagged, saved));
            });
            Check("a window in the gap between two monitors is not on a screen", () =>
            {
                // Left monitor 0..1920 x 0..1080, right monitor 2000..3920 x 300..1380: the box around both holds a gap and a corner nobody sees.
                var monitors = new[] { new Rect(0, 0, 1920, 1080), new Rect(2000, 300, 1920, 1080) };
                bool onLeft = NativeUi.IsOnAnyMonitor(new Rect(100, 100, 300, 200), monitors);
                bool onRight = NativeUi.IsOnAnyMonitor(new Rect(2500, 900, 300, 200), monitors);
                bool inGap = NativeUi.IsOnAnyMonitor(new Rect(1930, 100, 60, 200), monitors);
                bool aboveRight = NativeUi.IsOnAnyMonitor(new Rect(2500, 0, 300, 200), monitors);   // only 0 px of it is on a screen
                bool edgeOnly = NativeUi.IsOnAnyMonitor(new Rect(1900, 100, 300, 200), monitors);   // 20 px on the left monitor: too little
                bool corner = NativeUi.IsOnAnyMonitor(new Rect(1800, 1000, 300, 200), monitors);    // 120 x 80 on the left monitor
                return onLeft && onRight && !inGap && !aboveRight && !edgeOnly && corner;
            });
            Step("the window remembers being maximized", () =>
            {
                bool before = controller.Settings.WindowMaximized;
                main.WindowState = WindowState.Maximized;
                Pump();
                bool whenMaximized = controller.Settings.WindowMaximized;
                main.WindowState = WindowState.Normal;
                Pump();
                bool whenNormal = controller.Settings.WindowMaximized;
                if (before || !whenMaximized || whenNormal) throw new Exception(string.Join(",", before, whenMaximized, whenNormal));
            });
            Step("picking a window still ends when bringing the window back fails, and says nothing while leaving", () =>
            {
                string other = Path.Combine(data, "pick-check");
                Directory.CreateDirectory(other);
                var quick = new AppController(app.Dispatcher, new Storage(other), false);
                int changes = 0;
                quick.ActivityChanged += () => changes++;
                quick.IsMainWindowVisible = () => true;
                quick.ShowMainWindow = activate => { throw new InvalidOperationException("the window could not be shown"); };
                if (!quick.BeginPick(info => { })) throw new Exception("picking did not begin");
                quick.Stop();
                bool ended = !quick.IsBusy && quick.LastStatus == "Picking cancelled." && changes >= 2;
                // Leaving: the end of a pick no longer touches the windows or the status line.
                quick.SetStatus("");
                quick.IsMainWindowVisible = () => false;
                quick.BeginPick(info => { });
                int before = changes;
                quick.BeginQuit();
                quick.Stop();
                bool quiet = !quick.IsBusy && changes == before && quick.LastStatus == "";
                quick.Dispose();
                if (!(ended && quiet)) throw new Exception(string.Join(",", ended, quiet, changes));
            });
            Step("closing the window with the close button leaves without a nested close", () =>
            {
                main.Close();      // OnClosing cancels and queues the exit; it must not close the window from inside Closing
                Pump();
                if (!shell.Exiting) throw new Exception("the exit did not happen");
            });

            controller.Dispose();
        }

        /// <summary>The Global Keybinds tab reads synthetic files, never the PC's real apps, and asks Windows nothing.</summary>
        static void UseKeybindFixtures(KeybindsTab tab, AppController c)
        {
            var files = new Dictionary<string, string>
            {
                { "snipline", "{\"Schema\":1,\"HotkeyKey\":44,\"HotkeyModifiers\":0,\"WindowShortcutModifier\":2}" },
                { "notekeeper", "{\"Schema\":1,\"RecordKey\":119,\"CaptureKey\":120,\"MarkKey\":118,\"Modifiers\":0}" },
                { "jancy", string.Join("\n",
                    "id:user-copy-url-list; keybind:ctrl-alt-shift-u; context:tab window",
                    "id:copy-title-to-the-clipboard; keybind:ctrl-shift-c; context:tab window",
                    "id:reload-all-tabs; keybind:ctrl-alt-shift-p; context:tab window",
                    "id:new-tab; keybind:ctrl-t; context:tab window",
                    "id:close-current-tab; keybind:ctrl-w; context:tab window") },
                { @"pt\settings.json", "{\"enabled\":{\"AlwaysOnTop\":true,\"ColorPicker\":true,\"Peek\":true,\"FancyZones\":false}}" },
                { @"pt\AlwaysOnTop\settings.json", "{\"properties\":{\"hotkey\":{\"value\":{\"win\":true,\"ctrl\":true,\"alt\":false,\"shift\":false,\"code\":84}}}}" },
                { @"pt\ColorPicker\settings.json", "{\"properties\":{\"DefaultActivationShortcut\":{\"win\":true,\"shift\":true,\"ctrl\":false,\"alt\":false,\"code\":67},\"ActivationShortcut\":{\"win\":true,\"shift\":true,\"ctrl\":false,\"alt\":false,\"code\":67}}}" },
                { @"pt\Peek\settings.json", "{\"properties\":{\"ActivationShortcut\":{\"win\":false,\"ctrl\":true,\"alt\":false,\"shift\":false,\"code\":32}}}" },
                { @"obs\user.ini", "[General]\nHotkeyFocusType=NeverDisableHotkeys\n[Basic]\nProfileDir=Main\nSceneCollectionFile=Main.json\n" },
                { @"obs\basic\profiles\Main\basic.ini", "[Hotkeys]\nOBSBasic.StartRecording={\"bindings\":[{\"key\":\"OBS_KEY_F9\",\"control\":true}]}\n" },
            };
            var where = new KeybindLocations { Snipline = "snipline", NoteKeeper = "notekeeper", JancyDefault = "jancy", PowerToys = "pt", Obs = "obs" };
            if (c.KeybindApps.Count == 0)
                c.KeybindApps.Add(new KeybindAppDef
                {
                    Name = "Chat App", Program = "chatapp",
                    Shortcuts = { new KeybindDef { Keys = "Ctrl+Shift+M", Action = "Mute or unmute" }, new KeybindDef { Keys = "Ctrl+K", Action = "Quick switcher", OnlyWhenActive = true } },
                });
            tab.Load = () => KeybindCatalog.Read(where, c.Settings, c.Macros, c.KeybindApps, path => { string text; return files.TryGetValue(path, out text) ? text : null; });
            tab.IsRunning = app => app.App == KeybindReaders.MacroKitName || app.App == KeybindReaders.SniplineName || app.App == KeybindReaders.JancyName || app.App == OtherAppReaders.PowerToysName
                ? true : app.Processes.Length > 0 ? (bool?)false : null;
            tab.Probe = null;
        }

        static void RunLogicChecks(AppController c, AppShell shell, MainWindow main, string data)
        {
            Check("the macro and phrase lists can be searched", () =>
            {
                if (c.Macros.Count == 0 || c.Phrases.Count == 0) throw new Exception("the sample data has no macros or phrases");
                string name = c.Macros[0].Name;
                main.Macros.ListSearch = name.ToUpperInvariant();
                bool found = main.Macros.ShownMacros.Contains(name);
                main.Macros.ListSearch = "no such macro qqq";
                bool none = main.Macros.ShownMacros.Count == 0;
                main.Macros.ListSearch = "";
                bool all = main.Macros.ShownMacros.Count == c.Macros.Count;
                string trigger = c.Phrases[0].Trigger;
                main.Phrases.ListSearch = trigger;
                bool phrase = main.Phrases.ShownPhrases.Contains(trigger);
                main.Phrases.ListSearch = "no such phrase qqq";
                bool noPhrase = main.Phrases.ShownPhrases.Count == 0;
                main.Phrases.ListSearch = "";
                return found && none && all && phrase && noPhrase && main.Phrases.ShownPhrases.Count == c.Phrases.Count;
            });
            Check("phrases can be grouped, and a deleted phrase or macro can be put back", () =>
            {
                int phrases = c.Phrases.Count, macros = c.Macros.Count;
                main.Phrases.Select(0);
                PhraseDef first = c.Phrases[0];
                main.Phrases.SetGroup("Work");
                bool grouped = first.Group == "Work" && main.Phrases.ShownGroups.SequenceEqual(new[] { "Work" }) && main.Phrases.ShownPhrases.Last() == first.Trigger;
                main.Phrases.SetGroup("");
                bool ungrouped = first.Group == "" && main.Phrases.ShownGroups.Count == 0;
                main.Phrases.Select(0);
                PhraseDef gone = c.Phrases[0];
                bool offered = main.Phrases.DeleteSelected() && c.Phrases.Count == phrases - 1;
                main.Phrases.Undo();
                bool back = c.Phrases.Count == phrases && ReferenceEquals(c.Phrases[0], gone);
                main.Macros.SelectMacro(0);
                MacroDef m = c.Macros[0];
                bool macroOffered = main.Macros.DeleteSelected() && c.Macros.Count == macros - 1;
                main.Macros.UndoLastDelete();
                bool macroBack = c.Macros.Count == macros && ReferenceEquals(c.Macros[0], m);
                if (!(grouped && ungrouped && offered && back && macroOffered && macroBack))
                    throw new Exception(string.Join(",", grouped, ungrouped, offered, back, macroOffered, macroBack));
                return true;
            });
            Check("the Deck marks a macro that needs fixing and shows icons", () =>
            {
                MacroDef broken = c.Macros.First(x => x.Name == "Broken example");
                MacroDef good = c.Macros.First(x => x.ShowOnDeck && x.Name != "Broken example" && MacroKit.Macros.MacroParser.Parse(x.Script, x.NewLineIsEnter).Ok);
                string oldIcon = good.DeckIcon;
                good.DeckIcon = "★";
                shell.Deck.Update();
                bool warned = shell.Deck.WarnedButtons.Contains(broken.Name) && !shell.Deck.WarnedButtons.Any(l => l.EndsWith(good.Name));
                bool icon = shell.Deck.ButtonLabels.Contains("★  " + good.Name);
                good.DeckIcon = oldIcon;
                shell.Deck.Update();
                if (!(warned && icon)) throw new Exception("warned " + string.Join("|", shell.Deck.WarnedButtons) + "; labels " + string.Join("|", shell.Deck.ButtonLabels));
                return true;
            });
            Check("the Deck names the line to fix and leaves out a switched-off macro's hotkey", () =>
            {
                var typo = new MacroDef { Name = "Deck typo test", ShowOnDeck = true, Plain = "ctrl+c\r\nfrobnicate wildly" };
                typo.Script = MacroKit.Macros.PlainMacro.ToScript(typo.Plain).Script;
                var paused = new MacroDef { Name = "Deck paused test", Script = "{{CTRL}{C}}", Hotkey = "Ctrl+Alt+F9", ShowOnDeck = true };
                c.Macros.Add(typo);
                c.Macros.Add(paused);
                bool compactWas = c.Settings.DeckCompact;
                try
                {
                    c.Settings.DeckCompact = false;
                    shell.Deck.Update();
                    string tip = shell.Deck.ButtonTips[typo.Name];
                    bool line = tip.Contains("Line 2") && !tip.Contains("?:");
                    bool hinted = shell.Deck.HintedButtons.Contains(paused.Name);
                    paused.Enabled = false;
                    shell.Deck.Update();
                    string offTip = shell.Deck.ButtonTips[paused.Name];
                    bool off = !shell.Deck.HintedButtons.Contains(paused.Name) && offTip.Contains("Switched off") && !offTip.Contains("Hotkey:");
                    if (!(line && hinted && off)) throw new Exception(string.Join(",", line, hinted, off) + " " + tip + " | " + offTip);
                    return true;
                }
                finally
                {
                    c.Settings.DeckCompact = compactWas;
                    c.Macros.Remove(typo);
                    c.Macros.Remove(paused);
                    shell.Deck.Update();
                }
            });
            Check("the recorder bar has Stop, Restart and Discard", () =>
                shell.RecorderBar.ButtonLabels.SequenceEqual(new[] { "Stop", "Restart", "Discard" }) && !shell.RecorderBar.IsVisible);
            Check("a recording turns into a macro and gets its own hotkey, Deck button and speed", () =>
            {
                RecordingInfo rows = c.Recordings.First(r => r.Name == "Copy table rows");
                RecordingInfo login = c.Recordings.First(r => r.Name == "Login steps");
                string before = c.Settings.SelectedRecordingId;
                double speed = c.Settings.Playback.Speed;
                c.SelectRecording(rows.Id);
                c.RefreshRecordings();
                int macros = c.Macros.Count;
                MacroDef made = main.Recorder.ConvertSelected();
                bool converted = made != null && c.Macros.Count == macros + 1 && made.Name == "Copy table rows (from recording)"
                    && made.Script.Contains("{{PAUSE:") && MacroKit.Macros.MacroParser.Parse(made.Script, made.NewLineIsEnter).Ok;
                if (made != null) { c.Macros.Remove(made); c.MarkDirty(SaveParts.Macros); }

                main.Recorder.SetHotkeyForTest("Ctrl+Alt+9");
                bool hotkey = c.OptionsFor(rows.Id) != null && c.OptionsFor(rows.Id).Hotkey == "Ctrl+Alt+9";
                main.Recorder.ShowOnDeckForTest(true);
                shell.Deck.Update();
                bool deck = shell.Deck.ButtonLabels.Contains("▶  Copy table rows");

                c.EditPlayback(rows.Id, p => p.Speed = 5);
                c.SelectRecording(login.Id);
                c.RefreshRecordings();
                c.EditPlayback(login.Id, p => p.Speed = 0.5);
                bool ownSpeed = c.PlaybackFor(rows.Id).Speed == 5 && c.PlaybackFor(login.Id).Speed == 0.5 && main.Recorder.HotkeyErrorText == "";

                c.Settings.RecordingSettings.Clear();
                c.Settings.Playback.Speed = speed;
                c.SelectRecording(before);
                c.MarkDirty(SaveParts.Settings);
                c.RefreshRecordings();
                shell.Deck.Update();
                bool deckBack = !shell.Deck.ButtonLabels.Contains("▶  Copy table rows");
                if (!(converted && hotkey && deck && ownSpeed && deckBack))
                    throw new Exception(string.Join(",", converted, hotkey, deck, ownSpeed, deckBack) + (made == null ? "" : " " + made.Script.Replace("\n", " / ")));
                return true;
            });
            Check("Remove examples takes out the unchanged examples, and Undo puts them back", () =>
            {
                int phrases = c.Phrases.Count, macros = c.Macros.Count;
                int count = Examples.AddMissing(c.Phrases, c.Macros);
                c.MarkDirty(SaveParts.Phrases | SaveParts.Macros);
                int newPhrases = c.Phrases.Count - phrases, newMacros = c.Macros.Count - macros;
                bool added = count == newPhrases + newMacros && newPhrases >= 8 && newMacros >= 8;
                int removedPhrases = main.Phrases.RemoveExampleItems();
                int removedMacros = main.Macros.RemoveExampleItems();
                bool removed = removedPhrases == newPhrases && removedMacros == newMacros && c.Phrases.Count == phrases && c.Macros.Count == macros && !main.Phrases.OffersRemoveExamples;
                main.Phrases.Undo();
                main.Macros.UndoLastDelete();
                bool back = c.Phrases.Count == phrases + newPhrases && c.Macros.Count == macros + newMacros && main.Phrases.OffersRemoveExamples;
                main.Phrases.RemoveExampleItems();
                main.Macros.RemoveExampleItems();
                if (!(added && removed && back && c.Phrases.Count == phrases && c.Macros.Count == macros))
                    throw new Exception(string.Join(",", added, removed, back, removedPhrases, removedMacros));
                return true;
            });
            Check("an example says what it does until it is changed", () =>
            {
                MacroDef ex = Examples.Macros()[0];
                c.Macros.Add(ex);
                try
                {
                    main.Macros.ReloadList();
                    main.Macros.SelectMacro(c.Macros.IndexOf(ex));
                    string note = main.Macros.ExampleNoteText;
                    main.Macros.SetPlain("click");
                    string after = main.Macros.ExampleNoteText;
                    if (note != Examples.Describe(ex.Name) || after.Length != 0) throw new Exception("note “" + note + "”, after a change “" + after + "”");
                    return true;
                }
                finally { c.Macros.Remove(ex); main.Macros.ReloadList(); }
            });
            Check("New macro and Duplicate show the new row through a search; a copy has no schedule and its own name", () =>
            {
                MacroDef first = c.Macros[0];
                ScheduleKind kind = first.Schedule.Kind;
                var original = c.Macros.ToList();
                first.Schedule.Kind = ScheduleKind.Daily;
                try
                {
                    main.Macros.ReloadList();
                    main.Macros.SelectMacro(0);
                    main.Macros.ListSearch = "no such macro qqq";
                    main.Macros.PressNew();
                    bool shown = main.Macros.ListSearch == "" && main.Macros.ShownMacros.Contains("New macro");
                    main.Macros.SelectMacro(0);
                    main.Macros.PressDuplicate();
                    MacroDef a = c.Macros[1];
                    main.Macros.SelectMacro(0);
                    main.Macros.PressDuplicate();
                    MacroDef b = c.Macros[1];
                    bool copies = a.Name == first.Name + " copy" && b.Name == first.Name + " copy 2" && a.Schedule.Kind == ScheduleKind.Off
                        && b.Schedule.Kind == ScheduleKind.Off && first.Schedule.Kind == ScheduleKind.Daily && c.Macros.Count == original.Count + 3;
                    if (!(shown && copies)) throw new Exception(string.Join(",", shown, copies, a.Name, b.Name));
                    return true;
                }
                finally
                {
                    foreach (MacroDef x in c.Macros.Where(x => !original.Contains(x)).ToList()) c.Macros.Remove(x);
                    first.Schedule.Kind = kind;
                    main.Macros.ListSearch = "";
                    main.Macros.ReloadList();
                }
            });
            Check("Delete with a search active keeps the next macro in view", () =>
            {
                var extra = new MacroDef { Name = "Search delete test" };
                c.Macros.Add(extra);
                try
                {
                    main.Macros.ReloadList();
                    main.Macros.SelectMacro(c.Macros.IndexOf(extra));
                    main.Macros.ListSearch = "Search delete test";
                    main.Macros.DeleteSelected();
                    bool shown = main.Macros.SelectedName == null || main.Macros.ShownMacros.Contains(main.Macros.SelectedName);
                    if (!shown) throw new Exception("selected " + main.Macros.SelectedName + " is hidden by the search");
                    return true;
                }
                finally
                {
                    if (!c.Macros.Contains(extra)) main.Macros.UndoLastDelete();   // so no Undo delete is left showing
                    c.Macros.Remove(extra);
                    main.Macros.ListSearch = "";
                    main.Macros.ReloadList();
                    c.SetStatus("", false);
                }
            });
            Check("Run names the step that needs fixing, and the summary follows the repeat count and a missing macro", () =>
            {
                var m = new MacroDef { Name = "Typo test" };
                c.Macros.Add(m);
                try
                {
                    main.Macros.ReloadList();
                    main.Macros.SelectMacro(c.Macros.IndexOf(m));
                    main.Macros.SetPlain("ctrl+c\r\nfrobnicate wildly");
                    c.SetStatus("", false);
                    main.Macros.PressRun();
                    bool named = c.LastStatusIsError && c.LastStatus.Contains("Typo test") && c.LastStatus.Contains("Line 2") && !c.IsBusy;
                    main.Macros.SetPlain("wait 1s");
                    bool once = main.Macros.PlainSummaryText.Contains("per pass") && !main.Macros.PlainSummaryText.Contains("in all");
                    main.Macros.TypeRepeatCount("4");
                    bool times = main.Macros.PlainSummaryText.Contains("in all");
                    main.Macros.SetPlain(MacroKit.Macros.PlainMacro.ToPlain(MacroKit.Macros.MacroScript.Macro("No such macro qqq"), true));
                    bool missing = main.Macros.PlainSummaryText.Contains("no macro called “No such macro qqq”");
                    if (!(named && once && times && missing)) throw new Exception(string.Join(",", named, once, times, missing) + " " + c.LastStatus + " | " + main.Macros.PlainSummaryText);
                    return true;
                }
                finally { c.Macros.Remove(m); main.Macros.ReloadList(); }
            });
            Check("a macro can be switched off, and each option chip opens only its own card", () =>
            {
                var m = new MacroDef { Name = "Paused test", Hotkey = "" };
                m.Schedule.Kind = ScheduleKind.Daily;
                c.Macros.Add(m);
                string optionsWere = c.Settings.MacroOptionsSection;
                LicenseInfo licenseWas = Edition.License;
                try
                {
                    // Pro for the schedule line; nothing runs, as input is off in the self test and the macro is empty.
                    Edition.Set(new LicenseInfo { Serial = 1, Issued = new DateTime(2026, 11, 17), Name = "Test" });
                    main.Macros.ReloadList();
                    main.Macros.SelectMacro(c.Macros.IndexOf(m));
                    bool onNext = c.NextScheduledRun(m).HasValue && main.Macros.ScheduleStatusText.Contains("Next run");
                    main.Macros.PressEnabled(false);
                    string line = main.Macros.ScheduleStatusText;
                    bool offNext = c.NextScheduledRun(m) == null && line.Contains("Paused") && !line.Contains("Type the time");
                    bool dim = main.Macros.ShowsAsOff(m) && !m.Enabled;
                    main.Macros.PressEnabled(true);
                    bool back = !main.Macros.ShowsAsOff(m) && m.Enabled && main.Macros.ScheduleStatusText.Contains("Next run");
                    main.Macros.ToggleOptions(false);
                    main.Macros.ClickOptionChip("window");
                    bool opened = main.Macros.OpenOptionSection == "window" && c.Settings.MacroOptionsSection == "window";
                    main.Macros.ClickOptionChip("schedule");
                    bool switched = main.Macros.OpenOptionSection == "schedule";
                    main.Macros.ClickOptionChip("schedule");
                    bool closed = main.Macros.OpenOptionSection == "" && !main.Macros.OptionsVisible;
                    string[] chips = main.Macros.OptionChipValues;
                    bool values = chips.Length == 4 && chips[0] == "Once" && chips[1] == "Active window" && chips[2] == (m.ShowOnDeck ? "Deck" : "Run button") && chips[3].StartsWith("Every day", StringComparison.Ordinal);
                    if (!(onNext && offNext && dim && back && opened && switched && closed && values))
                        throw new Exception(string.Join(",", onNext, offNext, dim, back, opened, switched, closed, values) + " " + line + " | " + string.Join(" / ", chips));
                    return true;
                }
                finally { Edition.Set(licenseWas); c.Macros.Remove(m); c.Settings.MacroOptionsSection = optionsWere; main.Macros.ToggleOptions(!string.IsNullOrEmpty(optionsWere), optionsWere); main.Macros.ReloadList(); }
            });
            Check("Paste text updates the per-pass estimate on the code card", () =>
            {
                var m = new MacroDef { Name = "Paste estimate test" };
                c.Macros.Add(m);
                try
                {
                    main.Macros.ReloadList();
                    main.Macros.SelectMacro(c.Macros.IndexOf(m));
                    main.Macros.SetPlain("type \"" + new string('a', 500) + "\"");
                    main.Macros.RefreshPreview();
                    string typed = main.Macros.StepsSummaryText;
                    main.Macros.ClickPasteText(true);
                    string pasted = main.Macros.StepsSummaryText;
                    if (!m.PasteText || typed.Length == 0 || pasted == typed) throw new Exception(m.PasteText + " | " + typed + " | " + pasted);
                    return true;
                }
                finally { c.Macros.Remove(m); main.Macros.ReloadList(); }
            });
            Check("in Tiles, steps added after an empty block go inside it", () =>
            {
                var m = new MacroDef { Name = "Block test" };
                c.Macros.Add(m);
                string editorWas = c.Settings.MacroEditor;
                try
                {
                    main.Macros.ReloadList();
                    main.Macros.SelectMacro(c.Macros.IndexOf(m));
                    c.Settings.MacroEditor = EditorKinds.Tiles;
                    c.MarkDirty(SaveParts.Settings);
                    main.Macros.SetPlain("");
                    main.Macros.TileEditor.WrapBlock("repeat 3 times", 0, "end repeat");
                    main.Macros.Insert("{{ENTER}}");
                    main.Macros.Insert("{{TAB}}");
                    string[] lines = main.Macros.PlainText.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    if (lines.Length != 4 || lines[0] != "repeat 3 times" || lines[3] != "end repeat" || lines[1] != "Enter") throw new Exception(main.Macros.PlainText.Replace("\r\n", " | "));
                    return true;
                }
                finally
                {
                    c.Settings.MacroEditor = editorWas;
                    c.MarkDirty(SaveParts.Settings);
                    c.Macros.Remove(m);
                    main.Macros.ReloadList();
                }
            });
            Step("Esc in the tiles editor puts the step back, and labelled boxes have names", () =>
            {
                var m = new MacroDef { Name = "Esc test" };
                c.Macros.Add(m);
                string editorWas = c.Settings.MacroEditor;
                try
                {
                    main.Macros.ReloadList();
                    main.Macros.SelectMacro(c.Macros.IndexOf(m));
                    c.Settings.MacroEditor = EditorKinds.Tiles;
                    c.MarkDirty(SaveParts.Settings);
                    main.Macros.SetPlain("ctrl+c\r\nwait 50ms");
                    main.Macros.TileEditor.SelectTile(0);
                    main.Macros.TileEditor.TypeInEditBox("ctrl+v");
                    if (main.Macros.PlainText != "ctrl+v\r\nwait 50ms") throw new Exception("typing gave " + main.Macros.PlainText);
                    main.Macros.TileEditor.CancelEdit();
                    if (main.Macros.PlainText != "ctrl+c\r\nwait 50ms") throw new Exception("Esc left " + main.Macros.PlainText);
                    var field = Ui.Field("Speed", new System.Windows.Controls.TextBox());
                    var named = (System.Windows.Controls.TextBox)field.Children[1];
                    if (System.Windows.Automation.AutomationProperties.GetName(named) != "Speed") throw new Exception("a labelled box has no name");
                }
                finally
                {
                    c.Settings.MacroEditor = editorWas;
                    c.MarkDirty(SaveParts.Settings);
                    c.Macros.Remove(m);
                    main.Macros.ReloadList();
                }
            });
            Check("Windows' own shortcuts are listed", () =>
                KeybindReaders.Windows().Keybinds.Any(k => k.Keys == "Win+V") && KeybindReaders.Windows().Keybinds.All(k => !k.Combo.IsEmpty));
            Check("keybinds tab lists every app and says where keys work", () =>
            {
                main.SelectTab(4);
                Settle(main);
                KeybindCatalog catalog = main.Keybinds.Catalog;
                main.Keybinds.SetSearch("prtsc");
                Settle(main);
                bool prtsc = main.Keybinds.VerdictText.Contains("taken everywhere by Snipline");
                main.Keybinds.SetSearch("ctrl+shift+c");
                Settle(main);
                bool jancy = main.Keybinds.VerdictText.Contains("only works inside Jancy");
                main.Keybinds.SetSearch("ctrl+alt+shift+k");
                Settle(main);
                bool free = main.Keybinds.VerdictText.Contains("is free");
                main.Keybinds.SetSearch("k shift alt ctrl");
                Settle(main);
                bool anyOrderChecks = main.Keybinds.VerdictText.Contains("is free");
                main.Keybinds.SetSearch("alt ctrl shift");
                Settle(main);
                List<Keybind> threeMods = main.Keybinds.ShownRows;
                const HotkeyModifiers all3 = HotkeyModifiers.Ctrl | HotkeyModifiers.Shift | HotkeyModifiers.Alt;
                bool modsOnly = threeMods.Count > 0 && threeMods.All(k => (k.Combo.Modifiers & all3) == all3)
                    && threeMods.Any(k => k.Combo.Vk == 'R' && k.Combo.Modifiers == all3);
                main.Keybinds.SetSearch("");
                if (!anyOrderChecks || !modsOnly) throw new Exception("any order: verdict " + anyOrderChecks + ", Ctrl+Shift+Alt rows " + threeMods.Count + " " + string.Join("|", threeMods.Select(k => k.Keys)));
                return catalog != null && catalog.Apps.Count >= 5 && prtsc && jancy && free
                    && catalog.Clashes().Any(x => x.A.App == KeybindReaders.MacroKitName && x.B.App == KeybindReaders.JancyName)
                    && catalog.Apps.Any(a => a.App == OtherAppReaders.PowerToysName && a.Keybinds.Count == 3)
                    && catalog.Apps.Any(a => a.App == OtherAppReaders.ObsName && a.Keybinds.Any(k => k.Keys == "Ctrl+F9"))
                    && catalog.Apps.Any(a => a.App == "Chat App" && a.CustomId != null);
            });

            Check("an app added by hand is saved, counts on the tab and can be deleted", () =>
            {
                main.SelectTab(4);
                Settle(main);
                var editor = new KeybindAppEditor(null, main.Keybinds.TakenNames(null));
                editor.SetName("Jancy");
                bool refusesTakenName = editor.Problems.Any(p => p.Contains("already on the list"));
                editor.SetName("Stream Tool");
                KeybindAppEditor.ShortcutRow bad = editor.AddRow("ctrl-banana", "Nonsense", false);
                bool refusesBadKeys = editor.Problems.Any(p => p.Contains("does not recognise")) && !editor.Save();
                bad.Keys.Text = "ctrl+alt+shift+k";
                bad.Action.Text = "Start the stream";
                editor.SetProgram(@"C:\Tools\streamtool.exe");
                editor.AddRow("f8", "Mark a moment", true);
                bool saved = editor.Save();
                main.Keybinds.Apply(null, editor, KeybindAppEditor.Outcome.Saved);
                Settle(main);
                KeybindAppDef added = c.KeybindApps.FirstOrDefault(a => a.Name == "Stream Tool");
                main.Keybinds.SetSearch("ctrl+alt+shift+k");
                Settle(main);
                bool taken = main.Keybinds.VerdictText.Contains("taken everywhere by Stream Tool");
                main.Keybinds.SetSearch("");
                bool listed = main.Keybinds.Catalog.Apps.Any(a => a.App == "Stream Tool" && a.Keybinds.Count == 2);
                bool flushed = c.Flush() && File.Exists(Path.Combine(data, "keybinds.json"));
                bool reloaded = new Storage(data).LoadKeybindApps().Any(a => a.Name == "Stream Tool" && a.Program == "streamtool" && a.Shortcuts.Count == 2
                    && a.Shortcuts[0].Keys == "Ctrl+Shift+Alt+K" && a.Shortcuts[1].Keys == "F8" && a.Shortcuts[1].OnlyWhenActive);
                main.Keybinds.Apply(added, null, KeybindAppEditor.Outcome.Deleted);
                Settle(main);
                bool gone = !main.Keybinds.Catalog.Apps.Any(a => a.App == "Stream Tool") && !c.KeybindApps.Contains(added);
                c.Flush();
                return refusesTakenName && refusesBadKeys && saved && added != null && taken && listed && flushed && reloaded && gone;
            });

            Check("no hook, hotkeys or input in a self test", () => !c.InputEnabled && !c.HookRunning && c.HotkeyErrors.Count == 0);
            Check("starting a macro is refused without input", () =>
            {
                bool started = c.StartMacro(c.Macros[0], RunOrigin.MainWindow);
                return !started && !c.IsBusy && c.LastStatus.Contains("Input is turned off");
            });
            Check("recording and playback are refused without input", () => !c.StartRecording(RunOrigin.MainWindow) && !c.StartPlayback(RunOrigin.MainWindow) && !c.IsBusy);
            Check("picking a window ends cleanly when cancelled", () =>
            {
                bool began = c.BeginPick(info => { });
                c.Stop();
                return began && !c.IsBusy;
            });

            Step("the palette adds to the Stream Deck code when that box was used last", () =>
            {
                main.SelectTab(2);
                main.Macros.SelectMacro(2);
                if (main.Macros.InsertIntoCode) throw new Exception("the hidden Stream Deck code was the target");
                main.Macros.ToggleStreamDeck(true);
                if (!main.Macros.StreamDeckCodeVisible || !main.Macros.InsertIntoCode) throw new Exception("the Stream Deck code did not show");
            });
            Step("palette inserts at the cursor", () =>
            {
                main.SelectTab(2);
                main.Macros.SelectMacro(2);
                main.Macros.SetScript("ab");
                main.Macros.CaretIndex = 1;
                main.Macros.Insert("{{ENTER}}");
                if (main.Macros.ScriptText != "a{{ENTER}}b") throw new Exception("got " + main.Macros.ScriptText);
                if (main.Macros.CaretIndex != 1 + "{{ENTER}}".Length) throw new Exception("caret at " + main.Macros.CaretIndex);
                main.Macros.Insert("{{PAUSE:100}}");
                if (main.Macros.ScriptText != "a{{ENTER}}{{PAUSE:100}}b") throw new Exception("second insert gave " + main.Macros.ScriptText);
                if (c.Macros[2].Script != "a{{ENTER}}{{PAUSE:100}}b") throw new Exception("the macro was not updated");
            });
            Step("blocks go around the selected script text", () =>
            {
                main.Macros.SelectMacro(2);
                string gap = c.Macros[2].NewLineIsEnter ? "" : "\n";
                main.Macros.SetScript("ab");
                main.Macros.SelectScript(0, 1);
                main.Macros.WrapInRepeat(3);
                string want = "{{LOOP:3}}" + gap + "a" + gap + "{{ENDLOOP}}b";
                if (main.Macros.ScriptText != want) throw new Exception("repeat gave " + main.Macros.ScriptText);
                main.Macros.SetScript("x");
                main.Macros.SelectScript(1, 0);
                main.Macros.AddTakeTurns(3);
                want = "x{{SWITCH}}" + gap + gap + "{{OR}}" + gap + gap + "{{OR}}" + gap + gap + "{{ENDSWITCH}}";
                if (main.Macros.ScriptText != want) throw new Exception("take turns gave " + main.Macros.ScriptText);
                if (main.Macros.CaretIndex != ("x{{SWITCH}}" + gap).Length) throw new Exception("caret at " + main.Macros.CaretIndex);
                main.Macros.RefreshPreview();
                if (main.Macros.ErrorCount != 0 || main.Macros.StepCount != 5) throw new Exception(main.Macros.StepCount + " steps, " + main.Macros.ErrorCount + " problems");
            });
            Step("command search shows only matching groups and keeps the saved layout", () =>
            {
                var saved = new List<string>(c.Settings.OpenCommandGroups);
                main.Macros.SearchCommands("volume");
                if (main.Macros.VisibleCommandGroups != 1 || string.Join(",", main.Macros.OpenCommandGroups) != "media") throw new Exception("volume showed " + string.Join(",", main.Macros.OpenCommandGroups));
                main.Macros.SearchCommands("loop");
                if (string.Join(",", main.Macros.OpenCommandGroups) != "multi") throw new Exception("loop showed " + string.Join(",", main.Macros.OpenCommandGroups));
                main.Macros.SearchCommands("zzzz");
                if (main.Macros.VisibleCommandGroups != 0) throw new Exception("nonsense matched " + main.Macros.VisibleCommandGroups);
                main.Macros.SearchCommands("");
                if (main.Macros.VisibleCommandGroups != 11) throw new Exception(main.Macros.VisibleCommandGroups + " groups after clearing the search");
                if (string.Join(",", main.Macros.OpenCommandGroups) != string.Join(",", saved) || !c.Settings.OpenCommandGroups.SequenceEqual(saved)) throw new Exception("the saved open groups changed");
            });
            Step("a group's How it works link opens its how-to guide, with examples to copy", () =>
            {
                foreach (string id in HowToGuide.GroupTopics.Values)
                    if (main.Macros.HowToLink(id) == null) throw new Exception("no How it works link for " + id);
                main.Macros.HowToLink("pictures").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                HowToWindow guide = HowToWindow.Current;
                if (guide == null) throw new Exception("the guides window did not open");
                try
                {
                    if (guide.TopicId != "pictures") throw new Exception("it opened at " + guide.TopicId);
                    if (guide.ExampleCount == 0 || guide.TopicCount < 8) throw new Exception(guide.ExampleCount + " examples, " + guide.TopicCount + " guides");
                    HowToWindow.Show(main, "conditions");
                    if (!ReferenceEquals(HowToWindow.Current, guide) || guide.TopicId != "conditions") throw new Exception("a second link opened another window");
                    HowToWindow.Show(main, "nonsense");
                    if (guide.TopicId != "start") throw new Exception("an unknown guide showed " + guide.TopicId);
                }
                finally { guide.Close(); }
                if (HowToWindow.Current != null) throw new Exception("closing left the window behind");
            });
            Step("the header How-to button lists every guide, and an item opens that guide", () =>
            {
                if (main.HowToButton == null || main.HowToButton.Visibility != Visibility.Visible || !main.HowToButton.IsDescendantOf(main)) throw new Exception("there is no visible How-to button in the header");
                var topics = HowToGuide.Load();
                var items = main.HowToMenuItems();
                string want = string.Join("|", topics.Select(t => t.Title)), got = string.Join("|", items.Select(b => Convert.ToString(b.Content)));
                if (want != got) throw new Exception("the menu lists " + got + ", the guides are " + want);
                int pick = topics.FindIndex(t => t.Id == "pictures");
                if (pick < 0) throw new Exception("no pictures guide");
                items[pick].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                HowToWindow guide = HowToWindow.Current;
                if (guide == null) throw new Exception("the guide did not open");
                try { if (guide.TopicId != "pictures") throw new Exception("it opened at " + guide.TopicId); }
                finally { guide.Close(); }
            });
            Step("Upgrade to Pro shows for a free user, lists the Pro features, and hides once a key is entered", () =>
            {
                LicenseInfo licenseWas = Edition.License;
                try
                {
                    Edition.Set(null);
                    System.Windows.Controls.Button up = main.UpgradeButton;
                    if (up == null || up.Visibility != Visibility.Visible || !up.IsDescendantOf(main)) throw new Exception("a free user has no visible Upgrade to Pro button in the header");
                    up.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    ProUpgradeWindow w = ProUpgradeWindow.Current;
                    if (w == null) throw new Exception("the button opened nothing");
                    try
                    {
                        string got = string.Join("|", w.Features);
                        if (got != "Conditions|Scheduled macros|Picture steps") throw new Exception("it lists " + got);
                        up.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        if (!ReferenceEquals(ProUpgradeWindow.Current, w)) throw new Exception("a second press opened another window");
                        Edition.Set(new LicenseInfo { Serial = 1, Issued = new DateTime(2026, 11, 23), Name = "Test" });
                        if (up.Visibility != Visibility.Collapsed) throw new Exception("the button still shows with Pro");
                        Pump();
                        if (ProUpgradeWindow.Current != null) throw new Exception("the window stayed open once Pro was on");
                    }
                    finally { if (ProUpgradeWindow.Current != null) ProUpgradeWindow.Current.Close(); }
                    Edition.Set(null);
                    if (up.Visibility != Visibility.Visible) throw new Exception("removing the key left the button hidden");
                }
                finally { Edition.Set(licenseWas); }
            });
            Step("the license key window opens, and a wrong key says why without unlocking", () =>
            {
                LicenseInfo licenseWas = Edition.License;
                Edition.Set(null);
                LicenseWindow w = null;
                try
                {
                    w = new LicenseWindow(main, c);   // 1.13.5 and earlier threw here: the key box asked for a colour as its style
                    w.Show();
                    Settle(w);
                    if (w.KeyBox.ActualHeight < 40 || w.UnlockButton.ActualWidth < 20) throw new Exception("the key box or the Unlock Pro button did not lay out");
                    w.KeyBox.Text = "MK1-NOT-A-REAL-KEY";
                    w.UnlockButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    if (w.Problem.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(w.Problem.Text)) throw new Exception("a wrong key showed no reason");
                    if (Edition.IsPro) throw new Exception("a wrong key unlocked Pro");
                }
                finally { if (w != null) w.Close(); Edition.Set(licenseWas); }
            });
            Step("every picture in the how-to guides is built in", () =>
            {
                HowToWindow guide = HowToWindow.Show(main, "start");
                try
                {
                    int pictures = 0;
                    foreach (HowToTopic t in HowToGuide.Load())
                    {
                        guide.ShowTopic(t.Id);
                        if (guide.MissingPictures.Count > 0) throw new Exception("the " + t.Id + " guide is missing " + string.Join(", ", guide.MissingPictures));
                        if (guide.PictureCount != t.Pictures().Count) throw new Exception("the " + t.Id + " guide shows " + guide.PictureCount + " of " + t.Pictures().Count + " pictures");
                        pictures += guide.PictureCount;
                        if ((guide.ShowMeButton != null) != HowToGuide.ShowMeTopics.Contains(t.Id)) throw new Exception("the " + t.Id + " guide's Show me button is wrong");
                    }
                    if (pictures < 10) throw new Exception("only " + pictures + " pictures in all");
                }
                finally { guide.Close(); }
            });
            Step("Show me opens the guide's command group or option card", () =>
            {
                bool all = main.Macros.AllCommandsShown;
                var groups = new List<string>(c.Settings.OpenCommandGroups ?? new List<string>());
                string section = c.Settings.MacroOptionsSection;
                HowToWindow guide = HowToWindow.Show(main, "pictures");
                try
                {
                    guide.ShowMeButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Settle(main);
                    if (!main.Macros.AllCommandsShown || string.Join(",", main.Macros.OpenCommandGroups) != "pictures")
                        throw new Exception("Show me left the commands at " + main.Macros.AllCommandsShown + " " + string.Join(",", main.Macros.OpenCommandGroups));
                    guide.ShowTopic("where");
                    guide.ShowMeButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Settle(main);
                    if (main.Macros.OpenOptionSection != "window") throw new Exception("Show me for where it runs opened " + main.Macros.OpenOptionSection);
                }
                finally
                {
                    guide.Close();
                    Highlight.ClearFlashes();
                    c.Settings.OpenCommandGroups = groups;
                    main.Macros.SearchCommands("");
                    main.Macros.ToggleAllCommands(all);
                    main.Macros.ToggleOptions(!string.IsNullOrEmpty(section), string.IsNullOrEmpty(section) ? "repeat" : section);
                    Settle(main);
                }
            });
            Step("the colour row adds {{WAITPIXEL}}, and copying it says only Macro Kit runs it", () =>
            {
                main.Macros.SearchCommands("colour");
                if (string.Join(",", main.Macros.OpenCommandGroups) != "windows") throw new Exception("colour showed " + string.Join(",", main.Macros.OpenCommandGroups));
                main.Macros.SearchCommands("ask");
                if (!main.Macros.OpenCommandGroups.Contains("vars")) throw new Exception("ask showed " + string.Join(",", main.Macros.OpenCommandGroups));
                main.Macros.SearchCommands("picture");
                if (!main.Macros.OpenCommandGroups.Contains("pictures")) throw new Exception("picture showed " + string.Join(",", main.Macros.OpenCommandGroups));
                main.Macros.SearchCommands("");
                string token = main.Macros.ColourCommand(120, 40, "1e90ff", 5);
                if (token != "{{WAITPIXEL:120,40:#1E90FF:5000}}") throw new Exception("Add gave " + token);
                if (main.Macros.SwatchColour != "#FF1E90FF") throw new Exception("the swatch shows " + main.Macros.SwatchColour);
                if (main.Macros.ColourCommand(1, 2, "blue", 10) != null) throw new Exception("a colour name was accepted");
                string copied = MacrosTab.CopiedMessage("{{FOCUS:Excel}}" + token);
                if (!copied.Contains("{{WAITPIXEL}} only runs in Macro Kit")) throw new Exception("copy said: " + copied);
                if (MacrosTab.CopiedMessage("{{CTRL}{C}}").Contains("only")) throw new Exception("a plain copy warned");
            });
            Step("From file saves a picture with its see-through margin trimmed, and Random spot makes Click it add :random", () =>
            {
                LicenseInfo licenseWas = Edition.License;
                string file = Path.Combine(Path.GetTempPath(), "mk-selftest-" + Guid.NewGuid().ToString("N") + ".png");
                try
                {
                    Edition.Set(new LicenseInfo { Serial = 1, Issued = new DateTime(2026, 11, 17), Name = "Test" });
                    // 30 by 12 with a see-through margin of 3: saved as 24 by 6.
                    var pixels = new int[30 * 12];
                    for (int y = 0; y < 12; y++)
                        for (int x = 0; x < 30; x++)
                            pixels[y * 30 + x] = x < 3 || x >= 27 || y < 3 || y >= 9 ? PixelImage.Clear : (x * 7 + y * 13) % 2 == 0 ? 0x2050E0 : 0xF0D020;
                    File.WriteAllBytes(file, new PixelImage(30, 12, pixels).ToPng());
                    if (!main.Macros.PictureFromFile("Wide button", file)) throw new Exception("not saved: " + c.LastStatus);
                    PixelImage saved = c.Storage.LoadImage("Wide button");
                    if (saved == null || saved.Width != 24 || saved.Height != 6) throw new Exception("saved " + (saved == null ? "nothing" : saved.Width + " x " + saved.Height));
                    if (!c.LastStatus.Contains("24 × 6 px")) throw new Exception("the status said " + c.LastStatus);
                    string click = main.Macros.PictureCommand(true, true, 5);
                    if (click != "{{CLICKIMAGE:Wide button:5000:random}}") throw new Exception("Click it with Random spot gave " + click);
                    string plain = main.Macros.PictureCommand(true, false, 10);
                    if (plain != "{{CLICKIMAGE:Wide button}}") throw new Exception("Click it gave " + plain);
                    if (main.Macros.PictureCommand(false, true, 10) != "{{WAITIMAGE:Wide button}}") throw new Exception("Wait for it took Random spot");

                    File.WriteAllText(file, "not a picture");
                    if (main.Macros.PictureFromFile("Broken", file) || !c.LastStatusIsError) throw new Exception("a file that isn't a picture was saved");
                    if (c.Storage.LoadImage("Broken") != null) throw new Exception("Broken was saved");
                }
                finally
                {
                    Edition.Set(licenseWas);
                    try { File.Delete(file); } catch (IOException) { }
                    try { c.Storage.DeleteImage("Wide button"); } catch (Exception) { }
                    main.Macros.PictureCommand(false, false, 10);
                    main.Macros.ClearPictureName();
                }
            });
            Step("Select area puts a still copy on every monitor, each exactly on its screen at that screen's scaling", () =>
            {
                // The hidden desktop can't be read, so each screen gets a blank copy of its real size.
                List<string> problems = AreaPicker.CheckCover(m => new PixelImage(m.Width, m.Height, new int[m.Width * m.Height]));
                if (problems.Count > 0) throw new Exception(string.Join("; ", problems));
            });
            Step("parse preview counts steps and problems", () =>
            {
                main.Macros.SetScript("{{CTRL}{C}}{{PAUSE:50}}");
                if (main.Macros.StepCount != 2 || main.Macros.ErrorCount != 0) throw new Exception("good script: " + main.Macros.StepCount + " steps, " + main.Macros.ErrorCount + " problems");
                main.Macros.SetScript("{{FOO}}");
                if (main.Macros.ErrorCount != 1) throw new Exception("bad script: " + main.Macros.ErrorCount + " problems");
                main.Macros.SetScript("{{CTRL}{C}}{{PAUSE:50}}{{ALT}{TAB}}{{PAUSE:100}}{{CTRL}{V}}{{PAUSE:50}}{{ALT}{TAB}}{{PAUSE:100}}{{DOWN}}{{PAUSE:50}}");
                if (main.Macros.StepCount != 10) throw new Exception("The example script has " + main.Macros.StepCount + " steps");
                main.Macros.SetScript("{{KEYPRESS:DOWN:5:100}}");
            });
            Step("Stream Deck code edits change the steps", () =>
            {
                main.Macros.SetScript("{{CTRL}{V}}{{PAUSE:100}}");
                if (main.Macros.PlainText != "Ctrl+V\r\nwait 100ms") throw new Exception("the steps are " + main.Macros.PlainText);
                main.Macros.ToggleStreamDeck(false);
                if (main.Macros.StreamDeckCodeVisible || main.Macros.InsertIntoCode) throw new Exception("the Stream Deck code is still showing");
            });
            Step("typed steps become the macro's Super Macro text", () =>
            {
                main.Macros.SelectMacro(2);
                main.Macros.SetPlain("ctrl+c\r\nwait 50ms\r\nalt+tab\r\ntype \"hi\"");
                if (c.Macros[2].Script != "{{CTRL}{C}}{{PAUSE:50}}{{ALT}{TAB}}hi" || main.Macros.ScriptText != c.Macros[2].Script) throw new Exception("script " + c.Macros[2].Script);
                if (c.Macros[2].Plain != main.Macros.PlainText) throw new Exception("the typed text was not kept");
                if (!main.Macros.PlainSummaryText.StartsWith("4 steps", StringComparison.Ordinal)) throw new Exception("summary " + main.Macros.PlainSummaryText);
                main.Macros.SetPlain("ctrl+c\r\nfoo bar");
                if (c.Macros[2].Script.IndexOf("{{?:", StringComparison.Ordinal) < 0) throw new Exception("an unknown line did not block the run: " + c.Macros[2].Script);
                if (main.Macros.PlainSummaryText.IndexOf("Line 2", StringComparison.Ordinal) < 0) throw new Exception("summary " + main.Macros.PlainSummaryText);
                main.Macros.RefreshPreview();
                if (main.Macros.ErrorCount == 0) throw new Exception("the parser saw no problem");
                main.Macros.SelectMacro(1);
                main.Macros.SelectMacro(2);
                if (main.Macros.PlainText != "ctrl+c\r\nfoo bar") throw new Exception("reselecting showed " + main.Macros.PlainText);
            });
            Step("the palette adds plain steps", () =>
            {
                main.Macros.SetPlain("type \"a\"");
                main.Macros.TextEditor.CaretIndex = main.Macros.PlainText.Length;
                main.Macros.Insert("{{ENTER}}");
                if (main.Macros.PlainText != "type \"a\"\r\nEnter" || c.Macros[2].Script != "a{{ENTER}}") throw new Exception("got " + main.Macros.PlainText + " / " + c.Macros[2].Script);
                main.Macros.SetPlain("ctrl+c\r\nctrl+v");
                main.Macros.TextEditor.Select(0, main.Macros.PlainText.Length);
                main.Macros.WrapInRepeat(2);
                if (main.Macros.PlainText != "repeat 2 times\r\nctrl+c\r\nctrl+v\r\nend repeat") throw new Exception("repeat gave " + main.Macros.PlainText);
                if (c.Macros[2].Script != "{{LOOP:2}}{{CTRL}{C}}{{CTRL}{V}}{{ENDLOOP}}") throw new Exception("repeat script " + c.Macros[2].Script);
                main.Macros.SetPlain("");
                main.Macros.AddTakeTurns(2);
                if (main.Macros.PlainText != "take turns\r\n\r\nor\r\n\r\nend turns") throw new Exception("take turns gave " + main.Macros.PlainText);
            });
            Step("key tiles show clean steps and edit the same macro", () =>
            {
                c.Settings.MacroEditor = EditorKinds.Tiles;
                c.MarkDirty(SaveParts.Settings);
                if (main.Macros.CurrentEditor != EditorKinds.Tiles) throw new Exception("the editor is " + main.Macros.CurrentEditor);
                main.Macros.SetPlain("ctrl+c\r\nwait 50ms\r\nalt+tab");
                string labels = string.Join("|", main.Macros.TileEditor.TileLabels);
                if (labels != "Ctrl + C|50 ms|Alt + Tab") throw new Exception("tiles " + labels);
                main.Macros.TileEditor.SelectTile(2);
                main.Macros.TileEditor.MoveSelected(-1);
                if (main.Macros.PlainText != "ctrl+c\r\nalt+tab\r\nwait 50ms" || c.Macros[2].Script != "{{CTRL}{C}}{{ALT}{TAB}}{{PAUSE:50}}") throw new Exception("move gave " + c.Macros[2].Script);
                main.Macros.TileEditor.MoveSelected(-1);
                if (main.Macros.PlainText != "alt+tab\r\nctrl+c\r\nwait 50ms") throw new Exception("second move gave " + main.Macros.PlainText);
                main.Macros.TileEditor.MoveSelected(1);
                main.Macros.Insert("{{ENTER}}");
                if (main.Macros.PlainText != "ctrl+c\r\nalt+tab\r\nEnter\r\nwait 50ms") throw new Exception("insert gave " + main.Macros.PlainText);
                c.Settings.MacroEditor = EditorKinds.Text;
                c.MarkDirty(SaveParts.Settings);
                if (main.Macros.CurrentEditor != EditorKinds.Text || main.Macros.PlainText != "ctrl+c\r\nalt+tab\r\nEnter\r\nwait 50ms") throw new Exception("switching back showed " + main.Macros.PlainText);
            });
            Step("recording keys makes one step per shortcut", () =>
            {
                var w = new KeyRecorderWindow(null);
                Prepare(w, 560, 360);
                w.Show();
                Settle(w);
                if (w.Delays != RecordDelays.Standard) throw new Exception("the recorder starts with " + w.Delays + " delays, not the saved standard ones");
                w.Delays = RecordDelays.None;
                w.Press(System.Windows.Input.Key.LeftCtrl, System.Windows.Input.Key.C);
                for (int i = 0; i < 3; i++) w.Press(System.Windows.Input.Key.Down);
                w.Press(System.Windows.Input.Key.LeftShift);
                w.Press(System.Windows.Input.Key.LeftAlt, System.Windows.Input.Key.S);
                w.Finish();
                if (w.Lines != "Ctrl+C\r\nDown 3 times\r\nShift\r\nAlt+S") throw new Exception("with no delays recorded " + w.Lines.Replace("\r\n", " | "));
                if (!MacroKit.Macros.PlainMacro.ToScript(w.Lines).Ok) throw new Exception("the recorded steps are not understood");
                if (c.Settings.RecordKeyDelays != RecordDelays.None) throw new Exception("the delay choice was not saved");
                w.Delays = RecordDelays.Standard;
                w.Finish();
                if (w.Lines != "Ctrl+C\r\nwait 50ms\r\nDown 3 times every 50ms\r\nwait 50ms\r\nShift\r\nwait 50ms\r\nAlt+S") throw new Exception("with standard delays recorded " + w.Lines.Replace("\r\n", " | "));
                if (!MacroKit.Macros.PlainMacro.ToScript(w.Lines).Ok) throw new Exception("the standard delays are not understood");
                w.Close();

                var real = new KeyRecorderWindow(null);
                Prepare(real, 560, 360);
                real.Show();
                Settle(real);
                real.Delays = RecordDelays.Real;
                real.PressAt(1000, System.Windows.Input.Key.LeftCtrl, System.Windows.Input.Key.C);
                real.PressAt(1254, System.Windows.Input.Key.LeftAlt, System.Windows.Input.Key.Tab);
                real.PressAt(2754, System.Windows.Input.Key.PrintScreen);
                real.PressAt(2756, System.Windows.Input.Key.Down);
                real.Finish();
                real.Delays = RecordDelays.Standard;
                real.Close();
                string prtsc = MacroKit.Macros.PlainMacro.KeysLine(new ushort[] { 0x2C });
                string expected = "Ctrl+C\r\nwait 250ms\r\nAlt+Tab\r\nwait 1.5s\r\n" + prtsc + "\r\nDown";
                if (real.Lines != expected) throw new Exception("with real-time delays recorded " + real.Lines.Replace("\r\n", " | ") + ", expected " + expected.Replace("\r\n", " | "));
                if (!MacroKit.Macros.PlainMacro.ToScript(real.Lines).Ok) throw new Exception("the real-time steps are not understood");
            });
            Check("with no editor chosen yet, macros are typed", () => EditorKinds.Normal("") == EditorKinds.Text);
            Step("settings and macros are written and read back", () =>
            {
                c.Settings.Playback.Speed = 2.5;
                c.Settings.RecordHotkey = "Ctrl+Alt+9";
                c.MarkDirty(SaveParts.Settings | SaveParts.Macros);
                if (!c.Flush()) throw new Exception("saving failed: " + c.LastStatus);
                var again = new Storage(data);
                AppSettings s = again.LoadSettings();
                if (s.Playback.Speed != 2.5 || s.RecordHotkey != "Ctrl+Alt+9") throw new Exception("settings did not round-trip");
                MacroDef m = again.LoadMacros().FirstOrDefault(x => x.Id == c.Macros[2].Id);
                if (m == null || m.Script != c.Macros[2].Script || m.Script.Length == 0 || m.Plain != c.Macros[2].Plain || m.Plain.Length == 0) throw new Exception("macro did not round-trip");
                c.Settings.RecordHotkey = "Ctrl+Shift+Alt+R";
                c.MarkDirty(SaveParts.Settings);
                c.Flush();
            });
            Step("hotkey box shows and reports a combination", () =>
            {
                var box = new HotkeyBox(true);
                box.SetText("ctrl+alt+1");
                if (box.Value.ToString() != "Ctrl+Alt+1") throw new Exception("shows " + box.Value);
                var custom = new HotkeyBox(false);
                custom.SetText("Ctrl+Shift+Esc");
                if (custom.Keys().Count != 3) throw new Exception("keys: " + custom.Keys().Count);
            });
            Check("number boxes keep to their range", () =>
            {
                var box = new NumberBox(5, 1, 100);
                box.Text = "500";
                if (box.Value != 100) return false;
                box.Text = "abc";
                return box.Value == 100;
            });
            Check("switching tabs shows exactly one page", () =>
            {
                main.SelectTab(1);
                Settle(main);
                int visible = new FrameworkElement[] { main.Recorder.Root, main.Phrases.Root, main.Macros.Root, main.Settings.Root }.Count(p => p.Visibility == Visibility.Visible);
                return visible == 1 && main.Phrases.Root.Visibility == Visibility.Visible;
            });
            Check("theme switches between light and dark", () =>
            {
                Theme.Apply("Dark");
                bool dark = Theme.IsDark;
                Theme.Apply("Light");
                return dark && !Theme.IsDark;
            });
            Check("picking or choosing a window keeps the program only and shows the title as a hint", () =>
            {
                var editor = new WindowMatchEditor(c);
                var match = new WindowMatch { ProcessName = "old.exe", TitleContains = "old title" };
                editor.Bind(match, null);
                editor.ApplyWindow(new WindowInfo { ProcessName = "EXCEL.EXE", Title = "Budget 2026 - Excel", Handle = new IntPtr(5) });
                return match.ProcessName == "EXCEL.EXE" && match.TitleContains == "" && editor.HintText.Contains("Budget 2026 - Excel") && editor.HintText.Contains("title filter")
                    && editor.SummaryText.StartsWith("EXCEL.EXE") && !editor.DetailShown;
            });
            Check("the window chooser hides program and title until they are needed", () =>
            {
                var editor = new WindowMatchEditor(c);
                editor.Bind(new WindowMatch { ProcessName = "slack.exe" }, null);
                bool hiddenForProgram = !editor.DetailShown && editor.SummaryText.Contains("Any window of this program");
                editor.Bind(new WindowMatch { ProcessName = "slack.exe", TitleContains = "Tickets" }, null);
                bool shownForTitle = editor.DetailShown && editor.SummaryText.Contains("Tickets");
                editor.Bind(new WindowMatch(), null);
                bool empty = !editor.DetailShown && editor.SummaryText.StartsWith("No window chosen yet");
                return hiddenForProgram && shownForTitle && empty;
            });
            Check("the administrator warning appears only for an elevated window when Macro Kit is not elevated", () =>
            {
                var elevated = new WindowInfo { IsElevated = true };
                var normal = new WindowInfo { IsElevated = false };
                return AppController.ElevationWarning(elevated, false) == AppController.ElevationMessage
                    && AppController.ElevationWarning(elevated, true) == null
                    && AppController.ElevationWarning(normal, false) == null
                    && AppController.ElevationWarning(null, false) == null
                    && AppController.ElevationMessage.StartsWith("This window runs as administrator");
            });
            Check("global hotkeys are released while a hotkey box captures, and come back when the last one lets go", () =>
            {
                c.SuspendHotkeys();
                c.SuspendHotkeys();
                bool two = c.HotkeysSuspended;
                c.ResumeHotkeys();
                bool one = c.HotkeysSuspended;
                c.ResumeHotkeys();
                c.ResumeHotkeys();   // an extra resume is harmless
                return two && one && !c.HotkeysSuspended;
            });
            Check("the repeat-a-key box takes one plain key", () => main.Macros.RepeatKeyIsSingleKey);
            Check("focusing the repeat count does not switch a macro to N times, typing a count does", () =>
            {
                main.SelectTab(2);
                main.Macros.SelectMacro(3);
                if (c.Macros[3].Repeat != RepeatMode.Once) return false;
                main.Macros.FocusRepeatCount();
                bool unchanged = c.Macros[3].Repeat == RepeatMode.Once;
                main.Macros.TypeRepeatCount("7");   // actually editing the count is what selects "times"
                bool typed = c.Macros[3].Repeat == RepeatMode.Times && c.Macros[3].RepeatTimes == 7;
                c.Macros[3].Repeat = RepeatMode.Once;
                c.Macros[3].RepeatTimes = 5;
                main.Macros.ReloadList();
                main.Macros.SelectMacro(0);
                return unchanged && typed;
            });
            Check("a session without input never uses the real data folder", () =>
            {
                string fresh = Program.FreshTestFolder();
                string real = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Macro Kit");
                bool apart = !fresh.StartsWith(real, StringComparison.OrdinalIgnoreCase) && fresh != Program.FreshTestFolder();
                return apart && Paths.IsOverridden && !Paths.DataRoot.StartsWith(real, StringComparison.OrdinalIgnoreCase);
            });
            Check("restart options are read from the environment and the start-hidden flag is one-shot", () =>
            {
                string noInput = Environment.GetEnvironmentVariable("MK_NO_INPUT"), hidden = Environment.GetEnvironmentVariable("MK_START_HIDDEN");
                try
                {
                    Environment.SetEnvironmentVariable("MK_NO_INPUT", "1");
                    Environment.SetEnvironmentVariable("MK_START_HIDDEN", "1");
                    Options o = Options.Parse(new[] { "--restart-after", "1", "2" });
                    return o.NoInput && o.StartInTray && o.FromRestart;
                }
                finally
                {
                    Environment.SetEnvironmentVariable("MK_NO_INPUT", noInput);
                    Environment.SetEnvironmentVariable("MK_START_HIDDEN", hidden);
                }
            });
            Check("changelog is embedded and matches the version", () =>
            {
                string text = ReleaseNotes.Read();
                return text.Contains("## " + Release.Version + " - ") && AppIdentity.Version == Release.Version;
            });
        }

        static void RenderPills(AppShell shell, AppController c, string folder, string suffix)
        {
            var now = DateTime.Now;
            var states = new List<KeyValuePair<string, ActivityInfo>>
            {
                new KeyValuePair<string, ActivityInfo>("macro", new ActivityInfo { Kind = ActivityKind.Macro, Name = "Copy, switch, paste, next row", Pass = 3, TotalPasses = 25, StepIndex = 5, StepCount = 10, Message = "Switching to Chrome" }),
                new KeyValuePair<string, ActivityInfo>("macro-pause", new ActivityInfo { Kind = ActivityKind.Macro, Name = "Copy, switch, paste, next row", Pass = 3, TotalPasses = 25, StepIndex = 6, StepCount = 10, Message = "Wait 90000 ms", WaitEndsUtc = DateTime.UtcNow.AddSeconds(84.5) }),
                new KeyValuePair<string, ActivityInfo>("macro-continuous", new ActivityInfo { Kind = ActivityKind.Macro, Name = "Paste ten times", Pass = 12, TotalPasses = 0, StepIndex = 2, StepCount = 2 }),
                new KeyValuePair<string, ActivityInfo>("playing", new ActivityInfo { Kind = ActivityKind.Playing, Name = "Login steps", Speed = 2, Pass = 1, TotalPasses = 3, ElapsedMs = 2100, DurationMs = 4200 }),
                new KeyValuePair<string, ActivityInfo>("recording", new ActivityInfo { Kind = ActivityKind.Recording, Name = "Recording", Started = now.AddSeconds(-12) }),
                new KeyValuePair<string, ActivityInfo>("recording-admin", new ActivityInfo { Kind = ActivityKind.Recording, Name = "Recording", Started = now.AddSeconds(-4), Warning = AppController.ElevationMessage }),
                new KeyValuePair<string, ActivityInfo>("picking", new ActivityInfo { Kind = ActivityKind.Picking, Name = "Pick a window", Candidate = new WindowInfo { Title = "Orders - Chrome", ProcessName = "Chrome.exe", Handle = new IntPtr(1) } })
            };
            foreach (var state in states)
            {
                var pair = state;
                Step("render pill " + pair.Key + " (" + suffix + ")", () =>
                {
                    shell.Pill.Render(pair.Value, null, false);
                    RenderFloating(shell.Pill, Path.Combine(folder, "7-pill-" + pair.Key + "-" + suffix + ".png"));
                });
            }
            Step("render pill notice (" + suffix + ")", () =>
            {
                shell.Pill.Flash("Can't start", "“Broken example” has an error. Line 1: Unknown command “FOO”.", "Bad");
                RenderFloating(shell.Pill, Path.Combine(folder, "7-pill-notice-" + suffix + ".png"));
            });
            Step("render pill done (" + suffix + ")", () =>
            {
                shell.Pill.Render(new ActivityInfo(), "“Copy, switch, paste, next row” finished (25 passes).", false);
                RenderFloating(shell.Pill, Path.Combine(folder, "7-pill-done-" + suffix + ".png"));
            });
            Step("render pill error (" + suffix + ")", () =>
            {
                shell.Pill.Render(new ActivityInfo(), "Can't find the window to run in (Chrome.exe, title contains “Orders”). Open it and try again.", true);
                RenderFloating(shell.Pill, Path.Combine(folder, "7-pill-error-" + suffix + ".png"));
            });
            Step("render how-to guide (" + suffix + ")", () =>
            {
                HowToWindow guide = HowToWindow.Show(shell.Main, "pictures");
                try { RenderFloating(guide, Path.Combine(folder, "8-how-to-pictures-" + suffix + ".png")); }
                finally { guide.Close(); }
            });
            Step("render Upgrade to Pro (" + suffix + ")", () =>
            {
                LicenseInfo licenseWas = Edition.License;
                Edition.Set(null);
                ProUpgradeWindow w = ProUpgradeWindow.Show(shell.Main, c);
                try { RenderFloating(w, Path.Combine(folder, "8-upgrade-to-pro-" + suffix + ".png")); }
                finally { w.Close(); Edition.Set(licenseWas); }
            });
            Step("render license key window (" + suffix + ")", () =>
            {
                var w = new LicenseWindow(shell.Main, c);
                try { RenderFloating(w, Path.Combine(folder, "8-license-key-" + suffix + ".png")); if (suffix == "light") AuditPage(w, "the license key window"); }
                finally { w.Close(); }
            });
            Step("render recorder bar (" + suffix + ")", () =>
            {
                shell.RecorderBar.Render(new ActivityInfo { Kind = ActivityKind.Recording, Name = "Recording", Started = now.AddSeconds(-12) });
                RenderFloating(shell.RecorderBar, Path.Combine(folder, "7-recorder-bar-" + suffix + ".png"));
                if (suffix == "light") AuditPage(shell.RecorderBar, "the recorder bar");
                shell.RecorderBar.Hide();
            });
            Step("render pill shown for moving (" + suffix + ")", () =>
            {
                shell.Pill.ShowForMoving(shell.Main);
                RenderFloating(shell.Pill, Path.Combine(folder, "7-pill-moving-" + suffix + ".png"));
                shell.Pill.EndMoving();
            });
        }

        // ------------------------------------------------------------------ capturing

        static void Prepare(Window w, int width, int height)
        {
            w.WindowStyle = WindowStyle.None;
            w.ResizeMode = ResizeMode.NoResize;
            w.ShowInTaskbar = false;
            w.ShowActivated = false;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = 0; w.Top = 0;
            w.MinWidth = 0; w.MinHeight = 0;
            w.Width = width; w.Height = height;
        }

        static void RenderFloating(Window w, string file)
        {
            if (!w.IsVisible) w.Show();
            // The status popup sizes itself only while it is showing (as the app shows it, through Reveal), so a popup rendered
            // while hidden kept its last size, and the first render of a pass could come out at the size of the state before it.
            var pill = w as RunPill;
            if (pill != null) pill.PlaceChanged();
            Settle(w);
            Capture(w, file);
        }

        static void Pump()
        {
            Dispatcher d = Dispatcher.CurrentDispatcher;
            for (int i = 0; i < 3; i++)
            {
                d.Invoke(DispatcherPriority.Loaded, new Action(() => { }));
                d.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
            }
        }

        static void Settle(Window w)
        {
            Pump();
            w.UpdateLayout();
            Pump();
            w.UpdateLayout();
        }

        // ------------------------------------------------------------------ page audits

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (DependencyObject d in Descendants(child)) yield return d;
            }
        }

        /// <summary>Something to find an element by in a failure line: its tooltip, tag or text.</summary>
        static string Describe(FrameworkElement e)
        {
            string hint = e.ToolTip as string;
            if (string.IsNullOrEmpty(hint)) hint = e.Tag as string;
            if (string.IsNullOrEmpty(hint) && e is System.Windows.Controls.TextBox) hint = ((System.Windows.Controls.TextBox)e).Text;
            if (string.IsNullOrEmpty(hint))
            {
                var parent = VisualTreeHelper.GetParent(e) as FrameworkElement;
                for (int up = 0; parent != null && up < 4 && string.IsNullOrEmpty(hint); up++, parent = VisualTreeHelper.GetParent(parent) as FrameworkElement)
                    hint = Descendants(parent).OfType<System.Windows.Controls.TextBlock>().Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t) && t.Length > 2);
            }
            hint = (hint ?? "").Replace("\n", " ");
            return e.GetType().Name + (e.Name.Length > 0 ? "#" + e.Name : "") + " (" + (hint.Length > 40 ? hint.Substring(0, 40) + "…" : hint) + ")";
        }

        /// <summary>
        /// Every control a person can Tab to must have a screen-reader name, and no visible wrapped paragraph may run past
        /// Ui.MaxParaLength characters (longer help belongs behind an ⓘ button). Lines in item lists hold the person's own data.
        /// </summary>
        static void AuditPage(Window w, string page)
        {
            var unnamed = new List<string>();
            var longText = new List<string>();
            foreach (DependencyObject d in Descendants(w))
            {
                var c = d as System.Windows.Controls.Control;
                if (c != null && c.IsVisible && c.IsEnabled && c.Focusable && System.Windows.Input.KeyboardNavigation.GetIsTabStop(c)
                    && !(c is System.Windows.Controls.ScrollViewer) && !(c is System.Windows.Controls.ListBoxItem) && !(c is System.Windows.Controls.ComboBoxItem)
                    && !(c is System.Windows.Controls.Primitives.Thumb) && !(c is System.Windows.Controls.Primitives.RepeatButton) && !(c is System.Windows.Controls.Frame)
                    && c.TemplatedParent == null)
                {
                    var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(c);
                    string name = peer == null ? "" : peer.GetName();
                    if (string.IsNullOrWhiteSpace(name)) unnamed.Add(Describe(c));
                }
                var t = d as System.Windows.Controls.TextBlock;
                if (t != null && t.IsVisible && t.TextWrapping != TextWrapping.NoWrap && (t.Text ?? "").Length > Ui.MaxParaLength
                    && t.Text.IndexOf((char)0x200B) < 0   // a folder path, not prose
                    && !Ancestors(t).Any(a => a is System.Windows.Controls.ListBoxItem || a is System.Windows.Controls.Primitives.TextBoxBase))
                    longText.Add("[" + t.Text.Length + "] " + t.Text.Substring(0, 50) + "…");
            }
            Check("every control you can Tab to on " + page + " has a screen-reader name", () =>
            {
                if (unnamed.Count > 0) throw new InvalidOperationException(unnamed.Count + " unnamed: " + string.Join("; ", unnamed.Distinct().Take(12)));
                return true;
            });
            Check("no paragraph on " + page + " runs past " + Ui.MaxParaLength + " characters", () =>
            {
                if (longText.Count > 0) throw new InvalidOperationException(string.Join("; ", longText.Distinct().Take(8)));
                return true;
            });
        }

        static IEnumerable<DependencyObject> Ancestors(DependencyObject d)
        {
            for (DependencyObject p = VisualTreeHelper.GetParent(d); p != null; p = VisualTreeHelper.GetParent(p)) yield return p;
        }

        /// <summary>
        /// 1.13.3: the pictures in the how-to guides, the place each guide is about outlined in red. They are made from the self
        /// test's own made-up macros. When the screens they show change, copy them from the "how-to" folder into
        /// src\App\HowToImages; the build puts them in the app.
        /// </summary>
        static void RenderHowToPictures(MainWindow main, string folder, string suffix)
        {
            Directory.CreateDirectory(folder);
            MacrosTab macros = main.Macros;
            bool all = macros.AllCommandsShown;
            LicenseInfo license = Edition.License;
            Edition.Set(new LicenseInfo { Serial = 1, Issued = new DateTime(2026, 11, 17), Name = "Sample" });   // the Pro groups as they look in use
            double height = main.Height;
            try
            {
                main.SelectTab(2);
                macros.SelectMacro(0);
                macros.ToggleStreamDeck(false);
                macros.ToggleOptions(false);
                macros.ToggleAllCommands(false);
                Settle(main);
                macros.ScrollEditorToTop();
                Shot(main, Path.Combine(folder, "commands-" + suffix + ".png"), new[] { macros.StepsCard }, macros.AllCommandsLink);
                main.Height = 1500;
                foreach (string topic in HowToGuide.GroupTopics.Values.Concat(new[] { "where", "schedule" }))
                {
                    FrameworkElement[] marks = macros.Reveal(topic, false);
                    Settle(main);
                    macros.ScrollEditorToTop();
                    Shot(main, Path.Combine(folder, topic + "-" + suffix + ".png"), macros.RevealFrame(topic), marks);
                    macros.ToggleOptions(false);
                    macros.ToggleAllCommands(false);   // so the options under the steps are in view for the next one
                }
            }
            finally
            {
                Edition.Set(license);
                main.Height = height;
                macros.SearchCommands("");
                macros.ToggleAllCommands(all);
                macros.ToggleOptions(false);
                Settle(main);
            }
        }

        /// <summary>A picture of part of a window: <paramref name="frame"/> and what is outlined, with a little room around them.</summary>
        static void Shot(Window w, string file, FrameworkElement[] frame, params FrameworkElement[] marks)
        {
            var content = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
            var shown = new List<Highlight>();
            foreach (FrameworkElement m in marks) { Highlight h = Highlight.Add(m); if (h != null) shown.Add(h); }
            try
            {
                Settle(w);
                Rect area = Rect.Empty;
                foreach (FrameworkElement f in frame.Concat(marks))
                    if (f != null && f.IsVisible) area.Union(f.TransformToAncestor(content).TransformBounds(new Rect(f.RenderSize)));
                if (area.IsEmpty) throw new InvalidOperationException("Nothing to take a picture of for " + Path.GetFileName(file));
                area.Inflate(10, 10);
                area.Intersect(new Rect(0, 0, content.ActualWidth, content.ActualHeight));
                Capture(w, file, area);
            }
            finally { foreach (Highlight h in shown) h.Remove(); }
        }

        static void Capture(Window w, string file, Rect? part = null, double scale = 1)
        {
            var content = (FrameworkElement)VisualTreeHelper.GetChild(w, 0);
            Rect area = part ?? new Rect(0, 0, content.ActualWidth, content.ActualHeight);
            area = new Rect(Math.Floor(area.X), Math.Floor(area.Y), Math.Ceiling(area.Width), Math.Ceiling(area.Height));
            int width = (int)area.Width, height = (int)area.Height;
            if (width <= 0 || height <= 0) throw new InvalidOperationException("The window has no size yet.");
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                var rect = new Rect(0, 0, width, height);
                dc.DrawRectangle(w.Background, null, rect);
                dc.DrawRectangle(new VisualBrush(content)
                {
                    Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
                    ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area, ViewportUnits = BrushMappingMode.Absolute, Viewport = rect
                }, null, rect);
            }
            var bitmap = new RenderTargetBitmap((int)Math.Round(width * scale), (int)Math.Round(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            width = bitmap.PixelWidth; height = bitmap.PixelHeight;
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(file)) encoder.Save(stream);
            report.Add("shot " + Path.GetFileName(file) + " " + width + "x" + height);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MacroKit.Core;

namespace MacroKit.App
{
    /// <summary>
    /// 1.14.0: Pictures › Select area…. Each monitor gets a window on top of everything showing a still copy of that monitor,
    /// and you drag a box around the button or icon, any size and shape of rectangle, to save it as a picture. Esc, a
    /// right-click or switching to another app cancels. What is saved is cut from that still copy, so it is exactly what was shown.
    /// </summary>
    internal sealed class AreaPicker : Window
    {
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
        const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

        /// <summary>Every monitor together, in physical pixels (the app is PerMonitorV2 DPI aware).</summary>
        public static Int32Rect VirtualScreen
        {
            get
            {
                return new Int32Rect(GetSystemMetrics(SM_XVIRTUALSCREEN), GetSystemMetrics(SM_YVIRTUALSCREEN),
                    GetSystemMetrics(SM_CXVIRTUALSCREEN), GetSystemMetrics(SM_CYVIRTUALSCREEN));
            }
        }

        readonly Int32Rect bounds;
        readonly Canvas canvas = new Canvas { Background = Brushes.Transparent, Cursor = Cursors.Cross };
        readonly Path dim = new Path { Fill = new SolidColorBrush(Color.FromArgb(0x88, 0, 0, 0)), IsHitTestVisible = false };
        readonly Rectangle outline = new Rectangle { Stroke = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)), StrokeThickness = 2, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        readonly TextBlock size = new TextBlock { Foreground = Brushes.White, FontSize = 12, Margin = new Thickness(6, 2, 6, 2) };
        readonly Border sizeTag;
        readonly Border banner;
        Point? start;
        Rect selection = Rect.Empty;


        readonly Session session;
        readonly PixelImage shot;   // this monitor's still copy

        AreaPicker(PixelImage shot, Int32Rect bounds, string prompt, ScreenPoint cursor, Session session)
        {
            this.bounds = bounds;
            this.session = session;
            this.shot = shot;
            Title = "Select an area";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000; Top = -32000; Width = 100; Height = 100;   // moved to cover every screen as soon as it has a handle
            Background = Brushes.Black;
            UseLayoutRounding = true;

            var picture = new Image { Source = shot.ToBitmap(), Stretch = Stretch.Fill, IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
            sizeTag = new Border { Background = new SolidColorBrush(Color.FromArgb(0xDD, 0x20, 0x20, 0x20)), CornerRadius = new CornerRadius(4), Child = size, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            banner = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x20, 0x20, 0x20)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 8, 14, 8),
                IsHitTestVisible = false,
                Visibility = prompt == null ? Visibility.Collapsed : Visibility.Visible,   // only on the screen with the pointer
                Child = new TextBlock { Text = prompt ?? "", Foreground = Brushes.White, FontSize = 14, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 }
            };
            canvas.Children.Add(dim);
            canvas.Children.Add(outline);
            canvas.Children.Add(sizeTag);
            canvas.Children.Add(banner);
            var grid = new Grid();
            grid.Children.Add(picture);
            grid.Children.Add(canvas);
            Content = grid;

            SourceInitialized += (s, e) => Cover();
            DpiChanged += (s, e) => Dispatcher.BeginInvoke(new Action(Cover));
            Loaded += (s, e) =>
            {
                Cover();
                UpdateDim();
                // The banner sits near the top, above where the pointer is, so it shows on the screen you are looking at.
                banner.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double scale = Scale;
                double cx = (cursor.X - bounds.X) / scale, cy = (cursor.Y - bounds.Y) / scale;
                Canvas.SetLeft(banner, Math.Max(8, Math.Min(canvas.ActualWidth - banner.DesiredSize.Width - 8, cx - banner.DesiredSize.Width / 2)));
                Canvas.SetTop(banner, Math.Max(8, Math.Min(canvas.ActualHeight - banner.DesiredSize.Height - 8, cy - 140)));
            };
            canvas.SizeChanged += (s, e) => UpdateDim();
            canvas.MouseLeftButtonDown += (s, e) =>
            {
                start = e.GetPosition(canvas);
                selection = new Rect(start.Value, start.Value);
                canvas.CaptureMouse();
                foreach (AreaPicker p in session.Pickers) p.banner.Visibility = Visibility.Collapsed;
                Update();
            };
            canvas.MouseMove += (s, e) =>
            {
                if (start == null) return;
                selection = new Rect(start.Value, e.GetPosition(canvas));
                Update();
            };
            canvas.MouseLeftButtonUp += (s, e) =>
            {
                if (start == null) return;
                canvas.ReleaseMouseCapture();
                selection = new Rect(start.Value, e.GetPosition(canvas));
                start = null;
                Int32Rect px = ToPixels(selection);
                if (px.Width < PixelImage.MinSide || px.Height < PixelImage.MinSide)
                {
                    // A click without a drag: show the instructions again, on this screen.
                    selection = Rect.Empty;
                    AreaPicker withText = session.Pickers.Find(p => ((TextBlock)p.banner.Child).Text.Length > 0);
                    if (withText != null) ShowBanner(((TextBlock)withText.banner.Child).Text);
                    Update();
                    return;
                }
                session.Finish(px, this);
            };
            MouseRightButtonUp += (s, e) => session.Finish(null);
            KeyDown += (s, e) => { if (e.Key == Key.Escape) session.Finish(null); };
            Closed += (s, e) => session.Finish(null);   // Alt+F4 and the like
            // Switching to another app (Alt+Tab, a click on a taskbar) cancels, once a picker has been in front. Going from one
            // screen's picker to another's does not: the check waits until the other one has been activated.
            Activated += (s, e) => session.WasActive = true;
            Deactivated += (s, e) => Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (session.WasActive && !session.Done && !session.Pickers.Exists(p => p.IsActive || p.start != null)) session.Finish(null);
            }));
        }

        /// <summary>
        /// Shows the picker over a still copy of the screens (<paramref name="shot"/>, which covers <paramref name="bounds"/>) and
        /// waits for a box to be dragged. Null when it was cancelled.
        /// </summary>
        public static PixelImage Pick(Func<Int32Rect, PixelImage> capture, string prompt, ScreenPoint cursor, out Int32Rect area)
        {
            area = Int32Rect.Empty;
            // 1.14.0 fix: every monitor is copied on its own and gets its own picker. Copying all the screens as one rectangle cut
            // the copy off at 7680 pixels wide, and one window stretched across screens of different scaling, so on a wide desk
            // the still copy came out stretched and the windows seemed to jump.
            var session = new Session();
            foreach (Int32Rect monitor in Monitors(VirtualScreen))
            {
                PixelImage slice = capture(monitor);
                if (slice == null || slice.Width != monitor.Width || slice.Height != monitor.Height) continue;   // a screen that can't be read
                bool here = cursor.X >= monitor.X && cursor.X < monitor.X + monitor.Width && cursor.Y >= monitor.Y && cursor.Y < monitor.Y + monitor.Height;
                session.Pickers.Add(new AreaPicker(slice, monitor, here ? prompt : null, cursor, session));
            }
            if (session.Pickers.Count == 0) return null;
            if (!session.Pickers.Exists(p => p.banner.Visibility == Visibility.Visible)) session.Pickers[0].ShowBanner(prompt);
            foreach (AreaPicker p in session.Pickers) p.Show();
            (session.Pickers.Find(p => p.banner.Visibility == Visibility.Visible) ?? session.Pickers[0]).Activate();
            Dispatcher.PushFrame(session.Frame);
            if (session.Result == null || session.Chosen == null) return null;
            area = session.Result.Value;
            AreaPicker from = session.Chosen;
            return from.shot.Crop(area.X - from.bounds.X, area.Y - from.bounds.Y, area.Width, area.Height);
        }

        /// <summary>
        /// Self-test: opens a picker on every monitor (over blank copies), waits until they are placed, and returns what is wrong:
        /// a picker not exactly on its monitor, or not one physical pixel per pixel of its copy. Then it cancels them.
        /// </summary>
        internal static List<string> CheckCover(Func<Int32Rect, PixelImage> capture)
        {
            var problems = new List<string>();
            var session = new Session();
            foreach (Int32Rect monitor in Monitors(VirtualScreen))
            {
                PixelImage slice = capture(monitor);
                if (slice == null || slice.Width != monitor.Width || slice.Height != monitor.Height)
                {
                    problems.Add("the copy of " + monitor.X + "," + monitor.Y + " " + monitor.Width + "x" + monitor.Height + " came out " + (slice == null ? "empty" : slice.Width + "x" + slice.Height));
                    continue;
                }
                session.Pickers.Add(new AreaPicker(slice, monitor, session.Pickers.Count == 0 ? "Self test" : null, new ScreenPoint(monitor.X, monitor.Y), session));
            }
            if (session.Pickers.Count == 0) { problems.Add("no monitors"); return problems; }
            foreach (AreaPicker p in session.Pickers) p.Show();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                foreach (AreaPicker p in session.Pickers)
                {
                    Rect r;
                    Int32Rect b = p.bounds;
                    if (!NativeUi.TryGetRect(p, out r)) { problems.Add("no rectangle for " + b); continue; }
                    if (Math.Abs(r.X - b.X) > 1 || Math.Abs(r.Y - b.Y) > 1 || Math.Abs(r.Width - b.Width) > 1 || Math.Abs(r.Height - b.Height) > 1)
                        problems.Add("picker for " + b.X + "," + b.Y + " " + b.Width + "x" + b.Height + " sits at " + r);
                    double dpi = VisualTreeHelper.GetDpi(p).DpiScaleX;
                    if (Math.Abs(p.Scale - dpi) > 0.02) problems.Add("picker for " + b.X + "," + b.Y + " draws " + p.Scale.ToString("0.00") + " pixels per unit on a " + dpi.ToString("0.00") + " screen");
                }
                session.Finish(null);
            };
            timer.Start();
            Dispatcher.PushFrame(session.Frame);
            return problems;
        }

        /// <summary>The monitors, in physical pixels, clipped to <paramref name="bounds"/>.</summary>
        static List<Int32Rect> Monitors(Int32Rect bounds)
        {
            var list = new List<Int32Rect>();
            foreach (System.Windows.Forms.Screen screen in System.Windows.Forms.Screen.AllScreens)
            {
                System.Drawing.Rectangle b = screen.Bounds;
                int x0 = Math.Max(b.Left, bounds.X), y0 = Math.Max(b.Top, bounds.Y);
                int x1 = Math.Min(b.Right, bounds.X + bounds.Width), y1 = Math.Min(b.Bottom, bounds.Y + bounds.Height);
                if (x1 > x0 && y1 > y0) list.Add(new Int32Rect(x0, y0, x1 - x0, y1 - y0));
            }
            return list;
        }

        /// <summary>The pickers shown together: the first to finish (a box, Esc, a right-click, another app) closes them all.</summary>
        sealed class Session
        {
            public readonly List<AreaPicker> Pickers = new List<AreaPicker>();
            public readonly DispatcherFrame Frame = new DispatcherFrame();
            public Int32Rect? Result;
            public AreaPicker Chosen;   // the screen the box was dragged on
            public bool Done, WasActive;

            public void Finish(Int32Rect? result, AreaPicker chosen = null)
            {
                if (Done) return;
                Done = true;
                Result = result;
                Chosen = chosen;
                foreach (AreaPicker p in Pickers) { try { p.Close(); } catch (InvalidOperationException) { } }
                Frame.Continue = false;
            }
        }

        void ShowBanner(string prompt)
        {
            ((TextBlock)banner.Child).Text = prompt;
            banner.Visibility = Visibility.Visible;
        }

        // Physical pixels per WPF unit in this window (it covers the whole virtual screen, whatever its DPI).
        double Scale { get { return canvas.ActualWidth > 0 ? bounds.Width / canvas.ActualWidth : 1; } }

        void Cover() { NativeUi.SetBounds(this, bounds.X, bounds.Y, bounds.Width, bounds.Height); }

        Int32Rect ToPixels(Rect r)
        {
            double scale = Scale;
            int x0 = (int)Math.Round(r.Left * scale), y0 = (int)Math.Round(r.Top * scale);
            int x1 = (int)Math.Round(r.Right * scale), y1 = (int)Math.Round(r.Bottom * scale);
            x0 = Math.Max(0, Math.Min(bounds.Width, x0)); x1 = Math.Max(0, Math.Min(bounds.Width, x1));
            y0 = Math.Max(0, Math.Min(bounds.Height, y0)); y1 = Math.Max(0, Math.Min(bounds.Height, y1));
            return new Int32Rect(bounds.X + x0, bounds.Y + y0, x1 - x0, y1 - y0);
        }

        void UpdateDim()
        {
            var all = new Rect(0, 0, Math.Max(1, canvas.ActualWidth), Math.Max(1, canvas.ActualHeight));
            var g = new GeometryGroup { FillRule = FillRule.EvenOdd };
            g.Children.Add(new RectangleGeometry(all));
            if (!selection.IsEmpty && selection.Width > 0 && selection.Height > 0) g.Children.Add(new RectangleGeometry(selection));
            dim.Data = g;
        }

        void Update()
        {
            UpdateDim();
            bool any = !selection.IsEmpty;
            outline.Visibility = sizeTag.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            if (!any) return;
            Canvas.SetLeft(outline, selection.Left - 1);
            Canvas.SetTop(outline, selection.Top - 1);
            outline.Width = selection.Width + 2;
            outline.Height = selection.Height + 2;
            Int32Rect px = ToPixels(selection);
            bool tooBig = px.Width > PixelImage.MaxSide || px.Height > PixelImage.MaxSide;
            size.Text = px.Width + " × " + px.Height + " px" + (tooBig ? " (too big: " + PixelImage.MaxSide + " at most)" : "");
            size.Foreground = tooBig ? new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x80)) : Brushes.White;
            Canvas.SetLeft(sizeTag, selection.Left);
            Canvas.SetTop(sizeTag, selection.Bottom + 6 + 24 > canvas.ActualHeight ? Math.Max(0, selection.Top - 26) : selection.Bottom + 6);
        }
    }
}

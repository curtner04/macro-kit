using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using MacroKit.Core;

namespace MacroKit.App
{
    /// <summary>
    /// 1.14.0: Pictures › Select area…. A still copy of every screen fills a window on top of everything, and you drag a box
    /// around the button or icon, any size and shape of rectangle, to save it as a picture. Esc or a right-click cancels. What
    /// is saved is cut from that still copy, so it is exactly what was shown.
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

        /// <summary>The area dragged, in physical screen pixels; null when it was cancelled.</summary>
        public Int32Rect? Result { get; private set; }

        AreaPicker(PixelImage shot, Int32Rect bounds, string prompt, ScreenPoint cursor)
        {
            this.bounds = bounds;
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
                Child = new TextBlock { Text = prompt, Foreground = Brushes.White, FontSize = 14, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 }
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
                Activate();
                Focus();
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
                banner.Visibility = Visibility.Collapsed;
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
                    // A click without a drag: show the instructions again.
                    selection = Rect.Empty;
                    banner.Visibility = Visibility.Visible;
                    Update();
                    return;
                }
                Result = px;
                Close();
            };
            MouseRightButtonUp += (s, e) => Close();
            KeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
            // Alt+Tab away (or a click on another screen's taskbar) cancels, once it has been in front.
            bool wasActive = false;
            Activated += (s, e) => wasActive = true;
            Deactivated += (s, e) => { if (wasActive && IsVisible && start == null) Close(); };
        }

        /// <summary>
        /// Shows the picker over a still copy of the screens (<paramref name="shot"/>, which covers <paramref name="bounds"/>) and
        /// waits for a box to be dragged. Null when it was cancelled.
        /// </summary>
        public static Int32Rect? Pick(PixelImage shot, Int32Rect bounds, string prompt, ScreenPoint cursor)
        {
            var picker = new AreaPicker(shot, bounds, prompt, cursor);
            picker.ShowDialog();
            return picker.Result;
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

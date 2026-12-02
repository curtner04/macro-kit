using System;
using System.Windows;
using System.Windows.Media;
using MacroKit.Core;

namespace MacroKit.App
{
    /// <summary>
    /// 1.15.0: Macro Kit's own size (Settings › Behavior › Size, Ctrl + and Ctrl −), on top of Windows' display scaling.
    /// Windows' scale already applies by itself (the manifest declares PerMonitorV2), but a 4K screen left at 100% shows
    /// everything at its smallest; this makes Macro Kit bigger without changing the rest of Windows.
    /// Every window styled by <see cref="Theme.Style"/> gets the size as a LayoutTransform on its content, so its menus,
    /// tooltips and drop-downs (popups placed on it) grow with it. Dialogs also grow their fixed width and height; the main
    /// window keeps the size you gave it, and the Deck, status popup and recorder bar size themselves to their content.
    /// </summary>
    public static class UiZoom
    {
        static double scale = 1.0;

        /// <summary>The size in use now: 1 is 100%.</summary>
        public static double Scale { get { return scale; } }

        // The size each window was last given, so a change can grow or shrink its fixed width and height by the difference.
        static readonly DependencyProperty AppliedProperty = DependencyProperty.RegisterAttached("ZoomApplied", typeof(double), typeof(UiZoom), new PropertyMetadata(1.0));
        static readonly DependencyProperty ResizesProperty = DependencyProperty.RegisterAttached("ZoomResizes", typeof(bool), typeof(UiZoom), new PropertyMetadata(false));
        static readonly DependencyProperty AttachedProperty = DependencyProperty.RegisterAttached("ZoomAttached", typeof(bool), typeof(UiZoom), new PropertyMetadata(false));
        // The minimum size the window was made with (at 100%), so a size that had to be cut to fit the screen comes back whole.
        static readonly DependencyProperty BaseMinProperty = DependencyProperty.RegisterAttached("ZoomBaseMin", typeof(Size), typeof(UiZoom), new PropertyMetadata(Size.Empty));

        /// <summary>Uses <paramref name="value"/> for every open window and every window opened from now on.</summary>
        public static void Set(double value)
        {
            value = UiScales.Normal(value);
            if (Math.Abs(value - scale) < 0.001) return;
            scale = value;
            if (Application.Current == null) return;
            foreach (Window w in Application.Current.Windows) Apply(w);
        }

        /// <summary>
        /// Saves a new size chosen in Settings or with Ctrl + / Ctrl −. The windows follow through the controller's Edited event
        /// (see AppShell), which also covers an imported configuration.
        /// </summary>
        public static void Choose(AppController c, double value)
        {
            value = UiScales.Normal(value);
            if (Math.Abs(UiScales.Normal(c.Settings.UiScale) - value) < 0.001) return;
            c.Settings.UiScale = value;
            c.MarkDirty(SaveParts.Settings);
        }

        /// <summary>
        /// Called by <see cref="Theme.Style"/>. <paramref name="resizes"/>: the window's fixed width and height grow with the size
        /// (dialogs); false keeps them (the main window, whose size is the person's, and windows that size themselves).
        /// </summary>
        public static void Attach(Window window, bool resizes)
        {
            window.SetValue(ResizesProperty, resizes);
            if ((bool)window.GetValue(AttachedProperty)) return;
            window.SetValue(AttachedProperty, true);
            // Before the window is sized and placed (CenterOwner uses the grown size), after its constructor has set its content.
            window.SourceInitialized += (s, e) => Apply(window);
        }

        /// <summary>Gives <paramref name="window"/> the current size, if it was styled by Theme.Style.</summary>
        public static void Apply(Window window)
        {
            if (window == null || !(bool)window.GetValue(AttachedProperty)) return;
            var content = window.Content as FrameworkElement;
            if (content == null) return;
            double old = (double)window.GetValue(AppliedProperty);
            double now = scale;
            content.LayoutTransform = Math.Abs(now - 1.0) < 0.001 ? Transform.Identity : new ScaleTransform(now, now);
            window.SetValue(AppliedProperty, now);
            Size min = (Size)window.GetValue(BaseMinProperty);
            if (min.IsEmpty) { min = new Size(window.MinWidth, window.MinHeight); window.SetValue(BaseMinProperty, min); }
            double ratio = now / old;
            if (Math.Abs(ratio - 1.0) < 0.001) return;
            Rect work = SystemParameters.WorkArea;
            window.MinWidth = Math.Min(min.Width * now, work.Width);
            window.MinHeight = Math.Min(min.Height * now, work.Height);
            if (!(bool)window.GetValue(ResizesProperty)) return;
            SizeToContent fits = window.SizeToContent;
            if (!double.IsNaN(window.Width) && fits != SizeToContent.Width && fits != SizeToContent.WidthAndHeight)
                window.Width = Math.Min(window.Width * ratio, work.Width);
            if (!double.IsNaN(window.Height) && fits != SizeToContent.Height && fits != SizeToContent.WidthAndHeight)
                window.Height = Math.Min(window.Height * ratio, work.Height);
            if (!double.IsPositiveInfinity(window.MaxWidth)) window.MaxWidth = Math.Min(window.MaxWidth * ratio, work.Width);
            if (!double.IsPositiveInfinity(window.MaxHeight)) window.MaxHeight = Math.Min(window.MaxHeight * ratio, work.Height);
        }
    }
}

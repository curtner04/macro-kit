using System;

namespace MacroKit.Core
{
    /// <summary>
    /// 1.15.0: the sizes Macro Kit can be shown at (Settings › Behavior › Size, Ctrl + and Ctrl −), on top of Windows' display
    /// scaling. 1 is 100%. The windows themselves are scaled by MacroKit.App.UiZoom.
    /// </summary>
    public static class UiScales
    {
        /// <summary>The sizes Settings offers and Ctrl + / Ctrl − step through.</summary>
        public static readonly double[] Steps = { 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0 };
        public const double Smallest = 0.8, Largest = 2.0;

        /// <summary>A size from the settings file made safe: missing, zero or not a number is 100%; out of range is the nearest end.</summary>
        public static double Normal(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return 1.0;
            return Math.Round(Math.Max(Smallest, Math.Min(Largest, value)), 2);
        }

        /// <summary>The next size up (<paramref name="direction"/> above 0) or down (below 0) from <paramref name="current"/>; the same at either end.</summary>
        public static double Step(double current, int direction)
        {
            current = Normal(current);
            if (direction > 0)
            {
                foreach (double s in Steps) if (s > current + 0.001) return s;
                return Steps[Steps.Length - 1];
            }
            for (int i = Steps.Length - 1; i >= 0; i--) if (Steps[i] < current - 0.001) return Steps[i];
            return Steps[0];
        }

        /// <summary>The step nearest <paramref name="value"/> (for a size edited by hand in the settings file).</summary>
        public static int NearestStep(double value)
        {
            value = Normal(value);
            int best = 0;
            for (int i = 1; i < Steps.Length; i++) if (Math.Abs(Steps[i] - value) < Math.Abs(Steps[best] - value)) best = i;
            return best;
        }

        /// <summary>"125%".</summary>
        public static string Label(double value) { return Math.Round(Normal(value) * 100) + "%"; }
    }
}

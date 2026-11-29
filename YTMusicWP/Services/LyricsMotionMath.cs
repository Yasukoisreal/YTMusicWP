using System;
using System.Collections.Generic;

namespace YTMusicWP.Services
{
    /// <summary>
    /// Pure motion curves matching SimpMusic 2.6.0's Apple Music lyrics handover:
    /// FloatSpringSpec(dampingRatio = 0.9f, stiffness = 180f) and per-row delay schedule
    /// (50 ms step, scaled by 1 / 1.05 per row past the target line).
    /// </summary>
    public static class LyricsMotionMath
    {
        public const double SpringDampingRatio = 0.9;
        public const double SpringStiffness = 180.0;
        public const double SpringSettleMs = 680.0;
        public const double StaggerStepMs = 50.0;
        public const double FocusTransitionMs = 400.0;

        // Precomputed analytical constants for underdamped second-order unit step response (zeta = 0.9, k = 180)
        private static readonly double Omega0 = Math.Sqrt(SpringStiffness);
        private static readonly double ZetaFactor = Math.Sqrt(1.0 - SpringDampingRatio * SpringDampingRatio);
        private static readonly double OmegaD = Omega0 * ZetaFactor;
        private static readonly double Decay = SpringDampingRatio * Omega0;
        private static readonly double SinCoeff = SpringDampingRatio / ZetaFactor;

        public static double SpringProgress(double ms)
        {
            if (ms <= 0.0) return 0.0;
            if (ms >= SpringSettleMs) return 1.0;

            double t = ms / 1000.0;
            double envelope = Math.Exp(-Decay * t);
            double angle = OmegaD * t;
            double value = 1.0 - envelope * (Math.Cos(angle) + SinCoeff * Math.Sin(angle));
            if (value < 0.0) return 0.0;
            return value;
        }

        public static double ComputeStaggerDelayMs(int firstOnPage, int targetIndex, int rowIndex, IList<bool> rowVisible = null)
        {
            if (rowIndex <= firstOnPage) return 0.0;
            double delay = 0.0;
            double step = StaggerStepMs;
            for (int r = firstOnPage; r < rowIndex; r++)
            {
                if (rowVisible != null && r >= 0 && r < rowVisible.Count && !rowVisible[r])
                {
                    continue;
                }
                delay += step;
                if (r >= targetIndex)
                {
                    step /= 1.05;
                }
            }
            return delay;
        }

        public static double ComputeRowLagPx(double scrollDelta, double elapsedMs, double rowDelayMs)
        {
            if (Math.Abs(scrollDelta) <= 0.001 || rowDelayMs <= 0.0) return 0.0;
            double pMain = SpringProgress(elapsedMs);
            double pRow = SpringProgress(elapsedMs - rowDelayMs);
            return scrollDelta * (pMain - pRow);
        }

        public static double EaseOutCubic(double t)
        {
            if (t <= 0.0) return 0.0;
            if (t >= 1.0) return 1.0;
            double inv = 1.0 - t;
            return 1.0 - inv * inv * inv;
        }

        public static double Lerp(double from, double to, double t)
        {
            return from + (to - from) * t;
        }
    }
}

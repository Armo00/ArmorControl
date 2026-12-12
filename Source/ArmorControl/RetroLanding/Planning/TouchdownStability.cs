using System;
using System.Collections.Generic;
using UnityEngine;

namespace LandingPoc
{
    internal sealed class TouchdownStability
    {
        internal const double ObservationSeconds = 10;
        internal const double StableSeconds = 3;
        internal const double ToleranceDegrees = 1;
        private const double MaximumSampleGap = 0.25;
        private const double TimeTolerance = 1e-5;
        private const double UprightSettlingSeconds = 5;
        private static readonly double MinimumUpright = Math.Cos(30 * AttitudeGuidance.Degree);
        private static readonly double MinimumSettledUpright = Math.Cos(10 * AttitudeGuidance.Degree);
        private static readonly double MinimumDotSquared = Math.Pow(Math.Cos(ToleranceDegrees * AttitudeGuidance.Degree / 2), 2);

        private readonly struct Sample
        {
            internal readonly double Ut;
            internal readonly Quaternion Pose;

            internal Sample(double ut, Quaternion pose)
            {
                Ut = ut;
                Pose = pose;
            }
        }

        private readonly List<Sample> candidates = new List<Sample>();
        private double previousUt, observationStart;
        private bool stayedUpright;
        internal bool WindowSatisfied { get; private set; }
        internal bool UprightSatisfied { get; private set; }
        internal double ConsecutiveSeconds { get; private set; }

        internal void Reset()
        {
            ResetWindow();
            previousUt = double.NaN;
            observationStart = double.NaN;
            stayedUpright = UprightSatisfied = false;
        }

        internal void Begin(double now)
        {
            Reset();
            observationStart = now;
            stayedUpright = true;
        }

        private void ResetWindow()
        {
            candidates.Clear();
            ConsecutiveSeconds = 0;
            WindowSatisfied = false;
        }

        internal void Observe(double now, Quaternion pose, bool grounded, double upright)
        {
            double lengthSquared = LengthSquared(pose);
            bool usable = grounded && upright >= MinimumUpright && lengthSquared > 0 && !double.IsInfinity(lengthSquared);
            bool discontinuity = now < previousUt || now - previousUt > MaximumSampleGap;
            double elapsed = now - observationStart;
            // Allow the legs to settle into their load before tightening the upright limit.
            stayedUpright &= usable && !discontinuity &&
                (!double.IsNaN(previousUt) || elapsed == 0) &&
                (elapsed + TimeTolerance < UprightSettlingSeconds || upright >= MinimumSettledUpright);
            UprightSatisfied = stayedUpright && elapsed + TimeTolerance >= ObservationSeconds;
            if (!usable || discontinuity)
            {
                ResetWindow();
                previousUt = double.NaN;
            }
            if (!usable || now == previousUt) return;
            previousUt = now;
            if (WindowSatisfied) return;

            // Each surviving start has stayed within tolerance on every sample since it was recorded.
            int kept = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                var sample = candidates[i];
                if (WithinTolerance(sample.Pose, pose, lengthSquared))
                    candidates[kept++] = sample;
            }
            candidates.RemoveRange(kept, candidates.Count - kept);
            candidates.Add(new Sample(now, pose));
            ConsecutiveSeconds = now - candidates[0].Ut;
            if (ConsecutiveSeconds + TimeTolerance >= StableSeconds)
            {
                WindowSatisfied = true;
                candidates.Clear();
            }
        }

        private static bool WithinTolerance(Quaternion a, Quaternion b, double bLengthSquared)
        {
            double dot = (double)a.x * b.x + (double)a.y * b.y + (double)a.z * b.z + (double)a.w * b.w;
            return dot * dot >= MinimumDotSquared * LengthSquared(a) * bLengthSquared;
        }

        private static double LengthSquared(Quaternion value) =>
            (double)value.x * value.x + (double)value.y * value.y + (double)value.z * value.z + (double)value.w * value.w;
    }
}

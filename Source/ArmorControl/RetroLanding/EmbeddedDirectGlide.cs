using System;
using LandingPoc;
using UnityEngine;

namespace KspRetroLanding
{
    public sealed partial class KspLanding
    {
        private static Vector3d DirectGlideAim(Vector3d glide, TargetedRecovery active)
        {
            if (active.GlideHandoffWeight >= 1 || active.GlideIgnitionAim.sqrMagnitude < 0.5) return glide;
            return (glide * active.GlideHandoffWeight + active.GlideIgnitionAim * (1 - active.GlideHandoffWeight)).normalized;
        }

        private sealed class DirectGlideSampling
        {
            internal readonly FootprintAero[] Samples = new FootprintAero[DirectGlideAero.SampleCount];
            internal int Next;
            internal double Low, High, Roll, Altitude, Pressure;
            internal Vector3d Wind, Up;
            internal bool Gear;
            internal float Refresh;
            internal DirectGlideAero Ready;
        }

        private static bool MatchingGlideSamples(DirectGlideSampling capture, Flight flight, Settings config, double roll) =>
            capture != null && capture.Gear == flight.GearCommanded && capture.Roll == roll &&
            capture.Low == config.MinimumCoastPitch && capture.High == config.MaximumCoastPitch;

        private void CaptureDirectGlideAero(TargetedRecovery active, Flight flight,
            Vector3d up, Vector3d velocity, float now)
        {
            if (velocity.sqrMagnitude < 4 || !farCoast.CanSampleFootprint ||
                cfg.MinimumCoastPitch > cfg.CoastPitchAoaDegrees || cfg.CoastPitchAoaDegrees > cfg.MaximumCoastPitch)
                return;
            DirectGlideSampling capture = active.GlideSampling;
            if (!MatchingGlideSamples(capture, flight, cfg, rollDegrees))
            {
                capture = new DirectGlideSampling
                {
                    Low = cfg.MinimumCoastPitch, High = cfg.MaximumCoastPitch, Roll = rollDegrees,
                    Gear = flight.GearCommanded
                };
                active.GlideSampling = capture;
            }
            if (now < capture.Refresh) return;
            if (capture.Next == 0)
            {
                capture.Wind = velocity;
                capture.Up = up;
                capture.Altitude = Math.Max(0, flight.SeaLevelAltitude);
                capture.Pressure = active.Body.GetPressure(capture.Altitude);
            }

            var offsets = DirectGlideAero.SampleOffsets(capture.Next, capture.Low, capture.High);
            var retrograde = AttitudeCoordinates(-capture.Wind.normalized);
            var localUp = AttitudeCoordinates(capture.Up);
            var north = LocalNorth(capture.Up);
            var pointing = AttitudeGuidance.DirectGlidePointing(retrograde, localUp, north, offsets);
            var dorsal = new AttitudeGuidance().RollForward(pointing, localUp, north, capture.Roll, cfg.SampleSeconds);
            if (farCoast.TryFootprintAero(vessel, frame, capture.Wind, capture.Up, WorldDirection(pointing),
                capture.Altitude, capture.Pressure, out FootprintAero sample, WorldDirection(dorsal)))
            {
                capture.Samples[capture.Next++] = sample;
                if (capture.Next == capture.Samples.Length)
                {
                    capture.Ready = new DirectGlideAero(capture.Low, capture.High, capture.Samples);
                    capture.Next = 0;
                    capture.Refresh = now + 1.5f;
                }
            }
        }
    }
}

using System;

namespace LandingPoc
{
    internal sealed partial class BoostbackPreview
    {
        // Along-track error of the held glide and the universal time it was
        // measured at. The difference gives the rate at which the landing point
        // is travelling, which the lead compensation needs.
        private double lastAlongError = double.NaN, lastAlongUt = double.NaN, alongRate;
        private bool alongRateSampled;

        private void UpdateAlongRate(double alongError)
        {
            double now = Planetarium.GetUniversalTime();
            if (FootprintAtmosphere.Finite(lastAlongUt) && now > lastAlongUt + 0.05)
                alongRate = (alongError - lastAlongError) / (now - lastAlongUt);
            lastAlongError = alongError;
            lastAlongUt = now;
        }
        private void PlanDirectGlide(BoostbackPreviewResult output)
        {
            const double maximumStep = 4;
            GlideOffsets current = Bounded(input.RequestedGlideOffsets);
            var nominal = new GlideOffsets(input.DefaultAoa, 0);
            alongRateSampled = false;
            var held = Probe(current);
            // PositionTolerance describes the approach envelope. Use a smaller
            // deadband while there is still time to change the KSP ground track.
            double deadband = Math.Max(10, Math.Min(35, input.PositionTolerance * 0.0125));
            double improvement = Math.Max(5, deadband * 0.4);
            output.HeldGlideMiss = held?.Safe == true ? held.MissDistance : double.NaN;
            var best = held?.Safe == true ? held : null;
            string decision = "hold_direct_glide";
            bool inLocalWindow = input.Flight.Height > 0 && input.Flight.Height < 10000 && input.Flight.Vz < 0;
            bool local = input.KeepLocalApproach || (inLocalWindow && input.LocalApproachRadius > 0 &&
                best != null && best.MissDistance <= input.LocalApproachRadius);
            output.KeepingLocalApproach = local;

            double handoff = Math.Min(input.GlideHandoffWeight,
                GlideOffsets.HoldWeight(input.GlideTimeAvailable, Controller.Norm(current.Pitch, current.Yaw) / 20));
            // Near ignition the attitude used to be frozen outright. On the
            // 2026-11-28 flight that froze the aim at 4 km with a 33 m error,
            // which then grew to 177 m before the engine lit and left 143 m to
            // a powered phase that could only take back 35 m. Keep trimming,
            // but slow it down as ignition approaches instead of stopping.
            bool ignitionHandoff = handoff < 1 && !input.Settings.IgnitionAltitudeBlocked(input.Flight.Height);
            if (best == null)
            {
                if (!local)
                {
                    best = Probe(nominal);
                    decision = "direct_glide_nominal";
                }
                if (ignitionHandoff) decision = "direct_glide_ignition_handoff";
            }
            else if (ignitionHandoff)
            {
                Trim(Math.Max(0.5, maximumStep * handoff));
                decision = "direct_glide_ignition_handoff";
            }
            else if (held.MissDistance <= deadband)
            {
                decision = "hold_direct_glide";
            }
            else if (input.GlideCommandAge < 1.25)
            {
                decision = "hold_direct_glide_settling";
            }
            else
            {
                Trim(maximumStep);
                if (local)
                    decision = best != held ? "local_pitch_yaw_trim" : "hold_local_approach";
                else
                    decision = best != held ? "direct_glide_pitch_yaw" : "hold_direct_glide_no_better_candidate";
            }

            output.GlideDecision = best?.Safe == true ? decision : "no_safe_direct_glide";
            if (best?.Safe != true) return;
            if (inLocalWindow && input.LocalApproachRadius > 0 && best.MissDistance <= input.LocalApproachRadius)
                output.KeepingLocalApproach = true;
            SelectGlide(output, best);

            BoostbackApproach Probe(GlideOffsets offsets) =>
                Trace(null, 0, 0, offsets.Pitch, input.DefaultAtmosphere, directGlide: offsets);

            GlideOffsets Bounded(GlideOffsets offsets) => new GlideOffsets(
                Math.Max(input.MinimumAoa, Math.Min(input.MaximumAoa, offsets.Pitch)),
                Math.Max(-DirectGlideAero.YawLimit, Math.Min(DirectGlideAero.YawLimit, offsets.Yaw)));

            void Trim(double stepLimit)
            {
                if (held?.Safe != true) return;
                double speed = Controller.Norm(input.EastSpeed, input.NorthSpeed);
                double east = speed > 0.02 ? input.EastSpeed / speed : 0;
                double north = speed > 0.02 ? input.NorthSpeed / speed : 1;
                GlideOffsets error = InWindFrame(held);
                GlideOffsets pitchResponse = Response(true), yawResponse = Response(false);
                // Feed the correction the error the landing point will have
                // after the response delay, not the one it has now: on 041306
                // the point swept 177 m in 1.5 s while the AoA still demanded
                // more range, and the loop could not unwind in time.
                if (!alongRateSampled)
                {
                    UpdateAlongRate(error.Pitch);
                    alongRateSampled = true;
                }
                double alongLead = GlideOffsets.LeadAlong(error.Pitch, alongRate, 1.0);
                GlideOffsets delta = GlideOffsets.Correct(alongLead, error.Yaw, pitchResponse, yawResponse, stepLimit);
                var proposed = Bounded(new GlideOffsets(current.Pitch + delta.Pitch, current.Yaw + delta.Yaw));
                Consider(Probe(proposed));
                if (best == held)
                    Consider(Probe(GlideOffsets.Interpolate(current, proposed, 0.5)));

                GlideOffsets InWindFrame(BoostbackApproach a) =>
                    new GlideOffsets(a.MissEast * east + a.MissNorth * north, a.MissEast * north - a.MissNorth * east);

                GlideOffsets Response(bool pitch)
                {
                    const double probeStep = 2;
                    GlideOffsets positive = Evaluate(probeStep, out double plus);
                    GlideOffsets negative = Evaluate(-probeStep, out double minus);
                    double span = plus - minus;
                    return span > 0.1
                        ? new GlideOffsets((positive.Pitch - negative.Pitch) / span,
                            (positive.Yaw - negative.Yaw) / span)
                        : default;

                    GlideOffsets Evaluate(double step, out double movement)
                    {
                        double origin = pitch ? current.Pitch : current.Yaw;
                        var offsets = Bounded(pitch ? new GlideOffsets(origin + step, current.Yaw) :
                            new GlideOffsets(current.Pitch, origin + step));
                        movement = (pitch ? offsets.Pitch : offsets.Yaw) - origin;
                        if (Math.Abs(movement) < 0.1)
                        {
                            movement = 0;
                            return error;
                        }
                        var candidate = Probe(offsets);
                        if (candidate == null)
                        {
                            movement = 0;
                            return error;
                        }
                        // In local tracking these probes measure the two axes only.
                        // Only the checked pitch/yaw correction can replace the current command.
                        if (!local) Consider(candidate);
                        return InWindFrame(candidate);
                    }
                }

                void Consider(BoostbackApproach candidate)
                {
                    if (candidate?.Safe != true) return;
                    // Soft AoA limit: a candidate parked near the configured bound
                    // has to justify itself by a wider margin, so the search stops
                    // holding the attitude on +/-13 degrees for whole minutes.
                    double bound = Math.Max(Math.Abs(input.MinimumAoa), Math.Abs(input.MaximumAoa));
                    double required = bound > 0 && Math.Abs(candidate.PitchAoa) > 0.75 * bound
                        ? improvement * 2 : improvement;
                    if (candidate.MissDistance + required < best.MissDistance)
                        best = candidate;
                }
            }
        }
    }
}

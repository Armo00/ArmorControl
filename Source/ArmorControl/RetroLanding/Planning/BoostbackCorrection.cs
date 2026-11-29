using System;
using System.Diagnostics;
using System.Threading;

namespace LandingPoc
{
    internal sealed class BoostbackCorrectionInput
    {
        // Vectors in the captured east, north, up frame. Forces are in kN.
        internal AttitudeVector Direction, RetainedForce, ReleasedForce;
        internal long Mask, ReleasedMask;
        internal double Minimum, Maximum, Requested, ImpulseRemaining;
        internal double RetainedTailSeconds, ReleasedTailSeconds;
        internal double Interval;
        internal bool Fine, RequireEntry, AwaitingThrust, AllowReturnOnly;
    }

    internal sealed class BoostbackCorrectionResult
    {
        // Same state at 0 deg AoA: comparing it with CutNow shows whether the
        // configured coast AoA actually reaches the aerodynamic model.
        internal BoostbackApproach CutNowZero;
        internal BoostbackApproach CutNow, AfterCorrection;
        internal AttitudeVector Direction; // Body-fixed Cartesian, as in propagation.
        internal AttitudeVector StartPosition, StartVelocity, EndPosition, EndVelocity;
        internal double Thrust, HoldSeconds, ElapsedMilliseconds, TailImpulse;
        internal long Mask;
        internal int Traces, Candidates;
    }

    internal sealed partial class BoostbackPreview
    {
        private const double ProbeAngle = 5 * Degree;
        private const int CorrectionBudgetMilliseconds = 220;
        private static readonly AttitudeVector GlobeNorth = new AttitudeVector(0, 0, 1);

        internal static BoostbackPreviewResult Correct(BoostbackPreviewInput input, BoostbackCorrectionInput live,
            CancellationToken stop)
        {
            if (!Valid(input)) return new BoostbackPreviewResult { Status = "invalid_snapshot" };
            var preview = new BoostbackPreview(input, stop);
            var correction = preview.FindCorrection(live);
            return new BoostbackPreviewResult
            {
                Status = correction.CutNow?.Touchdown.Status ?? "no_plan",
                DefaultAoa = correction.CutNow, Correction = correction, Footprints = preview.footprints,
                RunMilliseconds = correction.ElapsedMilliseconds
            };
        }

        internal static void SurfaceState(double latDegrees, double lonDegrees, double radius, double height,
            double eastSpeed, double northSpeed, double verticalSpeed, out AttitudeVector position, out AttitudeVector velocity)
        {
            double lat = latDegrees * Degree, lon = lonDegrees * Degree;
            var up = new AttitudeVector(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));
            var east = new AttitudeVector(-Math.Sin(lon), Math.Cos(lon), 0);
            position = up * (radius + height);
            velocity = east * eastSpeed + up.Cross(east) * northSpeed + up * verticalSpeed;
        }

        private BoostbackCorrectionResult FindCorrection(BoostbackCorrectionInput live)
        {
            var watch = Stopwatch.StartNew();
            // Predict the glide the guidance will actually fly. Using the default
            // AoA regardless made the cutoff estimate land 500-950 m away from the
            // real touchdown, because the glide search replaces the default with
            // an attitude that can differ by 20 degrees. Fall back to the default
            // when there is no usable plan.
            bool planned = FootprintAtmosphere.Finite(input.PreferredGlideAoa) &&
                input.PreferredGlideAoa >= input.MinimumAoa && input.PreferredGlideAoa <= input.MaximumAoa;
            // Without a glide plan the forecast has to assume an attitude. Use
            // the powered-phase estimate (default 2.5x the coast AoA) instead
            // of the coast value, which understates the landing lift.
            // Powered phase: the measured offset from retrograde when the
            // vehicle is already descending, otherwise the 2.5x estimate.
            // A measured powered angle is only believable when the flight is in
            // the powered window; the boostback path never samples it, so a
            // default 0 must not be promoted to a measurement.
            bool poweredMeasured = PoweredAoaSelection.Measured(input.PoweredSampleTaken,
                input.MeasuredPoweredAoaValid, input.MeasuredPoweredAoa,
                input.Flight.Vz < 0, input.Flight.Height, input.Settings.MaxIgnitionAltitude);
            double poweredFallback = PoweredAoaSelection.Choose(poweredMeasured,
                input.MeasuredPoweredAoa, input.PoweredAoa, input.DefaultAoa);
            // Unpowered part: the attitude actually flown, which on flight
            // 055105461 was -3.3 to -4.4 deg while the forecast used the
            // configured value; that mismatch alone was worth about 300 m.
            // The forecast always assumes the configured default glide AoA when
            // there is no plan. Reading the live attitude here was wrong: during
            // boostback the body is still turning through 0 deg, so the forecast
            // silently used 0 instead of the -8 default and credited the glide
            // with the wrong drag and lift.
            double aoa = planned ? input.PreferredGlideAoa : input.DefaultAoa;
            // Fix for the case where the forecast reached the aero model with 0 deg:
            // fall back to the configured glide angle instead of integrating the whole
            // predicted descent at zero attitude.
            if (aoa == 0 && FootprintAtmosphere.Finite(input.Settings.CoastPitchAoaDegrees) &&
                input.Settings.CoastPitchAoaDegrees != 0)
                aoa = input.Settings.CoastPitchAoaDegrees;
            // NOTE: the powered phase cannot take its own AoA yet. FinishTrace
            // builds the Controller from settings.CoastPitchAoaDegrees, so the
            // whole descent shares one attitude. Adding Settings.PoweredPitchAoa
            // and consuming it below the ignition altitude is the remaining work.
            _ = poweredFallback;
            FootprintAtmosphere pitched = aoa != input.DefaultAoa ? PitchAtmosphere(aoa) : null;
            FootprintAtmosphere air = pitched ?? input.DefaultAtmosphere;
            // Keep the prior bank only when its glide sample is usable.
            double preferred = input.PreferredGlideAoa;
            double roll = input.PreferredGlideBank;
            if (roll != 0 && !(preferred >= input.MinimumAoa && preferred <= input.MaximumAoa &&
                PitchAtmosphere(preferred) != null)) roll = 0;
            var result = new BoostbackCorrectionResult
            {
                StartPosition = initial.Position, StartVelocity = initial.Velocity, Mask = live.Mask
            };
            var axis = ToBodyFixed(live.Direction).Unit;
            result.CutNow = Forecast(axis, 0, 0, out _);
            // Zero-AoA twin of CutNow: same state, same table, different attitude.
            result.CutNowZero = CorrectionTrace(live, axis, 0, 0, air, 0, roll, out _);
            result.TailImpulse = result.CutNow?.BoostThrustDeltaV ?? double.NaN;
            bool cutoffFeasible = result.CutNow?.Safe == true && (!live.RequireEntry || result.CutNow.Touchdown.EntryCompleted);

            // A cutoff can be estimated from actual thrust during startup.
            // Longer holds use the established-bank response model below.
            if (live.AwaitingThrust || cutoffFeasible && TargetedLandingGuidance.IsBoostbackCutoffTarget(result.CutNow))
                return Complete();

            double quantum = Math.Max(0.01, input.Settings.SampleSeconds);
            double available = live.ImpulseRemaining - (FootprintAtmosphere.Finite(result.TailImpulse) ? result.TailImpulse : 0);
            double probeThrust = live.Fine ? live.Minimum : live.Requested;
            double hold = HoldTime(probeThrust, live.Interval, available, quantum);
            if (live.Mask != 0 && probeThrust > 0)
            {
                if (!live.Fine && hold >= quantum && result.CutNow != null &&
                    watch.ElapsedMilliseconds < CorrectionBudgetMilliseconds)
                {
                    // Fly the correction implied by the latest predicted cutoff, as in BORG.
                    // Keep the planned radial component for a jointly optimized reentry.
                    var targetward = FeedbackDirection(result.CutNow, axis, live.RequireEntry);
                    if (targetward.Length > 0.5)
                        Consider(targetward, probeThrust, hold);
                    if (result.AfterCorrection != null)
                        return Complete();
                }
                var lateral = initial.Position.Unit.Cross(axis).Unit;
                var pitchUp = axis.Cross(lateral).Unit;
                foreach (AttitudeVector direction in new[] { axis,
                    (axis + lateral * Math.Tan(ProbeAngle)).Unit, (axis - lateral * Math.Tan(ProbeAngle)).Unit,
                    (axis + pitchUp * Math.Tan(ProbeAngle)).Unit, (axis - pitchUp * Math.Tan(ProbeAngle)).Unit })
                {
                    if (hold < quantum || watch.ElapsedMilliseconds >= CorrectionBudgetMilliseconds) break;
                    Consider(direction, probeThrust, hold);
                }

                if (live.Fine && result.AfterCorrection != null && result.CutNow != null &&
                    watch.ElapsedMilliseconds < CorrectionBudgetMilliseconds)
                {
                    // Estimate the most useful hold length from the measured
                    // endpoint response, then verify that length with the full trace.
                    double dx = result.AfterCorrection.MissEast - result.CutNow.MissEast;
                    double dy = result.AfterCorrection.MissNorth - result.CutNow.MissNorth;
                    double change = dx * dx + dy * dy;
                    if (change > 1e-6)
                    {
                        double duration = -hold * (result.CutNow.MissEast * dx + result.CutNow.MissNorth * dy) / change;
                        double adjusted = HoldTime(probeThrust, Math.Max(quantum, Math.Min(3 * live.Interval, duration)),
                            available, quantum);
                        if (adjusted >= quantum && Math.Abs(adjusted - hold) >= quantum)
                            Consider(result.Direction, probeThrust, adjusted);
                    }
                }
                if (result.AfterCorrection == null && result.CutNow != null && hold >= quantum &&
                    watch.ElapsedMilliseconds < CorrectionBudgetMilliseconds)
                {
                    var targetward = (initialEast * -result.CutNow.MissEast + initialNorth * -result.CutNow.MissNorth).Unit;
                    if (targetward.Length > 0.5)
                    {
                        // A larger turn is useful occasionally, but only a
                        // trajectory that passes the same cutoff test wins.
                        var retry = TargetedLandingGuidance.Slew(axis, targetward, GlobeNorth, 4 * ProbeAngle);
                        double duration = HoldTime(probeThrust, 2 * live.Interval, available, quantum);
                        if (duration >= quantum) Consider(retry, probeThrust, duration);
                    }
                }

                if (live.Fine && !TargetedLandingGuidance.IsBoostbackCutoffTarget(result.AfterCorrection) &&
                    live.Maximum > probeThrust && watch.ElapsedMilliseconds < CorrectionBudgetMilliseconds)
                {
                    double higher = 0.5 * (live.Minimum + live.Maximum);
                    double shorter = HoldTime(higher, live.Interval * 0.5, available, quantum);
                    if (shorter >= quantum)
                        Consider(result.AfterCorrection == null ? axis : result.Direction, higher, shorter);
                }
            }

            return Complete();

            BoostbackCorrectionResult Complete()
            {
                result.Traces = footprints;
                result.ElapsedMilliseconds = watch.Elapsed.TotalMilliseconds;
                return result;
            }

            void Consider(AttitudeVector direction, double thrust, double seconds)
            {
                stop.ThrowIfCancellationRequested();
                result.Candidates++;
                var candidate = Forecast(direction, thrust, seconds, out TrajectoryState atRelease);
                if (!TargetedLandingGuidance.CanGuideBoostback(candidate) || live.RequireEntry && !candidate.Touchdown.EntryCompleted ||
                    candidate.BoostThrustDeltaV > live.ImpulseRemaining) return;
                if (cutoffFeasible && (!candidate.Safe || candidate.MissDistance >= result.CutNow.MissDistance)) return;
                if (!cutoffFeasible && result.CutNow?.ReturnOnly == true &&
                    candidate.MissDistance >= result.CutNow.MissDistance &&
                    (!candidate.Safe || candidate.MissDistance > TargetedLandingGuidance.BoostbackCutoffWindow)) return;
                var previous = result.AfterCorrection;
                if (previous != null && (candidate.Safe == previous.Safe ? candidate.MissDistance >= previous.MissDistance : !candidate.Safe))
                    return;
                result.AfterCorrection = candidate;
                result.Direction = direction;
                result.Thrust = thrust;
                result.HoldSeconds = seconds;
                result.EndPosition = atRelease.Position;
                result.EndVelocity = atRelease.Velocity;
            }

            BoostbackApproach Forecast(AttitudeVector direction, double thrust, double seconds, out TrajectoryState atRelease)
            {
                var landing = CorrectionTrace(live, direction, thrust, seconds, air, aoa, roll, out atRelease,
                      poweredAoa: poweredFallback);
                if (landing?.Safe == true || !live.AllowReturnOnly) return landing;
                return AsReturnOnly(CorrectionTrace(live, direction, thrust, seconds, air, aoa, roll,
                    out atRelease, returnOnly: true, poweredAoa: poweredFallback));
            }
        }

        private AttitudeVector FeedbackDirection(BoostbackApproach cutoff, AttitudeVector reference, bool keepPitch)
        {
            SurfaceState(input.WaypointLatitude, input.WaypointLongitude, input.Radius, 0, 0, 0, 0,
                out AttitudeVector target, out _);
            SurfaceState(cutoff.Lat, cutoff.Lon, input.Radius, 0, 0, 0, 0,
                out AttitudeVector impact, out _);
            var up = initial.Position.Unit;
            var lateral = target - impact;
            lateral = (lateral - up * lateral.Dot(up)).Unit;
            if (!keepPitch || lateral.Length < 0.5) return lateral;
            double vertical = reference.Dot(up);
            return (lateral * Math.Sqrt(Math.Max(0, 1 - vertical * vertical)) + up * vertical).Unit;
        }

        private double HoldTime(double thrust, double desired, double remaining, double quantum)
        {
            if (thrust <= 0 || remaining <= 0) return 0;
            double duration = Math.Min(desired, remaining * input.Flight.Mass / thrust);
            return duration >= quantum ? duration : 0;
        }

        private AttitudeVector ToBodyFixed(AttitudeVector local) =>
            initialEast * local.X + initialNorth * local.Y + initial.Position.Unit * local.Z;

        private BoostbackApproach CorrectionTrace(BoostbackCorrectionInput live, AttitudeVector direction,
            double thrust, double hold, FootprintAtmosphere atmosphere, double aoa, double roll, out TrajectoryState atRelease, double poweredAoa = double.NaN,
            bool returnOnly = false)
        {
            var motion = initial;
            atRelease = motion;
            var flight = input.Flight;
            flight.Propellant = flight.Propellant.ForForecast();
            AttitudeVector retained = ToBodyFixed(live.RetainedForce);
            AttitudeVector released = ToBodyFixed(live.ReleasedForce);
            var axis = retained.Length > 0.001 ? retained.Unit : ToBodyFixed(input.BoostbackBodyAxis).Unit;
            if (axis.Length < 0.5) axis = direction;
            var trial = new BoostbackApproach { PitchAoa = aoa, GlideBank = roll };
            double retainedTail = 2 * live.RetainedTailSeconds;
            double releasedTail = 2 * live.ReleasedTailSeconds;
            double time = 0;
            double total = Math.Max(hold + retainedTail, releasedTail);
            double commandThrust = retained.Length;
            FootprintAtmosphere burnAir = input.BoostbackAtmosphere ?? atmosphere;
            double exhaust = input.Settings.SpecificImpulse * Settings.G0;
            while (time + 1e-8 < total)
            {
                stop.ThrowIfCancellationRequested();
                double dt = Math.Min(0.1, total - time);
                if (time < hold) dt = Math.Min(dt, hold - time);
                double mid = time + dt * 0.5;
                AttitudeVector held;
                if (time < hold)
                {
                    axis = TargetedLandingGuidance.Slew(axis, direction, GlobeNorth, input.BoostbackTurnRate * dt);
                    double liveCap = flight.Mass * input.Settings.ThrustLimitFor(Phase.Boostback) * Settings.G0;
                    if (live.Minimum > liveCap) return null;
                    double requested = Math.Min(thrust, liveCap);
                    commandThrust += (requested - commandThrust) * Math.Min(1, dt / Math.Max(0.1, input.Settings.SampleSeconds));
                    held = axis * commandThrust;
                }
                else held = axis * (commandThrust * TailFraction(mid - hold, retainedTail));
                var tail = released * TailFraction(mid, releasedTail);
                double heldFuel = held.Length * dt / exhaust, releasedFuel = tail.Length * dt / exhaust;
                if ((heldFuel > 0 && !flight.Propellant.ConsumeForecast(live.Mask, heldFuel)) ||
                    (releasedFuel > 0 && !flight.Propellant.ConsumeForecast(live.ReleasedMask, releasedFuel)))
                    return null;
                var acceleration = (held + tail) * (1 / flight.Mass);
                trial.BoostThrustDeltaV += acceleration.Length * dt;
                if (!Advance(ref motion, dt, acceleration, burnAir, flight.Mass, input.BoostbackAtmosphere != null) ||
                    motion.Altitude(input.Radius) <= input.WaypointHeight) return null;
                flight.Mass -= heldFuel + releasedFuel;
                if (flight.Mass < input.DryMass + input.FuelReserve) return null;
                time += dt;
                if (time <= hold + 1e-8) atRelease = motion;
            }
            trial.CutoffSeconds = time;
            trial.BoostFuel = input.Flight.Mass - flight.Mass;
            return FinishTrace(motion, flight, input.Engines, trial, atmosphere, returnOnly: returnOnly, poweredAoa: poweredAoa);
        }

        internal static double TailFraction(double elapsed, double duration) =>
            duration > 0 ? Math.Max(0, 1 - elapsed / duration) : 0;
    }
}

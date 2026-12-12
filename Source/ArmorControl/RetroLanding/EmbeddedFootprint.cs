using System;
using System.Threading;
using System.Threading.Tasks;
using ArmorOverhaul.ArmorControl.Protocol;
using LandingPoc;
using UnityEngine;

namespace KspRetroLanding
{
    public sealed partial class KspLanding
    {
        private struct FootprintOrigin
        {
            internal double Latitude, Longitude, Radius;
            internal double AlongNorth, AlongEast, CrossNorth, CrossEast;
        }

        private Task<TouchdownEstimate> footprintWork;
        private CancellationTokenSource footprintStop;
        private FootprintOrigin footprintOrigin;
        private RetroTouchdown? footprintResult;
        private Phase footprintPhase;
        private long footprintBank;
        private LandingTuning footprintTuning;
        private float nextFootprint, nextRetroAero, nextPitchAero, nextFootprintWaypoint;
        private double footprintPitch = double.NaN;
        private double[] footprintPressure;
        private FootprintAero footprintRetroAero, footprintPitchAero;
        private FinePrint.Waypoint footprintWaypoint;
        private CelestialBody footprintBody;
        private bool footprintFailed;
        private TargetedRecovery footprintTarget;
        private AttitudeVector footprintCorrection;
        private double footprintCorrectionAt, footprintCapturedAt;
        private double footprintNominalMiss = double.NaN;
        // Consecutive touchdown forecasts for the same aim point, so the CSV
        // can show when two nearly simultaneous forecasts separate.
        private double footprintPredictionEast = double.NaN, footprintPredictionNorth = double.NaN;
        private double footprintPredictionStamp = double.NaN;
        private double footprintPredictionDelta = double.NaN;
        private TargetedRecovery footprintPredictionSource;
        // Correction that actually reached the guidance this cycle, and the
        // forecast miss with that correction applied. Neither was observable
        // before: only the planned trim was logged.
        private double poweredTrimAppliedEast, poweredTrimAppliedNorth;
        private double poweredCorrectedMiss = double.NaN;

        // The targeted recovery answers through TryTargetedTouchdown, which
        // returns before the generic footprint runs. Record both so the CSV
        // separation column is populated whichever path produced the forecast.
        private void TrackPrediction(RetroTouchdown value, TargetedRecovery source)
        {
            if (!ReferenceEquals(source, footprintPredictionSource))
            {
                footprintPredictionSource = source;
                footprintPredictionEast = footprintPredictionNorth = footprintPredictionDelta = double.NaN;
            }
            if (!FootprintAtmosphere.Finite(value.MissEast) || !FootprintAtmosphere.Finite(value.MissNorth))
            {
                footprintPredictionEast = footprintPredictionNorth = footprintPredictionDelta = double.NaN;
                return;
            }
            // Identify the snapshot, not the coordinates. Two independent forecasts can
// land on the same point, and that must still record a zero change; only a
// repeat read of the same snapshot may keep the earlier delta.
              double stamp = value.Published;
                // A boostback plan is rebuilt on its own schedule, so the key
                // mixes in its stamp; Published alone treats a recompute as a
                // repeat read and drops the delta.
                if (FootprintAtmosphere.Finite(value.PlanStamp)) stamp += value.PlanStamp;
              if (FootprintAtmosphere.Finite(stamp) && stamp == footprintPredictionStamp) return;
              footprintPredictionStamp = stamp;
            if (FootprintAtmosphere.Finite(footprintPredictionEast) && FootprintAtmosphere.Finite(footprintPredictionNorth))
            {
                double east = value.MissEast - footprintPredictionEast;
                double north = value.MissNorth - footprintPredictionNorth;
                footprintPredictionDelta = Math.Sqrt(east * east + north * north);
            }
            footprintPredictionEast = value.MissEast;
            footprintPredictionNorth = value.MissNorth;
        }

        private void CancelFootprintWork()
        {
            if (footprintWork == null) return;
            Task<TouchdownEstimate> work = footprintWork;
            CancellationTokenSource stop = footprintStop;
            footprintWork = null;
            footprintStop = null;
            stop.Cancel();
            work.ContinueWith(completed =>
            {
                _ = completed.Exception;
                stop.Dispose();
            }, TaskScheduler.Default);
        }

        private void ResetFootprint()
        {
            ResetGlideAeroGrid();
            CancelFootprintWork();
            footprintResult = null;
            footprintPressure = null;
            footprintPitch = double.NaN;
            footprintRetroAero = footprintPitchAero = default;
            footprintWaypoint = null;
            footprintBody = null;
            footprintFailed = false;
            footprintTarget = null;
            footprintCorrection = default;
            footprintNominalMiss = double.NaN;
            footprintPredictionEast = footprintPredictionNorth = footprintPredictionDelta = double.NaN;
            nextFootprint = nextRetroAero = nextPitchAero = nextFootprintWaypoint = 0;
        }

        private RetroTouchdown? ReadFootprint(Command command, Flight flight)
        {
            if (TryTargetedTouchdown(command, out RetroTouchdown targetedEstimate)) return targetedEstimate;
            if (footprintFailed) return new RetroTouchdown { Status = "no_plan" };
            try { return CaptureFootprint(command, flight); }
            catch (Exception failure)
            {
                ResetFootprint();
                footprintFailed = true;
                Debug.LogWarning("[RetroLanding] Touchdown estimate unavailable: " + failure.Message);
                return new RetroTouchdown { Status = "no_plan" };
            }
        }

        private string FootprintTrace()
        {
            RetroTouchdown? estimate = embeddedFlight?.Touchdown;
            bool predicted = estimate.HasValue && estimate.Value.HasPoint;
            var point = estimate.GetValueOrDefault();
            return string.Format(Invariant, ",{0:F8},{1:F8},{2},{3},{4},{5},{6},{7},{8},{9},{10},{11}",
                vessel.latitude, vessel.longitude, point.Status ?? "",
                predicted ? point.Latitude.ToString("F8", Invariant) : "",
                predicted ? point.Longitude.ToString("F8", Invariant) : "",
                predicted && FootprintAtmosphere.Finite(point.MissDistance) ? point.MissDistance.ToString("F2", Invariant) : "",
                predicted ? point.Eta.ToString("F2", Invariant) : "",
                predicted ? point.EntrySeconds.ToString("F2", Invariant) : "",
                predicted ? point.LandingSeconds.ToString("F2", Invariant) : "",
                predicted && FootprintAtmosphere.Finite(point.MissBearing) ? point.MissBearing.ToString("F2", Invariant) : "",
                predicted && FootprintAtmosphere.Finite(point.MissEast) ? point.MissEast.ToString("F2", Invariant) : "",
                predicted && FootprintAtmosphere.Finite(point.MissNorth) ? point.MissNorth.ToString("F2", Invariant) : "");
        }

        private RetroTouchdown? CaptureFootprint(Command command, Flight flight)
        {
            if (flight.Contact || flight.SolidBurnActive || command.Phase == Phase.Yolo)
            {
                CancelFootprintWork();
                footprintResult = null;
                nextFootprint = 0;
                return null;
            }

            CelestialBody body = vessel.mainBody;
            if (footprintBody != body)
            {
                ResetFootprint();
                footprintBody = body;
            }
            float now = Time.realtimeSinceStartup;
            LandingTuning tuning = Tuning;
            TargetedRecovery steeringTarget = PoweredWaypoint(command);
            if (command.Phase != footprintPhase || command.Engines != footprintBank ||
                steeringTarget != footprintTarget || !tuning.SameFlightSettings(footprintTuning))
            {
                CancelFootprintWork();
                footprintResult = null;
                footprintPhase = command.Phase;
                footprintBank = command.Engines;
                footprintTuning = tuning;
                footprintTarget = steeringTarget;
                footprintCorrection = default;
                footprintNominalMiss = double.NaN;
                poweredCorrectedMiss = double.NaN; poweredTrimAppliedEast = poweredTrimAppliedNorth = 0;
                footprintPredictionEast = footprintPredictionNorth = footprintPredictionDelta = double.NaN;
                nextFootprint = 0;
            }

            Vector3d up = (vessel.CoMD - body.position).normalized;
            Vector3d velocity = vessel.srf_velocity;
            if (body.atmosphere)
                SampleFootprintAero(body, flight, velocity, up, now);

            bool updateDeviation = false;
            if (footprintWork != null && footprintWork.IsCompleted)
            {
                updateDeviation = true;
                Task<TouchdownEstimate> finished = footprintWork;
                footprintStop.Dispose();
                footprintStop = null;
                footprintWork = null;
                if (finished.Status == TaskStatus.RanToCompletion)
                {
                    footprintResult = FootprintReadback(finished.Result, footprintOrigin);
                    if (steeringTarget != null)
                    {
                        AttitudeVector chosen = finished.Result.PoweredCorrection;
                        footprintCorrection = new AttitudeVector(
                            chosen.X * footprintOrigin.AlongEast + chosen.Y * footprintOrigin.CrossEast,
                            chosen.X * footprintOrigin.AlongNorth + chosen.Y * footprintOrigin.CrossNorth, 0);
                        footprintCorrectionAt = footprintCapturedAt;
                        footprintNominalMiss = finished.Result.PoweredNominalMiss;
                        poweredCorrectedMiss = finished.Result.PoweredCorrectedMiss;
                    }
                }
                else
                {
                    _ = finished.Exception;
                    footprintResult = new RetroTouchdown { Status = "no_plan" };
                }
            }
            if (footprintWork == null && now >= nextFootprint)
            {
                nextFootprint = now + (steeringTarget == null ? 1 : 0.45f);
                bool pitchAvailable = cfg.CoastPitchAoaDegrees == 0 || footprintPitchAero.Valid;
                var atmosphere = SampledFootprintAtmosphere(body.atmosphere ? body.atmosphereDepth : 0, footprintPressure,
                    footprintRetroAero, cfg.CoastPitchAoaDegrees == 0 ? footprintRetroAero : footprintPitchAero, pitchAvailable,
                    cfg.CoastPitchAoaDegrees);
                footprintOrigin = FootprintFrame(body, up, velocity);
                // Match the footprint frame to actual surface motion even
                // when terminal guidance is tracking a terrain-avoidance velocity.
                Vector3d lateral = velocity - Vector3d.Dot(velocity, up) * up;
                if (lateral.sqrMagnitude > 0.0025)
                {
                    Vector3d along = lateral.normalized;
                    flight.LateralThrustAcceleration = Vector3d.Dot(previousThrustAcceleration, along);
                    flight.CrossThrustAcceleration = Vector3d.Dot(previousThrustAcceleration, Vector3d.Cross(up, along));
                }
                footprintCapturedAt = flight.UniversalTime ?? 0;
                footprintStop = new CancellationTokenSource();
                CancellationToken token = footprintStop.Token;
                if (steeringTarget != null)
                {
                    FootprintOrigin origin = footprintOrigin;
                    FootprintGeometry.Deviation(origin.Latitude, origin.Longitude, steeringTarget.Latitude,
                        steeringTarget.Longitude, body.Radius, out _, out _, out double east, out double north);
                    var goal = new AttitudeVector(east * origin.AlongEast + north * origin.AlongNorth,
                        east * origin.CrossEast + north * origin.CrossNorth, 0);
                    var retained = new AttitudeVector(footprintCorrection.X * origin.AlongEast + footprintCorrection.Y * origin.AlongNorth,
                        footprintCorrection.X * origin.CrossEast + footprintCorrection.Y * origin.CrossNorth, 0);
                    var simulate = controller.CaptureFootprintModel(flight, atmosphere, body.Radius);
                    footprintWork = Task.Run(() => PoweredWaypointSteering.Choose(simulate, goal, retained, token), token);
                }
                else
                {
                    var simulate = controller.CaptureFootprint(flight, atmosphere, body.Radius);
                    footprintWork = Task.Run(() => simulate(token), token);
                }
            }

            if (now >= nextFootprintWaypoint)
            {
                nextFootprintWaypoint = now + 1;
                footprintWaypoint = FindFootprintWaypoint(body);
                updateDeviation = true;
            }
            if (!footprintResult.HasValue) return new RetroTouchdown { Status = "calculating" };
            if (updateDeviation)
            {
                RetroTouchdown value = footprintResult.Value;
                value.Waypoint = targeted?.Name ?? footprintWaypoint?.name;
                value.MissDistance = value.MissBearing = value.MissEast = value.MissNorth = double.NaN;
                if (value.HasPoint && ((targeted != null && targeted.Body == body) || (targeted == null && footprintWaypoint != null)))
                    FootprintGeometry.Deviation(targeted?.Latitude ?? footprintWaypoint.latitude,
                        targeted?.Longitude ?? footprintWaypoint.longitude, value.Latitude, value.Longitude, body.Radius,
                        out value.MissDistance, out value.MissBearing, out value.MissEast, out value.MissNorth);
                // Distance between this forecast and the previous one for the
                // same aim point. A large value with unchanged commands is the
                // jump the flight review reported.
                TrackPrediction(value, targeted);
                footprintResult = value;
            }
            return footprintResult;
        }

        private TargetedRecovery PoweredWaypoint(Command command) =>
            PoweredWaypointSteering.AllowsCorrection(command) && targeted != null && targeted.Body == vessel.mainBody &&
            targeted.Leg == TargetedLeg.Recovery && !targeted.StandardFallback
                ? targeted : null;

        private Vector3d CorrectPoweredWaypoint(Command command, Flight flight, Vector3d requested,
            Vector3d up, double remaining, double now, out double thrustAcceleration)
        {
            thrustAcceleration = 0;
            poweredTrimAppliedEast = poweredTrimAppliedNorth = 0;
            if (footprintTarget == null || footprintTarget != PoweredWaypoint(command) ||
                footprintPhase != command.Phase || footprintBank != command.Engines ||
                (flight.EstablishedThrust & command.Engines) != command.Engines ||
                footprintCorrection.Length < 1e-6 || now - footprintCorrectionAt > 1.4)
                return requested;
            double max = 0;
            for (int i = 0; i < engines.Count; i++)
                if ((command.Engines & (1L << i)) != 0) max += engines[i].Max;
            double vertical = Vector3d.Dot(requested, up);
            TargetedBasis(up, out Vector3d east, out Vector3d north);
            Vector3d correction = east * footprintCorrection.X + north * footprintCorrection.Y;
            Vector3d corrected = WorldDirection(PoweredWaypointSteering.AddCorrection(command,
                AttitudeCoordinates(requested - vertical * up), AttitudeCoordinates(correction), vertical,
                Math.Min(cfg.MaxG * Settings.G0, max / flight.Mass), flight.SurfaceHorizontalSpeed ?? flight.Vx, remaining,
                AttitudeCoordinates(horizontal)));
            Vector3d result = corrected + vertical * up;
            Vector3d appliedShift = result - requested;
            poweredTrimAppliedEast = Vector3d.Dot(appliedShift, east) / AttitudeGuidance.Degree;
            poweredTrimAppliedNorth = Vector3d.Dot(appliedShift, north) / AttitudeGuidance.Degree;
            if (command.Phase == Phase.Main) thrustAcceleration = result.magnitude;
            return result;
        }

        private void SampleFootprintAero(CelestialBody body, Flight flight, Vector3d velocity, Vector3d up, float now)
        {
            double depth = body.atmosphereDepth;
            if (depth <= 0) return;
            ReadFootprintPressure(body);

            double pitch = cfg.CoastPitchAoaDegrees;
            if (pitch != footprintPitch)
            {
                footprintPitch = pitch;
                footprintPitchAero = default;
                nextPitchAero = 0;
            }
            double speed = velocity.magnitude;
            if (speed < 2) return;
            bool sampleRetro = now >= nextRetroAero;
            bool samplePitch = pitch != 0 && now >= nextPitchAero && cfg.EntryBurnAltitude > 0;
            if (farCoast.CanSampleFootprint && (sampleRetro || samplePitch))
            {
                bool usePitch = samplePitch && (footprintRetroAero.Valid || !sampleRetro) &&
                    (!footprintPitchAero.Valid || nextPitchAero <= nextRetroAero);
                double altitude = Math.Min(0.85 * depth, Math.Max(0, flight.SeaLevelAltitude));
                if (usePitch) altitude = Math.Min(altitude, 0.85 * cfg.EntryBurnAltitude);
                AttitudeVector retro = AttitudeCoordinates(-velocity.normalized);
                AttitudeVector localUp = AttitudeCoordinates(up);
                Vector3d pointing = WorldDirection(AttitudeGuidance.CoastPointing(retro, localUp, LocalNorth(up),
                    usePitch ? pitch : 0));
                if (farCoast.TryFootprintAero(vessel, frame, velocity, up, pointing, altitude, body.GetPressure(altitude),
                    out FootprintAero coefficients))
                {
                    if (usePitch)
                    {
                        footprintPitchAero = coefficients;
                        nextPitchAero = now + 2;
                    }
                    else
                    {
                        footprintRetroAero = coefficients;
                        nextRetroAero = now + 2;
                    }
                }
            }
            // Stock or unavailable FAR still has a measured coast-drag estimate.
            // This cannot predict the effect of an unsampled pitch setting.
            if (!footprintRetroAero.Far && flight.CoastDragRate > 0 && flight.SeaLevelAltitude < depth)
            {
                double pressure = body.GetPressure(flight.SeaLevelAltitude);
                if (pressure > 1e-8)
                    footprintRetroAero = new FootprintAero(flight.CoastDragRate * flight.Mass / (pressure * speed), 0, 0, false);
            }
        }

        private double[] ReadFootprintPressure(CelestialBody body)
        {
            if (footprintPressure != null) return footprintPressure;
            footprintPressure = new double[129];
            for (int i = 0; i < footprintPressure.Length; i++)
                footprintPressure[i] = Math.Max(0, body.GetPressure(body.atmosphereDepth * i / (footprintPressure.Length - 1)));
            return footprintPressure;
        }

        private FootprintOrigin FootprintFrame(CelestialBody body, Vector3d up, Vector3d velocity)
        {
            double latitude = body.GetLatitude(vessel.CoMD), longitude = body.GetLongitude(vessel.CoMD);
            var north = WorldDirection(LocalNorth(up));
            Vector3d eastward = body.GetWorldSurfacePosition(Math.Max(-89.99, Math.Min(89.99, latitude)), longitude + 0.01, 0) -
                                body.GetWorldSurfacePosition(Math.Max(-89.99, Math.Min(89.99, latitude)), longitude - 0.01, 0);
            var east = (eastward - up * Vector3d.Dot(eastward, up)).normalized;
            Vector3d lateral = velocity - Vector3d.Dot(velocity, up) * up;
            Vector3d along = lateral.sqrMagnitude > 0.0025 ? lateral.normalized : north;
            Vector3d cross = Vector3d.Cross(up, along).normalized;
            return new FootprintOrigin { Latitude = latitude, Longitude = longitude, Radius = body.Radius,
                AlongNorth = Vector3d.Dot(along, north), AlongEast = Vector3d.Dot(along, east),
                CrossNorth = Vector3d.Dot(cross, north), CrossEast = Vector3d.Dot(cross, east) };
        }

        private static RetroTouchdown FootprintReadback(TouchdownEstimate estimate, FootprintOrigin origin)
        {
            var value = new RetroTouchdown
            {
                Status = estimate.Status, HasPoint = estimate.HasPoint, UsesFar = estimate.UsesFar,
                Atmospheric = estimate.Atmospheric,
                // Each readback is a new snapshot; without its own stamp every footprint forecast
                // would share Published = 0 and be treated as a repeat read.
                Published = Planetarium.GetUniversalTime(),
                Eta = estimate.Seconds, EntrySeconds = estimate.EntrySeconds, LandingSeconds = estimate.LandingSeconds
            };
            if (estimate.HasPoint)
            {
                FootprintGeometry.Destination(origin.Latitude, origin.Longitude,
                    origin.AlongNorth * estimate.Along + origin.CrossNorth * estimate.Cross,
                    origin.AlongEast * estimate.Along + origin.CrossEast * estimate.Cross, origin.Radius,
                    out value.Latitude, out value.Longitude);
            }
            return value;
        }

        private static FinePrint.Waypoint FindFootprintWaypoint(CelestialBody body)
        {
            NavWaypoint navigation = NavWaypoint.fetch;
            var manager = FinePrint.WaypointManager.Instance();
            if (navigation == null || !navigation.IsActive || !ReferenceEquals(navigation.Body, body) || manager == null)
                return null;
            foreach (FinePrint.Waypoint point in manager.Waypoints)
                if (point != null && ReferenceEquals(point.celestialBody, body) && navigation.IsUsing(point) &&
                    FootprintAtmosphere.Finite(point.latitude) && Math.Abs(point.latitude) <= 90 &&
                    FootprintAtmosphere.Finite(point.longitude))
                    return point;
            return null;
        }
    }
}

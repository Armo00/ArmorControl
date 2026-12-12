using System;
using System.Threading;
using System.Threading.Tasks;
using ArmorOverhaul.ArmorControl.Protocol;
using LandingPoc;
using UnityEngine;

namespace KspRetroLanding
{
    internal enum LandingTargetSource { Waypoint, LandedVessel }

    public sealed partial class KspLanding
    {
        private enum TargetedLeg { Planning, Boostback, Cutoff, Recovery }
        private enum TargetedSearch { None, Boostback, Cutoff, Glide }

        private sealed class TargetedRecovery
        {
            internal CelestialBody Body;
            internal LandingTargetSource Source;
            internal double EastOffset, NorthOffset;
            internal string Name;
            internal double Latitude, Longitude, Height;
            internal TargetedLeg Leg;
            internal TargetedSearch Search;
            internal Task<BoostbackPreviewResult> Work;
            internal CancellationTokenSource Cancellation;
            internal readonly FootprintAero[] Samples = new FootprintAero[6];
            internal readonly float[] Refresh = new float[6];
            internal LandingTuning Tuning;
            internal double CapturedAt, Delivered, DeliveredMagnitude, BoostDeadline;
            internal double NextFallbackAttempt;
            internal double TrimMinimum, ReferencePositionError, ReferenceVelocityError;
            internal double CorrectionAt, LastSearchMilliseconds;
            internal DirectGlideSampling GlideSampling;
            internal double GlideHandoffWeight = 1;
            internal double GlideCommandAt = double.NegativeInfinity;
            internal Vector3d GlideIgnitionAim;
            internal string FallbackReason;
            internal double HeldGlideMiss = double.NaN;
            internal string GlideDecision;
            internal bool LocalApproach;
            internal double AcceptedGlideUt = double.NaN;
            internal double AcceptedGlidePublishedUt = double.NaN;
            internal double FirstActivationAt = double.NaN, FirstActivationAngle = double.NaN;
            internal double FirstThrustAt = double.NaN, FirstBodyAngle = double.NaN, FirstThrustAngle = double.NaN;
            internal int LastSearchTraces;
            internal long BoostCommandMask;
            internal Vector3d LastBoostDirection;
            internal AttitudeVector TraceThrust, TraceDirection;
            internal string CutoffReason;
            internal BoostbackCorrectionResult Correction;
            internal BoostbackCutoffTrend CutoffTrend;
            internal BoostbackStage BoostStage;
            internal float NextSearch, GlideSamplesDeadline, AeroDeadline;
            internal TargetedSearch AeroRequest;
            internal FarSampleStatus AeroSampleStatus;
            internal int AeroBudgetDenied, AeroVoxelPending, AeroInvalid;
            internal float NextBoostbackRetry = float.PositiveInfinity;
            internal double LastBoostbackPlanAt = double.NaN;
            internal string LastBoostbackRejection;
            internal BoostbackPreviewResult LastBoostbackPlan;
            internal bool StandardFallback, WaitingForEntry, ObservedAboveEntry;
            internal bool BoostUllageRequested, BoostIgnitionCommitted, UseJointPlan;
            internal bool RetryBoostbackAfterCutoff, BoostbackBankRetryUsed;
            internal FootprintAero BoostAero;
            internal float RefreshBoostAero;
            internal string Warning;
            // Degraded boostback aiming. The targeted FAR plan is retried a few
            // times before the controller falls back to a ballistic estimate,
            // and that estimate is aimed short of the pad so the default glide
            // AoA can cover the rest.
            internal int DegradeAttempts;
            internal string DegradeReason;
            internal double DegradeOffsetKm = double.NaN;
            internal bool DegradeActive;
            internal double BallisticShortfall = double.NaN;
            internal double FineStartedUt = double.NaN;
            // Increments every time a plan is stored. CorrectionAt cannot tell
            // an initial plan from a recompute that happened in the same frame.
            internal long PlanSequence;
            internal double SearchDownrangeOffset, CorrectionDownrangeOffset;
            // Trajectories' own impact prediction, sampled during boostback so the
            // flight record can compare it with our forecast and our ballistic
            // estimate. Its model differs from ours, so this must be measured.
            internal double TrajectoriesLatitude = double.NaN, TrajectoriesLongitude = double.NaN;
            // When the impact point was sampled. The cutoff extrapolates the forecast
            // to the decision instant, so a value judged against the wrong timestamp
            // makes the trend rate meaningless.
            internal double TrajectoriesSampleUt = double.NaN;
            internal double NextTrajectoriesSample = double.NaN;
            // The FAR grid captured during the glide. The live controller can use
            // it for the powered phase: by then the vehicle has just flown the
            // glide, so this is the freshest grid that exists.
            internal DirectGlideAero PoweredGrid => GlideSampling == null ? null : GlideSampling.Ready;
            internal string CutoffInputs = "";
            internal BoostbackApproach Boost, Glide, Cutoff;
            internal BoostbackFallback Fallback;
            internal BoostbackPrediction Prediction;
        }

        private TargetedRecovery targeted;
        private double TargetedEntryTilt => targeted?.Leg == TargetedLeg.Recovery &&
            targeted.UseJointPlan && !targeted.StandardFallback ? targeted.Boost.BurnDirections.EntryTilt : 0;

        internal static bool HasTargetedWaypoint(Vessel active) => WaypointFor(active) != null;

        // Boostback cutoff estimate taken from Trajectories rather than the FAR
        // table. The FAR model carries no lift above the entry altitude, so its
        // prediction at boostback ignores the attitude the glide actually flies.
        private static BoostbackApproach TrajectoriesCutoffEstimate(TargetedRecovery active)
        {
            if (active == null || active.Body == null) return null;
            if (!FootprintAtmosphere.Finite(active.TrajectoriesLatitude) ||
                !FootprintAtmosphere.Finite(active.TrajectoriesLongitude) ||
                !FootprintAtmosphere.Finite(active.Latitude) ||
                !FootprintAtmosphere.Finite(active.Longitude)) return null;
            double scale = Math.PI / 180 * active.Body.Radius;
            double east = Math.Cos(active.Latitude * Math.PI / 180) *
                (active.TrajectoriesLongitude - active.Longitude) * scale;
            double north = (active.TrajectoriesLatitude - active.Latitude) * scale;
            var estimate = new BoostbackApproach
            {
                MissEast = east,
                MissNorth = north,
                MissDistance = Math.Sqrt(east * east + north * north),
                ReturnOnly = true
            };
            return TargetedLandingGuidance.CanGuideBoostback(estimate) ? estimate : null;
        }


        private static FinePrint.Waypoint WaypointFor(Vessel active)
        {
            if (active == null || active.mainBody == null) return null;
            try { return FindFootprintWaypoint(active.mainBody); }
            catch { return null; }
        }

        internal static Vessel LandedTargetFor(Vessel active)
        {
            if (active == null || active.mainBody == null) return null;
            ITargetable selection = FlightGlobals.fetch == null ? null : FlightGlobals.fetch.VesselTarget;
            Vessel target = selection as Vessel;
            if (target == null && selection is ModuleDockingNode port && port.part != null)
                target = port.part.vessel;
            return target != null && target.id != active.id && target.mainBody == active.mainBody &&
                target.Landed && !target.Splashed && FootprintAtmosphere.Finite(target.latitude) &&
                Math.Abs(target.latitude) <= 90 && FootprintAtmosphere.Finite(target.longitude) ? target : null;
        }

        internal bool EngageTargetedEmbedded(LandingTargetSource source = LandingTargetSource.Waypoint,
            bool fromWindow = false, string expectedTargetVesselId = null)
        {
            Vessel active = FlightGlobals.ActiveVessel;
            if (!IsIdle || active == null || active.mainBody == null) return false;
            CelestialBody body = active.mainBody;
            double latitude, longitude, eastOffset = 0, northOffset = 0;
            string name;
            if (source == LandingTargetSource.LandedVessel)
            {
                Vessel anchor = LandedTargetFor(active);
                if (anchor == null || (!string.IsNullOrEmpty(expectedTargetVesselId) &&
                    !string.Equals(expectedTargetVesselId, anchor.id.ToString("N"), StringComparison.OrdinalIgnoreCase)))
                    return false;
                name = string.IsNullOrEmpty(anchor.vesselName) ? "Landed vessel" : anchor.vesselName;
                eastOffset = cfg.VesselTargetEastOffset;
                northOffset = cfg.VesselTargetNorthOffset;
                FootprintGeometry.Destination(anchor.latitude, anchor.longitude, northOffset, eastOffset, body.Radius,
                    out latitude, out longitude);
            }
            else
            {
                FinePrint.Waypoint waypoint = WaypointFor(active);
                if (waypoint == null) return false;
                name = string.IsNullOrEmpty(waypoint.name) ? "Navigation waypoint" : waypoint.name;
                latitude = waypoint.latitude;
                longitude = waypoint.longitude;
            }
            if (!FootprintAtmosphere.Finite(latitude) || !FootprintAtmosphere.Finite(longitude)) return false;
            double ground = body.pqsController == null ? 0 :
                body.pqsController.GetSurfaceHeight(body.GetRelSurfaceNVector(latitude, longitude)) - body.Radius;
            if (!FootprintAtmosphere.Finite(ground)) return false;
            StopTargeted();
            targeted = new TargetedRecovery
            {
                Body = body, Name = name, Source = source, EastOffset = eastOffset, NorthOffset = northOffset,
                Latitude = latitude, Longitude = longitude, Height = body.ocean ? Math.Max(0, ground) : ground,
                WaitingForEntry = active.altitude >= cfg.EntryBurnAltitude,
                Tuning = Tuning, Leg = TargetedLeg.Planning
            };
            embeddedFlight = null;
            StartMode(Mode.Control, fromWindow);
            if (IsIdle)
            {
                StopTargeted();
                return false;
            }
            return true;
        }

        private static void CancelTargetedSearch(TargetedRecovery active)
        {
            if (active.Work == null) return;
            var pending = active.Work;
            var cancellation = active.Cancellation;
            active.Work = null;
            active.Cancellation = null;
            active.Search = TargetedSearch.None;
            cancellation.Cancel();
            pending.ContinueWith(finished =>
            {
                _ = finished.Exception;
                cancellation.Dispose();
            }, TaskScheduler.Default);
        }

        private void StopTargeted()
        {
            if (targeted == null) return;
            CancelTargetedSearch(targeted);
            targeted = null;
        }

        private static void UpdateTargetedOffsets(TargetedRecovery active, LandingTuning tuning)
        {
            bool boostbackChanged = !active.Tuning.BoostbackDownrangeOffset.Equals(tuning.BoostbackDownrangeOffset);
            bool landingChanged = !active.Tuning.LandingDownrangeOffset.Equals(tuning.LandingDownrangeOffset);
            if (!boostbackChanged && !landingChanged) return;

            bool landingSearch = active.Search == TargetedSearch.Glide ||
                (active.Search == TargetedSearch.None && active.Leg == TargetedLeg.Recovery);
            if (landingSearch ? landingChanged : boostbackChanged)
            {
                CancelTargetedSearch(active);
                active.NextSearch = 0;
            }
            if (boostbackChanged && active.Leg == TargetedLeg.Boostback)
            {
                active.Correction = null;
                active.Cutoff = null;
                active.CutoffTrend = default;
                active.CutoffInputs = "";
            }
            active.Tuning = tuning;
        }

        private void PauseTargeted()
        {
            if (targeted == null) return;
            CancelTargetedSearch(targeted);
            if (targeted.Leg == TargetedLeg.Boostback)
                AbortBoostback(targeted, "warp_interrupted_boostback", "Warp interrupted Boostback.");
            targeted.NextSearch = 0;
        }

        private static void FallBackTargeted(TargetedRecovery active, string reason)
        {
            CancelTargetedSearch(active);
            if (active.Leg == TargetedLeg.Boostback)
                active.Leg = TargetedLeg.Cutoff;
            else if (active.Leg != TargetedLeg.Cutoff)
                active.Leg = TargetedLeg.Recovery;
            if (active.Leg == TargetedLeg.Cutoff && active.CutoffReason == null)
                active.CutoffReason = "safety_fallback";
            active.StandardFallback = true;
            active.LocalApproach = false;
            active.AcceptedGlideUt = double.NaN;
            active.AcceptedGlidePublishedUt = double.NaN;
            active.FallbackReason = reason;
            active.NextBoostbackRetry = float.PositiveInfinity;
            active.Warning = reason;
            active.Glide = null;
        }

        private static void RetryTargetedGlide(TargetedRecovery active, string warning)
        {
            if (active.Leg == TargetedLeg.Planning) active.Leg = TargetedLeg.Recovery;
            active.Warning = warning;
            active.NextSearch = Time.realtimeSinceStartup + 1;
        }

        private static void DeferBoostbackPlan(TargetedRecovery active, string reason, string warning)
        {
            active.LastBoostbackRejection = reason;
            active.Leg = TargetedLeg.Recovery;
            active.Warning = warning;
            // Leave a background slot for the glide forecast between failed plans.
            active.NextBoostbackRetry = Time.realtimeSinceStartup + 2;
        }

        private static void TargetedSearchUnavailable(TargetedRecovery active, TargetedSearch search,
            double now, string reason, string warning)
        {
            if (search == TargetedSearch.Cutoff) return;
            if (search == TargetedSearch.Boostback)
            {
                active.LastBoostbackPlan = null;
                active.LastBoostbackPlanAt = now;
                if (active.Leg == TargetedLeg.Boostback)
                {
                    active.LastBoostbackRejection = reason;
                    active.NextSearch = Time.realtimeSinceStartup + 0.5f;
                }
                else DeferBoostbackPlan(active, reason, warning);
            }
            else RetryTargetedGlide(active, warning);
        }

        private static void AbortBoostback(TargetedRecovery active, string reason, string warning)
        {
            BeginBoostbackCutoff(active, reason);
            active.Warning = warning;
        }

        private void RequestBoostbackUllage(TargetedRecovery active)
        {
            if (active.BoostUllageRequested) return;
            active.BoostUllageRequested = true;
            if (!RcsEnabled && engines.Exists(engine => engine.NeedsUllage))
                vessel.ActionGroups.SetGroup(KSPActionGroup.RCS, true);
        }

        internal RetroTargetedSnapshot TargetedReadback => targeted == null ? null : new RetroTargetedSnapshot
        {
            Waypoint = targeted.Name,
            VesselTarget = targeted.Source == LandingTargetSource.LandedVessel,
            EastOffset = targeted.EastOffset, NorthOffset = targeted.NorthOffset,
            State = targeted.Leg.ToString(),
            Fallback = targeted.StandardFallback,
            Warning = targeted.Warning,
            Pitch = targeted.Glide?.PitchAoa ?? double.NaN,
            Bank = targeted.Glide?.GlideBank ?? double.NaN,
            BoostRemaining = targeted.Fallback?.Remaining ?? (targeted.Boost == null ? double.NaN :
                Math.Max(0, targeted.Boost.DeltaV - targeted.Delivered))
        };

        private bool TryTargetedTouchdown(Command command, out RetroTouchdown snapshot)
        {
            snapshot = default;
            var active = targeted;
            if (active == null || command.Phase == Phase.Landed) return false;
            BoostbackApproach estimate = null;
            if (active.Leg == TargetedLeg.Planning || active.Leg == TargetedLeg.Boostback || active.Leg == TargetedLeg.Cutoff)
            {
                if (active.Fallback != null && active.Cutoff == null)
                {
                    snapshot = new RetroTouchdown { Status = "boostback_coarse", Waypoint = active.Name };
                    return true;
                }
                estimate = active.Cutoff ?? active.Boost;
            }
            else if (command.Phase == Phase.Coast && !active.StandardFallback && !active.WaitingForEntry)
                estimate = active.Glide;
            if (estimate == null)
            {
                if (active.Leg != TargetedLeg.Planning) return false;
                snapshot = new RetroTouchdown { Status = "calculating", Waypoint = active.Name };
                return true;
            }
            // Use the time the glide was actually published (set when a forecast is
// accepted), not the time of this read: this snapshot is rebuilt on every
// physics frame, so a read-time stamp would make each repeat look new.
                snapshot = new RetroTouchdown { Status = estimate.Touchdown.Status, Waypoint = active.Name,
                    Published = FootprintAtmosphere.Finite(active.AcceptedGlidePublishedUt)
                        ? active.AcceptedGlidePublishedUt : active.CorrectionAt,
                    // The boostback plan is rebuilt on its own schedule, so it carries a
                    // distinct identity: without it a recomputed plan looks like a repeat
                    // read of the previous one and its delta is lost.
                    PlanStamp = active.PlanSequence,
                HasPoint = estimate.Touchdown.HasPoint, UsesFar = estimate.Touchdown.UsesFar,
                Atmospheric = estimate.Touchdown.Atmospheric, Latitude = estimate.Lat, Longitude = estimate.Lon,
                MissDistance = estimate.MissDistance, MissEast = estimate.MissEast, MissNorth = estimate.MissNorth,
                MissBearing = double.NaN, Eta = estimate.TotalSeconds,
                EntrySeconds = estimate.Touchdown.EntrySeconds, LandingSeconds = estimate.Touchdown.LandingSeconds };
            TrackPrediction(snapshot, active);
            return true;
        }

        private bool TryTargetedGlideAttitude(double altitude, bool ignitionBlocked, AttitudeVector retrograde, AttitudeVector up,
            AttitudeVector north, ref double aoa, out Vector3d direction)
        {
            direction = default;
            if (targeted == null || targeted.Body != vessel.mainBody || targeted.Leg != TargetedLeg.Recovery ||
                !UsesCoastAttitude(lastPhase, ignitionBlocked) || altitude >= cfg.EntryBurnAltitude ||
                altitude >= targeted.Body.atmosphereDepth || targeted.WaitingForEntry || targeted.StandardFallback)
                return false;

            GlideOffsets offsets = RequestedDirectGlide(targeted);
            aoa = offsets.Pitch;
            direction = WorldDirection(AttitudeGuidance.DirectGlidePointing(retrograde, up, north, offsets));
            return true;
        }

        private GlideOffsets RequestedDirectGlide(TargetedRecovery active) =>
            active.Glide?.DirectGlide ?? new GlideOffsets(cfg.CoastPitchAoaDegrees, 0);

        private bool ReadTargetedCommand(Flight flight, double now, double elapsed, Vector3d up, Vector3d velocity,
            Vector3d thrust, out Command command, out Vector3d direction)
        {
            try
            {
                bool handled = TryTargetedBoostback(flight, now, elapsed, up, velocity, thrust, out command, out direction);
                if (handled && targeted.Boost != null)
                {
                    ObserveBoostbackCommand(targeted, command.Engines);
                    if (direction.sqrMagnitude > 0)
                    {
                        targeted.LastBoostDirection = direction;
                        TargetedBasis(up, out Vector3d east, out Vector3d north);
                        targeted.TraceDirection = new AttitudeVector(Vector3d.Dot(direction, east),
                            Vector3d.Dot(direction, north), Vector3d.Dot(direction, up));
                        targeted.TraceThrust = new AttitudeVector(Vector3d.Dot(thrust, east),
                            Vector3d.Dot(thrust, north), Vector3d.Dot(thrust, up));
                    }
                }
                return handled;
            }
            catch (Exception failure)
            {
                command = default;
                direction = default;
                if (targeted == null) throw;
                Debug.LogWarning("[RetroLanding] Targeted guidance failed: " + failure.Message);
                if (targeted.Leg == TargetedLeg.Recovery || targeted.Leg == TargetedLeg.Planning)
                {
                    TargetedSearch search = targeted.Leg == TargetedLeg.Planning ? TargetedSearch.Boostback : targeted.Search;
                    CancelTargetedSearch(targeted);
                    TargetedSearchUnavailable(targeted, search, now, "guidance_exception", "Targeted prediction failed. Retrying.");
                    return false;
                }
                AbortBoostback(targeted, "boostback_guidance_failed", "Boostback guidance failed. Checking glide after cutoff.");
                direction = up;
                command = new Command { Phase = Phase.Boostback, Reason = "Boostback cutoff, waiting for engines to shut down" };
                return true;
            }
        }

        private bool TryTargetedBoostback(Flight flight, double now, double elapsed, Vector3d up, Vector3d velocity,
            Vector3d thrust, out Command command, out Vector3d direction)
        {
            command = default;
            direction = default;
            var active = targeted;
            if (active == null || flight.Contact) return false;
            if (active.Leg == TargetedLeg.Boostback || active.Leg == TargetedLeg.Cutoff)
                ObserveBoostbackImpulse(active, flight, up, thrust, elapsed);
            if (active.Body != vessel.mainBody && !active.StandardFallback)
            {
                FallBackTargeted(active, "Target waypoint is on another body. Switching to standard landing.");
            }
            if (flight.SolidBurnActive)
            {
                CancelTargetedSearch(active);
                if (active.Leg == TargetedLeg.Boostback)
                    AbortBoostback(active, "solid_motor_burning", "An active solid motor interrupted Boostback.");
                return false;
            }

            LandingTuning tuning = Tuning;
            if (!active.Tuning.SameFlightSettings(tuning))
            {
                if (active.Leg == TargetedLeg.Boostback)
                    AbortBoostback(active, "settings_changed", "Landing settings changed during Boostback.");
                active.RetryBoostbackAfterCutoff = false;
                CancelTargetedSearch(active);
                Array.Clear(active.Samples, 0, active.Samples.Length);
                Array.Clear(active.Refresh, 0, active.Refresh.Length);
                active.Tuning = tuning;
                active.Glide = null;
                active.LocalApproach = false;
                active.AcceptedGlideUt = double.NaN;
                active.AcceptedGlidePublishedUt = double.NaN;
                active.UseJointPlan = false;
                active.BoostAero = default;
                active.NextSearch = active.GlideSamplesDeadline = active.AeroDeadline = active.RefreshBoostAero = 0;
                active.AeroRequest = TargetedSearch.None;
                active.GlideSampling = null;
                active.GlideHandoffWeight = 1;
                active.GlideCommandAt = double.NegativeInfinity;
                active.GlideIgnitionAim = default;
            }
            else UpdateTargetedOffsets(active, tuning);

            ReadTargetedSearch(active, flight, now);
            if (active.Leg == TargetedLeg.Recovery)
            {
                if (!active.StandardFallback && UsesCoastAttitude(lastPhase, cfg.IgnitionAltitudeBlocked(flight.Height)) &&
                    (flight.Running | flight.Starting | flight.IssuedStarts) == 0)
                {
                    if (!TargetedLandingGuidance.MayStartBoostback(flight.Height, flight.Vz, cfg))
                        active.NextBoostbackRetry = float.PositiveInfinity;
                    bool retryBoostback = !active.LocalApproach && Time.realtimeSinceStartup >= active.NextBoostbackRetry &&
                        TargetedLandingGuidance.CanRetryBoostback(flight, lastPhase, cfg);
                    if (retryBoostback) RequestBoostbackUllage(active);
                    ScheduleTargetedSearch(active, retryBoostback ? TargetedSearch.Boostback : TargetedSearch.Glide,
                        flight, up, velocity, now);
                    if (retryBoostback) TryBeginFallbackBoostback(active, flight, up, velocity, now);
                }
                if (active.Leg == TargetedLeg.Recovery) return false;
            }

            controller.ObserveBoostbackAltitude(flight.SeaLevelAltitude);
            active.ObservedAboveEntry |= flight.SeaLevelAltitude > cfg.EntryBurnAltitude;
            bool mayStart = TargetedLandingGuidance.MayStartBoostback(flight.Height, flight.Vz, cfg);
            if (active.Leg == TargetedLeg.Planning && !mayStart)
            {
                CancelTargetedSearch(active);
                active.Leg = TargetedLeg.Recovery;
                active.NextSearch = 0;
                return false;
            }
            if (active.Leg == TargetedLeg.Planning)
            {
                if ((flight.Running | flight.Starting | flight.IssuedStarts) != 0)
                {
                    TargetedSearchUnavailable(active, TargetedSearch.Boostback, now, "thrust_already_active",
                        "Waiting for separation thrust to clear before retrying Boostback.");
                    return false;
                }
                RequestBoostbackUllage(active);
                ScheduleTargetedSearch(active, TargetedSearch.Boostback, flight, up, velocity, now);
                if (!TryBeginFallbackBoostback(active, flight, up, velocity, now))
                {
                    if (active.Leg == TargetedLeg.Recovery) return false;
                    direction = RoughBoostbackDirection(active, flight, up, velocity);
                    command = new Command { Phase = Phase.Boostback, PrepareBoostbackUllage = true,
                        Reason = "Planning Boostback, aligning and preparing ullage" };
                    return true;
                }
            }

            if (active.Leg == TargetedLeg.Boostback && !active.BoostIgnitionCommitted)
            {
                active.BoostIgnitionCommitted =
                    ((flight.Running | flight.IssuedStarts) & active.Boost.PrecisionEngines) != 0;
                if (!active.BoostIgnitionCommitted && !mayStart)
                    BeginBoostbackCutoff(active, "landing_window_before_ignition");
            }

            if (active.Leg == TargetedLeg.Boostback)
            {
                var correction = FreshBoostbackCorrection(active, now);
                var fallback = active.Fallback;
                bool returnOnly = active.Boost.ReturnOnly;
                bool coarse = fallback != null && !HasBoostbackPrediction(correction);
                if (fallback != null)
                {
                    UpdateFallbackEstimate(active, flight, up, velocity, now);
                    SetBoostbackPrediction(active, PredictionSource(correction, fallback.Source));
                }
                else if (returnOnly)
                    SetBoostbackPrediction(active, PredictionSource(correction, BoostbackPrediction.FarReturn));
                if (fallback != null || returnOnly)
                {
                    if (active.BoostCommandMask != 0 && active.Search == TargetedSearch.Boostback)
                    {
                        CancelTargetedSearch(active);
                        active.NextSearch = 0;
                    }
                }
                direction = BoostbackDirection(active, up);
                if (direction.sqrMagnitude == 0) direction = active.LastBoostDirection.sqrMagnitude > 0 ? active.LastBoostDirection : up;
                UpdateBoostbackReference(active, correction, flight, up, velocity, now);
                var estimate = correction?.CutNow;
                if (active.UseJointPlan && estimate != null && !estimate.Touchdown.EntryCompleted) estimate = null;
                bool finishVerifiedHold = estimate?.ReturnOnly == true && active.BoostStage == BoostbackStage.Fine &&
                    correction.Mask == active.BoostCommandMask && now < active.CorrectionAt + correction.HoldSeconds &&
                    VerifiedReleaseMatches(active, correction);

                string cutoff = coarse ? CoarseBoostbackCutoff(active) : null;
                if (active.BoostIgnitionCommitted)
                {
                    if (BoostbackImpulseRemaining(active) <= 0) cutoff = "impulse_limit";
                    else if (!coarse && !finishVerifiedHold)
                    {
                        // The FAR forecast is the decision maker. The no-lift
                        // impact point is only recorded, so it can be compared
                        // with what Trajectories shows.
                        BallisticCutoff(active, flight, up, velocity);
                        // Fine used to live for a single frame because the cutoff
                        // fired on entry. Hold it off while Fine is still young.
                        bool fineSettled = !FootprintAtmosphere.Finite(active.FineStartedUt) ||
                            now - active.FineStartedUt >= TargetedLandingGuidance.FineGuardSeconds;
                        active.CutoffInputs = estimate == null ? "no_forecast" : string.Format(
                            System.Globalization.CultureInfo.InvariantCulture, "mag={0:F0};e={1:F0};n={2:F0};ret={3};miss={4:F0};pa={5:F1};ph={6:F0};zc={7};bc={8};ba={9:F1};bmin={10:F1};ao={11:R}",
                            Math.Sqrt(estimate.MissEast * estimate.MissEast + estimate.MissNorth * estimate.MissNorth),
                            estimate.MissEast, estimate.MissNorth, estimate.ReturnOnly ? 1 : 0, estimate.MissDistance,
                              AeroProbe.Aoa, AeroProbe.Altitude, AeroProbe.ZeroByCeiling,
                              AeroProbe.BelowCalls, AeroProbe.BelowAoa, AeroProbe.BelowMin,
                              active.CorrectionDownrangeOffset);
                        string verdict = TargetedLandingGuidance.BoostbackCutoffReason(active.DeliveredMagnitude,
                            fallback == null ? active.Boost.BoostThrustDeltaV : 0, now, estimate,
                            active.CorrectionAt, ref active.CutoffTrend);
                        if (fineSettled || verdict == "impulse_limit") cutoff = verdict;
                    }
                }
                if (cutoff != null) BeginBoostbackCutoff(active, cutoff);
                else if (active.BoostStage == BoostbackStage.Fine && correction?.AfterCorrection != null &&
                    now >= active.CorrectionAt + correction.HoldSeconds && VerifiedReleaseMatches(active, correction))
                    BeginBoostbackCutoff(active, "verified_hold_complete");
                else if (now > active.BoostDeadline)
                {
                    AbortBoostback(active, "boostback_timeout", "Boostback timed out. Checking glide after cutoff.");
                }
                else if (active.BoostStage == BoostbackStage.Fine && !active.CutoffTrend.EnteredWindow && correction != null &&
                    correction.Mask == active.Boost.PrecisionEngines && correction.Candidates >= 5 &&
                    correction.AfterCorrection == null && estimate?.Safe == true)
                {
                    AbortBoostback(active, "no_improving_correction", "No useful Boostback correction. Checking glide after cutoff.");
                }
                else if (TryBoostbackBank(active, flight, now, up, estimate, correction, ref direction,
                    out command, out string rejection))
                {
                    if (command.Engines == 0 && (fallback != null || returnOnly && cfg.OptimizeRecoveryTrajectory))
                        ScheduleTargetedSearch(active, TargetedSearch.Boostback, flight, up, velocity, now);
                    else if (command.Engines != 0 && (fallback != null || returnOnly ||
                        (active.BoostStage == BoostbackStage.Full || active.BoostStage == BoostbackStage.Fine) &&
                        (flight.EstablishedThrust & command.Engines) == command.Engines) && active.Work == null &&
                        Time.realtimeSinceStartup >= active.NextSearch)
                    {
                        var live = CaptureBoostbackCorrection(active, flight, up, direction, command);
                        if (live != null) ScheduleTargetedSearch(active, TargetedSearch.Cutoff, flight, up, velocity, now, live);
                    }
                    return true;
                }
                else
                {
                    RejectBoostbackBank(active, flight, mayStart, rejection);
                }
            }

            if (FinishBoostbackCutoff(active, flight, thrust.sqrMagnitude, mayStart, Time.realtimeSinceStartup)) return false;
            direction = active.LastBoostDirection.sqrMagnitude > 0 ? active.LastBoostDirection :
                active.Boost == null ? up : BoostbackDirection(active, up);
            command = new Command { Phase = Phase.Boostback, Reason = "Boostback cutoff: " + active.CutoffReason };
            return true;
        }

        private bool TryBoostbackBank(TargetedRecovery active, Flight flight, double now, Vector3d up,
            BoostbackApproach estimate, BoostbackCorrectionResult correction, ref Vector3d direction,
            out Command command, out string rejection)
        {
            command = default;
            rejection = null;
            long precision = active.Boost.PrecisionEngines;
            var fallback = active.Fallback;
            bool coarse = fallback != null && !HasBoostbackPrediction(correction);
            double remaining = fallback?.Remaining ?? Math.Max(0, active.Boost.DeltaV - active.Delivered);
            var previous = active.BoostStage;
            long previousMask = TargetedLandingGuidance.BoostbackMask(previous, precision, active.Boost.Engines);
            bool useCorrection = previousMask != 0 && correction?.AfterCorrection != null &&
                correction.Mask == previousMask && ReferenceMatches(active) &&
                TargetedLandingGuidance.FollowBoostbackCorrection(previous, now - active.CorrectionAt, correction.HoldSeconds);
            if (useCorrection) direction = BodyFixedBoostbackDirection(correction.Direction, up);
            double angle = Vector3.Angle(frame.up, (Vector3)direction);
            double miss = TargetedLandingGuidance.CanGuideBoostback(estimate) ? estimate.MissDistance : double.PositiveInfinity;
            if (coarse) miss = fallback.Miss;
            var stage = TargetedLandingGuidance.BoostbackStageFor(previous, angle,
                precision != 0 && (flight.EstablishedThrust & precision) == precision, miss, cfg);
            if (coarse && fallback.SamplesFromSource < 2 && previous == BoostbackStage.Initial && stage == BoostbackStage.Full)
                stage = previous;
            long mask = TargetedLandingGuidance.BoostbackMask(stage, precision, active.Boost.Engines);
            // Check only the group this stage will command. While aligning, check the upcoming start group.
            bool main = stage == BoostbackStage.Full;
            long checkedMask = main ? mask : precision;
            if (!controller.TryBoostbackLimits(checkedMask, flight, out double minimum, out double maximum))
            {
                rejection = main ? "main_bank_unavailable" : "precision_bank_unavailable";
                if (cfg.RecordTelemetry)
                    Debug.Log("[RetroLanding] " + rejection + " " + controller.DescribeBoostbackBank(checkedMask, flight));
                return false;
            }
            if (!main) active.TrimMinimum = minimum;
            bool enteringFine = previous != stage && stage == BoostbackStage.Fine;
            if (enteringFine)
            {
                active.FineStartedUt = now;
                CancelTargetedSearch(active);
                active.NextSearch = 0;
                active.Correction = correction = null;
            }
            double thrust = stage == BoostbackStage.Fine ? coarse ?
                remaining * flight.Mass / TargetedLandingGuidance.CorrectionInterval(stage) : minimum : maximum;
            if (coarse && stage == BoostbackStage.Full && angle > TargetedLandingGuidance.BoostbackIgnitionAngle(stage, cfg))
                thrust = minimum;
            if (fallback != null && mask != 0)
            {
                if (now >= fallback.NextFuelCheck || mask != fallback.LastFuelBank)
                {
                    fallback.FuelLimit = active.DeliveredMagnitude + FallbackFuelLimit(active, flight, mask);
                    fallback.LastFuelBank = mask;
                    fallback.NextFuelCheck = now + 0.5;
                }
                double available = Math.Min(fallback.FuelLimit - active.DeliveredMagnitude, BoostbackImpulseRemaining(active));
                if (available < minimum / flight.Mass * cfg.SampleSeconds)
                {
                    rejection = "boostback_fuel_budget_exhausted";
                    return false;
                }
                maximum = Math.Min(maximum, available * flight.Mass / cfg.SampleSeconds);
            }
            if (stage == BoostbackStage.Fine && useCorrection && correction?.Mask == mask) thrust = correction.Thrust;
            double commandedThrust = mask == 0 ? 0 :
                TargetedLandingGuidance.BoundedBoostbackThrust(thrust, minimum, maximum);
            if (enteringFine)
            {
                // Fine usually starts at minimum thrust. Its deadline must use the thrust of the command.
                double nominalThrust = commandedThrust > 0 ? commandedThrust : maximum;
                double nominal = Math.Max(remaining * flight.Mass / nominalThrust, cfg.AttitudeResponseSeconds);
                double budget = BoostbackImpulseRemaining(active);
                double repairWindow = Math.Min(budget * flight.Mass / Math.Max(1e-3, minimum),
                    Math.Max(nominal, active.Boost.BurnSeconds) * TargetedLandingGuidance.BoostbackImpulseLimit);
                active.BoostDeadline = Math.Max(active.BoostDeadline, now + repairWindow + cfg.AttitudeResponseSeconds);
            }
            active.BoostStage = stage;
            command = new Command
            {
                Phase = Phase.Boostback, Engines = mask, X = mask == 0 ? 0 : commandedThrust / flight.Mass,
                PrepareBoostbackUllage = true,
                BoostbackIgnitionAngle = TargetedLandingGuidance.BoostbackIgnitionAngle(stage, cfg),
                Reason = stage == BoostbackStage.Aligning ? "Aligning for Boostback" :
                    stage == BoostbackStage.Initial ? "Boostback inner bank" :
                    stage == BoostbackStage.Fine ? "Boostback fine turn" :
                    active.UseJointPlan ? "Optimized Boostback" : "Targeted Boostback"
            };
            if (coarse) command.Reason += " (" + fallback.Source + ")";
            else if (active.Prediction == BoostbackPrediction.FarReturn) command.Reason += " (return trajectory)";
            return true;
        }

        private static void RejectBoostbackBank(TargetedRecovery active, Flight flight, bool mayStart, string rejection)
        {
            active.LastBoostbackRejection = rejection;
            bool startup = active.BoostStage == BoostbackStage.Aligning || active.BoostStage == BoostbackStage.Initial;
            bool retry = startup && flight.Running == 0 && mayStart && !active.BoostbackBankRetryUsed &&
                !active.StandardFallback && (rejection == "precision_bank_unavailable" || rejection == "main_bank_unavailable");
            active.RetryBoostbackAfterCutoff = retry;
            active.BoostbackBankRetryUsed |= retry;
            AbortBoostback(active, rejection, retry
                ? "Boostback engine group failed its live check. Replanning after shutdown."
                : "Boostback stopped: " + rejection + ". Checking glide after cutoff.");
        }

        private static bool FinishBoostbackCutoff(TargetedRecovery active, Flight flight, double thrustSquared,
            bool mayStart, float realtime)
        {
            if ((flight.Running | flight.Starting | flight.IssuedStarts) != 0 || !(thrustSquared < 1)) return false;
            active.Leg = TargetedLeg.Recovery;
            active.NextSearch = 0;
            if (active.RetryBoostbackAfterCutoff && !active.StandardFallback && !active.LocalApproach && mayStart)
            {
                active.Boost = active.Cutoff = active.Glide = null;
                active.Fallback = null;
                active.Correction = null;
                active.CutoffTrend = default;
                active.CutoffInputs = "";
                active.BoostStage = BoostbackStage.Aligning;
                active.BoostCommandMask = 0;
                active.BoostIgnitionCommitted = false;
                active.UseJointPlan = false;
                active.NextFallbackAttempt = 0;
                active.NextBoostbackRetry = realtime;
            }
            active.RetryBoostbackAfterCutoff = false;
            return true;
        }

        private Vector3d RoughBoostbackDirection(TargetedRecovery active, Flight flight, Vector3d up, Vector3d velocity)
        {
            Vector3d displacement = active.Body.GetWorldSurfacePosition(active.Latitude, active.Longitude, active.Height) - vessel.CoMD;
            double fallTime = (flight.Vz + Math.Sqrt(flight.Vz * flight.Vz +
                2 * cfg.Gravity * Math.Max(0, flight.Height))) / cfg.Gravity;
            Vector3d change = displacement / Math.Max(1, fallTime) - velocity;
            change -= up * Vector3d.Dot(change, up);
            return change.sqrMagnitude > 0.01 ? change.normalized : up;
        }

        private void ObserveTargetedRecovery(Command command, Flight flight)
        {
            if (targeted == null || targeted.Leg != TargetedLeg.Recovery) return;
            if (command.Phase == Phase.EntryBurn)
            {
                targeted.WaitingForEntry = true;
                CancelTargetedSearch(targeted);
                return;
            }
            if (command.Phase == Phase.Coast && flight.SeaLevelAltitude < cfg.EntryBurnAltitude)
                targeted.WaitingForEntry = false;
            if ((command.Phase == Phase.Yolo || command.Phase == Phase.Recoast) && !targeted.StandardFallback &&
                !cfg.IgnitionAltitudeBlocked(flight.Height))
                FallBackTargeted(targeted, "Landing recovery took priority over the waypoint. Continuing with standard landing.");
            if (command.Phase == Phase.Main || command.Phase == Phase.Final || command.Phase == Phase.Landed)
            {
                targeted.NextBoostbackRetry = float.PositiveInfinity;
                CancelTargetedSearch(targeted);
            }
        }

        private Vector3d BoostbackDirection(TargetedRecovery active, Vector3d up)
        {
            TargetedBasis(up, out Vector3d east, out Vector3d north);
            // Fine tune is a horizontal correction. The planner can return an
            // upward impulse of the same size as the horizontal one, which
            // pitched the hull up to 82 degrees above the horizon and saturated
            // the pitch input on the 00:18 flight. Cap the vertical share.
            double horizontal = Controller.Norm(active.Boost.EastDeltaV, active.Boost.NorthDeltaV);
            double upDelta = active.Boost.UpDeltaV;
            double cap = Math.Max(0.01, horizontal * TargetedLandingGuidance.BoostbackUpShare);
            if (Math.Abs(upDelta) > cap) upDelta = Math.Sign(upDelta) * cap;
            return (east * active.Boost.EastDeltaV + north * active.Boost.NorthDeltaV + up * upDelta).normalized;
        }

        private void TargetedBasis(Vector3d up, out Vector3d east, out Vector3d north)
        {
            north = WorldDirection(LocalNorth(up));
            CelestialBody body = vessel.mainBody;
            double lat = Math.Max(-89.99, Math.Min(89.99, vessel.latitude));
            Vector3d e = body.GetWorldSurfacePosition(lat, vessel.longitude + 0.01, 0) -
                         body.GetWorldSurfacePosition(lat, vessel.longitude - 0.01, 0);
            east = (e - up * Vector3d.Dot(e, up)).normalized;
        }

        private void ReadTargetedSearch(TargetedRecovery active, Flight flight, double now)
        {
            if (active.Work == null || !active.Work.IsCompleted) return;
            var finished = active.Work;
            TargetedSearch search = active.Search;
            active.Work = null;
            active.Search = TargetedSearch.None;
            active.Cancellation.Dispose();
            active.Cancellation = null;
            if (finished.Status != TaskStatus.RanToCompletion)
            {
                _ = finished.Exception;
                TargetedSearchUnavailable(active, search, now, "task_failed", "Targeted prediction failed. Retrying.");
                return;
            }

            BoostbackPreviewResult plan = finished.Result;
            active.LastSearchMilliseconds = plan.RunMilliseconds;
            active.LastSearchTraces = plan.Footprints;
            if (search == TargetedSearch.Cutoff)
            {
                if (active.Leg == TargetedLeg.Boostback && now - active.CapturedAt <= BoostbackCorrectionLifetime(active.BoostStage))
                {
                    if ((active.Fallback != null || active.Boost.ReturnOnly) && !HasBoostbackPrediction(plan.Correction)) return;
                    active.Correction = plan.Correction;
                    active.PlanSequence++;
                    active.CorrectionAt = active.CapturedAt;
                    active.CorrectionDownrangeOffset = active.SearchDownrangeOffset;
                    active.Cutoff = plan.Correction?.CutNow;
                }
                return;
            }
            if (search == TargetedSearch.Boostback)
            {
                active.LastBoostbackPlan = plan;
                active.LastBoostbackPlanAt = active.CapturedAt;
                active.LastBoostbackRejection = null;
                if (active.BoostCommandMask != 0 || active.BoostIgnitionCommitted) return;
                if (!TargetedLandingGuidance.MayStartBoostback(flight.Height, flight.Vz, cfg))
                {
                    active.LastBoostbackRejection = "window_closed";
                    active.Leg = TargetedLeg.Recovery;
                    active.NextBoostbackRetry = float.PositiveInfinity;
                    active.NextSearch = 0;
                    return;
                }
                if (now - active.CapturedAt > 1)
                {
                    active.LastBoostbackRejection = "stale_plan";
                    if (active.Leg == TargetedLeg.Recovery)
                        DeferBoostbackPlan(active, "stale_plan", "Boostback prediction expired. Retrying from a fresh flight state.");
                    active.NextSearch = 0;
                    return;
                }
                if (plan.Status == "no_burn_required")
                {
                    active.Boost = null;
                    active.Fallback = null;
                    active.Leg = TargetedLeg.Recovery;
                    active.NextBoostbackRetry = float.PositiveInfinity;
                    active.NextSearch = 0;
                    active.Warning = null;
                    return;
                }
                bool usable = plan.Status == "return_planned" || plan.Status == "planned" || plan.Status == "planned_with_trim";
                if (!usable || !TargetedLandingGuidance.CanGuideBoostback(plan.DefaultAoa) || plan.DefaultAoa.Engines == 0)
                {
                    active.LastBoostbackRejection = "no_accepted_plan";
                    if (active.Leg != TargetedLeg.Boostback)
                        DeferBoostbackPlan(active, "no_accepted_plan", "No accepted Boostback trajectory yet. Retrying from the next flight state.");
                    return;
                }
                if ((flight.Running | flight.Starting | flight.IssuedStarts) != 0 ||
                    !controller.CanUseBoostbackBank(plan.DefaultAoa.Engines, flight, out _))
                {
                    active.LastBoostbackRejection = "main_bank_unavailable";
                    if (active.Leg != TargetedLeg.Boostback)
                        DeferBoostbackPlan(active, "main_bank_unavailable", "Boostback main engine group did not pass the live check. Retrying.");
                    return;
                }
                if (!controller.TryBoostbackLimits(plan.DefaultAoa.PrecisionEngines, flight, out double minimum, out _))
                {
                    active.LastBoostbackRejection = "precision_bank_unavailable";
                    if (active.Leg != TargetedLeg.Boostback)
                        DeferBoostbackPlan(active, "precision_bank_unavailable", "Boostback precision engine group did not pass the live check. Retrying.");
                    return;
                }

                active.Boost = plan.DefaultAoa;
                active.CutoffReason = null;
                active.PlanSequence++;
                active.Fallback = null;
                SetBoostbackPrediction(active, active.Boost.ReturnOnly ? BoostbackPrediction.FarReturn : BoostbackPrediction.Far);
                active.TrimMinimum = minimum;
                active.UseJointPlan = active.Boost.JointPlan;
                active.Glide = plan.GlideApproach;
                double actualAlignment = Vector3.Angle(frame.up, (Vector3)BoostbackDirection(active,
                    (vessel.CoMD - active.Body.position).normalized)) / TurnDegreesPerSecond;
                active.BoostDeadline = now + Math.Max(active.Boost.CutoffSeconds, actualAlignment +
                    controller.BoostbackSpoolSeconds(active.Boost.Engines, flight) +
                    active.Boost.BurnSeconds * TargetedLandingGuidance.BoostbackImpulseLimit) +
                    Math.Max(1, cfg.AttitudeResponseSeconds);
                active.Leg = TargetedLeg.Boostback;
                active.NextBoostbackRetry = float.PositiveInfinity;
                active.NextSearch = 0;
                active.Warning = null;
                return;
            }

            if (!UsesCoastAttitude(lastPhase, cfg.IgnitionAltitudeBlocked(flight.Height))) return;
            double tolerance = TargetedLandingGuidance.GlideTolerance(flight.SeaLevelAltitude, active.Height, cfg);
            active.GlideDecision = plan.GlideDecision;
            active.HeldGlideMiss = plan.HeldGlideMiss;
            if (plan.GlideApproach?.Safe != true)
            {
                active.Warning = "No safe targeted glide found yet. Rechecking during descent.";
                return;
            }
            if (active.GlideHandoffWeight < 1 &&
                (!plan.GlideApproach.DirectGlide.HasValue ||
                 !plan.GlideApproach.DirectGlide.Value.Equals(RequestedDirectGlide(active))))
                return;
            if (plan.GlideApproach.DirectGlide.HasValue &&
                !plan.GlideApproach.DirectGlide.Value.Equals(RequestedDirectGlide(active)))
                active.GlideCommandAt = now;
            active.Glide = plan.GlideApproach;
            active.LocalApproach = plan.KeepingLocalApproach;
            active.AcceptedGlideUt = active.CapturedAt;
            active.AcceptedGlidePublishedUt = now;
            active.Warning = active.Glide.MissDistance <= tolerance ? null :
                "Predicted miss exceeds the current glide tolerance. Tracking the closest safe glide and rechecking.";
        }

        private void ScheduleTargetedSearch(TargetedRecovery active, TargetedSearch search, Flight flight,
            Vector3d up, Vector3d velocity, double now, BoostbackCorrectionInput correction = null)
        {
            float realtime = Time.realtimeSinceStartup;
            if (active.Work != null || realtime < active.NextSearch) return;
            if (cfg.MinimumCoastPitch > cfg.CoastPitchAoaDegrees || cfg.CoastPitchAoaDegrees > cfg.MaximumCoastPitch)
            {
                TargetedSearchUnavailable(active, search, now, "invalid_aoa_range", "Default AoA is outside the configured bounds. Retrying.");
                return;
            }
            if (active.Body.atmosphere && !farCoast.CanSampleFootprint)
            {
                active.AeroSampleStatus = FarSampleStatus.Unavailable;
                TargetedSearchUnavailable(active, search, now, "far_unavailable", "FAR aero samples are unavailable. Retrying.");
                return;
            }
            if (active.AeroRequest != search)
            {
                active.AeroRequest = search;
                active.AeroDeadline = active.GlideSamplesDeadline = 0;
            }
            if (NeedsGlideBounds(active, search) && active.GlideSamplesDeadline == 0)
                active.GlideSamplesDeadline = realtime + 1;
            if (active.AeroDeadline == 0) active.AeroDeadline = realtime + 2;
            if (!CaptureTargetedAtmosphere(active, search, flight, up, velocity, realtime,
                out FootprintAtmosphere nominal, out FootprintAtmosphere minimum, out FootprintAtmosphere maximum,
                out FootprintAtmosphere boostbackAtmosphere))
            {
                if (realtime >= active.AeroDeadline)
                {
                    active.AeroDeadline = active.GlideSamplesDeadline = 0;
                    active.NextSearch = realtime + 0.5f;
                    TargetedSearchUnavailable(active, search, now, "far_sample_timeout", "FAR aero samples were not ready in time. Retrying.");
                }
                return;
            }
            bool trackLiveGlide = search == TargetedSearch.Glide && flight.SeaLevelAltitude < cfg.EntryBurnAltitude &&
                flight.SeaLevelAltitude < active.Body.atmosphereDepth && flight.Vz <= 0 && !active.WaitingForEntry;
            if (active.LocalApproach && search == TargetedSearch.Glide && !trackLiveGlide) return;
            DirectGlideAero directGlideAero = trackLiveGlide && MatchingGlideSamples(active.GlideSampling, flight, cfg, rollDegrees)
                ? active.GlideSampling.Ready : null;
            if (trackLiveGlide && directGlideAero == null) return;
            active.AeroDeadline = active.GlideSamplesDeadline = 0;
            active.AeroSampleStatus = FarSampleStatus.Ready;

            TargetedBasis(up, out Vector3d east, out Vector3d north);
            Engine[] specs = controller.CaptureEngineMeasurements(out Torque backupTorque);
            for (int i = 0; i < specs.Length; i++)
                if (specs[i].Ignitions != engines[i].Ignitions)
                    specs[i] = specs[i].WithIgnitions(engines[i].Ignitions);
            // A rolling cutoff forecast begins after shutting the boostback bank down.
            flight.Running = flight.Starting = flight.IssuedStarts = 0;
            flight.EngineThrustAccelerations = null;
            flight.IgnitionElapsed = null;
            flight.AeroForecast = null;
            flight.AlignmentSeconds = 0;
            double usable = flight.Propellant?.ReachableTons(flight.Restartable) ?? 0;
            if (usable <= 0 || flight.Mass <= 0)
            {
                TargetedSearchUnavailable(active, search, now, "no_reachable_propellant", "No reachable propellant estimate for targeted recovery. Retrying.");
                return;
            }

            double dry = Math.Max(0.001, flight.Mass - usable);
            double isp = cfg.SpecificImpulse;
            foreach (Engine engine in specs) isp = Math.Max(isp, engine.SpecificImpulse);
            GlideOffsets observedGlideOffsets = default;
            bool glideAttitudeMeasured = false;
            if (trackLiveGlide)
            {
                glideAttitudeMeasured = true;
                observedGlideOffsets = AttitudeGuidance.DirectGlideAngles(AttitudeCoordinates(-velocity.normalized),
                    AttitudeCoordinates(frame.up), AttitudeCoordinates(up), LocalNorth(up));
            }
            // Attitude actually flown, not the value the plan assumes: the forecast
            // used the configured AoA while the vehicle flew a different one, which
            // understated lift by hundreds of metres.
              // observedGlideOffsets already holds the measured offset from
              // retrograde, so both phases read the attitude actually flown.
              // GlideOffsets.Pitch is in degrees, so the gate is in degrees too.
              // The value is only trusted while the vehicle is actually
              // descending: during the boostback turn it points forward and
              // carries no information about the powered attitude.
              double measuredGlideAoa = observedGlideOffsets.Pitch;
            bool poweredSample = glideAttitudeMeasured && Vector3d.Dot(velocity, up) < 0 && Math.Abs(observedGlideOffsets.Pitch) < 60;
              double measuredPoweredAoa = poweredSample ? observedGlideOffsets.Pitch : double.NaN;
            double latitude = vessel.latitude, longitude = vessel.longitude;
            double searchOffset = CaptureTargetedSearchAim(active, search, latitude, longitude, active.Body.Radius,
                out double aimLatitude, out double aimLongitude);
            var input = new BoostbackPreviewInput
            {
                Flight = flight, Engines = specs, Settings = cfg.Copy(), BackupTorque = backupTorque,
                Radius = active.Body.Radius, RotationRate = RotationRate(active.Body),
                Latitude = latitude, Longitude = longitude,
                EastSpeed = Vector3d.Dot(east, velocity), NorthSpeed = Vector3d.Dot(north, velocity),
                BoostbackBodyAxis = new AttitudeVector(Vector3d.Dot(east, frame.up),
                    Vector3d.Dot(north, frame.up), Vector3d.Dot(up, frame.up)),
                BoostbackTurnRate = TurnDegreesPerSecond * AttitudeGuidance.Degree,
                WaypointLatitude = aimLatitude, WaypointLongitude = aimLongitude,
                WaypointHeight = active.Height,
                PositionTolerance = search == TargetedSearch.Glide
                    ? TargetedLandingGuidance.GlideTolerance(flight.SeaLevelAltitude, active.Height, cfg)
                    : TargetedLandingGuidance.ApproachTolerance,
                DryMass = dry,
                MaxDeltaV = search == TargetedSearch.Boostback ? isp * Settings.G0 * Math.Log(flight.Mass / dry) : 0,
                DefaultAtmosphere = nominal, MinimumAtmosphere = minimum, MaximumAtmosphere = maximum,
                BoostbackAtmosphere = boostbackAtmosphere, ObservedAboveEntry = active.ObservedAboveEntry,
                EntryTiltDegrees = search == TargetedSearch.Cutoff && active.UseJointPlan
                    ? active.Boost.BurnDirections.EntryTilt : 0,
                EntryNoseDownAtmosphere = nominal.WithPitchSample(active.Samples[4]),
                EntryNoseUpAtmosphere = nominal.WithPitchSample(active.Samples[5]),
                TrackLiveGlide = trackLiveGlide,
                GlideTimeAvailable = trackLiveGlide ? embeddedFlight?.IgnitionWait ?? double.NaN : double.NaN,
                DirectGlideAero = directGlideAero,
                ObservedGlideOffsets = observedGlideOffsets,
                MeasuredGlideAoa = measuredGlideAoa,
                MeasuredPoweredAoa = measuredPoweredAoa,
                MeasuredGlideAoaValid = true,
                MeasuredPoweredAoaValid = FootprintAtmosphere.Finite(measuredPoweredAoa),
                PoweredSampleTaken = poweredSample,
                RequestedGlideOffsets = RequestedDirectGlide(active),
                KeepLocalApproach = active.LocalApproach,
                LocalApproachRadius = TargetedLandingGuidance.LocalApproachRadius(flight.Height),
                GlideHandoffWeight = active.GlideHandoffWeight,
                GlideCommandAge = now - active.GlideCommandAt,
                PreferredGlideAoa = active.Glide?.PitchAoa ?? double.NaN,
                // No reliable powered-attitude estimate exists during boostback,
                // so the forecast assumes 2.5x the configured coast AoA (-8 -> -20).
                PoweredAoa = 2.5 * cfg.CoastPitchAoaDegrees,
                PreferredGlideBank = active.Glide?.GlideBank ?? 0
            };
            active.CapturedAt = now;
            active.SearchDownrangeOffset = searchOffset;
            active.Search = search;
            active.NextSearch = realtime + (float)(search == TargetedSearch.Cutoff
                ? TargetedLandingGuidance.CorrectionInterval(active.BoostStage) : 1.0);
            active.Cancellation = new CancellationTokenSource();
            CancellationToken token = active.Cancellation.Token;
            bool planReturn = search == TargetedSearch.Boostback && active.Boost?.ReturnOnly != true;
            active.Work = Task.Run(() =>
            {
                if (correction != null) return BoostbackPreview.Correct(input, correction, token);
                if (planReturn) return BoostbackPreview.PlanReturn(input, token);
                return BoostbackPreview.Plan(input, token, search == TargetedSearch.Glide);
            }, token);
        }

        private static double CaptureTargetedSearchAim(TargetedRecovery active, TargetedSearch search,
            double latitude, double longitude, double radius, out double aimLatitude, out double aimLongitude)
        {
            aimLatitude = active.Latitude;
            aimLongitude = active.Longitude;
            double offset = search == TargetedSearch.Glide ? active.Tuning.LandingDownrangeOffset : active.Tuning.BoostbackDownrangeOffset;
            double north = (aimLatitude - latitude) * AttitudeGuidance.Degree * radius;
            double east = (aimLongitude - longitude) * AttitudeGuidance.Degree * radius * Math.Cos(latitude * AttitudeGuidance.Degree);
            double span = Math.Sqrt(north * north + east * east);
            if (!(span > 50) || !FootprintAtmosphere.Finite(offset) || offset == 0) return 0;
            double scale = offset / span;
            FootprintGeometry.Destination(active.Latitude, active.Longitude, north * scale, east * scale, radius,
                out aimLatitude, out aimLongitude);
            return offset;
        }

        private static double RotationRate(CelestialBody body) =>
            body.rotates && Math.Abs(body.rotationPeriod) > 1e-6 ? 2 * Math.PI / body.rotationPeriod : 0;

        private bool CaptureTargetedAtmosphere(TargetedRecovery active, TargetedSearch search, Flight flight, Vector3d up,
            Vector3d velocity, float now, out FootprintAtmosphere nominal, out FootprintAtmosphere minimum,
            out FootprintAtmosphere maximum, out FootprintAtmosphere boostback)
        {
            var body = active.Body;
            nominal = minimum = maximum = boostback = null;
            if (!body.atmosphere)
            {
                nominal = minimum = maximum = new FootprintAtmosphere(0, null, default, default, true);
                return true;
            }
            double depth = body.atmosphereDepth;
            bool needEntryTrim = NeedsEntryTrim(active, search);
            int required = needEntryTrim ? 6 : NeedsGlideBounds(active, search) ? 4 : 2;
            // First fill missing samples. A failing refresh of an existing one
            // must not consume the only slot while a required sample is missing.
            bool missing = !active.Samples[0].Valid || !active.Samples[1].Valid;
            for (int i = 0; i < required; i++)
            {
                double pitch = TargetPitch(i);
                if (i != 0 && pitch == 0 && active.Samples[0].Valid)
                {
                    active.Samples[i] = active.Samples[0];
                    continue;
                }
                if (i > 1 && i < 4 && pitch == cfg.CoastPitchAoaDegrees && active.Samples[1].Valid)
                {
                    active.Samples[i] = active.Samples[1];
                    continue;
                }
                if (now < active.Refresh[i] || missing && (i >= 2 || active.Samples[i].Valid)) continue;
                double altitude = Math.Min(depth * 0.85, Math.Max(0, flight.SeaLevelAltitude));
                if (i >= 4) altitude = Math.Min(altitude, cfg.EntryBurnAltitude);
                else if (i > 0) altitude = Math.Min(altitude, cfg.EntryBurnAltitude * 0.85);
                if (velocity.sqrMagnitude < 4) { active.AeroSampleStatus = FarSampleStatus.Slow; return false; }
                var direction = AttitudeGuidance.BankedCoastPointing(AttitudeCoordinates(-velocity.normalized),
                    AttitudeCoordinates(up), LocalNorth(up), 0, pitch, out AttitudeVector forward);
                if (i >= 4)
                    forward = new AttitudeGuidance().RollForward(direction, AttitudeCoordinates(up),
                        LocalNorth(up), rollDegrees, cfg.SampleSeconds);
                if (farCoast.TryFootprintAero(vessel, frame, velocity, up, WorldDirection(direction), altitude,
                    body.GetPressure(altitude), out FootprintAero sample, out FarSampleStatus status, WorldDirection(forward)))
                {
                    active.Samples[i] = sample;
                    active.Refresh[i] = now + 2;
                }
                else if (i < 2 && !active.Samples[i].Valid) RecordTargetedAeroDenial(active, status);
            }
            if (!active.Samples[0].Valid || !active.Samples[1].Valid) return false;
            if ((search == TargetedSearch.Boostback || search == TargetedSearch.Cutoff) &&
                flight.SeaLevelAltitude < depth && now >= active.RefreshBoostAero)
            {
                double altitude = Math.Max(0, flight.SeaLevelAltitude);
                Vector3d direction = search == TargetedSearch.Cutoff && active.LastBoostDirection.sqrMagnitude > 0
                    ? active.LastBoostDirection : RoughBoostbackDirection(active, flight, up, velocity);
                if (farCoast.TryFootprintAero(vessel, frame, velocity, up, direction, altitude,
                    body.GetPressure(altitude), out FootprintAero sample, out FarSampleStatus status))
                {
                    active.BoostAero = sample;
                    active.RefreshBoostAero = now + 2;
                }
                else if (missing && search == TargetedSearch.Boostback && status == FarSampleStatus.FrameBudget)
                    return false;
            }
            if (now < active.GlideSamplesDeadline &&
                (required > 2 && (!active.Samples[2].Valid || !active.Samples[3].Valid) ||
                 needEntryTrim && (!active.Samples[4].Valid || !active.Samples[5].Valid))) return false;
            double[] pressure = ReadFootprintPressure(body);
            nominal = SampledFootprintAtmosphere(depth, pressure, active.Samples[0], active.Samples[1], true,
                cfg.CoastPitchAoaDegrees);
            if (search != TargetedSearch.Glide && active.BoostAero.Valid && now < active.RefreshBoostAero)
                boostback = new FootprintAtmosphere(depth, pressure, active.Samples[0], active.BoostAero, true);
            if (required > 2)
            {
                if (active.Samples[2].Valid)
                    minimum = SampledFootprintAtmosphere(depth, pressure, active.Samples[0], active.Samples[2], true,
                        cfg.MinimumCoastPitch);
                if (active.Samples[3].Valid)
                    maximum = SampledFootprintAtmosphere(depth, pressure, active.Samples[0], active.Samples[3], true,
                        cfg.MaximumCoastPitch);
            }
            return true;
        }

        private static void RecordTargetedAeroDenial(TargetedRecovery active, FarSampleStatus status)
        {
            active.AeroSampleStatus = status;
            switch (status)
            {
                case FarSampleStatus.FrameBudget: active.AeroBudgetDenied++; break;
                case FarSampleStatus.VoxelPending: active.AeroVoxelPending++; break;
                case FarSampleStatus.InvalidForce:
                case FarSampleStatus.Error: active.AeroInvalid++; break;
            }
        }

        private bool NeedsGlideBounds(TargetedRecovery active, TargetedSearch search) =>
            search == TargetedSearch.Glide || NeedsEntryTrim(active, search);

        private bool NeedsEntryTrim(TargetedRecovery active, TargetedSearch search) =>
            search == TargetedSearch.Boostback && active.Boost?.ReturnOnly == true && cfg.OptimizeRecoveryTrajectory ||
            search == TargetedSearch.Cutoff && active.UseJointPlan;

        private double TargetPitch(int index)
        {
            switch (index)
            {
                case 0: return 0;
                case 1: return cfg.CoastPitchAoaDegrees;
                case 2: return cfg.MinimumCoastPitch;
                case 3: return cfg.MaximumCoastPitch;
                case 4: return -BoostbackPreview.EntryTrimAngle;
                default: return BoostbackPreview.EntryTrimAngle;
            }
        }
    }
}

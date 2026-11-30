using System;
using System.Globalization;
using ArmorOverhaul.ArmorControl.Protocol;
using KspRetroLanding;
using LandingPoc;
using MuMech;
using UnityEngine;

namespace ArmorOverhaul.ArmorControl.Core
{
    internal sealed class RetroLandingControl
    {
        private KspLanding pilot;
        private Vessel ship;
        private Guid lastVessel;
        private MechJebCore mechJeb;
        private bool previousInhibit;
        private bool standaloneLoaded;
        private string lastStatus;
        private bool reportedEngineBayFailure;
        private Action releaseRemoteControl;

        internal bool Active => !ReferenceEquals(ship, null);

        internal void Initialize(GameObject host, double defaultMaxG, Action releaseControl)
        {
            if (pilot != null) return;
            pilot = host.AddComponent<KspLanding>();
            pilot.SetThrustLimit(defaultMaxG * Settings.G0);
            releaseRemoteControl = releaseControl;
            foreach (AssemblyLoader.LoadedAssembly loaded in AssemblyLoader.loadedAssemblies)
                if (loaded.assembly?.GetName().Name == "KSP_Landing_Assist")
                    standaloneLoaded = true;
            if (!standaloneLoaded)
                pilot.BindGameWindow(source => Start(FlightGlobals.ActiveVessel, source), () => Stop("Recovery stopped"));
        }

        private string CheckStart(Vessel vessel)
        {
            if (standaloneLoaded) return "Disable the standalone Retro Landing plugin and restart KSP.";
            if (pilot == null) return "Retro Landing controller unavailable.";
            if (vessel == null || vessel != FlightGlobals.ActiveVessel || !vessel.loaded || vessel.packed ||
                vessel.LandedOrSplashed || vessel.situation == Vessel.Situations.PRELAUNCH)
                return "An airborne, loaded vessel is required";
            if (pilot.OnRails) return "End on-rails warp before starting landing control.";
            if (vessel.orbit == null || (vessel.situation != Vessel.Situations.FLYING &&
                vessel.orbit.PeA >= vessel.mainBody.atmosphereDepth)) return "A suborbital descent is required";
            if (!vessel.IsControllable || vessel.ReferenceTransform == null || vessel.Autopilot?.SAS == null)
                return "Vessel attitude control is unavailable";
            return null;
        }

        internal string Start(Vessel vessel, LandingTargetSource? targetSource = null, string expectedTargetVesselId = null)
        {
            if (Active) return vessel == ship ? null : "Another recovery is active";
            string reason = CheckStart(vessel);
            if (reason != null) return reason;
            if (!HasEnabledEngine(vessel)) return "No enabled landing engine modules.";
            if (targetSource == LandingTargetSource.Waypoint && !KspLanding.HasTargetedWaypoint(vessel))
                return "Select a navigation waypoint on the current body.";
            if (targetSource == LandingTargetSource.LandedVessel)
            {
                Vessel anchor = KspLanding.LandedTargetFor(vessel);
                if (anchor == null) return "Select a landed vessel on the current body as the KSP target.";
                if (!string.IsNullOrEmpty(expectedTargetVesselId) &&
                    !string.Equals(expectedTargetVesselId, anchor.id.ToString("N"), StringComparison.OrdinalIgnoreCase))
                    return "The selected landed vessel changed.";
                expectedTargetVesselId = anchor.id.ToString("N");
            }

            ship = vessel;
            lastVessel = vessel.id;
            mechJeb = vessel.GetMasterMechJeb();
            previousInhibit = mechJeb != null && mechJeb.DeactivateControl;
            try
            {
                if (mechJeb != null)
                {
                    EndMechJebFlight(mechJeb);
                    mechJeb.DeactivateControl = true;
                }
                if (targetSource.HasValue)
                {
                    if (!pilot.EngageTargetedEmbedded(targetSource.Value, expectedTargetVesselId: expectedTargetVesselId))
                    {
                        string failure = "Targeted control could not be initialized.";
                        Stop(failure);
                        return failure;
                    }
                }
                else pilot.EngageEmbedded();
                if (!pilot.IsIdle)
                {
                    releaseRemoteControl();
                    lastStatus = null;
                    return null;
                }
                reason = pilot.State;
            }
            catch (Exception error)
            {
                reason = error.Message;
                Debug.LogException(error);
            }
            Stop(reason);
            return reason;
        }

        internal void Tick()
        {
            if (!Active) return;
            if (pilot == null || pilot.IsIdle) Stop(pilot == null ? "Flight scene ended" : pilot.State);
            else if (!HighLogic.LoadedSceneIsFlight || ship == null || ship != FlightGlobals.ActiveVessel ||
                (mechJeb != null && !mechJeb.DeactivateControl)) Stop("Vessel control changed");
        }

        internal void Stop(string status)
        {
            if (!Active) return;
            try
            {
                if (pilot != null && !pilot.IsIdle) pilot.Disengage();
            }
            finally
            {
                if (mechJeb != null) mechJeb.DeactivateControl = previousInhibit;
                ship = null;
                mechJeb = null;
                lastStatus = status;
            }
        }

        internal string UpdateSetting(string field, string value)
        {
            if (pilot == null) return "Retro Landing controller unavailable.";
            var tuning = pilot.Tuning;
            if (field == "optimizeFuel")
            {
                if (!bool.TryParse(value, out tuning.OptimizeFuel)) return "Invalid Retro Landing setting.";
            }
            else if (field == "optimizeRecoveryTrajectory")
            {
                if (!bool.TryParse(value, out tuning.OptimizeRecoveryTrajectory)) return "Invalid Retro Landing setting.";
            }
            else if (field == "recordTelemetry")
            {
                if (!bool.TryParse(value, out tuning.RecordTelemetry)) return "Invalid Retro Landing setting.";
            }
            else if (field == "coastPitchMin" && value == "default")
                tuning.CoastPitchMin = double.NaN;
            else if (field == "coastPitchMax" && value == "default")
                tuning.CoastPitchMax = double.NaN;
            else
            {
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
                    double.IsNaN(number) || double.IsInfinity(number)) return "Invalid Retro Landing setting.";
                switch (field)
                {
                    case "maxG" when number > 0 && number <= 20: tuning.MaxG = number; break;
                    case "boostbackMaxG" when number > 0 && number <= 20: tuning.BoostbackMaxG = number; break;
                    case "entryMaxG" when number > 0 && number <= 20: tuning.EntryMaxG = number; break;
                    case "boostbackStartAoa" when number > 0 && number <= 180: tuning.BoostbackStartAoa = number; break;
                    case "boostbackFineKm" when number > 0 && number <= double.MaxValue / 1000:
                        tuning.BoostbackFineDistance = number * 1000; break;
                    case "finalSeconds" when number > 0: tuning.FinalSeconds = number; break;
                    case "roll": tuning.Roll = AttitudeGuidance.WrapDegrees(number); break;
                    case "coastPitch" when number >= -90 && number <= 90: tuning.CoastPitch = number; break;
                    case "coastPitchMin" when number >= -90 && number <= 90: tuning.CoastPitchMin = number; break;
                    case "coastPitchMax" when number >= -90 && number <= 90: tuning.CoastPitchMax = number; break;
                    case "vesselTargetEastOffset": tuning.VesselTargetEastOffset = number; break;
                    case "boostbackDownrangeOffset": tuning.BoostbackDownrangeOffset = number; break;
                    case "landingDownrangeOffset": tuning.LandingDownrangeOffset = number; break;
                    case "vesselTargetNorthOffset": tuning.VesselTargetNorthOffset = number; break;
                    case "maxIgnitionKm" when number >= 0 && number <= double.MaxValue / 1000:
                        tuning.MaxIgnitionAltitude = number * 1000; break;
                    case "entryAltitudeKm" when number > 0 && number <= double.MaxValue / 1000:
                        tuning.EntryAltitude = number * 1000; break;
                    case "entrySpeed" when number > 0: tuning.EntrySpeed = number; break;
                    default: return "Invalid Retro Landing setting.";
                }
            }
            pilot.SaveTuning(tuning);
            return null;
        }

        internal bool UpdateDefaults(bool save)
        {
            if (pilot == null) return false;
            if (save) pilot.SaveDefaults();
            else pilot.ResetDefaults();
            return true;
        }

        internal void Report(Vessel vessel, AutomationSnapshot snapshot)
        {
            if (pilot == null) return;
            bool active = Active && vessel == ship && !pilot.IsIdle;
            RetroEngineBaySnapshot bay = null;
            try
            {
                bay = pilot.CaptureEngineBay(vessel);
                reportedEngineBayFailure = false;
            }
            catch (Exception error)
            {
                if (!reportedEngineBayFailure)
                    Debug.LogWarning("[ArmorControl] Retro Landing engine bay unavailable: " + error.Message);
                reportedEngineBayFailure = true;
            }
            string reason = active ? pilot.DecisionReason : CheckStart(vessel);
            if (!active && reason == null && !HasEnabledEngine(vessel))
                reason = "No enabled landing engine modules.";
            Vessel landedTarget = !active && reason == null ? KspLanding.LandedTargetFor(vessel) : null;
            snapshot.RetroLanding = new RetroLandingSnapshot
            {
                VesselTargetId = landedTarget?.id.ToString("N"), VesselTargetName = landedTarget?.vesselName,
                Tuning = pilot.Tuning, Active = active, CanStart = !active && reason == null,
                CanStartTargeted = !active && reason == null && KspLanding.HasTargetedWaypoint(vessel),
                Targeted = active ? pilot.TargetedReadback : null,
                Status = active ? pilot.CurrentPhase : vessel.id == lastVessel ? lastStatus : null,
                Reason = reason, Flight = active ? pilot.FlightReadback : null, EngineBay = bay,
                LandingResult = pilot.LastLandingFor(vessel)
            };
            snapshot.SuborbitalActive = active;
            snapshot.SuborbitalController = active ? "ArmorControl" : null;
            snapshot.SuborbitalPhase = snapshot.RetroLanding.Status;
            snapshot.SuborbitalWaitReason = active ? reason : null;
            snapshot.SuborbitalThrottle = active ? pilot.CommandedThrottle : double.NaN;
            snapshot.SuborbitalEngineCount = active ? pilot.SelectedCount : 0;
            snapshot.SuborbitalBankChanges = active ? pilot.BankChanges : 0;
            snapshot.SuborbitalDrag = active ? pilot.FarDrag : double.NaN;
            snapshot.SuborbitalAirSource = MapGeometry.Finite(snapshot.SuborbitalDrag) ? "FAR vessel model" : null;
        }

        private static bool HasEnabledEngine(Vessel vessel)
        {
            foreach (Part part in vessel.parts)
            {
                if (part == null || part.Modules == null) continue;
                for (int index = 0; index < part.Modules.Count; index++)
                    if (part.Modules[index] is ModuleEngines engine && engine.isEnabled && engine.moduleIsEnabled &&
                        !EngineBinding.UsesSolidPropellant(engine))
                        return true;
            }
            return false;
        }

        private static void EndMechJebFlight(MechJebCore core)
        {
            var ascent = core.GetComputerModule<MechJebModuleAscentAutopilot>();
            if (ascent != null)
            {
                ascent.timedLaunch = false;
                if (ascent.enabled) ascent.enabled = false;
            }
            if (core.landing?.enabled == true) core.landing.StopLanding();
            var node = core.GetComputerModule<MechJebModuleNodeExecutor>();
            if (node?.enabled == true) node.Abort();
            var docking = core.GetComputerModule<MechJebModuleDockingAutopilot>();
            if (docking?.enabled == true) docking.enabled = false;
            var rendezvous = core.GetComputerModule<MechJebModuleRendezvousAutopilot>();
            if (rendezvous?.enabled == true) rendezvous.enabled = false;
            var staging = core.GetComputerModule<MechJebModuleStagingController>();
            if (staging?.enabled == true) staging.enabled = false;
            var smart = core.GetComputerModule<MechJebModuleSmartASS>();
            if (smart != null && smart.target != MechJebModuleSmartASS.Target.OFF)
            {
                smart.target = MechJebModuleSmartASS.Target.OFF;
                smart.mode = MechJebModuleSmartASS.Target2Mode[(int)smart.target];
                smart.Engage(true);
            }
            if (core.attitude?.enabled == true) core.attitude.attitudeDeactivate();
            if (core.thrust?.enabled == true) core.thrust.ThrustOff();
        }
    }
}

using KspRetroLanding;
using UnityEngine;

namespace ArmorOverhaul.ArmorControl.Protocol
{
    internal sealed class RetroLandingSnapshot
    {
        internal LandingTuning Tuning;
        internal bool Active;
        internal bool CanStart;
        internal bool CanStartTargeted;
        internal string VesselTargetId, VesselTargetName;
        internal RetroTargetedSnapshot Targeted;
        internal string Status;
        internal string Reason;
        internal RetroLandingFlight? Flight;
        internal RetroLandingResult LandingResult;
        internal RetroEngineBaySnapshot EngineBay;
    }

    internal sealed class RetroLandingResult
    {
        internal string Waypoint, Settling;
        internal double Ut, Latitude, Longitude, MissDistance, MissEast, MissNorth;
    }

    internal sealed class RetroTargetedSnapshot
    {
        internal string Waypoint, State, Warning;
        internal bool Fallback, VesselTarget;
        internal double Pitch, Bank, BoostRemaining, EastOffset, NorthOffset;
    }

    internal struct RetroLandingFlight
    {
        internal double Height;
        internal double VerticalSpeed;
        internal double HorizontalSpeed;
        internal double IgnitionWait;
        internal double PitchAoa;
        internal double TargetAoa;
        internal double SurfaceSpeed;
        internal double EntrySpeed;
        internal RetroTouchdown? Touchdown;
    }

    internal struct RetroTouchdown
    {
        internal string Status, Waypoint;
        internal bool HasPoint, UsesFar, Atmospheric;
        internal double Latitude, Longitude, MissDistance, MissBearing, MissEast, MissNorth, Eta, EntrySeconds, LandingSeconds;
        // Universal time this snapshot was produced. TrackPrediction uses it to
        // tell a repeat read of one snapshot from a genuinely new forecast; the
        // boostback correction timestamp stays constant through the coast and
        // cannot serve as that identity.
        internal double Published;
        // Identity of the boostback plan that produced this snapshot. The plan is
        // rebuilt on its own schedule, so it needs a stamp distinct from the glide
        // publish time; otherwise a recompute looks like a repeat read.
        internal double PlanStamp;
    }

    internal sealed class RetroEngineBaySnapshot
    {
        internal RetroEngineSnapshot[] Engines;
        internal Vector2 Center, ThrustCenter, MassCenter;
        internal float Radius, Thrust;
        internal int Producing, Commanded;
    }

    internal sealed class RetroEngineSnapshot
    {
        internal uint PartId;
        internal int ModuleIndex;
        internal string Name, Label;
        internal bool Producing, Commanded;
        internal float Thrust;
        internal Vector2[] Nozzles;
    }
}

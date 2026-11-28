namespace ArmorOverhaul.ArmorControl.Protocol
{
    internal sealed class VesselEffectsSnapshot
    {
        internal long Sequence;
        internal string VesselId;
        internal long ImageRevision;
        internal RcsModuleSnapshot[] Rcs = new RcsModuleSnapshot[0];
    }

    internal sealed class RcsModuleSnapshot
    {
        internal uint PartId;
        internal int ModuleIndex;
        internal bool Enabled;
        internal int NozzleCount;
        internal int ActiveNozzles;
        internal double Thrust;
        // Only firing/recently fired nozzles need projection data on the wire.
        internal RcsNozzleSnapshot[] Nozzles = new RcsNozzleSnapshot[0];
    }

    internal sealed class RcsNozzleSnapshot
    {
        internal int Index;
        internal double Thrust;
        internal double VisualThrust;
        internal double Strength;
        internal bool Projected;
        internal double X, Y, Dx, Dy;
    }
}

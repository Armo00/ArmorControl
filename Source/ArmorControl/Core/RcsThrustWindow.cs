using System;

namespace ArmorOverhaul.ArmorControl.Core
{
    // Sample each physics step, publish at a lower rate without losing a brief pulse.
    // Peak is visual only; the readout always uses the most recent actual force.
    internal sealed class RcsThrustWindow
    {
        internal const double MinimumThrust = .000001;
        internal double Current { get; private set; }
        internal double Peak { get; private set; }
        internal void Sample(bool available, double thrust)
        {
            Current = available && !double.IsNaN(thrust) && !double.IsInfinity(thrust)
                && thrust > MinimumThrust ? thrust : 0;
            Peak = available ? Math.Max(Peak, Current) : 0;
        }
        internal double TakePeak() { double value = Peak; Peak = 0; return value; }
    }
}

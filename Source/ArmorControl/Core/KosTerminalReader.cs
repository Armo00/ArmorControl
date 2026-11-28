using System;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using ArmorOverhaul.ArmorControl.Protocol;

namespace ArmorOverhaul.ArmorControl.Core
{
    // kOS is optional. Resolve its public screen API once, then sample on the game thread.
    internal sealed class KosTerminalReader
    {
        private readonly MethodInfo processors;
        private readonly MethodInfo getScreen;
        private readonly MethodInfo getBuffer;
        private readonly PropertyInfo tag;
        private readonly PropertyInfo coreId;
        private readonly PropertyInfo mode;
        private readonly FieldInfo sharedObjects;
        private readonly PropertyInfo sharedCpu;
        private readonly MethodInfo currentContext;
        private readonly MethodInfo interpreterContext;
        private readonly KosRecoveryProgram recoveryProgram;
        // A new program on the same kOS processor must start with its own reference.
        private readonly ConditionalWeakTable<object, KosRecoveryTarget> fixedReferences = new ConditionalWeakTable<object, KosRecoveryTarget>();

        internal KosTerminalReader()
        {
            Assembly kos = Array.Find(AppDomain.CurrentDomain.GetAssemblies(),
                assembly => assembly.GetName().Name == "kOS");
            Type cpu = kos?.GetType("kOS.Module.kOSProcessor", false);
            if (cpu == null) return;
            processors = cpu.GetMethod("AllInstances", BindingFlags.Public | BindingFlags.Static);
            getScreen = cpu.GetMethod("GetScreen", Type.EmptyTypes);
            getBuffer = getScreen?.ReturnType.GetMethod("GetBuffer", Type.EmptyTypes);
            tag = cpu.GetProperty("Tag");
            coreId = cpu.GetProperty("KOSCoreId");
            mode = cpu.GetProperty("ProcessorMode");
            sharedObjects = cpu.GetField("shared", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            sharedCpu = sharedObjects?.FieldType.GetProperty("Cpu");
            currentContext = sharedCpu?.PropertyType.GetMethod("GetCurrentContext", Type.EmptyTypes);
            interpreterContext = sharedCpu?.PropertyType.Assembly.GetType("kOS.Safe.Execution.CPU")?.GetMethod("GetInterpreterContext", Type.EmptyTypes);
            recoveryProgram = new KosRecoveryProgram(kos, sharedCpu?.PropertyType);
        }

        internal bool Available { get { return processors != null && getBuffer != null; } }

        private Vessel targetVessel;
        private int targetPartCount;
        private string targetBody;
        private float nextTargetRead;
        private KosRecoveryTarget targetReading;
        private KosRecoveryTarget referenceReading;

        internal KosRecoveryTarget ReferenceForRun(object run, KosRecoveryTarget displayed, string bodyName)
        {
            KosRecoveryTarget original;
            if (run != null && fixedReferences.TryGetValue(run, out original))
            {
                if (original.BodyName != bodyName) return null;
                bool fromMission = displayed?.Source == "configuration" && original.Source != "configuration";
                // An already captured waypoint may have more digits in the VM than on screen.
                bool samePrintedPoint = original.Source == "terminal" && displayed?.Source == "program"
                    && original.Kind == displayed.Kind && Math.Abs(original.Latitude - displayed.Latitude) <= .000050001
                    && Math.Abs(MapGeometry.WrapLongitude(original.Longitude - displayed.Longitude)) <= .000050001;
                if (!fromMission && !samePrintedPoint) return original;
                fixedReferences.Remove(run);
            }
            if (displayed == null || displayed.Kind == "naturalImpact") return null;
            displayed.BodyName = bodyName;
            if (run != null && (displayed.Kind == "coordinates" || displayed.Kind == "waypoint"))
                fixedReferences.Add(run, displayed);
            return displayed;
        }

        private object ReadProgramContext(object runtime)
        {
            if (runtime == null || interpreterContext?.DeclaringType.IsInstanceOfType(runtime) != true) return null;
            var context = currentContext?.Invoke(runtime, null);
            return ReferenceEquals(context, interpreterContext.Invoke(runtime, null)) ? null : context;
        }

        internal KosRecoveryTarget ReadProgramTarget(object runtime, CelestialBody body, string bodyName,
            Func<string> terminalText, out KosRecoveryTarget reference)
        {
            reference = null;
            object run = ReadProgramContext(runtime);
            if (run == null && runtime != null && interpreterContext != null) return null;
            KosRecoveryTarget target = null, configured = null;
            object owner = null;
            bool hasContext = false;
            if (run != null)
            {
                var frames = recoveryProgram.RecoveryFrames(runtime, out bool hasScriptSource);
                if (frames != null)
                {
                    configured = recoveryProgram.ConfiguredTarget(runtime);
                    target = recoveryProgram.CurrentTarget(runtime, body, frames, out hasContext, out owner);
                }
                else if (hasScriptSource)
                {
                    fixedReferences.Remove(run);
                    return null;
                }
            }
            if (!hasContext) target = KosRecoveryTarget.FromScreen(terminalText());
            reference = ReferenceForRun(owner ?? run, configured ?? target, bodyName);
            return target;
        }

        private string RunningTerminalText(PartModule cpu)
        {
            object screen = getScreen.Invoke(cpu, null);
            return screen != null && Equals(screen.GetType().GetMethod("IsWaitingForCommand")?.Invoke(screen, null), false)
                ? ReadScreen(screen) : null;
        }

        internal KosRecoveryTarget ReadRecoveryTarget(Vessel vessel, out KosRecoveryTarget reference)
        {
            reference = null;
            if (!Available || vessel == null || vessel.packed || vessel.mainBody == null)
            {
                targetVessel = null;
                return null;
            }
            float now = UnityEngine.Time.realtimeSinceStartup;
            string bodyName = vessel.mainBody.bodyName;
            if (vessel == targetVessel && vessel.parts.Count == targetPartCount && targetBody == bodyName && now < nextTargetRead)
            {
                reference = referenceReading;
                return targetReading;
            }
            targetVessel = vessel;
            targetPartCount = vessel.parts.Count;
            targetBody = bodyName;
            nextTargetRead = now + 1;
            targetReading = null;
            referenceReading = null;
            KosRecoveryTarget only = null;
            KosRecoveryTarget onlyReference = null;
            foreach (PartModule cpu in (IEnumerable)processors.Invoke(null, null))
            {
                if (cpu == null || cpu.part?.vessel != vessel || mode?.GetValue(cpu, null)?.ToString() != "READY") continue;
                KosRecoveryTarget target, candidate;
                try
                {
                    object shared = sharedObjects?.GetValue(cpu);
                    object runtime = shared == null ? null : sharedCpu?.GetValue(shared);
                    target = ReadProgramTarget(runtime, vessel.mainBody, bodyName, () => RunningTerminalText(cpu), out candidate);
                }
                catch (TargetInvocationException) { continue; } // kOS can finish booting or unload an individual processor.
                if (target == null && candidate == null) continue;
                if (only != null || onlyReference != null) return null;
                only = target;
                onlyReference = candidate;
            }
            reference = referenceReading = onlyReference;
            return targetReading = only;
        }

        internal string Capture(Vessel vessel)
        {
            var json = new StringBuilder("{\"type\":\"kos.terminal\",\"protocol\":1,\"vesselId\":");
            json.Append(WireProtocol.Quote(vessel == null ? null : vessel.id.ToString("N"))).Append(",\"processors\":[");
            bool first = true;
            if (vessel != null)
            {
                foreach (PartModule cpu in (IEnumerable)processors.Invoke(null, null))
                {
                    if (cpu == null || cpu.part == null || cpu.part.vessel != vessel) continue;
                    Part part = cpu.part;
                    string id = part.flightID + ":" + part.Modules.IndexOf(cpu);
                    string name = tag?.GetValue(cpu, null) as string;
                    if (string.IsNullOrWhiteSpace(name)) name = part.partInfo?.title ?? part.name;
                    string power = mode?.GetValue(cpu, null)?.ToString();
                    string screen = null;
                    if (power != "OFF" && power != "STARVED")
                    {
                        // GetScreen can precede the processor's shared-object initialization.
                        try { screen = ReadScreen(getScreen.Invoke(cpu, null)); }
                        catch (TargetInvocationException) { }
                    }
                    if (!first) json.Append(',');
                    first = false;
                    json.Append("{\"id\":").Append(WireProtocol.Quote(id))
                        .Append(",\"name\":").Append(WireProtocol.Quote(name))
                        .Append(",\"core\":").Append(WireProtocol.Quote(coreId?.GetValue(cpu, null)?.ToString()))
                        .Append(",\"mode\":").Append(WireProtocol.Quote(power))
                        .Append(",\"screen\":").Append(WireProtocol.Quote(screen)).Append('}');
                }
            }
            return json.Append("]}").ToString();
        }

        internal string ReadScreen(object screen)
        {
            if (screen == null) return null;
            var lines = (IList)getBuffer.Invoke(screen, null);
            var text = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0) text.Append('\n');
                // kOS blank cells are NULs. Preserve column positions and empty rows.
                text.Append(lines[i].ToString().TrimEnd('\0', ' ').Replace('\0', ' '));
            }
            return text.ToString();
        }
    }
}

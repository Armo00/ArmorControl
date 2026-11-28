using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace ArmorOverhaul.ArmorControl.Core
{
    // Read only the target data published by an executing Falcon9_lib recovery program.
    // kOS is optional. All kOS types and fixed dictionary keys are resolved once.
    internal sealed class KosRecoveryProgram
    {
        private readonly MethodInfo trace, opcodeAt, exists, getValue, tryGet, listItem, numberValue, peekScope, getLocal;
        private readonly FieldInfo sourcePath;
        private readonly PropertyInfo listCount, booleanValue, latitude, longitude, body, variableValue;
        private readonly Type lexicon, list, number, boolean, text, coordinates, subroutine;
        private readonly Dictionary<string, object> keys = new Dictionary<string, object>();

        internal KosRecoveryProgram(Assembly kos, Type cpu)
        {
            if (cpu == null || kos == null) return;
            var safe = cpu.Assembly;
            trace = cpu.GetMethod("GetCallTrace", Type.EmptyTypes);
            opcodeAt = cpu.GetMethod("GetOpcodeAt", new[] { typeof(int) });
            sourcePath = opcodeAt?.ReturnType.GetField("SourcePath");
            exists = cpu.GetMethod("IdentifierExistsInScope", new[] { typeof(string) });
            getValue = cpu.GetMethod("GetValue", new[] { typeof(object), typeof(bool) });
            peekScope = cpu.GetMethod("PeekRawScope", new[] { typeof(int), typeof(bool).MakeByRefType() });
            subroutine = safe.GetType("kOS.Safe.Execution.SubroutineContext");
            getLocal = safe.GetType("kOS.Safe.Execution.VariableScope")?.GetMethod("GetLocal", new[] { typeof(string) });
            variableValue = getLocal?.ReturnType.GetProperty("Value");
            lexicon = safe.GetType("kOS.Safe.Encapsulation.Lexicon");
            list = safe.GetType("kOS.Safe.Encapsulation.ListValue");
            text = safe.GetType("kOS.Safe.Encapsulation.StringValue");
            number = safe.GetType("kOS.Safe.Encapsulation.ScalarValue");
            boolean = safe.GetType("kOS.Safe.Encapsulation.BooleanValue");
            coordinates = kos.GetType("kOS.Suffixed.GeoCoordinates");
            var structure = safe.GetType("kOS.Safe.Encapsulation.Structure");
            if (structure != null)
                tryGet = lexicon?.GetMethod("TryGetValue", new[] { structure, structure.MakeByRefType() });
            listItem = list?.GetMethod("GetIndex", new[] { typeof(int) });
            listCount = list?.GetProperty("Count");
            numberValue = number?.GetMethod("GetDoubleValue", Type.EmptyTypes);
            booleanValue = boolean?.GetProperty("Value");
            latitude = coordinates?.GetProperty("Latitude");
            longitude = coordinates?.GetProperty("Longitude");
            body = coordinates?.GetProperty("Body");
            var keyConstructor = text?.GetConstructor(new[] { typeof(string) });
            if (keyConstructor != null)
                foreach (string key in new[] { "source", "ok", "resolved", "geo", "landingSiteUse", "landingSiteGeo" })
                    keys.Add(key, keyConstructor.Invoke(new object[] { key }));
        }

        internal List<int> RecoveryFrames(object runtime, out bool hasScriptSource)
        {
            hasScriptSource = false;
            if (runtime == null || sourcePath == null || !(trace?.Invoke(runtime, null) is IList stack)) return null;
            List<int> matches = null;
            // GetCallTrace includes the current instruction as well as its callers.
            for (int frame = 0; frame < stack.Count; frame++)
            {
                if (!(stack[frame] is int index) || index < 0) continue;
                var opcode = opcodeAt.Invoke(runtime, new object[] { index });
                string path = opcode == null ? null : sourcePath.GetValue(opcode)?.ToString();
                if (string.IsNullOrEmpty(path)) continue;
                int volume = path.IndexOf(':');
                string file = path.Substring(volume + 1).Replace('\\', '/').TrimStart('/');
                if (file.EndsWith(".ks", StringComparison.OrdinalIgnoreCase)) hasScriptSource = true;
                if (!string.Equals(file, "Falcon9_lib/gof9d.ks", StringComparison.OrdinalIgnoreCase)) continue;
                if (matches == null) matches = new List<int>();
                matches.Add(frame);
            }
            return matches;
        }

        // The recovery entry owns a local targetContext. While a library function runs, its
        // lexical scope can hide that local. Read the recovery frame, including through nested calls.
        private object TargetInFrame(object runtime, List<int> frames, out object owner)
        {
            owner = null;
            object targetVar = null;
            int frame = 0;
            if (peekScope != null && subroutine != null && variableValue != null)
                for (int depth = 0; frame <= frames[frames.Count - 1]; depth++)
                {
                    object[] args = { depth, false };
                    object scope = peekScope.Invoke(runtime, args);
                    if (!Equals(args[1], true)) break;
                    if (subroutine.IsInstanceOfType(scope)) frame++;
                    else if (frames.Contains(frame) && getLocal.DeclaringType.IsInstanceOfType(scope))
                    {
                        object variable = getLocal.Invoke(scope, new object[] { "$targetcontext" });
                        if (variable != null)
                        {
                            owner = scope;
                            targetVar = variable;
                        }
                    }
                }
            return targetVar != null ? variableValue.GetValue(targetVar) : Variable(runtime, "$targetcontext");
        }

        private object Variable(object runtime, string name)
        {
            if (getValue == null || !Equals(exists?.Invoke(runtime, new object[] { name }), true)) return null;
            return getValue.Invoke(runtime, new object[] { name, false });
        }

        private object Item(object value, string key)
        {
            if (tryGet == null || lexicon?.IsInstanceOfType(value) != true || !keys.TryGetValue(key, out var token)) return null;
            object[] args = { token, null };
            return Equals(tryGet.Invoke(value, args), true) ? args[1] : null;
        }

        private string Text(object value) => text?.IsInstanceOfType(value) == true ? value.ToString() : null;
        private bool True(object value) => boolean?.IsInstanceOfType(value) == true && Equals(booleanValue?.GetValue(value), true);
        private double Number(object value) => number?.IsInstanceOfType(value) == true && numberValue != null
            ? (double)numberValue.Invoke(value, null) : double.NaN;

        internal KosRecoveryTarget ConfiguredTarget(object runtime)
        {
            var parameters = Variable(runtime, "$f9_params");
            if (Text(Item(parameters, "landingSiteUse")) != "geo") return null;
            object pair = Item(parameters, "landingSiteGeo");
            if (list?.IsInstanceOfType(pair) != true || listItem == null || !(listCount?.GetValue(pair) is int count) || count < 2) return null;
            // The shipped boot profiles store longitude first. The kOS LATLNG constructor takes latitude first.
            double lon = Number(listItem.Invoke(pair, new object[] { 0 }));
            double lat = Number(listItem.Invoke(pair, new object[] { 1 }));
            if (!MapGeometry.Finite(lat) || !MapGeometry.Finite(lon) || Math.Abs(lat) > 90 || Math.Abs(lon) > 180) return null;
            return new KosRecoveryTarget { Kind = "coordinates", Source = "configuration", Latitude = lat, Longitude = MapGeometry.WrapLongitude(lon) };
        }

        internal KosRecoveryTarget CurrentTarget(object runtime, CelestialBody vesselBody, List<int> frames, out bool hasContext, out object owner)
        {
            object target = TargetInFrame(runtime, frames, out owner);
            hasContext = lexicon?.IsInstanceOfType(target) == true && tryGet != null && keys.Count > 0
                && booleanValue != null && latitude != null && longitude != null && body != null;
            if (!hasContext || !True(Item(target, "ok")) || !True(Item(target, "resolved"))) return null;
            string kind;
            switch (Text(Item(target, "source")))
            {
                case "geo": kind = "coordinates"; break;
                case "waypoint": kind = "waypoint"; break;
                case "vessel": kind = "vessel"; break;
                case "none": kind = "naturalImpact"; break;
                default: return null;
            }
            object geo = Item(target, "geo");
            if (coordinates?.IsInstanceOfType(geo) != true || ReferenceEquals(vesselBody, null)
                || !ReferenceEquals(body.GetValue(geo), vesselBody)) return null;
            double lat = (double)latitude.GetValue(geo), lon = (double)longitude.GetValue(geo);
            if (!MapGeometry.Finite(lat) || !MapGeometry.Finite(lon) || Math.Abs(lat) > 90) return null;
            return new KosRecoveryTarget { Kind = kind, Source = "program", Latitude = lat, Longitude = MapGeometry.WrapLongitude(lon) };
        }
    }
}

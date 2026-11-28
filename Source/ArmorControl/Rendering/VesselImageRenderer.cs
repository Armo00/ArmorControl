using System;
using System.Collections.Generic;
using System.Reflection;
using ArmorOverhaul.ArmorControl.Core;
using ArmorOverhaul.ArmorControl.Protocol;
using UnityEngine;

namespace ArmorOverhaul.ArmorControl.Rendering
{
    internal sealed class VesselImageRenderer : IDisposable
    {
        private const int Width = 768;
        private const int Height = 768;
        private const float FallbackRedrawSeconds = 5f;
        private const float ActiveVisualRedrawSeconds = 1f;

        private readonly MainThreadBridge bridge;
        private VesselView.VesselViewer viewer;
        private RenderTexture renderTexture;
        private Texture2D readbackTexture;
        private Material plumeMaterial;
        private string vesselId;
        private int partCount = -1;
        private long revision;
        private float nextFallbackRedraw;
        private float nextActiveVisualRedraw;
        private bool redrawRequested = true;
        private bool needsCenteringWarmup = true;
        private int colorMode = 3;
        private int drawPlane = 3;
        private uint? selectedPartId;
        private MethodInfo vesselViewPartColorMethod;
        private FieldInfo vesselViewWorldToScreenField;
        private Matrix4x4 vesselLocalToView;
        private bool hasProjection;
        private readonly List<RcsRenderModule> rcsModules = new List<RcsRenderModule>();
        private long effectsSequence;
        private float nextEffectsPublish;

        internal VesselImageRenderer(MainThreadBridge bridge)
        {
            this.bridge = bridge;
        }

        internal void Tick(bool hasViewer)
        {
            if (!hasViewer || !HighLogic.LoadedSceneIsFlight || FlightGlobals.ActiveVessel == null)
            {
                rcsModules.Clear();
                bridge.PublishVesselEffects(null);
                hasProjection = false;
                redrawRequested = true;
                return;
            }

            Vessel vessel = FlightGlobals.ActiveVessel;
            string currentVesselId = vessel.id.ToString("N");
            int currentPartCount = vessel.parts == null ? 0 : vessel.parts.Count;
            if (!string.Equals(vesselId, currentVesselId, StringComparison.Ordinal) || partCount != currentPartCount)
            {
                vesselId = currentVesselId;
                partCount = currentPartCount;
                redrawRequested = true;
                needsCenteringWarmup = true;
            }

            if (colorMode == 3) RequestActiveVisualRedraw();
            if (!redrawRequested && Time.realtimeSinceStartup < nextFallbackRedraw)
            {
                CaptureRcs(vessel);
                return;
            }

            Render(vesselId);
            CaptureRcs(vessel);
        }

        internal string SetMode(string mode)
        {
            switch ((mode ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "state": colorMode = 1; break;
                case "stage": colorMode = 2; break;
                case "heat": colorMode = 3; break;
                case "resource": colorMode = 4; break;
                default: return null;
            }
            redrawRequested = true;
            return mode.ToLowerInvariant();
        }

        internal string CycleView()
        {
            switch (drawPlane)
            {
                case 3: drawPlane = 0; return "XY";
                case 0: drawPlane = 1; return "XZ";
                case 1: drawPlane = 2; return "YZ";
                default: drawPlane = 3; return "ISOMETRIC";
            }
        }

        internal void Fit()
        {
            if (viewer != null)
            {
                viewer.basicSettings.autoCenter = true;
                viewer.basicSettings.centerRescale = 3;
            }
            needsCenteringWarmup = true;
            redrawRequested = true;
        }

        internal void RequestRedraw()
        {
            redrawRequested = true;
        }

        internal void RequestActiveVisualRedraw()
        {
            if (Time.realtimeSinceStartup < nextActiveVisualRedraw) return;
            nextActiveVisualRedraw = Time.realtimeSinceStartup + ActiveVisualRedrawSeconds;
            redrawRequested = true;
        }

        internal bool SelectPart(uint? partId)
        {
            if (selectedPartId == partId) return false;
            selectedPartId = partId;
            redrawRequested = true;
            return true;
        }

        internal bool TryProjectWorldPoint(Vessel vessel, Vector3 worldPoint, out Vector2 normalized)
        {
            normalized = Vector2.zero;
            if (!hasProjection || vessel == null || viewer == null) return false;
            Vector3 localPoint = vessel.transform.InverseTransformPoint(worldPoint);
            Vector3 viewPoint = vesselLocalToView.MultiplyPoint3x4(localPoint);
            float pixelX = viewer.basicSettings.scrOffX + viewPoint.x * viewer.basicSettings.scaleFact;
            float pixelY = viewer.basicSettings.scrOffY + viewPoint.y * viewer.basicSettings.scaleFact;
            float x = pixelX / Width;
            float y = 1f - pixelY / Height;
            if (float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y)
                || x < 0 || x > 1 || y < 0 || y > 1) return false;
            normalized = new Vector2(x, y);
            return true;
        }

        private void EnsureResources()
        {
            if (viewer == null)
            {
                viewer = new VesselView.VesselViewer();
                viewer.basicSettings.screenVisible = true;
                viewer.basicSettings.latency = 0;
                viewer.basicSettings.colorModeWire = 0;
                viewer.basicSettings.colorModeWireDull = true;
                viewer.basicSettings.colorModeBox = 8;
                viewer.basicSettings.displayCOM = true;
                // VesselView 0.8.9 only recognizes exact stock module names.
                // Draw our own low-frequency plume overlay for all ModuleEngines subclasses.
                viewer.basicSettings.displayEngines = false;
                viewer.basicSettings.displayAxes = false;
                viewer.basicSettings.displayGround = 0;
                viewer.basicSettings.autoCenter = true;
                viewer.basicSettings.centerOnRootH = false;
                viewer.basicSettings.centerOnRootV = false;
                viewer.basicSettings.centerRescale = 3;
                viewer.basicSettings.margin = 2;
                viewer.nilOffset(Width, Height);
                ConfigurePartHighlighting();
            }

            if (renderTexture == null)
            {
                renderTexture = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
                renderTexture.name = "ArmorControl Vessel View";
                renderTexture.Create();
            }
            if (readbackTexture == null)
            {
                readbackTexture = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                readbackTexture.name = "ArmorControl Vessel View Readback";
            }
        }

        private void ConfigurePartHighlighting()
        {
            vesselViewPartColorMethod = typeof(VesselView.VesselViewer).GetMethod("getPartColor", BindingFlags.Instance | BindingFlags.NonPublic);
            vesselViewWorldToScreenField = typeof(VesselView.VesselViewer).GetField("worldToScreen", BindingFlags.Instance | BindingFlags.NonPublic);
            var custom = new VesselView.CustomModeSettings
            {
                name = "ArmorControl live selection",
                ColorModeOverride = 2,
                OrientationOverride = 0,
                CenteringOverride = 0,
                MinimodesOverride = 0,
                focusSubset = new List<Part>()
            };
            custom.fillColorDelegate = (settings, part) => colorMode == 3 ? HeatColor(part) : IsSelected(part)
                ? new Color(1f, .63f, .12f, .96f) : VesselViewColor(part, colorMode);
            custom.wireColorDelegate = (settings, part) => IsSelected(part)
                ? (colorMode == 3 ? Color.white : new Color(1f, .86f, .42f, 1f)) : VesselViewColor(part, 0);
            custom.boxColorDelegate = (settings, part) => IsSelected(part)
                ? (colorMode == 3 ? Color.white : new Color(1f, .72f, .2f, .95f)) : VesselViewColor(part, 8);
            custom.fillColorDullDelegate = settings => false;
            custom.wireColorDullDelegate = settings => true;
            custom.boxColorDullDelegate = settings => false;
            viewer.setCustomMode(custom);
        }

        private bool IsSelected(Part part)
        {
            return selectedPartId.HasValue && part != null && part.flightID == selectedPartId.Value;
        }

        private Color VesselViewColor(Part part, int mode)
        {
            if (vesselViewPartColorMethod == null) return Color.clear;
            try { return (Color)vesselViewPartColorMethod.Invoke(viewer, new object[] { part, mode }); }
            catch { return Color.clear; }
        }

        private static Color HeatColor(Part part)
        {
            if (part == null) return Color.clear;
            double ratio = Math.Max(part.maxTemp > 0 ? part.temperature / part.maxTemp : 0,
                part.skinMaxTemp > 0 ? part.skinTemperature / part.skinMaxTemp : 0);
            var cool = new Color(.08f, .18f, .21f, 1f);
            if (ratio < .8) return cool;
            float heat = Mathf.Clamp01((float)((ratio - .8) / .2));
            // Bring out incipient overheating early; reach saturated red at the limit.
            var warning = new Color(1f, .85f, .02f, 1f);
            return heat < .5f ? Color.Lerp(cool, warning, Mathf.Sqrt(heat * 2f))
                : Color.Lerp(warning, new Color(1f, .02f, .08f, 1f), (heat - .5f) * 2f);
        }

        private void Render(string currentVesselId)
        {
            EnsureResources();
            Vessel vessel = FlightGlobals.ActiveVessel;
            viewer.basicSettings.colorModeFill = colorMode;
            viewer.basicSettings.colorModeFillDull = false;
            viewer.basicSettings.drawPlane = drawPlane;
            viewer.forceRedraw();
            viewer.drawCall(renderTexture);
            if (needsCenteringWarmup)
            {
                viewer.forceRedraw();
                viewer.drawCall(renderTexture);
                needsCenteringWarmup = false;
            }
            UpdateProjection(vessel);
            CacheRcsProjection(vessel);

            RenderTexture previous = RenderTexture.active;
            try
            {
                RenderTexture.active = renderTexture;
                DrawEnginePlumes(vessel);
                readbackTexture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
                readbackTexture.Apply(false, false);
                byte[] jpeg = readbackTexture.EncodeToJPG(82);
                bridge.PublishVesselImage(new VesselImageSnapshot(++revision, currentVesselId, jpeg));
                redrawRequested = false;
                nextFallbackRedraw = Time.realtimeSinceStartup + FallbackRedrawSeconds;
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }

        private void UpdateProjection(Vessel vessel)
        {
            hasProjection = false;
            if (vessel == null || viewer == null || vesselViewWorldToScreenField == null) return;
            try
            {
                Matrix4x4 worldToView = (Matrix4x4)vesselViewWorldToScreenField.GetValue(viewer);
                vesselLocalToView = worldToView * vessel.transform.localToWorldMatrix;
                hasProjection = true;
            }
            catch
            {
                hasProjection = false;
            }
        }

        private Vector2 PlumePixel(Vessel vessel, Vector3 worldPoint)
        {
            Vector3 point = vesselLocalToView.MultiplyPoint3x4(vessel.transform.InverseTransformPoint(worldPoint));
            return new Vector2(viewer.basicSettings.scrOffX + point.x * viewer.basicSettings.scaleFact,
                viewer.basicSettings.scrOffY + point.y * viewer.basicSettings.scaleFact);
        }

        private sealed class RcsRenderModule
        {
            internal Part Part;
            internal ModuleRCS Module;
            internal int ModuleIndex;
            internal readonly List<RcsRenderNozzle> Nozzles = new List<RcsRenderNozzle>();
        }

        private sealed class RcsRenderNozzle
        {
            internal Transform Transform;
            internal bool Projected;
            internal Vector2 Position, Direction;
            internal RcsThrustWindow Thrust = new RcsThrustWindow();
        }

        // Freeze positions with the mesh image. RCS telemetry never needs a mesh redraw.
        private void CacheRcsProjection(Vessel vessel)
        {
            var previous = new Dictionary<ModuleRCS, RcsRenderModule>();
            foreach (RcsRenderModule module in rcsModules)
                if (module.Module != null) previous[module.Module] = module;
            rcsModules.Clear();
            if (vessel == null || vessel.parts == null) return;
            foreach (Part part in vessel.parts)
            {
                if (part == null || part.Modules == null) continue;
                for (int m = 0; m < part.Modules.Count; m++)
                {
                    var rcs = part.Modules[m] as ModuleRCS;
                    if (rcs == null || rcs.thrusterTransforms == null) continue;
                    var entry = new RcsRenderModule { Part = part, Module = rcs, ModuleIndex = m };
                    RcsRenderModule old; previous.TryGetValue(rcs, out old);
                    foreach (Transform transform in rcs.thrusterTransforms)
                    {
                        var nozzle = new RcsRenderNozzle { Transform = transform };
                        int index = entry.Nozzles.Count;
                        if (old != null && index < old.Nozzles.Count && old.Nozzles[index].Transform == transform)
                            nozzle.Thrust = old.Nozzles[index].Thrust;
                        if (hasProjection && transform != null)
                        {
                            Vector2 origin = PlumePixel(vessel, transform.position);
                            // RCS defaults to +up exhaust; useZaxis switches it to +forward.
                            Vector3 exhaust = rcs.useZaxis ? transform.forward : transform.up;
                            Vector2 axis = (PlumePixel(vessel, transform.position + exhaust) - origin)
                                / Math.Max(.001f, viewer.basicSettings.scaleFact);
                            nozzle.Projected = Finite(origin) && Finite(axis);
                            nozzle.Position = new Vector2(origin.x / Width, 1f - origin.y / Height);
                            nozzle.Direction = new Vector2(axis.x, -axis.y);
                        }
                        entry.Nozzles.Add(nozzle);
                    }
                    rcsModules.Add(entry);
                }
            }
        }

        private void CaptureRcs(Vessel vessel)
        {
            float now = Time.realtimeSinceStartup;
            bool publish = now >= nextEffectsPublish;
            var snapshots = publish ? new List<RcsModuleSnapshot>(rcsModules.Count) : null;
            bool canFire = !vessel.packed && vessel.ActionGroups[KSPActionGroup.RCS]
                && !(TimeWarp.WarpMode == TimeWarp.Modes.HIGH && TimeWarp.CurrentRate > 1f);
            foreach (RcsRenderModule entry in rcsModules)
            {
                ModuleRCS rcs = entry.Module;
                if (entry.Part == null || entry.Part.vessel != vessel || rcs == null) { redrawRequested = true; continue; }
                bool enabled = canFire && rcs.isEnabled && rcs.moduleIsEnabled && rcs.rcsEnabled && !rcs.isJustForShow;
                bool layoutValid = rcs.thrusterTransforms != null && rcs.thrusterTransforms.Count == entry.Nozzles.Count;
                if (!layoutValid) redrawRequested = true;
                var module = publish ? new RcsModuleSnapshot { PartId = entry.Part.flightID,
                    ModuleIndex = entry.ModuleIndex, Enabled = enabled } : null;
                var nozzles = publish ? new List<RcsNozzleSnapshot>() : null;
                for (int i = 0; i < entry.Nozzles.Count; i++)
                {
                    RcsRenderNozzle nozzle = entry.Nozzles[i];
                    bool sameTransform = layoutValid && nozzle.Transform == rcs.thrusterTransforms[i];
                    if (!sameTransform) redrawRequested = true;
                    bool active = sameTransform && nozzle.Transform != null && nozzle.Transform.gameObject.activeInHierarchy;
                    double force = rcs.thrustForces != null && i < rcs.thrustForces.Length ? rcs.thrustForces[i] : 0;
                    nozzle.Thrust.Sample(enabled && active, force);
                    if (nozzle.Thrust.Current > 0) RequestActiveVisualRedraw();
                    if (!publish) continue;
                    if (active) module.NozzleCount++;
                    module.Thrust += nozzle.Thrust.Current;
                    if (nozzle.Thrust.Current > 0) module.ActiveNozzles++;
                    double peak = nozzle.Thrust.TakePeak();
                    if (peak <= 0) continue;
                    nozzles.Add(new RcsNozzleSnapshot { Index = i, Thrust = nozzle.Thrust.Current, VisualThrust = peak,
                        Strength = Math.Min(1, peak / Math.Max(RcsThrustWindow.MinimumThrust, EngineOperatingState.Nonnegative(rcs.thrusterPower))),
                        Projected = nozzle.Projected, X = nozzle.Position.x, Y = nozzle.Position.y,
                        Dx = nozzle.Direction.x, Dy = nozzle.Direction.y });
                }
                if (publish) { module.Nozzles = nozzles.ToArray(); snapshots.Add(module); }
            }
            if (!publish) return;
            nextEffectsPublish = now + .05f;
            bridge.PublishVesselEffects(new VesselEffectsSnapshot { Sequence = ++effectsSequence,
                VesselId = vesselId, ImageRevision = revision, Rcs = snapshots.ToArray() });
        }

        private static bool Finite(Vector2 point)
        {
            return !float.IsNaN(point.x) && !float.IsInfinity(point.x)
                && !float.IsNaN(point.y) && !float.IsInfinity(point.y);
        }

        private void DrawEnginePlumes(Vessel vessel)
        {
            if (!hasProjection || vessel == null || vessel.parts == null) return;
            if (plumeMaterial == null)
            {
                Shader shader = Shader.Find("Hidden/Internal-Colored");
                if (shader == null) return;
                plumeMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                plumeMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                plumeMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                plumeMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                plumeMaterial.SetInt("_ZWrite", 0);
                plumeMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            }
            GL.PushMatrix();
            try
            {
                GL.LoadPixelMatrix(0, Width, 0, Height);
                if (!plumeMaterial.SetPass(0)) return;
                GL.Begin(GL.TRIANGLES);
                try
                {
                    foreach (Part part in vessel.parts)
                    {
                        if (part == null || part.Modules == null) continue;
                        foreach (PartModule module in part.Modules)
                        {
                            ModuleEngines engine = module as ModuleEngines;
                            if (engine == null || !EngineOperatingState.ProducingThrust(engine.isEnabled, engine.finalThrust)
                                || engine.thrustTransforms == null) continue;
                            float strength = Mathf.Clamp01((float)(EngineOperatingState.Nonnegative(engine.finalThrust)
                                / Math.Max(EngineOperatingState.MinimumThrust, EngineOperatingState.Nonnegative(engine.maxThrust))));
                            for (int i = 0; i < engine.thrustTransforms.Count; i++)
                            {
                                Transform nozzle = engine.thrustTransforms[i];
                                if (nozzle == null || (engine.thrustTransformMultipliers != null
                                    && i < engine.thrustTransformMultipliers.Count && engine.thrustTransformMultipliers[i] <= 0)) continue;
                                Vector2 origin = PlumePixel(vessel, nozzle.position);
                                // KSP applies thrust along -forward; exhaust points along +forward.
                                Vector2 axis = PlumePixel(vessel, nozzle.position + nozzle.forward) - origin;
                                if (!Finite(origin) || !Finite(axis)) continue;
                                float projected = axis.magnitude / Math.Max(.001f, viewer.basicSettings.scaleFact);
                                float width = 2f + 3f * Mathf.Sqrt(strength);
                                if (axis.sqrMagnitude < .0001f)
                                {
                                    // Looking into the nozzle: a small lit disk, not an invented direction.
                                    for (int segment = 0; segment < 12; segment++)
                                    {
                                        float a = segment * Mathf.PI / 6, b = (segment + 1) * Mathf.PI / 6;
                                        PlumeTriangle(origin, origin + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * width,
                                            origin + new Vector2(Mathf.Cos(b), Mathf.Sin(b)) * width, new Color(1f, .7f, .25f, .9f));
                                    }
                                    continue;
                                }
                                Vector2 direction = axis.normalized;
                                Vector2 side = new Vector2(-direction.y, direction.x) * width;
                                float length = (18f + 40f * Mathf.Sqrt(strength)) * Mathf.Clamp01(projected);
                                Vector2 tip = origin + direction * Math.Max(width, length);
                                PlumeTriangle(origin - side, origin + side, tip, new Color(1f, .43f, .1f, .8f));
                                PlumeTriangle(origin - side * .45f, origin + side * .45f,
                                    origin + (tip - origin) * .65f, new Color(1f, .94f, .7f, .95f));
                            }
                        }
                    }
                }
                finally { GL.End(); }
            }
            finally { GL.PopMatrix(); }
        }

        private static void PlumeTriangle(Vector2 a, Vector2 b, Vector2 c, Color color)
        {
            GL.Color(color);
            GL.Vertex3(a.x, a.y, 0);
            GL.Vertex3(b.x, b.y, 0);
            GL.Vertex3(c.x, c.y, 0);
        }

        public void Dispose()
        {
            if (plumeMaterial != null)
            {
                UnityEngine.Object.Destroy(plumeMaterial);
                plumeMaterial = null;
            }
            if (renderTexture != null)
            {
                renderTexture.Release();
                UnityEngine.Object.Destroy(renderTexture);
                renderTexture = null;
            }
            if (readbackTexture != null)
            {
                UnityEngine.Object.Destroy(readbackTexture);
                readbackTexture = null;
            }
            hasProjection = false;
        }
    }
}

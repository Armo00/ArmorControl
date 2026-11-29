using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace KspComponentControl
{
    [Serializable] internal sealed class Request
    {
#pragma warning disable 0649 // Populated by Unity JsonUtility
        public string session, id, op, save, snapshot, craft, site, vesselId, payload, kind, name;
#pragma warning restore 0649
    }

    [Serializable] internal sealed class Result
    {
        public string session, id, op, error, scene, save, vesselId, vesselName, situation, response;
        public bool ok, flightReady;
        public int partCount;
        public double altitude, radarAltitude, verticalSpeed, surfaceSpeed, throttle, uprightDegrees, warp;
        public string[] entries;
    }
    [Serializable] internal sealed class PartInfo
    {
        public string name;
        public uint id;
        public string[] modules;
        public EngineInfo[] engines;
    }
    [Serializable] internal sealed class EngineInfo
    {
        public int index;
        public bool ignited, operational, flameout;
        public float thrust, maxThrust;
    }

    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public sealed class ComponentControl : MonoBehaviour
    {
        private string session, inbox, replies, saves;
        private float nextPoll, deadline;
        private Request pending;
        private string desiredScene, desiredVessel, desiredName;
        private Type armorType;
        private int sceneRevision, requestedRevision;
        private bool sameSceneSwitch;

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            session = Guid.NewGuid().ToString("N");
            string root = Path.Combine(KSPUtil.ApplicationRootPath, "BuildArtifacts/KSPComponentControl/ipc");
            inbox = Directory.CreateDirectory(Path.Combine(root,"requests")).FullName;
            replies = Directory.CreateDirectory(Path.Combine(root,"results")).FullName;
            saves = Path.Combine(KSPUtil.ApplicationRootPath,"saves");
            File.WriteAllText(Path.Combine(root,"session.txt"),session);
            GameEvents.onLevelWasLoaded.Add(SceneLoaded);
            Debug.Log("[KSPComponentControl] Local component control ready");
        }

        private void SceneLoaded(GameScenes scene) { sceneRevision++; }
        private void OnDestroy() { GameEvents.onLevelWasLoaded.Remove(SceneLoaded); }

        private void Update()
        {
            if (Time.realtimeSinceStartup < nextPoll) return;
            nextPoll = Time.realtimeSinceStartup + 0.1f;
            try
            {
                if (pending != null)
                {
                    if (desiredScene != null && SceneReached()) Finish(true);
                    else if (Time.realtimeSinceStartup >= deadline) Finish(false,"Timed out waiting for the game component");
                    return;
                }
                string file = Directory.GetFiles(inbox,"*.req").OrderBy(n=>n,StringComparer.Ordinal).FirstOrDefault();
                if (file == null) return;
                string claimed = Path.ChangeExtension(file,".working");
                File.Move(file,claimed);
                try
                {
                    if (new FileInfo(claimed).Length > 32768) throw new ArgumentException("Request too large");
                    var req=JsonUtility.FromJson<Request>(File.ReadAllText(claimed));
                    Guid parsed;
                    if (req == null || !Guid.TryParseExact(req.id,"N",out parsed)) throw new ArgumentException("Invalid request ID");
                    if (File.Exists(Path.Combine(replies,req.id+".json"))) return;
                    pending=req;
                    requestedRevision=sceneRevision;
                    deadline=Time.realtimeSinceStartup+120;
                    if (req.session!=session) { Finish(false,"Request belongs to an earlier KSP process"); return; }
                    Dispatch(req);
                }
                finally { File.Delete(claimed); }
            }
            catch (Exception error)
            {
                if (pending!=null) Finish(false,error.GetBaseException().Message);
                else Debug.LogWarning("[KSPComponentControl] "+error.GetBaseException().Message);
            }
        }

        private bool MenuOrGame => HighLogic.LoadedScene==GameScenes.MAINMENU || HighLogic.LoadedScene==GameScenes.SPACECENTER ||
            HighLogic.LoadedScene==GameScenes.TRACKSTATION || HighLogic.LoadedSceneIsFlight;
        private static Vessel Ship => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready ? FlightGlobals.ActiveVessel : null;
        private static bool Usable(Vessel ship) => ship!=null && ship.loaded && !ship.packed && ship.ReferenceTransform!=null && ship.parts!=null && ship.parts.Count>0;
        private static string Leaf(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value=="." || value==".." || value.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
                value.Contains("/") || value.Contains("\\")) throw new ArgumentException("Invalid file or save name");
            return value;
        }
        private string SaveDir(string save)
        {
            string dir=Path.Combine(saves,Leaf(save));
            if (!Directory.Exists(dir)) throw new DirectoryNotFoundException("Save folder was not found");
            return dir;
        }
        private static void SameSave(Request req)
        {
            if (string.IsNullOrEmpty(req.save) || req.save!=HighLogic.SaveFolder) throw new InvalidOperationException("Active save changed");
        }

        private void Dispatch(Request req)
        {
            switch(req.op)
            {
                case "status": Finish(true); break;
                case "saves": Finish(true,entries:Directory.GetDirectories(saves).Where(d=>File.Exists(Path.Combine(d,"persistent.sfs"))).Select(Path.GetFileName).OrderBy(n=>n).ToArray()); break;
                case "snapshots": Finish(true,entries:Directory.GetFiles(SaveDir(req.save),"*.sfs").Select(Path.GetFileNameWithoutExtension).OrderBy(n=>n).ToArray()); break;
                case "craft":
                    string ships=Path.Combine(SaveDir(req.save),"Ships");
                    Finish(true,entries:Directory.Exists(ships)?Directory.GetFiles(ships,"*.craft",SearchOption.AllDirectories)
                        .Select(p=>p.Substring(ships.Length+1).Replace('\\','/')).OrderBy(p=>p).ToArray():new string[0]); break;
                case "vessels":
                    SameSave(req);
                    Finish(true,entries:(FlightGlobals.Vessels ?? throw new InvalidOperationException("Vessel catalogue unavailable"))
                        .Where(v=>v!=null).Select(v=>v.id.ToString("N")+" "+v.vesselName).ToArray()); break;
                case "parts":
                    SameSave(req);
                    if (!Usable(Ship) || Ship.id.ToString("N")!=req.vesselId) throw new InvalidOperationException("Active vessel changed");
                    var parts=Ship.parts.Select(p=>new PartInfo { name=p.partInfo.name,id=p.flightID,
                        modules=p.Modules.Cast<PartModule>().Select(m=>m.moduleName).ToArray(),
                        engines=p.Modules.OfType<ModuleEngines>().Select(e=>new EngineInfo {index=p.Modules.IndexOf(e),
                            ignited=e.EngineIgnited, operational=e.isOperational,flameout=e.flameout,
                            thrust=e.finalThrust,maxThrust=e.maxThrust}).ToArray() }).ToArray();
                    Finish(true,parts:parts); break;
                case "load":
                case "spacecenter":
                    Load(req); break;
                case "checkpoint":
                    SameSave(req);
                    if (!Usable(Ship) || Ship.id.ToString("N")!=req.vesselId) throw new InvalidOperationException("Active vessel changed");
                    string label=Leaf(req.snapshot);
                    string checkpoint=Path.Combine(SaveDir(req.save),label+".sfs");
                    if (File.Exists(checkpoint)) throw new IOException("Checkpoint name already exists");
                    var copy=HighLogic.CurrentGame.Updated();
                    copy.startScene=GameScenes.FLIGHT;
                    GamePersistence.SaveGame(copy,label,req.save,SaveMode.BACKUP);
                    Finish(File.Exists(checkpoint),File.Exists(checkpoint)?null:"KSP did not write the checkpoint");
                    break;
                case "focus":
                    SameSave(req);
                    if (Usable(Ship) && Ship.id.ToString("N")==req.vesselId) { Finish(true); break; }
                    if (HighLogic.LoadedSceneIsFlight)
                    {
                        var target=FlightGlobals.Vessels.Find(v=>v!=null && v.id.ToString("N")==req.vesselId);
                        if (target==null) throw new ArgumentException("Vessel is no longer in this flight");
                        desiredScene="FLIGHT"; desiredVessel=req.vesselId; sameSceneSwitch=true;
                        // A newly separated stage is already a live Vessel, even before the
                        // next persistence snapshot. Switch loaded neighbours in this flight.
                        bool switched=target.loaded ? FlightGlobals.ForceSetActiveVessel(target) : FlightGlobals.SetActiveVessel(target);
                        if (!switched) throw new InvalidOperationException("KSP could not switch to the requested vessel");
                        break;
                    }
                    var game=HighLogic.CurrentGame;
                    int index=game.flightState.protoVessels.FindIndex(p=>p.vesselID.ToString("N")==req.vesselId);
                    if (index<0 || !MenuOrGame) throw new ArgumentException("Unknown vessel or unavailable scene");
                    desiredScene="FLIGHT"; desiredVessel=req.vesselId;
                    FlightDriver.StartAndFocusVessel(game,index); break;
                case "launch": Launch(req); break;
                case "armor": QueueArmor(req); break;
                case "telemetry":
                    SameSave(req);
                    if (!Usable(Ship) || Ship.id.ToString("N")!=req.vesselId) throw new InvalidOperationException("Active vessel changed");
                    string sample = req.kind == "landingReadback"
                        ? LandingState(Ship) : ReadTelemetry(req.kind);
                    if (sample==null) throw new ArgumentException("Telemetry unavailable");
                    Finish(true,response:sample); break;
                default: Finish(false,"Unknown component operation"); break;
            }
        }

        private string ReadTelemetry(string channel)
        {
            return ArmorMethod("ReadLocalTelemetry").Invoke(null, new object[] { channel }) as string;
        }

        private string LandingState(Vessel vessel)
        {
            string sample = ReadTelemetry("automation");
            if (string.IsNullOrEmpty(sample)) return null;
            var state = JsonUtility.FromJson<LandingAutomation>(sample);
            string id = vessel.id.ToString("N");
            if (state == null || state.vesselId != id) return null;
            return JsonUtility.ToJson(new LandingReadback
            {
                vesselId = id,
                warp = TimeWarp.CurrentRate,
                hasMj = state.mechJebAvailable,
                recoveryLive = state.suborbitalActive,
                acThrottle = state.suborbitalThrottle,
                gameSas = vessel.ActionGroups[KSPActionGroup.SAS]
            });
        }

#pragma warning disable 0649
        [Serializable]
        private sealed class LandingAutomation
        {
            public string vesselId;
            public bool mechJebAvailable, suborbitalActive;
            public float suborbitalThrottle;
        }
#pragma warning restore 0649

        [Serializable]
        private sealed class LandingReadback
        {
            public string vesselId;
            public float warp, acThrottle;
            public bool hasMj, recoveryLive, gameSas;
        }

        private void Load(Request req)
        {
            if (!MenuOrGame) throw new InvalidOperationException("KSP is switching scenes");
            string snapshot=Leaf(req.snapshot);
            if (!File.Exists(Path.Combine(SaveDir(req.save),snapshot+".sfs"))) throw new FileNotFoundException("Missing save snapshot");
            var cfg=GamePersistence.LoadSFSFile(snapshot,req.save);
            var game=GamePersistence.LoadGameCfg(cfg,snapshot,true,false);
            if (game==null || !game.compatible || game.flightState==null) throw new ArgumentException("Incompatible save");
            int index=game.flightState.activeVesselIdx;
            if (req.op=="load")
            {
                if (!string.IsNullOrEmpty(req.vesselId)) index=game.flightState.protoVessels.FindIndex(p=>p.vesselID.ToString("N")==req.vesselId);
                if (index<0 || index>=game.flightState.protoVessels.Count) throw new ArgumentException("No such vessel in snapshot");
                desiredVessel=game.flightState.protoVessels[index].vesselID.ToString("N");
            }
            HighLogic.SaveFolder=req.save;
            GamePersistence.UpdateScenarioModules(game);
            GameEvents.onGameStatePostLoad.Fire(cfg);
            HighLogic.CurrentGame=game;
            if (req.op=="load") { desiredScene="FLIGHT"; FlightDriver.StartAndFocusVessel(game,index); }
            else { desiredScene="SPACECENTER"; game.startScene=GameScenes.SPACECENTER; game.Start(); }
        }

        private void Launch(Request req)
        {
            SameSave(req);
            if(HighLogic.LoadedScene!=GameScenes.SPACECENTER) throw new InvalidOperationException("Launch requires the space center");
            string path=Path.Combine(SaveDir(req.save),"Ships");
            string[] segments=(req.craft??"").Replace('\\','/').Split('/');
            if (segments.Length<2 || (segments[0]!="VAB" && segments[0]!="SPH")) throw new ArgumentException("Select a VAB or SPH craft");
            foreach(string segment in segments) path=Path.Combine(path,Leaf(segment));
            if (!path.EndsWith(".craft",StringComparison.OrdinalIgnoreCase) || !File.Exists(path)) throw new ArgumentException("Unknown craft file");
            string site=string.IsNullOrEmpty(req.site)?(segments[0]=="VAB"?"LaunchPad":"Runway"):Leaf(req.site);
            if (PSystemSetup.Instance.GetSpaceCenterFacility(site)==null && PSystemSetup.Instance.GetLaunchSite(site)==null)
                throw new ArgumentException("Unknown launch site");
            if (ShipConstruction.FindVesselsLandedAt(HighLogic.CurrentGame.flightState,site).Count!=0) throw new InvalidOperationException("Launch site occupied");
            var cfg=ConfigNode.Load(path);
            desiredName=cfg.GetValue("ship");
            if (string.IsNullOrEmpty(desiredName) || cfg.GetNodes("PART").Length==0) throw new ArgumentException("Invalid craft");
            desiredScene="FLIGHT";
            FlightDriver.StartWithNewLaunch(path,HighLogic.CurrentGame.flagURL,site,VesselCrewManifest.FromConfigNode(cfg));
        }

        private void QueueArmor(Request req)
        {
            SameSave(req);
            if (!Usable(Ship) || Ship.id.ToString("N")!=req.vesselId) throw new InvalidOperationException("Active vessel changed");
            // The embedded packet is built by the local client. Bind the frame to this vessel
            // even if another operation changes focus before ArmorControl drains its FIFO.
            var header=JsonUtility.FromJson<ArmorHeader>(req.payload ?? "");
            if (header==null || header.type!="command" || header.commandId!=req.id || header.expectedVesselId!=req.vesselId ||
                header.vesselId!=req.vesselId || string.IsNullOrEmpty(header.name) || header.name.StartsWith("game.") || header.name.StartsWith("server."))
                throw new ArgumentException("Expected a vessel-scoped ArmorControl command");
            Action<string> ack = json=>{
                if (pending!=req) return;
                var result=JsonUtility.FromJson<ArmorAck>(json);
                Finish(result.success,result.success?null:result.message,response:json);
            };
            if (!(bool)ArmorMethod("QueueLocalCommand").Invoke(null,new object[]{req.payload,ack})) Finish(false,"ArmorControl rejected the command");
        }

        private MethodInfo ArmorMethod(string name)
        {
            if (armorType==null)
                armorType=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("ArmorOverhaul.ArmorControl.ArmorControlAddon",false)).FirstOrDefault(t=>t!=null);
            return armorType?.GetMethod(name,BindingFlags.Public|BindingFlags.Static) ?? throw new InvalidOperationException("Compatible ArmorControl not loaded");
        }

#pragma warning disable 0649
        [Serializable] private sealed class ArmorHeader { public string type,commandId,name,expectedVesselId,vesselId; }
        [Serializable] private sealed class ArmorAck { public bool success; public string message; }
#pragma warning restore 0649
        private bool SceneReached()
        {
            if ((!sameSceneSwitch && sceneRevision==requestedRevision) || HighLogic.LoadedScene.ToString()!=desiredScene || HighLogic.SaveFolder!=pending.save) return false;
            if (desiredScene!="FLIGHT") return true;
            var ship=Ship;
            return Usable(ship) && (desiredVessel==null || ship.id.ToString("N")==desiredVessel)
                && (desiredName==null || ship.vesselName==desiredName);
        }

        private void Finish(bool ok,string error=null,string[] entries=null,string response=null,PartInfo[] parts=null)
        {
            var req=pending;
            var ship=Ship;
            var result=new Result { id=req.id,session=session,op=req.op,ok=ok,error=error,entries=entries,response=response,
                scene=HighLogic.LoadedScene.ToString(),save=HighLogic.SaveFolder,flightReady=Usable(ship) };
            if (result.flightReady)
            {
                result.vesselId=ship.id.ToString("N"); result.vesselName=ship.vesselName; result.partCount=ship.parts.Count;
                result.situation=ship.situation.ToString(); result.altitude=ship.altitude; result.radarAltitude=ship.radarAltitude;
                result.surfaceSpeed=ship.srfSpeed; result.verticalSpeed=ship.verticalSpeed;
                result.warp=TimeWarp.CurrentRate;
                result.throttle=ship.ctrlState==null?0:ship.ctrlState.mainThrottle;
                result.uprightDegrees=Vector3d.Angle(ship.ReferenceTransform.up,ship.upAxis);
            }
            string final=Path.Combine(replies,req.id+".json");
            string json=JsonUtility.ToJson(result);
            if (parts!=null)
            {
                // KSP's Unity player skips arrays of custom DTOs in external assemblies.
                // Serialize the scalar rows with Unity so it still handles all JSON escaping.
                var rows=parts.Select(part=>{
                    var row=JsonUtility.ToJson(new PartRow { name=part.name, id=part.id, modules=part.modules });
                    return AddArray(row,"engines",part.engines.Select(engine=>JsonUtility.ToJson(engine)));
                });
                json=AddArray(json,"parts",rows);
            }
            File.WriteAllText(final+".tmp",json,new UTF8Encoding(false));
            File.Move(final+".tmp",final);
            pending=null; sameSceneSwitch=false; desiredScene=desiredVessel=desiredName=null;
        }

        [Serializable] private sealed class PartRow { public string name; public uint id; public string[] modules; }
        private static string AddArray(string json,string field,System.Collections.Generic.IEnumerable<string> rows)
        {
            return json.Substring(0,json.Length-1)+",\""+field+"\":["+string.Join(",",rows.ToArray())+"]}";
        }
    }
}

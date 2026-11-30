using System;
using System.IO;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;
using Object = UnityEngine.Object;

namespace JP.StagedRecon {
// Experimental, local single-player prototype. Resolves native donors at runtime;
// no Hangball binary, source, mesh or parachute is loaded or redistributed.
[BepInPlugin("jp.staged-recon.prototype", "SR-116 Pathfinder", "0.5.2")]
[BepInDependency("com.nikkorap.blueprinter", "2.1.1")]
public sealed partial class Plugin : BaseUnityPlugin {
    internal static Plugin Instance;
    internal static string Output;
    internal static readonly BindingFlags Flags = BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    internal static readonly List<object> Events = new List<object>();
    internal const string WeaponName="SR-116 Pathfinder";
    internal const string DefinitionKey = "JP_SR116_PATHFINDER";
    internal const float RadarSignatureMultiplier = 1.5f;
    internal static MissileDefinition PathfinderDefinition { get; private set; }
    internal static WeaponInfo PathfinderInfo { get; private set; }
    static readonly Dictionary<WeaponMount, WeaponMount> compatibleMounts = new Dictionary<WeaponMount, WeaponMount>();
    float nextCompatibilityScan;

    void Update() {
        if (Time.realtimeSinceStartup < nextCompatibilityScan) return;
        nextCompatibilityScan = Time.realtimeSinceStartup + 3;
        if (Encyclopedia.Lookup != null && Encyclopedia.Lookup.ContainsKey("ARM1")) RegisterLoadouts(Encyclopedia.i);
    }

    static bool UsesArad(WeaponMount mount, MissileDefinition donor) {
        if (!mount || !mount.prefab || IsPathfinderMount(mount)) return false;
        var projectile = mount.info ? mount.info.weaponPrefab : null;
        var missile = projectile ? projectile.GetComponent<Missile>() : null;
        if (missile && (missile.definition == donor || missile.definition?.jsonKey == "ARM1")) return true;
        return mount.prefab.GetComponentsInChildren<Weapon>(true).Any(weapon => {
            var info = (WeaponInfo)MountedInfo.GetValue(weapon);
            var prefab = info ? info.weaponPrefab : null;
            var round = prefab ? prefab.GetComponent<Missile>() : null;
            if (round && (round.definition == donor || round.definition?.jsonKey == "ARM1")) return true;
            var launcher = weapon as MissileLauncher;
            return launcher && (MissileDefinition)AccessTools.Field(typeof(MissileLauncher), "missile").GetValue(launcher) == donor;
        });
    }

    [HarmonyPatch(typeof(WeaponSelector), "PopulateOptions")]
    static class RefreshLoadoutOptions {
        [HarmonyPriority(Priority.Last)]
        static void Prefix() {
            if (Instance && Encyclopedia.Lookup != null && Encyclopedia.Lookup.ContainsKey("ARM1")) RegisterLoadouts(Encyclopedia.i);
        }
    }
    static readonly FieldInfo MountedInfo = AccessTools.Field(typeof(Weapon), "info");
    static readonly FieldInfo AttachedMount = AccessTools.Field(typeof(Weapon), "mount");
    static GameObject pathfinderProjectile;
    static Transform mountTemplates;
    [Serializable] sealed class AuthoredContent {
        public string version = "";
        public float clearance = 0;
        public bool fits = false;
        public int fairingFins = 0;
    }
    static AuthoredContent authoredContent;
    internal static float AuthoredClearance => authoredContent.clearance;
    internal static bool AuthoredBayFits => authoredContent.fits;

    static bool IsPathfinderMount(WeaponMount mount) =>
        mount && mount.jsonKey != null &&
        mount.jsonKey.StartsWith(DefinitionKey + "_", StringComparison.Ordinal);

    static bool RestorePathfinderRound(MountedMissile weapon) {
        if (!PathfinderInfo || !pathfinderProjectile ||
            (!weapon.GetComponent<PathfinderMountIdentity>() &&
             !IsPathfinderMount((WeaponMount)AttachedMount.GetValue(weapon)))) return false;

        if ((WeaponInfo)MountedInfo.GetValue(weapon) != PathfinderInfo ||
            PathfinderInfo.weaponPrefab != pathfinderProjectile) {
            MountedInfo.SetValue(weapon, PathfinderInfo);
            PathfinderInfo.weaponPrefab = pathfinderProjectile;
            Instance.Logger.LogInfo("Pathfinder: restored the projectile for a Pathfinder mount.");
        }
        return true;
    }

    sealed class PathfinderMountIdentity : MonoBehaviour { }
    bool bench;
    internal static void Record(string type, object data) {
        var row = new { time=Time.time, type, data };
        Events.Add(row);
        if(Events.Count>256)Events.RemoveAt(0);
        if (!string.IsNullOrEmpty(Output)) File.AppendAllText(Path.Combine(Output,"events.jsonl"),JsonConvert.SerializeObject(row)+"\n");
    }
    void Awake() {
        Instance=this; bench=Environment.GetEnvironmentVariable("JP_RECON_TEST")=="1";
        Output=Environment.GetEnvironmentVariable("JP_RECON_OUTPUT");
        if(bench) Directory.CreateDirectory(Output);
        new Harmony("jp.staged-recon.prototype").PatchAll(typeof(Plugin).Assembly);
        Logger.LogInfo("Staged Recon: equip SR-116 Pathfinder in an ARAD-compatible slot (single-player only).");
        if (bench) StartCoroutine(ExecuteBench());
    }

    internal static void RegisterLoadouts(Encyclopedia encyclopedia) {
        if (!Encyclopedia.Lookup.TryGetValue("ARM1", out var nativeDefinition) ||
            !(nativeDefinition is MissileDefinition donor)) return;

        if (!PathfinderDefinition) {
            if (!Encyclopedia.Lookup.TryGetValue(DefinitionKey, out var content) ||
                !(content is MissileDefinition authored) || !authored.unitPrefab) return;
            var authoredInfo = authored.unitPrefab.GetComponent<Missile>().GetWeaponInfo();
            if (!authoredInfo || !authored.unitPrefab.transform.Find("Recon left shell") ||
                !authored.unitPrefab.transform.Find("Recon right shell"))
                throw new InvalidDataException("Pathfinder Blueprinter content is incomplete.");
            var metadata = Resources.FindObjectsOfTypeAll<TextAsset>()
                .FirstOrDefault(asset => asset && asset.name == "PathfinderContent");
            if (!metadata) {
                var contentBundle = AssetBundle.GetAllLoadedAssetBundles()
                    .FirstOrDefault(bundle => bundle && bundle.name == "pathfinder");
                if (contentBundle)
                    metadata = contentBundle.LoadAsset<TextAsset>(
                        "assets/blueprinter/mods/pathfinder/pathfindercontent.json");
            }
            if (!metadata) return;
            authoredContent = JsonUtility.FromJson<AuthoredContent>(metadata.text);
            if (authoredContent == null || authoredContent.version != "0.5.0" || !authoredContent.fits ||
                authoredContent.clearance < .015f || authoredContent.fairingFins != 0)
                throw new InvalidDataException("Pathfinder content geometry metadata is incompatible.");
            var identity = authored.unitPrefab.GetComponent<Mirage.NetworkIdentity>();
            var donorIdentity = donor.unitPrefab.GetComponent<Mirage.NetworkIdentity>();
            if (!identity || identity.PrefabHash == 0 || identity.PrefabHash == donorIdentity.PrefabHash)
                throw new InvalidDataException("Pathfinder Blueprinter prefab hash is not unique.");
            Record("blueprinter_content_loaded", new { authoredContent.version,
                prefabHash = identity.PrefabHash, donorHash = donorIdentity.PrefabHash,
                authoredContent.clearance, authoredContent.fits,
                shellMesh = authored.unitPrefab.transform.Find("Recon left shell").GetComponent<MeshFilter>().sharedMesh.name });
            // Use the unmodified donor as the baseline, never the previous
            // Pathfinder value: repeated scans must not compound the increase.
            authored.radarSize=donor.radarSize*RadarSignatureMultiplier;
            var authoredMissile=authored.unitPrefab.GetComponent<Missile>();
            var rcs=AccessTools.Field(typeof(Unit),"RCS");
            authoredMissile.ModifyRCS(authored.radarSize-(float)rcs.GetValue(authoredMissile));
            Record("pathfinder_radar_signature",new{donor=donor.radarSize,pathfinder=authored.radarSize,multiplier=RadarSignatureMultiplier});
            PathfinderDefinition = authored;
            PathfinderInfo = authoredInfo;
            pathfinderProjectile = authored.unitPrefab;
            var templates = new GameObject("Pathfinder runtime mount templates");
            templates.SetActive(false);
            Object.DontDestroyOnLoad(templates);
            mountTemplates = templates.transform;
            Instance.Logger.LogInfo("Pathfinder: using Blueprinter projectile, fairing and weapon definitions.");
        }

        Encyclopedia.Lookup[DefinitionKey] = PathfinderDefinition;
        RegisterIndex(encyclopedia, PathfinderDefinition);
        Bounds? sensorBounds = null;
        if (Encyclopedia.Lookup.TryGetValue("AGM_scanner1", out var sensorDef) &&
            sensorDef is MissileDefinition sensorMissile && sensorMissile.unitPrefab) {
            var sensorFilter = sensorMissile.unitPrefab.GetComponentInChildren<MeshFilter>(true);
            if (sensorFilter && sensorFilter.sharedMesh)
                sensorBounds = sensorFilter.sharedMesh.bounds;
        }
        int slots = 0;
        var managers = Resources.FindObjectsOfTypeAll<WeaponManager>()
            .Where(manager => manager && manager.hardpointSets != null).ToArray();
        var sources = encyclopedia.weaponMounts.Concat(Encyclopedia.WeaponLookup.Values)
            .Concat(managers.SelectMany(manager => manager.hardpointSets)
                .Where(set => set?.weaponOptions != null).SelectMany(set => set.weaponOptions))
            .Where(mount => UsesArad(mount, donor)).Distinct().ToArray();
        foreach (var source in sources) {
            if (string.IsNullOrEmpty(source.jsonKey)) continue;
            string mountKey = DefinitionKey + "_" + source.jsonKey;
            if (!compatibleMounts.TryGetValue(source, out var mount) || !mount) {
                Encyclopedia.WeaponLookup.TryGetValue(mountKey, out mount);
            }
            if (!mount) {
                mount = Resources.FindObjectsOfTypeAll<WeaponMount>()
                    .FirstOrDefault(candidate => candidate && candidate.jsonKey == mountKey &&
                        candidate.info == PathfinderInfo && candidate.prefab);
                if (mount) Encyclopedia.WeaponLookup[mountKey] = mount;
            }
            if (!mount) {
                mount = Object.Instantiate(source);
                mount.name = mount.jsonKey = mountKey;
                mount.mountName = source.mountName.Replace("ARAD-116", WeaponName);
                if (!mount.mountName.Contains(WeaponName)) mount.mountName = WeaponName;
                mount.info = PathfinderInfo;
                mount.dontAutomaticallyAddToEncyclopedia = true;
                // Separate mounted objects so the donor and other mods keep their WeaponInfo.
                mount.prefab = Object.Instantiate(source.prefab, mountTemplates, false);
                mount.prefab.name = mountKey + "_mount";
                foreach (var weapon in mount.prefab.GetComponentsInChildren<MountedMissile>(true)) {
                    MountedInfo.SetValue(weapon, PathfinderInfo);
                    weapon.gameObject.AddComponent<PathfinderMountIdentity>();
                    if (sensorBounds.HasValue)
                        Geometry.ApplyMountedBayVisual(weapon, sensorBounds.Value);
                }
                foreach (var launcher in mount.prefab.GetComponentsInChildren<MissileLauncher>(true)) {
                    MountedInfo.SetValue(launcher, PathfinderInfo);
                    AccessTools.Field(typeof(MissileLauncher), "missile").SetValue(launcher, PathfinderDefinition);
                }
                Encyclopedia.WeaponLookup.Add(mountKey, mount);
            }
            compatibleMounts[source] = mount;

            if (!encyclopedia.weaponMounts.Contains(mount)) encyclopedia.weaponMounts.Add(mount);
            RegisterIndex(encyclopedia, mount);
            foreach (var manager in managers) {
                foreach (var set in manager.hardpointSets) {
                    if (set?.weaponOptions == null || !set.weaponOptions.Contains(source)) continue;
                    if (!set.weaponOptions.Contains(mount)) {
                        set.weaponOptions.Add(mount);
                        slots++;
                    }
                }
            }
        }
        if (slots > 0) Instance.Logger.LogInfo($"Staged Recon: added {slots} Pathfinder loadout options.");

    }

    static void RegisterIndex(Encyclopedia encyclopedia, INetworkDefinition definition) {
        int index = encyclopedia.IndexLookup.IndexOf(definition);
        if (index < 0) {
            index = encyclopedia.IndexLookup.Count;
            encyclopedia.IndexLookup.Add(definition);
        }
        definition.LookupIndex = index;
    }

    [HarmonyPatch(typeof(Encyclopedia), "AfterLoad", new Type[0])]
    static class LoadoutRegistration {
        static void Postfix(Encyclopedia __instance) => RegisterLoadouts(__instance);
    }

    [HarmonyPatch]
    static class StationFire {
        static IEnumerable<MethodBase> TargetMethods() {
            yield return AccessTools.Method(typeof(WeaponStation), "Fire", new[] { typeof(Unit), typeof(Unit) });
            yield return AccessTools.Method(typeof(WeaponStation), "LaunchMount");
        }

        static bool Prefix(WeaponStation __instance, Unit __1) {
            if (!PathfinderInfo || __instance.WeaponInfo != PathfinderInfo) return true;
            if (!string.IsNullOrEmpty(Output)) Record("pathfinder_station_fire", new { hasTarget = !!__1 });
            return GameManager.gameState == GameState.SinglePlayer && __1;
        }
    }

    [HarmonyPatch(typeof(MountedMissile), "AttachToHardpoint")]
    static class MountedAttach {
        [HarmonyPriority(Priority.Last)]
        static void Postfix(MountedMissile __instance) => RestorePathfinderRound(__instance);
    }

    [HarmonyPatch(typeof(MountedMissile), "Fire")]
    static class MountedFire {
        [HarmonyPriority(Priority.Last)]
        static bool Prefix(MountedMissile __instance, Unit target) {
            if (!RestorePathfinderRound(__instance)) return true;
            if (!string.IsNullOrEmpty(Output)) Record("pathfinder_mounted_fire", new { hasTarget = !!target });
            return GameManager.gameState == GameState.SinglePlayer && target;
        }
    }

    [HarmonyPatch(typeof(MountedMissile), "RailLaunch")]
    static class MountedRail {
        [HarmonyPriority(Priority.Last)]
        static void Prefix(MountedMissile __instance) => RestorePathfinderRound(__instance);
    }

    [HarmonyPatch(typeof(Spawner), "SpawnMissile", typeof(GameObject), typeof(Vector3),
        typeof(Quaternion), typeof(Vector3), typeof(Unit), typeof(Unit))]
    static class MountedSpawn {
        [HarmonyPriority(Priority.First)]
        static void Prefix(GameObject missile) {
            if (!pathfinderProjectile || missile != pathfinderProjectile) return;
            PathfinderDefinition.unitPrefab = pathfinderProjectile;
            pathfinderProjectile.GetComponent<Missile>().definition = PathfinderDefinition;
        }

        // Configure the single spawned missile in a Postfix instead of spawning a
        // second carrier in a Prefix, so replacement prefixes from other mods (e.g. QoL)
        // never produce a duplicate ARAD-skinned missile alongside the Pathfinder.
        static void Postfix(GameObject missile, Unit target, Unit owner, Missile __result) {
            if (!pathfinderProjectile || missile != pathfinderProjectile || !__result) return;
            if (__result.GetComponent<CarrierStage>()) return;
            if (GameManager.gameState != GameState.SinglePlayer || !owner || !target) return;
            ConfigureCarrier(__result, owner, target.transform.GlobalPosition());
            Record("native_loadout_launch", new { owner = owner.persistentID.ToString() });
            Instance.Logger.LogInfo($"Pathfinder launch: {__result.persistentID}; aircraft {owner.definition.jsonKey}.");
        }
    }

    [HarmonyPatch(typeof(Spawner), "SpawnMissile", typeof(MissileDefinition), typeof(Vector3),
        typeof(Quaternion), typeof(Vector3), typeof(Unit), typeof(Unit))]
    static class DefinitionSpawn {
        static void Postfix(MissileDefinition missile, Unit target, Unit owner, Missile __result) {
            if (missile != PathfinderDefinition || !__result || __result.GetComponent<CarrierStage>() ||
                !owner || !target || GameManager.gameState != GameState.SinglePlayer) return;
            ConfigureCarrier(__result, owner, target.transform.GlobalPosition());
        }
    }

    static Missile Launch(Spawner spawner, Unit owner, Vector3 position, Quaternion rotation,
        Vector3 velocity, GlobalPosition destination) {
        // Keep the registered definition tied to the same private projectile as the rack.
        PathfinderDefinition.unitPrefab = pathfinderProjectile;
        pathfinderProjectile.GetComponent<Missile>().definition = PathfinderDefinition;
        var carrier = spawner.SpawnMissile(PathfinderDefinition, position, rotation, velocity, null, owner);
        if (!carrier) throw new InvalidOperationException("Native Pathfinder carrier spawn failed.");
        return ConfigureCarrier(carrier, owner, destination);
    }

    static Missile ConfigureCarrier(Missile carrier, Unit owner, GlobalPosition destination) {
        if (benchLaunches != null) Record("native_spawn_identity", new {
            nativeName = carrier.unitName, nativeKey = carrier.definition.jsonKey });
        carrier.SetTarget(null);
        carrier.definition = PathfinderDefinition;
        carrier.NetworkunitName = WeaponName;
        carrier.gameObject.name = WeaponName;
        AccessTools.Field(typeof(Missile), "info").SetValue(carrier, PathfinderInfo);
        var stage=carrier.gameObject.AddComponent<CarrierStage>(); stage.Owner=owner;stage.Destination=destination;
        stage.LoadSensor();
        carrier.gameObject.AddComponent<ReconMotorVisuals>();
        carrier.gameObject.AddComponent<CoordinateStrikeController>();
        carrier.SetAimpoint(destination+Vector3.up*(float)Math.Max(150,carrier.transform.GlobalPosition().y-destination.y),Vector3.zero);
        Record("carrier_launch",new{donor=PathfinderDefinition.name,carrier=carrier.persistentID.ToString(),release="Predicted proximity to selected area",destination=destination.ToString()});
        if(!string.IsNullOrEmpty(Output)){
            CaptureView(carrier,"carrier-full.png",new Vector3(4,2,-4.5f),Vector3.zero,44,1600,1000);
            stage.SetInspectionOpen(true);
            CaptureView(carrier,"stowed-cutaway.png",new Vector3(3,1.3f,1.3f),new Vector3(0,0,.7f),42,1500,1000);
            CaptureView(carrier,"hinge-detail.png",new Vector3(.8f,.55f,.65f),new Vector3(0,0,.08f),42,1400,1000);
            stage.SetInspectionOpen(false);
            CaptureView(carrier,"fairing-detail.png",new Vector3(3.1f,1,2.5f),new Vector3(0,0,.9f),46,1500,1000);
            CaptureView(carrier,"textured-carrier.png",new Vector3(3.8f,2,-4.5f),new Vector3(0,0,.1f),40,1700,1100);
            CaptureView(carrier,"textured-fairing.png",new Vector3(1.6f,1,4.8f),new Vector3(0,0,.65f),42,1500,1100);
        }
        return carrier;
    }
    internal static void Disarm(Missile missile){
        AccessTools.Field(typeof(Missile),"blastYield").SetValue(missile,0f);
        AccessTools.Field(typeof(Missile),"pierceDamage").SetValue(missile,0f);
    }
    IEnumerator ExecuteBench() {
        var work=RunBench();
        while(true) {
            object value;
            try { if(!work.MoveNext()) break; value=work.Current; }
            catch(Exception ex) { File.WriteAllText(Path.Combine(Output,"result.json"),JsonConvert.SerializeObject(new{passed=false,error=ex.ToString()},Formatting.Indented)); Application.Quit(1); yield break; }
            yield return value;
        }
        Application.Quit(0);
    }
    Aircraft Aircraft(Spawner spawner,FactionHQ hq,GlobalPosition position,string label) {
        var d=(AircraftDefinition)Encyclopedia.Lookup["SmallFighter1"];
        var load=new NuclearOption.SavedMission.Loadout();
        foreach(var set in d.unitPrefab.GetComponent<Aircraft>().weaponManager.hardpointSets) load.weapons.Add(null);
        return spawner.SpawnAircraft(null,d.unitPrefab,load,1,new LiveryKey(0),position,Quaternion.identity,Vector3.zero,null,hq,label,1,.5f);
    }
    IEnumerator RunBench() {
        Application.runInBackground=true;
        Record("boot",new{Application.productName,Application.version});
        var api=AccessTools.TypeByName("Blueprinter.Api");
        float deadline=Time.realtimeSinceStartup+300;
        while(api!=null && api.GetProperty("CurrentState",Flags)?.GetValue(null)?.ToString()!="Ready" && Time.realtimeSinceStartup<deadline) yield return new WaitForSecondsRealtime(.5f);
        RegisterLoadouts(Encyclopedia.i);
        if (!PathfinderDefinition) throw new InvalidDataException("Blueprinter Pathfinder content was not adopted.");
        var pt=AccessTools.TypeByName("NuclearOption.BuildScripts.CommandLineArgParser");
        var parser=Object.FindObjectOfType(pt);
        while (!parser && Time.realtimeSinceStartup < deadline) {
            yield return new WaitForSecondsRealtime(.5f);
            parser = Object.FindObjectOfType(pt);
        }
        pt.GetField("missionName",Flags).SetValue(parser,"FS20NA Flight Test");
        pt.GetField("port",Flags).SetValue(parser,28997);
        pt.GetField("state",Flags).SetValue(parser,GameState.SinglePlayer);
        var host=pt.GetMethod("parseAutoHost",Flags);
        if(GameManager.gameState!=GameState.SinglePlayer) host.Invoke(parser,new[]{Activator.CreateInstance(host.GetParameters()[0].ParameterType)});
        deadline=Time.realtimeSinceStartup+120;
        while((GameManager.gameState!=GameState.SinglePlayer||!Object.FindObjectsOfType<Airbase>().Any(b=>b.CurrentHQ))&&Time.realtimeSinceStartup<deadline) yield return new WaitForSecondsRealtime(.5f);
        if(GameManager.gameState!=GameState.SinglePlayer) throw new Exception("Private mission startup timed out.");
        yield return new WaitForSecondsRealtime(5);
        var spawner=Object.FindObjectOfType<Spawner>();
        deadline=Time.realtimeSinceStartup+60;
        while(Time.realtimeSinceStartup<deadline){
            var ready=Object.FindObjectsOfType<Airbase>().FirstOrDefault(b=>b.CurrentHQ&&!b.CurrentHQ.preventJoin);
            if(ready&&Object.FindObjectsOfType<FactionHQ>().Any(h=>h.faction&&h.faction!=ready.CurrentHQ.faction))break;
            yield return new WaitForSecondsRealtime(.5f);
        }
        var home=Object.FindObjectsOfType<Airbase>().First(b=>b.CurrentHQ&&!b.CurrentHQ.preventJoin);
        var friendly=home.CurrentHQ;
        var hostile=Object.FindObjectsOfType<FactionHQ>().First(h=>h.faction&&h.faction!=friendly.faction);
        var center=home.transform.GlobalPosition()+new Vector3(0,3000,50000);
        if(Environment.GetEnvironmentVariable("JP_RECON_RCS_TEST")=="1"){
            var signature=RunRadarSignatureBench(spawner,friendly,center);
            while(signature.MoveNext())yield return signature.Current;
            yield break;
        }
        if (Environment.GetEnvironmentVariable("JP_RECON_REGRESSION") == "1") {
            var regression=RunRegressionBench(spawner,friendly,hostile,center);
            while(regression.MoveNext())yield return regression.Current;
            yield break;
        }
        if (Environment.GetEnvironmentVariable("JP_RECON_LOADOUT_ONLY") == "1") {
            var fixtureTarget = Aircraft(spawner, hostile, center + new Vector3(100, 0, 5000), "Pathfinder target fixture");
            yield return null;
            fixtureTarget.rb.isKinematic = true;
            var loadoutCheck = RunNativeLoadoutBench(spawner, friendly, center, fixtureTarget);
            while (loadoutCheck.MoveNext()) yield return loadoutCheck.Current;
            File.WriteAllText(Path.Combine(Output, "result.json"), JsonConvert.SerializeObject(new { passed = nativeLoadoutPassed }));
            yield break;
        }
        var receiver=Aircraft(spawner,friendly,center,"Recon receiver fixture");
        yield return null;
        receiver.rb.isKinematic=true;
        // The fixture suppresses competing native sensors, but never fabricates a detection
        // or invokes tracking updates. The capsule must pass native LoS and datalink logic.
        foreach(var detector in Object.FindObjectsOfType<TargetDetector>()) AccessTools.Field(typeof(TargetDetector),"disabled").SetValue(detector,true);
        var destination=receiver.transform.GlobalPosition()+new Vector3(1200,-2500,8000);
        var carrier=Launch(spawner,receiver,receiver.transform.position+new Vector3(0,200,50),Quaternion.identity,Vector3.forward*250,destination);
        deadline=Time.realtimeSinceStartup+45;
        while(!CarrierStage.LastSensor&&Time.realtimeSinceStartup<deadline) yield return new WaitForSecondsRealtime(.1f);
        var sensor=CarrierStage.LastSensor;
        if(!sensor) throw new Exception("Sensor separation timed out.");
        var motionAudit=sensor.gameObject.AddComponent<ReconMotionAudit>();
        deadline=Time.realtimeSinceStartup+65;
        while((!sensor.GetComponent<SensorDescent>().NativeChute||!sensor.GetComponent<SensorDescent>().NativeChute.IsOpen()||sensor.rb.velocity.magnitude>15)&&Time.realtimeSinceStartup<deadline)yield return new WaitForSecondsRealtime(.2f);
        if(!sensor.GetComponent<SensorDescent>().NativeChute)throw new Exception("Native chute deployment timed out.");
        yield return new WaitForSecondsRealtime(3);
        float y0=(float)sensor.transform.GlobalPosition().y;
        var detectorOwn=sensor.GetComponentInChildren<TargetDetector>();
        var target=Aircraft(spawner,hostile,sensor.transform.GlobalPosition()+new Vector3(700,-80,700),"Post-separation target");
        yield return null; target.rb.isKinematic=true;
        foreach(var d in target.GetComponentsInChildren<TargetDetector>()) AccessTools.Field(typeof(TargetDetector),"disabled").SetValue(d,true);
        var before=friendly.GetTrackingData(target.persistentID);
        float beforeSpotted=before==null?float.NegativeInfinity:before.lastSpottedTime;
        Record("target_created_after_separation",new{target=target.persistentID.ToString(),beforeSpotted,detectorOperational=detectorOwn.IsOperational()});
        deadline=Time.realtimeSinceStartup+25;
        while(!Witness.Seen.Contains(target.persistentID.ToString())&&Time.realtimeSinceStartup<deadline) yield return new WaitForSecondsRealtime(.25f);
        var track=friendly.GetTrackingData(target.persistentID);
        bool detected=Witness.Seen.Contains(target.persistentID.ToString());
        bool link=detected&&track!=null&&track.lastSpottedTime>beforeSpotted;
        // Second fresh target proves an active link later in the descent.
        var target2=Aircraft(spawner,hostile,sensor.transform.GlobalPosition()+new Vector3(-600,-120,600),"Second descent target");
        yield return null;target2.rb.isKinematic=true;
        foreach(var d in target2.GetComponentsInChildren<TargetDetector>()) AccessTools.Field(typeof(TargetDetector),"disabled").SetValue(d,true);
        var before2=friendly.GetTrackingData(target2.persistentID);float old2=before2==null?float.NegativeInfinity:before2.lastSpottedTime;
        deadline=Time.realtimeSinceStartup+20;
        while(!Witness.Seen.Contains(target2.persistentID.ToString())&&Time.realtimeSinceStartup<deadline) yield return new WaitForSecondsRealtime(.25f);
        var track2=friendly.GetTrackingData(target2.persistentID);
        bool link2=Witness.Seen.Contains(target2.persistentID.ToString())&&track2!=null&&track2.lastSpottedTime>old2;
        yield return new WaitForSecondsRealtime(6);
        deadline=Time.realtimeSinceStartup+60;
        while(!CoordinateStrikeController.StrikeTriggered&&Time.realtimeSinceStartup<deadline)yield return new WaitForSecondsRealtime(.2f);
        Capture(sensor);
        bool ownGeometry=sensor.GetComponent<SensorDescent>().Ready;
        bool controlledDescent=sensor.rb.velocity.y< -.5f&&sensor.rb.velocity.y> -15&&sensor.rb.mass>=29&&sensor.rb.mass<=50;
        bool sameUnit=CarrierStage.LoadedInstanceID==sensor.gameObject.GetInstanceID();
        var descent=sensor.GetComponent<SensorDescent>();
        var loft=new{heightGainMetres=descent.PeakHeight-descent.ReleaseHeight,openingGainMetres=descent.ChuteHeight-descent.ReleaseHeight,horizontalErrorAtOpeningMetres=descent.OpeningError,verticalSpeedAtOpening=descent.OpeningVerticalSpeed,releaseDistanceToAreaMetres=CarrierStage.ReleaseDistance,releaseWasProximityTriggered=CarrierStage.ProximityTriggered};
        bool loftPassed=loft.heightGainMetres>100&&loft.openingGainMetres>80&&Mathf.Abs(loft.verticalSpeedAtOpening)<15&&loft.horizontalErrorAtOpeningMetres<750&&loft.releaseWasProximityTriggered;
        bool launchPassed=!CarrierStage.RegisteredWhileStowed&&descent.StowedPoseError<.03f&&descent.LatchViolations==0&&ReconMotorVisuals.CarrierVisible&&ReconMotorVisuals.SensorVisible;
        bool strikePassed=CoordinateStrikeController.StrikeTriggered&&CoordinateStrikeController.StrikeError<35&&CoordinateStrikeController.NativeYield>0;
        bool attitudePassed=motionAudit.SecondsObserved>5&&motionAudit.MaximumWindowRate<70&&descent.MaximumVisualStep<5;bool fairingPassed=CarrierStage.FairingCleared&&CarrierStage.JettisonedShells==2&&!Object.FindObjectsOfType<Rigidbody>().Any(r=>r.name=="Recon left shell"||r.name=="Recon right shell");
        bool pitchupPassed=CarrierStage.ReleasePitch>=20&&CarrierStage.ReleaseMotorThrust>0;
        var result=new{passed=link&&link2&&sensor&&sensor.transform.GlobalPosition().y<y0&&ownGeometry&&controlledDescent&&sameUnit&&CarrierStage.PayloadFits&&Geometry.LastReleaseClearance>.015f&&Geometry.FinCount==0&&Geometry.FairingTextured&&descent.NativeChute.IsOpen()&&loftPassed&&launchPassed&&strikePassed&&pitchupPassed&&attitudePassed&&fairingPassed,attitudePassed,fairingPassed,attitude=new{descent.MaximumVisualStep,descent.MaximumVisualRate,motionAudit.MaximumWindowRate,motionAudit.SecondsObserved,windowSeconds=.05f},fairing=new{CarrierStage.FairingCleared,CarrierStage.JettisonedShells},weaponName=WeaponName,pitchupPassed,release=new{CarrierStage.ReleasePitch,CarrierStage.ReleaseMotorThrust},strikePassed,strike=new{CoordinateStrikeController.StrikeTriggered,CoordinateStrikeController.StrikeError,CoordinateStrikeController.NativeYield},launchPassed,launch=new{registeredWhileStowed=CarrierStage.RegisteredWhileStowed,maxStowedPoseErrorMetres=descent.StowedPoseError,latchViolations=descent.LatchViolations,carrierExhaustVisible=ReconMotorVisuals.CarrierVisible,sensorExhaustVisible=ReconMotorVisuals.SensorVisible,loadedPhysicalInstance=CarrierStage.LoadedInstanceID,releasedPhysicalInstance=sensor.gameObject.GetInstanceID()},loftPassed,loft,ownGeometry,controlledDescent,fairingFins=Geometry.FinCount,fairingTextured=Geometry.FairingTextured,shellSideClearanceAtFullOpeningMetres=Geometry.LastReleaseClearance,sameUnitLoadedAndReleased=sameUnit,stowedSensorID=CarrierStage.LoadedSensorID,releasedSensorID=sensor.persistentID.ToString(),nativeParachuteOpen=descent.NativeChute.IsOpen(),payloadInsideBay=CarrierStage.PayloadFits,firstTargetNativeDetection=detected,firstTargetDatalink=link,secondTargetDatalink=link2,
            separateRigidbodies=sensor.rb!=receiver.rb,ownerPreserved=sensor.owner==receiver,hqPreserved=sensor.NetworkHQ==friendly,
            nativeCarrierDeliveryMetres=CarrierStage.LastDeliveryDistance,
            descentMetres=(float)(y0-sensor.transform.GlobalPosition().y),verticalSpeed=sensor.rb.velocity.y,sensorMassKg=sensor.rb.mass,
            geometry="Native Eyeball physically stowed in an opening carrier bay; native pilot parachute model and controller resolved at runtime",
            scope="Offline native game; native carrier physics with a scoped reconnaissance aimpoint; predicted proximity release and native Eyeball motor loft; fresh post-separation targets; no forced DetectTarget or tracking RPC; other detectors disabled; maximum range, wind envelope and multiplayer unvalidated"};
        File.WriteAllText(Path.Combine(Output, "flight-result.json"), JsonConvert.SerializeObject(result, Formatting.Indented));
        var nativeLoadout = RunNativeLoadoutBench(spawner, friendly, center, target);
        while (nativeLoadout.MoveNext()) yield return nativeLoadout.Current;
        if (!nativeLoadoutPassed) throw new InvalidOperationException("Native Pathfinder loadout did not fire and consume ammo.");
        File.WriteAllText(Path.Combine(Output,"result.json"),JsonConvert.SerializeObject(result,Formatting.Indented));
    }
    bool nativeLoadoutPassed;
    static Dictionary<Missile, string> benchLaunches;
    static Unit benchLaunchOwner;

    [HarmonyPatch]
    static class BenchSpawnObserver {
        static bool Prepare() => Environment.GetEnvironmentVariable("JP_RECON_TEST") == "1";

        static IEnumerable<MethodBase> TargetMethods() {
            foreach (var method in AccessTools.GetDeclaredMethods(typeof(Spawner)))
                if (method.Name == "SpawnMissile" && method.GetParameters().Length == 6)
                    yield return method;
        }

        static void Postfix(Unit __5, Missile __result) {
            if (benchLaunches != null && __5 == benchLaunchOwner && __result && !benchLaunches.ContainsKey(__result))
                benchLaunches.Add(__result, __result.definition.jsonKey);
        }
    }

    IEnumerator RunNativeLoadoutBench(Spawner spawner, FactionHQ hq, GlobalPosition position, Unit target) {
        // A late third-party rack has an unrelated key and a cloned ARAD WeaponInfo.
        var stock = Encyclopedia.WeaponLookup["ARM1_double"];
        var thirdParty = Object.Instantiate(stock);
        thirdParty.name = thirdParty.jsonKey = "JP_BENCH_LATE_CUSTOM_RACK";
        thirdParty.info = Object.Instantiate(stock.info);
        var managerProbe = Encyclopedia.i.aircraft.Where(definition => definition && definition.unitPrefab)
            .Select(definition => definition.unitPrefab.GetComponentInChildren<WeaponManager>(true))
            .First(manager => manager && manager.hardpointSets.Any(set =>
                set?.weaponOptions != null && set.weaponOptions.Contains(stock)));
        var probeSet = managerProbe.hardpointSets.First(set => set?.weaponOptions != null &&
            set.weaponOptions.Contains(stock));
        probeSet.weaponOptions.Add(thirdParty);
        RegisterLoadouts(Encyclopedia.i);
        RegisterLoadouts(Encyclopedia.i);
        var expectedKey = DefinitionKey + "_" + thirdParty.jsonKey;
        bool lateRackPassed = probeSet.weaponOptions.Count(mount => mount && mount.jsonKey == expectedKey) == 1 &&
            thirdParty.info.weaponPrefab == stock.info.weaponPrefab &&
            Encyclopedia.WeaponLookup[expectedKey].info == PathfinderInfo;
        File.WriteAllText(Path.Combine(Output, "compatibility-result.json"),
            JsonConvert.SerializeObject(new { passed = lateRackPassed, lateRack = thirdParty.jsonKey,
                pathfinderKey = expectedKey, preservesDonor = thirdParty.info.weaponPrefab == stock.info.weaponPrefab }));
        if (!lateRackPassed) throw new InvalidOperationException("Late custom ARAD rack registration failed.");

        var selection = (from definition in Encyclopedia.i.aircraft
            where definition && definition.unitPrefab
            let manager = definition.unitPrefab.GetComponentInChildren<WeaponManager>(true)
            where manager && manager.hardpointSets != null
            from index in Enumerable.Range(0, manager.hardpointSets.Length)
            from mount in manager.hardpointSets[index].weaponOptions ?? Enumerable.Empty<WeaponMount>()
            where mount && mount.info == PathfinderInfo && mount.jsonKey == expectedKey
            select new { definition, index, mount, slotCount = manager.hardpointSets.Length }).First();
        var loadout = new NuclearOption.SavedMission.Loadout();
        for (int i = 0; i < selection.slotCount; i++)
            loadout.weapons.Add(i == selection.index ? selection.mount : null);

        var aircraft = spawner.SpawnAircraft(null, selection.definition.unitPrefab, loadout, 1, new LiveryKey(0),
            position + Vector3.right * 2000, Quaternion.identity, Vector3.forward * 250, null, hq, "Pathfinder loadout fixture", 1, .5f);
        yield return new WaitForSecondsRealtime(1);
        aircraft.gearState = LandingGear.GearState.LockedRetracted;
        aircraft.radarAlt = 1000;
        var managerInstance = aircraft.weaponManager;
        var stationArgs = new object[] { PathfinderInfo, false, null };
        if (!(bool)AccessTools.Method(typeof(WeaponManager), "StationExistsForWeaponInfo").Invoke(managerInstance, stationArgs))
            throw new InvalidOperationException("Equipped Pathfinder station not found.");
        var station = (WeaponStation)stationArgs[2];
        managerInstance.SetActiveStation(station.Number);

        benchLaunchOwner = aircraft;
        benchLaunches = new Dictionary<Missile, string>();
        var shots = new List<object>();
        int consumed = 0;
        for (int i = 0; i < 2; i++) {
            managerInstance.ClearTargetList();
            managerInstance.AddTargetList(target);
            int before = station.GetAmmoLoaded();
            float readyDeadline = Time.realtimeSinceStartup + 6;
            while (!station.Ready() && Time.realtimeSinceStartup < readyDeadline) yield return null;
            // Reproduce a donor-info overwrite after the cockpit has organized its stations.
            var stockInfo = ((MissileDefinition)Encyclopedia.Lookup["ARM1"]).unitPrefab.GetComponent<Missile>().GetWeaponInfo();
            foreach (var round in station.Weapons.OfType<MountedMissile>().Where(round => round.GetAmmoLoaded() > 0))
                MountedInfo.SetValue(round, stockInfo);
            aircraft.gearState = LandingGear.GearState.LockedRetracted;
            aircraft.radarAlt = 1000;
            managerInstance.SetActiveStation(station.Number);
            Record("loadout_fire_state", new {
                state = GameManager.gameState.ToString(), aircraft.remoteSim,
                ready = station.Ready(), station.Ammo,
                weaponIndex = AccessTools.Field(typeof(WeaponStation), "weaponIndex").GetValue(station),
                weapons = station.Weapons.OfType<MountedMissile>().Select(round => new {
                    ammo = round.GetAmmoLoaded(), attached = round.IsAttached(),
                    name = ((WeaponInfo)MountedInfo.GetValue(round))?.weaponName
                }).ToArray()
            });
            managerInstance.Fire();
            float fireDeadline = Time.realtimeSinceStartup + 6;
            while (benchLaunches.Count < i + 1 && Time.realtimeSinceStartup < fireDeadline) yield return null;
            int after = station.GetAmmoLoaded();
            consumed += before - after;
            shots.Add(new { before, after, spawned = benchLaunches.Count });
        }
        string[] carrierIds = benchLaunches.Keys.Select(missile => missile.persistentID.ToString()).ToArray();
        spawner.ServerObjectManager.Destroy(aircraft.gameObject);
        float releaseDeadline = Time.realtimeSinceStartup + 22;
        List<Newtonsoft.Json.Linq.JObject> separations;
        do {
            yield return null;
            separations = Events.Select(Newtonsoft.Json.Linq.JObject.FromObject)
                .Where(row => (string)row["type"] == "separation" &&
                    carrierIds.Contains((string)row["data"]["carrier"])).ToList();
        } while (separations.Count < 2 && Time.realtimeSinceStartup < releaseDeadline);

        nativeLoadoutPassed = consumed == 2 && benchLaunches.Count == 2 &&
            benchLaunches.Values.All(key => key == DefinitionKey) && separations.Count == 2 &&
            separations.All(row => !(bool)row["data"]["ownerPresent"] && (bool)row["data"]["samePhysicalObject"] &&
                (float)row["data"]["releaseDistance"] > 1000);
        var proof = new { passed = nativeLoadoutPassed, aircraft = selection.definition.unitName,
            hardpoint = selection.index + 1, mount = selection.mount.jsonKey, shots,
            spawnedKeys = benchLaunches.Values.ToArray(), separations };
        File.WriteAllText(Path.Combine(Output, "loadout-result.json"), JsonConvert.SerializeObject(proof, Formatting.Indented));
        Record("native_loadout_result", proof);
        benchLaunches = null;
        benchLaunchOwner = null;
    }

    static void Capture(Missile sensor) {
        CaptureView(sensor,"sensor-body-full.png",new Vector3(1.6f,.25f,-1.9f),Vector3.zero,45,1100,1300);
        var go=new GameObject("Recon preview camera");var c=go.AddComponent<Camera>();
        c.transform.position=sensor.transform.position+new Vector3(9,4,-12);c.transform.LookAt(sensor.transform.position+Vector3.up*3.5f);
        c.fieldOfView=44;c.clearFlags=CameraClearFlags.SolidColor;c.backgroundColor=new Color(.08f,.12f,.17f);
        var rt=new RenderTexture(1200,1200,24);c.targetTexture=rt;c.Render();RenderTexture.active=rt;
        var tex=new Texture2D(1200,1200,TextureFormat.RGB24,false);tex.ReadPixels(new Rect(0,0,1200,1200),0,0);tex.Apply();
        File.WriteAllBytes(Path.Combine(Output,"sensor-preview.png"),tex.EncodeToPNG());RenderTexture.active=null;c.targetTexture=null;
        Object.Destroy(tex);Object.Destroy(rt);Object.Destroy(go);
    }
    internal static void CaptureView(Unit unit,string file,Vector3 offset,Vector3 aim,float fov,int width,int height){
        var go=new GameObject("Recon evidence camera");var c=go.AddComponent<Camera>();
        c.transform.position=unit.transform.position+unit.transform.rotation*offset;c.transform.LookAt(unit.transform.position+unit.transform.rotation*aim);
        c.fieldOfView=fov;c.clearFlags=CameraClearFlags.SolidColor;c.backgroundColor=new Color(.08f,.12f,.17f);
        var rt=new RenderTexture(width,height,24);c.targetTexture=rt;c.Render();RenderTexture.active=rt;
        var tex=new Texture2D(width,height,TextureFormat.RGB24,false);tex.ReadPixels(new Rect(0,0,width,height),0,0);tex.Apply();
        File.WriteAllBytes(Path.Combine(Output,file),tex.EncodeToPNG());RenderTexture.active=null;c.targetTexture=null;
        Object.Destroy(tex);Object.Destroy(rt);Object.Destroy(go);
    }
}

public sealed class CarrierStage : MonoBehaviour {
    public Unit Owner;public GlobalPosition Destination;float age,openingAge=-1,flareAge=-1;GlobalPosition launchPosition;Missile payload;Transform[] doors;GameObject parachutePack;float traceTime;
    internal GlobalPosition CruiseAim{get;private set;}
    internal bool PayloadReleased{get;private set;}
    internal GlobalPosition GuidancePoint {
        get {
            var carrier = GetComponent<Missile>();
            if (PayloadReleased) return TerrainAvoidance.AdjustAimpoint(carrier, Destination, true);
            if (flareAge < 0) return TerrainAvoidance.AdjustAimpoint(carrier, CruiseAim, false);
            var heading = Vector3.ProjectOnPlane((Vector3)(Destination - transform.GlobalPosition()), Vector3.up).normalized;
            var flareAim = transform.GlobalPosition() + heading * 4000 + Vector3.up * 2800;
            return TerrainAvoidance.AdjustAimpoint(carrier, flareAim, false);
        }
    }
    internal static float ReleasePitch,ReleaseMotorThrust;
    internal static int JettisonedShells;internal static bool FairingCleared;
    internal static float LastDeliveryDistance;
    internal static Missile LastSensor;
    internal static string LoadedSensorID;
    internal static int LoadedInstanceID;
    internal static bool RegisteredWhileStowed;
    internal static bool PayloadFits;
    internal static bool ProximityTriggered;
    internal static float ReleaseDistance;
    const float ExtraReleaseLead = 600f;
    const float BayOpeningSeconds = .6f;
    const float CloseReleaseDistance = 700f;
    int loadedInstanceId;
    internal static void Trace(Unit unit,GlobalPosition goal,string phase){if(string.IsNullOrEmpty(Plugin.Output))return;var p=unit.transform.GlobalPosition();var delta=(Vector3)(p-goal);File.AppendAllText(Path.Combine(Plugin.Output,"trajectory.jsonl"),JsonConvert.SerializeObject(new{time=Time.time,phase,x=delta.x,y=(float)p.y,z=delta.z,vx=unit.rb.velocity.x,vy=unit.rb.velocity.y,vz=unit.rb.velocity.z})+"\n");}
    void Awake(){launchPosition=transform.GlobalPosition();}
    internal void LoadSensor(){
        CruiseAim=Destination+Vector3.up*(float)Math.Max(150,transform.GlobalPosition().y-Destination.y);
        var definition=(MissileDefinition)Encyclopedia.Lookup["AGM_scanner1"];
        payload=Object.Instantiate(definition.unitPrefab,transform.position,transform.rotation).GetComponent<Missile>();
        if(!payload)throw new Exception("Native Eyeball loading failed.");
        loadedInstanceId = payload.gameObject.GetInstanceID();
        Plugin.Disarm(payload);
        var descent=payload.gameObject.AddComponent<SensorDescent>();descent.Stow(GetComponent<Missile>(), Owner);
        doors=Geometry.BuildBay(transform,payload.GetComponent<MeshFilter>().sharedMesh.bounds,out parachutePack);
        LoadedSensorID=null;LoadedInstanceID=payload.gameObject.GetInstanceID();
        RegisteredWhileStowed=UnitRegistry.TryGetUnit(payload.persistentID,out var registered)&&registered==payload;
        PayloadFits=Geometry.LastBayFits;
        Plugin.Record("sensor_loaded",new{sensor=LoadedSensorID,physicalInstance=LoadedInstanceID,RegisteredWhileStowed,carrier=GetComponent<Missile>().persistentID.ToString(),positionInBay=descent.StowedOffset.ToString("F3"),PayloadFits});
    }
    internal void SetInspectionOpen(bool open){if(doors==null)return;for(int i=0;i<doors.Length;i++)doors[i].localRotation=Quaternion.Euler(0,(i==0?-1:1)*(open?85:0),0);}
    void FixedUpdate() {age+=Time.fixedDeltaTime;var carrier=GetComponent<Missile>();
        if(carrier&&!carrier.disabled)TerrainAvoidance.ApplyEmergencyPullUp(carrier,false);
        if(Time.time>=traceTime){traceTime=Time.time+.1f;Trace(carrier,Destination,"carrier");}
        float distance=Vector3.ProjectOnPlane((Vector3)(Destination-transform.GlobalPosition()),Vector3.up).magnitude;
        if(openingAge<0){
            float predicted = LoftPrediction.ApexRange(carrier.rb.velocity, (float)transform.GlobalPosition().y);
            float speed = Vector3.ProjectOnPlane(carrier.rb.velocity, Vector3.up).magnitude;
            if (flareAge < 0) {
                if (age < .5f || distance > predicted + speed * 3.1f + ExtraReleaseLead) return;
                flareAge = age;
                Plugin.Record("carrier_pitchup_started", new { distance });
            }

            float pitch = Mathf.Asin(Mathf.Clamp(transform.forward.y, -1, 1)) * Mathf.Rad2Deg;
            bool close = distance <= CloseReleaseDistance + speed * BayOpeningSeconds;
            bool inWindow = distance <= predicted + speed * BayOpeningSeconds + ExtraReleaseLead;
            if (!close && (!inWindow || (pitch < 20 && age - flareAge < 2.5f))) return;

            openingAge = age;
            ProximityTriggered = true;
            Plugin.Record("proximity_release_armed", new { distance, pitch, close, predicted });
        }
        float opening = Mathf.Clamp01((age - openingAge) / BayOpeningSeconds);
        for (int i = 0; i < doors.Length; i++)
            doors[i].localRotation = Quaternion.Euler(0, (i == 0 ? -1 : 1) * 85 * opening, 0);
        if (opening < 1) return;

        // A failed launch must never be retried on a detached object each physics tick.
        enabled = false;
        if (!payload) return;
        ReleaseDistance = distance;
        ReleasePitch = Mathf.Asin(Mathf.Clamp(transform.forward.y, -1, 1)) * Mathf.Rad2Deg;
        var descent = payload.GetComponent<SensorDescent>();
        try {
            descent.Release(Destination);
        } catch (Exception ex) {
            Plugin.Record("sensor_release_failed", new { carrier = carrier.persistentID.ToString(), error = ex.Message });
            Debug.LogException(ex);
            Object.Destroy(payload.gameObject);
            return;
        }
        ReleaseMotorThrust = (float)AccessTools.Field(typeof(Missile), "engineCurrentThrust").GetValue(payload);
        LastSensor = payload;
        PayloadReleased = true;
        if (!string.IsNullOrEmpty(Plugin.Output))
            Plugin.CaptureView(carrier, "ejection-start.png", new Vector3(3, 1.3f, 1.3f), new Vector3(0, 0, .7f), 42, 1500, 1000);
        if(parachutePack)Object.Destroy(parachutePack);
        // Visual-only disposable covers; never become registered combat units.
        for(int i=0;i<doors.Length;i++){
            var shell=doors[i];var outward=transform.right*(i==0?-1:1);
            shell.SetParent(null,true);var debris=shell.gameObject.AddComponent<Rigidbody>();
            debris.mass=1;debris.useGravity=true;debris.velocity=carrier.rb.GetPointVelocity(shell.position)+outward*8;
            debris.angularVelocity=transform.up*(i==0?-3:3);Object.Destroy(shell.gameObject,4);JettisonedShells++;
        }
        foreach(Transform child in transform.Cast<Transform>().ToArray())if(child.name=="Fixed hinge lug"||child.name=="Hinge pin"||child.name=="Pin retaining cap")Object.Destroy(child.gameObject);
        FairingCleared=doors.All(d=>d.parent!=transform);
        Plugin.Record("fairing_jettison",new{JettisonedShells,FairingCleared,visualDebrisLifetimeSeconds=4,collisionEnabled=false});
        LastDeliveryDistance=(float)(payload.transform.GlobalPosition()-launchPosition).magnitude;
        Plugin.Record("separation",new{carrier=carrier.persistentID.ToString(),sensor=payload.persistentID.ToString(),owner=payload.owner?.persistentID.ToString(),differentRigidbody=carrier.rb!=payload.rb,samePhysicalObject=loadedInstanceId==payload.gameObject.GetInstanceID(),ReleasePitch,ReleaseMotorThrust,releaseDistance=distance,ownerPresent=!!Owner});
        enabled=false;
    }
}

[DefaultExecutionOrder(32000)]
public sealed class SensorDescent : MonoBehaviour {
    Rigidbody body;float age;Transform housing;Missile carrier;CapsuleCollider capsuleCollider;Quaternion visualRotation;Vector3 turnVelocity;float attitudeTrace;GlobalPosition destination;Vector3 heading;bool boostStopped;float traceTime;
    public bool Ready{get;private set;}public bool Released{get;private set;}
    List<MonoBehaviour> sleepingComponents=new List<MonoBehaviour>();RigidbodyInterpolation flightInterpolation;
    public float StowedPoseError{get;private set;}public int LatchViolations{get;private set;}
    public Parachute NativeChute{get;private set;}
    public Vector3 StowedOffset{get;private set;}
    public float ReleaseHeight{get;private set;}public float PeakHeight{get;private set;}public float ChuteHeight{get;private set;}public float OpeningError{get;private set;}public float OpeningVerticalSpeed{get;private set;}
    public float MaximumVisualStep{get;private set;}public float MaximumVisualRate{get;private set;}
    public Transform VisualHousing=>housing;
    public bool AllowNativeMotor=>Released&&age<3.6f;
    void Awake(){body=GetComponent<Rigidbody>();body.mass=50;AccessTools.Field(typeof(Missile),"mass").SetValue(GetComponent<Missile>(),50f);body.useGravity=true;body.angularVelocity=Vector3.zero;
        foreach(var r in GetComponentsInChildren<Renderer>())if(!(r is ParticleSystemRenderer))r.enabled=false;
        foreach(var p in GetComponentsInChildren<ParticleSystem>())p.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
        foreach(var c in GetComponentsInChildren<Collider>())c.enabled=false;
        foreach(var s in GetComponentsInChildren<AudioSource>())s.Stop();
        housing=Geometry.BuildHousing(transform);
        var nativeMesh=GetComponent<MeshFilter>().sharedMesh;
        var collision=housing.gameObject.AddComponent<CapsuleCollider>();capsuleCollider=collision;collision.direction=2;collision.height=nativeMesh.bounds.size.z;
        collision.radius=Mathf.Max(nativeMesh.bounds.size.x,nativeMesh.bounds.size.y)*.5f;
        collision.center=nativeMesh.bounds.center;
        collision.enabled=false;
        Ready=true;
        gameObject.AddComponent<ReconMotorVisuals>();
        Plugin.Record("sensor_active",new{body.mass,detectors=GetComponentsInChildren<TargetDetector>().Length});
    }
    Unit launchingAircraft;
    FactionHQ launchHQ;
    PersistentID launchOwnerId;

    public void Stow(Missile transport, Unit owner){
        carrier = transport;
        launchingAircraft = owner;
        launchHQ = owner ? owner.NetworkHQ : transport.NetworkHQ;
        launchOwnerId = owner ? owner.persistentID : PersistentID.None;
        var bounds=GetComponent<MeshFilter>().sharedMesh.bounds;
        StowedOffset=new Vector3(0,0,.12f-bounds.min.z);housing.localRotation=Quaternion.identity;
        transform.SetParent(transport.transform,false);flightInterpolation=body.interpolation;body.interpolation=RigidbodyInterpolation.None;
        foreach(var component in GetComponents<MonoBehaviour>())if(component&&component.enabled&&component!=this&&!(component is ReconMotorVisuals)&&!(component is Mirage.NetworkIdentity)){sleepingComponents.Add(component);component.enabled=false;}
        body.isKinematic=true;body.detectCollisions=false;body.useGravity=false;FollowCarrier();StartCoroutine(WatchLatch());}
    IEnumerator WatchLatch(){while(!Released){yield return new WaitForEndOfFrame();if(Released||!carrier)yield break;
        var expected=carrier.transform.TransformPoint(StowedOffset);StowedPoseError=Mathf.Max(StowedPoseError,Vector3.Distance(transform.position,expected));
        if(!body.isKinematic||transform.parent!=carrier.transform)LatchViolations++;
    }}
    void FollowCarrier(){if(!carrier){Object.Destroy(gameObject);return;}
        var expected=carrier.transform.TransformPoint(StowedOffset);body.isKinematic=true;body.useGravity=false;body.position=expected;body.rotation=carrier.transform.rotation;
        transform.localPosition=StowedOffset;transform.localRotation=Quaternion.identity;}
    void LateUpdate(){if(!Released){FollowCarrier();return;}
        var previous=visualRotation;
        var desired=NativeChute?Quaternion.LookRotation(Vector3.down,heading):body.rotation;
        visualRotation=Quaternion.RotateTowards(visualRotation,desired,60*Time.deltaTime);
        housing.rotation=visualRotation;
        float step=StableAngle(previous,visualRotation);MaximumVisualStep=Mathf.Max(MaximumVisualStep,step);
        if(Time.deltaTime>.0001f)MaximumVisualRate=Mathf.Max(MaximumVisualRate,step/Time.deltaTime);
        if(NativeChute)NativeChute.transform.position=housing.TransformPoint(new Vector3(0,0,GetComponent<MeshFilter>().sharedMesh.bounds.min.z));
        if(Time.time>=attitudeTrace&&!string.IsNullOrEmpty(Plugin.Output)){attitudeTrace=Time.time+.05f;
            var f=housing.forward;File.AppendAllText(Path.Combine(Plugin.Output,"attitude.jsonl"),JsonConvert.SerializeObject(new{time=Time.time,age,phase=NativeChute?"parachute":AllowNativeMotor?"boost":"coast",fx=f.x,fy=f.y,fz=f.z,step,rate=step/Mathf.Max(.0001f,Time.deltaTime)})+"\n");}
    }
    static float StableAngle(Quaternion a,Quaternion b){
        double dot=(double)a.x*b.x+(double)a.y*b.y+(double)a.z*b.z+(double)a.w*b.w;
        double aa=(double)a.x*a.x+(double)a.y*a.y+(double)a.z*a.z+(double)a.w*a.w;
        double bb=(double)b.x*b.x+(double)b.y*b.y+(double)b.z*b.z+(double)b.w*b.w;
        return (float)(2*Math.Acos(Math.Min(1,Math.Abs(dot)/Math.Sqrt(aa*bb)))*180/Math.PI);
    }
    public void Release(GlobalPosition goal){
        if (Released || !carrier) return;
        FollowCarrier();transform.SetParent(null,true);Released=true;body.isKinematic=false;body.detectCollisions=true;body.useGravity=true;body.interpolation=flightInterpolation;
        destination=goal;heading=Vector3.ProjectOnPlane((Vector3)(goal-transform.GlobalPosition()),Vector3.up).normalized;
        body.velocity=carrier.rb.GetPointVelocity(transform.position)+Vector3.up*20;
        foreach(var component in sleepingComponents)if(component)component.enabled=true;
        var missile=GetComponent<Missile>();RegisterReleasedMissile(missile, body.velocity);
        GetComponent<Missile>().SetThrottle(1);
        AccessTools.Method(typeof(Missile),"MotorThrust").Invoke(GetComponent<Missile>(),null);
        GetComponent<ReconMotorVisuals>().PrimeIgnition();
        ReleaseHeight=PeakHeight=(float)transform.GlobalPosition().y;
        body.angularVelocity=Vector3.zero;
        // The existing unit exits the opened bay; no second Eyeball is spawned.
        visualRotation=body.rotation;turnVelocity=Vector3.zero;
        carrier=null;
        Plugin.Record("sensor_released",new{sensor=GetComponent<Missile>().persistentID.ToString(),
            originalOwnerAvailable=!!launchingAircraft,hqPreserved=missile.NetworkHQ==launchHQ});
        launchingAircraft = null;
    }
    void RegisterReleasedMissile(Missile missile, Vector3 velocity){
        // Same initialization contract as native Spawner.SpawnMissile, except
        // this object is the capsule already present in the bay, not a new clone.
        missile.NetworkHQ = launchHQ;
        missile.NetworkunitName = missile.definition.unitName;
        missile.NetworkownerID = launchOwnerId;
        missile.SetTarget(null);
        missile.NetworkstartPosition = missile.transform.GlobalPosition();
        missile.NetworkstartOffsetFromOwner = launchingAircraft
            ? missile.transform.position - launchingAircraft.transform.position
            : Vector3.zero;
        missile.NetworkstartingVelocity=velocity;missile.NetworkstartRotation=missile.transform.rotation;
        var spawner=Object.FindObjectOfType<Spawner>();Mirage.ServerObjectManagerExtensions.Spawn(spawner.ServerObjectManager,missile.gameObject,(Mirage.INetworkPlayer)null);
    }
    void FixedUpdate(){if(!Released){FollowCarrier();return;}age+=Time.fixedDeltaTime;
        PeakHeight=Mathf.Max(PeakHeight,(float)transform.GlobalPosition().y);
        if(Time.time>=traceTime){traceTime=Time.time+.1f;CarrierStage.Trace(GetComponent<Missile>(),destination,NativeChute?"parachute":(AllowNativeMotor?"sensor_boost":"sensor_coast"));}
        capsuleCollider.enabled=age>.5f;
        if(age>.5f&&!GetComponent<Missile>().IsTangible())GetComponent<Missile>().SetTangible(true);
        if(!NativeChute){
            var v=body.velocity;float rho=1.225f*Mathf.Exp(-Mathf.Max(0,transform.GlobalPosition().y)/8500f);
            body.AddForce(-.5f*rho*.08f*v.magnitude*v);
            if(age>3.6f&&body.velocity.y<=3&&v.magnitude<160){
                ChuteHeight=(float)transform.GlobalPosition().y;OpeningError=Vector3.ProjectOnPlane((Vector3)(transform.GlobalPosition()-destination),Vector3.up).magnitude;OpeningVerticalSpeed=body.velocity.y;
                // Preserve the exact attitude at deployment; no root or mesh reset.

                NativeChute=Geometry.AttachNativeChute(GetComponent<Missile>());
                Plugin.Record("loft_apex_chute",new{gain=ChuteHeight-ReleaseHeight,PeakHeight,OpeningError,OpeningVerticalSpeed});
            }
        }
        if(age>=3.6f&&!boostStopped){boostStopped=true;foreach(var p in GetComponentsInChildren<ParticleSystem>())p.Stop(true,ParticleSystemStopBehavior.StopEmitting);foreach(var sound in GetComponentsInChildren<AudioSource>())sound.Stop();}
        // Continuous bounded attitude controller, including boost cutoff and chute transition.
        var aim=AllowNativeMotor?heading*Mathf.Cos(65*Mathf.Deg2Rad)+Vector3.up*Mathf.Sin(65*Mathf.Deg2Rad):body.velocity.normalized;
        var targetRotation=NativeChute?Quaternion.identity:(aim.sqrMagnitude>.001f?Quaternion.LookRotation(aim):body.rotation);
        var delta=targetRotation*Quaternion.Inverse(body.rotation);if(delta.w<0)delta=new Quaternion(-delta.x,-delta.y,-delta.z,-delta.w);
        delta.ToAngleAxis(out float error,out Vector3 axis);
        var requested=error>.01f&&axis.sqrMagnitude>.001f?axis.normalized*Mathf.Min(NativeChute?30:45,Mathf.Sqrt(2*60*error)):Vector3.zero;
        turnVelocity=Vector3.MoveTowards(turnVelocity,requested,60*Time.fixedDeltaTime);
        body.angularVelocity=Vector3.zero;
        if(turnVelocity.sqrMagnitude>.0001f)body.MoveRotation(Quaternion.AngleAxis(turnVelocity.magnitude*Time.fixedDeltaTime,turnVelocity.normalized)*body.rotation);
        if(age>240)Object.Destroy(gameObject);
    }
}
[DefaultExecutionOrder(32000)]
public sealed class ReconMotorVisuals : MonoBehaviour {
    internal static bool CarrierVisible,SensorVisible;
    Missile missile;float burningTime;bool captured;GameObject nozzleFlame;
    void Awake(){missile=GetComponent<Missile>();}
    void LateUpdate(){
        var state=GetComponent<SensorDescent>();
        bool powered=(!state||state.AllowNativeMotor)&&(float)AccessTools.Field(typeof(Missile),"engineCurrentThrust").GetValue(missile)>1&&!missile.disabled;
        if(!powered){if(nozzleFlame)nozzleFlame.SetActive(false);return;}
        burningTime+=Time.deltaTime;
        var motor=AccessTools.Field(typeof(Missile),"motor").GetValue(missile);if(motor==null)return;
        var emitters=((ParticleSystem[])AccessTools.Field(motor.GetType(),"particleSystems").GetValue(motor)).Where(p=>p).ToList();
        if(state){if(!nozzleFlame)nozzleFlame=CreateNozzleFlame();nozzleFlame.SetActive(true);nozzleFlame.transform.localScale=new Vector3(1,1,.94f+.06f*Mathf.Sin(Time.time*65));}
        int visibleParticles=0;
        foreach(var ps in emitters){
            if(!ps.gameObject.activeSelf)ps.gameObject.SetActive(true);
            var renderer=ps.GetComponent<ParticleSystemRenderer>();if(renderer){renderer.enabled=true;renderer.forceRenderingOff=false;}
            if(!ps.isPlaying)ps.Play();
            if(renderer&&renderer.enabled&&renderer.gameObject.activeInHierarchy)visibleParticles+=ps.particleCount;
        }
        if(captured||burningTime<.6f||visibleParticles==0)return;
        captured=true;if(state)SensorVisible=true;else CarrierVisible=true;
        Plugin.Record("motor_exhaust_visible",new{unit=state?"Eyeball":Plugin.WeaponName,nativeID=missile.persistentID.ToString(),visibleParticles,nozzleFlame=!!nozzleFlame,activeStage=AccessTools.Field(typeof(Missile),"motorStage").GetValue(missile),emitters=emitters.Select(p=>new{name=p.name,particles=p.particleCount,renderer=p.GetComponent<ParticleSystemRenderer>()?.enabled}).ToArray()});
        if(!string.IsNullOrEmpty(Plugin.Output))Plugin.CaptureView(missile,state?"sensor-ignition.png":"carrier-ignition.png",state?new Vector3(1.4f,.7f,-2.9f):new Vector3(3,1,-5.8f),new Vector3(0,0,-.4f),40,1500,1000);
    }
    internal void PrimeIgnition(){if(!nozzleFlame)nozzleFlame=CreateNozzleFlame();nozzleFlame.SetActive(true);foreach(var ps in GetComponentsInChildren<ParticleSystem>()){var r=ps.GetComponent<ParticleSystemRenderer>();if(r){r.enabled=true;r.forceRenderingOff=false;}}}
    GameObject CreateNozzleFlame(){
        var root=new GameObject("Visible nozzle flame");root.transform.SetParent(GetComponent<SensorDescent>()?GetComponent<SensorDescent>().VisualHousing:transform,false);root.transform.localPosition=new Vector3(0,0,GetComponent<MeshFilter>().sharedMesh.bounds.min.z-.03f);
        for(int layer=0;layer<2;layer++){
            var go=new GameObject(layer==0?"Amber envelope":"White core");go.transform.SetParent(root.transform,false);
            float[] z={0,.06f,.18f,.38f,.6f},r={.028f,.045f,.035f,.018f,.001f};var v=new List<Vector3>();var t=new List<int>();const int n=20;
            for(int j=0;j<z.Length;j++)for(int i=0;i<=n;i++){float a=i*2*Mathf.PI/n;v.Add(new Vector3(Mathf.Cos(a)*r[j]*(layer==0?1:.45f),Mathf.Sin(a)*r[j]*(layer==0?1:.45f),-z[j]*(layer==0?1:.82f)));}
            for(int j=0;j<z.Length-1;j++)for(int i=0;i<n;i++){int a=j*(n+1)+i,b=a+n+1;t.AddRange(new[]{a,b,a+1,a+1,b,b+1});}
            var mesh=new Mesh();mesh.SetVertices(v);mesh.SetTriangles(t,0);mesh.RecalculateNormals();
            var material=new Material(Shader.Find("Universal Render Pipeline/Lit"));material.SetColor("_BaseColor",layer==0?new Color(1,.2f,.01f,.35f):new Color(1,1,.8f,1));material.SetColor("_EmissionColor",layer==0?new Color(3,.5f,.01f):new Color(8,5,2));material.EnableKeyword("_EMISSION");material.SetFloat("_Cull",0);
            if(layer==0){material.SetFloat("_Surface",1);material.SetFloat("_SrcBlend",(float)UnityEngine.Rendering.BlendMode.SrcAlpha);material.SetFloat("_DstBlend",(float)UnityEngine.Rendering.BlendMode.One);material.SetFloat("_ZWrite",0);material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");material.renderQueue=3000;}
            go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=material;
        }
        return root;
    }
}
[HarmonyPatch(typeof(Missile),"ServerFixedUpdate")]
static class GuidanceScope {static bool Prefix(Missile __instance)=>!__instance.GetComponent<SensorDescent>();}
[HarmonyPatch(typeof(ARMSeeker),"Seek")]
static class ReconCarrierAimScope {
    static readonly FieldInfo MissileField=AccessTools.Field(typeof(MissileSeeker),"missile");
    static readonly FieldInfo Fins=AccessTools.Field(typeof(ARMSeeker),"finsDeployed");
    static readonly FieldInfo FinDelay=AccessTools.Field(typeof(ARMSeeker),"finDelay");
    static readonly FieldInfo TangibleDelay=AccessTools.Field(typeof(ARMSeeker),"tangibleDelay");
    static readonly FieldInfo Guidance=AccessTools.Field(typeof(ARMSeeker),"guidance");
    static readonly FieldInfo GuidanceDelay=AccessTools.Field(typeof(ARMSeeker),"guidanceDelay");
    static readonly FieldInfo Radar=AccessTools.Field(typeof(ARMSeeker),"targetedRadar");
    static readonly FieldInfo Proxy=AccessTools.Field(typeof(Missile),"proxyFuse");
    // Keep the native launch delays, fins, tangibility, steering and aerodynamics.
    // A coordinate carrier must not run radar acquisition or retain a radar fuse.
    static bool Prefix(ARMSeeker __instance){
        var missile=(Missile)MissileField.GetValue(__instance);
        var stage=missile?missile.GetComponent<CarrierStage>():null;
        if(!stage)return true;
        if(!missile.LocalSim)return false;
        float age=missile.timeSinceSpawn;
        if(!(bool)Fins.GetValue(__instance)&&age>(float)FinDelay.GetValue(__instance)){
            Fins.SetValue(__instance,true);missile.DeployFins();
        }
        if(!missile.IsTangible()&&age>(float)TangibleDelay.GetValue(__instance))missile.SetTangible(true);
        if(!(bool)Guidance.GetValue(__instance)&&age>(float)GuidanceDelay.GetValue(__instance))Guidance.SetValue(__instance,true);
        Radar.SetValue(__instance,null);Proxy.SetValue(missile,null);missile.SetTarget(null);
        if((bool)Guidance.GetValue(__instance))missile.SetAimpoint(stage.PayloadReleased
            ?CoordinateStrikeController.SteeringPoint(missile,stage.Destination):stage.GuidancePoint,Vector3.zero);
        return false;
    }
}
[HarmonyPatch(typeof(ARMSeeker),"SlowChecks")]
static class CoordinateLifetimeScope {static bool Prefix(ARMSeeker __instance)=>!__instance.GetComponent<CarrierStage>();}
public sealed class CoordinateStrikeController : MonoBehaviour {
    internal static bool StrikeTriggered;internal static float StrikeError=float.PositiveInfinity,NativeYield;
    Missile missile;CarrierStage stage;bool began;float age,traceTime;
    void Awake(){missile=GetComponent<Missile>();stage=GetComponent<CarrierStage>();}
    internal static GlobalPosition SteeringPoint(Missile missile,GlobalPosition destination){
        var point=TerrainAvoidance.AdjustAimpoint(missile,destination,true);
        var relative=(Vector3)(point-missile.transform.GlobalPosition());
        if(relative.sqrMagnitude<1||missile.rb.velocity.sqrMagnitude<400)return point;
        // Lead the nose ahead of the desired flight-path turn. Direct pursuit
        // points the body at the coordinate while its velocity still climbs;
        // native aerodynamic lift then fights the normal-acceleration correction.
        var line=relative.normalized;
        var lead=line+Vector3.ClampMagnitude(line-missile.rb.velocity.normalized,.8f)*.4f;
        return missile.transform.GlobalPosition()+lead.normalized*Mathf.Max(1000,relative.magnitude);
    }
    void FixedUpdate(){
        if(!stage.PayloadReleased||missile.disabled)return;
        age+=Time.fixedDeltaTime;
        if(!began){
            began=true;
            Plugin.Record("coordinate_strike_started",new{name=missile.unitName,definition=missile.definition.unitName,
                weaponInfo=missile.GetWeaponInfo().weaponName,point=stage.Destination.ToString(),guidance="Fixed coordinate snapshot with flight-path lead"});
        }
        float error=((Vector3)(transform.GlobalPosition()-stage.Destination)).magnitude;
        float horizontalDist=Vector3.ProjectOnPlane((Vector3)(stage.Destination-transform.GlobalPosition()),Vector3.up).magnitude;
        var steerTarget=TerrainAvoidance.AdjustAimpoint(missile,stage.Destination,true);
        var relative=(Vector3)(steerTarget-transform.GlobalPosition());var velocity=missile.rb.velocity;
        if(error>30&&velocity.magnitude>20){
            // Coordinate-only proportional navigation. This bounded normal
            // acceleration turns the flight path rather than merely pointing
            // the visual nose at a steep ground waypoint and stalling it.
            var losRate=Vector3.Cross(relative,-velocity)/Mathf.Max(1,relative.sqrMagnitude);
            float closing=Mathf.Max(0,Vector3.Dot(velocity,relative.normalized));
            var command=4*closing*Vector3.Cross(losRate,velocity.normalized)-Vector3.ProjectOnPlane(Physics.gravity,velocity.normalized);
            command+=TerrainAvoidance.EmergencyAcceleration(missile,true,stage.Destination);
            missile.rb.AddForce(Vector3.ClampMagnitude(command,18*9.81f),ForceMode.Acceleration);
            // Do not keep accelerating through the tight turn after sensor loft.
            // Use native throttle; never overwrite velocity or teleport the body.
            missile.SetThrottle(Vector3.Angle(velocity,relative)<8&&velocity.magnitude<450&&error>1500?1:0);
        }
        if(Time.time>=traceTime&&!string.IsNullOrEmpty(Plugin.Output)){traceTime=Time.time+.1f;var delta=(Vector3)(transform.GlobalPosition()-stage.Destination);File.AppendAllText(Path.Combine(Plugin.Output,"strike-trajectory.jsonl"),JsonConvert.SerializeObject(new{time=Time.time,error,x=delta.x,y=delta.y,z=delta.z,speed=missile.speed})+"\n");}
        if(age>90){Plugin.Record("coordinate_strike_timeout",new{error});missile.Detonate(missile.rb.velocity,false,false);return;}
        if(error>30)return;
        StrikeTriggered=true;StrikeError=error;NativeYield=(float)AccessTools.Field(typeof(Missile),"blastYield").GetValue(missile);
        if(!missile.IsArmed())missile.Arm();
        Plugin.Record("coordinate_strike_reached",new{error,nativeYield=NativeYield,armed=missile.IsArmed()});
        missile.Detonate(missile.rb.velocity,false,false);
    }
}
static class TerrainAvoidance {
    const float CruiseClearance = 180f;
    const float TerminalClearance = 90f;
    const float CruiseEmergencyFloor = 120f;
    const float TerminalEmergencyFloor = 70f;
    static readonly float[] CruiseSamples = { 0f, 350f, 800f, 1400f, 2200f, 3200f };
    static readonly float[] TerminalSamples = { 0f, 250f, 600f, 1100f };

    static float TerminalWeight(float remaining, float speed) {
        float approachRange=Mathf.Clamp(speed*speed/(18*9.81f)*2,700,6000);
        return Mathf.SmoothStep(0,1,Mathf.Clamp01(remaining/approachRange));
    }

    internal static float SampleSurfaceY(Vector3 worldPos) {
        float seaY = Datum.LocalSeaY;
        var top = new Vector3(worldPos.x, seaY + 8000f, worldPos.z);
        var bottom = new Vector3(worldPos.x, seaY - 500f, worldPos.z);
        if (Physics.Linecast(top, bottom, out var hit, PhysicsLayers.StaticsMask))
            return Mathf.Max(seaY, hit.point.y);
        return seaY;
    }

    internal static GlobalPosition AdjustAimpoint(Missile carrier, GlobalPosition desiredAim, bool terminalPhase) {
        if (!carrier) return desiredAim;
        var currentGlobal = carrier.transform.GlobalPosition();
        var toDesired = (Vector3)(desiredAim - currentGlobal);
        var horizontal = Vector3.ProjectOnPlane(toDesired, Vector3.up);
        float horizontalDist = horizontal.magnitude;
        if (horizontalDist < 1f)
            return desiredAim;

        var heading = horizontal / horizontalDist;
        var pos = carrier.transform.position;
        float clearance = terminalPhase ? TerminalClearance : CruiseClearance;
        float maxSampleDist = terminalPhase ? Mathf.Max(0f, horizontalDist - 150f) : horizontalDist;
        float speed = carrier.rb ? Mathf.Max(100f, carrier.rb.velocity.magnitude) : 300f;
        float dynamicLimit = Mathf.Min(maxSampleDist, Mathf.Max(1800f, speed * 6f));
        var samples = terminalPhase ? TerminalSamples : CruiseSamples;

        float directSlope = toDesired.y / Mathf.Max(100f, horizontalDist);
        float maxRequiredSlope = directSlope;

        for (int i = 0; i < samples.Length; i++) {
            float d = samples[i];
            if (d > dynamicLimit) break;
            float surfaceY = SampleSurfaceY(pos + heading * d);
            float weight=terminalPhase?TerminalWeight(Mathf.Max(0,horizontalDist-d),speed):1;
            float requiredY = surfaceY + clearance*weight;
            float slope = d < 1f
                ? (pos.y < requiredY ? Mathf.Max(0.25f, (requiredY - pos.y) / 300f) : float.NegativeInfinity)
                : (requiredY - pos.y) / d;
            if (slope > maxRequiredSlope) maxRequiredSlope = slope;
        }

        // Direct forward ray safety net for steep cliffs or tall static structures.
        float fwdRange = Mathf.Min(1800f, dynamicLimit);
        if (fwdRange > 100f) {
            var fwdDir = carrier.rb && carrier.rb.velocity.sqrMagnitude > 400f
                ? carrier.rb.velocity.normalized
                : carrier.transform.forward;
            if (Physics.Linecast(pos - Vector3.up * 20f, pos + fwdDir * fwdRange, out var fwdHit, PhysicsLayers.StaticsMask)) {
                float hitDist = Mathf.Max(100f, fwdHit.distance);
                float weight=terminalPhase?TerminalWeight(Mathf.Max(0,horizontalDist-hitDist),speed):1;
                float fwdSlope = (fwdHit.point.y + (clearance+60f)*weight - pos.y) / hitDist;
                if (fwdSlope > maxRequiredSlope) maxRequiredSlope = fwdSlope;
            }
        }

        if (maxRequiredSlope <= directSlope + 0.005f) return desiredAim;

        float climbSlope = Mathf.Clamp(maxRequiredSlope, -0.45f, 1.0f);
        float lookDist = Mathf.Min(2000f, horizontalDist);
        return currentGlobal + heading * lookDist + Vector3.up * (climbSlope * lookDist);
    }

    internal static void ApplyEmergencyPullUp(Missile carrier, bool terminalPhase) {
        if(!carrier||!carrier.rb)return;
        carrier.rb.AddForce(EmergencyAcceleration(carrier,terminalPhase,carrier.transform.GlobalPosition()),ForceMode.Acceleration);
    }

    internal static Vector3 EmergencyAcceleration(Missile carrier, bool terminalPhase, GlobalPosition destination) {
        if (!carrier || !carrier.rb || carrier.rb.isKinematic) return Vector3.zero;
        var velocity = carrier.rb.velocity;
        float speed = velocity.magnitude;
        if (speed < 40f) return Vector3.zero;

        var pos = carrier.transform.position;
        float floor = terminalPhase ? TerminalEmergencyFloor : CruiseEmergencyFloor;
        float remaining=Vector3.ProjectOnPlane((Vector3)(destination-carrier.transform.GlobalPosition()),Vector3.up).magnitude;
        if(terminalPhase)floor*=TerminalWeight(remaining,speed);
        float localSurfaceY = SampleSurfaceY(pos);
        float agl = pos.y - localSurfaceY;
        float reqVy = float.NegativeInfinity;

        if (agl < floor)
            reqVy = Mathf.Max(reqVy, (floor - agl) * 1.2f + 15f);

        var horizVel = Vector3.ProjectOnPlane(velocity, Vector3.up);
        float horizSpeed = horizVel.magnitude;
        if (horizSpeed > 30f) {
            var horizDir = horizVel / horizSpeed;
            foreach (float lookTime in new[] { 1.5f, 3.0f }) {
                if(terminalPhase&&horizSpeed*lookTime>=remaining)continue;
                float aheadSurfaceY = SampleSurfaceY(pos + horizDir * (horizSpeed * lookTime));
                float predictedY = pos.y + velocity.y * lookTime;
                if (predictedY < aheadSurfaceY + floor)
                    reqVy = Mathf.Max(reqVy, (aheadSurfaceY + floor - pos.y) / lookTime + 10f);
            }
        }

        if (velocity.y < reqVy) {
            var upNormal = Vector3.ProjectOnPlane(Vector3.up, velocity.normalized);
            if (upNormal.sqrMagnitude < 0.01f) upNormal = Vector3.up;
            else upNormal.Normalize();
            float pullG = Mathf.Clamp((reqVy - velocity.y) * 2.5f, 0f, 14f * 9.81f);
            return upNormal * pullG;
        }
        return Vector3.zero;
    }
}
[HarmonyPatch(typeof(OpticalSeeker),"SlowChecks")]
static class ReconOpticalLifetimeScope {
    // The marked object is a persistent reconnaissance capsule, not a missile
    // pursuing an aimpoint. Keep native damage; replace attack-missile expiry
    // with SensorDescent's finite lifetime. Ordinary Eyeballs retain SlowChecks.
    static bool Prefix(OpticalSeeker __instance){if(__instance.GetComponent<SensorDescent>())return false;return true;}
}
[HarmonyPatch(typeof(Missile),"Detonate")]
static class ReconDetonationWitness {static void Prefix(Missile __instance){if(__instance.GetComponent<SensorDescent>()||__instance.GetComponent<CarrierStage>())Plugin.Record("marked_native_detonation",new{unit=__instance.unitName,stack=Environment.StackTrace,position=__instance.transform.GlobalPosition().ToString()});}}
[HarmonyPatch(typeof(Missile),"DelayedDestroy")]
static class ReconLifetimeWitness {static void Prefix(Missile __instance,float __0){if(__instance.GetComponent<SensorDescent>())Plugin.Record("sensor_destroy_scheduled",new{delay=__0,stack=Environment.StackTrace});}}
static class LoftPrediction {
    // Local prediction for this native Eyeball motor (4000 N, 3.5 s, 20 kg fuel).
    // Used to anticipate the opening distance; it never moves either rigidbody.
    internal static float ApexRange(Vector3 initial,float altitude){
        float horizontal=Vector3.ProjectOnPlane(initial,Vector3.up).magnitude;
        var v=new Vector2(horizontal,initial.y+20);var p=Vector2.zero;const float dt=.05f;
        for(float t=0;t<45;t+=dt){
            bool burning=t<3.5f;float mass=50-20*Mathf.Clamp01(t/3.5f);
            float rho=1.225f*Mathf.Exp(-Mathf.Max(0,altitude+p.y)/8500f);
            var force=-.5f*rho*.08f*v.magnitude*v;
            if(burning)force+=new Vector2(Mathf.Cos(65*Mathf.Deg2Rad),Mathf.Sin(65*Mathf.Deg2Rad))*4000;
            v+=(force/mass+Vector2.down*9.81f)*dt;p+=v*dt;
            if(t>4&&v.y<=3)return p.x;
        }
        return p.x;
    }
}
[HarmonyPatch(typeof(Missile),"FixedUpdate")]
static class MotorScope {static bool Prefix(Missile __instance){var state=__instance.GetComponent<SensorDescent>();if(!state||state.AllowNativeMotor)return true;__instance.speed=__instance.rb.velocity.magnitude;return false;}}
[HarmonyPatch(typeof(TargetDetector),"TargetSearch")]
static class StowedSensorScope {static bool Prefix(TargetDetector __instance){var unit=__instance.GetAttachedUnit();var state=unit?unit.GetComponent<SensorDescent>():null;return !state||state.Released;}}
[HarmonyPatch(typeof(TargetDetector),"DetectTarget")]
static class Witness {
    internal static readonly HashSet<string> Seen=new HashSet<string>();
    static void Postfix(TargetDetector __instance,Unit __0){var u=__instance.GetAttachedUnit();if(!u||!u.GetComponent<SensorDescent>())return;
        Seen.Add(__0.persistentID.ToString());Plugin.Record("native_detection",new{sensor=u.persistentID.ToString(),target=__0.persistentID.ToString(),trackingExists=u.NetworkHQ.GetTrackingData(__0.persistentID)!=null});}
}
static class Geometry {
    internal static bool LastBayFits;
    internal static float LastReleaseClearance;
    internal static int FinCount;
    internal static bool FairingTextured;
    struct SurfaceTriangle{internal Vector3 a,b,c;internal Vector2 ua,ub,uc;}
    static List<SurfaceTriangle> donorSurface;
    static float donorNoseLength;
    static readonly Dictionary<Mesh, Mesh> clippedRearCache = new Dictionary<Mesh, Mesh>();
    static readonly Dictionary<Mesh, (List<SurfaceTriangle> surface, float noseLength)> donorSurfaceCache = new Dictionary<Mesh, (List<SurfaceTriangle>, float)>();
    static readonly Dictionary<Material, Material> exteriorMaterialCache = new Dictionary<Material, Material>();
    static readonly Dictionary<(Mesh source, Vector3 size), (Mesh left, Mesh right, float clearance)> shellMeshCache = new Dictionary<(Mesh, Vector3), (Mesh, Mesh, float)>();
    static Material cachedInterior, cachedMetal, cachedGasket, cachedPack;
    static Material Mat(string name,Color color){
        var shader=Shader.Find("Universal Render Pipeline/Lit")??Shader.Find("Standard");
        Material m;
        if(shader)m=new Material(shader);
        else {
            var template=Resources.FindObjectsOfTypeAll<Material>().Where(x=>x&&x.shader&&!x.shader.name.StartsWith("Hidden")&&(x.HasProperty("_BaseColor")||x.HasProperty("_Color"))).OrderByDescending(x=>x.shader.name.Contains("Lit")).First();
            m=new Material(template);
        }
        m.name=name;if(m.HasProperty("_BaseMap"))m.SetTexture("_BaseMap",Texture2D.whiteTexture);if(m.HasProperty("_MainTex"))m.SetTexture("_MainTex",Texture2D.whiteTexture);
        if(m.HasProperty("_BaseColor"))m.SetColor("_BaseColor",color);if(m.HasProperty("_Color"))m.SetColor("_Color",color);
        foreach(var key in new[]{"_BumpMap","_NormalMap","_MaskMap","_MetallicGlossMap","_EmissionMap"})if(m.HasProperty(key))m.SetTexture(key,null);
        foreach(var key in new[]{"_Metallic","_Smoothness","_Glossiness"})if(m.HasProperty(key))m.SetFloat(key,0);
        if(m.HasProperty("_Cull"))m.SetFloat("_Cull",0);
        return m;
    }
    internal static Transform BuildHousing(Transform parent){
        var nativeMesh=parent.GetComponent<MeshFilter>().sharedMesh;
        var nativeMaterials=parent.GetComponent<MeshRenderer>().sharedMaterials;
        if(!nativeMesh||nativeMaterials.Length==0)throw new Exception("Native Eyeball housing unavailable.");
        var housing=new GameObject("NativeEyeballHousing").transform;housing.SetParent(parent,false);
        // Rotate only the reused visual: nose down beneath the parachute. Native
        // detector transforms, faction identity and sensor scan behavior stay intact.
        housing.localRotation=Quaternion.identity;
        housing.gameObject.AddComponent<MeshFilter>().sharedMesh=nativeMesh;
        housing.gameObject.AddComponent<MeshRenderer>().sharedMaterials=nativeMaterials;
        float attachmentHeight=Mathf.Max(.2f,-nativeMesh.bounds.min.z);
        Plugin.Record("native_housing",new{mesh=nativeMesh.name,vertices=nativeMesh.vertexCount,materials=nativeMaterials.Select(m=>m?m.name:null).ToArray(),attachmentHeight});
        return housing;
    }
    internal static Parachute AttachNativeChute(Missile sensor){
        var donor=GameAssets.i.pilotDismounted.GetComponentInChildren<Parachute>(true);
        if(!donor)throw new Exception("Native pilot parachute donor unavailable.");
        var g=Object.Instantiate(donor.gameObject,sensor.transform,false);g.name="ReconNativeParachute";
        var chute=g.GetComponent<Parachute>();chute.enabled=false;
        g.transform.localPosition=new Vector3(0,-sensor.GetComponent<MeshFilter>().sharedMesh.bounds.min.z,0);g.transform.localRotation=Quaternion.identity;
        chute.SetAttachedUnit(sensor);
        AccessTools.Field(typeof(Parachute),"attachedUnitPart").SetValue(chute,null);
        AccessTools.Field(typeof(Parachute),"maxRadius").SetValue(chute,.65f);
        AccessTools.Field(typeof(Parachute),"lineSlackLength").SetValue(chute,5.5f);
        AccessTools.Field(typeof(Parachute),"maxDrag").SetValue(chute,60f);
        var canopy=(GameObject)AccessTools.Field(typeof(Parachute),"canopy").GetValue(chute);
        var lines=(GameObject)AccessTools.Field(typeof(Parachute),"lines").GetValue(chute);
        Plugin.Record("native_parachute",new{donor="GameAssets.pilotDismounted",canopyMesh=canopy.GetComponent<MeshFilter>()?.sharedMesh?.name,linesMesh=lines.GetComponent<MeshFilter>()?.sharedMesh?.name,controller="Native Parachute",speedAtDeployment=sensor.rb.velocity.magnitude});
        chute.enabled=true;chute.DeployChute();return chute;
    }
    struct Vertex {
        internal Vector3 p,n;internal Vector2 uv;
        internal static Vertex Mix(Vertex a,Vertex b,float t)=>new Vertex{p=Vector3.Lerp(a.p,b.p,t),n=Vector3.Lerp(a.n,b.n,t).normalized,uv=Vector2.Lerp(a.uv,b.uv,t)};
    }
    static byte[] ReadBuffer(GraphicsBuffer buffer){using(buffer){var read=UnityEngine.Rendering.AsyncGPUReadback.Request(buffer);read.WaitForCompletion();if(read.hasError)throw new Exception("Native geometry GPU readback failed.");return read.GetData<byte>().ToArray();}}
    static float Half(ushort h){int sign=(h&32768)==0?1:-1,exponent=(h>>10)&31,mantissa=h&1023;if(exponent==0)return sign*Mathf.Pow(2,-14)*(mantissa/1024f);if(exponent==31)return mantissa==0?sign*float.PositiveInfinity:float.NaN;return sign*Mathf.Pow(2,exponent-15)*(1+mantissa/1024f);}
    static float ReadAttribute(byte[] data,int offset,UnityEngine.Rendering.VertexAttributeFormat format){switch(format){
        case UnityEngine.Rendering.VertexAttributeFormat.Float32:return BitConverter.ToSingle(data,offset);
        case UnityEngine.Rendering.VertexAttributeFormat.Float16:return Half(BitConverter.ToUInt16(data,offset));
        case UnityEngine.Rendering.VertexAttributeFormat.UNorm8:return data[offset]/255f;
        case UnityEngine.Rendering.VertexAttributeFormat.SNorm8:return Mathf.Max(-1,(sbyte)data[offset]/127f);
        case UnityEngine.Rendering.VertexAttributeFormat.UNorm16:return BitConverter.ToUInt16(data,offset)/65535f;
        case UnityEngine.Rendering.VertexAttributeFormat.SNorm16:return Mathf.Max(-1,BitConverter.ToInt16(data,offset)/32767f);
        default:throw new Exception("Unsupported native vertex format: "+format);
    }}
    static Vector4[] ReadAttribute(Mesh source,UnityEngine.Rendering.VertexAttribute attribute,Dictionary<int,byte[]> streams){
        var result=new Vector4[source.vertexCount];if(!source.HasVertexAttribute(attribute))return result;
        int stream=source.GetVertexAttributeStream(attribute),stride=source.GetVertexBufferStride(stream),offset=source.GetVertexAttributeOffset(attribute),dimension=source.GetVertexAttributeDimension(attribute);
        var format=source.GetVertexAttributeFormat(attribute);int size=format==UnityEngine.Rendering.VertexAttributeFormat.Float32?4:(format==UnityEngine.Rendering.VertexAttributeFormat.Float16||format==UnityEngine.Rendering.VertexAttributeFormat.UNorm16||format==UnityEngine.Rendering.VertexAttributeFormat.SNorm16?2:1);
        if(!streams.TryGetValue(stream,out var bytes)){bytes=ReadBuffer(source.GetVertexBuffer(stream));streams.Add(stream,bytes);}
        for(int i=0;i<result.Length;i++){var value=Vector4.zero;for(int j=0;j<dimension;j++)value[j]=ReadAttribute(bytes,i*stride+offset+j*size,format);result[i]=value;}return result;
    }
    static Mesh ReadNativeMesh(Mesh source){
        if(source.isReadable)return source;
        var streams=new Dictionary<int,byte[]>();var p=ReadAttribute(source,UnityEngine.Rendering.VertexAttribute.Position,streams);var n=ReadAttribute(source,UnityEngine.Rendering.VertexAttribute.Normal,streams);var uv=ReadAttribute(source,UnityEngine.Rendering.VertexAttribute.TexCoord0,streams);
        var indices=ReadBuffer(source.GetIndexBuffer());bool wide=source.indexFormat==UnityEngine.Rendering.IndexFormat.UInt32;
        var mesh=new Mesh();mesh.indexFormat=UnityEngine.Rendering.IndexFormat.UInt32;mesh.name="Runtime readable "+source.name;
        mesh.vertices=p.Select(x=>new Vector3(x.x,x.y,x.z)).ToArray();mesh.normals=n.Select(x=>new Vector3(x.x,x.y,x.z)).ToArray();mesh.uv=uv.Select(x=>new Vector2(x.x,x.y)).ToArray();mesh.subMeshCount=source.subMeshCount;
        for(int sub=0;sub<source.subMeshCount;sub++){var description=source.GetSubMesh(sub);var t=new int[description.indexCount];for(int i=0;i<t.Length;i++)t[i]=(wide?BitConverter.ToInt32(indices,(description.indexStart+i)*4):BitConverter.ToUInt16(indices,(description.indexStart+i)*2))+description.baseVertex;mesh.SetTriangles(t,sub);}
        return mesh;
    }
    internal static void ApplyMountedBayVisual(MountedMissile weapon, Bounds payload){
        var filter=weapon.GetComponent<MeshFilter>()??weapon.GetComponentInChildren<MeshFilter>(true);
        var renderer=filter?filter.GetComponent<MeshRenderer>():null;
        if(!filter||!filter.sharedMesh||!renderer||renderer.sharedMaterials==null||renderer.sharedMaterials.Length==0)return;
        if(filter.sharedMesh.name!=null&&filter.sharedMesh.name.StartsWith("Recon carrier rear",StringComparison.Ordinal))return;
        BuildBay(filter.transform,payload,out _);
    }
    // Clip the stock forward surface away instead of burying another object in
    // its unchanged nose. Retain native rear geometry/materials and add a bay.
    static Mesh CutCarrierNose(Transform parent){
        var filter=parent.GetComponent<MeshFilter>();var source=filter.sharedMesh;
        if(clippedRearCache.TryGetValue(source,out var cachedRear)){
            var cachedSurface=donorSurfaceCache[source];
            donorSurface=cachedSurface.surface;donorNoseLength=cachedSurface.noseLength;
            filter.sharedMesh=cachedRear;
            return source;
        }
        Plugin.Record("carrier_mesh",new{source.name,source.isReadable,bounds=source.bounds.ToString()});
        var readable=ReadNativeMesh(source);
        var vertices=readable.vertices;var normals=readable.normals;var uv=readable.uv;
        donorSurface=new List<SurfaceTriangle>();donorNoseLength=readable.bounds.max.z;
        foreach(var sub in Enumerable.Range(0,readable.subMeshCount)){
            var indices=readable.GetTriangles(sub);
            for(int i=0;i<indices.Length;i+=3){int a=indices[i],b=indices[i+1],c=indices[i+2];
                if(new[]{a,b,c}.All(k=>vertices[k].z<0)||new[]{a,b,c}.Any(k=>new Vector2(vertices[k].x,vertices[k].y).magnitude>.18f))continue;
                donorSurface.Add(new SurfaceTriangle{a=vertices[a],b=vertices[b],c=vertices[c],ua=uv[a],ub=uv[b],uc=uv[c]});
            }
        }
        if(donorSurface.Count==0)throw new Exception("Native carrier texture projection surface unavailable.");
        donorSurfaceCache[source]=(donorSurface,donorNoseLength);
        var v=new List<Vector3>();var n=new List<Vector3>();var u=new List<Vector2>();var submeshes=new List<int[]>();
        for(int sub=0;sub<readable.subMeshCount;sub++){
            var indices=new List<int>();var input=readable.GetTriangles(sub);
            for(int t=0;t<input.Length;t+=3){
                var poly=new List<Vertex>();
                for(int i=0;i<3;i++){int k=input[t+i];poly.Add(new Vertex{p=vertices[k],n=normals.Length>k?normals[k]:Vector3.up,uv=uv.Length>k?uv[k]:Vector2.zero});}
                var clipped=new List<Vertex>();
                for(int i=0;i<poly.Count;i++){var a=poly[i];var b=poly[(i+1)%poly.Count];bool inside=a.p.z<=0,next=b.p.z<=0;
                    if(inside)clipped.Add(a);if(inside!=next)clipped.Add(Vertex.Mix(a,b,-a.p.z/(b.p.z-a.p.z)));}
                for(int i=1;i+1<clipped.Count;i++)foreach(var x in new[]{clipped[0],clipped[i],clipped[i+1]}){indices.Add(v.Count);v.Add(x.p);n.Add(x.n);u.Add(x.uv);}
            }
            submeshes.Add(indices.ToArray());
        }
        var mesh=new Mesh();mesh.name="Recon carrier rear - clipped native ARAD";mesh.indexFormat=UnityEngine.Rendering.IndexFormat.UInt32;mesh.SetVertices(v);mesh.SetNormals(n);mesh.SetUVs(0,u);mesh.subMeshCount=submeshes.Count;
        for(int i=0;i<submeshes.Count;i++)mesh.SetTriangles(submeshes[i],i);mesh.RecalculateBounds();
        clippedRearCache[source]=mesh;
        filter.sharedMesh=mesh;
        return source;
    }
    internal static Transform[] BuildBay(Transform parent,Bounds payload,out GameObject pack){
        if (Plugin.PathfinderDefinition) {
            var template = Plugin.PathfinderDefinition.unitPrefab.transform;
            if (!parent.Find("Recon left shell")) {
                parent.GetComponent<MeshFilter>().sharedMesh = template.GetComponent<MeshFilter>().sharedMesh;
                parent.GetComponent<MeshRenderer>().sharedMaterials = template.GetComponent<MeshRenderer>().sharedMaterials;
                string[] names = { "Recon left shell", "Recon right shell", "Aft bay sealing collar",
                    "Payload bay rear bulkhead", "Rear alignment socket", "Fixed hinge lug", "Hinge pin",
                    "Pin retaining cap", "Packed native parachute container" };
                foreach (Transform child in template)
                    if (names.Contains(child.name)) Object.Instantiate(child.gameObject, parent, false).name = child.name;
            }
            pack = parent.Find("Packed native parachute container").gameObject;
            var left = parent.Find("Recon left shell");
            var right = parent.Find("Recon right shell");
            LastBayFits = Plugin.AuthoredBayFits;
            LastReleaseClearance = Plugin.AuthoredClearance;
            FinCount = 0;
            FairingTextured = true;
            return new[] { left, right };
        }
        var sourceMesh=CutCarrierNose(parent);
        float ax=Mathf.Max(Mathf.Abs(payload.min.x),Mathf.Abs(payload.max.x));float ay=Mathf.Max(Mathf.Abs(payload.min.y),Mathf.Abs(payload.max.y));
        float r=Mathf.Sqrt(ax*ax+ay*ay)+.03f;
        float flatEnd=payload.size.z+.22f,tip=flatEnd+.6f;
        var baseMat=parent.GetComponent<MeshRenderer>().sharedMaterials[0];
        if(!exteriorMaterialCache.TryGetValue(baseMat,out var material)){
            material=new Material(baseMat);material.name="Recon bay native ARAD textured exterior";
            exteriorMaterialCache[baseMat]=material;
            Plugin.Record("fairing_texture",new{material=material.name,shader=material.shader.name,projectionTriangles=donorSurface.Count,textures=material.GetTexturePropertyNames().Select(p=>new{property=p,texture=material.GetTexture(p)?material.GetTexture(p).name:null}).ToArray()});
        }
        FairingTextured=material.GetTexturePropertyNames().Any(p=>material.GetTexture(p));
        if(!cachedInterior)cachedInterior=Mat("Recon bay interior",new Color(.055f,.065f,.075f));
        if(!cachedMetal)cachedMetal=Mat("Recon hinge steel",new Color(.22f,.24f,.26f));
        if(!cachedGasket)cachedGasket=Mat("Recon seals",new Color(.018f,.022f,.025f));
        if(!cachedPack)cachedPack=Mat("Parachute pack",new Color(.22f,.27f,.18f));
        var interior=cachedInterior;var metal=cachedMetal;var gasket=cachedGasket;
        Ring(parent,"Aft bay sealing collar",-.035f,.025f,.153f,.14f,metal);
        Solid(parent,"Payload bay rear bulkhead",PrimitiveType.Cylinder,new Vector3(0,0,.025f),new Vector3(.28f,.003f,.28f),Quaternion.Euler(90,0,0),interior);
        Solid(parent,"Rear alignment socket",PrimitiveType.Cylinder,new Vector3(0,0,.047f),new Vector3(.08f,.018f,.08f),Quaternion.Euler(90,0,0),metal);
        bool hasCachedShells=shellMeshCache.TryGetValue((sourceMesh,payload.size),out var cachedShells);
        LastReleaseClearance=hasCachedShells?cachedShells.clearance:float.PositiveInfinity;
        FinCount=0;
        var doors=new Transform[2];
        Mesh leftShell=hasCachedShells?cachedShells.left:null,rightShell=hasCachedShells?cachedShells.right:null;
        for(int half=0;half<2;half++){
            float sign=half==0?-1:1;var pivot=new Vector3(sign*.185f,0,.025f);
            var g=new GameObject(half==0?"Recon left shell":"Recon right shell");g.transform.SetParent(parent,false);g.transform.localPosition=pivot;doors[half]=g.transform;
            Mesh m=half==0?leftShell:rightShell;
            if(!m){
                var verts=new List<Vector3>();var normals=new List<Vector3>();var uv=new List<Vector2>();var outside=new List<int>();var inside=new List<int>();int count=48,rings=48;
                // Inner and outer surfaces, with non-zero shell thickness.
                for(int wall=0;wall<2;wall++)for(int j=0;j<=rings;j++)for(int i=0;i<=count;i++){
                    float z=tip*j/rings;
                    // A narrow real joint gap and a smooth ogive replace the coarse cone.
                    float a=(half==0?Mathf.PI*.5f:-Mathf.PI*.5f)+.004f+i*(Mathf.PI-.008f)/count;
                    float rad=Mathf.Max(.001f,FairingRadius(z,r,flatEnd,tip)-wall*.008f);
                    verts.Add(new Vector3(Mathf.Cos(a)*rad,Mathf.Sin(a)*rad,z)-pivot);
                    float slope=(FairingRadius(Mathf.Min(tip,z+.001f),r,flatEnd,tip)-FairingRadius(Mathf.Max(0,z-.001f),r,flatEnd,tip))/.002f;
                    normals.Add(new Vector3(Mathf.Cos(a),Mathf.Sin(a),-slope).normalized*(wall==0?1:-1));
                    uv.Add(ProjectNativeUV(a,z/tip));
                }
                int stride=count+1,wallSize=(rings+1)*stride;
                foreach(var point in verts){var opened=pivot+Quaternion.Euler(0,sign*85,0)*point;LastReleaseClearance=Mathf.Min(LastReleaseClearance,sign*opened.x-ax);}
                for(int wall=0;wall<2;wall++)for(int j=0;j<rings;j++)for(int i=0;i<count;i++){
                    int a=wall*wallSize+j*stride+i,b=a+stride;
                    if(wall==0)outside.AddRange(new[]{a,a+1,b,a+1,b+1,b});else inside.AddRange(new[]{a,b,a+1,a+1,b,b+1});}
                // Close all cut edges through the shell thickness, including the nose.
                for(int j=0;j<rings;j++)foreach(int edge in new[]{0,count}){int a=j*stride+edge,b=a+stride;inside.AddRange(new[]{a,b,a+wallSize,b,b+wallSize,a+wallSize});}
                foreach(int end in new[]{0,rings})for(int i=0;i<count;i++){int a=end*stride+i;inside.AddRange(new[]{a,a+wallSize,a+1,a+1,a+wallSize,a+1+wallSize});}
                m=new Mesh();m.name=g.name;m.SetVertices(verts);m.SetNormals(normals);m.SetUVs(0,uv);m.subMeshCount=2;m.SetTriangles(outside,0);m.SetTriangles(inside,1);m.RecalculateTangents();m.RecalculateBounds();
                if(half==0)leftShell=m;else rightShell=m;
            }
            g.AddComponent<MeshFilter>().sharedMesh=m;g.AddComponent<MeshRenderer>().sharedMaterials=new[]{material,interior};
            // Each shell rotates about its real side-mounted pin, not the missile axis.
            Solid(parent,"Fixed hinge lug",PrimitiveType.Cube,pivot+new Vector3(-sign*.02f,.052f,-.015f),new Vector3(.065f,.018f,.09f),Quaternion.identity,metal);
            Solid(parent,"Fixed hinge lug",PrimitiveType.Cube,pivot+new Vector3(-sign*.02f,-.052f,-.015f),new Vector3(.065f,.018f,.09f),Quaternion.identity,metal);
            Solid(parent,"Hinge pin",PrimitiveType.Cylinder,pivot,new Vector3(.022f,.065f,.022f),Quaternion.identity,metal);
            Solid(g.transform,"Rotating hinge knuckle",PrimitiveType.Cylinder,Vector3.zero,new Vector3(.034f,.039f,.034f),Quaternion.identity,gasket);
            Solid(g.transform,"Shell hinge reinforcement",PrimitiveType.Cube,new Vector3(sign*.006f,0,.055f),new Vector3(.03f,.055f,.11f),Quaternion.identity,metal);
            foreach(float y in new[]{-.068f,.068f})Solid(parent,"Pin retaining cap",PrimitiveType.Cylinder,pivot+new Vector3(0,y,0),new Vector3(.031f,.003f,.031f),Quaternion.identity,metal);
            foreach(float station in new[]{.3f,flatEnd-.3f}){
                var center=new Vector3(sign*(r-.025f),0,station)-pivot;
                Solid(g.transform,"Payload latch housing",PrimitiveType.Cube,center,new Vector3(.025f,.052f,.10f),Quaternion.identity,interior);
                Solid(g.transform,"Payload latch contact pad",PrimitiveType.Capsule,center-new Vector3(sign*.017f,0,0),new Vector3(.018f,.034f,.018f),Quaternion.Euler(90,0,0),gasket);
                Solid(g.transform,"Latch pivot",PrimitiveType.Cylinder,center+new Vector3(0,0,.035f),new Vector3(.014f,.028f,.014f),Quaternion.identity,metal);
            }
        }
        if(!hasCachedShells)shellMeshCache[(sourceMesh,payload.size)]=(leftShell,rightShell,LastReleaseClearance);
        pack=GameObject.CreatePrimitive(PrimitiveType.Capsule);pack.name="Packed native parachute container";pack.transform.SetParent(parent,false);
        pack.transform.localRotation=Quaternion.Euler(90,0,0);pack.transform.localPosition=new Vector3(0,0,flatEnd+.04f);pack.transform.localScale=new Vector3(r*.9f,.1f,r*.9f);
        pack.GetComponent<Renderer>().sharedMaterial=cachedPack;Object.DestroyImmediate(pack.GetComponent<Collider>());
        LastBayFits=payload.size.z+.12f<flatEnd&&Mathf.Sqrt(ax*ax+ay*ay)<r-.008f;
        Plugin.Record("bay_envelope",new{sensorLength=payload.size.z,availableStraightLength=flatEnd,radius=r,radialClearanceAfterSkin=.022f,ax,ay,LastBayFits,LastReleaseClearance,noseTip=tip,doors=2,fairingFins=FinCount,FairingTextured,hingeAxis="Local Y at X +/-0.185 m",smoothProfile=true,shellThickness=.008f});
        return doors;
    }
    static float FairingRadius(float z,float radius,float flatEnd,float tip){
        if(z<.1f)return Mathf.Lerp(.15f,radius,Mathf.SmoothStep(0,1,z/.1f));
        if(z<=flatEnd)return radius;
        float t=Mathf.Clamp01((z-flatEnd)/(tip-flatEnd));return Mathf.Max(.001f,radius*Mathf.Sqrt(Mathf.Max(0,1-t*t)));
    }
    static Vector2 ProjectNativeUV(float angle,float longitudinal){
        var direction=new Vector3(Mathf.Cos(angle),Mathf.Sin(angle),0);
        var origin=new Vector3(0,0,Mathf.Clamp(longitudinal*donorNoseLength,.001f,donorNoseLength-.001f));
        float nearest=float.PositiveInfinity;Vector2 mapped=Vector2.zero;
        foreach(var tri in donorSurface){
            var e1=tri.b-tri.a;var e2=tri.c-tri.a;var h=Vector3.Cross(direction,e2);float determinant=Vector3.Dot(e1,h);if(Mathf.Abs(determinant)<1e-9f)continue;
            float inv=1/determinant;var s=origin-tri.a;float u=inv*Vector3.Dot(s,h);if(u<-.0001f||u>1.0001f)continue;
            var q=Vector3.Cross(s,e1);float v=inv*Vector3.Dot(direction,q);if(v<-.0001f||u+v>1.0001f)continue;
            float distance=inv*Vector3.Dot(e2,q);if(distance<0||distance>=nearest)continue;
            nearest=distance;mapped=tri.ua*(1-u-v)+tri.ub*u+tri.uc*v;
        }
        if(nearest<float.PositiveInfinity)return mapped;
        var p=origin+direction*.14f;
        float best=float.PositiveInfinity;var uv=Vector2.zero;
        foreach(var tri in donorSurface){var bary=ClosestBarycentric(p,tri.a,tri.b,tri.c);var q=tri.a*bary.x+tri.b*bary.y+tri.c*bary.z;float distance=(q-p).sqrMagnitude;if(distance>=best)continue;best=distance;uv=tri.ua*bary.x+tri.ub*bary.y+tri.uc*bary.z;}
        return uv;
    }
    static Vector3 ClosestBarycentric(Vector3 p,Vector3 a,Vector3 b,Vector3 c){
        var ab=b-a;var ac=c-a;var ap=p-a;float d1=Vector3.Dot(ab,ap),d2=Vector3.Dot(ac,ap);if(d1<=0&&d2<=0)return new Vector3(1,0,0);
        var bp=p-b;float d3=Vector3.Dot(ab,bp),d4=Vector3.Dot(ac,bp);if(d3>=0&&d4<=d3)return new Vector3(0,1,0);
        float vc=d1*d4-d3*d2;if(vc<=0&&d1>=0&&d3<=0){float v=d1/(d1-d3);return new Vector3(1-v,v,0);}
        var cp=p-c;float d5=Vector3.Dot(ab,cp),d6=Vector3.Dot(ac,cp);if(d6>=0&&d5<=d6)return new Vector3(0,0,1);
        float vb=d5*d2-d1*d6;if(vb<=0&&d2>=0&&d6<=0){float w=d2/(d2-d6);return new Vector3(1-w,0,w);}
        float va=d3*d6-d5*d4;if(va<=0&&d4-d3>=0&&d5-d6>=0){float w=(d4-d3)/(d4-d3+d5-d6);return new Vector3(0,1-w,w);}
        float sum=va+vb+vc;if(Mathf.Abs(sum)<1e-12f)return new Vector3(1,0,0);float v2=vb/sum,w2=vc/sum;return new Vector3(1-v2-w2,v2,w2);
    }
    static GameObject Solid(Transform parent,string name,PrimitiveType type,Vector3 position,Vector3 scale,Quaternion rotation,Material material){
        var g=GameObject.CreatePrimitive(type);g.name=name;g.transform.SetParent(parent,false);g.transform.localPosition=position;g.transform.localRotation=rotation;g.transform.localScale=scale;g.GetComponent<Renderer>().sharedMaterial=material;Object.DestroyImmediate(g.GetComponent<Collider>());return g;
    }
    static void Ring(Transform parent,string name,float z0,float z1,float outer,float inner,Material mat){
        var g=new GameObject(name);g.transform.SetParent(parent,false);var v=new List<Vector3>();var t=new List<int>();int count=64;
        for(int k=0;k<4;k++)for(int i=0;i<=count;i++){float a=i*2*Mathf.PI/count,rad=k<2?outer:inner;v.Add(new Vector3(Mathf.Cos(a)*rad,Mathf.Sin(a)*rad,k%2==0?z0:z1));}
        for(int i=0;i<count;i++){int a=i,b=count+1+i,c=2*(count+1)+i,d=3*(count+1)+i;t.AddRange(new[]{a,a+1,b,a+1,b+1,b,c,d,c+1,c+1,d,d+1,a,c,a+1,a+1,c,c+1,b,b+1,d,b+1,d+1,d});}
        var mesh=new Mesh();mesh.name=name;mesh.SetVertices(v);mesh.SetTriangles(t,0);mesh.RecalculateNormals();g.AddComponent<MeshFilter>().sharedMesh=mesh;g.AddComponent<MeshRenderer>().sharedMaterial=mat;
    }
}
}

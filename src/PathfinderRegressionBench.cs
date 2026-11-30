using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;
using Object=UnityEngine.Object;

namespace JP.StagedRecon {
public sealed partial class Plugin {
    IEnumerator RunRadarSignatureBench(Spawner spawner,FactionHQ friendly,GlobalPosition center){
        var field=AccessTools.Field(typeof(Unit),"RCS");
        var arad=(MissileDefinition)Encyclopedia.Lookup["ARM1"];
        var eyeball=(MissileDefinition)Encyclopedia.Lookup["AGM_scanner1"];
        float donorDefinition=arad.radarSize,sensorDefinition=eyeball.radarSize;
        var owner=Aircraft(spawner,friendly,center,"Radar signature fixture");
        yield return null;owner.rb.isKinematic=true;
        var native=spawner.SpawnMissile(arad,owner.transform.position+Vector3.right*300,Quaternion.identity,Vector3.forward*250,null,owner);
        var carrier=Launch(spawner,owner,owner.transform.position+new Vector3(0,200,50),Quaternion.identity,Vector3.forward*250,
            center+new Vector3(1200,-2500,8000));
        yield return null;
        float nativeLive=(float)field.GetValue(native),carrierLive=(float)field.GetValue(carrier);
        var sensor=carrier.GetComponentInChildren<SensorDescent>(true).GetComponent<Missile>();
        float stowed=(float)field.GetValue(sensor);
        RegisterLoadouts(Encyclopedia.i);RegisterLoadouts(Encyclopedia.i);
        float repeated=PathfinderDefinition.radarSize;
        Object.Destroy(native.gameObject);
        float deadline=Time.realtimeSinceStartup+45;
        while(!carrier.GetComponent<CarrierStage>().PayloadReleased&&Time.realtimeSinceStartup<deadline)yield return new WaitForSecondsRealtime(.05f);
        bool released=carrier.GetComponent<CarrierStage>().PayloadReleased;
        float releasedValue=(float)field.GetValue(sensor),carrierAfter=(float)field.GetValue(carrier);
        deadline=Time.realtimeSinceStartup+50;
        while(released&&!sensor.GetComponent<SensorDescent>().NativeChute&&Time.realtimeSinceStartup<deadline)yield return new WaitForSecondsRealtime(.1f);
        bool chute=!!sensor.GetComponent<SensorDescent>().NativeChute;
        float underChute=(float)field.GetValue(sensor);
        float expected=donorDefinition*1.5f;
        bool distinct=PathfinderDefinition!=arad&&PathfinderDefinition!=eyeball;
        bool passed=donorDefinition>0&&distinct&&Mathf.Approximately(nativeLive,donorDefinition)&&
            Mathf.Approximately(carrierLive,expected)&&Mathf.Approximately(carrierAfter,expected)&&
            Mathf.Approximately(repeated,expected)&&Mathf.Approximately(arad.radarSize,donorDefinition)&&
            Mathf.Approximately(eyeball.radarSize,sensorDefinition)&&Mathf.Approximately(stowed,sensorDefinition)&&
            Mathf.Approximately(releasedValue,sensorDefinition)&&Mathf.Approximately(underChute,sensorDefinition)&&released&&chute;
        File.WriteAllText(Path.Combine(Output,"result.json"),JsonConvert.SerializeObject(new{passed,
            donorDefinition,nativeLive,pathfinderDefinition=PathfinderDefinition.radarSize,carrierLive,carrierAfter,repeated,
            sensorDefinition,stowed,releasedValue,underChute,released,chute,distinct,multiplier=1.5f,
            scope="Native game Unit.RCS after Awake, registration, separation and chute; no detection-range measurement"},Formatting.Indented));
    }
    static Radar regressionRadar;
    static Missile regressionSubject;
    static int regressionFuseCalls,regressionAcquisitions;
    // These injection/witness patches are not installed in ordinary gameplay.
    static bool RegressionEnabled()=>Environment.GetEnvironmentVariable("JP_RECON_TEST")=="1"&&
        Environment.GetEnvironmentVariable("JP_RECON_REGRESSION")=="1";
    [HarmonyPatch(typeof(ARMSeeker),"TrackCurrentTarget")]
    static class RegressionRadarTrack {
        static bool Prepare()=>RegressionEnabled();
        static bool Prefix(ARMSeeker __instance,ref Radar __result){
            if(!regressionRadar||__instance.GetComponent<Missile>()!=regressionSubject)return true;
            regressionAcquisitions++;__result=regressionRadar;return false;
        }
    }
    [HarmonyPatch(typeof(Missile),"SetProxyFuse")]
    static class RegressionProxyWitness {
        static bool Prepare()=>RegressionEnabled();
        static void Prefix(Missile __instance){if(__instance==regressionSubject)regressionFuseCalls++;}
    }
    IEnumerator RunRegressionBench(Spawner spawner,FactionHQ friendly,FactionHQ hostile,GlobalPosition center){
        var owner=Aircraft(spawner,friendly,center,"Regression owner");
        var radarDef=Encyclopedia.i.aircraft.First(d=>d&&d.unitPrefab&&d.unitPrefab.GetComponentsInChildren<Radar>(true).Length>0);
        var load=new NuclearOption.SavedMission.Loadout();
        foreach(var set in radarDef.unitPrefab.GetComponent<Aircraft>().weaponManager.hardpointSets)load.weapons.Add(null);
        var emitter=spawner.SpawnAircraft(null,radarDef.unitPrefab,load,1,new LiveryKey(0),center+new Vector3(2000,0,1000),Quaternion.identity,Vector3.zero,null,hostile,"Regression radar",1,.5f);
        yield return null;owner.rb.isKinematic=true;emitter.rb.isKinematic=true;
        regressionRadar=emitter.GetComponentsInChildren<Radar>(true).FirstOrDefault();
        if(!regressionRadar){
            var copy=Object.Instantiate(radarDef.unitPrefab.GetComponentsInChildren<Radar>(true).First().gameObject,emitter.transform,false);
            regressionRadar=copy.GetComponent<Radar>();regressionRadar.SetAttachedUnit(emitter);
        }
        var probe=Launch(spawner,owner,owner.transform.position+new Vector3(0,0,100),Quaternion.identity,Vector3.forward*250,center+Vector3.forward*8000);
        yield return new WaitForSecondsRealtime(2);
        regressionSubject=probe;
        // Seed dirty state as well as offering a new radar acquisition.
        probe.SetTarget(emitter);probe.SetProxyFuse(regressionRadar.GetScanPoint(),emitter.rb);
        regressionFuseCalls=regressionAcquisitions=0;
        var seeker=probe.GetComponent<ARMSeeker>();
        AccessTools.Field(typeof(ARMSeeker),"targetedRadar").SetValue(seeker,regressionRadar);
        AccessTools.Method(typeof(ARMSeeker),"Seek").Invoke(seeker,null);
        bool cleanTarget=probe.targetID==PersistentID.None;
        bool cleanFuse=AccessTools.Field(typeof(Missile),"proxyFuse").GetValue(probe)==null;
        bool fins=(bool)AccessTools.Field(typeof(ARMSeeker),"finsDeployed").GetValue(seeker);
        bool tangible=probe.IsTangible();
        int markedAcquisitions=regressionAcquisitions,markedFuseCalls=regressionFuseCalls;
        var native=spawner.SpawnMissile((MissileDefinition)Encyclopedia.Lookup["ARM1"],owner.transform.position+Vector3.right*300,
            Quaternion.identity,Vector3.forward*250,null,owner);
        yield return null;
        regressionSubject=native;regressionAcquisitions=regressionFuseCalls=0;
        AccessTools.Field(typeof(ARMSeeker),"targetedRadar").SetValue(native.GetComponent<ARMSeeker>(),null);
        AccessTools.Method(typeof(ARMSeeker),"Seek").Invoke(native.GetComponent<ARMSeeker>(),null);
        bool nativeIntact=regressionAcquisitions>0&&regressionFuseCalls>0&&native.targetID==emitter.persistentID;
        var radarResult=new{passed=cleanTarget&&cleanFuse&&fins&&tangible&&nativeIntact&&markedAcquisitions==0&&markedFuseCalls==0,
            cleanTarget,cleanFuse,fins,tangible,markedAcquisitions,markedFuseCalls,nativeIntact,
            nativeAcquisitions=regressionAcquisitions,nativeFuseCalls=regressionFuseCalls,
            scope="Controlled acquisition and dirty-state injection; native ARAD positive control"};
        File.WriteAllText(Path.Combine(Output,"radar-result.json"),JsonConvert.SerializeObject(radarResult,Formatting.Indented));
        regressionSubject=null;regressionRadar=null;
        Object.Destroy(probe.gameObject);Object.Destroy(native.gameObject);
        if(CarrierStage.LastSensor)Object.Destroy(CarrierStage.LastSensor.gameObject);
        var results=new List<object>();bool allGround=true;
        foreach(var test in new[]{new{height=150f,speed=250f,distance=8000f,lateral=0f},
            new{height=3000f,speed=250f,distance=8000f,lateral=0f},
            new{height=75f,speed=350f,distance=10000f,lateral=500f}}){
            if(!owner){owner=Aircraft(spawner,friendly,center,"Replacement regression owner");yield return null;owner.rb.isKinematic=true;}
            var goal=center+new Vector3(results.Count*4000,0,test.distance);
            owner.transform.position+=(Vector3)(goal-owner.transform.GlobalPosition());
            float surface=TerrainAvoidance.SampleSurfaceY(owner.transform.position);
            goal=owner.transform.GlobalPosition()+Vector3.up*(surface-owner.transform.position.y+2);
            var origin=goal+new Vector3(-test.lateral,test.height,-test.distance);
            owner.transform.position+=(Vector3)(origin+new Vector3(100,0,-100)-owner.transform.GlobalPosition());
            CoordinateStrikeController.StrikeTriggered=false;CoordinateStrikeController.StrikeError=float.PositiveInfinity;
            var missile=Launch(spawner,owner,owner.transform.position+new Vector3(-100,0,100),Quaternion.identity,Vector3.forward*test.speed,goal);
            var stage=missile.GetComponent<CarrierStage>();
            float closest=float.PositiveInfinity;float deadline=Time.realtimeSinceStartup+100;
            bool released=false;float releaseDistance=-1;
            while(missile&&!missile.disabled&&Time.realtimeSinceStartup<deadline){
                closest=Mathf.Min(closest,((Vector3)(missile.transform.GlobalPosition()-goal)).magnitude);
                if(stage.PayloadReleased&&!released){released=true;releaseDistance=CarrierStage.ReleaseDistance;}
                yield return new WaitForSecondsRealtime(.05f);
            }
            bool passed=released&&CoordinateStrikeController.StrikeTriggered&&CoordinateStrikeController.StrikeError<=30;
            allGround&=passed;
            results.Add(new{passed,test.height,test.speed,test.distance,test.lateral,released,releaseDistance,
                sampledClosest=closest,strike=CoordinateStrikeController.StrikeTriggered,strikeError=CoordinateStrikeController.StrikeError});
            File.WriteAllText(Path.Combine(Output,"ground-result.json"),JsonConvert.SerializeObject(results,Formatting.Indented));
            if(missile)Object.Destroy(missile.gameObject);
            if(CarrierStage.LastSensor)Object.Destroy(CarrierStage.LastSensor.gameObject);
        }
        File.WriteAllText(Path.Combine(Output,"result.json"),JsonConvert.SerializeObject(new{passed=radarResult.passed&&allGround,radarResult,groundScenarios=results},Formatting.Indented));
    }
}
[DefaultExecutionOrder(32500)]
internal sealed class ReconMotionAudit : MonoBehaviour {
    Quaternion previous;bool initialized;float windowTime,windowAngle;
    internal float MaximumWindowRate,SecondsObserved;
    void LateUpdate(){
        var sensor=GetComponent<SensorDescent>();
        if(!sensor||!sensor.Released||!sensor.VisualHousing)return;
        var rotation=sensor.VisualHousing.rotation;
        if(!initialized){previous=rotation;initialized=true;return;}
        double dot=(double)previous.x*rotation.x+(double)previous.y*rotation.y+(double)previous.z*rotation.z+(double)previous.w*rotation.w;
        double aa=(double)previous.x*previous.x+(double)previous.y*previous.y+(double)previous.z*previous.z+(double)previous.w*previous.w;
        double bb=(double)rotation.x*rotation.x+(double)rotation.y*rotation.y+(double)rotation.z*rotation.z+(double)rotation.w*rotation.w;
        windowAngle+=(float)(2*Math.Acos(Math.Min(1,Math.Abs(dot)/Math.Sqrt(aa*bb)))*180/Math.PI);
        previous=rotation;windowTime+=Time.deltaTime;SecondsObserved+=Time.deltaTime;
        if(windowTime>=.05f){MaximumWindowRate=Mathf.Max(MaximumWindowRate,windowAngle/windowTime);windowTime=windowAngle=0;}
    }
}
}

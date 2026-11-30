using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Blueprinter;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PathfinderAuthoring {
public static class BuildPathfinder {
    const string Folder = "Assets/Blueprinter/Mods/Pathfinder";
    const string Native = "Assets/Blueprinter/_donotship/";
    const string Key = "JP_SR116_PATHFINDER";
    static int serial;

    static T Require<T>(string path) where T : Object {
        var asset = AssetDatabase.LoadAssetAtPath<T>(path);
        if (!asset) {
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            asset = AssetDatabase.LoadAssetAtPath<T>(path);
        }
        if (!asset) throw new InvalidDataException("Missing authoring asset: " + path);
        return asset;
    }

    static void Set(Object target, string field, Object value) {
        var serialized = new SerializedObject(target);
        var property = serialized.FindProperty(field);
        if (property == null) throw new MissingFieldException(target.GetType().Name, field);
        property.objectReferenceValue = value;
        serialized.ApplyModifiedPropertiesWithoutUndo();
    }

    static void SaveGeneratedAssets(GameObject root) {
        foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true)) {
            var mesh = filter.sharedMesh;
            if (mesh && !AssetDatabase.Contains(mesh))
                AssetDatabase.CreateAsset(mesh, Folder + "/Mesh_" + serial++ + ".asset");
        }
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true)) {
            foreach (var material in renderer.sharedMaterials) {
                if (material && !AssetDatabase.Contains(material))
                    AssetDatabase.CreateAsset(material, Folder + "/Material_" + serial++ + ".mat");
            }
        }
    }

    public static void Run() {
        string output = Environment.GetEnvironmentVariable("JP_PATHFINDER_OUTPUT");
        if (string.IsNullOrEmpty(output) || !Path.IsPathRooted(output))
            throw new InvalidOperationException("JP_PATHFINDER_OUTPUT must be absolute.");
        Directory.CreateDirectory(output);
        BlueprinterAssets.EnsureFolder(Folder);
        var donor = Require<MissileDefinition>(Native + "MonoBehaviour/ARM1_PLACEHOLDER.asset");
        var sensor = Require<MissileDefinition>(Native + "MonoBehaviour/AGM_scanner1_PLACEHOLDER.asset");
        var definition = Object.Instantiate(donor);
        definition.name = definition.jsonKey = Key;
        definition.unitName = "SR-116 Pathfinder";
        definition.code = "SR-116";
        AssetDatabase.CreateAsset(definition, Folder + "/PathfinderDefinition.asset");

        var root = Object.Instantiate(donor.unitPrefab);
        root.name = Key;
        Set(root.GetComponent<Missile>(), "definition", definition);
        var donorInfo = new SerializedObject(root.GetComponent<Missile>()).FindProperty("info").objectReferenceValue as WeaponInfo;
        if (!donorInfo) throw new InvalidDataException("Native missile WeaponInfo missing.");
        var info = Object.Instantiate(donorInfo);
        info.name = Key + "_info";
        info.weaponName = "SR-116 Pathfinder";
        info.shortName = "SR-116";
        info.description = "Staged reconnaissance carrier. Select a target before firing.";
        info.fireInterval = Mathf.Max(info.fireInterval, 1);
        AssetDatabase.CreateAsset(info, Folder + "/PathfinderInfo.asset");
        Set(root.GetComponent<Missile>(), "info", info);
        var payloadBounds = sensor.unitPrefab.GetComponent<MeshFilter>().sharedMesh.bounds;
        var doors = Geometry.BuildBay(root.transform, payloadBounds, out var pack);
        SaveGeneratedAssets(root);
        var prefab = PrefabUtility.SaveAsPrefabAsset(root, Folder + "/Pathfinder.prefab");
        Object.DestroyImmediate(root);
        definition.unitPrefab = prefab;
        info.weaponPrefab = prefab;
        EditorUtility.SetDirty(definition);
        EditorUtility.SetDirty(info);

        foreach (string key in new[] { "ARM1_single", "ARM1_double", "ARM1_internalx2", "ARM1_internalx4" }) {
            var original = Require<WeaponMount>(Native + "MonoBehaviour/" + key + "_PLACEHOLDER.asset");
            var mount = Object.Instantiate(original);
            mount.name = mount.jsonKey = Key + "_" + key;
            mount.mountName = "SR-116 Pathfinder";
            mount.info = info;
            mount.dontAutomaticallyAddToEncyclopedia = true;
            var rack = Object.Instantiate(original.prefab);
            rack.name = mount.jsonKey;
            foreach (var round in rack.GetComponentsInChildren<MountedMissile>(true)) {
                Set(round, "info", info);
                Geometry.ApplyMountedBayVisual(round, payloadBounds);
            }
            SaveGeneratedAssets(rack);
            mount.prefab = PrefabUtility.SaveAsPrefabAsset(rack, Folder + "/" + key + ".prefab");
            Object.DestroyImmediate(rack);
            AssetDatabase.CreateAsset(mount, Folder + "/" + key + ".asset");
        }
        File.WriteAllText(Folder + "/PathfinderContent.json", JsonUtility.ToJson(new Content {
            version = "0.5.0", clearance = Geometry.LastReleaseClearance,
            fits = Geometry.LastBayFits, fairingFins = Geometry.FinCount
        }, true));
        AssetDatabase.Refresh();
        AssetDatabase.SaveAssets();
        ModBuilder.Build("Pathfinder", "SR-116 Pathfinder Content", "0.5.0", output);
        string bundle = Path.Combine(output, "SR-116 Pathfinder Content_0.5.0.nobp");
        if (!File.Exists(bundle)) throw new IOException("Blueprinter export did not produce a bundle.");
        Debug.Log("Pathfinder Blueprinter export complete: " + bundle);
    }

    [Serializable] class Content { public string version; public float clearance; public bool fits; public int fairingFins; }
}
}

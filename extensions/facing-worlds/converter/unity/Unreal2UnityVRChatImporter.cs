#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Unreal2Unity
{
    internal sealed class Unreal2UnityVRChatImporter
    {
        const string DescriptorType = "VRC.SDK3.Components.VRCSceneDescriptor";
        readonly Type descriptorType;
        internal bool Existing => descriptor!=null;
        Component descriptor;

        Unreal2UnityVRChatImporter(Type type, Component existing)
        {
            descriptorType = type;
            descriptor = existing;
        }

        internal static Unreal2UnityVRChatImporter Prepare(string path)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Exit Play mode before importing a VRChat world.");
            if (path != null && !Path.GetFullPath(path).Replace('\\','/').StartsWith(
                    Application.dataPath.Replace('\\','/') + "/", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Select the exported scene.json inside this project's Assets folder.");

            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(DescriptorType, false))
                .FirstOrDefault(t => t != null && typeof(Component).IsAssignableFrom(t));
            if (type == null)
                throw new InvalidOperationException("VRChat Worlds SDK not detected. Open a Worlds project in Creator Companion and wait for the SDK to finish compiling.");

            var scene = SceneManager.GetActiveScene();
            var descriptors = scene.GetRootGameObjects()
                .SelectMany(go => go.GetComponentsInChildren(type, true)).ToArray();
            if (descriptors.Length > 1)
                throw new InvalidOperationException("The active scene contains multiple VRC Scene Descriptors. Keep one before importing.");
            var current = descriptors.FirstOrDefault();
            if (current && (!current.gameObject.activeInHierarchy || (current is Behaviour b && !b.enabled)))
                throw new InvalidOperationException("Enable the VRC Scene Descriptor in the active scene before importing.");
            if (current) CheckFields(new SerializedObject(current));
            return new Unreal2UnityVRChatImporter(type, current);
        }

        static SerializedProperty SpawnList(SerializedObject target)
        {
            return target.FindProperty("spawns") ?? target.FindProperty("Spawns");
        }

        static void CheckFields(SerializedObject target)
        {
            var list = SpawnList(target);
            if (list == null || !list.isArray)
                throw new InvalidOperationException("This Worlds SDK does not expose the expected Spawns array. Verify the SDK version.");
        }

        static void SetSelected()
        {
            var selected = Selection.activeTransform;
            var starts = selected;
            while (starts && starts.name != "PlayerStarts") starts = starts.parent;
            if (!starts || !starts.parent || starts == selected || selected.childCount != 0 ||
                selected.gameObject.scene != SceneManager.GetActiveScene())
                throw new InvalidOperationException("Select one PlayerStart beneath the imported level's PlayerStarts group in the active scene.");
            Prepare(null).Configure(starts.parent.gameObject,new List<Transform>{selected},1,true);
        }

        static bool Floor(Vector3 p, MeshCollider[] floors, out float height)
        {
            height = float.NegativeInfinity;
            var ray = new Ray(p + Vector3.up * .14f,Vector3.down);
            foreach (var c in floors)
                if (c.Raycast(ray,out RaycastHit hit,.55f) && hit.normal.y > .65f)
                    height = Mathf.Max(height,hit.point.y);
            return !float.IsNegativeInfinity(height);
        }

        static bool Landing(Transform marker, MeshCollider[] floors, out Vector3 point)
        {
            return ClearLanding(marker.position,floors,out point) && marker.gameObject.activeInHierarchy;
        }

        internal static bool ClearLanding(Vector3 candidate, MeshCollider[] floors, out Vector3 point)
        {
            point = candidate;
            if (!Floor(point,floors,out float y)) return false;
            point.y = y + .035f;
            for (int i=0; i<9; i++)
            {
                float angle = i * Mathf.PI / 4f;
                Vector3 probe = point + (i==8 ? Vector3.zero : new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle))*.32f);
                if (!Floor(probe,floors,out float h) || Mathf.Abs(h-y)>.1f) return false;
                var up = new Ray(probe + Vector3.up*.12f,Vector3.up);
                foreach (var c in floors)
                    if (c.Raycast(up,out _,1.9f)) return false;
            }
            return true;
        }

        internal void Repair(GameObject root)
        {
            var starts = root.transform.Find("PlayerStarts");
            if (!starts) throw new InvalidOperationException("No PlayerStarts group. Use the map's original level root.");
            var candidates = starts.GetComponentsInChildren<Transform>().Where(t => t != starts && t.childCount == 0 &&
                !t.name.EndsWith("[Review]",StringComparison.Ordinal)).ToList();
            Configure(root,candidates,candidates.Count);
        }

        static void Verify(Component target, Transform spawn)
        {
            if (!target || !spawn) {
                if(Application.isBatchMode) throw new InvalidOperationException("Missing spawn or scene descriptor.");
                return;
            }
            var saved = new SerializedObject(target);
            var list = SpawnList(saved);
            var radius = saved.FindProperty("SpawnRadius") ?? saved.FindProperty("spawnRadius");
            if (list == null || list.arraySize != 1 || list.GetArrayElementAtIndex(0).objectReferenceValue != spawn ||
                radius == null || !Mathf.Approximately(radius.floatValue,0f))
            {
                if(Application.isBatchMode) throw new InvalidOperationException("VRChat descriptor did not retain the grounded spawn.");
                Debug.LogError("[Unreal2Unity] The scene descriptor did not retain the exact grounded spawn. Check Spawns and Spawn Radius before building.",target);
            }
            else
                Debug.Log($"[Unreal2Unity] Verified descriptor Spawns[0] = {spawn.name} at {spawn.position:F3}, radius 0.",spawn);
        }

        internal void Configure(GameObject level, List<Transform> candidates, int total, bool explicitChoice=false)
        {
            var geometry = level.transform.Find("Geometry");
            if (!geometry) throw new InvalidDataException("Missing imported Geometry.");
            Physics.SyncTransforms();
            var floors = geometry.GetComponentsInChildren<MeshCollider>()
                .Where(c => c.enabled && !c.isTrigger && c.sharedMesh != null).ToArray();
            Transform spawn = level.transform.Find("VRChatSpawn");
            var valid = new List<Transform>();
            if (!explicitChoice && spawn && Landing(spawn,floors,out _)) valid.Add(spawn);
            foreach (var marker in candidates)
                if (Landing(marker,floors,out _)) valid.Add(marker);
            if (valid.Count == 0)
            {
                Debug.LogError("[Unreal2Unity] No supported PlayerStart with sufficient clearance. Existing spawn settings were preserved. Move a PlayerStart to a solid floor and refresh the saved world before building.",level);
                return;
            }

            Transform chosen = valid[0];
            if (!Landing(chosen,floors,out Vector3 point)) throw new InvalidOperationException("Landing changed during setup.");
            if (!spawn)
            {
                spawn = new GameObject("VRChatSpawn").transform;
                spawn.SetParent(level.transform,false);
                Undo.RegisterCreatedObjectUndo(spawn.gameObject,"Create grounded spawn");
            }
            Undo.RecordObject(spawn,"Position grounded spawn");
            spawn.SetPositionAndRotation(point,Quaternion.Euler(0,chosen.eulerAngles.y,0));
            if (!spawn.gameObject.activeInHierarchy)
                throw new InvalidOperationException("Enable VRChatSpawn and its parents first.");
            if (descriptor) {
                Debug.Log("[Facing Worlds] Retained existing world descriptor, spawns and respawn settings.");
                return;
            }
            if (!descriptor)
            {
                var go = new GameObject("VRCWorld");
                Undo.RegisterCreatedObjectUndo(go,"Create VRChat world descriptor");
                descriptor = Undo.AddComponent(go,descriptorType);
            }
            var settings = new SerializedObject(descriptor);
            CheckFields(settings);
            var list = SpawnList(settings);
            var radius = settings.FindProperty("SpawnRadius") ?? settings.FindProperty("spawnRadius");
            if (radius == null || radius.propertyType != SerializedPropertyType.Float)
                throw new InvalidOperationException("The SDK did not expose Spawn Radius. Check the SDK version.");
            Undo.RecordObject(descriptor,"Set VRChat map spawn");
            list.arraySize = 1;
            list.GetArrayElementAtIndex(0).objectReferenceValue = spawn;
            radius.floatValue = 0f;
            var order = settings.FindProperty("SpawnOrder") ?? settings.FindProperty("spawnOrder");
            if (order != null && order.propertyType == SerializedPropertyType.Enum)
            {
                int first = Array.FindIndex(order.enumNames,n => n.Equals("First",StringComparison.OrdinalIgnoreCase));
                if (first >= 0) order.enumValueIndex = first;
            }
            var height = settings.FindProperty("RespawnHeightY") ?? settings.FindProperty("respawnHeightY");
            if (height != null && height.propertyType == SerializedPropertyType.Float)
            {
                float belowMap = Mathf.Floor(floors.Min(c => c.bounds.min.y)) - 10f;
                if (height.floatValue > belowMap) height.floatValue = belowMap;
            }
            else Debug.LogWarning("[Unreal2Unity] Verify the descriptor respawn height is below the map.");
            settings.ApplyModifiedProperties();
            var anchor = descriptor.transform;
            if (anchor.name == "VRCWorld" && !anchor.parent && anchor.childCount == 0 &&
                !anchor.GetComponent<Renderer>() && !anchor.GetComponent<Collider>())
            {
                Undo.RecordObject(anchor,"Align empty VRCWorld with spawn");
                anchor.SetPositionAndRotation(spawn.position,spawn.rotation);
                if (PrefabUtility.IsPartOfPrefabInstance(anchor)) PrefabUtility.RecordPrefabInstancePropertyModifications(anchor);
            }
            if (PrefabUtility.IsPartOfPrefabInstance(descriptor))
                PrefabUtility.RecordPrefabInstancePropertyModifications(descriptor);
            EditorUtility.SetDirty(descriptor);
            EditorSceneManager.MarkSceneDirty(level.scene);
            Debug.Log($"[Unreal2Unity] Grounded spawn from {chosen.name} at {point:F3}. Retained all {total} candidate markers.",spawn);
            if(Application.isBatchMode) Verify(descriptor,spawn);
            else EditorApplication.delayCall += () => Verify(descriptor,spawn);
        }
    }
}
#endif

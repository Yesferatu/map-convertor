#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
#if UDON
using UdonSharp;
using UdonSharpEditor;
#endif

namespace Unreal2Unity
{
    internal static class Unreal2UnityInteractionImporter
    {
        const string Label = "Add VRChat interactions";
        const string Prefix = "[Unreal2Unity] ";

        static void Upgrade()
        {
            var root = Selection.activeGameObject;
            if (!root || !root.scene.IsValid() || !root.transform.Find("Geometry") ||
                root.scene != UnityEngine.SceneManagement.SceneManager.GetActiveScene())
            {
                EditorUtility.DisplayDialog(Label, "Select the imported UnrealLevel root in the active scene.", "OK");
                return;
            }
            string path = EditorUtility.OpenFilePanel("Choose this level's scene.json", Application.dataPath, "json");
            if (string.IsNullOrEmpty(path)) return;
            var setup = Unreal2UnityVRChatImporter.Prepare(path);
            var scene = JsonUtility.FromJson<Scene>(File.ReadAllText(path));
            if (scene?.meta == null || string.IsNullOrEmpty(scene.geometry))
                throw new InvalidDataException("Choose the map's scene.json.");
            Unreal2UnityCommonImporter.Prepare(scene);
            var pickups = root.transform.Find("Pickups");
            var pads = root.transform.Find("Teleporters");
            int matched = (scene.pickups ?? Array.Empty<PickupDef>()).Count(p => Child(pickups, p.name))
                        + (scene.teleporters ?? Array.Empty<TeleDef>()).Count(t => Child(pads, PadName(t)));
            if (matched == 0 && ((scene.pickups?.Length ?? 0) + (scene.teleporters?.Length ?? 0) > 0))
                throw new InvalidDataException("No matching pickup or teleporter names. Choose the same scene.json used for this level.");
            if (!EditorUtility.DisplayDialog(Label, $"Use {scene.meta.source} for {root.name}? This assigns a grounded spawn and configures music, pickup textures, synchronized pickups and local teleports. Save a scene copy before testing.", "Upgrade", "Cancel")) return;

            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(Label);
            try
            {
                setup.Repair(root);
                scene.vrchat_conversion=true;
                Apply(root, scene, "Assets" + Path.GetDirectoryName(path).Replace('\\','/').Substring(Application.dataPath.Length));
                Undo.CollapseUndoOperations(group);
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                throw;
            }
        }

        static Transform Child(Transform parent, string name)
        {
            if (parent && !string.IsNullOrEmpty(name))
                foreach (Transform child in parent)
                    if (child.name == name) return child;
            return null;
        }

        static Transform Create(Transform parent, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent,false);
            Undo.RegisterCreatedObjectUndo(go,Label);
            return go.transform;
        }

        static Type SDKType(string name)
        {
            string full = "VRC.SDK3.Components." + name;
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(full,false))
                .FirstOrDefault(t => t != null && typeof(Component).IsAssignableFrom(t));
            if (type == null) throw new InvalidOperationException("Worlds SDK component missing: " + full);
            return type;
        }

        internal static string LastMusicStatus { get; private set; }
        internal static void Apply(GameObject root, Scene scene, string directory)
        {
            Physics.SyncTransforms();
            var floors = root.transform.Find("Geometry").GetComponentsInChildren<MeshCollider>()
                .Where(c => c.enabled && !c.isTrigger && c.sharedMesh).ToArray();
            Unreal2UnitySkinImporter.Apply(root,scene,directory);
            string track = Music(root.transform, scene, directory);
            LastMusicStatus=(track=="needs a clip"?"REVIEW  ":"")+"Music "+track+".";
            int pickups = Pickups(root.transform.Find("Pickups"), scene.pickups, floors);
            int routes = Portals(root, scene, floors);
            string routeStatus = routes < 0 ? "pending Udon compilation" : $"{routes}/{scene.teleporters?.Length ?? 0}";
            EditorSceneManager.MarkSceneDirty(root.scene);
            Debug.Log(Prefix + $"BGM {track}. Grabbable items {pickups}. " +
                $"Linked teleporter entrances {routeStatus}. Check the Console for skipped objects.", root);
        }

        internal static string Music(Transform root, Scene scene, string directory)
        {
            var existing = Child(root, "BGM");
            var source = existing ? existing.GetComponent<AudioSource>() : null;
            if (source && source.clip) return source.clip.name + " (preserved)";
            string file = scene.bgm?.file;
            string song = scene.bgm?.song;
            if (scene.skip_bgm) return "not selected";
            if (scene.bgm == null)
            {
                song = scene.actors?.FirstOrDefault(a => a.@class == "LevelInfo")?.props?.Song;
                song = song?.Trim('"','\'').Split('.').Last().Split('\'').Last();
                file = scene.music?.FirstOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f),song,StringComparison.OrdinalIgnoreCase));
                if (string.IsNullOrEmpty(file) && string.IsNullOrEmpty(song) && scene.music?.Length == 1) file = scene.music[0];
            }
            if (string.IsNullOrEmpty(file) && (string.IsNullOrEmpty(song) || string.Equals(song,"None",StringComparison.OrdinalIgnoreCase))) return "not exported";
            if (!source)
            {
                if (!existing) existing = Create(root, "BGM");
                source = Undo.AddComponent<AudioSource>(existing.gameObject);
            }
            Undo.RecordObject(source,Label);
            AudioClip clip = null;
            if (!string.IsNullOrEmpty(file) && file.IndexOfAny(new[]{'/', '\\', ':'}) < 0)
                clip = AssetDatabase.LoadAssetAtPath<AudioClip>(Unreal2UnityCommonImporter.Resolve(scene,"sounds/"+file,directory + "/sounds/" + file));
            string audioDir = directory + "/sounds";
            if (!clip && !string.IsNullOrEmpty(song) && AssetDatabase.IsValidFolder(audioDir))
            {
                var files = AssetDatabase.FindAssets("t:AudioClip", new[]{audioDir}).Select(AssetDatabase.GUIDToAssetPath)
                    .Where(p => string.Equals(Path.GetFileNameWithoutExtension(p),song,StringComparison.OrdinalIgnoreCase)).ToArray();
                if (files.Length == 1) clip = AssetDatabase.LoadAssetAtPath<AudioClip>(files[0]);
            }
            source.clip = clip;
            source.spatialBlend = 0f;
            source.loop = true;
            source.volume = .2f;
            source.playOnAwake = clip;
            if (!clip) Debug.LogWarning(Prefix + $"No playable clip for {song ?? file}. Assign the matching AudioClip on BGM and enable Play On Awake.", source);
            return clip ? clip.name : "needs a clip";
        }

        static bool Floor(Vector3 point, MeshCollider[] floors, float distance, out float y)
        {
            y = float.NegativeInfinity;
            var ray = new Ray(point + Vector3.up * .08f,Vector3.down);
            foreach (var floor in floors)
                if (floor.Raycast(ray,out RaycastHit hit,distance+.08f) && hit.normal.y > .5f)
                    y = Mathf.Max(y,hit.point.y);
            return !float.IsNegativeInfinity(y);
        }

        internal static bool ModelBounds(Transform root, out Bounds bounds)
        {
            bounds = new Bounds();
            bool found = false;
            foreach (var r in root.GetComponentsInChildren<MeshRenderer>())
            {
                if (!r.enabled) continue;
                var matrix = root.worldToLocalMatrix * r.transform.localToWorldMatrix;
                var b = r.localBounds;
                for (int i=0;i<8;i++)
                {
                    Vector3 p = matrix.MultiplyPoint3x4(new Vector3((i&1)==0?b.min.x:b.max.x,
                        (i&2)==0?b.min.y:b.max.y,(i&4)==0?b.min.z:b.max.z));
                    if (!found) bounds = new Bounds(p,Vector3.zero);
                    else bounds.Encapsulate(p);
                    found = true;
                }
            }
            return found && bounds.size.sqrMagnitude > .000001f;
        }

        static bool Choice(SerializedObject obj, string field, string option)
        {
            var prop = obj.FindProperty(field);
            if (prop == null) return false;
            if (prop.propertyType == SerializedPropertyType.Boolean && option=="Yes")
            {
                prop.boolValue = true;
                return true;
            }
            if (prop.propertyType != SerializedPropertyType.Enum) return false;
            int index = Array.FindIndex(prop.enumNames,n => string.Equals(n,option,StringComparison.OrdinalIgnoreCase));
            if (index < 0) return false;
            prop.enumValueIndex = index;
            return true;
        }

        static void Grip(Component pickup, PickupDef item, Bounds b)
        {
            var settings = new SerializedObject(pickup);
            var enabled = settings.FindProperty("pickupable");
            if (enabled != null) enabled.boolValue = true;
            var text = settings.FindProperty("InteractionText");
            if (text != null) text.stringValue = "Pick up " + item.@class;
            bool autoHold = Choice(settings,"AutoHold","Yes");
            if (!autoHold) autoHold = Choice(settings,"AutoHold","Sometimes");
            if (!autoHold) Debug.LogWarning(Prefix + "Check Auto Hold on " + item.name,pickup);
            bool weapon = item.category == "weapons" || (string.IsNullOrEmpty(item.category) &&
                LegacyWeapons.Contains(item.@class));
            var exactGun = settings.FindProperty("ExactGun");
            if (weapon && exactGun != null && Choice(settings,"orientation","Gun"))
            {
                var gun = Create(pickup.transform,"ExactGun");
                bool side = b.size.x > b.size.z;
                var aim = side ? Vector3.right : Vector3.forward;
                gun.localPosition = b.center - aim * (.21f * (side ? b.size.x : b.size.z)) - Vector3.up * (.2f*b.size.y);
                gun.localRotation = Quaternion.LookRotation(Vector3.up,Vector3.Cross(Vector3.up,aim));
                exactGun.objectReferenceValue = gun;
            }
            else Choice(settings,"orientation","Any");
            settings.ApplyModifiedProperties();
        }

        static readonly HashSet<string> LegacyWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ImpactHammer","Translocator","enforcer","UT_BioRifle","ShockRifle","SuperShockRifle",
            "PulseGun","ripper","minigun2","UT_FlakCannon","UT_Eightball","SniperRifle","WarheadLauncher"
        };

        internal static int Pickups(Transform group, PickupDef[] items, MeshCollider[] floors)
        {
            if (!group || items == null || items.Length == 0) return 0;
#if UDON
            var automatic=Unreal2UnityPickupImporter.AutomaticClasses();
#endif
            Type pickupType = SDKType("VRCPickup"), syncType = SDKType("VRCObjectSync");
            int made = 0;
            foreach (var item in items)
            {
                var marker = Child(group,item.name);
                if (!marker || !ModelBounds(marker,out var bounds))
                {
                    Debug.LogWarning(Prefix + $"No visible mesh for {item.name}. No pickup generated.",group);
                    continue;
                }
                var go = marker.gameObject;
#if UDON
                if (automatic.Contains(item.@class)) continue;
#endif
                if (go.GetComponent(pickupType))
                {
                    if (go.GetComponent<Rigidbody>() && go.GetComponent<Collider>() && go.GetComponent(syncType)) made++;
                    else Debug.LogWarning(Prefix + "Existing pickup requires review: " + item.name,go);
                    continue;
                }
                if (go.GetComponentInChildren<Rigidbody>(true) || go.GetComponentInChildren<Collider>(true)
                    || go.GetComponentInChildren(pickupType,true) || go.GetComponentInChildren(syncType,true))
                {
                    Debug.LogWarning(Prefix + "Preserved custom physics on " + item.name,go);
                    continue;
                }
                Undo.RecordObject(go,Label);
                int layer = LayerMask.NameToLayer("Pickup");
                if (layer >= 0) go.layer = layer;
                var box = Undo.AddComponent<BoxCollider>(go);
                box.center = bounds.center;
                box.size = Vector3.Max(bounds.size,Vector3.one*.08f);
                Physics.SyncTransforms();
                if (Floor(marker.position,floors,2.5f,out float y) && box.bounds.min.y < y+.01f)
                {
                    Undo.RecordObject(marker,Label);
                    marker.position += Vector3.up * (y+.01f-box.bounds.min.y);
                }
                var body = Undo.AddComponent<Rigidbody>(go);
                body.isKinematic = false;
                body.useGravity = true;
                body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                var pickup = Undo.AddComponent(go,pickupType);
                Grip(pickup,item,bounds);
                if (!go.GetComponent(syncType)) Undo.AddComponent(go,syncType);
                made++;
            }
            return made;
        }

        static string PadName(TeleDef entry) => $"Teleporter_{entry.tag} to {entry.url}";
        static int Portals(GameObject root, Scene scene, MeshCollider[] floors)
        {
            var group = root.transform.Find("Teleporters");
            var entries = scene.teleporters;
            bool portals=group && entries!=null && entries.Length>0;
            bool items=scene.pickups!=null && scene.pickups.Length>0;
            if (!items && !portals) return 0;
#if UDON
            try
            {
                if (EnsurePrograms(items,portals))
                {
                    Debug.Log(Prefix + "Created UdonSharp programs. Waiting for compilation.",root);
                    EditorApplication.delayCall += () => FinishInteractions(root,scene,floors,0);
                    return -1;
                }
                if (items) Unreal2UnityPickupImporter.Install(root,scene);
                return portals ? Link(group,scene,floors) : 0;
            }
            catch (Exception e)
            {
                if (Application.isBatchMode || Unreal2UnityWorldInstaller.Refreshing) throw;
                Debug.LogError(Prefix + "Interaction setup failed. Check UdonSharp compilation, then run Tools > Facing Worlds > Refresh world. " + e,root);
            }
#else
            Debug.LogWarning(Prefix + "UDON is unavailable. Pickups and portals require a Worlds SDK project with UdonSharp.",root);
#endif
            return 0;
        }

#if UDON
        internal static bool EnsurePrograms(bool items,bool portals,bool refreshPrograms=false)
        {
            var types=new List<Type>();
            if (items) types.AddRange(Unreal2UnityPickupImporter.Programs);
            if (portals) types.Add(typeof(Unreal2UnityPortal));
            var existing = new HashSet<MonoScript>();
            var duplicates = new HashSet<MonoScript>();
            foreach (var guid in AssetDatabase.FindAssets("t:UdonSharpProgramAsset"))
            {
                var asset=AssetDatabase.LoadAssetAtPath<UdonSharpProgramAsset>(AssetDatabase.GUIDToAssetPath(guid));
                if (asset && asset.sourceCsScript && !existing.Add(asset.sourceCsScript))
                    duplicates.Add(asset.sourceCsScript);
            }
            var missing = new Dictionary<string,MonoScript>();
            foreach (var type in types)
            {
                string prefix = type==typeof(Unreal2UnityPortal) ? "" : "Common/Runtime/";
                string stem = "Assets/Unreal2Unity/"+prefix+type.Name;
                var source = AssetDatabase.LoadAssetAtPath<MonoScript>(stem+".cs");
                if (!source || source.GetClass()!=type)
                    throw new InvalidOperationException("Missing compiled "+stem+".cs");
                if (duplicates.Contains(source))
                    throw new InvalidOperationException("Multiple UdonSharp programs reference "+type.Name+". Keep one.");
                if (existing.Contains(source)) continue;
                if (File.Exists(stem+".asset")) throw new IOException("Another asset exists at "+stem+".asset");
                missing.Add(stem+".asset",source);
            }
            if (missing.Count==0 && !refreshPrograms) return false;
            foreach (var pair in missing)
            {
                var program=ScriptableObject.CreateInstance<UdonSharpProgramAsset>();
                program.sourceCsScript=pair.Value;
                AssetDatabase.CreateAsset(program,pair.Key);
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            var compile = typeof(UdonSharpProgramAsset).GetMethods(flags)
                .FirstOrDefault(m => m.Name == "CompileAllCsPrograms" &&
                    m.GetParameters().All(a => a.ParameterType == typeof(bool) || a.IsOptional));
            if (compile != null)
            {
                var arguments = compile.GetParameters().Select((a,i) => i==0 && a.ParameterType==typeof(bool)
                    ? (object)true : a.IsOptional ? a.DefaultValue : (object)false).ToArray();
                compile.Invoke(null,arguments);
            }
            else if (refreshPrograms)
            {
                var compiler = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a=>a.GetType("UdonSharp.Compiler.UdonSharpCompilerV1")).FirstOrDefault(t=>t!=null);
                var sync = compiler?.GetMethods(flags).FirstOrDefault(m=>m.Name=="CompileSync" &&
                    m.GetParameters().Length==1 && m.GetParameters()[0].ParameterType.Name=="UdonSharpCompileOptions");
                if (sync!=null)
                {
                    var options = Activator.CreateInstance(sync.GetParameters()[0].ParameterType,true);
                    sync.Invoke(null,new object[]{options});
                }
                else Debug.LogWarning(Prefix+"No direct compiler entry point. Checking existing generated Udon assets.");
            }
            if (refreshPrograms)
            {
                var compiler = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a=>a.GetType("UdonSharp.Compiler.UdonSharpCompilerV1")).FirstOrDefault(t=>t!=null);
                var wait=compiler?.GetMethods(flags).FirstOrDefault(m=>m.Name=="WaitForCompile" && m.GetParameters().Length==0);
                if (wait!=null) wait.Invoke(null,null);
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            }
            return missing.Count!=0;
        }

        internal static void VerifyInstalledPrograms()
        {
            var expected = new List<Type>(Unreal2UnityPickupImporter.Programs);
            expected.Add(typeof(Unreal2UnityPortal));
            foreach (var type in expected)
            {
                string prefix=type==typeof(Unreal2UnityPortal) ? "" : "Common/Runtime/";
                string path="Assets/Unreal2Unity/"+prefix+type.Name+".asset";
                var program=AssetDatabase.LoadAssetAtPath<UdonSharpProgramAsset>(path);
                if (!program || !program.sourceCsScript || program.sourceCsScript.GetClass()!=type)
                    throw new InvalidOperationException("Invalid Udon program for "+type.Name+" at "+path);
                var guid=AssetDatabase.AssetPathToGUID(path);
                string generated="Assets/SerializedUdonPrograms/"+guid+".asset";
                var asset=AssetDatabase.LoadMainAssetAtPath(generated);
                if (!asset && File.Exists(generated))
                {
                    AssetDatabase.ImportAsset(generated,ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                    asset=AssetDatabase.LoadMainAssetAtPath(generated);
                }
                if (!asset)
                    throw new InvalidOperationException("Missing serialized Udon program for "+type.Name+" at "+generated);
            }
            Debug.Log("[Face5.8] Verified "+expected.Count+" serialized Udon assets.");
        }

        static void FinishInteractions(GameObject root, Scene scene, MeshCollider[] floors, int attempts)
        {
            if (!root || !root.scene.isLoaded || EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || attempts<2)
            {
                EditorApplication.delayCall += () => FinishInteractions(root,scene,floors,attempts+1);
                return;
            }
            try
            {
                Unreal2UnityPickupImporter.Install(root,scene);
                var group = root.transform.Find("Teleporters");
                int linked = group && scene.teleporters!=null ? Link(group,scene,floors) : 0;
                EditorSceneManager.MarkSceneDirty(root.scene);
                Debug.Log(Prefix + $"Linked {linked}/{scene.teleporters?.Length ?? 0} teleporter entrances. Save the scene.",root);
            }
            catch (Exception e)
            {
                Debug.LogError(Prefix + "Interaction programs need review. After UdonSharp compiles, rerun Upgrade selected VRChat level. " + e,root);
            }
        }

        static bool FindLanding(Vector3 origin, MeshCollider[] floors, out Vector3 point)
        {
            if (Unreal2UnityVRChatImporter.ClearLanding(origin,floors,out point)) return true;
            for (int ring=1;ring<=2;ring++)
                for (int i=0;i<8;i++)
                {
                    float a = i*Mathf.PI/4f;
                    var probe = origin + new Vector3(Mathf.Sin(a),0,Mathf.Cos(a))*(.2f*ring);
                    if (Unreal2UnityVRChatImporter.ClearLanding(probe,floors,out point) &&
                        Mathf.Abs(point.y-origin.y) <= .12f) return true;
                }
            return false;
        }

        internal static int Link(Transform group, Scene scene, MeshCollider[] floors,bool keepLinked=false)
        {
            var entries = scene.teleporters;
            var markers = new Dictionary<TeleDef,Transform>();
            var exits = new Dictionary<TeleDef,Transform>();
            var valid = new Dictionary<TeleDef,TeleDef>();
            var gates = new Dictionary<TeleDef,Unreal2UnityPortal>();
            float drop = 96f / (scene.meta.uu_per_metre > 0 ? scene.meta.uu_per_metre : 43.33f);
            foreach (var entry in entries)
            {
                var matches = group.Cast<Transform>().Where(t => t.name == PadName(entry)).ToArray();
                if (matches.Length != 1)
                {
                    Debug.LogWarning(Prefix + "Missing or ambiguous marker for " + entry.name,group);
                    continue;
                }
                var marker = matches[0];
                if (!Floor(marker.position,floors,drop,out float y))
                {
                    Debug.LogWarning(Prefix + "No landing floor for " + entry.name,marker);
                    continue;
                }
                var origin = new Vector3(marker.position.x,y+.035f,marker.position.z);
                if (!FindLanding(origin,floors,out Vector3 safe))
                {
                    Debug.LogWarning(Prefix + "No clear landing near " + entry.name + ". Review manually.",marker);
                    continue;
                }
                markers.Add(entry,marker);
                var exit = Child(marker,"Landing");
                if (!exit)
                {
                    exit = Create(marker,"Landing");
                    exit.position = safe;
                }
                exits.Add(entry,exit);
            }
            foreach (var entry in markers.Keys)
            {
                if (entry.disabled || string.IsNullOrWhiteSpace(entry.url)) continue;
                var actor = scene.actors?.FirstOrDefault(a => a.name == entry.name);
                string enabled = actor?.props?.bEnabled;
                if (enabled=="0" || string.Equals(enabled,"false",StringComparison.OrdinalIgnoreCase)) continue;
                var matches = entries.Where(t => t != entry && string.Equals(t.tag?.Trim(),entry.url.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1 || !markers.ContainsKey(matches[0]))
                {
                    Debug.LogWarning(Prefix + "No unique local destination for " + entry.name + " → " + entry.url,markers[entry]);
                    continue;
                }
                valid.Add(entry,matches[0]);
            }
            foreach (var entry in valid.Keys.Union(valid.Values))
            {
                var marker = markers[entry];
                var gate = Child(marker,"VRChat Trigger");
                if (!gate)
                {
                    gate = Create(marker,"VRChat Trigger");
                    gate.position = new Vector3(marker.position.x,exits[entry].position.y,marker.position.z);
                }
                var trigger = gate.GetComponent<BoxCollider>();
                if (!trigger)
                {
                    trigger = Undo.AddComponent<BoxCollider>(gate.gameObject);
                    trigger.isTrigger = true;
                    float width = entry.radius > 0 ? entry.radius*2f : .95f;
                    float height = entry.height > 0 ? entry.height : 1.8f;
                    trigger.size = new Vector3(width,height,width);
                    trigger.center = Vector3.up * (height*.5f-.04f);
                }
                var portal = gate.GetComponent<Unreal2UnityPortal>();
                if (!portal) portal = gate.gameObject.AddUdonSharpComponent<Unreal2UnityPortal>();
                if (!portal) throw new InvalidOperationException("Cannot attach the UdonSharp portal to " + marker.name);
                gates.Add(entry,portal);
            }
            foreach (var pair in valid)
            {
                var portal = gates[pair.Key];
                if(keepLinked && portal.destination && portal.landing) continue;
                Undo.RecordObject(portal,Label);
                portal.destination = gates[pair.Value];
                portal.landing = exits[pair.Value];
                EditorUtility.SetDirty(portal);
                UdonSharpEditorUtility.CopyProxyToUdon(portal);
            }
            return valid.Count;
        }
#endif
    }
}
#endif

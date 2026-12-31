#if UNITY_EDITOR && UDON
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UdonSharp;
using UdonSharpEditor;
using VRC.SDKBase;
using VRC.SDK3.Components;
using TMPro;

namespace Unreal2Unity
{
    internal static class Unreal2UnityPickupImporter
    {
        const string Root="Assets/Unreal2Unity/Common/";
        const string UndoLabel="Set up item mechanics";
        internal static readonly Type[] Programs = { typeof(UT99Vitals),typeof(UT99Ammo),typeof(UT99Powerups),
            typeof(UT99Match),typeof(UT99ArenaEntry),typeof(UT99TestBot),typeof(UT99Player),typeof(UT99Pickup),typeof(UT99TestStation),typeof(UT99AutoPickup),typeof(UT99DesktopHUD) };

        [Serializable] class Rule
        {
            public string name,kind,pool;
            public int amount,cap,percent;
            public float duration,respawn;
        }
        [Serializable] class Collection { public Rule[] items; }

        static Dictionary<string,Rule> Load(out SortedDictionary<string,int> limits)
        {
            limits=new SortedDictionary<string,int>(StringComparer.Ordinal);
            var items=new Dictionary<string,Rule>(StringComparer.OrdinalIgnoreCase);
            foreach (var filename in new[]{"Health","Armor","Ammo","Powerups","Weapons","Extras"})
            {
                var path=Root+"Items/"+filename+".json";
                var rules=JsonUtility.FromJson<Collection>(File.ReadAllText(path));
                if (rules?.items==null) throw new InvalidDataException("Missing items in "+path);
                foreach (var rule in rules.items)
                {
                    if (string.IsNullOrWhiteSpace(rule.name) || !(rule.respawn>0) || float.IsInfinity(rule.respawn) ||
                        (rule.kind!="unlimited" && rule.amount<1) ||
                        !new[]{"ammo","weapon","health","armor","boots","amp","unlimited","stealth"}.Contains(rule.kind) ||
                        ((rule.kind=="amp" || rule.kind=="stealth") && !(rule.duration>0)) ||
                        (rule.kind=="health" && rule.cap<1) ||
                        (rule.kind=="armor" && (rule.percent<1 || rule.percent>100)) ||
                        ((rule.kind=="ammo" || rule.kind=="weapon") && string.IsNullOrEmpty(rule.pool)))
                        throw new InvalidDataException("Invalid rule in "+path+" for "+rule.name);
                    items.Add(rule.name,rule);
                    if (rule.kind=="ammo")
                    {
                        if (rule.cap<=0 || (limits.TryGetValue(rule.pool,out int cap) && cap!=rule.cap))
                            throw new InvalidDataException("Invalid or conflicting capacity for "+rule.pool);
                        limits[rule.pool]=rule.cap;
                    }
                }
            }
            foreach (var r in items.Values)
                if (r.kind=="weapon" && !limits.ContainsKey(r.pool))
                    throw new InvalidDataException("No ammo pool for "+r.name);
            return items;
        }

        static GameObject Group(Transform parent,string name,bool label=false)
        {
            Transform old=parent.Find(name);
            if (old) return old.gameObject;
            var go=label ? new GameObject(name,typeof(RectTransform)) : new GameObject(name);
            go.transform.SetParent(parent,false);
            Undo.RegisterCreatedObjectUndo(go,UndoLabel);
            return go;
        }

        static T Attach<T>(GameObject go) where T:UdonSharpBehaviour
        {
            var component=go.GetComponent<T>();
            if (!component) component=go.AddUdonSharpComponent<T>();
            if (!component) throw new InvalidOperationException("Failed to install "+typeof(T).Name+" on "+go.name);
            Undo.RecordObject(component,UndoLabel);
            return component;
        }

        internal static void Save(UdonSharpBehaviour program)
        {
            EditorUtility.SetDirty(program);
            UdonSharpEditorUtility.CopyProxyToUdon(program);
        }

        static TextMeshPro Label(Transform parent,string name,string value)
        {
            var textGo=Group(parent,name,true);
            var existing=textGo.GetComponent<TextMeshPro>();
            if (existing) return existing;
            var text=Undo.AddComponent<TextMeshPro>(textGo);
            text.rectTransform.sizeDelta=new Vector2(1.6f,.38f);
            text.fontSize=.39f;
            text.alignment=TextAlignmentOptions.Center;
            text.color=new Color(.85f,1f,.95f);
            if (text.font) text.outlineWidth=.22f;
            text.text=value;
            text.richText=false;
            if (!text.font) Debug.LogWarning("[UT99] Assign a TMP font for pickup feedback.",text);
            return text;
        }

        const string DesktopCommand="Install desktop HUD and auto pickups";
        static bool waiting;

        static string FindManifest(GameObject root)
        {
            var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in root.transform.Find("Geometry").GetComponentsInChildren<MeshFilter>(true))
            {
                if (!f.sharedMesh) continue;
                string path=AssetDatabase.GetAssetPath(f.sharedMesh);
                if (!path.StartsWith("Assets/Unreal2Unity/",StringComparison.OrdinalIgnoreCase)) continue;
                var dir=Directory.GetParent(path);
                if (dir==null || dir.Parent==null || !dir.Name.StartsWith("Generated",StringComparison.Ordinal)) continue;
                string candidate=Path.Combine(dir.Parent.FullName,"scene.json");
                if (File.Exists(candidate)) found.Add(candidate);
            }
            if (found.Count==1) return found.Single();
            string selected=EditorUtility.OpenFilePanel("Select this map's scene.json",Application.dataPath,"json");
            if (!string.IsNullOrEmpty(selected) && !Path.GetFullPath(selected).Replace('\\','/').StartsWith(
                Application.dataPath.Replace('\\','/')+"/",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Select a scene.json inside this project.");
            return selected;
        }

        static void UpgradeInventory()
        {
            if (waiting) { Debug.Log("[UT99] Waiting for UdonSharp compilation."); return; }
            var root=Selection.activeTransform;
            while (root && (!root.Find("Geometry") || !root.Find("Pickups"))) root=root.parent;
            if (!root || EditorApplication.isPlayingOrWillChangePlaymode ||
                root.gameObject.scene!=UnityEngine.SceneManagement.SceneManager.GetActiveScene())
                throw new InvalidOperationException("Exit Play mode and select the imported UnrealLevel root.");
            string path=FindManifest(root.gameObject);
            if (string.IsNullOrEmpty(path)) return;
            var data=JsonUtility.FromJson<Scene>(File.ReadAllText(path));
            var markers=root.Find("Pickups");
            if (data?.meta==null || data.pickups==null || data.pickups.Length==0)
                throw new InvalidDataException("No pickup placements in this scene.json.");
            var names=new HashSet<string>(markers.Cast<Transform>().Select(t=>t.name),StringComparer.Ordinal);
            int matches=data.pickups.Count(i=>names.Contains(i.name));
            if (matches*2<=data.pickups.Length || matches*2<=names.Count)
                throw new InvalidDataException("Pickup names do not match this scene. Check the selected level and its scene.json.");
            Unreal2UnityHudImporter.Validate();
            var autoClasses=AutomaticClasses();
            int count=data.pickups.Count(i=>autoClasses.Contains(i.@class));
            if (!EditorUtility.DisplayDialog(DesktopCommand,data.meta.source+"  /  "+root.name+"\n\n"+
                count+" automatic item placements. Walk over weapons to collect them. This replaces generated consumable physics and installs the desktop and headset HUDs. Save a scene copy first.","Install","Cancel")) return;
            if (Unreal2UnityInteractionImporter.EnsurePrograms(true,false))
            {
                waiting=true;
                var level=root.gameObject;
                EditorApplication.delayCall+=()=>FinishInventory(level,data,0);
                Debug.Log("[UT99] Creating shared programs. Wait for the HUD installation summary.",level);
            }
            else FinishInventory(root.gameObject,data,2);
        }

        static void FinishInventory(GameObject level,Scene data,int wait)
        {
            if (!level || !level.scene.isLoaded || EditorApplication.isPlayingOrWillChangePlaymode ||
                level.scene!=UnityEngine.SceneManagement.SceneManager.GetActiveScene())
            {
                waiting=false;
                Debug.LogWarning("[UT99] Scene changed. Run the desktop HUD command again in Edit mode.");
                return;
            }
            if (EditorApplication.isCompiling || EditorApplication.isUpdating || wait<2)
            {
                EditorApplication.delayCall+=()=>FinishInventory(level,data,wait+1);
                return;
            }
            waiting=false;
            Undo.IncrementCurrentGroup();
            int group=Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(DesktopCommand);
            try
            {
                Physics.SyncTransforms();
                var floors=level.transform.Find("Geometry").GetComponentsInChildren<MeshCollider>().Where(
                    f=>f.enabled && !f.isTrigger && f.sharedMesh).ToArray();
                Unreal2UnityInteractionImporter.Pickups(level.transform.Find("Pickups"),data.pickups,floors);
                Install(level,data);
                EditorSceneManager.MarkSceneDirty(level.scene);
                Undo.CollapseUndoOperations(group);
            }
            catch (Exception e)
            {
                Undo.RevertAllDownToGroup(group);
                Debug.LogError("[UT99] HUD upgrade failed. Check the first Console error, then rerun the desktop HUD command. "+e,level);
            }
        }

        internal static HashSet<string> AutomaticClasses()
        {
            return new HashSet<string>(Load(out _).Values.Where(r=>r.kind!="weapon" && r.kind!="unlimited").Select(r=>r.name),StringComparer.OrdinalIgnoreCase);
        }

        static bool Automatic(GameObject go,Rule rule,UT99Player player)
        {
            var current=go.GetComponent<UT99AutoPickup>();
            var old=go.GetComponent<UT99Pickup>();
            var grab=go.GetComponent<VRC_Pickup>();
            var sync=go.GetComponent<VRCObjectSync>();
            var body=go.GetComponent<Rigidbody>();
            var box=go.GetComponent<BoxCollider>();
            if (!Unreal2UnityInteractionImporter.ModelBounds(go.transform,out var bounds))
            {
                Debug.LogWarning("[UT99] Skipped empty pickup marker "+go.name,go);
                return false;
            }
            if (go.GetComponentsInChildren<Collider>(true).Any(c=>c!=box) ||
                go.GetComponentsInChildren<Rigidbody>(true).Any(b=>b!=body) ||
                go.GetComponentsInChildren<VRC_Pickup>(true).Any(p=>p!=grab) ||
                go.GetComponentsInChildren<VRCObjectSync>(true).Any(s=>s!=sync) ||
                (old && ((old.inventory && old.inventory!=player))) ||
                (!old && !current && (grab || sync || body || box) && !(grab && sync && body && box &&
                    !box.isTrigger && go.GetComponentsInChildren<MeshFilter>(true).Any(f=>
                        AssetDatabase.GetAssetPath(f.sharedMesh).StartsWith("Assets/Unreal2Unity/",StringComparison.OrdinalIgnoreCase) &&
                        AssetDatabase.GetAssetPath(f.sharedMesh).EndsWith(".obj",StringComparison.OrdinalIgnoreCase)))))
            {
                Debug.LogWarning("[UT99] Preserved nonstandard physics on "+go.name+". Inspect this actor.",go);
                return false;
            }
            if (old)
            {
                var backing=UdonSharpEditorUtility.GetBackingUdonBehaviour(old);
                if (!backing) throw new InvalidOperationException("Cannot identify old pickup program on "+go.name);
                Undo.DestroyObjectImmediate(backing);
                if (old) Undo.DestroyObjectImmediate(old);
            }
            if (grab) Undo.DestroyObjectImmediate(grab);
            if (sync) Undo.DestroyObjectImmediate(sync);
            if (body) Undo.DestroyObjectImmediate(body);
            if (go.GetComponent<VRC_Pickup>() || go.GetComponent<VRCObjectSync>() || go.GetComponent<Rigidbody>())
                throw new InvalidOperationException("Could not remove grab physics on "+go.name);
            Undo.RecordObject(go,UndoLabel);
            go.layer=0;
            if (!box) box=Undo.AddComponent<BoxCollider>(go);
            Undo.RecordObject(box,UndoLabel);
            if (!current)
            {
                box.center=bounds.center;
                box.size=Vector3.Max(bounds.size,new Vector3(.58f,.82f,.58f));
            }
            box.enabled=true;
            box.isTrigger=true;
            var item=Attach<UT99AutoPickup>(go);
            item.triggerZone=box;
            item.inventory=player;
            item.itemName=rule.name;
            item.kind=rule.kind;
            item.amount=rule.amount;
            item.cap=rule.cap;
            item.slot=Array.IndexOf(player.ammo.pools,rule.pool);
            item.percent=rule.percent;
            item.duration=rule.duration;
            item.respawn=rule.respawn;
            item.visuals=go.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled).Cast<Renderer>().ToArray();
            if (item.visuals.Length==0 || (rule.kind=="ammo" && item.slot<0))
                throw new InvalidDataException("Missing pickup mesh or ammo pool for "+go.name);
            Save(item);
            if (go.GetComponent<UT99Pickup>() || !box.isTrigger || !UdonSharpEditorUtility.GetBackingUdonBehaviour(item))
                throw new InvalidOperationException("Check pickup program and trigger on "+go.name);
            return true;
        }

        static string WeaponTitle(string name)
        {
            switch (name.ToLowerInvariant())
            {
                case "ut_eightball": return "Rocket launcher";
                case "warheadlauncher": return "Redeemer";
                case "ut_flakcannon": return "Flak cannon";
                case "ut_biorifle": return "Bio rifle";
                case "sniperrifle": return "Sniper rifle";
                case "shockrifle": return "Shock rifle";
                case "supershockrifle": return "Super shock";
                case "minigun2": return "Minigun";
                case "pulsegun": return "Pulse gun";
                case "impacthammer": return "Impact hammer";
                case "doubleenforcer": return "Dual enforcers";
                default: return name;
            }
        }

        [Serializable] class WeaponBaseline { public WeaponBaselineEntry[] weapons; }
        [Serializable] class WeaponBaselineEntry { public string name; public WeaponDefaults defaults; public ProjectileDefaults ProjectileClass, AltProjectileClass; }
        [Serializable] class WeaponDefaults { public string FireSound, AltFireSound, MuzzleFlashMesh, PlayerViewMesh, ThirdPersonMesh, PickupViewMesh; }
        [Serializable] class ProjectileDefaults { public string Mesh; public float speed, Damage, DrawScale, LifeSpan; }
        static void CheckModel(string mesh,string purpose)
        {
            var path=Root+"WeaponBaseline/Botpack/Models/"+mesh+".obj";
            var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if(!prefab) throw new InvalidDataException("Missing "+purpose+" model "+path);
            var pieces=prefab.GetComponentsInChildren<MeshFilter>(true);
            if(!pieces.Any(f=>f.sharedMesh && f.sharedMesh.vertexCount>=3 && f.sharedMesh.bounds.size.sqrMagnitude>1e-12f))
                throw new InvalidDataException("Empty "+purpose+" model "+path);
        }
        static void CheckArsenal()
        {
            string path=Root+"WeaponBaseline/Botpack/weapon-baseline.json";
            var data=JsonUtility.FromJson<WeaponBaseline>(File.ReadAllText(path));
            if(data?.weapons==null || data.weapons.Length!=12) throw new InvalidDataException("Expected the 12 catalog weapons");
            foreach(var weapon in data.weapons) {
                var d=weapon.defaults;
                CheckModel((weapon.name.Equals("Enforcer",StringComparison.OrdinalIgnoreCase)?"":"FW54_")+d.PlayerViewMesh,weapon.name+" ready");
                CheckModel(d.ThirdPersonMesh,weapon.name+" hand");
                CheckModel(d.PickupViewMesh,weapon.name+" pickup");
                if(!string.IsNullOrEmpty(d.MuzzleFlashMesh)) CheckModel(d.MuzzleFlashMesh,weapon.name+" flash");
                foreach(var fx in new[]{weapon.ProjectileClass,weapon.AltProjectileClass}) {
                    if(fx!=null && !string.IsNullOrEmpty(fx.Mesh)) CheckModel(fx.Mesh,weapon.name+" effect");
                }
                Debug.Log("[Face5.8] Verified "+weapon.name+" ready, hand, pickup and referenced effect geometry");
            }
        }
        static void ApplyOriginalEffects(UT99Pickup obj)
        {
            string dir=Root+"WeaponBaseline/Botpack/";
            string report=dir+"weapon-baseline.json";
            if(!File.Exists(report)) throw new FileNotFoundException(report);
            var data=JsonUtility.FromJson<WeaponBaseline>(File.ReadAllText(report));
            var entry=data?.weapons?.FirstOrDefault(x=>string.Equals(x.name,obj.itemName,StringComparison.OrdinalIgnoreCase));
            if(entry==null) throw new InvalidDataException("Missing weapon properties "+obj.itemName);
            var projectile=entry.ProjectileClass;
            var alternate=entry.AltProjectileClass;
            string key=obj.itemName.ToLowerInvariant();
            obj.rockets=Array.Empty<GameObject>(); obj.grenades=Array.Empty<GameObject>(); obj.bursts=Array.Empty<GameObject>();
            obj.launcher=key=="ut_eightball";
            bool shock=key=="shockrifle";
            obj.altSpeed=shock ? 19f : 0f;
            obj.altDamage=shock ? 55 : obj.shotDamage;
            if(shock) {
                obj.shotLine.startColor=new Color(.65f,.32f,1);
                obj.shotLine.endColor=new Color(.32f,.64f,1);
                obj.projectileVisual=Effect(obj.transform,"Projectile",.17f,new Color(.35f,.2f,1));
            }
            if(obj.projectileSpeed>0 && projectile!=null)
            {
                float limit=key=="warheadlauncher" ? .65f : key=="ut_eightball" ? .30f : .18f;
                string mesh=projectile.Mesh;
                if(obj.launcher) {
                    if(string.IsNullOrEmpty(mesh) || !(projectile.DrawScale>0) || !(projectile.speed>0) ||
                       !(projectile.LifeSpan>0) || alternate==null || string.IsNullOrEmpty(alternate.Mesh) || !(alternate.DrawScale>0))
                        throw new InvalidDataException("Missing original rocket or grenade properties");
                    mesh="FW54_"+mesh;
                    obj.shotRange=projectile.LifeSpan*projectile.speed/43.33f;
                }
                if(projectile.speed>0) obj.projectileSpeed=projectile.speed/43.33f;
                if(projectile.Damage>0 && (obj.launcher || key=="pulsegun" || key=="ut_biorifle"))
                    obj.shotDamage=Mathf.RoundToInt(projectile.Damage);
                if(!string.IsNullOrEmpty(mesh))
                    obj.projectileVisual=OriginalEffect(obj.projectileVisual,mesh,dir,projectile.DrawScale,limit);
                else if(key=="pulsegun")
                    obj.projectileVisual=Effect(obj.transform,"Projectile",.083f,Color.green);
                else if(key=="ut_flakcannon")
                    obj.projectileVisual=Effect(obj.transform,"Projectile",.045f,new Color(1,.55f,.1f));
            }
            if(obj.launcher) {
                if(projectile==null) throw new InvalidDataException("Missing rocket data");
                var grenade=OriginalEffect(Effect(obj.transform,"Grenade",.1f,Color.gray),alternate.Mesh,dir,alternate.DrawScale,.18f);
                obj.rockets=Pool(obj.projectileVisual,12);
                obj.grenades=Pool(grenade,12);
                obj.bursts=Pool(obj.impactVisual,12);
            }
            if(key=="ut_flakcannon" && alternate!=null && !string.IsNullOrEmpty(alternate.Mesh)) {
                obj.altVisual=OriginalEffect(Effect(obj.transform,"Flak shell",.1f,Color.red),alternate.Mesh,dir,alternate.DrawScale,.14f);
                obj.altSpeed=18; obj.altDamage=75;
            }
            if(entry.defaults!=null)
            {
                var flash=OriginalEffect(obj.muzzleVisual,entry.defaults.MuzzleFlashMesh,dir,0,.09f);
                if(flash) obj.muzzleVisual=flash;
                obj.primaryAudio=OriginalAudio(obj,entry.defaults.FireSound,dir,"Primary audio");
                obj.alternateAudio=OriginalAudio(obj,entry.defaults.AltFireSound,dir,"Alternate audio");
            }
        }
        static GameObject[] Pool(GameObject original,int count)
        {
            var items=new GameObject[count];
            items[0]=original;
            for(int i=1;i<count;i++) {
                items[i]=UnityEngine.Object.Instantiate(original,original.transform.parent,false);
                items[i].name=original.name+" "+i;
            }
            return items;
        }
        static GameObject OriginalEffect(GameObject previous,string mesh,string dir,float drawScale,float maximum)
        {
            if(string.IsNullOrEmpty(mesh)) return null;
            var asset=AssetDatabase.LoadAssetAtPath<GameObject>(dir+"Models/"+mesh+".obj");
            if(!asset) throw new InvalidDataException("Missing original effect mesh "+mesh);
            var root=new GameObject(previous.name);
            root.transform.SetParent(previous.transform.parent,false);
            root.transform.localPosition=previous.transform.localPosition;
            var model=(GameObject)PrefabUtility.InstantiatePrefab(asset,root.transform);
            model.transform.localRotation=Quaternion.identity;
            ApplyStarterMaterials(model,dir+"catalog.json");
            var size=Measure(model).size;
            float native=Mathf.Max(size.x,size.y,size.z);
            float length=drawScale>0 ? Mathf.Min(maximum,native*drawScale) : Mathf.Min(maximum,native);
            if(drawScale<=0) Debug.Log("[Face5.8] "+mesh+" has no actor scale, applying "+maximum+" m visual limit");
            FitWeapon(model,length,Vector3.zero);
            var bounds=Measure(model);
            if(!(bounds.size.magnitude>0) || Mathf.Max(bounds.size.x,bounds.size.y,bounds.size.z)>maximum+.001f)
                throw new InvalidDataException("Effect bounds failed for "+mesh);
            foreach(var part in model.GetComponentsInChildren<Transform>(true)) part.gameObject.layer=0;
            Debug.Log($"[Face5.8] {mesh} raw {native:F4} draw scale {drawScale:F4} fitted {length:F4} m");
            Undo.RegisterCreatedObjectUndo(root,UndoLabel);
            Undo.DestroyObjectImmediate(previous);
            root.SetActive(false);
            return root;
        }
        static AudioSource OriginalAudio(UT99Pickup obj,string sound,string dir,string name)
        {
            if(string.IsNullOrEmpty(sound)) return null;
            var matches=Directory.GetFiles(dir+"Audio","*",SearchOption.AllDirectories).Where(x=>string.Equals(Path.GetFileNameWithoutExtension(x),sound,StringComparison.OrdinalIgnoreCase) && !x.EndsWith(".meta")).ToArray();
            if(matches.Length!=1) { Debug.LogWarning("[UT99] Using substitute for missing or ambiguous sound "+sound); return null; }
            var clip=AssetDatabase.LoadAssetAtPath<AudioClip>(matches[0].Replace('\\','/'));
            if(!clip) { Debug.LogWarning("[UT99] Cannot import sound "+sound); return null; }
            var go=Group(obj.transform,name); var source=go.GetComponent<AudioSource>();
            if(!source) source=Undo.AddComponent<AudioSource>(go);
            source.clip=clip; source.playOnAwake=false; source.spatialBlend=0; return source;
        }
        static void ConfigureWeapon(UT99Pickup obj)
        {
            bool calibrated=obj.muzzle!=null;
            var savedDesktop=obj.desktopOffset; var savedVR=obj.vrOffset;
            obj.desktopOffset=new Vector3(.24f,-.23f,.48f);
            obj.vrOffset=new Vector3(0,-.04f,.12f);
            obj.shotDamage=25; obj.fireInterval=.3f; obj.shotRange=80; obj.projectileSpeed=0;
            switch(obj.itemName.ToLowerInvariant())
            {
                case "ut_eightball": obj.desktopOffset=new Vector3(.38f,-.35f,.65f); obj.shotDamage=100; obj.projectileSpeed=18; obj.fireInterval=.8f; break;
                case "shockrifle": obj.shotDamage=40; obj.fireInterval=.7f; break;
                case "supershockrifle": obj.shotDamage=100; obj.fireInterval=.8f; break;
                case "impacthammer": obj.shotDamage=60; obj.shotRange=1.6f; obj.fireInterval=.7f; break;
                case "translocator": obj.projectileSpeed=15; obj.shotRange=25; obj.fireInterval=.5f; break;
                case "sniperrifle": obj.shotDamage=67; obj.fireInterval=1; break;
                case "warheadlauncher": obj.shotDamage=200; obj.projectileSpeed=10; obj.fireInterval=2; break;
                case "pulsegun": case "ripper": case "ut_flakcannon": case "ut_biorifle": obj.projectileSpeed=20; break;
                case "minigun2": obj.shotDamage=12; obj.fireInterval=.12f; break;
                case "chainsaw": obj.shotRange=1.6f; obj.fireInterval=.15f; break;
            }
            var line=Group(obj.transform,"Shot tracer").GetComponent<LineRenderer>();
            if (!line) line=Undo.AddComponent<LineRenderer>(obj.transform.Find("Shot tracer").gameObject);
            line.useWorldSpace=true; line.positionCount=2; line.startWidth=.025f; line.endWidth=.015f;
            line.startColor=Color.yellow; line.endColor=Color.red; line.enabled=false;
            var shader=Shader.Find("Sprites/Default");
            if (shader)
            {
                const string path=Root+"UT99Tracer.mat";
                var mat=AssetDatabase.LoadAssetAtPath<Material>(path);
                if (!mat) { mat=new Material(shader); AssetDatabase.CreateAsset(mat,path); }
                line.sharedMaterial=mat;
            }
            obj.shotLine=line;
            string[] groups={"impacthammer","enforcer","ut_biorifle","shockrifle","pulsegun","ripper","minigun2","ut_flakcannon","ut_eightball","sniperrifle","warheadlauncher"};
            obj.weaponGroup=Array.IndexOf(groups,obj.itemName.ToLowerInvariant())+1;
            if(obj.itemName.Equals("SuperShockRifle",StringComparison.OrdinalIgnoreCase)) obj.weaponGroup=4;
            if(obj.itemName.Equals("DoubleEnforcer",StringComparison.OrdinalIgnoreCase)) obj.weaponGroup=2;
            if(obj.itemName.Equals("Chainsaw",StringComparison.OrdinalIgnoreCase)) obj.weaponGroup=1;
            obj.muzzle=Group(obj.transform,"Muzzle").transform; if(!calibrated) obj.muzzle.localPosition=new Vector3(0,0,.35f);
            if(calibrated) { obj.desktopOffset=savedDesktop; obj.vrOffset=savedVR; }
            obj.muzzleVisual=Effect(obj.muzzle,"Flash",.08f,Color.yellow);
            obj.projectileVisual=Effect(obj.transform,"Projectile",.12f,obj.itemName=="Translocator"?Color.cyan:Color.red);
            obj.impactVisual=Effect(obj.transform,"Impact",obj.weaponGroup==9 ? .42f : .065f,new Color(1,.52f,.1f));
            if(obj.weaponGroup==1) { obj.shotLine.gameObject.SetActive(false); obj.muzzleVisual.transform.localScale=Vector3.one*.035f; }
            ApplyOriginalEffects(obj);
            var effects=Group(obj.inventory.transform,"World effects").transform;
            foreach(var fx in obj.transform.GetComponentsInChildren<Transform>(true).Where(t=>t.parent==obj.transform &&
                (t.name.StartsWith("Projectile") || t.name.StartsWith("Grenade") || t.name.StartsWith("Impact") || t.name=="Flak shell")).ToArray()) {
                fx.SetParent(effects,false);
                fx.name=obj.itemName+" "+fx.name;
            }

        }
        static GameObject Effect(Transform parent,string name,float size,Color color)
        {
            var old=parent.Find(name); if(old) Undo.DestroyObjectImmediate(old.gameObject);
            var go=GameObject.CreatePrimitive(PrimitiveType.Sphere); Undo.RegisterCreatedObjectUndo(go,UndoLabel);
            go.name=name; go.transform.SetParent(parent,false); go.transform.localScale=Vector3.one*size;
            Undo.DestroyObjectImmediate(go.GetComponent<Collider>());
            var shader=Shader.Find("Unlit/Color"); if(!shader) throw new InvalidOperationException("Missing effect shader");
            string path=Root+"UT99Effect"+ColorUtility.ToHtmlStringRGB(color)+".mat";
            var mat=AssetDatabase.LoadAssetAtPath<Material>(path); if(!mat) { mat=new Material(shader); mat.color=color; AssetDatabase.CreateAsset(mat,path); }
            go.GetComponent<Renderer>().sharedMaterial=mat; go.SetActive(false); return go;
        }
        [Serializable] class StarterViews { public string PlayerViewMesh, PickupViewMesh, ThirdPersonMesh; }
        [Serializable] class StarterEntry { public string @class, mesh; public StarterViews views; public float draw_scale; }
        [Serializable] class StarterCatalog { public StarterEntry[] inventory; public SharedReference[] common_assets; }

        static string StarterModelPath(string name, out string catalogPath, bool third=false)
        {
            catalogPath=null;
            var matches=new List<string>();
            var sources=new List<string>();
            var aliases=new[]{name};
            var preferred=Root+"WeaponBaseline/Botpack/catalog.json";
            var files=File.Exists(preferred)?new[]{preferred}:Directory.GetFiles(Root,"catalog.json",SearchOption.AllDirectories).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
            foreach (var file in files)
            {
                var catalog=JsonUtility.FromJson<StarterCatalog>(File.ReadAllText(file));
                if (catalog?.inventory==null) continue;
                foreach (var entry in catalog.inventory)
                {
                    if (!aliases.Contains(entry.@class,StringComparer.OrdinalIgnoreCase)) continue;
                    bool usePose=File.Exists(preferred) && !third && !name.Equals("Enforcer",StringComparison.OrdinalIgnoreCase);
                    var meshNames=third ? new[]{entry.views?.ThirdPersonMesh} : new[]{entry.views?.PlayerViewMesh};
                    foreach (var meshName in meshNames)
                    {
                        if (string.IsNullOrEmpty(meshName)) continue;
                        string key="Models/"+(usePose?"FW54_":"")+meshName+".obj";
                        var binding=catalog.common_assets?.FirstOrDefault(x=>string.Equals(x.key,key,StringComparison.OrdinalIgnoreCase));
                        string path=binding!=null ? "Assets/Unreal2Unity/"+binding.path : Path.Combine(Path.GetDirectoryName(file),key).Replace('\\','/');
                        if (!AssetDatabase.LoadAssetAtPath<GameObject>(path)) continue;
                        matches.Add(path); sources.Add(file); break;
                    }
                }
            }
            if (matches.Distinct(StringComparer.OrdinalIgnoreCase).Count()>1)
                throw new InvalidDataException("[UT99] Ambiguous starter models for "+name+": "+string.Join(", ",matches));
            if (matches.Count==0)
                throw new FileNotFoundException("[UT99] No catalog model for "+name+". Verify the Botpack weapon catalog and Common model assets were imported.");
            catalogPath=sources[0];
            return matches[0];
        }

        static void InstallStarters(UT99Player player)
        {
            var names=new[]{"Enforcer","ImpactHammer","Translocator"};
            var paths=new string[3];
            var catalogs=new string[3];
            for(int i=0;i<3;i++) paths[i]=StarterModelPath(names[i],out catalogs[i]);
            int bullets=Array.IndexOf(player.ammo.pools,"Bullets");
            if (bullets<0) throw new InvalidDataException("[UT99] Missing Bullets ammo pool.");
            var group=Group(player.transform,"Starting weapons");
            player.starterWeapons=new UT99Pickup[3];
            for(int i=0;i<3;i++)
            {
                var go=Group(group.transform,names[i]); go.SetActive(true);
                var obj=Attach<UT99Pickup>(go); obj.localStarter=true; obj.inventory=player;
                obj.itemName=names[i]; obj.displayName=WeaponTitle(names[i]); obj.kind=i==0?"weapon":"unlimited";
                obj.slot=i==0?bullets:-1;
                var old=go.transform.Find("Model");
                if (old) Undo.DestroyObjectImmediate(old.gameObject);
                var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(paths[i]);
                var instance=(GameObject)PrefabUtility.InstantiatePrefab(prefab,go.transform);
                if (!instance) throw new InvalidOperationException("[UT99] Cannot instantiate "+paths[i]);
                instance.name="Model";
                Undo.RegisterCreatedObjectUndo(instance,UndoLabel);
                instance.transform.localPosition=Vector3.zero;
                instance.transform.localRotation=Quaternion.identity;
                ApplyStarterMaterials(instance,catalogs[i]);
                obj.weaponModel=instance.transform; ConfigureWeapon(obj); Save(obj); player.starterWeapons[i]=obj;
                obj.weaponModel.gameObject.SetActive(false);
                Debug.Log("[UT99] Starter model "+names[i]+" resolved to "+paths[i],go);
            }
            Save(player);
        }

        static void ApplyStarterMaterials(GameObject instance,string catalogPath)
        {
            var catalog=JsonUtility.FromJson<StarterCatalog>(File.ReadAllText(catalogPath));
            string directory=Path.GetDirectoryName(catalogPath).Replace('\\','/');
            string mtl=directory+"/Models/models.mtl";
            if (!File.Exists(mtl)) throw new FileNotFoundException("Missing starter material catalog",mtl);
            var materials=new Dictionary<string,Material>(StringComparer.OrdinalIgnoreCase);
            string name=null;
            var shader=Shader.Find("Standard");
            if (!shader) throw new InvalidOperationException("Missing Standard shader for starter materials.");
            const string folder=Root+"StarterMaterials";
            if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder(Root.TrimEnd('/'),"StarterMaterials");
            foreach(var line in File.ReadLines(mtl))
            {
                if (line.StartsWith("newmtl ")) name=line.Substring(7).Trim();
                if (name==null || !line.StartsWith("map_Kd ../")) continue;
                string key=line.Substring(10).Trim();
                var binding=catalog.common_assets?.FirstOrDefault(x=>string.Equals(x.key,key,StringComparison.OrdinalIgnoreCase));
                string path=binding!=null ? "Assets/Unreal2Unity/"+binding.path : directory+"/"+key;
                var texture=AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                if (!texture) continue;
                string asset=folder+"/"+AssetDatabase.AssetPathToGUID(path)+".mat";
                var mat=AssetDatabase.LoadAssetAtPath<Material>(asset);
                if (!mat) { mat=new Material(shader); mat.mainTexture=texture; AssetDatabase.CreateAsset(mat,asset); }
                materials[name]=mat;
            }
            foreach(var renderer in instance.GetComponentsInChildren<MeshRenderer>(true))
            {
                var slots=renderer.sharedMaterials;
                for(int i=0;i<slots.Length;i++)
                    if (slots[i] && materials.TryGetValue(slots[i].name,out var mat)) slots[i]=mat;
                    else Debug.LogWarning("[UT99] Unresolved starter material slot on "+renderer.name,renderer);
                renderer.sharedMaterials=slots;
            }
        }
        [MenuItem("Tools/Facing Worlds/Give all weapons (Play Mode)")]
        static void GiveAllWeapons()
        {
            var player=UnityEngine.Object.FindObjectOfType<UT99Player>();
            if(!Application.isPlaying || !player || player.inventoryWeapons==null || player.inventoryWeapons.Length!=12)
                throw new InvalidOperationException("Start Play mode in the 5.9 scene first.");
            var behaviour=UdonSharpEditorUtility.GetBackingUdonBehaviour(player);
            if(!behaviour) throw new InvalidOperationException("Missing inventory Udon behaviour");
            behaviour.SendCustomEvent(nameof(UT99Player._TestArsenal));
        }
        static UT99Pickup InventoryWeapon(UT99Player player,string name,Rule rule)
        {
            string catalog; string path=StarterModelPath(name,out catalog);
            var group=Group(player.transform,"Starting weapons");
            var holder=Group(group.transform,name); holder.SetActive(true);
            var obj=Attach<UT99Pickup>(holder); obj.localStarter=true; obj.inventory=player;
            obj.itemName=name; obj.displayName=WeaponTitle(rule.name); obj.kind=rule.kind;
            obj.slot=Array.IndexOf(player.ammo.pools,rule.pool);
            var old=holder.transform.Find("Model"); if(old) Undo.DestroyObjectImmediate(old.gameObject);
            var instance=(GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path),holder.transform);
            instance.name="Model"; Undo.RegisterCreatedObjectUndo(instance,UndoLabel);
            instance.transform.localPosition=Vector3.zero; instance.transform.localRotation=Quaternion.identity;
            ApplyStarterMaterials(instance,catalog); obj.weaponModel=instance.transform; ConfigureWeapon(obj);
            instance.SetActive(false); Save(obj); return obj;
        }
        internal static void Install(GameObject root,Scene scene)
        {
            var markers=root.transform.Find("Pickups");
            if (!markers || scene.pickups==null || scene.pickups.Length==0) return;
            Unreal2UnityHudImporter.Validate();
            CheckArsenal();
            var rules=Load(out var limits);
            var state=Group(root.transform,"Local Inventory");
            var previousEffects=state.transform.Find("World effects");
            if(previousEffects) Undo.DestroyObjectImmediate(previousEffects.gameObject);
            var player=Attach<UT99Player>(state);
            player.vitals=Attach<UT99Vitals>(state);
            player.ammo=Attach<UT99Ammo>(state);
            player.powers=Attach<UT99Powerups>(state);
            player.powers.inventory=player;
            player.ammo.pools=limits.Keys.ToArray();
            player.ammo.limits=limits.Values.ToArray();
            player.ammo.rounds=new int[limits.Count];
            var feedback=Label(state.transform,"Pickup feedback","");
            player.status=feedback;
            player.feedbackObject=feedback.gameObject;
            player.feedbackObject.SetActive(false);
            var hud=Attach<UT99DesktopHUD>(state);
            player.hud=hud;

            Save(player.vitals);
            Save(player.ammo);
            Save(player.powers);
            InstallStarters(player);
            Save(player);
            var weapons=new List<UT99Pickup>(player.starterWeapons);
            int count=0, automatic=0;
            var unsupported=new HashSet<string>();
            foreach (var item in scene.pickups)
            {
                var marker=markers.Cast<Transform>().FirstOrDefault(m=>m.name==item.name);
                if (!marker)
                {
                    Debug.LogWarning("[UT99] Missing pickup marker "+item.name,root);
                    continue;
                }
                var go=marker.gameObject;
                var pickup=go.GetComponent<VRC_Pickup>();
                var motion=go.GetComponent<VRCObjectSync>();
                var box=go.GetComponent<BoxCollider>();

                if (!rules.TryGetValue(item.@class,out Rule rule))
                {
                    unsupported.Add(item.@class);
                    continue;
                }
                if (rule.kind!="weapon" && rule.kind!="unlimited")
                {
                    if (Automatic(go,rule,player)) automatic++;
                    continue;
                }
                int index=weapons.FindIndex(w=>string.Equals(w.itemName,item.@class,StringComparison.OrdinalIgnoreCase));
                if(index<0)
                {
                    index=weapons.Count;
                    weapons.Add(InventoryWeapon(player,item.@class,rule));
                }
                if(!Automatic(go,rule,player)) continue;
                var automaticWeapon=go.GetComponent<UT99AutoPickup>(); automaticWeapon.weaponIndex=index; Save(automaticWeapon);
                count++;
            }
            foreach(var name in new[]{"UT_BioRifle","ShockRifle","PulseGun","Ripper","Minigun2","UT_FlakCannon","UT_Eightball","SniperRifle","WarheadLauncher"}) {
                if(weapons.Any(w=>string.Equals(w.itemName,name,StringComparison.OrdinalIgnoreCase))) continue;
                weapons.Add(InventoryWeapon(player,name,rules[name]));
            }
            player.inventoryWeapons=weapons.ToArray();
            InstallMatch(root,scene,player);
            Save(player);
            if (unsupported.Count>0) Debug.LogWarning("[UT99] Carry only, no effect rule: "+string.Join(", ",unsupported),root);
            Debug.Log($"[UT99] Desktop and headset HUDs installed. {automatic} automatic items, {count} configured weapons, {scene.pickups.Length-count-automatic} other or skipped. Save the scene. Press I in desktop Play mode for reserves.",root);
        }

        static Bounds Measure(GameObject instance)
        {
            var parts=instance.GetComponentsInChildren<MeshRenderer>(true);
            if(parts.Length==0) throw new InvalidDataException("Weapon has no renderers: "+instance.name);
            var bounds=parts[0].bounds;
            foreach(var part in parts) {
                bounds.Encapsulate(part.bounds);
                part.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                part.gameObject.layer=10;
            }
            if(!(bounds.size.magnitude>.00001f)) throw new InvalidDataException("Empty weapon bounds "+instance.name);
            return bounds;
        }
        static void FitWeapon(GameObject instance,float length,Vector3 center)
        {
            var b=Measure(instance);
            var size=b.size;
            float factor=length/Mathf.Max(size.x,size.y,size.z);
            instance.transform.localScale*=factor;
            b=Measure(instance);
            instance.transform.position+=instance.transform.parent.TransformPoint(center)-b.center;
        }
        static GameObject Calibrate(UT99Pickup gun)
        {
            float length=.55f, depth=.55f, right=.177f, down=.132f, grip=.13f;
            switch(gun.itemName.ToLowerInvariant()) {
                case "enforcer": case "doubleenforcer": length=.29f; depth=.47f; right=.146f; down=.108f; grip=.048f; break;
                case "impacthammer": length=.52f; depth=.59f; right=.19f; down=.125f; grip=.135f; break;
                case "translocator": length=.28f; depth=.45f; right=.145f; down=.11f; grip=.05f; break;
                case "shockrifle": case "supershockrifle": length=.78f; depth=.65f; right=.19f; down=.145f; grip=.21f; break;
                case "ut_eightball": length=.76f; depth=.66f; right=.198f; down=.163f; grip=.19f; break;
                case "sniperrifle": length=.95f; depth=.70f; right=.2f; down=.15f; grip=.24f; break;
                case "warheadlauncher": length=.87f; depth=.76f; right=.225f; down=.17f; grip=.225f; break;
                case "minigun2": length=.75f; depth=.67f; right=.208f; down=.15f; grip=.19f; break;
                case "ut_flakcannon": length=.66f; depth=.64f; right=.202f; down=.148f; grip=.17f; break;
                case "pulsegun": length=.62f; depth=.62f; right=.186f; down=.138f; grip=.16f; break;
                case "ripper": length=.48f; depth=.57f; right=.17f; down=.133f; grip=.118f; break;
                case "ut_biorifle": length=.49f; depth=.58f; right=.174f; down=.135f; grip=.124f; break;
            }
            var model=gun.weaponModel.gameObject;
            model.SetActive(true);
            bool pistol=gun.weaponGroup==2;
            FitWeapon(model,Mathf.Min(length,(pistol ? .70f : .79f)*depth),Vector3.zero);
            var extent=Measure(model).extents;
            Debug.Log($"[Face5.8] {gun.itemName} ready view size {extent*2}, depth {depth:F3} m");
            if(!pistol && gun.itemName.ToLowerInvariant()!="translocator") {
                float side=Mathf.Max(extent.x,extent.z*.32f);
                right=Mathf.Min(right,depth*.32f);
                down=Mathf.Clamp(down+extent.y*.18f,.22f*depth,.29f*depth);
                if(side>depth*.34f) Debug.LogWarning("[Face5.8] Check unusually broad ready pose "+gun.itemName);
            }
            model.SetActive(false);
            gun.desktopOffset=new Vector3(right,-down,depth);
            gun.desktopAngles=pistol?new Vector3(-6,-12,0):new Vector3(-4,-6,0);
            gun.vrOffset=new Vector3(0,-.018f,.045f);
            gun.vrAngles=Vector3.zero;
            gun.handOffset=new Vector3(0,.005f,.035f);
            gun.handAngles=Vector3.zero;
            gun.desktopMuzzle=new Vector3(0,.015f,extent.z);
            gun.vrMuzzle=new Vector3(0,.055f,grip+length*.48f);
            var previous=gun.transform.Find("Hand model");
            if(previous) Undo.DestroyObjectImmediate(previous.gameObject);
            var last=gun.transform.Find("Shared model");
            if(last) Undo.DestroyObjectImmediate(last.gameObject);
            var wrapper=Group(gun.transform,"Hand model");
            string catalog;
            var path=StarterModelPath(gun.itemName,out catalog,true);
            var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var hand=(GameObject)PrefabUtility.InstantiatePrefab(prefab,wrapper.transform);
            if(!hand) throw new InvalidDataException("Missing third-person weapon "+path);
            hand.transform.localRotation=Quaternion.identity;
            ApplyStarterMaterials(hand,catalog);
            FitWeapon(hand,length,new Vector3(0,.035f,grip));
            gun.vrGrip=wrapper.transform;
            wrapper.SetActive(false);
            Save(gun);
            var remote=UnityEngine.Object.Instantiate(wrapper,gun.transform,false);
            remote.name="Shared model";
            foreach(var part in remote.GetComponentsInChildren<Transform>(true)) part.gameObject.layer=0;
            return remote;
        }
        static void InstallMatch(GameObject root,Scene scene,UT99Player player)
        {
            var match=Attach<UT99Match>(Group(root.transform,"Combat test bot"));
            match.inventory=player; player.match=match;
            match.flags=new Transform[2]; match.bases=new Transform[2]; match.spawns=new Transform[2];
            foreach(var flag in scene.decorations.Where(d=>string.Equals(d.@class,"FlagBase",StringComparison.OrdinalIgnoreCase))) {
                int team=Unreal2UnitySkinImporter.FlagTeam(flag);
                var target=root.transform.Find("Decorations/"+flag.name);
                if(!target || match.flags[team]) throw new InvalidDataException("Invalid flag marker "+flag.name);
                match.flags[team]=target;
                var home=Group(root.transform,team==0?"Red base":"Blue base").transform;
                home.SetPositionAndRotation(target.position,target.rotation);
                match.bases[team]=home;
            }
            if(!match.flags[0] || !match.flags[1]) throw new InvalidDataException("Both flag bases required");
            Physics.SyncTransforms();
            var floors=root.transform.Find("Geometry").GetComponentsInChildren<MeshCollider>().Where(c=>c.enabled && !c.isTrigger && c.sharedMesh).ToArray();
            var starts=root.transform.Find("PlayerStarts").GetComponentsInChildren<Transform>();
            for(int t=0;t<2;t++) {
                float best=float.MaxValue;
                foreach(var marker in starts) {
                    if(marker.childCount!=0 || marker.name.EndsWith("[Review]",StringComparison.Ordinal)) continue;
                    if(!Unreal2UnityVRChatImporter.ClearLanding(marker.position,floors,out Vector3 point)) continue;
                    float dist=Vector3.Distance(point,match.bases[t].position);
                    if(dist>=best || dist>=Vector3.Distance(point,match.bases[1-t].position)) continue;
                    var spawn=Group(root.transform,t==0?"Red spawn":"Blue spawn").transform;
                    spawn.SetPositionAndRotation(point,marker.rotation);
                    match.spawns[t]=spawn; best=dist;
                }
                if(!match.spawns[t]) throw new InvalidDataException("No safe start on side "+t);
            }
            InstallTestBot(root,player,match.spawns[0]);
            match.handModels=player.inventoryWeapons.Select(Calibrate).ToArray();
            match.mirrorModels=new GameObject[match.handModels.Length];
            var oldMirrors=root.transform.Find("Mirror weapons");
            if(oldMirrors) Undo.DestroyObjectImmediate(oldMirrors.gameObject);
            var mirrorGroup=Group(root.transform,"Mirror weapons");
            for(int i=0;i<match.handModels.Length;i++) {
                var copy=UnityEngine.Object.Instantiate(match.handModels[i],mirrorGroup.transform,false);
                copy.name=player.inventoryWeapons[i].itemName;
                copy.SetActive(false);
                foreach(var part in copy.GetComponentsInChildren<Transform>(true)) part.gameObject.layer=18;
                match.mirrorModels[i]=copy;
            }
            Save(match); Save(player);
            Unreal2UnityHudImporter.Build(root,player.hud,player);
            Save(player.hud);
        }

        static void InstallTestBot(GameObject root, UT99Player player,Transform spawn)
        {
            if (!spawn) throw new InvalidOperationException("Missing spawn for test bot");
            Physics.SyncTransforms();
            RaycastHit floor;
            Vector3 position=Vector3.zero;
            bool found=false;
            foreach (float angle in new[]{0f,45f,-45f,90f,-90f,135f,-135f,180f})
            {
                Vector3 direction=Quaternion.Euler(0,angle,0)*spawn.forward;
                Vector3 origin=spawn.position+Vector3.up;
                if (Physics.Raycast(origin,direction,3f,1,QueryTriggerInteraction.Ignore)) continue;
                if (!Physics.Raycast(origin+direction*3f,Vector3.down,out floor,3f,1,QueryTriggerInteraction.Ignore) || floor.normal.y<.7f) continue;
                position=floor.point; found=true; break;
            }
            if (!found) throw new InvalidOperationException("No clear test bot position near spawn");
            var go=Group(root.transform,"Combat test bot");
            go.transform.position=position;
            var bot=Attach<UT99TestBot>(go);
            var oldBody=go.transform.Find("Temporary bot body");
            if(oldBody) Undo.DestroyObjectImmediate(oldBody.gameObject);
            var body=GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.name="Temporary bot body"; body.transform.SetParent(go.transform,false);
            body.transform.localPosition=Vector3.up; body.transform.localScale=new Vector3(.8f,1f,.8f);
            UnityEngine.Object.DestroyImmediate(body.GetComponent<Collider>());
            var aim=Group(go.transform,"Aim point"); aim.transform.localPosition=Vector3.up*1.25f;
            bot.body=body; bot.aim=aim.transform; bot.inventory=player; player.testBot=bot;
            Save(bot);
        }

        static void TestStation()
        {
            var root=Selection.activeTransform;
            while (root && !root.Find("Local Inventory")) root=root.parent;
            if (Application.isPlaying || !root || !root.Find("VRChatSpawn"))
                throw new InvalidOperationException("Exit Play mode and select an imported level with a verified VRChatSpawn.");
            Selection.activeGameObject=InstallTestStation(root,root.Find("VRChatSpawn"));
        }
        internal static void VerifyEffects(UT99Player player)
        {
            CheckArsenal();
            var match=player.match;
            if(match.mirrorModels==null || match.mirrorModels.Length!=player.inventoryWeapons.Length ||
                match.handModels.Any(m=>!m) || match.mirrorModels.Any(m=>!m))
                throw new InvalidDataException("Missing avatar or mirror weapon model.");
            var launcher=player.inventoryWeapons.Single(g=>g.launcher);
            for(int i=0;i<launcher.rockets.Length;i++) {
                var rocket=launcher.rockets[i];
                if(!rocket || !launcher.grenades[i] || !launcher.bursts[i]) throw new InvalidDataException("Missing projectile at "+i);
                var trail=rocket.transform.Find("Rocket exhaust");
                if(trail) {
                    if(!trail.GetComponent<ParticleSystem>()) throw new InvalidDataException("Custom object named Rocket exhaust preserved.");
                    continue;
                }
                var exhaust=Group(rocket.transform,"Rocket exhaust");
                exhaust.transform.localPosition=new Vector3(0,0,-.09f);
                var particles=Undo.AddComponent<ParticleSystem>(exhaust);
                particles.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
                var main=particles.main;
                main.loop=true;
                main.playOnAwake=true;
                main.simulationSpace=ParticleSystemSimulationSpace.World;
                main.startLifetime=.22f;
                main.startSpeed=.12f;
                main.startSize=.23f;
                main.maxParticles=28;
                main.startColor=new Color(1f,.66f,.19f,.94f);
                var shape=particles.shape;
                shape.enabled=false;
                var emission=particles.emission;
                emission.rateOverTime=92f;
                var color=particles.colorOverLifetime;
                var gradient=new Gradient();
                gradient.SetKeys(new[]{new GradientColorKey(Color.white,0),new GradientColorKey(new Color(1,.39f,.14f),1)},
                                 new[]{new GradientAlphaKey(1,0),new GradientAlphaKey(0,1)});
                color.enabled=true;
                color.color=new ParticleSystem.MinMaxGradient(gradient);
                particles.GetComponent<ParticleSystemRenderer>().sharedMaterial=Unreal2UnityFlameImporter.Shared();
                EditorSceneManager.MarkSceneDirty(rocket.scene);
            }
        }

        internal static void InstallEntry(UT99Player player,Transform spawn)
        {
            if(!spawn) throw new InvalidOperationException("Cannot locate the saved lobby spawn.");
            var match=player.match;
            var parent=player.transform.parent;
            var existing=parent.Find("Enter Facing Worlds");
            if(!existing) {
                var go=GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name="Enter Facing Worlds";
                go.transform.SetParent(parent,false);
                var facing=Quaternion.Euler(0,spawn.eulerAngles.y,0);
                go.transform.SetPositionAndRotation(spawn.position+facing*new Vector3(.78f,1.18f,1.65f),facing);
                go.transform.localScale=new Vector3(1.16f,.32f,.075f);
                Undo.RegisterCreatedObjectUndo(go,UndoLabel);
                var label=Label(go.transform,"Title","ENTER FACING WORLDS");
                label.transform.localPosition=new Vector3(0,0,-.55f);
                label.transform.localScale=new Vector3(1/1.16f,1/.32f,1);
                label.fontSize=.72f; label.color=Color.black;
                label.rectTransform.sizeDelta=new Vector2(1.1f,.26f);
                if(label.font) label.outlineWidth=0;
                var entry=Attach<UT99ArenaEntry>(go);
                entry.inventory=player;
                Save(entry);
            } else if(!existing.GetComponent<UT99ArenaEntry>() || existing.GetComponent<UT99ArenaEntry>().inventory!=player)
                throw new InvalidOperationException("A custom object uses the name Enter Facing Worlds.");
            if(!player.useLobby) { player.useLobby=true; Save(player); }
        }

        internal static GameObject InstallTestStation(Transform root,Transform spawn)
        {
            var state=root.Find("Local Inventory");
            if(!state || !spawn) throw new InvalidOperationException("Test station requires inventory and a grounded spawn.");
            if (state.Find("Pickup test station")) return state.Find("Pickup test station").gameObject;
            var go=GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name="Pickup test station";
            go.transform.SetParent(state,false);
            go.transform.SetPositionAndRotation(spawn.position+spawn.forward*1.4f+spawn.right*.65f+Vector3.up*1.1f,spawn.rotation);
            go.transform.localScale=new Vector3(.65f,.28f,.1f);
            Undo.RegisterCreatedObjectUndo(go,UndoLabel);
            var label=Label(go.transform,"Test label","TEST HIT  -25\nAt 1 HP: reset");
            label.transform.localPosition=new Vector3(0,0,-.55f);
            label.transform.localScale=new Vector3(1f/.65f,1f/.28f,1);
            label.color=Color.black;
            if (label.font) label.outlineWidth=0f;
            var station=Attach<UT99TestStation>(go);
            station.inventory=state.GetComponent<UT99Player>();
            Save(station);
            return go;
        }
    }
}
#endif

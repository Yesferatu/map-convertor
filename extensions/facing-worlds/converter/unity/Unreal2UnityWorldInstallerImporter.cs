#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Unreal2Unity
{
    public static class Unreal2UnityWorldInstaller
    {
        internal static bool Refreshing;
        static string ResultPath => Path.Combine(Directory.GetParent(Application.dataPath).FullName, "UT99-assembly-result.txt");
        public static void PrepareBatch()
        {
#if UDON
            Debug.Log("[Face5.9] Checking TMP settings and HUD font");
            Unreal2UnityHudImporter.Validate();
            Debug.Log("[Face5.9] Preparing Udon programs");
            Unreal2UnityInteractionImporter.EnsurePrograms(true,true,true);
            AssetDatabase.SaveAssets();
            Unreal2UnityInteractionImporter.VerifyInstalledPrograms();
            File.WriteAllText(ResultPath,"OK");
#else
            throw new InvalidOperationException("UDON unavailable");
#endif
        }
#if UDON
        [Serializable] sealed class Options
        {
            public bool portalMarkers,flameParticles,pickupTestStation,buildPickupPrefabs;
            public string playerStart;
        }

        static void Note(string path,string step,string detail)
        {
            var line=step+" | "+detail.Replace('\r',' ').Replace('\n',' ');
            File.AppendAllText(path,line+Environment.NewLine);
            Debug.Log("[Face5.9] "+line);
        }

        static int RequiredRoutes(Scene map)
        {
            if(map.teleporters==null) return 0;
            return map.teleporters.Count(entry=>{
                if(entry.disabled || string.IsNullOrWhiteSpace(entry.url)) return false;
                string enabled=map.actors?.FirstOrDefault(a=>a.name==entry.name)?.props?.bEnabled;
                return enabled!="0" && !string.Equals(enabled,"false",StringComparison.OrdinalIgnoreCase) &&
                    map.teleporters.Count(t=>t!=entry && string.Equals(t.tag?.Trim(),entry.url.Trim(),StringComparison.OrdinalIgnoreCase))==1;
            });
        }

        static void Extras(GameObject root,UT99Player player,Options options,string report,int required)
        {
            var portals=root.transform.Find("Teleporters");
            int linked=portals ? portals.GetComponentsInChildren<Unreal2UnityPortal>(true)
                .Count(g=>g.destination && g.landing && g.gameObject.activeInHierarchy) : 0;
            if(linked==0) throw new InvalidDataException("No working Facing Worlds teleporter routes. Check the landing and floor warnings.");
            bool ready=linked>0 && portals.GetComponentsInChildren<Unreal2UnityPortal>(true)
                .Where(g=>g.destination && g.landing && g.gameObject.activeInHierarchy).All(g=>{
                    var core=g.transform.Find("UT99 Portal Beacon");
                    var renderer=core?core.GetComponent<MeshRenderer>():null;
                    return renderer && renderer.enabled && renderer.sharedMaterial &&
                        renderer.sharedMaterial.shader.name=="Unreal2Unity/Portal Energy" && g.arrivalBurst;
                });
            string routes=options.portalMarkers ? (ready ? "Verified existing vortices and arrival bursts." :
                UT99VisualRepair.MarkGates(portals,false)) : UT99VisualRepair.MarkGates(portals,true);
            int marked=portals ? portals.GetComponentsInChildren<MeshRenderer>(true)
                .Count(r=>r.name=="UT99 Portal Beacon" && r.enabled && r.gameObject.activeInHierarchy && r.sharedMaterial) : 0;
            if (options.portalMarkers && portals && portals.GetComponentsInChildren<Unreal2UnityPortal>(true)
                .Any(g=>g.destination && g.landing && g.gameObject.activeInHierarchy &&
                (!g.arrivalBurst || !g.arrivalBurst.sharedMaterial || g.arrivalBurst.gameObject.activeSelf ||
                g.arrivalBurst.transform.parent!=g.landing)))
                throw new InvalidDataException("Invalid teleporter arrival effect or landing reference.");
            if(options.portalMarkers && marked!=linked)
                throw new InvalidDataException($"Expected {linked} marked portal entrances, found {marked}.");
            Note(report,"Portals",(linked<required?"REVIEW  ":"")+linked+" linked, "+required+" local entrances expected. "+routes);
            if(!options.flameParticles && root.transform.Find("UT99 Flame FX"))
                Unreal2UnityFlameImporter.Restore(root.transform,false);
            int flames=options.flameParticles ? Unreal2UnityFlameImporter.Install(root.transform) : 0;
            string details=FacingMotionImporter.Install(root.transform,player);
            Note(report,"Flames",(!options.flameParticles ? "Original panels retained." :
                flames>0 ? flames+" fire and spark pairs." : "REVIEW  No supported flame sites found. Original panels retained.")+" "+details);
            var previousStation=root.transform.Find("Local Inventory/Pickup test station");
            if(previousStation && previousStation.GetComponent<UT99TestStation>() && previousStation.gameObject.activeSelf!=options.pickupTestStation) {
                Undo.RecordObject(previousStation.gameObject,"Toggle test station");
                previousStation.gameObject.SetActive(options.pickupTestStation);
                EditorSceneManager.MarkSceneDirty(root.scene);
            }
            if(options.pickupTestStation) {
                var station=Unreal2UnityPickupImporter.InstallTestStation(root.transform,player.match.spawns[0]);
                if(!station || !station.GetComponent<UT99TestStation>() || station.GetComponent<UT99TestStation>().inventory!=player)
                    throw new InvalidDataException("Pickup test station did not retain its inventory reference.");
            }
            Note(report,"Station",options.pickupTestStation ? "Added at red team spawn." : "Off by choice.");
            if(options.buildPickupPrefabs) {
                string catalog=Path.Combine(Application.dataPath,"Unreal2Unity/Common/WeaponBaseline/Botpack/catalog.json");
                string folder=Unreal2UnityCatalogImporter.Build(catalog);
                int count=Directory.GetFiles(folder,"*.prefab").Length;
                if(count<1) throw new IOException("Empty catalog output "+folder);
                Note(report,"Prefabs",count+" visual prefabs in "+folder);
            } else Note(report,"Prefabs","Off by choice.");
        }
#endif
        public static void BuildBatch()
        {
#if UDON
            var args = Environment.GetCommandLineArgs();
            string Arg(string key) {
                int index=Array.IndexOf(args,key);
                if(index<0 || index+1>=args.Length) throw new InvalidDataException("Missing "+key);
                return args[index+1];
            }
            string config=Path.GetFullPath(Arg("-ut99Setup"));
            Execute(Arg("-ut99Scene"),Arg("-ut99Guid"),config,Path.GetDirectoryName(config),false);
            File.WriteAllText(ResultPath,"OK");
#else
            throw new InvalidOperationException("UDON unavailable");
#endif
        }
#if UDON
        static void Execute(string path,string guid,string config,string folder,bool inEditor)
        {
            if(Refreshing || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new InvalidOperationException("Wait for compilation and exit Play mode before refreshing.");
            Refreshing=true;
            try { Refresh(path,guid,config,folder,inEditor); }
            finally { Refreshing=false; }
        }

        static void Refresh(string path,string guid,string config,string folderPath,bool inEditor)
        {
            const string name="CTF-Face";
            string maps = Path.Combine(Application.dataPath,"Unreal2Unity/Maps");
            var candidates = Array.FindAll(Directory.GetFiles(maps,"scene.json",SearchOption.AllDirectories), p =>
            {
                string folder = Path.GetFileName(Path.GetDirectoryName(p));
                return string.Equals(folder,name+"_VRChat",StringComparison.OrdinalIgnoreCase)
                    || string.Equals(folder,name,StringComparison.OrdinalIgnoreCase);
            });
            if (candidates.Length != 1) throw new InvalidDataException("Expected one exported map named "+name+", found "+candidates.Length);
            if (Unreal2UnityInteractionImporter.EnsurePrograms(true,true)) Unreal2UnityInteractionImporter.EnsurePrograms(true,true,true);
            Unreal2UnityInteractionImporter.VerifyInstalledPrograms();
            Debug.Log("[Face5.9] Building "+candidates[0]);
            Unreal2UnityHudImporter.Validate();
            var options=JsonUtility.FromJson<Options>(File.ReadAllText(config));
            if(options==null || options.playerStart==null) throw new InvalidDataException("Invalid setup options");
            var report=Path.Combine(folderPath,"setup-report.txt");
            File.WriteAllText(report,string.Empty);
            var metadata=JsonUtility.FromJson<Scene>(File.ReadAllText(candidates[0]));
            if(metadata?.meta==null || !string.Equals(metadata.meta.source,"CTF-Face.unr",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Wrong map metadata.");
            var state=FacingWorldImporter.Open(path,guid,inEditor,folderPath,metadata.meta.title);
            bool existing=state.arena!=null;
            int expectedRoutes=RequiredRoutes(metadata);
            Action<Transform> prepareSky=level=>{
                var sky=level.Find("Sky");
                if(!sky || !sky.GetComponentsInChildren<MeshRenderer>().Any(r=>r.enabled && r.sharedMaterial && r.sharedMaterial.mainTexture))
                    throw new InvalidDataException("No textured directional sky found. Check the generated BSP and sky materials.");
                string result=UT99VisualRepair.RepairSky(level);
                var rate=Unreal2UnityBspImporter.SkyRate(metadata,out string source);
                var layers=sky.GetComponentsInChildren<MeshRenderer>(true).Where(r=>r.enabled).ToArray();
                foreach(var layer in layers) {
                    var material=layer.sharedMaterial;
                    if(!material || !material.HasProperty("_Motion") || material.GetFloat("_World")!=0) continue;
                    if(material.GetFloat("_Motion")==1f && material.GetVector("_Rate")==rate) continue;
                    if(material.shader.name!="Unreal2Unity/DirectionalSky" ||
                       !AssetDatabase.GetAssetPath(material).StartsWith("Assets/Unreal2Unity/Maps/",StringComparison.Ordinal))
                        throw new InvalidDataException("Custom sky material retained: "+material.name);
                    var copy=new Material(material);
                    copy.SetVector("_Rate",rate); copy.SetFloat("_Motion",1);
                    AssetDatabase.CreateAsset(copy,AssetDatabase.GenerateUniqueAssetPath(Path.GetDirectoryName(
                        AssetDatabase.GetAssetPath(material)).Replace('\\','/')+"/Motion58.mat"));
                    Undo.RecordObject(layer,"Enable sky motion");
                    layer.sharedMaterial=copy;
                    EditorSceneManager.MarkSceneDirty(state.world);
                }
                if (rate.sqrMagnitude==0 || layers.Length==0 || layers.Any(r=>!r.sharedMaterial ||
                    !r.sharedMaterial.HasProperty("_Motion") || r.sharedMaterial.GetFloat("_Motion")!=1f ||
                    r.sharedMaterial.GetFloat("_World")!=0 || r.sharedMaterial.GetVector("_Rate")!=rate))
                    throw new InvalidDataException("Sky rotation failed validation after asteroid repair.");
                result+=" Motion on "+layers.Length+" layers from "+source+". Pitch, yaw, roll in Unreal units/s "+rate.ToString("F2");
                bool review=result.Contains("preserved") || result.Contains("unchanged") || result.Contains("skipped") || result.Contains("No matching");
                Note(report,"Sky",(review?"REVIEW  ":"")+result);
            };
            GameObject root;
            if(existing) {
                root=state.arena;
                if(!root.activeInHierarchy) throw new InvalidOperationException("Enable the saved arena before refresh.");
                prepareSky(root.transform);
                Unreal2UnityCommonImporter.Prepare(metadata);
                var directory="Assets/"+Path.GetDirectoryName(candidates[0]).Substring(Application.dataPath.Length+1).Replace('\\','/');
                if(!root.transform.Find("VRChatSpawn") || !state.descriptor)
                    Unreal2UnityVRChatImporter.Prepare(candidates[0]).Repair(root);
                if(metadata.decorations!=null) foreach(var flag in metadata.decorations) {
                    if(!string.Equals(flag.@class,"FlagBase",StringComparison.OrdinalIgnoreCase)) continue;
                    var marker=root.transform.Find("Decorations/"+flag.name);
                    if(marker && !marker.Find("Team flag")) Unreal2UnitySkinImporter.ApplyDecorationSkin(marker.gameObject,metadata,directory,flag);
                }
                var installed=root.GetComponentInChildren<UT99Player>(true);
                if(!installed || !installed.match || !installed.hud || !installed.hud.vrCanvasRoot ||
                    !root.GetComponentInChildren<UT99AutoPickup>(true)) {
                    Unreal2UnityInteractionImporter.Apply(root,metadata,directory);
                } else {
                    Unreal2UnitySkinImporter.Apply(root,metadata,directory);
                    Unreal2UnityInteractionImporter.Music(root.transform,metadata,directory);
                    var gates=root.transform.Find("Teleporters");
                    if(gates && metadata.teleporters!=null && gates.GetComponentsInChildren<Unreal2UnityPortal>(true).Count(g=>g.destination && g.landing)<expectedRoutes) {
                        var floors=root.transform.Find("Geometry").GetComponentsInChildren<MeshCollider>().Where(c=>c.enabled && !c.isTrigger && c.sharedMesh).ToArray();
                        Physics.SyncTransforms();
                        Unreal2UnityInteractionImporter.Link(gates,metadata,floors,true);
                    }
                }
            } else {
                root=Unreal2UnityImporter.ImportSceneJson(candidates[0],true,options.playerStart,prepareSky);
                if(state.lobby) {
                    root.transform.position+=state.lobbySpawn.position+Vector3.forward*500f;
                    Physics.SyncTransforms();
                }
            }
            var spawn=root.transform.Find("VRChatSpawn");
            if (!spawn) throw new InvalidOperationException("Missing grounded spawn");
            Note(report,"Spawn",(state.lobby?"Lobby spawn retained. ":existing?"Existing spawn retained. ":"Automatic spawn. ")+"Arena marker "+spawn.position.ToString("F2"));
            int pickups=root.GetComponentsInChildren<UT99AutoPickup>(true).Length;
            if(pickups==0) throw new InvalidDataException("No automatic pickup triggers installed.");
            Note(report,"Pickups",pickups+" automatic triggers. "+Unreal2UnitySkinImporter.LastPickupReport);
            var player=root.GetComponentInChildren<UT99Player>(true);
            if (!player || !player.testBot || player.inventoryWeapons == null || player.inventoryWeapons.Length != 12 || !player.hud || !player.hud.scoreboardPanel || !player.hud.scoreboardText) throw new InvalidOperationException("Inventory or HUD assembly incomplete");
            if(!player.match || !player.hud.clock || !player.hud.ammoBar ||
                player.hud.pictures.Length!=player.inventoryWeapons.Length || player.hud.bars.Length!=player.inventoryWeapons.Length ||
                player.hud.tiles.Length!=player.inventoryWeapons.Length || player.match.handModels.Length!=player.inventoryWeapons.Length)
                throw new InvalidOperationException("HUD slot and weapon counts must match");
            for(int i=0;i<player.inventoryWeapons.Length;i++) {
                var gun=player.inventoryWeapons[i];
                if(gun && gun.weaponGroup==9 && (!gun.launcher || gun.rockets==null || gun.rockets.Length!=12 ||
                    gun.grenades==null || gun.grenades.Length!=12 || gun.bursts==null || gun.bursts.Length!=12))
                    throw new InvalidOperationException("Incomplete launcher pool");
                if(!gun || !gun.weaponModel || !gun.vrGrip || !player.hud.pictures[i].texture || !player.hud.bars[i] ||
                    (gun.kind=="weapon" && (gun.slot<0 || gun.slot>=player.ammo.limits.Length || player.ammo.limits[gun.slot]<=0)))
                    throw new InvalidOperationException("Missing model, icon or ammo pool at weapon "+i);
            }
            if(player.match.flags==null || player.match.flags.Length!=2 || player.match.spawns==null || player.match.spawns.Length!=2 ||
                player.match.flags.Any(f=>!f || !f.Find("Team flag")) || player.match.spawns.Any(t=>!t))
                throw new InvalidDataException("Both flags and team spawns are required.");
            Unreal2UnityPickupImporter.VerifyEffects(player);
            Note(report,"Inventory","Verified 12 weapons, held models, rocket exhaust, HUD slots, scoreboard, bot, both flags and team spawns.");
            Unreal2UnityHudImporter.VerifyDisplay(player.hud);
            Note(report,"HUD","Screen overlay and headset canvas configured. Layout checked at 4:3, 16:9 and ultrawide.");
            if(state.lobby) Unreal2UnityPickupImporter.InstallEntry(player,state.lobbySpawn);
            Extras(root,player,options,report,expectedRoutes);
            AssetDatabase.SaveAssets();
            state.Save(config,folderPath);
            if(!inEditor) File.WriteAllText("UT99-generated-scene.txt",path);
            Note(report,"Scene",path);
            Debug.Log("[Facing Worlds] "+(existing?"Refreshed ":"Installed ")+path+" | "+
                (state.blueprint==""?"Unlinked world. Check Pipeline Manager before publishing.":state.blueprint)+" | "+report);
        }

        [MenuItem("Tools/Facing Worlds/Refresh world")]
        public static void RefreshWorld()
        {
            var pin=FacingWorldImporter.Load();
            var folder=Path.GetFullPath("Logs/FacingWorlds/"+DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff"));
            Directory.CreateDirectory(folder);
            if (SceneManager.sceneCount!=1 || SceneManager.GetActiveScene().path!=pin.path)
                throw new InvalidOperationException("Open only "+pin.path+" to refresh this world.");
            if(!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo() || SceneManager.GetActiveScene().isDirty) return;
            try {
                Execute(pin.path,pin.guid,FacingWorldImporter.OptionsFile,folder,true);
                var saved=FacingWorldImporter.Load();
                string status=string.IsNullOrEmpty(saved.blueprint) ? "No Blueprint ID. Attach your existing world ID before publishing." : saved.blueprint;
                if(File.ReadAllText(Path.Combine(folder,"setup-report.txt")).Contains("REVIEW")) status+="\nCheck setup-report.txt in "+folder;
                EditorUtility.DisplayDialog("Facing Worlds",pin.path+" refreshed.\n"+status,"OK");
            } catch(Exception e) {
                if(SceneManager.GetActiveScene().isDirty && SceneManager.GetActiveScene().path==pin.path &&
                   File.Exists(Path.Combine(folder,"before.unity"))) EditorSceneManager.OpenScene(pin.path,OpenSceneMode.Single);
                Debug.LogError("[Facing Worlds] "+e+" Backup and report: "+folder);
                EditorUtility.DisplayDialog("Refresh stopped",e.Message+"\nSee "+folder,"OK");
            }
        }
#endif
    }
}
#endif

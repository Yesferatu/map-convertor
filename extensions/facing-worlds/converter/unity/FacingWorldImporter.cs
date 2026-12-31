#if UNITY_EDITOR && UDON
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using WorldScene=UnityEngine.SceneManagement.Scene;

namespace Unreal2Unity
{
    [Serializable]
    internal sealed class FacingWorldImporter
    {
        internal const string Pin="ProjectSettings/FacingWorlds.json";
        internal const string OptionsFile="ProjectSettings/FacingWorldsOptions.json";
        public string path,guid,blueprint;
        public bool lobby;
        [NonSerialized] internal WorldScene world;
        [NonSerialized] internal Component descriptor;
        [NonSerialized] internal Component pipeline;
        [NonSerialized] internal GameObject arena;
        [NonSerialized] internal Transform lobbySpawn;
        [NonSerialized] string originalDescriptor;
        [NonSerialized] internal bool pinned;

        [InitializeOnLoadMethod]
        static void TrackFirstLink()
        {
            EditorSceneManager.sceneSaved-=RememberLink;
            EditorSceneManager.sceneSaved+=RememberLink;
        }

        static void RememberLink(WorldScene scene)
        {
            if(Application.isBatchMode || Unreal2UnityWorldInstaller.Refreshing || !File.Exists(Pin)) return;
            try {
                var item=Load();
                if(item.path!=scene.path) return;
                var manager=Unique(scene,"VRC.Core.PipelineManager");
                string id=ReadID(manager);
                if(item.blueprint=="" && id!="") {
                    item.blueprint=id;
                    Write(Pin,JsonUtility.ToJson(item,true));
                    Debug.Log("[Facing Worlds] Recorded the first world link "+id);
                } else if(item.blueprint!=id)
                    Debug.LogError("[Facing Worlds] World link changed. Restore "+item.blueprint+" before refreshing or publishing.");
            } catch(Exception e) { Debug.LogError("[Facing Worlds] "+e.Message); }
        }

        internal static FacingWorldImporter Load()
        {
            var value=JsonUtility.FromJson<FacingWorldImporter>(File.ReadAllText(Pin));
            if(value==null || string.IsNullOrEmpty(value.path) || string.IsNullOrEmpty(value.guid) ||
                value.blueprint==null || AssetDatabase.AssetPathToGUID(value.path)!=value.guid ||
                !File.Exists(value.path)) throw new InvalidDataException("Cannot find the saved Facing Worlds scene and GUID. Restore the scene and its .meta file.");
            value.pinned=true;
            return value;
        }

        static Component Unique(WorldScene scene,string className)
        {
            var matches=scene.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Component>(true))
                .Where(c=>c && c.GetType().FullName==className).ToArray();
            if(matches.Length>1) throw new InvalidDataException("Multiple "+className+" components. No scene saved.");
            return matches.FirstOrDefault();
        }

        static string ReadID(Component p)
        {
            if(!p) return "";
            var prop=new SerializedObject(p).FindProperty("blueprintId");
            if(prop==null || prop.propertyType!=SerializedPropertyType.String)
                throw new InvalidDataException("Cannot verify SDK Pipeline Manager blueprintId.");
            string id=prop.stringValue??"";
            if(id!="" && !System.Text.RegularExpressions.Regex.IsMatch(id,@"^wrld_[a-f0-9]{8}(-[a-f0-9]{4}){3}-[a-f0-9]{12}$"))
                throw new InvalidDataException("Invalid world Blueprint ID. Check the Pipeline Manager.");
            return id;
        }

        internal static FacingWorldImporter Open(string path,string guid,bool inEditor,string reportFolder,string title)
        {
            if(!path.StartsWith("Assets/",StringComparison.Ordinal) || path.Contains("..") ||
                !path.EndsWith(".unity",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Invalid scene path.");
            var item=File.Exists(Pin)?Load():new FacingWorldImporter{path=path,guid=guid,blueprint=""};
            if(item.path!=path || item.guid!=guid) throw new InvalidDataException("Refused to switch the pinned world.");
            if(guid=="new") {
                if(inEditor || item.pinned || path!="Assets/UT99Worlds/CTF-Face.unity" || File.Exists(path) || File.Exists(path+".meta"))
                    throw new InvalidDataException("Cannot replace an existing scene.");
                if(!AssetDatabase.IsValidFolder("Assets/UT99Worlds")) AssetDatabase.CreateFolder("Assets","UT99Worlds");
                item.world=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
            } else {
                if(!File.Exists(path) || AssetDatabase.AssetPathToGUID(path)!=guid) throw new InvalidDataException("Unity scene GUID mismatch.");
                if(inEditor) {
                    var active=SceneManager.GetActiveScene();
                    if(SceneManager.sceneCount!=1 || active.path!=path || active.isDirty)
                        throw new InvalidOperationException("Open only "+path+" and save your edits before refreshing.");
                    item.world=active;
                } else item.world=EditorSceneManager.OpenScene(path,OpenSceneMode.Single);
                File.Copy(path,Path.Combine(reportFolder,"before.unity"),false);
                File.Copy(path+".meta",Path.Combine(reportFolder,"before.unity.meta"),false);
            }
            item.descriptor=Unique(item.world,"VRC.SDK3.Components.VRCSceneDescriptor");
            item.pipeline=Unique(item.world,"VRC.Core.PipelineManager");
            if(item.descriptor && GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(item.descriptor.gameObject)>0)
                throw new InvalidDataException("Restore missing scripts on the world descriptor before refreshing.");
            if(item.pipeline && (!item.descriptor || item.pipeline.gameObject!=item.descriptor.gameObject))
                throw new InvalidDataException("The Pipeline Manager and descriptor must belong to the same world object.");
            if(item.pinned && (!item.descriptor || !item.pipeline))
                throw new InvalidDataException("The saved world has lost its VRChat components.");
            string current=ReadID(item.pipeline);
            if(item.blueprint!="" && item.blueprint!=current)
                throw new InvalidDataException("Blueprint ID changed or detached. Expected "+item.blueprint+". No scene saved.");
            item.blueprint=current;
            var roots=item.world.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Transform>(true))
                .Where(t=>t.name=="UnrealLevel ("+title+")" && t.Find("Geometry") && t.Find("PlayerStarts")).ToArray();
            if(roots.Length>1 || (item.pinned && roots.Length!=1))
                throw new InvalidDataException("Expected exactly one saved Facing Worlds arena. Check its root name.");
            if(roots.Length==1) item.arena=roots[0].gameObject;
            if(!item.arena && item.world.GetRootGameObjects().Any(g=>g.GetComponentInChildren<UT99Player>(true)))
                throw new InvalidDataException("Existing inventory outside Facing Worlds. Refusing to install a second copy.");
            if(item.descriptor) {
                Unreal2UnityVRChatImporter.Prepare(null);
                item.originalDescriptor=EditorJsonUtility.ToJson(item.descriptor);
                var so=new SerializedObject(item.descriptor);
                var list=so.FindProperty("spawns")??so.FindProperty("Spawns");
                for(int i=0;i<list.arraySize && !item.lobbySpawn;i++)
                    item.lobbySpawn=list.GetArrayElementAtIndex(i).objectReferenceValue as Transform;
                if(!item.lobbySpawn) item.lobbySpawn=item.descriptor.transform;
                if(!item.pinned) item.lobby=!item.arena || !item.lobbySpawn.IsChildOf(item.arena.transform);
            }
            return item;
        }

        internal static void Write(string location,string value)
        {
            string temp=location+"."+System.Guid.NewGuid().ToString("N")+".tmp";
            File.WriteAllText(temp,value);
            if(File.Exists(location)) File.Replace(temp,location,null);
            else File.Move(temp,location);
        }

        internal void Save(string config,string reportFolder)
        {
            var d=Unique(world,"VRC.SDK3.Components.VRCSceneDescriptor");
            var p=Unique(world,"VRC.Core.PipelineManager");
            if(!d || (originalDescriptor!=null && (d!=descriptor || EditorJsonUtility.ToJson(d)!=originalDescriptor)))
                throw new InvalidDataException("World descriptor changed. Scene save cancelled.");
            if(!p && !pinned && blueprint=="") {
                var type=AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType("VRC.Core.PipelineManager")).FirstOrDefault(t=>t!=null);
                if(type!=null) p=Undo.AddComponent(d.gameObject,type);
            }
            if(!p || p.gameObject!=d.gameObject || (pipeline && pipeline!=p) || ReadID(p)!=blueprint)
                throw new InvalidDataException("VRChat world identity changed. Scene save cancelled.");
            if(guid!="new" && AssetDatabase.AssetPathToGUID(path)!=guid) throw new IOException("Scene identity changed during refresh.");
            if(guid=="new" || world.isDirty) {
                if(!EditorSceneManager.SaveScene(world,path)) throw new IOException("Failed to save "+path);
            }
            string saved=AssetDatabase.AssetPathToGUID(path);
            if(string.IsNullOrEmpty(saved) || (guid!="new" && guid!=saved) || ReadID(p)!=blueprint)
                throw new IOException("World identity failed the final check. See "+reportFolder);
            guid=saved;
            if(File.Exists(Pin)) File.Copy(Pin,Path.Combine(reportFolder,"before-world.json"));
            Write(Pin,JsonUtility.ToJson(this,true));
            if(config!=OptionsFile) Write(OptionsFile,File.ReadAllText(config));
            File.WriteAllText(Path.Combine(reportFolder,"world.json"),JsonUtility.ToJson(this,true));
            if(blueprint=="") Debug.LogWarning("[Facing Worlds] No world ID attached. Set the existing Blueprint ID in Pipeline Manager before publishing an update.");
        }
    }
}
#endif

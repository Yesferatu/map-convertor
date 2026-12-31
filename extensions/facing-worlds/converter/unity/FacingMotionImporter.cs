#if UNITY_EDITOR && UDON
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using Object=UnityEngine.Object;

namespace Unreal2Unity
{
    internal static class FacingMotionImporter
    {
        const string Common="Assets/Unreal2Unity/Common/";
        const string Folder=Common+"Facing59/";
        const string Op="Refresh Facing Worlds effects";
        static Shader Require(string name)
        {
            string path="Assets/Unreal2Unity/"+(name=="Scope" ? "UT99Scope.shader" : "UT99Motion.shader");
            var shader=AssetDatabase.LoadAssetAtPath<Shader>(path);
            if(!shader) throw new InvalidDataException("Shader missing or not imported at "+path);
            if(ShaderUtil.ShaderHasError(shader)) {
                var messages=ShaderUtil.GetShaderMessages(shader);
                var details=string.Join(" | ",messages.Select(m=>"line "+m.line+" "+m.message));
                throw new InvalidDataException("Shader compilation failed at "+path+" "+details);
            }
            if(shader.name!="Unreal2Unity/"+name) throw new InvalidDataException("Unexpected shader at "+path+" ("+shader.name+")");
            return shader;
        }
        static GameObject Child(Transform parent,string name)
        {
            var node=parent.Find(name);
            if(node) return node.gameObject;
            var obj=new GameObject(name);
            obj.transform.SetParent(parent,false);
            Undo.RegisterCreatedObjectUndo(obj,Op);
            return obj;
        }
        static T Part<T>(GameObject obj) where T:Component
        {
            var c=obj.GetComponent<T>();
            if(c) Undo.RecordObject(c,Op);
            else c=Undo.AddComponent<T>(obj);
            return c;
        }
        static T Asset<T>(string name,Func<T> create) where T:Object
        {
            var path=Folder+name;
            var asset=AssetDatabase.LoadAssetAtPath<T>(path);
            if(!asset) {
                if(File.Exists(path)) throw new IOException("Asset already exists at "+path);
                asset=create();
                AssetDatabase.CreateAsset(asset,path);
            }
            EditorUtility.SetDirty(asset);
            return asset;
        }
        sealed class Frames
        {
            internal Vector3[] points;
            internal Vector2[] uv;
            internal int width,height,rest;
            internal readonly Dictionary<string,Vector2Int> clips=new Dictionary<string,Vector2Int>(StringComparer.OrdinalIgnoreCase);
            internal Frames(string name)
            {
                using(var r=new BinaryReader(File.OpenRead(Common+"WeaponBaseline/Botpack/Models/FW59_"+name+".bytes"))) {
                    if(Encoding.ASCII.GetString(r.ReadBytes(4))!="FWA1") throw new InvalidDataException(name+" motion signature");
                    width=r.ReadInt32(); height=r.ReadInt32(); rest=r.ReadInt32();
                    int count=r.ReadInt32();
                    if(width<1 || width>16384 || height<2 || height>4096 || rest<0 || rest>=height || count<0 || count>4096)
                        throw new InvalidDataException(name+" motion dimensions");
                    for(int k=0;k<count;k++) {
                        string clip=Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
                        int start=r.ReadInt32(), length=r.ReadInt32();
                        r.ReadSingle();
                        if(start>=0 && length>0 && start<=height-length) clips[clip]=new Vector2Int(start,length);
                    }
                    uv=new Vector2[width];
                    for(int i=0;i<width;i++) uv[i]=new Vector2(r.ReadSingle(),r.ReadSingle());
                    points=new Vector3[width*height];
                    for(int i=0;i<points.Length;i++) points[i]=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
                    if(r.BaseStream.Position!=r.BaseStream.Length) throw new InvalidDataException(name+" motion length");
                }
            }
            internal Vector2Int Clip(params string[] names)
            {
                foreach(string name in names) if(clips.TryGetValue(name,out var clip)) return clip;
                return new Vector2Int(rest,1);
            }
            internal Texture2D Texture(string key)
            {
                return Asset(key+"Motion.asset",()=>{
                    var map=new Texture2D(width,height,TextureFormat.RGBAFloat,false,true);
                    map.filterMode=FilterMode.Point; map.wrapMode=TextureWrapMode.Clamp;
                    var colors=new Color[points.Length];
                    for(int i=0;i<points.Length;i++) {
                        var d=points[i]-points[rest*width+i%width];
                        colors[i]=new Color(d.x,d.y,d.z,1);
                    }
                    map.SetPixelData(colors,0); map.Apply(false,true);
                    return map;
                });
            }
            internal Mesh Bind(Mesh original,string key)
            {
                if(AssetDatabase.GetAssetPath(original)==Folder+key+"View.asset") return original;
                return Asset(key+"View.asset",()=>{
                    var mesh=Object.Instantiate(original);
                    var v=mesh.vertices;
                    var tex=mesh.uv;
                    var lookup=new Vector2[v.Length];
                    var bounds=mesh.bounds;
                    for(int i=0;i<v.Length;i++) {
                        int index=-1;
                        float best=float.MaxValue;
                        for(int w=0;w<width;w++) {
                            float d=(points[rest*width+w]-v[i]).sqrMagnitude;
                            if(d>best) continue;
                            if(tex.Length==v.Length) d+=.00000001f*(tex[i]-uv[w]).sqrMagnitude;
                            if(d<best) { index=w; best=d; }
                        }
                        if(index<0 || best>.000001f) throw new InvalidDataException("Motion does not match ready mesh "+key+" at vertex "+i);
                        lookup[i]=new Vector2((index+.5f)/width,0);
                    }
                    foreach(var vtx in points) bounds.Encapsulate(vtx);
                    mesh.bounds=bounds;
                    mesh.uv3=lookup;
                    return mesh;
                });
            }
        }
        static int Animate(Transform model,string key,UT99Pickup gun,int team,Shader shader)
        {
            var frames=new Frames(gun?gun.itemName:"Flag");
            var map=frames.Texture(gun?key:"Flag");
            if(map.width!=frames.width || map.height!=frames.height) throw new InvalidDataException(key+" motion cache size mismatch");
            var materials=new List<Material>();
            int part=0;
            foreach(var filter in model.GetComponentsInChildren<MeshFilter>(true)) {
                var renderer=filter.GetComponent<MeshRenderer>();
                if(!renderer || !filter.sharedMesh) continue;
                Undo.RecordObject(filter,Op); Undo.RecordObject(renderer,Op);
                filter.sharedMesh=frames.Bind(filter.sharedMesh,key+"_"+part++);
                var slots=renderer.sharedMaterials;
                for(int j=0;j<slots.Length;j++) {
                    var old=slots[j];
                    if(!old) throw new InvalidDataException("Missing skin for "+key);
                    var m=Asset(key+"_"+part+"_"+j+".mat",()=>new Material(shader));
                    m.shader=shader; m.mainTexture=old.mainTexture;
                    m.SetTexture("_MotionMap",map); m.SetFloat("_Cursor",frames.rest);
                    m.SetFloat("_LoopRate",gun?0f:29f); m.SetFloat("_Offset",team*.71f);
                    slots[j]=m;
                    materials.Add(m);
                }
                renderer.sharedMaterials=slots;
                EditorUtility.SetDirty(filter); EditorUtility.SetDirty(renderer);
                if(PrefabUtility.IsPartOfPrefabInstance(filter)) {
                    PrefabUtility.RecordPrefabInstancePropertyModifications(filter);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                }
            }
            if(materials.Count==0) throw new InvalidDataException("Missing animated renderer "+key);
            if(gun) {
                gun.motionSkins=materials.ToArray();
                gun.restFrame=frames.rest;
                var fire=frames.Clip("Fire","Shoot","Fire1","Shoot1","Throw");
                var alt=frames.Clip("AltFire","shot2","Fire2","Shoot2","boltloop","PreReset","Fire","Shoot","Fire1","Shoot1","Throw");
                if(gun.weaponGroup==5) alt=frames.Clip("boltloop","bolt");
                var select=frames.Clip("Select");
                var load=frames.Clip("Charging","Pull","Load1","Loading","Load","Wind");
                gun.clipStarts=new int[]{select.x,fire.x,alt.x,load.x};
                gun.clipLengths=new int[]{select.y,fire.y,alt.y,load.y};
                if(fire.y<2 || select.y<2) throw new InvalidDataException("Missing fire/select sequence on "+key);
            }
            return frames.height;
        }
        static void Scope(UT99Pickup gun,Shader scopeShader)
        {
            var rt=Asset("Scope.renderTexture",()=>new RenderTexture(640,640,16));
            var camera=Part<Camera>(Child(gun.transform,"Optic camera"));
            camera.targetTexture=rt; camera.fieldOfView=16; camera.aspect=1;
            camera.nearClipPlane=.12f; camera.farClipPlane=450f;
            camera.stereoTargetEye=StereoTargetEyeMask.None;
            camera.cullingMask=1 | (1<<4) | (1<<9) | (1<<11) | (1<<17);
            camera.enabled=false;
            var lens=Child(gun.transform,"Optic");
            lens.layer=10;
            var quad=Asset("Scope.asset",()=>{
                var mesh=new Mesh();
                mesh.vertices=new[]{new Vector3(-.5f,-.5f,0),new Vector3(-.5f,.5f,0),new Vector3(.5f,.5f,0),new Vector3(.5f,-.5f,0)};
                mesh.uv=new[]{Vector2.zero,Vector2.up,Vector2.one,Vector2.right};
                mesh.triangles=new[]{0,1,2,0,2,3}; mesh.RecalculateBounds(); return mesh;
            });
            Part<MeshFilter>(lens).sharedMesh=quad;
            var mat=Asset("Scope.mat",()=>new Material(scopeShader));
            mat.shader=scopeShader;
            mat.mainTexture=rt;
            Part<MeshRenderer>(lens).sharedMaterial=mat;
            lens.transform.localScale=Vector3.one*.38f;
            lens.SetActive(false);
            gun.optic=camera; gun.lens=lens;
        }
        static readonly string[] Events={
            "Step|Footstep1|Stone1|Step1","Jump|Jump1|MaleJump","Land|Land1|LandGrunt","Hurt|Injur1|Pain1","Death|Death1",
            "Spawn|Respawn|RespawnSound","Weapon|WeaponPickup|WeaponPick","Ammo|AmmoPick|AmmoPickup","Health|HealthPick|HealthPickup","Armor|ArmorPick|ArmorPickup",
            "Power|AmpPickup|UDamagePickup","Switch|Selecting|WeaponSwitch","Empty|DryFire","Travel|Teleport|Translocate","Blast|Explode1|Explosion1",
            "Impact|Ricochet|Ricochet1","Taken|FlagTaken","Return|FlagReturn|FlagReturned","Score|FlagCapture|Capture",
            "Pistol|EnforcerFire|AutoFire","Auto|M2AltFire","Pulse|PulseBolt","Launch|Rockfire|RocketFire","Charge|ImpactLoop","Load|EightLoad","Blade|BladeFire"
        };
        static int Audio(UT99Player player)
        {
            var dir=Common+"WeaponBaseline/Botpack/Audio";
            var clips=AssetDatabase.FindAssets("t:AudioClip",new[]{dir}).Select(AssetDatabase.GUIDToAssetPath)
                .ToLookup(p=>Path.GetFileNameWithoutExtension(p),StringComparer.OrdinalIgnoreCase);
            int local=0;
            player.eventSource=Part<AudioSource>(Child(player.transform,"Local effects"));
            player.eventSource.playOnAwake=false; player.eventSource.spatialBlend=0f;
            player.cues=new AudioClip[Events.Length];
            for(int i=0;i<Events.Length;i++) {
                string[] names=Events[i].Split('|');
                var path=names.Skip(1).SelectMany(n=>clips[n]).FirstOrDefault();
                var clip=path!=null ? AssetDatabase.LoadAssetAtPath<AudioClip>(path) : null;
                if(clip) local++;
                else clip=AssetDatabase.LoadAssetAtPath<AudioClip>(Common+"Audio59/"+names[0]+".wav");
                if(!clip) throw new InvalidDataException("Missing audio cue "+names[0]);
                player.cues[i]=clip;
                Debug.Log("[Face5.9] "+names[0]+" uses "+AssetDatabase.GetAssetPath(clip));
            }
            return local;
        }
        static void Lamp(Transform parent,Vector3 offset,Color color,float intensity,float reach)
        {
            var lamp=Part<Light>(Child(parent,"Facing 59 light"));
            lamp.transform.localPosition=offset;
            lamp.type=LightType.Point; lamp.range=reach; lamp.color=color; lamp.intensity=intensity;
            lamp.shadows=LightShadows.None; lamp.renderMode=LightRenderMode.Auto;
            lamp.cullingMask=1;
        }
        static int Lights(Transform root,UT99Player player)
        {
            var fx=root.Find("UT99 Flame FX");
            int lamps=0;
            if(fx) foreach(Transform site in fx) {
                Lamp(site,Vector3.up*.52f,new Color(1f,.47f,.18f),3.5f,6.8f);
                lamps++;
            }
            var moon=root.Find("Moonlight");
            if(moon && moon.GetComponent<Light>()) {
                var light=moon.GetComponent<Light>();
                Undo.RecordObject(light,Op);
                if(Mathf.Approximately(light.intensity,.42f)) light.intensity=.24f;
            }
            for(int i=0;i<2;i++) Lamp(player.match.bases[i],Vector3.up*1.08f,
                i==0?new Color(1,.045f,.012f):new Color(.07f,.25f,1),2.65f,4.65f);
            foreach(var renderer in root.Find("Geometry").GetComponentsInChildren<MeshRenderer>(true)) {
                var slots=renderer.sharedMaterials;
                bool changed=false;
                for(int j=0;j<slots.Length;j++) {
                    var m=slots[j];
                    if(!m || m.shader.name!="Standard" || m.renderQueue>2500) continue;
                    var path=AssetDatabase.GetAssetPath(m);
                    if(!path.StartsWith("Assets/Unreal2Unity/") || path.StartsWith(Folder) || !path.Contains("/Generated")) continue;
                    var copy=Asset("Stone"+AssetDatabase.AssetPathToGUID(path)+".mat",()=>{
                        var c=new Material(m);
                        c.color=m.color*new Color(.76f,.69f,.64f,1);
                        return c;
                    });
                    slots[j]=copy; changed=true;
                }
                if(changed) { Undo.RecordObject(renderer,Op); renderer.sharedMaterials=slots; EditorUtility.SetDirty(renderer); }
            }
            return lamps;
        }
        internal static string Install(Transform root,UT99Player player)
        {
            var scopeShader=Require("Scope");
            var motionShader=Require("Frame Motion");
            if(!AssetDatabase.IsValidFolder(Folder.TrimEnd('/'))) AssetDatabase.CreateFolder(Common.TrimEnd('/'),"Facing59");
            Undo.RecordObject(player,Op);
            int originals=Audio(player);
            int count=0;
            for(int team=0;team<2;team++) count+=Animate(player.match.flags[team].Find("Team flag"),"Flag"+team,null,team,motionShader);
            foreach(var gun in player.inventoryWeapons) {
                Undo.RecordObject(gun,Op);
                count+=Animate(gun.weaponModel,gun.itemName,gun,0,motionShader);
                if(gun.weaponGroup==10) Scope(gun,scopeShader);
                var pool=Child(Child(root,"Facing 59 projectiles").transform,gun.itemName).transform;
                if(!gun.launcher && (gun.projectileSpeed>0 || gun.weaponGroup==4)) {
                    gun.volley=new GameObject[12];
                    for(int i=0;i<gun.volley.Length;i++) {
                        var node=pool.Find("Flight "+i);
                        var copy=node?node.gameObject:Object.Instantiate(gun.projectileVisual,pool,false);
                        copy.name="Flight "+i; copy.SetActive(false); gun.volley[i]=copy;
                    }
                }
                if(gun.weaponGroup==5 && gun.shotLine) {
                    gun.shotLine.startColor=new Color(.25f,1,.35f);
                    gun.shotLine.endColor=new Color(.72f,1,.34f);
                    gun.shotLine.startWidth=.042f; gun.shotLine.endWidth=.06f;
                    EditorUtility.SetDirty(gun.shotLine);
                }
                Unreal2UnityPickupImporter.Save(gun);
            }
            foreach(var gate in root.GetComponentsInChildren<Unreal2UnityPortal>(true)) {
                Undo.RecordObject(gate,Op); gate.inventory=player; Unreal2UnityPickupImporter.Save(gate);
            }
            Unreal2UnityPickupImporter.Save(player);
            int lamps=Lights(root,player);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(root.gameObject.scene);
            return $"5.9 | {count} frames across 12 views and 2 flags. {lamps} torch lights and 2 base lights. {originals} local game cues, {Events.Length-originals} generated cues.";
        }
    }
}
#endif

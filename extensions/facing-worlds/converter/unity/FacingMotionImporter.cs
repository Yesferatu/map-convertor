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
            internal Vector3[] Barrel(Transform model,Transform gun)
            {
                float front=float.MinValue, back=float.MaxValue;
                for(int w=0;w<width;w++) {
                    float z=points[rest*width+w].z;
                    front=Mathf.Max(front,z);
                    back=Mathf.Min(back,z);
                }
                var result=new Vector3[height];
                int count=0;
                for(int w=0;w<width;w++) {
                    if(points[rest*width+w].z<front-(front-back)*.028f) continue;
                    count++;
                    for(int frame=0;frame<height;frame++) result[frame]+=points[frame*width+w];
                }
                if(count==0) throw new InvalidDataException("Missing Enforcer muzzle vertices");
                for(int frame=0;frame<height;frame++)
                    result[frame]=gun.InverseTransformPoint(model.TransformPoint(result[frame]/count));
                return result;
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
                if(gun && gun.weaponGroup==2) {
                    gun.barrelFrames=frames.Barrel(filter.transform,gun.transform);
                    filter.sharedMesh=Sleeve(filter.sharedMesh);
                }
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
                if(gun.weaponGroup==2) {
                    var enter=frames.Clip("T1");
                    var exit=frames.Clip("T2");
                    if(enter.y<2 || exit.y<2 || alt.y<2) throw new InvalidDataException("Missing Enforcer alternate animation");
                    gun.clipStarts=new int[]{select.x,fire.x,alt.x,load.x,enter.x,exit.x};
                    gun.clipLengths=new int[]{select.y,fire.y,alt.y,load.y,enter.y,exit.y};
                }
                if(fire.y<2 || select.y<2) throw new InvalidDataException("Missing fire/select sequence on "+key);
            }
            return frames.height;
        }
        static Mesh Sleeve(Mesh source)
        {
            // Only the open ring at the back of the desktop arm needs extending.
            return Asset("Enforcer510Sleeve.asset",()=>{
                var copy=Object.Instantiate(source);
                var vertices=copy.vertices;
                float min=vertices.Min(v=>v.z), span=vertices.Max(v=>v.z)-min;
                int moved=0;
                for(int i=0;i<vertices.Length;i++) {
                    if(vertices[i].z>min+.075f*span) continue;
                    vertices[i]+=new Vector3(.04f,-.58f,-.24f)*span;
                    moved++;
                }
                if(moved<3 || moved>=vertices.Length || span<=0)
                    throw new InvalidDataException("Cannot identify Enforcer sleeve edge");
                var bounds=source.bounds;
                foreach(var vertex in vertices) bounds.Encapsulate(vertex);
                copy.vertices=vertices;
                copy.bounds=bounds;
                return copy;
            });
        }
        static Mesh Disc(string name,Color center,Color rim,int rays)
        {
            return Asset(name+"510.asset",()=>{
                const int n=48;
                var points=new Vector3[n+1];
                var colors=new Color[n+1];
                var triangles=new int[n*3];
                colors[0]=center;
                for(int i=0;i<n;i++) {
                    float angle=i*2f*Mathf.PI/n;
                    float r=rays>0 && i%(n/rays)!=0 ? .32f : 1f;
                    points[i+1]=new Vector3(Mathf.Cos(angle),Mathf.Sin(angle),0)*r;
                    colors[i+1]=rim;
                    triangles[3*i+1]=i+1;
                    triangles[3*i+2]=1+(i+1)%n;
                }
                var mesh=new Mesh();
                mesh.vertices=points; mesh.colors=colors; mesh.uv=new Vector2[n+1];
                mesh.triangles=triangles; mesh.RecalculateBounds();
                return mesh;
            });
        }
        static Transform Graphic(Transform parent,string name,Mesh mesh,Material mat,float radius)
        {
            var obj=Child(parent,name);
            Part<MeshFilter>(obj).sharedMesh=mesh;
            var renderer=Part<MeshRenderer>(obj);
            renderer.sharedMaterial=mat;
            renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows=false;
            obj.transform.localScale=Vector3.one*radius;
            return obj.transform;
        }
        static void Enforcer(UT99Pickup gun,Transform pool)
        {
            const string dir=Common+"WeaponBaseline/Botpack/";
            var shell=AssetDatabase.LoadAssetAtPath<GameObject>(dir+"Models/Shellc.obj");
            var skin=AssetDatabase.LoadAssetAtPath<Texture2D>(dir+"Textures/Shellcase1.png");
            if(!shell || !skin) throw new InvalidDataException("Missing Shellc.obj or Shellcase1.png in "+dir);
            var filter=shell.GetComponentInChildren<MeshFilter>(true);
            if(!filter || !filter.sharedMesh || filter.sharedMesh.bounds.size.z<=0)
                throw new InvalidDataException("Invalid Shellc casing mesh");
            var sprite=Shader.Find("Sprites/Default");
            var solid=Shader.Find("Unlit/Texture");
            if(!sprite || !solid) throw new InvalidDataException("Missing Unity sprite or unlit texture shader");
            var brass=Asset("Brass510.mat",()=>new Material(solid));
            brass.mainTexture=skin;
            var fx=Asset("Pistol510.mat",()=>new Material(sprite));
            gun.casings=new Transform[20];
            for(int i=0;i<gun.casings.Length;i++) {
                var casing=Graphic(pool,"Brass "+i,filter.sharedMesh,brass,.058f/filter.sharedMesh.bounds.size.z);
                casing.gameObject.SetActive(false);
                gun.casings[i]=casing;
            }
            gun.viewShift=new Vector3(.012f,-.013f,-.045f);
            gun.desktopMuzzle=gun.barrelFrames[gun.restFrame];
            gun.muzzle.localPosition=gun.desktopMuzzle;
            if(gun.muzzleVisual) Undo.DestroyObjectImmediate(gun.muzzleVisual);
            var flash=Child(gun.muzzle,"Flash").transform;
            Graphic(flash,"Glow",Disc("Glow",new Color(1,.7f,.08f,.95f),new Color(1,.32f,0,0),0),fx,.094f);
            var star=Graphic(flash,"Core",Disc("Core",new Color(1,1,.87f,1),new Color(1,.62f,.04f,0),12),fx,.122f);
            star.localPosition=Vector3.back*.002f;
            gun.muzzleVisual=flash.gameObject;
            gun.muzzleVisual.SetActive(false);
            var mark=Disc("Mark",new Color(.06f,.04f,.02f,.96f),new Color(.12f,.09f,.06f,.12f),0);
            var smoke=Disc("Dust",new Color(.69f,.64f,.56f,.53f),new Color(.55f,.51f,.48f,0),0);
            var sparks=Disc("Sparks",new Color(1,.93f,.53f,1),new Color(1,.48f,.03f,0),8);
            gun.marks=new Transform[12]; gun.dust=new Transform[12]; gun.sparks=new Transform[12];
            for(int i=0;i<gun.marks.Length;i++) {
                gun.marks[i]=Graphic(pool,"Mark "+i,mark,fx,.046f);
                gun.dust[i]=Graphic(pool,"Dust "+i,smoke,fx,.09f);
                gun.sparks[i]=Graphic(pool,"Sparks "+i,sparks,fx,.17f);
                gun.marks[i].gameObject.SetActive(false);
                gun.dust[i].gameObject.SetActive(false);
                gun.sparks[i].gameObject.SetActive(false);
            }
            gun.shotLine.enabled=false;
            EditorUtility.SetDirty(gun.shotLine);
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
            "Step|stone02|Footstep1|Stone1|Step1","Jump|Jump1|MaleJump","Land|land01|MLand3|Land1|LandGrunt",
            "Hurt|injurM04|Injur1|Pain1","Death|deathc1|Death1","Spawn|Resp2A|RespawnSound2|Respawn",
            "Weapon|WeaponPickup|WeaponPick|GenPickSnd","Ammo|AmmoPick|AmmoPickup","Health|UTHealth|HealthPick|HealthPickup",
            "Armor|ArmorUT|ArmorPick|ArmorPickup","Power|AmpPickup|UDamagePickup","Switch|Cocking|Selecting|WeaponSwitch",
            "Empty|Click|DryFire","Travel|Teleport|Teleprt|TeleportSound|Translocate|ReturnTarget",
            "Blast|Expl04|Explg02|Explode1|Explosion1","Impact|Impact1|Ricochet|Ricochet1",
            "Taken|flagtaken","Return|ReturnSound|FlagReturn|FlagReturned","Score|CaptureSound2|FlagCapture|Capture",
            "Pistol|E_Shot|EnforcerFire|AutoFire","Auto|M2RegFire|M2AltFire","Pulse|PulseBolt",
            "Launch|Ignite|Rockfire|RocketFire","Charge|ImpactLoop","Load|Loading|EightLoad|BarrelMove",
            "Blade|StartBlade|BladeFire|RazorAlt","Blue capture|CaptureSound3","Casing|Shell2",
            "Second impact|Impact2","Ricochet|Ricochet"
        };
        internal static string[] SoundFolders()
        {
            return new[]{Common+"WeaponBaseline/Botpack/Audio",Common+"Audio510",Common+"Audio"}
                .Where(d=>AssetDatabase.IsValidFolder(d)).ToArray();
        }
        static AudioClip Resolve(ILookup<string,string> groups,IEnumerable<string> names)
        {
            foreach(var name in names) foreach(var path in groups[name]) {
                var clip=AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                if(clip) return clip;
            }
            return null;
        }
        static AudioSource BindSound(UT99Pickup gun,AudioSource source,string name,AudioClip clip)
        {
            if(!clip) return source;
            if(!source) source=Part<AudioSource>(Child(gun.transform,name));
            Undo.RecordObject(source,Op);
            source.clip=clip;
            source.playOnAwake=false;
            source.spatialBlend=0;
            EditorUtility.SetDirty(source);
            return source;
        }
        static void WeaponAudio(UT99Pickup gun,ILookup<string,string> groups)
        {
            string primary=null, alternate=null;
            switch(gun.weaponGroup) {
                case 2: primary="E_Shot"; alternate="E_Shot"; break;
                case 3: primary="GelShot"; alternate="GelShot"; break;
                case 6: primary="StartBlade"; alternate="RazorAlt"; break;
                case 8: primary="shot1"; alternate="Explode1"; break;
                case 9: primary="Ignite"; alternate="EightAltFire"; break;
                default: return;
            }
            gun.primaryAudio=BindSound(gun,gun.primaryAudio,"Primary audio",Resolve(groups,new[]{primary}));
            gun.alternateAudio=gun.weaponGroup==2 ? gun.primaryAudio :
                BindSound(gun,gun.alternateAudio,"Alternate audio",Resolve(groups,new[]{alternate}));
        }
        static int Audio(UT99Player player)
        {
            var groups=SoundFolders().SelectMany(dir=>AssetDatabase.FindAssets("t:AudioClip",new[]{dir})
                .Select(AssetDatabase.GUIDToAssetPath).OrderBy(p=>p,StringComparer.OrdinalIgnoreCase))
                .ToLookup(p=>Path.GetFileNameWithoutExtension(p),StringComparer.OrdinalIgnoreCase);
            int local=0;
            player.eventSource=Part<AudioSource>(Child(player.transform,"Local effects"));
            player.eventSource.playOnAwake=false; player.eventSource.spatialBlend=0f;
            player.cues=new AudioClip[Events.Length];
            for(int i=0;i<Events.Length;i++) {
                string[] names=Events[i].Split('|');
                var clip=Resolve(groups,names.Skip(1));
                if(clip) local++;
                else if((i>=16 && i<=19) || i==26)
                    throw new InvalidDataException("Missing Botpack sound "+names[1]+". Check the WeaponBaseline/Botpack/Audio export.");
                else {
                    string fallback=i>27?"Impact":names[0];
                    clip=AssetDatabase.LoadAssetAtPath<AudioClip>(i==27 ? Common+"Brass510.wav" : Common+"Audio59/"+fallback+".wav");
                    if(!clip) throw new InvalidDataException("Missing audio cue "+names[0]);
                    Debug.LogWarning("[Face5.10] Generated fallback for "+names[0]+" ("+names[1]+")");
                }
                player.cues[i]=clip;
                Debug.Log("[Face5.10] "+names[0]+" uses "+AssetDatabase.GetAssetPath(clip));
            }
            foreach(var gun in player.inventoryWeapons) {
                Undo.RecordObject(gun,Op);
                WeaponAudio(gun,groups);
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
                if(gun.weaponGroup==2) Enforcer(gun,pool);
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
            return $"5.10 | {count} frames across 12 views and 2 flags. {lamps} torch lights and 2 base lights. {originals} local game cues, {Events.Length-originals} generated cues.";
        }
    }
}
#endif

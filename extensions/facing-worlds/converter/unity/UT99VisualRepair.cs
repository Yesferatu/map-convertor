#if UNITY_EDITOR && UDON
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;
using UnityEditor.SceneManagement;

namespace Unreal2Unity
{
    internal static class UT99VisualRepair
    {
        const string Menu="Tools/Unreal2Unity/";
        const string Action="Repair sky and mark teleporters";
        const string Beacon="UT99 Portal Beacon";
        const string ShaderName="Unreal2Unity/Portal Energy";
        const string DirectoryName="Assets/Unreal2Unity/Common/PortalBeacons";
        const string Log="[UT99 Visuals] ";
        static readonly Color32[] Colors={new Color32(255,52,22,255),new Color32(33,100,255,255)};
        const string Arrival="UT99 Arrival Burst";
        static void Both() { Run(true,true,false); }
        static void Mark() { Run(false,true,false); }
        static void Remove() { Run(false,true,true); }
        static void SkyOnly() { Run(true,false,false); }

        static void Run(bool sky,bool portals,bool remove)
        {
            var root=Selection.activeTransform;
            while (root && !root.Find("Geometry")) root=root.parent;
            if (!root || EditorApplication.isPlayingOrWillChangePlaymode ||
                root.gameObject.scene!=UnityEngine.SceneManagement.SceneManager.GetActiveScene())
            {
                EditorUtility.DisplayDialog(Action,"Exit Play mode and select the imported UnrealLevel root in the active scene.","OK");
                return;
            }
            Undo.IncrementCurrentGroup();
            int undo=Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(Action);
            try
            {
                string result="";
                if (sky) result=RepairSky(root);
                if (portals) result+=" "+MarkGates(root.Find("Teleporters"),remove);
                EditorSceneManager.MarkSceneDirty(root.gameObject.scene);
                Undo.CollapseUndoOperations(undo);
                Debug.Log(Log+result.Trim()+" Check the scene and save when ready.",root);
            }
            catch (Exception ex)
            {
                Undo.RevertAllDownToGroup(undo);
                Debug.LogError(Log+"Scene changes reverted. "+ex,root);
            }
        }

        static void Change(UnityEngine.Object value)
        {
            Undo.RecordObject(value,Action);
        }

        static void Dirty(UnityEngine.Object value)
        {
            EditorUtility.SetDirty(value);
            if (PrefabUtility.IsPartOfPrefabInstance(value))
                PrefabUtility.RecordPrefabInstancePropertyModifications(value);
        }

        static string Pair(Unreal2UnityPortal gate)
        {
            string a=gate.transform.parent.name,b=gate.destination.transform.parent.name;
            return string.CompareOrdinal(a,b)<0 ? a+" | "+b : b+" | "+a;
        }

        internal static string MarkGates(Transform group,bool remove)
        {
            if (!group) return "No Teleporters group found.";
            var valid=new List<Unreal2UnityPortal>();
            int removed=0,skipped=0;
            foreach (Transform marker in group)
            {
                var gate=marker.Find("VRChat Trigger");
                if (!gate) continue;
                var old=gate.Find(Beacon);
                var portal=gate.GetComponent<Unreal2UnityPortal>();
                var box=gate.GetComponent<BoxCollider>();
                var backing=portal ? UdonSharpEditor.UdonSharpEditorUtility.GetBackingUdonBehaviour(portal) : null;
                bool linked=portal && backing && backing.enabled && portal.destination && portal.landing &&
                    portal.destination.transform.IsChildOf(group) && portal.landing.IsChildOf(group) &&
                    gate.gameObject.activeInHierarchy && box && box.enabled && box.isTrigger;
                if (old && !IsBeacon(old))
                {
                    Debug.LogWarning(Log+"Preserved a custom child under "+marker.name,old);
                    skipped++;
                    continue;
                }
                if (remove || !linked)
                {
                    if (old) { Undo.DestroyObjectImmediate(old.gameObject); removed++; }
                    if (portal && portal.arrivalBurst && portal.arrivalBurst.name==Arrival &&
                        portal.arrivalBurst.transform.parent==portal.landing && IsBeacon(portal.arrivalBurst.transform)) {
                        Change(portal);
                        Undo.DestroyObjectImmediate(portal.arrivalBurst.gameObject);
                        portal.arrivalBurst=null;
                        Dirty(portal);
                        UdonSharpEditor.UdonSharpEditorUtility.CopyProxyToUdon(portal);
                    }
                    if (!remove) skipped++;
                    continue;
                }
                valid.Add(portal);
            }
            if (remove) return "Removed "+removed+" teleporter markers.";
            if (valid.Count==0)
            {
                Debug.LogWarning(Log+"No linked, active VRChat Trigger entrances found. Check the selected level and portal references.",group);
                return "No active entrances marked.";
            }
            var shader=Shader.Find(ShaderName);
            if (!shader || ShaderUtil.ShaderHasError(shader))
                throw new InvalidOperationException("Check UT99PortalEnergy.shader in the Console.");
            const string common="Assets/Unreal2Unity/Common";
            if (!AssetDatabase.IsValidFolder(common)) throw new DirectoryNotFoundException(common);
            if (!AssetDatabase.IsValidFolder(DirectoryName))
                AssetDatabase.CreateFolder(common,"PortalBeacons");
            var match=group.parent.GetComponentInChildren<UT99Match>(true);
            if(!match || match.bases==null || match.bases.Length!=2 || !match.bases[0] || !match.bases[1])
                throw new InvalidDataException("Cannot choose the teleporter color without both team bases.");
            var geometry=group.parent.Find("Geometry");
            if(!geometry) throw new InvalidDataException("Missing map geometry for teleporter wall light.");
            var surfaces=geometry.GetComponentsInChildren<MeshFilter>();
            var rings=ArrivalMesh();
            int lit=0;
            foreach (var portal in valid) {
                var gate=portal.transform;
                var box=gate.GetComponent<BoxCollider>();
                var p=gate.position;
                int team=(p-match.bases[0].position).sqrMagnitude<(p-match.bases[1].position).sqrMagnitude ? 0 : 1;
                var old=gate.Find(Beacon);
                var core=old ? old.GetComponent<MeshRenderer>() : NewVisual(gate,Beacon);
                Change(core.transform);
                core.transform.localScale=Vector3.one;
                core.transform.localRotation=Quaternion.identity;
                core.transform.localPosition=box.center+Vector3.up*(1.38f-box.size.y*.5f);
                var mesh=EnergyMesh(core.transform,surfaces);
                if(mesh.vertexCount>4) lit++;
                Assign(core,mesh,EnergyMaterial(shader,team));
                if(portal.arrivalBurst && (portal.arrivalBurst.name!=Arrival ||
                    portal.arrivalBurst.transform.parent!=portal.landing || !IsBeacon(portal.arrivalBurst.transform)))
                    throw new InvalidDataException("Preserving an unrecognized arrival effect on "+gate.parent.name);
                Change(portal);
                if(!portal.arrivalBurst) portal.arrivalBurst=NewVisual(portal.landing,Arrival);
                Assign(portal.arrivalBurst,rings,EnergyMaterial(shader,1));
                portal.arrivalBurst.gameObject.SetActive(false);
                Dirty(portal);
                UdonSharpEditor.UdonSharpEditorUtility.CopyProxyToUdon(portal);
            }
            return valid.Count+" team-colored vortex entrances and local arrival bursts. "+lit+
                " with nearby wall lighting. "+valid.Select(Pair).Distinct().Count()+" routes. "+skipped+" skipped.";
        }

        static MeshRenderer NewVisual(Transform parent,string label)
        {
            var obj=new GameObject(label,typeof(MeshFilter),typeof(MeshRenderer));
            obj.transform.SetParent(parent,false);
            Undo.RegisterCreatedObjectUndo(obj,Action);
            return obj.GetComponent<MeshRenderer>();
        }

        static void Assign(MeshRenderer renderer,Mesh mesh,Material material)
        {
            var filter=renderer.GetComponent<MeshFilter>();
            Change(filter); Change(renderer);
            filter.sharedMesh=mesh;
            renderer.sharedMaterial=material;
            renderer.enabled=true;
            renderer.shadowCastingMode=ShadowCastingMode.Off;
            renderer.receiveShadows=false;
            renderer.lightProbeUsage=LightProbeUsage.Off;
            renderer.reflectionProbeUsage=ReflectionProbeUsage.Off;
            Dirty(filter); Dirty(renderer); Dirty(renderer.transform);
        }

        static bool IsBeacon(Transform t)
        {
            var mf=t.GetComponent<MeshFilter>();
            if(t.childCount!=0 || !mf || !mf.sharedMesh || !t.GetComponent<MeshRenderer>() ||
                t.GetComponents<Component>().Length!=3) return false;
            string path=AssetDatabase.GetAssetPath(mf.sharedMesh);
            return path==DirectoryName+"/RingV1.asset" || path==DirectoryName+"/Arrival57.asset" ||
                path.StartsWith(DirectoryName+"/Vortex57",StringComparison.Ordinal);
        }

        static Material EnergyMaterial(Shader shader,int team)
        {
            string path=DirectoryName+(team==0?"/Red57.mat":"/Blue57.mat");
            var old=AssetDatabase.LoadAssetAtPath<Material>(path);
            if(old && old.shader==shader) return old;
            if(File.Exists(path)) throw new IOException("Unrelated material at "+path);
            var mat=new Material(shader);
            mat.SetColor("_Tint",Colors[team]);
            AssetDatabase.CreateAsset(mat,path);
            return mat;
        }

        static Mesh EnergyMesh(Transform origin,MeshFilter[] surfaces)
        {
            var v=new List<Vector3>{new Vector3(-1,-1,0),new Vector3(1,-1,0),
                new Vector3(1,1,0),new Vector3(-1,1,0)};
            var uv=new List<Vector3>(v);
            var indices=new List<int>{0,1,2,0,2,3};
            var region=new Bounds(Vector3.zero,new Vector3(5.6f,2.1f,5.6f));
            foreach(var surface in surfaces) {
                var renderer=surface.GetComponent<MeshRenderer>();
                var mesh=surface.sharedMesh;
                if (!renderer || !renderer.enabled || !mesh || !mesh.isReadable ||
                    renderer.bounds.SqrDistance(origin.position)>10f) continue;
                var toLocal=origin.worldToLocalMatrix*surface.transform.localToWorldMatrix;
                var points=mesh.vertices;
                var triangles=mesh.triangles;
                for(int k=0;k<triangles.Length;k+=3) {
                    var a=toLocal.MultiplyPoint3x4(points[triangles[k]]);
                    var b=toLocal.MultiplyPoint3x4(points[triangles[k+1]]);
                    var c=toLocal.MultiplyPoint3x4(points[triangles[k+2]]);
                    var bounds=new Bounds(a,Vector3.zero);
                    bounds.Encapsulate(b); bounds.Encapsulate(c);
                    if(!region.Intersects(bounds)) continue;
                    var normal=Vector3.Cross(b-a,c-a).normalized;
                    if(Mathf.Abs(normal.y)>.45f || Vector3.Dot(normal,a)>=0) continue;
                    int n=v.Count;
                    v.Add(a); v.Add(b); v.Add(c);
                    for(int j=0;j<3;j++) { indices.Add(n+j); uv.Add(Vector3.forward); }
                }
            }
            var effect=new Mesh { name="Portal vortex",indexFormat=IndexFormat.UInt32 };
            effect.SetVertices(v); effect.SetUVs(0,uv); effect.SetTriangles(indices,0);
            var extent=effect.bounds;
            extent.Encapsulate(new Bounds(Vector3.zero,Vector3.one*3.4f));
            effect.bounds=extent;
            AssetDatabase.CreateAsset(effect,AssetDatabase.GenerateUniqueAssetPath(DirectoryName+"/Vortex57.asset"));
            return effect;
        }

        static Mesh ArrivalMesh()
        {
            string path=DirectoryName+"/Arrival57.asset";
            var old=AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if(old) return old;
            if(File.Exists(path)) throw new IOException("Unrelated mesh at "+path);
            const int count=32;
            var v=new List<Vector3>();
            var uv=new List<Vector3>();
            var indices=new List<int>();
            for(int j=0;j<=count;j++) {
                float u=(float)j/count;
                var d=Quaternion.Euler(0,u*360f,0)*Vector3.forward;
                v.Add(d-Vector3.up*1.5f);
                v.Add(d+Vector3.up*1.5f);
                uv.Add(new Vector3(u,-1.5f,2)); uv.Add(new Vector3(u,1.5f,2));
                int i=2*j;
                if(j>0) indices.AddRange(new[]{i-2,i-1,i,i,i-1,i+1});
            }
            var result=new Mesh { name="Arrival rings" };
            result.SetVertices(v); result.SetUVs(0,uv); result.SetTriangles(indices,0);
            result.RecalculateBounds();
            AssetDatabase.CreateAsset(result,path);
            return result;
        }

        static MeshFilter FindMesh(Transform group,string suffix)
        {
            if (!group) return null;
            var matches=group.GetComponentsInChildren<MeshFilter>(true)
                .Where(m=>m.sharedMesh && m.name.EndsWith("_"+suffix,StringComparison.OrdinalIgnoreCase)).ToArray();
            return matches.Length==1 ? matches[0] : null;
        }

        internal static string RepairSky(Transform root)
        {
            var geometry=root.Find("Geometry");
            var stars=FindMesh(geometry,"NghSky3");
            var nebula=FindMesh(geometry,"newneb1");
            var rocks=FindMesh(root.Find("Sky"),"jboulder2");
            var anchor=stars ? stars : nebula ? nebula : rocks;
            if(!anchor) return "No matching detached sky room or asteroid group.";
            string parent=Path.GetDirectoryName(AssetDatabase.GetAssetPath(anchor.sharedMesh));
            if (string.IsNullOrEmpty(parent)) return "No generated BSP assets. Sky unchanged.";
            parent=parent.Replace('\\','/');
            var location=new DirectoryInfo(parent);
            if (!location.Name.StartsWith("Generated",StringComparison.Ordinal) || location.Parent==null)
                return "Custom sky mesh location. Sky unchanged.";
            string json=Path.Combine(location.Parent.FullName,"scene.json");
            if (!File.Exists(json)) return "Missing scene.json beside the generated folder. Sky unchanged.";
            var scene=JsonUtility.FromJson<Scene>(File.ReadAllText(json));
            if (scene?.meta==null || !string.Equals(Path.GetFileName(scene.meta.source),"CTF-Face.unr",StringComparison.OrdinalIgnoreCase)
                || !(scene.meta.uu_per_metre>0)) return "Sky repair is limited to CTF-Face. Sky unchanged.";
            float scale=scene.meta.uu_per_metre;
            string result;
            if (RoomPiece(stars,parent,scale,16,-7295) && RoomPiece(nebula,parent,scale,4,-5759))
            {
                foreach (var section in new[]{stars,nebula})
                {
                    var mr=section.GetComponent<MeshRenderer>();
                    Change(mr);
                    mr.enabled=false;
                    Dirty(mr);
                    foreach(var collider in section.GetComponents<MeshCollider>()) {
                        if(collider.sharedMesh!=section.sharedMesh || collider.isTrigger) continue;
                        Change(collider);
                        collider.enabled=false;
                        Dirty(collider);
                    }
                    if(mr.enabled) throw new InvalidOperationException("Could not hide "+section.name);
                }
                result="Detached star and nebula room hidden.";
            }
            else if(!stars && !nebula) result="No detached room pair in Geometry.";
            else {
                result="Detached room did not match both expected meshes. World renderers preserved.";
                Debug.LogWarning(Log+result,root);
            }
            if(!rocks || !AssetDatabase.GetAssetPath(rocks.sharedMesh).StartsWith(parent+"/",StringComparison.OrdinalIgnoreCase))
                return result+" No matching generated asteroid group.";
            try { return RepairRocks(root,rocks,parent,result); }
            catch(InvalidDataException e) {
                Debug.LogWarning(Log+"Asteroid projection skipped. "+e.Message,rocks);
                return result+" Asteroid projection skipped. "+e.Message;
            }
        }

        static string RepairRocks(Transform root,MeshFilter rocks,string parent,string result)
        {
            const string key="/UT99FaceRocksV1";
            var renderer=rocks.GetComponent<MeshRenderer>();
            var original=rocks.sharedMesh;
            if (!renderer || !renderer.sharedMaterial || !renderer.sharedMaterial.mainTexture ||
                renderer.sharedMaterial.shader.name!="Unreal2Unity/DirectionalSky" ||
                renderer.sharedMaterial.GetFloat("_World")>.5f)
                return result+" Missing asteroid texture or custom material. Asteroids unchanged.";
            var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(parent+key+".asset");
            var mat=AssetDatabase.LoadAssetAtPath<Material>(parent+key+".mat");
            if (mesh && mat && original==mesh && (renderer.sharedMaterial==mat || (renderer.sharedMaterial.mainTexture==mat.mainTexture && renderer.sharedMaterial.renderQueue==mat.renderQueue)))
                return result+" Asteroid repair already installed.";
            if (original.vertexCount!=3360 || original.subMeshCount!=1 || !original.isReadable)
                return result+" Unrecognized asteroid mesh. Asteroids unchanged.";
            var sky=root.Find("Sky").GetComponentsInChildren<MeshRenderer>(true);
            int last=sky.Where(r=>r!=renderer && r.sharedMaterial && r.sharedMaterial.shader==renderer.sharedMaterial.shader)
                .Select(r=>r.sharedMaterial.renderQueue).DefaultIfEmpty(2510).Max();
            if (last>=2999) return result+" Custom sky queues detected. Asteroid material preserved.";
            if (!mesh)
            {
                if (File.Exists(parent+key+".asset")) throw new IOException("Unexpected asteroid mesh asset.");
                mesh=ProjectedRocks(original);
                AssetDatabase.CreateAsset(mesh,parent+key+".asset");
            }
            if (!mat)
            {
                if (File.Exists(parent+key+".mat")) throw new IOException("Unexpected asteroid material asset.");
                mat=new Material(renderer.sharedMaterial);
                mat.renderQueue=last+1;
                if (mat.HasProperty("_SolidSkyCull")) mat.SetFloat("_SolidSkyCull",1);
                AssetDatabase.CreateAsset(mat,parent+key+".mat");
            }
            if (!mesh || !mat || mesh.vertexCount!=original.vertexCount ||
                mat.mainTexture!=renderer.sharedMaterial.mainTexture || mat.renderQueue<=last)
                throw new InvalidOperationException("Existing repair files do not match this sky. Original assets retained.");
            Change(rocks); Change(renderer);
            rocks.sharedMesh=mesh;
            renderer.sharedMaterial=mat;
            Dirty(rocks); Dirty(renderer);
            return result+" Reprojected 10 asteroids in front of the distant sky.";
        }

        static bool RoomPiece(MeshFilter mf,string parent,float units,int faces,int low)
        {
            if (!mf || !mf.GetComponent<MeshRenderer>() ||
                !AssetDatabase.GetAssetPath(mf.sharedMesh).StartsWith(parent+"/",StringComparison.OrdinalIgnoreCase)) return false;
            var mesh=mf.sharedMesh;
            if(mesh.vertexCount!=faces*3) {
                if(mesh.vertexCount!=faces*6 || !mesh.isReadable) return false;
                var positions=mesh.vertices;
                for(int i=0;i<faces*3;i++)
                    if(!positions[i].Equals(positions[i+faces*3])) return false;
            }
            var b=mesh.bounds;
            return Vector3.Distance(b.min*units,new Vector3(-914,low,-11027))<1f &&
                   Vector3.Distance(b.max*units,new Vector3(1134,-3711,-8979))<1f;
        }

        static int Leader(int[] links,int index)
        {
            while (links[index]!=index) index=links[index];
            return index;
        }

        // Match the orientation and scale of the visible part of the original skin.
        static void Align(int[] ids,Vector2[] uv,Vector2[] source,Vector3[] normals,Vector3 view,float radius)
        {
            Vector2 mean=Vector2.zero,center=Vector2.zero;
            float total=0;
            foreach (int i in ids)
            {
                float weight=Mathf.Pow(Mathf.Max(0,-Vector3.Dot(normals[i],view)),4);
                mean+=weight*uv[i]/radius;
                center+=weight*source[i];
                total+=weight;
            }
            if (total<.00001f) throw new InvalidDataException("No forward-facing asteroid texture.");
            mean/=total;
            center/=total;
            Vector2 direct=Vector2.zero,mirror=Vector2.zero;
            float spread=0;
            foreach (int i in ids)
            {
                float weight=Mathf.Pow(Mathf.Max(0,-Vector3.Dot(normals[i],view)),4);
                Vector2 a=uv[i]/radius-mean,b=source[i]-center;
                direct+=weight*new Vector2(a.x*b.x+a.y*b.y,a.x*b.y-a.y*b.x);
                mirror+=weight*new Vector2(a.x*b.x-a.y*b.y,a.x*b.y+a.y*b.x);
                spread+=weight*a.sqrMagnitude;
            }
            bool flip=mirror.sqrMagnitude>=direct.sqrMagnitude;
            var rot=flip ? mirror : direct;
            if (rot.magnitude<.0001f || spread<.0001f) throw new InvalidDataException("No stable texture orientation.");
            float size=Mathf.Clamp(rot.magnitude/spread,.149f,.245f);
            rot=rot.normalized*size;
            center.x=Mathf.Clamp(center.x,.02f+size,.98f-size);
            center.y=Mathf.Clamp(center.y+1,.02f+size,.98f-size);
            foreach (int i in ids)
            {
                var a=uv[i]/radius;
                if (flip) a.y=-a.y;
                uv[i]=center+new Vector2(a.x*rot.x-a.y*rot.y,a.x*rot.y+a.y*rot.x);
            }
        }

        static Mesh ProjectedRocks(Mesh original)
        {
            var p=original.vertices;
            var tri=original.triangles;
            var normal=original.normals;
            if (normal.Length!=p.Length || tri.Length!=3360)
                throw new InvalidDataException("Asteroid normals or triangle count differ from CTF-Face.");
            var links=Enumerable.Range(0,p.Length).ToArray();
            var first=new Dictionary<Vector3,int>();
            for (int i=0;i<tri.Length;i++)
            {
                int v=tri[i];
                int anchor=tri[i-i%3];
                links[Leader(links,v)]=Leader(links,anchor);
                if (first.TryGetValue(p[v],out int other))
                    links[Leader(links,v)]=Leader(links,other);
                else first.Add(p[v],v);
            }
            var clusters=Enumerable.Range(0,p.Length).GroupBy(i=>Leader(links,i)).ToArray();
            if (clusters.Length!=10 || clusters.Any(g=>g.Count()!=336))
                throw new InvalidDataException("Expected ten disconnected CTF-Face asteroids.");
            var uv=new Vector2[p.Length];
            var sourceUV=original.uv;
            if (sourceUV.Length!=p.Length) throw new InvalidDataException("Missing asteroid texture coordinates.");
            foreach (var group in clusters)
            {
                var b=new Bounds(p[group.First()],Vector3.zero);
                foreach (int i in group) b.Encapsulate(p[i]);
                Vector3 view=b.center.normalized;
                var reference=Mathf.Abs(view.y)>.92f ? Vector3.forward : Vector3.up;
                var x=Vector3.Cross(reference,view).normalized;
                var y=Vector3.Cross(view,x);
                float radius=0;
                foreach (int i in group)
                {
                    float depth=Vector3.Dot(p[i],view);
                    if (depth<=0) throw new InvalidDataException("Asteroid crosses the sky origin.");
                    uv[i]=new Vector2(Vector3.Dot(p[i],x),Vector3.Dot(p[i],y))/depth;
                    radius=Mathf.Max(radius,uv[i].magnitude);
                }
                if (radius<.0001f) throw new InvalidDataException("Empty asteroid projection.");
                Align(group.ToArray(),uv,sourceUV,normal,view,radius);
            }
            var front=new List<int>();
            for (int k=0;k<tri.Length;k+=3)
            {
                int a=tri[k];
                if (Vector3.Dot(normal[a],p[a])>0.00001f) continue;
                front.Add(a); front.Add(tri[k+1]); front.Add(tri[k+2]);
            }
            if (front.Count<1200 || front.Count>1800) throw new InvalidDataException("Unexpected asteroid face orientation.");
            var mesh=UnityEngine.Object.Instantiate(original);
            mesh.uv=uv;
            mesh.SetTriangles(front,0,false);
            mesh.bounds=original.bounds;
            return mesh;
        }
    }
}
#endif

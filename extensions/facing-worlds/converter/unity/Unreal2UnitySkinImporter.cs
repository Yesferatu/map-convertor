#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Unreal2Unity
{
    internal static class Unreal2UnitySkinImporter
    {
        const string Action = "Repair pickup textures";
        const string Prefix = "[UT99 Skins] ";
        const string Folder = "Assets/Unreal2Unity/Common/PickupMaterials";
        static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;

        static void Repair()
        {
            var root = Selection.activeTransform;
            while (root && !root.Find("Pickups")) root = root.parent;
            if (!root || !root.gameObject.scene.isLoaded || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Exit Play mode and select the imported level root.");
            string file = EditorUtility.OpenFilePanel("Select this map's scene.json inside Assets",Application.dataPath,"json");
            if (string.IsNullOrEmpty(file)) return;
            file = Path.GetFullPath(file).Replace('\\','/');
            string assets = Application.dataPath.Replace('\\','/') + "/";
            if (!file.StartsWith(assets,StringComparison.OrdinalIgnoreCase) || !IgnoreCase.Equals(Path.GetFileName(file),"scene.json"))
                throw new IOException("Choose this level's scene.json under Assets.");
            var scene = JsonUtility.FromJson<Scene>(File.ReadAllText(file));
            if (scene?.meta == null || scene.pickups == null || scene.pickups.Length == 0)
                throw new InvalidDataException("No pickup definitions in this file.");
            Unreal2UnityCommonImporter.Prepare(scene);
            if (!EditorUtility.DisplayDialog(Action,"Apply skins from "+scene.meta.source+" to "+root.name+"? Save a scene copy first.","Apply","Cancel")) return;
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(Action);
            try
            {
                Apply(root.gameObject,scene,Path.GetDirectoryName("Assets/"+file.Substring(assets.Length)).Replace('\\','/'));
            }
            finally { Undo.CollapseUndoOperations(group); }
        }

        sealed class Model
        {
            public string path;
            public readonly List<string> skins = new List<string>();
            public readonly List<int> counts = new List<int>();
            public Model(string source)
            {
                path = source;
                foreach (string line in File.ReadLines(path))
                {
                    if (line.StartsWith("usemtl ",StringComparison.Ordinal))
                    {
                        skins.Add(line.Substring(7).Trim());
                        counts.Add(0);
                    }
                    else if (line.StartsWith("f ",StringComparison.Ordinal) && counts.Count>0)
                        counts[counts.Count-1]+=3;
                }
                if (skins.Count==0 || counts.Contains(0)) throw new InvalidDataException("Missing OBJ material groups in "+path);
            }

            public int[] Match(Mesh mesh,Material[] current)
            {
                if (!mesh.HasVertexAttribute(VertexAttribute.TexCoord0) || mesh.subMeshCount!=skins.Count) return null;
                var order = new int[skins.Count];
                var used = new bool[skins.Count];
                for (int i=0;i<order.Length;i++)
                {
                    long count=mesh.GetIndexCount(i);
                    string hint=i<current.Length && current[i] ? current[i].name : "";
                    int exact=-1, possible=-1, matches=0;
                    for (int j=0;j<skins.Count;j++)
                    {
                        if (used[j] || counts[j]!=count) continue;
                        if (IgnoreCase.Equals(skins[j],hint)) exact=j;
                        possible=j;
                        matches++;
                    }
                    if (exact<0 && matches!=1) return null;
                    order[i]=exact>=0 ? exact : possible;
                    used[order[i]]=true;
                }
                return order;
            }

            static float Number(string s) => float.Parse(s,CultureInfo.InvariantCulture);

            // Only for the converter's wedge-indexed OBJ format when Unity merged slots or lost UVs.
            public Mesh Restore(string target)
            {
                var cached=AssetDatabase.LoadAssetAtPath<Mesh>(target);
                if (cached) return cached;
                if (File.Exists(target)) throw new IOException("Occupied mesh path "+target);
                var points=new List<Vector3>();
                var uv=new List<Vector2>();
                var groups=new List<List<int>>();
                foreach (string line in File.ReadLines(path))
                {
                    var words=line.Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries);
                    if (words.Length==0) continue;
                    switch (words[0])
                    {
                        case "v": points.Add(new Vector3(-Number(words[1]),Number(words[2]),Number(words[3]))); break;
                        case "vt": uv.Add(new Vector2(Number(words[1]),Number(words[2]))); break;
                        case "usemtl": groups.Add(new List<int>()); break;
                        case "f":
                            if (words.Length!=4 || groups.Count==0) throw new InvalidDataException("Unexpected OBJ face in "+path);
                            for (int i=3;i>=1;i--)
                            {
                                var pair=words[i].Split('/');
                                if (pair.Length<2 || pair[0]!=pair[1]) throw new InvalidDataException("Non-exporter UV index in "+path);
                                int v=int.Parse(pair[0],CultureInfo.InvariantCulture)-1;
                                if (v<0 || v>=points.Count) throw new InvalidDataException("Invalid vertex in "+path);
                                groups[groups.Count-1].Add(v);
                            }
                            break;
                    }
                }
                if (uv.Count!=points.Count || groups.Count!=skins.Count || points.Count==0)
                    throw new InvalidDataException("Incomplete UVs or face groups in "+path);
                var mesh=new Mesh { name=Path.GetFileNameWithoutExtension(path), indexFormat=points.Count>65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                mesh.SetVertices(points);
                mesh.SetUVs(0,uv);
                mesh.subMeshCount=groups.Count;
                for (int i=0;i<groups.Count;i++) mesh.SetTriangles(groups[i],i,false);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                AssetDatabase.CreateAsset(mesh,target);
                if (!AssetDatabase.Contains(mesh)) throw new IOException("Could not write "+target);
                return mesh;
            }
        }

        static string CleanName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            string name=value.Trim().Trim('\'','"');
            name=name.Substring(name.LastIndexOf('.')+1);
            if (name.IndexOfAny(new[]{'/','\\',':'})>=0) return "";
            return name;
        }

        static Texture2D Image(Scene scene,string directory,string name)
        {
            if (string.IsNullOrEmpty(name) || IgnoreCase.Equals(name,"untextured")) return null;
            string key="textures/"+name+".png";
            string path=Unreal2UnityCommonImporter.Resolve(scene,key,directory+"/"+key);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        internal static int FlagTeam(DecorationDef def)
        {
            string name=Path.GetFileNameWithoutExtension(def.flag_texture).ToLowerInvariant();
            if(name.Contains("red") || name.EndsWith("flagr")) return 0;
            if(name.Contains("blue") || name.EndsWith("flagb")) return 1;
            throw new InvalidDataException("Unrecognized flag team texture "+def.flag_texture);
        }

        static Texture2D Cloth(Scene scene,DecorationDef def)
        {
            int team=FlagTeam(def);
            var source=AssetDatabase.LoadAssetAtPath<Texture2D>(def.flag_texture);
            if(!source) throw new InvalidDataException("Missing flag asset "+def.flag_texture);
            var red=scene.decorations.Single(x=>IgnoreCase.Equals(x.@class,"FlagBase") && FlagTeam(x)==0);
            var master=AssetDatabase.LoadAssetAtPath<Texture2D>(red.flag_texture);
            if(!master || !IgnoreCase.Equals(master.name,"JpflagR"))
                throw new InvalidDataException("Expected original JpflagR cloth. Found "+red.flag_texture);
            if(team==0) return master;
            const string folder="Assets/Unreal2Unity/Common/WeaponBaseline/Botpack";
            foreach(string guid in AssetDatabase.FindAssets("JpflagB t:Texture2D",new[]{folder})) {
                string path=AssetDatabase.GUIDToAssetPath(guid);
                var blue=AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                if(blue && IgnoreCase.Equals(blue.name,"JpflagB") && blue.width==master.width && blue.height==master.height)
                    return blue;
            }
            Debug.LogWarning("[Face5.8] No matched JpflagB. Making a blue variant from the installed red cloth, preserving the UV layout.");
            var temp=RenderTexture.GetTemporary(master.width,master.height,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
            var prev=RenderTexture.active;
            try {
                Graphics.Blit(master,temp); RenderTexture.active=temp;
                var blue=new Texture2D(master.width,master.height,TextureFormat.RGBA32,true);
                blue.ReadPixels(new Rect(0,0,master.width,master.height),0,0);
                var pixels=blue.GetPixels32();
                for(int i=0;i<pixels.Length;i++) {
                    var c=pixels[i]; pixels[i]=new Color32(c.b,c.g,c.r,c.a);
                }
                blue.SetPixels32(pixels); blue.Apply();
                AssetDatabase.CreateAsset(blue,AssetDatabase.GenerateUniqueAssetPath(Folder+"/BlueCloth54.asset"));
                return blue;
            } finally { RenderTexture.active=prev; RenderTexture.ReleaseTemporary(temp); }
        }

        internal static void ApplyDecorationSkin(GameObject go, Scene scene, string directory, DecorationDef def)
        {
            if (IgnoreCase.Equals(def.@class,"FlagBase"))
            {
                if (string.IsNullOrEmpty(def.flag_texture)) throw new InvalidDataException("Missing resolved flag texture for "+def.name);
                if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/Unreal2Unity/Common", "PickupMaterials");
                var image=Cloth(scene,def);
                const string source="Assets/Unreal2Unity/Common/WeaponBaseline/Botpack/Models/FW54_Flag.bytes";
                var geometry=new Model(source);
                var mesh=geometry.Restore(Folder+"/Flag54_"+AssetDatabase.GetAssetDependencyHash(source)+".asset");
                int cloth=geometry.skins.IndexOf("FW54Cloth");
                if(cloth<1 || mesh.subMeshCount!=geometry.skins.Count)
                    throw new InvalidDataException("Missing cloth or pole on "+def.name);
                var materials=new Material[mesh.subMeshCount];
                var flagCache=new Dictionary<string,Material>(IgnoreCase);
                materials[cloth]=Skin(image,false,true,flagCache);
                var parts=go.GetComponentsInChildren<MeshRenderer>(true);
                var old=parts.SelectMany(r=>r.sharedMaterials).Where(m=>m && m.mainTexture).ToArray();
                var vertices=mesh.vertices;
                var staff=new List<Vector3>();
                for(int i=0;i<materials.Length;i++) {
                    if(i==cloth) continue;
                    string key=geometry.skins[i];
                    materials[i]=old.FirstOrDefault(m=>IgnoreCase.Equals(m.mainTexture.name,key));
                    if(!materials[i]) {
                        var tex=AssetDatabase.FindAssets(key+" t:Texture2D",new[]{"Assets/Unreal2Unity/Common/WeaponBaseline/Botpack"})
                            .Select(g=>AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(g)))
                            .FirstOrDefault(t=>t && IgnoreCase.Equals(t.name,key));
                        if(!tex) throw new InvalidDataException("Missing flagpole texture "+key);
                        materials[i]=Skin(tex,false,true,flagCache);
                    }
                    foreach(int v in mesh.GetTriangles(i)) staff.Add(vertices[v]);
                }
                var pole=new Bounds(staff[0],Vector3.zero);
                foreach(var pt in staff) pole.Encapsulate(pt);
                var fabric=mesh.GetTriangles(cloth).Select(i=>vertices[i]).ToArray();
                var axis=fabric.Select(v=>Vector3.ProjectOnPlane(v-pole.center,Vector3.up)).OrderByDescending(v=>v.sqrMagnitude).First();
                float rise=fabric.Max(v=>v.y)-fabric.Min(v=>v.y);
                if(axis.magnitude<.12f*pole.size.y || rise<.08f*pole.size.y || pole.size.y<.01f)
                    throw new InvalidDataException("Collapsed team flag "+def.name);
                foreach(var part in parts) { part.enabled=false; Record(part); }
                var visible=new GameObject("Team flag",typeof(MeshFilter),typeof(MeshRenderer));
                visible.transform.SetParent(go.transform,false);
                visible.GetComponent<MeshFilter>().sharedMesh=mesh;
                visible.GetComponent<MeshRenderer>().sharedMaterials=materials;
                var opposite=scene.decorations.Single(x=>IgnoreCase.Equals(x.@class,"FlagBase") && FlagTeam(x)!=FlagTeam(def));
                var across=new Vector3(opposite.pos[0]-def.pos[0],0,opposite.pos[2]-def.pos[2]);
                if(across.sqrMagnitude<.01f) throw new InvalidDataException("Coincident flag stands");
                visible.transform.rotation=Quaternion.LookRotation(across)*Quaternion.AngleAxis(Vector3.SignedAngle(axis,Vector3.right,Vector3.up),Vector3.up);
                visible.transform.localPosition=pole.center-visible.transform.localRotation*pole.center;
                Debug.Log(Prefix+def.name+" | "+image.name+" | two-sided cloth "+axis.magnitude+" x "+rise+" before draw scale",go);
                return;
            }
            string name = CleanName(def.skin);
            if (string.IsNullOrEmpty(name)) return;
            var texture = Image(scene, directory, name);
            if (!texture)
            {
                Debug.LogError(Prefix + "Missing decoration skin " + name + " for " + def.name, go);
                return;
            }
            if (GraphicsSettings.currentRenderPipeline != null) return;
            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/Unreal2Unity/Common", "PickupMaterials");
            var cache = new Dictionary<string,Material>(IgnoreCase);
            var material = Skin(texture, (scene.masked_textures ?? Array.Empty<string>()).Contains(name), scene.vrchat_conversion, cache);
            foreach (var renderer in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                var slots = renderer.sharedMaterials;
                for (int i = 0; i < slots.Length; i++)
                    if (slots.Length == 1 || slots[i] == null || slots[i].mainTexture == null) slots[i] = material;
                renderer.sharedMaterials = slots;
            }
        }

        static Material Skin(Texture2D image,bool cutout,bool unlit,Dictionary<string,Material> cache)
        {
            string id=AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(image));
            if (string.IsNullOrEmpty(id)) throw new IOException("No asset GUID for "+image.name);
            string shaderName=unlit ? (cutout ? "Unlit/Transparent Cutout" : "Unlit/Texture") : "Standard";
            string key=id+(cutout ? "_cut" : "_opaque")+(unlit ? "_unlit" : "_lit");
            if (cache.TryGetValue(key,out Material result)) return result;
            var shader=Shader.Find(shaderName);
            if (!shader) throw new InvalidOperationException("Missing shader "+shaderName);
            string path=Folder+"/Skin_"+key+".mat";
            result=AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!result)
            {
                if (File.Exists(path)) throw new IOException("Occupied material path "+path);
                result=new Material(shader) { mainTexture=image };
                if (result.HasProperty("_Glossiness")) result.SetFloat("_Glossiness",0f);
                if (result.HasProperty("_Color")) result.color=Color.white;
                if (cutout && !unlit)
                {
                    result.SetFloat("_Mode",1f);
                    result.EnableKeyword("_ALPHATEST_ON");
                    result.renderQueue=(int)RenderQueue.AlphaTest;
                }
                AssetDatabase.CreateAsset(result,path);
                if (!AssetDatabase.Contains(result)) throw new IOException("Could not save "+path);
            }
            if (result.mainTexture!=image || result.shader!=shader)
                throw new InvalidDataException("Inspect the existing generated material "+path+" before repairing.");
            cache.Add(key,result);
            return result;
        }

        static bool UserMaterial(Material mat,string directory)
        {
            if (!mat) return false;
            string path=AssetDatabase.GetAssetPath(mat);
            if (!path.EndsWith(".mat",StringComparison.OrdinalIgnoreCase)) return false;
            if (path.StartsWith(Folder+"/",StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("Assets/Unreal2Unity/Common/Materials/",StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith(directory+"/Materials/",StringComparison.OrdinalIgnoreCase)) return false;
            return mat.mainTexture && !string.IsNullOrEmpty(AssetDatabase.GetAssetPath(mat.mainTexture));
        }

        static void Record(Component component)
        {
            if (PrefabUtility.IsPartOfPrefabInstance(component))
                PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            EditorUtility.SetDirty(component);
        }

        internal static string LastPickupReport { get; private set; }
        internal static void Apply(GameObject root,Scene scene,string directory)
        {
            LastPickupReport="REVIEW  No texture check completed.";
            Transform items=root.transform.Find("Pickups");
            if (!items || scene.pickups==null || scene.pickups.Length==0) return;
            if (GraphicsSettings.currentRenderPipeline!=null)
            {
                Debug.LogWarning(Prefix+"The pickup skin repair requires the Built-in Render Pipeline.",root);
                return;
            }
            string parent="Assets/Unreal2Unity";
            foreach (string name in new[]{"Common","PickupMaterials"})
            {
                if (!AssetDatabase.IsValidFolder(parent+"/"+name) && string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent,name)))
                {
                    Debug.LogError(Prefix+"Cannot create "+parent+"/"+name,root);
                    return;
                }
                parent+="/"+name;
            }
            var models=new Dictionary<string,Model>(IgnoreCase);
            var materials=new Dictionary<string,Material>(IgnoreCase);
            var masks=new HashSet<string>(scene.masked_textures ?? Array.Empty<string>(),IgnoreCase);
            var markers=items.Cast<Transform>().ToLookup(t=>t.name,IgnoreCase);
            int bound=0, changed=0, restored=0, skipped=0, errors=0;
            foreach (var item in scene.pickups)
            {
                if (string.IsNullOrEmpty(item.file)) { skipped++; continue; }
                try
                {
                    var marker=markers[item.name].SingleOrDefault();
                    if (!marker) throw new InvalidDataException("No matching actor under Pickups.");
                    if (!item.file.EndsWith(".obj",StringComparison.OrdinalIgnoreCase) || item.file.IndexOfAny(new[]{'/','\\',':'})>=0)
                        throw new InvalidDataException("Invalid pickup filename.");
                    string source=Unreal2UnityCommonImporter.Resolve(scene,item.file,directory+"/"+item.file);
                    if (!File.Exists(source)) throw new FileNotFoundException("Missing "+source);
                    string id=AssetDatabase.AssetPathToGUID(source);
                    if (string.IsNullOrEmpty(id)) throw new IOException("Unity has not imported "+source);
                    string restoredPath=Folder+"/Mesh_"+id+"_"+AssetDatabase.GetAssetDependencyHash(source)+".asset";
                    var candidates=marker.GetComponentsInChildren<MeshFilter>(true).Where(f=>
                    {
                        if (!f.sharedMesh) return false;
                        string path=AssetDatabase.GetAssetPath(f.sharedMesh);
                        string prefab=PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(f.gameObject);
                        if (!string.IsNullOrEmpty(prefab) && prefab.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase)) return false;
                        return IgnoreCase.Equals(path,source) || IgnoreCase.Equals(path,restoredPath);
                    }).ToArray();
                    if (candidates.Length==0)
                    {
                        skipped++;
                        Debug.LogWarning(Prefix+item.name+" has a custom or unmatched mesh. Preserved it. Expected "+source,marker);
                        continue;
                    }
                    if (candidates.Length!=1) throw new InvalidDataException("Multiple source meshes. Inspect the model hierarchy.");
                    var filter=candidates[0];
                    var renderer=filter.GetComponent<MeshRenderer>();
                    if (!renderer) throw new InvalidDataException("Missing mesh renderer.");
                    if (!models.TryGetValue(source,out Model data)) models.Add(source,data=new Model(source));
                    var current=renderer.sharedMaterials;
                    if (current.Any(m=>UserMaterial(m,directory)))
                    {
                        skipped++;
                        Debug.Log(Prefix+"Preserved custom material on "+item.name,marker);
                        continue;
                    }
                    var mesh=filter.sharedMesh;
                    bool rebuilt=IgnoreCase.Equals(AssetDatabase.GetAssetPath(mesh),restoredPath);
                    var order=rebuilt ? Enumerable.Range(0,data.skins.Count).ToArray() : data.Match(mesh,current);
                    var expected=new Material[data.skins.Count];
                    for (int i=0;i<expected.Length;i++)
                    {
                        int index=order==null ? i : order[i];
                        string name=CleanName(data.skins[index]);
                        string alternative=CleanName(item.skin);
                        Texture2D texture=null;
                        if (expected.Length==1 || IgnoreCase.Equals(name,"untextured"))
                            texture=Image(scene,directory,alternative);
                        if (texture) name=alternative;
                        else texture=Image(scene,directory,name);
                        if (!texture) throw new InvalidDataException("Cannot load textures/"+name+".png for "+item.file);
                        expected[i]=Skin(texture,masks.Contains(name),scene.vrchat_conversion,materials);
                    }
                    if (order==null)
                    {
                        var replacement=data.Restore(restoredPath);
                        Undo.RecordObject(filter,Action);
                        filter.sharedMesh=replacement;
                        Record(filter);
                        restored++;
                    }
                    if (!current.SequenceEqual(expected))
                    {
                        Undo.RecordObject(renderer,Action);
                        renderer.sharedMaterials=expected;
                        Record(renderer);
                        changed++;
                    }
                    if (!renderer.sharedMaterials.SequenceEqual(expected)) throw new InvalidOperationException("Material assignment did not persist.");
                    bound++;
                }
                catch (Exception e)
                {
                    errors++;
                    Debug.LogWarning(Prefix+item.name+" ("+item.@class+") "+e.Message,root);
                }
            }
            if (changed+restored>0) EditorSceneManager.MarkSceneDirty(root.scene);
            AssetDatabase.SaveAssets();
            LastPickupReport=(errors+skipped>0?"REVIEW  ":"")+$"{bound}/{scene.pickups.Length} pickups textured. {changed} changed, {materials.Count} shared materials, {restored} mesh repairs, {skipped} skipped, {errors} warnings.";
            Debug.Log(Prefix+LastPickupReport,root);
        }
    }
}
#endif

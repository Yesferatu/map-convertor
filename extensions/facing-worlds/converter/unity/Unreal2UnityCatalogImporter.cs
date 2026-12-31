#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Unreal2Unity
{
    public static class Unreal2UnityCatalogImporter
    {
        [Serializable] class Item { public string @class, mesh; public float draw_scale; }
        [Serializable] class Catalog { public Item[] inventory; public SharedReference[] common_assets; }

        public static void ImportCatalog()
        {
            var path = EditorUtility.OpenFilePanel("Choose catalog.json inside Assets", Application.dataPath, "json");
            if (string.IsNullOrEmpty(path)) return;
            var dest=Build(path);
            Selection.activeObject=AssetDatabase.LoadAssetAtPath<DefaultAsset>(dest);
        }

        internal static string Build(string path)
        {
            path = path.Replace('\\','/');
            var prefix = Application.dataPath.Replace('\\','/') + "/";
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose catalog.json under this project's Assets folder.");
            var directory = Path.GetDirectoryName("Assets/" + path.Substring(prefix.Length)).Replace('\\','/');
            var catalog = JsonUtility.FromJson<Catalog>(File.ReadAllText(path));
            if (catalog?.inventory == null || catalog.inventory.Length == 0)
                throw new InvalidDataException("No inventory entries in this catalog.");
            var dest=directory+"/PickupPrefabs";
            if (!AssetDatabase.IsValidFolder(dest) && string.IsNullOrEmpty(AssetDatabase.CreateFolder(directory,Path.GetFileName(dest))))
                throw new IOException("Cannot create " + dest);
            var shared = Unreal2UnityCommonImporter.Bind(catalog.common_assets);
            Dictionary<string,Material> materials=null;
            int built = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in catalog.inventory)
            {
                if (string.IsNullOrEmpty(item.mesh) || string.IsNullOrEmpty(item.@class)) continue;
                if (item.mesh.IndexOfAny(new []{'/', '\\', ':'}) >= 0 ||
                    item.@class.IndexOfAny(new []{'/', '\\', ':'}) >= 0)
                    throw new InvalidDataException("Invalid asset name");
                if(!seen.Add(item.@class)) throw new InvalidDataException("Duplicate prefab name "+item.@class);
                string prefab=dest+"/"+item.@class+".prefab";
                if(File.Exists(prefab)) {
                    if(!AssetDatabase.LoadAssetAtPath<GameObject>(prefab)) throw new IOException("Cannot read "+prefab);
                    built++;
                    continue;
                }
                if(File.Exists(prefab+".meta")) throw new IOException("Orphan metadata preserved for "+prefab);
                if(materials==null) materials=ReadMaterials(directory,dest,shared);
                string key = "Models/" + item.mesh + ".obj";
                var file = shared.TryGetValue(key,out string modelPath) ? modelPath : directory + "/" + key;
                var source = AssetDatabase.LoadAssetAtPath<GameObject>(file);
                if (!source)
                {
                    Debug.LogWarning("[Unreal2Unity] Missing model " + file);
                    continue;
                }
                var root = new GameObject(item.@class);
                try
                {
                    var model = (GameObject)PrefabUtility.InstantiatePrefab(source, root.transform);
                    model.transform.localPosition = Vector3.zero;
                    model.transform.localScale = Vector3.one * (item.draw_scale > 0 ? item.draw_scale : 1);
                    string[] slots = File.ReadLines(file).Where(l => l.StartsWith("usemtl "))
                        .Select(l => l.Substring(7).Trim()).ToArray();
                    foreach (var renderer in model.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        var assigned = renderer.sharedMaterials;
                        for (int i=0; i<assigned.Length; ++i)
                        {
                            Material mat;
                            if (assigned[i] && materials.TryGetValue(assigned[i].name,out mat))
                                assigned[i] = mat;
                            else if (slots.Length == assigned.Length && materials.TryGetValue(slots[i],out mat))
                                assigned[i] = mat;
                        }
                        renderer.sharedMaterials = assigned;
                    }
                    if (PrefabUtility.SaveAsPrefabAsset(root,dest + "/" + item.@class + ".prefab")) built++;
                    else throw new IOException("Could not save " + item.@class);
                }
                finally { UnityEngine.Object.DestroyImmediate(root); }
            }
            AssetDatabase.SaveAssets();
            if(built==0) throw new InvalidDataException("No catalog prefabs created.");
            Debug.Log($"[Unreal2Unity] Created {built} visual pickup prefabs in {dest}");
            return dest;
        }

        static Dictionary<string,Material> ReadMaterials(string directory, string dest, Dictionary<string,string> shared)
        {
            var result = new Dictionary<string,Material>(StringComparer.OrdinalIgnoreCase);
            string name = null;
            var shader = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline == null
                ? Shader.Find("Standard") : Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("HDRP/Lit");
            if (!shader) throw new InvalidOperationException("No compatible shader found.");
            foreach (var line in File.ReadLines(directory + "/Models/models.mtl"))
            {
                if (line.StartsWith("newmtl ")) name = line.Substring(7).Trim();
                if (name == null || !line.StartsWith("map_Kd ../")) continue;
                string relative = line.Substring(10).Trim();
                if (relative.Contains("..") || relative.Contains("\\")) continue;
                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(shared.TryGetValue(relative,out string image) ? image : directory + "/" + relative);
                if (!texture) continue;
                string path=dest+"/Skin_"+result.Count+".mat";
                if(result.ContainsKey(name)) continue;
                if(File.Exists(path)) {
                    var saved=AssetDatabase.LoadAssetAtPath<Material>(path);
                    if(!saved || saved.mainTexture!=texture) throw new IOException("Custom material preserved at "+path);
                    result[name]=saved;
                    continue;
                }
                if(File.Exists(path+".meta")) throw new IOException("Orphan metadata preserved for "+path);
                var mat = new Material(shader) { name = name, mainTexture = texture };
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness",0);
                AssetDatabase.CreateAsset(mat,path);
                result[name] = mat;
            }
            return result;
        }
    }
}
#endif

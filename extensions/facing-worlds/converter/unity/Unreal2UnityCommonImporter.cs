#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEditor;

namespace Unreal2Unity
{
    [Serializable] public class SharedReference { public string key,path; }

    internal static class Unreal2UnityCommonImporter
    {
        internal const string Root = "Assets/Unreal2Unity/";
        internal static Dictionary<string,string> Bind(SharedReference[] bindings)
        {
            var result = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            if (bindings == null) return result;
            foreach (var entry in bindings)
            {
                if (entry == null || string.IsNullOrEmpty(entry.key) || string.IsNullOrEmpty(entry.path) ||
                    !entry.path.StartsWith("Common/",StringComparison.Ordinal) ||
                    entry.path.Contains("../") || entry.path.Contains("\\") || entry.path.Contains(":"))
                    throw new InvalidDataException("Invalid Common asset reference.");
                string path=Root+entry.path;
                if (!File.Exists(path)) throw new FileNotFoundException("Missing "+path+". Install Common from this export first.");
                if (result.ContainsKey(entry.key) && result[entry.key]!=path)
                    throw new InvalidDataException("Ambiguous Common key "+entry.key);
                result[entry.key]=path;
            }
            return result;
        }

        internal static void Prepare(Scene scene)
        {
            if (scene.common_version>1) throw new InvalidDataException("Update the importer to read this Common version.");
            if (scene.common_version==1 && !File.Exists(Root+"Common/index.json"))
                throw new FileNotFoundException("Install Common from the same batch before importing this map.");
            scene.boundAssets=Bind(scene.common_assets);
        }

        internal static string Resolve(Scene scene, string key, string fallback)
        {
            if (scene.boundAssets != null && scene.boundAssets.TryGetValue(key,out string path)) return path;
            return fallback;
        }
    }
}
#endif

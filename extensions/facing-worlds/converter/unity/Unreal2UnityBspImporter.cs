#if UNITY_EDITOR
using System.Linq;
using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Unreal2Unity
{
public static class Unreal2UnityBspImporter
{
    internal static Vector4 SkyRate(Scene scene,out string source)
    {
        var zone=scene.sky?.FirstOrDefault(s=>s.primary);
        var rate=zone?.rotation_rate;
        source="primary sky";
        if (rate!=null && rate.Length==3 && rate.Any(x=>x!=0))
        {
            if (rate.Any(x=>float.IsNaN(x) || float.IsInfinity(x))) throw new InvalidDataException("Invalid sky rotation rate.");
            return new Vector4(rate[0],rate[1],rate[2],0);
        }
        var actor=scene.actors?.FirstOrDefault(a=>a.name==zone?.name && a.@class=="SkyZoneInfo");
        var raw=actor?.props?.RotationRate;
        var result=Vector4.zero;
        if (!string.IsNullOrEmpty(raw)) {
            source="SkyZoneInfo actor";
            foreach (System.Text.RegularExpressions.Match part in System.Text.RegularExpressions.Regex.Matches(
                raw,@"(Pitch|Yaw|Roll)\s*=\s*([-+0-9.eE]+)",System.Text.RegularExpressions.RegexOptions.IgnoreCase)) {
                var axis=part.Groups[1].Value.ToLowerInvariant();
                float value=float.Parse(part.Groups[2].Value,System.Globalization.CultureInfo.InvariantCulture);
                if (float.IsNaN(value) || float.IsInfinity(value)) throw new InvalidDataException("Invalid sky actor rotation.");
                result[axis=="pitch"?0:axis=="yaw"?1:2]=value;
            }
        }
        if (result.sqrMagnitude==0 && scene.vrchat_conversion &&
            string.Equals(Path.GetFileName(scene.meta?.source),"CTF-Face.unr",StringComparison.OrdinalIgnoreCase)) {
            source="REVIEW  No nonzero map rate. Using estimated 90 second roll for CTF-Face";
            Debug.LogWarning("[Face5.8] "+source);
            result.z=65536f/90f;
        }
        return result;
    }

    public static void Build(Scene scene, string directory, Transform parent)
    {
        if (!AssetDatabase.IsValidFolder(directory))
            throw new IOException("Select the scene.json file inside Assets.");
        var skyShader = Shader.Find("Unreal2Unity/DirectionalSky");
        var standard = Shader.Find("Standard");
        if (!skyShader || !standard)
            throw new InvalidOperationException("Import the supplied shader and enable the Built-in Render Pipeline.");
        var folder = AssetDatabase.GenerateUniqueAssetPath(directory + "/Generated");
        if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(directory, Path.GetFileName(folder))))
            throw new IOException("Could not create " + folder);
        var geometry = Child(parent, "Geometry");
        var sky = Child(parent, "Sky");
        var effects = Child(parent, "SurfaceEffects");
        var rate=SkyRate(scene,out _);
        int skyOrder = 0;
        using (var reader = new BinaryReader(File.OpenRead(directory + "/geometry.bytes")))
        {
            if (reader.ReadUInt32() != 0x31505342) throw new InvalidDataException("Unsupported BSP mesh");
            int groups = reader.ReadInt32();
            if (groups < 1 || groups > 1000000) throw new InvalidDataException("Invalid BSP group count");
            for (int g = 0; g < groups; g++)
            {
                string name = System.Text.Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadUInt16()));
                if (name.IndexOfAny(new [] { '/', '\\', ':' }) >= 0) throw new InvalidDataException(name);
                bool background = reader.ReadBoolean();
                int flags = reader.ReadInt32();
                int panel = reader.ReadInt32();
                int count = reader.ReadInt32();
                if (count < 3 || count % 3 != 0 || count > 10000000 ||
                    count * 32L > reader.BaseStream.Length-reader.BaseStream.Position)
                    throw new InvalidDataException(name);
                var positions = new Vector3[count];
                var normals = new Vector3[count];
                var uv = new Vector2[count];
                var indices = new int[count];
                for (int i = 0; i < count; i++)
                {
                    positions[i] = Vector(reader);
                    normals[i] = Vector(reader);
                    uv[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                    indices[i] = i;
                }
                string key = g.ToString("D2") + "_" + name;
                if (!background && (flags & 0x100) != 0 && (flags & 4) == 0)
                {
                    Array.Resize(ref positions, count * 2);
                    Array.Resize(ref normals, count * 2);
                    Array.Resize(ref uv, count * 2);
                    Array.Resize(ref indices, count * 2);
                    for (int i = 0; i < count; i++)
                    {
                        positions[count+i] = positions[i];
                        normals[count+i] = -normals[i];
                        uv[count+i] = uv[i];
                        indices[count+i] = 2 * count - 1 - i;
                    }
                }

                var mesh = new Mesh { name = key, indexFormat = positions.Length > 65535 ?
                    IndexFormat.UInt32 : IndexFormat.UInt16, vertices = positions,
                    normals = normals, uv = uv, triangles = indices };
                mesh.RecalculateBounds();
                if (background) mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 100000f);
                if (panel >= 0)
                {
                    var bounds = mesh.bounds;
                    bool x = bounds.size.x > bounds.size.z;
                    var panelUV = new Vector2[count];
                    for (int i=0; i<count; ++i)
                    {
                        var p = positions[i] - bounds.min;
                        panelUV[i] = new Vector2((x ? p.x : p.z) / Mathf.Max(.001f,x ? bounds.size.x : bounds.size.z),
                            p.y / Mathf.Max(.001f,bounds.size.y));
                    }
                    mesh.uv2 = panelUV;
                }
                string prefix = folder + "/" + g.ToString("D5");
                AssetDatabase.CreateAsset(mesh, prefix + ".asset");
                var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(Unreal2UnityCommonImporter.Resolve(scene,"textures/"+name+".png",directory + "/textures/" + name + ".png"));
                if (!tex && name != "untextured") Debug.LogWarning("[Unreal2Unity] Missing texture " + name);
                bool glow = (flags & 4) != 0;
                bool cutout = (flags & 2) != 0 || (scene.masked_textures?.Contains(name) ?? false);
                bool additive = glow || (background && !cutout && (flags & 0x400108) == 0x400108);
                bool unlit = (flags & 0x400000) != 0;
                bool modulate = (flags & 64) != 0;
                var shader = background || glow || modulate ? skyShader :
                             unlit && !cutout ? Shader.Find("Unlit/Texture") : standard;
                var material = new Material(shader ? shader : standard) { name = name, mainTexture = tex };
                if (background || glow || modulate)
                {
                    material.SetFloat("_World", background ? 0 : 1);
                    material.SetFloat("_Add", additive ? 1 : 0);
                    material.SetFloat("_Clip", cutout ? 1 : 0);
                    if (modulate)
                    {
                        material.SetInt("_Src", (int)BlendMode.DstColor);
                        material.SetInt("_Dst", (int)BlendMode.SrcColor);
                    }
                    if (background) {
                        material.SetVector("_Rate",rate);
                        material.SetFloat("_Motion",rate.sqrMagnitude>0 ? 1f : 0f);
                    }
                    if (panel >= 0) material.SetFloat("_Flame", 1);
                    var anim = scene.animated_textures?.FirstOrDefault(a => a.name == name && a.source_class == "FireTexture");
                    if (anim != null && anim.frames != null && anim.frames.Length > 1)
                    {
                        var atlas = AssetDatabase.LoadAssetAtPath<Texture2D>(Unreal2UnityCommonImporter.Resolve(scene,"fire/"+name+".png",directory + "/fire/" + name + ".png"));
                        if (atlas)
                        {
                            material.mainTexture = atlas;
                            material.SetFloat("_Frames", anim.frames.Length);
                            material.SetFloat("_FPS", anim.fps);
                        }
                    }
                    material.renderQueue = background ? 2510 + Mathf.Min(489, skyOrder++) : 3000;
                }
                else if (material.shader == standard)
                {
                    material.SetFloat("_Glossiness",0);
                    if (cutout)
                    {
                        material.SetFloat("_Mode",1);
                        material.SetOverrideTag("RenderType","TransparentCutout");
                        material.EnableKeyword("_ALPHATEST_ON");
                        material.renderQueue = 2450;
                    }
                }
                AssetDatabase.CreateAsset(material, prefix + ".mat");
                var go = Child(background ? sky : panel >= 0 ? effects : geometry, key).gameObject;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                if (background || glow || modulate)
                {
                    renderer.shadowCastingMode = ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                    renderer.allowOcclusionWhenDynamic = false;
                }
                if (!background && (flags & 8) == 0) go.AddComponent<MeshCollider>().sharedMesh = mesh;
                var surface = scene.surface_flags?.FirstOrDefault(f => f.material == name);
                if ((flags & 0x600) != 0 && surface?.scroll != null && surface.scroll.Length >= 2)
                {
                    if (scene.vrchat_conversion)
                    {
                        if (material.HasProperty("_Pan"))
                        {
                            material.SetVector("_Pan",new Vector4(surface.scroll[0],surface.scroll[1],0,0));
                            EditorUtility.SetDirty(material);
                        }
                    }
                    else
                    {
                        var scroll = go.AddComponent<Unreal2UnitySurface>();
                        scroll.target = material;
                        scroll.scroll = new Vector2(surface.scroll[0],surface.scroll[1]);
                    }
                }
            }
            if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException("Trailing BSP data");
        }
        AssetDatabase.SaveAssets();
    }

    static Vector3 Vector(BinaryReader reader) => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

    static Transform Child(Transform parent, string name)
    {
        var child = new GameObject(name).transform;
        child.SetParent(parent, false);
        return child;
    }
}
 }
#endif

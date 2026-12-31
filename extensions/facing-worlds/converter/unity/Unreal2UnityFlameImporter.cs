#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Unreal2Unity
{
    internal static class Unreal2UnityFlameImporter
    {
        const string Group="UT99 Flame FX";
        const string Backup="UT99 FX - Original panel";
        const string MaterialPath="Assets/Unreal2Unity/Common/UT99Flame.mat";
        const string Prefix="[UT99 Flames] ";
        const string Menu="Tools/Unreal2Unity/";
        const string Operation="Set up flame particles";

        sealed class Site
        {
            public Vector3 bottom;
            public float width,height;
            public bool violet;
            public string name;
            public readonly List<MeshRenderer> panels=new List<MeshRenderer>();
        }

        static Transform Selected()
        {
            var root=Selection.activeTransform;
            while (root && !root.Find("SurfaceEffects")) root=root.parent;
            if (EditorApplication.isPlayingOrWillChangePlaymode || !root || !root.gameObject.scene.isLoaded)
                throw new InvalidOperationException("Exit Play mode and select the imported BSP level in the Hierarchy.");
            return root;
        }

        static PickupDef[] ActorDefinitions(Transform root)
        {
            var geometry=root.Find("Geometry");
            if (!geometry) return Array.Empty<PickupDef>();
            foreach (var filter in geometry.GetComponentsInChildren<MeshFilter>(true))
            {
                if (!filter.sharedMesh) continue;
                string path=AssetDatabase.GetAssetPath(filter.sharedMesh);
                if (string.IsNullOrEmpty(path) || !path.StartsWith("Assets/Unreal2Unity/",StringComparison.OrdinalIgnoreCase)) continue;
                var folder=Directory.GetParent(path);
                if (folder==null || !folder.Name.StartsWith("Generated",StringComparison.Ordinal) || folder.Parent==null) continue;
                string source=Path.Combine(folder.Parent.FullName,"scene.json");
                if (!File.Exists(source)) continue;
                var scene=JsonUtility.FromJson<Scene>(File.ReadAllText(source));
                return scene?.effects ?? Array.Empty<PickupDef>();
            }
            return Array.Empty<PickupDef>();
        }

        static List<Site> Locate(Transform root)
        {
            var sites=new List<Site>();
            if(root.Find("SurfaceEffects")) foreach (Transform panel in root.Find("SurfaceEffects"))
            {
                var renderer=panel.GetComponent<MeshRenderer>();
                var filter=panel.GetComponent<MeshFilter>();
                if (!renderer || !renderer.enabled || !panel.gameObject.activeSelf || !filter || !filter.sharedMesh) continue;
                var mat=renderer.sharedMaterial;
                if (!mat || !mat.HasProperty("_Flame") || mat.GetFloat("_Flame")<.5f) continue;
                string name=panel.name.ToLowerInvariant();
                bool violet=name.EndsWith("_ancpurp");
                if (!violet && !name.EndsWith("_anctoast") && !name.Contains("torch") && !name.Contains("flame") && !name.Contains("fire")) continue;
                if (panel.Find(Backup)) throw new InvalidOperationException("Restore original flames first.");
                var bounds=filter.sharedMesh.bounds;
                Vector3 center=root.InverseTransformPoint(panel.TransformPoint(bounds.center));
                float h=bounds.size.y;
                float w=new Vector2(bounds.size.x,bounds.size.z).magnitude;
                if (h<.03f || w<.01f || h<w*.8f) continue;
                Vector3 bottom=center-Vector3.up*(h*.5f);
                var site=sites.FirstOrDefault(a=>a.violet==violet && Mathf.Abs(a.height-h)<.05f*h &&
                    Vector3.Distance(a.bottom,bottom)<Mathf.Max(.015f,.045f*w));
                if (site==null)
                {
                    site=new Site{bottom=bottom,width=w,height=h,violet=violet,name=panel.name};
                    sites.Add(site);
                }
                site.panels.Add(renderer);
            }

            var effects=root.Find("Effects");
            if (effects)
            {
                var definitions=ActorDefinitions(root);

                foreach (Transform marker in effects)
                {
                    string n=marker.name.Split(' ')[0];
                    var actor=definitions.FirstOrDefault(a=>a.name==n);
                    if(!marker.gameObject.activeSelf || marker.GetComponent<ParticleSystem>()) continue;
                    bool torch=n.StartsWith("TorchFlame",StringComparison.OrdinalIgnoreCase) && n.Substring(10).All(char.IsDigit);
                    if(!torch && (actor==null || actor.@class!="Flame")) continue;
                    Vector3 center=root.InverseTransformPoint(marker.position);
                    if (sites.Any(a=>Vector3.Distance(a.bottom+Vector3.up*(a.height*.5f),center)<a.height*.52f)) continue;
                    // Markers have a draw scale, but no sprite dimensions. Keep the estimated size separate from panel bounds.
                    float scale=actor!=null && actor.draw_scale>0 ? actor.draw_scale : .7f;
                    sites.Add(new Site{bottom=center-Vector3.up*(.52f*scale),width=.8f*scale,height=1.48f*scale,name=n});
                }
            }
            var decor=root.Find("Decorations");
            if(decor) foreach(Transform item in decor) {
                if(!item.name.StartsWith("TorchFlame",StringComparison.OrdinalIgnoreCase) || !item.gameObject.activeSelf) continue;
                var pos=root.InverseTransformPoint(item.position);
                if(sites.Any(a=>Vector3.Distance(a.bottom+Vector3.up*(a.height*.5f),pos)<.8f)) continue;
                sites.Add(new Site {bottom=pos-Vector3.up*.35f,width=.62f,height=1.18f,name=item.name});
            }
            return sites;
        }

        internal static Material Shared()
        {
            var shader=Shader.Find("Unreal2Unity/Torch Particles");
            if (!shader || !shader.isSupported) throw new InvalidOperationException("Check UT99Flame.shader in the Unity Console.");
            var material=AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (material && material.shader==shader) return material;
            if (File.Exists(MaterialPath)) throw new IOException("Another asset exists at "+MaterialPath);
            material=new Material(shader);
            AssetDatabase.CreateAsset(material,MaterialPath);
            if (!AssetDatabase.Contains(material)) throw new IOException("Cannot create "+MaterialPath);
            return material;
        }

        static Transform Child(Transform parent,string name)
        {
            var go=new GameObject(name);
            go.transform.SetParent(parent,false);
            Undo.RegisterCreatedObjectUndo(go,Operation);
            return go.transform;
        }

        static void Emitter(Transform parent,Site site,Material material,bool ember)
        {
            var node=Child(parent,ember ? "Sparks" : "Fire");
            float h=site.height, w=Mathf.Min(site.width,.68f*h);
            node.localPosition=Vector3.up*(h*(ember ? .27f : .135f));
            var ps=Undo.AddComponent<ParticleSystem>(node.gameObject);
            ps.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
            var main=ps.main;
            main.loop=true;
            main.duration=2f;
            main.prewarm=true;
            main.playOnAwake=true;
            main.simulationSpace=ParticleSystemSimulationSpace.Local;
            main.scalingMode=ParticleSystemScalingMode.Hierarchy;
            main.maxParticles=ember ? 8 : 26;
            main.startSpeed=0f;
            main.startLifetime=new ParticleSystem.MinMaxCurve(.54f,ember ? 1.12f : .93f);
            main.startSize3D=true;
            main.startSizeX=new ParticleSystem.MinMaxCurve(w*(ember ? .018f : .52f),w*(ember ? .045f : .9f));
            main.startSizeY=new ParticleSystem.MinMaxCurve(h*(ember ? .022f : .37f),h*(ember ? .05f : .64f));
            main.startSizeZ=1f;
            main.startRotation=new ParticleSystem.MinMaxCurve(-.15f,.15f);
            main.startColor=site.violet ? new Color(.66f,.13f,1f,ember ? .95f : .53f)
                : new Color(1f,.41f,.065f,ember ? .95f : .56f);
            var shape=ps.shape;
            shape.enabled=true;
            shape.shapeType=ParticleSystemShapeType.Box;
            shape.scale=new Vector3(.28f*w,.036f*h,.23f*w);
            var velocity=ps.velocityOverLifetime;
            velocity.enabled=true;
            velocity.space=ParticleSystemSimulationSpace.Local;
            float drift=w*(ember ? .38f : .125f);
            velocity.x=new ParticleSystem.MinMaxCurve(-drift,drift);
            velocity.y=new ParticleSystem.MinMaxCurve(h*.64f,h*(ember ? 1.03f : .96f));
            velocity.z=new ParticleSystem.MinMaxCurve(-drift,drift);
            var emission=ps.emission;
            emission.enabled=true;
            emission.rateOverTime=ember ? 4f : 24f;
            var size=ps.sizeOverLifetime;
            size.enabled=true;
            size.size=new ParticleSystem.MinMaxCurve(1f,new AnimationCurve(new Keyframe(0,.8f),new Keyframe(.16f,1f),new Keyframe(.69f,.64f),new Keyframe(1,.07f)));
            var gradient=new Gradient();
            gradient.SetKeys(new[]{new GradientColorKey(Color.white,0),new GradientColorKey(Color.white,1)},
                new[]{new GradientAlphaKey(0,0),new GradientAlphaKey(1,.09f),new GradientAlphaKey(.76f,.57f),new GradientAlphaKey(0,1)});
            var color=ps.colorOverLifetime;
            color.enabled=true;
            color.color=new ParticleSystem.MinMaxGradient(gradient);
            var renderer=node.GetComponent<ParticleSystemRenderer>();
            if (!renderer) throw new InvalidOperationException("ParticleSystemRenderer missing.");
            renderer.renderMode=ParticleSystemRenderMode.Billboard;
            renderer.alignment=ParticleSystemRenderSpace.View;
            renderer.sharedMaterial=material;
            renderer.shadowCastingMode=ShadowCastingMode.Off;
            renderer.receiveShadows=false;
            renderer.maxParticleSize=1f;
            EditorUtility.SetDirty(ps);
            EditorUtility.SetDirty(renderer);
        }

        static void Apply()
        {
            Install(Selected());
        }

        internal static int Install(Transform root)
        {
            if (!root) return 0;
            var existing=root.Find(Group);
            if (GraphicsSettings.currentRenderPipeline!=null) throw new InvalidOperationException("Use the Built-in Render Pipeline.");
            var sites=Locate(root);
            if(existing) {
                sites.RemoveAll(s=>existing.Cast<Transform>().Any(t=>t.name==s.name ||
                    Vector3.Distance(t.localPosition,s.bottom)<Mathf.Max(.4f,s.height*.5f)));
                if(sites.Count==0) return existing.childCount;
            }
            if (sites.Count==0) { Debug.LogWarning(Prefix+"No supported flame panels or empty TorchFlame markers.",root); return 0; }
            var material=Shared();
            Undo.IncrementCurrentGroup();
            int group=Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(Operation);
            try
            {
                var fx=existing ? existing : Child(root,Group);
                int before=fx.GetComponentsInChildren<ParticleSystem>(true).Length;
                foreach (var site in sites)
                {
                    var lamp=Child(fx,site.name);
                    lamp.localPosition=site.bottom;
                    Emitter(lamp,site,material,false);
                    Emitter(lamp,site,material,true);
                }
                if(fx.GetComponentsInChildren<ParticleSystem>(true).Length!=before+sites.Count*2)
                    throw new InvalidDataException("Incomplete flame and spark pairs.");
                foreach (var panel in sites.SelectMany(s=>s.panels))
                {
                    Child(panel.transform,Backup);
                    Undo.RecordObject(panel,Operation);
                    panel.enabled=false;
                }
                EditorSceneManager.MarkSceneDirty(root.gameObject.scene);
                Undo.CollapseUndoOperations(group);
                Debug.Log(Prefix+$"{sites.Count} emitters with sparks. Replaced {sites.Sum(s=>s.panels.Count)} panels. Test in Play mode.",fx);
                return fx.childCount;
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                throw;
            }
        }

        static void Restore()
        {
            Restore(Selected(),true);
        }
        internal static void Restore(Transform root,bool interactive)
        {
            var fx=root.Find(Group);
            if (!fx && !root.Find("SurfaceEffects").Cast<Transform>().Any(a=>a.Find(Backup))) return;
            if (interactive && fx && !EditorUtility.DisplayDialog("Restore original flames","Remove the generated UT99 Flame FX group and any edits inside it?","Restore","Cancel")) return;
            Undo.IncrementCurrentGroup();
            int group=Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Restore original flames");
            foreach (Transform source in root.Find("SurfaceEffects"))
            {
                var backup=source.Find(Backup);
                if (!backup) continue;
                var renderer=source.GetComponent<MeshRenderer>();
                if (renderer)
                {
                    Undo.RecordObject(renderer,"Restore original flames");
                    renderer.enabled=true;
                }
                Undo.DestroyObjectImmediate(backup.gameObject);
            }
            if (fx) Undo.DestroyObjectImmediate(fx.gameObject);
            EditorSceneManager.MarkSceneDirty(root.gameObject.scene);
            Undo.CollapseUndoOperations(group);
            Debug.Log(Prefix+"Original flame panels restored.",root);
        }
    }
}
#endif

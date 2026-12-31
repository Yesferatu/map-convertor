#if UNITY_EDITOR && UDON
using System;
using System.IO;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.UI;
using TMPro;

namespace Unreal2Unity
{
    internal static class Unreal2UnityHudImporter
    {
        const string UI="UT99 Desktop HUD";
        const string VR="UT99 Headset HUD";
        const string Root="Assets/Unreal2Unity/Common/HUD/";
        const string Op="Install desktop and headset HUDs";
        static readonly Color White=new Color32(238,251,255,255);
        static readonly Color Gold=new Color32(255,186,92,255);

        internal static void Validate()
        {
            if (!Resources.Load<TMP_Settings>("TMP Settings"))
                throw new InvalidOperationException("TMP Settings.asset is unavailable in Resources. Check the TMP installation log.");
            var font=TMP_Settings.defaultFontAsset;
            if (!font || !font.material || !font.atlasTexture)
                throw new InvalidOperationException("TMP Settings has no usable default font, material or atlas.");
            Debug.Log("[Face5.8] Verified HUD font "+AssetDatabase.GetAssetPath(font));
        }

        static RectTransform Piece(Transform parent,string name,Vector2 anchor,Vector2 pivot,float x,float y,float width,float height)
        {
            var go=new GameObject(name,typeof(RectTransform));
            go.layer=5;
            var r=go.GetComponent<RectTransform>();
            r.SetParent(parent,false);
            r.anchorMin=r.anchorMax=anchor;
            r.pivot=pivot;
            r.sizeDelta=new Vector2(width,height);
            r.anchoredPosition=new Vector2(x,y);
            return r;
        }

        static TMP_Text Text(Transform parent,string name,string value,float x,float y,float width,float height,float size,
            TextAlignmentOptions alignment,Color color,bool bold=true)
        {
            var top=new Vector2(0,1);
            var rect=Piece(parent,name,top,top,x,-y,width,height);
            var label=rect.gameObject.AddComponent<TextMeshProUGUI>();
            label.font=TMP_Settings.defaultFontAsset;
            label.fontStyle=bold ? FontStyles.Bold : FontStyles.Normal;
            label.fontSize=size;
            label.enableAutoSizing=true;
            label.fontSizeMax=size;
            label.fontSizeMin=size*.55f;
            label.enableWordWrapping=false;
            label.overflowMode=TextOverflowModes.Ellipsis;
            label.alignment=alignment;
            label.raycastTarget=false;
            label.color=color;
            label.richText=true;
            label.text=value;
            return label;
        }

        static RectTransform Box(Transform parent,string name,float x,float y,float width,float height,Color tint)
        {
            var top=new Vector2(0,1);
            var r=Piece(parent,name,top,top,x,-y,width,height);
            var fill=r.gameObject.AddComponent<Image>(); fill.color=tint; fill.raycastTarget=false;
            return r;
        }
        static RawImage Picture(Transform parent,string name,Texture2D art,float x,float y,float w,float h)
        {
            var a=new Vector2(0,1);
            var r=Piece(parent,name,a,a,x,-y,w,h);
            var image=r.gameObject.AddComponent<RawImage>();
            image.raycastTarget=false; image.texture=art;
            return image;
        }
        static Texture2D Icon(GameObject model,string label)
        {
            var rig=new GameObject("Icon capture");
            var clone=UnityEngine.Object.Instantiate(model,rig.transform);
            var rt=RenderTexture.GetTemporary(224,112,24,RenderTextureFormat.ARGB32,RenderTextureReadWrite.sRGB);
            var prev=RenderTexture.active;
            try {
                clone.transform.localPosition=Vector3.zero;
                clone.transform.localRotation=Quaternion.identity;
                clone.SetActive(true);
                rig.transform.position=new Vector3(3000,3000,3000);
                var parts=clone.GetComponentsInChildren<MeshRenderer>();
                if(parts.Length==0) throw new InvalidDataException("No mesh for "+label);
                Bounds b=parts[0].bounds;
                foreach(var part in parts) { part.gameObject.layer=31; b.Encapsulate(part.bounds); }
                var camera=rig.AddComponent<Camera>();
                clone.transform.SetParent(null,true);
                camera.enabled=false; camera.orthographic=true; camera.aspect=2;
                camera.clearFlags=CameraClearFlags.SolidColor; camera.backgroundColor=Color.clear;
                camera.allowHDR=false; camera.cullingMask=1<<31;
                camera.nearClipPlane=.01f; camera.farClipPlane=6;
                camera.orthographicSize=Mathf.Max(b.extents.z*.57f,b.extents.y*1.22f,b.extents.x*.75f);
                camera.transform.rotation=Quaternion.Euler(9,90,0);
                camera.transform.position=b.center-camera.transform.forward*2;
                var light=new GameObject("Icon lighting"); light.transform.SetParent(rig.transform,false);
                var key=light.AddComponent<Light>(); key.type=LightType.Directional;
                key.cullingMask=1<<31; key.intensity=1.3f; key.transform.rotation=Quaternion.Euler(42,62,0);
                camera.targetTexture=rt; camera.Render();
                RenderTexture.active=rt;
                var art=new Texture2D(224,112,TextureFormat.RGBA32,false);
                art.ReadPixels(new Rect(0,0,224,112),0,0); art.Apply();
                camera.targetTexture=null;
                if(!Array.Exists(art.GetPixels32(),pixel=>pixel.a>32)) throw new InvalidDataException("Empty icon for "+label+". Unity requires graphics for weapon previews.");
                AssetDatabase.CreateAsset(art,AssetDatabase.GenerateUniqueAssetPath(Root+"Slot53_"+label+".asset"));
                return art;
            } finally {
                RenderTexture.active=prev;
                UnityEngine.Object.DestroyImmediate(clone);
                UnityEngine.Object.DestroyImmediate(rig);
                RenderTexture.ReleaseTemporary(rt);
            }
        }
        static void Fill(RectTransform r)
        {
            r.anchorMin=Vector2.zero;
            r.anchorMax=Vector2.one;
            r.pivot=Vector2.one*.5f;
            r.offsetMin=Vector2.zero;
            r.offsetMax=Vector2.zero;
        }

        static void Dock(RectTransform r,float x,float y)
        {
            var pos=r.anchoredPosition;
            r.anchorMin=r.anchorMax=new Vector2(x,y);
            r.anchoredPosition=pos+new Vector2(-1920*x,1080*(1-y));
        }

        static void Corners(RectTransform tile,UT99DesktopHUD hud,int index)
        {
            var frame=Piece(tile,"Selection",Vector2.zero,Vector2.zero,0,0,0,0);
            Fill(frame);
            for (int x=0;x<2;x++) for (int y=0;y<2;y++) {
                var a=new Vector2(x,y);
                for (int i=0;i<2;i++) {
                    var line=Piece(frame,"Corner",a,a,0,0,i==0?20:4,i==0?4:20);
                    var image=line.gameObject.AddComponent<Image>();
                    image.raycastTarget=false;
                    image.color=new Color32(255,198,39,255);
                }
            }
            hud.selectedFrames[index]=frame.gameObject;
            frame.gameObject.SetActive(false);
        }

        static void BuildScoreboard(UT99DesktopHUD hud)
        {
            var panel=Box(hud.layoutRoot,"Team Status",152,86,1616,908,Color.clear);
            Dock(panel,.5f,.5f);
            Text(panel,"Mode","Capture the Flag",52,28,1512,74,56,TextAlignmentOptions.Center,White);
            hud.clock=Text(panel,"Time","",52,102,1512,45,30,TextAlignmentOptions.Center,White);
            var red=new Color32(255,75,65,255);
            var blue=new Color32(107,170,255,255);
            hud.teamTotals=new TMP_Text[2]; hud.rosters=new TMP_Text[2];
            hud.numbers=new TMP_Text[2];
            for(int t=0;t<2;t++) {
                var c=t==0 ? red : blue;
                var side=Box(panel,t==0?"Red":"Blue",36+t*784,164,760,668,new Color(.01f,.01f,.025f,.26f));
                
                Text(side,"Team",t==0?"RED TEAM":"BLUE TEAM",26,16,548,72,47,TextAlignmentOptions.Left,c);
                hud.teamTotals[t]=Text(side,"Captures","0",564,8,170,86,66,TextAlignmentOptions.Right,c);
                Text(side,"Name","PLAYER",26,102,350,40,25,TextAlignmentOptions.Left,Gold);
                Text(side,"Stats","CAP    K    D",426,102,308,40,25,TextAlignmentOptions.Right,Gold);
                Box(side,"Line",26,148,708,2,c);
                hud.rosters[t]=Text(side,"Roster","",26,161,438,494,32,TextAlignmentOptions.TopLeft,c);
                hud.numbers[t]=Text(side,"Scores","",469,161,265,494,32,TextAlignmentOptions.TopRight,c);
                hud.rosters[t].enableAutoSizing=false;
                hud.numbers[t].enableAutoSizing=false;
            }
            hud.scoreboardText=hud.rosters[0];
            Text(panel,"Keys","TAB  /  F1     CLOSE                       CAP   CAPTURES       K   KILLS       D   DEATHS",24,845,1568,42,24,TextAlignmentOptions.Center,Gold);
            hud.scoreboardPanel=panel.gameObject; panel.gameObject.SetActive(false);
        }
        static Texture2D ArmorIcon()
        {
            int[] y={0,4,15,22,26,31,36,46,50,65,77,88,96,113,124,131,141,159,168,173,177};
            int[] edge={6,10,11,8,7,27,34,36,34,38,41,43,40,28,29,27,31,31,34,38,37};
            int[] body={6,10,11,8,7,23,28,24,23,18,17,20,22,28,29,27,31,31,34,38,37};
            int[] arm={0,0,0,0,0,22,22,21,24,26,31,32,33,60,60,60,60,60,60,60,60};
            int[] gap={0,0,0,0,0,0,0,0,0,0,0,0,1,5,9,11,12,18,20,21,21};
            var art=new Texture2D(102,178,TextureFormat.RGBA32,false);
            var pixels=new Color32[102*178];
            int k=1;
            for(int row=0;row<178;row++) {
                while(row>y[k]) k++;
                float f=(float)(row-y[k-1])/(y[k]-y[k-1]);
                float outer=Mathf.Lerp(edge[k-1],edge[k],f), inner=Mathf.Lerp(gap[k-1],gap[k],f);
                float chest=Mathf.Lerp(body[k-1],body[k],f), wrist=Mathf.Lerp(arm[k-1],arm[k],f);
                for(int x=0;x<102;x++) {
                    float u=Mathf.Abs(x-50.5f);
                    if(u>outer || u<inner || (u>chest && u<wrist)) continue;
                    bool detail=(row>=10 && row<=13 && u<8) || (row>=76 && row<=79 && u<19) ||
                        (Mathf.Abs(row-55+u*.35f)<1.8f && u<21) || (row>=130 && row<=132);
                    byte tone=(byte)(detail ? 94 : u>outer-2 ? 255 : 209);
                    pixels[(177-row)*102+x]=new Color32(tone,tone,tone,245);
                }
            }
            art.SetPixels32(pixels); art.Apply();
            AssetDatabase.CreateAsset(art,AssetDatabase.GenerateUniqueAssetPath(Root+"Armor53.asset"));
            return art;
        }
        internal static void Build(GameObject level,UT99DesktopHUD hud,UT99Player player)
        {
            Validate();
            if(!AssetDatabase.IsValidFolder(Root.TrimEnd('/'))) {
                AssetDatabase.CreateFolder("Assets/Unreal2Unity/Common","HUD");
                if(!AssetDatabase.IsValidFolder(Root.TrimEnd('/'))) throw new IOException("Could not create the local HUD folder.");
            }
            if(hud.canvasRoot) Undo.DestroyObjectImmediate(hud.canvasRoot);
            if(hud.vrCanvasRoot) Undo.DestroyObjectImmediate(hud.vrCanvasRoot);
            foreach(var other in level.scene.GetRootGameObjects())
                if(other.name==UI || other.name==VR) throw new InvalidOperationException("Unlinked HUD canvas already exists");
            var go=new GameObject(UI,typeof(RectTransform),typeof(Canvas));
            go.layer=5;
            if(go.scene!=level.scene) UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go,level.scene);
            Undo.RegisterCreatedObjectUndo(go,Op);
            var canvas=go.GetComponent<Canvas>();
            canvas.renderMode=RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder=20;
            var scaler=go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution=new Vector2(1920,1080);
            scaler.screenMatchMode=CanvasScaler.ScreenMatchMode.Expand;
            var vr=new GameObject(VR,typeof(RectTransform),typeof(Canvas));
            vr.layer=5;
            if(vr.scene!=level.scene) UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(vr,level.scene);
            Undo.RegisterCreatedObjectUndo(vr,Op);
            vr.GetComponent<Canvas>().renderMode=RenderMode.WorldSpace;
            ((RectTransform)vr.transform).sizeDelta=new Vector2(1920,1080);
            vr.transform.localScale=Vector3.one*.001f;
            vr.SetActive(false);
            hud.inventory=player; hud.canvasRoot=go; hud.vrCanvasRoot=vr;
            var layout=Piece(go.transform,"HUD layout",Vector2.zero,Vector2.zero,0,0,0,0);
            Fill(layout);
            hud.layoutRoot=layout;
            var root=Piece(layout,"Gameplay",Vector2.zero,Vector2.zero,0,0,0,0);
            Fill(root);
            hud.gameplay=root.gameObject;
            var reticle=Piece(root,"Desktop aim",Vector2.one*.5f,Vector2.one*.5f,0,0,24,24);
            hud.desktopReticle=reticle.gameObject;
            var green=new Color32(51,241,41,230);
            Box(reticle,"Left",0,11,8,2,green);
            Box(reticle,"Right",16,11,8,2,green);
            Box(reticle,"Top",11,0,2,8,green);
            Box(reticle,"Bottom",11,16,2,8,green);
            var black=new Color(.035f,.012f,.018f,.8f);
            var vitals=Box(root,"Vitals",1606,10,178,127,black);
            Dock(vitals,1,1);
            hud.armor=Text(vitals,"Armor","0",6,0,153,60,49,TextAlignmentOptions.Right,White);
            hud.health=Text(vitals,"Health","100",6,63,153,60,49,TextAlignmentOptions.Right,White);
            Box(vitals,"Vital divider",0,61,178,3,new Color(1,.65f,.55f,.7f));
            var body=Box(root,"Player",1789,10,102,184,Color.clear);
            Dock(body,1,1);
            hud.silhouette=Picture(body,"Armor profile",ArmorIcon(),0,0,102,178);
            var info=Box(root,"Radio",14,10,955,87,black);
            var portrait=Box(info,"Portrait",3,3,81,81,black);
            Box(portrait,"Helmet",17,10,48,54,Gold);
            Box(portrait,"Visor",14,26,54,18,black);
            Box(portrait,"Eye slit",20,31,42,4,White);
            Box(portrait,"Respirator",28,50,26,21,black);
            hud.notice=Text(info,"Message","",104,5,835,76,33,TextAlignmentOptions.Left,White);
            hud.noticePanel=info.gameObject;
            var buffs=Box(root,"Effects",14,105,754,54,black);
            hud.boost=Text(buffs,"Power-ups","",14,1,725,50,27,TextAlignmentOptions.Left,Gold);
            hud.boostPanel=buffs.gameObject;
            hud.sideFlags=new TMP_Text[2];
            for(int i=0;i<2;i++) {
                var flag=Box(root,i==0?"Red flag":"Blue flag",1764,i==0?662:518,153,80,new Color(.04f,.02f,.02f,.18f));
                Dock(flag,1,.5f);
                var tint=i==0?new Color32(255,82,72,255):new Color32(100,162,255,255);
                Box(flag,"Pole",103,16,4,51,tint);
                Box(flag,"Cloth",108,17,27,23,tint);
                Box(flag,"Tail",133,21,10,24,tint);
                hud.sideFlags[i]=Text(flag,"Flag score","",4,0,90,78,34,TextAlignmentOptions.Right,tint);
            }
            var frag=Box(root,"Frags",12,983,146,88,black);
            Dock(frag,0,0);
            hud.frags=Text(frag,"Kills","0",4,2,138,82,53,TextAlignmentOptions.Center,White);
            var ammo=Box(root,"Ammo",1712,983,196,88,black);
            Dock(ammo,1,0);
            hud.ammunition=Text(ammo,"Rounds","",7,0,182,73,55,TextAlignmentOptions.Center,White);
            hud.ammoBar=Box(ammo,"Remaining",6,74,184,9,Gold);
            hud.weapon=Text(root,"Selected weapon","",316,904,1288,48,30,TextAlignmentOptions.Center,Gold);
            Dock(hud.weapon.rectTransform,.5f,0);
            hud.flagPrompt=Text(root,"Carrying flag","You have the flag, return to base!",316,855,1288,47,33,TextAlignmentOptions.Center,Color.yellow);
            Dock(hud.flagPrompt.rectTransform,.5f,0);
            hud.flagPrompt.gameObject.SetActive(false);
            var list=Box(root,"Reserves",1280,352,436,506,black);
            Dock(list,1,.5f);
            Text(list,"Label","AMMUNITION",22,12,390,58,33,TextAlignmentOptions.Center,Gold);
            hud.poolNames=Text(list,"Pools",string.Join("\n",player.ammo.pools),24,88,226,400,24,TextAlignmentOptions.TopLeft,White,false);
            hud.poolCounts=Text(list,"Stock","",250,88,161,400,24,TextAlignmentOptions.TopRight,Gold,false);
            hud.reservePanel=list.gameObject;
            hud.tints=new Image[]{info.GetComponent<Image>(),vitals.GetComponent<Image>(),frag.GetComponent<Image>(),ammo.GetComponent<Image>(),list.GetComponent<Image>()};

            int count=player.inventoryWeapons.Length;
            hud.tiles=new Image[count]; hud.pictures=new RawImage[count]; hud.bars=new RectTransform[count]; hud.keys=new TMP_Text[count];
            int[] order=System.Linq.Enumerable.ToArray(System.Linq.Enumerable.OrderBy(System.Linq.Enumerable.Range(0,count),i=>player.inventoryWeapons[i].weaponGroup==0?12:player.inventoryWeapons[i].weaponGroup));
            var strip=Piece(root,"Weapon inventory",Vector2.zero,Vector2.zero,162,9,0,88);
            strip.anchorMax=Vector2.right;
            strip.sizeDelta=new Vector2(-372,88);
            hud.selectedFrames=new GameObject[count];
            for(int k=0;k<count;k++) {
                int i=order[k]; var gun=player.inventoryWeapons[i];
                var tile=Box(strip,"Slot "+gun.itemName,0,0,0,0,black);
                tile.anchorMin=new Vector2((float)k/count,0);
                tile.anchorMax=new Vector2((float)(k+1)/count,1);
                tile.offsetMin=new Vector2(2,0); tile.offsetMax=new Vector2(-2,0);
                hud.tiles[i]=tile.GetComponent<Image>();
                var icon=Picture(tile,"Weapon",Icon(player.match.handModels[i],gun.itemName),0,0,100,58);
                icon.rectTransform.anchorMin=icon.rectTransform.anchorMax=Vector2.one*.5f;
                icon.rectTransform.pivot=Vector2.one*.5f;
                icon.rectTransform.anchoredPosition=new Vector2(3,3);
                hud.pictures[i]=icon;
                int group=gun.weaponGroup;
                string key=group==0?"Q":group==11?"R":(group%10).ToString();
                hud.keys[i]=Text(tile,"Key",key,6,1,30,30,22,TextAlignmentOptions.Left,White);
                var track=Piece(tile,"Ammo track",Vector2.zero,Vector2.zero,6,6,0,8);
                track.anchorMax=Vector2.right;
                track.sizeDelta=new Vector2(-12,8);
                hud.bars[i]=Box(track,"Rounds",0,0,0,0,Gold);
                Fill(hud.bars[i]);
                Corners(tile,hud,i);
            }
            BuildScoreboard(hud);
            go.SetActive(false);
            EditorSceneManager.MarkSceneDirty(level.scene);
        }

        static void CheckBounds(RectTransform element,RectTransform parent,Vector2 viewport,bool centered)
        {
            var corners=new Vector3[4];
            element.GetWorldCorners(corners);
            var low=parent.InverseTransformPoint(corners[0]);
            var high=parent.InverseTransformPoint(corners[2]);
            if (low.x < -viewport.x*.5f-.1f || low.y < -viewport.y*.5f-.1f ||
                high.x > viewport.x*.5f+.1f || high.y > viewport.y*.5f+.1f ||
                high.x<=low.x || high.y<=low.y || (centered && (low+high).sqrMagnitude>.01f))
                throw new InvalidOperationException("Invalid HUD bounds for "+element.name+" at "+viewport);
        }

        static void VerifyLayout(UT99DesktopHUD hud)
        {
            var probe=new GameObject("HUD layout check",typeof(RectTransform));
            probe.SetActive(false);
            try {
                var parent=(RectTransform)probe.transform;
                parent.pivot=Vector2.one*.5f;
                var layout=UnityEngine.Object.Instantiate(hud.layoutRoot,parent,false);
                var gameplay=(RectTransform)layout.Find("Gameplay");
                var strip=(RectTransform)gameplay.Find("Weapon inventory");
                if (strip.childCount!=hud.tiles.Length)
                    throw new InvalidOperationException("Incorrect slot count on the HUD.");
                foreach (var viewport in new[]{new Vector2(1920,1440),new Vector2(1920,1080),new Vector2(2580,1080)}) {
                    parent.sizeDelta=viewport;
                    layout.ForceUpdateRectTransforms();
                    CheckBounds((RectTransform)layout.Find("Team Status"),parent,viewport,true);
                    foreach (RectTransform item in gameplay)
                        CheckBounds(item,parent,viewport,item.name=="Desktop aim");
                    foreach (RectTransform slot in strip)
                        CheckBounds(slot,parent,viewport,false);
                    if (Mathf.Abs(strip.rect.width-(viewport.x-372))>.1f ||
                        Mathf.Abs(strip.anchoredPosition.y-9)>.1f)
                        throw new InvalidOperationException("Weapon strip lost its bottom anchors.");
                }
            } finally {
                UnityEngine.Object.DestroyImmediate(probe);
            }
        }

        internal static void VerifyDisplay(UT99DesktopHUD hud)
        {
            if (!hud.canvasRoot || !hud.vrCanvasRoot || !hud.layoutRoot || !hud.desktopReticle ||
                !hud.flagPrompt || hud.layoutRoot.parent!=hud.canvasRoot.transform ||
                hud.canvasRoot.transform.parent || hud.vrCanvasRoot.transform.parent ||
                hud.canvasRoot.activeSelf || hud.vrCanvasRoot.activeSelf ||
                !hud.gameplay.transform.IsChildOf(hud.layoutRoot) || !hud.scoreboardPanel.transform.IsChildOf(hud.layoutRoot))
                throw new InvalidOperationException("Missing or invalid HUD roots. Regenerate the scene.");
            var screen=hud.canvasRoot.GetComponent<Canvas>();
            var scaler=hud.canvasRoot.GetComponent<CanvasScaler>();
            var vr=hud.vrCanvasRoot.GetComponent<Canvas>();
            if(!screen || screen.renderMode!=RenderMode.ScreenSpaceOverlay || !scaler ||
                scaler.uiScaleMode!=CanvasScaler.ScaleMode.ScaleWithScreenSize ||
                scaler.screenMatchMode!=CanvasScaler.ScreenMatchMode.Expand ||
                !vr || vr.renderMode!=RenderMode.WorldSpace ||
                hud.selectedFrames==null || hud.selectedFrames.Length!=hud.inventory.inventoryWeapons.Length ||
                Array.Exists(hud.selectedFrames,frame=>!frame))
                throw new InvalidOperationException("Expected a scaled desktop overlay, headset canvas and one selection frame per weapon.");
            VerifyLayout(hud);
        }
    }
}
#endif

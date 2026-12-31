from pathlib import Path
import math
import re
import pytest
from unreal2unity import resume, scene_setup, unitypackage

ROOT=Path(__file__).resolve().parents[1]
HUD=(ROOT/'unity/Common/Runtime/UT99DesktopHUD.cs').read_text()
EDITOR=(ROOT/'unity/Unreal2UnityHudImporter.cs').read_text()

def test_overlay_and_head_tracking_are_exclusive():
    assert 'RenderMode.ScreenSpaceOverlay' in EDITOR and 'RenderMode.WorldSpace' in EDITOR
    assert 'CanvasScaler.ScreenMatchMode.Expand' in EDITOR
    assert 'UNITY_ANDROID' not in HUD and 'UNITY_IOS' not in HUD
    assert 'headset=local.IsUserInVR();' in HUD and 'desktop=!headset;' in HUD
    assert 'canvasRoot.transform.SetPosition' not in HUD
    assert 'vrCanvasRoot.transform.SetPositionAndRotation' in HUD
    assert 'if (headset) vrCanvasRoot.SetActive(true);' in HUD
    assert 'else canvasRoot.SetActive(true);' in HUD
    assert 'desktopReticle.SetActive(desktop)' in HUD
    assert 'layoutRoot.SetParent(vrCanvasRoot.transform,false)' in HUD
    assert 'if (initialized && headset && Utilities.IsValid(Networking.LocalPlayer)) FollowHead();' in HUD

@pytest.mark.parametrize('w,h',[(1440,1080),(1280,720),(1920,1080),(2560,1440),(3440,1440),(3840,1080)])
def test_reference_anchor_geometry(w,h):
    scale=min(w/1920,h/1080)
    width,height=w/scale,h/scale
    boxes={name:tuple(map(int,(x,y,a,b))) for name,x,y,a,b in re.findall(
        r'var (\w+)=Box\(root,"[^"]+",(\d+),(\d+),(\d+),(\d+),',EDITOR)}
    def bounds(name):
        x,y,a,b=boxes[name]
        ax,ay=map(float,re.search(r'Dock\('+name+r',([.0-9]+)f?,([.0-9]+)f?\);',EDITOR).groups())
        x+=ax*(width-1920)
        y+=(1-ay)*(height-1080)
        assert 0<=x<x+a<=width and 0<=y<y+b<=height
        return x,y,x+a,y+b
    assert width-bounds('body')[2]==pytest.approx(29)
    assert bounds('vitals')[1]==10
    assert height-bounds('frag')[3]==pytest.approx(9)
    assert width-bounds('ammo')[2]==pytest.approx(12)
    assert height-bounds('ammo')[3]==pytest.approx(9)
    assert 'strip.anchorMax=Vector2.right;' in EDITOR
    assert 'strip.sizeDelta=new Vector2(-372,88);' in EDITOR
    left,bottom=map(int,re.search(r'Piece\(root,"Weapon inventory",Vector2.zero,Vector2.zero,(\d+),(\d+),',EDITOR).groups())
    assert left>bounds('frag')[2] and left+width-372<bounds('ammo')[0] and bottom==9
    assert (width-372)/12-4>=106

def test_vr_profile():
    dist,angle=[float(re.search(r'public float '+name+r'=([\d.]+)f;',HUD).group(1))
                for name in ['vrDistance','vrHorizontalDegrees']]
    scale=2*dist*math.tan(math.radians(angle/2))/1920
    assert 1.6<scale*1920<1.9 and .9<scale*1080<1.1

def test_upgrade_and_report():
    files=dict(unitypackage.importer_files())
    old=resume.read(ROOT/'unreal2unity/baseline55.json')
    assert 'HUD' in scene_setup.STEPS
    assert resume.BASELINE55=='FacingWorlds-Unity2022-5.5'
    for key in ['Common/Runtime/UT99DesktopHUD.cs','Common/Runtime/UT99Player.cs',
                'Editor/Unreal2UnityHudImporter.cs','Editor/Unreal2UnityWorldInstallerImporter.cs']:
        assert resume.digest(files[key])!=old[key]
    code=files['Editor/Unreal2UnityWorldInstallerImporter.cs'].read_text()
    assert code.index('VerifyDisplay(player.hud)')<code.index('Note(report,"HUD"')<code.index('state.Save(')

#if UDON || COMPILER_UDONSHARP
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using TMPro;

[UdonBehaviourSyncMode(BehaviourSyncMode.None)]
public class UT99DesktopHUD : UdonSharpBehaviour
{
    public UT99Player inventory;
    public GameObject canvasRoot, vrCanvasRoot, desktopReticle;
    public RectTransform layoutRoot;
    public TMP_Text flagPrompt;
    public GameObject[] selectedFrames;
    [Range(.6f,2.5f)] public float vrDistance=1.35f;
    [Range(35f,85f)] public float vrHorizontalDegrees=65f;
    private bool headset;
    private string pendingNotice="";
    public GameObject noticePanel;
    public GameObject boostPanel;
    public GameObject reservePanel;
    public GameObject scoreboardPanel;
    public TMP_Text scoreboardText;
    private bool scoreboardOpen;
    public TMP_Text health;
    public TMP_Text armor;
    public TMP_Text weapon;
    public TMP_Text ammunition;
    public TMP_Text notice;
    public TMP_Text boost;
    public TMP_Text poolNames;
    public TMP_Text poolCounts;

    public bool useInventoryKey=true;
    [System.NonSerialized] public bool desktop;
    private bool initialized;
    private bool reserves;
    private float hideTime;
    private float nextRefresh;
    private int lastHealth=-1;
    private int lastArmor=-1;
    private int lastRounds=-2;
    private int lastCap=-2;
    private string lastWeapon="";
    private string lastEffects="";
    private string lastCounts="";

    private void Start()
    {
        if (!Utilities.IsValid(canvasRoot) || !Utilities.IsValid(vrCanvasRoot) ||
            !Utilities.IsValid(layoutRoot) || !Utilities.IsValid(desktopReticle) ||
            !Utilities.IsValid(flagPrompt) || !Utilities.IsValid(inventory) || !Utilities.IsValid(gameplay) || !Utilities.IsValid(inventory.match))
        {
            Debug.LogError("[UT99 HUD] Use Tools > Facing Worlds > Refresh world. This HUD needs the new match and inventory bindings.");
            enabled=false;
            return;
        }
        canvasRoot.SetActive(false);
        vrCanvasRoot.SetActive(false);
        InitializeDisplay();
    }

    public void _RetryDisplay() { if (!initialized) InitializeDisplay(); }

    private void InitializeDisplay()
    {
        var local=Networking.LocalPlayer;
        if (!Utilities.IsValid(local))
        {
            SendCustomEventDelayedSeconds(nameof(_RetryDisplay),.5f);
            return;
        }
        if(!inventory.Playing()) return;
        headset=local.IsUserInVR();
        desktop=!headset;
        desktopReticle.SetActive(desktop);
        if (headset)
        {
            layoutRoot.SetParent(vrCanvasRoot.transform,false);
            layoutRoot.anchoredPosition=Vector2.zero;
            layoutRoot.sizeDelta=Vector2.zero;
            layoutRoot.localScale=Vector3.one;
            layoutRoot.localRotation=Quaternion.identity;
            float width=2f*vrDistance*Mathf.Tan(vrHorizontalDegrees*Mathf.Deg2Rad*.5f);
            vrCanvasRoot.transform.localScale=Vector3.one*(width/1920f);
            FollowHead();
        }
        reservePanel.SetActive(false);
        scoreboardPanel.SetActive(false);
        boostPanel.SetActive(false);
        noticePanel.SetActive(false);
        initialized=true;
        Refresh();
        if (pendingNotice!="") { Message(pendingNotice); pendingNotice=""; }
        if (headset) vrCanvasRoot.SetActive(true);
        else canvasRoot.SetActive(true);
    }

    public void Message(string message)
    {
        if (!initialized) { pendingNotice=message; return; }
        notice.text=message;
        hideTime=Time.time+inventory.displaySeconds;
        noticePanel.SetActive(true);
        nextRefresh=0f;
    }

    private void FollowHead()
    {
        var head=Networking.LocalPlayer.GetTrackingData(VRCPlayerApi.TrackingDataType.Head);
        vrCanvasRoot.transform.SetPositionAndRotation(head.position+head.rotation*Vector3.forward*vrDistance,head.rotation);
    }

    public override void PostLateUpdate()
    {
        if (initialized && headset && Utilities.IsValid(Networking.LocalPlayer)) FollowHead();
    }

    private void Update()
    {
        if (!initialized || !Utilities.IsValid(Networking.LocalPlayer)) return;
        if (desktop && (Input.GetKeyDown(KeyCode.Tab) || Input.GetKeyDown(KeyCode.F1))) {
            scoreboardOpen=!scoreboardOpen;
            scoreboardPanel.SetActive(scoreboardOpen);
            gameplay.SetActive(!scoreboardOpen);
            nextRefresh=0; nextBoard=0;
        }
        if (desktop && !scoreboardOpen && useInventoryKey && Input.GetKeyDown(KeyCode.I))
        {
            reserves=!reserves;
            reservePanel.SetActive(reserves);
            nextRefresh=0;
        }
        if (Time.time>=nextRefresh)
        {
            nextRefresh=Time.time+.10f;
            Refresh();
            if (noticePanel.activeSelf && (Time.time>=hideTime || !inventory.showFeedback))
                noticePanel.SetActive(false);
        }
    }

    public GameObject gameplay;
    public TMP_Text clock,frags;
    public TMP_Text[] teamTotals,rosters,numbers,sideFlags,keys;
    public RectTransform[] bars;
    public RectTransform ammoBar;
    public UnityEngine.UI.Image[] tiles,tints;
    public UnityEngine.UI.RawImage silhouette;
    public UnityEngine.UI.RawImage[] pictures;

    private int lastTeam=-1;

    private float nextBoard;
    private void Tint(int t)
    {
        if(lastTeam==t) return;
        lastTeam=t;
        Color color=t==0 ? new Color(.53f,.036f,.026f,.52f) : new Color(.05f,.13f,.55f,.52f);
        for(int i=0;i<tints.Length;i++) tints[i].color=color;
        silhouette.color=t==0 ? new Color(1,.13f,.07f,.88f) : new Color(.18f,.44f,1,.88f);
    }
    private string Two(int n) { return n<10 ? "0"+n : ""+n; }
    private string Row(int cap,int k,int d)
    {
        return "<mspace=0.63em>"+Two(cap)+"  "+Two(k)+"  "+Two(d)+"</mspace>";
    }
    private void Score(UT99Match m,int local)
    {
        int seconds=m.started==0 ? 0 : Mathf.Max(0,(int)(Networking.GetServerTimeInSeconds()-m.started));
        clock.text="Elapsed time   "+Two(seconds/60)+":"+Two(seconds%60);
        for(int t=0;t<2;t++) {
            string roster="",stats="";
            teamTotals[t].text=""+m.scores[t];
            for(int i=0;i<m.ids.Length;i++) {
                int id=m.ids[i];
                if(id==0 || m.teams[i]!=t) continue;
                var p=VRCPlayerApi.GetPlayerById(id);
                if(!Utilities.IsValid(p)) continue;
                string name=p.displayName.Replace("<","(").Replace(">",")").Replace("\n"," ").Replace("\r"," ");
                if(name.Length>15) name=name.Substring(0,14)+"…";
                if(m.carriers[1-t]==id) name="* "+name;
                if(id==local) name="<color=#FFC953>"+name+"</color>";
                roster+=name+"\n";
                stats+=Row(m.captures[i],m.kills[i],m.deaths[i])+"\n";
            }
            if(t==1 && Utilities.IsValid(inventory.testBot)) {
                roster+="Sentry  [BOT]";
                stats+=Row(0,inventory.testBot.kills,inventory.testBot.deaths);
            }
            rosters[t].text=roster; numbers[t].text=stats;
        }
    }
    private void Strip()
    {
        int selected=inventory.selected;
        for(int i=0;i<tiles.Length;i++) {
            bool have=inventory.Owns(i);
            bool active=have && i==selected;
            int slot=inventory.inventoryWeapons[i].slot;
            float fraction=0;
            if(have) fraction=slot<0 ? 1f : Mathf.Clamp01((float)inventory.ammo.rounds[slot]/inventory.ammo.limits[slot]);
            if (bars[i].anchorMax.x!=fraction) bars[i].anchorMax=new Vector2(fraction,1f);
            bool showBar=have && fraction>0f;
            if (bars[i].gameObject.activeSelf!=showBar) bars[i].gameObject.SetActive(showBar);
            if (selectedFrames[i].activeSelf!=active) selectedFrames[i].SetActive(active);
            float opacity=active ? .72f : have ? .34f : .085f;
            tiles[i].color=lastTeam==1 ? new Color(.1f,.19f,.72f,opacity) : new Color(.62f,.045f,.032f,opacity);
            pictures[i].color=have ? Color.white : Color.clear;
            keys[i].color=active ? Color.yellow : have ? new Color(1f,.8f,.34f,.78f) : new Color(1f,.8f,.34f,.16f);
        }
    }
    private void Refresh()
    {
        var m=inventory.match;
        if(!Utilities.IsValid(m)) return;
        int local=Networking.LocalPlayer.playerId;
        int slotIndex=m.Slot(local);
        Tint(slotIndex<0?0:m.teams[slotIndex]);
        if(Time.time>=nextBoard) {
            nextBoard=Time.time+.25f;
            if(scoreboardOpen) Score(m,local);
            bool carrying=m.carriers[0]==local || m.carriers[1]==local;
            if (flagPrompt.gameObject.activeSelf!=carrying) flagPrompt.gameObject.SetActive(carrying);
            frags.text=slotIndex<0 ? "--" : ""+m.kills[slotIndex];
            for(int t=0;t<2;t++) sideFlags[t].text=""+m.scores[t]+(m.carriers[t]!=0?" *":"");
        }
        Strip();
        int hp=inventory.vitals.health;
        int points=inventory.vitals.armor;
        if (hp!=lastHealth)
        {
            lastHealth=hp;
            health.text=hp<=30 ? "<color=#FF715C>"+hp+"</color>" : hp>100 ? "<color=#FFCA70>"+hp+"</color>" : ""+hp;
            health.text+="  +";
        }
        if (points!=lastArmor)
        {
            lastArmor=points;
            armor.text=points+"  A";
        }

        var gun=inventory.equipped;
        bool held=Utilities.IsValid(gun);
        int slot=inventory.lastAmmo;
        string title="UNARMED";
        int rounds=-1;
        int limit=0;
        if (held)
        {
            slot=gun.slot;
            title=gun.displayName;
        }
        if (slot>=0 && slot<inventory.ammo.rounds.Length)
        {
            rounds=inventory.ammo.rounds[slot];
            limit=inventory.ammo.limits[slot];
            if (!held) title=inventory.ammo.pools[slot]+" reserve";
        }
        if (title!=lastWeapon || rounds!=lastRounds || limit!=lastCap)
        {
            lastWeapon=title;
            lastRounds=rounds;
            lastCap=limit;
            weapon.text=title;
            ammoBar.sizeDelta=new Vector2(184f*(limit>0 ? Mathf.Clamp01((float)rounds/limit) : held ? 1f : 0f),9);
            ammunition.text=rounds<0 ? (held ? "INF" : "--") : ""+rounds;
        }

        var power=inventory.powers;
        int amp=power.AmpSeconds();
        int stealth=power.StealthSeconds();
        string effects="";
        if (amp>0) effects="DMG x"+power.DamageFactor()+"  "+amp+"s";
        if (power.jumps>0) effects+=(effects=="" ? "" : "   /   ")+"JUMP  "+power.jumps;
        if (stealth>0) effects+=(effects=="" ? "" : "   /   ")+"STEALTH  "+stealth+"s";
        if (effects!=lastEffects)
        {
            lastEffects=effects;
            boost.text=effects;
            boostPanel.SetActive(effects!="");
        }
        if (reserves)
        {
            string counts="";
            for (int i=0;i<inventory.ammo.rounds.Length;i++)
                counts+=(i==0 ? "" : "\n")+inventory.ammo.rounds[i]+" / "+inventory.ammo.limits[i];
            if (counts!=lastCounts)
            {
                poolCounts.text=counts;
                lastCounts=counts;
            }
        }
    }
}
#endif

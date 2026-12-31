#if UDON || COMPILER_UDONSHARP
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using TMPro;

[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class UT99Player : UdonSharpBehaviour
{
    public AudioSource eventSource;
    public AudioClip[] cues;
    private float nextStep, lastHurt;
    private bool groundKnown, wasGrounded;
    private float lowestSpeed;
    public void Cue(int id)
    {
        if(!Playing() || !Utilities.IsValid(eventSource) || cues==null || id<0 || id>=cues.Length || !Utilities.IsValid(cues[id])) return;
        if(id==3) { if(Time.time<lastHurt) return; lastHurt=Time.time+.19f; }
        float volume=id==0 ? .24f : (id==15 || id==27 || id==28 || id==29 ? .23f : .62f);
        eventSource.PlayOneShot(cues[id],volume);
    }
    private void MovementAudio(VRCPlayerApi p)
    {
        bool grounded=p.IsPlayerGrounded();
        var v=p.GetVelocity();
        if(groundKnown && grounded!=wasGrounded) {
            if(grounded && lowestSpeed< -2.6f) Cue(2);
            if(!grounded && v.y>1.1f) Cue(1);
            nextStep=Time.time+.22f;
        }
        groundKnown=true;
        wasGrounded=grounded;
        lowestSpeed=grounded ? 0f : Mathf.Min(lowestSpeed,v.y);
        v.y=0;
        float speed=v.magnitude;
        if(grounded && speed>.8f && Time.time>=nextStep) {
            Cue(0);
            nextStep=Time.time+Mathf.Clamp(1.55f/speed,.25f,.55f);
        }
    }
    public UT99Vitals vitals;
    public bool useLobby;
    [System.NonSerialized] public bool entered;
    public bool Playing() { return !useLobby || entered; }
    public void _EnterFacingWorlds()
    {
        if (!initialized || Playing()) return;
        entered=true;
        ResetInventory();
        hud._RetryDisplay();
    }
    public UT99TestBot testBot;
    public int testKills;
    public int testDeaths;
    [VRC.SDK3.UdonNetworkCalling.NetworkCallable]
    public void RecordBotKill(int attacker) {
        if (Utilities.IsValid(Networking.LocalPlayer) && Networking.LocalPlayer.playerId==attacker) testKills++;
    }
    public UT99Ammo ammo;
    public UT99Powerups powers;
    public UT99DesktopHUD hud;
    public UT99Pickup[] starterWeapons;
    private bool initialized;
    public UT99Pickup[] inventoryWeapons;
    private bool[] owned;
    [System.NonSerialized] public int selected=-1;
    public UT99Match match;
    public bool Owns(int index) { return owned!=null && index>=0 && index<owned.Length && owned[index]; }
    private bool primaryHeld, alternateHeld;
    private void Start() { InitializeInventory(); }
    public void InitializeInventory()
    {
        if (initialized) return;
        if (!Utilities.IsValid(Networking.LocalPlayer)) { SendCustomEventDelayedSeconds(nameof(InitializeInventory), .5f); return; }
        if (inventoryWeapons==null || inventoryWeapons.Length<3) { Debug.LogError("[UT99] Reinstall weapon inventory."); return; }
        owned=new bool[inventoryWeapons.Length]; initialized=true;
        if(Playing()) ResetInventory();
        else for(int i=0;i<inventoryWeapons.Length;i++) inventoryWeapons[i].SetEquipped(false);
    }
    private void ResetInventory()
    {
        if (!initialized) return;
        groundKnown=false; Cue(5);
        vitals.ResetVitals(); ammo.ClearRounds(); powers.ResetPowers();
        for(int i=0;i<owned.Length;i++) { owned[i]=i<3; inventoryWeapons[i].ResetShots(); inventoryWeapons[i].SetEquipped(false); }
        ammo.AddRounds(inventoryWeapons[0].slot,30); primaryHeld=false; alternateHeld=false; SelectStarter(0);
    }
    public bool CanCollectWeapon(int index,int slot)
    { return initialized && index>=0 && index<owned.Length && (!owned[index] || ammo.HasRoom(slot)); }
    public bool CollectWeapon(int index,int slot,int amount)
    {
        if (!CanCollectWeapon(index,slot)) return false;
        bool fresh=!owned[index]; owned[index]=true; ammo.AddRounds(slot,amount);
        if(fresh) SelectStarter(index); return true;
    }
    public void SelectStarter(int index)
    {
        if (!initialized || index<0 || index>=owned.Length || !owned[index]) return;
        for(int i=0;i<owned.Length;i++) inventoryWeapons[i].SetEquipped(i==index);
        if(index!=selected) Cue(11);
        selected=index; equipped=inventoryWeapons[index]; lastAmmo=equipped.slot;
    }
    public void _TestArsenal()
    {
        if(!initialized) { Debug.LogError("[UT99] Wait for the inventory to initialize."); return; }
        for(int i=0;i<owned.Length;i++) owned[i]=true;
        for(int i=0;i<ammo.rounds.Length;i++) ammo.rounds[i]=ammo.limits[i];
        Notify("Weapon test   All weapons and ammunition");
    }
    private void Cycle(int direction)
    {
        for(int i=1;i<=owned.Length;i++) { int n=(selected+direction*i+owned.Length)%owned.Length; if(owned[n]) { SelectStarter(n); return; } }
    }
    private void SelectGroup(int group)
    {
        for(int i=1;i<=owned.Length;i++) { int n=(selected+i)%owned.Length; if(owned[n] && inventoryWeapons[n].weaponGroup==group) { SelectStarter(n); return; } }
    }
    private void Update()
    {
        if (!initialized || !Playing() || !Utilities.IsValid(Networking.LocalPlayer)) return;
        MovementAudio(Networking.LocalPlayer);
        if (!Networking.LocalPlayer.IsUserInVR())
        {
            if(Input.GetKeyDown(KeyCode.Alpha1)) SelectGroup(1);
            if(Input.GetKeyDown(KeyCode.Alpha2)) SelectGroup(2);
            if(Input.GetKeyDown(KeyCode.Alpha3)) SelectGroup(3);
            if(Input.GetKeyDown(KeyCode.Alpha4)) SelectGroup(4);
            if(Input.GetKeyDown(KeyCode.Alpha5)) SelectGroup(5);
            if(Input.GetKeyDown(KeyCode.Alpha6)) SelectGroup(6);
            if(Input.GetKeyDown(KeyCode.Alpha7)) SelectGroup(7);
            if(Input.GetKeyDown(KeyCode.Alpha8)) SelectGroup(8);
            if(Input.GetKeyDown(KeyCode.Alpha9)) SelectGroup(9);
            if(Input.GetKeyDown(KeyCode.Alpha0)) SelectGroup(10);
            if(Input.GetKeyDown(KeyCode.Q)) SelectStarter(2);
            if(Input.GetKeyDown(KeyCode.R)) SelectGroup(11);
            float wheel=Input.GetAxis("Mouse ScrollWheel"); if(wheel!=0) Cycle(wheel>0?1:-1);
            primaryHeld=Input.GetMouseButton(0); alternateHeld=Input.GetMouseButton(1);
        }
        if(Utilities.IsValid(equipped)) {
            if(equipped.launcher) equipped.LauncherInput(primaryHeld,alternateHeld);
            else equipped.WeaponInput(primaryHeld,alternateHeld); }
    }
    public override void InputUse(bool value,VRC.Udon.Common.UdonInputEventArgs args)
    {
        if(!initialized || !Playing() || !Networking.LocalPlayer.IsUserInVR()) return;
        if(args.handType==VRC.Udon.Common.HandType.LEFT) { if(value) Cycle(1); } else primaryHeld=value;
    }
    public override void InputGrab(bool value,VRC.Udon.Common.UdonInputEventArgs args)
    { if(initialized && Playing() && Networking.LocalPlayer.IsUserInVR() && args.handType==VRC.Udon.Common.HandType.LEFT) alternateHeld=value; }
    [VRC.SDK3.UdonNetworkCalling.NetworkCallable]
    public void ReceiveHit(int target,int damage) {
        var shooter=VRC.SDK3.UdonNetworkCalling.NetworkCalling.CallingPlayer;
        if(!Utilities.IsValid(shooter)) return;
        if(Utilities.IsValid(match) && match.Team(shooter.playerId)==match.Team(target)) return;
        ApplyHit(target,damage,false,shooter.playerId);
    }
    [VRC.SDK3.UdonNetworkCalling.NetworkCallable]
    public void ReceiveBotHit(int target,int damage) { ApplyHit(target,damage,true,-1); }
    private void ApplyHit(int target,int damage,bool fromBot,int attacker)
    {
        var local=Networking.LocalPlayer;
        if (!Utilities.IsValid(local) || local.playerId!=target || damage<=0 || damage>1000) return;
        if (!Playing() || vitals.health<=0) return;
        vitals.Damage(damage);
        Cue(vitals.health<=0 ? 4 : 3);
        if (vitals.health<=0) {
            testDeaths++;
            if(Utilities.IsValid(match)) match.LocalDeath(attacker);
            if (fromBot && Utilities.IsValid(testBot)) testBot.SendCustomNetworkEvent(VRC.Udon.Common.Interfaces.NetworkEventTarget.Owner,nameof(UT99TestBot.RecordPlayerDeath));
            local.Respawn();
        }
    }
    [System.NonSerialized] public UT99Pickup equipped;
    [System.NonSerialized] public int lastAmmo=-1;
    [System.NonSerialized] public int lifeNumber;
    public TMP_Text status;
    public GameObject feedbackObject;
    public bool debugLogging = true;
    public bool showFeedback = true;
    public float displaySeconds = 3.5f;
    private float hideAt;
    private bool feedbackVisible;
    private bool reportedMissingFeedback;

    public void Notify(string message)
    {
        string stats="HP " + vitals.health + "    Armor " + vitals.armor + "    Damage x" + powers.DamageFactor();
        if (debugLogging) Debug.Log("[UT99 Pickup] "+message+" | "+stats);
        if (!showFeedback) return;
        if (Utilities.IsValid(hud))
        {
            hud.Message(message);
            return;
        }
        if (!Utilities.IsValid(Networking.LocalPlayer) || !Networking.LocalPlayer.IsUserInVR())
        {
            if (!reportedMissingFeedback) Debug.LogError("[UT99] Desktop HUD is missing. Open the new 5.8 scene.");
            reportedMissingFeedback=true;
            return;
        }
        if (!Utilities.IsValid(status) || !Utilities.IsValid(feedbackObject))
        {
            if (!reportedMissingFeedback)
                Debug.LogError("[UT99 Pickup] Missing feedback references on Local Inventory. Run Upgrade selected VRChat level in Edit mode.");
            reportedMissingFeedback=true;
            return;
        }
        reportedMissingFeedback=false;
        status.text = message+"\n"+stats;
        hideAt=Time.time+displaySeconds;
        if (!PositionText()) return;
        feedbackObject.SetActive(true);
        feedbackVisible=true;
    }

    private bool PositionText()
    {
        var p=Networking.LocalPlayer;
        if (!Utilities.IsValid(p)) return false;
        var head=p.GetTrackingData(VRCPlayerApi.TrackingDataType.Head);
        Transform label=feedbackObject.transform;
        label.position=head.position+head.rotation*new Vector3(0,-.22f,1.25f);
        label.rotation=head.rotation;
        return true;
    }

    public override void PostLateUpdate()
    {
        if (!feedbackVisible) return;
        if (!Utilities.IsValid(feedbackObject))
        {
            feedbackVisible=false;
            return;
        }
        if (Time.time>=hideAt || !showFeedback || !PositionText())
        {
            feedbackObject.SetActive(false);
            feedbackVisible=false;
        }
    }

    public override void OnPlayerRespawn(VRCPlayerApi player)
    {
        if (!Utilities.IsValid(player) || !player.isLocal || !Playing()) return;
        lifeNumber++;
        ResetInventory();
        Notify("Inventory reset");
    }
}
#endif

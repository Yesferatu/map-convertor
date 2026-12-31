#if UDON || COMPILER_UDONSHARP
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using VRC.SDK3.Rendering;
using VRC.SDK3.UdonNetworkCalling;
using VRC.Udon.Common.Interfaces;

[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class UT99Match : UdonSharpBehaviour
{
    public UT99Player inventory;
    public Transform[] flags;
    public Transform[] bases;
    public Transform[] spawns;
    public GameObject[] handModels;
    public GameObject[] mirrorModels;
    private float[] canTouchAt=new float[16];
    [UdonSynced] public int[] ids=new int[16];
    [UdonSynced] public int[] teams=new int[16];
    [UdonSynced] public int[] guns=new int[16];
    [UdonSynced] public int[] kills=new int[16];
    [UdonSynced] public int[] deaths=new int[16];
    [UdonSynced] public int[] captures=new int[16];
    [UdonSynced] public int[] scores=new int[2];
    [UdonSynced] public int[] carriers=new int[2];
    [UdonSynced] public double started;
    private GameObject[] hands=new GameObject[16];
    private int[] displayed=new int[16];
    private VRCPlayerApi[] players=new VRCPlayerApi[100];
    private float nextSweep, nextSend, nextContact, nextSpawn;
    private int lastSent=-1;
    private bool placed;
    private int previousRed,previousBlue;
    public int Slot(int id)
    {
        if(id<=0) return -1;
        for(int i=0;i<ids.Length;i++) if(ids[i]==id) return i;
        return -1;
    }
    public int Team(int id)
    {
        int i=Slot(id);
        return i<0 ? -1 : teams[i];
    }
    private void Join(int id)
    {
        if(id<=0 || Slot(id)>=0) return;
        int free=-1, balance=0;
        for(int i=0;i<ids.Length;i++) {
            if(ids[i]==0) { if(free<0) free=i; }
            else balance+=teams[i]==0 ? 1 : -1;
        }
        if(free<0) return;
        canTouchAt[free]=Time.time+2f;
        ids[free]=id; teams[free]=balance<=0 ? 0 : 1; guns[free]=inventory.useLobby?-1:0;
        kills[free]=0; deaths[free]=0; captures[free]=0;
        RequestSerialization();
    }
    private void ReturnFlags(int id)
    {
        for(int t=0;t<2;t++) if(carriers[t]==id) carriers[t]=0;
    }
    private void Remove(int i)
    {
        ReturnFlags(ids[i]); ids[i]=0;
        RequestSerialization();
    }
    public override void OnPlayerJoined(VRCPlayerApi p)
    {
        if(Networking.IsOwner(gameObject) && Utilities.IsValid(p)) Join(p.playerId);
    }
    public override void OnPlayerLeft(VRCPlayerApi p)
    {
        if(!Networking.IsOwner(gameObject)) return;
        int i=Slot(p.playerId);
        if(i>=0) Remove(i);
    }
    public override void OnPlayerRespawn(VRCPlayerApi p)
    {
        if(!Utilities.IsValid(p)) return;
        if(p.isLocal) { placed=false; nextSpawn=Time.time+.25f; }
        if(Networking.IsOwner(gameObject)) {
            int slot=Slot(p.playerId);
            if(slot>=0) canTouchAt[slot]=Time.time+1.5f;
            ReturnFlags(p.playerId); RequestSerialization();
        }
    }
    [NetworkCallable]
    public void SelectGun(int index)
    {
        var p=NetworkCalling.CallingPlayer;
        if(!Networking.IsOwner(gameObject) || !Utilities.IsValid(p) || index<0 || index>=handModels.Length) return;
        int slot=Slot(p.playerId);
        if(slot>=0 && guns[slot]!=index) { guns[slot]=index; RequestSerialization(); }
    }
    public void LocalDeath(int attacker)
    {
        if(Networking.IsOwner(gameObject)) Death(Networking.LocalPlayer.playerId,attacker);
        else this.SendCustomNetworkEvent(NetworkEventTarget.Owner,nameof(ReportDeath),attacker);
    }
    [NetworkCallable]
    public void ReportDeath(int attacker)
    {
        var p=NetworkCalling.CallingPlayer;
        if(Networking.IsOwner(gameObject) && Utilities.IsValid(p)) Death(p.playerId,attacker);
    }
    private void Death(int victim,int attacker)
    {
        int v=Slot(victim), k=Slot(attacker);
        if(v<0) return;
        deaths[v]++; canTouchAt[v]=Time.time+1.5f;
        if(k>=0 && teams[k]!=teams[v]) kills[k]++;
        ReturnFlags(victim); RequestSerialization();
    }
    public void BotDown(int attacker)
    {
        if(!Networking.IsOwner(gameObject)) return;
        int k=Slot(attacker);
        if(k>=0 && teams[k]==0) { kills[k]++; RequestSerialization(); }
    }
    private void Touch(int i,Vector3 position)
    {
        int home=teams[i], enemy=1-home;
        if(carriers[enemy]==0 && Vector3.Distance(position,bases[enemy].position)<2.15f) {
            carriers[enemy]=ids[i]; RequestSerialization();
        }
        if(carriers[enemy]==ids[i] && carriers[home]==0 && Vector3.Distance(position,bases[home].position)<2.15f) {
            scores[home]++; captures[i]++; carriers[enemy]=0; RequestSerialization();
        }
    }
    private void Update()
    {
        var me=Networking.LocalPlayer;
        if(!Utilities.IsValid(me)) return;
        bool owner=Networking.IsOwner(gameObject);
        if(owner && Time.time>=nextSweep) {
            nextSweep=Time.time+2f;
            if(started==0) { started=Networking.GetServerTimeInSeconds(); RequestSerialization(); }
            for(int i=0;i<ids.Length;i++) if(ids[i]>0 && !Utilities.IsValid(VRCPlayerApi.GetPlayerById(ids[i]))) Remove(i);
            VRCPlayerApi.GetPlayers(players);
            for(int i=0;i<players.Length;i++) if(Utilities.IsValid(players[i])) Join(players[i].playerId);
        }
        int local=Slot(me.playerId);
        if(inventory.Playing() && local>=0 && !placed && Time.time>=nextSpawn) {
            var spawn=spawns[teams[local]];
            me.TeleportTo(spawn.position,spawn.rotation); placed=true;
            inventory.Notify(teams[local]==0 ? "Red team" : "Blue team");
        }
        if(inventory.Playing() && local>=0 && Time.time>=nextSend) {
            nextSend=Time.time+.18f;
            int index=inventory.selected;
            if(index>=0 && index<handModels.Length && guns[local]!=index && (index!=lastSent || Time.time>=retryAt)) {
                if(owner) { guns[local]=index; RequestSerialization(); }
                else this.SendCustomNetworkEvent(NetworkEventTarget.Owner,nameof(SelectGun),index);
                lastSent=index; retryAt=Time.time+1.5f;
            } else if(index==guns[local]) lastSent=-1;
        }
        if(owner && Time.time>=nextContact) {
            nextContact=Time.time+.1f;
            for(int i=0;i<ids.Length;i++) if(ids[i]>0) {
                var p=VRCPlayerApi.GetPlayerById(ids[i]);
                if(guns[i]>=0 && Utilities.IsValid(p) && Time.time>=canTouchAt[i]) Touch(i,p.GetPosition());
            }
        }
        bool scored=previousRed!=scores[0] || previousBlue!=scores[1];
        for(int team=0;team<2;team++) {
            if(previousCarrier[team]!=carriers[team] && !scored) inventory.Cue(carriers[team]>0 ? 16 : 17);
            previousCarrier[team]=carriers[team];
        }
        if(previousRed!=scores[0] || previousBlue!=scores[1]) {
            if(previousRed!=scores[0]) inventory.Cue(18);
            if(previousBlue!=scores[1]) inventory.Cue(26);
            inventory.Notify(previousRed!=scores[0] ? "Red captured the flag" : "Blue captured the flag");
            previousRed=scores[0]; previousBlue=scores[1];
        }
    }
    private int[] previousCarrier=new int[2];
    private float retryAt;
    public override void PostLateUpdate()
    {
        for(int t=0;t<2;t++) {
            var target=bases[t];
            Vector3 pos=target.position;
            Quaternion rot=target.rotation;
            if(carriers[t]>0) {
                var p=VRCPlayerApi.GetPlayerById(carriers[t]);
                if(Utilities.IsValid(p)) {
                    rot=p.GetRotation();
                    pos=p.GetPosition()+rot*new Vector3(-.28f,.38f,-.38f);
                }
            }
            flags[t].SetPositionAndRotation(pos,rot);
        }
        for(int i=0;i<ids.Length;i++) {
            if(ids[i]<=0) { Hide(i); continue; }
            var p=VRCPlayerApi.GetPlayerById(ids[i]);
            if(!Utilities.IsValid(p)) { Hide(i); continue; }
            int index=p.isLocal ? inventory.selected : guns[i];
            if(index<0 || index>=handModels.Length) { Hide(i); continue; }
            Vector3 pos=p.GetBonePosition(HumanBodyBones.RightHand);
            bool mirrorOnly=p.isLocal;
            if(p.isLocal && !p.IsUserInVR()) {
                var camera=VRCCameraSettings.ScreenCamera;
                bool thirdPerson=pos!=Vector3.zero && camera!=null && camera.Active &&
                    Vector3.Distance(camera.Position,p.GetTrackingData(VRCPlayerApi.TrackingDataType.Head).position)>.30f;
                var ready=inventory.inventoryWeapons[index].weaponModel.gameObject;
                if(ready.activeSelf==thirdPerson) ready.SetActive(!thirdPerson);
                mirrorOnly=!thirdPerson;
            }
            if(pos==Vector3.zero) { Hide(i); continue; }
            int key=(index+1)*(mirrorOnly ? -1 : 1);
            if(!Utilities.IsValid(hands[i]) || displayed[i]!=key) {
                if(Utilities.IsValid(hands[i])) { hands[i].SetActive(false); Destroy(hands[i]); }
                var source=mirrorOnly ? mirrorModels[index] : handModels[index];
                var model=VRCInstantiate(source);
                hands[i]=model; displayed[i]=key;
            }
            Quaternion rotation=p.GetBoneRotation(HumanBodyBones.RightHand);
            var gun=inventory.inventoryWeapons[index];
            hands[i].transform.SetPositionAndRotation(pos+rotation*gun.handOffset,rotation*Quaternion.Euler(gun.handAngles));
            if(!hands[i].activeSelf) hands[i].SetActive(true);
        }
    }
    private void Hide(int i)
    {
        if(Utilities.IsValid(hands[i]) && hands[i].activeSelf) hands[i].SetActive(false);
    }
}
#endif

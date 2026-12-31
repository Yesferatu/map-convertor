#if UDON || COMPILER_UDONSHARP
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using VRC.SDK3.UdonNetworkCalling;
using VRC.Udon.Common.Interfaces;

[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class UT99TestBot : UdonSharpBehaviour
{
    public UT99Player inventory;
    public GameObject body;
    public Transform aim;
    [UdonSynced] public int health=100;
    [UdonSynced] public int deaths;
    [UdonSynced] public int kills;
    [UdonSynced] private double respawnAt;
    private float nextShot;
    private VRCPlayerApi[] players=new VRCPlayerApi[100];
    public bool Alive() { return health>0; }
    public void Hit(int damage)
    {
        if (damage<=0 || damage>1000) return;
        if (Networking.IsOwner(gameObject)) ReceiveDamage(damage,Networking.LocalPlayer.playerId);
        else this.SendCustomNetworkEvent(NetworkEventTarget.Owner,nameof(ReceiveDamage),damage,Networking.LocalPlayer.playerId);
    }
    [NetworkCallable]
    public void ReceiveDamage(int damage,int attacker)
    {
        if (!Networking.IsOwner(gameObject) || !Alive() || damage<=0 || damage>1000) return;
        health=Mathf.Max(0,health-damage);
        if (!Alive()) {
            deaths++;
            if(Utilities.IsValid(inventory.match)) inventory.match.BotDown(attacker);
            respawnAt=Networking.GetServerTimeInSeconds()+5;
            inventory.SendCustomNetworkEvent(NetworkEventTarget.All,nameof(UT99Player.RecordBotKill),attacker);
        }
        RequestSerialization(); Refresh();
    }
    [NetworkCallable]
    public void RecordPlayerDeath() {
        if (!Networking.IsOwner(gameObject)) return;
        kills++; RequestSerialization();
    }
    public override void OnDeserialization() { Refresh(); }
    private void Refresh() { body.SetActive(Alive()); }
    private void Update()
    {
        if (!Networking.IsOwner(gameObject)) return;
        if (!Alive()) {
            if (Networking.GetServerTimeInSeconds()>=respawnAt) { health=100; RequestSerialization(); Refresh(); }
            return;
        }
        if (Time.time<nextShot) return;
        nextShot=Time.time+1.5f;
        VRCPlayerApi.GetPlayers(players);
        int victim=-1; float nearest=12f;
        for (int i=0;i<players.Length;i++) {
            var p=players[i]; if (!Utilities.IsValid(p)) continue;
            if(Utilities.IsValid(inventory.match) && inventory.match.Team(p.playerId)!=0) continue;
            Vector3 delta=p.GetTrackingData(VRCPlayerApi.TrackingDataType.Head).position-aim.position;
            float distance=delta.magnitude;
            if (distance<.5f || distance>=nearest || Physics.Raycast(aim.position,delta.normalized,distance,1,QueryTriggerInteraction.Ignore)) continue;
            nearest=distance; victim=p.playerId;
        }
        if (victim>=0) inventory.SendCustomNetworkEvent(NetworkEventTarget.All,nameof(UT99Player.ReceiveBotHit),victim,15);
    }
}
#endif

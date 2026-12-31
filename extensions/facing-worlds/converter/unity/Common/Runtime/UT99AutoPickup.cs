#if UDON || COMPILER_UDONSHARP
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using VRC.SDK3.UdonNetworkCalling;
using VRC.Udon.Common.Interfaces;

[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class UT99AutoPickup : UdonSharpBehaviour
{
    public UT99Player inventory;
    public Collider triggerZone;
    public Renderer[] visuals;
    public string itemName;
    public string kind;
    public int slot;
    public int weaponIndex=-1;
    public int amount;
    public int cap;
    public int percent;
    public float duration;
    public float respawn;

    [UdonSynced] private double readyAt;
    [UdonSynced] private int winner;
    [UdonSynced] private int claim;
    [UdonSynced] private int generation;
    private int pending;
    private int nextTicket;
    private int requestedGeneration;
    private int life;
    private float retryAt;
    private bool hidden;
    private bool scheduled;

    private bool Cooling()
    {
        return readyAt!=0d && readyAt>Networking.GetServerTimeInSeconds();
    }

    private bool Useful()
    {
        if(!inventory.Playing()) return false;
        if (kind=="weapon" || kind=="unlimited") return inventory.CanCollectWeapon(weaponIndex,slot);
        if (kind=="health") return inventory.vitals.health<cap;
        if (kind=="armor") return inventory.vitals.CanEquip(amount,percent);
        if (kind=="ammo") return inventory.ammo.HasRoom(slot);
        if (kind=="amp") return inventory.powers.DamageFactor()==1;
        if (kind=="boots") return inventory.powers.CanBoost();
        if (kind=="stealth") return inventory.powers.StealthSeconds()==0;
        return false;
    }

    public override void OnPlayerTriggerEnter(VRCPlayerApi player)
    {
        if (Utilities.IsValid(player) && player.isLocal) TryCollect(player);
    }

    public override void OnPlayerTriggerStay(VRCPlayerApi player)
    {
        if (Time.time>=retryAt && Utilities.IsValid(player) && player.isLocal) TryCollect(player);
    }

    private void TryCollect(VRCPlayerApi player)
    {
        if (hidden || Cooling() || Time.time<retryAt) return;
        retryAt=Time.time+.4f;
        if (!Useful()) return;
        if (pending==0 || life!=inventory.lifeNumber || requestedGeneration!=generation)
        {
            nextTicket++;
            pending=nextTicket;
            life=inventory.lifeNumber;
            requestedGeneration=generation;
        }
        retryAt=Time.time+3f;
        if (Networking.IsOwner(gameObject)) Grant(player.playerId,pending,requestedGeneration);
        else this.SendCustomNetworkEvent(NetworkEventTarget.Owner,nameof(ClaimItem),pending,requestedGeneration);
    }

    [NetworkCallable]
    public void ClaimItem(int ticket,int version)
    {
        var sender=NetworkCalling.CallingPlayer;
        if (!Networking.IsOwner(gameObject) || !Utilities.IsValid(sender) || ticket<=0) return;
        Grant(sender.playerId,ticket,version);
    }

    private void Grant(int playerId,int ticket,int version)
    {
        if (version!=generation || Cooling()) return;
        generation++;
        winner=playerId;
        claim=ticket;
        readyAt=Networking.GetServerTimeInSeconds()+respawn;
        RequestSerialization();
        SyncState();
    }

    private bool Receive()
    {
        if (life!=inventory.lifeNumber) return false;
        int before=0;
        string notice="";
        if (kind=="weapon" || kind=="unlimited")
        {
            if (!inventory.CollectWeapon(weaponIndex,slot,amount)) return false;
            notice=itemName;
        }
        else if (kind=="health")
        {
            before=inventory.vitals.health;
            if (!inventory.vitals.Heal(amount,cap)) return false;
            notice="+"+(inventory.vitals.health-before)+" Health";
        }
        else if (kind=="armor")
        {
            before=inventory.vitals.armor;
            if (!inventory.vitals.EquipArmor(amount,percent)) return false;
            notice="+"+(inventory.vitals.armor-before)+" Armor";
        }
        else if (kind=="ammo")
        {
            if (!inventory.ammo.HasRoom(slot)) return false;
            before=inventory.ammo.rounds[slot];
            if (!inventory.ammo.AddRounds(slot,amount)) return false;
            inventory.lastAmmo=slot;
            notice="+"+(inventory.ammo.rounds[slot]-before)+" "+inventory.ammo.pools[slot]+" ammo";
        }
        else if (kind=="amp")
        {
            if (!inventory.powers.Amplify(amount,duration)) return false;
            notice="Damage x"+amount;
        }
        else if (kind=="boots")
        {
            if (!inventory.powers.Boots(amount)) return false;
            notice=amount+" boosted jumps";
        }
        else if (kind=="stealth")
        {
            if (!inventory.powers.Stealth(duration)) return false;
            notice="Stealth timer active";
        }
        else return false;
        inventory.Cue(kind=="ammo" ? 7 : kind=="health" ? 8 : kind=="armor" ? 9 : (kind=="weapon" || kind=="unlimited") ? 6 : 10);
        inventory.Notify(notice);
        return true;
    }

    [NetworkCallable]
    public void DeclineItem(int ticket,int version)
    {
        var sender=NetworkCalling.CallingPlayer;
        if (!Networking.IsOwner(gameObject) || !Utilities.IsValid(sender)) return;
        if (winner==sender.playerId && claim==ticket && generation==version) Release();
    }

    private void Release()
    {
        winner=-1;
        claim=0;
        readyAt=0d;
        RequestSerialization();
        Display(false);
    }

    private void SyncState()
    {
        bool cooling=Cooling();
        if (pending!=0 && generation!=requestedGeneration)
        {
            int ticket=pending;
            pending=0;
            var player=Networking.LocalPlayer;
            if (cooling && Utilities.IsValid(player) && winner==player.playerId && ticket==claim &&
                generation==requestedGeneration+1 && !Receive())
            {
                if (Networking.IsOwner(gameObject)) { Release(); return; }
                this.SendCustomNetworkEvent(NetworkEventTarget.Owner,nameof(DeclineItem),ticket,generation);
            }
        }
        Display(cooling);
    }

    private void Display(bool hide)
    {
        if (hidden!=hide)
        {
            hidden=hide;
            triggerZone.enabled=!hide;
            for (int i=0;i<visuals.Length;i++)
                if (Utilities.IsValid(visuals[i])) visuals[i].enabled=!hide;
            if (!hide) retryAt=0;
        }
        if (hide && !scheduled)
        {
            scheduled=true;
            float wait=(float)(readyAt-Networking.GetServerTimeInSeconds());
            SendCustomEventDelayedSeconds(nameof(_Wake),Mathf.Clamp(wait+.05f,.1f,5f));
        }
    }

    public void _Wake()
    {
        scheduled=false;
        Display(Cooling());
    }

    public override void OnDeserialization() { SyncState(); }
    public override void OnOwnershipTransferred(VRCPlayerApi player) { SyncState(); }
}
#endif

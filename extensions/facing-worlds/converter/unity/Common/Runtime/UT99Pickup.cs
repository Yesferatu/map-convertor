#if UDON || COMPILER_UDONSHARP
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using VRC.SDK3.Components;
using VRC.SDK3.UdonNetworkCalling;

[UdonBehaviourSyncMode(BehaviourSyncMode.Continuous)]
public class UT99Pickup : UdonSharpBehaviour
{
    public UT99Player inventory;
    public VRC_Pickup grab;
    public VRCObjectSync motion;
    public Collider hitbox;
    public Renderer[] visuals;
    public string itemName;
    public string displayName;
    public string kind;
    public int slot;
    public int amount;
    public int cap;
    public int percent;
    public float duration;
    public float respawn;
    public float returnAfterDrop = 20f;

    [UdonSynced] private double readyAt;
    [UdonSynced] private double returnAt;
    private bool hidden;
    private bool held;
    private bool wakeScheduled;
    private float nextTest;
    public bool localStarter;
    public int weaponGroup;
    public GameObject projectileVisual, muzzleVisual, impactVisual;
    public AudioSource primaryAudio, alternateAudio;
    public Transform muzzle;
    private float flashUntil, impactUntil;
    public Vector3 desktopMuzzle,vrMuzzle;
    public Vector3 handOffset;
    public Vector3 handAngles;
    public void SetEquipped(bool value) {
        if(!value) loaded=0;
        bool vr=Utilities.IsValid(vrGrip) && Utilities.IsValid(Networking.LocalPlayer) && Networking.LocalPlayer.IsUserInVR();
        if(Utilities.IsValid(weaponModel)) weaponModel.gameObject.SetActive(value && !vr);
        if(Utilities.IsValid(vrGrip)) { vrGrip.gameObject.SetActive(value && vr); muzzle.localPosition=vr?vrMuzzle:desktopMuzzle; }
    }

    public Vector3 desktopOffset=new Vector3(.24f,-.23f,.48f);
    public Vector3 desktopAngles;
    public Vector3 vrOffset=new Vector3(0,-.04f,.12f);
    public Vector3 vrAngles;
    public Transform weaponModel;
    public Transform vrGrip;
    private Vector3 originalModelPosition;
    private bool desktopAdjusted;
    private Quaternion originalModelRotation;
    public int shotDamage=25;
    public float fireInterval=.3f;
    public float shotRange=80f;
    public float projectileSpeed;
    public LineRenderer shotLine;
    public bool launcher;
    public GameObject[] rockets, grenades, bursts;
    private bool[] airborne=new bool[12];
    private bool[] lobbed=new bool[12];
    private float[] expires=new float[12];
    private float[] burstEnds=new float[12];
    private Vector3[] velocities=new Vector3[12];
    private int loaded;
    private bool secondary, tight;
    private float loadAt;
    public void LauncherInput(bool primary,bool alternate)
    {
        if(!launcher || !Utilities.IsValid(Networking.LocalPlayer)) return;
        if(loaded==0) {
            if(Time.time<nextTest || (!primary && !alternate)) return;
            if(inventory.ammo.rounds[slot]<=0) { inventory.Notify("Empty"); nextTest=Time.time+.35f; return; }
            secondary=!primary;
            tight=false;
            loadAt=Time.time;
        }
        if(!secondary && alternate) tight=true;
        bool heldButton=secondary?alternate:primary;
        int available=inventory.ammo.rounds[slot];
        if(heldButton && Time.time>=loadAt && loaded<6 && loaded<available) {
            loaded++;
            loadAt=Time.time+.48f;
            if(loaded>1) inventory.Notify((secondary?"Grenades  ":"Rockets  ")+loaded);
        }
        if(loaded==0 || (heldButton && loaded<6 && loaded<available)) return;
        var local=Networking.LocalPlayer;
        bool vr=local.IsUserInVR();
        var pose=local.GetTrackingData(vr?VRCPlayerApi.TrackingDataType.RightHand:VRCPlayerApi.TrackingDataType.Head);
        Vector3 forward=pose.rotation*Vector3.forward;
        Vector3 origin=ShotOrigin(pose.position,pose.rotation,vr);
        Vector3 aim=AimPoint(pose.position,forward);
        Vector3 direction=(aim-origin).normalized;
        Vector3 right=pose.rotation*Vector3.right;
        int count=loaded;
        loaded=0;
        int launched=0;
        for(int i=0;i<rockets.Length && launched<count;i++) {
            if(airborne[i]) continue;
            if(!inventory.ammo.SpendRound(slot)) break;
            float spread=(launched-(count-1)*.5f)*(tight ? .006f : .045f);
            var visual=secondary?grenades[i]:rockets[i];
            Vector3 velocity=(direction+right*spread).normalized*projectileSpeed;
            if(secondary) velocity=velocity*.72f+Vector3.up*3.1f;
            velocities[i]=velocity;
            airborne[i]=true;
            lobbed[i]=secondary;
            expires[i]=Time.time+(secondary?2.4f:shotRange/projectileSpeed);
            visual.transform.SetPositionAndRotation(origin,Quaternion.LookRotation(velocity));
            visual.SetActive(true);
            launched++;
        }
        nextTest=Time.time+fireInterval;
        if(launched==0) { inventory.Notify("Launcher busy"); return; }
        var audio=secondary?alternateAudio:primaryAudio;
        if(Utilities.IsValid(audio)) audio.Play();
        muzzleVisual.SetActive(true);
        flashUntil=Time.time+.06f;
    }
    private void AdvanceLauncher()
    {
        for(int i=0;i<rockets.Length;i++) {
            if(burstEnds[i]>0) {
                float life=(burstEnds[i]-Time.time)/.30f;
                if(life<=0) { bursts[i].SetActive(false); burstEnds[i]=0; }
                else bursts[i].transform.localScale=Vector3.one*(.24f+1.05f*Mathf.Sin(life*Mathf.PI));
            }
            if(!airborne[i]) continue;
            var visual=lobbed[i]?grenades[i]:rockets[i];
            var start=visual.transform.position;
            Vector3 velocity=velocities[i];
            if(lobbed[i]) velocity+=Vector3.down*(Time.deltaTime*13f);
            float step=velocity.magnitude*Time.deltaTime;
            Vector3 dir=velocity.normalized;
            Vector3 end=start+dir*step;
            bool done=Time.time>=expires[i];
            if(!done && step>0) {
                Vector3 hitPoint;
                if(Trace(start,dir,step,out hitPoint)) {
                    end=hitPoint;
                    if(lobbed[i] && traceWall) {
                        velocity=Vector3.Reflect(velocity,traceNormal)*.62f;
                        end+=traceNormal*.025f;
                    } else done=true;
                }
            }
            if(done) {
                airborne[i]=false;
                visual.SetActive(false);
                bursts[i].transform.position=end;
                bursts[i].SetActive(true);
                bursts[i].transform.localScale=Vector3.one*.24f;
                burstEnds[i]=Time.time+.30f;
                Blast(end-dir*.06f);
            } else {
                velocities[i]=velocity;
                visual.transform.position=end;
                if(velocity.sqrMagnitude>.0001f) visual.transform.rotation=Quaternion.LookRotation(velocity);
            }
        }
    }
    private int BlastDamage(Vector3 start,Vector3 center)
    {
        float distance=Vector3.Distance(start,center);
        if(distance>4.5f || Physics.Raycast(start,(center-start).normalized,distance,1,QueryTriggerInteraction.Ignore)) return 0;
        return Mathf.RoundToInt(shotDamage*inventory.powers.DamageFactor()*Mathf.Clamp01((4.5f-distance)/3.9f));
    }
    private void Blast(Vector3 point)
    {
        var bot=inventory.testBot;
        if(Utilities.IsValid(bot) && bot.Alive() && (!Utilities.IsValid(inventory.match) || inventory.match.Team(Networking.LocalPlayer.playerId)==0)) {
            int damage=BlastDamage(point,bot.aim.position);
            if(damage>0) bot.Hit(damage);
        }
        VRCPlayerApi.GetPlayers(targets);
        for(int i=0;i<targets.Length;i++) {
            var p=targets[i];
            if(!Utilities.IsValid(p) || p.isLocal) continue;
            var center=(p.GetPosition()+p.GetTrackingData(VRCPlayerApi.TrackingDataType.Head).position)*.5f;
            int damage=BlastDamage(point,center);
            if(damage>0) inventory.SendCustomNetworkEvent(VRC.Udon.Common.Interfaces.NetworkEventTarget.All,nameof(UT99Player.ReceiveHit),p.playerId,damage);
        }
    }
    private bool traceWall;
    private Vector3 traceNormal;
    private Vector3 ShotOrigin(Vector3 position,Quaternion rotation,bool vr)
    {
        Vector3 offset=(vr?vrOffset:desktopOffset)+Quaternion.Euler(vr?vrAngles:desktopAngles)*(vr?vrMuzzle:desktopMuzzle);
        Vector3 delta=rotation*offset;
        RaycastHit wall;
        if(Physics.Raycast(position,delta.normalized,out wall,delta.magnitude,1,QueryTriggerInteraction.Ignore))
            return position;
        return position+delta;
    }
    private Vector3 AimPoint(Vector3 position,Vector3 forward)
    {
        RaycastHit wall;
        if(Physics.Raycast(position,forward,out wall,shotRange,1,QueryTriggerInteraction.Ignore))
            return wall.point;
        return position+forward*shotRange;
    }
    public float altSpeed;
    public int altDamage;
    public GameObject altVisual;
    private GameObject inFlight;
    private float flightSpeed;
    private int flightDamage;
    private bool flying;
    private bool beacon;
    private Vector3 shotPosition, shotDirection;
    private float remainingDistance, lineUntil;
    private VRCPlayerApi[] targets=new VRCPlayerApi[100];
    public override void PostLateUpdate()
    {
        if (localStarter && inventory.equipped==this && Utilities.IsValid(Networking.LocalPlayer))
        {
            var p=Networking.LocalPlayer;
            bool vr=p.IsUserInVR();
            var pose=p.GetTrackingData(vr ? VRCPlayerApi.TrackingDataType.RightHand : VRCPlayerApi.TrackingDataType.Head);
            transform.SetPositionAndRotation(pose.position+pose.rotation*(vr?vrOffset:desktopOffset),pose.rotation*Quaternion.Euler(vr?vrAngles:desktopAngles));

        }
    }
    private void Update()
    {
        if (!localStarter && held && Utilities.IsValid(weaponModel) && Utilities.IsValid(Networking.LocalPlayer) && !Networking.LocalPlayer.IsUserInVR())
        {
            if (!desktopAdjusted) { originalModelPosition=weaponModel.localPosition; originalModelRotation=weaponModel.localRotation; desktopAdjusted=true; }
            var head=Networking.LocalPlayer.GetTrackingData(VRCPlayerApi.TrackingDataType.Head);
            weaponModel.SetPositionAndRotation(head.position+head.rotation*desktopOffset,head.rotation*Quaternion.Euler(desktopAngles));
        }
        if (Utilities.IsValid(muzzleVisual) && Time.time>flashUntil) muzzleVisual.SetActive(false);
        if (!launcher && Utilities.IsValid(impactVisual) && Time.time>impactUntil) impactVisual.SetActive(false);
        if(launcher) AdvanceLauncher();
        if (flying && (localStarter || Networking.IsOwner(gameObject)))
        {
            float step=Mathf.Min(remainingDistance,flightSpeed*Time.deltaTime);
            Vector3 end=shotPosition+shotDirection*step;
            if (Trace(shotPosition,shotDirection,step,out end)) { flying=false; beacon=itemName=="Translocator"; }
            remainingDistance-=step;
            if (remainingDistance<=0) { flying=false; beacon=itemName=="Translocator"; }
            shotPosition=end;
            if(Utilities.IsValid(inFlight)) { inFlight.transform.position=end; inFlight.SetActive(flying || beacon); }
            if(!flying && !beacon) Impact(end);
        }
        if (Utilities.IsValid(shotLine) && Time.time>lineUntil && !flying) shotLine.enabled=false;
    }
    private void Impact(Vector3 point) { if(Utilities.IsValid(impactVisual)) { impactVisual.transform.position=point; impactVisual.SetActive(true); impactUntil=Time.time+.18f; } }
    private void DrawShot(Vector3 start,Vector3 end)
    {
        if (!Utilities.IsValid(shotLine)) return;
        shotLine.enabled=true; shotLine.SetPosition(0,start); shotLine.SetPosition(1,end); lineUntil=Time.time+.12f;
    }
    private bool Trace(Vector3 start,Vector3 direction,float distance,out Vector3 end)
    {
        RaycastHit hit;
        bool wall=Physics.Raycast(start,direction,out hit,distance,1,QueryTriggerInteraction.Ignore);
        traceWall=wall; traceNormal=hit.normal;
        float closest=wall?hit.distance:distance;
        int victim=-1;
        VRCPlayerApi.GetPlayers(targets);
        for(int i=0;i<targets.Length;i++)
        {
            var p=targets[i];
            if (!Utilities.IsValid(p) || p.isLocal) continue;
            Vector3 center=(p.GetPosition()+p.GetTrackingData(VRCPlayerApi.TrackingDataType.Head).position)*.5f;
            float along=Vector3.Dot(center-start,direction);
            if (along<=0 || along>=closest || Vector3.Distance(center,start+direction*along)>.48f) continue;
            closest=along; victim=p.playerId; traceWall=false;
        }
        var bot=inventory.testBot;
        if ((!Utilities.IsValid(inventory.match) || inventory.match.Team(Networking.LocalPlayer.playerId)==0) && Utilities.IsValid(bot) && bot.Alive() && itemName!="Translocator")
        {
            Vector3 center=bot.aim.position;
            float along=Vector3.Dot(center-start,direction);
            if (along>0 && along<closest && Vector3.Distance(center,start+direction*along)<.55f)
            {
                end=start+direction*along;
                traceWall=false;
                if(!launcher) bot.Hit(flightDamage*inventory.powers.DamageFactor());
                return true;
            }
        }
        end=start+direction*closest;
        if (!launcher && victim>=0 && itemName!="Translocator") inventory.SendCustomNetworkEvent(VRC.Udon.Common.Interfaces.NetworkEventTarget.All,nameof(UT99Player.ReceiveHit),victim,flightDamage*inventory.powers.DamageFactor());
        return wall || victim>=0;
    }
    public void Fire(bool alternate)
    {
        var p=Networking.LocalPlayer;
        if (!Utilities.IsValid(p) || Time.time<nextTest || flying) return;
        if(launcher) { LauncherInput(!alternate,alternate); LauncherInput(false,false); return; }
        if (itemName=="Translocator" && alternate)
        {
            if (!beacon) return;
            RaycastHit floor;
            if (Physics.Raycast(shotPosition+Vector3.up*.5f,Vector3.down,out floor,2f,1,QueryTriggerInteraction.Ignore)) p.TeleportTo(floor.point+Vector3.up*.08f,p.GetRotation());
            beacon=false; if(Utilities.IsValid(projectileVisual)) projectileVisual.SetActive(false); nextTest=Time.time+fireInterval; return;
        }
        if (kind=="weapon" && !inventory.ammo.SpendRound(slot)) { inventory.Notify("Empty"); return; }
        nextTest=Time.time+fireInterval;
        var audio=alternate?alternateAudio:primaryAudio;
        if(Utilities.IsValid(audio)) audio.Play();
        var pose=p.GetTrackingData(p.IsUserInVR()?VRCPlayerApi.TrackingDataType.RightHand:VRCPlayerApi.TrackingDataType.Head);
        bool useAlt=alternate && altSpeed>0;
        flightSpeed=useAlt?altSpeed:projectileSpeed;
        flightDamage=useAlt?altDamage:shotDamage;
        inFlight=useAlt && Utilities.IsValid(altVisual)?altVisual:projectileVisual;
        shotDirection=pose.rotation*Vector3.forward;
        shotPosition=pose.position+shotDirection*.25f;
        if(Utilities.IsValid(muzzleVisual)) { muzzleVisual.SetActive(true); flashUntil=Time.time+.06f; }

        if (flightSpeed>0) {
            flying=true; beacon=false; remainingDistance=shotRange;
            var target=AimPoint(pose.position,shotDirection);
            shotPosition=ShotOrigin(pose.position,pose.rotation,p.IsUserInVR());
            shotDirection=(target-shotPosition).normalized;
            if(Utilities.IsValid(inFlight)) {
                inFlight.transform.SetPositionAndRotation(shotPosition,Quaternion.LookRotation(shotDirection));
                inFlight.SetActive(true);
            }
        }
        else {
            Vector3 end;
            bool struck=Trace(shotPosition,shotDirection,shotRange,out end);
            if(weaponGroup!=1) DrawShot(Utilities.IsValid(muzzle)?muzzle.position:shotPosition,end);
            if(struck) Impact(end);
        }
    }

    private bool Cooling()
    {
        return readyAt!=0d && readyAt>Networking.GetServerTimeInSeconds();
    }

    private bool Weapon()
    {
        return kind=="weapon" || kind=="unlimited";
    }

    public override void OnPickup()
    {
        held=true;
        nextTest=Time.time;
        SendCustomEventDelayedFrames(nameof(ConfirmGrab),2);
    }

    public void ConfirmGrab()
    {
        if (!held || !grab.IsHeld) return;
        if (!Networking.IsOwner(gameObject))
        {
            inventory.Notify("Waiting for ownership. Grab again.");
            return;
        }
        returnAt=0;
        if (!Weapon())
        {
            if (Cooling()) { grab.Drop(); Refresh(); return; }
            inventory.Notify(itemName+"   Press Use");
            return;
        }
        if (Utilities.IsValid(inventory.equipped) && inventory.equipped.localStarter) inventory.equipped.gameObject.SetActive(false);
        inventory.equipped=this;
        if (kind=="weapon") inventory.lastAmmo=slot;
        if (kind=="unlimited") { inventory.Notify(itemName+"   Unlimited"); return; }
        if (!Cooling() && inventory.ammo.AddRounds(slot,amount))
            readyAt=Networking.GetServerTimeInSeconds()+respawn;
        inventory.Notify(itemName+"   "+inventory.ammo.Readout(slot));
    }

    public override void OnPickupUseDown()
    {
        if (!held || !grab.IsHeld || !Networking.IsOwner(gameObject)) return;
        if (Weapon())
        {
            Fire(false);
            return;
        }
        if (Cooling()) return;
        bool accepted=false;
        string detail=itemName;
        if (kind=="health") accepted=inventory.vitals.Heal(amount,cap);
        else if (kind=="armor") accepted=inventory.vitals.EquipArmor(amount,percent);
        else if (kind=="ammo")
        {
            accepted=inventory.ammo.AddRounds(slot,amount);
            detail=inventory.ammo.Readout(slot);
        }
        else if (kind=="amp") accepted=inventory.powers.Amplify(amount,duration);
        else if (kind=="boots") accepted=inventory.powers.Boots(amount);
        else
        {
            Debug.LogError("[UT99 Pickup] Invalid kind on "+itemName);
            return;
        }
        if (!accepted) { inventory.Notify("No benefit   "+detail); return; }
        readyAt=Networking.GetServerTimeInSeconds()+respawn;
        returnAt=0;
        held=false;
        grab.Drop();
        inventory.Notify("Used "+detail);
        Refresh();
        SendCustomEventDelayedFrames(nameof(Park),2);
    }

    public void Park()
    {
        if (Weapon() || !Cooling() || !Networking.IsOwner(gameObject) || grab.IsHeld) return;
        motion.Respawn();
        motion.SetKinematic(true);
    }

    public override void OnDrop()
    {
        held=false;
        if (desktopAdjusted && Utilities.IsValid(weaponModel)) { weaponModel.localPosition=originalModelPosition; weaponModel.localRotation=originalModelRotation; desktopAdjusted=false; }
        if (inventory.equipped==this) { inventory.equipped=null; inventory.SelectStarter(0); }
        if (!Networking.IsOwner(gameObject) || (!Weapon() && Cooling()) || returnAfterDrop<=0) return;
        returnAt=Networking.GetServerTimeInSeconds()+returnAfterDrop;
        Refresh();
    }

    public override void OnDeserialization()
    {
        if (!localStarter) Refresh();
    }

    public override void OnOwnershipTransferred(VRCPlayerApi player)
    {
        if (!localStarter) Refresh();
    }

    public void Wake()
    {
        wakeScheduled=false;
        Refresh();
    }

    private void Refresh()
    {
        bool owner=Networking.IsOwner(gameObject);
        bool hide=!Weapon() && Cooling();
        if (hidden!=hide)
        {
            hidden=hide;
            grab.pickupable=!hide;
            hitbox.enabled=!hide;
            for (int i=0;i<visuals.Length;i++) visuals[i].enabled=!hide;
        }
        double now=Networking.GetServerTimeInSeconds();
        if (owner && !grab.IsHeld)
        {
            if (!Weapon() && readyAt!=0d && !hide)
            {
                readyAt=0;
                motion.Respawn();
                motion.SetKinematic(false);
                motion.SetGravity(true);
            }
            else if (returnAt!=0d && now>=returnAt && !hide)
            {
                returnAt=0;
                motion.Respawn();
            }
        }
        if (!wakeScheduled && (hide || (owner && returnAt!=0d && !grab.IsHeld)))
        {
            wakeScheduled=true;
            float wait=(float)((hide ? readyAt : returnAt)-now);
            SendCustomEventDelayedSeconds(nameof(Wake),Mathf.Clamp(wait+.05f,.15f,2f));
        }
    }
}
#endif

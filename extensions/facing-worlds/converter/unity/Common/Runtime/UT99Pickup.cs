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
    public Vector3 viewShift;
    public Vector3[] barrelFrames;
    public void SetEquipped(bool value) {
        sideFire=false;
        if(!value && Utilities.IsValid(muzzleVisual)) muzzleVisual.SetActive(false);
        loaded=0;
        charging=false; wasAlt=false; wasPrimary=false; guided=false;
        if(Utilities.IsValid(optic)) { optic.enabled=false; lens.SetActive(false); }
        if(value) Animate(0,.32f);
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
            if(inventory.ammo.rounds[slot]<=0) { inventory.Cue(12); inventory.Notify("Empty"); nextTest=Time.time+.35f; return; }
            secondary=!primary;
            tight=false;
            loadAt=Time.time;
        }
        if(!secondary && alternate) tight=true;
        bool heldButton=secondary?alternate:primary;
        int available=inventory.ammo.rounds[slot];
        if(heldButton && Time.time>=loadAt && loaded<6 && loaded<available) {
            loaded++; Animate(3,.36f); inventory.Cue(24);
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
        Sound(secondary);
        Animate(1,.46f);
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
                explosivePower=shotDamage; blastRadius=4.5f;
                Blast(end-dir*.06f);
            } else {
                velocities[i]=velocity;
                visual.transform.position=end;
                if(velocity.sqrMagnitude>.0001f) visual.transform.rotation=Quaternion.LookRotation(velocity);
            }
        }
    }
    private int explosivePower;
    private float blastRadius;
    private int BlastDamage(Vector3 start,Vector3 center)
    {
        float distance=Vector3.Distance(start,center);
        if(distance>blastRadius || Physics.Raycast(start,(center-start).normalized,distance,1,QueryTriggerInteraction.Ignore)) return 0;
        return Mathf.RoundToInt(explosivePower*inventory.powers.DamageFactor()*Mathf.Clamp01((blastRadius-distance)/(blastRadius*.87f)));
    }
    private void Blast(Vector3 point)
    {
        inventory.Cue(14);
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
    public Material[] motionSkins;
    public int[] clipStarts, clipLengths;
    public int restFrame;
    public Camera optic;
    public GameObject lens;
    public GameObject[] volley;
    private int clipIndex;
    private float clipTime, clipDuration, recoilAt=-1f;
    private bool animating, charging, wasAlt, wasPrimary, guided, explosive;
    private float chargeAt, lineUntil, nextImpact;
    private int chargeUnits, flightDamage;
    private bool beacon;
    private Vector3 shotPosition;
    private int[] power=new int[12];
    private int[] rebounds=new int[12];
    private Vector3[] positions=new Vector3[12];
    private bool[] altShot=new bool[12];
    private bool[] shell=new bool[12];
    private int activeShots;
    public Transform[] casings, marks, dust, sparks;
    private Vector3[] brassSpeed=new Vector3[20];
    private Vector3[] brassSpin=new Vector3[20];
    private int[] bounceCount=new int[20];
    private float[] brassUntil=new float[20];
    private float[] hitUntil=new float[12];
    private int brassIndex, markIndex;
    private float effectsUntil, nextClink;
    private bool sideFire;
    private void Eject(Vector3 position,Quaternion rotation,bool vr)
    {
        if(casings==null || casings.Length!=20) return;
        int i=brassIndex;
        brassIndex=(i+1)%20;
        var casing=casings[i];
        var port=vr ? vrOffset+Quaternion.Euler(vrAngles)*(vrMuzzle+new Vector3(.018f,.008f,-.085f))
                    : desktopOffset+viewShift+Quaternion.Euler(desktopAngles)*new Vector3(.018f,.041f,-.035f);
        var offset=rotation*port;
        RaycastHit wall;
        if(Physics.Raycast(position,offset.normalized,out wall,offset.magnitude,1,QueryTriggerInteraction.Ignore))
            offset=offset.normalized*Mathf.Max(0f,wall.distance-.035f);
        casing.SetPositionAndRotation(position+offset,rotation*Quaternion.Euler(10f,76f,24f));
        casing.gameObject.SetActive(true);
        brassSpeed[i]=rotation*new Vector3(Random.Range(.55f,1.05f),Random.Range(3.55f,4.55f),Random.Range(1.4f,2.4f));
        brassSpin[i]=new Vector3(Random.Range(420f,940f),Random.Range(-680f,680f),Random.Range(390f,790f));
        bounceCount[i]=0;
        brassUntil[i]=Time.time+3f;
        effectsUntil=brassUntil[i];
    }
    private void WallStrike(Vector3 point,Vector3 normal)
    {
        if(marks==null || marks.Length!=12) return;
        int i=markIndex;
        markIndex=(i+1)%12;
        var rotation=Quaternion.LookRotation(normal)*Quaternion.Euler(0,0,Random.Range(0f,360f));
        marks[i].SetPositionAndRotation(point+normal*.004f,rotation);
        sparks[i].SetPositionAndRotation(point+normal*.017f,rotation);
        dust[i].SetPositionAndRotation(point+normal*.032f,rotation);
        dust[i].localScale=Vector3.one*.045f;
        sparks[i].localScale=Vector3.one*.16f;
        marks[i].gameObject.SetActive(true);
        sparks[i].gameObject.SetActive(true);
        dust[i].gameObject.SetActive(true);
        hitUntil[i]=Time.time+2f;
        effectsUntil=Mathf.Max(effectsUntil,hitUntil[i]);
        int soundIndex=Random.Range(0,10);
        inventory.Cue(soundIndex==0 ? 29 : soundIndex<6 ? 15 : 28);
    }
    private void AdvanceBrass()
    {
        float dt=Mathf.Min(Time.deltaTime,.06f);
        float remaining=0;
        for(int i=0;i<20;i++) {
            if(brassUntil[i]<=0) continue;
            var casing=casings[i];
            if(Time.time>=brassUntil[i]) {
                casing.gameObject.SetActive(false);
                brassUntil[i]=0;
                continue;
            }
            remaining=Mathf.Max(remaining,brassUntil[i]);
            if(bounceCount[i]>=3) continue;
            var v=brassSpeed[i]+Vector3.down*(9.81f*dt);
            var delta=v*dt;
            RaycastHit hit;
            if(Physics.Raycast(casing.position,delta.normalized,out hit,delta.magnitude+.009f,1,QueryTriggerInteraction.Ignore)) {
                casing.position=hit.point+hit.normal*.011f;
                float speed=-Vector3.Dot(v,hit.normal);
                if(speed>.95f && Time.time>=nextClink) {
                    inventory.Cue(27);
                    nextClink=Time.time+.075f;
                }
                bounceCount[i]++;
                v=Vector3.Reflect(v,hit.normal)*.42f;
                brassSpin[i]*=.52f;
                if(hit.normal.y>.55f && (speed<1.25f || bounceCount[i]>=3)) {
                    bounceCount[i]=3;
                    casing.rotation=Quaternion.FromToRotation(Vector3.up,hit.normal)*Quaternion.Euler(0,Random.Range(0f,360f),0);
                } else if(bounceCount[i]>=3) bounceCount[i]=2;
            } else casing.position+=delta;
            brassSpeed[i]=v;
            if(bounceCount[i]<3) casing.Rotate(brassSpin[i]*dt);
        }
        for(int i=0;i<12;i++) {
            if(hitUntil[i]<=0) continue;
            float age=2f-(hitUntil[i]-Time.time);
            if(age>=2f) {
                marks[i].gameObject.SetActive(false);
                sparks[i].gameObject.SetActive(false);
                dust[i].gameObject.SetActive(false);
                hitUntil[i]=0;
                continue;
            }
            remaining=Mathf.Max(remaining,hitUntil[i]);
            if(age<.09f) sparks[i].localScale=Vector3.one*(.16f+age*1.4f);
            else if(sparks[i].gameObject.activeSelf) sparks[i].gameObject.SetActive(false);
            if(age<.34f) {
                dust[i].position+=(Vector3.up+marks[i].forward)*(.26f*dt);
                dust[i].localScale=Vector3.one*(.045f+.13f*Mathf.Sin(age*9.24f));
            } else if(dust[i].gameObject.activeSelf) dust[i].gameObject.SetActive(false);
        }
        effectsUntil=remaining;
    }
    private void ClearBrass()
    {
        if(effectsUntil<=0) return;
        for(int i=0;i<20;i++) {
            brassUntil[i]=0;
            casings[i].gameObject.SetActive(false);
        }
        for(int i=0;i<12;i++) {
            hitUntil[i]=0;
            marks[i].gameObject.SetActive(false);
            dust[i].gameObject.SetActive(false);
            sparks[i].gameObject.SetActive(false);
        }
        effectsUntil=0;
    }
    private void Animate(int index,float durationSeconds)
    {
        clipIndex=index;
        clipTime=Time.time;
        clipDuration=Mathf.Max(.04f,durationSeconds);
        animating=true;
        if(index==1 || index==2) recoilAt=Time.time;
    }
    private void SampleMotion()
    {
        if(!animating || motionSkins==null || clipStarts==null || clipStarts.Length<4) return;
        float t=Mathf.Clamp01((Time.time-clipTime)/clipDuration);
        float frame=clipStarts[clipIndex]+t*(clipLengths[clipIndex]-1);
        if(weaponGroup==2 && clipIndex==2 && clipLengths.Length>=6) {
            if(sideFire && t<.24f) frame=clipStarts[4]+(t/.24f)*(clipLengths[4]-1);
            else if(sideFire) frame=clipStarts[2]+((t-.24f)/.76f)*(clipLengths[2]-1);
            if(t>=1f && !wasAlt) {
                Animate(5,.14f);
                frame=clipStarts[5];
            }
        } else if(t>=1 && !(charging && clipIndex==3)) { animating=false; frame=restFrame; }
        if(weaponGroup==2 && barrelFrames!=null && barrelFrames.Length>0) {
            int first=Mathf.Clamp((int)frame,0,barrelFrames.Length-1);
            int second=Mathf.Min(first+1,barrelFrames.Length-1);
            muzzle.localPosition=Vector3.Lerp(barrelFrames[first],barrelFrames[second],frame-first);
        }
        for(int i=0;i<motionSkins.Length;i++) if(Utilities.IsValid(motionSkins[i])) motionSkins[i].SetFloat("_Cursor",frame);
    }
    private void Sound(bool alternate)
    {
        var source=alternate?alternateAudio:primaryAudio;
        if(!Utilities.IsValid(source) || !Utilities.IsValid(source.clip)) source=primaryAudio;
        if(Utilities.IsValid(source) && Utilities.IsValid(source.clip)) source.PlayOneShot(source.clip,.71f);
        else inventory.Cue(weaponGroup==2 ? 19 : weaponGroup==7 ? 20 : weaponGroup==6 ? 25 : (weaponGroup==9 || weaponGroup==11) ? 22 : 21);
    }
    private void Start()
    {
        if(!localStarter) return;
        if(Utilities.IsValid(impactVisual)) impactVisual.transform.SetParent(null,true);
        if(Utilities.IsValid(altVisual)) altVisual.transform.SetParent(null,true);
        if(launcher) for(int i=0;i<rockets.Length;i++) {
            rockets[i].transform.SetParent(null,true);
            grenades[i].transform.SetParent(null,true);
            bursts[i].transform.SetParent(null,true);
        }
    }
    public void ResetShots()
    {
        ClearBrass();
        beacon=false; guided=false; activeShots=0; nextTest=0; recoilAt=-1;
        for(int i=0;i<12;i++) {
            airborne[i]=false;
            if(launcher) {
                rockets[i].SetActive(false); grenades[i].SetActive(false);
                bursts[i].SetActive(false); burstEnds[i]=0;
            } else if(volley!=null && i<volley.Length) volley[i].SetActive(false);
        }
        if(Utilities.IsValid(altVisual)) altVisual.SetActive(false);
        if(Utilities.IsValid(shotLine)) shotLine.enabled=false;
    }
    private VRCPlayerApi[] targets=new VRCPlayerApi[100];
    public override void PostLateUpdate()
    {
        if (localStarter && inventory.equipped==this && Utilities.IsValid(Networking.LocalPlayer))
        {
            var p=Networking.LocalPlayer;
            bool vr=p.IsUserInVR();
            var pose=p.GetTrackingData(vr ? VRCPlayerApi.TrackingDataType.RightHand : VRCPlayerApi.TrackingDataType.Head);
            float kick=Mathf.Clamp01(1f-(Time.time-recoilAt)/.16f);
            Vector3 offset=vr?vrOffset:desktopOffset;
            Vector3 angles=vr?vrAngles:desktopAngles;
            if(!vr) {
                SampleMotion();
                if(weaponGroup==2) {
                    offset+=viewShift;
                    float snap=kick*kick;
                    offset.y+=.006f*snap;
                    offset.z-=.011f*snap;
                    angles.x-=snap*(clipIndex==2?1.3f:2.8f);
                }
                float pace=Mathf.Clamp01(p.GetVelocity().magnitude*.24f);
                offset+=new Vector3(Mathf.Sin(Time.time*9f)*.006f,Mathf.Sin(Time.time*18f)*.004f,0)*pace;
                if(Utilities.IsValid(optic) && optic.enabled) {
                    optic.transform.SetPositionAndRotation(pose.position,pose.rotation);
                    lens.transform.SetPositionAndRotation(pose.position+pose.rotation*Vector3.forward*.42f,pose.rotation);
                }
            }
            offset.z-=kick*kick*(vr ? .008f : .018f);
            angles.x-=kick*(vr ? 1f : 2.2f);
            transform.SetPositionAndRotation(pose.position+pose.rotation*offset,pose.rotation*Quaternion.Euler(angles));

        }
    }
    private void Update()
    {
        if(effectsUntil>0f) AdvanceBrass();
        if (!localStarter && held && Utilities.IsValid(weaponModel) && Utilities.IsValid(Networking.LocalPlayer) && !Networking.LocalPlayer.IsUserInVR())
        {
            if (!desktopAdjusted) { originalModelPosition=weaponModel.localPosition; originalModelRotation=weaponModel.localRotation; desktopAdjusted=true; }
            var head=Networking.LocalPlayer.GetTrackingData(VRCPlayerApi.TrackingDataType.Head);
            weaponModel.SetPositionAndRotation(head.position+head.rotation*desktopOffset,head.rotation*Quaternion.Euler(desktopAngles));
        }
        if (Utilities.IsValid(muzzleVisual) && Time.time>flashUntil) muzzleVisual.SetActive(false);
        if (!launcher && Utilities.IsValid(impactVisual) && Time.time>impactUntil) impactVisual.SetActive(false);
        if(launcher) AdvanceLauncher();
        if(activeShots>0 && (localStarter || Networking.IsOwner(gameObject))) AdvanceShots();
        if(Utilities.IsValid(shotLine) && Time.time>lineUntil) shotLine.enabled=false;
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
                if(!launcher && !explosive) bot.Hit(flightDamage*inventory.powers.DamageFactor());
                return true;
            }
        }
        end=start+direction*closest;
        if (!launcher && !explosive && victim>=0 && itemName!="Translocator") inventory.SendCustomNetworkEvent(VRC.Udon.Common.Interfaces.NetworkEventTarget.All,nameof(UT99Player.ReceiveHit),victim,flightDamage*inventory.powers.DamageFactor());
        return wall || victim>=0;
    }
    public void WeaponInput(bool primary,bool alternate)
    {
        bool newAlt=alternate && !wasAlt;
        bool newPrimary=primary && !wasPrimary;
        wasAlt=alternate; wasPrimary=primary;
        if(weaponGroup==10) {
            bool zoom=alternate && !Networking.LocalPlayer.IsUserInVR();
            if(Utilities.IsValid(optic) && optic.enabled!=zoom) { optic.enabled=zoom; lens.SetActive(zoom); }
            if(primary) Fire(false);
            return;
        }
        if(weaponGroup==11 && guided && activeShots>0) {
            if(newPrimary || newAlt) {
                for(int i=0;i<12;i++) if(airborne[i]) { Explode(i,positions[i]); break; }
            }
            return;
        }
        if(weaponGroup==3 || weaponGroup==1) {
            bool hold=weaponGroup==3?alternate:primary;
            if(charging) {
                if(hold) return;
                charging=false;
                chargeUnits=Mathf.Clamp(1+(int)((Time.time-chargeAt)/.34f),1,8);
                Fire(weaponGroup==3);
                chargeUnits=0;
                return;
            }
            if(hold && Time.time>=nextTest) {
                if(weaponGroup==3 && inventory.ammo.rounds[slot]<1) { Empty(); return; }
                charging=true;
                chargeAt=Time.time;
                Animate(3,weaponGroup==3 ? 2.38f : 1.1f);
                inventory.Cue(23);
                return;
            }
            if(hold) return;
        }
        if(weaponGroup==0) {
            if(newAlt) Fire(true);
            else if(newPrimary) Fire(false);
            return;
        }
        if(alternate) Fire(true); else if(primary) Fire(false);
    }
    private void Empty()
    {
        inventory.Cue(12);
        inventory.Notify("Empty");
        nextTest=Time.time+.35f;
    }
    private void RemoveFlight(int i)
    {
        if(!airborne[i]) return;
        airborne[i]=false;
        activeShots--;
        volley[i].SetActive(false);
        if(weaponGroup==8 && altShot[i] && Utilities.IsValid(altVisual)) altVisual.SetActive(false);
        if(weaponGroup==11) guided=false;
    }
    private void Explode(int i,Vector3 point)
    {
        RemoveFlight(i);
        explosivePower=power[i];
        blastRadius=weaponGroup==11 ? 12f : weaponGroup==4 ? 4.5f : weaponGroup==8 ? 3.1f : weaponGroup==3 ? 2.8f : 2.35f;
        Blast(point);
        Impact(point);
        if(Utilities.IsValid(impactVisual)) impactVisual.transform.localScale=Vector3.one*Mathf.Min(blastRadius*.43f,3f);
    }
    private void AdvanceShots()
    {
        float dt=Time.deltaTime;
        for(int i=0;i<12;i++) {
            if(!airborne[i]) continue;
            Vector3 v=velocities[i];
            if(weaponGroup==0 || weaponGroup==3 || (weaponGroup==8 && altShot[i])) v.y-=dt*10f;
            if(weaponGroup==11 && guided && Utilities.IsValid(Networking.LocalPlayer)) {
                var p=Networking.LocalPlayer;
                var pose=p.GetTrackingData(p.IsUserInVR()?VRCPlayerApi.TrackingDataType.RightHand:VRCPlayerApi.TrackingDataType.Head);
                v=Vector3.RotateTowards(v,pose.rotation*Vector3.forward*v.magnitude,dt*2.9f,0);
            }
            flightDamage=power[i]; explosive=shell[i];
            var dir=v.normalized;
            Vector3 end;
            bool hit=Trace(positions[i],dir,v.magnitude*dt,out end);
            explosive=false;
            bool expired=Time.time>=expires[i];
            if(hit && !expired && traceWall && rebounds[i]>0) {
                rebounds[i]--;
                v=Vector3.Reflect(v,traceNormal)*.86f;
                end+=traceNormal*.025f;
                hit=false;
            }
            velocities[i]=v;
            positions[i]=end;
            var visual=weaponGroup==8 && altShot[i] && Utilities.IsValid(altVisual) ? altVisual : volley[i];
            visual.transform.SetPositionAndRotation(end,Quaternion.LookRotation(v));
            if(!hit && !expired) continue;
            if(weaponGroup==0) {
                shotPosition=end-dir*.065f;
                beacon=true; airborne[i]=false; activeShots--;
                visual.transform.position=shotPosition;
            } else if(shell[i]) Explode(i,end-dir*.075f);
            else {
                RemoveFlight(i);
                if(hit) {
                    Impact(end);
                    if(Time.time>nextImpact) { nextImpact=Time.time+.12f; inventory.Cue(15); }
                }
            }
        }
    }
    private bool Combo(Vector3 start,Vector3 direction)
    {
        int best=-1;
        float nearest=shotRange;
        for(int i=0;i<12;i++) {
            if(!airborne[i]) continue;
            float t=Vector3.Dot(positions[i]-start,direction);
            if(t<=0 || t>=nearest || Vector3.Distance(start+direction*t,positions[i])>.42f) continue;
            if(Physics.Raycast(start,direction,t,1,QueryTriggerInteraction.Ignore)) continue;
            best=i; nearest=t;
        }
        if(best<0) return false;
        DrawShot(muzzle.position,positions[best]);
        power[best]=165;
        Explode(best,positions[best]);
        return true;
    }
    public void Fire(bool alternate)
    {
        var p=Networking.LocalPlayer;
        if(!Utilities.IsValid(p)) return;
        if(launcher) { LauncherInput(!alternate,alternate); LauncherInput(false,false); return; }
        if(weaponGroup==0 && (alternate || beacon || activeShots>0)) {
            if(!beacon && activeShots==0) return;
            if(alternate) {
                var point=beacon ? shotPosition : positions[0];
                RaycastHit floor;
                if(!Physics.Raycast(point+Vector3.up*.45f,Vector3.down,out floor,2.5f,1,QueryTriggerInteraction.Ignore) ||
                    floor.normal.y<.6f || Physics.CheckCapsule(floor.point+Vector3.up*.31f,floor.point+Vector3.up*1.46f,.26f,1,QueryTriggerInteraction.Ignore)) {
                    inventory.Notify("No clear landing"); return;
                }
                p.TeleportTo(floor.point+Vector3.up*.08f,p.GetRotation());
                inventory.Cue(13);
            }
            beacon=false; RemoveFlight(0); volley[0].SetActive(false); Animate(2,.18f);
            nextTest=Time.time+.25f; return;
        }
        if(Time.time<nextTest) return;
        float interval=fireInterval, speed=projectileSpeed, spread=0;
        int damage=shotDamage, rounds=1, count=1;
        float distance=shotRange;
        bool area=false;
        if(weaponGroup==1) { damage=alternate ? 40 : 35+Mathf.Min(4,chargeUnits)*17; interval=alternate ? .36f : .54f; }
        if(weaponGroup==2 && alternate) { interval=.17f; spread=.062f; }
        if(weaponGroup==3) {
            if(alternate) rounds=Mathf.Max(1,Mathf.Min(chargeUnits,inventory.ammo.rounds[slot]));
            damage=alternate ? 35+rounds*18 : Mathf.Max(25,shotDamage);
            speed=alternate ? 13f : 17f; area=true;
        }
        if(weaponGroup==4 && alternate) { speed=altSpeed; damage=altDamage; area=true; interval=.42f; }
        if(weaponGroup==5) {
            interval=alternate ? .115f : .15f;
            if(alternate) { speed=0; damage=11; distance=21f; }
        }
        if(weaponGroup==6) { area=alternate; damage=alternate ? 45 : 30; interval=alternate ? .52f : .34f; }
        if(weaponGroup==7) { interval=alternate ? .078f : .12f; spread=alternate ? .083f : .018f; }
        if(weaponGroup==8) {
            area=alternate; count=alternate ? 1 : 7; spread=alternate ? 0 : .128f;
            speed=alternate ? 18f : 32f; damage=alternate ? 85 : 14; interval=.78f;
            if(alternate && Utilities.IsValid(altVisual) && altVisual.activeSelf) return;
        }
        if(weaponGroup==11) { area=true; if(activeShots>0) return; }
        if(speed>0 && (volley==null || volley.Length<12 || activeShots+count>12)) return;
        if(kind=="weapon") {
            if(inventory.ammo.rounds[slot]<rounds) { Empty(); return; }
            for(int n=0;n<rounds;n++) inventory.ammo.SpendRound(slot);
        }
        nextTest=Time.time+interval;
        Sound(alternate);
        if(weaponGroup==2) sideFire=alternate && (!animating || clipIndex!=2);
        Animate(alternate?2:1,Mathf.Min(interval,.46f));
        var pose=p.GetTrackingData(p.IsUserInVR()?VRCPlayerApi.TrackingDataType.RightHand:VRCPlayerApi.TrackingDataType.Head);
        var forward=pose.rotation*Vector3.forward;
        var origin=ShotOrigin(pose.position,pose.rotation,p.IsUserInVR());
        if(Utilities.IsValid(muzzleVisual)) { muzzleVisual.SetActive(true); flashUntil=Time.time+.055f; }
        if(speed<=0) {
            if(weaponGroup==4 && Combo(pose.position,forward)) return;
            flightDamage=damage; explosive=false;
            Vector3 end;
            var dir=(forward+Random.insideUnitSphere*spread).normalized;
            bool hit=Trace(pose.position,dir,distance,out end);
            if(weaponGroup==2) {
                Eject(pose.position,pose.rotation,p.IsUserInVR());
                if(hit && traceWall) WallStrike(end,traceNormal);
                else if(hit) Impact(end);
                return;
            }
            if(weaponGroup!=1) DrawShot(origin,end);
            if(hit) {
                if(weaponGroup==4 && Utilities.IsValid(impactVisual)) impactVisual.transform.localScale=Vector3.one*.12f;
                Impact(end);
                if(Time.time>nextImpact) { nextImpact=Time.time+.13f; inventory.Cue(15); }
            }
            return;
        }
        var aim=(AimPoint(pose.position,forward)-origin).normalized;
        if(weaponGroup==11) guided=alternate;
        for(int i=0;i<12 && count>0;i++) {
            if(airborne[i]) continue;
            var v=(aim+(count>1 ? Random.insideUnitSphere*spread : Vector3.zero)).normalized*speed;
            if(weaponGroup==0 || weaponGroup==3 || (weaponGroup==8 && alternate)) v.y+=2.85f;
            velocities[i]=v; positions[i]=origin;
            altShot[i]=alternate; power[i]=damage; shell[i]=area;
            rebounds[i]=alternate ? 0 : weaponGroup==6 ? 4 : weaponGroup==8 ? 1 : 0;
            expires[i]=Time.time+Mathf.Min(distance/speed,weaponGroup==8 && !alternate ? .72f : 9f);
            airborne[i]=true; activeShots++; count--;
            var obj=weaponGroup==8 && alternate && Utilities.IsValid(altVisual) ? altVisual : volley[i];
            if(weaponGroup==3) obj.transform.localScale=projectileVisual.transform.localScale*(1f+.19f*(rounds-1));
            obj.transform.SetPositionAndRotation(origin,Quaternion.LookRotation(v));
            obj.SetActive(true);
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

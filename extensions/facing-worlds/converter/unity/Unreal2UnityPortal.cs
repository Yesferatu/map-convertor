#if UDON || COMPILER_UDONSHARP
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;

[UdonBehaviourSyncMode(BehaviourSyncMode.None)]
public class Unreal2UnityPortal : UdonSharpBehaviour
{
    public UT99Player inventory;
    public Transform landing;
    public Unreal2UnityPortal destination;
    [System.NonSerialized] public bool arriving;
    private float nextUse;
    public MeshRenderer arrivalBurst;
    private Material arrivalMaterial;
    private float burstStart;
    private bool bursting;

    public void _AnimateArrival()
    {
        if (!bursting || !Utilities.IsValid(arrivalBurst)) return;
        float phase=(Time.time-burstStart)/.44f;
        if (phase>=1f) {
            arrivalBurst.gameObject.SetActive(false);
            bursting=false;
            return;
        }
        arrivalMaterial.SetFloat("_Phase",phase);
        SendCustomEventDelayedFrames(nameof(_AnimateArrival),1);
    }

    public override void OnPlayerTriggerEnter(VRCPlayerApi player)
    {
        if (!Utilities.IsValid(player) || !player.isLocal || arriving || Time.time < nextUse) return;
        if (!Utilities.IsValid(landing) || !Utilities.IsValid(destination)) return;
        nextUse = Time.time + 0.4f;
        destination.arriving = true;
        destination.SendCustomEventDelayedSeconds(nameof(CheckArrival), 1f);
        float eyeHeight=player.GetTrackingData(VRCPlayerApi.TrackingDataType.Head).position.y-player.GetPosition().y;
        if(Utilities.IsValid(inventory)) inventory.Cue(13);
        player.TeleportTo(landing.position, landing.rotation);
        if (Utilities.IsValid(arrivalBurst)) {
            if (!Utilities.IsValid(arrivalMaterial)) arrivalMaterial=arrivalBurst.material;
            float height=Mathf.Clamp(eyeHeight,.4f,4f);
            arrivalBurst.transform.localPosition=Vector3.up*height;
            arrivalBurst.transform.localScale=Vector3.one*Mathf.Clamp(height*.7f,.6f,1.5f);
            burstStart=Time.time;
            arrivalMaterial.SetFloat("_Phase",0f);
            arrivalBurst.gameObject.SetActive(true);
            if (!bursting) {
                bursting=true;
                SendCustomEventDelayedFrames(nameof(_AnimateArrival),1);
            }
        }
    }

    public override void OnPlayerTriggerExit(VRCPlayerApi player)
    {
        if (Utilities.IsValid(player) && player.isLocal) arriving = false;
    }

    public void CheckArrival()
    {
        if (!arriving || !Utilities.IsValid(Networking.LocalPlayer)) return;
        var box = GetComponent<BoxCollider>();
        Vector3 delta = transform.InverseTransformPoint(Networking.LocalPlayer.GetPosition()) - box.center;
        if (Mathf.Abs(delta.x) > box.size.x * .5f + .35f ||
            Mathf.Abs(delta.z) > box.size.z * .5f + .35f ||
            Mathf.Abs(delta.y) > box.size.y * .5f + 2f) arriving = false;
        else SendCustomEventDelayedSeconds(nameof(CheckArrival), 1f);
    }
}
#endif

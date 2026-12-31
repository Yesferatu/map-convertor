#if UDON || COMPILER_UDONSHARP
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;
using VRC.Udon.Common;

[UdonBehaviourSyncMode(BehaviourSyncMode.None)]
public class UT99Powerups : UdonSharpBehaviour
{
    public UT99Player inventory;
    public float bootImpulse = 6f;
    public int jumps;
    private float previousImpulse;
    private float expires;
    private float stealthEnd;
    private int multiplier = 1;
    private bool jumpPending;

    public int DamageFactor()
    {
        return Time.time < expires ? multiplier : 1;
    }

    public bool Amplify(int factor,float duration)
    {
        if (Time.time < expires) return false;
        multiplier=factor;
        expires=Time.time+duration;
        SendCustomEventDelayedSeconds(nameof(ExpireAmp),duration+.05f);
        return true;
    }

    public void ExpireAmp()
    {
        if (multiplier>1 && Time.time>=expires)
        {
            multiplier=1;
            inventory.Notify("Damage amplifier expired");
        }
    }

    public int AmpSeconds() { return Mathf.Max(0,Mathf.CeilToInt(expires-Time.time)); }
    public int StealthSeconds() { return Mathf.Max(0,Mathf.CeilToInt(stealthEnd-Time.time)); }

    public bool Stealth(float duration)
    {
        if (Time.time<stealthEnd) return false;
        stealthEnd=Time.time+duration;
        return true;
    }

    public bool CanBoost()
    {
        VRCPlayerApi p=Networking.LocalPlayer;
        return jumps==0 && Utilities.IsValid(p) && p.GetJumpImpulse()<bootImpulse;
    }

    public bool Boots(int charges)
    {
        VRCPlayerApi player=Networking.LocalPlayer;
        if (!Utilities.IsValid(player) || jumps>0 || player.GetJumpImpulse()>=bootImpulse) return false;
        previousImpulse=player.GetJumpImpulse();
        player.SetJumpImpulse(bootImpulse);
        jumps=charges;
        return true;
    }

    public override void InputJump(bool value,UdonInputEventArgs args)
    {
        if (!value || jumps<=0 || jumpPending || !Networking.LocalPlayer.IsPlayerGrounded()) return;
        jumpPending=true;
        SendCustomEventDelayedFrames(nameof(ConfirmJump),2);
    }

    public void ConfirmJump()
    {
        if (!jumpPending) return;
        jumpPending=false;
        if (jumps<=0 || Networking.LocalPlayer.IsPlayerGrounded()) return;
        jumps--;
        if (jumps==0) RestoreImpulse();
        inventory.Notify("Boosted jumps left " + jumps);
    }

    private void RestoreImpulse()
    {
        var p=Networking.LocalPlayer;
        if (Utilities.IsValid(p) && Mathf.Abs(p.GetJumpImpulse()-bootImpulse)<.01f) p.SetJumpImpulse(previousImpulse);
    }

    public void ResetPowers()
    {
        if (jumps>0) RestoreImpulse();
        jumps=0;
        jumpPending=false;
        expires=0f;
        stealthEnd=0f;
        multiplier=1;
    }

    private void OnDisable()
    {
        if (jumps>0) ResetPowers();
    }
}
#endif

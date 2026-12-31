#if UDON || COMPILER_UDONSHARP
using UdonSharp;
using VRC.SDKBase;

[UdonBehaviourSyncMode(BehaviourSyncMode.None)]
public class UT99ArenaEntry : UdonSharpBehaviour
{
    public UT99Player inventory;
    public override void Interact()
    {
        if (Utilities.IsValid(inventory)) inventory._EnterFacingWorlds();
    }
}
#endif

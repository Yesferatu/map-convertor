#if UDON || COMPILER_UDONSHARP
using UdonSharp;

[UdonBehaviourSyncMode(BehaviourSyncMode.None)]
public class UT99TestStation : UdonSharpBehaviour
{
    public UT99Player inventory;
    public override void Interact()
    {
        var vitals=inventory.vitals;
        if (vitals.health<=1)
        {
            vitals.ResetVitals();
            inventory.Notify("Health and armor reset");
            return;
        }
        vitals.Damage(25);
        if (vitals.health<1) vitals.health=1;
        inventory.Notify("Test hit 25");
    }
}
#endif

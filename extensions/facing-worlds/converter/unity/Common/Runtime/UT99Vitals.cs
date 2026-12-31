#if UDON || COMPILER_UDONSHARP
using UdonSharp;
using UnityEngine;

[UdonBehaviourSyncMode(BehaviourSyncMode.None)]
public class UT99Vitals : UdonSharpBehaviour
{
    public int health = 100;
    public int armor;
    public int absorption;

    public void ResetVitals()
    {
        health = 100;
        armor = 0;
        absorption = 0;
    }

    public bool Heal(int amount, int cap)
    {
        if (health >= cap) return false;
        health = Mathf.Min(cap,health+amount);
        return true;
    }

    public bool CanEquip(int points,int percent)
    {
        return armor<points && (armor==0 || percent>=absorption);
    }

    public bool EquipArmor(int points,int percent)
    {
        if (!CanEquip(points,percent)) return false;
        armor = points;
        absorption = percent;
        return true;
    }

    public void Damage(int amount)
    {
        if (amount <= 0) return;
        int saved = Mathf.Min(armor,(amount * absorption + 99) / 100);
        armor -= saved;
        if (armor == 0) absorption = 0;
        health = Mathf.Max(0,health - (amount - saved));
    }
}
#endif

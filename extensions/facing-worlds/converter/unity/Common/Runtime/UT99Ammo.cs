#if UDON || COMPILER_UDONSHARP
using UdonSharp;
using UnityEngine;

[UdonBehaviourSyncMode(BehaviourSyncMode.None)]
public class UT99Ammo : UdonSharpBehaviour
{
    public string[] pools;
    public int[] limits;
    public int[] rounds;

    public bool HasRoom(int slot)
    {
        return slot>=0 && slot<rounds.Length && rounds[slot]<limits[slot];
    }

    public bool AddRounds(int slot,int amount)
    {
        if (slot < 0 || slot >= rounds.Length || amount <= 0 || rounds[slot] >= limits[slot]) return false;
        rounds[slot] = Mathf.Min(limits[slot],rounds[slot]+amount);
        return true;
    }

    public bool SpendRound(int slot)
    {
        if (slot < 0 || slot >= rounds.Length || rounds[slot] <= 0) return false;
        rounds[slot]--;
        return true;
    }

    public string Readout(int slot)
    {
        return pools[slot] + " " + rounds[slot] + "/" + limits[slot];
    }

    public void ClearRounds()
    {
        for (int i=0;i<rounds.Length;i++) rounds[i]=0;
    }
}
#endif

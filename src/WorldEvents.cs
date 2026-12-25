using HarmonyLib;
using UnityEngine;

namespace BorrowMimic
{
    /// <summary>Remembers where something valuable was last damaged.</summary>
    [HarmonyPatch]
    internal static class WorldEvents
    {
        internal static Vector3 LastBreak;
        internal static float LastBreakTime = -999f;

        [HarmonyPatch(typeof(WorldSpaceUIParent), nameof(WorldSpaceUIParent.ValueLostCreate), typeof(Vector3), typeof(int), typeof(WorldSpaceUIValueLost.Style), typeof(float))]
        [HarmonyPrefix]
        private static void ValueLost(Vector3 _worldPosition, WorldSpaceUIValueLost.Style _style)
        {
            if (_style != WorldSpaceUIValueLost.Style.Loss) return;
            LastBreak = _worldPosition;
            LastBreakTime = Time.time;
        }
    }
}

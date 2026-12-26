using HarmonyLib;
using Photon.Pun;
using UnityEngine;

namespace BorrowMimic
{
    /// <summary>A player hits somebody to find out who it is: a mimic drops its disguise. What a blow does to a real player is up to the game.</summary>
    [HarmonyPatch]
    internal static class Blows
    {
        /// <summary>Host only: weapons, shots and explosions. Blows by monsters and traps do not count.</summary>
        [HarmonyPatch(typeof(HurtCollider), "EnemyHurt")]
        [HarmonyPostfix]
        private static void Struck(HurtCollider __instance, Enemy _enemy, bool __result)
        {
            if (!__result || __instance.enemyHost || !__instance.playerCausingHurt || (__instance.enemyDamage <= 0 && !__instance.enemyKill)) return;
            var body = _enemy.GetComponent<MimicEnemy>();
            if (!body) return;
            // A weapon that knocks medium enemies down does it here, too, whatever the moon level.
            if (__instance.enemyStun && __instance.enemyStunType >= EnemyType.Medium && _enemy.HasStateStunned) _enemy.StateStunned.Set(__instance.enemyStunTime);
            body.Struck(__instance.playerCausingHurt);
        }
    }

    /// <summary>
    /// A dead mimic was two things, a monster and a robot. So it leaves two of the game's orbs: that of a medium monster and that of a small one.
    /// Whether it leaves anything is up to the game, and only the host makes them.
    /// </summary>
    [HarmonyPatch(typeof(EnemyParent), nameof(EnemyParent.Despawn))]
    internal static class Orbs
    {
        [HarmonyPrefix]
        private static void Before(EnemyParent __instance, out int __state)
        {
            __state = -1;
            if (!Mine(__instance)) return;
            __state = __instance.Enemy.Health.spawnValuableCurrent;
            __instance.difficulty = EnemyParent.Difficulty.Difficulty2; // its orb is the medium one
        }

        [HarmonyPostfix]
        private static void After(EnemyParent __instance, int __state)
        {
            if (__state < 0) return;
            __instance.difficulty = EnemyParent.Difficulty.Difficulty3;
            if (__instance.Enemy.Health.spawnValuableCurrent <= __state) return;
            var small = AssetManager.instance.enemyValuableSmall;
            var at = __instance.Enemy.CustomValuableSpawnTransform ? __instance.Enemy.CustomValuableSpawnTransform : __instance.Enemy.CenterTransform;
            var place = at.position + Vector3.up * 0.5f;
            if (SemiFunc.IsMultiplayer()) PhotonNetwork.InstantiateRoomObject("Valuables/" + small.name, place, Quaternion.identity, 0);
            else Object.Instantiate(small, place, Quaternion.identity);
        }

        private static bool Mine(EnemyParent parent) => SemiFunc.IsMasterClientOrSingleplayer() && parent.Enemy && parent.Enemy.HasHealth && parent.Enemy.GetComponent<MimicEnemy>();
    }

    /// <summary>The setting that every PC needs. The host's values count for the whole room.</summary>
    internal static class Rules
    {
        private static int _monster = 100;

        internal static int MonsterDamage => SemiFunc.IsMasterClientOrSingleplayer() ? Plugin.MonsterDamage.Value : _monster;

        /// <summary>What a blow of the monster takes from a player.</summary>
        internal static int Scaled(int damage) => MonsterDamage == 0 ? 0 : Mathf.Max(1, Mathf.RoundToInt(damage * MonsterDamage / 100f));

        internal static void Receive(int monster)
        {
            _monster = Mathf.Clamp(monster, 0, 300);
        }
    }
}

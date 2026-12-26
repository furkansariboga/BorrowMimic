using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Photon.Pun;
using REPOLib.Modules;
using REPOLib.Objects.Sdk;
using UnityEngine;

namespace BorrowMimic
{
    /// <summary>
    /// Builds the mimic's body when the game starts, from one of the game's own enemies as it is installed on this PC:
    /// collider, health, stun, path finding and network parts. Its look, sounds, weapon and behaviour are taken out.
    /// </summary>
    [HarmonyPatch]
    internal static class EnemyBuilder
    {
        private const string Source = "Enemies/Enemy - Hunter", Name = "Enemy - BorrowMimic";
        internal static EnemySetup Setup { get; private set; }

        [HarmonyPatch(typeof(EnemyDirector), "Awake")]
        [HarmonyPrefix]
        private static void BeforeDirector()
        {
            if (Setup) return; // REPOLib adds it to every new director by itself
            var source = Resources.Load<GameObject>(Source);
            if (!source) { Plugin.Log.LogError("The game has changed: no enemy to build the mimic's body from. BorrowMimic adds no enemy."); return; }
            var body = Build(source);
            if (!body) { Plugin.Log.LogError("The game has changed: the mimic's body could not be built. BorrowMimic adds no enemy."); return; }

            Setup = ScriptableObject.CreateInstance<EnemySetup>();
            Setup.hideFlags = HideFlags.HideAndDontSave;
            Setup.name = Name;
            Setup.status = EnemySetup.Status.Finalized;
            Setup.spawnObjects = new List<PrefabRef>();
            Setup.rarityPreset = ScriptableObject.CreateInstance<RarityPreset>();
            Setup.rarityPreset.hideFlags = HideFlags.HideAndDontSave;
            Setup.rarityPreset.chance = 100f;

            var content = ScriptableObject.CreateInstance<EnemyContent>();
            content.hideFlags = HideFlags.HideAndDontSave;
            AccessTools.Field(typeof(EnemyContent), "_setup").SetValue(content, Setup);
            AccessTools.Field(typeof(EnemyContent), "_spawnObjects").SetValue(content, new List<GameObject> { body });
            Enemies.RegisterEnemy(content);
        }

        private static GameObject Build(GameObject source)
        {
            // Below an inactive parent none of the scripts in the copy starts.
            var holder = new GameObject("BorrowMimic prefab") { hideFlags = HideFlags.HideAndDontSave };
            holder.SetActive(false);
            Object.DontDestroyOnLoad(holder);
            var root = Object.Instantiate(source, holder.transform);
            root.name = Name;

            var parent = root.GetComponent<EnemyParent>();
            var enemy = root.GetComponentInChildren<Enemy>(true);
            var hunter = root.GetComponentInChildren<EnemyHunter>(true);
            var look = root.GetComponentInChildren<EnemyHunterAnim>(true);
            var body = root.GetComponentInChildren<EnemyRigidbody>(true);
            var health = root.GetComponentInChildren<EnemyHealth>(true);
            if (!parent || !enemy || !hunter || !look || !body || !health || !parent.EnableObject) { Object.DestroyImmediate(holder); return null; }

            var visuals = look.transform; // stays as an empty point on the ground that follows the body
            Object.DestroyImmediate(look);
            if (visuals.TryGetComponent(out Animator animator)) Object.DestroyImmediate(animator);
            Object.DestroyImmediate(hunter);
            foreach (var child in visuals.Cast<Transform>().ToList()) Object.DestroyImmediate(child.gameObject);
            foreach (var part in root.transform.Cast<Transform>().Where(t => t.gameObject != parent.EnableObject).ToList()) Object.DestroyImmediate(part.gameObject);
            foreach (var part in parent.EnableObject.transform.Cast<Transform>().Where(t => t != enemy.transform && t != body.transform && t != visuals).ToList()) Object.DestroyImmediate(part.gameObject);
            foreach (var sound in root.GetComponentsInChildren<AudioSource>(true)) Object.DestroyImmediate(sound.gameObject);

            parent.enemyName = "Mimic";
            parent.enemyNameLocalized = null;
            parent.difficulty = EnemyParent.Difficulty.Difficulty3;
            enemy.Type = EnemyType.VeryHeavy;
            health.health = Plugin.Health.Value;
            health.meshParent = null;

            var center = enemy.CenterTransform ? enemy.CenterTransform : body.transform;
            enemy.CenterTransform = center;
            var eyes = new GameObject("Eyes").transform;
            eyes.SetParent(center, false);
            eyes.localPosition = Vector3.up * 0.4f;
            enemy.KillLookAtTransform = eyes;
            if (!enemy.CustomValuableSpawnTransform) enemy.CustomValuableSpawnTransform = center;
            foreach (var part in root.GetComponentsInChildren<EnemyOnScreen>(true)) part.points = new[] { center };
            foreach (var part in root.GetComponentsInChildren<EnemyPlayerDistance>(true)) if (!part.CheckTransform) part.CheckTransform = center;
            foreach (var view in root.GetComponentsInChildren<PhotonView>(true)) view.ObservedComponents?.RemoveAll(c => !c);

            var mimic = enemy.gameObject.AddComponent<MimicEnemy>();
            mimic.Anchor = visuals;
            enemy.gameObject.AddComponent<Mimic>();
            return root;
        }

        /// <summary>
        /// Host only: the game has picked the enemies of this level. On the first level of a run one of them becomes a mimic, unless it is there already.
        /// Later the game's own draw decides: the mimic is in it once, among the big enemies, with the usual chance.
        /// </summary>
        [HarmonyPatch(typeof(EnemyDirector), nameof(EnemyDirector.AmountSetup))]
        [HarmonyPostfix]
        private static void AfterPick(EnemyDirector __instance)
        {
            if (!Setup || __instance.enemyList.Count == 0) return;
            bool first = Plugin.FirstLevel.Value && RunManager.instance.levelsCompleted == 0;
            if (!first && Plugin.SpawnRate.Value != 100) { Adjust(__instance, Plugin.SpawnRate.Value / 100f); return; }
            if (!first || __instance.enemyList.Contains(Setup)) return;
            var big = __instance.enemyList.Select((e, i) => (e, i)).Where(p => p.e && __instance.enemiesDifficulty3.Contains(p.e)).Select(p => p.i).ToList();
            int at = big.Count > 0 ? big[Random.Range(0, big.Count)] : Random.Range(0, __instance.enemyList.Count);
            __instance.enemyList[at] = Setup;
        }

        /// <summary>The host wants more or fewer mimics than the game's draw gives: for each big enemy of the level, that many times the usual chance.</summary>
        private static void Adjust(EnemyDirector director, float rate)
        {
            int completed = RunManager.instance.levelsCompleted, played = DataDirector.instance.SettingValueFetch(DataDirector.Setting.RunsPlayed);
            var others = director.enemiesDifficulty3.Where(e => e && e != Setup && played >= e.runsPlayed &&
                (!e.levelsCompletedCondition || (completed >= e.levelsCompletedMin && (e.levelsCompletedMax == 0 || completed <= e.levelsCompletedMax)))).ToList();
            if (others.Count == 0) return;
            float usual = 1f / (others.Count + 1);
            float more = Mathf.Clamp01((rate - 1f) * usual / (1f - usual)); // for a place that the draw gave to another enemy
            for (int i = 0; i < director.enemyList.Count; i++)
            {
                var enemy = director.enemyList[i];
                if (enemy == Setup) { if (rate < 1f && Random.value >= rate) director.enemyList[i] = others[Random.Range(0, others.Count)]; }
                else if (rate > 1f && director.enemiesDifficulty3.Contains(enemy) && Random.value < more) director.enemyList[i] = Setup;
            }
        }
    }
}

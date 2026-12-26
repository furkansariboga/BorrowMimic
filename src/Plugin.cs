using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace BorrowMimic
{
    [BepInPlugin(Guid, "BorrowMimic", "0.3.0")]
    [BepInDependency("REPOLib")]
    [BepInIncompatibility("furkansariboga.EchoMimic")] // the same monsters with another voice
    [BepInIncompatibility("asilfurkan.EchoMimic")]
    [BepInIncompatibility("asilfurkan.BorrowMimicWhisper")] // this mod with a speech recognizer
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "asilfurkan.BorrowMimic";

        internal static ManualLogSource Log;
        internal static string Folder;

        internal static ConfigEntry<bool> ShareMyVoice;
        internal static ConfigEntry<bool> NoticeAnswered;
        internal static ConfigEntry<bool> FirstLevel;
        internal static ConfigEntry<int> SpawnRate;
        internal static ConfigEntry<int> MonsterDamage;
        internal static ConfigEntry<int> TruckChance;
        internal static ConfigEntry<int> Health;
        internal static ConfigEntry<string> OnlyForm;
        internal static ConfigEntry<float> TransformAfter;
        internal static ConfigEntry<float> TalkMin;
        internal static ConfigEntry<float> TalkMax;
        internal static ConfigEntry<float> VoiceVolume;

        private void Awake()
        {
            Log = Logger;
            Folder = Path.GetDirectoryName(Info.Location);

            ShareMyVoice = Config.Bind("Privacy", "ShareMyVoice", true,
                "Lets the mimic repeat what YOU say. Short phrases you say in a level are sent to the players in your room, kept in memory only and dropped when the match ends. Turn off to opt out, also in the middle of a match.");
            NoticeAnswered = Config.Bind("Privacy", "NoticeAnswered", false, "The question in the main menu was answered. Your voice is not used before that. Set to false to see the question again.");
            FirstLevel = Config.Bind("Mimic", "FirstLevel", true, "The first level of a run always has a mimic. On later levels the game draws it like any other big monster. Off: it is drawn on the first level, too. The host's setting counts.");
            SpawnRate = Config.Bind("Mimic", "SpawnRate", 100, new ConfigDescription("How often a mimic comes, in percent of the chance of any other big monster. 0: never, 200: twice as often. The first level has its own setting. The host's setting counts.", new AcceptableValueRange<int>(0, 300)));
            MonsterDamage = Config.Bind("Mimic", "MonsterDamage", 100, new ConfigDescription("Damage of the monster to players, in percent. The host's setting counts for everybody.", new AcceptableValueRange<int>(0, 300)));
            TruckChance = Config.Bind("Mimic", "TruckChance", 10, new ConfigDescription("Chance in percent that a disguised mimic waits at the truck when everything is collected. Decided once for each mimic in a level. The host's setting counts.", new AcceptableValueRange<int>(0, 100)));
            Health = Config.Bind("Mimic", "Health", 350, new ConfigDescription("Health of the mimic. The host's setting counts.", new AcceptableValueRange<int>(50, 2000)));
            OnlyForm = Config.Bind("Mimic", "OnlyForm", "random", "random: every mimic becomes one of its monsters by chance. Or the name of one file in the 'forms' folder, such as harrow. The host's setting counts.");
            TransformAfter = Config.Bind("Mimic", "TransformAfter", 20f, new ConfigDescription("Seconds without a break the mimic stays next to players before it begins to transform. Its voice breaks up for some seconds first. The host's setting counts.", new AcceptableValueRange<float>(5f, 300f)));
            TalkMin = Config.Bind("Mimic", "TalkIntervalMin", 6f, new ConfigDescription("Shortest pause between two phrases of a mimic, in seconds.", new AcceptableValueRange<float>(2f, 120f)));
            TalkMax = Config.Bind("Mimic", "TalkIntervalMax", 16f, new ConfigDescription("Longest pause between two phrases of a mimic, in seconds. It stays quiet for longer when nothing fits.", new AcceptableValueRange<float>(2f, 180f)));
            VoiceVolume = Config.Bind("Mimic", "VoiceVolume", 1f, new ConfigDescription("Loudness of the repeated phrases.", new AcceptableValueRange<float>(0f, 2f)));

            var harmony = new Harmony(Guid);
            harmony.PatchAll(typeof(VoiceCapture.MicPatch));
            harmony.PatchAll(typeof(WorldEvents));
            MimicEnemy.FindForms();
            if (MimicEnemy.Forms.Length == 0) Log.LogError("The 'forms' folder next to the mod is missing. BorrowMimic adds no enemy.");
            else { harmony.PatchAll(typeof(EnemyBuilder)); harmony.PatchAll(typeof(Blows)); harmony.PatchAll(typeof(Orbs)); }

            var host = new GameObject("BorrowMimic") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<VoiceNet>();
            host.AddComponent<VoiceCapture>();
            host.AddComponent<Notice>();
            Log.LogInfo("BorrowMimic is ready.");
        }
    }
}

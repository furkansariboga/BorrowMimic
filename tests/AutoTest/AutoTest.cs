using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx;
using HarmonyLib;
using REPOLib.Modules;
using UnityEngine;

namespace BorrowMimic.AutoTest
{
    /// <summary>
    /// Developer tool, never shipped. Plays one level in a test copy of the game: a player says recordings (BV_TEST_MIC, a folder with
    /// p0.wav to p3.wav) in different situations, the phrases go through the network code, and a mimic uses them.
    /// Writes ok or FAIL to the log. Saving is switched off, so real save files are not touched.
    /// </summary>
    [BepInPlugin("BorrowMimic.AutoTest", "BorrowMimic.AutoTest", "0.1.0")]
    [BepInDependency("asilfurkan.BorrowMimic")]
    public class AutoTest : BaseUnityPlugin
    {
        private static readonly List<(Clip Clip, float Time)> Played = new List<(Clip, float)>();

        private void Awake()
        {
            var harmony = new Harmony("BorrowMimic.AutoTest");
            var skip = new HarmonyMethod(typeof(AutoTest), nameof(Skip));
            foreach (var name in new[] { "SaveFileCreate", "SaveFileSave", "SaveGame", "SaveFileDelete" })
                harmony.Patch(AccessTools.Method(typeof(StatsManager), name), prefix: skip);
            harmony.Patch(AccessTools.Method(typeof(MetaManager), "Save"), prefix: skip);
            harmony.Patch(AccessTools.Method(typeof(Mimic), "OnHurt"), prefix: new HarmonyMethod(typeof(AutoTest), nameof(Hurts)));
            harmony.Patch(AccessTools.Method(typeof(VoiceNet), "Play"), prefix: new HarmonyMethod(typeof(AutoTest), nameof(Plays)));
            harmony.Patch(AccessTools.Method(typeof(NetworkedEvent), "RaiseEvent"), prefix: new HarmonyMethod(typeof(Runner), nameof(Runner.Catch)));
            harmony.Patch(AccessTools.Method(typeof(GraphicsManager), "UpdateWindowMode"), prefix: new HarmonyMethod(typeof(AutoTest), nameof(SmallWindow)));
            var host = new GameObject("AutoTest") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<Runner>().Log = Logger;
        }

        private static bool Skip() => false;
        private static int _hurts; // another monster may really hit the mimic
        // The saved setting stays as it is.
        private static bool SmallWindow(ref FullScreenMode ___windowMode, ref bool ___windowFullscreen)
        {
            ___windowMode = FullScreenMode.Windowed;
            ___windowFullscreen = false;
            Screen.SetResolution(640, 360, false);
            return false;
        }

        private static void Hurts() => _hurts++;
        private static void Plays(Clip clip) => Played.Add((clip, Time.time));

        private class Runner : MonoBehaviour
        {
            internal BepInEx.Logging.ManualLogSource Log;
            private int _failed;

            private void Start() { StartCoroutine(Run()); StartCoroutine(Guard()); }

            private void Check(string what, bool good) { if (!good) _failed++; Log.LogInfo($"TEST {(good ? "ok  " : "FAIL")} {what}"); }

            /// <summary>Closes a test game that hangs on the loading screen.</summary>
            private IEnumerator Guard()
            {
                float since = Time.realtimeSinceStartup;
                while (true)
                {
                    yield return new WaitForSecondsRealtime(5f);
                    if (LevelGenerator.Instance && LevelGenerator.Instance.Generated) since = Time.realtimeSinceStartup;
                    if (Time.realtimeSinceStartup - since < 120f) continue;
                    Log.LogError("TEST FAIL stuck in loading");
                    Application.Quit();
                }
            }

            private static Memory Memory => VoiceNet.Instance.Memory;
            private static List<Clip> Clips(string player) => Memory._clips.TryGetValue(player, out var list) ? list : new List<Clip>();

            private IEnumerator Run()
            {
                while (!RunManager.instance || RunManager.instance.levelCurrent != RunManager.instance.levelMainMenu) yield return null;
                AudioListener.volume = 0f;
                yield return new WaitForSecondsRealtime(4f);
                if (!Plugin.NoticeAnswered.Value)
                {
                    float wait = Time.realtimeSinceStartup + 20f;
                    while (!MenuPageTwoOptions.instance && Time.realtimeSinceStartup < wait) yield return null;
                    Check("the question is asked in the menu", MenuPageTwoOptions.instance);
                    if (MenuPageTwoOptions.instance) MenuPageTwoOptions.instance.ButtonEventOption1();
                    yield return new WaitForSecondsRealtime(2f);
                    Check("the answer is kept", Plugin.NoticeAnswered.Value && Plugin.ShareMyVoice.Value);
                }
                var menu = LevelGenerator.Instance; // its level counts as finished, so it must not be taken for the new one
                RunManager.instance.ResetProgress();
                RunManager.instance.ChangeLevel(true, false, RunManager.ChangeLevelType.RunLevel);
                while (!SemiFunc.RunIsLevel() || !LevelGenerator.Instance || LevelGenerator.Instance == menu || !LevelGenerator.Instance.Generated || !PlayerAvatar.instance) yield return null;
                yield return new WaitForSecondsRealtime(4f);
                var player = PlayerAvatar.instance;
                player.playerHealth.godMode = true;
                yield return Room(player);
                EnemyDirector.instance.debugSpawnClose = true;
                if (Environment.GetEnvironmentVariable("BV_LEAVES") == "2")
                {
                    while (Mimic.All.Count == 0) yield return null;
                    var one = Mimic.All[0];
                    StartCoroutine(Only(one.Body.Enemy.EnemyParent));
                    if (Environment.GetEnvironmentVariable("BV_KNOCK") != null) { yield return Lying(player, one); yield return Knock(player, one); }
                    else {
                    yield return Flights(player, one);
                    yield return Blow(player, one);
                    yield return Knock(player, one);
                    yield return Killed(player, one);
                    yield return Home(player, one);
                    }
                }
                else
                yield return Leaves(player);
                EnemyDirector.instance.debugSpawnClose = false;
                if (Environment.GetEnvironmentVariable("BV_LEAVES") != null) { Log.LogInfo($"TEST {_failed} failed, only the leaving"); Application.Quit(); yield break; }

                var microphone = new Microphone();
                microphone.Start();
                Draw();
                yield return Speaking(player, microphone);
                yield return Wire(player);
                yield return Mimics(player, microphone);
                microphone.Stop = true;
                Log.LogInfo(_failed == 0 ? "TEST all passed" : $"TEST {_failed} FAILED");
                Log.LogInfo("TEST done");
                yield return new WaitForSecondsRealtime(2f);
                Application.Quit();
            }

            /// <summary>Which enemies the game picks: a mimic for sure on the first level, later like any other big monster.</summary>
            private void Draw()
            {
                var director = EnemyDirector.instance;
                var run = RunManager.instance;
                Check($"the first level has a mimic ({director.enemyList.Count} enemies, level {run.levelsCompleted + 1})", run.levelsCompleted == 0 && director.enemyList.Count(e => e == EnemyBuilder.Setup) == 1);
                Check("it is in the draw once", director.enemiesDifficulty3.Count(e => e == EnemyBuilder.Setup) == 1 && !director.enemiesDifficulty1.Contains(EnemyBuilder.Setup) && !director.enemiesDifficulty2.Contains(EnemyBuilder.Setup));
                var list = director.enemyList.ToList();
                var spawned = run.enemiesSpawned.ToList();
                int level = run.levelsCompleted, total = director.totalAmount;
                float despawn = director.despawnedTimeMultiplier;
                const int rounds = 2000;
                foreach (int n in new[] { 0, 1, 4, 9 })
                {
                    run.levelsCompleted = n;
                    int with = 0;
                    var big = new Dictionary<string, int>();
                    for (int i = 0; i < rounds; i++)
                    {
                        director.enemyList.Clear();
                        run.enemiesSpawned.Clear();
                        director.AmountSetup();
                        if (director.enemyList.Contains(EnemyBuilder.Setup)) with++;
                        foreach (var enemy in director.enemyList.Where(e => e && director.enemiesDifficulty3.Contains(e))) big[enemy.name] = (big.TryGetValue(enemy.name, out int count) ? count : 0) + 1;
                    }
                    int mine = big.TryGetValue(EnemyBuilder.Setup.name, out int own) ? own : 0;
                    var others = big.Where(b => b.Key != EnemyBuilder.Setup.name).Select(b => b.Value).ToList();
                    Log.LogInfo($"TEST level {n + 1}: mimic in {100f * with / rounds:0} % of the levels; big ones: {string.Join(", ", big.OrderByDescending(b => b.Value).Select(b => b.Key + " " + b.Value))}");
                    if (n == 0) Check("every first level has one", with == rounds);
                    else Check($"level {n + 1}: as often as another big monster ({mine}, others {(others.Count == 0 ? 0 : others.Average()):0})", with < rounds && (others.Count == 0 ? mine == 0 : mine > others.Min() * 0.8f && mine < others.Max() * 1.2f));
                }
                run.levelsCompleted = 4;
                var share = new Dictionary<int, float>();
                foreach (int rate in new[] { 0, 50, 100, 200 })
                {
                    Plugin.SpawnRate.Value = rate;
                    int mimics = 0, all = 0;
                    for (int i = 0; i < rounds * 2; i++)
                    {
                        director.enemyList.Clear();
                        run.enemiesSpawned.Clear();
                        director.AmountSetup();
                        mimics += director.enemyList.Count(e => e == EnemyBuilder.Setup);
                        all += director.enemyList.Count(e => director.enemiesDifficulty3.Contains(e));
                    }
                    share[rate] = 100f * mimics / Mathf.Max(1, all);
                }
                Plugin.SpawnRate.Value = 100;
                Check($"SpawnRate 0, 50, 100, 200: {share[0]:0.0}, {share[50]:0.0}, {share[100]:0.0}, {share[200]:0.0} % of the big ones", share[0] == 0f && Mathf.Abs(share[50] / share[100] - 0.5f) < 0.15f && Mathf.Abs(share[200] / share[100] - 2f) < 0.4f);
                run.levelsCompleted = level;
                run.enemiesSpawned.Clear();
                run.enemiesSpawned.AddRange(spawned);
                director.enemyList.Clear();
                director.enemyList.AddRange(list);
                director.totalAmount = total;
                director.despawnedTimeMultiplier = despawn;
            }

            private static string Recording(int n) => Path.Combine(Environment.GetEnvironmentVariable("BV_TEST_MIC"), $"p{n}.wav");
            private PlayerAvatar _bee;

            private IEnumerator Say(Microphone microphone, int n)
            {
                microphone.Say(Recording(n));
                while (microphone.Busy) yield return null;
                yield return new WaitForSecondsRealtime(Scene.Span + 2f);
            }

            /// <summary>The phrases get the situation they were said in.</summary>
            private IEnumerator Speaking(PlayerAvatar player, Microphone microphone)
            {
                string me = player.steamID;
                yield return new WaitForSecondsRealtime(5f);
                Check("silence and noise are not kept", Memory.Count(me) == 0);
                yield return new WaitForSecondsRealtime(5f); // long enough alone
                yield return Say(microphone, 0);
                var clips = Clips(me);
                Check($"alone: {Show(clips.LastOrDefault())}", clips.Count > 0 && clips.All(c => (c.Scene.During & Cue.Alone) != 0 && (c.Scene.Lately & Cue.Together) == 0));
                int before = clips.Count;

                _bee = StandIn(player, "bee", player.transform.position + player.transform.forward * 2f, false, 901);
                yield return new WaitForSecondsRealtime(0.5f);
                yield return Say(microphone, 1);
                clips = Clips(me);
                Check($"somebody came: {Show(clips.ElementAtOrDefault(before))}", clips.Count > before && (clips[before].Scene.Lately & Cue.Met) != 0 && (clips[before].Scene.During & Cue.Together) != 0);
                before = clips.Count;

                player.playerHealth.health -= 5;
                yield return new WaitForSecondsRealtime(0.4f);
                yield return Say(microphone, 2);
                clips = Clips(me);
                Check($"hurt: {Show(clips.ElementAtOrDefault(before))}", clips.Count > before && ((clips[before].Scene.Before | clips[before].Scene.During) & Cue.Hurt) != 0);
                before = clips.Count;

                microphone.Say(Recording(3));
                while (microphone.Busy) yield return null;
                yield return new WaitForSecondsRealtime(1.5f);
                WorldSpaceUIParent.instance.ValueLostCreate(player.transform.position, 100, WorldSpaceUIValueLost.Style.Loss, 0f);
                yield return new WaitForSecondsRealtime(Scene.Span + 1f);
                clips = Clips(me);
                Check($"something broke afterwards: {Show(clips.LastOrDefault())}", clips.Count > before && (clips.Last().Scene.After & Cue.Broke) != 0 && (clips.Last().Scene.Lately & Cue.Broke) == 0);
                before = clips.Count;

                player.isDisabled = true;
                yield return Say(microphone, 0);
                player.isDisabled = false;
                Check("nothing of a dead player", Clips(me).Count == before);

                foreach (var clip in Clips(me))
                {
                    var pcm = Audio.Unpack(clip.Sound);
                    Check($"phrase {clip.Number}: {clip.Seconds:0.0} s, {clip.Sound.Length} bytes, clean {Audio.Quality(pcm):0}, level {Audio.Level(pcm):0.000}",
                        Mathf.Abs(clip.Seconds - pcm.Length / (float)Audio.Rate) < 0.01f && clip.Seconds < 7.5f && Audio.Level(pcm) > 0.01f && clip.Sound.Length < clip.Seconds * 5000f);
                }
            }

            private static string Show(Clip clip) => clip == null ? "none" : $"{clip.Seconds:0.0} s; before {clip.Scene.Before}; meanwhile {clip.Scene.During}; after {clip.Scene.After}; loud {clip.Scene.Loud}";

            // ---- the network code without a second PC: messages go through Photon's serializer and come back as if from somebody else

            private static readonly List<KeyValuePair<object, Photon.Realtime.RaiseEventOptions>> Sent = new List<KeyValuePair<object, Photon.Realtime.RaiseEventOptions>>();
            private static bool _online;
            internal static bool Catch(object __0, Photon.Realtime.RaiseEventOptions __1) { if (!_online) return true; Sent.Add(new KeyValuePair<object, Photon.Realtime.RaiseEventOptions>(__0, __1)); return false; }

            private IEnumerator Wire(PlayerAvatar player)
            {
                var net = VoiceNet.Instance;
                string id = player.steamID;
                int me = Photon.Pun.PhotonNetwork.LocalPlayer.ActorNumber;
                var protocol = (ExitGames.Client.Photon.IProtocol)Activator.CreateInstance(AccessTools.TypeByName("ExitGames.Client.Photon.Protocol18"), true);
                Action<Action<ExitGames.Client.Photon.EventData>, object, int> arrive = (handler, content, sender) =>
                {
                    var e = new ExitGames.Client.Photon.EventData { Code = 1 };
                    e.Parameters[Photon.Realtime.ParameterCode.Data] = protocol.Deserialize(protocol.Serialize(content));
                    e.Parameters[Photon.Realtime.ParameterCode.ActorNr] = sender;
                    handler(e);
                };
                Action pump = () =>
                {
                    for (int n = 0; n < 400; n++)
                    {
                        var limit = System.Diagnostics.Stopwatch.StartNew();
                        while (limit.ElapsedMilliseconds < 5000 && net._packing.Count > 0 && !net._packing.Peek().Work.IsCompleted) System.Threading.Thread.Sleep(2);
                        net._timer = 0f; int before = Sent.Count, packing = net._packing.Count; net.Update(); if (Sent.Count == before && packing == 0) break;
                    }
                };
                yield return new WaitForSecondsRealtime(1f);
                var kept = Clips(id).ToList();
                var owners = new Dictionary<string, int>(net._owners);

                // No yields while _online: the game itself must not notice.
                _online = true;
                GameManager.instance.gameMode = 1;
                try
                {
                    Sent.Clear();
                    net._rollCall = 99f;
                    var pcm = Enumerable.Range(0, 5 * Audio.Rate).Select(n => (short)(9000 * Mathf.Sin(n * 0.05f))).ToArray();
                    var clip = new Clip { Owner = id, Number = 5000, Seconds = 5f, Scene = new Scene { Before = Cue.Hurt, During = Cue.Together, After = Cue.Voices, Monster = 5, Loud = 2 }, Witnesses = new[] { 3, 4 } };
                    net.ShareClip(clip, pcm);
                    pump();
                    var pieces = Sent.ToList();
                    Check($"a phrase of 5 s travels in {pieces.Count} pieces, {pieces.Sum(p => ((byte[])((object[])p.Key)[4]).Length)} bytes", pieces.Count >= 1 && pieces.Count <= 4);
                    Memory.Forget(id);
                    foreach (var piece in pieces) arrive(net.OnData, piece.Key, me + 5);
                    Check("nobody can hand in somebody else's voice", Memory.Find(id, 5000) == null);
                    foreach (var piece in pieces) arrive(net.OnData, piece.Key, me);
                    var got = Memory.Find(id, 5000);
                    Check("it arrives whole", got != null && got.Sound.SequenceEqual(clip.Sound) && got.Seconds == 5f && got.Witnesses.SequenceEqual(clip.Witnesses) &&
                        got.Scene.Before == Cue.Hurt && got.Scene.After == Cue.Voices && got.Scene.Monster == 5 && got.Scene.Loud == 2);

                    Sent.Clear();
                    int old = net._all.Count(c => c != null);
                    net._caughtUp[77] = 0;
                    pump();
                    Check($"a late player gets {old} earlier phrases, only they do", Sent.Select(s => ((object[])s.Key)[1]).Count() >= old && Sent.All(s => s.Value.TargetActors != null && s.Value.TargetActors.Single() == 77));
                    Sent.Clear(); pump();
                    Check("and only once", Sent.Count == 0);

                    net.SendSpeak(5, clip, 0.3f); net.SendDisguise(5, 6); net.SendPose(5, 7, 2, 0, Vector3.one);
                    arrive(net.OnSpeak, Sent[0].Key, me); arrive(net.OnDisguise, Sent[1].Key, me); arrive(net.OnPose, Sent[2].Key, me);
                    foreach (var bad in new object[] { "x", 3, new object[0], new object[] { 1, 2, 3 }, new object[] { "a", "b", "c", "d", "e" }, new object[] { id, 1, 0, 1, new byte[3] }, new object[] { id, 2, 0, 1, new byte[40] }, new object[] { id, 3, 0, 9999, new byte[1] } })
                        foreach (var handler in new Action<ExitGames.Client.Photon.EventData>[] { net.OnData, net.OnSpeak, net.OnDisguise, net.OnPose, net.OnState, net.OnTalking }) arrive(handler, bad, me);
                    Check("broken messages do no harm", Memory.Find(id, 1) == null && Memory.Find(id, 2) == null);

                    arrive(net.OnForget, true, me + 5);
                    Check("nobody can drop another player's voice", Memory.Count(id) > 0);
                    net._owners[id] = me;
                    arrive(net.OnForget, true, me);
                    Check("sharing off drops the voice", Memory.Count(id) == 0);
                    Sent.Clear(); net._caughtUp[77] = 0; pump();
                    Check("a dropped voice is not sent to late players", Sent.Count == 0);
                    Memory.Add(new Clip { Owner = "gone", Scene = new Scene(), Witnesses = new int[0], Sound = new byte[5] });
                    net._owners["gone"] = 88; net._rollCall = 0f; pump();
                    Check("the voice of a player who left is dropped", Memory.Count("gone") == 0);
                }
                catch (Exception ex) { Check("no exception: " + ex, false); }
                finally { GameManager.instance.gameMode = 0; _online = false; Sent.Clear(); net._caughtUp.Clear(); }
                foreach (var clip in kept) { net.Store(clip); clip.At = Time.time; }
            }

            // By chance alone it may take minutes until it comes by.
            private static void Send(Mimic mimic, PlayerAvatar player)
            {
                if (mimic._actor != null && (mimic._actor.Now == Actor.Phase.Free || mimic._actor.Now == Actor.Phase.Errand)) mimic._actor.Meet(player);
            }

            /// <summary>A mimic that looks like somebody uses what that player has said.</summary>
            private IEnumerator Mimics(PlayerAvatar player, Microphone microphone)
            {
                // Said long ago by the other player.
                foreach (var clip in Clips(player.steamID).ToList())
                    Memory.Add(new Clip { Owner = "bee", Number = clip.Number, Seconds = clip.Seconds, Scene = clip.Scene, Sound = clip.Sound, Witnesses = new int[0], At = Time.time - 1000f });
                int number = 9000;
                var sound = Clips("bee")[0];
                Func<Scene, Clip> add = scene => { var c = new Clip { Owner = "bee", Number = number++, Seconds = sound.Seconds, Sound = sound.Sound, Scene = scene, Witnesses = new int[0], At = Time.time - 1000f }; Memory.Add(c); return c; };
                var reply = add(new Scene { Before = Cue.Together | Cue.Voices, During = Cue.Together, Loud = 1 });
                reply.Seconds = Mathf.Min(reply.Seconds, 2f);
                for (int i = 0; i < 6; i++) add(new Scene { Before = Cue.Together, During = Cue.Together, Loud = 1 });
                _bee.transform.position = player.transform.position + Vector3.up * 200f; // far away

                Plugin.TransformAfter.Value = 300f;
                LevelPoint start = null;
                while (!(start = SemiFunc.LevelPointGet(player.transform.position, 4f, 14f) ?? NearestPoint(player))) yield return new WaitForSecondsRealtime(0.5f);
                var parent = Enemies.SpawnEnemy(EnemyBuilder.Setup, start.transform.position, Quaternion.identity).First();
                StartCoroutine(Only(parent));
                yield return new WaitForSecondsRealtime(1f);
                var mimic = parent.GetComponentInChildren<Mimic>(true);
                Check("the mimic is there", mimic);
                if (!mimic) yield break;
                mimic.Wear(_bee);
                Played.Clear();
                _hurts = 0;
                float end = Time.time + 45f;
                bool sounded = false;
                while (Time.time < end) { sounded |= mimic._copy != null && mimic._copy.Speaking; yield return null; }
                Check($"it talks ({Played.Count} phrases in 45 s: {string.Join(", ", Played.Select(p => p.Clip.Number))})", Played.Count > 0 && Played.Count < 12);
                Check("in the voice of the player it looks like, and it is heard", Played.All(p => p.Clip.Owner == "bee") && sounded);
                Check($"nothing about pain while nothing hurts (hit {_hurts} times)", Played.Count(p => (p.Clip.Scene.Lately & Cue.Hurt) != 0) <= _hurts);
                Check("no phrase twice", Played.Select(p => p.Clip.Number).Distinct().Count() == Played.Count);

                Played.Clear();
                foreach (var clip in Clips("bee")) clip.LastUsed = -9999f;
                mimic.OnHurt();
                yield return new WaitForSecondsRealtime(1f);
                Check("hurt: " + Show(Played.FirstOrDefault().Clip), Played.Count > 0 && (Played[0].Clip.Scene.Lately & Cue.Hurt) != 0);

                bool replied = false;
                for (int i = 0; i < 6 && !replied; i++)
                {
                    while (!mimic.Quiet || mimic.DistanceTo(player) > 7f) { if (Time.time > end + 60f) break; Send(mimic, player); yield return null; }
                    Played.Clear();
                    reply.LastUsed = -9999f;
                    Mimic.Heard(player, true);
                    yield return new WaitForSecondsRealtime(1.5f);
                    mimic._around.Pulse(Cue.Voices); // the stand-in for a voice that only exists online
                    Mimic.Heard(player, false);
                    yield return new WaitForSecondsRealtime(3f);
                    replied = Played.Any(p => p.Clip == reply);
                }
                Check("spoken to, it answers with a reply", replied);

                Played.Clear();
                mimic._copy._voice.Stop();
                var own = new Clip { Owner = player.steamID, Number = 1, Seconds = sound.Seconds, Sound = sound.Sound, Scene = sound.Scene, Witnesses = new int[0] };
                VoiceNet.Instance.Play(mimic, own);
                yield return new WaitForSecondsRealtime(0.4f);
                Check("a living player hears their own voice", mimic._copy.Speaking);
                yield return null;
                var capture = FindObjectsByType<VoiceCapture>(FindObjectsInactive.Include, FindObjectsSortMode.None).FirstOrDefault() ?? Resources.FindObjectsOfTypeAll<VoiceCapture>()[0];
                Check("what the microphone picks up of it is not a new phrase", capture.Echo(Time.time - 0.2f, Time.time) && !capture.Echo(Time.time - 500f, Time.time - 499f));

                // Two players side by side: it runs the first time only.
                var cat = StandIn(player, "cat", player.transform.position + player.transform.right * 1.5f, false, 902);
                Check("it has not run from anybody yet", !mimic._actor._fled);
                mimic._actor._beside = 0f; // the time next to the player so far, or it transforms before it sees them
                mimic._actor.Drop();
                end = Time.time + 40f;
                while (mimic._actor.Now != Actor.Phase.Flee && Time.time < end) { cat.transform.position = player.transform.position + player.transform.right * 1.5f; Send(mimic, player); yield return null; }
                float near = mimic.DistanceTo(player), far = near;
                Check($"two players together: it runs away (from {near:0} m)", mimic._actor.Now == Actor.Phase.Flee);
                end = Time.time + 35f;
                float ran = Time.time;
                while (mimic._actor.Now == Actor.Phase.Flee && Time.time < end) { far = Mathf.Max(far, mimic.DistanceTo(player)); yield return null; }
                Check($"and stops after {Time.time - ran:0} s, {far:0} m away", mimic._actor.Now != Actor.Phase.Flee && far > near + 5f);
                Check("after that the others do not matter", mimic._actor.Alone());
                Check("it looks like one of the two", mimic.Copies(player) || mimic.Copies(cat));
                Check("and does not avoid that one", !mimic.OriginalIsClose(1000f));
                bool again = false;

                Plugin.TransformAfter.Value = 5f;
                end = Time.time + 90f;
                while (!mimic.Body.Revealed && Time.time < end) { again |= mimic._actor.Now == Actor.Phase.Flee; Send(mimic, player); yield return null; }
                Check($"it transforms next to both players, {Vector3.Distance(cat.transform.position, player.transform.position):0.0} m apart", mimic.Body.Revealed && !again);
                cat.isDisabled = true;
                Plugin.TransformAfter.Value = 20f;
                mimic.Wear(_bee);
                while (mimic.Body.Now == MimicEnemy.State.Reveal) yield return null;
                Played.Clear();
                sounded = false;
                end = Time.time + 30f;
                while (Time.time < end) { sounded |= mimic._copy != null && mimic._copy.Speaking; yield return null; }
                Check($"the monster goes on with the voice ({Played.Count} phrases in 30 s: {string.Join(", ", Played.Select(p => p.Clip.Number))}), chasing {mimic.Body.Chasing}, voice {mimic._broken:0.0}",
                    Played.Count >= 3 && Played.Count <= 12 && Played.All(p => p.Clip.Owner == "bee") && sounded && mimic._broken < 0.7f);
                Played.Clear();
                VoiceNet.Instance.Play(mimic, own);
                sounded = false;
                end = Time.time + 1f;
                while (Time.time < end) { sounded |= mimic._copy.Speaking && mimic._copy._voice.clip.name.EndsWith(" 1"); yield return null; }
                Check("now also to the player it belongs to", sounded);

                // Nobody left to chase: it walks around and calls.
                player.isDisabled = true;
                yield return new WaitForSecondsRealtime(1f);
                foreach (var clip in Clips("bee")) clip.LastUsed = -9999f;
                Played.Clear();
                yield return new WaitForSecondsRealtime(22f);
                Check($"with nobody in sight it calls ({string.Join(", ", Played.Select(p => p.Clip.Number + " " + p.Clip.Scene.Lately))}), chasing {mimic.Body.Chasing}",
                    !mimic.Body.Chasing && Played.Count >= 2 && Played.Any(p => (p.Clip.Scene.Lately & (Cue.Alone | Cue.Hurt)) != 0));
                // Every monster comes out once and hunts for some seconds. Errors show up in the log.
                player.isDisabled = false;
                string chosen = Plugin.OnlyForm.Value;
                Check($"thirteen monsters ({string.Join(", ", MimicEnemy.Forms)})", MimicEnemy.Forms.Length == 13);
                yield return Blow(player, mimic);
                yield return Knock(player, mimic);
                yield return Killed(player, mimic);
                yield return Home(player, mimic);
                foreach (var form in Environment.GetEnvironmentVariable("BV_SHORT") == null ? MimicEnemy.Forms : new string[0])
                {
                    Plugin.OnlyForm.Value = form;
                    Appear(mimic.Body);
                    yield return new WaitForSecondsRealtime(1f);
                    mimic.Wear(_bee);
                    yield return new WaitForSecondsRealtime(0.5f);
                    float began = Time.time;
                    mimic.Body.Enter(MimicEnemy.State.Reveal);
                    while (mimic.Body.Now == MimicEnemy.State.Reveal && Time.time < began + 20f) yield return null;
                    float took = Time.time - began;
                    int frames = Time.frameCount;
                    float real = Time.realtimeSinceStartup;
                    yield return new WaitForSecondsRealtime(5f);
                    float each = 1000f * (Time.realtimeSinceStartup - real) / Mathf.Max(1, Time.frameCount - frames);
                    Check($"monster {form}: out after {took:0.0} s, {each:0} ms per frame", mimic.Body.Revealed && MimicEnemy.Forms[mimic.Body.Form] == form && took < 19f);
                }
                Plugin.OnlyForm.Value = chosen;

                Plugin.ShareMyVoice.Value = false;
                yield return new WaitForSecondsRealtime(1f);
                yield return Say(microphone, 1);
                Check("nothing is recorded after sharing was turned off", Memory.Count(player.steamID) == 0);
                Plugin.ShareMyVoice.Value = true;
                VoiceNet.Instance.Forget();
                Check("nothing is left after the match", Memory._clips.Count == 0 && VoiceNet.Instance._all.Count == 0);
            }

            /// <summary>
            /// When the game takes a monster away, nothing of it stays: no body, no sound, no blow. Next to a door, as host and,
            /// with only the messages that a joined player gets, as one of the others.
            /// </summary>
            private IEnumerator Leaves(PlayerAvatar player)
            {
                float end = Time.time + 60f;
                while (Mimic.All.Count == 0 && Time.time < end) yield return null;
                var mimic = Mimic.All.FirstOrDefault();
                Check("there is a mimic to take away", mimic);
                if (!mimic) yield break;
                var body = mimic.Body;
                var parent = body.Enemy.EnemyParent;
                string chosen = Plugin.OnlyForm.Value;
                var door = FindObjectsByType<PhysGrabHinge>(FindObjectsSortMode.None).OrderBy(d => Vector3.Distance(d.transform.position, player.transform.position)).FirstOrDefault();
                foreach (var form in MimicEnemy.Forms)
                {
                    Plugin.OnlyForm.Value = form;
                    foreach (bool host in new[] { true, false })
                    {
                        Appear(body);
                        parent.SpawnedTimer = 600f;
                        yield return new WaitForSecondsRealtime(0.5f);
                        if (door) body.Enemy.EnemyTeleported(door.transform.position);
                        yield return new WaitForSecondsRealtime(0.5f);
                        if (host) body.Enter(MimicEnemy.State.Reveal);
                        else body.Receive((byte)MimicEnemy.State.Reveal, body.Form, 4, player, 0f);
                        yield return new WaitForSecondsRealtime(2f);
                        var monster = body._monster;
                        bool there = Shown(monster);
                        if (host) { body.Enemy.CurrentState = EnemyState.Despawn; body._goneAt = Time.time - 1f; }
                        else AccessTools.Method(typeof(EnemyParent), "DespawnRPC").Invoke(parent, new object[] { default(Photon.Pun.PhotonMessageInfo) });
                        yield return new WaitForSecondsRealtime(1f);
                        bool sound = monster.GetComponentsInChildren<AudioSource>(true).Any(a => a.isPlaying);
                        Check($"{form}, {(host ? "host" : "joined")}: there {there}, gone {!parent.Spawned}, still visible {Shown(monster)}, still heard {sound}", there && !parent.Spawned && !Shown(monster) && !sound);
                        monster.Hide();
                    }
                }
                Plugin.OnlyForm.Value = chosen;
                Appear(body);
                Check("it can come back", parent.Spawned && !body.Revealed && body.Now == MimicEnemy.State.Calm);
            }

            // As the game's SpawnRPC and OnSpawn do it, without the search for a free place, which often fails here.
            private static void Appear(MimicEnemy body)
            {
                var parent = body.Enemy.EnemyParent;
                parent.EnableObject.SetActive(false);
                body.Enemy.Health.OnSpawn();
                parent.Spawned = true;
                parent.SpawnedTimer = 600f;
                parent.EnableObject.SetActive(true);
                body.Enemy.CurrentState = EnemyState.Roaming;
                body.Revealed = false;
                body.Now = MimicEnemy.State.Calm;
                body.Form = (byte)Mathf.Max(0, Array.IndexOf(MimicEnemy.Forms, Plugin.OnlyForm.Value));
                body._mimic.OnSpawn();
            }

            /// <summary>From many places: it gets out of sight and changes its look.</summary>
            private IEnumerator Flights(PlayerAvatar player, Mimic mimic)
            {
                var cat = StandIn(player, "cat", player.transform.position + player.transform.right * 1.5f, false, 902);
                var far = StandIn(player, "far", player.transform.position + Vector3.up * 200f, false, 903);
                for (int i = 0; i < 8; i++)
                {
                    Appear(mimic.Body);
                    yield return new WaitForSecondsRealtime(0.5f);
                    var points = SemiFunc.LevelPointGetWithinDistance(player.transform.position, 2f, 9f);
                    if (points != null && points.Count > 0) mimic.Body.Enemy.EnemyTeleported(points[UnityEngine.Random.Range(0, points.Count)].transform.position);
                    mimic.Wear(far);
                    mimic._actor._fled = false;
                    mimic._actor._witnesses.Clear();
                    mimic._actor._witnesses.AddRange(new[] { player, cat });
                    mimic._actor.Run();
                    float began = Time.time;
                    while ((mimic._actor.Now == Actor.Phase.Flee || mimic._actor._changeLater) && Time.time < began + 60f) yield return null;
                    Check($"flight {i}: another look after {Time.time - began:0} s, {mimic.DistanceTo(player):0} m away", mimic.Copies(player) || mimic.Copies(cat));
                }
                GameDirector.instance.PlayerList.Remove(cat);
                GameDirector.instance.PlayerList.Remove(far);
                Destroy(cat.transform.parent.gameObject);
                Destroy(far.transform.parent.gameObject);
            }

            /// <summary>What a dead one leaves, and what the game's orbs are worth.</summary>
            private IEnumerator Killed(PlayerAvatar player, Mimic mimic)
            {
                var assets = AssetManager.instance;
                foreach (var (name, orb) in new[] { ("small", assets.enemyValuableSmall), ("medium", assets.enemyValuableMedium), ("big", assets.enemyValuableBig) })
                {
                    var value = orb.GetComponent<ValuableObject>().valuePreset;
                    Log.LogInfo($"TEST orb {name}: {orb.name}, {value.valueMin} to {value.valueMax}");
                }
                Appear(mimic.Body);
                var parent = mimic.Body.Enemy.EnemyParent;
                yield return new WaitForSecondsRealtime(1f);
                AccessTools.Field(typeof(EnemyParent), "valuableSpawnTimer").SetValue(parent, 10f);
                var before = FindObjectsByType<ValuableObject>(FindObjectsSortMode.None).ToList();
                mimic.Body.Enemy.Health.Hurt(99999, Vector3.up);
                yield return new WaitForSecondsRealtime(3f);
                var left = FindObjectsByType<ValuableObject>(FindObjectsSortMode.None).Where(v => !before.Contains(v)).ToList();
                Check($"it leaves two orbs: {string.Join(", ", left.Select(v => v.name + " " + v.dollarValueOriginal))}", !parent.Spawned && left.Count == 2 && left.Count(v => v.name.StartsWith(assets.enemyValuableMedium.name)) == 1 && left.Count(v => v.name.StartsWith(assets.enemyValuableSmall.name)) == 1);
                Check("it is still one of the big monsters", parent.difficulty == EnemyParent.Difficulty.Difficulty3);
            }

            /// <summary>Everything is collected: it goes to the truck and waits there.</summary>
            private IEnumerator Home(PlayerAvatar player, Mimic mimic)
            {
                for (int round = 0; round < (Environment.GetEnvironmentVariable("BV_LEAVES") == "2" ? 8 : 1); round++) yield return HomeOnce(mimic);
            }

            private IEnumerator HomeOnce(Mimic mimic)
            {
                Appear(mimic.Body);
                var places = SemiFunc.LevelPointsGetAll().Where(p => p && !p.Truck).ToList();
                mimic.Body.Enemy.EnemyTeleported(places[UnityEngine.Random.Range(0, places.Count)].transform.position);
                yield return new WaitForSecondsRealtime(1f);
                int chance = Plugin.TruckChance.Value;
                Plugin.TruckChance.Value = 100;
                mimic._actor._truck = mimic._actor._waiting = false;
                RoundDirector.instance.allExtractionPointsCompleted = true;
                float end = Time.time + 170f;
                float note = 0f;
                while (!mimic._actor._waiting && Time.time < end)
                {
                    if (Time.time > note) { note = Time.time + 5f; Log.LogInfo($"TEST way {mimic._actor.Now}, at {mimic.transform.position}, body {mimic.Body.Anchor.position}, agent {mimic.Body.Enemy.NavMeshAgent.Agent.nextPosition}, speed {mimic.Body.Enemy.NavMeshAgent.Agent.velocity.magnitude:0.0}, stunned {mimic.Body.Enemy.IsStunned()}, {mimic.Body.Now}"); }
                    yield return null;
                }
                var truck = LevelGenerator.Instance.LevelPathTruck.transform.position;
                Log.LogInfo($"TEST truck {truck}, spot {mimic._actor._spot}, mimic {mimic.transform.position}, body {mimic.Body.Anchor.position}, waiting after {Time.time - end + 170f:0} s");
                // Now and then its body hangs on the edge of the ramp too far away. Then it has to give up instead of walking on the spot.
                bool there = mimic._actor.Now == Actor.Phase.Truck && mimic._actor._waiting;
                Check($"it waits at the truck or gives up ({(there ? "waits" : "gave up")}, {mimic._actor.Now}, {Vector3.Distance(truck, mimic.transform.position):0.0} m)", (there || mimic._actor.Now != Actor.Phase.Truck) && !mimic.Body.Revealed);
                RoundDirector.instance.allExtractionPointsCompleted = false;
                Plugin.TruckChance.Value = chance;
            }

            private static bool Shown(Component monster) => monster && monster.GetComponentsInChildren<Renderer>().Any(r => r.enabled && !(r is ParticleSystemRenderer));

            /// <summary>Medium and heavy objects knock it down, light ones do not. In disguise it falls first and changes after that.</summary>
            private IEnumerator Knock(PlayerAvatar player, Mimic mimic)
            {
                var things = FindObjectsOfType<ValuableObject>().Where(v => v.physAttributePreset && v.GetComponent<PhysGrabObject>() && !v.name.Contains("Potion")).ToList(); // potions have effects of their own
                Log.LogInfo("TEST weights " + string.Join(", ", things.GroupBy(v => v.volumeType + " " + v.physAttributePreset.mass).OrderBy(g => g.Key).Select(g => g.Key + " x" + g.Count())));
                foreach (bool revealed in new[] { false, true })
                    foreach (bool heavy in new[] { false, true })
                    {
                        var thing = things.Where(v => v && heavy == v.physAttributePreset.mass >= 2f && v.volumeType <= ValuableVolume.Type.Big).OrderByDescending(v => heavy ? -v.physAttributePreset.mass : v.physAttributePreset.mass).FirstOrDefault();
                        if (!thing) { Log.LogInfo($"TEST no {(heavy ? "heavy" : "light")} object here"); continue; }
                        things.Remove(thing);
                        float mass = thing.physAttributePreset.mass;
                        string what = $"{(revealed ? "monster" : "disguise")}, {thing.name} {mass}";
                        Appear(mimic.Body);
                        yield return new WaitForSecondsRealtime(1f);
                        if (revealed)
                        {
                            mimic.Body.Struck(player);
                            float limit = Time.time + 25f;
                            while (mimic.Body.Now != MimicEnemy.State.Hunt && Time.time < limit) yield return null;
                        }
                        var body = mimic.Body.Enemy.Rigidbody.physGrabObject;
                        var grab = thing.GetComponent<PhysGrabObject>();
                        bool down = false, hit = false;
                        float tilt = 0f;
                        int health = mimic.Body.Enemy.Health.healthCurrent;
                        for (int go = 0; go < 6 && !hit; go++)
                        {
                            var side = mimic.Body.Anchor.forward;
                            if (Physics.Raycast(body.centerPoint, side, 2.2f, LayerMask.GetMask("Default"))) side = -side;
                            grab.Teleport(body.centerPoint + side * 2f + Vector3.up * 0.3f, thing.transform.rotation);
                            yield return new WaitForSecondsRealtime(0.4f);
                            if (!thing) break;
                            grab.lastPlayerGrabbing = player;
                            grab.grabbedTimer = 3f;
                            grab.rb.position = body.centerPoint + side * 1.8f + Vector3.up * 0.3f;
                            grab.rb.linearVelocity = -side * 11f;
                            float until = Time.time + 1.2f;
                            while (Time.time < until && !hit) { hit = mimic.Body.Enemy.Health.healthCurrent < health; yield return null; }
                        }
                        bool early = false;
                        float end = Time.time + 1.6f, picture = Time.time + 1f;
                        while (hit && Time.time < end)
                        {
                            down |= mimic.Body.Enemy.IsStunned();
                            early |= !revealed && down && mimic.Body.Enemy.IsStunned() && mimic.Body.Revealed;
                            tilt = Mathf.Max(tilt, Vector3.Angle(Vector3.up, mimic.Body.Anchor.up));
                            if (Time.time > picture && down && Environment.GetEnvironmentVariable("BV_SHOTS") is string where)
                            {
                                picture = float.MaxValue;
                                var from = Enumerable.Range(0, 12).Select(n => Quaternion.Euler(0f, n * 30f, 0f) * new Vector3(0f, 1.4f, 2.4f)).OrderBy(v => Physics.SphereCastAll(body.centerPoint, 0.3f, v, 2.8f).Count(h => !h.collider.isTrigger && h.rigidbody != body.rb)).First();
                                ShootFrom(body.centerPoint + from, body.centerPoint, Path.Combine(where, $"knock-{(revealed ? mimic.Body.Form.ToString() : "disguise")}.png"));
                            }
                            yield return null;
                        }
                        Check($"an object hits it ({what})", hit);
                        if (!hit) continue;
                        Check($"{(heavy ? "it falls" : "it does not fall")} ({what}, {tilt:0} degrees)", down == heavy && (!heavy || tilt > 35f));
                        if (revealed) continue;
                        Check("it does not change while it lies there", !early);
                        end = Time.time + 8f;
                        while (!mimic.Body.Revealed && Time.time < end) yield return null;
                        Check("it changes after that", mimic.Body.Revealed);
                    }
            }

            /// <summary>Pictures of every monster while it is knocked down.</summary>
            private IEnumerator Lying(PlayerAvatar player, Mimic mimic)
            {
                foreach (var form in MimicEnemy.Forms)
                {
                    Plugin.OnlyForm.Value = form;
                    Appear(mimic.Body);
                    yield return new WaitForSecondsRealtime(0.5f);
                    mimic.Body.Struck(player);
                    float limit = Time.time + 25f;
                    while (mimic.Body.Now != MimicEnemy.State.Hunt && Time.time < limit) yield return null;
                    var body = mimic.Body.Enemy.Rigidbody.physGrabObject;
                    yield return new WaitForSecondsRealtime(0.6f);
                    Log.LogInfo($"TEST before: timer {mimic.Body.Enemy.StateStunned.stunTimer}, off {mimic.Body.Enemy.StateStunned.overrideDisableTimer}, teleported {mimic.Body.Enemy.TeleportedTimer}, waited {Time.time - limit + 25f:0.0}, {mimic.Body.Now}");
                    mimic.Body.Enemy.StateStunned.Set(3f);
                    yield return new WaitForSecondsRealtime(0.1f);
                    body.rb.AddTorque(mimic.Body.Anchor.right * 6f, ForceMode.VelocityChange);
                    yield return new WaitForSecondsRealtime(1.5f);
                    Log.LogInfo($"TEST stun {form}: timer {mimic.Body.Enemy.StateStunned.stunTimer}, off {mimic.Body.Enemy.StateStunned.overrideDisableTimer}, teleported {mimic.Body.Enemy.TeleportedTimer}, waited {Time.time - limit + 25f:0.0}, state {mimic.Body.Enemy.CurrentState}");
                    Check($"{form} lies ({Vector3.Angle(Vector3.up, mimic.Body.Anchor.up):0} degrees, {mimic.Body.Now})", mimic.Body.Now == MimicEnemy.State.Stunned);
                    if (!(Environment.GetEnvironmentVariable("BV_SHOTS") is string where)) continue;
                    yield return new WaitForEndOfFrame();
                    var from = Enumerable.Range(0, 12).Select(n => Quaternion.Euler(0f, n * 30f, 0f) * new Vector3(0f, 1.6f, 3f)).OrderBy(v => Physics.SphereCastAll(body.centerPoint, 0.3f, v, 3.4f).Count(h => !h.collider.isTrigger && h.rigidbody != body.rb)).First();
                    ShootFrom(body.centerPoint + from, body.centerPoint, Path.Combine(where, $"{form}-a.png"));
                    mimic.Body._monster.transform.rotation = Quaternion.Euler(0f, mimic.Body.Anchor.eulerAngles.y, 0f);
                    ShootFrom(body.centerPoint + from, body.centerPoint, Path.Combine(where, $"{form}-b.png"));
                }
                Plugin.OnlyForm.Value = "random";
            }

            private static void ShootFrom(Vector3 from, Vector3 to, string path)
            {
                if (string.IsNullOrEmpty(path)) return;
                var texture = new RenderTexture(640, 480, 24);
                var holder = new GameObject("shot");
                var camera = holder.AddComponent<Camera>();
                var lamp = holder.AddComponent<Light>();
                lamp.type = LightType.Point; lamp.range = 8f; lamp.intensity = 2f;
                holder.transform.position = from;
                holder.transform.LookAt(to);
                camera.nearClipPlane = 0.05f;
                camera.targetTexture = texture;
                camera.Render();
                RenderTexture.active = texture;
                var image = new Texture2D(640, 480, TextureFormat.RGB24, false);
                image.ReadPixels(new Rect(0, 0, 640, 480), 0, 0);
                RenderTexture.active = null;
                File.WriteAllBytes(path, image.EncodeToPNG());
                Destroy(image);
                camera.targetTexture = null;
                texture.Release();
                Destroy(holder);
            }

            /// <summary>Who hits it finds out. A trap or another monster does not.</summary>
            private IEnumerator Blow(PlayerAvatar player, Mimic mimic)
            {
                Appear(mimic.Body);
                yield return new WaitForSecondsRealtime(1f);
                var holder = new GameObject("hit");
                holder.SetActive(false);
                var hit = holder.AddComponent<HurtCollider>();
                hit.enemyDamage = 1;
                hit.enemyKill = false;
                var strike = AccessTools.Method(typeof(HurtCollider), "EnemyHurt");
                strike.Invoke(hit, new object[] { mimic.Body.Enemy });
                yield return new WaitForSecondsRealtime(1f);
                Check("a blow that is not a player's does not expose it", !mimic.Body.Revealed);
                hit.playerCausingHurt = player;
                strike.Invoke(hit, new object[] { mimic.Body.Enemy });
                float end = Time.time + 6f;
                while (!mimic.Body.Revealed && Time.time < end) yield return null;
                Check($"a player's blow exposes it ({Time.time - end + 6f:0.0} s)", mimic.Body.Revealed && mimic.Body.Target == player);
                Destroy(holder);

                var weapon = new GameObject("weapon");
                weapon.SetActive(false);
                var melee = weapon.AddComponent<ItemMelee>();
                var edge = weapon.AddComponent<HurtCollider>();
                edge.playerDamage = 0;
                AccessTools.Field(typeof(ItemMelee), "hurtCollider").SetValue(melee, edge);
                melee.swingLogicOnly = true;
                melee.ActivateHitbox();
                Check($"the mod does not change what a melee weapon does to a friend ({edge.playerDamage})", edge.playerDamage == 0);
                Destroy(weapon);

                int before = Plugin.MonsterDamage.Value;
                Plugin.MonsterDamage.Value = 50;
                Check("half the damage", Rules.Scaled(30) == 15 && Rules.Scaled(1) == 1);
                Plugin.MonsterDamage.Value = 0;
                Check("no damage", Rules.Scaled(30) == 0);
                Plugin.MonsterDamage.Value = before;
                Check("the usual damage", Rules.Scaled(30) == 30);
            }

            /// <summary>The level's own enemies, among them a second mimic, would mix up the results. The one that is tested stays.</summary>
            private IEnumerator Only(EnemyParent parent)
            {
                while (parent)
                {
                    foreach (var other in EnemyDirector.instance.enemiesSpawned.ToList()) if (other && other != parent && other.Spawned) other.Despawn();
                    parent.SpawnedTimer = 600f;
                    yield return new WaitForSecondsRealtime(0.5f);
                }
            }

            private PlayerAvatar StandIn(PlayerAvatar player, string name, Vector3 at, bool dead, int view)
            {
                var holder = new GameObject(name);
                holder.SetActive(false);
                var copy = Instantiate(player.gameObject, holder.transform).GetComponent<PlayerAvatar>();
                copy.transform.position = at;
                copy.playerName = name;
                copy.steamID = name;
                copy.isDisabled = dead;
                AccessTools.Field(typeof(Photon.Pun.PhotonView), "viewIdField").SetValue(copy.photonView, view);
                GameDirector.instance.PlayerList.Add(copy);
                return copy;
            }

            // Singleplayer has no Photon room. The offline one has a host and a player number, and the mod records only inside a room.
            private IEnumerator Room(PlayerAvatar player)
            {
                Photon.Pun.PhotonNetwork.OfflineMode = true;
                Photon.Pun.PhotonNetwork.CreateRoom("test");
                yield return new WaitForSecondsRealtime(2f);
                player.photonView.OwnerActorNr = Photon.Pun.PhotonNetwork.LocalPlayer.ActorNumber;
                Log.LogInfo($"TEST room={Photon.Pun.PhotonNetwork.CurrentRoom?.Name} me={Photon.Pun.PhotonNetwork.LocalPlayer.ActorNumber} master={Photon.Pun.PhotonNetwork.MasterClient?.ActorNumber} owner={player.photonView.OwnerActorNr}/{player.photonView.Owner?.ActorNumber}");
            }

            /// <summary>Feeds recordings to the game's own microphone class in real time, 20 ms at a time, with a little noise.</summary>
            private class Microphone
            {
                private readonly System.Collections.Concurrent.ConcurrentQueue<float[]> _say = new System.Collections.Concurrent.ConcurrentQueue<float[]>();
                internal volatile bool Busy;
                internal volatile bool Stop;

                internal void Start() => new System.Threading.Thread(Run) { IsBackground = true }.Start();

                internal void Say(string file) { Busy = true; _say.Enqueue(Read48k(file)); }

                private void Run()
                {
                    var processor = new PlayerVoiceChat.LocalVoicePlaybackProcessor(48000, 1, 960, null, false);
                    var random = new System.Random(1);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    float[] now = null;
                    int at = 0, after = 0;
                    for (long frame = 0; !Stop; frame++)
                    {
                        while (clock.ElapsedMilliseconds < frame * 20) System.Threading.Thread.Sleep(2);
                        if (now == null && _say.TryDequeue(out now)) at = 0;
                        var data = new float[960];
                        for (int i = 0; i < 960; i++) data[i] = (float)(random.NextDouble() - 0.5) * 0.004f + (now != null && at + i < now.Length ? now[at + i] * 0.7f : 0f);
                        if (now != null) { at += 960; after = 25; if (at >= now.Length) { now = null; Busy = !_say.IsEmpty; } }
                        else if (after > 0) after--;
                        processor.ProcessedFrame(data, now != null || after > 0); // the game closes the microphone half a second after the voice
                    }
                }

                private static float[] Read48k(string file)
                {
                    var bytes = File.ReadAllBytes(file);
                    int rate = BitConverter.ToInt32(bytes, 24), at = 12;
                    while (System.Text.Encoding.ASCII.GetString(bytes, at, 4) != "data") at += 8 + BitConverter.ToInt32(bytes, at + 4);
                    int count = Math.Min(BitConverter.ToInt32(bytes, at + 4), bytes.Length - at - 8) / 2;
                    var result = new float[(int)(count * 48000L / rate)];
                    for (int i = 0; i < result.Length; i++)
                    {
                        double p = (double)i * rate / 48000; int a = (int)p, b = Math.Min(a + 1, count - 1); float t = (float)(p - a);
                        result[i] = (BitConverter.ToInt16(bytes, at + 8 + a * 2) * (1 - t) + BitConverter.ToInt16(bytes, at + 8 + b * 2) * t) / 32768f;
                    }
                    return result;
                }
            }

            private static LevelPoint NearestPoint(PlayerAvatar player) =>
                SemiFunc.LevelPointsGetAll().Where(p => p && !p.Truck).OrderBy(p => Vector3.Distance(p.transform.position, player.transform.position)).FirstOrDefault();

        }
    }
}

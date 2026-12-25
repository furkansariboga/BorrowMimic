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
            var host = new GameObject("AutoTest") { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(host);
            host.AddComponent<Runner>().Log = Logger;
        }

        private static bool Skip() => false;
        private static int _hurts; // another monster may really hit the mimic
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

                var microphone = new Microphone();
                microphone.Start();
                yield return Speaking(player, microphone);
                yield return Wire(player);
                yield return Mimics(player, microphone);
                microphone.Stop = true;
                Log.LogInfo(_failed == 0 ? "TEST all passed" : $"TEST {_failed} FAILED");
                Log.LogInfo("TEST done");
                yield return new WaitForSecondsRealtime(2f);
                Application.Quit();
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
                Check("a living player does not hear their own voice", !mimic._copy.Speaking || Played.Count > 1);

                Plugin.TransformAfter.Value = 5f;
                end = Time.time + 60f;
                while (!mimic.Body.Revealed && Time.time < end) { Send(mimic, player); yield return null; }
                Check("it transforms", mimic.Body.Revealed);
                Plugin.TransformAfter.Value = 20f;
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
                foreach (var form in MimicEnemy.Forms)
                {
                    Plugin.OnlyForm.Value = form;
                    mimic.Body.OnSpawn();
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

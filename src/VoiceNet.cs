using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ExitGames.Client.Photon;
using Photon.Pun;
using Photon.Realtime;
using REPOLib.Modules;
using UnityEngine;

namespace BorrowMimic
{
    /// <summary>
    /// Network messages. A phrase travels once, from the PC of the player who said it to everybody else, in small pieces
    /// that do not disturb the game's own traffic. After that the host only names the phrase that a mimic says.
    /// </summary>
    internal class VoiceNet : MonoBehaviour
    {
        private const int PieceSize = 6000;
        private const int MaxPieces = 8;
        private const float PieceInterval = 0.5f; // 12 KB per second at most
        private const int SoundBits = 24000; // per second
        private const int MaxWitnesses = 32;

        internal static VoiceNet Instance;

        /// <summary>What the players have said in this match.</summary>
        internal readonly Memory Memory = new Memory();

        private class Incoming { internal byte[][] Pieces; internal int Missing; }

        private struct Piece { internal object[] Content; internal RaiseEventOptions To; }

        private readonly Dictionary<string, Incoming> _incoming = new Dictionary<string, Incoming>();
        private readonly Queue<Piece> _outgoing = new Queue<Piece>();
        private NetworkedEvent _data, _disguise, _speak, _talking, _pose, _state, _forget;
        // Packing and unpacking sound take some milliseconds, so other threads do them. Update takes the results in the order of the requests.
        private readonly Queue<(Task<byte[]> Work, Action<byte[]> Then)> _packing = new Queue<(Task<byte[]>, Action<byte[]>)>();
        private readonly Queue<(Task<short[]> Work, Action<short[]> Then)> _unpacking = new Queue<(Task<short[]>, Action<short[]>)>();
        private float _timer;
        private string _room;

        // Host only: every phrase in the order it arrived, for players who join later.
        private readonly List<Clip> _all = new List<Clip>();
        private readonly Dictionary<int, int> _caughtUp = new Dictionary<int, int>(); // actor number, phrases of _all they were sent

        private readonly Dictionary<string, int> _owners = new Dictionary<string, int>(); // steam id, actor number
        private float _rollCall;

        private void Awake()
        {
            Instance = this;
            _data = new NetworkedEvent("BorrowMimic.Data", OnData);
            _disguise = new NetworkedEvent("BorrowMimic.Disguise", OnDisguise);
            _speak = new NetworkedEvent("BorrowMimic.Speak", OnSpeak);
            _talking = new NetworkedEvent("BorrowMimic.Talking", OnTalking);
            _pose = new NetworkedEvent("BorrowMimic.Pose", OnPose);
            _state = new NetworkedEvent("BorrowMimic.State", OnState);
            _forget = new NetworkedEvent("BorrowMimic.Forget", OnForget);
            _rules = new NetworkedEvent("BorrowMimic.Rules", OnRules);
        }

        private void Update()
        {
            string room = PhotonNetwork.InRoom ? PhotonNetwork.CurrentRoom.Name : null;
            if (room != _room)
            {
                _room = room;
                Forget();
            }
            // Back in the lobby: the match is over, and so is everything that was said in it.
            bool lobby = RunManager.instance && SemiFunc.RunIsLobbyMenu();
            if (lobby && !_lobby) Forget();
            _lobby = lobby;
            if (room != null) RollCall();
            Finish(_packing);
            Finish(_unpacking);
            _timer -= Time.unscaledDeltaTime;
            if (_timer > 0f) return;
            if (_outgoing.Count == 0) CatchUp();
            if (_outgoing.Count == 0) return;
            _timer = PieceInterval;
            var piece = _outgoing.Dequeue();
            _data.RaiseEvent(piece.Content, piece.To, SendOptions.SendReliable);
        }

        private bool _lobby;

        private static void Finish<T>(Queue<(Task<T> Work, Action<T> Then)> queue)
        {
            while (queue.Count > 0 && queue.Peek().Work.IsCompleted)
            {
                var (work, then) = queue.Dequeue();
                if (work.IsFaulted) Plugin.Log.LogWarning("Dropped a bad voice packet: " + work.Exception.InnerException?.Message);
                else then(work.Result);
            }
        }

        private void Forget()
        {
            _packing.Clear();
            _unpacking.Clear();
            Memory.Clear();
            _incoming.Clear();
            _outgoing.Clear();
            _all.Clear();
            _caughtUp.Clear();
            _owners.Clear();
        }

        private NetworkedEvent _rules;
        private float _nextRules;

        /// <summary>Host only: now and then, so that players who join later know them, too.</summary>
        private void SendRules()
        {
            if (!PhotonNetwork.IsMasterClient || Time.unscaledTime < _nextRules) return;
            _nextRules = Time.unscaledTime + 10f;
            _rules.RaiseEvent(new object[] { Rules.MonsterDamage }, NetworkingEvents.RaiseOthers, SendOptions.SendReliable);
        }

        private void OnRules(EventData e)
        {
            if (FromHost(e) && e.CustomData is object[] c && c.Length == 1 && c[0] is int monster) Rules.Receive(monster);
        }

        /// <summary>Learns who is in the room, and drops the voice of everybody who has left.</summary>
        private void RollCall()
        {
            _rollCall -= Time.unscaledDeltaTime;
            if (_rollCall > 0f) return;
            _rollCall = 1f;
            if (!GameDirector.instance) return;
            foreach (var player in SemiFunc.PlayerGetAll())
                if (player && !string.IsNullOrEmpty(player.steamID) && player.photonView && player.photonView.Owner != null) _owners[player.steamID] = player.photonView.OwnerActorNr;
            if (!SemiFunc.IsMultiplayer()) return;
            SendRules();
            var here = new HashSet<int>();
            foreach (var one in PhotonNetwork.PlayerList) here.Add(one.ActorNumber);
            foreach (var gone in _owners.Where(o => !here.Contains(o.Value)).Select(o => o.Key).ToList())
            {
                _owners.Remove(gone);
                Drop(gone);
            }
            if (!PhotonNetwork.IsMasterClient) return;
            foreach (int actor in _caughtUp.Keys.Where(a => !here.Contains(a)).ToList()) _caughtUp.Remove(actor);
            foreach (int actor in here)
                if (actor != PhotonNetwork.LocalPlayer.ActorNumber && !_caughtUp.ContainsKey(actor)) _caughtUp[actor] = _all.Count > 0 ? 0 : int.MaxValue;
        }

        // Host only: one old phrase for one late player, whenever nothing newer waits.
        private void CatchUp()
        {
            foreach (int actor in _caughtUp.Keys.ToList())
            {
                int next = _caughtUp[actor];
                if (next == int.MaxValue) continue;
                if (next >= _all.Count) { _caughtUp[actor] = int.MaxValue; continue; }
                _caughtUp[actor] = next + 1;
                if (_all[next] != null) Queue(_all[next], new RaiseEventOptions { TargetActors = new[] { actor } });
                return;
            }
        }

        private void Drop(string player)
        {
            Memory.Forget(player);
            // Counters point into the list, so entries are emptied and not removed.
            for (int i = 0; i < _all.Count; i++) if (_all[i]?.Owner == player) _all[i] = null;
            foreach (var key in _incoming.Keys.Where(k => k.Contains("|" + player + "|")).ToList()) _incoming.Remove(key);
            var rest = _outgoing.Where(p => (string)p.Content[0] != player).ToList();
            _outgoing.Clear();
            foreach (var piece in rest) _outgoing.Enqueue(piece);
            Plugin.Log.LogInfo("One player's voice was dropped.");
        }

        /// <summary>This player has turned sharing off: every PC drops the voice.</summary>
        internal void SendForgetMe() => _forget.RaiseEvent(true, NetworkingEvents.RaiseAll, SendOptions.SendReliable);

        private void OnForget(EventData e)
        {
            var player = SemiFunc.IsMultiplayer() ? _owners.FirstOrDefault(o => o.Value == e.Sender).Key : PlayerAvatar.instance ? PlayerAvatar.instance.steamID : null;
            if (player != null) Drop(player);
        }

        /// <summary>A phrase of the player on this PC.</summary>
        internal void ShareClip(Clip clip, short[] pcm) =>
            _packing.Enqueue((Task.Run(() => Audio.Pack(pcm, SoundBits)), sound =>
            {
                if (!Plugin.ShareMyVoice.Value) return; // turned off in the meantime
                clip.Sound = sound;
                Store(clip);
                if (SemiFunc.IsMultiplayer()) Queue(clip, NetworkingEvents.RaiseOthers);
            }));

        /// <summary>
        /// The host needs to hear this from the speaker: the game sends voice only to players in range,
        /// so the host's own copy of a distant player may look silent.
        /// </summary>
        internal void SendTalking(PlayerAvatar me, bool talking)
        {
            if (SemiFunc.IsMasterClientOrSingleplayer()) Mimic.Heard(me, talking);
            else _talking.RaiseEvent(talking, NetworkingEvents.RaiseMasterClient, SendOptions.SendReliable);
        }

        private void Store(Clip clip)
        {
            clip.At = Time.time;
            Memory.Add(clip);
            if (SemiFunc.IsMasterClientOrSingleplayer()) _all.Add(clip);
        }

        private void Queue(Clip clip, RaiseEventOptions to)
        {
            var bytes = Wrap(clip);
            int count = (bytes.Length + PieceSize - 1) / PieceSize;
            if (count > MaxPieces) return;
            for (int i = 0; i < count; i++)
            {
                var part = new byte[Math.Min(PieceSize, bytes.Length - i * PieceSize)];
                Buffer.BlockCopy(bytes, i * PieceSize, part, 0, part.Length);
                _outgoing.Enqueue(new Piece { Content = new object[] { clip.Owner, clip.Number, i, count, part }, To = to });
            }
        }

        // Scene, length in seconds, how many could hear it, who, sound.
        private static byte[] Wrap(Clip clip)
        {
            var bytes = new List<byte>(clip.Sound.Length + 64);
            clip.Scene.Write(bytes);
            bytes.AddRange(BitConverter.GetBytes(clip.Seconds));
            int witnesses = Math.Min(clip.Witnesses.Length, MaxWitnesses);
            bytes.Add((byte)witnesses);
            for (int i = 0; i < witnesses; i++) bytes.AddRange(BitConverter.GetBytes(clip.Witnesses[i]));
            bytes.AddRange(clip.Sound);
            return bytes.ToArray();
        }

        private static Clip Unwrap(string owner, int number, byte[] bytes)
        {
            int at = Scene.Size;
            var clip = new Clip { Owner = owner, Number = number, Scene = Scene.Read(bytes, 0), Seconds = BitConverter.ToSingle(bytes, at) };
            int witnesses = bytes[at + 4];
            if (!(clip.Seconds > 0f && clip.Seconds < 10f) || witnesses > MaxWitnesses) throw new FormatException("bad phrase");
            at += 5;
            clip.Witnesses = new int[witnesses];
            for (int i = 0; i < witnesses; i++, at += 4) clip.Witnesses[i] = BitConverter.ToInt32(bytes, at);
            clip.Sound = new byte[bytes.Length - at];
            Buffer.BlockCopy(bytes, at, clip.Sound, 0, clip.Sound.Length);
            if (clip.Sound.Length < 5) throw new FormatException("no sound");
            return clip;
        }

        private static bool FromHost(EventData e) =>
            !SemiFunc.IsMultiplayer() || (PhotonNetwork.MasterClient != null && e.Sender == PhotonNetwork.MasterClient.ActorNumber);

        private void OnData(EventData e)
        {
            try
            {
                var c = (object[])e.CustomData;
                string player = (string)c[0];
                int number = (int)c[1], index = (int)c[2], count = (int)c[3];
                var part = (byte[])c[4];
                if (count < 1 || count > MaxPieces || index < 0 || index >= count || part.Length > PieceSize) return;

                // A player can only hand in their own voice. The host passes on what late players have missed.
                var avatar = SemiFunc.PlayerAvatarGetFromSteamID(player);
                if (!avatar || !avatar.photonView || (avatar.photonView.OwnerActorNr != e.Sender && !FromHost(e))) return;

                string key = e.Sender + "|" + player + "|" + number;
                if (!_incoming.TryGetValue(key, out var item) || item.Pieces.Length != count)
                    _incoming[key] = item = new Incoming { Pieces = new byte[count][], Missing = count };
                if (item.Pieces[index] == null) item.Missing--;
                item.Pieces[index] = part;
                if (item.Missing > 0) return;
                _incoming.Remove(key);

                var all = new List<byte>(count * PieceSize);
                foreach (var p in item.Pieces) all.AddRange(p);
                Store(Unwrap(player, number, all.ToArray()));
            }
            catch (Exception ex) { Plugin.Log.LogWarning("Dropped a bad voice packet: " + ex.Message); }
        }

        // The host shows everything on its own mimic at once. Only the others need a message, and in singleplayer all view numbers are 0.
        internal void SendDisguise(int enemyView, int avatarView)
        {
            if (SemiFunc.IsMultiplayer()) _disguise.RaiseEvent(new object[] { enemyView, avatarView }, NetworkingEvents.RaiseOthers, SendOptions.SendReliable);
        }

        internal void SendSpeak(int enemyView, Clip clip, float wrong)
        {
            if (SemiFunc.IsMultiplayer()) _speak.RaiseEvent(new object[] { enemyView, clip.Owner, clip.Number, wrong }, NetworkingEvents.RaiseOthers, SendOptions.SendReliable);
        }

        /// <summary>Every PC: a mimic says this phrase. Everybody near hears it, also the player it belongs to.</summary>
        internal void Play(Mimic mimic, Clip clip)
        {
            _unpacking.Enqueue((Task.Run(() => Audio.Unpack(clip.Sound)), pcm => { if (mimic) mimic.Say(Audio.ToClip(pcm, "BorrowMimic " + clip.Number)); }));
        }

        private void OnDisguise(EventData e)
        {
            if (!FromHost(e) || !(e.CustomData is object[] c) || c.Length != 2 || !(c[0] is int enemy) || !(c[1] is int avatar)) return;
            Mimic.Find(enemy)?.SetVictim(SemiFunc.PlayerGetAll().FirstOrDefault(p => p && p.photonView.ViewID == avatar));
        }

        internal void SendPose(int enemyView, byte flags, int jumps, int carriedView, Vector3 under)
        {
            if (SemiFunc.IsMultiplayer()) _pose.RaiseEvent(new object[] { enemyView, flags, jumps, carriedView, under }, NetworkingEvents.RaiseOthers, SendOptions.SendReliable);
        }

        internal void SendState(int enemyView, byte state, byte form, byte motion, int targetView, float late)
        {
            if (SemiFunc.IsMultiplayer()) _state.RaiseEvent(new object[] { enemyView, state, form, motion, targetView, late }, NetworkingEvents.RaiseOthers, SendOptions.SendReliable);
        }

        private void OnState(EventData e)
        {
            if (!FromHost(e) || !(e.CustomData is object[] c) || c.Length != 6 || !(c[0] is int enemy) || !(c[1] is byte state) || !(c[2] is byte form) ||
                !(c[3] is byte motion) || !(c[4] is int target) || !(c[5] is float late)) return;
            Mimic.Find(enemy)?.Body.Receive(state, form, motion, target > 0 ? SemiFunc.PlayerGetAll().FirstOrDefault(p => p && p.photonView.ViewID == target) : null, late);
        }

        private void OnPose(EventData e)
        {
            if (!FromHost(e) || !(e.CustomData is object[] c) || c.Length != 5 ||
                !(c[0] is int enemy) || !(c[1] is byte flags) || !(c[2] is int jumps) || !(c[3] is int thing) || !(c[4] is Vector3 under)) return;
            var carried = thing > 0 ? PhotonView.Find(thing) : null;
            Mimic.Find(enemy)?.SetPose(flags, jumps, carried ? carried.GetComponent<PhysGrabObject>() : null, under);
        }

        private void OnTalking(EventData e)
        {
            if (!PhotonNetwork.IsMasterClient || !(e.CustomData is bool talking)) return;
            foreach (var player in SemiFunc.PlayerGetAll())
                if (player && player.photonView.OwnerActorNr == e.Sender) Mimic.Heard(player, talking);
        }

        private void OnSpeak(EventData e)
        {
            if (!FromHost(e) || !(e.CustomData is object[] c) || c.Length != 4 || !(c[0] is int enemy) || !(c[1] is string player) || !(c[2] is int number) || !(c[3] is float wrong)) return;
            var clip = Memory.Find(player, number);
            var mimic = Mimic.Find(enemy);
            if (clip == null || !mimic) return;
            mimic.SetTone(wrong);
            Play(mimic, clip);
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace BorrowMimic
{
    /// <summary>
    /// The disguise, on every PC: until the body changes it is drawn as a copy of a player and speaks in that player's voice.
    /// </summary>
    internal class Mimic : MonoBehaviour
    {
        private static readonly List<Mimic> All = new List<Mimic>();

        internal bool Disguised => _copy != null && !_body.Revealed;

        private static readonly Dictionary<PlayerAvatar, float> Talking = new Dictionary<PlayerAvatar, float>(), LastTurn = new Dictionary<PlayerAvatar, float>(), TalkStart = new Dictionary<PlayerAvatar, float>();

        private MimicEnemy _body;
        private Enemy _enemy;
        private PlayerCopy _copy;
        private PlayerAvatar _victim;
        private MimicEnemy.State _previous;
        private PlayerAvatar _greet;
        private bool _pendingHurt;
        private float _walked;
        private Vector3 _steppedAt;
        private float _talkTimer = 5f, _thinkTimer, _syncTimer, _stareTime, _metTime = -999f, _replyAt, _replyUntil, _quietUntil, _nextRemark;
        private bool _aside; // the last speaker was talking to somebody else
        private PlayerAvatar _replyTo;
        private string[] _replyOccasions;
        private readonly Moment _around = new Moment(); // host only
        private Actor _actor;
        private float _darkUntil, _ignoreOriginalUntil;
        private int _jumps, _jumpsSeen;
        private byte _flags;
        private PhysGrabObject _carried;
        private Vector3 _under; // only with flag 16: the place under something where it hides

        internal static Mimic Find(int view) =>
            All.FirstOrDefault(m => m && m._enemy && m._enemy.PhotonView && m._enemy.PhotonView.ViewID == view);

        internal MimicEnemy Body => _body;
        /// <summary>The copied player's figure, or null.</summary>
        internal Transform Figure => _copy?.Figure;
        internal void Stand() => _copy?.Stand();

        /// <summary>Host only: a mimic wears this player's look at the moment.</summary>
        internal static bool IsCopied(string player) => All.Any(m => m && m.Disguised && m._victim && m._victim.steamID == player);

        internal static bool DisguisedNear(Vector3 at, float range) =>
            All.Any(m => m && m.Disguised && m.isActiveAndEnabled && Vector3.Distance(m.transform.position, at) < (m.Calling ? CallRange : range));

        /// <summary>A disguised mimic is talking near this place.</summary>
        internal static bool VoiceNear(Vector3 at, float range) =>
            All.Any(m => m && m.Disguised && m._copy.Speaking && Vector3.Distance(m.transform.position, at) < range);

        internal const float BreakTime = 4.5f;

        /// <summary>Every PC: a mimic's voice, in disguise or not, that the loudspeakers may carry into the microphone here.</summary>
        internal static bool AnyVoiceNear(Vector3 at, float range) => All.Any(m => m && m._copy != null && m._copy.Speaking && Vector3.Distance(m.transform.position, at) < range);
        private float _broken; // 0 a clean voice, 1 hardly human

        /// <summary>Host only: its last line is over.</summary>
        internal bool Quiet => Time.time > _quietUntil - 1f;

        internal bool HasVoice(PlayerAvatar player) => VoiceNet.Instance.Memory.Count(player.steamID) > 0;

        internal bool CanTalk => _victim && HasVoice(_victim);

        private const float CallRange = 20f;
        // Every PC knows this from the pose: the voice comes from out of sight and is answered from further away.
        private bool Calling => (_flags & 4) != 0;
        private float Hearing => Calling ? CallRange : 8f;

        /// <summary>Host only: a player started or stopped talking. The closest mimic may answer.</summary>
        internal static void Heard(PlayerAvatar player, bool talking)
        {
            if (talking)
            {
                if (!Talking.TryGetValue(player, out float ends) || ends < Time.time) TalkStart[player] = Time.time;
                Talking[player] = Time.time + 8f; // in case the end never arrives
                return;
            }
            Talking.Remove(player);
            bool chatting = LastTurn.Any(t => t.Key && t.Key != player && !t.Key.isDisabled && Time.time - t.Value < 8f &&
                Vector3.Distance(t.Key.transform.position, player.transform.position) < 10f);
            LastTurn[player] = Time.time;
            // Only the mimic that is closest now may answer, not one the player talked to before.
            foreach (var other in All) if (other && other._replyTo == player) { other._replyTo = null; other._replyAt = 0f; }
            if (player.isDisabled) return;
            var closest = All.Where(m => m && m.Disguised && m.isActiveAndEnabled && m.DistanceTo(player) < m.Hearing).OrderBy(m => m.DistanceTo(player)).FirstOrDefault();
            if (!closest) return;
            // Right after its own line the mimic would only hear itself in somebody's microphone. Unless they both began at the same moment.
            if (Time.time < closest._quietUntil && !(TalkStart.TryGetValue(player, out float began) && began < closest._lineAt + 0.2f)) return;
            closest._replyTo = player;
            closest._replyOccasions = null;
            closest._aside = chatting && !closest.Calling && !closest.LooksAtMe(player);
            closest._replyAt = 0f;
            if (closest._aside)
            {
                closest.Remark("chat");
                return;
            }
            // Nobody knows what was said, only that somebody expects a reaction. Something short that was once said in reply fits best.
            if (Random.value < 0.75f) closest.Answer(0.3f, 0.9f, closest.Calling ? closest._actor?.CallLines ?? new[] { "call" } : new[] { "reply", "chat" });
        }

        private void Answer(float soonest, float latest, params string[] occasions)
        {
            _replyOccasions = occasions;
            _replyAt = Free + Random.Range(soonest, latest);
            _replyUntil = _replyAt + 2.5f; // waits that long for a gap
        }

        // Now, or when its own line is over.
        private float Free => Mathf.Max(Time.time, _quietUntil - 0.8f);

        /// <summary>Joins in now and then, not after every sentence.</summary>
        private void Remark(params string[] occasions)
        {
            if (Time.time < _nextRemark || Random.value > 0.6f) return;
            _nextRemark = Time.time + Random.Range(10f, 22f);
            Answer(0.1f, 0.6f, occasions);
        }

        internal float DistanceTo(PlayerAvatar player) => Vector3.Distance(player.transform.position, transform.position);

        private bool SomeoneTalks() => Talking.Any(t => t.Key && t.Value > Time.time && DistanceTo(t.Key) < 8f);

        private void Awake()
        {
            All.Add(this);
            _body = GetComponent<MimicEnemy>();
            _enemy = GetComponent<Enemy>();
        }

        private void OnDestroy()
        {
            All.Remove(this);
            _copy?.Destroy();
        }

        private void OnDisable() => _copy?.Show(false);

        internal void OnSpawn()
        {
            _greet = null;
            _around.Clear();
            _broken = _wrong = 0f;
            _pendingHurt = false;
            _replyTo = null;
            _replyAt = _quietUntil = _darkUntil = 0f;
            _stareTime = 0f;
            _metTime = -999f;
            _talkTimer = Random.Range(3f, 8f);
            if (!SemiFunc.IsMasterClientOrSingleplayer()) return;
            _actor?.Reset();
            ChooseVictim();
        }

        internal void OnHurt() { _pendingHurt = true; _around.Pulse(Cue.Hurt); }
        internal void Say(AudioClip clip) { if (_copy != null && _body.Now != MimicEnemy.State.Dead) _copy.Say(clip); else Destroy(clip); }

        /// <summary>Every PC: the monster is dead.</summary>
        internal void Hush() => _copy?.Hush();

        private bool NetworkReady => _enemy && _enemy.PhotonView;

        // Host only. The best look belongs to somebody who is far away or dead, so nobody sees the same player twice.
        private void ChooseVictim()
        {
            if (!NetworkReady) return;
            var taken = All.Where(m => m != this && m.Disguised).Select(m => m._victim).ToList();
            var best = SemiFunc.PlayerGetAll().Where(p => p && p.playerAvatarVisuals).OrderByDescending(p =>
                (p.isDisabled ? 40f : Mathf.Min(60f, DistanceTo(p))) + Random.Range(0f, 8f) - (taken.Contains(p) ? 100f : 0f) +
                Mathf.Min(20f, 2f * VoiceNet.Instance.Memory.Count(p.steamID))).FirstOrDefault(); // whoever has talked a lot gives it more to say
            if (!best) return;
            if (best != _victim) Plugin.Log.LogInfo($"Mimic copies a player who is {(best.isDisabled ? "dead" : $"{DistanceTo(best):0} m away")}.");
            _victim = best;
            Announce();
        }

        /// <summary>Host only: somebody else's look, if there is a better one. The caller makes sure nobody watches.</summary>
        internal bool ChangeLook()
        {
            var before = _victim;
            ChooseVictim();
            return _victim != before;
        }

        /// <summary>Host only: this player's look and voice. The caller makes sure nobody watches.</summary>
        internal void Wear(PlayerAvatar player)
        {
            if (_victim == player) return;
            _victim = player;
            Announce();
        }

        /// <summary>The player it looks like is close, and there is another player to notice or to look like.</summary>
        internal bool OriginalIsClose(float range) => _victim && !_victim.isDisabled && Time.time > _ignoreOriginalUntil &&
            GameDirector.instance.PlayerList.Count > 1 && DistanceTo(_victim) < range;

        internal bool Copies(PlayerAvatar player) => _victim == player;

        /// <summary>Host only: no more acting.</summary>
        internal void GiveUp() => _actor?.GiveUp();

        internal void IgnoreOriginal(float seconds) => _ignoreOriginalUntil = Time.time + seconds;

        internal bool SomebodySees(float range)
        {
            foreach (var player in GameDirector.instance.PlayerList)
                if (player && !player.isDisabled && (DistanceTo(player) < 8f || (DistanceTo(player) < range && CanSee(player)))) return true;
            return false;
        }

        /// <summary>The player whose voice it uses is dead or not near the listener.</summary>
        internal bool OriginalAwayFrom(PlayerAvatar listener, float range) => _victim && (GameDirector.instance.PlayerList.Count == 1 ||
            (_victim != listener && (_victim.isDisabled || Vector3.Distance(_victim.transform.position, listener.transform.position) > range)));

        internal static Vector3 Eyes(PlayerAvatar player) =>
            player.PlayerVisionTarget && player.PlayerVisionTarget.VisionTransform ? player.PlayerVisionTarget.VisionTransform.position : player.transform.position + Vector3.up;

        internal bool CanSee(PlayerAvatar player)
        {
            return !Physics.Linecast(transform.position + Vector3.up * 1.2f, Eyes(player), LayerMask.GetMask("Default"), QueryTriggerInteraction.Ignore);
        }

        // ---- body language, decided by the host

        /// <summary>Host only, every frame while the body is calm.</summary>
        internal void Act()
        {
            if (!Disguised) { _body.Move(false, false, false); return; } // nobody to look like yet
            if (_actor == null) _actor = new Actor(this, _body);
            _actor.Tick();
        }

        /// <summary>Host only: it has just seen this player.</summary>
        internal void Greet(PlayerAvatar player)
        {
            if (Calling) return;
            bool met = Time.time - _metTime < 60f;
            _metTime = Time.time;
            if (met) return;
            _greet = player;
            _around.Pulse(Cue.Met);
        }

        internal void Jump() => _jumps++;
        internal void LightOff(float seconds) => _darkUntil = Time.time + seconds;

        private void FixedUpdate()
        {
            if (_actor == null || !SemiFunc.IsMasterClientOrSingleplayer()) return;
            if (!Disguised || !_enemy || _enemy.IsStunned()) _actor.Drop();
            _actor.Carry();
        }

        // Host only: tells everybody when something about the pose changed.
        private void SharePose()
        {
            if (_actor == null) return;
            bool low = Disguised && _actor.Crouching;
            byte flags = (byte)((low ? 1 : 0) | (low || Time.time < _darkUntil ? 2 : 0) | (Disguised && _actor.Calling ? 4 : 0) | (Disguised && _actor.Breaking ? 8 : 0) | (Disguised && _actor.Hidden ? 16 : 0)); // players put the light away when they crouch
            if (flags == _flags && _jumps == _jumpsSeen && _actor.Carried == _carried) return;
            int view = _actor.Carried && _actor.Carried.photonView ? _actor.Carried.photonView.ViewID : 0;
            VoiceNet.Instance.SendPose(_enemy.PhotonView.ViewID, flags, _jumps, view, _actor.HidingPlace);
            SetPose(flags, _jumps, _actor.Carried, _actor.HidingPlace);
        }

        /// <summary>Every PC.</summary>
        internal void SetPose(byte flags, int jumps, PhysGrabObject carried, Vector3 under)
        {
            _under = under;
            _flags = flags;
            _carried = carried;
            _jumps = jumps;
            bool jump = jumps != _jumpsSeen;
            _jumpsSeen = jumps;
            if (_copy == null) return;
            _copy.Pose((flags & 1) != 0, (flags & 2) == 0, carried);
            _copy.Under((flags & 16) != 0 ? under : (Vector3?)null);
            if (jump) _copy.Jump();
        }

        private void Announce()
        {
            _syncTimer = 10f;
            if (!_victim) return;
            SetVictim(_victim);
            VoiceNet.Instance.SendDisguise(_enemy.PhotonView.ViewID, _victim.photonView.ViewID);
            // Again now and then, for somebody whose copy of the level was not ready the first time.
            if (_actor != null) VoiceNet.Instance.SendPose(_enemy.PhotonView.ViewID, _flags, _jumps, _carried && _carried.photonView ? _carried.photonView.ViewID : 0, _under);
        }

        /// <summary>Every PC, on the host's word.</summary>
        internal void SetVictim(PlayerAvatar player)
        {
            if (!player || (_copy != null && _copy.Of == player && _copy.Alive)) return;
            _copy?.Destroy();
            _victim = player;
            _copy = PlayerCopy.Create(player, _body.Anchor);
            _copy.Pose((_flags & 1) != 0, (_flags & 2) == 0, _carried);
            _copy.Under((_flags & 16) != 0 ? _under : (Vector3?)null);
        }

        private void LateUpdate()
        {
            if (!_enemy || !LevelGenerator.Instance || !LevelGenerator.Instance.Generated) return;
            _body.Picture();
            bool disguised = Disguised;
            if (_copy != null)
            {
                _copy.Show(disguised);
                if (disguised)
                {
                    bool walking = _body.Walking && _body.Now != MimicEnemy.State.Stunned;
                    _copy.Follow(walking, walking && _body.Sprinting, _body.Turning, Nearest(out _), _body.HurtFlash);
                    Footsteps(walking);
                }
                bool breaking = _body.Revealed || (_flags & 8) != 0;
                // It falls apart until the monster is out. Then the voice comes back, more or less wrong from phrase to phrase.
                bool monster = _body.Revealed && _body.Now != MimicEnemy.State.Reveal;
                _broken = breaking ? Mathf.MoveTowards(_broken, monster ? _wrong : 1f, Time.deltaTime / (monster ? 1f : BreakTime)) : 0f;
                _copy.UpdateVoice(_broken);
            }

            if (SemiFunc.IsMasterClientOrSingleplayer()) { Think(); if (NetworkReady) SharePose(); }
            _previous = _body.Now;
        }

        // As long as a player's steps: about a metre, longer when it runs.
        private void Footsteps(bool walking)
        {
            var at = _body.Anchor.position;
            float moved = Vector3.Distance(at, _steppedAt);
            _steppedAt = at;
            if (!walking || moved > 1f) { _walked = 0.5f; return; }
            _walked += moved;
            if (_walked < (_body.Sprinting ? 1.6f : 1.05f)) return;
            _walked = 0f;
            if ((_flags & 1) == 0) _copy.Footstep(_body.Sprinting); // crouching is silent, as for players
        }

        internal PlayerAvatar Nearest(out float distance)
        {
            PlayerAvatar best = null;
            distance = float.MaxValue;
            foreach (var player in GameDirector.instance.PlayerList)
            {
                if (!player || player.isDisabled) continue;
                float d = Vector3.Distance(player.transform.position, transform.position);
                if (d < distance) { distance = d; best = player; }
            }
            return best;
        }

        private void Think()
        {
            if (!NetworkReady) return;
            var nearest = Nearest(out float distance);
            _syncTimer -= Time.deltaTime;
            if (!_victim) { if (_syncTimer <= 0f) { _syncTimer = 2f; ChooseVictim(); } }
            else if (_syncTimer <= 0f && !_body.Revealed) Announce();

            _around.Watch(this, _enemy, (_flags & 1) != 0, (_flags & 2) != 0, _body.Walking && _body.Sprinting, _jumps, _carried);
            if (_body.Now != _previous && _body.Now == MimicEnemy.State.Reveal) { Speak("reveal"); _talkTimer = Random.Range(2f, 4f); return; }
            if (_body.Revealed) { Haunt(); return; }
            if (!Disguised || (_actor != null && _actor.Breaking)) return;
            if (_pendingHurt) { _pendingHurt = false; Speak("hurt"); return; }
            if (_greet) { _greet = null; Speak("greet", "smalltalk"); return; }

            if (_replyAt > 0f && Time.time >= _replyAt)
            {
                bool busy = SomeoneTalks();
                if (!busy || Time.time > _replyUntil) _replyAt = 0f;
                if (_replyTo && !busy && _replyOccasions != null) { Speak(_replyOccasions); return; }
            }

            _thinkTimer -= Time.deltaTime;
            _talkTimer -= Time.deltaTime;
            if (_thinkTimer > 0f) return;
            _thinkTimer = 0.5f;
            _stareTime = nearest && distance < 6f && LooksAtMe(nearest) ? _stareTime + 0.5f : 0f;
            if (_talkTimer > 0f || _replyAt > 0f || Calling || SomeoneTalks()) return; // an answer comes first; the actor does the calling

            // Something that has just happened matters more than who is there. Without a fitting phrase it says nothing.
            if (Moment.MonsterNear(transform.position, _enemy)) Speak("monster", "scared");
            else if (Moment.SomethingBroke(transform.position)) Speak("broke");
            else if (!nearest || distance > 14f) Speak(Random.value < 0.8f ? "alone" : "scared", "alone");
            else if (nearest.playerHealth && nearest.playerHealth.health <= 30 && Random.value < 0.5f) Speak("lowhealth", "follow");
            else if (Moment.CarriesLoot(nearest) || _carried) Speak("loot", "smalltalk");
            else if (_stareTime > 3f) Speak("stare", "smalltalk");
            else Speak(Random.value < 0.6f ? "smalltalk" : "follow", "smalltalk");
        }

        /// <summary>The monster goes on with the voice, more often than in disguise, as it has nothing to hide: screams while it hunts, calls for help while it walks around.</summary>
        private void Haunt()
        {
            var now = _body.Now;
            if (now == MimicEnemy.State.Dead || now == MimicEnemy.State.Reveal) { _pendingHurt = false; return; }
            _talkTimer -= Time.deltaTime;
            bool strikes = now == MimicEnemy.State.Attack && _previous != MimicEnemy.State.Attack && Random.value < 0.5f;
            if ((_pendingHurt || strikes) && Quiet) Haunt(Random.Range(0.3f, 0.6f), "strike", "taunt");
            else if (now == MimicEnemy.State.Hunt && _talkTimer <= 0f && Quiet)
            {
                if (_body.Chasing) Haunt(Random.Range(0.15f, 0.5f), "chase", "taunt");
                // Out of sight a voice that sounds right lures best: somebody is lost, or in pain. Now and then something is wrong with it.
                else
                {
                    bool lost = Random.value < 0.6f;
                    Haunt(Random.value < 0.7f ? 0.03f : 0.45f, lost ? "search" : "plead", lost ? "plead" : "search", "taunt");
                }
            }
            _pendingHurt = false;
        }

        /// <summary>wrong: 0 the voice as recorded, 1 hardly human.</summary>
        private void Haunt(float wrong, params string[] occasions)
        {
            _wrong = wrong;
            if (Speak(occasions)) _talkTimer = _quietUntil - 1f - Time.time + Random.Range(3f, 6.5f); // after its end
        }

        private float _wrong;

        /// <summary>Every PC: how the next phrase of the monster sounds.</summary>
        internal void SetTone(float wrong) { _wrong = Mathf.Clamp01(wrong); if (_body.Revealed && _body.Now != MimicEnemy.State.Reveal) _broken = _wrong; }

        /// <summary>Host only: says something the copied player has said on such an occasion, or nothing.</summary>
        internal bool Speak(params string[] occasions)
        {
            _talkTimer = Random.Range(Plugin.TalkMin.Value, Mathf.Max(Plugin.TalkMin.Value, Plugin.TalkMax.Value));
            var clip = _victim ? VoiceNet.Instance.Memory.Pick(_victim.steamID, _around.Now, Moment.Listeners(transform.position), Time.time, occasions) : null;
            if (clip == null) { _talkTimer = 3f; Plugin.Log.LogDebug("Mimic: nothing fits " + string.Join(", ", occasions)); return false; }
            _replyAt = 0f; // whatever it says now is the answer, else it would interrupt itself
            _lineAt = Time.time;
            _quietUntil = Time.time + clip.Seconds / (_actor != null && _actor.Breaking ? 0.7f : 1f) + 1f; // a breaking voice drags
            Plugin.Log.LogDebug($"Mimic: phrase {clip.Number} for {string.Join(", ", occasions)}; said before {clip.Scene.Before}; meanwhile {clip.Scene.During}");
            SetTone(_wrong);
            VoiceNet.Instance.Play(this, clip);
            VoiceNet.Instance.SendSpeak(_enemy.PhotonView.ViewID, clip, _wrong);
            return true;
        }

        private float _lineAt = -999f;

        private bool LooksAtMe(PlayerAvatar player)
        {
            var eyes = player.PlayerVisionTarget ? player.PlayerVisionTarget.VisionTransform : player.transform;
            var direction = _enemy.CenterTransform.position - eyes.position;
            return Vector3.Angle(player.localCamera.GetOverrideTransform().forward, direction) < 20f;
        }
    }
}

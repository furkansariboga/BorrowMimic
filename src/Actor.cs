using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Random = UnityEngine.Random;

namespace BorrowMimic
{
    /// <summary>
    /// Host only. Plays the teammate while it is disguised: keeps company, carries things, lures one player
    /// away from the others and only then transforms. Everything after that is up to the
    /// MimicEnemy, and so are being stunned, hurt, killed and leaving. Simple rules, no language model.
    /// </summary>
    internal class Actor
    {
        internal enum Phase { Free, Errand, Company, Lead, Call, Unseen, Avoid, Flee, Truck, Breaking, Under }

        internal Phase Now { get; private set; }
        /// <summary>It calls from where nobody can see it.</summary>
        internal bool Calling => Now == Phase.Unseen;
        /// <summary>The voice falls apart, the transformation is seconds away.</summary>
        internal bool Breaking => Now == Phase.Breaking;
        /// <summary>What it says out of sight, best first.</summary>
        internal string[] CallLines => _stop != null ? new[] { _stop.Place, "call", "alone" } : new[] { "call", "alone" };
        internal bool Crouching => Time.time < _crouchUntil || Hidden;
        /// <summary>It lies under a table or something like it.</summary>
        internal bool Hidden => Now == Phase.Under && _inside && Time.time < _until;
        internal Vector3 HidingPlace { get; private set; }
        internal PhysGrabObject Carried { get; private set; }

        private const float Walk = 2.2f, Sprint = 4.5f, Sneak = 1.1f;

        private readonly Mimic _mimic;
        private readonly MimicEnemy _body;
        private readonly Enemy _enemy;
        private PlayerAvatar _target;
        private PhysGrabObject _wanted;
        private Vector3 _spot, _progressAt;
        private float _phaseSince, _until, _patience, _alone, _progressTime, _nextTalk, _nextErrand, _nextIdle, _crouchUntil, _mirrorAt = -1f, _calmUntil, _lastTick;
        private float _nextHide, _waited, _nextUnder;
        private bool _inside;
        private bool _mirrored;
        private float _nextUnseen;
        private int _calls, _retreats;
        private bool _truck; // the chance to wait at the truck was drawn
        private bool _fled; // it has run from two players once. Not forgotten when it comes back later in the level.
        private float _nextPair, _pairSince;
        private readonly List<PlayerAvatar> _witnesses = new List<PlayerAvatar>(); // the two it ran from
        private bool _travelling;

        // One half of sending two separated players the wrong way: who listens, whose voice, and where it sends them.
        private class Stop { internal PlayerAvatar Listener, Voice; internal string Place; }
        private readonly Queue<Stop> _stops = new Queue<Stop>();
        private Stop _stop;

        internal Actor(Mimic mimic, MimicEnemy body)
        {
            _mimic = mimic;
            _body = body;
            _enemy = body.Enemy;
            Reset();
        }

        internal void Reset()
        {
            Drop();
            _target = null;
            _beside = 0f;
            _crouchUntil = _calmUntil = 0f;
            _nextUnder = Time.time + Random.Range(20f, 90f);
            _nextErrand = Time.time + Random.Range(5f, 20f);
            _stops.Clear();
            _stop = null;
            OutOfReach.RemoveWhere(o => !o);
            _nextUnseen = Time.time + Random.Range(25f, 60f);
            _changeLater = false;
            Enter(Phase.Free);
        }

        private Vector3 Here => _mimic.transform.position;

        private void Enter(Phase phase)
        {
            if (Now != phase) Plugin.Log.LogDebug($"Mimic: {Now} -> {phase}");
            Now = phase;
            _phaseSince = Time.time;
            _progressAt = Here;
            _progressTime = Time.time;
            _waited = 0f;
        }

        /// <summary>Host only, every frame while the body is calm.</summary>
        internal void Tick()
        {
            // Stunned or thrown in between: start again from what is true now.
            if (Time.time - _lastTick > 1f) { _progressTime = Time.time; _progressAt = Here; }
            _lastTick = Time.time;

            // Dead, or left the match.
            if (Now != Phase.Avoid && Now != Phase.Flee && Now != Phase.Truck && Now != Phase.Free && Now != Phase.Errand && (!_target || _target.isDisabled)) Leave();
            if (!_truck && RoundDirector.instance && RoundDirector.instance.allExtractionPointsCompleted && Now != Phase.Flee && Now != Phase.Avoid && Now != Phase.Breaking && !Hidden)
            {
                _truck = true;
                if (Random.value * 100f < Plugin.TruckChance.Value) GoToTruck();
            }
            // At the truck everybody stands together, and that is what it is there for.
            if (!_fled && Now != Phase.Truck && SeesPair()) Run();
            if (Now != Phase.Avoid && Now != Phase.Flee && Now != Phase.Breaking && _mimic.OriginalIsClose(16f)) { Drop(); Enter(Phase.Avoid); _spot = FarFromPlayers(); }

            if (_changeLater && (Now == Phase.Free || Now == Phase.Errand) && !_mimic.SomebodySees(22f)) Return();
            if (Beside()) { Strike(); return; }
            Hide();
            switch (Now)
            {
                case Phase.Free: Free(); break;
                case Phase.Errand: Errand(); break;
                case Phase.Company: Company(); break;
                case Phase.Lead: Lead(); break;
                case Phase.Call: Call(); break;
                case Phase.Unseen: Unseen(); break;
                case Phase.Avoid: Avoid(); break;
                case Phase.Flee: Flee(); break;
                case Phase.Truck: Truck(); break;
                case Phase.Breaking: Break(); break;
                case Phase.Under: Under(); break;
            }
        }

        private float _beside, _lastBeside;

        /// <summary>
        /// Long enough next to somebody, no matter who and who else is there. A moment out of reach does not count,
        /// more than three seconds begin again. Under a table the clock runs on, but it comes out first.
        /// </summary>
        private bool Beside()
        {
            if (Now != Phase.Company && Now != Phase.Lead && !(Now == Phase.Truck && _waiting) && Now != Phase.Under)
            {
                if (Time.time - _lastBeside > 3f) _beside = 0f;
                return false;
            }
            var closest = _mimic.Nearest(out float distance);
            if (closest && distance < 8f)
            {
                _beside += Time.deltaTime;
                _lastBeside = Time.time;
                if (_beside < Plugin.TransformAfter.Value || Now == Phase.Under) return false;
                _target = closest;
                return true;
            }
            if (Time.time - _lastBeside > 3f) _beside = 0f;
            return false;
        }

        // ---- phases

        /// <summary>Somebody to go to: not the one it looks like, if another player is with them.</summary>
        private PlayerAvatar Spot()
        {
            var seen = Time.time > _calmUntil ? _body.Spotted() : null;
            if (!seen || !_mimic.Copies(seen)) return seen;
            return Living().FirstOrDefault(p => p != seen && Vector3.Distance(p.transform.position, seen.transform.position) < Together) ?? seen;
        }

        private void Free()
        {
            var seen = Spot();
            if (seen) { Meet(seen); _mimic.Greet(seen); return; }
            if (Time.time > _nextUnseen && StartUnseen()) return;
            if (Time.time > _nextErrand)
            {
                _nextErrand = Time.time + Random.Range(20f, 45f);
                _wanted = FindValuable(Here, 14f, 4f);
                if (_wanted) { Enter(Phase.Errand); return; }
            }
            _body.Roam();
        }

        private void Meet(PlayerAvatar player)
        {
            if (_target != player) _alone = 0f;
            _target = player;
            _patience = Plugin.TransformAfter.Value * Random.Range(0.3f, 0.6f);
            _body.SetTarget(player);
            Enter(Phase.Company);
        }

        private void Leave()
        {
            Drop();
            _target = null;
            _stops.Clear();
            _stop = null;
            // Also stops facing the player, who may have left the match.
            _body.Move(false, false, false);
            Enter(Phase.Free);
        }

        /// <summary>Fetch something and bring it to the cart, or at least to another room.</summary>
        private void Errand()
        {
            var seen = Spot();
            if (seen) { Meet(seen); _mimic.Greet(seen); return; }
            if (Time.time - _phaseSince > 60f || (!Carried && !Usable(_wanted))) { Leave(); return; }
            if (!Carried)
            {
                if (!Go(_wanted.centerPoint, 2f, false)) { if (Stuck(5f)) { OutOfReach.Add(_wanted); Leave(); } return; }
                Carried = _wanted;
                _spot = NextPlace(8f, 22f);
                _progressTime = Time.time;
                return;
            }
            var close = _mimic.Nearest(out float distance);
            if (close && distance < 9f && Time.time > _calmUntil && _mimic.CanSee(close)) { Meet(close); return; } // keeps carrying
            if (Go(_spot, 1.5f, false) || Stuck(5f)) Leave();
        }

        private void Company()
        {
            float distance = _mimic.DistanceTo(_target);
            Follow(distance);
            Copy();
            if (Time.time > _nextUnder && distance < 7f && Time.time - _phaseSince > 6f && StartUnder()) return;

            if (Time.time - _phaseSince > 12f && distance > 25f) { Leave(); return; }
            if (Time.time - _phaseSince < _patience) return;
            _spot = LonelyPlace();
            if (_spot == Vector3.zero) { _patience += 15f; return; }
            Enter(Phase.Lead);
            _nextTalk = Time.time + 6f;
            _mimic.Speak("lure", "follow");
        }

        private void Lead()
        {
            float distance = _mimic.DistanceTo(_target);
            // They went somewhere else: go after them.
            if (distance > 10f) { _patience = Random.Range(20f, 40f); Enter(Phase.Company); return; }
            if (distance > 6f) // still counts as next to them
            {
                // They stopped: turn round, wait and call them.
                Stand();
                _waited += Time.deltaTime;
                if (Time.time > _nextTalk) { _nextTalk = Time.time + Random.Range(5f, 8f); _mimic.Speak("hurry", "lure"); }
                if (_waited > 18f) { Enter(Phase.Call); _until = 0f; _nextTalk = Time.time + 8f; }
                return;
            }
            bool arrived = Go(_spot, 1.5f, false);
            if (arrived) Stand();
            if ((arrived && Time.time - _phaseSince > 25f) || Stuck(6f) || Time.time - _phaseSince > 70f)
            {
                _patience = Random.Range(20f, 40f); // the others came along, try again later
                Enter(Phase.Company);
            }
        }

        /// <summary>Goes ahead alone and calls for help from where nobody else is.</summary>
        private void Call()
        {
            bool arrived = Go(_spot, 1.5f, true) || Stuck(6f);
            if (!arrived) { if (Time.time - _phaseSince > 40f) Leave(); return; }
            Stand();
            if (_until < _phaseSince) _until = Time.time + 45f;
            if (Time.time > _nextTalk) { _nextTalk = Time.time + Random.Range(7f, 12f); _mimic.Speak("call", "alone"); }
            var closest = _mimic.Nearest(out float distance);
            if (closest && distance < 7f)
            {
                if (_target != closest) { _target = closest; _body.SetTarget(closest); _alone = 0f; }
                _alone = Alone() ? _alone + Time.deltaTime : 0f;
                if (_alone > 1.5f) { Strike(); return; }
            }
            if (Time.time < _until) return;
            _calmUntil = Time.time + 20f;
            Leave();
        }

        /// <summary>Picks the most isolated player in earshot and a hiding place near them.</summary>
        private bool StartUnseen()
        {
            _nextUnseen = Time.time + 5f;
            if (!_mimic.CanTalk || Watched()) return false;
            _stops.Clear();
            _stop = null;
            if (Random.value < 0.6f && PlanWrongWay() && NextStop()) return true;
            _stop = null;
            var prey = Living().Where(p => _mimic.DistanceTo(p) < 28f && _mimic.OriginalAwayFrom(p, 18f))
                .OrderByDescending(p => ToPlayers(p.transform.position, p)).FirstOrDefault();
            if (!prey || !HiddenPlace(prey, 6f, 16f, out _spot)) return false;
            CallTo(prey);
            return true;
        }

        private void CallTo(PlayerAvatar prey)
        {
            if (_target != prey) _alone = 0f;
            _target = prey;
            _calls = _retreats = 0;
            _nextTalk = 0f;
            _travelling = true;
            _body.SetTarget(prey);
            Enter(Phase.Unseen);
        }

        /// <summary>Two players far apart: each will hear the other one going somewhere they are not.</summary>
        private bool PlanWrongWay()
        {
            var living = Living().ToList();
            var pairs = from a in living from b in living
                where a != b && _mimic.DistanceTo(a) < _mimic.DistanceTo(b) && _mimic.DistanceTo(a) < 40f && _mimic.HasVoice(a) && _mimic.HasVoice(b) &&
                      Vector3.Distance(a.transform.position, b.transform.position) > 25f
                orderby _mimic.DistanceTo(a) select new { a, b };
            var pair = pairs.FirstOrDefault();
            if (pair == null || !LevelGenerator.Instance.LevelPathTruck) return false;
            Vector3 truck = LevelGenerator.Instance.LevelPathTruck.transform.position, a0 = pair.a.transform.position, b0 = pair.b.transform.position;
            var far = SemiFunc.LevelPointsGetAll().Where(p => p).OrderByDescending(p => Vector3.Distance(p.transform.position, truck)).First().transform.position;
            // Each is sent where the other one is not.
            bool firstToTruck = Vector3.Distance(truck, b0) + Vector3.Distance(far, a0) > Vector3.Distance(far, b0) + Vector3.Distance(truck, a0);
            _stops.Enqueue(new Stop { Listener = pair.a, Voice = pair.b, Place = firstToTruck ? "astray_truck" : "astray_far" });
            _stops.Enqueue(new Stop { Listener = pair.b, Voice = pair.a, Place = firstToTruck ? "astray_far" : "astray_truck" });
            Plugin.Log.LogDebug("Mimic: sends two players the wrong way");
            return true;
        }

        private bool NextStop()
        {
            if (_stops.Count == 0) return false;
            var stop = _stops.Dequeue();
            if (!stop.Listener || stop.Listener.isDisabled || !stop.Voice || stop.Voice.isDisabled ||
                (!HiddenPlace(stop.Listener, 6f, 16f, out _spot) && !HiddenPlace(stop.Listener, 4f, 19f, out _spot)))
            {
                Plugin.Log.LogDebug("Mimic: no hiding place near that player");
                return false;
            }
            _stop = stop;
            _mimic.Wear(stop.Voice);
            _mimic.IgnoreOriginal(45f); // it starts next to the one it now looks like
            CallTo(stop.Listener);
            return true;
        }

        /// <summary>Only the voice: it calls from behind a wall or a door, or from beyond the fog, and slips away when somebody looks.</summary>
        private void Unseen()
        {
            _mimic.LightOff(1f);
            float distance = _mimic.DistanceTo(_target);
            _alone = Alone() ? _alone + Time.deltaTime : 0f;
            if (_travelling)
            {
                if (Time.time - _phaseSince > 60f) { EndUnseen(false); return; }
                if (!Go(_spot, 1.3f, distance > 25f) && !Stuck(5f)) return;
                _travelling = false;
                Enter(Phase.Unseen);
            }
            if (distance < 6f)
            {
                // They came to the voice. Alone: that was the plan. With friends: a harmless teammate.
                if (_alone > 0.7f) { _nextUnseen = Time.time + 120f; Strike(); }
                else if (Time.time - _phaseSince > 1f && !Alone()) EndUnseen(true);
                return;
            }
            if (Watched())
            {
                if (_retreats >= 3) { EndUnseen(true); return; }
                if (Time.time > _nextRetreat)
                {
                    _nextRetreat = Time.time + 4f;
                    _retreats++;
                    if (!HiddenPlace(_target, distance + 2f, 24f, out _spot)) { EndUnseen(true); return; }
                    _nextTalk = Time.time + Random.Range(3f, 6f);
                    _progressTime = Time.time;
                }
            }
            if (_stop != null && _calls >= 2 && _mimic.Quiet && !Watched())
            {
                if (!NextStop()) EndUnseen(false);
                return;
            }
            if (Time.time - _phaseSince > 90f || distance > 32f || _calls >= 6) { EndUnseen(false); return; }
            if (!Go(_spot, 1.3f, _retreats > 0) && !Stuck(5f)) return;
            Stand();
            if (Time.time < _nextTalk || Watched()) return;
            if (distance > 20f)
            {
                // Out of earshot by now, follow them.
                if (HiddenPlace(_target, 6f, 16f, out _spot)) _progressTime = Time.time; else EndUnseen(false);
                return;
            }
            _nextTalk = Time.time + Random.Range(8f, 14f);
            _calls++;
            _mimic.Speak(CallLines);
        }

        private float _nextRetreat;

        private void EndUnseen(bool join)
        {
            _stops.Clear();
            _stop = null;
            _nextUnseen = Time.time + Random.Range(90f, 180f);
            if (join) Meet(_target);
            else Leave();
        }

        /// <summary>The player it looks like is coming: get out of sight, then become somebody else.</summary>
        private void Avoid()
        {
            bool arrived = Go(_spot, 1.5f, true);
            if (!_mimic.SomebodySees(22f) && Time.time - _phaseSince > 2f && _mimic.ChangeLook()) { _calmUntil = Time.time + 5f; Leave(); return; }
            if (arrived || Stuck(4f)) { _spot = FarFromPlayers(); _progressTime = Time.time; _progressAt = Here; }
            if (Time.time - _phaseSince > 40f) { _calmUntil = Time.time + 5f; _mimic.IgnoreOriginal(60f); Leave(); }
        }

        private bool _waiting;
        private Vector3 _truckAt;
        private float _truckMoved;

        private void GoToTruck()
        {
            var truck = LevelGenerator.Instance.LevelPathTruck;
            if (!truck) return;
            Drop();
            _stops.Clear();
            _stop = null;
            _crouchUntil = 0f;
            _target = null;
            _body.SetTarget(null);
            _waiting = false;
            // The closest place that the level's paths lead to.
            var door = truck.transform.position;
            var path = new UnityEngine.AI.NavMeshPath();
            var agent = _enemy.NavMeshAgent.Agent;
            var place = SemiFunc.LevelPointsGetAll().Where(p => p && Vector3.Distance(p.transform.position, door) < 14f).OrderBy(p => Vector3.Distance(p.transform.position, door))
                .Take(12).FirstOrDefault(p => agent.isOnNavMesh && agent.CalculatePath(p.transform.position, path) && path.status == UnityEngine.AI.NavMeshPathStatus.PathComplete);
            if (!place) { Plugin.Log.LogDebug("Mimic: no way to the truck"); return; }
            _spot = place.transform.position;
            Plugin.Log.LogDebug($"Mimic: goes to the truck, {Vector3.Distance(_spot, door):0.0} m from its middle");
            _mimic.IgnoreOriginal(240f);
            _truckMoved = Time.time;
            Enter(Phase.Truck);
        }

        /// <summary>Everything is collected: it stands at the truck as if it wanted to go home, too. Who stays next to it for too long has the usual problem.</summary>
        private void Truck()
        {
            if (!_waiting)
            {
                if (Go(_spot, 1.8f, Vector3.Distance(Here, _spot) > 20f)) { _waiting = true; _until = Time.time + Random.Range(60f, 120f); }
                // The path may go on while the body hangs on the edge of the ramp. Close enough is good enough.
                if (Vector3.Distance(_body.Anchor.position, _truckAt) > 0.8f) { _truckAt = _body.Anchor.position; _truckMoved = Time.time; }
                bool stuck = Time.time - _truckMoved > 6f;
                if (stuck && Vector3.Distance(_truckAt, _spot) < 15f) { _waiting = true; _until = Time.time + Random.Range(60f, 120f); }
                else if (!_waiting && (stuck || Time.time - _phaseSince > 180f)) Leave();
                return;
            }
            var near = _mimic.Nearest(out float distance);
            _target = near && distance < 10f ? near : null;
            _body.SetTarget(_target);
            Stand();
            if (Time.time > _until) { _waiting = false; Leave(); }
        }

        /// <summary>Two players next to each other, in view for a moment. It notices them as a person does: in front of it or close.</summary>
        private bool SeesPair()
        {
            if (Now == Phase.Breaking || Hidden || Time.time < _nextPair) return false;
            _nextPair = Time.time + 0.2f;
            float aware = _mimic.OriginalIsClose(PairSight) ? PairSight : 8f; // it always knows where the one is whose look it has, and must not just walk off from a pair
            var seen = Living().Where(p => _mimic.DistanceTo(p) < PairSight && (_mimic.DistanceTo(p) < aware ||
                Vector3.Angle(_mimic.transform.forward, p.transform.position - Here) < 60f) && _mimic.CanSee(p)).ToList();
            _witnesses.Clear();
            _witnesses.AddRange(seen.Where(a => seen.Any(b => a != b && Vector3.Distance(a.transform.position, b.transform.position) < Together)).Take(2));
            bool pair = _witnesses.Count > 1;
            if (!pair) _pairSince = 0f;
            else if (_pairSince == 0f) _pairSince = Time.time;
            return pair && Time.time - _pairSince >= 0.5f;
        }

        private const float PairSight = 18f, Together = 6f;

        private void Run()
        {
            _fled = true; // from now on a group is as good as somebody alone, see Alone
            Plugin.Log.LogDebug("Mimic: runs from two players");
            Drop();
            _target = null;
            _beside = 0f;
            _stops.Clear();
            _stop = null;
            _crouchUntil = 0f;
            _body.SetTarget(null);
            _spot = FarFromPlayers();
            Enter(Phase.Flee);
        }

        /// <summary>Runs until nobody sees it any more, stays away for some seconds and comes back as one of the two it ran from.</summary>
        private void Flee()
        {
            bool arrived = Go(_spot, 1.5f, true);
            float time = Time.time - _phaseSince;
            bool unseen = !_mimic.SomebodySees(22f);
            if ((time > 5f && unseen) || time > 30f)
            {
                if (unseen) Return(); else _changeLater = true;
                _calmUntil = Time.time + Random.Range(8f, 15f);
                Leave();
                return;
            }
            if (arrived || Stuck(4f)) { _spot = FarFromPlayers(); _progressTime = Time.time; _progressAt = Here; }
        }

        private bool _changeLater; // somebody watched it to the end

        private void Return()
        {
            _changeLater = false;
            // Rather somebody whose voice it has.
            var who = _witnesses.Where(p => p).OrderByDescending(p => (_mimic.HasVoice(p) ? 1f : 0f) + (_mimic.Copies(p) ? 0f : 0.5f) + Random.value).FirstOrDefault();
            if (!who) return;
            Plugin.Log.LogDebug("Mimic: comes back as one of the two");
            _mimic.Wear(who);
            _mimic.IgnoreOriginal(120f); // it dares to join them although the real one is there
        }

        /// <summary>Exposed: nothing of what it was doing goes on.</summary>
        internal void GiveUp()
        {
            Leave();
            _beside = 0f;
            _crouchUntil = 0f;
            _inside = false;
        }

        private void Strike()
        {
            Plugin.Log.LogDebug("Mimic: strike");
            Drop();
            _beside = 0f;
            _stops.Clear();
            _stop = null;
            _crouchUntil = 0f;
            _body.SetTarget(_target);
            Enter(Phase.Breaking);
            _nextTalk = 0f;
        }

        /// <summary>It stands still and its voice falls apart: a few seconds to run.</summary>
        private void Break()
        {
            Stand();
            float time = Time.time - _phaseSince;
            if (time < Mimic.BreakTime && _mimic.Quiet && Time.time > _nextTalk) { _nextTalk = Time.time + 0.5f; _mimic.Speak("break"); }
            if (time < Mimic.BreakTime || (!_mimic.Quiet && time < 8f)) return;
            Enter(Phase.Free);
            _body.BeginReveal();
        }

        // ---- small human things

        private void Follow(float distance)
        {
            if (distance > (Now == Phase.Company && _moving ? 3f : 4.5f)) { _moving = true; Go(_target.transform.position, 2.5f, distance > 9f); }
            else { _moving = false; Stand(); }
            if (Time.time < _nextIdle) return;
            _nextIdle = Time.time + Random.Range(8f, 20f);
            float what = Random.value;
            if (what < 0.3f) _mimic.Jump();
        }

        private bool _moving;

        // Now and then players answer a crouch with a crouch.
        private void Copy()
        {
            bool low = _target.isCrouching || _target.isCrawling;
            if (low != _mirrored)
            {
                _mirrored = low;
                _mirrorAt = low && Random.value < 0.15f ? Time.time + Random.Range(0.4f, 1.2f) : -1f;
            }
            if (_mirrorAt < 0f || Time.time < _mirrorAt) return;
            if (low) Crouch(0.5f);
            else _mirrorAt = -1f;
        }

        private void Crouch(float seconds) => _crouchUntil = Mathf.Max(_crouchUntil, Time.time + seconds);

        private void Hide()
        {
            if (Time.time < _nextHide || Now == Phase.Avoid || Now == Phase.Flee || Now == Phase.Truck || Now == Phase.Free || Now == Phase.Breaking || Now == Phase.Under) return;
            _nextHide = Time.time + 1f;
            if (!Moment.MonsterNear(Here, _enemy)) return;
            _nextHide = Time.time + Random.Range(45f, 90f);
            if (Now == Phase.Company && Time.time > _lastUnder + 60f && StartUnder()) return;
            if (Random.value < 0.3f) Crouch(Random.Range(4f, 8f));
        }

        private float _lastUnder = -999f;

        /// <summary>Looks for a table, a shelf or something else with room below it.</summary>
        private bool StartUnder()
        {
            _nextUnder = Time.time + 15f; // nothing here: look again a bit later
            if (Carried || !FindUnder(out var place, out var entrance)) return false;
            _lastUnder = Time.time;
            _nextUnder = Time.time + Random.Range(120f, 260f);
            HidingPlace = place;
            _spot = entrance;
            _inside = false;
            Enter(Phase.Under);
            return true;
        }

        private void Under()
        {
            if (!_inside)
            {
                if (!Go(_spot, 0.7f, false)) { if (Stuck(4f) || Time.time - _phaseSince > 15f) Enter(Phase.Company); return; }
                _inside = true;
                _until = Time.time + Random.Range(8f, 15f);
            }
            Stand();
            if (Hidden && (_mimic.DistanceTo(_target) > 12f || _beside >= Plugin.TransformAfter.Value)) _until = Time.time; // they go on without it, or it is time
            if (Time.time > _until + 1.5f) Enter(Phase.Company); // time to crawl out
        }

        private static readonly string[] Solid = { "Default", "PhysGrabObject", "PhysGrabObjectCart", "PhysGrabObjectHinge" };

        private bool FindUnder(out Vector3 place, out Vector3 entrance)
        {
            int furniture = LayerMask.GetMask("Default"), solid = LayerMask.GetMask(Solid);
            place = entrance = Vector3.zero;
            float best = float.MaxValue;
            for (int n = 0; n < 250; n++)
            {
                var flat = Random.insideUnitCircle * 8f;
                var at = Here + new Vector3(flat.x, 0.35f, flat.y);
                if (flat.magnitude >= best || Physics.CheckSphere(at, 0.28f, solid, QueryTriggerInteraction.Ignore)) continue;
                if (!Physics.Raycast(at, Vector3.down, out var floor, 0.6f, furniture, QueryTriggerInteraction.Ignore) || floor.normal.y < 0.95f) continue;
                // Something above, too low to stand and high enough to crawl, on all sides of the body.
                bool covered = true;
                for (int side = 0; side < 5 && covered; side++)
                {
                    var from = at + (side == 4 ? Vector3.zero : Quaternion.Euler(0f, side * 90f, 0f) * Vector3.forward * 0.25f);
                    covered = Physics.Raycast(from, Vector3.up, out var roof, 1.1f, furniture, QueryTriggerInteraction.Ignore) && roof.point.y - floor.point.y > 0.65f && roof.point.y - floor.point.y < 1.3f;
                }
                if (!covered || !UnityEngine.AI.NavMesh.SamplePosition(floor.point, out var ground, 2f, UnityEngine.AI.NavMesh.AllAreas) || Mathf.Abs(ground.position.y - floor.point.y) > 0.3f) continue;
                // Room to crawl in from where it can walk to.
                var way = at - (ground.position + Vector3.up * 0.35f);
                if (way.magnitude > 0.3f && Physics.SphereCast(ground.position + Vector3.up * 0.35f, 0.2f, way.normalized, out _, way.magnitude, solid, QueryTriggerInteraction.Ignore)) continue;
                best = flat.magnitude;
                place = floor.point;
                entrance = ground.position;
            }
            return best < float.MaxValue;
        }

        // ---- movement

        /// <summary>Walks there. True when it has arrived.</summary>
        private bool Go(Vector3 to, float close, bool sprint)
        {
            if (Vector3.Distance(Here, to) <= close) { _body.Move(false, false, false); return true; }
            sprint &= !Crouching && !Carried;
            float speed = Crouching ? Sneak : sprint ? Sprint : Walk;
            var agent = _enemy.NavMeshAgent;
            agent.OverrideAgent(speed, agent.DefaultAcceleration, 0.2f);
            agent.SetDestination(to);
            _body.Move(true, sprint, false);
            if (Vector3.Distance(Here, _progressAt) > 0.8f) { _progressAt = Here; _progressTime = Time.time; }
            return false;
        }

        private bool Stuck(float seconds) => Time.time - _progressTime > seconds;

        private void Stand()
        {
            _enemy.NavMeshAgent.ResetPath();
            _progressTime = Time.time;
            _body.Move(false, false, _target);
        }

        // ---- carrying

        // Things it could not get to, so it does not try the same one again and again.
        private static readonly HashSet<PhysGrabObject> OutOfReach = new HashSet<PhysGrabObject>();

        // The team has brought it in already.
        private static bool Delivered(PhysGrabObject thing) => (thing.impactDetector && thing.impactDetector.inCart) ||
            (thing.roomVolumeCheck && (thing.roomVolumeCheck.inTruck || thing.roomVolumeCheck.inExtractionPoint));

        private static bool Usable(PhysGrabObject thing) => thing && !thing.dead && thing.rb && thing.playerGrabbing.Count == 0;

        private static PhysGrabObject FindValuable(Vector3 at, float range, float weight) => ValuableDirector.instance.valuableList
            .Where(v => v && Usable(v.physGrabObject) && !Delivered(v.physGrabObject) && !OutOfReach.Contains(v.physGrabObject) && v.physGrabObject.massOriginal <= weight && Vector3.Distance(v.transform.position, at) < range &&
                        Mathf.Abs(v.transform.position.y - at.y) < 1.8f)
            .OrderBy(v => Vector3.Distance(v.transform.position, at)).Select(v => v.physGrabObject).FirstOrDefault();

        internal void Drop() => Carried = null;

        /// <summary>Physics step: holds the object in front of the body, the way a player's beam does.</summary>
        internal void Carry()
        {
            if (!Carried) return;
            var hold = Here + _mimic.transform.forward * 1.7f + Vector3.up * 0.8f;
            if (!Usable(Carried) || Vector3.Distance(Carried.centerPoint, hold) > 4.5f) { Drop(); return; }
            Carried.EnemyInteractTimeSet();
            Carried.OverrideZeroGravity();
            Carried.OverrideIndestructible(); // the team should not lose money because of it
            Carried.rb.linearVelocity = Vector3.ClampMagnitude((hold - Carried.centerPoint) * 6f, 5f);
            Carried.rb.angularVelocity *= 0.9f;
        }

        // ---- places

        // After it has run from a group once, it no longer minds the others.
        private bool Alone()
        {
            if (_fled) return true;
            foreach (var other in Living())
                if (other != _target && (_mimic.DistanceTo(other) < 14f || (_mimic.DistanceTo(other) < 30f && _mimic.CanSee(other)))) return false;
            return true;
        }

        private static IEnumerable<PlayerAvatar> Living() => GameDirector.instance.PlayerList.Where(p => p && !p.isDisabled);

        private static float ToPlayers(Vector3 at, PlayerAvatar except = null)
        {
            float closest = 60f;
            foreach (var player in Living()) if (player != except) closest = Mathf.Min(closest, Vector3.Distance(player.transform.position, at));
            return closest;
        }

        /// <summary>Not too far for the target, far from everybody else, and better with something valuable to show.</summary>
        private Vector3 LonelyPlace()
        {
            var points = SemiFunc.LevelPointGetWithinDistance(Here, 10f, 28f);
            if (points == null) return Vector3.zero;
            var best = points.Where(p => p && !p.Truck && !p.inStartRoom).OrderByDescending(p =>
                Mathf.Min(ToPlayers(p.transform.position, _target), 30f) + (FindValuable(p.transform.position, 6f, 1000f) ? 8f : 0f) + Random.Range(0f, 6f)).FirstOrDefault();
            return best ? best.transform.position : Vector3.zero;
        }

        // Walls and doors hide, and so does the fog of the level.
        private static readonly string[] Cover = { "Default", "PhysGrabObjectHinge" };

        private static bool Visible(Vector3 at)
        {
            float sight = RenderSettings.fog && RenderSettings.fogMode == FogMode.Linear ? Mathf.Clamp(RenderSettings.fogEndDistance, 12f, 40f) : 40f;
            foreach (var player in Living())
            {
                var eyes = Mimic.Eyes(player);
                if (Vector3.Distance(eyes, at) > sight) continue;
                // Head and feet: a low wall is not enough.
                if (!Physics.Linecast(eyes, at + Vector3.up * 1.4f, LayerMask.GetMask(Cover), QueryTriggerInteraction.Ignore) ||
                    !Physics.Linecast(eyes, at + Vector3.up * 0.4f, LayerMask.GetMask(Cover), QueryTriggerInteraction.Ignore)) return true;
            }
            return false;
        }

        private float _watchedAt;
        private bool _watched;

        private bool Watched()
        {
            if (Time.time - _watchedAt < 0.2f) return _watched;
            _watchedAt = Time.time;
            return _watched = Visible(Here);
        }

        private bool HiddenPlace(PlayerAvatar from, float near, float far, out Vector3 place)
        {
            var points = SemiFunc.LevelPointGetWithinDistance(from.transform.position, near, far);
            var best = points?.Where(p => p && !p.Truck && ToPlayers(p.transform.position) >= Mathf.Min(near, 6f) && !Visible(p.transform.position))
                .OrderBy(p => Vector3.Distance(p.transform.position, Here) + Random.Range(0f, 5f)).FirstOrDefault();
            place = best ? best.transform.position : Vector3.zero;
            return best;
        }

        private Vector3 FarFromPlayers()
        {
            var points = SemiFunc.LevelPointGetWithinDistance(Here, 8f, 35f);
            var best = points?.Where(p => p).OrderByDescending(p => ToPlayers(p.transform.position) + (Visible(p.transform.position) ? 0f : 15f) -
                (Vector3.Distance(p.transform.position, _spot) < 2f ? 20f : 0f) + Random.Range(0f, 4f)).FirstOrDefault(); // out of sight, and not once more where it could not get to
            return best ? best.transform.position : Here;
        }

        private Vector3 NextPlace(float from, float to)
        {
            var cart = Object.FindObjectsByType<PhysGrabCart>(FindObjectsSortMode.None).Where(c => c && Vector3.Distance(c.transform.position, Here) < 30f)
                .OrderBy(c => Vector3.Distance(c.transform.position, Here)).FirstOrDefault();
            if (cart) return cart.transform.position + (Here - cart.transform.position).normalized * 1.5f;
            var point = SemiFunc.LevelPointGet(Here, from, to);
            return point ? point.transform.position : Here;
        }
    }
}

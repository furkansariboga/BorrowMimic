using System.IO;
using System.Linq;
using MimicForms;
using UnityEngine;

namespace BorrowMimic
{
    /// <summary>
    /// The mimic's body on every PC. The host decides where it walks, when it changes and whom it attacks, and tells the others.
    /// While it is calm the Actor moves it like a teammate. After the change it hunts in one of three forms.
    /// </summary>
    internal class MimicEnemy : MonoBehaviour
    {
        internal enum State : byte { Calm, Reveal, Hunt, Attack, Stunned, Dead }

        /// <summary>One file per form, in the same order on every PC.</summary>
        internal static string[] Forms { get; private set; } = new string[0];

        internal static void FindForms()
        {
            string folder = Path.Combine(Plugin.Folder, "forms");
            if (Directory.Exists(folder)) Forms = FormMonster.Names(folder);
        }

        /// <summary>A point on the ground that follows the body on every PC.</summary>
        public Transform Anchor;

        internal State Now { get; private set; }
        /// <summary>It has shown what it is. Stays true until it appears again.</summary>
        internal bool Revealed { get; private set; }
        internal bool Walking { get; private set; }
        internal bool Sprinting { get; private set; }
        internal bool Turning { get; private set; }
        internal PlayerAvatar Target { get; private set; }
        internal Enemy Enemy { get; private set; }
        internal byte Form { get; private set; }

        private const float Sight = 14f, HuntSight = 25f, GiveUp = 35f;

        private Mimic _mimic;
        private FormMonster _monster;
        private Vector3 _to, _progressAt, _lastPlace, _anchorAt;
        private bool _roaming, _face, _visible;
        private float _since, _rest, _progress, _nextLook, _lastSeen, _attackAt, _speed, _yaw, _turnSpeed, _spottedSince, _share, _goneAt;
        private PlayerAvatar _spotted;

        private static bool Host => SemiFunc.IsMasterClientOrSingleplayer();
        private Vector3 Here => transform.position;
        private EnemyNavMeshAgent Agent => Enemy.NavMeshAgent;
        private float Time0 => Time.time - _since;

        private void Awake()
        {
            Enemy = GetComponent<Enemy>();
            _mimic = GetComponent<Mimic>();
            GetComponent<EnemyStateSpawn>().OnSpawn.AddListener(OnSpawn);
            var health = GetComponent<EnemyHealth>();
            health.onHurt.AddListener(_mimic.OnHurt);
            // Something thrown at it. The game knows the player only while they hold the thing.
            if (health.onObjectHurt == null) health.onObjectHurt = new UnityEngine.Events.UnityEvent();
            health.onObjectHurt.AddListener(() => { if (health.onObjectHurtPlayer) Struck(health.onObjectHurtPlayer); });
            health.onDeath.AddListener(OnDeath);
        }

        /// <summary>Every PC: the game has taken it away. The monster is no part of what the game switches off, and only a dead one stays to fall apart.</summary>
        private void OnDisable() { if (_monster && Now != State.Dead) _monster.Hide(); }

        private void OnDestroy() { if (_monster) Destroy(_monster.gameObject); }

        // ---- appearing and disappearing, every PC

        private void OnSpawn()
        {
            Revealed = false;
            Now = State.Calm;
            _since = Time.time;
            _roaming = Walking = Sprinting = _face = false;
            _rest = Time.time + 1f;
            _goneAt = 0f;
            _spotted = Target = _struckBy = null;
            if (_monster) { _monster.Cancel(); _monster.Hide(); }
            if (Host)
            {
                // Every appearance may be another form.
                int only = System.Array.IndexOf(Forms, Plugin.OnlyForm.Value.Trim().ToLowerInvariant());
                Form = (byte)(only >= 0 ? only : Random.Range(0, Forms.Length));
                if (!SemiFunc.EnemySpawn(Enemy)) return; // no free place, the game tries again later
                Share();
            }
            _mimic.OnSpawn();
        }

        private void OnDeath()
        {
            bool shown = Revealed;
            Now = State.Dead;
            Revealed = true;
            _mimic.Hush();
            Monster().Die(shown ? null : _mimic.Figure, Forms[Form]);
            GameDirector.instance.CameraShake.ShakeDistance(4f, 3f, 10f, Here, 0.4f);
            if (Host) Enemy.EnemyParent.Despawn();
        }

        private FormMonster Monster()
        {
            if (_monster) return _monster;
            // Not below the part that the game switches off when the enemy disappears, so a death can play to its end.
            var holder = new GameObject("BorrowMimic form");
            holder.transform.SetParent(Enemy.EnemyParent.transform, false);
            holder.transform.SetPositionAndRotation(Anchor.position, Anchor.rotation);
            _monster = holder.AddComponent<FormMonster>();
            _monster.Host = Enemy;
            _monster.Init(Path.Combine(Plugin.Folder, "forms"));
            return _monster;
        }

        // ---- the state, on every PC

        private void Enter(State state)
        {
            if (Now == state) return;
            Apply(state, 0f);
            Share();
        }

        private void Share()
        {
            _share = 10f;
            VoiceNet.Instance.SendState(Enemy.PhotonView.ViewID, (byte)Now, Form, Motion, Target ? Target.photonView.ViewID : 0, Time0);
        }

        private byte Motion => (byte)((Walking ? 1 : 0) | (Sprinting ? 2 : 0) | (Revealed ? 4 : 0));

        /// <summary>On the host's word. late: how long ago it began.</summary>
        internal void Receive(byte state, byte form, byte motion, PlayerAvatar target, float late)
        {
            if (!isActiveAndEnabled || state > (byte)State.Dead || form >= Forms.Length || Now == State.Dead) return;
            Form = form;
            Target = target;
            Walking = (motion & 1) != 0;
            Sprinting = (motion & 2) != 0;
            if (Now != (State)state) Apply((State)state, Mathf.Max(0f, late));
            // Missed the change itself: show at least the result.
            if ((motion & 4) != 0 && !Revealed) { Revealed = true; Monster().Reveal(_mimic.Figure, Forms[Form], 999f); }
        }

        private void Apply(State state, float late)
        {
            var before = Now;
            Plugin.Log.LogDebug($"Mimic body: {before} -> {state}");
            Now = state;
            _since = Time.time - late;
            if (before == State.Stunned && _monster) _monster.Stun(false);
            switch (state)
            {
                case State.Reveal:
                    Monster().transform.SetPositionAndRotation(Anchor.position, Anchor.rotation);
                    _mimic.Stand();
                    _monster.Reveal(_mimic.Figure, Forms[Form], late);
                    Revealed = true;
                    break;
                case State.Attack:
                    if (Revealed && Target) Monster().Attack(Target);
                    break;
                case State.Stunned:
                    if (Revealed) { Monster().Cancel(); _monster.Stun(true); }
                    break;
            }
        }

        // ---- host

        private void Update()
        {
            if (!Enemy || !Host || Now == State.Dead || !LevelGenerator.Instance || !LevelGenerator.Instance.Generated) return;
            // The game knocks a medium enemy down with objects of weight 2 or more, and on the first moon level a heavy one. So the limit is always 2.
            Enemy.Type = SemiFunc.MoonLevel() >= 1 ? EnemyType.Medium : EnemyType.Heavy;
            byte motion = Motion;
            if (Enemy.IsStunned()) Enter(State.Stunned);
            else if (Enemy.CurrentState == EnemyState.Despawn && Vanish()) return;
            switch (Now)
            {
                case State.Calm: if (!Exposed()) _mimic.Act(); break;
                case State.Reveal: Reveal(); break;
                case State.Hunt: Hunt(); break;
                case State.Attack: Attack(); break;
                case State.Stunned:
                    Walking = Sprinting = false;
                    if (!Enemy.IsStunned()) Enter(Revealed ? State.Hunt : State.Calm);
                    break;
            }
            if (Now != State.Stunned) { Turn(); Unhook(); }
            _share -= Time.deltaTime;
            if (motion != Motion || _share <= 0f) Share();
        }

        private Vector3 _hookedAt, _hookedWay;
        private float _hookedSince, _hookedGap;

        /// <summary>
        /// The navigation goes on while the body hangs on an edge, such as the side of the truck's ramp. A hop towards the way frees it.
        /// </summary>
        private void Unhook()
        {
            var at = Anchor.position;
            if (!Walking || Vector3.Distance(at, _hookedAt) > 0.4f) { _hookedAt = at; _hookedSince = Time.time; _hookedGap = 0f; return; }
            // The game puts the navigation back to the body again and again, so the gap comes and goes.
            var way = Here - at;
            way.y = 0f;
            if (way.magnitude > _hookedGap) { _hookedGap = way.magnitude; _hookedWay = way; }
            if (Time.time - _hookedSince < 1.5f || _hookedGap < 0.6f) return;
            way = _hookedWay;
            _hookedSince = Time.time;
            _hookedGap = 0f;
            Plugin.Log.LogDebug("Mimic: hops, its body hangs on something");
            Enemy.Rigidbody.DisableFollowPosition(0.35f, 5f);
            Enemy.Rigidbody.rb.AddForce(Vector3.up * 5f + way.normalized * 2.5f, ForceMode.VelocityChange);
            if (!Revealed) _mimic.Jump();
        }

        /// <summary>The game wants it gone. Not in front of somebody's eyes, if a few seconds more help.</summary>
        private bool Vanish()
        {
            if (_goneAt == 0f) _goneAt = Time.time + 15f;
            if (Time.time < _goneAt && _mimic.SomebodySees(HuntSight)) return false;
            _goneAt = 0f;
            Enemy.EnemyParent.Despawn();
            return true;
        }

        private void Reveal()
        {
            Halt(Target);
            Enemy.StateStunned.OverrideDisable(0.2f);
            if (Time0 < _monster.RevealTime) return;
            _lastSeen = _huntSince = Time.time;
            _lastPlace = Target ? Target.transform.position : Here;
            _nextLook = _attackAt = 0f;
            _roaming = false;
            Enter(State.Hunt);
        }

        private void Attack()
        {
            // It follows to the end, but no faster than a quick walk: somebody who walks is hit, somebody who runs gets away.
            Halt(Target);
            // The step forward stays on the ground the level's paths allow, so it leads through no wall.
            float step = _monster.StepSpeed;
            if (step > 0f && Agent.Agent.isOnNavMesh)
            {
                Agent.Agent.Move(transform.forward * (step * Time.deltaTime));
                Enemy.Rigidbody.OverrideFollowPosition(0.1f, step * 1.5f, 50f); // the body follows the navigation slowly by itself
            }
            if (Time0 < _monster.AttackTime) return;
            _attackAt = Time.time + _monster.Cooldown;
            _lastSeen = Time.time;
            Enter(State.Hunt);
        }

        private void Hunt()
        {
            if (Time.time >= _nextLook) { _nextLook = Time.time + 0.2f; Look(); }
            bool known = Target && !Target.isDisabled && Time.time - _lastSeen < 10f;
            if (known)
            {
                // For some seconds it still knows where somebody went who is out of sight.
                if (Time.time - _lastSeen < 3f) _lastPlace = Target.transform.position;
                var way = Target.transform.position - Here;
                float height = Mathf.Abs(way.y);
                way.y = 0f;
                // Somebody under a table is hidden but not safe. Through a wall nobody is reached.
                if (way.magnitude <= _monster.AttackMax && height < 2.5f && (_visible || OpenAbove(Target)))
                {
                    Halt(Target);
                    if (Time.time >= _attackAt) { Plugin.Log.LogDebug($"Mimic: {Forms[Form]} attacks from {way.magnitude:0.0} m"); Enter(State.Attack); }
                    return;
                }
                if (!Go(_lastPlace, 0.8f, _monster.RunSpeed) && !Stuck(4f)) return;
                if (!_visible) _lastSeen = -999f; // not there any more, or out of reach
                _progress = Time.time;
                return;
            }
            if (Time.time - Mathf.Max(_lastSeen, _huntSince) > GiveUp && !_mimic.SomebodySees(HuntSight)) { Enemy.CurrentState = EnemyState.Despawn; return; }
            Wander(_monster.WalkSpeed, 0.5f, 1.5f);
        }

        private float _huntSince;

        /// <summary>Host only: it is after somebody it sees or has just seen.</summary>
        internal bool Chasing => Target && !Target.isDisabled && Time.time - _lastSeen < 10f;

        private void Look()
        {
            PlayerAvatar best = null;
            float nearest = HuntSight;
            foreach (var player in GameDirector.instance.PlayerList)
            {
                if (!player || player.isDisabled) continue;
                float distance = _mimic.DistanceTo(player) - (player == Target ? 2f : 0f); // it does not change its mind for a step
                if (distance < nearest && _mimic.CanSee(player)) { nearest = distance; best = player; }
            }
            _visible = best;
            if (!best) return;
            if (best != Target) { Target = best; Share(); }
            _lastSeen = _huntSince = Time.time;
        }

        private bool OpenAbove(PlayerAvatar player) =>
            !Physics.Linecast(Here + Vector3.up * 1.6f, player.transform.position + Vector3.up * 1.6f, LayerMask.GetMask("Default", "PhysGrabObjectHinge"), QueryTriggerInteraction.Ignore);

        // ---- used by the Actor while it is calm

        internal void SetTarget(PlayerAvatar player)
        {
            if (Target == player) return;
            Target = player;
            Share();
        }

        /// <summary>A player it would notice as a person does: in front of it or close, and for a moment.</summary>
        internal PlayerAvatar Spotted()
        {
            if (Time.time < _nextLook) return _spotted && Time.time - _spottedSince > 0.5f ? _spotted : null;
            _nextLook = Time.time + 0.2f;
            var seen = GameDirector.instance.PlayerList.Where(p => p && !p.isDisabled && _mimic.DistanceTo(p) < Sight)
                .Where(p => (_mimic.DistanceTo(p) < 4f || Vector3.Angle(transform.forward, p.transform.position - Here) < 60f) && _mimic.CanSee(p))
                .OrderBy(p => _mimic.DistanceTo(p)).FirstOrDefault();
            if (seen != _spotted) { _spotted = seen; _spottedSince = Time.time; }
            return null;
        }

        internal void Roam()
        {
            if (SemiFunc.EnemySpawnIdlePause()) { Halt(null); return; }
            if (SemiFunc.EnemyForceLeave(Enemy)) _roaming = false;
            Wander(2.2f, 2f, 6f);
        }

        private void Wander(float speed, float restMin, float restMax)
        {
            if (Time.time < _rest) { Halt(null); return; }
            if (!_roaming)
            {
                var point = SemiFunc.LevelPointGet(Here, 10f, 25f);
                if (!point) point = SemiFunc.LevelPointGet(Here, 0f, 999f);
                if (!point) return;
                _to = point.transform.position;
                _roaming = true;
                _progress = Time.time;
            }
            if (!Go(_to, 1.5f, speed) && !Stuck(4f)) return;
            _roaming = false;
            _rest = Time.time + Random.Range(restMin, restMax);
        }

        internal void Move(bool walking, bool sprinting, bool face)
        {
            Walking = walking;
            Sprinting = walking && sprinting;
            _face = face;
        }

        internal void BeginReveal() => Enter(State.Reveal);

        private PlayerAvatar _struckBy;

        /// <summary>Host only: a player hit it. In disguise that is the end of the game, without the usual warning.</summary>
        internal void Struck(PlayerAvatar player)
        {
            if (Host && !Revealed && (Now == State.Calm || Now == State.Stunned)) _struckBy = player;
        }

        private bool Exposed()
        {
            if (!_struckBy || Enemy.StateStunned.stunTimer > 0f) return false; // first it falls like a player
            Plugin.Log.LogDebug("Mimic: exposed by a blow");
            _mimic.GiveUp();
            SetTarget(_struckBy.isDisabled ? null : _struckBy);
            _struckBy = null;
            BeginReveal();
            return true;
        }

        // ---- movement

        private bool Go(Vector3 to, float close, float speed)
        {
            if (Vector3.Distance(Here, to) <= close) { Halt(null); return true; }
            Agent.OverrideAgent(speed, Agent.DefaultAcceleration, 0.2f);
            Agent.SetDestination(to);
            Move(true, false, false);
            if (Vector3.Distance(Here, _progressAt) > 0.8f) { _progressAt = Here; _progress = Time.time; }
            return false;
        }

        private bool Stuck(float seconds) => Time.time - _progress > seconds;

        private void Halt(PlayerAvatar face)
        {
            Agent.ResetPath();
            _progress = Time.time;
            Move(false, false, face);
        }

        private void Turn()
        {
            var way = _face && Target ? Target.transform.position - Here : Agent.AgentVelocity;
            way.y = 0f;
            if (way.sqrMagnitude < 0.04f) return;
            var goal = Quaternion.LookRotation(way);
            float angle = Quaternion.Angle(transform.rotation, goal);
            float speed = Now == State.Attack ? Mathf.Min(angle * 12f + 5f, _monster.TurnSpeed) : Mathf.Clamp(angle * 6f, 20f, 420f);
            transform.rotation = Quaternion.RotateTowards(transform.rotation, goal, speed * Time.deltaTime);
        }

        // ---- the picture, every PC. Runs before the Mimic draws the player's copy.

        private float _lying;
        private static readonly string[] Low = { "brood", "glove", "sump" }; // these are on the ground anyway and only collapse

        internal void Picture()
        {
            float step = Mathf.Max(Time.deltaTime, 0.001f);
            var moved = Anchor.position - _anchorAt;
            _anchorAt = Anchor.position;
            moved.y = 0f;
            _speed = Mathf.Lerp(_speed, Mathf.Min(moved.magnitude / step, 8f), 10f * step);
            float yaw = Anchor.eulerAngles.y;
            _turnSpeed = Mathf.Lerp(_turnSpeed, Mathf.Abs(Mathf.DeltaAngle(_yaw, yaw)) / step, 8f * step);
            _yaw = yaw;
            Turning = _turnSpeed > 35f;
            if (!_monster || !Revealed || Now == State.Dead) return;
            var upright = Quaternion.Euler(0f, yaw, 0f);
            _lying = Mathf.MoveTowards(_lying, Now == State.Stunned && !Low.Contains(Forms[Form]) ? 1f : 0f, 4f * step);
            _monster.transform.SetPositionAndRotation(Anchor.position, Quaternion.Slerp(upright, Anchor.rotation, _lying)); // knocked down it lies as its body does
            _monster.Move(Now == State.Hunt ? _speed : 0f);
        }

        /// <summary>How red the game would draw it right now, 0 to 1.</summary>
        internal float HurtFlash => Enemy.Health && Enemy.Health.hurtEffect ? Enemy.Health.hurtCurve.Evaluate(Enemy.Health.hurtLerp) : 0f;
        internal float Speed => _speed;
    }
}

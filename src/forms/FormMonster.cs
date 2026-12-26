using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace MimicForms
{
    /// <summary>
    /// A changed mimic as the players see, hear and feel it. The owner moves this object and says what happens; it draws the form,
    /// bends it down under doors, plays its sounds and hurts. Runs on every PC and sends nothing over the network.
    /// </summary>
    public class FormMonster : MonoBehaviour
    {
        public bool Finished => _state == State.Calm || _state == State.Gone;
        public float AttackMin => _numbers.AttackMin;
        public float AttackMax => _numbers.AttackMax;
        public float AttackTime => _data != null ? _data.Clips["attack"].Length : 3f;
        public float RevealTime => _data != null ? _data.Clips["reveal"].Length : 12f;
        public float Cooldown => _numbers.Cooldown;
        public float WalkSpeed => _numbers.WalkSpeed;
        public float RunSpeed => _numbers.RunSpeed;
        /// <summary>Metres from the floor to the top, now.</summary>
        public float Height => _state == State.Reveal && _body.Time < 3f ? 1.72f : Mathf.Lerp(_numbers.Upright, _numbers.Bent, _low) * FormWearer.Size;
        /// <summary>The enemy that this form belongs to: its blows spare it, and the game knows who did the damage.</summary>
        public Enemy Host;
        /// <summary>
        /// Degrees per second that the body may turn to its target now; 0 = hold still. While it strikes it follows a target that
        /// moves sideways at up to Track metres per second at any distance: faster than a walk, slower than a sprint.
        /// </summary>
        public float TurnSpeed
        {
            get
            {
                if (_state == State.Calm) return 300f;
                if (_state != State.Attack || !_target) return 0f;
                float t = _body.Time;
                if (t > _numbers.Last) return 0f;
                var to = _target.transform.position - transform.position; to.y = 0f;
                float follow = Mathf.Clamp(_numbers.Track / Mathf.Max(.5f, to.magnitude) * Mathf.Rad2Deg, 15f, 300f);
                return t < _numbers.First - .6f ? Mathf.Max(220f, follow) : follow;
            }
        }
        /// <summary>
        /// Metres per second that the body should go forward now: a short step in the wind-up, so that walking off does not help and
        /// running does. 0 outside the wind-up and when the target is near enough.
        /// </summary>
        public float StepSpeed
        {
            get
            {
                if (_state != State.Attack || !_target || _body.Time > _numbers.First || _body.Time < .1f) return 0f;
                var to = _target.transform.position - transform.position; to.y = 0f;
                return Mathf.Clamp((to.magnitude - Mathf.Max(1.2f, _numbers.AttackMax * .55f)) * 5f, 0f, _numbers.Step);
            }
        }
        /// <summary>How far it is bent down, 0..1.</summary>
        public float Bent => _low;

        private enum State { Gone, Reveal, Calm, Attack, Stun, Dying }
        private class Known { public FormData Data; public FormNumbers Numbers; public FormSounds Sounds; }
        private class Strike { public FormNumbers.Blow Blow; public HurtCollider Hurt; public BoxCollider Box; public int Shots; }
        private class Shard { public Transform Piece; public Vector3 Speed, Spin; public float Rest; }

        private static readonly Dictionary<string, Known> Forms = new Dictionary<string, Known>();
        private static readonly FormNumbers None = new FormNumbers();
        private string _folder;
        private FormData _data;
        private FormNumbers _numbers = None;
        private FormSounds _sounds;
        private FormBody _body;
        private State _state;
        private float _speed, _low, _lowWanted, _lowHold, _nextLook, _deadTime;
        private PlayerAvatar _target;
        private Vector3 _aim;
        private readonly List<Strike> _strikes = new List<Strike>();
        private readonly List<Shard> _shards = new List<Shard>();
        private readonly List<LineRenderer> _tracers = new List<LineRenderer>();
        private AudioSource _bed, _voice;
        private readonly AudioSource[] _mouths = new AudioSource[5];
        private int _mouth, _walls, _solid;
        private ParticleSystem _sparks;
        private Material _hot;

        public void Init(string folder)
        {
            _folder = folder;
            _walls = LayerMask.GetMask("Default");
            _solid = LayerMask.GetMask("Default", "StaticGrabObject");
        }

        /// <summary>All forms in the folder, by name.</summary>
        public static string[] Names(string folder) => Directory.GetFiles(folder, "*.form").Select(Path.GetFileNameWithoutExtension).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        private Known Get(string form)
        {
            if (Forms.TryGetValue(form, out var k) && k.Data.Meshes[0]) return k;
            return Forms[form] = new Known
            {
                Data = FormData.Load(Path.Combine(_folder, form + ".form")), Numbers = FormNumbers.Load(Path.Combine(_folder, form + ".txt")), Sounds = FormSounds.Load(_folder, form)
            };
        }

        /// <summary>figure = the visuals of the copied player, may be hidden already; late = seconds since the change began.</summary>
        public void Reveal(Transform figure, string form, float late)
        {
            Build(figure, form);
            _state = State.Reveal;
            late = Mathf.Clamp(late, 0f, RevealTime);
            _body.Play("reveal", 0f, late);
            var sound = _sounds["reveal"];
            if (sound && late < sound.length - .1f) { _voice.clip = sound; _voice.time = late; _voice.Play(); }
        }

        /// <summary>Speed of the real body in metres per second, every frame.</summary>
        public void Move(float speed) => _speed = speed;

        public void Attack(PlayerAvatar target)
        {
            if (_state != State.Calm) return;
            _state = State.Attack;
            _target = target;
            _aim = transform.forward;
            LookForPrey();
            _body.Speed = 1f;
            _body.Play("attack", .15f);
            foreach (var blow in _numbers.Blows) _strikes.Add(new Strike { Blow = blow });
        }

        public void Stun(bool on)
        {
            if (_state == State.Gone || _state == State.Dying || on == (_state == State.Stun)) return;
            StopStrikes();
            if (on) { _voice.Stop(); _state = State.Stun; _body.Speed = 1f; _body.Play("stun", .15f); Say("glitch", .8f); }
            else Calm(.35f);
        }

        /// <summary>Stops a running change or attack at once.</summary>
        public void Cancel()
        {
            if (_state != State.Reveal && _state != State.Attack) return;
            _voice.Stop();
            StopStrikes();
            Calm(.2f);
        }

        /// <summary>Falls to pieces where it stands. Works for one that was killed in disguise too.</summary>
        public void Die(Transform figure, string form)
        {
            if (_state == State.Dying) return;
            if (_state == State.Gone) { Build(figure, form); _body.Play("reveal", 0f); }
            StopStrikes();
            _voice.Stop(); _bed.Stop();
            Say(_sounds["scream"] ? "scream" : "roar", .9f, .72f);
            Say("rip", 1f); Say("clank", .8f);
            _state = State.Dying;
            _deadTime = 0f;
            _body.enabled = false;
            var middle = transform.position + Vector3.up * Height * .5f;
            foreach (var piece in _body.Pieces().ToArray())
            {
                var way = (piece.position - middle) * 1.6f + UnityEngine.Random.insideUnitSphere * 1.4f;
                piece.SetParent(transform, true);
                _shards.Add(new Shard { Piece = piece, Speed = way + Vector3.up * UnityEngine.Random.Range(.4f, 2.2f), Spin = UnityEngine.Random.insideUnitSphere * 420f, Rest = transform.position.y + UnityEngine.Random.Range(.04f, .10f) });
            }
            foreach (var lamp in _body.GetComponentsInChildren<Light>()) lamp.enabled = false;
            Spark(middle, 40);
        }

        public void Hide()
        {
            StopStrikes();
            foreach (var s in _shards) if (s.Piece) Destroy(s.Piece.gameObject);
            _shards.Clear();
            // It is gone only at the end of the frame, and until then it must not play a sound any more.
            if (_body) { _body.Happened -= Happened; _body.gameObject.SetActive(false); Destroy(_body.gameObject); }
            _body = null;
            if (_sparks) _sparks.Clear();
            foreach (var t in _tracers) t.enabled = false;
            if (_voice) { _voice.Stop(); _bed.Stop(); foreach (var m in _mouths) m.Stop(); }
            _state = State.Gone;
            _low = _lowWanted = _speed = 0f;
        }

        private void Build(Transform figure, string form)
        {
            Hide();
            var known = Get(form);
            _data = known.Data; _numbers = known.Numbers; _sounds = known.Sounds;
            if (!figure && PlayerAvatar.instance) figure = PlayerAvatar.instance.playerAvatarVisuals.transform;
            int layer = LayerMask.NameToLayer("Enemy");
            var colour = new Color(.5f, .5f, .5f);
            if (figure)
                foreach (var m in figure.GetComponentsInChildren<MeshRenderer>(true).SelectMany(r => r.sharedMaterials))
                    if (m && m.HasProperty("_AlbedoColor")) { colour = m.GetColor("_AlbedoColor"); break; }
            _body = FormBody.Create(_data, colour, transform, layer, Shader.Find("Standard"));
            if (figure) FormWearer.Wear(_body, new Vector2(_numbers.SinkFrom, _numbers.SinkTo), figure, layer);
            _body.transform.localPosition = Vector3.zero; _body.transform.localRotation = Quaternion.identity; _body.transform.localScale = Vector3.one * FormWearer.Size;
            _body.Happened += Happened;
            _body.Legs(_numbers.Legs);
            Prepare();
            _bed.clip = _sounds["bed"];
        }

        private void Prepare()
        {
            if (_voice) return;
            _voice = Mouth(30f); _bed = Mouth(14f); _bed.loop = true;
            for (int i = 0; i < _mouths.Length; i++) _mouths[i] = Mouth(24f);
            _hot = new Material(Shader.Find("Standard")) { color = Color.black };
            _hot.EnableKeyword("_EMISSION"); _hot.SetColor("_EmissionColor", new Color(1f, .45f, .1f) * 4f);
            for (int i = 0; i < 4; i++)
            {
                var line = new GameObject("Tracer").AddComponent<LineRenderer>();
                line.transform.SetParent(transform, false);
                line.sharedMaterial = _hot; line.startWidth = .012f; line.endWidth = .03f; line.positionCount = 2; line.enabled = false;
                line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _tracers.Add(line);
            }
            _sparks = new GameObject("Sparks").AddComponent<ParticleSystem>();
            _sparks.transform.SetParent(transform, false);
            _sparks.Stop();
            var main = _sparks.main; main.loop = false; main.playOnAwake = false; main.simulationSpace = ParticleSystemSimulationSpace.World; main.gravityModifier = 1.2f;
            main.startLifetime = new ParticleSystem.MinMaxCurve(.15f, .6f); main.startSpeed = new ParticleSystem.MinMaxCurve(1.5f, 5f); main.startSize = new ParticleSystem.MinMaxCurve(.008f, .022f);
            var emission = _sparks.emission; emission.enabled = false;
            var shape = _sparks.shape; shape.shapeType = ParticleSystemShapeType.Sphere; shape.radius = .06f;
            var look = _sparks.GetComponent<ParticleSystemRenderer>(); look.sharedMaterial = _hot; look.renderMode = ParticleSystemRenderMode.Stretch; look.velocityScale = .03f; look.lengthScale = 1.5f;
        }

        private AudioSource Mouth(float far)
        {
            var s = new GameObject("Sound").AddComponent<AudioSource>();
            s.transform.SetParent(transform, false); s.transform.localPosition = Vector3.up;
            s.playOnAwake = false; s.spatialBlend = 1f; s.dopplerLevel = 0f; s.rolloffMode = AudioRolloffMode.Linear; s.minDistance = 2f; s.maxDistance = far;
            if (AudioManager.instance) s.outputAudioMixerGroup = AudioManager.instance.SoundMasterGroup;
            return s;
        }

        private void Say(string sound, float loud, float pitch = 1f)
        {
            var clip = _sounds?[sound];
            if (!clip) return;
            var m = _mouths[_mouth = (_mouth + 1) % _mouths.Length];
            m.clip = clip; m.volume = Mathf.Clamp01(loud); m.pitch = pitch * UnityEngine.Random.Range(.93f, 1.07f); m.Play();
        }

        private void Happened(FormData.Event e)
        {
            if (e.Sparks is Vector3 at) Spark(_body.transform.TransformPoint(at), 14);
            if (_state == State.Reveal && _voice.isPlaying) return;          // the change has its own finished sound
            Say(e.Sound, e.Loudness);
        }

        private void Spark(Vector3 at, int count) { _sparks.transform.position = at; _sparks.Emit(count); }

        private void Calm(float blend)
        {
            _state = State.Calm;
            _body.Speed = 1f;
            _body.Play(_speed > .25f ? "walk" : "idle", blend);
            if (_bed.clip && !_bed.isPlaying) { _bed.volume = .55f; _bed.Play(); }
        }

        private void Update()
        {
            if (_state == State.Gone) return;
            if (_state == State.Dying) { FallApart(); return; }
            if (_state != State.Reveal && Time.time >= _nextLook) { _nextLook = Time.time + .08f; LookForCeiling(); }
            float wanted = _state == State.Reveal ? 0f : _lowWanted;
            if (_state == State.Attack && _low < 1f && Prey()) wanted = 1f;
            _low = Mathf.MoveTowards(_low, wanted, Time.deltaTime * (wanted > _low ? 3.6f : 1.8f));
            _body.Low = Mathf.SmoothStep(0f, 1f, _low);
            float step = StepSpeed;
            _body.StepRate = Mathf.Clamp(step / (_numbers.WalkStride * FormWearer.Size), .8f, 2.6f);
            _body.Stepping = Mathf.MoveTowards(_body.Stepping, step > .2f ? 1f : 0f, Time.deltaTime * 7f);
            if (_state == State.Calm)
            {
                bool walks = _speed > (_body.Playing == "walk" ? .15f : .3f);
                if (walks != (_body.Playing == "walk")) _body.Play(walks ? "walk" : "idle", .25f);
                _body.Speed = walks ? Mathf.Clamp(_speed / (_numbers.WalkStride * FormWearer.Size), .45f, 2.6f) : 1f;
            }
            else if (_state == State.Attack) Strikes();
            foreach (var t in _tracers) if (t.enabled && t.startWidth > 0f) { t.startWidth -= Time.deltaTime * .2f; t.endWidth = t.startWidth * 2.5f; if (t.startWidth <= 0f) t.enabled = false; }
            if ((_state == State.Reveal || _state == State.Attack) && _body.Finished) { StopStrikes(); Calm(.3f); }
        }

        /// <summary>Feels along the way ahead and behind for lintels, low ceilings and narrow gaps, and bends only as far as needed.</summary>
        private void LookForCeiling()
        {
            var up = Vector3.up; var from = transform.position + up * .55f;
            float tall = _numbers.Upright * FormWearer.Size + .1f, small = _numbers.Bent * FormWearer.Size, need = 0f;
            float ahead = 1.7f + Mathf.Clamp(_speed, 0f, 5f) * .5f;
            foreach (int way in new[] { 1, -1 })
            {
                float reach = way > 0 ? ahead : 1.1f;
                if (Physics.Raycast(from, transform.forward * way, out var wall, reach, _walls)) reach = Mathf.Max(0f, wall.distance - .15f);
                for (float d = way > 0 ? 0f : .3f; d <= reach; d += .3f)
                {
                    var at = from + transform.forward * (way * d);
                    if (Physics.SphereCast(at, .18f, up, out var top, tall, _walls))
                        need = Mathf.Max(need, Mathf.InverseLerp(tall, small + .15f, top.distance + .73f));
                    float right = Physics.Raycast(at + up * .5f, transform.right, out var r, 1.5f, _walls) ? r.distance : 1.5f, left = Physics.Raycast(at + up * .5f, -transform.right, out var l, 1.5f, _walls) ? l.distance : 1.5f;
                    if (right + left < 2.2f) need = Mathf.Max(need, Mathf.InverseLerp(_numbers.Side * 2f * FormWearer.Size + .2f, 1.4f, right + left));
                }
            }
            if (need >= _lowWanted) { _lowWanted = need; _lowHold = Time.time + .45f; }
            else if (Time.time > _lowHold) _lowWanted = need;
        }

        private bool _prey;
        private bool Prey() => _prey && _body.Time < 1.6f;

        /// <summary>Is the target near the floor: crouched, crawling, lying or under a table?</summary>
        private void LookForPrey() => _prey = _target && _target.PlayerVisionTarget.VisionTransform.position.y - transform.position.y < 1.05f;

        private static Vector3 Middle(PlayerAvatar p) => p.PlayerVisionTarget.VisionTransform.position - Vector3.up * .15f;

        private void Strikes()
        {
            if (_body.Time < .8f) LookForPrey();
            float t = _body.Time;
            if (_target) _aim = Vector3.RotateTowards(_aim, (Middle(_target) - Muzzle(null)).normalized, Time.deltaTime * Mathf.Deg2Rad * Mathf.Max(38f, TurnSpeed * 1.2f), 0f);
            foreach (var s in _strikes)
            {
                if (s.Blow.Shot)
                {
                    int due = t < s.Blow.From ? 0 : Mathf.FloorToInt((Mathf.Min(t, s.Blow.To) - s.Blow.From) / s.Blow.Every + .001f) + 1;
                    for (; s.Shots < due; s.Shots++) Shoot(s.Blow);
                    continue;
                }
                bool on = t >= s.Blow.From && t <= s.Blow.To;
                if (on && !s.Hurt) Arm(s);
                if (s.Hurt)
                {
                    // from the chest to the piece, so that nobody between them is missed
                    var a = transform.position + Vector3.up * Mathf.Lerp(.9f, .5f, _low); var b = _body.PiecePoint(s.Blow.Piece);
                    float wide = s.Blow.Size * FormWearer.Size * 2f;
                    var way = b - a; way = way.sqrMagnitude < .01f ? transform.forward * .1f : way;
                    s.Hurt.transform.SetPositionAndRotation(a + way * .5f, Quaternion.LookRotation(way));
                    s.Box.size = new Vector3(wide, wide, way.magnitude + wide * .6f);
                    if (!on) { Destroy(s.Hurt.gameObject); s.Hurt = null; }
                }
            }
        }

        private void Arm(Strike s)
        {
            var o = new GameObject("Blow"); o.SetActive(false);
            o.transform.SetParent(transform, false);
            o.layer = LayerMask.NameToLayer("Triggers") >= 0 ? LayerMask.NameToLayer("Triggers") : 2;
            s.Box = o.AddComponent<BoxCollider>(); s.Box.isTrigger = true;
            var h = s.Hurt = o.AddComponent<HurtCollider>();
            float every = s.Blow.Every > 0f ? s.Blow.Every : 10f;
            h.enemyHost = Host;
            h.playerKill = false; h.playerDamage = BorrowMimic.Rules.Scaled(s.Blow.Damage); h.playerDamageCooldown = every; h.playerRayCast = true;
            h.playerHitForce = 4f; h.playerTumbleForce = s.Blow.Damage >= 30 ? 6f : 0f; h.playerTumbleTime = s.Blow.Damage >= 30 ? 1.2f : 0f;
            h.physDestroy = false; h.physHingeDestroy = false; h.physHingeBreak = s.Blow.Damage >= 30; h.physDamageCooldown = every; h.physHitForce = 5f; h.physHitTorque = 3f; h.physRayCast = true;
            h.enemyKill = false; h.enemyDamage = s.Blow.Damage; h.enemyDamageCooldown = every; h.enemyRayCast = true;
            h.hasCustomRaycastPosition = false;
            o.SetActive(true);
        }

        private Vector3 Muzzle(string piece) => _body.PiecePoint(piece ?? _strikes.FirstOrDefault(s => s.Blow.Shot)?.Blow.Piece ?? "core", piece == null ? 0f : .75f);

        /// <summary>One bullet: every PC checks only its own player, the host also what stands in the way.</summary>
        private void Shoot(FormNumbers.Blow blow)
        {
            var from = Muzzle(blow.Piece);
            var flat = transform.forward; var way = Vector3.RotateTowards(flat, _aim, 40f * Mathf.Deg2Rad, 0f);
            way = Quaternion.Euler(UnityEngine.Random.Range(-1.6f, 1.6f), UnityEngine.Random.Range(-1.6f, 1.6f), 0f) * way;
            var start = transform.position + Vector3.up * (from.y - transform.position.y);          // the barrel may poke through a wall, the body does not
            float far = blow.Size;
            if (Physics.Linecast(start, from, _solid)) return;
            if (Physics.Raycast(from, way, out var wall, far, _solid)) far = wall.distance;
            var me = PlayerAvatar.instance;
            if (me && !me.isDisabled)
            {
                var head = me.PlayerVisionTarget.VisionTransform.position; var feet = me.transform.position + Vector3.up * .15f;
                foreach (var p in new[] { head, (head + feet) * .5f, feet })
                {
                    float along = Vector3.Dot(p - from, way);
                    if (along < -.6f || along > far + .1f || Vector3.Distance(p, from + way * along) > .33f) continue;
                    me.playerHealth.Hurt(BorrowMimic.Rules.Scaled(blow.Damage), false, Host ? SemiFunc.EnemyGetIndex(Host) : -1);
                    break;
                }
            }
            if (SemiFunc.IsMasterClientOrSingleplayer() && Physics.SphereCast(from, .08f, way, out var thing, far, LayerMask.GetMask("PhysGrabObject", "PhysGrabObjectCart", "PhysGrabObjectHinge")))
            {
                var enemy = thing.collider.GetComponentInParent<EnemyRigidbody>();
                if (enemy) { if (enemy.enemy != Host && enemy.enemy.HasHealth) enemy.enemy.Health.Hurt(blow.Damage, way); }
                else { var body = thing.collider.GetComponentInParent<Rigidbody>(); if (body) body.AddForceAtPosition(way * 2f, thing.point, ForceMode.Impulse); }
            }
            var line = _tracers.FirstOrDefault(l => !l.enabled) ?? _tracers[0];
            line.SetPosition(0, from); line.SetPosition(1, from + way * far); line.startWidth = .014f; line.endWidth = .035f; line.enabled = true;
            if (far < blow.Size) Spark(from + way * (far - .03f), 5);
        }

        private void StopStrikes()
        {
            foreach (var s in _strikes) if (s.Hurt) Destroy(s.Hurt.gameObject);
            _strikes.Clear();
            foreach (var t in _tracers) t.enabled = false;
        }

        private void FallApart()
        {
            _deadTime += Time.deltaTime;
            foreach (var s in _shards)
            {
                if (!s.Piece) continue;
                s.Speed += Vector3.down * 9.8f * Time.deltaTime;
                var at = s.Piece.position + s.Speed * Time.deltaTime;
                if (at.y < s.Rest) { at.y = s.Rest; s.Speed = new Vector3(s.Speed.x * .55f, s.Speed.y < -1f ? -s.Speed.y * .3f : 0f, s.Speed.z * .55f); s.Spin *= .45f; }
                s.Piece.position = at;
                s.Piece.Rotate(s.Spin * Time.deltaTime, Space.World);
                if (_deadTime > 2.2f) s.Piece.localScale *= Mathf.Max(0f, 1f - Time.deltaTime * 5f);
            }
            if (_deadTime > 3f) Hide();
        }

        private void OnDestroy() { if (_hot) Destroy(_hot); }
    }
}

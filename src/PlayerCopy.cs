using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.Rendering;

namespace BorrowMimic
{
    /// <summary>A scriptless copy of a player's visible body, colours, cosmetics, flashlight and name.</summary>
    internal class PlayerCopy
    {
        internal PlayerAvatar Of { get; private set; }
        internal bool Alive => _body;

        private static readonly int HurtAmount = Shader.PropertyToID("_ColorOverlayAmount");
        private static readonly int HurtColor = Shader.PropertyToID("_ColorOverlay");

        private Transform _anchor;
        private GameObject _body, _light;
        private Animator _animator;
        private Transform _head, _headUp, _headSide, _jaw, _lightSpot, _leftArm, _rightArm;
        private Quaternion _leftPose, _rightPose;
        private float _jawAngle, _jawAmount, _lookX, _lookY, _step, _nameTimer, _nameShown, _occlusionTimer;
        private bool _shown = true, _sprinting;
        private readonly List<Material> _materials = new List<Material>();
        private Transform _figure, _hand;
        private float _hurt;
        internal Transform Figure => _figure;
        private Quaternion _rightGrab;
        private LineRenderer _beam;
        private PhysGrabObject _carried;
        private float _jump = -1f;
        private bool _crouched, _lightOn = true;
        private AudioSource _voice;
        private AudioDistortionFilter _crackle;
        private AudioLowPassFilter _muffle;
        private readonly float[] _samples = new float[256];
        private TextMeshProUGUI _name;

        internal static PlayerCopy Create(PlayerAvatar player, Transform anchor)
        {
            var visuals = player.playerAvatarVisuals;
            var copy = new PlayerCopy { Of = player, _anchor = anchor };
            // An inactive parent keeps the game's scripts in the copy from ever starting.
            var holder = new GameObject("BorrowMimic copy");
            holder.SetActive(false);
            var body = Object.Instantiate(visuals.gameObject, holder.transform);
            copy._body = holder;

            var from = visuals.transform;
            var to = body.transform;
            copy._head = Match(visuals.headLookAtTransform, from, to);
            copy._headUp = Match(visuals.headUpTransform, from, to);
            copy._headSide = Match(visuals.headSideTransform, from, to);
            var talk = visuals.playerAvatarTalkAnimation;
            if (talk && talk.objectToRotate)
            {
                copy._jaw = Match(talk.objectToRotate.transform, from, to);
                copy._jawAngle = talk.rotationMaxAngle;
            }
            // The game's scripts pose the arms: left one holds the flashlight, right one hangs down.
            var left = visuals.GetComponent<PlayerAvatarLeftArm>();
            if (left)
            {
                copy._leftArm = Match(left.leftArmTransform, from, to);
                copy._leftPose = Quaternion.Euler(left.flashlightPose);
            }
            var right = visuals.playerAvatarRightArm;
            if (right)
            {
                copy._rightArm = Match(right.rightArmTransform, from, to);
                copy._rightPose = Quaternion.Euler(right.basePose);
                copy._rightGrab = Quaternion.Euler(right.grabberPose);
                copy._hand = Match(right.grabberTransform, from, to);
            }
            var flashlight = player.flashlightController;
            if (flashlight)
            {
                copy._lightSpot = Match(flashlight.FollowTransformClient, from, to);
                if (copy._lightSpot)
                {
                    copy._light = Object.Instantiate(flashlight.gameObject, holder.transform);
                    var hidden = Match(flashlight.hideTransform, flashlight.transform, copy._light.transform); // folded away on a dead player
                    if (hidden) { hidden.localPosition = Vector3.zero; hidden.localRotation = Quaternion.identity; }
                    Strip(copy._light);
                    copy._light.SetActive(true);
                    copy._light.transform.localScale = Vector3.one; // first: a hidden flashlight has size 0, and nothing in it can be placed
                    // The game's script holds the part that throws the shadow in place every frame. In the copy it has to sit on the flashlight itself.
                    var shape = Match(flashlight.mesh ? flashlight.mesh.transform : null, flashlight.transform, copy._light.transform);
                    var shadow = Match(flashlight.meshShadows ? flashlight.meshShadows.transform : null, flashlight.transform, copy._light.transform);
                    // On the player's own PC the flashlight also moves back from walls.
                    var back = flashlight.toolBackAway ? Match(flashlight.toolBackAway.transform, flashlight.transform, copy._light.transform) : null;
                    if (back && back != copy._light.transform) back.localPosition = flashlight.toolBackAway.StartPosition;
                    if (shape && shadow)
                    {
                        shadow.SetPositionAndRotation(copy._light.transform.position, copy._light.transform.rotation);
                        shadow.localScale = shape.localScale;
                    }
                    foreach (var part in copy._light.GetComponentsInChildren<Transform>(true)) part.gameObject.layer = LayerMask.NameToLayer("Triggers");
                    foreach (var part in copy._light.GetComponentsInChildren<Renderer>(true)) part.enabled = true;
                    foreach (var lamp in copy._light.GetComponentsInChildren<Light>(true)) { lamp.enabled = true; lamp.intensity = 1f; }
                }
            }

            if (visuals.meshParent) Match(visuals.meshParent.transform, from, to)?.gameObject.SetActive(true); // hidden on a dead player
            copy.CreateBeam(player, holder.transform);
            copy._figure = to;

            Strip(body);
            int layer = LayerMask.NameToLayer("PlayerVisuals");
            foreach (var part in body.GetComponentsInChildren<Renderer>(true))
            {
                part.gameObject.layer = layer;
                if (part.shadowCastingMode == ShadowCastingMode.ShadowsOnly) part.shadowCastingMode = ShadowCastingMode.On;
                var own = part.sharedMaterials.Select(m => m ? new Material(m) : null).ToArray();
                part.sharedMaterials = own;
                foreach (var material in own)
                {
                    if (!material) continue;
                    copy._materials.Add(material);
                    if (material.HasProperty(HurtAmount)) material.SetFloat(HurtAmount, 0f);
                }
            }
            copy._animator = body.GetComponent<Animator>();
            if (copy._animator)
            {
                copy._animator.enabled = true;
                copy._animator.fireEvents = false; // the scripts that would receive them are gone
            }
            body.transform.localPosition = Vector3.zero;
            body.transform.localRotation = Quaternion.identity;
            body.SetActive(true);
            holder.SetActive(true);
            copy.CreateVoice(player);
            copy.Place();
            return copy;
        }

        // Same position in the hierarchy, found by child indexes.
        private static Transform Match(Transform part, Transform from, Transform to)
        {
            if (!part || !part.IsChildOf(from)) return null;
            var path = new Stack<int>();
            for (var t = part; t != from; t = t.parent) path.Push(t.GetSiblingIndex());
            foreach (int index in path)
            {
                if (index >= to.childCount) return null;
                to = to.GetChild(index);
            }
            return to;
        }

        // Keeps only what is needed to be seen. Repeats because some components require others.
        private static void Strip(GameObject root)
        {
            for (int pass = 0; pass < 6; pass++)
            {
                bool any = false;
                foreach (var c in root.GetComponentsInChildren<Component>(true).Reverse())
                {
                    if (!c || c is Transform || c is Renderer || c is MeshFilter || c is Animator || c is Light) continue;
                    if (c is ParticleSystem) { ((ParticleSystem)c).Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear); continue; }
                    if (IsRequired(c)) { any = true; continue; }
                    Object.DestroyImmediate(c);
                }
                if (!any) break;
            }
        }

        private static bool IsRequired(Component component)
        {
            var type = component.GetType();
            foreach (var other in component.GetComponents<Component>())
            {
                if (!other || other == component) continue;
                foreach (RequireComponent need in other.GetType().GetCustomAttributes(typeof(RequireComponent), true))
                    if ((need.m_Type0 != null && need.m_Type0.IsAssignableFrom(type)) || (need.m_Type1 != null && need.m_Type1.IsAssignableFrom(type)) ||
                        (need.m_Type2 != null && need.m_Type2.IsAssignableFrom(type))) return true;
            }
            return false;
        }

        private void CreateVoice(PlayerAvatar player)
        {
            // Separate object: the last words may still sound while the body opens.
            var mouth = new GameObject("BorrowMimic voice");
            _voice = mouth.AddComponent<AudioSource>();
            _muffle = mouth.AddComponent<AudioLowPassFilter>();
            _muffle.cutoffFrequency = 22000f;
            _crackle = mouth.AddComponent<AudioDistortionFilter>();
            _crackle.distortionLevel = 0f;
            _crackle.enabled = false;
            _voice.playOnAwake = false;
            _voice.spatialBlend = 1f;
            _voice.dopplerLevel = 0f;
            _voice.rolloffMode = AudioRolloffMode.Linear;
            _voice.minDistance = 1f;
            _voice.maxDistance = 20f;
            var real = player.voiceChatFetched && player.voiceChat ? player.voiceChat : PlayerVoiceChat.instance;
            if (!real || !real.audioSource) return;
            _voice.outputAudioMixerGroup = real.mixerMicrophoneSound;
            _voice.rolloffMode = real.audioSource.rolloffMode;
            _voice.minDistance = real.audioSource.minDistance;
            _voice.maxDistance = real.audioSource.maxDistance;
            _voice.reverbZoneMix = real.audioSource.reverbZoneMix;
            if (_voice.rolloffMode == AudioRolloffMode.Custom)
                _voice.SetCustomCurve(AudioSourceCurveType.CustomRolloff, real.audioSource.GetCustomCurve(AudioSourceCurveType.CustomRolloff));
        }

        private void CreateBeam(PlayerAvatar player, Transform holder)
        {
            var source = player.physGrabber && player.physGrabber.physGrabBeam ? player.physGrabber.physGrabBeam.GetComponent<LineRenderer>() : null;
            if (!source) return;
            _beam = new GameObject("beam").AddComponent<LineRenderer>();
            _beam.transform.SetParent(holder, false);
            _beam.sharedMaterial = new Material(player.physGrabber.physGrabBeamMaterial ? player.physGrabber.physGrabBeamMaterial : source.sharedMaterial);
            // The game's own colour for a normal grab.
            _beam.sharedMaterial.color = new Color(1f, 0.1856f, 0f, 0.15f);
            _beam.sharedMaterial.SetColor("_EmissionColor", new Color(1f, 0.1856f, 0f, 1f));
            _materials.Add(_beam.sharedMaterial);
            _beam.widthCurve = source.widthCurve;
            _beam.widthMultiplier = source.widthMultiplier;
            _beam.colorGradient = source.colorGradient;
            _beam.textureMode = source.textureMode;
            _beam.numCapVertices = source.numCapVertices;
            _beam.shadowCastingMode = ShadowCastingMode.Off;
            _beam.useWorldSpace = true;
            _beam.positionCount = 16;
            _beam.enabled = false;
        }

        /// <summary>Upright at once: the monster takes the pieces over as they are, and a crouching or crawling body has some of them folded away.</summary>
        internal void Stand()
        {
            _crouched = false;
            if (!_animator || !_animator.isActiveAndEnabled) return;
            foreach (var pose in new[] { "Crouching", "Crawling", "Moving", "Sprinting", "Turning", "Jumping", "Falling" }) _animator.SetBool(pose, false);
            for (int n = 0; n < 10; n++) _animator.Update(0.1f);
        }

        /// <summary>Crouching, flashlight and the object it carries.</summary>
        internal void Pose(bool crouch, bool light, PhysGrabObject carried)
        {
            _carried = carried;
            if (_crouched != crouch)
            {
                _crouched = crouch;
                (crouch ? Of.standToCrouchSound : Of.crouchToStandSound)?.Play(_anchor.position);
            }
            if (_lightOn == light || !_light) return;
            _lightOn = light;
            foreach (var part in _light.GetComponentsInChildren<Renderer>(true)) part.enabled = light;
            foreach (var lamp in _light.GetComponentsInChildren<Light>(true)) lamp.enabled = light;
            var real = Of.flashlightController;
            if (real) (light ? real.lightOnAudio : real.lightOffAudio)?.Play(_light.transform.position);
        }

        /// <summary>Crawls to a place under something next to the enemy's body, or back. Only the picture moves, the body would not fit.</summary>
        internal void Under(Vector3? place) => _under = place;

        private Vector3? _under;
        private Vector3 _shift; // from the body to the picture
        private bool _crawls;

        private void Crawl()
        {
            Vector3 wanted = Vector3.zero;
            if (_under.HasValue) { wanted = _under.Value - _anchor.position; if (wanted.magnitude > 4f) wanted = Vector3.zero; }
            _crawls = (wanted - _shift).magnitude > 0.05f;
            _shift = Vector3.MoveTowards(_shift, wanted, (_under.HasValue ? 1.1f : 2f) * Time.deltaTime);
        }

        internal void Jump()
        {
            if (_jump >= 0f || _crouched || !_body) return;
            _jump = 0f;
            Of.jumpSound?.Play(_anchor.position);
            if (!_animator) return;
            _animator.SetTrigger("JumpingImpulse");
            _animator.SetBool("Jumping", true);
            _animator.SetBool("Falling", false);
        }

        // Same rise and fall as a player's jump. Only the picture jumps, the body stays on the ground.
        private float JumpHeight()
        {
            const float time = 0.7f, height = 0.75f;
            if (_jump < 0f) return 0f;
            _jump += Time.deltaTime;
            if (_animator && _jump > time * 0.55f) _animator.SetBool("Falling", true);
            if (_jump >= time)
            {
                _jump = -1f;
                Of.landSound?.Play(_anchor.position);
                if (_animator) { _animator.SetBool("Jumping", false); _animator.SetBool("Falling", false); }
                return 0f;
            }
            float t = _jump / time * 2f - 1f;
            return height * (1f - t * t);
        }

        private void DrawBeam()
        {
            if (!_beam) return;
            _beam.enabled = _carried;
            if (!_carried) return;
            Vector3 from = _hand ? _hand.position : _anchor.position + Vector3.up, to = _carried.centerPoint;
            var middle = from + _body.transform.forward * Vector3.Distance(from, to) * 0.6f;
            for (int i = 0; i < 16; i++)
            {
                float t = i / 15f;
                _beam.SetPosition(i, Vector3.Lerp(Vector3.Lerp(from, middle, t), Vector3.Lerp(middle, to, t), t));
            }
        }

        internal void Hush() { if (_voice) _voice.Stop(); }
        internal bool Speaking => _voice && _voice.isPlaying;

        internal void Say(AudioClip clip)
        {
            if (!_voice) { Object.Destroy(clip); return; }
            if (_voice.clip) Object.Destroy(_voice.clip); // made for this one time
            _voice.clip = clip;
            _voice.volume = Mathf.Clamp01(Plugin.VoiceVolume.Value * 0.5f);
            _voice.Play();
        }

        internal void Show(bool on)
        {
            if (!_body || _shown == on) return;
            _shown = on;
            _body.SetActive(on);
            if (_name && !on) _name.gameObject.SetActive(false);
        }

        private void Place()
        {
            if (!_body || !_anchor) return;
            var turn = _anchor.rotation;
            var flat = new Vector3(_shift.x, 0f, _shift.z);
            // Head first on the way in, then it looks out again.
            if (flat.magnitude > 0.3f)
            {
                turn = Quaternion.LookRotation(_under.HasValue && _crawls ? flat : -flat);
                turn = Quaternion.Slerp(_body.transform.rotation, turn, 6f * Time.deltaTime);
            }
            _body.transform.SetPositionAndRotation(_anchor.position + _shift, turn);
            if (_leftArm) _leftArm.localRotation = _leftPose;
            if (_rightArm) _rightArm.localRotation = _carried ? _rightGrab : _rightPose;
            if (_light && _lightSpot) _light.transform.SetPositionAndRotation(_lightSpot.position, _lightSpot.rotation);
        }

        /// <summary>Called late every frame, after the body has moved and the copy has been animated.</summary>
        internal void Follow(bool walking, bool sprinting, bool turning, PlayerAvatar nearest, float hurt)
        {
            if (!_body) return;
            Crawl();
            Place();
            if (_figure) _figure.localPosition = Vector3.up * JumpHeight();
            DrawBeam();
            if (_animator)
            {
                bool low = _shift.magnitude > 0.3f;
                bool moving = (walking || sprinting || _crawls) && _jump < 0f;
                sprinting &= _jump < 0f && !_crouched && !low;
                _animator.SetBool("Crouching", _crouched || low);
                _animator.SetBool("Crawling", low);
                if (sprinting && !_sprinting) _animator.SetTrigger("SprintingImpulse");
                _sprinting = sprinting;
                _animator.SetBool("Moving", moving);
                _animator.SetBool("Sprinting", sprinting);
                _animator.SetBool("Turning", turning && !moving);
            }
            Look(nearest);
            if (_jaw) _jaw.localRotation = Quaternion.Slerp(_jaw.localRotation, Quaternion.Euler(-_jawAngle * _jawAmount, 0f, 0f), 30f * Time.deltaTime);
            if (hurt != _hurt)
            {
                _hurt = hurt;
                foreach (var material in _materials)
                {
                    if (!material || !material.HasProperty(HurtAmount)) continue;
                    material.SetColor(HurtColor, Color.red);
                    material.SetFloat(HurtAmount, hurt);
                }
            }
            UpdateName();
        }

        private void Look(PlayerAvatar nearest)
        {
            float x = 0f, y = 0f;
            if (nearest && _head && nearest.PlayerVisionTarget && nearest.PlayerVisionTarget.VisionTransform)
            {
                var direction = _body.transform.InverseTransformDirection(nearest.PlayerVisionTarget.VisionTransform.position - _head.position);
                float yaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
                if (direction.magnitude < 8f && Mathf.Abs(yaw) < 80f)
                {
                    y = Mathf.Clamp(yaw, -50f, 50f);
                    x = Mathf.Clamp(-Mathf.Asin(direction.normalized.y) * Mathf.Rad2Deg, -40f, 40f);
                }
            }
            _lookX = Mathf.Lerp(_lookX, x, 5f * Time.deltaTime);
            _lookY = Mathf.Lerp(_lookY, y, 5f * Time.deltaTime);
            if (_headUp) _headUp.localRotation = Quaternion.Euler(_lookX * 0.5f, 0f, 0f);
            if (_headSide) _headSide.localRotation = Quaternion.Euler(0f, _lookY, 0f);
        }

        internal void Footstep(bool sprinting)
        {
            if (Time.time - _step < 0.15f || !Materials.Instance) return;
            _step = Time.time;
            Materials.Instance.Impulse(_anchor.position + Vector3.up * 0.1f, Vector3.down, sprinting ? Materials.SoundType.Heavy : Materials.SoundType.Medium,
                true, true, Of.MaterialTrigger, Materials.HostType.OtherPlayer);
        }

        /// <summary>broken: 0 is the voice as recorded, towards 1 it sinks, wobbles and crackles.</summary>
        internal void UpdateVoice(float broken)
        {
            _jawAmount = 0f;
            if (!_voice || !_anchor) return;
            _voice.transform.position = _head && _shown ? _head.position : _anchor.position + Vector3.up;
            float wobble = Mathf.PerlinNoise(Time.time * 7f, 0.3f) - 0.5f;
            _voice.pitch = broken <= 0f ? 1f : Mathf.Clamp(1f - 0.42f * broken + wobble * 0.35f * broken, 0.4f, 1.2f);
            _crackle.enabled = broken > 0f;
            _crackle.distortionLevel = 0.75f * broken;
            if (!_voice.isPlaying) return;
            _voice.GetOutputData(_samples, 0);
            float sum = 0f;
            foreach (float s in _samples) sum += Mathf.Abs(s);
            _jawAmount = Mathf.Clamp01(sum / _samples.Length * 8f);
            _occlusionTimer -= Time.deltaTime;
            if (_occlusionTimer <= 0f && Camera.main)
            {
                _occlusionTimer = 0.2f;
                bool wall = Physics.Linecast(_voice.transform.position, Camera.main.transform.position, LayerMask.GetMask("Default"), QueryTriggerInteraction.Ignore);
                _muffle.cutoffFrequency = wall ? 1500f : 22000f;
            }
        }

        // Same rules as the game's own name plates: look straight at it, within 15 m, nothing in between.
        private void UpdateName()
        {
            var camera = Camera.main;
            if (!camera || !_head || !WorldSpaceUIParent.instance || !GameplayManager.instance.playerNames || SpectateCamera.instance)
            {
                if (_name) _name.color = Color.clear;
                return;
            }
            if (!_name)
            {
                var plate = Object.Instantiate(WorldSpaceUIParent.instance.playerNamePrefab, WorldSpaceUIParent.instance.transform);
                var script = plate.GetComponent<WorldSpaceUIPlayerName>();
                _name = script.text;
                Object.DestroyImmediate(script);
                _name.text = Of.playerName;
                _name.color = Color.clear;
            }
            _name.gameObject.SetActive(true);
            _nameTimer -= Time.deltaTime;
            if (_nameTimer <= 0f)
            {
                _nameTimer = 0.25f;
                var to = _head.position - camera.transform.position;
                bool seen = to.magnitude < 15f && Vector3.Cross(camera.transform.forward, to).magnitude < 0.6f && Vector3.Dot(camera.transform.forward, to) > 0f &&
                            !Physics.Linecast(camera.transform.position, _head.position, LayerMask.GetMask("Default"), QueryTriggerInteraction.Ignore);
                _nameShown = seen ? Mathf.Min(_nameShown + 0.25f, 1.5f) : Mathf.Min(_nameShown, 1f) - 0.5f;
                _nameShown = Mathf.Max(0f, _nameShown);
            }
            _name.color = Color.Lerp(_name.color, new Color(1f, 1f, 1f, _nameShown >= 1f ? 0.5f : 0f), Time.deltaTime * (_nameShown >= 1f ? 5f : 20f));
            var world = _head.position + Vector3.up * 0.35f;
            _name.fontSize = 20f - Vector3.Distance(world, camera.transform.position);
            PlateRect().anchoredPosition = SemiFunc.UIWorldToCanvasPosition(world);
        }

        // The object directly below the world-space UI parent is the plate itself.
        private RectTransform PlateRect()
        {
            var t = _name.transform;
            while (t.parent && t.parent != WorldSpaceUIParent.instance.transform) t = t.parent;
            return (RectTransform)t;
        }

        internal void Destroy()
        {
            if (_name) Object.Destroy(PlateRect().gameObject);
            if (_voice) { if (_voice.clip) Object.Destroy(_voice.clip); Object.Destroy(_voice.gameObject); }
            if (_body) Object.Destroy(_body);
            foreach (var material in _materials) if (material) Object.Destroy(material);
            _materials.Clear();
            _body = null;
        }
    }
}

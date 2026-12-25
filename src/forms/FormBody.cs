using System;
using System.Collections.Generic;
using UnityEngine;

namespace MimicForms
{
    /// <summary>
    /// A form standing in the world. Plays one movement at a time and blends into the next.
    /// The pieces called p_* belong to the player's own model: the owner reads them with TryGetPlayerPiece.
    /// </summary>
    public class FormBody : MonoBehaviour
    {
        public event Action<FormData.Event> Happened;     // sounds and sparks, in the form's own space
        public string Playing { get; private set; }
        public float Time { get; private set; }
        public bool Finished => _clip != null && !_clip.Loop && Time >= _clip.Length;
        public float Speed = 1f;
        public Vector3 Shift;                             // moves every piece, in the form's space
        /// <summary>0 = upright, 1 = bent down. Mixes each movement with its _low version.</summary>
        public float Low;
        /// <summary>0..1: how much the legs step while another movement plays; StepRate = speed of those steps, 1 = as in the walk.</summary>
        public float Stepping, StepRate = 1f;
        private bool[] _legs;
        private float _step;
        private FormData.Clip _walk;
        private Vector3[] _legAt;
        private Quaternion[] _legTurn;
        private readonly List<int[]> _limbs = new List<int[]>();     // root, middle, foot

        /// <summary>Pieces whose names begin so are legs. Three names = root, middle and foot of a limb: its joints then stay together.</summary>
        public void Legs(string[] names)
        {
            int n = _data.Tracks.Count;
            _legs = new bool[n]; _legAt = new Vector3[n]; _legTurn = new Quaternion[n];
            if (!_data.Clips.TryGetValue("walk", out _walk)) return;
            for (int i = 0; i < n; i++)
            {
                foreach (var name in names) _legs[i] |= _data.Tracks[i].StartsWith(name, System.StringComparison.Ordinal);
                if (!_legs[i]) continue;
                // the middle of the walk; for the height its lowest point, so that no foot goes into the floor
                var sum = Vector3.zero; float low = float.MaxValue; var turn = Vector4.zero; var first = Turn(_walk.Tracks, i * 10);
                for (int k = 0; k < _walk.Frames; k++)
                {
                    int p = (k * n + i) * 10; var at = At(_walk.Tracks, p); sum += at; low = Mathf.Min(low, at.y);
                    var q = Turn(_walk.Tracks, p); float s = Quaternion.Dot(first, q) < 0f ? -1f : 1f; turn += new Vector4(q.x, q.y, q.z, q.w) * s;
                }
                sum /= _walk.Frames; sum.y = low; turn.Normalize();
                _legAt[i] = sum; _legTurn[i] = Quaternion.Inverse(new Quaternion(turn.x, turn.y, turn.z, turn.w));
            }
            _limbs.Clear();
            if (names.Length != 3) return;
            for (int i = 0; i < n; i++)
            {
                if (!_data.Tracks[i].StartsWith(names[0], System.StringComparison.Ordinal)) continue;
                var end = _data.Tracks[i].Substring(names[0].Length);
                int middle = _data.Tracks.IndexOf(names[1] + end), foot = _data.Tracks.IndexOf(names[2] + end);
                if (middle < 0 || foot < 0) continue;
                _limbs.Add(new[] { i, middle, foot });
                _legs[i] = _legs[middle] = _legs[foot] = false;
            }
        }

        /// <summary>Moves the foot as in the walk; the root stays at the body and the middle joint bends to fit.</summary>
        private void StepLimb(int[] limb, int a, int b, float f)
        {
            int n = _data.Tracks.Count, r = limb[0], m = limb[1], h = limb[2];
            if (_size[r].x < .01f || _size[m].x < .01f || _size[h].x < .01f) return;
            int u = (a * n + h) * 10, v = (b * n + h) * 10;
            Vector3 root = _at[r], knee = _at[m], foot = _at[h], goal = foot + (Vector3.Lerp(At(_walk.Tracks, u), At(_walk.Tracks, v), f) - _legAt[h]) * Stepping;
            float l1 = Vector3.Distance(root, knee), l2 = Vector3.Distance(knee, foot), far = Vector3.Distance(root, goal);
            if (l1 < 1e-4f || l2 < 1e-4f || far < 1e-4f) return;
            var way = (goal - root) / far;
            far = Mathf.Clamp(far, Mathf.Abs(l1 - l2) * 1.001f + 1e-4f, .999f * (l1 + l2)); goal = root + way * far;
            float x = (l1 * l1 - l2 * l2 + far * far) / (2f * far), up = Mathf.Sqrt(Mathf.Max(0f, l1 * l1 - x * x));
            var bend = root + way * x + Vector3.ProjectOnPlane(knee - root, way).normalized * up;
            var upper = Quaternion.FromToRotation(knee - root, bend - root); var lower = Quaternion.FromToRotation(foot - knee, goal - bend);
            _turn[r] = upper * _turn[r]; _turn[m] = lower * _turn[m]; _at[m] = bend; _at[h] = goal;
            // the player's own lower leg is the end of the shin and has no joint of its own
            if (_data.Tracks[h].StartsWith("p_", System.StringComparison.Ordinal)) _turn[h] = lower * _turn[h];
            else _turn[h] = Quaternion.Slerp(Quaternion.identity, Quaternion.Slerp(Turn(_walk.Tracks, u), Turn(_walk.Tracks, v), f) * _legTurn[h], Stepping) * _turn[h];
        }

        private static readonly string[][] Jointed = { new[] { "upper", "fore", "palm" }, new[] { "upper", "fore", "hand" }, new[] { "upper", "lower", "paw" }, new[] { "thigh", "shin", "p_leg" } };
        private List<int[]> _mixed;     // root, middle, end, and the player's arm that covers the root (or -1)

        private void FindJoints()
        {
            _mixed = new List<int[]>();
            for (int i = 0; i < _data.Tracks.Count; i++)
                foreach (var names in Jointed)
                {
                    if (!_data.Tracks[i].StartsWith(names[0], StringComparison.Ordinal)) continue;
                    var end = _data.Tracks[i].Substring(names[0].Length);
                    int middle = _data.Tracks.IndexOf(names[1] + end), last = _data.Tracks.IndexOf(names[2] + end);
                    if (middle >= 0 && last >= 0) _mixed.Add(new[] { i, middle, last, _data.Tracks.IndexOf("p_arm" + end) });
                }
        }

        /// <summary>Half bent, a limb's pieces are mixed one by one and would come apart. Its root and end stay where they are, the middle joint moves to fit.</summary>
        private void MixLimb(int[] limb, int a, int b, float f)
        {
            int n = _data.Tracks.Count, r = limb[0], m = limb[1], h = limb[2], skin = limb[3];
            if (_size[r].x < .01f || _size[m].x < .01f || _size[h].x < .01f) return;
            float[] t = _clip.Tracks, l = _bent.Tracks;
            Vector3 Place(float[] c, int i) => Vector3.Lerp(At(c, (a * n + i) * 10), At(c, (b * n + i) * 10), f);
            Quaternion Way(float[] c, int i) => Quaternion.Slerp(Turn(c, (a * n + i) * 10), Turn(c, (b * n + i) * 10), f);
            Vector3 r0 = Place(t, r), m0 = Place(t, m), h0 = Place(t, h), r1 = Place(l, r), m1 = Place(l, m), h1 = Place(l, h);
            float l1 = Mathf.Lerp(Vector3.Distance(r0, m0), Vector3.Distance(r1, m1), Low), l2 = Mathf.Lerp(Vector3.Distance(m0, h0), Vector3.Distance(m1, h1), Low);
            Vector3 root = _at[r], end = _at[h]; float far = Vector3.Distance(root, end);
            if (l1 < 1e-3f || l2 < 1e-3f || far < 1e-3f) return;
            var way = (end - root) / far;
            float grow = far / (.999f * (l1 + l2)); if (grow > 1f) { l1 *= grow; l2 *= grow; }
            float x = Mathf.Clamp((l1 * l1 - l2 * l2 + far * far) / (2f * far), -l1, l1), up = Mathf.Sqrt(Mathf.Max(0f, l1 * l1 - x * x));
            var middle = root + way * x + Vector3.ProjectOnPlane(_at[m] - root, way).normalized * up;
            var along = Vector3.Slerp(Quaternion.Inverse(Way(t, r)) * (m0 - r0).normalized, Quaternion.Inverse(Way(l, r)) * (m1 - r1).normalized, Low);
            var beyond = Vector3.Slerp(Quaternion.Inverse(Way(t, m)) * (h0 - m0).normalized, Quaternion.Inverse(Way(l, m)) * (h1 - m1).normalized, Low);
            var upper = Quaternion.FromToRotation(_turn[r] * along, middle - root); var lower = Quaternion.FromToRotation(_turn[m] * beyond, end - middle);
            if (skin >= 0 && (_at[skin] - root).sqrMagnitude < 4e-4f) _turn[skin] = upper * _turn[skin];
            _turn[r] = upper * _turn[r]; _turn[m] = lower * _turn[m]; _at[m] = middle;
            if (_data.Tracks[h].StartsWith("p_", StringComparison.Ordinal)) _turn[h] = lower * _turn[h];
        }

        private static Vector3 At(float[] t, int p) => new Vector3(t[p], t[p + 1], t[p + 2]);
        private static Quaternion Turn(float[] t, int p) => new Quaternion(t[p + 3], t[p + 4], t[p + 5], t[p + 6]);
        public event Action Posed;
        public void Refresh() => Pose();

        private FormData _data;
        private FormData.Clip _clip, _bent;
        private Transform[] _parts;
        private Vector3[] _at, _size, _fromAt, _fromSize;
        private Quaternion[] _turn, _fromTurn;
        private Material _material;
        private Texture2D _colours, _surface;
        private Light _lamp;
        private float _blend, _blendTime;
        private int _next;

        public static FormBody Create(FormData data, Color player, Transform parent, int layer, Shader shader)
        {
            var body = new GameObject("Mimic form").AddComponent<FormBody>();
            body.transform.SetParent(parent, false);
            body.gameObject.layer = layer;
            body.Build(data, player, layer, shader);
            return body;
        }

        private void Build(FormData data, Color player, int layer, Shader shader)
        {
            _data = data;
            int n = data.Tracks.Count;
            _at = new Vector3[n]; _size = new Vector3[n]; _fromAt = new Vector3[n]; _fromSize = new Vector3[n];
            _turn = new Quaternion[n]; _fromTurn = new Quaternion[n];
            _colours = data.Tinted(player);
            _material = new Material(shader) { mainTexture = _colours };
            _material.EnableKeyword("_EMISSION");
            _material.SetTexture("_EmissionMap", data.Glow);
            _material.SetColor("_EmissionColor", Color.white * 2.2f);
            _surface = data.Surface();
            _material.EnableKeyword("_METALLICGLOSSMAP");
            _material.SetTexture("_MetallicGlossMap", _surface);
            _material.SetFloat("_GlossMapScale", 1f);
            _material.SetFloat("_Metallic", .3f);              // used only where the game has no version of the shader with the map
            _material.SetFloat("_Glossiness", .4f);
            _parts = new Transform[data.Meshes.Count];
            for (int i = 0; i < _parts.Length; i++)
            {
                var part = new GameObject(data.Tracks[i], typeof(MeshFilter), typeof(MeshRenderer)) { layer = layer };
                part.transform.SetParent(transform, false);
                part.GetComponent<MeshFilter>().sharedMesh = data.Meshes[i];
                part.GetComponent<MeshRenderer>().sharedMaterial = _material;
                _parts[i] = part.transform;
            }
            _lamp = new GameObject("Lamp").AddComponent<Light>();
            _lamp.transform.SetParent(transform, false);
            _lamp.type = LightType.Point;
            _lamp.color = new Color(1f, .16f, .06f);
            _lamp.range = 5f;
            _lamp.shadows = LightShadows.None;
        }

        public void Play(string clip, float blend = .2f, float from = 0f)
        {
            if (_clip != null && blend > 0f)
            {
                for (int i = 0; i < _at.Length; i++) _fromAt[i] = _at[i] - Shift; Array.Copy(_turn, _fromTurn, _turn.Length); Array.Copy(_size, _fromSize, _size.Length);
                _blend = _blendTime = blend;
            }
            else _blend = 0f;
            _clip = _data.Clips[clip];
            _data.Clips.TryGetValue(clip + "_low", out _bent);
            Playing = clip;
            Time = from;
            _next = 0;
            while (_next < _clip.Events.Count && _clip.Events[_next].Time < from) _next++;
            Pose();
        }

        /// <summary>World place of one of the form's own pieces; along = distance on its long axis.</summary>
        public Vector3 PiecePoint(string name, float along = 0f)
        {
            int i = _data.Tracks.IndexOf(name);
            return i < 0 ? transform.position : transform.TransformPoint(_at[i] + _turn[i] * Vector3.up * along);
        }

        /// <summary>The form's pieces that are visible now, the player's own ones included.</summary>
        public System.Collections.Generic.IEnumerable<Transform> Pieces()
        {
            foreach (Transform t in transform) if (t.gameObject.activeSelf && t != _lamp.transform) yield return t;
        }

        /// <summary>Place of a player's piece in the form's space. False while that piece is hidden.</summary>
        public bool TryGetPlayerPiece(string name, out Vector3 at, out Quaternion turn, out Vector3 size)
        {
            int i = _data.Tracks.IndexOf(name);
            at = _at[i]; turn = _turn[i]; size = _size[i];
            return size.x > .01f;
        }

        private void LateUpdate()
        {
            if (_clip == null) return;
            Time += UnityEngine.Time.deltaTime * Speed;
            _step += UnityEngine.Time.deltaTime * StepRate;
            _blend = Mathf.Max(0f, _blend - UnityEngine.Time.deltaTime);
            Fire();
            if (Time >= _clip.Length)
            {
                if (_clip.Loop) { Time %= _clip.Length; _next = 0; Fire(); }
                else Time = _clip.Length;
            }
            Pose();
        }

        private void Fire()
        {
            for (; _next < _clip.Events.Count && _clip.Events[_next].Time <= Time; _next++) Happened?.Invoke(_clip.Events[_next]);
        }

        private void Pose()
        {
            float x = Mathf.Min(Time * FormData.Rate, _clip.Frames - 1);
            int a = Mathf.Min((int)x, _clip.Frames - 1), b = Mathf.Min(a + 1, _clip.Frames - 1);
            float f = x - a, old = _blend > 0f ? Mathf.SmoothStep(0f, 1f, _blend / _blendTime) : 0f;
            int n = _data.Tracks.Count;
            var t = _clip.Tracks;
            bool steps = Stepping > .001f && _legs != null && _walk != null;
            float sx = steps ? _step * FormData.Rate % (_walk.Frames - 1) : 0f; int sa = (int)sx; float sf = sx - sa;
            for (int i = 0; i < n; i++)
            {
                int p = (a * n + i) * 10, q = (b * n + i) * 10;
                var size = new Vector3(t[p + 7], t[p + 8], t[p + 9]);
                var later = new Vector3(t[q + 7], t[q + 8], t[q + 9]);
                bool jump = size.x < .01f || later.x < .01f;      // a piece that appears or disappears must not slide in
                float g = jump ? 0f : f;
                _at[i] = Vector3.LerpUnclamped(new Vector3(t[p], t[p + 1], t[p + 2]), new Vector3(t[q], t[q + 1], t[q + 2]), g);
                _turn[i] = Quaternion.SlerpUnclamped(new Quaternion(t[p + 3], t[p + 4], t[p + 5], t[p + 6]), new Quaternion(t[q + 3], t[q + 4], t[q + 5], t[q + 6]), g);
                _size[i] = Vector3.LerpUnclamped(size, later, g);
                if (_bent != null && Low > .001f)
                {
                    var l = _bent.Tracks;
                    var lowSize = new Vector3(l[p + 7], l[p + 8], l[p + 9]);
                    if (lowSize.x > .01f && _size[i].x > .01f)
                    {
                        _at[i] = Vector3.Lerp(_at[i], Vector3.LerpUnclamped(new Vector3(l[p], l[p + 1], l[p + 2]), new Vector3(l[q], l[q + 1], l[q + 2]), g), Low);
                        _turn[i] = Quaternion.Slerp(_turn[i], Quaternion.SlerpUnclamped(new Quaternion(l[p + 3], l[p + 4], l[p + 5], l[p + 6]), new Quaternion(l[q + 3], l[q + 4], l[q + 5], l[q + 6]), g), Low);
                        _size[i] = Vector3.Lerp(_size[i], lowSize, Low);
                    }
                }
            }
            if (_bent != null && Low > .001f && Low < .999f)
            {
                if (_mixed == null) FindJoints();
                foreach (var limb in _mixed) MixLimb(limb, a, b, f);
            }
            for (int i = 0; i < n; i++)
            {
                if (old > 0f && _size[i].x > .01f && _fromSize[i].x > .01f)
                {
                    _at[i] = Vector3.Lerp(_at[i], _fromAt[i], old);
                    _turn[i] = Quaternion.Slerp(_turn[i], _fromTurn[i], old);
                    _size[i] = Vector3.Lerp(_size[i], _fromSize[i], old);
                }
                if (steps && _legs[i])
                {
                    int u = (sa * n + i) * 10, v = u + n * 10;
                    _at[i] += (Vector3.Lerp(At(_walk.Tracks, u), At(_walk.Tracks, v), sf) - _legAt[i]) * Stepping;
                    _turn[i] = Quaternion.Slerp(Quaternion.identity, Quaternion.Slerp(Turn(_walk.Tracks, u), Turn(_walk.Tracks, v), sf) * _legTurn[i], Stepping) * _turn[i];
                }
            }
            if (steps) foreach (var limb in _limbs) StepLimb(limb, sa, sa + 1, sf);
            for (int i = 0; i < n; i++)
            {
                _at[i] += Shift;
                if (i >= _parts.Length) continue;
                bool seen = _size[i].x > .004f;
                if (_parts[i].gameObject.activeSelf != seen) _parts[i].gameObject.SetActive(seen);
                if (!seen) continue;
                _parts[i].localPosition = _at[i]; _parts[i].localRotation = _turn[i]; _parts[i].localScale = _size[i];
            }
            var lamp = _clip.Lamp;
            var place = new Vector3(lamp[a * 4], lamp[a * 4 + 1], lamp[a * 4 + 2]);
            if (_bent != null) place = Vector3.Lerp(place, new Vector3(_bent.Lamp[a * 4], _bent.Lamp[a * 4 + 1], _bent.Lamp[a * 4 + 2]), Low);
            _lamp.transform.localPosition = place;
            _lamp.intensity = 2.5f * lamp[a * 4 + 3];
            Posed?.Invoke();
        }

        private void OnDestroy()
        {
            Destroy(_material);
            Destroy(_colours);
            Destroy(_surface);
        }
    }
}

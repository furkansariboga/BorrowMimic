using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace MimicForms
{
    /// <summary>
    /// Lets a form carry the copied player's own visible pieces: at the start of the reveal they stand exactly as the player does,
    /// then each piece follows its track. Takes only meshes and materials that the running game has already loaded.
    /// </summary>
    public class FormWearer : MonoBehaviour
    {
        /// <summary>Size of a form next to the game's player.</summary>
        public const float Size = 1.45f;
        // The game's player has longer legs than the forms expect. They fold away while the body sinks; each form's numbers say when.
        private const float Extra = .26f, ShortLeg = .5f;

        // First match counts, read from the piece upwards.
        private static readonly (string bone, string track)[] Bones =
        {
            ("ANIM EYE", "p_top"), ("ANIM HEAD TOP", "p_top"), ("ANIM HEAD BOT", "p_head"), ("ANIM ARM L", "p_armL"), ("ANIM ARM R", "p_armR"),
            ("ANIM LEG L TOP", "p_legL"), ("ANIM LEG R TOP", "p_legR"), ("ANIM BODY", "p_body")
        };

        private class Piece { public string Track; public Transform Follow, Turn; public Quaternion Straight = Quaternion.identity; public Vector3 Shift; public bool Limb; }

        private readonly List<Piece> _pieces = new List<Piece>();
        private readonly List<Material> _materials = new List<Material>();
        private FormBody _body;
        private Transform _root;
        private Vector2 _sink;

        /// <summary>figure = the player's visuals, standing. The form is moved to the same place and starts its reveal.</summary>
        public static FormWearer Wear(FormBody body, Vector2 sink, Transform figure, int layer)
        {
            var w = body.gameObject.AddComponent<FormWearer>();
            w._body = body; w._root = body.transform; w._sink = sink;
            w._root.SetPositionAndRotation(figure.position, Quaternion.Euler(0f, figure.eulerAngles.y, 0f));
            w._root.localScale = Vector3.one * Size;
            body.Play("reveal", 0f);
            body.Shift = Vector3.up * (Extra / Size);
            body.Refresh();
            var sources = figure.GetComponentsInChildren<MeshRenderer>(true);
            bool shown = sources.Any(r => r.enabled && r.gameObject.activeInHierarchy);      // a copy that was hidden as a whole still tells which pieces belong to it
            foreach (var source in sources)
            {
                if (shown ? !(source.enabled && source.gameObject.activeInHierarchy) : !Belongs(source.transform, figure)) continue;
                var mesh = source.GetComponent<MeshFilter>();
                if (!mesh || !mesh.sharedMesh || Mathf.Abs(source.transform.lossyScale.x) < .01f) continue;
                Transform bone = null; string track = null;
                for (var t = source.transform; t && t != figure && track == null; t = t.parent)
                    foreach (var pair in Bones) if (t.name.StartsWith(pair.bone)) { track = pair.track; bone = t; break; }
                if (track == null) continue;
                var piece = w._pieces.FirstOrDefault(p => p.Track == track) ?? w.Add(track, bone, source);
                var copy = new GameObject(source.name, typeof(MeshFilter), typeof(MeshRenderer)) { layer = layer };
                copy.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
                copy.transform.localScale = source.transform.lossyScale;
                copy.transform.SetParent(piece.Turn, true);
                copy.GetComponent<MeshFilter>().sharedMesh = mesh.sharedMesh;
                var own = source.sharedMaterials.Select(m => m ? new Material(m) : null).ToArray();
                w._materials.AddRange(own.Where(m => m));
                copy.GetComponent<MeshRenderer>().sharedMaterials = own;
            }
            body.Posed += w.Follow;
            w.Follow();
            return w;
        }

        private static bool Belongs(Transform t, Transform figure)
        {
            for (; t && t != figure; t = t.parent) if (!t.gameObject.activeSelf) return false;
            return true;
        }

        private Piece Add(string track, Transform bone, Renderer mesh)
        {
            var piece = new Piece { Track = track, Follow = new GameObject(track).transform, Turn = new GameObject("Turn").transform, Limb = track.Contains("arm") || track.Contains("leg") };
            piece.Follow.SetParent(_root, false);
            piece.Turn.SetParent(piece.Follow, false);
            _body.TryGetPlayerPiece(track, out var at, out var turn, out var size);
            piece.Follow.localPosition = at; piece.Follow.localRotation = turn; piece.Follow.localScale = size;
            if (piece.Limb)          // later the limb hangs straight along its track, from its own joint
            {
                var joint = piece.Follow.InverseTransformPoint(bone.position);
                piece.Straight = Quaternion.FromToRotation(piece.Follow.InverseTransformPoint(mesh.bounds.center) - joint, Vector3.up);
                piece.Shift = -(piece.Straight * joint);
            }
            _pieces.Add(piece);
            return piece;
        }

        private void Follow()
        {
            float sunk = _body.Playing == "reveal" ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(_sink.x, _sink.y, _body.Time)) : 1f;
            _body.Shift = Vector3.up * (Extra / Size * (1f - sunk));
            foreach (var p in _pieces)
            {
                bool seen = _body.TryGetPlayerPiece(p.Track, out var at, out var turn, out var size);
                if (p.Follow.gameObject.activeSelf != seen) p.Follow.gameObject.SetActive(seen);
                if (!seen) continue;
                if (p.Track.StartsWith("p_leg")) size.y *= Mathf.Lerp(1f, ShortLeg, sunk);
                p.Follow.localPosition = at; p.Follow.localRotation = turn; p.Follow.localScale = size;
                p.Turn.localRotation = Quaternion.Slerp(Quaternion.identity, p.Straight, sunk);
                p.Turn.localPosition = p.Shift * sunk;
            }
        }

        private void OnDestroy() { foreach (var m in _materials) Destroy(m); }
    }
}

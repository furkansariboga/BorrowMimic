using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace MimicForms
{
    /// <summary>One monster form, read from a .form file: meshes, palette and baked movements. Shared by all copies of it.</summary>
    public class FormData
    {
        public class Event { public float Time, Loudness; public string Sound; public Vector3? Sparks; }

        public class Clip
        {
            public float Length;
            public bool Loop;
            public int Frames;
            public float[] Tracks, Lamp;     // 10 numbers per track and frame: place, rotation, size; 4 for the lamp: place, strength
            public readonly List<Event> Events = new List<Event>();
        }

        public const float Rate = 30f;
        public readonly List<string> Tracks = new List<string>();
        public readonly List<Mesh> Meshes = new List<Mesh>();   // for the first tracks; the rest are the player's own pieces
        public readonly Dictionary<string, Clip> Clips = new Dictionary<string, Clip>();
        public Texture2D Colours, Glow;
        private readonly List<string> _names = new List<string>();
        private Color[] _clean, _glow;
        private int _rows;

        public static FormData Load(string path)
        {
            using (var r = new BinaryReader(File.OpenRead(path)))
            {
                var d = new FormData();
                if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "FORM" || r.ReadByte() != 1) throw new InvalidDataException("Not a form file: " + Path.GetFileName(path));
                int columns = r.ReadByte();
                d._rows = r.ReadByte();
                d._clean = new Color[columns * d._rows];
                d._glow = new Color[columns * d._rows];
                for (int c = 0; c < columns; c++)
                {
                    d._names.Add(Name(r));
                    bool glows = r.ReadByte() != 0;
                    for (int y = 0; y < d._rows; y++)
                    {
                        var colour = new Color(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()).gamma;
                        d._clean[y * columns + c] = colour;
                        d._glow[y * columns + c] = glows ? colour : Color.black;
                    }
                }
                d.Glow = d.Picture(d._glow);
                d.Colours = d.Picture(d._clean);

                int parts = r.ReadByte();
                for (int i = 0; i < parts; i++)
                {
                    var mesh = new Mesh { name = Name(r) };
                    int points = r.ReadUInt16(), corners = r.ReadInt32();
                    var at = new Vector3[points]; var normals = new Vector3[points]; var uv = new Vector2[points]; var faces = new int[corners];
                    for (int k = 0; k < points; k++) at[k] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    for (int k = 0; k < points; k++) normals[k] = new Vector3(Half(r), Half(r), Half(r));
                    for (int k = 0; k < points; k++) uv[k] = new Vector2(Half(r), Half(r));
                    for (int k = 0; k < corners; k++) faces[k] = r.ReadUInt16();
                    mesh.vertices = at; mesh.normals = normals; mesh.uv = uv; mesh.triangles = faces;
                    mesh.RecalculateBounds();
                    mesh.UploadMeshData(true);
                    d.Meshes.Add(mesh);
                }

                int tracks = r.ReadByte();
                for (int i = 0; i < tracks; i++) d.Tracks.Add(Name(r));
                int clips = r.ReadByte();
                for (int i = 0; i < clips; i++)
                {
                    string name = Name(r);
                    var clip = new Clip { Length = r.ReadSingle(), Loop = r.ReadBoolean(), Frames = r.ReadUInt16() };
                    int events = r.ReadUInt16();
                    clip.Tracks = Halves(r, clip.Frames * tracks * 10);
                    clip.Lamp = Halves(r, clip.Frames * 4);
                    for (int k = 0; k < events; k++)
                    {
                        var e = new Event { Time = r.ReadSingle(), Loudness = r.ReadSingle(), Sound = Name(r) };
                        bool sparks = r.ReadBoolean();
                        var place = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                        if (sparks) e.Sparks = place;
                        clip.Events.Add(e);
                    }
                    clip.Events.Sort((a, b) => a.Time.CompareTo(b.Time));
                    d.Clips[name] = clip;
                }
                return d;
            }
        }

        /// <summary>The palette with the shell in the copied player's colour.</summary>
        public Texture2D Tinted(Color player)
        {
            var colours = (Color[])_clean.Clone();
            int column = _names.IndexOf("shell");
            for (int y = 0; y < _rows; y++) colours[y * _names.Count + column] = Color.Lerp(player, player * .15f, y / (_rows - 1f));
            return Picture(colours);
        }

        // how metallic and how smooth each colour is; dirt takes the shine away
        private static readonly Dictionary<string, Vector2> Shine = new Dictionary<string, Vector2>
        {
            ["steel"] = new Vector2(.85f, .52f), ["dark"] = new Vector2(.55f, .38f), ["rust"] = new Vector2(.35f, .2f), ["shell"] = new Vector2(.15f, .42f), ["bone"] = new Vector2(0f, .35f),
            ["black"] = new Vector2(.1f, .3f), ["white"] = new Vector2(0f, .6f), ["skin"] = new Vector2(0f, .36f), ["meat"] = new Vector2(0f, .68f), ["tooth"] = new Vector2(0f, .55f), ["eye"] = new Vector2(0f, .85f)
        };

        /// <summary>For the Standard shader: metal in red, smoothness in alpha.</summary>
        public Texture2D Surface()
        {
            var t = new Texture2D(_names.Count, _rows, TextureFormat.RGBA32, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            for (int c = 0; c < _names.Count; c++)
            {
                if (!Shine.TryGetValue(_names[c], out var v)) v = new Vector2(0f, .3f);
                for (int y = 0; y < _rows; y++) t.SetPixel(c, y, new Color(v.x, 0f, 0f, Mathf.Lerp(v.y, v.y * .35f, y / (_rows - 1f))));
            }
            t.Apply(false, false);
            return t;
        }

        private Texture2D Picture(Color[] colours)
        {
            var t = new Texture2D(_names.Count, _rows, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            for (int i = 0; i < colours.Length; i++) colours[i].a = 1f;
            t.SetPixels(colours);
            t.Apply(false, false);
            return t;
        }

        private static string Name(BinaryReader r) => Encoding.ASCII.GetString(r.ReadBytes(r.ReadByte()));
        private static float Half(BinaryReader r) => Mathf.HalfToFloat(r.ReadUInt16());
        private static float[] Halves(BinaryReader r, int count) { var a = new float[count]; for (int i = 0; i < count; i++) a[i] = Half(r); return a; }
    }
}

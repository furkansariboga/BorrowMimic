using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace MimicForms
{
    /// <summary>The small text file beside a form: distances, speeds and what its attack does. Lines of key = value, # starts a comment.</summary>
    public class FormNumbers
    {
        /// <summary>From and To are seconds in the attack; Every = seconds between two hits, 0 = once. Size: radius in the form's units, for shots the range in metres.</summary>
        public class Blow { public bool Shot; public float From, To, Every, Size; public int Damage; public string Piece; }

        public float AttackMin, AttackMax = 3f, Cooldown = 2f, WalkSpeed = 1.5f, RunSpeed = 3f, WalkStride = 1f, SinkFrom = 1f, SinkTo = 1.6f, Upright = 2f, Bent = 1.3f, Side = .7f, Track = 3f, Step = 2.4f;
        public string[] Legs = new string[0];
        /// <summary>When the first blow starts and the last one ends, seconds in the attack.</summary>
        public float First = 1f, Last = 1f;
        public readonly List<Blow> Blows = new List<Blow>();

        public static FormNumbers Load(string path)
        {
            var n = new FormNumbers();
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Split('#')[0]; int cut = line.IndexOf('=');
                if (cut < 0) continue;
                string key = line.Substring(0, cut).Trim(); var v = line.Substring(cut + 1).Split(new[] { ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
                float F(int i) => float.Parse(v[i], CultureInfo.InvariantCulture);
                switch (key)
                {
                    case "attackMin": n.AttackMin = F(0); break;
                    case "attackMax": n.AttackMax = F(0); break;
                    case "cooldown": n.Cooldown = F(0); break;
                    case "walkSpeed": n.WalkSpeed = F(0); break;
                    case "runSpeed": n.RunSpeed = F(0); break;
                    case "walkStride": n.WalkStride = F(0); break;
                    case "sinkFrom": n.SinkFrom = F(0); break;
                    case "sinkTo": n.SinkTo = F(0); break;
                    case "upright": n.Upright = F(0); break;
                    case "bent": n.Bent = F(0); break;
                    case "side": n.Side = F(0); break;
                    case "step": n.Step = F(0); break;
                    case "legs": n.Legs = v; break;
                    case "track": n.Track = F(0); break;
                    case "hit": case "shot": n.Blows.Add(new Blow { Shot = key == "shot", From = F(0), To = F(1), Damage = (int)F(2), Every = F(3), Piece = v[4], Size = F(5) }); break;
                }
            }
            if (n.Blows.Count > 0) { n.First = n.Blows[0].From; n.Last = n.Blows[0].To; foreach (var b in n.Blows) { n.First = Mathf.Min(n.First, b.From); n.Last = Mathf.Max(n.Last, b.To); } }
            return n;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace BorrowMimic
{
    /// <summary>One real phrase of one player.</summary>
    internal class Clip
    {
        internal string Owner;
        internal int Number;
        internal float Seconds;
        internal Scene Scene;
        internal int[] Witnesses; // actor numbers of the players who were close enough to hear it
        internal byte[] Sound;    // as it travels through the network, about 3 KB per second
        internal float At;        // when it arrived
        internal float LastUsed = -9999f;
        internal int Uses;
    }

    /// <summary>
    /// Everything the players have said in this match, on every PC, in memory only. The host picks from it for the mimics:
    /// the phrase whose situation is most like the one the mimic is in. When nothing fits, the mimic keeps quiet.
    /// </summary>
    internal class Memory
    {
        internal const int MostPerPlayer = 400;      // about 4 MB
        internal const float EchoTime = 45f;         // sooner it would sound like an echo
        private const float RepeatTime = 600f;       // the same phrase again
        private const float WitnessTime = 300f;      // somebody who has heard the real one still remembers it
        private const float CloseCall = 2f;          // phrases that fit almost equally well take turns

        private readonly Dictionary<string, List<Clip>> _clips = new Dictionary<string, List<Clip>>();
        private readonly Random _random;

        internal Memory(int? seed = null) => _random = seed.HasValue ? new Random(seed.Value) : new Random();

        internal int Count(string player) => player != null && _clips.TryGetValue(player, out var list) ? list.Count : 0;
        internal Clip Find(string player, int number) => player != null && _clips.TryGetValue(player, out var list) ? list.Find(c => c.Number == number) : null;
        internal void Forget(string player) => _clips.Remove(player);
        internal void Clear() => _clips.Clear();

        internal void Add(Clip clip)
        {
            if (!_clips.TryGetValue(clip.Owner, out var list)) _clips[clip.Owner] = list = new List<Clip>();
            list.RemoveAll(c => c.Number == clip.Number);
            list.Add(clip);
            if (list.Count > MostPerPlayer) list.RemoveAt(0);
        }

        /// <summary>What kind of phrase is looked for.</summary>
        internal class Wish
        {
            internal Cue Any, AnyBefore; // at least one of these: at all, or in the seconds before
            internal Cue Never;          // none of these before or meanwhile
            internal Cue Pretend;        // the mimic wants to be taken for somebody in this situation, whatever its own is
            internal float Longest = 7f;
            internal float Least;        // fewer points than this: better silence. Below zero for an outcry, which fits wherever and with whomever it was
            internal float Again = RepeatTime, Echo = EchoTime; // seconds until the same phrase may be used again, and before it may be used at all
            internal float Loud, Answered, Reply;  // points for each, negative: rather not
        }

        private const Cue Trouble = Cue.Hurt | Cue.Monster | Cue.Broke | Cue.Fell;

        /// <summary>The occasions on which a mimic speaks.</summary>
        internal static readonly Dictionary<string, Wish> Wishes = new Dictionary<string, Wish>
        {
            ["greet"] = new Wish { Any = Cue.Met, Never = Trouble },
            ["follow"] = new Wish { Any = Cue.Together, Never = Trouble | Cue.Carry, Reply = -1f },
            ["smalltalk"] = new Wish { Any = Cue.Together, Never = Trouble, Reply = -1f, Answered = 1f },
            ["reply"] = new Wish { Any = Cue.Together, AnyBefore = Cue.Voices, Never = Trouble, Longest = 3.5f },
            ["chat"] = new Wish { Any = Cue.Together, AnyBefore = Cue.Voices, Never = Trouble, Longest = 2.5f },
            ["alone"] = new Wish { Any = Cue.Alone, Pretend = Cue.Alone, Never = Trouble },
            ["call"] = new Wish { Any = Cue.Alone, Pretend = Cue.Alone, Never = Cue.Broke, Loud = 1.5f, Answered = 2f },
            ["monster"] = new Wish { Any = Cue.Monster, Least = -4f },
            ["scared"] = new Wish { Any = Cue.Monster | Cue.Fell | Cue.Dark, Never = Cue.Broke },
            ["hurt"] = new Wish { Any = Cue.Hurt, Least = -5f, Longest = 4f, Loud = 1f },
            ["loot"] = new Wish { Any = Cue.Grab | Cue.Carry, Pretend = Cue.Carry, Never = Trouble },
            ["broke"] = new Wish { Any = Cue.Broke, Least = -4f },
            ["stare"] = new Wish { Any = Cue.Together, Never = Trouble | Cue.Carry, Longest = 3f, Answered = 1f },
            ["lowhealth"] = new Wish { Any = Cue.WeakFriend, Never = Cue.Broke },
            ["lure"] = new Wish { Any = Cue.Together, Never = Trouble, Answered = 2f, Reply = -1f },
            ["hurry"] = new Wish { Any = Cue.Run | Cue.Parted, Never = Trouble, Loud = 1f, Answered = 1f },
            ["astray_truck"] = new Wish { Any = Cue.Truck, Pretend = Cue.Truck, Never = Trouble, Answered = 1f },
            ["astray_far"] = new Wish { Any = Cue.Alone, Pretend = Cue.Alone, Never = Trouble | Cue.Truck, Answered = 2f, Loud = 1f },
            ["break"] = new Wish { Longest = 4f },  // the voice falls apart, whatever it says
            ["reveal"] = new Wish { Longest = 4f },
            // After the transformation it goes on with the same voice. Nobody has to be deceived any more, so repeating and echoing are fine.
            ["chase"] = new Wish { Any = Cue.Monster | Cue.Hurt | Cue.Fell | Cue.Run, Least = float.MinValue, Longest = 5f, Again = 40f, Echo = 8f, Loud = 1.5f },
            ["strike"] = new Wish { Any = Cue.Monster | Cue.Hurt, Least = float.MinValue, Longest = 2.5f, Again = 40f, Echo = 8f, Loud = 1.5f },
            ["search"] = new Wish { Any = Cue.Alone | Cue.Parted, Pretend = Cue.Alone, Least = float.MinValue, Longest = 5f, Again = 40f, Echo = 8f, Answered = 2f },
            ["plead"] = new Wish { Any = Cue.Hurt | Cue.Weak | Cue.Fell, Pretend = Cue.Hurt, Least = float.MinValue, Longest = 5f, Again = 40f, Echo = 8f, Loud = 1f, Answered = 1f },
            ["taunt"] = new Wish { Longest = 4f, Again = 40f, Echo = 8f }
        };

        /// <summary>How much it matters that both situations have this in common, or not.</summary>
        private static readonly (Cue Cue, float Weight)[] Weights =
        {
            (Cue.Hurt, 5f), (Cue.Monster, 4f), (Cue.Broke, 4f), (Cue.Fell, 4f), (Cue.Met, 2f), (Cue.Alone, 2f), (Cue.Together, 2f), (Cue.Voices, 2f),
            (Cue.Grab, 1.5f), (Cue.Carry, 2f), (Cue.Truck, 1.5f), (Cue.Extraction, 1.5f), (Cue.WeakFriend, 1f), (Cue.Weak, 1f), (Cue.Parted, 1f),
            (Cue.Dark, 1f), (Cue.Crouch, 0.7f), (Cue.Run, 0.7f), (Cue.Jump, 0.5f)
        };

        // Where and how somebody stood is seldom what they talked about.
        private const Cue Place = Cue.Truck | Cue.Extraction | Cue.Dark | Cue.Crouch | Cue.Run | Cue.Jump;

        internal static float Likeness(Scene said, Scene now)
        {
            float points = 0f;
            foreach (var (cue, weight) in Weights)
            {
                bool then = (said.Lately & cue) != 0, here = (now.Lately & cue) != 0;
                if (then && here)
                {
                    points += weight * 0.7f;
                    // The same order, too: first the scare and then the words, or both at once.
                    if ((said.Before & cue) != 0 == ((now.Before & cue) != 0) && (said.During & cue) != 0 == ((now.During & cue) != 0)) points += weight * 0.3f;
                }
                else if (then) points -= (cue & Place) != 0 ? weight * 0.4f : weight; // they talked about something that is not here
                else if (here) points -= weight * 0.4f;
            }
            if (said.Monster != 0 && (said.Lately & now.Lately & Cue.Monster) != 0) points += said.Monster == now.Monster ? 2f : -1f;
            if (said.Thing != 0 && (said.Lately & now.Lately & (Cue.Carry | Cue.Grab)) != 0) points += said.Thing == now.Thing ? 1.5f : -0.5f;
            return points;
        }

        private static bool Fits(Clip clip, Wish wish)
        {
            var scene = clip.Scene;
            return clip.Seconds <= wish.Longest && (wish.Any == 0 || (scene.Lately & wish.Any) != 0) && (wish.AnyBefore == 0 || (scene.Before & wish.AnyBefore) != 0) &&
                   (scene.Lately & wish.Never) == 0;
        }

        /// <summary>Host only. The best phrase of this player for the first occasion that has one, or null. listeners: actor numbers of the players near the mimic.</summary>
        internal Clip Pick(string player, Scene now, ICollection<int> listeners, float time, params string[] occasions)
        {
            if (player == null || !_clips.TryGetValue(player, out var all)) return null;
            foreach (var occasion in occasions)
            {
                if (!Wishes.TryGetValue(occasion, out var wish)) continue;
                var wanted = now.Pretending(wish.Pretend);
                var rated = new List<(Clip Clip, float Points)>();
                foreach (var clip in all)
                {
                    if (time - clip.At < wish.Echo || time - clip.LastUsed < wish.Again || !Fits(clip, wish)) continue;
                    float points = Likeness(clip.Scene, wanted) - 1.5f * clip.Uses;
                    if (clip.Scene.Loud == 2) points += wish.Loud;
                    if (clip.Scene.WasAnswered) points += wish.Answered;
                    if (clip.Scene.IsReply) points += wish.Reply;
                    float age = time - clip.At;
                    if (age < WitnessTime && clip.Witnesses.Any(listeners.Contains)) points -= 6f * (1f - age / WitnessTime);
                    // Something that does not fit gives the mimic away. From the transformation on that does not matter any more.
                    if (points < wish.Least && wish.Any != 0) continue;
                    rated.Add((clip, points));
                }
                if (rated.Count == 0) continue;
                float best = rated.Max(r => r.Points);
                var good = rated.Where(r => r.Points >= best - CloseCall).ToList();
                var chosen = good[_random.Next(good.Count)].Clip;
                chosen.LastUsed = time;
                chosen.Uses++;
                return chosen;
            }
            return null;
        }
    }
}

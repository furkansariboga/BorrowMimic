using System;
using System.Collections.Generic;

namespace BorrowMimic
{
    /// <summary>What can be going on around somebody. Some last (carrying something), some are over at once (being hurt).</summary>
    [Flags]
    internal enum Cue
    {
        None = 0,
        Hurt = 1 << 0,
        Monster = 1 << 1,
        Broke = 1 << 2,       // something valuable was damaged close by
        Fell = 1 << 3,        // a teammate has died
        Grab = 1 << 4,        // picked something valuable up
        Carry = 1 << 5,
        Alone = 1 << 6,
        Together = 1 << 7,
        Met = 1 << 8,         // somebody came after a while alone
        Parted = 1 << 9,      // the last one near has gone
        Voices = 1 << 10,     // somebody else near is talking
        Jump = 1 << 11,
        Crouch = 1 << 12,
        Dark = 1 << 13,       // flashlight off
        Run = 1 << 14,
        Weak = 1 << 15,       // low on health
        WeakFriend = 1 << 16, // somebody near is low on health
        Truck = 1 << 17,
        Extraction = 1 << 18
    }

    /// <summary>
    /// The situation in which something was said: what happened in the seconds before, meanwhile, and in the seconds after.
    /// The same class describes the situation a mimic is in when it wants to say something; then nothing is known about "after".
    /// </summary>
    internal class Scene
    {
        internal const float Span = 4f; // seconds that count as before and after

        internal Cue Before, During, After;
        internal int Monster, Thing; // which kind, 0: none
        internal byte Loud;          // 0 quiet, 1 normal, 2 shouted

        internal Cue Lately => Before | During;
        /// <summary>It was said to somebody who had just stopped talking.</summary>
        internal bool IsReply => (Before & Cue.Voices) != 0;
        /// <summary>Somebody answered. So it was probably a question or a call.</summary>
        internal bool WasAnswered => (After & Cue.Voices) != 0;

        /// <summary>The same scene for somebody who acts as if. Nobody is alone and in company at the same moment.</summary>
        internal Scene Pretending(Cue cue)
        {
            if (cue == 0) return this;
            var gone = (cue & Cue.Alone) != 0 ? Cue.Together | Cue.Met | Cue.Voices : 0;
            return new Scene { Before = Before & ~gone, During = (During & ~gone) | cue, After = After, Monster = Monster, Thing = Thing, Loud = Loud };
        }

        internal const int Size = 21;

        internal void Write(List<byte> to)
        {
            foreach (int value in new[] { (int)Before, (int)During, (int)After, Monster, Thing }) to.AddRange(BitConverter.GetBytes(value));
            to.Add(Loud);
        }

        internal static Scene Read(byte[] from, int at) => new Scene
        {
            Before = (Cue)BitConverter.ToInt32(from, at), During = (Cue)BitConverter.ToInt32(from, at + 4), After = (Cue)BitConverter.ToInt32(from, at + 8),
            Monster = BitConverter.ToInt32(from, at + 12), Thing = BitConverter.ToInt32(from, at + 16), Loud = from[at + 20]
        };

        /// <summary>The same number for the same name on every PC, which string.GetHashCode does not promise.</summary>
        internal static int Kind(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            uint hash = 2166136261;
            foreach (char c in name) hash = (hash ^ c) * 16777619;
            return hash == 0 ? 1 : (int)hash;
        }
    }

    /// <summary>The last seconds of one player's or one mimic's life, so that a scene can be cut out of them afterwards.</summary>
    internal class Diary
    {
        private const float Keep = 25f; // the longest phrase with its before and after fits in
        private struct Entry { internal float Time; internal Cue Cues; internal int Monster, Thing; }

        private readonly List<Entry> _entries = new List<Entry>();

        internal void Clear() => _entries.Clear();

        internal void Note(float time, Cue cues, int monster, int thing)
        {
            _entries.Add(new Entry { Time = time, Cues = cues, Monster = monster, Thing = thing });
            int old = 0;
            while (old < _entries.Count && _entries[old].Time < time - Keep) old++;
            if (old > 20) _entries.RemoveRange(0, old);
        }

        internal Scene Cut(float from, float to)
        {
            var scene = new Scene { Loud = 1 };
            foreach (var entry in _entries)
            {
                if (entry.Time < from - Scene.Span || entry.Time > to + Scene.Span) continue;
                if (entry.Time < from) scene.Before |= entry.Cues;
                else if (entry.Time <= to) scene.During |= entry.Cues;
                else scene.After |= entry.Cues;
                if (entry.Time > to) continue; // what came later was not what they talked about
                if (entry.Monster != 0) scene.Monster = entry.Monster;
                if (entry.Thing != 0) scene.Thing = entry.Thing;
            }
            return scene;
        }
    }
}

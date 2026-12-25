using System;
using System.Collections.Generic;
using System.Linq;
using BorrowMimic;

// Tests of the rules that choose a phrase, without the game: dotnet run --project tests/Choice
internal static class Program
{
    private static int _failed, _number;

    private static void Check(string what, bool ok) { Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) _failed++; }

    private static Clip Say(Memory memory, Cue before, Cue during, Cue after = 0, float at = 0f, float seconds = 2f, byte loud = 1, int monster = 0, int thing = 0, string who = "a", params int[] witnesses)
    {
        var clip = new Clip { Owner = who, Number = _number++, Seconds = seconds, At = at, Witnesses = witnesses, Sound = new byte[5],
            Scene = new Scene { Before = before, During = during, After = after, Loud = loud, Monster = monster, Thing = thing } };
        memory.Add(clip);
        return clip;
    }

    private static Scene Now(Cue before, Cue during, int monster = 0) => new Scene { Before = before, During = during, Monster = monster };
    private static readonly int[] Nobody = new int[0];

    private static int Main()
    {
        const Cue T = Cue.Together, A = Cue.Alone;

        var m = new Memory(1);
        var calm = Say(m, T, T);
        var ouch = Say(m, T | Cue.Hurt, T | Cue.Monster, loud: 2);
        var lost = Say(m, A, A, T | Cue.Voices, loud: 2);
        var owl = Say(m, T, T | Cue.Monster, monster: 7);
        var other = Say(m, T, T | Cue.Monster, monster: 8);
        var answer = Say(m, T | Cue.Voices, T, seconds: 1f);
        var vase = Say(m, T | Cue.Grab | Cue.Carry, T | Cue.Carry, thing: 5);
        Check("hurt: what was said when hurt", m.Pick("a", Now(T, T | Cue.Hurt), Nobody, 100f, "hurt") == ouch);
        Check("hurt: never twice within ten minutes, rather silence", m.Pick("a", Now(T, T | Cue.Hurt), Nobody, 130f, "hurt") == null);
        Check("hurt: again after that", m.Pick("a", Now(T, T | Cue.Hurt), Nobody, 800f, "hurt") == ouch);
        Check("monster: the phrase about the same kind", m.Pick("a", Now(T, T | Cue.Monster, 7), Nobody, 100f, "monster") == owl);
        Check("reply: something said in reply", m.Pick("a", Now(T | Cue.Voices, T), Nobody, 100f, "reply") == answer);
        Check("small talk: nothing about monsters, loot or pain", m.Pick("a", Now(T, T), Nobody, 100f, "smalltalk") == calm);
        Check("call from hiding: what was said alone, although a player is near", m.Pick("a", Now(T, T | Cue.Dark), Nobody, 100f, "call", "alone") == lost);
        Check("loot: also when only the player next to it carries something", m.Pick("a", Now(T, T), Nobody, 100f, "loot") == vase);
        Check("broke: nobody ever said anything about that, so silence", m.Pick("a", Now(T, T | Cue.Broke), Nobody, 100f, "broke") == null);
        Check("unknown player", m.Pick("b", Now(T, T), Nobody, 100f, "smalltalk") == null && m.Pick(null, Now(T, T), Nobody, 100f, "smalltalk") == null);

        m = new Memory(1);
        Say(m, T, T, at: 100f);
        Check("no echo", m.Pick("a", Now(T, T), Nobody, 120f, "smalltalk") == null);
        Check("later it is fine", m.Pick("a", Now(T, T), Nobody, 150f, "smalltalk") != null);

        m = new Memory(1);
        var heard = Say(m, T, T, witnesses: new[] { 3 });
        Check("not to somebody who has just heard the real one", m.Pick("a", Now(T, T), new[] { 3 }, 60f, "smalltalk") == null);
        Check("but to somebody else", m.Pick("a", Now(T, T), new[] { 2 }, 60f, "smalltalk") == heard);

        m = new Memory(1);
        ouch = Say(m, T | Cue.Hurt | Cue.Truck, T | Cue.Truck);
        lost = Say(m, A | Cue.Truck, A | Cue.Truck);
        Check("hurt somewhere else and alone: still cries out", m.Pick("a", Now(A | Cue.Dark, A | Cue.Dark | Cue.Hurt), Nobody, 100f, "hurt") == ouch);
        Check("alone somewhere else", m.Pick("a", Now(A | Cue.Dark, A | Cue.Dark), Nobody, 100f, "alone") == lost);
        Check("no cry of pain because of a mere monster", m.Pick("a", Now(T, T | Cue.Monster), Nobody, 900f, "monster", "scared") == null);

        m = new Memory(1);
        var scream = Say(m, T | Cue.Monster, T | Cue.Run, loud: 2, witnesses: new[] { 3 });
        calm = Say(m, T, T);
        lost = Say(m, A, A);
        Check("monster chases: a scream, also to those who heard it", m.Pick("a", Now(T, T), new[] { 3 }, 10f, "chase", "taunt") == scream);
        Check("then anything rather than silence", m.Pick("a", Now(T, T), new[] { 3 }, 15f, "chase", "taunt") != null);
        m.Find("a", lost.Number).LastUsed = -9999f;
        Check("monster searches: what was said alone", m.Pick("a", Now(T, T), Nobody, 20f, "search", "taunt") == lost);
        ouch = Say(m, T | Cue.Hurt, T);
        Check("or what was said in pain", m.Pick("a", Now(A, A), Nobody, 20f, "plead", "taunt") == ouch);
        Check("the scream again a minute later", m.Pick("a", Now(T, T), Nobody, 75f, "chase", "taunt") == scream);

        m = new Memory(1);
        for (int i = 0; i < 12; i++) Say(m, T, T);
        var said = Enumerable.Range(0, 12).Select(i => m.Pick("a", Now(T, T), Nobody, 100f + i, "smalltalk")).ToList();
        Check("twelve phrases, no repeat", said.All(c => c != null) && said.Distinct().Count() == 12 && m.Pick("a", Now(T, T), Nobody, 120f, "smalltalk") == null);

        m = new Memory(1);
        var met = Say(m, A, T | Cue.Met);
        Say(m, T, T);
        Check("greeting", m.Pick("a", Now(A, T | Cue.Met), Nobody, 100f, "greet", "smalltalk") == met);
        Check("before it transforms anything will do", m.Pick("a", Now(T, T), Nobody, 100f, "break") != null);
        m.Forget("a");
        Check("forgotten", m.Count("a") == 0 && m.Pick("a", Now(T, T), Nobody, 999f, "break") == null);

        m = new Memory(1);
        for (int i = 0; i < Memory.MostPerPlayer + 50; i++) Say(m, T, T);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 1000; i++) m.Pick("a", Now(T, T), Nobody, 100f + i, "smalltalk", "follow");
        Check($"at most {Memory.MostPerPlayer} phrases, {clock.Elapsed.TotalMilliseconds / 1000:0.00} ms for a choice", m.Count("a") == Memory.MostPerPlayer && clock.ElapsedMilliseconds < 1500);

        var diary = new Diary();
        for (float t = 0f; t < 20f; t += 0.2f)
            diary.Note(t, (t < 8f ? A : T) | (t > 7.9f && t < 8.1f ? Cue.Met : 0) | (t > 13f && t < 14f ? Cue.Voices : 0) | (t > 17f ? Cue.Hurt : 0), t > 15f ? 9 : 0, 0);
        var scene = diary.Cut(10f, 12f);
        Check("before, meanwhile, after", scene.Before == (A | T | Cue.Met) && scene.During == T && scene.WasAnswered && !scene.IsReply && (scene.After & Cue.Hurt) == 0 && scene.Monster == 0);
        var bytes = new List<byte>();
        scene.Write(bytes);
        var copy = Scene.Read(bytes.ToArray(), 0);
        Check("the same after the network", bytes.Count == Scene.Size && copy.Before == scene.Before && copy.During == scene.During && copy.After == scene.After && copy.Loud == scene.Loud);
        Check("the same number for a name everywhere", Scene.Kind("Duck") == Scene.Kind("Duck") && Scene.Kind("Duck") != Scene.Kind("Robe") && Scene.Kind("") == 0);
        Check("every occasion the mimic uses is known", new[] { "greet", "follow", "smalltalk", "reply", "chat", "alone", "call", "monster", "scared", "hurt", "loot", "broke", "stare", "lowhealth", "lure", "hurry", "astray_truck", "astray_far", "break", "reveal", "chase", "strike", "search", "plead", "taunt" }.All(Memory.Wishes.ContainsKey));

        Console.WriteLine(_failed == 0 ? "all passed" : _failed + " FAILED");
        return _failed;
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace BorrowMimic
{
    /// <summary>
    /// Runs on every player's PC and listens only to that player's own microphone, after the game's noise
    /// suppression and only while the game itself would transmit it (muted means not recorded).
    /// Cuts it into phrases, notes what was going on before, meanwhile and afterwards, and hands both to everybody in the room.
    /// Dead players talk about other things, so nothing they say is kept.
    /// </summary>
    internal class VoiceCapture : MonoBehaviour
    {
        private const float LoudEnough = 0.012f;
        private const float MaxPhrase = 7f;          // seconds; longer ones are cut off and not kept
        private const float TurnPause = 0.35f;       // the player has stopped talking, a mimic may answer
        private const float PhrasePause = 0.6f;      // the phrase is complete
        private const float CleanEnough = 7f;        // speech above noise, see Audio.Quality
        private const float PhraseInterval = 6f, EventInterval = 1.5f; // seconds between kept phrases, ordinary ones and those about something that just happened
        private const Cue Events = Cue.Hurt | Cue.Monster | Cue.Broke | Cue.Fell | Cue.Met | Cue.Grab;

        /// <summary>One uninterrupted piece of speech as the microphone delivered it.</summary>
        internal class Take
        {
            internal List<float> Data;
            internal int Rate;
            internal float Speech; // seconds of actual sound
            internal bool Whole;   // ended with a pause, not cut by the length limit
        }

        // Waits for what happens after it.
        private class Said { internal short[] Pcm; internal float From, To; internal byte Loud; internal int[] Witnesses; }

        private static readonly object Gate = new object();
        private static List<float> _phrase = new List<float>();
        private static float _phraseSpeech, _silence;
        private static volatile bool _enabled, _talking;
        private static int _lastFrame, _rate; // milliseconds; the game stops sending frames when the microphone closes
        internal static readonly ConcurrentQueue<Take> Finished = new ConcurrentQueue<Take>();

        internal static readonly Moment Around = new Moment();
        private readonly Queue<Said> _said = new Queue<Said>();
        private float _lastKept = -999f, _usualLevel;
        private int _number;
        private bool _toldTalking;
        private float _tellAgain;
        private string _room;

        [HarmonyPatch]
        internal static class MicPatch
        {
            [HarmonyPatch(typeof(PlayerVoiceChat.LocalVoicePlaybackProcessor), "ProcessedFrame", typeof(short[]), typeof(bool))]
            [HarmonyPostfix]
            private static void Shorts(short[] _samples, bool _active, bool ___captureEnabled, int ___samplingRate, int ___channels)
            {
                if (_enabled) Feed(_samples.Length, i => _samples[i] / 32768f, _active && ___captureEnabled, ___samplingRate, ___channels);
            }

            [HarmonyPatch(typeof(PlayerVoiceChat.LocalVoicePlaybackProcessor), "ProcessedFrame", typeof(float[]), typeof(bool))]
            [HarmonyPostfix]
            private static void Floats(float[] _samples, bool _active, bool ___captureEnabled, int ___samplingRate, int ___channels)
            {
                if (_enabled) Feed(_samples.Length, i => _samples[i], _active && ___captureEnabled, ___samplingRate, ___channels);
            }
        }

        // Audio thread.
        private static void Feed(int length, Func<int, float> sample, bool open, int rate, int channels)
        {
            try
            {
                lock (Gate)
                {
                    int frames = length / Math.Max(1, channels);
                    if (frames == 0 || rate <= 0) return;
                    _lastFrame = Environment.TickCount;
                    _rate = rate;
                    float energy = 0f;
                    for (int i = 0; i < frames; i++)
                    {
                        float v = sample(i * channels);
                        energy += v * v;
                        if (open) _phrase.Add(v);
                    }
                    float seconds = (float)frames / rate;
                    bool speech = open && Math.Sqrt(energy / frames) > LoudEnough;
                    if (speech) { _phraseSpeech += seconds; _silence = 0f; }
                    else
                    {
                        _silence += seconds;
                        // Nothing said yet: keep only a short lead-in.
                        if (_phraseSpeech <= 0f && _phrase.Count > rate / 5) _phrase.RemoveRange(0, _phrase.Count - rate / 5);
                    }
                    if (_phraseSpeech > 0.25f) _talking = true;
                    if (_silence > TurnPause) _talking = false;
                    if (_phraseSpeech > 0f && (_silence > PhrasePause || _phrase.Count > MaxPhrase * rate)) EndPhrase(rate);
                }
            }
            catch (Exception)
            {
                // Never let a problem here reach the game's voice thread.
                _enabled = false;
            }
        }

        // No frames, so nobody else ends the phrase.
        private static void CloseWhenSilent()
        {
            lock (Gate)
            {
                if ((!_talking && _phraseSpeech <= 0f) || Environment.TickCount - _lastFrame < 400) return;
                _talking = false;
                _silence = PhrasePause + 0.01f;
                if (_rate > 0) EndPhrase(_rate);
            }
        }

        private static void EndPhrase(int rate)
        {
            if (_phraseSpeech >= 0.3f)
                Finished.Enqueue(new Take { Data = _phrase, Rate = rate, Speech = _phraseSpeech, Whole = _silence > PhrasePause });
            _phrase = new List<float>();
            _phraseSpeech = _silence = 0f;
        }

        private void Clear()
        {
            lock (Gate)
            {
                _phrase = new List<float>();
                _phraseSpeech = _silence = 0f;
                _talking = false;
            }
            while (Finished.TryDequeue(out _)) { }
            _said.Clear();
            _mimicVoice.Clear();
            Around.Clear();
        }

        private void Update()
        {
            string room = Photon.Pun.PhotonNetwork.InRoom ? Photon.Pun.PhotonNetwork.CurrentRoom.Name : null;
            if (room != _room)
            {
                _room = room;
                Clear();
            }
            bool allowed = Plugin.ShareMyVoice.Value && Plugin.NoticeAnswered.Value;
            if (!allowed && _enabled)
            {
                Clear();
                VoiceNet.Instance.SendForgetMe();
            }
            _enabled = room != null && allowed;

            var me = PlayerAvatar.instance;
            if (!me || string.IsNullOrEmpty(me.steamID)) return;
            if (!GameDirector.instance || !EnemyDirector.instance) return;
            // Between two matches in the same room: what was said belongs to the last one.
            if (SemiFunc.RunIsLobbyMenu()) { if (_said.Count > 0) Clear(); return; }
            Around.Watch(me);
            Listen(me);
            CloseWhenSilent();
            bool talking = _enabled && _talking && !me.isDisabled;
            // The host forgets after 8 seconds, so a long story needs a reminder.
            if (talking != _toldTalking || (talking && Time.time > _tellAgain))
            {
                _toldTalking = talking;
                _tellAgain = Time.time + 4f;
                VoiceNet.Instance.SendTalking(me, talking);
            }
            if (Finished.TryDequeue(out var take) && allowed) Consider(me, take);
            if (_said.Count > 0 && Time.time > _said.Peek().To + Scene.Span) Keep(me, _said.Dequeue());
        }

        // When a mimic could be heard here. Without headphones the microphone picks it up, and its phrase would come back as a new one of this player.
        private readonly List<Vector2> _mimicVoice = new List<Vector2>();

        private void Listen(PlayerAvatar me)
        {
            if (!Mimic.AnyVoiceNear(me.transform.position, 25f)) return;
            int last = _mimicVoice.Count - 1;
            if (last >= 0 && Time.time - _mimicVoice[last].y < 0.3f) _mimicVoice[last] = new Vector2(_mimicVoice[last].x, Time.time);
            else _mimicVoice.Add(new Vector2(Time.time, Time.time));
            if (_mimicVoice.Count > 20) _mimicVoice.RemoveAt(0);
        }

        /// <summary>A mimic was talking for more than a third of this phrase. The microphone is up to 0.4 seconds late.</summary>
        private bool Echo(float from, float to)
        {
            float both = 0f;
            foreach (var voice in _mimicVoice) both += Mathf.Max(0f, Mathf.Min(to, voice.y + 0.4f) - Mathf.Max(from, voice.x));
            return both > 0.33f * (to - from);
        }

        private void Consider(PlayerAvatar me, Take take)
        {
            if (!take.Whole || me.isDisabled || !SemiFunc.RunIsLevel()) return;
            var pcm = Audio.Trim(Audio.Resample(take.Data, take.Rate));
            if (Audio.Quality(pcm) < CleanEnough) return;
            if (Echo(Time.time - PhrasePause - (float)pcm.Length / Audio.Rate, Time.time - PhrasePause)) { Plugin.Log.LogDebug("Phrase dropped: it may be a mimic from the loudspeakers"); return; }
            // Louder or quieter than this player usually is.
            float level = Audio.Level(pcm);
            byte loud = (byte)(_usualLevel <= 0f ? 1 : level > _usualLevel * 1.8f ? 2 : level < _usualLevel * 0.5f ? 0 : 1);
            _usualLevel = _usualLevel <= 0f ? level : Mathf.Lerp(_usualLevel, level, 0.15f);
            float end = Time.time - PhrasePause;
            _said.Enqueue(new Said { Pcm = pcm, From = end - (float)pcm.Length / Audio.Rate, To = end, Loud = loud, Witnesses = Moment.Listeners(me.transform.position, me) });
        }

        private void Keep(PlayerAvatar me, Said said)
        {
            var scene = Around.Diary.Cut(said.From, said.To);
            scene.Loud = said.Loud;
            if (said.To - _lastKept < ((scene.Lately & Events) != 0 ? EventInterval : PhraseInterval)) return;
            _lastKept = said.To;
            VoiceNet.Instance.ShareClip(new Clip { Owner = me.steamID, Number = _number++, Seconds = (float)said.Pcm.Length / Audio.Rate, Scene = scene, Witnesses = said.Witnesses }, said.Pcm);
            Plugin.Log.LogDebug($"Phrase kept: before {scene.Before}; meanwhile {scene.During}; after {scene.After}; loud {scene.Loud}");
        }
    }
}

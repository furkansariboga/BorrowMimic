using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace MimicForms
{
    /// <summary>The sounds of one form, read from plain 16 bit mono wav files called form-sound.wav.</summary>
    public class FormSounds
    {
        private readonly Dictionary<string, AudioClip> _clips = new Dictionary<string, AudioClip>();

        public static FormSounds Load(string folder, string form)
        {
            var s = new FormSounds();
            foreach (var path in Directory.GetFiles(folder, form + "-*.wav")) s._clips[Path.GetFileNameWithoutExtension(path).Substring(form.Length + 1)] = Read(path);
            return s;
        }

        public AudioClip this[string name] => _clips.TryGetValue(name, out var clip) ? clip : null;

        private static AudioClip Read(string path)
        {
            var b = File.ReadAllBytes(path);
            int rate = BitConverter.ToInt32(b, 24), at = 12;
            if (BitConverter.ToInt16(b, 22) != 1 || BitConverter.ToInt16(b, 34) != 16) throw new InvalidDataException("Not a 16 bit mono wav: " + Path.GetFileName(path));
            while (!(b[at] == 'd' && b[at + 1] == 'a' && b[at + 2] == 't' && b[at + 3] == 'a')) at += 8 + BitConverter.ToInt32(b, at + 4);
            int count = Mathf.Min(BitConverter.ToInt32(b, at + 4), b.Length - at - 8) / 2;
            var x = new float[count];
            for (int i = 0; i < count; i++) x[i] = BitConverter.ToInt16(b, at + 8 + 2 * i) / 32768f;
            var clip = AudioClip.Create(Path.GetFileNameWithoutExtension(path), count, 1, rate, false);
            clip.SetData(x, 0);
            return clip;
        }
    }
}

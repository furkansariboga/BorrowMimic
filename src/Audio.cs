using System;
using System.Collections.Generic;
using System.Linq;
using Photon.Voice;
using POpusCodec;
using POpusCodec.Enums;
using UnityEngine;

namespace BorrowMimic
{
    internal static class Audio
    {
        internal const int Rate = 24000;

        internal static AudioClip ToClip(short[] pcm, string name)
        {
            var data = new float[pcm.Length];
            for (int i = 0; i < pcm.Length; i++) data[i] = pcm[i] / 32768f;
            var clip = AudioClip.Create(name, Math.Max(1, data.Length), 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        /// <summary>Without the silence at both ends, except for a breath.</summary>
        internal static short[] Trim(short[] pcm)
        {
            int window = Rate / 100, first = -1, last = 0;
            for (int at = 0; at + window <= pcm.Length; at += window)
            {
                double sum = 0;
                for (int i = at; i < at + window; i++) sum += (double)pcm[i] * pcm[i];
                if (Math.Sqrt(sum / window) < 260) continue; // 0.008 of full scale
                if (first < 0) first = at;
                last = at + window;
            }
            if (first < 0) return pcm;
            int from = Math.Max(0, first - Rate / 10), to = Math.Min(pcm.Length, last + Rate / 6), fade = Rate / 100;
            var result = new short[to - from];
            Array.Copy(pcm, from, result, 0, result.Length);
            for (int i = 0; i < fade && i < result.Length; i++)
            {
                result[i] = (short)(result[i] * i / fade);
                result[result.Length - 1 - i] = (short)(result[result.Length - 1 - i] * i / fade);
            }
            return result;
        }

        /// <summary>Average loudness, 0 to 1.</summary>
        internal static float Level(short[] pcm)
        {
            double sum = 0;
            foreach (short v in pcm) sum += (double)v * v;
            return pcm.Length == 0 ? 0f : (float)(Math.Sqrt(sum / pcm.Length) / 32768.0);
        }

        /// <summary>Mono, linear resampling to 24 kHz with a small box filter when the rate goes down.</summary>
        internal static short[] Resample(List<float> source, int rate)
        {
            if (rate == Rate)
            {
                var same = new short[source.Count];
                for (int i = 0; i < same.Length; i++) same[i] = Short(source[i]);
                return same;
            }
            double step = (double)rate / Rate;
            var result = new short[(int)(source.Count / step)];
            for (int i = 0; i < result.Length; i++)
            {
                double at = i * step;
                if (step > 1.0)
                {
                    int from = (int)at, to = Math.Min(source.Count, Math.Max(from + 1, (int)(at + step)));
                    float sum = 0f;
                    for (int j = from; j < to; j++) sum += source[j];
                    result[i] = Short(sum / (to - from));
                }
                else
                {
                    int a = (int)at, b = Math.Min(a + 1, source.Count - 1);
                    float t = (float)(at - a);
                    result[i] = Short(source[a] * (1f - t) + source[b] * t);
                }
            }
            return result;
        }

        private static short Short(float v) => (short)(Math.Max(-1f, Math.Min(1f, v)) * 32767f);

        /// <summary>
        /// How clean a phrase is: speech above background noise in dB, minus points for clipping,
        /// whispering and very short phrases.
        /// </summary>
        internal static float Quality(short[] pcm)
        {
            int window = Rate / 50;
            var levels = new List<double>();
            int clipped = 0;
            for (int at = 0; at + window <= pcm.Length; at += window)
            {
                double sum = 0;
                for (int i = at; i < at + window; i++)
                {
                    double v = pcm[i] / 32768.0;
                    sum += v * v;
                    if (pcm[i] > 32400 || pcm[i] < -32400) clipped++;
                }
                levels.Add(Math.Sqrt(sum / window) + 1e-5);
            }
            if (levels.Count < 10) return 0f;
            levels.Sort();
            double noise = levels[levels.Count / 20], speech = levels[levels.Count * 7 / 10];
            double score = Math.Min(40.0, 20.0 * Math.Log10(speech / noise));
            score -= Math.Min(30.0, 3000.0 * clipped / pcm.Length);
            if (speech < 0.03) score -= 10.0;
            if (pcm.Length < 1.5f * Rate) score -= 5.0;
            return (float)score;
        }

        private const byte Plain = 0, Opus = 1;
        private const int Frame = Rate / 50;

        /// <summary>
        /// Sound for the network with the game's own voice codec: about 3 KB per second for a line. First byte: format, then the sample count.
        /// </summary>
        internal static byte[] Pack(short[] pcm, int bitsPerSecond)
        {
            try
            {
                var data = new List<byte>() { Opus };
                data.AddRange(BitConverter.GetBytes(pcm.Length));
                using (var encoder = new OpusEncoder(SamplingRate.Sampling24000, Channels.Mono, bitsPerSecond, OpusApplicationType.Audio, Delay.Delay20ms) { UseInbandFEC = false, PacketLossPercentage = 0 })
                {
                    encoder.Output = (packet, _) =>
                    {
                        data.Add((byte)packet.Count);
                        data.Add((byte)(packet.Count >> 8));
                        for (int i = 0; i < packet.Count; i++) data.Add(packet.Array[packet.Offset + i]);
                    };
                    var frame = new short[Frame];
                    // One frame more than the sound has: the codec answers a little late.
                    for (int at = 0; at < pcm.Length + Frame; at += Frame)
                    {
                        int have = Math.Max(0, Math.Min(Frame, pcm.Length - at)), before = data.Count;
                        Array.Clear(frame, 0, Frame);
                        Array.Copy(pcm, Math.Min(at, pcm.Length), frame, 0, have);
                        encoder.Encode(frame);
                        if (data.Count == before) data.AddRange(new byte[2]); // the codec had nothing to say: silence
                    }
                }
                return data.ToArray();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning("The game's voice codec did not work, sending larger packets: " + e.Message);
                var plain = Compress(pcm);
                var data = new byte[plain.Length + 1];
                data[0] = Plain;
                plain.CopyTo(data, 1);
                return data;
            }
        }

        internal static short[] Unpack(byte[] data)
        {
            if (data.Length < 5) throw new FormatException("bad audio");
            if (data[0] == Plain) return Decompress(data.Skip(1).ToArray());
            int count = BitConverter.ToInt32(data, 1), late = Rate / 154; // 6.5 ms, the codec's own delay
            if (count < 0 || count > 60 * Rate) throw new FormatException("bad audio length");
            var pcm = new short[count];
            int at = -late;
            using (var decoder = new OpusDecoder<short>(o =>
            {
                for (int i = 0; i < o.Buf.Length; i++, at++) if (at >= 0 && at < count) pcm[at] = o.Buf[i];
            }, SamplingRate.Sampling24000, Channels.Mono, Frame))
            {
                for (int i = 5; i + 2 <= data.Length;)
                {
                    int size = data[i] | data[i + 1] << 8;
                    i += 2;
                    if (size > data.Length - i) throw new FormatException("bad audio packet");
                    if (size == 0) { at += Frame; continue; }
                    var packet = new FrameBuffer(data, i, size, 0, 0, null);
                    try { decoder.DecodePacket(ref packet, false); }
                    finally { packet.Release(); }
                    i += size;
                }
            }
            return pcm;
        }

        // IMA ADPCM: 4 bits per sample, 12 KB per second at 24 kHz. Header: sample count (int32).
        private static readonly int[] IndexTable = { -1, -1, -1, -1, 2, 4, 6, 8 };
        private static readonly int[] StepTable =
        {
            7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118,
            130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060,
            1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484,
            7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
        };

        internal static byte[] Compress(short[] pcm)
        {
            var data = new byte[4 + (pcm.Length + 1) / 2];
            BitConverter.GetBytes(pcm.Length).CopyTo(data, 0);
            int predicted = 0, index = 0;
            for (int i = 0; i < pcm.Length; i++)
            {
                int step = StepTable[index], diff = pcm[i] - predicted, code = 0;
                if (diff < 0) { code = 8; diff = -diff; }
                if (diff >= step) { code |= 4; diff -= step; }
                if (diff >= step >> 1) { code |= 2; diff -= step >> 1; }
                if (diff >= step >> 2) code |= 1;
                Advance(code, ref predicted, ref index);
                data[4 + i / 2] |= (byte)(i % 2 == 0 ? code : code << 4);
            }
            return data;
        }

        internal static short[] Decompress(byte[] data)
        {
            int count = BitConverter.ToInt32(data, 0);
            if (count < 0 || count > (data.Length - 4) * 2) throw new FormatException("bad audio length");
            var pcm = new short[count];
            int predicted = 0, index = 0;
            for (int i = 0; i < count; i++)
            {
                int code = i % 2 == 0 ? data[4 + i / 2] & 15 : data[4 + i / 2] >> 4;
                Advance(code, ref predicted, ref index);
                pcm[i] = (short)predicted;
            }
            return pcm;
        }

        private static void Advance(int code, ref int predicted, ref int index)
        {
            int step = StepTable[index], delta = step >> 3;
            if ((code & 4) != 0) delta += step;
            if ((code & 2) != 0) delta += step >> 1;
            if ((code & 1) != 0) delta += step >> 2;
            predicted = Math.Max(-32768, Math.Min(32767, predicted + ((code & 8) != 0 ? -delta : delta)));
            index = Math.Max(0, Math.Min(88, index + IndexTable[code & 7]));
        }
    }
}

using System;
using Godot;

namespace MikeSurvival.Godot;

/// <summary>Procedural 16-bit mono PCM WAV synthesizer for thunderclaps and lightning timber cracks.</summary>
internal static class ProceduralAudioSynth
{
    private const int SampleRateHz = 22050;

    public static AudioStreamWav BuildThunderClip(bool closeCrack)
    {
        float durationSeconds = closeCrack ? 4.4f : 5.4f;
        ulong seed = closeCrack ? 0x7468756E64657231UL : 0x7468756E64657232UL;
        double lp1 = 0.0;
        double lp2 = 0.0;
        double lpSub = 0.0;

        return SynthesizeMono16BitWav(durationSeconds, seed, (t, white) =>
        {
            // Low-pass filtered rumble layers (Bass et al. 1995 thunder spectrum ~35-180 Hz peak).
            lp1 += 0.050 * (white - lp1);
            lp2 += 0.015 * (lp1 - lp2);
            lpSub += 0.0052 * (lp2 - lpSub);

            double echo = 0.68
                + 0.30 * Math.Sin(t * 2.7 + 0.4) * Math.Exp(-t * 0.38)
                + 0.24 * Math.Sin(t * 5.9 + 1.7) * Math.Exp(-t * 0.65)
                + 0.16 * Math.Sin(t * 1.45 - 0.6) * Math.Exp(-t * 0.28);

            double sig;
            if (closeCrack)
            {
                double crackEnv = Math.Exp(-t * 21.0) * (1.0 - Math.Exp(-t * 520.0));
                double ripEnv = Math.Exp(-Math.Pow((t - 0.16) / 0.11, 2.0)) * 0.55;
                double rollEnv = (1.0 - Math.Exp(-t * 16.0)) * Math.Exp(-t * 0.72);
                sig = white * (crackEnv * 1.15 + ripEnv * 0.35)
                    + (lp1 * 0.75 + lp2 * 1.60 + lpSub * 2.10) * rollEnv * echo;
            }
            else
            {
                double swellEnv = (1.0 - Math.Exp(-t * 2.2)) * Math.Exp(-t * 0.52);
                sig = (lp1 * 0.28 + lp2 * 1.45 + lpSub * 2.45) * swellEnv * echo;
            }

            return Math.Tanh(sig * 1.40) * 0.92;
        });
    }

    public static AudioStreamWav BuildTimberCrackClip()
    {
        double bp = 0.0;
        double lp = 0.0;

        return SynthesizeMono16BitWav(1.65f, 0x54494D4245523131UL, (t, white) =>
        {
            bp += 0.22 * (white - bp);
            lp += 0.025 * (white - lp);

            // Rapid splintering fiber snaps (0..0.45 s) followed by trunk fall thump (~1.05 s).
            double snap1 = Math.Exp(-t * 38.0);
            double snap2 = Math.Exp(-Math.Pow((t - 0.14) / 0.032, 2.0)) * 0.85;
            double snap3 = Math.Exp(-Math.Pow((t - 0.28) / 0.045, 2.0)) * 0.65;
            double fiber = (white * 0.55 + bp * 0.90) * (snap1 + snap2 + snap3);
            double thump = lp * 2.2 * Math.Exp(-Math.Pow((t - 1.05) / 0.16, 2.0));
            return Math.Tanh((fiber + thump) * 1.35) * 0.90;
        });
    }

    private static AudioStreamWav SynthesizeMono16BitWav(
        float durationSeconds,
        ulong seed,
        Func<double, double, double> sampleGenerator)
    {
        int sampleCount = (int)(SampleRateHz * durationSeconds);
        byte[] pcm = new byte[sampleCount * 2];
        ulong rng = seed;
        const double dt = 1.0 / SampleRateHz;

        for (int i = 0; i < sampleCount; i++)
        {
            rng += 0x9E3779B97F4A7C15UL;
            ulong z = rng;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            double white = ((z ^ (z >> 31)) >> 11) * (2.0 / (1UL << 53)) - 1.0;

            double sample = sampleGenerator(i * dt, white);
            short s16 = (short)Math.Clamp((int)(sample * 32767.0), -32767, 32767);
            pcm[i * 2] = (byte)(s16 & 0xFF);
            pcm[i * 2 + 1] = (byte)((s16 >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Data = pcm,
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = SampleRateHz,
            Stereo = false,
            LoopMode = AudioStreamWav.LoopModeEnum.Disabled,
        };
    }
}

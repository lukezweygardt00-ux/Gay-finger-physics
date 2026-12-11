using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using RealisticBrawl.Config;
using UnityEngine;
using UnityEngine.Audio;
using MelonLoader;
using Random = UnityEngine.Random;

namespace RealisticBrawl.Audio
{
    public enum Foley { BodyThud, FleshSlap, NoseCrunch, JawCrack, BoneSnap, GroundSlam, HeadConcrete, BulletImpact }

    /// <summary>
    /// Multi-layer procedural foley synthesiser. Every clip is a sum of filtered, enveloped layers
    /// (biquad bandpass / resonators, pitch-swept transients, tanh shaping) – never a raw sine or raw noise.
    /// 44.1 kHz mono 16-bit-quantised PCM, 5 variations per category, pooled 3D playback.
    /// </summary>
    public static class CombatFoleyEngine
    {
        const int SR = 44100;
        const int Variations = 5;
        const int PoolSize = 24;

        static readonly Dictionary<Foley, AudioClip[]> _bank = new();
        static AudioSource[] _pool;
        static int _next;
        static GameObject _root;
        static System.Random _rng;
        static AudioMixerGroup _mixer;       // borrowed from the game's own NPC voice source so we share its SFX bus

        /// Routes our pooled sources through the same mixer group the game's own SFX use (first one seen wins).
        public static void AdoptMixerGroup(AudioMixerGroup g)
        {
            if (g == null || _mixer != null) return;
            _mixer = g;
            if (_pool != null) foreach (var s in _pool) if (s != null) s.outputAudioMixerGroup = g;
        }

        // ---------------------------------------------------------------- DSP primitives
        struct Biquad
        {
            float b0, b1, b2, a1, a2, z1, z2;
            public static Biquad BandPass(float f, float q)
            {
                float w = 2f * Mathf.PI * f / SR, a = Mathf.Sin(w) / (2f * q), c = Mathf.Cos(w), n = 1f + a;
                return new Biquad { b0 = a / n, b1 = 0, b2 = -a / n, a1 = -2f * c / n, a2 = (1f - a) / n };
            }
            public static Biquad LowPass(float f, float q)
            {
                float w = 2f * Mathf.PI * f / SR, a = Mathf.Sin(w) / (2f * q), c = Mathf.Cos(w), n = 1f + a;
                return new Biquad { b0 = (1 - c) / 2f / n, b1 = (1 - c) / n, b2 = (1 - c) / 2f / n, a1 = -2f * c / n, a2 = (1f - a) / n };
            }
            public static Biquad HighPass(float f, float q)
            {
                float w = 2f * Mathf.PI * f / SR, a = Mathf.Sin(w) / (2f * q), c = Mathf.Cos(w), n = 1f + a;
                return new Biquad { b0 = (1 + c) / 2f / n, b1 = -(1 + c) / n, b2 = (1 + c) / 2f / n, a1 = -2f * c / n, a2 = (1f - a) / n };
            }
            public float Tick(float x)
            {
                float y = b0 * x + z1;
                z1 = b1 * x - a1 * y + z2;
                z2 = b2 * x - a2 * y;
                return y;
            }
        }

        static float Noise() => (float)(_rng.NextDouble() * 2.0 - 1.0);
        static float R(float a, float b) => a + (float)_rng.NextDouble() * (b - a);
        static int Ms(float ms) => Mathf.Max(1, (int)(ms * 0.001f * SR));

        /// Asymmetric attack/decay envelope (fast exponential attack, exponential decay).
        static float Env(int i, int start, float attackMs, float decayMs)
        {
            int t = i - start;
            if (t < 0) return 0f;
            float tm = t * 1000f / SR;
            if (tm < attackMs) return 1f - Mathf.Exp(-5f * tm / Mathf.Max(0.05f, attackMs));
            return Mathf.Exp(-(tm - attackMs) / Mathf.Max(0.1f, decayMs) * 4.6f);
        }

        static float SoftClipAsym(float x, float drive) =>
            x >= 0 ? (float)Math.Tanh(x * drive) : (float)Math.Tanh(x * drive * 0.72f) * 0.9f;

        /// Filtered noise burst added into buf.
        static void NoiseBurst(float[] buf, int start, float f, float q, float attack, float decay, float gain, bool lowpass = false)
        {
            var bq = lowpass ? Biquad.LowPass(f, q) : Biquad.BandPass(f, q);
            int len = Ms(attack + decay * 1.6f);
            for (int i = start; i < Math.Min(buf.Length, start + len); i++)
                buf[i] += bq.Tick(Noise()) * Env(i, start, attack, decay) * gain;
        }

        /// Pitch-swept transient body (sub thud) — sine core shaped by tanh plus a noise skin, not a bare sine.
        static void SweptThud(float[] buf, int start, float f0, float f1, float sweepMs, float decayMs, float gain, float drive)
        {
            double ph = 0;
            int len = Ms(decayMs * 1.8f);
            var lp = Biquad.LowPass(260f, 0.8f);
            for (int i = start; i < Math.Min(buf.Length, start + len); i++)
            {
                float tm = (i - start) * 1000f / SR;
                float k = Mathf.Clamp01(tm / sweepMs);
                float f = Mathf.Lerp(f0, f1, 1f - (1f - k) * (1f - k));
                ph += 2 * Math.PI * f / SR;
                float core = (float)Math.Sin(ph) + 0.35f * (float)Math.Sin(ph * 2.03) + lp.Tick(Noise()) * 0.6f;
                buf[i] += SoftClipAsym(core * Env(i, start, 0.6f, decayMs), drive) * gain;
            }
        }

        /// Resonant "ring" excited by an impulse (models hollow bone / concrete body).
        static void Resonance(float[] buf, int start, float f, float q, float decayMs, float gain)
        {
            var bq = Biquad.BandPass(f, q);
            int len = Ms(decayMs * 2f);
            for (int i = start; i < Math.Min(buf.Length, start + len); i++)
            {
                float exc = (i - start) < Ms(1.2f) ? Noise() * 3f : Noise() * 0.04f;
                buf[i] += bq.Tick(exc) * Env(i, start, 0.3f, decayMs) * gain;
            }
        }

        /// Click micro-impulse through a resonant bandpass (the core of every crack).
        static void Click(float[] buf, int start, float f, float q, float gain)
        {
            var bq = Biquad.BandPass(f, q);
            var hp = Biquad.HighPass(900f, 0.7f);
            int len = Ms(6f);
            for (int i = start; i < Math.Min(buf.Length, start + len); i++)
            {
                float t = i - start;
                float exc = t < 18 ? Noise() * (1f - t / 18f) * 4f : 0f;
                buf[i] += hp.Tick(bq.Tick(exc)) * Env(i, start, 0.05f, 2.2f) * gain;
            }
        }

        // ---------------------------------------------------------------- Recipes
        static float[] MakeBodyThud()
        {
            var b = new float[Ms(260)];
            SweptThud(b, 0, R(125, 140), R(38, 44), 26f, R(90, 130), 0.9f, 2.2f);
            NoiseBurst(b, 0, R(300, 360), 1.2f, 0.4f, 22f, 0.45f);
            NoiseBurst(b, Ms(1), R(800, 950), 1.6f, 0.2f, 9f, 0.25f);
            return b;
        }

        static float[] MakeFleshSlap()
        {
            var b = new float[Ms(180)];
            NoiseBurst(b, 0, 320f * R(0.9f, 1.1f), 1.4f, 0.3f, 28f, 0.55f);
            NoiseBurst(b, Ms(R(0.4f, 1.2f)), 880f * R(0.9f, 1.1f), 2.0f, 0.15f, 14f, 0.6f);
            NoiseBurst(b, Ms(R(0.8f, 2.0f)), 2000f * R(0.9f, 1.1f), 2.4f, 0.1f, 7f, 0.5f);
            SweptThud(b, 0, 110f, 50f, 20f, 60f, 0.4f, 1.6f);
            return b;
        }

        static float[] MakeNoseCrunch()
        {
            var b = new float[Ms(220)];
            int n = _rng.Next(4, 7), t = 0;
            for (int k = 0; k < n; k++)
            {
                Click(b, t, R(2200, 5500), R(5, 9), R(0.5f, 0.9f));
                t += Ms(R(2.5f, 7f));
            }
            // wet squelch tail: modulated low-mid noise
            var bq = Biquad.BandPass(R(600, 900), 1.1f);
            int s = t, len = Ms(35);
            for (int i = s; i < Math.Min(b.Length, s + len); i++)
            {
                float m = 0.6f + 0.4f * Mathf.Sin((i - s) * 0.0042f * R(0.9f, 1.1f));
                b[i] += bq.Tick(Noise()) * Env(i, s, 2f, 30f) * 0.5f * m;
            }
            SweptThud(b, 0, 150f, 60f, 18f, 45f, 0.35f, 1.8f);
            return b;
        }

        static float[] MakeJawCrack()
        {
            var b = new float[Ms(260)];
            SweptThud(b, 0, 130f, 42f, 26f, 80f, 0.55f, 2f);
            Click(b, Ms(1), 3000f * R(0.93f, 1.07f), 7f, 1.0f);          // hinge pop
            int g = Ms(13);                                                // 12ms delayed grind-snap
            for (int k = 0; k < 5; k++)
                Click(b, g + Ms(k * R(1.5f, 3.5f)), R(650, 1800), R(3, 6), R(0.4f, 0.7f));
            Resonance(b, g, R(420, 500), 9f, 50f, 0.35f);
            return b;
        }

        static float[] MakeBoneSnap()
        {
            var b = new float[Ms(320)];
            int n = _rng.Next(6, 11), t = 0;
            for (int k = 0; k < n; k++)
            {
                float g = k == 0 ? 1.0f : R(0.35f, 0.85f);
                Click(b, t, R(1600, 5200), R(6, 11), g);
                t += Ms(R(3, 18));
            }
            Resonance(b, 0, R(380, 520), 10f, R(70, 110), 0.55f);
            Resonance(b, Ms(4), R(900, 1200), 8f, 30f, 0.2f);
            SweptThud(b, 0, 120f, 45f, 26f, 70f, 0.35f, 1.8f);
            return b;
        }

        static float[] MakeGroundSlam()
        {
            var b = new float[Ms(520)];
            SweptThud(b, 0, R(95, 115), R(30, 38), 40f, R(220, 280), 1.0f, 2.8f);
            NoiseBurst(b, 0, R(250, 320), 0.9f, 0.5f, 60f, 0.55f);          // body mass
            NoiseBurst(b, Ms(0.5f), R(1600, 2400), 1.3f, 0.2f, 18f, 0.45f); // concrete slap
            NoiseBurst(b, Ms(1), 4500f, 1.0f, 0.1f, 9f, 0.25f);             // grit
            for (int k = 0; k < 6; k++)                                     // bone rattle
                Click(b, Ms(R(8, 70)), R(1500, 4200), 7f, R(0.2f, 0.45f));
            Resonance(b, Ms(2), R(160, 210), 6f, 140f, 0.3f);
            return b;
        }

        static float[] MakeHeadConcrete()
        {
            var b = new float[Ms(380)];
            SweptThud(b, 0, 160f, 48f, 22f, 140f, 0.9f, 2.6f);
            NoiseBurst(b, 0, R(1700, 2300), 1.6f, 0.1f, 14f, 0.6f);
            Resonance(b, 0, R(700, 850), 12f, 60f, 0.4f);   // skull knock
            Resonance(b, Ms(1), R(2600, 3100), 14f, 20f, 0.25f);
            NoiseBurst(b, Ms(4), 500f, 1.2f, 1f, 40f, 0.3f); // wet
            return b;
        }

        static float[] MakeBulletImpact()
        {
            var b = new float[Ms(200)];
            NoiseBurst(b, 0, R(3000, 4200), 1.0f, 0.05f, 6f, 0.8f);
            NoiseBurst(b, Ms(0.3f), R(900, 1300), 1.4f, 0.1f, 25f, 0.45f);
            Resonance(b, 0, R(1800, 2600), 18f, 40f, 0.2f);
            for (int k = 0; k < 4; k++) Click(b, Ms(R(3, 40)), R(2500, 6000), 6f, 0.2f); // debris
            return b;
        }

        // ---------------------------------------------------------------- Build / play
        /// True when every clip in the bank is still alive (Unity can destroy script-made clips on scene changes).
        public static bool BankHealthy()
        {
            if (_bank.Count == 0) return false;
            foreach (var kv in _bank) foreach (var c in kv.Value) if (c == null) return false;
            return true;
        }

        public static void Build()
        {
            _bank.Clear();
            _rng = new System.Random(0x5EED);
            var recipes = new Dictionary<Foley, Func<float[]>>
            {
                [Foley.BodyThud] = MakeBodyThud, [Foley.FleshSlap] = MakeFleshSlap, [Foley.NoseCrunch] = MakeNoseCrunch,
                [Foley.JawCrack] = MakeJawCrack, [Foley.BoneSnap] = MakeBoneSnap, [Foley.GroundSlam] = MakeGroundSlam,
                [Foley.HeadConcrete] = MakeHeadConcrete, [Foley.BulletImpact] = MakeBulletImpact,
            };
            foreach (var kv in recipes)
            {
                var clips = new AudioClip[Variations];
                for (int v = 0; v < Variations; v++)
                {
                    float[] raw = kv.Value();
                    Finalise(raw);
                    var clip = AudioClip.Create($"rb_{kv.Key}_{v}", raw.Length, 1, SR, false);
                    clip.SetData(new Il2CppStructArray<float>(raw), 0);
                    clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                    clips[v] = clip;
                }
                _bank[kv.Key] = clips;
            }
            MelonLogger.Msg($"[RB] Foley bank ready: {_bank.Count} categories x {Variations} variations.");
        }

        /// DC removal, normalise to -1 dBFS, 3ms fade-out, 16-bit quantise.
        static void Finalise(float[] b)
        {
            var hp = Biquad.HighPass(25f, 0.7f);
            float peak = 1e-6f;
            for (int i = 0; i < b.Length; i++) { b[i] = hp.Tick(b[i]); peak = Mathf.Max(peak, Mathf.Abs(b[i])); }
            float g = 0.89f / peak;
            int fade = Ms(3);
            for (int i = 0; i < b.Length; i++)
            {
                float f = i > b.Length - fade ? (b.Length - i) / (float)fade : 1f;
                b[i] = Mathf.Round(b[i] * g * f * 32767f) / 32767f;
            }
        }

        public static void PrewarmPool()
        {
            // rebuild anything that did not survive the level change
            if (!BankHealthy()) { try { Build(); } catch (System.Exception e) { MelonLogger.Error("[RB] Foley rebuild failed: " + e); } }
            if (_root != null && _pool != null && _pool[0] != null) return;
            _root = new GameObject("RB_FoleyPool");
            UnityEngine.Object.DontDestroyOnLoad(_root);
            _root.hideFlags = HideFlags.DontUnloadUnusedAsset;
            _pool = new AudioSource[PoolSize];
            for (int i = 0; i < PoolSize; i++)
            {
                var go = new GameObject("rb_src" + i);
                go.transform.SetParent(_root.transform);
                var s = go.AddComponent<AudioSource>();
                s.playOnAwake = false;
                s.loop = false;
                s.mute = false;
                s.bypassEffects = true;           // skip reverb zones / filters that can swallow short transients on Quest
                s.bypassListenerEffects = true;
                s.bypassReverbZones = true;
                s.priority = 32;                   // high priority so the Quest voice limit never culls a punch
                s.spatialBlend = 0.65f;
                s.rolloffMode = AudioRolloffMode.Logarithmic;
                s.minDistance = 3.0f;
                s.maxDistance = 25.0f;
                s.volume = 1.0f;
                s.dopplerLevel = 0f;
                if (_mixer != null) s.outputAudioMixerGroup = _mixer;
                _pool[i] = s;
            }
        }

        public static void Play(Foley type, Vector3 pos, float volume = 1f)
        {
            if (_pool == null || !_bank.TryGetValue(type, out var clips)) return;
            var s = _pool[_next];
            _next = (_next + 1) % _pool.Length;
            if (s == null) return;
            var clip = clips[Random.Range(0, clips.Length)];
            if (clip == null) return;
            s.Stop();
            s.transform.position = pos;
            s.pitch = Random.Range(0.93f, 1.07f);
            s.volume = 1.0f;
            // PlayOneShot scales by its own volume arg: boost 1.0 -> up to 1.5 so impacts cut through game audio
            s.PlayOneShot(clip, Mathf.Clamp(volume * ModConfig.AudioVolume * 1.35f, 0f, 1.5f));
        }
    }
}

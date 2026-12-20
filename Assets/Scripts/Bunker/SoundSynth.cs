using UnityEngine;

namespace Bunker
{
    /// Bunker sounds made from code when the match starts (no sound files needed): the blast door alarm,
    /// the key chime, a ceiling coming down, a hatch giving way, gas hissing, splashes, heavy breathing,
    /// water dripping and the low hum of old machinery.
    public static class SoundSynth
    {
        const int Rate = 22050;
        static System.Random rng = new System.Random(7);

        static float Noise() => (float)(rng.NextDouble() * 2 - 1);

        static AudioClip Make(string name, float seconds, System.Func<float, float> f)
        {
            int n = Mathf.CeilToInt(seconds * Rate);
            var data = new float[n];
            for (int i = 0; i < n; i++) data[i] = Mathf.Clamp(f(i / (float)Rate), -1f, 1f);
            var clip = AudioClip.Create(name, n, 1, Rate, false);
            clip.SetData(data, 0);
            return clip;
        }

        static AudioClip alarm, chime, collapse, hatch, hiss, splash, breath, drip, hum, alert, door;

        public static AudioClip Alarm => alarm ??= Make("alarm", 1.2f, t =>
        {
            float f = 520f + 260f * Mathf.Abs(Mathf.Sin(t * Mathf.PI * 1.6f));
            return Mathf.Sign(Mathf.Sin(t * f * Mathf.PI * 2)) * 0.25f * Mathf.Clamp01((1.2f - t) * 8f);
        });

        public static AudioClip Chime => chime ??= Make("chime", 1.4f, t =>
            (Mathf.Sin(t * 880f * Mathf.PI * 2) * Mathf.Exp(-t * 3f) + Mathf.Sin(t * 1320f * Mathf.PI * 2) * Mathf.Exp(-Mathf.Max(0, t - 0.15f) * 3f) * (t > 0.15f ? 1 : 0)) * 0.4f);

        public static AudioClip Alert => alert ??= Make("alert", 1.6f, t =>
        {
            float beep = (t % 0.4f) < 0.22f ? 1f : 0f;
            return Mathf.Sin(t * 990f * Mathf.PI * 2) * beep * 0.35f;
        });

        public static AudioClip Collapse => collapse ??= Make("collapse", 2.5f, t =>
        {
            float env = Mathf.Exp(-t * 1.6f);
            float rumble = Mathf.Sin(t * 45f * Mathf.PI * 2 + Noise() * 0.6f) * 0.6f;
            float crack = (t < 0.15f ? Noise() : 0f) + (Random(t * 23f) > 0.985f ? Noise() * 0.8f : 0f);
            return (rumble + Noise() * 0.5f + crack) * env * 0.7f;
        });

        public static AudioClip Hatch => hatch ??= Make("hatch", 1.0f, t =>
            (Mathf.Sin(t * 180f * Mathf.PI * 2) * Mathf.Exp(-t * 6f) + Noise() * Mathf.Exp(-t * 14f) * 0.6f) * 0.7f);

        public static AudioClip Hiss => hiss ??= Make("hiss", 3f, t => Noise() * 0.18f * (0.8f + 0.2f * Mathf.Sin(t * 3f)));

        public static AudioClip Splash => splash ??= Make("splash", 0.5f, t => Noise() * Mathf.Exp(-t * 9f) * 0.5f * (1f + 0.5f * Mathf.Sin(t * 300f)));

        public static AudioClip Breath => breath ??= Make("breath", 2.2f, t =>
        {
            float phase = t % 1.1f;
            float env = phase < 0.45f ? Mathf.Sin(phase / 0.45f * Mathf.PI) : phase > 0.55f && phase < 1.05f ? Mathf.Sin((phase - 0.55f) / 0.5f * Mathf.PI) * 0.8f : 0f;
            return Noise() * env * 0.22f;
        });

        public static AudioClip Drip => drip ??= Make("drip", 0.35f, t => Mathf.Sin(t * (1800f - t * 3000f) * Mathf.PI * 2) * Mathf.Exp(-t * 18f) * 0.4f);

        public static AudioClip Hum => hum ??= Make("hum", 4f, t =>
            (Mathf.Sin(t * 50f * Mathf.PI * 2) * 0.5f + Mathf.Sin(t * 100f * Mathf.PI * 2) * 0.25f + Noise() * 0.05f) * 0.25f);

        public static AudioClip DoorGrind => door ??= Make("door", 3.2f, t =>
            (Mathf.Sin(t * 70f * Mathf.PI * 2 + Mathf.Sin(t * 9f) * 3f) * 0.5f + Noise() * 0.3f) * Mathf.Clamp01(t * 4f) * Mathf.Clamp01((3.2f - t) * 3f) * 0.6f);

        static float Random(float x) => Mathf.Repeat(Mathf.Sin(x * 12.9898f) * 43758.5453f, 1f);
    }
}

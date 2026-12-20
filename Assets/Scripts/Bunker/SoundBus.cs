using UnityEngine;

namespace Bunker
{
    public enum SoundKind : byte { Step, Gunshot, Reload, Grenade, Explosion, Trap, Door, Voice, Splash, KeyAlarm }

    public struct SoundEvent
    {
        public Vector3 pos;
        public float radius;          // how far a sharp ear hears it (metres, same level; through floors it carries less)
        public float time;
        public SoundKind kind;
        public Soldier source;
        public int id;
    }

    /// Everything that makes a noise in the bunker posts it here; bots listen with their own ears
    /// (hearing differs per bot) and remember what they heard. Players hear the real sounds.
    public static class SoundBus
    {
        const int Max = 96;
        static readonly SoundEvent[] ring = new SoundEvent[Max];
        static int next, counter;

        public static int Latest => counter;

        public static void Emit(Vector3 pos, float radius, SoundKind kind, Soldier source)
        {
            counter++;
            ring[next] = new SoundEvent { pos = pos, radius = radius, time = Time.time, kind = kind, source = source, id = counter };
            next = (next + 1) % Max;
        }

        /// Calls back with every sound made after `since` (an id from Latest); returns the newest id.
        public static int Since(int since, System.Action<SoundEvent> each)
        {
            int newest = since;
            for (int i = 0; i < Max; i++)
            {
                var e = ring[i];
                if (e.id > since && Time.time - e.time < 2f)
                {
                    each(e);
                    if (e.id > newest) newest = e.id;
                }
            }
            return newest;
        }

        public static void Clear()
        {
            for (int i = 0; i < Max; i++) ring[i] = default;
        }
    }
}

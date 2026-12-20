using System;
using System.Collections.Generic;

namespace Bunker
{
    /// Who a bot is. Every bot gets its own mix of traits (0..1), drawn from a different archetype with its own
    /// random twist, plus a skill tier and a few quirks, so no two bots in a match think or act alike.
    /// Nothing here needs a network: it's all numbers the bot's brain weighs every half second.
    [Serializable]
    public sealed class Personality
    {
        public string archetype;      // the starting template, e.g. "Hunter"
        public string motto;          // one line in its own voice, shown when you inspect it
        public int tier;              // 0 careless, 1 steady, 2 sharp

        public float aggression;      // pushes fights, chases
        public float caution;         // avoids danger, takes cover, backs off hurt
        public float patience;        // waits in ambush, sticks with a plan
        public float greed;           // wants the key and the escape
        public float loyalty;         // stays with the squad, follows the leader, protects the key carrier
        public float risk;            // takes unknown routes and gambles
        public float curiosity;       // explores, investigates noises
        public float memory;          // how much of the 10-second map it keeps, and how long
        public float hearing;         // how far it hears
        public float aim;             // steadiness of aim
        public float reaction;        // how fast it notices and responds
        public float discipline;      // torch off when hiding, short bursts, quiet steps
        public float vengeance;       // goes after whoever hurt it or its squad
        public float cunning;         // grenades round corners, traps on purpose, ambushes at the door
        public float nerve;           // keeps calm when hurt, outnumbered or the water rises
        public float chatter;         // calls out what it sees to its squad
        public int handed;            // -1 tends to turn left at junctions, +1 right
        public float burst;           // preferred burst length (seconds)

        static readonly (string name, string motto, float[] t)[] Archetypes =
        {
            // aggression caution patience greed loyalty risk curiosity memory hearing discipline vengeance cunning nerve chatter
            ("Hunter",    "Find them before they find us.",               new[] { .85f, .30f, .30f, .40f, .50f, .60f, .60f, .55f, .60f, .35f, .70f, .50f, .80f, .50f }),
            ("Ghost",     "Nobody sees me. Nobody hears me. I get out.",  new[] { .20f, .70f, .50f, .85f, .35f, .45f, .40f, .70f, .75f, .95f, .20f, .70f, .60f, .20f }),
            ("Sentinel",  "Let them come to me.",                         new[] { .50f, .60f, .95f, .35f, .60f, .20f, .15f, .60f, .80f, .85f, .40f, .60f, .75f, .40f }),
            ("Gambler",   "Fortune favours the fast.",                    new[] { .60f, .15f, .10f, .95f, .30f, .95f, .55f, .40f, .40f, .20f, .40f, .40f, .70f, .50f }),
            ("Shadow",    "Wherever the squad goes, I go.",               new[] { .45f, .50f, .55f, .30f, .95f, .30f, .30f, .50f, .60f, .55f, .60f, .40f, .65f, .70f }),
            ("Scout",     "I want to see every room.",                    new[] { .35f, .45f, .25f, .50f, .45f, .55f, .95f, .85f, .85f, .55f, .30f, .50f, .55f, .90f }),
            ("Survivor",  "Stay alive. That's the job.",                  new[] { .15f, .95f, .60f, .45f, .55f, .10f, .30f, .60f, .70f, .70f, .20f, .50f, .25f, .40f }),
            ("Berserker", "Louder. Closer. Now.",                         new[] { 1.0f, .05f, .05f, .40f, .30f, .85f, .50f, .30f, .40f, .05f, .95f, .20f, .95f, .60f }),
            ("Tactician", "Every corridor is a choice. Make them pay.",   new[] { .55f, .55f, .70f, .55f, .60f, .35f, .45f, .90f, .70f, .75f, .45f, .95f, .80f, .75f }),
            ("Rookie",    "Okay. Okay. I can do this.",                   new[] { .45f, .55f, .35f, .50f, .70f, .50f, .55f, .30f, .45f, .30f, .50f, .25f, .30f, .80f }),
            ("Avenger",   "Nobody touches my squad.",                     new[] { .70f, .35f, .40f, .30f, .85f, .55f, .35f, .55f, .60f, .45f, 1.0f, .45f, .70f, .60f }),
        };

        public static int ArchetypeCount => Archetypes.Length;

        /// A bot from archetype `index`, with every trait nudged at random and its skill tier applied.
        public static Personality Make(int index, int tier, Random r)
        {
            var a = Archetypes[index % Archetypes.Length];
            float J(float v, float spread = 0.15f) => Clamp01(v + (float)(r.NextDouble() * 2 - 1) * spread);
            var p = new Personality
            {
                archetype = a.name,
                motto = a.motto,
                tier = tier,
                aggression = J(a.t[0]),
                caution = J(a.t[1]),
                patience = J(a.t[2]),
                greed = J(a.t[3]),
                loyalty = J(a.t[4]),
                risk = J(a.t[5]),
                curiosity = J(a.t[6]),
                memory = J(a.t[7]),
                hearing = J(a.t[8]),
                discipline = J(a.t[9]),
                vengeance = J(a.t[10]),
                cunning = J(a.t[11]),
                nerve = J(a.t[12]),
                chatter = J(a.t[13]),
                handed = r.NextDouble() < 0.5 ? -1 : 1,
            };
            // skill tier: careless bots aim and react badly and forget the map; sharp bots are the opposite
            float skill = tier == 0 ? 0.2f : tier == 1 ? 0.5f : 0.82f;
            p.aim = J(skill, 0.12f);
            p.reaction = J(skill, 0.15f);
            p.memory = Clamp01(p.memory * (0.6f + skill * 0.6f));
            p.hearing = Clamp01(p.hearing * (0.75f + skill * 0.4f));
            p.burst = 0.18f + (1f - p.discipline) * 0.5f + p.aggression * 0.2f;
            return p;
        }

        /// Picks a different archetype for each bot (shuffled), repeating only when there are more bots than archetypes.
        public static List<int> Deal(int count, Random r)
        {
            var pool = new List<int>();
            while (pool.Count < count)
            {
                var deck = new List<int>();
                for (int i = 0; i < Archetypes.Length; i++) deck.Add(i);
                for (int i = deck.Count - 1; i > 0; i--) { int j = r.Next(i + 1); (deck[i], deck[j]) = (deck[j], deck[i]); }
                pool.AddRange(deck);
            }
            pool.RemoveRange(count, pool.Count - count);
            return pool;
        }

        static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;

        public string TierName => tier == 0 ? "careless" : tier == 1 ? "steady" : "sharp";

        /// The two or three traits that stand out most, in words.
        public string Summary()
        {
            var list = new List<(float v, string word)>
            {
                (aggression, "aggressive"), (caution, "careful"), (patience, "patient"), (greed, "wants the key"),
                (loyalty, "loyal"), (risk, "risk-taker"), (curiosity, "curious"), (memory, "good memory"),
                (hearing, "sharp ears"), (discipline, "disciplined"), (vengeance, "holds grudges"), (cunning, "cunning"),
                (nerve, "steady nerves"), (chatter, "talkative"),
            };
            list.Sort((x, y) => y.v.CompareTo(x.v));
            return $"{list[0].word}, {list[1].word}, {list[2].word}";
        }
    }
}

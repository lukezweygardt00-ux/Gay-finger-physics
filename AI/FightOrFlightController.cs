using RealisticBrawl.Config;
using RealisticBrawl.Core;
using RealisticBrawl.Effects;
using RealisticBrawl.Physics;
using UnityEngine;

namespace RealisticBrawl.AI
{
    /// <summary>
    /// Persistent 75/25 (tunable) flight-or-fight roll per NPC on the first provocation: any punch, grab, bone break,
    /// head-slam, fall, or ANY damage the NPC's health component reports (see CombatPatches). Fleeing NPCs are forced
    /// to stay in the Roam state (the game's AI keeps flipping hurt NPCs back to Agroed), their destination is
    /// re-driven on the NavMeshAgent, and every speed source is clamped to a panicked jog.
    /// </summary>
    public static class FightOrFlightController
    {
        const float WitnessRadius = 9f;
        const float JogMin = 2.4f, JogMax = 3.0f, LimpSpeed = 1.1f;

        public static void Init() => FightOrFlightProxy.ProvokeHandler = Provoke;

        public static void Provoke(NpcState s)
        {
            if (s == null || s.Dead || !s.Valid) return;
            if (s.Stance == Stance.Undecided)
            {
                s.Stance = Random.value < Mathf.Clamp01(ModConfig.FleeChance) ? Stance.Flee : Stance.Fight;
                Apply(s);
                SpreadPanic(s);
                return;
            }
            // morale break: badly hurt fighters may switch to flight
            if (s.Stance == Stance.Fight && (s.Broken != Zone.None || s.Toughness < s.MaxToughness * 0.3f) && Random.value < 0.35f)
            {
                s.Stance = Stance.Flee;
                Apply(s);
            }
        }

        static void SpreadPanic(NpcState origin)
        {
            Vector3 p = origin.Com;
            foreach (var o in NpcRegistry.All)
            {
                if (o == origin || o.Dead || o.Stance != Stance.Undecided || !o.Valid) continue;
                if ((o.Com - p).sqrMagnitude > WitnessRadius * WitnessRadius) continue;
                o.Stance = Random.value < Mathf.Clamp01(ModConfig.FleeChance) ? Stance.Flee : Stance.Fight;
                Apply(o);
            }
        }

        static void Apply(NpcState s)
        {
            if (s.Stance == Stance.Fight) GameApi.SetAggro(s.Nav);
            else { s.NextFleeRepath = 0f; s.FleeSpeed = Random.Range(JogMin, JogMax); }
        }

        public static float CurrentFleeSpeed(NpcState s)
        {
            if (s.Has(Zone.LLeg) || s.Has(Zone.RLeg)) return LimpSpeed;
            return Mathf.Clamp(s.FleeSpeed <= 0f ? JogMin : s.FleeSpeed, JogMin, JogMax);
        }

        /// Every frame (cheap): keep the NPC in flee mode and its speed clamped; repath every 1.5 s.
        public static void Tick(NpcState s, float dt)
        {
            if (s.Dead || s.KoT > 0f || s.Stance != Stance.Flee) return;
            if (!GameApi.TryPlayerHead(out Vector3 player)) return;
            Vector3 me = s.Com;
            Vector3 away = me - player; away.y = 0;
            if (away.sqrMagnitude < 1e-3f) away = Random.insideUnitSphere;
            away.y = 0; away.Normalize();

            float speed = CurrentFleeSpeed(s);
            bool repath = Time.time >= s.NextFleeRepath;
            Vector3 dest = s.FleeDest;
            if (repath)
            {
                s.NextFleeRepath = Time.time + 1.5f;
                // most open direction within +-60 deg of "away"
                Vector3 best = away; float bestD = 0f;
                for (int k = -2; k <= 2; k++)
                {
                    Vector3 d = Quaternion.Euler(0, k * 30f, 0) * away;
                    float dist = UnityEngine.Physics.Raycast(me + Vector3.up * 0.5f, d, out var h, 15f, ~0, QueryTriggerInteraction.Ignore) ? h.distance : 15f;
                    if (dist > bestD) { bestD = dist; best = d; }
                }
                dest = me + best * Mathf.Max(4f, bestD - 1f);
                s.FleeDest = dest;
                if (Random.value < 0.35f) EuphoriaRagdollController.Clutch(s, Part.Head, 0.8f);
            }
            // runs every frame: re-asserts Roam + clamps NavMeshAgent / nav speeds so the AI can never sprint away
            GameApi.DriveFlee(s.Nav, speed, dest, repath);

            // broken leg: desperate limp/crawl
            if (s.Has(Zone.LLeg) || s.Has(Zone.RLeg))
            {
                var chest = s.Rb(Part.Chest);
                if (chest) chest.AddForce(away * 6f * ModConfig.EuphoriaIntensity, ForceMode.Acceleration);
                var hand = s.Rb(s.Has(Zone.LArm) ? Part.RHand : Part.LHand);
                if (hand && chest) EuphoriaRagdollController.Reach(hand, chest.position + away * 0.6f + Vector3.down * 0.4f, 25f, 4f, 20f);
            }
        }
    }
}

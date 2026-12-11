using System.Collections.Generic;
using RealisticBrawl.Audio;
using RealisticBrawl.Config;
using RealisticBrawl.Core;
using RealisticBrawl.Effects;
using RealisticBrawl.Physics;
using UnityEngine;

namespace RealisticBrawl.Combat
{
    /// <summary>
    /// Jaw (hangs open), nose, ribs, collarbone, arms/elbows/wrists, legs/knees. Every break plays its
    /// dedicated crack foley at the break point. Breaks come from strikes, head-slams, falls and grab-twists.
    /// </summary>
    public static class BoneBreakSystem
    {
        struct Chain { public Part Parent, Child; public Zone Zone; }
        static readonly Chain[] Chains =
        {
            new Chain { Parent = Part.LUpperArm, Child = Part.LForearm, Zone = Zone.LArm },   // elbow
            new Chain { Parent = Part.LForearm,  Child = Part.LHand,    Zone = Zone.LArm },   // wrist
            new Chain { Parent = Part.RUpperArm, Child = Part.RForearm, Zone = Zone.RArm },
            new Chain { Parent = Part.RForearm,  Child = Part.RHand,    Zone = Zone.RArm },
            new Chain { Parent = Part.LThigh,    Child = Part.LCalf,    Zone = Zone.LLeg },   // knee
            new Chain { Parent = Part.LCalf,     Child = Part.LFoot,    Zone = Zone.LLeg },   // ankle
            new Chain { Parent = Part.RThigh,    Child = Part.RCalf,    Zone = Zone.RLeg },
            new Chain { Parent = Part.RCalf,     Child = Part.RFoot,    Zone = Zone.RLeg },
            new Chain { Parent = Part.Chest,     Child = Part.Head,     Zone = Zone.Jaw },    // wrenching the head
        };

        class TwistState { public Quaternion[] Rest; public float[] Over; }
        static readonly Dictionary<int, TwistState> _twist = new();

        public static void SetupNpc(NpcState s)
        {
            var ts = new TwistState { Rest = new Quaternion[Chains.Length], Over = new float[Chains.Length] };
            for (int c = 0; c < Chains.Length; c++)
            {
                var a = s.Rb(Chains[c].Parent); var b = s.Rb(Chains[c].Child);
                ts.Rest[c] = a && b ? Quaternion.Inverse(a.rotation) * b.rotation : Quaternion.identity;
            }
            _twist[s.Id] = ts;
            CaptureRest(s);
        }

        public static void Forget(NpcState s) => _twist.Remove(s.Id);

        /// Performs a break. Always plays the matching crack immediately.
        public static bool Break(NpcState s, Zone z, Vector3 at, bool fromPlayerGrip = false)
        {
            if (!ModConfig.BoneBreakingEnabled || s.Has(z) || s.Dead) return false;
            s.Broken |= z;
            var head = s.Rb(Part.Head);
            if (z != Zone.Neck) GameApi.PainScream(s);       // Ford's own hurt/pain voice, immediately
            switch (z)
            {
                case Zone.Neck:
                    CombatFoleyEngine.Play(Foley.BoneSnap, at, 1f);
                    CombatFoleyEngine.Play(Foley.NoseCrunch, at, 0.7f);
                    MakeLimp(s, Zone.Neck);
                    s.NeckBroken = true;
                    s.Dead = true;
                    GameApi.Kill(s.Brain, s.Puppet);          // instant lethal ragdoll
                    if (fromPlayerGrip) { GameApi.Haptic(true, 1f, 0.22f); GameApi.Haptic(false, 1f, 0.22f); }
                    return true;
                case Zone.Nose:
                    CombatFoleyEngine.Play(Foley.NoseCrunch, at, 1f);
                    s.NoseBleedUntil = Time.time + 120f;
                    if (head) PunchBloodAndFists.Mist(at, head.transform.forward, 18);
                    EuphoriaRagdollController.Clutch(s, Part.Head, 2.2f);
                    break;
                case Zone.Jaw:
                    CombatFoleyEngine.Play(Foley.JawCrack, at, 1f);
                    s.JawDroolUntil = Time.time + 180f;
                    if (head) PunchBloodAndFists.Mist(at, -head.transform.up + head.transform.forward, 10);
                    EuphoriaRagdollController.Clutch(s, Part.Head, 3f);
                    break;
                case Zone.Ribs:
                case Zone.Collarbone:
                    CombatFoleyEngine.Play(Foley.BoneSnap, at, 1f);
                    CombatFoleyEngine.Play(Foley.BodyThud, at, 0.6f);
                    EuphoriaRagdollController.Clutch(s, Part.Chest, 3f);
                    break;
                case Zone.LArm: case Zone.RArm:
                    MakeLimp(s, z);
                    CombatFoleyEngine.Play(Foley.BoneSnap, at, 1f);
                    EuphoriaRagdollController.Clutch(s, z == Zone.LArm ? Part.LForearm : Part.RForearm, 3.5f);
                    break;
                case Zone.LLeg: case Zone.RLeg:
                    MakeLimp(s, z);
                    CombatFoleyEngine.Play(Foley.BoneSnap, at, 1f);
                    CombatFoleyEngine.Play(Foley.BodyThud, at, 0.5f);
                    EuphoriaRagdollController.Clutch(s, z == Zone.LLeg ? Part.LCalf : Part.RCalf, 3f);
                    s.StaggerT = Mathf.Max(s.StaggerT, 1.2f);   // collapses to a knee
                    break;
            }
            if (fromPlayerGrip) { GameApi.Haptic(true, 0.9f, 0.18f); GameApi.Haptic(false, 0.9f, 0.18f); }
            ToughnessMeterSystem.ApplyUnits(s, 1.5f);
            FightOrFlightProxy.Provoke(s);
            return true;
        }

        /// Strike-based break rolls. dir = strike direction (hand velocity), units = punch units.
        public static void OnStrike(NpcState s, Part part, Vector3 at, Vector3 dir, float units)
        {
            if (!ModConfig.BoneBreakingEnabled) return;
            float diff = Mathf.Max(0.2f, ModConfig.BoneBreakDifficulty);
            float roll = Random.value * diff;
            switch (part)
            {
                case Part.Head:
                {
                    var head = s.Rb(Part.Head);
                    if (head == null) return;
                    Vector3 f = head.transform.forward, up = head.transform.up;
                    float straight = Vector3.Dot(-dir.normalized, f);           // hit along the face axis
                    float upper = Vector3.Dot(dir.normalized, up);              // uppercut component
                    float hook = Mathf.Abs(Vector3.Dot(dir.normalized, head.transform.right));
                    if (straight > 0.6f && units > 0.8f && roll < 0.12f + units * 0.12f) Break(s, Zone.Nose, at);
                    else if ((hook > 0.55f || upper > 0.5f) && units > 1.0f && roll < 0.06f + units * 0.1f) Break(s, Zone.Jaw, at);
                    if (straight > 0.4f && units > 0.6f && !s.Has(Zone.Nose)) s.NoseBleedUntil = Mathf.Max(s.NoseBleedUntil, Time.time + 20f);
                    break;
                }
                case Part.Chest:
                    if (units > 1.1f && roll < 0.05f + units * 0.08f) Break(s, Random.value < 0.75f ? Zone.Ribs : Zone.Collarbone, at);
                    break;
                case Part.LForearm: case Part.LUpperArm: case Part.LHand:
                    if (units > 1.4f && roll < 0.04f + units * 0.05f) Break(s, Zone.LArm, at); break;
                case Part.RForearm: case Part.RUpperArm: case Part.RHand:
                    if (units > 1.4f && roll < 0.04f + units * 0.05f) Break(s, Zone.RArm, at); break;
                case Part.LCalf: case Part.LThigh: case Part.LFoot:
                    if (units > 1.5f && roll < 0.04f + units * 0.05f) Break(s, Zone.LLeg, at); break;
                case Part.RCalf: case Part.RThigh: case Part.RFoot:
                    if (units > 1.5f && roll < 0.04f + units * 0.05f) Break(s, Zone.RLeg, at); break;
            }
        }

        /// Permanently drops the weights of every muscle in the zone to 0.05 (0 for the neck) and opens its joints.
        /// The Euphoria controller re-applies these floors every FixedUpdate so nothing re-stiffens them.
        static void MakeLimp(NpcState s, Zone z)
        {
            for (int i = 0; i < s.Parts.Length; i++)
            {
                Part p = s.Parts[i];
                bool hit = z switch
                {
                    Zone.LArm => EuphoriaRagdollController.IsLArm(p),
                    Zone.RArm => EuphoriaRagdollController.IsRArm(p),
                    Zone.LLeg => EuphoriaRagdollController.IsLLeg(p),
                    Zone.RLeg => EuphoriaRagdollController.IsRLeg(p),
                    Zone.Neck => true,
                    _ => false,
                };
                if (!hit || s.Muscles[i] == null) continue;
                s.Limp[i] = true;
                GameApi.SetMuscleWeight(s.Muscles[i], z == Zone.Neck ? 0f : 0.05f);
                GameApi.LoosenJoint(s.Rbs[i]);
            }
        }

        // ------------------------------------------------------------------ grab wrenching
        const float HoldTime = 0.2f;          // sustained over-threshold stress before the bone gives
        const float TwistRadPerSec = 2.2f;    // limb spinning relative to its parent
        const float PullForcePerKg = 38f;     // grab-joint load per kg of the held segment
        const float TwistDegreesToBreak = 70f;// accumulated twist while held (decays when released)

        enum Kind { None, Arm, Leg, Neck }
        static Kind KindOf(Part p, out Zone zone, out Part parent)
        {
            zone = Zone.None; parent = Part.Other;
            switch (p)
            {
                case Part.LUpperArm: zone = Zone.LArm; parent = Part.Chest; return Kind.Arm;
                case Part.LForearm: case Part.LHand: zone = Zone.LArm; parent = Part.LUpperArm; return Kind.Arm;
                case Part.RUpperArm: zone = Zone.RArm; parent = Part.Chest; return Kind.Arm;
                case Part.RForearm: case Part.RHand: zone = Zone.RArm; parent = Part.RUpperArm; return Kind.Arm;
                case Part.LThigh: zone = Zone.LLeg; parent = Part.Pelvis; return Kind.Leg;
                case Part.LCalf: case Part.LFoot: zone = Zone.LLeg; parent = Part.LThigh; return Kind.Leg;
                case Part.RThigh: zone = Zone.RLeg; parent = Part.Pelvis; return Kind.Leg;
                case Part.RCalf: case Part.RFoot: zone = Zone.RLeg; parent = Part.RThigh; return Kind.Leg;
                case Part.Head: zone = Zone.Neck; parent = Part.Chest; return Kind.Neck;
            }
            return Kind.None;
        }

        /// Called every FixedUpdate with the polled grab state of both physics hands. For each hand holding one of
        /// this NPC's limbs / head, measures twist (limb spin vs. its parent), bend (angle vs. rest) and pull
        /// (grab-joint load). Stress held ~0.2 s, or enough accumulated twist, snaps the arm / leg / neck.
        public static void FixedTickGrip(NpcState s, GameApi.HeldInfo left, GameApi.HeldInfo right, float dt)
        {
            if (!ModConfig.BoneBreakingEnabled || s.Dead) return;
            float diff = Mathf.Clamp(ModConfig.BoneBreakDifficulty, 0.3f, 2.5f);
            for (int h = 0; h < 2; h++)
            {
                var held = h == 0 ? left : right;
                if (!held.Any || held.S != s) { s.WrenchOver[h] = 0f; s.WrenchTwist[h] = Mathf.Max(0f, s.WrenchTwist[h] - dt * 120f); s.WrenchIdx[h] = -1; continue; }

                int idx = held.Idx;
                if (s.WrenchIdx[h] != idx) { s.WrenchIdx[h] = idx; s.WrenchOver[h] = 0f; s.WrenchTwist[h] = 0f; }
                var kind = KindOf(s.Parts[idx], out Zone zone, out Part parentPart);
                if (kind == Kind.None || s.Has(zone)) continue;

                var rb = s.Rbs[idx];
                var par = s.Rb(parentPart);
                if (rb == null || par == null) continue;

                bool otherHandOnSameLimb = (h == 0 ? right : left) is var o && o.Any && o.S == s && KindOf(s.Parts[o.Idx], out Zone oz, out _) == kind && oz == zone;

                // twist: how fast the held segment spins relative to its parent
                Vector3 relAng = rb.angularVelocity - par.angularVelocity;
                float twistRate = relAng.magnitude;
                // bend: deviation from the rest pose between parent and child
                Quaternion rel = Quaternion.Inverse(par.rotation) * rb.rotation;
                float bend = Quaternion.Angle(RestRel(s, idx, par), rel);
                // pull: load the grab joint is carrying per kg
                float pull = 0f;
                try
                {
                    var hand = h == 0 ? GameApi.PhysLeft : GameApi.PhysRight;
                    var j = hand != null ? hand.joint : null;
                    if (j != null && j.connectedBody == rb) pull = j.currentForce.magnitude / Mathf.Max(1f, rb.mass);
                }
                catch { }

                float needTwist = TwistRadPerSec * diff * (kind == Kind.Neck ? 0.8f : 1f) * (otherHandOnSameLimb ? 0.75f : 1f);
                float needBend = (kind == Kind.Neck ? 50f : 42f) * diff * (otherHandOnSameLimb ? 0.8f : 1f);
                float needPull = PullForcePerKg * diff;

                bool stressed = twistRate > needTwist || bend > needBend || pull > needPull;
                s.WrenchOver[h] = stressed ? s.WrenchOver[h] + dt : Mathf.Max(0f, s.WrenchOver[h] - dt * 2f);
                s.WrenchTwist[h] = twistRate > needTwist * 0.5f ? s.WrenchTwist[h] + twistRate * Mathf.Rad2Deg * dt : Mathf.Max(0f, s.WrenchTwist[h] - dt * 60f);

                bool snap = s.WrenchOver[h] >= HoldTime || s.WrenchTwist[h] >= TwistDegreesToBreak * diff;
                if (!snap) continue;

                s.WrenchOver[h] = 0f; s.WrenchTwist[h] = 0f;
                Vector3 at = (rb.position + par.position) * 0.5f;
                if (kind == Kind.Neck) at = rb.position - rb.transform.up * 0.08f;
                Break(s, zone, at, true);
                if (kind != Kind.Neck) PunchBloodAndFists.Mist(at, Vector3.up, 4);
                return;
            }
        }

        // rest relative rotation per muscle, captured at registration
        static Quaternion RestRel(NpcState s, int idx, Rigidbody par)
        {
            if (_rest.TryGetValue(s.Id, out var arr) && idx < arr.Length) return arr[idx];
            return Quaternion.identity;
        }
        static readonly Dictionary<int, Quaternion[]> _rest = new();

        static void CaptureRest(NpcState s)
        {
            var arr = new Quaternion[s.Rbs.Length];
            for (int i = 0; i < arr.Length; i++)
            {
                arr[i] = Quaternion.identity;
                if (s.Rbs[i] == null) continue;
                var k = KindOf(s.Parts[i], out _, out Part pp);
                var par = s.Rb(pp);
                if (k != Kind.None && par != null) arr[i] = Quaternion.Inverse(par.rotation) * s.Rbs[i].rotation;
            }
            _rest[s.Id] = arr;
        }
    }
}

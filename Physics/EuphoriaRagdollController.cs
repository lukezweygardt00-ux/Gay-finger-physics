using RealisticBrawl.Config;
using RealisticBrawl.Core;
using UnityEngine;

namespace RealisticBrawl.Physics
{
    /// <summary>
    /// Euphoria-inspired active ragdoll layer on top of PuppetMaster. This is the single owner of muscle
    /// and pin weights: every FixedUpdate it rebuilds the desired weights from the NPC's state (stagger,
    /// brace, clutch, broken zones, KO) and then drives balance/reach forces. Other systems only set state.
    /// </summary>
    public static class EuphoriaRagdollController
    {
        static int _envMask;
        static readonly Part[] CurlParts = { Part.LCalf, Part.RCalf, Part.LHand, Part.RHand };
        public static void Init() => _envMask = ~LayerMask.GetMask("Player", "NoCollide", "Socket", "Feet", "EnemyColliders");

        public static bool IsLArm(Part p) => p == Part.LUpperArm || p == Part.LForearm || p == Part.LHand;
        public static bool IsRArm(Part p) => p == Part.RUpperArm || p == Part.RForearm || p == Part.RHand;
        public static bool IsLLeg(Part p) => p == Part.LThigh || p == Part.LCalf || p == Part.LFoot;
        public static bool IsRLeg(Part p) => p == Part.RThigh || p == Part.RCalf || p == Part.RFoot;

        /// Starts a directional stumble instead of an instant collapse.
        public static void Stagger(NpcState s, Vector3 dir, float strength01)
        {
            dir.y = 0;
            if (dir.sqrMagnitude < 1e-4f) return;
            s.StaggerDir = dir.normalized;
            s.StaggerT = Mathf.Max(s.StaggerT, Mathf.Lerp(0.35f, 1.3f, strength01));
            var pelvis = s.Rb(Part.Pelvis);
            var chest = s.Rb(Part.Chest);
            float I = ModConfig.EuphoriaIntensity;
            if (chest) chest.AddForce(s.StaggerDir * (2.5f + 5f * strength01) * I, ForceMode.VelocityChange);
            if (pelvis) pelvis.AddForce(s.StaggerDir * (1.0f + 2.5f * strength01) * I, ForceMode.VelocityChange);
            if (strength01 > 0.75f) s.BraceT = Mathf.Max(s.BraceT, 1.2f);
        }

        public static void Clutch(NpcState s, Part target, float seconds)
        {
            s.ClutchTarget = target;
            s.ClutchT = Mathf.Max(s.ClutchT, seconds);
        }

        public static void FixedTick(NpcState s, float dt)
        {
            if (s.Dead || !s.Valid) return;
            float I = ModConfig.EuphoriaIntensity;
            bool ko = s.KoT > 0f;
            bool staggering = s.StaggerT > 0f;
            s.StaggerT = Mathf.Max(0, s.StaggerT - dt);
            s.ClutchT = Mathf.Max(0, s.ClutchT - dt);
            s.BraceT = Mathf.Max(0, s.BraceT - dt);

            var chest = s.Rb(Part.Chest);
            var pelvis = s.Rb(Part.Pelvis);

            // ---- auto brace when the torso tips past the balance threshold
            if (!ko && chest != null)
            {
                float tilt = Vector3.Angle(chest.transform.up, Vector3.up);
                if (tilt > 38f && chest.velocity.y < -0.4f) s.BraceT = Mathf.Max(s.BraceT, 0.6f);
            }

            bool bracing = s.BraceT > 0f || s.Airborne;
            bool clutching = s.ClutchT > 0f && !ko;
            Part clutchHand = PickClutchHand(s);

            // ---- desired weights
            for (int i = 0; i < s.Muscles.Length; i++)
            {
                var m = s.Muscles[i];
                if (m == null || s.Rbs[i] == null) continue;
                Part p = s.Parts[i];
                float mw = s.BaseMuscleW[i], pw = s.BasePinW[i];

                if (staggering) pw *= Mathf.Lerp(1f, 0.35f, Mathf.Clamp01(s.StaggerT));
                if (ko) { mw = 0.12f + (IsLeg(p) ? 0.03f : 0.06f); pw = 0f; }

                if ((IsLArm(p) && s.Has(Zone.LArm)) || (IsRArm(p) && s.Has(Zone.RArm))) { mw = Mathf.Min(mw, 0.05f); pw = Mathf.Min(pw, 0.05f); }
                if ((IsLLeg(p) && s.Has(Zone.LLeg)) || (IsRLeg(p) && s.Has(Zone.RLeg))) { mw = Mathf.Min(mw, 0.05f); pw = Mathf.Min(pw, 0.05f); }
                if (s.Has(Zone.Collarbone) && (p == Part.LUpperArm || p == Part.RUpperArm)) mw *= 0.6f;

                // arms reaching (brace / clutch) must be unpinned from animation to follow forces
                bool reachArm = (bracing && (IsLArm(p) || IsRArm(p))) ||
                                (clutching && ((clutchHand == Part.LHand && IsLArm(p)) || (clutchHand == Part.RHand && IsRArm(p))));
                if (reachArm && !ko && !s.Limp[i]) pw *= 0.1f;

                float finalW = mw * Mathf.Lerp(0.25f, 1f, Mathf.Clamp01(pw));
                if (s.Limp[i]) finalW = s.NeckBroken ? 0f : 0.05f;     // hard floor set by BoneBreakSystem.MakeLimp
                GameApi.SetMuscleWeight(m, finalW);
                GameApi.SetPinWeight(m, pw);
            }
            GameApi.SetGlobalPin(s.Puppet, ko ? 0f : 1f);

            if (ko) { Writhe(s, I); return; }

            // ---- stumble: self-righting torque + counter-step foot plant
            if (staggering && chest != null && pelvis != null)
            {
                Vector3 righting = Vector3.Cross(chest.transform.up, Vector3.up);
                chest.AddTorque(righting * 40f * I, ForceMode.Acceleration);
                FootPlant(s, I);
            }

            // ---- broken ribs: hunch forward & guard
            if (s.Has(Zone.Ribs) && chest != null)
                chest.AddTorque(chest.transform.right * 6f * I, ForceMode.Acceleration);

            if (bracing) Brace(s, I);
            if (clutching) ClutchReach(s, clutchHand, I);
        }

        static bool IsLeg(Part p) => IsLLeg(p) || IsRLeg(p);

        static void FootPlant(NpcState s, float I)
        {
            var pelvis = s.Rb(Part.Pelvis);
            var lf = s.Rb(Part.LFoot); var rf = s.Rb(Part.RFoot);
            if (pelvis == null || lf == null || rf == null) return;
            Vector3 com = s.Com;
            Vector3 mid = (lf.position + rf.position) * 0.5f;
            Vector3 lean = com - mid; lean.y = 0;
            if (lean.magnitude < 0.08f) return;
            // step with the foot that is further behind the lean
            var foot = Vector3.Dot(lf.position - mid, lean) < Vector3.Dot(rf.position - mid, lean) ? lf : rf;
            bool footBroken = (foot == lf && s.Has(Zone.LLeg)) || (foot == rf && s.Has(Zone.RLeg));
            if (footBroken) return;
            Vector3 target = com + lean.normalized * 0.12f; target.y = foot.position.y + 0.04f;
            Reach(foot, target, 55f * I, 7f, 25f);
        }

        static void Brace(NpcState s, float I)
        {
            var chest = s.Rb(Part.Chest);
            if (chest == null) return;
            Vector3 v = chest.velocity;
            Vector3 dir = (v.sqrMagnitude > 0.25f ? v.normalized : -chest.transform.up) + Vector3.down * 0.6f;
            Vector3 target;
            if (UnityEngine.Physics.Raycast(chest.position, dir.normalized, out var hit, 2.0f, _envMask, QueryTriggerInteraction.Ignore))
                target = hit.point + hit.normal * 0.05f;
            else
                target = chest.position + dir.normalized * 0.7f;

            var lh = s.Rb(Part.LHand); var rh = s.Rb(Part.RHand);
            Vector3 side = chest.transform.right * 0.22f;
            if (lh && !s.Has(Zone.LArm)) Reach(lh, target - side, 70f * I, 8f, 40f);
            if (rh && !s.Has(Zone.RArm)) Reach(rh, target + side, 70f * I, 8f, 40f);
        }

        static Part PickClutchHand(NpcState s)
        {
            // clutch with the intact arm; if clutching an arm, use the opposite hand
            if (s.ClutchTarget == Part.LForearm || s.ClutchTarget == Part.LUpperArm) return s.Has(Zone.RArm) ? Part.Other : Part.RHand;
            if (s.ClutchTarget == Part.RForearm || s.ClutchTarget == Part.RUpperArm) return s.Has(Zone.LArm) ? Part.Other : Part.LHand;
            if (!s.Has(Zone.RArm)) return Part.RHand;
            if (!s.Has(Zone.LArm)) return Part.LHand;
            return Part.Other;
        }

        static void ClutchReach(NpcState s, Part hand, float I)
        {
            if (hand == Part.Other) return;
            var h = s.Rb(hand);
            if (h == null) return;
            Vector3 target;
            var head = s.Rb(Part.Head);
            var chest = s.Rb(Part.Chest);
            switch (s.ClutchTarget)
            {
                case Part.Head:
                    if (head == null) return;
                    target = head.position + head.transform.forward * 0.12f - head.transform.up * (s.Has(Zone.Jaw) ? 0.08f : 0.02f);
                    break;
                case Part.Chest:
                    if (chest == null) return;
                    target = chest.position + chest.transform.forward * 0.12f + (hand == Part.LHand ? chest.transform.right : -chest.transform.right) * 0.08f;
                    break;
                default:
                    var limb = s.Rb(s.ClutchTarget);
                    if (limb == null) return;
                    target = limb.position + Vector3.up * 0.04f;
                    break;
            }
            Reach(h, target, 60f * I, 9f, 30f);
        }

        /// Downed but conscious-ish: low, irregular spasms and curling instead of freezing dead still.
        static void Writhe(NpcState s, float I)
        {
            float t = Time.time + s.WritheSeed;
            float pulse = Mathf.PerlinNoise(t * 0.7f, s.WritheSeed);
            if (pulse < 0.45f) return;
            for (int i = 0; i < s.Rbs.Length; i++)
            {
                var rb = s.Rbs[i];
                if (rb == null || s.Parts[i] == Part.Other || s.Parts[i] == Part.Pelvis) continue;
                float n = Mathf.PerlinNoise(t * 1.7f + i * 3.1f, s.WritheSeed) - 0.5f;
                Vector3 axis = rb.transform.right * n + rb.transform.forward * (Mathf.PerlinNoise(i, t) - 0.5f) * 0.5f;
                rb.AddTorque(axis * 9f * I * (pulse - 0.45f) * 2f, ForceMode.Acceleration);
            }
            // curl: pull knees and hands toward chest a little
            var chest = s.Rb(Part.Chest);
            if (chest == null) return;
            foreach (var p in CurlParts)
            {
                var rb = s.Rb(p);
                if (rb) Reach(rb, chest.position, 4f * I * pulse, 2f, 4f);
            }
        }

        /// PD reach: acceleration toward a target with damping, clamped.
        public static void Reach(Rigidbody rb, Vector3 target, float k, float d, float maxAccel)
        {
            Vector3 acc = (target - rb.position) * k - rb.velocity * d;
            rb.AddForce(Vector3.ClampMagnitude(acc, maxAccel), ForceMode.Acceleration);
        }

        /// Drives the broken jaw open with a slack physics wobble (LateUpdate, after animation).
        public static void LateTickJaw(NpcState s, float dt)
        {
            if (s.Jaw == null || !s.Has(Zone.Jaw)) return;
            var head = s.Rb(Part.Head);
            float shake = head ? Mathf.Clamp(head.angularVelocity.magnitude * 0.6f, 0f, 6f) : 0f;
            s.JawWobble = Mathf.Lerp(s.JawWobble, shake * Mathf.Sin(Time.time * 17f), dt * 12f);
            float open = 28f + s.JawWobble; // within the 22–35° hang range
            s.Jaw.localRotation = s.JawRest * Quaternion.Euler(Mathf.Clamp(open, 22f, 35f), 0f, 0f);
        }
    }
}

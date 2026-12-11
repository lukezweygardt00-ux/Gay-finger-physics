using RealisticBrawl.Audio;
using RealisticBrawl.Combat;
using RealisticBrawl.Config;
using RealisticBrawl.Core;
using RealisticBrawl.Effects;
using UnityEngine;

namespace RealisticBrawl.Physics
{
    /// <summary>
    /// Tracks every NPC's airborne state every FixedUpdate (falling, launched, or spun and thrown, ragdolled or not),
    /// runs Euphoria mid-air flailing/bracing, and detects the impact itself: a sudden centre-of-mass velocity loss
    /// while a body part touches static geometry (floor OR wall). Impacts above 5.5 m/s splatter blood on the struck
    /// surface, play a concrete slam + bone rattle and apply real injury by speed and first-contact part.
    /// </summary>
    public static class FallImpactTracker
    {
        public const float ImpactThreshold = 5.5f;   // m/s into the surface
        static int _mask;
        static readonly Collider[] _hits = new Collider[10];
        public static void Init() => _mask = ~LayerMask.GetMask("Player", "NoCollide", "Socket", "Feet", "EnemyColliders");

        public static void FixedTick(NpcState s, float dt)
        {
            if (!ModConfig.FallImpactEnabled || s.Dead) return;
            var pelvis = s.Rb(Part.Pelvis); if (pelvis == null) pelvis = s.Rbs[0];
            var chest = s.Rb(Part.Chest); if (chest == null) chest = pelvis;
            if (pelvis == null) return;

            // whole-body velocity so a flailing limb or a spinning head can't hide a throw
            Vector3 v = (pelvis.velocity + chest.velocity) * 0.5f;
            Vector3 prev = s.PrevComVel; s.PrevComVel = v;
            float speed = v.magnitude, prevSpeed = prev.magnitude;
            Vector3 pos = pelvis.position;
            float now = Time.time;
            bool grounded = UnityEngine.Physics.Raycast(pos, Vector3.down, 0.95f, _mask, QueryTriggerInteraction.Ignore);

            if (!s.Airborne)
            {
                // started falling OR got launched/thrown sideways through the air
                if (!grounded && (v.y < -1.2f || speed > 3.5f))
                {
                    s.Airborne = true; s.FallStartY = pos.y; s.PeakFallSpeed = speed; s.AirT = 0f;
                }
            }
            else
            {
                s.AirT += dt;
                s.PeakFallSpeed = Mathf.Max(s.PeakFallSpeed, speed);
                if (pos.y > s.FallStartY) s.FallStartY = pos.y;          // track the apex of a throw
                float dropped0 = s.FallStartY - pos.y;
                if (dropped0 > 0.5f || speed > 4f)
                {
                    s.BraceT = Mathf.Max(s.BraceT, 0.2f);                 // keeps arms unpinned & reaching
                    Flail(s, ModConfig.EuphoriaIntensity);
                }
            }

            // ---- impact: speed lost in this step while touching static geometry
            float dv = (v - prev).magnitude;
            if ((s.Airborne || prevSpeed > 4.5f) && dv > 2.5f && now >= s.NextImpactT)
            {
                if (FindContact(s, prev, out Vector3 at, out Vector3 normal, out Part first))
                {
                    float into = Mathf.Max(0f, -Vector3.Dot(prev, normal));
                    float impact = Mathf.Max(into, dv);
                    if (impact >= ImpactThreshold)
                    {
                        float dropped = Mathf.Max(0f, s.FallStartY - at.y);
                        s.NextImpactT = now + 0.6f;
                        s.LastFallTime = now;
                        s.PeakFallSpeed = 0f;
                        Land(s, at, normal, impact, dropped, first);
                    }
                }
            }

            // ---- settled
            if (s.Airborne && grounded && v.y > -0.8f && speed < 2.0f) s.Airborne = false;
            if (s.Airborne && s.AirT > 12f) s.Airborne = false;   // safety
        }

        /// Arms windmill/reach toward the surface below, legs kick, torso tenses.
        static void Flail(NpcState s, float I)
        {
            float t = Time.time * 9f + s.WritheSeed;
            var chest = s.Rb(Part.Chest);
            if (chest == null) return;
            Vector3 ground = chest.position + Vector3.down * 1.2f;
            var lh = s.Rb(Part.LHand); var rh = s.Rb(Part.RHand);
            Vector3 swing = chest.transform.right * Mathf.Sin(t) * 0.35f + chest.transform.forward * Mathf.Cos(t) * 0.3f;
            if (lh && !s.Has(Zone.LArm)) EuphoriaRagdollController.Reach(lh, ground - chest.transform.right * 0.3f + swing, 30f * I, 4f, 35f);
            if (rh && !s.Has(Zone.RArm)) EuphoriaRagdollController.Reach(rh, ground + chest.transform.right * 0.3f - swing, 30f * I, 4f, 35f);
            var lf = s.Rb(Part.LFoot); var rf = s.Rb(Part.RFoot);
            if (lf) lf.AddForce(chest.transform.forward * Mathf.Sin(t * 1.3f) * 12f * I, ForceMode.Acceleration);
            if (rf) rf.AddForce(chest.transform.forward * -Mathf.Sin(t * 1.3f) * 12f * I, ForceMode.Acceleration);
        }

        /// Finds the surface the body just hit (floor or wall) and which body part is closest to it.
        static bool FindContact(NpcState s, Vector3 travel, out Vector3 at, out Vector3 normal, out Part first)
        {
            at = default; normal = Vector3.up; first = Part.Pelvis;
            Vector3 dir = travel.sqrMagnitude > 0.04f ? travel.normalized : Vector3.down;
            bool found = false;
            float bestD = float.MaxValue;

            for (int i = 0; i < s.Rbs.Length; i++)
            {
                var rb = s.Rbs[i];
                if (rb == null || s.Parts[i] == Part.Other) continue;
                Vector3 p = rb.position;
                if (UnityEngine.Physics.SphereCast(p - dir * 0.15f, 0.18f, dir, out var h, 0.5f, _mask, QueryTriggerInteraction.Ignore) && !PunchBloodAndFists.IsNpcCollider(h.collider))
                {
                    float d = (h.point - p).sqrMagnitude;
                    if (d < bestD) { bestD = d; at = h.point; normal = h.normal; first = s.Parts[i]; found = true; }
                }
            }
            if (found) return true;

            // already resting against it: overlap test on the big masses
            var probes = new[] { s.Rb(Part.Pelvis), s.Rb(Part.Chest), s.Rb(Part.Head) };
            foreach (var rb in probes)
            {
                if (rb == null) continue;
                int n = UnityEngine.Physics.OverlapSphereNonAlloc(rb.position, 0.32f, _hits, _mask, QueryTriggerInteraction.Ignore);
                for (int k = 0; k < n; k++)
                {
                    var c = _hits[k];
                    if (c == null || c.isTrigger || PunchBloodAndFists.IsNpcCollider(c)) continue;
                    var crb = c.attachedRigidbody;
                    if (crb != null && !crb.isKinematic && crb.mass < 150f) continue;
                    Vector3 cp = c.bounds.ClosestPoint(rb.position);
                    Vector3 nrm = (rb.position - cp).sqrMagnitude > 1e-6f ? (rb.position - cp).normalized : -dir;
                    at = cp; normal = nrm;
                    first = s.Parts[System.Array.IndexOf(s.Rbs, rb)];
                    return true;
                }
            }
            return false;
        }

        static void Land(NpcState s, Vector3 at, Vector3 normal, float impact, float height, Part first)
        {
            float mul = ModConfig.FallDamageMultiplier;
            float sev = Mathf.Clamp01((impact - ImpactThreshold) / 9f);       // 5.5 -> 0, 14.5 -> 1
            bool wall = Mathf.Abs(normal.y) < 0.5f;

            // ---- sound: concrete body slam + bone rattle
            CombatFoleyEngine.Play(Foley.GroundSlam, at, 0.75f + sev * 0.25f);
            CombatFoleyEngine.Play(Foley.BodyThud, at, 0.85f);
            CombatFoleyEngine.Play(Foley.BoneSnap, at, 0.45f + sev * 0.4f);      // rattle

            // ---- blood directly on the surface that was struck (floor or wall) at the landing point
            float blood = Mathf.Lerp(0.14f, 0.5f, sev);
            if (UnityEngine.Physics.Raycast(at + normal * 0.25f, -normal, out var hit, 0.7f, _mask, QueryTriggerInteraction.Ignore))
                PunchBloodAndFists.SplatAt(hit, blood);
            if (wall && UnityEngine.Physics.Raycast(at, Vector3.down, out var floorHit, 2f, _mask, QueryTriggerInteraction.Ignore))
                PunchBloodAndFists.SplatAt(floorHit, blood * 0.6f);            // run-off pool below a wall hit
            PunchBloodAndFists.Mist(at + normal * 0.05f, normal, (int)(4 + sev * 16));

            // ---- real fall injury: toughness / HP drain
            ToughnessMeterSystem.ApplyUnits(s, (2.5f + sev * 9f) * mul);
            s.Health -= (0.1f + sev * 0.7f) * mul;

            // ---- bones by speed and which part hit first
            float chance = Mathf.Clamp01((0.35f + sev * 0.7f) * mul);
            switch (first)
            {
                case Part.Head:
                    if (Random.value < chance + 0.15f) BoneBreakSystem.Break(s, Zone.Jaw, at);
                    if (sev > 0.25f) BoneBreakSystem.Break(s, Zone.Nose, at);
                    s.Health -= 0.25f * mul * (0.5f + sev);
                    break;
                case Part.Chest: case Part.Pelvis:
                    if (Random.value < chance + 0.2f) BoneBreakSystem.Break(s, Zone.Ribs, at);
                    if (sev > 0.5f) BoneBreakSystem.Break(s, Zone.Collarbone, at);
                    break;
                case Part.LHand: case Part.LForearm: case Part.LUpperArm:
                    if (Random.value < chance + 0.15f) BoneBreakSystem.Break(s, Zone.LArm, at); break;
                case Part.RHand: case Part.RForearm: case Part.RUpperArm:
                    if (Random.value < chance + 0.15f) BoneBreakSystem.Break(s, Zone.RArm, at); break;
                default:   // feet, shins, thighs
                    if (Random.value < chance + 0.2f) BoneBreakSystem.Break(s, first == Part.LThigh || first == Part.LCalf || first == Part.LFoot ? Zone.LLeg : Zone.RLeg, at);
                    if (sev > 0.5f) { BoneBreakSystem.Break(s, Zone.LLeg, at); BoneBreakSystem.Break(s, Zone.RLeg, at); }
                    break;
            }

            // ---- KO (always for a real impact) and outright death on extreme drops
            bool extreme = impact >= 15f || height >= 12f || s.Health <= 0f;
            ToughnessMeterSystem.Knockout(s, Mathf.Lerp(3f, 28f, sev));
            s.AllowUnpin = true;
            if (extreme && !s.Dead)
            {
                s.Health = 0f; s.Dead = true;
                GameApi.Kill(s.Brain, s.Puppet);
            }
            FightOrFlightProxy.Provoke(s);
        }
    }
}

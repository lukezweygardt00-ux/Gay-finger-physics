using RealisticBrawl.Audio;
using RealisticBrawl.Config;
using RealisticBrawl.Core;
using RealisticBrawl.Effects;
using RealisticBrawl.Physics;
using UnityEngine;

namespace RealisticBrawl.Combat
{
    /// <summary>
    /// Head-on-environment trauma. A head muscle that loses a lot of velocity in one physics step while
    /// touching static geometry is a slam. Grabbing the head/neck/upper body multiplies it (player-driven
    /// slams into ledges, walls, floors). A player foot driving down onto a grounded head is a stomp.
    /// </summary>
    public static class HeadSlamAndCurbStomp
    {
        static readonly Collider[] _overlap = new Collider[12];
        static int _mask;
        const float SlamThreshold = 3.0f;   // m/s of head velocity lost in one step

        public static void Init() => _mask = ~LayerMask.GetMask("Player", "NoCollide", "Socket", "Feet", "EnemyColliders");

        /// Runs EVERY FixedUpdate for every NPC (independent of the generic impact router, which skips grabbed
        /// heads because the player's hand is "near" them). Tracks head velocity, and when a fast head suddenly
        /// loses > 3 m/s within 0.18 m of world geometry it is a slam.
        public static void FixedTick(NpcState s, bool grabbedByPlayer, float now)
        {
            var head = s.Rb(Part.Head);
            if (head == null) return;
            Vector3 v = head.velocity, prev = s.HeadPrevVel;
            s.HeadPrevVel = v;
            if (now < s.NextSlamT) return;

            float prevSpeed = prev.magnitude;
            if (prevSpeed < (grabbedByPlayer ? 1.8f : 3.2f)) return;
            float deltaV = (v - prev).magnitude;
            if (deltaV <= SlamThreshold) return;                       // > 3.0 m/s change in one step

            if (!TouchingStatic(head.position, 0.18f, prev.normalized, out var hit)) return;

            s.NextSlamT = now + 0.3f;
            float sev = Mathf.Clamp01((deltaV - SlamThreshold) / 6f);
            if (grabbedByPlayer) sev = Mathf.Clamp01(sev * 1.6f + 0.25f);
            Apply(s, head, hit, prev.normalized, sev, grabbedByPlayer);
        }

        /// Stomp: player foot moving down fast within reach of a head that is resting on the ground.
        public static bool TryStomp(NpcState s, Vector3 footPos, Vector3 footVel)
        {
            if (footVel.y > -2.2f) return false;
            var head = s.Rb(Part.Head);
            if (head == null) return false;
            if ((footPos - head.position).sqrMagnitude > 0.2f * 0.2f) return false;
            if (!TouchingStatic(head.position, 0.2f, Vector3.down, out var hit)) return false;
            float sev = Mathf.Clamp01((-footVel.y - 2.2f) / 4f + 0.3f);
            head.AddForce(Vector3.down * 3f * sev, ForceMode.VelocityChange);
            Apply(s, head, hit, Vector3.down, sev, true);
            return true;
        }

        static void Apply(NpcState s, Rigidbody head, RaycastHit hit, Vector3 dir, float sev, bool player)
        {
            CombatFoleyEngine.Play(Foley.HeadConcrete, hit.point, 0.6f + sev * 0.4f);
            if (sev > 0.5f) CombatFoleyEngine.Play(Foley.FleshSlap, hit.point, 0.6f);
            PunchBloodAndFists.SplatAt(hit, Mathf.Lerp(0.14f, 0.38f, sev));
            if (sev > 0.4f) PunchBloodAndFists.Splatter(hit.point + hit.normal * 0.05f, -Vector3.up + Random.insideUnitSphere * 0.4f, Mathf.Lerp(0.06f, 0.14f, sev), 1.2f);
            PunchBloodAndFists.Mist(hit.point + hit.normal * 0.02f, hit.normal, (int)(6 + sev * 16));
            PunchBloodAndFists.FaceBlood(s, head, -dir, Mathf.Clamp01(0.3f + sev));
            s.NoseBleedUntil = Mathf.Max(s.NoseBleedUntil, Time.time + 40f + sev * 60f);

            if (player)
            {
                GameApi.Haptic(true, 0.5f + sev * 0.5f, 0.12f);
                GameApi.Haptic(false, 0.5f + sev * 0.5f, 0.12f);
            }

            // guaranteed facial-crack roll above medium severity
            if (sev > 0.35f)
            {
                bool faceFirst = Vector3.Dot(head.transform.forward, -hit.normal) > 0.3f;
                if (faceFirst || Random.value < 0.5f) BoneBreakSystem.Break(s, Zone.Nose, hit.point);
                else BoneBreakSystem.Break(s, Zone.Jaw, hit.point);
                if (sev > 0.8f) BoneBreakSystem.Break(s, s.Has(Zone.Nose) ? Zone.Jaw : Zone.Nose, hit.point);
            }

            ToughnessMeterSystem.ApplyUnits(s, Mathf.Lerp(2f, 6f, sev) * (player ? 1f : 0.7f));
            if (sev > 0.9f && Random.value < 0.6f) ToughnessMeterSystem.Knockout(s, Random.Range(10f, 20f));
            EuphoriaRagdollController.Stagger(s, Vector3.ProjectOnPlane(-hit.normal, Vector3.up), sev);
            FightOrFlightProxy.Provoke(s);
        }

        static bool TouchingStatic(Vector3 pos, float radius, Vector3 travel, out RaycastHit hit)
        {
            hit = default;
            int n = UnityEngine.Physics.OverlapSphereNonAlloc(pos, radius, _overlap, _mask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = _overlap[i];
                var rb = c.attachedRigidbody;
                bool isStatic = rb == null || rb.isKinematic || rb.mass > 150f;
                if (!isStatic) continue;
                if (NpcRegistry.TryGetByRigidbody(rb, out _, out _)) continue;
                if (PunchBloodAndFists.IsNpcCollider(c)) continue;
                Vector3 cp = c.ClosestPoint(pos);
                Vector3 n2 = (pos - cp).sqrMagnitude > 1e-6f ? (pos - cp).normalized : -travel;
                if (UnityEngine.Physics.Raycast(pos + n2 * 0.25f, -n2, out hit, 0.6f, _mask, QueryTriggerInteraction.Ignore))
                    return true;
                hit.point = cp; hit.normal = n2;
                return true;
            }
            return false;
        }
    }
}

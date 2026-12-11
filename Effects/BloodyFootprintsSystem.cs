using RealisticBrawl.Config;
using RealisticBrawl.Core;
using UnityEngine;

namespace RealisticBrawl.Effects
{
    /// <summary>
    /// Independent left/right foot tracking. Calibrates heel→toe direction per avatar, detects
    /// Lifted→Planted transitions with a 0.25 m downward ray, charges only the foot that stood in blood,
    /// and lays a mirrored sole print flush to the surface, toes along the projected foot forward.
    /// </summary>
    public static class BloodyFootprintsSystem
    {
        class Foot
        {
            public bool Left;
            public Transform Bone, Toe;
            public Vector3 LocalForward = Vector3.forward;   // calibrated foot-space heel→toe
            public bool Planted;
            public float Charge;
            public int StepsLeft;
            public float LastPrintT;
        }

        const float RayLen = 0.25f;
        static readonly Foot _l = new Foot { Left = true }, _r = new Foot { Left = false };
        static DecalPool _lPool, _rPool;
        static int _mask;
        static float _printLength = 0.28f, _printWidth = 0.11f;

        public static void Init()
        {
            _lPool = new DecalPool("footL", 40, DecalFactory.FootLMat);
            _rPool = new DecalPool("footR", 40, DecalFactory.FootRMat);
            _mask = ~LayerMask.GetMask("Player", "NoCollide", "Socket", "Feet", "EnemyColliders");
            ModConfig.OnClearBloodRequested += Clear;
        }

        /// Called on avatar swap: find feet & toes, derive heel→toe vector in foot local space.
        public static void Calibrate()
        {
            var anim = GameApi.PlayerAnimator();
            Setup(_l, anim, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes);
            Setup(_r, anim, HumanBodyBones.RightFoot, HumanBodyBones.RightToes);
            if (anim != null)
            {
                // scale print to avatar height (hips height ≈ 0.53 × stature, foot ≈ 0.15 × stature)
                var hips = anim.GetBoneTransform(HumanBodyBones.Hips);
                float h = hips ? Mathf.Clamp(hips.position.y - anim.transform.position.y, 0.4f, 2.5f) / 0.53f : 1.75f;
                _printLength = Mathf.Clamp(h * 0.155f, 0.15f, 0.45f);
                _printWidth = _printLength * 0.4f;
            }
        }

        static void Setup(Foot f, Animator anim, HumanBodyBones foot, HumanBodyBones toe)
        {
            f.Bone = anim ? anim.GetBoneTransform(foot) : null;
            f.Toe = anim ? anim.GetBoneTransform(toe) : null;
            f.Planted = false;
            if (f.Bone == null) return;
            Vector3 worldFwd;
            if (f.Toe != null && (f.Toe.position - f.Bone.position).sqrMagnitude > 1e-4f)
                worldFwd = f.Toe.position - f.Bone.position;
            else
                worldFwd = anim.transform.forward;   // T/A-pose fallback: avatar facing == toe direction
            worldFwd = Vector3.ProjectOnPlane(worldFwd, anim.transform.up);
            if (worldFwd.sqrMagnitude < 1e-4f) worldFwd = anim.transform.forward;
            // Guard against a backwards rig: toes must point roughly along avatar facing at calibration time.
            if (Vector3.Dot(worldFwd, anim.transform.forward) < 0f) worldFwd = -worldFwd;
            f.LocalForward = f.Bone.InverseTransformDirection(worldFwd.normalized);
        }

        public static void FixedTick()
        {
            if (!ModConfig.Enabled || !ModConfig.FootprintsEnabled) return;
            Step(_l, _lPool);
            Step(_r, _rPool);
        }

        static void Step(Foot f, DecalPool pool)
        {
            if (f.Bone == null) return;
            Vector3 origin = f.Bone.position + Vector3.up * 0.05f;
            bool grounded = UnityEngine.Physics.Raycast(origin, Vector3.down, out var hit, RayLen, _mask, QueryTriggerInteraction.Ignore);

            if (grounded && !f.Planted)
            {
                f.Planted = true;
                // stepping into blood charges only this foot
                float wet = BloodPoolTracker.WetnessAt(hit.point);
                if (wet > 0.15f) { f.Charge = 1f; f.StepsLeft = Random.Range(6, 11); }
                else if (f.Charge > 0f && f.StepsLeft > 0 && Time.time - f.LastPrintT > 0.18f) Print(f, pool, hit);
            }
            else if (!grounded && f.Planted)
            {
                f.Planted = false;
            }
        }

        static void Print(Foot f, DecalPool pool, RaycastHit hit)
        {
            if (NpcRegistry.TryGetByRigidbody(hit.rigidbody, out _, out _)) return;
            Vector3 footFwd = f.Bone.TransformDirection(f.LocalForward);
            Vector3 toes = Vector3.ProjectOnPlane(footFwd, hit.normal);
            if (toes.sqrMagnitude < 1e-4f) return;
            toes.Normalize();

            // centre the print between heel and toe
            Vector3 centre = hit.point + toes * (_printLength * 0.25f);
            Transform parent = hit.rigidbody != null && !hit.rigidbody.isKinematic ? hit.rigidbody.transform : null;
            var t = pool.Place(centre, hit.normal, toes, _printWidth, _printLength, 0.004f, parent);
            if (t != null)
            {
                var mr = pool.Renderer(t);
                if (mr != null)
                {
                    var mpb = new MaterialPropertyBlock();
                    var c = new Color(1, 1, 1, Mathf.Lerp(0.25f, 1f, f.Charge));
                    mpb.SetColor("_Color", c); mpb.SetColor("_BaseColor", c);
                    mr.SetPropertyBlock(mpb);
                }
            }
            f.LastPrintT = Time.time;
            f.StepsLeft--;
            f.Charge = f.StepsLeft <= 0 ? 0f : f.Charge * 0.82f;
        }

        public static void Clear()
        {
            _lPool?.ClearAll(); _rPool?.ClearAll();
            _l.Charge = _r.Charge = 0f; _l.StepsLeft = _r.StepsLeft = 0;
        }
    }
}

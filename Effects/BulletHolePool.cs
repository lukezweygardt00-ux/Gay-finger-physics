using Il2CppSLZ.Marrow;
using RealisticBrawl.Audio;
using RealisticBrawl.Config;
using RealisticBrawl.Core;
using UnityEngine;

namespace RealisticBrawl.Effects
{
    /// <summary>
    /// Persistent bullet holes. Hooks BoneLib's post-fire gun event and raycasts from the muzzle,
    /// which works for every gun without patching per-projectile internals (more robust across patches).
    /// Holes parent to non-kinematic props so they move with crates/barrels.
    /// </summary>
    public static class BulletHolePool
    {
        const int HardCap = 400;
        static DecalPool _pool;
        static int _mask;
        static readonly RaycastHit[] _hits = new RaycastHit[8];

        public static void Init()
        {
            _pool = new DecalPool("hole", HardCap, DecalFactory.HoleMat);
            _mask = ~LayerMask.GetMask("Player", "NoCollide", "Socket", "Feet");
            BoneLib.Hooking.OnPostFireGun += OnFired;
        }

        static void OnFired(Gun gun)
        {
            if (!ModConfig.Enabled || !ModConfig.BulletHolesEnabled || gun == null) return;
            Transform muzzle;
            try { muzzle = gun.firePointTransform; } catch { return; }
            if (muzzle == null) return;

            int n = UnityEngine.Physics.RaycastNonAlloc(muzzle.position, muzzle.forward, _hits, 300f, _mask, QueryTriggerInteraction.Ignore);
            if (n == 0) return;
            // nearest hit that is not the gun itself
            int best = -1; float bestD = float.MaxValue;
            for (int i = 0; i < n; i++)
            {
                var h = _hits[i];
                if (h.collider == null || h.collider.transform.IsChildOf(gun.transform)) continue;
                if (h.distance < bestD) { bestD = h.distance; best = i; }
            }
            if (best < 0) return;
            var hit = _hits[best];

            if (NpcRegistry.TryGetByRigidbody(hit.rigidbody, out var npc, out int idx))
            {
                // flesh hit: blood, not a hole; wall behind gets the exit splatter
                PunchBloodAndFists.Mist(hit.point, muzzle.forward, 14);
                PunchBloodAndFists.Splatter(hit.point + muzzle.forward * 0.15f, muzzle.forward, 0.35f, 2.5f);
                FightOrFlightProxy.Provoke(npc);
                return;
            }

            Transform parent = hit.rigidbody != null && !hit.rigidbody.isKinematic ? hit.rigidbody.transform : null;
            float size = Random.Range(0.035f, 0.05f);
            _pool.Place(hit.point, hit.normal, Vector3.ProjectOnPlane(Random.onUnitSphere, hit.normal), size, size, 0.003f, parent, ModConfig.MaxBulletHoles);
            CombatFoleyEngine.Play(Foley.BulletImpact, hit.point, 0.5f);
        }

        public static void Clear() => _pool?.ClearAll();
    }

    /// Small indirection so Effects doesn't hard-depend on the AI namespace layout.
    public static class FightOrFlightProxy
    {
        public static System.Action<NpcState> ProvokeHandler;
        public static void Provoke(NpcState s) => ProvokeHandler?.Invoke(s);
    }
}

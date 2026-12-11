using System;
using Il2CppSLZ.Marrow;
using Il2CppSLZ.Marrow.AI;
using Il2CppSLZ.Marrow.PuppetMasta;
using MelonLoader;
using UnityEngine;
using InputDevices = UnityEngine.XR.InputDevices;
using XRNode = UnityEngine.XR.XRNode;
using Hand = Il2CppSLZ.Marrow.Hand;

namespace RealisticBrawl.Core
{
    /// <summary>
    /// The ONLY file touching BONELAB-specific (Il2CppSLZ) members. If a game patch renames something,
    /// fix it here; every other system talks to these wrappers. Each call is guarded so a missing member
    /// degrades one feature instead of crashing the mod.
    /// </summary>
    public static class GameApi
    {
        // ---------------- NPC discovery
        public static AIBrain[] FindBrains() => UnityEngine.Object.FindObjectsOfType<AIBrain>();

        public static PuppetMaster GetPuppet(AIBrain b)
        {
            try { return b.puppetMaster; } catch { return b.GetComponentInChildren<PuppetMaster>(); }
        }

        public static BehaviourBaseNav GetNav(AIBrain b)
        {
            try { return b.behaviour; } catch { return null; }
        }

        public static float GetMaxHealth(AIBrain b)
        {
            try { return b.behaviour.health.maxHitPoints; } catch { return 1f; }
        }

        public static bool IsDead(AIBrain b)
        {
            try { return b.isDead; } catch { return false; }
        }

        // ---------------- Puppet / muscles
        public static Muscle[] GetMuscles(PuppetMaster pm)
        {
            var arr = pm.muscles;
            var res = new Muscle[arr.Length];
            for (int i = 0; i < arr.Length; i++) res[i] = arr[i];
            return res;
        }

        public static Rigidbody MuscleRb(Muscle m)
        {
            try
            {
                var mb = m.marrowBody;
                if (mb == null) return null;
                try { var rb = mb._rigidbody; if (rb != null) return rb; } catch { }
                return mb.GetComponent<Rigidbody>();   // registration only, never per frame
            }
            catch { return null; }
        }
        public static Transform MuscleTarget(Muscle m) => m.target;
        public static float GetMuscleWeight(Muscle m) => m.props.muscleWeight;
        // Marrow's PuppetMaster has no pin weight: "pin" is folded into muscleWeight by the Euphoria controller.
        public static float GetPinWeight(Muscle m) => 1f;
        public static void SetMuscleWeight(Muscle m, float w) => m.props.muscleWeight = w;
        public static void SetPinWeight(Muscle m, float w) { }

        public static void SetGlobalPin(PuppetMaster pm, float w) { }
        public static float GetGlobalPin(PuppetMaster pm) => 1f;
        public static void SetGlobalMuscle(PuppetMaster pm, float w) => pm.muscleWeight = w;

        public static void Kill(AIBrain b, PuppetMaster pm)
        {
            if (NpcRegistry.TryGetByPuppet(pm, out var s)) { s.AllowKill = true; s.AllowUnpin = true; }
            try { pm.Kill(); }
            catch (Exception e) { MelonLogger.Warning("Kill failed: " + e.Message); }
        }

        // ---------------- AI behaviour (fight / flight)
        public static void SetAggro(BehaviourBaseNav nav)
        {
            if (nav == null) return;
            try { nav.SwitchMentalState(BehaviourBaseNav.MentalState.Agroed); } catch { }
        }

        public static void SetFlee(BehaviourBaseNav nav, Vector3 fleePoint)
        {
            if (nav == null) return;
            try
            {
                if (nav.mentalState != BehaviourBaseNav.MentalState.Roam) nav.SwitchMentalState(BehaviourBaseNav.MentalState.Roam);
                nav.SetPath(fleePoint);
            }
            catch { }
        }

        public static UnityEngine.AI.NavMeshAgent NavAgent(BehaviourBaseNav nav)
        {
            try { return nav != null ? nav._navAgent : null; } catch { return null; }
        }

        /// Re-asserts Roam (the game's AI keeps flipping hurt NPCs back to Agroed) and clamps every speed source.
        public static void DriveFlee(BehaviourBaseNav nav, float speed, Vector3 dest, bool repath)
        {
            if (nav == null) return;
            try
            {
                if (nav.mentalState != BehaviourBaseNav.MentalState.Roam) nav.SwitchMentalState(BehaviourBaseNav.MentalState.Roam);
                nav.roamSpeed = speed;
                nav.agroedSpeed = speed;
            }
            catch { }
            try
            {
                var a = nav._navAgent;
                if (a != null && a.enabled)
                {
                    a.speed = speed;
                    if (a.isOnNavMesh) { a.isStopped = false; if (repath) a.SetDestination(dest); }
                }
            }
            catch { }
            if (repath) { try { nav.SetPath(dest); } catch { } }
        }

        // ---------------- Player
        public static RigManager Rig => BoneLib.Player.RigManager;
        public static Hand LeftHand => BoneLib.Player.LeftHand;
        public static Hand RightHand => BoneLib.Player.RightHand;

        public static bool TryPlayerHead(out Vector3 pos)
        {
            pos = default;
            try { var h = BoneLib.Player.Head; if (h == null) return false; pos = h.position; return true; }
            catch { return false; }
        }

        public static Rigidbody HandRb(Hand h)
        {
            try { return h.rb; } catch { return h ? h.GetComponent<Rigidbody>() : null; }
        }

        /// Returns the rigidbody the hand is currently holding, or null.
        public static Rigidbody HeldRb(Hand h)
        {
            try
            {
                var go = BoneLib.Player.GetObjectInHand(h);
                return go ? go.GetComponentInParent<Rigidbody>() : null;
            }
            catch { return null; }
        }

        // ---------------- Direct hand polling (no Grip event hooks)
        public static Hand PhysLeft { get { try { return Rig?.physicsRig?.leftHand ?? LeftHand; } catch { return LeftHand; } } }
        public static Hand PhysRight { get { try { return Rig?.physicsRig?.rightHand ?? RightHand; } catch { return RightHand; } } }

        public struct HeldInfo { public NpcState S; public int Idx; public bool Any => S != null && Idx >= 0; }

        /// Which NPC muscle is this physics hand holding right now? Tries the grab joint's connected body, the
        /// attached grip object, then falls back to the nearest muscle of the NPC that owns the gripped object.
        public static HeldInfo ResolveHeld(Hand h)
        {
            var r = new HeldInfo { Idx = -1 };
            if (h == null) return r;
            try
            {
                Rigidbody rb = null;
                try { var j = h.joint; if (j != null) rb = j.connectedBody; } catch { }
                if (rb != null && NpcRegistry.TryGetByRigidbody(rb, out var s0, out var i0)) { r.S = s0; r.Idx = i0; return r; }
                try { var j = h.tempJoint; if (j != null) rb = j.connectedBody; } catch { }
                if (rb != null && NpcRegistry.TryGetByRigidbody(rb, out s0, out i0)) { r.S = s0; r.Idx = i0; return r; }

                GameObject go = null;
                try { go = h.m_CurrentAttachedGO; } catch { }
                if (go == null) { try { go = BoneLib.Player.GetObjectInHand(h); } catch { } }
                if (go == null) return r;

                var prb = go.GetComponentInParent<Rigidbody>();
                if (prb != null && NpcRegistry.TryGetByRigidbody(prb, out s0, out i0)) { r.S = s0; r.Idx = i0; return r; }

                var brain = go.GetComponentInParent<AIBrain>();
                if (brain != null && NpcRegistry.TryGetByBrain(brain, out var s1))
                {
                    Vector3 hp = h.transform.position; float best = 0.45f * 0.45f; int bi = -1;
                    for (int i = 0; i < s1.Rbs.Length; i++)
                    {
                        if (s1.Rbs[i] == null) continue;
                        float d = (s1.Rbs[i].position - hp).sqrMagnitude;
                        if (d < best) { best = d; bi = i; }
                    }
                    if (bi >= 0) { r.S = s1; r.Idx = bi; }
                }
            }
            catch { }
            return r;
        }

        /// Opens the joint limits of one muscle so it hangs limp (called once at break time, never per frame).
        public static void LoosenJoint(Rigidbody rb)
        {
            if (rb == null) return;
            try
            {
                var j = rb.GetComponent<ConfigurableJoint>();
                if (j == null) return;
                j.angularXMotion = ConfigurableJointMotion.Limited;
                j.angularYMotion = ConfigurableJointMotion.Limited;
                j.angularZMotion = ConfigurableJointMotion.Limited;
                j.lowAngularXLimit = new SoftJointLimit { limit = -150f };
                j.highAngularXLimit = new SoftJointLimit { limit = 150f };
                j.angularYLimit = new SoftJointLimit { limit = 120f };
                j.angularZLimit = new SoftJointLimit { limit = 120f };
                var d = new JointDrive { positionSpring = 0f, positionDamper = 1.5f, maximumForce = 0.5f };
                j.slerpDrive = d; j.angularXDrive = d; j.angularYZDrive = d;
            }
            catch { }
        }

        // ---------------- Native NPC pain sounds
        public static void CachePain(NpcState s)
        {
            try
            {
                var sfx = s.Nav?.sfx;
                if (sfx == null) return;
                try { s.PainSrc = sfx._mouthSource; } catch { }
                var big = sfx.painBig; var small = sfx.painSmall;
                var src = (big != null && big.Length > 0) ? big : small;
                if (src != null && src.Length > 0)
                {
                    s.PainClips = new AudioClip[src.Length];
                    for (int i = 0; i < src.Length; i++) s.PainClips[i] = src[i];
                }
                if (s.PainSrc != null) Audio.CombatFoleyEngine.AdoptMixerGroup(s.PainSrc.outputAudioMixerGroup);
            }
            catch (Exception e) { MelonLogger.Warning("Pain cache failed: " + e.Message); }
        }

        /// The NPC's own scream, played the instant a bone breaks.
        public static void PainScream(NpcState s)
        {
            if (s == null || s.Dead || Time.time < s.NextPainT) return;
            s.NextPainT = Time.time + 0.45f;
            try
            {
                if (s.PainSrc != null && s.PainClips != null && s.PainClips.Length > 0)
                {
                    var c = s.PainClips[UnityEngine.Random.Range(0, s.PainClips.Length)];
                    if (c != null) { s.PainSrc.PlayOneShot(c, 1f); return; }
                }
                s.Nav?.sfx?.Pain(1f);
            }
            catch { }
        }

        public static Animator PlayerAnimator()
        {
            try { return Rig.avatar.animator; } catch { return null; }
        }

        // ---------------- Haptics (plain Unity XR – no SLZ dependency)
        public static void Haptic(bool left, float amp, float dur)
        {
            var d = InputDevices.GetDeviceAtXRNode(left ? XRNode.LeftHand : XRNode.RightHand);
            if (d.isValid) d.SendHapticImpulse(0, Mathf.Clamp01(amp), dur);
        }
    }
}

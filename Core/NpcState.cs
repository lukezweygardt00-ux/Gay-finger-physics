using System;
using System.Collections.Generic;
using Il2CppSLZ.Marrow.AI;
using Il2CppSLZ.Marrow.PuppetMasta;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace RealisticBrawl.Core
{
    [Flags]
    public enum Zone { None = 0, Nose = 1, Jaw = 2, Ribs = 4, LArm = 8, RArm = 16, LLeg = 32, RLeg = 64, Collarbone = 128, Neck = 256 }

    public enum Part { Other, Head, Chest, Pelvis, LUpperArm, LForearm, LHand, RUpperArm, RForearm, RHand, LThigh, LCalf, LFoot, RThigh, RCalf, RFoot }

    public enum Stance { Undecided, Flee, Fight }

    /// <summary>All cached per-NPC data. Built once on registration; nothing here calls GetComponent per frame.</summary>
    public class NpcState
    {
        public int Id;
        public AIBrain Brain;
        public PuppetMaster Puppet;
        public BehaviourBaseNav Nav;
        public Muscle[] Muscles;
        public Rigidbody[] Rbs;
        public Part[] Parts;
        public Vector3[] PrevVel;
        public float[] BaseMuscleW, BasePinW;
        public readonly Dictionary<Part, int> PartIndex = new();
        public readonly Dictionary<int, int> RbIdToIndex = new();
        public Transform Jaw;
        public Quaternion JawRest;
        public float Mass;

        // gameplay state
        public float MaxToughness, Toughness, Health = 1f;
        public Zone Broken;
        public Stance Stance;
        public float StaggerT, KoT, BraceT, ClutchT, WritheSeed, LastHitTime, RegenDelay;
        public Vector3 StaggerDir;
        public Part ClutchTarget;
        public bool Dead, Airborne;
        public float FallStartY, PeakFallSpeed, AirT, NextImpactT, LastFallTime;
        public Vector3 PrevComVel, HeadPrevVel;
        public float NextSlamT;
        // punch-knockout guard (read by Harmony patches)
        public float LastPunchTime = -99f, PlayerNearTime = -99f;
        public bool AllowUnpin, AllowKill, NeckBroken;
        public bool[] Limp;                 // per-muscle: limb permanently hangs limp
        public int HeldByPlayer;            // number of player hands currently gripping this NPC
        // native pain sounds, cached at registration
        public AudioSource PainSrc;
        public AudioClip[] PainClips;
        public float NextPainT;
        public SubBehaviourHealth HealthSub;
        // grab-wrench tracking (per hand: 0 = left, 1 = right)
        public float[] WrenchOver = new float[2], WrenchTwist = new float[2];
        public int[] WrenchIdx = { -1, -1 };
        public Vector3 FleeFrom, FleeDest;
        public float FleeSpeed;
        public float NextFleeRepath;
        public float JawWobble;
        public float NoseBleedUntil, JawDroolUntil, NextDripT;
        public GameObject Meter;
        public Transform MeterFill;

        public int Idx(Part p) => PartIndex.TryGetValue(p, out var i) ? i : -1;
        public Rigidbody Rb(Part p) { int i = Idx(p); return i >= 0 ? Rbs[i] : null; }
        public bool Valid => Brain != null && Puppet != null && Rbs != null && Rbs.Length > 0 && Rbs[0] != null;
        public bool Has(Zone z) => (Broken & z) != 0;
        public Vector3 Com
        {
            get { var p = Rb(Part.Pelvis); if (p == null) p = Rbs[0]; return p.worldCenterOfMass; }
        }
    }

    /// <summary>Registers NPCs on level load and periodically (not per-frame) to catch spawner/pool NPCs.</summary>
    public static class NpcRegistry
    {
        public static readonly List<NpcState> All = new();
        static readonly Dictionary<IntPtr, NpcState> _byBrain = new();
        static readonly Dictionary<int, NpcState> _byRbId = new();
        static readonly Dictionary<IntPtr, NpcState> _byPuppet = new(), _byHealth = new();
        static int _nextId;

        public static event Action<NpcState> OnRegistered;

        public static void Clear() { All.Clear(); _byBrain.Clear(); _byRbId.Clear(); _byPuppet.Clear(); _byHealth.Clear(); }

        public static bool TryGetByPuppet(PuppetMaster pm, out NpcState s)
        {
            s = null; if (pm == null) return false;
            return _byPuppet.TryGetValue(pm.Pointer, out s);
        }
        public static bool TryGetByHealth(SubBehaviourHealth h, out NpcState s)
        {
            s = null; if (h == null) return false;
            return _byHealth.TryGetValue(h.Pointer, out s);
        }
        public static bool TryGetByBrain(AIBrain b, out NpcState s)
        {
            s = null; if (b == null) return false;
            return _byBrain.TryGetValue(b.Pointer, out s);
        }

        public static bool TryGetByRigidbody(Rigidbody rb, out NpcState s, out int index)
        {
            s = null; index = -1;
            if (rb == null) return false;
            if (_byRbId.TryGetValue(rb.GetInstanceID(), out s)) { index = s.RbIdToIndex[rb.GetInstanceID()]; return true; }
            return false;
        }

        public static void Scan()
        {
            // purge destroyed
            for (int i = All.Count - 1; i >= 0; i--)
            {
                if (All[i].Valid) continue;
                var dead = All[i];
                if (dead.Meter) UnityEngine.Object.Destroy(dead.Meter);
                All.RemoveAt(i);
            }
            if (All.Count != _byBrain.Count) Reindex();

            foreach (var brain in GameApi.FindBrains())
            {
                if (brain == null || _byBrain.ContainsKey(brain.Pointer)) continue;
                var s = Build(brain);
                if (s == null) continue;
                All.Add(s);
                _byBrain[brain.Pointer] = s;
                _byPuppet[s.Puppet.Pointer] = s;
                if (s.HealthSub != null) _byHealth[s.HealthSub.Pointer] = s;
                foreach (var kv in s.RbIdToIndex) _byRbId[kv.Key] = s;
                OnRegistered?.Invoke(s);
            }
        }

        static void Reindex()
        {
            _byBrain.Clear(); _byRbId.Clear(); _byPuppet.Clear(); _byHealth.Clear();
            foreach (var s in All)
            {
                _byBrain[s.Brain.Pointer] = s;
                if (s.Puppet != null) _byPuppet[s.Puppet.Pointer] = s;
                if (s.HealthSub != null) _byHealth[s.HealthSub.Pointer] = s;
                foreach (var kv in s.RbIdToIndex) _byRbId[kv.Key] = s;
            }
        }

        static NpcState Build(AIBrain brain)
        {
            var pm = GameApi.GetPuppet(brain);
            if (pm == null) return null;
            var muscles = GameApi.GetMuscles(pm);
            if (muscles.Length == 0) return null;

            var s = new NpcState
            {
                Id = _nextId++, Brain = brain, Puppet = pm, Nav = GameApi.GetNav(brain), Muscles = muscles,
                Rbs = new Rigidbody[muscles.Length], Parts = new Part[muscles.Length], PrevVel = new Vector3[muscles.Length],
                BaseMuscleW = new float[muscles.Length], BasePinW = new float[muscles.Length],
                WritheSeed = UnityEngine.Random.value * 100f,
                Limp = new bool[muscles.Length],
            };
            try { s.HealthSub = s.Nav?.health; } catch { }
            GameApi.CachePain(s);

            Animator anim = brain.GetComponentInChildren<Animator>();
            var boneMap = new Dictionary<IntPtr, Part>();
            if (anim != null && anim.isHuman)
            {
                void Map(HumanBodyBones b, Part p) { var t = anim.GetBoneTransform(b); if (t) boneMap[t.Pointer] = p; }
                Map(HumanBodyBones.Head, Part.Head); Map(HumanBodyBones.Chest, Part.Chest); Map(HumanBodyBones.Spine, Part.Chest);
                Map(HumanBodyBones.Hips, Part.Pelvis);
                Map(HumanBodyBones.LeftUpperArm, Part.LUpperArm); Map(HumanBodyBones.LeftLowerArm, Part.LForearm); Map(HumanBodyBones.LeftHand, Part.LHand);
                Map(HumanBodyBones.RightUpperArm, Part.RUpperArm); Map(HumanBodyBones.RightLowerArm, Part.RForearm); Map(HumanBodyBones.RightHand, Part.RHand);
                Map(HumanBodyBones.LeftUpperLeg, Part.LThigh); Map(HumanBodyBones.LeftLowerLeg, Part.LCalf); Map(HumanBodyBones.LeftFoot, Part.LFoot);
                Map(HumanBodyBones.RightUpperLeg, Part.RThigh); Map(HumanBodyBones.RightLowerLeg, Part.RCalf); Map(HumanBodyBones.RightFoot, Part.RFoot);
                var jaw = anim.GetBoneTransform(HumanBodyBones.Jaw);
                if (jaw) { s.Jaw = jaw; s.JawRest = jaw.localRotation; }
            }

            for (int i = 0; i < muscles.Length; i++)
            {
                var m = muscles[i];
                var rb = GameApi.MuscleRb(m);
                s.Rbs[i] = rb;
                s.BaseMuscleW[i] = GameApi.GetMuscleWeight(m);
                s.BasePinW[i] = GameApi.GetPinWeight(m);
                if (rb == null) continue;
                s.Mass += rb.mass;
                s.RbIdToIndex[rb.GetInstanceID()] = i;
                var tgt = GameApi.MuscleTarget(m);
                Part p = tgt != null && boneMap.TryGetValue(tgt.Pointer, out var bp) ? bp : ClassifyByName(tgt ? tgt.name : rb.name);
                s.Parts[i] = p;
                if (p != Part.Other && !s.PartIndex.ContainsKey(p)) s.PartIndex[p] = i;
            }

            if (s.Jaw == null)
            {
                var head = s.Rb(Part.Head);
                if (head) foreach (var t in head.GetComponentsInChildren<Transform>())
                    if (t.name.IndexOf("jaw", StringComparison.OrdinalIgnoreCase) >= 0) { s.Jaw = t; s.JawRest = t.localRotation; break; }
            }
            return s;
        }

        static Part ClassifyByName(string n)
        {
            n = n.ToLowerInvariant();
            bool l = n.Contains("left") || n.EndsWith("_l") || n.EndsWith(".l") || n.StartsWith("l_") || n.Contains("_l_");
            if (n.Contains("head") || n.Contains("skull")) return Part.Head;
            if (n.Contains("pelvis") || n.Contains("hip")) return Part.Pelvis;
            if (n.Contains("chest") || n.Contains("spine") || n.Contains("torso")) return Part.Chest;
            if (n.Contains("hand") || n.Contains("wrist")) return l ? Part.LHand : Part.RHand;
            if (n.Contains("forearm") || n.Contains("lowerarm") || n.Contains("elbow")) return l ? Part.LForearm : Part.RForearm;
            if (n.Contains("arm") || n.Contains("shoulder")) return l ? Part.LUpperArm : Part.RUpperArm;
            if (n.Contains("foot") || n.Contains("ankle")) return l ? Part.LFoot : Part.RFoot;
            if (n.Contains("calf") || n.Contains("shin") || n.Contains("knee") || n.Contains("lowerleg")) return l ? Part.LCalf : Part.RCalf;
            if (n.Contains("thigh") || n.Contains("upleg") || n.Contains("upperleg")) return l ? Part.LThigh : Part.RThigh;
            return Part.Other;
        }
    }
}

using System.Collections.Generic;
using RealisticBrawl.Config;
using RealisticBrawl.Core;
using UnityEngine;

namespace RealisticBrawl.Effects
{
    /// <summary>Spatial registry of wet blood on surfaces; footprints query it.</summary>
    public static class BloodPoolTracker
    {
        public struct Pool { public Vector3 Pos; public float Radius; public float Wetness; public float Time; }
        const int Max = 96;
        const float CellSize = 1f;
        static readonly List<Pool> _pools = new(Max);
        static readonly Dictionary<long, List<int>> _grid = new();

        static long Key(int x, int z) => ((long)x << 32) ^ (uint)z;

        public static void Add(Vector3 pos, float radius, float wet = 1f)
        {
            if (_pools.Count >= Max) _pools.RemoveAt(0);
            _pools.Add(new Pool { Pos = pos, Radius = radius, Wetness = wet, Time = UnityEngine.Time.time });
            RebuildGrid();
        }

        static void RebuildGrid()
        {
            _grid.Clear();
            for (int i = 0; i < _pools.Count; i++)
            {
                var p = _pools[i];
                int r = Mathf.CeilToInt(p.Radius / CellSize);
                int cx = Mathf.FloorToInt(p.Pos.x / CellSize), cz = Mathf.FloorToInt(p.Pos.z / CellSize);
                for (int x = cx - r; x <= cx + r; x++)
                for (int z = cz - r; z <= cz + r; z++)
                {
                    long k = Key(x, z);
                    if (!_grid.TryGetValue(k, out var l)) _grid[k] = l = new List<int>(4);
                    l.Add(i);
                }
            }
        }

        /// Returns wetness (0 = dry) of blood at a point. Pools dry over ~3 minutes.
        public static float WetnessAt(Vector3 pos)
        {
            long k = Key(Mathf.FloorToInt(pos.x / CellSize), Mathf.FloorToInt(pos.z / CellSize));
            if (!_grid.TryGetValue(k, out var l)) return 0f;
            float best = 0f, now = Time.time;
            foreach (int i in l)
            {
                var p = _pools[i];
                if (Mathf.Abs(p.Pos.y - pos.y) > 0.35f) continue;
                if ((new Vector2(p.Pos.x - pos.x, p.Pos.z - pos.z)).sqrMagnitude > p.Radius * p.Radius) continue;
                best = Mathf.Max(best, p.Wetness * Mathf.Clamp01(1f - (now - p.Time) / 180f));
            }
            return best;
        }

        public static void Clear() { _pools.Clear(); _grid.Clear(); }
    }

    /// <summary>Blood splatters, droplet mist, facial bleeding, and player knuckle bruising/blood.</summary>
    public static class PunchBloodAndFists
    {
        static DecalPool _splats, _drips, _face;
        static readonly HashSet<int> _npcColliders = new(), _envColliders = new();
        static ParticleSystem _mist;
        static int _envMask;

        // fists
        class Fist
        {
            public Transform Bone; public float Bruise, Blood; public int Hits;
            public Material BruiseMat, BloodMat;
            public Transform[] Bruises = new Transform[3], Bloods = new Transform[3];
            public float LastShake; public Vector3 PrevPos;
        }
        static readonly Fist[] _fists = { new Fist(), new Fist() };

        public static void Init()
        {
            _envMask = ~LayerMask.GetMask("Player", "Feet", "NoCollide", "Socket", "EnemyColliders");
            _splats = new DecalPool("blood", 80, DecalFactory.BloodMat);
            _drips = new DecalPool("drip", 30, DecalFactory.DripMat);
            _face = new DecalPool("face", 48, DecalFactory.BloodMat);
            BuildMist();
            ModConfig.OnClearBloodRequested += ClearFists;
        }

        static void BuildMist()
        {
            var go = new GameObject("RB_BloodMist");
            Object.DontDestroyOnLoad(go);
            _mist = go.AddComponent<ParticleSystem>();
            _mist.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = _mist.main;
            main.playOnAwake = false; main.loop = false; main.maxParticles = 400;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.4f, 0.9f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.6f, 2.8f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.006f, 0.022f);
            main.startColor = new Color(0.45f, 0.02f, 0.03f, 0.95f);
            main.gravityModifier = 1.0f;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            var em = _mist.emission; em.enabled = false;
            var col = _mist.collision; col.enabled = true; col.type = ParticleSystemCollisionType.World; col.bounce = 0f;
            var r = go.GetComponent<ParticleSystemRenderer>();
            r.sharedMaterial = DecalFactory.MakeMat(DecalFactory.BloodSplat, Color.white);
        }

        public static void Mist(Vector3 pos, Vector3 dir, int count)
        {
            if (!ModConfig.PunchBloodEnabled || _mist == null) return;
            var ep = new ParticleSystem.EmitParams();
            for (int i = 0; i < count; i++)
            {
                ep.position = pos;
                ep.velocity = (dir.normalized + Random.insideUnitSphere * 0.7f) * Random.Range(0.8f, 3f);
                _mist.Emit(ep, 1);
            }
        }

        /// True for any collider that belongs to an NPC (muscle, accessory, hair, mesh collider...). Decals must
        /// never be stuck to these: that is what produced the giant dark blotch over Ford's face.
        public static bool IsNpcCollider(Collider c)
        {
            if (c == null) return false;
            int id = c.GetInstanceID();
            if (_npcColliders.Contains(id)) return true;
            if (_envColliders.Contains(id)) return false;
            bool npc = false;
            try
            {
                var rb = c.attachedRigidbody;
                npc = (rb != null && NpcRegistry.TryGetByRigidbody(rb, out _, out _)) || c.GetComponentInParent<Il2CppSLZ.Marrow.AI.AIBrain>() != null;
            }
            catch { }
            if (npc) _npcColliders.Add(id); else _envColliders.Add(id);
            return npc;
        }

        /// Splat on the nearest surface along dir (falls back to straight down) and register a floor pool.
        public static void Splatter(Vector3 from, Vector3 dir, float size, float maxDist = 2.5f)
        {
            if (!ModConfig.PunchBloodEnabled) return;
            if (dir.sqrMagnitude < 1e-4f) dir = Vector3.down;
            if (!UnityEngine.Physics.Raycast(from, dir.normalized, out var hit, maxDist, _envMask, QueryTriggerInteraction.Ignore) &&
                !UnityEngine.Physics.Raycast(from, Vector3.down, out hit, 3f, _envMask, QueryTriggerInteraction.Ignore)) return;
            if (IsNpcCollider(hit.collider)) return;   // never decal onto an NPC body
            SplatAt(hit, size);
        }

        public static void SplatAt(RaycastHit hit, float size)
        {
            if (!ModConfig.PunchBloodEnabled || size <= 0f) return;
            if (IsNpcCollider(hit.collider)) return;
            Transform parent = hit.rigidbody != null && !hit.rigidbody.isKinematic ? hit.rigidbody.transform : null;
            float s = size * Random.Range(0.8f, 1.25f);
            _splats.Place(hit.point, hit.normal, Vector3.ProjectOnPlane(Random.onUnitSphere, hit.normal), s, s, 0.0035f, parent);
            if (Vector3.Dot(hit.normal, Vector3.up) > 0.7f) BloodPoolTracker.Add(hit.point, s * 0.45f, 1f);
        }

        /// Small, accurately placed facial blood: nose / lip / cheek / mouth, 4-7 cm, parented to the head.
        /// strike = direction the fist travelled; blood01 = how hard the hit was (0..1).
        public static void FaceBlood(NpcState s, Rigidbody head, Vector3 strike, float blood01)
        {
            if (!ModConfig.PunchBloodEnabled || head == null || _face == null) return;
            Transform h = head.transform;
            Vector3 f = h.forward, u = h.up, r = h.right;
            Vector3 d = strike.sqrMagnitude > 1e-4f ? strike.normalized : -f;
            float side = Vector3.Dot(d, r), lift = Vector3.Dot(d, u), front = Vector3.Dot(-d, f);

            Vector3 at; string zone;
            if (s.Has(Zone.Nose) || (front > 0.55f && Mathf.Abs(side) < 0.5f && lift < 0.35f)) { at = head.position + f * 0.095f - u * 0.025f; zone = "nose"; }
            else if (lift > 0.4f) { at = head.position + f * 0.085f - u * 0.075f; zone = "lip"; }
            else if (side > 0.35f)  { at = head.position + f * 0.07f + r * 0.065f - u * 0.03f; zone = "cheek"; }
            else if (side < -0.35f) { at = head.position + f * 0.07f - r * 0.065f - u * 0.03f; zone = "cheek"; }
            else { at = head.position + f * 0.09f - u * 0.065f; zone = "mouth"; }

            float size = Mathf.Lerp(0.04f, 0.07f, Mathf.Clamp01(blood01));
            Vector3 jitter = (r * Random.Range(-0.012f, 0.012f)) + (u * Random.Range(-0.012f, 0.012f));
            _face.Place(at + jitter, f, u, size, size, 0.002f, h, 36);
        }

        /// Blood proportional to a body/head punch: small mist always scales with force; floor spatter only on heavy hits.
        public static void PunchBlood(NpcState s, Part part, Vector3 at, Vector3 strike, float units)
        {
            if (!ModConfig.PunchBloodEnabled) return;
            float b = Mathf.Clamp01(units / 1.2f);
            if (part == Part.Head)
            {
                if (units > 0.45f) { Mist(at, strike, (int)(2 + b * 8)); FaceBlood(s, s.Rb(Part.Head), strike, b); }
                if (units > 1.0f) Splatter(at, strike, Mathf.Lerp(0.06f, 0.12f, b), 2f);
            }
            else if (part == Part.Chest || part == Part.Pelvis)
            {
                if (units > 0.8f) Mist(at, strike, (int)(1 + b * 4));
                if (units > 1.1f) Splatter(at, strike, 0.05f, 1.5f);
            }
            else if (units > 1.0f) Mist(at, strike, 2);
        }

        /// Small drip mark under the face (nose bleed / broken-jaw drool).
        public static void Drip(Vector3 from)
        {
            if (!ModConfig.PunchBloodEnabled) return;
            if (!UnityEngine.Physics.Raycast(from, Vector3.down, out var hit, 2.2f, _envMask, QueryTriggerInteraction.Ignore)) return;
            if (IsNpcCollider(hit.collider)) return;
            float s = Random.Range(0.04f, 0.08f);
            _drips.Place(hit.point, hit.normal, Vector3.ProjectOnPlane(Random.onUnitSphere, hit.normal), s, s, 0.003f, null);
            BloodPoolTracker.Add(hit.point, 0.06f, 0.6f);
            var ep = new ParticleSystem.EmitParams { position = from, velocity = Vector3.down * 0.3f };
            if (_mist) _mist.Emit(ep, 1);
        }

        /// Per-frame (cheap) facial bleeding tick for every NPC.
        public static void TickFaces(NpcState s)
        {
            if (!ModConfig.PunchBloodEnabled) return;
            float now = Time.time;
            if (now < s.NextDripT) return;
            bool nose = now < s.NoseBleedUntil, jaw = now < s.JawDroolUntil;
            if (!nose && !jaw) return;
            var head = s.Rb(Part.Head);
            if (head == null) return;
            s.NextDripT = now + Random.Range(jaw ? 0.6f : 0.9f, jaw ? 1.4f : 2.2f);
            Vector3 face = head.position + head.transform.forward * 0.09f - head.transform.up * (jaw ? 0.09f : 0.03f);
            Drip(face);
        }

        // ------------------------------------------------------------ Player fists
        public static void OnAvatarChanged()
        {
            var anim = GameApi.PlayerAnimator();
            for (int h = 0; h < 2; h++)
            {
                var f = _fists[h];
                f.Bone = anim ? anim.GetBoneTransform(h == 0 ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand) : null;
                if (f.Bone == null) continue;
                f.BruiseMat ??= new Material(DecalFactory.BruiseMat);
                f.BloodMat ??= new Material(DecalFactory.BloodMat);
                for (int i = 0; i < 3; i++)
                {
                    if (f.Bruises[i] == null) f.Bruises[i] = MakeFistDecal(f.BruiseMat, "bruise");
                    if (f.Bloods[i] == null) f.Bloods[i] = MakeFistDecal(f.BloodMat, "fistblood");
                    PlaceOnKnuckles(f.Bruises[i], f.Bone, i, h == 0, 0.004f);
                    PlaceOnKnuckles(f.Bloods[i], f.Bone, i, h == 0, 0.005f);
                }
                Refresh(f);
            }
        }

        static Transform MakeFistDecal(Material m, string n)
        {
            var go = new GameObject("rb_" + n);
            go.AddComponent<MeshFilter>().sharedMesh = DecalFactory.Quad;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = m;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go.transform;
        }

        /// Knuckle row sits forward of the wrist bone on the back of the hand.
        static void PlaceOnKnuckles(Transform d, Transform hand, int i, bool left, float lift)
        {
            d.SetParent(hand, false);
            float side = (i - 1) * 0.022f;
            Vector3 fwd = hand.forward, up = hand.up, right = left ? -hand.right : hand.right;
            d.position = hand.position + fwd * 0.075f + right * side + up * (0.025f + lift);
            d.rotation = Quaternion.LookRotation(-up, fwd);
            d.localScale = Vector3.one;
            var ls = d.lossyScale;
            float sz = 0.03f;
            d.localScale = new Vector3(sz / ls.x, sz / ls.y, 1f);
        }

        public static void RegisterKnuckleHit(bool left, float force01, bool drewBlood)
        {
            if (!ModConfig.FistBloodEnabled) return;
            var f = _fists[left ? 0 : 1];
            f.Hits++;
            f.Bruise = Mathf.Clamp01(f.Bruise + 0.06f * (0.5f + force01));
            if (drewBlood) f.Blood = Mathf.Clamp01(f.Blood + 0.18f);
            Refresh(f);
        }

        /// Fades blood slowly over time and faster when the hand is shaken hard.
        public static void TickFists(float dt)
        {
            for (int h = 0; h < 2; h++)
            {
                var f = _fists[h];
                if (f.Bone == null) continue;
                Vector3 p = f.Bone.position;
                float speed = (p - f.PrevPos).magnitude / Mathf.Max(dt, 1e-4f);
                f.PrevPos = p;
                float fade = dt / 240f + (speed > 4.5f ? dt * 0.08f : 0f);
                if (f.Blood > 0f) { f.Blood = Mathf.Max(0f, f.Blood - fade); Refresh(f); }
                if (f.Bruise > 0f) f.Bruise = Mathf.Max(0f, f.Bruise - dt / 900f);
            }
        }

        static void Refresh(Fist f)
        {
            if (f.BruiseMat == null) return;
            bool on = ModConfig.FistBloodEnabled;
            var c = f.BruiseMat.color; c.a = on ? f.Bruise : 0f; f.BruiseMat.color = c;
            if (f.BruiseMat.HasProperty("_BaseColor")) f.BruiseMat.SetColor("_BaseColor", c);
            var b = f.BloodMat.color; b.a = on ? f.Blood : 0f; f.BloodMat.color = b;
            if (f.BloodMat.HasProperty("_BaseColor")) f.BloodMat.SetColor("_BaseColor", b);
            for (int i = 0; i < 3; i++)
            {
                if (f.Bruises[i]) f.Bruises[i].gameObject.SetActive(on && f.Bruise > 0.02f && i < 1 + f.Hits / 4);
                if (f.Bloods[i]) f.Bloods[i].gameObject.SetActive(on && f.Blood > 0.02f && i < 1 + (int)(f.Blood * 3));
            }
        }

        static void ClearFists()
        {
            foreach (var f in _fists) { f.Blood = 0; f.Bruise = 0; f.Hits = 0; Refresh(f); }
        }

        public static void ClearWorld()
        {
            _splats?.ClearAll(); _drips?.ClearAll(); _face?.ClearAll();
            _npcColliders.Clear(); _envColliders.Clear();
            BloodPoolTracker.Clear();
        }
    }
}

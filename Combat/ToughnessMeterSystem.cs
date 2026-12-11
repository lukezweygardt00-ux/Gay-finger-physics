using RealisticBrawl.Config;
using RealisticBrawl.Core;
using RealisticBrawl.Effects;
using UnityEngine;

namespace RealisticBrawl.Combat
{
    /// <summary>
    /// ~10 solid punches to KO a standard human. Punch value is derived from the player's hand speed
    /// relative to the struck body part, so weak taps do nothing. Punch-amplifier mods (PunchingRevised,
    /// strong avatars) are detected by comparing the NPC's actual velocity change with what the hand speed
    /// alone could produce: the launch is left untouched, and only the toughness damage is shaped by the
    /// configurable degradation curve.
    /// </summary>
    public static class ToughnessMeterSystem
    {
        public const float SolidPunchSpeed = 5.0f;  // m/s relative hand speed that counts as "1 solid punch"
        public const float TapSpeed = 2.4f;         // below this, nothing happens beyond a flinch
        static Camera _cam;

        public static void SetupNpc(NpcState s)
        {
            float massF = Mathf.Clamp(s.Mass / 75f, 0.45f, 2.2f);
            string n = s.Brain.name.ToLowerInvariant();
            float arche = 1f;
            if (n.Contains("crablet") || n.Contains("skeleton") || n.Contains("fordearly")) arche = 0.5f;
            else if (n.Contains("heavy") || n.Contains("omni") || n.Contains("armor") || n.Contains("brute")) arche = 1.6f;
            float hpF = Mathf.Clamp(Mathf.Sqrt(Mathf.Max(0.1f, GameApi.GetMaxHealth(s.Brain))), 0.7f, 1.5f);
            s.MaxToughness = 10f * massF * arche * Mathf.Lerp(1f, hpF, 0.35f) * ModConfig.ToughnessMultiplier;
            s.MaxToughness = Mathf.Clamp(s.MaxToughness, 4f, 24f);
            s.Toughness = s.MaxToughness;
            s.Health = 1f;
            BuildMeter(s);
        }

        /// Converts a strike into toughness damage. Returns the damage dealt in "punch units".
        public static float ComputePunchUnits(float relHandSpeed, float npcDeltaV, Part part, NpcState s)
        {
            if (relHandSpeed < TapSpeed) return 0f;
            float baseUnits = Mathf.Clamp((relHandSpeed - TapSpeed) / (SolidPunchSpeed - TapSpeed), 0f, 1.6f);

            // amplifier detection: an unmodded hit at speed v gives roughly v*0.55 dv on a ~5 kg limb segment
            float expected = Mathf.Max(0.5f, relHandSpeed * 0.55f);
            float amp = npcDeltaV / expected;
            if (amp > 1.5f)
            {
                // degradation curve: 0 = amplified punches count like normal punches, 1 = full extra damage
                float extra = Mathf.Log(amp, 2f) * ModConfig.PunchAmplifierDegradation;
                baseUnits *= 1f + Mathf.Clamp(extra, 0f, 2.0f);
            }

            float zone = part switch
            {
                Part.Head => 1.3f,
                Part.Chest => s.Has(Zone.Ribs) ? 1.7f : 0.85f,
                Part.Pelvis => 0.6f,
                _ => 0.35f,
            };
            return baseUnits * zone;
        }

        public const float MaxUnitsPerPunch = 1.2f;   // a single hit can never remove more than ~1/9 of a standard bar

        /// A punch/kick: loss per hit is clamped no matter how much PunchingRevised amplified the launch,
        /// so a standard human always needs ~10 solid hits.
        public static bool ApplyPunch(NpcState s, float units) => ApplyUnits(s, Mathf.Min(units, MaxUnitsPerPunch));

        /// Returns true when this hit knocks the NPC out.
        public static bool ApplyUnits(NpcState s, float units)
        {
            if (units <= 0f || s.Dead) return false;
            s.LastHitTime = Time.time;
            s.RegenDelay = 6f;
            s.Toughness -= units;
            UpdateMeter(s);
            if (s.Toughness > 0f || s.KoT > 0f) return false;
            s.AllowUnpin = true;
            Knockout(s, Random.Range(9f, 16f));
            return true;
        }

        public static void Knockout(NpcState s, float seconds)
        {
            s.KoT = Mathf.Max(s.KoT, seconds);
            s.Toughness = 0f;
            UpdateMeter(s);
        }

        public static void Tick(NpcState s, float dt)
        {
            if (s.Dead) return;
            if (s.KoT > 0f)
            {
                s.KoT -= dt;
                if (s.KoT <= 0f) { s.Toughness = s.MaxToughness * 0.4f; s.AllowUnpin = false; UpdateMeter(s); }
                return;
            }
            if (s.RegenDelay > 0f) { s.RegenDelay -= dt; return; }
            if (s.Toughness < s.MaxToughness)
            {
                s.Toughness = Mathf.Min(s.MaxToughness, s.Toughness + s.MaxToughness * 0.02f * dt);
                UpdateMeter(s);
            }
        }

        // ------------------------------------------------ world-space meter
        static void BuildMeter(NpcState s)
        {
            var root = new GameObject("rb_meter");
            var bg = Bar(root.transform, DecalFactory.MeterBgMat, 0.42f, 0.05f);
            var fillPivot = new GameObject("fillPivot").transform;
            fillPivot.SetParent(root.transform, false);
            fillPivot.localPosition = new Vector3(-0.2f, 0, -0.001f);
            var fill = Bar(fillPivot, DecalFactory.MeterFillMat, 0.4f, 0.032f);
            fill.localPosition = new Vector3(0.2f, 0, 0);
            s.Meter = root; s.MeterFill = fillPivot;
            root.SetActive(false);
        }

        static Transform Bar(Transform parent, Material m, float w, float h)
        {
            var go = new GameObject("bar");
            go.transform.SetParent(parent, false);
            go.transform.localScale = new Vector3(w, h, 1);
            go.AddComponent<MeshFilter>().sharedMesh = DecalFactory.Quad;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = m;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return go.transform;
        }

        static void UpdateMeter(NpcState s)
        {
            if (s.MeterFill == null) return;
            float f = Mathf.Clamp01(s.Toughness / Mathf.Max(0.01f, s.MaxToughness));
            s.MeterFill.localScale = new Vector3(Mathf.Max(0.001f, f), 1, 1);
        }

        public static void OnLevelLoaded() => _cam = Camera.main;

        /// LateUpdate: position over the head and billboard to the camera. Hidden when full or disabled.
        public static void LateTick(NpcState s)
        {
            if (s.Meter == null) return;
            bool show = ModConfig.ShowToughnessMeter && !s.Dead && s.Toughness < s.MaxToughness - 0.01f && Time.time - s.LastHitTime < 12f;
            if (s.Meter.activeSelf != show) s.Meter.SetActive(show);
            if (!show) return;
            var head = s.Rb(Part.Head);
            if (head == null) return;
            if (_cam == null) _cam = Camera.main;
            s.Meter.transform.position = head.position + Vector3.up * 0.35f;
            if (_cam) s.Meter.transform.rotation = Quaternion.LookRotation(s.Meter.transform.position - _cam.transform.position);
        }
    }
}

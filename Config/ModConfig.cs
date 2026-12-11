using System;
using BoneLib.BoneMenu;
using MelonLoader;
using UnityEngine;

namespace RealisticBrawl.Config
{
    /// <summary>MelonPreferences-backed settings mirrored into a BoneMenu page.</summary>
    public static class ModConfig
    {
        static MelonPreferences_Category _cat;
        static MelonPreferences_Entry<bool> _enabled, _showMeter, _fallEnabled, _bonesEnabled, _holesEnabled, _blood, _footprints, _fists, _shake;
        static MelonPreferences_Entry<float> _tough, _ampDeg, _euphoria, _fallMul, _flee, _boneDiff, _volume, _shakeAmt;
        static MelonPreferences_Entry<int> _maxHoles;

        public static bool Enabled => _enabled.Value;
        public static float ToughnessMultiplier => _tough.Value;
        public static float PunchAmplifierDegradation => _ampDeg.Value;
        public static bool ShowToughnessMeter => _showMeter.Value;
        public static float EuphoriaIntensity => _euphoria.Value;
        public static bool FallImpactEnabled => _fallEnabled.Value;
        public static float FallDamageMultiplier => _fallMul.Value;
        public static float FleeChance => _flee.Value;
        public static bool BoneBreakingEnabled => _bonesEnabled.Value;
        public static float BoneBreakDifficulty => _boneDiff.Value;
        public static bool BulletHolesEnabled => _holesEnabled.Value;
        public static int MaxBulletHoles => _maxHoles.Value;
        public static bool PunchBloodEnabled => _blood.Value;
        public static bool FootprintsEnabled => _footprints.Value;
        public static bool FistBloodEnabled => _fists.Value;
        public static float AudioVolume => _volume.Value;
        public static bool ScreenShakeEnabled => _shake.Value;
        public static float ScreenShakeStrength => _shakeAmt.Value;

        public static event Action OnClearBloodRequested;

        public static void Init()
        {
            _cat = MelonPreferences.CreateCategory("RealisticBrawl", "Realistic Brawl & Euphoria");
            _enabled = _cat.CreateEntry("Enabled", true);
            _tough = _cat.CreateEntry("ToughnessMultiplier", 1.0f);
            _ampDeg = _cat.CreateEntry("PunchAmplifierDegradation", 0.55f);
            _showMeter = _cat.CreateEntry("ShowToughnessMeter", true);
            _euphoria = _cat.CreateEntry("EuphoriaIntensity", 1.0f);
            _fallEnabled = _cat.CreateEntry("FallImpactEnabled", true);
            _fallMul = _cat.CreateEntry("FallDamageMultiplier", 1.0f);
            _flee = _cat.CreateEntry("FleeChance", 0.75f);
            _bonesEnabled = _cat.CreateEntry("BoneBreakingEnabled", true);
            _boneDiff = _cat.CreateEntry("BoneBreakDifficulty", 1.0f);
            _holesEnabled = _cat.CreateEntry("BulletHolesEnabled", true);
            _maxHoles = _cat.CreateEntry("MaxBulletHoles", 150);
            _blood = _cat.CreateEntry("PunchBlood", true);
            _footprints = _cat.CreateEntry("BloodyFootprints", true);
            _fists = _cat.CreateEntry("FistBruising", true);
            _volume = _cat.CreateEntry("AudioVolume", 1.0f);
            _shake = _cat.CreateEntry("PunchScreenShake", true);
            _shakeAmt = _cat.CreateEntry("PunchScreenShakeStrength", 1.0f);
        }

        public static void BuildMenu()
        {
            Page p = Page.Root.CreatePage("Realistic Brawl & Euphoria", new Color(0.85f, 0.1f, 0.1f));
            p.CreateBool("Mod Enabled", Color.white, _enabled.Value, v => Save(_enabled, v));
            p.CreateFloat("NPC Toughness Multiplier", Color.yellow, _tough.Value, 0.1f, 0.2f, 5f, v => Save(_tough, v));
            p.CreateFloat("Punch Amplifier Degradation", Color.yellow, _ampDeg.Value, 0.05f, 0f, 1f, v => Save(_ampDeg, v));
            p.CreateBool("Show Toughness Meter", Color.yellow, _showMeter.Value, v => Save(_showMeter, v));
            p.CreateFloat("Euphoria Physics Intensity", Color.cyan, _euphoria.Value, 0.1f, 0f, 2f, v => Save(_euphoria, v));
            p.CreateBool("Fall Impact & Fall Damage", Color.cyan, _fallEnabled.Value, v => Save(_fallEnabled, v));
            p.CreateFloat("Fall Damage Multiplier", Color.cyan, _fallMul.Value, 0.1f, 0f, 3f, v => Save(_fallMul, v));
            p.CreateFloat("Flee Chance", Color.green, _flee.Value, 0.05f, 0f, 1f, v => Save(_flee, v));
            p.CreateBool("Bone Breaking Enabled", Color.red, _bonesEnabled.Value, v => Save(_bonesEnabled, v));
            p.CreateFloat("Bone Break Difficulty", Color.red, _boneDiff.Value, 0.1f, 0.2f, 3f, v => Save(_boneDiff, v));
            p.CreateBool("Bullet Holes Enabled", Color.gray, _holesEnabled.Value, v => Save(_holesEnabled, v));
            p.CreateInt("Max Bullet Holes", Color.gray, _maxHoles.Value, 10, 10, 400, v => Save(_maxHoles, v));
            p.CreateBool("Bloody Noses & Punch Blood", Color.red, _blood.Value, v => Save(_blood, v));
            p.CreateBool("Bloody Footprints Enabled", Color.red, _footprints.Value, v => Save(_footprints, v));
            p.CreateBool("Player Fist Bruising & Blood", Color.red, _fists.Value, v => Save(_fists, v));
            p.CreateFunction("Clear Fist Blood & Footprints", Color.white, () => OnClearBloodRequested?.Invoke());
            p.CreateBool("Punch Screen Shake", Color.magenta, _shake.Value, v => Save(_shake, v));
            p.CreateFloat("Screen Shake Strength", Color.magenta, _shakeAmt.Value, 0.1f, 0f, 2f, v => Save(_shakeAmt, v));
            p.CreateFloat("Audio Volume", Color.white, _volume.Value, 0.05f, 0f, 1.5f, v => Save(_volume, v));
        }

        static void Save<T>(MelonPreferences_Entry<T> e, T v) { e.Value = v; _cat.SaveToFile(false); }
    }
}

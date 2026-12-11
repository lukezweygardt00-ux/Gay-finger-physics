using RealisticBrawl.Config;
using UnityEngine;

namespace RealisticBrawl.Effects
{
    /// <summary>
    /// VR-safe punch micro-shake: ~2 mm positional + 0.5 deg rotational impulse that decays over 50 ms.
    /// Applied as a tiny offset on the head camera in LateUpdate and removed again next frame (only if the pose
    /// is still ours, so tracking never gets a permanent drift). Strength is scaled by the BoneMenu slider.
    /// </summary>
    public static class ScreenShake
    {
        const float Duration = 0.05f;
        const float MaxPos = 0.0025f;   // 2.5 mm hard ceiling
        const float MaxDeg = 0.5f;      // 0.5 degree hard ceiling

        static float _t = 99f, _amp;
        static Vector3 _axisPos, _axisRot;
        static Camera _cam;
        static Vector3 _appliedPos, _afterPos; static Quaternion _afterRot, _appliedRot = Quaternion.identity;
        static bool _applied;

        public static void Kick(float force01)
        {
            if (!ModConfig.ScreenShakeEnabled) return;
            _amp = Mathf.Clamp01(force01) * Mathf.Clamp(ModConfig.ScreenShakeStrength, 0f, 2f);
            if (_amp <= 0.01f) return;
            _t = 0f;
            _axisPos = Random.onUnitSphere; _axisRot = Random.onUnitSphere;
        }

        public static void Undo()
        {
            if (!_applied) return;
            _applied = false;
            if (_cam == null) return;
            var tr = _cam.transform;
            // only undo if nothing else rewrote the pose since we applied it
            if ((tr.position - _afterPos).sqrMagnitude < 1e-10f) tr.position -= _appliedPos;
            if (Quaternion.Angle(tr.rotation, _afterRot) < 0.001f) tr.rotation = Quaternion.Inverse(_appliedRot) * tr.rotation;
        }

        public static void Apply(float dt)
        {
            if (_t >= Duration) return;
            if (_cam == null) _cam = Camera.main;
            if (_cam == null) return;
            _t += dt;
            float k = 1f - Mathf.Clamp01(_t / Duration);
            k *= k;                                           // fast decay
            float a = _amp * k;
            _appliedPos = _axisPos * (MaxPos * a);
            _appliedRot = Quaternion.Euler(_axisRot * (MaxDeg * a));
            var tr = _cam.transform;
            tr.position += _appliedPos;
            tr.rotation = _appliedRot * tr.rotation;
            _afterPos = tr.position; _afterRot = tr.rotation;
            _applied = true;
        }
    }
}

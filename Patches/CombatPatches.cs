using System;
using HarmonyLib;
using Il2CppSLZ.Marrow.PuppetMasta;
using RealisticBrawl.AI;
using RealisticBrawl.Config;
using RealisticBrawl.Core;
using RealisticBrawl.Effects;
using MelonLoader;
using UnityEngine;

namespace RealisticBrawl.Patches
{
    /// <summary>
    /// Makes the toughness meter authoritative for PLAYER-PUNCH knockouts. While an NPC still has Toughness, a
    /// punch (player limb recently near it / just struck it) cannot:
    ///   - push its BehaviourPuppet into Unpinned (vanilla/PunchingRevised knockout),
    ///   - kill it through PuppetMaster.Kill,
    ///   - hurt it through SubBehaviourHealth.TakeDamage with a Blunt attack.
    /// Guns, explosions, falls, throws, being held by the player, and the mod's own knockouts are never blocked.
    /// Every patch is applied independently inside try/catch so a game update only disables that one patch.
    /// (BONELAB's global Health.TAKEDAMAGE is the PLAYER's health, so it is deliberately not patched: NPC damage
    /// goes through SubBehaviourHealth.)
    /// </summary>
    public static class CombatPatches
    {
        const float NearWindow = 0.35f, PunchWindow = 0.5f;

        public static bool GuardActive(NpcState s)
        {
            if (s == null || s.Dead || !s.Valid) return false;
            if (!ModConfig.Enabled) return false;
            if (s.Toughness <= 0f || s.KoT > 0f || s.AllowUnpin || s.AllowKill) return false;
            if (s.Airborne || s.HeldByPlayer > 0) return false;                  // throws / falls / manhandling are legit
            float now = Time.time;
            if (now - s.LastFallTime < 1.0f) return false;
            return now - s.PlayerNearTime < NearWindow || now - s.LastPunchTime < PunchWindow;
        }

        public static void Apply(HarmonyLib.Harmony h)
        {
            Try(h, "BehaviourPuppet.SetState", () => typeof(BehaviourPuppet).GetMethod("SetState", new[] { typeof(BehaviourPuppet.State) }), nameof(SetStatePrefix));
            Try(h, "BehaviourPuppet.Unpin", () => typeof(BehaviourPuppet).GetMethod("Unpin", Type.EmptyTypes), nameof(UnpinPrefix));
            Try(h, "PuppetMaster.Kill()", () => typeof(PuppetMaster).GetMethod("Kill", Type.EmptyTypes), nameof(KillPrefix));
            Try(h, "PuppetMaster.Kill(StateSettings)", () => typeof(PuppetMaster).GetMethod("Kill", new[] { typeof(PuppetMaster.StateSettings) }), nameof(KillPrefix));
            Try(h, "SubBehaviourHealth.TakeDamage", () => typeof(SubBehaviourHealth).GetMethod("TakeDamage", new[] { typeof(int), typeof(Il2CppSLZ.Marrow.Combat.Attack) }),
                nameof(TakeDamagePrefix), nameof(TakeDamagePostfix));
        }

        static void Try(HarmonyLib.Harmony h, string label, Func<System.Reflection.MethodInfo> original, string prefix, string postfix = null)
        {
            try
            {
                var orig = original();
                if (orig == null) { MelonLogger.Warning($"[RB] Patch skipped, method not found: {label}"); return; }
                var pre = prefix != null ? new HarmonyMethod(typeof(CombatPatches).GetMethod(prefix)) : null;
                var post = postfix != null ? new HarmonyMethod(typeof(CombatPatches).GetMethod(postfix)) : null;
                h.Patch(orig, pre, post);
                MelonLogger.Msg($"[RB] Patched {label}");
            }
            catch (Exception e) { MelonLogger.Warning($"[RB] Patch failed ({label}): {e.Message}"); }
        }

        // ---------------------------------------------------------------- prefixes / postfixes
        public static bool SetStatePrefix(BehaviourPuppet __instance, BehaviourPuppet.State __0)
        {
            try
            {
                if (__0 != BehaviourPuppet.State.Unpinned) return true;
                if (NpcRegistry.TryGetByPuppet(__instance.puppetMaster, out var s) && GuardActive(s)) return false;
            }
            catch { }
            return true;
        }

        public static bool UnpinPrefix(BehaviourPuppet __instance)
        {
            try { if (NpcRegistry.TryGetByPuppet(__instance.puppetMaster, out var s) && GuardActive(s)) return false; }
            catch { }
            return true;
        }

        public static bool KillPrefix(PuppetMaster __instance)
        {
            try { if (NpcRegistry.TryGetByPuppet(__instance, out var s) && GuardActive(s)) return false; }
            catch { }
            return true;
        }

        public static bool TakeDamagePrefix(SubBehaviourHealth __instance, Il2CppSLZ.Marrow.Combat.Attack __1, ref float __result)
        {
            try
            {
                if (__1.attackType == Il2CppSLZ.Marrow.Data.AttackType.Blunt && NpcRegistry.TryGetByHealth(__instance, out var s) && GuardActive(s))
                {
                    __result = 0f;
                    return false;
                }
            }
            catch { }
            return true;
        }

        /// Any damage the NPC's health reports counts as provocation, so the 75/25 roll fires reliably (guns too).
        public static void TakeDamagePostfix(SubBehaviourHealth __instance, float __result)
        {
            try
            {
                if (__result > 0f && NpcRegistry.TryGetByHealth(__instance, out var s)) FightOrFlightProxy.Provoke(s);
            }
            catch { }
        }
    }
}

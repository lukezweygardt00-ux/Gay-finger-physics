# Realistic Brawl & Euphoria (BONELAB, Quest 2)

MelonLoader 0.6.x Il2Cpp code mod: Euphoria-style active ragdolls, fall impacts, 75/25 fight-or-flight,
a ~10-punch toughness meter, bone breaks with procedural cracking foley, bullet holes, punch blood
and foot-angle-accurate bloody footprints. All textures and audio are generated in code at startup, so it
ships as one small DLL with no asset bundles.

## How it works
- **Impact router (`CoreMod.cs`)**: every physics step compares each NPC muscle's velocity with the last step.
  A big change near a player hand/foot is a punch/kick; a head touching static geometry is a slam; a pelvis
  landing after a drop is a fall. It never patches or edits impulses, so **PunchingRevised, Better Physics,
  Avatar Stats/Mass and No Random Slow Down keep working**. Amplified punches still launch NPCs; only the
  toughness damage goes through the *Punch Amplifier Degradation* curve.
- **`Core/GameApi.cs`** is the only file that touches BONELAB-specific members. If a game patch renames
  something, fix it there.

## Layout
```
CoreMod.cs                      entry point + impact router
Config/ModConfig.cs             MelonPreferences + BoneMenu page
Core/GameApi.cs                 all SLZ/BoneLib API access (verify after game updates)
Core/NpcState.cs                per-NPC cache + registry (no GetComponent per frame)
Audio/CombatFoleyEngine.cs      procedural foley DSP, 8 categories x 5 variations, pooled 3D sources
Physics/EuphoriaRagdollController.cs   stagger, foot-plant, brace, clutch, writhe, jaw hang
Physics/FallImpactTracker.cs    airborne tracking, mid-air flail, medium/high/lethal landings
AI/FightOrFlightController.cs   75/25 roll, panic spread, flee repath, limp/crawl
Combat/ToughnessMeterSystem.cs  toughness, archetype scaling, amplifier curve, world-space meter
Combat/HeadSlamAndCurbStomp.cs  head-into-environment and stomp trauma
Combat/BoneBreakSystem.cs       nose/jaw/ribs/collarbone/arms/legs, strike + grab-twist snapping
Effects/DecalFactory.cs         procedural textures, materials, decal pool
Effects/BulletHolePool.cs       muzzle-raycast bullet holes (parented to props)
Effects/PunchBloodAndFists.cs   blood splats/mist/drips, BloodPoolTracker, knuckle bruising
Effects/BloodyFootprintsSystem.cs  per-foot step detection + mirrored sole prints
```

## Build
Game assemblies are proprietary and are **not** in this repo. Copy them from the headset once:
```bash
adb pull /sdcard/Android/data/com.StressLevelZero.BONELAB/files/MelonLoader ./BonelabQuest/MelonLoader
adb pull /sdcard/Android/data/com.StressLevelZero.BONELAB/files/Mods/BoneLib.dll ./BonelabQuest/Mods/BoneLib.dll
dotnet build -c Release -p:BonelabDir=$PWD/BonelabQuest
ls -l bin/Release/RealisticBrawl.dll     # expect well under 500 KB
```

## Install (Quest 2, no PC)
Download `RealisticBrawl.dll` from Releases in the Quest browser, then with a file manager move it to
`/storage/emulated/0/MelonLoader/com.StressLevelZero.BONELAB/Mods/` (next to BoneLib.dll).

## Install (with adb)
```bash
adb push bin/Release/RealisticBrawl.dll /sdcard/Android/data/com.StressLevelZero.BONELAB/files/Mods/
```
Requires BoneLib in the same `Mods` folder. Settings are in BoneMenu → **Realistic Brawl & Euphoria**.

## If it fails to compile
Errors will almost always be in `Core/GameApi.cs` (member names differ between BONELAB patches / BoneLib versions).
Lines to check: `AIBrain.puppetMaster`, `AIBrain.behaviour`, `behaviour.health.maxHitPoints`, `AIBrain.isDead`,
`BehaviourBaseNav.SwitchMentalState / SetPath`, `Hand.rb`, `Gun.firePointTransform`,
`BoneLib.Hooking.OnPostFireGun / OnSwitchAvatarPostfix`.

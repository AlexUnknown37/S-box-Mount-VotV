# VotV Audio Levels, Attenuation, and Bus Routing

This document records the cooked Unreal Engine 4.27 audio parameters extracted from `VotV-WindowsNoEditor.pak` (`build/verification/audio/pak-audio.tsv`) and how the s&box mount applies them at runtime.

## 1. Gain Formula

Every pak sound played through `VotvAudio.Play` / `VotvAudio.Loop` resolves its authored UE metadata in `VotvMount.ResolveAudio` (`votv/Code/Resources/VotvSound.cs`) via `SoundProperties` (`votv/Code/Unreal/SoundProperties.cs`) and `SoundCueReader` (`votv/Code/Unreal/SoundCueReader.cs`):

```text
effectiveVolume = sourceVolume
                * soundWave.Volume            (default 1.0)
                * soundCue.Sample().Volume    (1.0 for direct SoundWaves; USoundCue default 0.75 * modulators)
                * soundClassChainVolume       (product along ParentClass chain)
                * VotvSettings.EffectiveBus   (MasterVolume * Effects/Ambience/Weather slider)

effectivePitch  = clamp( sourcePitch * soundWave.Pitch * soundCue.Sample().Pitch, 0.2, 3.0 )
```

Active loops are registered in `VotvAudio.LoopVolumes` and refreshed in `VotvAudio.OnUpdate()` so moving any `VotvSettings` audio slider scales all playing ambience, weather, hum, and engine loops immediately. Signal playback in `VotvComputer.UpdateAudio` uses `VotvAudio.PlayRaw` with `att_default` and scales live by `Volume * VotvSettings.EffectiveEffects`.

## 2. Cooked Base & World Ambience Levels (`pak-audio.tsv`)

| Asset (`VotV/Content/...`) | Cooked `Volume` | Cooked `Pitch` | `SoundClassObject` | Usage & Placement Notes |
| --- | ---: | ---: | --- | --- |
| `audio/effects/consoleRoom_loop` | `0.12` | `1.0` | `cl_effects` | `indoorAmbienceVolume_C` in `base_console` & `base_servers` (`audio_volume = 1.0`, routed to `Ambience` bus). Previously played at `1.0` AND duplicated by an extra `serverRoom` loop — both fixed. |
| `audio/ambience/ambience_corridor` | `0.20` | `0.6` | `cl_ambient` | `base`, `base_storage`, `base_security`, `base_breakroom`, `base_closet` (`audio_volume = 1.0`); `cave` volumes additionally set `Audio.PitchMultiplier = 0.5`. |
| `audio/ambience/ambience_baseIndoors` | `0.20` | `0.75` | `cl_ambient` | `base_bedroom` (`indoorAmbienceVolume15_35`, `16_38`, `39`). |
| `audio/ambience/ambience_basement` | `0.20` | `0.5` | `cl_ambient` | `basement` (`1.0`), `wineCellar` (`1.0`), `killshed` (`audio_volume = 2.0`), `deer` (`audio_volume = 3.0`). |
| `audio/ambience/ambience_dish` | `0.25` | `1.0` | `cl_ambient` | Satellite dish interiors (`audio_volume = 0.5`) and `base_vents` (`audio_volume = 1.0`, `volume_priority = 1`). |
| `audio/ambience/ambience_tutorial` | `0.25` | `1.0` | `cl_ambient` | `bunker` (`indoorAmbienceVolume19_47`, `20`, `21`, `Audio.PitchMultiplier = 0.5`). |
| `audio/ambience/ambience_tunnel` | `1.00` | `1.0` | `cl_ambient` | `mountainTunnel` (`audio_volume = 0.2`). |
| `audio/ambience/ambience_subbasement` | `1.00` | `1.0` | `cl_ambient` | `sub_basement`. |
| `audio/ambience/ambience_outsideMorning` | `0.20` | `1.0` | `cl_ambient` | `indoorAmbienceMaster_C` (`volume = 1.0`, `affectOutdoorVolume = True`). Plays outdoors during daytime. |
| `audio/ambience/ambience_outsideNight` | `0.10` | `1.0` | `cl_ambient` | `indoorAmbienceMaster_C` (`volume = 1.0`, `affectOutdoorVolume = True`). Crossfades in outdoors at night (dusk 18:00–20:00, dawn 05:00–07:00). |
| `audio/effects/waterRiverLoop` | `1.00` | `1.0` | `cl_effects` | Spatial river bed loop (routed to `Ambience` bus at `0.5` source gain, muted indoors/under roofs). |

### Indoor Ambience Zone Priority & Pitch
- `WorldReader.ReadAmbience` extracts `room`, `sound`, `reverb`, `audio_volume`, `audio_pitch * Audio.PitchMultiplier`, `priority` (CDO default `1`), and `volume_priority` (CDO default `0`; `1` on `base_vents` and `rift`).
- `VotvAmbienceZone.Tick` selects the highest-priority containing zone (`VolumePriority`, then `Priority`), plays its loop non-spatially (`SpacialBlend = 0`, `DistanceAttenuation = false`, `OcclusionEnabled = false`), and crossfades cleanly on room transitions.

## 3. Signal Desk Hums & Signal Playback (`analogDScreenTest`)

| Component in `analogDScreenTest` | Sound | `VolumeMultiplier` | Attenuation |
| --- | --- | ---: | --- |
| `computerHum_coords` | `/Game/audio/effects/computerHum_coords` | `1.5` | `att_small` |
| `computerHum_downl` | `/Game/audio/effects/computerHum_downl` | `0.3` | `att_small` |
| `computerHum_play` | `/Game/audio/effects/computerHum_play` | `0.3` | `att_small` |
| `signalSound` | active downloaded signal `SoundWave` | console `Volume` (`0..1`) | `att_default` |

## 4. Cooked Attenuation Profiles (`VotV/Content/audio/misc/*`)

`VotvAudio.Place` samples UE4's `SoundAttenuation.Gain(distanceCm)` into a 65-frame s&box `Curve` on `SoundHandle.Falloff` (which switches `FalloffMode = SoundFalloffMode.Curve`), sets `MinDistance = InnerRadius * UnrealSpace.Scale`, `Distance = (InnerRadius + FalloffDistance) * UnrealSpace.Scale`, and sets `OcclusionEnabled = bEnableOcclusion`.

| Asset | `InnerRadius` (cm) | `FalloffDistance` (cm) | `OuterRadius` (in) | Model | `bEnableOcclusion` |
| --- | ---: | ---: | ---: | --- | --- |
| `att_small` | `150` | `5000` | `2027.6"` | `NaturalSound` (`-60 dB`) | `true` (`0.1` gain, `200 Hz` LPF) |
| `att_small_noAO` | `150` | `5000` | `2027.6"` | `NaturalSound` (`-60 dB`) | `true` (`0.2` gain, `2000 Hz` LPF) |
| `att_default` | `500` | `15000` | `6102.4"` | `NaturalSound` (`-60 dB`) | `true` (`0.1` gain, `400 Hz` LPF) |
| `att_default_noAO` | `500` | `15000` | `6102.4"` | `NaturalSound` (`-60 dB`) | `false` |
| `att_far` | `1000` | `30000` | `12204.7"` | `NaturalSound` (`-60 dB`) | `true` (`0.2` gain, `800 Hz` LPF) |
| `att_sfar` | `10000` | `150000` | `62992.1"` | `NaturalSound` (`-60 dB`) | `true` (`0.3` gain, `1600 Hz` LPF) |
| `att_noAtt` | `10000` | `100000` | N/A (`bAttenuate=false`) | `NaturalSound` | `true` |

With `NaturalSound` (`10^(t * -60 / 20)` = `10^(-3t)`), `att_small` drops to ~31% amplitude at 10 m and ~8% at 20 m instead of staying loud across the whole base.

## 5. SoundClass Hierarchy & Bus Mapping

- `cl_master` -> `cl_effects`, `cl_effects_nopause`, `cl_misc`, `cl_music`, `cl_ui` (all `Volume = 1.0`).
- `cl_ambient` -> `Ambience` bus (`VotvSettings.EffectiveAmbience`).
- `cl_music_amb` -> `Properties.Volume = 0.0`, mapped to `Ambience` bus.
- `cl_rain` -> `Weather` bus (`VotvSettings.EffectiveWeather`).
- `cl_effects` / `cl_effects_nopause` / `cl_misc` / `cl_ui` / default -> `Effects` bus (`VotvSettings.EffectiveEffects`), unless a caller explicitly overrides the bus (such as `VotvAmbienceZone` forcing `Channel.Ambience` for `consoleRoom_loop`, which is tagged `cl_effects` in the pak).

## 6. Root Causes Fixed (Base Too Loud)

1. **`SoundWave.Volume` and `SoundClass` gain were ignored:** `consoleRoom_loop` (`0.12`), `ambience_corridor` (`0.20`), `ambience_baseIndoors` (`0.20`), and `ambience_outsideMorning` (`0.20`) all played at `1.0` (~5x–8.3x louder than VotV).
2. **Duplicate room loop in Signal/Server Room:** `VotvAudio` previously ran its own `serverRoom` copy of `consoleRoom_loop` on top of `VotvAmbienceZone`, doubling the room hum.
3. **Missing UE attenuation curves:** Desk hums (`computerHum_coords/downl/play`) and signal playback used s&box's default falloff instead of VotV's `NaturalSound` `-60 dB` `att_small` / `att_default` curves with occlusion.
4. **Live slider & signal routing:** All active loops now route through `VotvAudio.LoopVolumes`, and `VotvComputer` signal playback routes through `VotvAudio.PlayRaw` + `VotvSettings.EffectiveEffects`.
5. **Ambience zone pitch & priority:** Nested volumes (`base_vents`, `rift`) now take priority over enclosing rooms, and `audio_pitch` / `Audio.PitchMultiplier` (`0.5` in bunker/cave, `1.5` in church) are preserved.

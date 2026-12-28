# Seralyth Lighting

A plugin for [Seralyth Menu](https://github.com/Seralyth/Seralyth-Menu) that adds real-looking shadows and light to
Gorilla Tag: ray traced shadows, reflections, ambient occlusion, god rays, and lamps you can mark as light sources. Everything is
local: only you see it, and nothing is sent to other players.

Works on PC VR (SteamVR, DirectX 11) and in PC-only (no headset) mode.

## What's new

### 1.1.0
- **New: Ambient Occlusion**, with a strength setting.
- **New: Reflections**, with a strength setting and an option for every surface.
- Ray traced shadows show up in reflections, and no longer darken water and glass because of things behind them.
- **Mic fix:** your microphone keeps working after you leave a lobby and join another.
- **Mic fix:** if Windows cuts the microphone off, for example when headphones connect, it restarts by itself.

### 1.0.0
- First release: ray traced, soft, shaped and realtime shadows, god rays, sun/moon tracking, light points, and the fix
  for players vanishing under the beach map.

## Installing

1. Install [Seralyth Menu](https://github.com/Seralyth/Seralyth-Menu).
2. Download `SeralythLighting.dll` from the [releases](../../releases) page.
3. Put it in `Gorilla Tag\Seralyth Menu\Plugins`.
4. Start the game, then turn it on in **Settings > Plugin Settings** if it isn't already.

The buttons appear at the bottom of **Visual Mods**.

## Features

### Shadows
- **Ray Traced Shadows**: traces a ray from every pixel on screen towards the sun, moon and nearby light points,
  against a simplified copy of every gorilla (capsules that follow its skeleton) and nearby moving objects.
  - Soft edges that sharpen and darken near a surface and blur and fade further away, like a real penumbra.
  - Contact shadows where hands and feet touch the ground, with no holes when fingers sink into the floor.
  - Shadows are skipped for casters the light can't reach (under a roof or a tree).
- **Soft Shadows**: cheaper blob shadows under players and objects.
- **Shaped Shadows (Sun/Moon)**: soft shadows that take each player's shape, projected onto floors and walls.
- **Realtime Shadows (Experimental)**: switches on Unity's own realtime sun shadows, aligned to the sun.
- **Time of day**: strong and crisp in the day, weaker and softer at sunrise and sunset, faint and blurry by moonlight.

### God rays
- **God Rays (Prototype)**: beams of light fanning out from the sun or moon, cut off by trees, buildings and players.
  Warm white by day, orange at sunrise and sunset, pale blue at night.

### Ambient occlusion
- **Ambient Occlusion**: darkens corners, creases and the ground right under things, where less light reaches.
- **Change Ambient Occlusion Strength**: Subtle, Normal, Strong or Max.

### Reflections
- **Reflections**: floors reflect what's on screen, most strongly at low angles, like polished or wet ground. Ray traced
  shadows and ambient occlusion show up in them too.
- **Change Reflection Strength**: Subtle, Normal, Strong or Max.
- **Reflections On Every Surface**: walls and other surfaces reflect as well.

Reflections can only show what's already on your screen, so the underside of something floating is left blank.

### Sun and moon
- **Automatic sun/moon tracking**: a tiny hidden camera looks at the sky every few seconds and follows the
  brightest spot, so shadows and rays line up with the sun or moon painted in the sky.
- **Set Sky Point (Look At Sun/Moon)**: save the direction by hand for the current time of day. Saved points win
  over the automatic one.
- **Show Sky Point**, **Sky Point Info**, **Clear Sky Points**.

### Light points
- **Light Point Gun** / **Add Light Point At Hand**: mark lamps and bulbs as lights that cast shadows.
- **Change Light Point Brightness**: 1 to 20. Brightness 7 reaches 8 m and brighter lights reach further
  (15 reaches about 17 m). Set it before placing a light.
- **Show Light Points**, **Remove Nearest Light Point**, **Clear Light Points**.

Sky points and light points are saved in `Gorilla Tag\Seralyth Menu\Shadows`.

### Game fixes
- Players sometimes vanished to a spot under the beach map while their voice kept working. A destroyed snowball was
  throwing an error during player setup, which stopped the game from finishing it. The plugin catches that error so
  the player is placed properly.

- After leaving your first lobby, the game could try to use a microphone recorder that no longer existed, leaving you
  muted ("Your mic is not recording") until you restarted. The plugin gives it a working one.
- Windows can stop the microphone when an audio device connects or disconnects. The plugin notices and restarts it.

## Building from source

You need the .NET SDK, and Gorilla Tag with BepInEx and Seralyth Menu installed.

```
dotnet build -p:GameDir="C:\Program Files (x86)\Steam\steamapps\common\Gorilla Tag"
```

The DLL is copied into `Seralyth Menu\Plugins` automatically (add `-p:CI=TRUE` to skip that).

### Shaders

The shaders live in `ShaderBundle/`, a Unity 6000.2.9f1 project (URP 17). Build the bundle with:

```
"C:\Program Files\Unity\Hub\Editor\6000.2.9f1\Editor\Unity.exe" -batchmode -nographics -quit -projectPath ShaderBundle -executeMethod BuildBundle.Build -logFile ShaderBundle/build.log
```

It writes `Resources/seralythshaders`, which is embedded in the plugin.

## Notes

- There is a bug where shadows can be noclipped through walls
- I am still working on getting the shadows to line up with the sun
- These shadows are NOT FINAL and may be changed or altered in the future
- May be broken when loaded. It's a known bug and yes, it's annoying but I'm trying to fix it

## License

GPL-3.0, the same as Seralyth Menu. See [LICENSE](LICENSE).

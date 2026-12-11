# Seralyth Lighting

A plugin for [Seralyth Menu](https://github.com/Seralyth/Seralyth-Menu) that adds real-looking shadows and light to
Gorilla Tag: player-shaped and ray traced shadows, god rays, and lamps you can mark as light sources. Everything is
local: only you see it, and nothing is sent to other players.

Works on PC VR (SteamVR, DirectX 11) and in PC-only (no headset) mode.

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

### Game fix
- Players sometimes vanished to a spot under the beach map while their voice kept working. A destroyed snowball was
  throwing an error during player setup, which stopped the game from finishing it. The plugin catches that error so
  the player is placed properly.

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

## License

GPL-3.0, the same as Seralyth Menu. See [LICENSE](LICENSE).

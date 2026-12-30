<p align="center"><img src="Docs~/logo.png" width="128" alt="AnyBake logo"></p>

<h1 align="center">AnyBake</h1>

<p align="center">Open-source GPU lightmap baker for Unity. GPL 3.0, free to use in any game.</p>

<p align="center"><b><a href="#install">Install</a> · <a href="#quick-start">Quick start</a> · <a href="#documentation">Documentation</a> · <a href="#help">Help</a></b></p>

[![The same scenes in Cycles, AnyBake, Unity and Bakery](https://raw.githubusercontent.com/ImRyuma/lightmap-bake-test/main/comparison.webp)](https://youtu.be/mhSFHdUq6tM)

<p align="center"><b><a href="https://youtu.be/mhSFHdUq6tM">▶ Watch the video in 4K on YouTube</a></b></p>

| 24 test scenes in one bake | AnyBake | Unity Progressive GPU | Bakery 1.98 |
|---|---|---|---|
| Time, RTX 4070 Laptop | **7 min 26 s** | 17 min 23 s | 22 min 38 s |
| Average error against Blender's Cycles | **3.3%** | 8.5% | 8.7% |

*Measured by the author of AnyBake, with version 0.7.0-beta.1: [details, and how to check](Docs~/accuracy.md#comparison-with-unity-and-bakery).*

AnyBake runs on any graphics card with compute shaders, and uses its ray tracing hardware when it has some. Nothing else to install. Only NVIDIA cards were
tested so far: reports from AMD and Intel cards are welcome.

**It is a beta** (0.7.0-beta.1): back up your scene before baking.

## Features

- **Light**: every kind of light Unity bakes, skies, glowing materials, cookies, colored glass, metals and mirrors, bounced light, soft shadows, ambient occlusion.
- **Lightmaps**: plain, directional, MonoSH, SH or RNM, in all of Unity's Mixed light modes, denoised and with their seams fixed.
- **Shaders**: its own lit shaders for the built-in pipeline and URP, where baked lights shine on smooth surfaces. Yours work too.
- **Probes**: light probes, reflection probes, Adaptive Probe Volumes, [VRC Light Volumes](https://github.com/REDSIM/VRCLightVolumes), and volumes for the shaders that read Bakery's.
- **Built-in pipeline, URP and HDRP**, and VRChat worlds.
- **[One button to switch from Bakery](Docs~/guide.md#coming-from-bakery)**: lights, sky, settings and materials.
- **[Day, night, power off](Docs~/guide.md#lighting-states-day-night-power-off)**: several bakes of a scene, switched in the game.
- **[Prefabs that keep their lighting](Docs~/guide.md#rooms-and-props-made-while-the-game-runs)**, for rooms made while the game runs.
- **[Bakes only what changed](Docs~/guide.md#baking-only-a-part)**, and [many scenes in a row](Docs~/guide.md#many-scenes-and-scripts).

## Install

Unity 2021.3 or newer. Tested on Windows with 2021.3, 2022.3 and 6000.0. Pick one:

- **Package Manager** (needs [Git](https://git-scm.com)): *Window > Package Manager > + > Add package from git URL*, then

  ```
  https://github.com/ImRyuma/AnyBake.git#v0.7.0-beta.1
  ```

- **VRChat Creator Companion**: *Add to VCC* on the [listing page](https://imryuma.github.io/vpm-listing/), then turn on *Settings > Packages > Show Pre-Release Packages*.
- **OpenUPM**: `openupm add com.imryuma.anybake`
- **Without Git**: open the `.unitypackage` of the [last release](https://github.com/ImRyuma/AnyBake/releases) in your project.

## Quick start

1. Tick **Static** (*Contribute GI*) on the objects that do not move, and set your lights to **Baked** or **Mixed**.
2. Save the scene and open **Tools > AnyBake**.
3. Fix what the window points out: most problems come with a button.
4. Press **Bake**.

**Faster with a ray tracing card** (RTX, RX 6000, Arc, or newer): run the editor on DirectX 12. Put it first in *Project Settings > Player > Other Settings >
Graphics APIs for Windows*, or start the editor with `-force-d3d12`. Needs Unity 2022.3 or newer.

## Documentation

- **[Guide](Docs~/guide.md)**: every setting, baking only a part, probes and volumes, lighting states, prefabs, VRChat worlds, command line, scripts and shaders.
- **[Help](Docs~/help.md)**: problems one by one, with their fixes.
- **[Features and limits](Docs~/features.md)**: what is supported, how close it is to Unity's own bake, and what is missing.
- **[Accuracy](Docs~/accuracy.md)**: the comparison with Unity and Bakery, the other tests, and how to run them.
- **[Changelog](CHANGELOG.md)**

## Help

Most problems come from the scene, and the AnyBake window finds many of them. The usual mistakes:

| What you see | What to do |
|---|---|
| The **Bake** button is grey, or an object stays without light | Tick *Static > Contribute GI* on it. The bake ignores all other objects: light even goes through them. |
| A lamp does nothing | Set its *Mode* to Baked or Mixed. Realtime lights are not baked. |
| Dark blotches, or shadows that belong elsewhere | The model has no lightmap UVs, or they overlap: press **Generate Lightmap UVs** in the window. |
| Blurry or blocky shadows | Raise *Lightmap Detail*, or *Scale In Lightmap* on that object only. |
| Things that move look black or flat | Add light probes (*GameObject > Light > AnyBake Light Probes*), then bake. |
| A glowing object lights nothing | In its material, turn *Emission* on with *Global Illumination* set to Baked. The object must be static too. |
| The lighting is gone when the scene opens again | Save the scene after the bake, keep its *AnyBake Storage* object, and do not press *Generate Lighting* in Unity's own window. |
| The bake takes very long | Work with *Quality: Preview* and a low *Lightmap Detail*, and raise them for the last bake. |
| "Not enough video memory" | Lower *Lightmap Size* (Advanced mode), and close other programs that use the graphics card. |

**[All problems and fixes](Docs~/help.md)**. Still stuck? [Open an issue](https://github.com/ImRyuma/AnyBake/issues/new/choose) with the report of the window (*System check > Copy Report*).

## License

[GPL 3.0](LICENSE) with a [runtime exception](RUNTIME-EXCEPTION.md):

- **Games**: ship AnyBake's runtime files and everything it bakes in any game, free or paid, open or closed. Your game does not become GPL.
- **AnyBake itself**: if you pass it on, changed or not, alone or inside another tool, it stays under the GPL, with its source code.

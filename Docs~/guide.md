# Guide

[README](../README.md) · **Guide** · [Help](help.md) · [Features and limits](features.md) · [Accuracy](accuracy.md)

- [Baking a scene](#baking-a-scene)
- [Settings](#settings)
- [Baking only a part](#baking-only-a-part)
- [Probes and volumes](#probes-and-volumes)
- [AnyBake's shaders](#anybakes-shaders)
- [IES files](#ies-files)
- [Coming from Bakery](#coming-from-bakery)
- [Lighting states: day, night, power off](#lighting-states-day-night-power-off)
- [Rooms and props made while the game runs](#rooms-and-props-made-while-the-game-runs)
- [VRChat worlds](#vrchat-worlds)
- [Many scenes, and scripts](#many-scenes-and-scripts)
- [For your own shaders](#for-your-own-shaders)

## Baking a scene

1. Mark objects **Static** (Contribute GI). Models need lightmap UVs: *Generate Lightmap UVs* in their import settings, or the button of that name in the AnyBake window.
2. Set lights to **Baked** or **Mixed**.
3. Save the scene and open **Tools > AnyBake**. The window lists what would spoil the bake, each with its fix: nothing marked to bake, no light to bake, models without lightmap
   UVs, Unity's own bake about to replace AnyBake's.
4. Press **Bake**. A progress bar shows the lightmap being baked and the time left. The scene is saved at the end (AnyBake asks first if it had unsaved changes).

**Cancel** stops the bake. Nothing is written until the very end, so the lightmaps of the last bake stay. **Clear** removes the baked lighting from the scene; its lightmap folder goes to
the system trash, unless other scenes use it.

**The files.** Lightmaps are written next to the scene in `<SceneName>_AnyBake/` (**Show Lightmaps** finds them). An `AnyBake Storage` object is added to the scene: it puts the lightmaps
back when the scene loads, and keeps the settings they were baked with. Keep it.

**The check of the computer.** Before its first bake AnyBake tests the graphics API, the card, the memory, the denoiser, and bakes a tiny scene. Without a ray tracing card, compiling the
shaders for it can take a few minutes, once. A failed check blocks baking and says why. If only hardware ray tracing fails, AnyBake uses software ray tracing instead. The check runs again
by itself when the card, the graphics API or the Unity version changes; **Re-run** does it on demand, after a driver update for example.

**Hardware or software ray tracing.** AnyBake picks one by itself, and names it in the window and in the Console. Hardware needs Unity 2022.3 or newer and a card
with ray tracing. When the editor runs on DirectX 11, as for VRChat, bakes of a minute or more use it through a second Unity on DirectX 12, without a window. Software works everywhere else, gives the same light, and is slower.

## Settings

The window has three modes, picked at the top. **Simple** shows the first two settings, **Advanced** the lightmap settings, **Expert** everything.

| Simple | |
|---|---|
| Quality | *Preview*: 64 samples, 2 bounces. *Standard*: 256 and 3. *High*: 1024 and 4. |
| Lightmap Detail | Texels per meter. *Low*: 5, *Medium*: 10, *High*: 20, *Very High*: 40. More detail gives sharper shadows, bigger lightmaps and slower bakes. |

| Advanced | At first | |
|---|---|---|
| Samples | 256 | Paths per texel. More: less noise, slower. |
| Bounces | 3 | How many times light bounces off surfaces. |
| Texels Per Unit | 20 | Lightmap texels per meter. |
| Lightmap Size | 1024 | Size of each lightmap. An object fits in one lightmap: a large floor needs a large one to be sharp. |
| Most Lightmaps | 0 | A limit on their number, for a fixed memory and download size (Quest, mobile): every object loses detail, by the same share, until all fit. 0: no limit. |
| Lightmaps Per Scene | Off | Shown with several scenes open. They still light each other, but each gets its own lightmaps: a game that loads one scene does not load the others'. *Most Lightmaps* then counts for each. Lines between objects of two scenes are not smoothed. The files stay in one folder: bake these scenes together each time. |
| Compression | Normal Quality | *None* keeps full quality but takes far more memory. |
| Directional | Off | Shows normal maps in baked light, see [the formats](features.md#lightmaps). *Dominant Direction* works with any shader. |
| Light Probes | On | Also bakes the light probes, which light what moves. |
| Denoise | On | Cleans bounced light. Direct light is never blurred. |
| Fix Seams | On | No line where two parts of the lightmap UVs meet, nor between objects that share an edge, such as pieces of a wall. |
| Indirect Intensity | 1 | Brightness of bounced light, as Unity's setting. |
| Albedo Boost | 1 | Brightens the colors light bounces off, as Unity's setting. |
| Emission Intensity | 1 | Brightness of the light that glowing materials give. |
| Shadowless Glow | 0 | Scenes switched from Bakery only: the light of glowing objects with *Cast Shadows* off, such as neon strips. 0: none, as in Bakery. 1: as any other glowing object. |
| Metals Reflect | On | Metals and mirrors send on the light they reflect. Off: next to nothing, as Unity's bake. |
| Ambient Occlusion | Off | Darkens corners, with Unity's *Max Distance*, *Indirect* and *Direct Contribution*. |

| Expert | At first | |
|---|---|---|
| Open Image Denoise | On | Intel's denoiser, which comes with the Unity editor. Off: a simpler filter. |
| Hardware Ray Tracing | On | Off: software ray tracing, on any card. |
| Probe Directions, Probe Samples | 256, 64 | Rays around each light probe, and paths for each of them. |
| Material Texture Size | 256 | Size at which textures are read to color bounced light. |

**Show Texels In Scene View** draws, before a bake, the lightmap texels each object would get. Green: the detail asked. Towards red: less, towards blue: more, from *Scale In Lightmap*
or because an object does not fit in one lightmap. The window then says about how many lightmaps to expect.

## Baking only a part

Once a scene is baked (Advanced and Expert modes):

- **Selected Only** bakes the selected objects again, lit by the whole scene, in the place they have in the lightmaps. The shadows and bounced light they put on their neighbors change only
  with a full **Bake**, as do lights added since.
- **Light Probes Only** bakes the light probes and volumes again. For probes you moved or added.
- **Reflection Probes Only** renders the baked reflection probes again.

### Lightmap groups

Add an **AnyBake Lightmap Group** (*Add Component > AnyBake*) to an object, and bake. It and its children get lightmaps that nothing else uses: for a room that is loaded or
shown apart, or for a few objects that need more room. The closest group above an object counts.

- *Group*: groups of the same name share their lightmaps. Empty: only the objects under this one.
- *Lightmap Size*: up to the size set in the window.
- *Most Lightmaps*: 0 for as many as it takes. Otherwise the detail of its objects is lowered until they fit.

## Probes and volumes

- **Light probes** light what moves. *GameObject > Light > AnyBake Light Probes* places them along the selected scenery, or along everything that is baked when none is selected, 2 m apart
  (more in big scenes, for at most 8000), and none inside walls or under floors. Edit the group afterwards as any other. The first bake of a scene with probes also
  runs Unity's own bake at its cheapest settings, only to place them.
- **Adaptive Probe Volumes** (Unity 6, URP and HDRP 17.0.4 or newer) are baked too when the project uses them.
- **Reflection probes** of type *Baked* are rendered again after every bake.
- **AnyBake Volumes** (any pipeline, any Unity version) light things per pixel. *GameObject > Light > AnyBake Volume* makes one around everything that is baked: size its box, then bake. *Rotate Around Y* turns the box with the object, for a corridor that runs askew.
  Shaders that read Bakery's volumes, common in VRChat worlds, read these; your own can too (see [below](#probe-volumes-in-your-own-shaders)). A *global* volume lights everything; a *local*
  one, the renderers inside it, and the moving objects that carry an **AnyBake Volume Receiver**.
- **[VRC Light Volumes](https://github.com/REDSIM/VRCLightVolumes)** 3.0 or newer: set *Baking Mode* to **Custom Lightmapper** on the Light Volume Manager, and every bake lights them. In the
  other modes AnyBake leaves them as they are.

## AnyBake's shaders

**AnyBake/Standard** (built-in pipeline, VRChat worlds) and **AnyBake/URP Lit** (URP 12 or newer) are Unity's own lit shaders, with what those leave out of baked light. Pick one in a
material's shader menu, or press **Use AnyBake's Shaders** in the window (Advanced mode, with *Directional* on) for all of a scene's: colors, textures and settings stay. They are optional: AnyBake bakes for any shader. They add, under *Baked Light*:

| | At first | |
|---|---|---|
| Directional | set by the bake | Reads all of AnyBake's and Bakery's formats: Dominant Direction, MonoSH, SH, RNM. |
| Highlights | On | Baked lights shine on smooth surfaces. Needs lightmaps with a direction: bake with *Directional* set to *MonoSH*. |
| Smooth Lightmap | Off | Softer filtering: no staircase along shadows of coarse lightmaps. Light may leak along edges if the lightmap UVs have small margins. |
| Dim Reflections In The Dark | Off | Weakens reflections where little baked light arrives, so that a shiny floor does not glow in a dark corner. |
| Steady Highlights | On | Small or bumpy shapes no longer flicker from afar, in VR above all. |
| AnyBake Volume | Off | Lights moving objects from the [AnyBake Volume](#probes-and-volumes) they are in, instead of light probes. |

A material holds one format: scenes and lighting states that share it have to be baked in the same one.

Left out: HDRP, URP Lit's specular workflow, and realtime global illumination (Enlighten) in URP. With the built-in pipeline's deferred renderer, these materials are drawn in forward.

## IES files

An IES file holds how strongly a real lamp shines in each direction. Right-click it, **Create > AnyBake > Light Cookie From IES File**, and set the result as the *Cookie* of a **point light**:
straight down in the file is straight down for a light that is not turned. The cookie holds the shape only, its strongest direction at full strength; the light's *Intensity* sets how bright
it is. For the bake to use it, *Project Settings > Editor > Enable baked cookies support* must be on (Unity 6.3 and newer always do). Only files of type C are read, nearly all of them.

## Coming from Bakery

Open the scene and press **Switch from Bakery** in the window (or **Bake**, which asks). Nothing to set up again:

- Bakery's direct, point, cone, cookie and area lights become Unity lights that give the same light. Its Sky Light and Light Meshes are read as they are.
- Its settings are copied: texels per unit, bounces, samples, lightmap size, directional mode, denoising, seams, ambient occlusion.
- Its volumes become AnyBake Volumes, which the same shaders read. Those that turn around Y do so still.
- Its lightmap groups become [AnyBake Lightmap Groups](#lightmap-groups): one lightmap each, of the same size.
- Its IES files become [cookies](#ies-files) that give the same light. Its Light Filters keep coloring the light.
- SH, RNM and MonoSH scenes stay in their format, and their materials are left as they are. In a VRChat world, SH and RNM become MonoSH, on the materials
  too (Bakery's own shaders, Mochie, Poiyomi, Filamented, z3y; only Bakery's and Mochie's were tried), since VRChat removes the script that binds
  them. A Poiyomi material that is locked has to be unlocked first.

**Go Back to Bakery** (in the window, once switched) undoes it all: lights, volumes, groups, materials, Bakery's lightmaps, light probes and reflections come back as they were. Only what the switch
changed goes back: objects you moved or added since stay. AnyBake's bake is kept in a copy named `(AnyBake)`. Scenes switched with 0.7.0 or older have no record of the change: Bakery's
components are switched on again, and it has to bake once.

What has no equivalent is listed at the end: light bitmasks, sectors, light through leaves, volumes that turn after the bake. The scene as it was is kept in a copy named
`(Bakery)`, and Bakery's components stay in the scene, switched off. From scripts: `BakeryImport.Switch(settings, notes)`.

One light at a time on a floor, against Bakery 1.98's own bakes: 31 cases (falloffs, cones, sun, soft shadows, areas, sky colors and pictures) are within 3% of its light,
but for area lights and glowing meshes cut short by their Cutoff (5 - 6% brighter). The built-in pipeline of Unity 2022.3 only; URP uses the same code, HDRP's light units differ.

## Lighting states: day, night, power off

Bake the scene, type a name under **Lighting States** (Advanced and Expert modes) and press **Keep Last Bake**. Change the lights,
bake again, keep that one too. In the game:

```csharp
AnyBake.AnyBakeStorage.Show("Night"); // "" for the scene's last bake
```

Lightmaps, light probes, volumes and baked reflection probes change at once (no fading). A light that only other states were baked with
stays dark. Each state is a full set of files in a folder of its own, `<SceneName>_AnyBake_<State>/`. Limits: Mixed lights that use
Shadowmask must be the same in all states, and with several scenes loaded the light probes do not change.

## Rooms and props made while the game runs

Place the prefab in a scene, bake, then right-click it: *Light > Save AnyBake Lighting Into Prefab*. The lightmaps it uses are copied to
`<Prefab>_AnyBake/` next to it, and every copy made in the game is lit by them; copies share the same textures. Bake prefabs in a
scene of their own, or each takes along whole lightmaps that other objects use too. Light probes stay with the scene. If no scene
of the build has lightmaps, set *Project Settings > Graphics > Lightmap Modes* to Custom, or Unity strips them from the shaders.

## VRChat worlds

VRChat removes the scripts it does not know from a world, AnyBake's included. Lightmaps, light probes and baked lights work all the same: the scene goes into the world as AnyBake left it in
the editor. What needs a script does not:

- **SH and RNM lightmaps**: set *Directional* to **MonoSH** instead.
- **AnyBake Volumes**: press **Assign To Materials** on the volume. It writes the volume into the materials it lights, as Bakery's *Assign volume* does, and later bakes keep them up to date.
- **Lighting states**, and **prefabs lit while the world runs**: not available.

[VRC Light Volumes](#probes-and-volumes) work, with their own scripts.

## Many scenes, and scripts

```
Unity -batchmode -projectPath <project> -executeMethod AnyBake.Baker.BakeScenes [-scenes "Assets/A.unity;Assets/B.unity"]
```

bakes and saves scenes one after the other, each with the settings it was last baked with (without `-scenes`: those of the Build
Settings baked before). The exit code is 1 when one failed. It needs a graphics card: do not pass `-nographics`. From editor scripts:
`Baker.Bake(settings, false)`, `BakeSelected`, `BakeLightProbes`, `BakeReflectionProbes`, `KeepState`, `SaveToPrefab`, `Clear`, and the event `Baker.Baked`.

## For your own shaders

### Highlights from baked light

[AnyBake's shaders](#anybakes-shaders) have them. For your own: with *Directional* set to **MonoSH**, `Packages/com.imryuma.anybake/Runtime/AnyBakeMonoSH.hlsl` gives
your shaders a highlight where most of a surface's baked light comes from:

- Shader Graph (URP): a **Custom Function** node, Type *File*, Source this file, Name `AnyBakeMonoSH`, inputs `LightmapUV` (Vector2, UV1),
  `NormalWS` and `ViewDirWS` (Vector3, world space), `Smoothness` (Float), outputs `Diffuse` and `Specular` (Vector3). In a Lit graph,
  add `Specular` x 0.04 (metals: x the base color) to Emission.
- Hand-written shader, any pipeline: `#include` it and call `AnyBakeMonoSH` with the lightmap's color and the direction map's.

A baked sun shines as URP's own realtime one does (same peak at smoothness 0.3 and 0.6, URP 14 and 17); very smooth surfaces are held back. In the
built-in pipeline the highlight is brighter than Unity's own at 0.6 (by half).
One highlight per point, so several lamps blend into one.

### Probe volumes in your own shaders

`Packages/com.imryuma.anybake/Runtime/AnyBakeVolume.hlsl` reads the volume an object is in (its local volume, else the
global one), the way Bakery's shaders do:

- Hand-written shader: `#include` it, then `float3 irradiance = AnyBakeVolumeIrradiance(positionWS, normalWS);` and
  multiply by the albedo, in place of the light probe term. In HDRP pass `GetAbsolutePositionWS(positionWS)`: its positions
  are relative to the camera.
- Shader Graph: a **Custom Function** node, Type *File*, Source this file, Name `AnyBakeVolume`, inputs `PositionWS`
  (Vector3, a Position node set to *Absolute World*) and `NormalWS` (Vector3, world space), output `Irradiance` (Vector3).

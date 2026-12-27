<p align="center"><img src="Docs~/logo.png" width="128" alt="AnyBake logo"></p>

<h1 align="center">AnyBake</h1>

<p align="center">Open-source GPU lightmap baker for Unity. GPL 3.0, free to use in any game.</p>

It runs on NVIDIA, AMD and Intel GPUs. No CUDA, no OptiX, no native plugin. Two backends, same path tracer:

- **Hardware ray tracing** (DXR): used when the editor runs on DX12 with a ray tracing GPU
  (RTX, RX 6000+, Arc). Needs Unity 2022.3 or newer.
- **Software BVH** in a compute shader: used everywhere else. Needs only compute shader support.

The backend is picked automatically and printed in the bake log. To get the hardware backend, set DX12 as the
first graphics API in *Project Settings > Player > Other Settings* (or start the editor with `-force-d3d12`).

Status: **beta** (0.6.0-beta.1). It bakes real scenes and matches Unity's own baker closely (see *Self-test* below), but
expect rough edges: back up your scene before baking, and please report problems in the issues.

## Install

Unity 2021.3 or newer (tested: 2021.3, 2022.3, 6000.0). In *Window > Package Manager > + > Add package from git URL*, enter:

```
https://github.com/ImRyuma/AnyBake.git#v0.6.0-beta.1
```

**VRChat Creator Companion:** press *Add to VCC* on the [listing page](https://imryuma.github.io/vpm-listing/), then turn on
*Settings > Packages > Show Pre-Release Packages*: AnyBake is in beta, VCC hides it otherwise.

**OpenUPM:** `openupm add com.imryuma.anybake`.

Or download `AnyBake-<version>.unitypackage` from the [releases](https://github.com/ImRyuma/AnyBake/releases) and
open it in your project (*Assets > Import Package > Custom Package*); it installs into `Packages/com.imryuma.anybake`.
Or put the source folder in your project's `Packages/` folder, or add it with *Add package from disk* (`package.json`).

## Use

1. Mark objects **Static** (Contribute GI). Models need lightmap UVs (*Generate Lightmap UVs* in the import settings).
2. Set lights to **Baked** or **Mixed**.
3. Save the scene, open **Tools > AnyBake**. Before the first bake AnyBake checks the computer (graphics API, GPU
   features, video memory and RAM, the denoiser, and a tiny test bake with the real shaders on each ray tracing
   backend; the first time the driver compiles the shaders, which can take a few minutes). A failed check blocks baking and says why; a hardware ray tracing test that fails only
   switches to software ray tracing. The check runs again by itself when the GPU, graphics API or Unity version
   changes; **Re-run** runs it on demand (after a driver update, say), and **Copy Report** copies its results for a bug report.
4. Press **Bake**. The scene is saved at the end (AnyBake asks first if it had unsaved changes). A progress bar shows the
   lightmap being baked and the time left; **Cancel** stops the bake;
   AnyBake writes nothing until the very end, so the previous lightmaps stay. **Clear** removes the baked lighting
   from the scene (the lightmap folder goes to the system trash, unless other scenes use it).

Once a scene is baked, **Selected Only**, **Light Probes Only** (with the AnyBake Volumes) and **Reflection Probes Only** (Advanced and
Expert modes) bake just that again. Selected objects keep their place in the lightmaps and are lit by the whole scene, but the shadows and
bounced light they put on their neighbors change only with a full **Bake**, as do lights added since.

The window has three modes, picked at the top (the choice is remembered):

- **Simple**: a **Quality** (Preview, Standard, High) and a **Lightmap Detail** (Low, Medium, High, Very High). Good
  defaults for everything else.
- **Advanced**: samples, bounces, texels per unit, lightmap size and compression, directional lightmaps, light probes,
  denoising, seam fixing, Unity's **Indirect Intensity** and **Albedo Boost**, and **Ambient Occlusion** (Max Distance,
  Indirect and Direct Contribution).
- **Expert**: also the denoiser (Open Image Denoise or the built-in filter), hardware or software ray tracing, light
  probe sampling and the size material textures are sampled at, and a reset to defaults.

Above the settings the window lists what the scene holds and what would spoil the bake, each with its fix: an unsaved
scene (**Save Scene**), nothing marked to bake, no light to bake, lights left in Realtime mode, Unity's Auto Generate lighting being on, or Bake On
Scene Load in Unity 6 (they would replace AnyBake's lightmaps: a button turns them off), and models without lightmap UVs (**Generate Lightmap UVs**).

Lightmaps are written next to the scene in `<SceneName>_AnyBake/` (**Show Lightmaps** finds them). An `AnyBake Storage`
object is added to the scene; it re-applies the lightmaps on load and keeps the settings they were baked with, which the
window picks up again when the scene is opened. Keep it.

### Coming from Bakery

Open the scene and press **Switch from Bakery** in the window (or **Bake**, which asks). Nothing to set up again:

- Bakery's direct, point, cone, cookie and area lights become Unity lights that give the same light. Its Sky Light and Light Meshes are read as they are.
- Its settings are copied: texels per unit, bounces, samples, lightmap size, directional mode, denoising, seams, ambient occlusion.
- Its volumes become AnyBake Volumes, which the same shaders read.
- SH, RNM and MonoSH scenes stay in their format, and their materials are left as they are. In a VRChat world, SH and RNM become MonoSH, on the materials
  too (Bakery's own shaders, Mochie, Poiyomi, Filamented, z3y; only Bakery's and Mochie's were tried), since VRChat removes the script that binds
  them. A Poiyomi material that is locked has to be unlocked first.

What has no equivalent is listed at the end: IES files, light bitmasks, lightmap groups, volumes that turn. The scene as it was is kept in a copy named
`(Bakery)`, and Bakery's components stay in the scene, switched off. From scripts: `BakeryImport.Switch(settings, notes)`.

One light at a time on a floor, against Bakery 1.98's own bakes: 31 cases (falloffs, cones, sun, soft shadows, areas, sky colors and pictures) are within 3% of its light,
but for area lights and glowing meshes cut short by their Cutoff (5 - 6% brighter). The built-in pipeline of Unity 2022.3 only; URP uses the same code, HDRP's light units differ.

### Lighting states: day, night, power off

Bake the scene, type a name under **Lighting States** (Advanced and Expert modes) and press **Keep Last Bake**. Change the lights,
bake again, keep that one too. In the game:

```csharp
AnyBake.AnyBakeStorage.Show("Night"); // "" for the scene's last bake
```

Lightmaps, light probes, volumes and baked reflection probes change at once (no fading). A light that only other states were baked with
stays dark. Each state is a full set of files in a folder of its own, `<SceneName>_AnyBake_<State>/`. Limits: Mixed lights that use
Shadowmask must be the same in all states, and with several scenes loaded the light probes do not change.

### Rooms and props made while the game runs

Place the prefab in a scene, bake, then right-click it: *Light > Save AnyBake Lighting Into Prefab*. The lightmaps it uses are copied to
`<Prefab>_AnyBake/` next to it, and every copy made in the game is lit by them; copies share the same textures. Bake prefabs in a
scene of their own, or each takes along whole lightmaps that other objects use too. Light probes stay with the scene. If no scene
of the build has lightmaps, set *Project Settings > Graphics > Lightmap Modes* to Custom, or Unity strips them from the shaders.

### Many scenes, and scripts

```
Unity -batchmode -projectPath <project> -executeMethod AnyBake.Baker.BakeScenes [-scenes "Assets/A.unity;Assets/B.unity"]
```

bakes and saves scenes one after the other, each with the settings it was last baked with (without `-scenes`: those of the Build
Settings baked before). The exit code is 1 when one failed. It needs a graphics card: do not pass `-nographics`. From editor scripts:
`Baker.Bake(settings, false)`, `BakeSelected`, `BakeLightProbes`, `BakeReflectionProbes`, `KeepState`, `SaveToPrefab`, `Clear`, and the event `Baker.Baked`.

### Highlights from baked light

Baked light normally makes nothing shine. With *Directional* set to **MonoSH**, `Packages/com.imryuma.anybake/Runtime/AnyBakeMonoSH.hlsl` gives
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

## What it does

- Directional, point, spot, rectangle and disc lights (direct + shadows, anti-aliased inside each texel), multi-bounce
  diffuse GI. In HDRP also the pyramid and box spot shapes.
- Light cookies, on every kind of light the render pipeline passes them for, with its size and offset: mostly within 0.5%
  of Unity's bake, area lights within 5%. They follow the project's baked cookies editor setting.
- Cast Shadows and Receive Shadows of renderers, and Cast Shadows of terrains, count as in Unity's bake.
- *GameObject > Light > AnyBake Light Probes* places light probes along the selected scenery, or along everything that is baked
  when none is selected, 2 m apart (more in big scenes, for at most 8000), and none inside walls or under floors. Edit the group afterwards as any other.
- Light probes (L2 spherical harmonics, direct + bounced light + sky), traced on the GPU with the lightmaps. Remove
  Ringing (on by default on probe groups) softens them only as much as it takes for no side to get less than no light: less than Unity's bake does.
- Adaptive Probe Volumes (Unity 6, URP and HDRP 17.0.4 or newer): Unity places the probes, AnyBake lights them and Unity's own
  post-processing finishes them. Within 1-3% of Unity's APV bake per probe (direct light alone: identical), same
  probes flagged as inside geometry.
- Probe volumes (any pipeline, any Unity version): add an **AnyBake Volume** (**GameObject > Light > AnyBake Volume**
  makes one around everything that is baked), size its box, and the bake fills it with probes at each voxel (L1
  spherical harmonics in 3D textures). They are stored and bound the way Bakery Volumes are, so shaders that read
  Bakery volumes (common in VRChat worlds) light by them per pixel; your own shaders can read them too (see below).
  Voxels buried in geometry take their open neighbours' light. A global volume lights everything; a local one, the
  renderers inside it, and moving objects that carry an **AnyBake Volume Receiver** (as Bakery's volume trigger).
- [VRC Light Volumes](https://github.com/REDSIM/VRCLightVolumes) 3.0 or newer: set *Baking Mode* to **Custom Lightmapper** on the Light
  Volume Manager, and every bake (also **Light Probes Only**) lights them. Compared with Unity's bake of the same volumes (3.0.1, two
  volumes, one turned): 6% brighter, as Unity 2022.3's probes are too dark (see *Known limits*), and directions within 5%. In the other
  modes AnyBake leaves them as they are.
- Lightmap UVs that overlap, a common cause of dark blotches, are found during the bake: the log names the worst objects and the window
  selects them.
- Memory: the last lightmap shrinks to the smallest size its objects fit in, and the bake log says how much the lightmaps take,
  how full they are and which objects use most of them.
- Builds: the AnyBake Storage component applies the lightmaps and tells Unity which lights are baked when the scene
  loads, so a player looks the same as the editor, with or without static batching (Windows builds of a test scene,
  2021.3, 2022.3 and 6000.0, built-in pipeline and URP: identical pixels). Shadowmask and Subtractive with directional lightmaps
  too, checked in the built-in pipeline of 2022.3.
- VRChat worlds: VRChat strips scripts it does not know, AnyBake's included. Lightmaps and baked lights still work: the
  scene is saved into the build as AnyBake left it in the editor (a Windows player with AnyBake's components removed
  while building matches the editor pixel for pixel, with and without light probes, 2022.3; 6000.0 without). Volumes are bound by
  script, so press
  **Assign To Materials** on the volume: it writes the volume into the materials it lights, as Bakery's "Assign volume"
  does, and later bakes keep those materials up to date.
- Baked reflection probes are rendered again after the lightmaps (Unity's Generate Lighting does the same), so shiny
  surfaces reflect the new lighting. In HDRP (checked in HDRP 12, 14 and 17) the baked reflection and planar probes are rendered
  by HDRP's own probe baking, as their Bake button does.
- Transparent materials (Render Type Transparent) let 1 - alpha of the light through each surface, uncolored, as in
  Unity's bake; alpha cutout materials let it through below their cutoff. Stained glass: a shader with a `_TransparencyLM` texture
  colors the light with it, as in Unity's GPU bake (within 0.007, built-in 2022.3). Its alpha then does not count.
- Soft shadows from each light's Baked Shadow Radius / Baked Shadow Angle, with the width and profile of Unity's own bake (within
  0.02 of the light's brightness across the edge, built-in 2022.3 and Unity 6; URP 14 for the sun).
- Ambient occlusion (Advanced mode), with Unity's Max Distance, Indirect Contribution and Direct Contribution: within
  2% of Unity's bake along the floor next to a cube (max distance 0.5 to 2 m, contributions 1 to 2.5, direct and
  indirect light). With the denoiser on, ambient occlusion gets one pass of the edge-aware filter.
- Texels buried inside geometry are dropped and filled from their neighbors; thin triangles are rasterized conservatively.
- Directional lightmaps (option, off by default), one more texture per lightmap, so normal maps show in baked light. **Dominant
  Direction** is Unity's format, for any shader. **MonoSH** (L1 spherical harmonics, monochrome direction) is Bakery's format, for
  shaders that read it: turn it on in the material (Bakery Standard: *Enable MonoSH*, Mochie Standard: *Bakery Mode* MONOSH, VRChat
  Standard Lite: *Lightmap Type* MonoSH). Shaders without it still show these lightmaps, through Unity's own decoding.
- **SH** and **RNM**, Bakery's other two formats, with 3 and 2 more textures per lightmap. SH is MonoSH with a direction for each color: the best one where lights of
  different colors meet. RNM is older, for shaders that read nothing else. The maps are within 0.015 of Bakery's for lamps and the sun, SH also for
  skies (RNM: 0.07). Turn SH or RNM on in every material: others look wrong with these lightmaps, and the bake says how many there are. The
  `AnyBake Storage` binds the maps to each renderer (`_RNM0`, `_RNM1`, `_RNM2`, `bakeryLightmapMode`), so they do not work in VRChat worlds.
- Seam fixing: along every UV seam, the lightmap read through one chart must match the read through the other, the
  way the GPU filters it. Solved by least squares over all the texels those reads touch, so texels move only as much
  as the seams need; the self-test seam goes from 0.375 to 0.013. Skipped where the texels are not on the seam's own
  surface, as on objects with less than a texel per chart.
- Long GPU passes are split by measured time, so heavy scenes do not trip the Windows GPU timeout.
- Alpha cutout: light passes through the holes of cutout materials (albedo alpha below the material's cutoff).
- Albedo and emission textures tint bounced light; sky light from the skybox or Unity's gradient / flat ambient colors.
- Low noise near lights: rectangle and disc lights that look big from a point are sampled over the solid angle they
  cover, and glowing surfaces are aimed at directly, picked by their power and their emission map's brightness (next
  event estimation with multiple importance sampling), so small lamps and large panels bake clean at 256 samples. First
  bounces, ambient occlusion and probe rays follow an evenly spread sequence (Owen-scrambled Sobol).
- Many lights: each point only looks at the lights whose range reaches it, through a grid.
- Point and spot falloff and spot cone shape follow Unity (legacy curves in the built-in pipeline, inverse square and the
  light's inner angle otherwise); lights set to "No Shadows" cast none. Rectangle and disc lights, as in Unity's bake, have
  no falloff to their range and stop where their centre is farther than range + half their size (half diagonal; half the
  disc's Area Size). Disc lights match Unity's bake within 0.5%. Emissive surfaces
  light their front side only (both with Double Sided Global Illumination), and always glow: Unity's own bake draws emission in the emitter's lightmap, so it drops
  the light of glowing faces thinner than a texel (common on merged or badly unwrapped lamp meshes). The bake window
  lists those emitters (AnyBake is brighter near them than Unity) and selects them in one click. A Gradient environment is baked from Unity's own ambient probe, as Unity does (within
  1-3% of Unity's bake on open ground).
- Light color, intensity, color temperature and Indirect Multiplier are read the way Unity's bake reads them (including
  the built-in pipeline's non-linear intensity). Bounce color is the Standard / URP Lit META pass value (diffuse plus a
  little specular), not the raw albedo; other materials with a metallic or specular map, or in the specular setup, are rendered
  through that pass. Standard and URP Lit metals (Metallic of 0.5 or more, a metallic map counting by its average) reflect instead: rays go on
  as off a mirror or brushed metal, where Unity's bake gets next to nothing from them. Turn *Metals Reflect* off for Unity's look. Back faces absorb bounced light unless the material has Double Sided Global Illumination.
- Renderers with more materials than submeshes: the bounce color of the last material, the opacity of the first and the glow of the last
  that glows, as in Unity's bake.
- LOD groups: as in Unity, only LOD 0 blocks and bounces light; the other levels get lightmaps, which their own LOD 0
  does not darken.
- Meshes without lightmap UVs (UV2) fall back to their texture UVs, as in Unity. The window lists them and its
  **Generate Lightmap UVs** button turns on Unity's own import option for those models; the bake log says how many
  lightmaps such meshes take (texture UVs often tile far past 0..1 and then fill a whole lightmap each). With Bakery
  installed, Bakery's "Adjust UV padding" import step takes over and fails on models that contain empty meshes; the
  window says so.
- Denoise on bounced light with Intel Open Image Denoise, using the copy that ships inside the Unity editor (nothing to
  install, runs on the CPU, any GPU brand). If it is missing or turned off: a built-in edge-aware filter. Direct light is
  never blurred.
- Baked lights: fully baked. Mixed lights follow the scene's Lighting Mode, as in Unity: Baked Indirect (bounced light
  only), Subtractive (direct light baked too) or Shadowmask (bounced light plus each light's shadows in one of the four
  shadowmask channels, assigned like Unity does; lights past four overlapping ones become fully baked). Checked against
  Unity 6's own bake: same channels, shadowmask values within 0.01, and the same rendered result. Light probes (legacy
  and Adaptive Probe Volumes) also store how much of each Shadowmask light they see, so moving objects are shaded by
  static shadows as in Unity's bake (same values as Unity's at every probe of the test scenes, except probes lying
  exactly on a surface).

## Known limits

Each one is marked with a `shortcut:` comment in the code.

- Baked highlights need a shader that reads it (see above). Light cookies: as Unity's bake, their alpha, or their color without an alpha
  channel; the sun's is not baked in HDRP 17.
- Light probes: Unity has no API to create a scene's probe set, so the first bake of a scene without one runs Unity's own
  bake once at its cheapest settings to place the probes (10 - 35 s on the level below), and again whenever probes were
  moved, added or removed since. Probes inside geometry (more than a quarter of their rays hit back
  faces) take the average of their 4 nearest open probes, instead of baking black.
- Open Image Denoise was only tried on Windows editors (2021.3, 2022.3 and 6000.0).
- Material textures are read from Standard / URP style properties at 256px. Other shaders (Shader Graph, custom) are
  rendered through their META pass (as are map-driven Standard / URP Lit materials): over one UV period when the pass
  repeats every period, else over the UV range the meshes use (a non-integer tiling inside the shader), at the same
  resolution, so a wide range is sampled coarsely. Materials that also have an emission map keep the one-period render.
- Custom shaders are rendered once per material on a plain quad: patterns placed by world position do not reach the bounce
  color. Vertex colors do when the shader multiplies its color by them (as ProBuilder's default material), one color per triangle.
  Shaders without a META pass (Unlit/Color, Unlit/Texture, Mobile/VertexLit) bounce their own color; Unity's bake makes them white
  (built-in pipeline) or gray (URP, HDRP). Terrains bounce their layers' color; Unity's bake made one white in the same test. Meshes
  without normals are lit; Unity bakes them black.
- Terrains: bounce color from each layer's average color. Trees block and bounce light (their LOD0 meshes, no lightmap
  of their own, as in Unity's bake; every instance is copied into the scene, so very large forests use a lot of memory).
  Holes let light through, as in Unity's bake. Details (grass) are ignored.
- Adaptive Probe Volumes: Unity's bake runs once at its cheapest settings to place the probes (AnyBake supplies the
  light), so the bake takes longer than with lightmaps alone. The seams between subdivision levels are not smoothed (an internal Unity step). A scene without a Baking Set gets one
  next to it, as Unity's Lighting window does.
- VRC Light Volumes: a lighting state keeps lightmaps, light probes and AnyBake Volumes, not them.
- AnyBake Volumes: Unity's own shaders do not read them; shaders that read Bakery volumes do, and so does any shader
  that includes `Runtime/AnyBakeVolume.hlsl` (hand-written or Shader Graph). A local volume binds
  renderers through their MaterialPropertyBlock, keeping what other scripts put in it. Axis aligned, no rotation after the bake, no shadowmask channel.
- With 0 bounces, glowing materials light nothing before Unity 6, and directly from it on, as in Unity's bakes.
- HDRP: without a Static Lighting Sky the sky is black, as in Unity's bake. The Static Lighting Sky is read as HDRP last
  rendered it, so (as for Unity's own bake) render one frame in the Scene view after changing it. Tube lights are not
  baked (neither does Unity). Gamma color space projects get a warning: AnyBake always bakes in Linear.
- Unity 2021.3: no Direct3D 12 (use Direct3D 11), so software ray tracing only. On Direct3D 12 the editor sometimes closed during a bake (4 of 19
  runs of the self-test, 178 bakes each): the Direct3D debug layer shows Unity updating one of its textures with an illegal call
  (`UpdateTileMappings`), which AnyBake never makes. AnyBake refuses to bake there and says what to change. Not seen in 2022.3 or Unity 6.
- Built-in pipeline spot lights: the outer 10% of the cone can come out 5-15% darker than Unity's bake.
- Light probes: Unity 2021.3's and 2022.3's bakes put about 6% less light in legacy probes than the light that reaches them
  (every light type, every band; its lightmaps match the exact light). Unity 6's does not, and AnyBake's probes match
  it exactly for the lights' own part. With Remove Ringing on, AnyBake keeps more contrast than Unity's bake, which is closer to the
  true light: 11% from Cycles instead of 22% on average in the stress test below. VRC Light Volumes keep Unity's softening, which their shaders expect.
- Light probes lit by rectangle lights: AnyBake's are within 4% of the exact value from 0.5 m to 4 m under a 4 x 4 m
  rectangle, Unity's own bake gives about half of it, so they differ from Unity's there. Near a large panel a probe
  also keeps how spread out its light is: half a metre under a 4 x 4 m panel, light reaching a sideways-facing
  surface is within 10% of the exact value (Unity's bake gets that side light right, only the light from above
  falls short).
- One atlas rectangle per renderer (the bounding box of its lightmap UVs, packed tightly but never rotated), no per-chart repacking.
- Directional lightmaps fall back to plain lighting on texels where differently oriented faces touch (small objects).
- Scenes baked separately can be loaded additively. Baking several open scenes at once gives them shared lightmaps, in
  the active scene's folder, and one AnyBake Storage each.
- Assumes a Linear color space project.
- Hardware ray tracing is DX12 only (no Vulkan RT / Metal yet) and needs Unity 2022.3 or newer.

## What "correct" means here

Matching Unity's bake shows that AnyBake is compatible, not that it is right: Unity's and Bakery's bakes have errors of their own. So three
things are checked apart:

- **Exact answers.** Lamps, sun shadow edges, glowing shapes and skies whose light has a formula: over 17 of them AnyBake is off by 0.4% on
  average and 2.1% at worst, Unity's bake by 0.4% and 3.1% (built-in pipeline, 2022.3). A closed glowing box gets the exact sum of all its
  bounces within 0.2% (in the self-test), and two lamps the sum of each alone.
- **Relations that must hold** whatever the right values are: all light doubled, the scene turned, moved by 1.2 km, made 100 times smaller or
  larger, its objects in another order. In 4 random scenes no object changes by more than 0.3%, and by 0.7% between the two backends.
- **An independent referee.** Blender's Cycles measured the light at 4320 points of 8 random scenes (72 objects; glowing and
  transparent materials, sun, rectangle and disc lights, sky, 1 to 4 bounces):

  | against Cycles | objects off by more than 3% and 0.006 | average error of a point | all light |
  |---|---|---|---|
  | AnyBake | 10 of 72 | 0.009 | +0.01% |
  | Unity Progressive GPU, no filtering | 25 of 72 | 0.019 | +0.13% |

- **Compatibility.** Scenes set up for Unity's bake should keep their look. Some of what AnyBake copies from Unity is not
  physical: the sun's soft shadows are as wide as if Baked Shadow Angle were a radius, a light's size only softens shadows (it shines as if
  from its centre), rectangle lights have no falloff to their range, and the built-in pipeline's falloff is not inverse square.
- **Where Unity is off,** AnyBake keeps the exact value: small glowing objects, and rectangle lights seen by light probes.

## Self-test

```
Unity -batchmode -projectPath <project using the package> -executeMethod AnyBake.SelfTest.Run -quit
```

Run it with `-force-d3d11` and with `-force-d3d12`, which also tests the hardware backend. Do not pass `-nographics`.

Verified on Unity 2021.3, 2022.3 and 6000.0 (Unity 6; D3D11, and D3D12 but in 2021.3; NVIDIA RTX 4070 Laptop): the built-in
pipeline on all three, URP 14 (2022.3) and 17 (Unity 6), HDRP 12 (2021.3), 14 (2022.3) and 17 (Unity 6); both backends
produce the same values. In Unity 2022.3 also on Vulkan, and on Windows' software adapter (WARP), the only one tested so far that
is not NVIDIA's. Checks that depend on the pipeline adapt to it (HDRP's
physical light units, its own sky, no legacy light probes when the project uses Adaptive Probe Volumes).

Against Unity 6's own Progressive GPU bake (same scene, 1024 samples, filtering off), in the built-in pipeline and URP:
sun, point, spot, rectangle, emissive and flat sky light agree within 0-7% at every measured floor point (URP spot cone
edges within 3%; built-in spot edges, see limitations), with and without linear light intensity, also out to each
light's range and in a closed room with 1 and 3 bounces. In HDRP 17 (physical units: lux, candela, nits), sun, point,
spot, rectangle and a gradient Static Lighting Sky agree within 0-3.5%, HDRP emissive within 5%.
About 80 small scenes (324 points: every kind of light, shadow settings, cookies, skies, materials, vertex colors, LODs, meshes
without normals...) were baked by Unity and AnyBake in five pipelines (built-in 2022.3 and Unity 6, URP 14 and 17, HDRP 14). They agree
within 3% or 0.006, but for points on a sharp edge, faded glowing materials (8% brighter), and what *Known limits* lists.
Random scenes too: 45 of them (334 objects of every shape, scale, material, shadow setting and kind of light) agree within 3% or 0.006
on 95% of the objects' averages in the built-in pipeline of 2022.3, and 30 (251 objects) on 99% in URP 14. The two ray tracing
backends agree on 90 more.
Against the exact integral, a small glowing box (a 1.2 x 0.26 x 0.02 m lamp 3.9 m above the floor, lying flat or on
its edge, 8192 samples) bakes within 8% at 9 of 10 floor points with AnyBake (16% low at the noisiest one); Unity's bake
ranges from 18% too dark to 61% too bright at the same points, so near small emitters a gap to Unity is often Unity's.

In an older test of a real VR game level (2.2 million triangles), direct light alone was within
2% of Unity's in all 12 views, and one of its ceiling lamps rebuilt alone (its rectangle light, no glowing mesh) within 0.5%.
Other Unity versions and AMD / Intel GPUs are not tested yet.

## Comparison with Unity and Bakery

A stress test made to find the limits of all three: 23 zones, 12,408 objects, 6.8 million triangles, 1,512 lights and 218 glowing meshes, baked in one go and measured against
Blender's Cycles. Unity 6000.0 (URP), RTX 4070 Laptop 8 GB, 2026-12-25. **It was written by the author of AnyBake**, so check it: the project, its scripts and every zone's result
are in [lightmap-bake-test](https://github.com/ImRyuma/lightmap-bake-test).

| | Time | Average error | Light probes, error | Lightmaps | Video memory on top of the desktop |
|---|---|---|---|---|---|
| **AnyBake, hardware ray tracing** | **5 min 00 s** | **5.5%** | 21.7%, **11.1%** without Remove Ringing | **16 (171 MB)** | 3.4 GB |
| AnyBake, software ray tracing | 8 min 52 s | **5.5%** | 21.8% | **16 (171 MB)** | **2.7 GB** |
| Unity Progressive GPU | 18 min 42 s | 8.2% | 38.7% | 22 (236 MB) | 2.8 GB |
| Bakery 1.98 | 24 min 48 s | 8.3% | 12.9% | 57 (450 MB) | 4.8 GB |

Settings: 40 texels per unit, 2048 px lightmaps, 5 bounces, no directional maps, and each baker's own defaults for the rest: AnyBake 256 samples, Unity 32 direct,
512 indirect and 256 environment samples, Bakery 16 GI samples. All three denoise. AnyBake and Unity are timed on the second of two bakes, Bakery on a single one.
The error is the average gap to Cycles at 500 points per zone (32,768 samples each, 131,072 in the four noisiest zones), leaving out the few points right next to a lamp.
Bakery's lamps fade a little differently with distance, so it is compared with a Cycles render that fades the same way.

*Remove Ringing* is a setting of Unity's light probe groups, on by default. It softens the light of the probes: less contrast, but no false dark spots. AnyBake and Unity apply it, Bakery
does not. Unity's probes were not measured without it.

Corrected on 2026-12-26: the test read every lightmap half a texel off, which made all three look worse (6.4%, 8.7% and 8.8% before). The same bakes were measured again, except AnyBake's with
hardware ray tracing, baked again with the version after 0.6.0-beta.1; its time is still that of 0.6.0-beta.1.

![Ten of the zones baked with Unity, Bakery and AnyBake, next to Cycles, with each one's average error](Docs~/compare.jpg)

- **Zone by zone it is close**: AnyBake is the most accurate in 9 of the 23, Bakery in 8, Unity in 7 (ties count for both). AnyBake's average is lower because it has fewer large misses.
- **All three miss** the light that mirrors and polished metal send on (about 25% too dark in that room), and blur shadows finer than a texel (the blinds).
- **Bakery** is ahead in the forest, under water and with hundreds of lamps, and its light probes are the most accurate with default settings. It spreads this scene over more lightmaps than the others.
- **Unity is ahead** where light comes through a door left ajar. Its lamps 1 cm across leave the room blotchy, and parts of a table 5 km from the origin stay black.
- **AnyBake** leaves soft blotches behind the door ajar, is 9% too dark around the tiny lamps, and grainier than the others in the room with 300 lamps.

**The version in this repository is newer than this table**: it bakes sharper lightmaps, with less noise, and has not been measured on the whole scene yet. Expect longer bakes and larger lightmaps: a build
halfway there took 9 min 15 s (a first bake) and 281 MB, for an average error of 3.3%.

Some of AnyBake's hardware bakes of this scene ended with a graphics driver error that closed the editor. Its cause is not known.

## License

AnyBake is licensed under the GNU General Public License, version 3 ([LICENSE](LICENSE)), with a
[runtime exception](RUNTIME-EXCEPTION.md):

- **Games:** you can ship AnyBake's runtime files and everything it bakes (lightmaps, probes, volumes) in any game,
  free or commercial, open or closed, without your game becoming GPL.
- **AnyBake itself:** if you distribute AnyBake or a modified version of it, alone or inside another tool, it stays
  under the GPL, with its source code.

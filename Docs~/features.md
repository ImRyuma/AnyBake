# Features and limits

[README](../README.md) · [Guide](guide.md) · [Help](help.md) · **Features and limits** · [Accuracy](accuracy.md)

What AnyBake does, how close it comes to Unity's own bake, and [what it does not do](#known-limits). To use these features, see the [Guide](guide.md).

- [Lights](#lights)
- [Materials and objects](#materials-and-objects)
- [Lightmaps](#lightmaps)
- [Probes and volumes](#probes-and-volumes)
- [Builds and VRChat](#builds-and-vrchat)
- [Known limits](#known-limits)

## Lights

- Directional, point, spot, rectangle and disc lights (direct + shadows, anti-aliased inside each texel), multi-bounce
  diffuse GI. In HDRP also the pyramid and box spot shapes.
- Baked lights: fully baked. Mixed lights follow the scene's Lighting Mode, as in Unity: Baked Indirect (bounced light
  only), Subtractive (direct light baked too) or Shadowmask (bounced light plus each light's shadows in one of the four
  shadowmask channels, assigned like Unity does; lights past four overlapping ones become fully baked). Checked against
  Unity 6's own bake: same channels, shadowmask values within 0.01, and the same rendered result. Light probes (legacy
  and Adaptive Probe Volumes) also store how much of each Shadowmask light they see, so moving objects are shaded by
  static shadows as in Unity's bake (same values as Unity's at every probe of the test scenes, except probes lying
  exactly on a surface).
- Soft shadows from each light's Baked Shadow Radius / Baked Shadow Angle, with the width and profile of Unity's own bake (within
  0.02 of the light's brightness across the edge, built-in 2022.3 and Unity 6; URP 14 for the sun).
- Light cookies, on every kind of light the render pipeline passes them for, with its size and offset: mostly within 0.5%
  of Unity's bake, area lights within 5%. They follow the project's baked cookies editor setting. [IES files](guide.md#ies-files) become cookies.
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
- Low noise near lights: rectangle and disc lights that look big from a point are sampled over the solid angle they
  cover, and glowing surfaces are aimed at directly, picked by their power and their emission map's brightness (next
  event estimation with multiple importance sampling), so small lamps and large panels bake clean at 256 samples. First
  bounces, ambient occlusion and probe rays follow an evenly spread sequence (Owen-scrambled Sobol).
- Many lights: each point only looks at the lights whose range reaches it, through a grid.
- Ambient occlusion (Advanced mode), with Unity's Max Distance, Indirect Contribution and Direct Contribution: within
  2% of Unity's bake along the floor next to a cube (max distance 0.5 to 2 m, contributions 1 to 2.5, direct and
  indirect light). With the denoiser on, ambient occlusion gets one pass of the edge-aware filter.

## Materials and objects

- Albedo and emission textures tint bounced light; sky light from the skybox or Unity's gradient / flat ambient colors.
- Transparent materials (Render Type Transparent) let 1 - alpha of the light through each surface, uncolored, as in
  Unity's bake; alpha cutout materials let it through below their cutoff. Stained glass: a shader with a `_TransparencyLM` texture
  colors the light with it, as in Unity's GPU bake (within 0.007, built-in 2022.3). Its alpha then does not count.
- Alpha cutout: light passes through the holes of cutout materials (albedo alpha below the material's cutoff).
- Renderers with more materials than submeshes: the bounce color of the last material, the opacity of the first and the glow of the last
  that glows, as in Unity's bake.
- Cast Shadows and Receive Shadows of renderers, and Cast Shadows of terrains, count as in Unity's bake.
- Skinned meshes marked *Contribute GI* (statues, furniture, cloth) block and bounce light and get a lightmap, in the pose they have when
  the bake starts. Those with an *Animator* or *Animation* that has something to play are left out, as anything that moves.
- LOD groups: as in Unity, only LOD 0 blocks and bounces light; the other levels get lightmaps, which their own LOD 0
  does not darken.
- Meshes without lightmap UVs (UV2) fall back to their texture UVs, as in Unity. The window lists them and its
  **Generate Lightmap UVs** button turns on Unity's own import option for those models; the bake log says how many
  lightmaps such meshes take (texture UVs often tile far past 0..1 and then fill a whole lightmap each). With Bakery
  installed, Bakery's "Adjust UV padding" import step takes over and fails on models that contain empty meshes; the
  window says so.

## Lightmaps

- Directional lightmaps (option, off by default), one more texture per lightmap, so normal maps show in baked light. **Dominant
  Direction** is Unity's format, for any shader. **MonoSH** (L1 spherical harmonics, monochrome direction) is Bakery's format, for
  shaders that read it: turn it on in the material (Bakery Standard: *Enable MonoSH*, Mochie Standard: *Bakery Mode* MONOSH, VRChat
  Standard Lite: *Lightmap Type* MonoSH). Shaders without it still show these lightmaps, through Unity's own decoding.
- [AnyBake's own shaders](guide.md#anybakes-shaders) read every format, and the bake sets it on their materials.
- **SH** and **RNM**, Bakery's other two formats, with 3 and 2 more textures per lightmap. SH is MonoSH with a direction for each color: the best one where lights of
  different colors meet. RNM is older, for shaders that read nothing else. The maps are within 0.015 of Bakery's for lamps and the sun, SH also for
  skies (RNM: 0.07). Turn SH or RNM on in every material: others look wrong with these lightmaps, and the bake says how many there are. The
  `AnyBake Storage` binds the maps to each renderer (`_RNM0`, `_RNM1`, `_RNM2`, `bakeryLightmapMode`), so they do not work in VRChat worlds.
- Denoise on bounced light with Intel Open Image Denoise, using the copy that ships inside the Unity editor (nothing to
  install, runs on the CPU, any GPU brand). If it is missing or turned off: a built-in edge-aware filter. Direct light is
  never blurred.
- Seam fixing: along every UV seam, the lightmap read through one chart must match the read through the other, the
  way the GPU filters it. Solved by least squares over all the texels those reads touch, so texels move only as much
  as the seams need; the self-test seam goes from 0.375 to 0.013. Skipped where the texels are not on the seam's own
  surface, as on objects with less than a texel per chart. Direction maps, SH maps and shadowmasks get the same; RNM maps do not (their directions turn
  with each chart). Between two objects: only where they share a whole edge, end to end, in the same lightmap.
- Round objects of few sides are lit as the round shape their smooth normals stand for (Hanika 2021, as Cycles does), by lamps and the sun.
- Lightmap UVs that overlap, a common cause of dark blotches, are found during the bake: the log names the worst objects and the window
  selects them.
- Texels buried inside geometry are dropped and filled from their neighbors; thin triangles are rasterized conservatively.
- Memory: objects are placed by their shape, small ones in the holes of big ones. The last lightmap shrinks to the smallest size its objects fit in, square or half as high (with up to 5% less detail if that halves it), and the bake log says how much the lightmaps take,
  how full they are and which objects use most of them.
- Long GPU passes are split by measured time, so heavy scenes do not trip the Windows GPU timeout.

## Probes and volumes

- Light probes (L2 spherical harmonics, direct + bounced light + sky), traced on the GPU with the lightmaps. Remove
  Ringing (on by default on probe groups) softens them only as much as it takes for no side to get less than no light: less than Unity's bake does.
- *GameObject > Light > AnyBake Light Probes* places light probes along the selected scenery, or along everything that is baked
  when none is selected, 2 m apart (more in big scenes, for at most 8000), and none inside walls or under floors. Edit the group afterwards as any other.
- Adaptive Probe Volumes (Unity 6, URP and HDRP 17.0.4 or newer): Unity places the probes, AnyBake lights them and Unity's own
  post-processing finishes them. Within 1-3% of Unity's APV bake per probe (direct light alone: identical), same
  probes flagged as inside geometry.
- Probe volumes (any pipeline, any Unity version): add an **AnyBake Volume** (**GameObject > Light > AnyBake Volume**
  makes one around everything that is baked), size its box, and the bake fills it with probes at each voxel (L1
  spherical harmonics in 3D textures). They are stored and bound the way Bakery Volumes are, so shaders that read
  Bakery volumes (common in VRChat worlds) light by them per pixel; your own shaders can read them too (see the [Guide](guide.md#probe-volumes-in-your-own-shaders)).
  Voxels buried in geometry take their open neighbours' light. A global volume lights everything; a local one, the
  renderers inside it, and moving objects that carry an **AnyBake Volume Receiver** (as Bakery's volume trigger).
- [VRC Light Volumes](https://github.com/REDSIM/VRCLightVolumes) 3.0 or newer: set *Baking Mode* to **Custom Lightmapper** on the Light
  Volume Manager, and every bake (also **Light Probes Only**) lights them. Compared with Unity's bake of the same volumes (3.0.1, two
  volumes, one turned): 6% brighter, as Unity 2022.3's probes are too dark (see [Known limits](#known-limits)), and directions within 5%. In the other
  modes AnyBake leaves them as they are.
- Baked reflection probes are rendered again after the lightmaps (Unity's Generate Lighting does the same), so shiny
  surfaces reflect the new lighting. In HDRP (checked in HDRP 12, 14 and 17) the baked reflection and planar probes are rendered
  by HDRP's own probe baking, as their Bake button does.

## Builds and VRChat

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

## Known limits

Each one is marked with a `shortcut:` comment in the code.

**Setup**

- Unity 2021.3: no Direct3D 12 (use Direct3D 11), so software ray tracing only. On Direct3D 12 the editor sometimes closed during a bake (4 of 19
  runs of the self-test, 178 bakes each): the Direct3D debug layer shows Unity updating one of its textures with an illegal call
  (`UpdateTileMappings`), which AnyBake never makes. AnyBake refuses to bake there and says what to change. Not seen in 2022.3 or Unity 6.
- Hardware ray tracing runs on DX12, or beside an editor on DX11 (no Vulkan RT / Metal yet), and needs Unity 2022.3 or newer.
- Assumes a Linear color space project.
- Open Image Denoise was only tried on Windows editors (2021.3, 2022.3 and 6000.0).

**Lights and skies**

- Built-in pipeline spot lights: the outer 10% of the cone can come out 5-15% darker than Unity's bake.
- Baked highlights need a shader that reads it: [AnyBake's](guide.md#anybakes-shaders), or [yours](guide.md#highlights-from-baked-light). Light cookies: as Unity's bake, their alpha, or their color without an alpha
  channel; the sun's is not baked in HDRP 17.
- HDRP: without a Static Lighting Sky the sky is black, as in Unity's bake. The Static Lighting Sky is read as HDRP last
  rendered it, so (as for Unity's own bake) render one frame in the Scene view after changing it. Tube lights are not
  baked (neither does Unity). Gamma color space projects get a warning: AnyBake always bakes in Linear.
- With 0 bounces, glowing materials light nothing before Unity 6, and directly from it on, as in Unity's bakes.

**Materials and objects**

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

**Lightmaps**

- Each renderer keeps the layout of its lightmap UVs: it is placed as one piece, never rotated, and its charts are not repacked.
- Directional lightmaps fall back to plain lighting on texels where differently oriented faces touch (small objects).
- Scenes baked separately can be loaded additively. Baking several open scenes at once gives them shared lightmaps, in
  the active scene's folder, and one AnyBake Storage each. *Lightmaps Per Scene* gives each its own instead.
- Seams are not smoothed between objects of different lightmaps, so nor between two lightmap groups.

**Probes and volumes**

- Light probes: Unity has no API to create a scene's probe set, so the first bake of a scene without one runs Unity's own
  bake once at its cheapest settings to place the probes (10 - 35 s on the level below). Probes moved, added or removed since are
  placed by AnyBake, except with several scenes open or with all probes in one plane, when Unity's bake runs again. Probes inside geometry (more than a quarter of their rays hit back
  faces) take the average of their 4 nearest open probes, instead of baking black.
- Light probes: Unity 2021.3's and 2022.3's bakes put about 6% less light in legacy probes than the light that reaches them
  (every light type, every band; its lightmaps match the exact light). Unity 6's does not, and AnyBake's probes match
  it exactly for the lights' own part. With Remove Ringing on, AnyBake keeps more contrast than Unity's bake, which is closer to the
  true light: 8% from Cycles on average in the [stress test](accuracy.md#comparison-with-unity-and-bakery), Unity 38%. VRC Light Volumes keep Unity's softening, which their shaders expect.
- Light probes lit by rectangle lights: AnyBake's are within 4% of the exact value from 0.5 m to 4 m under a 4 x 4 m
  rectangle, Unity's own bake gives about half of it, so they differ from Unity's there. Near a large panel a probe
  also keeps how spread out its light is: half a metre under a 4 x 4 m panel, light reaching a sideways-facing
  surface is within 10% of the exact value (Unity's bake gets that side light right, only the light from above
  falls short).
- Adaptive Probe Volumes: Unity's bake runs once at its cheapest settings to place the probes (AnyBake supplies the
  light), so the bake takes longer than with lightmaps alone. The seams between subdivision levels are not smoothed (an internal Unity step). A scene without a Baking Set gets one
  next to it, as Unity's Lighting window does.
- AnyBake Volumes: Unity's own shaders do not read them; shaders that read Bakery volumes do, and so does any shader
  that includes `Runtime/AnyBakeVolume.hlsl` (hand-written or Shader Graph). A local volume binds
  renderers through their MaterialPropertyBlock, keeping what other scripts put in it. Axis aligned, no rotation after the bake, no shadowmask channel.
- VRC Light Volumes: a lighting state keeps lightmaps, light probes and AnyBake Volumes, not them.

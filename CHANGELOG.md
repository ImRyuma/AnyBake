# Changelog

## Unreleased

- **AnyBake's own shaders**, *AnyBake/Standard* (built-in pipeline, VRChat worlds) and *AnyBake/URP Lit*: Unity's lit shaders, with highlights from
  baked light, every lightmap format (the bake sets it on the materials), AnyBake Volumes, and options to smooth coarse lightmaps, to dim
  reflections in the dark and to keep far highlights from flickering. *Use AnyBake's Shaders* (Advanced) switches a scene's materials at once.
- **Fixed: bands and blocks around lamps on MonoSH and Dominant Direction lightmaps.** Their direction maps were compressed too much. They take the same
  video memory as before on PC, about twice as much on Android; set *Compression* to *Low Quality* there to go back.
- **No line between objects that continue each other**, such as pieces of a wall or a floor, when they share an edge and a lightmap. *Fix Seams* did this within one object
  only. It now also covers direction maps, SH and shadowmasks.
- Light on round objects of few sides fades smoothly, instead of ending in steps where their flat sides turn away.
- **Most Lightmaps** (Advanced): a limit on the number of lightmaps; the detail is lowered until everything fits.
- **Lightmaps Per Scene** (Advanced, with several scenes open): each scene gets lightmaps of its own, so that loading one does not load the others'.
- **Lightmap groups**: an *AnyBake Lightmap Group* on an object gives it and its children lightmaps of their own, with their own size and number. Switching from Bakery keeps its groups.
- **Skinned meshes** marked *Contribute GI* are baked, in the pose they have. They were left out.
- **Light probes moved, added or removed** no longer cost a bake by Unity (10 to 35 s on a big scene): AnyBake places them itself, in less than a second. Only a scene's first
  bake still runs Unity's, now without the scene's objects, which it does not need for that: 0.4 to 0.9 s instead of 2.2 to 3.5 s with 4000 cubes and spheres.
- **Fixed**: after a scene's first bake, reflection probes in prefabs kept an override of their *enabled* box, so that a later change of the prefab did not reach them.
- **Fixed**: scenes whose light probes are not on a grid ran Unity's bake again at every bake.
- **AnyBake Volumes can turn** around the vertical axis (*Rotate Around Y*). Switching from Bakery keeps the turn of its volumes.
- **IES files**: right-click one, *Create > AnyBake > Light Cookie From IES File*, and set the cookie on a point light. Switching from Bakery does it for its IES lights.
- **Show Texels In Scene View**: before a bake, the lightmap texels each object would get, and about how many lightmaps to expect.
- Scenes switched from Bakery keep the color of its *Light Filters*.
- **Fixed**: the progress bar went back, and the time left jumped up, when a lightmap's noisy parts got their extra samples.
- **Fixed**: scenes switched from Bakery came out too bright near glowing objects with *Cast Shadows* off, such as neon strips. Bakery bakes no light from them, and AnyBake now does the same there.
  *Shadowless Glow* (Advanced) gives it back, as much as you like, for more light and color.
- **Reflection probes take half the time in a scene's first bake**: the pass that lets them see each other's metals is rendered small.
- **Unity 6.3, 6.7 and the beta of Unity 7** are tested. Fixed there: HDRP lights baked 3.14 times too bright from 6.5 on; in Unity 7, *AnyBake/URP Lit* too dark, and Open Image
  Denoise not found. Cookies are always baked from 6.3 on, as in Unity's own bakes, which dropped the setting.
- **Less memory for the same detail**: objects are placed by the shape of their lightmap UVs, not by the rectangle around them, so small ones fill the holes of big ones. The
  last lightmap can also be half as high as wide. Up to 5% less detail on it is accepted when that halves it. In three VRChat worlds this saved from nothing to half of the memory, depending on the detail asked.
- **Noisy parts of a lightmap bake faster**: only the blocks still noisy are traced, side by side. They get at most 4096 samples.
- **Go Back to Bakery**: puts back everything *Switch from Bakery* changed, with Bakery's own lightmaps and light probes, and keeps AnyBake's bake in a copy of the scene.
- **Fixed** in *Switch from Bakery*: a scene baked plain became MonoSH, twice the memory, when one material was set to SH; volumes of a fixed resolution got another one; volumes with
  baking off were baked; materials bound to a Bakery volume kept its old light; *Clear* lost the scene's settings. It also names more of what has no equivalent.
- **Emission Intensity** (Advanced): how much light glowing materials give. Switching from Bakery takes over its *Emissive Boost*.
- **Hardware ray tracing in projects on DirectX 11**, such as VRChat worlds, with nothing to set up. Bakes of a minute or more start a second Unity, without a window and on DirectX 12, that only traces the rays. The project and the editor stay on DirectX 11. Needs Unity 2022.3 or newer.
- Bakes of a few lightmaps no longer spend most of their time on the noisy parts, above all with many samples.
- **Bake says when it will take long** (10 minutes or more, very roughly), with the settings that make it so, and offers lighter ones: those taken over from Bakery can be
  heavy. From a project's second bake on, the time comes from the speed of the last one, on that card and in that scene. *Simple* now shows the numbers behind *Quality* and *Lightmap Detail*, and the progress bar those of the bake.

## 0.7.0-beta.1 - 2026-12-29

- **Time saved**: one piece of colored glass no longer doubles the rays of the whole scene, a path of light that ends makes room for the next at
  once, light too faint to be seen gets fewer rays, and the denoiser works on a lightmap while the card traces the next one. This pays for
  part of the work below: the stress test takes 7 min 26 s on an RTX 4070 Laptop (3.3% off, 281 MB of lightmaps). It took 5 min 00 s with 0.6.0-beta.1, with one zone less
  (5.5% off, 171 MB).
- The first bake of a scene with light probes, and the saving of its lightmaps, take less time.
- With a ray tracing card, the check of the computer before the first bake takes seconds instead of minutes, and no longer makes the bakes after it
  1.5 times slower: software ray tracing is only tested when it is used.
- **Sharper lightmaps**: *Texels Per Unit* is now what objects really get. An object whose lightmap UVs fill part of their square got fewer,
  and blurry shadows. **Scenes baked before get more and larger lightmaps, and longer bakes**; lower *Texels Per Unit* to go back.
- Large floors too long for one lightmap lose detail along their length only, and get up to half as much again across it.
- **Less noise where light is hard to find** (a door ajar, a lit crack): those parts of a lightmap get up to 16 times the samples. The total is limited, so that a scene full of such places does
  not bake for hours, and parts too dark for their noise to be seen are left out.
- **Cleaner bounced light**: the faint scratches and stray marks the denoiser left on dark walls and along edges are gone. Clean light keeps its peaks,
  and lamps' own shadows are not touched. Glows no longer have a square around them.
- Shadows of thin slanted things (blinds, fences) are smooth lines instead of stairs, and no longer come and go.
- **Metals and mirrors reflect light** (Standard and URP Lit): they were nearly black to the bake, as in Unity's. A room of mirrors and metal balls goes
  from 25% to 6% away from Cycles. Scenes with metals bake brighter; *Metals Reflect* (Advanced mode) turns it off.
- **Light probes keep their contrast**: *Remove Ringing* now takes away only what would be light below zero. On average they go from 22% to 11% away from Cycles.
- Less noise in rooms lit by several glowing objects: each ray picks among a few of them the one that lights it most.
- **Tiny glowing lamps** close to a wall: no more blotches, and no more light lost to the denoiser (a room lit by lamps of 1 cm was 10% too dark). Paths now also start from the lamp.
- Fixed: black and dark red fringes where a dark room meets a much brighter one across a wall, and blotches along the edges of dark surfaces. The denoiser now
  sees every texel relative to the light around it; shadows in dark rooms are sharper too.
- Panes of glass and other transparent surfaces let the exact share of a lamp's light through, without grain.
- Fixed: the lowest row of texels of a wall or a box standing on a floor could lose up to half of its light (a dotted dark line).
- Fixed: far from the origin (kilometers), shadows of small objects were too light.
- Shorter passes on the graphics card: some took up to three times longer than planned, enough for Windows to reset the driver on some cards.
- **Unity 6.5 and newer**: AnyBake no longer stops at compile errors there (checked against Unity's published sources, not yet run).
- After a crash or a closed editor, the AnyBake window and *Copy Report* say where the bake was.
- Fixed: after *Switch from Bakery*, another scene opened next lost its sky, and closing Unity before the first bake lost the settings.
- Fixed: canceling the first bake of a scene lit by Unity lost Unity's lighting. It is put back now.
- Fixed: *Selected Only*, with scenes baked apart open together, could write into the wrong scene's lightmaps.
- Fixed: the glow of custom shaders with HDR colors was several times too bright, and legacy Self-Illumin materials gave no light.
- Fixed: Tree Creator leaves cast the shadow of whole cards.
- Fixed: direction maps and ambient occlusion stayed grainy on objects with a low Scale In Lightmap.
- Fixed: *Compression* had no effect on direction maps and shadowmasks.
- Fixed: closing Unity during the first system check made AnyBake refuse to bake.
- Fixed: a scene saved while a lighting state was shown lost its bake settings, and merged scenes could show old lightmaps after a bake.
- Fixed: colored glass could tint light twice with hardware ray tracing on some graphics cards.
- Simple mode raises the lightmap size with High and Very High detail: large floors stayed at 10 texels per meter. This takes more video memory.
- `BakeScenes` refuses a scene still set up for Bakery, instead of baking it without its lights.
- Shorter README, with a [guide](Docs~/guide.md) to every setting and a [help page](Docs~/help.md) for the usual problems.

## 0.6.0-beta.1 - 2026-12-25

- **Switch from Bakery**: one button takes over a scene set up for Bakery, with its lights, sky, glowing meshes, volumes, settings and materials. The lights
  keep their brightness, falloff and shadow softness (within 3% of Bakery's own bakes in most cases).
- **SH and RNM lightmaps** (Advanced mode, *Directional*), in Bakery's formats, for the shaders that read them: SH keeps the direction of each color,
  so lights of different colors shape a normal map apart. For games; VRChat worlds keep MonoSH, since VRChat removes the script that binds the others.
- Fixed: saving a bake into the same prefab a second time was not applied, and left the prefab without its lightmaps.
- Software ray tracing is about 20% faster on a level of 2.2 million triangles.
- **Hundreds of lamps** bake faster: a room with 1200 lamps takes about a quarter of the time, for the same light.
- Less grain in the light of area lights, and in their soft shadows.
- Fixed: the bounced color of a material was wrong when its shader's Meta pass has no name. It is now found by its tag, as in Unity.
- The first bake with software ray tracing after this update compiles its shader for longer: about a minute and a half on a fast laptop, once.

## 0.5.1-beta.1 - 2026-12-23

- **VRC Light Volumes** (3.0 or newer) are lit by the bake: set *Baking Mode* to *Custom Lightmapper* on the Light Volume Manager.
- **Unity 2021.3: Direct3D 12 is no longer supported**, and hardware ray tracing with it. A bug in that Unity version could close the editor
  during a bake; AnyBake now refuses and says how to switch to Direct3D 11. Unity 2022.3 and Unity 6 are not affected.
- In their Progressive mode, a bake that had to place light probes first overwrote baked VRC Light Volumes with a rough light. They are left alone now.

## 0.5.0-beta.1 - 2026-12-23

- **Lighting states**: keep bakes under a name (day, night, power off) and switch between them in the game with
  `AnyBakeStorage.Show("Night")`: lightmaps, light probes, volumes and reflection probes.
- **Highlights from baked light** in your own shaders and Shader Graph (URP), from MonoSH lightmaps: `Runtime/AnyBakeMonoSH.hlsl`.
- **Stained glass**: shaders with a `_TransparencyLM` texture color the light that goes through them, as in Unity's bake.
- **Selected Only**: bakes the selected objects again and keeps the rest of the lightmaps.
- **Light probes placed for you** along the scenery, none inside walls: *GameObject > Light > AnyBake Light Probes*.
- **Prefabs that keep their lighting** (*GameObject > Light > Save AnyBake Lighting Into Prefab*): rooms and props made while the
  game runs are lit by their baked lightmaps.
- **Scenes baked in a row**, also from the command line, with an exit code; an event when a bake is done.
- The last lightmap shrinks to the smallest size its objects fit in: down to a quarter of its memory, or less. The bake log says how much
  memory the lightmaps take and which objects use the most.
- **Skies with a small bright sun** (HDR pictures) are aimed at: 12 to 30 times less noise at the same samples and time.
- Under a roof or ceiling made of one face, seen from behind, the ground baked black. It keeps its light now (0.850 in the middle of a
  test room, as the exact light; Unity's bake gives 0.079 there as soon as light bounces).
- Hardware ray tracing: light bounced off triangles several kilometers wide lost 4 to 15% (a sea, a ground plane).
- The self-test checks a closed glowing box against its exact light (within 0.2%), and two lamps against each alone.
- Unity 6, hardware ray tracing: the first pass of the first bake after opening the editor took cutout and transparent surfaces for
  solid ones, which darkened what is behind them (6% in a 64 sample bake).
- Objects whose lightmap UVs overlap, a common cause of blotches, are found during the bake and selected from the window.
- Light probes near large area lights spread their light a little more exactly (up to 8% for a light that fills half the view).
- The system check also tests a cutout and a bounce, which it could pass while they were broken, and its results can be copied for a
  bug report. A scene with more triangles than the graphics card takes gets a clear message.
- **MonoSH lightmaps** (Advanced mode, *Directional*): sharper relief from normal maps, and highlights from baked light, in the format of
  Bakery's MonoSH, which many VRChat shaders read (Bakery, Mochie, VRChat's own Standard Lite). As many textures as Dominant Direction.
- **Light Probes Only** and **Reflection Probes Only** (Advanced and Expert modes): bake those again and keep the lightmaps (HordeVR's 7861 light probes: 6 s, a whole bake 39 s). From scripts:
  `Baker.BakeLightProbes(settings)` and `Baker.BakeReflectionProbes()`.
- Closer to Unity's bake, found by baking about 135 random scenes (1000 objects) with both and with each light alone:
  - Soft shadows: the sun's are twice as wide as before (Unity takes the shadow angle as a radius), and every light's edge has Unity's
    profile. Shadow Radius and Shadow Angle only soften shadows; they no longer dim the light (12% under a point light 2 m up with a 1 m radius).
  - Rounded transparent objects take all of their direct light: they lost up to 25%.
  - Rounded glowing objects no longer light themselves, and rounded objects under an open sky get all of its light (up to 7% was lost on some texels).
  - More materials than submeshes: the last one's color, the first one's opacity and the last glow count. Only the first did.
- **Clear** keeps the lightmap folder when other scenes use it (baked together with this one, or copied from it): it went to the trash
  under them. Baking such a scene alone asks first, since it replaces the others' lightmaps.
- Clear also resets baked reflection probes, what volumes were lighting, and lights on inactive objects.
- Canceling while probe volumes bake leaves the last bake whole: light probes and the volumes already done were replaced.
- A new probe volume no longer takes over the textures of a disabled one. A local volume lets go of the static objects it lights when it
  is disabled or unloaded, and an object with a receiver when it is deactivated.
- Objects flattened to nothing along an axis (a Quad with a z scale of 0) baked invalid numbers (NaN).
- With 0 bounces, texels under objects are dropped as with more: they left a dark rim around them.
- Faces whose corner normals are more than 120 degrees apart baked black in the middle.
- Built-in pipeline and HDRP before Unity 6: Mixed area lights counted their size twice in their reach, so they could take a shadowmask
  channel of their own, or run out of channels, where Unity shares one.
- A terrain no longer marked Contribute GI keeps no lightmap from the last bake.
- Probe volumes in HDRP: the instructions now say to pass absolute positions (HDRP's are relative to the camera).
- *GameObject > Light > AnyBake Volume* from the Hierarchy makes one volume, not one per selected object.

## 0.4.2-beta.1 - 2026-12-22

- Light probes with Remove Ringing (on by default) follow Unity's bake more closely: only as much softening as each probe
  needs, instead of the most for all. Gap per axis 3.7% -> 1.1% on average, 25% -> 10% at worst.
- DX11 (the default of Unity 2021 and 2022): light probes stored Shadowmask lights as blocked everywhere, so moving objects got no
  light from them. Since 0.4.0.
- URP: rectangle and disc lights are baked whatever their Mode, as in Unity's bake. One left on Realtime or Mixed (a point light
  turned into an area light, say) was skipped or lost its direct light.
- Glowing materials with Double Sided Global Illumination light both sides, as in Unity's bake. Only the front did.
- With the environment set to Skybox and no skybox material, the ambient color lights the scene, as in Unity's bake. It baked black.
- The window saves the scene after a bake, or asks first when it had unsaved changes: the lightmap files are replaced at once, so
  closing without saving left the scene with wrong lighting.
- Unity 6: the window warns when Unity is set to bake the scene as it opens (Bake On Scene Load, for scenes that had Auto Generate
  on in an older version), which would replace AnyBake's lightmaps.
- The window no longer keeps a second copy of every lightmap in memory while it saves them (64 MB per 2048 px lightmap, on the GPU too).
- Meshes with zero or missing normals baked invalid numbers (NaN), which the denoiser could spread. They are lit by the direction
  their triangles face, as Unity's bake does for zero normals (it bakes meshes without any normals black).
- Vertex colors tint the bounced light of custom shaders that multiply their color by them, such as ProBuilder's default
  material: they bounced white. Within 2% of Unity's bake.
- Software ray tracing on slow GPUs: a sample of a whole lightmap can take longer than the 2 s Windows allows. The first one
  is now traced in tiles, and the rest too unless the whole lightmap fits in a short pass. Same image.
- Software ray tracing is faster (HordeVR 57 s -> 50 s): its triangle tree is built on all CPU cores (2 million triangles: 14 s -> 4.6 s, same tree).
  The tree can no longer get deeper than the GPU's stack, which would have lost triangles without a word.
- A warning when lightmaps are brighter than the platform's Lightmap Encoding can hold (Low Quality, Android's default before Unity 6,
  stops at 4.6): they looked flat and too dark on the device only.

## 0.4.1-beta.1 - 2026-12-22

- Software ray tracing (GPUs without DXR, or an editor not on DX12) crashed the editor on large scenes: at lightmap chart edges
  a ray without direction visited every triangle, and the pass ran past the 2 s Windows allows. HordeVR (2.2M triangles)
  now bakes in 57 s on the software backend. Same image.

## 0.4.0-beta.1 - 2026-12-22

- Light cookies are baked: directional, spot, point and area lights, with the size and texture the render pipeline gives
  Unity's bake. They follow the project's "Enable baked cookies support" editor setting. They were ignored.
- Less noise at the same speed: the first bounce of a texel, its ambient occlusion rays and each probe direction use an
  evenly spread sequence (Owen-scrambled Sobol) instead of random numbers. At 256
  samples, the error of bounced light drops 19% in a room and 49% outdoors. Probe rays cover the whole sphere: small
  glowing surfaces used to be missed by most probes and counted several times by the others.
- Lower LODs that have their own lightmap baked black: they sit inside their group's LOD 0. As in Unity's bake, it no
  longer blocks them.
- Meshes with quad topology (Keep Quads) are baked; they were left out.
- Materials: cutout and transparent ones with a metallic or specular map keep their texture's holes; the glow of custom
  shaders (Shader Graph) is baked; Shader Graph alpha clip works; detail maps, simple and unlit shaders, custom shaders
  named "Unlit/..." and terrain layers bounce the right color.
- Shadowmask: a spot light's mask stops at its cone, as Unity's; it erased the shadows of lights sharing its channel.
- Subtractive: light probes no longer hold the Mixed lights' own light (moving objects were lit twice) and store their
  occlusion. Pipelines without that mode (HDRP) bake as Baked Indirect, with a warning.
- HDRP 12 and 14 (Unity 2021.3, 2022.3): rectangle lights were baked as point lights, box and pyramid spots as cones.
  Now within 1.5% of Unity's bake (HDRP 14).
- Adaptive Probe Volumes with Sky Occlusion got the sky twice.
- Direction maps: light aimed at from glowing surfaces is stored with its true direction.
- Cancel is safe at every step: volumes are traced before anything of the last bake is replaced, Cancel during Adaptive
  Probe Volumes stops the bake, and the last lightmaps come back if Unity's probe placement had already run.
- Several open scenes: each gets its own AnyBake Storage, since a scene cannot keep references to another's objects
  (bindings were lost on save), and Clear only touches the active one.
- A GPU pass could run for seconds, and Windows reset the GPU, when a nearly empty lightmap was followed by a full one:
  each lightmap now starts with a short pass. The result no longer depends on how fast the GPU is.
- Contact shadows far from the origin: rays started up to 30 cm off the surface at 3 km, now 1.2 cm.
- Texels inside walls no longer darken the floor next to them through the denoiser. Rays that hit the back of a Double
  Sided GI material no longer make a texel or probe count as buried.
- Ambient occlusion: fully enclosed texels could bake as invalid numbers. Area lights lying in their lamp mesh's plane
  were partly blocked by it. Light probes behind glass got all or nothing of a hard-shadow light.
- 4096 px lightmaps were imported at 2048. Open Image Denoise is really tested before use: if it is missing, the built-in
  filter takes over instead of failing.
- A light changed from Baked to Realtime stayed dark after a re-bake. Unloading one copy of a scene took away the
  lightmaps of the other.
- AnyBake Volumes: objects that started inside a local volume never let go of it; disabling a volume now unbinds it. Each
  volume keeps its own files when others are added or renamed.
- Bake and Clear refuse to run in Play mode. The window keeps edited settings across script reloads, bakes scenes lit
  by probes only, points out Realtime lights, and warns about low video memory instead of refusing. Objects bigger than
  one lightmap, and files locked by version control, are reported.
- Faster end of the bake: seams are solved on one thread per color channel, lightmaps are encoded in parallel. HordeVR
  (3 lightmaps of 2048 px): seams 4.3 s -> 1.3 s, encoding 2.9 s -> 1.3 s, same image.
- Faster with many lights: every point only looks at the lights whose range reaches it, through a grid of light lists.
  Same image. HordeVR (265 lights): tracing the lightmaps 33.6 s -> 8.6 s, the light probes 3.9 s -> 0.8 s.
- Renderers and terrains with Cast Shadows Off no longer shadow lights, and renderers with Receive Shadows off take
  no shadows from them, in lightmaps and shadowmasks, as in Unity's bake. Both settings were ignored.
- Submeshes past the end of a renderer's material list (or any, with an empty list) are not drawn, so they no longer
  block light; in Unity 6 the same goes for empty material slots. They took the last material and blocked it.
- Holes of glowing alpha-cutout materials no longer glow, and transparent ones glow by their alpha. Next to a
  half-cut panel the floor got 0.33 instead of Unity's 0.096; now 0.094.
- The skybox's Intensity Multiplier scales the sky's gamma-space color, as in Unity's bake: at 2 the sky lights 4.5
  times more, not 2. Scenes with a multiplier other than 1 bake brighter or darker than before.
- Scenes without a Lighting Settings asset use Unity's default Lighting Mode (Shadowmask), not Baked Indirect.
- HDRP (Unity 6): pyramid and box spot lights are baked. They were skipped. Pyramid within 0.5% of Unity's bake on a
  floor; box identical inside its rectangle.
- HDRP: baked reflection and planar probes are rendered after the lightmaps too, through HDRP's own probe baking.
  Before, they kept the lighting they last saw until baked by hand.
- Ambient occlusion, as Unity's Lighting setting of the same name (Max Distance, Indirect Contribution, Direct
  Contribution), in the bake window's Advanced mode. Within 2% of Unity's bake next to a cube on a floor.
- Faster save: textures from the last bake that the new one overwrites are no longer deleted first (52 reflection probe
  textures took 4 s to delete one by one); stale ones go in one call. Lightmaps are imported once when their import
  settings are already right, not twice. HordeVR: 107 s -> 98 s. Overwritten textures keep their GUIDs.
- Faster bounces with many lights: where a bounce ray lands, one light is picked in proportion to the light it would
  bring there (weighted reservoir sampling), and only it gets a shadow ray, instead of every light. Unbiased.
  HordeVR (265 lights, 3 bounces): lightmaps 53 s -> 39 s, whole bake 107 s -> 92 s; error against a 4x-sample
  reference 5.0% -> 5.1% (3 runs each), mean brightness the same.
- Faster bounces: from the second bounce on, a path whose light has dimmed goes on with a probability of its brightness
  (Russian roulette, weighted so the result is unchanged on average). HordeVR (3 bounces): lightmaps 53 s -> 42 s.
  Bounced-light grain in a closed room: 8.45% -> 8.56% texel to texel, mean within 0.3%.
- Light probes follow Remove Ringing (LightProbeGroup.dering, on by default in Unity): band 1 x 0.5291, band 2
  x 0.1247, as Unity's bake does. It was ignored: probes had far stronger directional contrast than Unity's. Against
  Unity's bake (sun, point, spot, rectangle, 1 bounce, 12 probes x 6 axes) the worst axis was 39-79% off, now 11-17%.
- Custom shaders (Shader Graph and others) with a non-integer tiling inside them gave the wrong bounce color past one
  UV period: their META pass was rendered over one period and repeated. When the render does not repeat every period
  and the meshes go past it, it now covers the UV range they use.
- Baking with AnyBake after Unity's own Generate Lighting in the same editor session crashed the editor (Unity 2022.3)
  when the scene had light probes (Unity's LightProbes.bakedProbes setter, on the probe set Unity had just written). AnyBake now
  places the probes again in that case, from no lighting data, as it does when probes moved.
- Light probes got too much bounced light: the surfaces their rays bounce off took the lights without their cosine.
  With a sun 30 degrees above the horizon, a probe's light from the floor below was twice Unity's (0.916 against
  0.454); now 0.439. Lightmaps were not affected.
- Light probes far from the scene origin were placed again (Unity's bake run once more, 35 s on a test level) on
  every bake since 0.3.1: Unity keeps their positions up to 1.7 cm off at 3 km, so they never matched to the
  centimetre. They are now matched within 1 cm + 1e-5 of the largest coordinate.

## 0.3.1-beta.1 - 2026-12-19

- Builds: baked lights were drawn twice in players (in the lightmap and again in realtime), because a player reads which
  lights are baked from Unity's own lighting data, which AnyBake does not write. The AnyBake Storage now stores it and
  sets it when the scene loads: a Windows player of a test scene now matches the editor pixel for pixel (it was 33%
  brighter). Static batching was checked to work as is.
- VRChat worlds (and any build that strips AnyBake's components) lost their lightmaps since additive scene support: the
  storage removed its lightmaps when the build stripped it, before Unity saved the scene. It now leaves them while a
  player is built; such a player matches the editor pixel for pixel again.
- Light probes moved, added or removed after a first bake are picked up: the probe set is placed again when it no
  longer matches the probe groups (before, the old positions were baked until Unity's baked data was cleared).

## 0.3.0-beta.1 - 2026-12-19

First public beta. Licensed under the GNU GPL 3.0 with a runtime exception: games can ship AnyBake's runtime files and
everything it bakes under any terms; AnyBake itself, modified or not, stays GPL.

### What it does

- GPU path tracer for lightmaps and light probes, with two backends: hardware ray tracing (DXR) and a software BVH in a
  compute shader for any GPU with compute shader support.
- Directional, point, spot and rectangle lights, emissive surfaces and the scene's sky (skybox, gradient or flat color),
  multi-bounce diffuse light, alpha-cutout materials, LOD groups.
- Light settings read the way Unity's own bake reads them: color, intensity (linear or not), color temperature,
  Indirect Multiplier, soft shadows, spot cones, falloff and range.
- Mixed lighting modes: Baked Indirect, Subtractive and Shadowmask.
- Optional directional lightmaps, seam fixing, OIDN denoising (or a built-in filter), light probes in L2.
- Built-in pipeline and URP. HDRP is not supported yet (the window says so).
- System check before the first bake, a bake window with quality presets, progress and cancel, and a self-test.
- Generate Lightmap UVs button for models that lack them.
- Tested on Unity 2021.3, 2022.3 and 6000.0.

### Details

- Light probes keep how spread out an area light's light is (band 1 and 2 softened by the length of its average
  direction), instead of taking it all from one direction. Half a metre under a 4 x 4 m panel, light reaching a
  sideways-facing surface went from 23% to 91% of the exact value, light from above from 107% to 103%.
- Shadowmask: light probes and Adaptive Probe Volumes store each Shadowmask light's occlusion, as Unity's bake does, so
  moving objects are shaded by static shadows (before, they stayed fully lit). Same values as Unity's at every probe
  of the test scenes except probes lying exactly on a surface.
- Baked reflection probes are rendered after the lightmaps, as Unity's Generate Lighting does. Before, shiny surfaces
  kept reflecting the lighting the probes last saw (in the HordeVR test scene, rooms with steel walls looked 25-45%
  darker than Unity's bake; now within 2%). Built-in and URP only.
- Scenes loaded additively each keep their AnyBake lightmaps: a storage adds its lightmaps to the loaded ones instead of
  replacing them, and frees their slots when its scene unloads.
- Shadowmask channels follow Unity's light bounds: a spot only blocks a channel inside its cone, and rectangle and disc
  lights only within their range. Before, every area light overlapped every other light, so in scenes with a few
  mixed area lights the other mixed lights ran out of channels and became fully baked.
- Light probes near large rectangle and disc lights are no longer noisy: each sample takes 16 points on the light. Half
  a metre under a 4 x 4 m rectangle, probes came out anywhere from 30% too dark to 70% too bright; now within 4% of the
  exact value.
- A light probe beside a large area light gets that light from where it came from on average, measured about the
  light's nearest point, instead of from the light's centre: half a metre inside a 4 x 4 m panel's edge, the light from
  above went from 20% to 105% of the exact value.
- Rectangle lights are sampled over the solid angle they cover (Urena et al. 2013): far less noise close to them. On a
  floor under a 4 x 4 m rectangle at the default 256 samples, texel-to-texel noise went from 46% to 6.5% at 0.5 m and
  from 10.5% to 2.5% at 2 m; averages within 0.2% of the exact value.
- Disc lights sample their bounding square the same way and drop points outside the disc: under a disc of radius 2 m,
  noise went from 40% to 7% at 0.5 m and from 102% to 8.5% at 0.2 m.
- Glowing (emissive) surfaces are aimed at directly, like lights: each sample also picks an emissive triangle by its
  power and a point on it, weighed against the bounce ray that could hit it (multiple importance sampling). Around
  small glowing lamps, 256 samples now give what 8192 gave before (within 1-2%); far from them, 256 samples used to
  come out 40% too dark from noise. A triangle's chance to be picked follows its emission map's brightness at 16
  points inside it: a big mesh whose map glows in a few windows does not take the samples of the real lamps, and a
  glowing patch in the middle of a ceiling gets them.
- Local AnyBake Volumes and the volume receiver add their values to a renderer's MaterialPropertyBlock instead of
  replacing it, and a moving object leaving a volume gets its earlier block back: other scripts' values survive.
- Back faces absorb bounced light, as in Unity's bake, unless the material has Double Sided Global Illumination (they
  bounced it like front faces).
- Standard and URP Lit materials with a metallic or specular map, or in the specular setup, take their bounce color from
  their META pass (a metallic map bounced 4x too bright); now within 1% of Unity's bake.
- Transparent (blended) materials let 1 - alpha of the light through each surface, uncolored, as Unity's bake does
  (they blocked it all): an alpha 0.3 pane passes 0.49 in both bakers.
- Built-in pipeline spot cone follows a curve measured on Unity's bake instead of a smoothstep: the edge was up to 25%
  darker than Unity's, now within 1% up to 85% of the cone and 5-15% darker in its outer 10%.
- Disc lights bake (they were skipped): within 0.5% of Unity's bake, range cut included.
- Rectangle lights before Unity 6 stopped half a diagonal too far: Light.range there already includes it (measured).
- AnyBake Volume: **Assign To Materials** writes the volume into the materials of the renderers it lights (shaders with
  Bakery volume support), so volumes work where scripts are stripped (VRChat worlds). Rebakes rewrite the volume
  textures in place and keep those materials up to date. Lightmaps were checked to survive a build with AnyBake's
  components stripped.
- Scene check: emissive objects whose glowing faces are thinner than a lightmap texel. Unity's bake drops their light
  (it draws emission in the emitter's own lightmap), AnyBake keeps it, which made HordeVR's bounce-lit rooms up to 50%
  brighter than Unity's bake. The window lists them and selects them in one click.
- Light probe occlusion is written in one pass: 8000 probes take 0.3 s instead of 22 s.
- Batch mode logs each bake step (lightmap N, light probes) with its time.
- Terrain holes let light through and get no lightmap, as in Unity's bake.
- An unlit scene bakes black: the denoiser no longer turns an all black lightmap into a faint glow (about 0.001).
- HDRP: a scene without a Static Lighting Sky bakes with a black sky, as Unity's bake does.
- The self-test runs in HDRP projects too (physical light units, Adaptive Probe Volumes instead of legacy probes).
- Bake window modes: Simple (quality and detail presets), Advanced (all lightmap settings) and Expert (denoiser, ray
  tracing backend, light probe and material sampling, reset to defaults). The mode is remembered.
- Scene checks with one-click fixes: unsaved scene, nothing to bake, no light, Unity's Auto Generate lighting on,
  models without lightmap UVs.
- Clear button: removes the baked lighting from the scene, the lightmap folder goes to the system trash.
- Settings are saved with the scene (in the AnyBake Storage object) and come back when it is opened.
- Indirect Intensity and Albedo Boost, as in Unity's Lighting settings (measured within 0-5% of Unity's bake).
- Light probes can be turned off; lightmap compression can be chosen.
- A smaller bake no longer leaves the previous bake's extra lightmap files behind.
- Lightmap texels where a wall stands on the floor no longer come out dark: light sampled under the wall is taken
  from the open side (about 23% too dark before, now within 2% of Unity's bake at 20 cm from a wall).
- Terrains: baked like meshes (lightmap, shadows, bounced light). Their bounce color mixes each layer's average color by
  the splat weights; details and holes are ignored for now.
- Custom shaders (Shader Graph and others): their bounce color is rendered by the shader's META pass, as Unity's bake
  does, instead of guessed from Standard / URP property names. Standard and URP shaders keep the measured path.
- Renderers with Scale In Lightmap 0 get no lightmap (light probes light them, as in Unity's bake); before, they got a
  tiny black one. Renderers left without a lightmap no longer keep an index from an earlier bake.
- Adaptive Probe Volumes (Unity 6, URP and HDRP) are baked: Unity places the probes, AnyBake lights them through
  Unity's lighting baker override and Unity's own windowing and de-ringing finish them. Measured within 1-3% of Unity's
  APV bake per probe, identical for direct light alone; probes inside geometry are flagged as Unity does.
- AnyBake Volume: a box of probes baked into 3D textures in Bakery Volume's layout and shader names, so shaders that
  read Bakery volumes are lit by it per pixel, on any pipeline and Unity version. Buried voxels are filled from their
  open neighbours.
- `Runtime/AnyBakeVolume.hlsl`: read AnyBake (and Bakery) volumes in your own shaders or in Shader Graph (Custom
  Function node, function `AnyBakeVolume`), with the same non-linear L1 evaluation as Bakery's shaders.
- Terrain trees block and bounce light (LOD0 meshes of each prototype, placed per instance; no lightmap of their own).
- Light probes inside geometry no longer bake black: they take their 4 nearest open probes' light. The bake log
  says how many there were.
- GameObject > Light > AnyBake Volume makes a volume around everything that is baked; AnyBake Volume Receiver lets
  moving objects pick up the local volume they are in.
- Seam finding on large regular meshes (terrains, grid floors) took minutes because of hash collisions; now well
  under a second.
- HDRP: lights are read through HDRP's own bake data (physical units, inner spot percent, area light size, dimmer),
  the Static Lighting Sky and HDRP emissive materials are baked. Measured against Unity 6's bake in HDRP 17: sun, point,
  spot, rectangle and sky within 0-3.5%, emissive within 5%.

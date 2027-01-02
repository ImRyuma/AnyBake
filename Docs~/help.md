# Help

[README](../README.md) · [Guide](guide.md) · **Help** · [Features and limits](features.md) · [Accuracy](accuracy.md)

**Look at the AnyBake window first** (*Tools > AnyBake*). It lists what is wrong in the scene, often with a button that fixes it or selects the objects. The Console says the rest, on lines
that start with `AnyBake`.

[Before the bake](#before-the-bake) · [The bake](#the-bake) · [The result](#the-result) · [In the game](#in-the-game) · [Report a problem](#report-a-problem)

## Before the bake

### The Bake button is grey

One of these:

- No object is marked for it. Select what does not move, tick **Static** at the top right of the Inspector, or only *Contribute GI* in its menu.
- The system check failed: open it at the top of the window to read why.
- The game is playing, or Unity is baking on its own. Stop it first.

### System check failed

The line with a red icon says what is missing. Most often:

- *GPU test failed*: update the graphics driver, put an overclocked card back to its normal speed, then press **Re-run**.
- *Unity 2021 can crash during a bake on DirectX 12*: put Direct3D11 first in *Project Settings > Player > Other Settings > Graphics APIs for Windows*, or use Unity 2022.3 or newer.

A yellow icon is only a warning: you can bake.

### It says "software ray tracing" but my card has ray tracing

The result is the same, only slower. On DirectX 11, nothing has to be changed: with Unity 2022.3 or newer, a bake of a minute or more starts a second Unity by itself, on DirectX 12 and
without a window, that only traces the rays. Shorter bakes stay in software, since it takes 5 to 20 seconds to start. If it could not start, the Console says why, and **Re-run** tries it again.
It uses video memory of its own: when a bake runs out of it, the next one goes back to software.

To have hardware ray tracing for every bake, run the editor itself on DirectX 12:

- In *Project Settings > Player > Other Settings*, untick *Auto Graphics API for Windows*, add Direct3D12, drag it to the top, and restart the editor.
- Or leave the project as it is, which is best for a VRChat world, and start the editor with `-force-d3d12`. In Unity Hub: the menu of the project, *Add command line arguments*.

### Installing

- **AnyBake is not in VRChat Creator Companion**: turn on *Settings > Packages > Show Pre-Release Packages*. It is a beta, and betas are hidden.
- **"No 'git' executable was found"**: install [Git](https://git-scm.com), then restart Unity Hub and Unity. Or use the `.unitypackage` of the
  [last release](https://github.com/ImRyuma/AnyBake/releases), which does not need it.

## The bake

### It takes very long

- Before a long bake AnyBake says very roughly how long (from its last bake in the project, once there is one of 10 s or more), and offers *Bake Lighter*. *Switch from Bakery* keeps Bakery's settings, often heavier than AnyBake's *Standard* and *High*: the numbers are
  under those two in *Simple*, and in the title of the progress bar.
- Find the right light with *Quality: Preview* and a lower *Lightmap Detail*. Raise them for the last bake only.
- What costs most is the number of lightmaps, written under *Last bake* in the window. The Console names the biggest objects in them: lower *Scale In Lightmap* in the Mesh Renderer of those that
  matter least.
- Models without lightmap UVs can fill whole lightmaps on their own: press **Generate Lightmap UVs** in the window.
- Many reflection probes: Unity takes about 3 s to import one of 1024 px, 13 s one of 2048. 256 or 512 is enough for most (*Resolution*, in the Reflection Probe).
- With a ray tracing card, check that the window says *hardware ray tracing* under its title ([how](#it-says-software-ray-tracing-but-my-card-has-ray-tracing)).

### Not enough video memory

Lower *Lightmap Size* (Advanced mode), and close other programs that use the graphics card: games, a second editor, a local AI model. If the message is about *material textures*, lower *Material
Texture Size* (Expert mode).

### Unity closed, or the screen went black

The graphics driver stopped. Your scene still has its last lightmaps: AnyBake writes nothing before the end of a bake.

1. Update the graphics driver, and put an overclocked card back to its normal speed.
2. If it happens again, turn *Hardware Ray Tracing* off (Expert mode). It is slower, but leaves out the driver's ray tracing.
3. Please [report it](#report-a-problem): the window remembers where the bake was, and *Copy Report* includes it.

### "The last bake's files cannot be written"

The lightmaps are read-only: another program holds them, or version control wants them checked out first (Perforce, for example).

### "This scene is set up for Bakery"

*Switch* turns Bakery's lights, sky and settings into AnyBake's, and keeps a copy of the scene as it was. *Bake As It Is* uses only Unity's own lights: a scene lit by Bakery's comes out dark.
More in the [Guide](guide.md#coming-from-bakery).

## The result

### An object stays without light

- It is not marked *Static > Contribute GI*. AnyBake does not see such objects at all: they get no light, cast no shadow, and light goes through them.
- In its Mesh Renderer, *Receive Global Illumination* is set to *Light Probes*, and the scene has none; or *Scale In Lightmap* is 0.
- Its shader does not read lightmaps, as unlit ones. Try a Standard or URP Lit material.

### A lamp does nothing

Its *Mode* is Realtime: set it to **Baked** or **Mixed**. The window only warns when no lamp at all is baked, so look at each one. Also check its *Range*.

### Light goes through a wall or a roof

The wall is not marked *Static > Contribute GI*, or *Cast Shadows* is off in its Mesh Renderer.

### Dark blotches, or shadows that belong elsewhere

The lightmap UVs of the model are missing, or overlap: two parts share the same place in the lightmap. After the bake, the window has a button that
selects these objects.

- Model files: press **Generate Lightmap UVs** in the window, or tick it in the import settings of the model.
- UVs made by hand: nothing may overlap in the second UV channel, and parts need some space between them.
- Meshes made in Unity (ProBuilder and others): generate the lightmap UVs in the tool that made them.

### Blurry or blocky shadows

The lightmap has too few texels there. At *Lightmap Detail: High*, one texel is 5 cm wide, and no shadow can be finer.

- Raise *Lightmap Detail*, or only *Scale In Lightmap* on the objects where it shows.
- An object fits in one lightmap, so a very large floor gets less detail than you ask. The Console says so: raise *Lightmap Size*, or cut the floor into parts.

Light or shadow that spills over the foot of a wall has the same cause.

### Grain, or soft stains

Raise *Quality* (or *Samples*), and keep *Denoise* on.

### Everything is too dark

- The sky gives light too: set it in *Window > Rendering > Lighting > Environment*. In HDRP, it is the *Static Lighting Sky*.
- Raise *Quality* or *Bounces*. Walls with very dark colors send little light on.
- *Project Settings > Player > Other Settings > Color Space* has to be Linear.
- Only on Quest or Android: see [below](#right-in-the-editor-wrong-in-the-build).

### Things that move look black or flat

They cannot have lightmaps. Add light probes with *GameObject > Light > AnyBake Light Probes*, then bake.

### A glowing object lights nothing

In its material, tick *Emission* and set *Global Illumination* to **Baked**. The object must be static too.

### Mirrors and shiny things reflect the wrong light

Reflections come from reflection probes. Add one, with its *Type* set to **Baked**: AnyBake renders it again after every bake.

If metals look black inside a reflection, raise *Reflection Bounces* to 2, in *Window > Rendering > Lighting > Environment*, and bake.

### Normal maps look flat

Set *Directional* (Advanced mode) to *Dominant Direction*, or to *MonoSH* if your shader reads it ([AnyBake's](guide.md#anybakes-shaders) do), and bake.

### Materials look wrong since I chose SH or RNM

Only shaders that read these formats show them, and it has to be turned on in every material. If in doubt, bake with *MonoSH* or *Dominant Direction*.

### It is brighter than Unity's bake

Around metals, mirrors and small glowing objects, that is on purpose: Unity leaves out most of their light. Turn *Metals Reflect* off (Advanced mode) for Unity's look.

### I moved something, and its shadow stayed

Baked light does not follow. Press **Bake** again: *Selected Only* renews the object itself, not the shadow it casts on others.

### The lighting is gone, or changes when the scene opens

- The scene was closed without saving after the bake: bake again, and save.
- The *AnyBake Storage* object was deleted. It puts the lightmaps back when the scene loads: undo, or bake again.
- Unity's own bake replaced it. Do not press *Generate Lighting* in Unity's Lighting window, and turn off *Auto Generate* (*Bake On Scene Load* in Unity 6): the AnyBake window has a button for it.
- Another scene that uses the same lightmaps was baked: two scenes baked together, or a copy of a scene. Bake this one again.

To go back to Unity's own bake, press **Clear** in the AnyBake window first.

## In the game

### Right in the editor, wrong in the build

- **Flat and too dark on Quest or Android**: lightmaps there cannot hold very bright light. Raise *Lightmap Encoding* in the Android tab of *Project Settings > Player > Other Settings*, or dim the lights.
- **Prefabs lose their lighting**: when no scene of the build has lightmaps, set *Project Settings > Graphics > Lightmap Modes* to Custom.

### VRChat

- **SH or RNM lightmaps look wrong**: use *MonoSH*. VRChat removes the script the two others need.
- **AnyBake Volumes do nothing in the world**: press **Assign To Materials** on the volume, then upload again.
- **VRC Light Volumes stay as they were**: set *Baking Mode* to *Custom Lightmapper* on the Light Volume Manager, then bake.
- **Day and night do not switch**: lighting states need AnyBake's script, which VRChat removes.

## Report a problem

[Open an issue](https://github.com/ImRyuma/AnyBake/issues/new/choose) with:

1. The report of the window: open *System check* at its top and press **Copy Report**. It holds no name, path or project.
2. The lines of the Console that start with `AnyBake`, and any error in red.
3. A picture of what is wrong, and a small scene that shows it if you can.

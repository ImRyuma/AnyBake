# Accuracy

[README](../README.md) · [Guide](guide.md) · [Help](help.md) · [Features and limits](features.md) · **Accuracy**

- [Comparison with Unity and Bakery](#comparison-with-unity-and-bakery): time, error, memory
- [What "correct" means here](#what-correct-means-here): exact answers, and Cycles as a referee
- [Self-test](#self-test): run the tests yourself, and what they were run on

## Comparison with Unity and Bakery

**[Video of the 24 scenes in 4K](https://github.com/ImRyuma/lightmap-bake-test/releases/download/comparison-video/comparison-4k.mp4)**

A stress test made to find the limits of all three: 24 zones, 12,449 objects, 6.8 million triangles, 1,512 lights and 228 glowing meshes, baked in one go and measured against
Blender's Cycles. Unity 6000.0 (URP), RTX 4070 Laptop 8 GB, December 2026. **It was written by the author of AnyBake**, so check it: the project, its scripts and every zone's result
are in [lightmap-bake-test](https://github.com/ImRyuma/lightmap-bake-test).

| | Time | Average error | Light probes, error | Lightmaps | Video memory on top of the desktop |
|---|---|---|---|---|---|
| **AnyBake** | **7 min 26 s** | **3.3%** | **8.7%** | 27 (281 MB) | 3.3 GB |
| Unity Progressive GPU | 17 min 23 s | 8.5% | 37.6% | 20 (214 MB) | 3.3 GB |
| Bakery 1.98 | 22 min 38 s | 8.7% | 14.1% | 55 (440 MB) | 4.9 GB |

Settings: 40 texels per unit, 2048 px lightmaps, 5 bounces, no directional maps, and each baker's own defaults for the rest: AnyBake 256 samples, Unity 32 direct,
512 indirect and 256 environment samples, Bakery 16 GI samples. All three denoise. Each was timed on one bake, in an editor just started.
Two defaults were changed, both on Bakery's area lights: *Self shadow* is off and *Samples Near* is 0, or a lamp just below a ceiling leaves a black square on it. What is close to
these lamps comes out a little too bright that way. In the zone of the door ajar nobody sees that square, so its result comes from another whole bake, with the defaults. That one took
21 min 40 s, and its average error was 8.5%.
The error is the average gap to Cycles at 500 points per zone (32,768 samples each, 524,288 in the eight hardest zones), leaving out the few points right next to a lamp.
Bakery's lamps fade a little differently with distance, so it is compared with a Cycles render that fades the same way. Unity's light probes have *Remove Ringing* on, its default, which
softens them; AnyBake's too, but it takes away only what would be light below zero. Bakery's own setting for this is off, its default.

AnyBake is the version after 0.6.0-beta.1, with hardware ray tracing. Software ray tracing, for cards without it, was not measured again: with 0.6.0-beta.1 it took 1.8 times as long.

- **AnyBake is the most accurate** in 21 of the 24 zones, Bakery in 6, Unity in 3 (ties count for each). Most of its lead comes from a few zones: mirrors, neon on metal, glass, tiny lamps, objects 5 km away.
- **Mirrors and polished metal** send light on in AnyBake (6% off in the room of mirrors). Unity and Bakery 1.98 leave such rooms more than 20% too dark, and those with glass panes almost as much.
  Bakery 1.986 and later can bake this light too, once turned on and set on each shiny object: not tested here.
- **All three** blur shadows finer than a texel: 16% to 25% off behind the blinds.
- **Bakery** is ahead on the sculptures and in the cube sponge. It spreads this scene over twice as many lightmaps as the others. The shadow of its fence is too large: it
  leaves out the tiling of cut out textures.
- **Unity** makes the smallest lightmaps. Its lamps 1 cm across leave the room blotchy, and account for almost half of the error of its light probes.
- **AnyBake** makes lightmaps a third larger than Unity's, for sharper shadows.
- Reflections in the pictures come from reflection probes in all three, and are ray traced in Cycles.

Some of AnyBake's hardware bakes of this scene ended with a graphics driver error that closed the editor. Its cause is not known.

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
edges within 3%; built-in spot edges, see [Known limits](features.md#known-limits)), with and without linear light intensity, also out to each
light's range and in a closed room with 1 and 3 bounces. In HDRP 17 (physical units: lux, candela, nits), sun, point,
spot, rectangle and a gradient Static Lighting Sky agree within 0-3.5%, HDRP emissive within 5%.
About 80 small scenes (324 points: every kind of light, shadow settings, cookies, skies, materials, vertex colors, LODs, meshes
without normals...) were baked by Unity and AnyBake in five pipelines (built-in 2022.3 and Unity 6, URP 14 and 17, HDRP 14). They agree
within 3% or 0.006, but for points on a sharp edge, faded glowing materials (8% brighter), and what [Known limits](features.md#known-limits) lists.
Random scenes too: 45 of them (334 objects of every shape, scale, material, shadow setting and kind of light) agree within 3% or 0.006
on 95% of the objects' averages in the built-in pipeline of 2022.3, and 30 (251 objects) on 99% in URP 14. The two ray tracing
backends agree on 90 more.
Against the exact integral, a small glowing box (a 1.2 x 0.26 x 0.02 m lamp 3.9 m above the floor, lying flat or on
its edge, 8192 samples) bakes within 8% at 9 of 10 floor points with AnyBake (16% low at the noisiest one); Unity's bake
ranges from 18% too dark to 61% too bright at the same points, so near small emitters a gap to Unity is often Unity's.

In an older test of a real VR game level (2.2 million triangles), direct light alone was within
2% of Unity's in all 12 views, and one of its ceiling lamps rebuilt alone (its rectangle light, no glowing mesh) within 0.5%.
Other Unity versions and AMD / Intel GPUs are not tested yet.

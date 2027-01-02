using System;
using UnityEngine;
using UnityEngine.Rendering;
#if ANYBAKE_APV
using System.Linq;
using Unity.Collections;
using UnityEngine.LightTransport;
using UnityEngine.LightTransport.PostProcessing;
using UnityEditor;
using Object = UnityEngine.Object;
#endif

namespace AnyBake
{
    // Adaptive Probe Volumes (Unity 6, URP and HDRP): Unity places the probes and stores the result, AnyBake lights them
    // through the lighting baker override Unity's Core package offers. Compiled only where that API exists (asmdef define).
    // shortcut: no seam fixing between subdivision levels (an internal Unity step), upgrade if the seams show.
#if ANYBAKE_APV
    class ApvBaker : AdaptiveProbeVolumes.LightingBaker
    {
        readonly BakeSettings settings;
        NativeArray<Vector3> positions;
        NativeArray<SphericalHarmonicsL2> sh;
        NativeArray<float> valid;
        NativeArray<Vector4> occ;
        bool done;
        Exception error;

        ApvBaker(BakeSettings s) { settings = s; }

        public override ulong currentStep => done ? stepCount : 0;
        public override ulong stepCount => (ulong)positions.Length;
        public override NativeArray<SphericalHarmonicsL2> irradiance => sh;
        public override NativeArray<float> validity => valid;
        public override NativeArray<Vector4> occlusion => occ;

        public override void Initialize(bool bakeProbeOcclusion, NativeArray<Vector3> probePositions)
        {
            positions = probePositions; // owned by Unity, valid for the whole bake
            sh = new NativeArray<SphericalHarmonicsL2>(positions.Length, Allocator.Persistent);
            valid = new NativeArray<float>(positions.Length, Allocator.Persistent);
            if (bakeProbeOcclusion)
            {
                occ = new NativeArray<Vector4>(positions.Length, Allocator.Persistent);
                for (int i = 0; i < occ.Length; i++) occ[i] = Vector4.one;
            }
            done = positions.Length == 0;
        }

        public override void Initialize(bool bakeProbeOcclusion, NativeArray<Vector3> probePositions, NativeArray<uint> bakedRenderingLayerMasks)
        {
            Initialize(bakeProbeOcclusion, probePositions);
        }

        // One step does every probe (main thread: isThreadSafe stays false, AnyBake drives the GPU from there).
        public override bool Step()
        {
            try
            {
                float[] v;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var result = Light(settings, positions.ToArray(), out v);
                Debug.Log(string.Format("AnyBake: {0} Adaptive Probe Volume probes in {1:0.0}s", positions.Length, clock.Elapsed.TotalSeconds));
                sh.CopyFrom(result);
                valid.CopyFrom(v);
                if (occ.IsCreated) occ.CopyFrom(Baker.LastProbeOcclusion);
                done = true;
                return true;
            }
            catch (Exception e)
            {
                error = e; // Unity's bake would swallow it: BakeIfUsed throws it again
                return false;
            }
        }

        // The probes' light as Unity's own APV bake finishes it: direct light windowed (softer, less ringing), bounced light
        // added, then de-ringed, through Unity's own post-processing so the result matches what its renderer expects.
        internal static SphericalHarmonicsL2[] Light(BakeSettings s, Vector3[] at, out float[] validity)
        {
            SphericalHarmonicsL2[] direct;
            SphericalHarmonicsL2[] indirect;
            // With Sky Occlusion the shaders add the sky themselves: Unity's own bake leaves it out too.
            var set = ProbeReferenceVolume.instance.currentBakingSet;
            Baker.probeNoSky = set && set.skyOcclusion;
            try { indirect = Baker.BakeProbesAt(s, at, out direct, out validity); }
            finally { Baker.probeNoSky = false; }
            int n = at.Length;
            using (var ctx = new ReferenceContext())
            using (var buf = new NativeArray<SphericalHarmonicsL2>(n, Allocator.Temp))
            {
                var post = new ReferenceProbePostProcessor();
                if (!ctx.Initialize() || !post.Initialize(ctx)) throw new InvalidOperationException("Unity's probe post-processing failed to start.");
                var id = ctx.CreateBuffer((ulong)n * 27, sizeof(float));
                var slice = new BufferSlice<SphericalHarmonicsL2>(id, 0);
                var arr = buf;
                arr.CopyFrom(direct);
                ctx.WriteBuffer(slice, arr);
                post.WindowSphericalHarmonicsL2(ctx, slice, slice, n);
                ctx.ReadBuffer(slice, arr);
                ctx.Flush();
                for (int i = 0; i < n; i++) arr[i] = arr[i] + indirect[i];
                ctx.WriteBuffer(slice, arr);
                post.DeringSphericalHarmonicsL2(ctx, slice, slice, n);
                ctx.ReadBuffer(slice, arr);
                ctx.Flush();
                ctx.DestroyBuffer(id);
                post.Dispose();
                return arr.ToArray();
            }
        }

        public override void Dispose()
        {
            if (sh.IsCreated) sh.Dispose();
            if (valid.IsCreated) valid.Dispose();
            if (occ.IsCreated) occ.Dispose();
        }

        internal static bool SceneUsesApv()
        {
            return Baker.All<ProbeVolume>().Any(v => v.isActiveAndEnabled);
        }

        // Runs Unity's bake at its cheapest settings with AnyBake as the probe volume lighting: Unity places and stores
        // the probes, AnyBake computes their light.
        internal static bool BakeIfUsed(BakeSettings s)
        {
            if (!SceneUsesApv()) return false;
            // A scene needs a baking set to store its probes; the Lighting window makes one the first time, so do the same.
            var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var set = ScriptableObject.CreateInstance<ProbeVolumeBakingSet>();
            if (set.TryAddScene(AssetDatabase.AssetPathToGUID(scene.path)))
            {
                string dir = System.IO.Path.GetDirectoryName(scene.path).Replace('\\', '/') + "/" + scene.name;
                System.IO.Directory.CreateDirectory(dir);
                if (!AssetDatabase.IsValidFolder(dir)) AssetDatabase.ImportAsset(dir);
                AssetDatabase.CreateAsset(set, AssetDatabase.GenerateUniqueAssetPath(dir + "/" + scene.name + " Baking Set.asset"));
            }
            else Object.DestroyImmediate(set); // the scene already has one
            var baker = new ApvBaker(s);
            var previous = AdaptiveProbeVolumes.GetLightingBakerOverride();
            AdaptiveProbeVolumes.SetLightingBakerOverride(baker);
            try { Baker.CheapUnityBake(true); }
            finally { AdaptiveProbeVolumes.SetLightingBakerOverride(previous); }
            if (baker.error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(baker.error).Throw();
            return baker.done;
        }
    }
#else
    static class ApvBaker
    {
        internal static bool BakeIfUsed(BakeSettings s) { return false; }
    }
#endif
}

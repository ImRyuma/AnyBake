using System.Collections.Generic;
using UnityEngine;

namespace AnyBake
{
    // A box of light probes baked into 3D textures, laid out as Bakery Volumes are (L1 spherical harmonics in three half4
    // textures, same shader names), so shaders that read Bakery volumes are lit by it. Per-pixel probe lighting for large
    // or moving objects, with any render pipeline and any Unity version.
    // A global volume lights everything; a local one, the renderers inside it when it is enabled, and moving objects that
    // carry an AnyBakeVolumeReceiver.
    // A local volume binds through the renderers' MaterialPropertyBlock, adding its values to what other scripts put there.
    [ExecuteAlways]
    public class AnyBakeVolume : MonoBehaviour
    {
        public Vector3 size = new Vector3(10, 5, 10); // axis aligned, centered on the object
        [Range(0.05f, 8)] public float voxelsPerUnit = 0.5f;
        public bool isGlobal = true;
        public Texture3D bakedTexture0, bakedTexture1, bakedTexture2;

        public Bounds bounds { get { return new Bounds(transform.position, size); } }

        public Vector3Int resolution
        {
            get
            {
                return new Vector3Int(Mathf.Clamp(Mathf.CeilToInt(size.x * voxelsPerUnit), 2, 256),
                    Mathf.Clamp(Mathf.CeilToInt(size.y * voxelsPerUnit), 2, 256), Mathf.Clamp(Mathf.CeilToInt(size.z * voxelsPerUnit), 2, 256));
            }
        }

        public static readonly List<AnyBakeVolume> active = new List<AnyBakeVolume>();

        void OnEnable() { active.Add(this); Apply(); }
        void OnDisable() { active.Remove(this); }

        // Binds a renderer to this local volume, keeping the other values of its property block.
        public void Bind(Renderer r)
        {
            var b = bounds;
            var block = new MaterialPropertyBlock();
            r.GetPropertyBlock(block);
            block.SetTexture("_Volume0", bakedTexture0);
            block.SetTexture("_Volume1", bakedTexture1);
            block.SetTexture("_Volume2", bakedTexture2);
            block.SetVector("_VolumeMin", b.min);
            block.SetVector("_VolumeInvSize", new Vector3(1 / b.size.x, 1 / b.size.y, 1 / b.size.z));
            block.SetVector("_VolumeVoxelSize", new Vector3(1f / bakedTexture0.width, 1f / bakedTexture0.height, 1f / bakedTexture0.depth));
            r.SetPropertyBlock(block);
        }

        public void Apply()
        {
            if (!bakedTexture0) return;
            var b = bounds;
            if (isGlobal)
            {
                Shader.SetGlobalTexture("_Volume0", bakedTexture0);
                Shader.SetGlobalTexture("_Volume1", bakedTexture1);
                Shader.SetGlobalTexture("_Volume2", bakedTexture2);
                Shader.SetGlobalVector("_GlobalVolumeMin", b.min);
                Shader.SetGlobalVector("_GlobalVolumeInvSize", new Vector3(1 / b.size.x, 1 / b.size.y, 1 / b.size.z));
                Shader.SetGlobalVector("_GlobalVolumeVoxelSize", new Vector3(1f / bakedTexture0.width, 1f / bakedTexture0.height, 1f / bakedTexture0.depth));
                return;
            }
#if UNITY_2023_1_OR_NEWER
            var all = FindObjectsByType<Renderer>(FindObjectsSortMode.None);
#else
            var all = FindObjectsOfType<Renderer>();
#endif
            foreach (var r in all)
                if (b.Contains(r.bounds.center)) Bind(r);
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1, 0.8f, 0.2f);
            Gizmos.DrawWireCube(transform.position, size);
        }
    }
}

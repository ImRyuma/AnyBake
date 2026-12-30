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
        public Vector3 size = new Vector3(10, 5, 10); // centered on the object
        [Tooltip("The box turns with the object, around the vertical axis only: for a corridor that does not run along X or Z. Bake again after turning it.")]
        public bool rotateAroundY = false;
        [Range(0.05f, 8)] public float voxelsPerUnit = 0.5f;
        public bool isGlobal = true;
        public Texture3D bakedTexture0, bakedTexture1, bakedTexture2;

        public Bounds bounds { get { return new Bounds(transform.position, size); } } // before it is turned
        public Quaternion turn { get { return rotateAroundY ? Quaternion.Euler(0, transform.eulerAngles.y, 0) : Quaternion.identity; } }
        public bool Contains(Vector3 point) { return bounds.Contains(transform.position + Quaternion.Inverse(turn) * (point - transform.position)); }
        // As Bakery's shaders take them: the corner where the voxels start, and the sine and cosine of the turn.
        public Vector3 corner { get { return transform.position - turn * (size / 2); } }
        public Vector4 sinCos { get { float a = turn.eulerAngles.y * Mathf.Deg2Rad; return new Vector4(Mathf.Sin(a), Mathf.Cos(a)); } }

        public Vector3Int resolution
        {
            get
            {
                return new Vector3Int(Mathf.Clamp(Mathf.CeilToInt(size.x * voxelsPerUnit), 2, 256),
                    Mathf.Clamp(Mathf.CeilToInt(size.y * voxelsPerUnit), 2, 256), Mathf.Clamp(Mathf.CeilToInt(size.z * voxelsPerUnit), 2, 256));
            }
        }

        public static readonly List<AnyBakeVolume> active = new List<AnyBakeVolume>();

        // Renderers this local volume lights, each with its property block from before.
        // shortcut: what other scripts change in a block meanwhile is lost when the volume goes, upgrade if that matters.
        readonly List<KeyValuePair<Renderer, MaterialPropertyBlock>> bound = new List<KeyValuePair<Renderer, MaterialPropertyBlock>>();

        void Unbind()
        {
            foreach (var e in bound) if (e.Key) e.Key.SetPropertyBlock(e.Value.isEmpty ? null : e.Value);
            bound.Clear();
        }

        void OnEnable() { active.Add(this); Apply(); }
        void OnDisable()
        {
            active.Remove(this);
            Unbind();
            foreach (var r in AnyBakeVolumeReceiver.active) r.Bind();
            if (!isGlobal || !bakedTexture0) return;
            // Another global volume takes over, else none is bound any more.
            var other = active.FindLast(v => v.isGlobal && v.bakedTexture0);
            if (other) { other.Apply(); return; }
            foreach (var name in new[] { "_Volume0", "_Volume1", "_Volume2" }) Shader.SetGlobalTexture(name, null);
            Shader.SetGlobalVector("_GlobalVolumeInvSize", Vector4.zero); Shader.SetGlobalVector("_GlobalVolumeRY", Vector4.zero);
        }

        // Binds a renderer to this local volume, keeping the other values of its property block.
        public void Bind(Renderer r)
        {
            var b = bounds;
            var block = new MaterialPropertyBlock();
            r.GetPropertyBlock(block);
            block.SetTexture("_Volume0", bakedTexture0);
            block.SetTexture("_Volume1", bakedTexture1);
            block.SetTexture("_Volume2", bakedTexture2);
            block.SetVector("_VolumeMin", corner);
            block.SetVector("_VolumeRY", sinCos);
            block.SetVector("_VolumeInvSize", new Vector3(1 / b.size.x, 1 / b.size.y, 1 / b.size.z));
            block.SetVector("_VolumeVoxelSize", new Vector3(1f / bakedTexture0.width, 1f / bakedTexture0.height, 1f / bakedTexture0.depth));
            r.SetPropertyBlock(block);
        }

        public void Apply()
        {
            Unbind();
            if (!bakedTexture0) return;
            var b = bounds;
            if (isGlobal)
            {
                Shader.SetGlobalTexture("_Volume0", bakedTexture0);
                Shader.SetGlobalTexture("_Volume1", bakedTexture1);
                Shader.SetGlobalTexture("_Volume2", bakedTexture2);
                Shader.SetGlobalVector("_GlobalVolumeMin", corner);
                Shader.SetGlobalVector("_GlobalVolumeRY", sinCos);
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
            {
                // An object with a receiver binds itself: it must know what it had before to leave the volume again.
                var receiver = r.GetComponentInParent<AnyBakeVolumeReceiver>();
                if (!Contains(r.bounds.center) || receiver && receiver.enabled) continue;
                var before = new MaterialPropertyBlock();
                r.GetPropertyBlock(before);
                bound.Add(new KeyValuePair<Renderer, MaterialPropertyBlock>(r, before));
                Bind(r);
            }
            foreach (var r in AnyBakeVolumeReceiver.active) r.Bind(true);
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1, 0.8f, 0.2f);
            Gizmos.matrix = Matrix4x4.TRS(transform.position, turn, Vector3.one);
            Gizmos.DrawWireCube(Vector3.zero, size);
        }
    }
}

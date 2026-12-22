using System.Collections.Generic;
using UnityEngine;

namespace AnyBake
{
    // Put on a moving object: whenever it moves, its renderers take the local AnyBake Volume they are in (or none), as
    // Bakery's volume trigger does. Static objects need nothing: a local volume binds them when it is enabled.
    [ExecuteAlways]
    public class AnyBakeVolumeReceiver : MonoBehaviour
    {
        public static readonly List<AnyBakeVolumeReceiver> active = new List<AnyBakeVolumeReceiver>();

        AnyBakeVolume current;
        MaterialPropertyBlock[] before; // the renderers' blocks from before they entered a volume, given back when they leave

        void OnEnable() { active.Add(this); current = null; Bind(); }
        void OnDisable() { active.Remove(this); Bind(); }

        void LateUpdate()
        {
            if (!transform.hasChanged) return;
            transform.hasChanged = false;
            Bind();
        }

        public void Bind() { Bind(false); }

        // again: bind the volume the object is in once more (it was baked, moved or resized).
        public void Bind(bool again)
        {
            var rs = GetComponentsInChildren<Renderer>();
            if (rs.Length == 0) return;
            AnyBakeVolume inside = null;
            if (isActiveAndEnabled) foreach (var v in AnyBakeVolume.active)
                if (!v.isGlobal && v.bakedTexture0 && v.bounds.Contains(rs[0].bounds.center)) { inside = v; break; }
            if (ReferenceEquals(inside, current) && !(again && inside)) return; // by reference: a destroyed volume must still be left
            // shortcut: what other scripts change in the blocks while inside a volume is lost on leaving, upgrade if that matters.
            if ((object)current == null)
            {
                before = new MaterialPropertyBlock[rs.Length];
                for (int i = 0; i < rs.Length; i++) { before[i] = new MaterialPropertyBlock(); rs[i].GetPropertyBlock(before[i]); }
            }
            current = inside;
            for (int i = 0; i < rs.Length; i++)
                if (inside) inside.Bind(rs[i]);
                else rs[i].SetPropertyBlock(before != null && i < before.Length && !before[i].isEmpty ? before[i] : null);
        }
    }
}

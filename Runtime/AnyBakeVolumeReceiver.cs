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

        static readonly List<Renderer> rs = new List<Renderer>(); // reused: moving objects bind every frame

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
            GetComponentsInChildren(true, rs); // inactive ones too: when the object is deactivated they all are
            var seen = rs.Find(r => r.gameObject.activeInHierarchy);
            if (rs.Count == 0 || isActiveAndEnabled && !seen) return;
            AnyBakeVolume inside = null;
            if (isActiveAndEnabled) foreach (var v in AnyBakeVolume.active)
                if (!v.isGlobal && v.bakedTexture0 && v.bounds.Contains(seen.bounds.center)) { inside = v; break; }
            if (ReferenceEquals(inside, current) && !(again && inside)) return; // by reference: a destroyed volume must still be left
            // shortcut: what other scripts change in the blocks while inside a volume is lost on leaving, upgrade if that matters.
            if ((object)current == null)
            {
                before = new MaterialPropertyBlock[rs.Count];
                for (int i = 0; i < rs.Count; i++) { before[i] = new MaterialPropertyBlock(); rs[i].GetPropertyBlock(before[i]); }
            }
            current = inside;
            for (int i = 0; i < rs.Count; i++)
                if (inside) inside.Bind(rs[i]);
                else rs[i].SetPropertyBlock(before != null && i < before.Length && !before[i].isEmpty ? before[i] : null);
        }
    }
}

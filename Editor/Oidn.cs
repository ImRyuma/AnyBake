using System;
using System.Runtime.InteropServices;

namespace AnyBake
{
    // Intel Open Image Denoise, as shipped inside the Unity editor (next to the editor executable). Nothing to install.
    // Uses the C API of OIDN 1.x, and of 2.x where it differs. shortcut: runs on the CPU, upgrade to OIDN 2 GPU devices if denoise time matters.
    static class Oidn
    {
        const string Lib = "OpenImageDenoise";
        [DllImport(Lib)] static extern IntPtr oidnNewDevice(int type);
        [DllImport(Lib)] static extern void oidnCommitDevice(IntPtr device);
        [DllImport(Lib)] static extern int oidnGetDeviceError(IntPtr device, out IntPtr message);
        [DllImport(Lib)] static extern void oidnReleaseDevice(IntPtr device);
        [DllImport(Lib, CharSet = CharSet.Ansi)] static extern IntPtr oidnNewFilter(IntPtr device, string type);
        [DllImport(Lib, CharSet = CharSet.Ansi)] static extern void oidnSetSharedFilterImage(IntPtr filter, string name, IntPtr ptr, int format,
            UIntPtr width, UIntPtr height, UIntPtr byteOffset, UIntPtr bytePixelStride, UIntPtr byteRowStride);
        [DllImport(Lib, CharSet = CharSet.Ansi)] static extern void oidnSetFilter1f(IntPtr filter, string name, float value);
        [DllImport(Lib, CharSet = CharSet.Ansi)] static extern void oidnSetFilterFloat(IntPtr filter, string name, float value); // its name in OIDN 2, Unity 7's
        [DllImport(Lib)] static extern void oidnCommitFilter(IntPtr filter);
        [DllImport(Lib)] static extern void oidnExecuteFilter(IntPtr filter);
        [DllImport(Lib)] static extern void oidnReleaseFilter(IntPtr filter);

        // Whether the library loads and runs here (an all black image would not reach it).
        public static bool Usable(out string error)
        {
            var grey = new float[8 * 8 * 4];
            for (int i = 0; i < grey.Length; i++) grey[i] = 0.5f;
            return Denoise(grey, 8, 8, out error);
        }

        // The average of every texel with those up to 8 before and after it on its line, never across a texel of another alpha.
        static void Average(float[] rgba, int lines, int nextLine, int length, int next)
        {
            const int Reach = 8;
            System.Threading.Tasks.Parallel.For(0, lines, line =>
            {
                var sum = new double[(length + 1) * 3]; // of everything before a texel
                int at = line * nextLine * 4, step = next * 4;
                for (int start = 0, end; start < length; start = end)
                {
                    float kind = rgba[at + start * step + 3];
                    for (end = start; end < length && rgba[at + end * step + 3] == kind; end++)
                        for (int c = 0; c < 3; c++)
                        {
                            float v = rgba[at + end * step + c];
                            sum[end * 3 + 3 + c] = sum[end * 3 + c] + (v > 0 && v < float.MaxValue ? v : 0); // one invalid number would spoil the whole line
                        }
                    for (int i = start; i < end; i++)
                    {
                        int from = Math.Max(start, i - Reach), to = Math.Min(end, i + Reach + 1);
                        for (int c = 0; c < 3; c++) rgba[at + i * step + c] = (float)((sum[to * 3 + c] - sum[from * 3 + c]) / (to - from));
                    }
                }
            });
        }

        // Denoises the RGB of an RGBA float image in place with the lightmap filter. False (with a reason) if OIDN is not usable.
        // Alpha of lit texels becomes the noise there was around them, as a share of the light (never 0).
        // Alpha: 1 = lit texel, -1 = inside geometry (gets the average around it), 0 = no surface.
        // OIDN sees every texel relative to the light around it on its side of a wall: next to a room 75 times brighter it left
        // black and red fringes in the dark one, and blotches at the edges of charts. Gaps have that level too.
        public static bool Denoise(float[] rgba, int width, int height, out string error)
        {
            error = null;
            // An all black image stays black: OIDN's auto exposure turns it into a faint glow (about 0.001, measured).
            double light = 0;
            int texels = 0;
            var level = (float[])rgba.Clone();
            for (int k = 0; k < 3; k++) // once, the level would jump where a glow comes in reach: a square around it
            {
                Average(level, height, width, width, 1);
                Average(level, width, 1, height, width);
            }
            for (int i = 0; i < rgba.Length; i += 4)
                if (rgba[i + 3] != 0) { light += level[i] + level[i + 1] + level[i + 2]; texels++; }
            if (light == 0) return true;
            float least = (float)(light / texels * 1e-4);
            System.Threading.Tasks.Parallel.For(0, height, y =>
            {
                for (int i = y * width * 4; i < (y + 1) * width * 4; i += 4)
                {
                    // A color with hardly any light keeps a share of the others', or its noise would be blown up.
                    float floor = Math.Max(least, 0.02f * Math.Max(level[i], Math.Max(level[i + 1], level[i + 2])));
                    for (int c = i; c < i + 3; c++)
                    {
                        level[c] = Math.Max(level[c], floor);
                        rgba[c] = rgba[i + 3] > 0 ? rgba[c] / level[c] : 1;
                    }
                }
            });
            // Around the charts, one texel of their own light: where it falls towards an edge, a gap at the level would brighten that edge.
            System.Threading.Tasks.Parallel.For(0, height, y =>
            {
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width + x) * 4, near = 0;
                    if (rgba[i + 3] > 0) continue;
                    float r = 0, g = 0, b = 0;
                    for (int v = Math.Max(0, y - 1); v <= Math.Min(height - 1, y + 1); v++)
                        for (int u = Math.Max(0, x - 1); u <= Math.Min(width - 1, x + 1); u++)
                        {
                            int n = (v * width + u) * 4;
                            if (rgba[n + 3] > 0) { r += rgba[n]; g += rgba[n + 1]; b += rgba[n + 2]; near++; }
                        }
                    if (near > 0) { rgba[i] = r / near; rgba[i + 1] = g / near; rgba[i + 2] = b / near; }
                }
            });
            var result = (float[])rgba.Clone(); // keeps alpha
            GCHandle src = GCHandle.Alloc(rgba, GCHandleType.Pinned), dst = GCHandle.Alloc(result, GCHandleType.Pinned);
            IntPtr device = IntPtr.Zero, filter = IntPtr.Zero;
            try
            {
                device = oidnNewDevice(1); // the processor: OIDN 2's default may be the graphics card, which cannot read these arrays
                if (device == IntPtr.Zero) { error = "no OIDN device"; return false; }
                oidnCommitDevice(device);
                filter = oidnNewFilter(device, "RTLightmap");
                UIntPtr w = (UIntPtr)width, h = (UIntPtr)height, zero = UIntPtr.Zero, pixel = (UIntPtr)16, row = (UIntPtr)(16 * width);
                const int Float3 = 3;
                oidnSetSharedFilterImage(filter, "color", src.AddrOfPinnedObject(), Float3, w, h, zero, pixel, row);
                oidnSetSharedFilterImage(filter, "output", dst.AddrOfPinnedObject(), Float3, w, h, zero, pixel, row);
                // The levels are known: no auto exposure.
                try { oidnSetFilter1f(filter, "hdrScale", 1); } catch (EntryPointNotFoundException) { oidnSetFilterFloat(filter, "inputScale", 1); }
                oidnCommitFilter(filter);
                oidnExecuteFilter(filter);
                IntPtr message;
                if (oidnGetDeviceError(device, out message) != 0) { error = Marshal.PtrToStringAnsi(message); return false; }
                var noise = (float[])rgba.Clone();
                for (int i = 0; i < noise.Length; i++) if (i % 4 < 3) noise[i] = Math.Abs(rgba[i] - result[i]);
                Average(noise, height, width, width, 1);
                Average(noise, width, 1, height, width);
                System.Threading.Tasks.Parallel.For(0, height, y =>
                {
                    for (int i = y * width * 4; i < (y + 1) * width * 4; i += 4)
                    {
                        for (int c = i; c < i + 3; c++) rgba[c] = rgba[i + 3] == 0 ? 0 : rgba[i + 3] < 0 ? level[c] : result[c] * level[c];
                        if (rgba[i + 3] > 0) rgba[i + 3] = Math.Max(1e-4f, (noise[i] + noise[i + 1] + noise[i + 2]) / 3);
                    }
                });
                return true;
            }
            catch (Exception e) // DllNotFoundException / EntryPointNotFoundException: this editor has no usable OIDN
            {
                error = e.Message;
                return false;
            }
            finally
            {
                if (filter != IntPtr.Zero) oidnReleaseFilter(filter);
                if (device != IntPtr.Zero) oidnReleaseDevice(device);
                src.Free(); dst.Free();
            }
        }
    }
}

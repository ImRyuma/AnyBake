using System;
using System.Runtime.InteropServices;

namespace AnyBake
{
    // Intel Open Image Denoise, as shipped inside the Unity editor (next to the editor executable). Nothing to install.
    // Uses the OIDN 1.x C API. shortcut: runs on the CPU, upgrade to OIDN 2 GPU devices if denoise time matters.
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

        // Denoises the RGB of an RGBA float image in place with the lightmap filter. False (with a reason) if OIDN is not usable.
        public static bool Denoise(float[] rgba, int width, int height, out string error)
        {
            error = null;
            // An all black image stays black: OIDN's auto exposure turns it into a faint glow (about 0.001, measured).
            bool any = false;
            for (int i = 0; i < rgba.Length && !any; i += 4) any = rgba[i] != 0 || rgba[i + 1] != 0 || rgba[i + 2] != 0;
            if (!any) return true;
            var result = (float[])rgba.Clone(); // keeps alpha
            GCHandle src = GCHandle.Alloc(rgba, GCHandleType.Pinned), dst = GCHandle.Alloc(result, GCHandleType.Pinned);
            IntPtr device = IntPtr.Zero, filter = IntPtr.Zero;
            try
            {
                device = oidnNewDevice(0); // default device
                if (device == IntPtr.Zero) { error = "no OIDN device"; return false; }
                oidnCommitDevice(device);
                filter = oidnNewFilter(device, "RTLightmap");
                UIntPtr w = (UIntPtr)width, h = (UIntPtr)height, zero = UIntPtr.Zero, pixel = (UIntPtr)16, row = (UIntPtr)(16 * width);
                const int Float3 = 3;
                oidnSetSharedFilterImage(filter, "color", src.AddrOfPinnedObject(), Float3, w, h, zero, pixel, row);
                oidnSetSharedFilterImage(filter, "output", dst.AddrOfPinnedObject(), Float3, w, h, zero, pixel, row);
                oidnCommitFilter(filter);
                oidnExecuteFilter(filter);
                IntPtr message;
                if (oidnGetDeviceError(device, out message) != 0) { error = Marshal.PtrToStringAnsi(message); return false; }
                Array.Copy(result, rgba, rgba.Length);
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

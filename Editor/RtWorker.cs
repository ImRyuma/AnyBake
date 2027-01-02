#if UNITY_2022_1_OR_NEWER
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace AnyBake
{
    // Hardware ray tracing for an editor on DirectX 11, where a VRChat world has to stay: a second Unity without a window, on DirectX 12 and an empty
    // project of its own in Library, only traces the rays. It gets the scene's triangles, lights and textures over a local socket and sends the light back.
    // The editor and its project keep DirectX 11.
    class RtWorker : IDisposable
    {
        const string Folder = "Library/AnyBakeWorker", Log = Folder + "/worker.log", KeyNo = "AnyBake.Worker.No";
        const int Chunk = 1 << 22, FirstWait = 300000; // the driver compiles the shader at the first pass, for minutes on some computers
        static readonly string[] Outputs = { "_Accum", "_Direct", "_DirAcc", "_Mask", "_Occ", "_Axes" };
        static readonly string[] Frame = { "_Pos", "_Nrm", "_Tan" }; // drawn again for every lightmap, as the outputs are

        internal static bool? Force; // the self-test: whatever the bake's size
        static RtWorker current;

        static string Fingerprint { get { return string.Join("|", SystemInfo.graphicsDeviceName, SystemInfo.graphicsDeviceVersion, Application.unityVersion, PackagePath); } }
        static string PackagePath { get { return UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(RtWorker).Assembly).resolvedPath.Replace('\\', '/'); } }

        // Why it did not work on this computer the last time, null when it may. Asked again by the system check's Re-run.
        internal static string Refused { get { var no = EditorPrefs.GetString(KeyNo).Split('\n'); return no.Length == 2 && no[0] == Fingerprint ? no[1] : null; } }
        internal static void Forget() { EditorPrefs.DeleteKey(KeyNo); }

        // It takes 5 to 20 s to start: only for bakes that would take a minute or more without it.
        internal static bool Useful(double minutes)
        {
            return SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11 && (Force ?? minutes >= 1 && Refused == null);
        }

        static void Refuse(Exception e) { EditorPrefs.SetString(KeyNo, Fingerprint + "\n" + e.Message.Replace('\n', ' ')); }

        // It stopped in the middle of a bake, for want of video memory for example: the next bake does without it.
        internal static Exception Broke(Exception e)
        {
            Refuse(e);
            return new InvalidOperationException("AnyBake: the second Unity that traces the rays stopped (" + e.Message + "). Bake again: software ray tracing is used from now on. Re-run, in the window, tries it again. Details: " + Log, e);
        }

        internal static void Close() { if (current != null) current.Dispose(); }

        Process process; TcpListener listener; TcpClient client; BinaryWriter to; BinaryReader from;
        readonly Dictionary<string, Texture> frame = new Dictionary<string, Texture>();
        readonly byte[] chunk = new byte[Chunk];

        // Null, with a warning, when it cannot be used: the bake goes on with software ray tracing.
        internal static RtWorker Start()
        {
            Close();
            var w = current = new RtWorker();
            try { w.Open(); return w; }
            catch (OperationCanceledException) { w.Dispose(); throw; }
            catch (Exception e)
            {
                w.Dispose();
                Refuse(e);
                Debug.LogWarning("AnyBake: hardware ray tracing could not be started beside this DirectX 11 editor (" + e.Message + "), software ray tracing is used. Details: " + Log);
                return null;
            }
        }

        void Open()
        {
            Directory.CreateDirectory(Folder + "/Assets"); Directory.CreateDirectory(Folder + "/Packages"); Directory.CreateDirectory(Folder + "/ProjectSettings");
            Action<string, string> write = (path, text) => { if (!File.Exists(path) || File.ReadAllText(path) != text) File.WriteAllText(path, text); };
            write(Folder + "/Packages/manifest.json", "{ \"dependencies\": { \"com.imryuma.anybake\": \"file:" + PackagePath + "\" } }");
            write(Folder + "/ProjectSettings/ProjectVersion.txt", "m_EditorVersion: " + Application.unityVersion + "\n");
            listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(1);
            string key = Guid.NewGuid().ToString("N");
            bool warp = Environment.GetCommandLineArgs().Contains("-force-driver-type-warp"); // the self-test on a computer whose card is busy
            process = Process.Start(new ProcessStartInfo(EditorApplication.applicationPath, string.Format("-batchmode -force-d3d12 {0}-projectPath \"{1}\" -logFile \"{2}\" -executeMethod AnyBake.RtWorker.Work -anybakeWorker {3} {4} {5}",
                warp ? "-force-driver-type-warp " : "", Path.GetFullPath(Folder), Path.GetFullPath(Log), ((IPEndPoint)listener.LocalEndpoint).Port, key, Process.GetCurrentProcess().Id)) { UseShellExecute = false, CreateNoWindow = true });
            var clock = Stopwatch.StartNew();
            while (!listener.Pending())
            {
                if (EditorUtility.DisplayCancelableProgressBar("AnyBake", "Starting hardware ray tracing (a second Unity, without a window). The first time takes longer.", Mathf.Min(0.95f, (float)clock.Elapsed.TotalSeconds / 20)))
                    throw new OperationCanceledException("AnyBake: bake canceled.");
                if (process.HasExited) throw new IOException("the second Unity closed, code " + process.ExitCode);
                if (clock.ElapsedMilliseconds > FirstWait) throw new IOException("the second Unity did not answer");
                Thread.Sleep(50);
            }
            Connect(listener.AcceptTcpClient());
            if (from.ReadString() != key) throw new IOException("something else answered");
            Hear();
        }

        void Connect(TcpClient c)
        {
            client = c; client.NoDelay = true;
            var stream = client.GetStream(); stream.ReadTimeout = stream.WriteTimeout = FirstWait;
            to = new BinaryWriter(new BufferedStream(stream, 1 << 16)); from = new BinaryReader(new BufferedStream(stream, 1 << 16));
        }

        // Waits for the other side to have done everything up to here.
        void Answer()
        {
            to.Write('A'); to.Flush();
            Hear();
        }

        void Hear()
        {
            string error = from.ReadString();
            if (error.Length > 0) throw new IOException(error);
        }

        public void Dispose()
        {
            if (current == this) current = null;
            if (client != null) client.Close(); // it closes by itself then
            if (listener != null) listener.Stop();
            if (process == null) return;
            try { if (!process.WaitForExit(client != null ? 5000 : 0)) process.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } // gone already
            process.Dispose(); process = null;
        }

        // What the bake sets on its shader, sent as it is set.
        internal void Set(string name, int v) { to.Write('I'); to.Write(name); to.Write(v); }
        internal void Set(string name, Vector4 v) { to.Write('V'); to.Write(name); for (int i = 0; i < 4; i++) to.Write(v[i]); }

        internal void Set(string name, ComputeBuffer b)
        {
            to.Write('B'); to.Write(name); to.Write(b.count); to.Write(b.stride);
            long size = (long)b.count * b.stride;
            int step = Chunk / b.stride * b.stride; // whole elements only
            for (long done = 0; done < size; done += step)
            {
                int n = (int)Math.Min(step, size - done);
                b.GetData(chunk, 0, (int)done, n); to.Write(chunk, 0, n);
            }
        }

        internal void Set(string name, Texture t)
        {
            if (Frame.Contains(name) || Outputs.Contains(name)) frame[name] = t; else Send(name, t);
        }

        internal void Scene(List<Vector3> verts, int cutStart, bool once)
        {
            to.Write('M'); to.Write(verts.Count); to.Write(cutStart); to.Write(once);
            foreach (var v in verts) { to.Write(v.x); to.Write(v.y); to.Write(v.z); }
        }

        // A new lightmap or batch of light probes: its texels, and empty outputs.
        internal void Begin()
        {
            foreach (var t in frame)
                if (Frame.Contains(t.Key)) Send(t.Key, t.Value);
                else { var rt = (RenderTexture)t.Value; to.Write('O'); to.Write(t.Key); to.Write(rt.width); to.Write(rt.dimension == TextureDimension.Tex2DArray ? rt.volumeDepth : 0); }
            Answer();
        }

        internal void Dispatch(int size) { to.Write('D'); to.Write(size); Answer(); }

        // Brings the light traced so far into the bake's own textures; only: one of them.
        internal void Fetch(string only = null)
        {
            foreach (var name in Outputs.Where(n => only == null || n == only))
            {
                var rt = (RenderTexture)frame[name];
                to.Write('A'); to.Write('R'); to.Write(name); to.Flush(); Hear(); // its errors, then the light
                for (int slice = 0; slice < Slices(rt); slice++)
                {
                    if (!from.ReadBoolean()) { var was = RenderTexture.active; Graphics.SetRenderTarget(rt, 0, CubemapFace.Unknown, slice); GL.Clear(false, true, Color.clear); RenderTexture.active = was; continue; }
                    var t = new Texture2D(rt.width, rt.height, rt.graphicsFormat, TextureCreationFlags.None);
                    try { Fill(t.GetRawTextureData<byte>(), from, chunk); t.Apply(false); Graphics.CopyTexture(t, 0, 0, rt, slice, 0); }
                    finally { Object.DestroyImmediate(t); }
                }
            }
        }

        static int Slices(Texture t) { return t.dimension == TextureDimension.Cube ? 6 : t is RenderTexture && t.dimension == TextureDimension.Tex2DArray ? ((RenderTexture)t).volumeDepth : 1; }

        static void Fill(NativeArray<byte> into, BinaryReader from, byte[] chunk)
        {
            for (int done = 0, n; done < into.Length; done += n)
            {
                n = from.Read(chunk, 0, Math.Min(chunk.Length, into.Length - done));
                if (n == 0) throw new EndOfStreamException();
                NativeArray<byte>.Copy(chunk, 0, into, done, n);
            }
        }

        static NativeArray<byte> Pixels(Texture t, int slice)
        {
            var r = AsyncGPUReadback.Request(t, 0, 0, t.width, 0, t.height, slice, 1);
            r.WaitForCompletion();
            if (r.hasError) throw new InvalidOperationException("the texture '" + t.name + "' (" + t.graphicsFormat + ") cannot be read");
            return r.GetData<byte>();
        }

        static void Write(NativeArray<byte> data, BinaryWriter to, byte[] chunk)
        {
            for (int done = 0, n; done < data.Length; done += n)
            {
                n = Math.Min(chunk.Length, data.Length - done);
                NativeArray<byte>.Copy(data, done, chunk, 0, n); to.Write(chunk, 0, n);
            }
        }

        void Send(string name, Texture t)
        {
            Texture plain = null;
            if (GraphicsFormatUtility.IsCompressedFormat(t.graphicsFormat)) // HDRP's sky picture: only plain ones can be read
            {
                plain = new Cubemap(t.width, TextureFormat.RGBAHalf, false);
                if (t.dimension != TextureDimension.Cube || !Graphics.ConvertTexture(t, plain)) throw new InvalidOperationException("the texture '" + t.name + "' cannot be read");
                t = plain;
            }
            try
            {
                to.Write('T'); to.Write(name); to.Write((int)t.dimension); to.Write(t.width); to.Write(t.height); to.Write(Slices(t)); to.Write((int)t.graphicsFormat); to.Write((int)t.wrapMode); to.Write((int)t.filterMode);
                for (int i = 0; i < Slices(t); i++) Write(Pixels(t, i), to, chunk);
            }
            finally { Object.DestroyImmediate(plain); }
        }

        // ---- The second Unity ----

        public static void Work()
        {
            try
            {
                var args = Environment.GetCommandLineArgs(); int at = Array.IndexOf(args, "-anybakeWorker");
                var w = new RtWorker(); w.Connect(new TcpClient("127.0.0.1", int.Parse(args[at + 1])));
                w.to.Write(args[at + 2]);
                w.Serve(Process.GetProcessById(int.Parse(args[at + 3])));
            }
            catch (Exception e) { Debug.Log("AnyBake: the bake is over (" + e.Message + ")"); } // the editor closed the line
            EditorApplication.Exit(0);
        }

        void Serve(Process editor)
        {
            string error = !SystemInfo.supportsRayTracing ? "no hardware ray tracing on " + SystemInfo.graphicsDeviceName : SystemCheck.Test(true) ?? "";
            to.Write(error); to.Flush();
            var rts = AssetDatabase.LoadAssetAtPath<RayTracingShader>(SystemCheck.RtPath);
            var buffers = new Dictionary<string, ComputeBuffer>(); var textures = new Dictionary<string, Texture>();
            var sync = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            RayTracingAccelerationStructure accel = null;
            Action<string, Texture> bind = (name, t) =>
            {
                Texture old;
                if (textures.TryGetValue(name, out old) && old) { if (old is RenderTexture) ((RenderTexture)old).Release(); Object.DestroyImmediate(old); }
                textures[name] = t; rts.SetTexture(name, t);
                if (name == "_Tex") Shader.SetGlobalTexture(name, t); // hit shaders read it as a global
            };
            while (true)
            {
                char what;
                // Nothing for minutes: the editor is busy with something else, or gone without closing the line.
                try { what = from.ReadChar(); } catch (IOException e) { var s = e.InnerException as SocketException; if (s != null && s.SocketErrorCode == SocketError.TimedOut && !editor.HasExited) continue; throw; }
                string name = "MDA".IndexOf(what) < 0 ? from.ReadString() : null;
                try
                {
                    switch (what)
                    {
                        case 'I': rts.SetInt(name, from.ReadInt32()); break;
                        case 'V': rts.SetVector(name, new Vector4(from.ReadSingle(), from.ReadSingle(), from.ReadSingle(), from.ReadSingle())); break;
                        case 'B':
                        {
                            int count = from.ReadInt32(), stride = from.ReadInt32(); long size = (long)count * stride;
                            ComputeBuffer b;
                            if (buffers.TryGetValue(name, out b)) b.Release();
                            buffers[name] = b = new ComputeBuffer(count, stride);
                            int step = Chunk / stride * stride;
                            for (long done = 0; done < size; done += step)
                            {
                                int n = (int)Math.Min(step, size - done);
                                for (int got = 0, k; got < n; got += k) if ((k = from.Read(chunk, got, n - got)) == 0) throw new EndOfStreamException();
                                b.SetData(chunk, 0, (int)done, n);
                            }
                            rts.SetBuffer(name, b);
                            if (name == "_TriUVs" || name == "_Mats") Shader.SetGlobalBuffer(name, b);
                            break;
                        }
                        case 'T':
                        {
                            var dim = (TextureDimension)from.ReadInt32(); int width = from.ReadInt32(), height = from.ReadInt32(), slices = from.ReadInt32(); var format = (GraphicsFormat)from.ReadInt32();
                            var t = dim == TextureDimension.Cube ? new Cubemap(width, format, TextureCreationFlags.None) : dim == TextureDimension.Tex2DArray ? new Texture2DArray(width, height, slices, format, TextureCreationFlags.None)
                                : (Texture)new Texture2D(width, height, format, TextureCreationFlags.None);
                            t.wrapMode = (TextureWrapMode)from.ReadInt32(); t.filterMode = (FilterMode)from.ReadInt32();
                            for (int i = 0; i < slices; i++)
                                Fill(t is Cubemap ? ((Cubemap)t).GetPixelData<byte>(0, (CubemapFace)i) : t is Texture2DArray ? ((Texture2DArray)t).GetPixelData<byte>(0, i) : ((Texture2D)t).GetPixelData<byte>(0), from, chunk);
                            if (t is Cubemap) ((Cubemap)t).Apply(false); else if (t is Texture2DArray) ((Texture2DArray)t).Apply(false); else ((Texture2D)t).Apply(false);
                            bind(name, t);
                            break;
                        }
                        case 'O':
                        {
                            int size = from.ReadInt32(), slices = from.ReadInt32();
                            var t = Baker.NewRT(size, slices);
                            for (int i = 0; i < Math.Max(1, slices); i++) { Graphics.SetRenderTarget(t, 0, CubemapFace.Unknown, i); GL.Clear(false, true, Color.clear); }
                            RenderTexture.active = null;
                            bind(name, t);
                            break;
                        }
                        case 'A': to.Write(""); to.Flush(); break;
                        case 'M':
                        {
                            var verts = new Vector3[from.ReadInt32()]; int cutStart = from.ReadInt32(); bool once = from.ReadBoolean();
                            for (int i = 0; i < verts.Length; i++) verts[i] = new Vector3(from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
                            Object[] made;
                            accel = Baker.SceneAccel(verts, cutStart, once, out made);
                            rts.SetShaderPass("AnyBake"); rts.SetAccelerationStructure("_Scene", accel);
                            break;
                        }
                        case 'D':
                        {
                            int size = from.ReadInt32();
                            rts.Dispatch("RayGen", size, size, 1);
                            RenderTexture.active = (RenderTexture)textures["_Accum"]; sync.ReadPixels(new Rect(0, 0, 1, 1), 0, 0); RenderTexture.active = null; // waits for the card
                            break;
                        }
                        case 'R':
                        {
                            for (int i = 0; i < Slices(textures[name]); i++)
                            {
                                var data = Pixels(textures[name], i); var words = data.Reinterpret<ulong>(1); bool any = false;
                                for (int k = 0; k < words.Length && !any; k++) any = words[k] != 0;
                                to.Write(any);
                                if (any) Write(data, to, chunk);
                            }
                            to.Flush();
                            break;
                        }
                        default: throw new InvalidDataException("unknown message " + (int)what);
                    }
                }
                catch (Exception e) when (!(e is IOException)) { Debug.LogException(e); to.Write(e.Message + "."); to.Flush(); while (from.Read(chunk, 0, Chunk) > 0) { } return; } // the bake stops with it
            }
        }
    }
}
#endif

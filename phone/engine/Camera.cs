// The phone's cameras for the Camera node, through Android's own C libraries (camera2ndk and mediandk).
// Same settings, in the same order, as the computer version's node, so layouts work on both.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace AppToMic
{
    static unsafe class Ndk
    {
        const string Cam = "libcamera2ndk.so", Media = "libmediandk.so";
        [StructLayout(LayoutKind.Sequential)] public struct IdList { public int Count; public byte** Ids; }
        [StructLayout(LayoutKind.Sequential)] public struct Entry { public uint Tag; public byte Type; public uint Count; public int* Data; }
        [StructLayout(LayoutKind.Sequential)] public struct DeviceCalls { public void* Context; public delegate* unmanaged<void*, IntPtr, void> Gone; public delegate* unmanaged<void*, IntPtr, int, void> Failed; }
        [StructLayout(LayoutKind.Sequential)] public struct SessionCalls { public void* Context; public delegate* unmanaged<void*, IntPtr, void> Closed, Ready, Active; }

        [DllImport(Cam)] public static extern IntPtr ACameraManager_create();
        [DllImport(Cam)] public static extern void ACameraManager_delete(IntPtr m);
        [DllImport(Cam)] public static extern int ACameraManager_getCameraIdList(IntPtr m, out IdList* list);
        [DllImport(Cam)] public static extern void ACameraManager_deleteCameraIdList(IdList* list);
        [DllImport(Cam)] public static extern int ACameraManager_getCameraCharacteristics(IntPtr m, byte* id, out IntPtr meta);
        [DllImport(Cam)] public static extern int ACameraMetadata_getConstEntry(IntPtr meta, uint tag, out Entry e);
        [DllImport(Cam)] public static extern void ACameraMetadata_free(IntPtr meta);
        [DllImport(Cam)] public static extern int ACameraManager_openCamera(IntPtr m, [MarshalAs(UnmanagedType.LPUTF8Str)] string id, DeviceCalls* calls, out IntPtr device);
        [DllImport(Cam)] public static extern int ACameraDevice_close(IntPtr device);
        [DllImport(Cam)] public static extern int ACaptureSessionOutputContainer_create(out IntPtr c);
        [DllImport(Cam)] public static extern void ACaptureSessionOutputContainer_free(IntPtr c);
        [DllImport(Cam)] public static extern int ACaptureSessionOutput_create(IntPtr window, out IntPtr o);
        [DllImport(Cam)] public static extern void ACaptureSessionOutput_free(IntPtr o);
        [DllImport(Cam)] public static extern int ACaptureSessionOutputContainer_add(IntPtr c, IntPtr o);
        [DllImport(Cam)] public static extern int ACameraOutputTarget_create(IntPtr window, out IntPtr t);
        [DllImport(Cam)] public static extern void ACameraOutputTarget_free(IntPtr t);
        [DllImport(Cam)] public static extern int ACameraDevice_createCaptureRequest(IntPtr device, int template, out IntPtr request);
        [DllImport(Cam)] public static extern void ACaptureRequest_free(IntPtr request);
        [DllImport(Cam)] public static extern int ACaptureRequest_addTarget(IntPtr request, IntPtr target);
        [DllImport(Cam)] public static extern int ACameraDevice_createCaptureSession(IntPtr device, IntPtr outputs, SessionCalls* calls, out IntPtr session);
        [DllImport(Cam)] public static extern int ACameraCaptureSession_setRepeatingRequest(IntPtr session, IntPtr calls, int count, IntPtr* requests, IntPtr sequence);
        [DllImport(Cam)] public static extern void ACameraCaptureSession_close(IntPtr session);

        [DllImport(Media)] public static extern int AImageReader_new(int w, int h, int format, int images, out IntPtr reader);
        [DllImport(Media)] public static extern void AImageReader_delete(IntPtr reader);
        [DllImport(Media)] public static extern int AImageReader_getWindow(IntPtr reader, out IntPtr window);
        [DllImport(Media)] public static extern int AImageReader_acquireLatestImage(IntPtr reader, out IntPtr image);
        [DllImport(Media)] public static extern void AImage_delete(IntPtr image);
        [DllImport(Media)] public static extern int AImage_getWidth(IntPtr image, out int v);
        [DllImport(Media)] public static extern int AImage_getHeight(IntPtr image, out int v);
        [DllImport(Media)] public static extern int AImage_getPlaneData(IntPtr image, int plane, out byte* data, out int length);
        [DllImport(Media)] public static extern int AImage_getPlaneRowStride(IntPtr image, int plane, out int v);
        [DllImport(Media)] public static extern int AImage_getPlanePixelStride(IntPtr image, int plane, out int v);

        public static readonly bool Here = NativeLibrary.TryLoad(Cam, out _) && NativeLibrary.TryLoad(Media, out _);
        public const uint LENS_FACING = 0x80005, ORIENTATION = 0xE000E, SIZES = 0xD000A;
        public const int YUV = 0x23;
    }

    static unsafe class Cameras
    {
        public class Device { public string Name, Id; public bool Front; public int Turn; public List<(int W, int H)> Sizes = new List<(int, int)>(); }

        public static List<Device> List()
        {
            var list = new List<Device>();
            if (!Ndk.Here) return list;
            var m = Ndk.ACameraManager_create();
            Ndk.IdList* ids = null;
            try
            {
                if (Ndk.ACameraManager_getCameraIdList(m, out ids) != 0 || ids == null) return list;
                for (int i = 0; i < ids->Count; i++)
                {
                    IntPtr meta;
                    if (Ndk.ACameraManager_getCameraCharacteristics(m, ids->Ids[i], out meta) != 0) continue;
                    var d = new Device { Id = Marshal.PtrToStringUTF8((IntPtr)ids->Ids[i]) };
                    Ndk.Entry e;
                    int facing = Ndk.ACameraMetadata_getConstEntry(meta, Ndk.LENS_FACING, out e) == 0 && e.Count > 0 ? *(byte*)e.Data : 2;
                    d.Front = facing == 0;
                    if (Ndk.ACameraMetadata_getConstEntry(meta, Ndk.ORIENTATION, out e) == 0 && e.Count > 0) d.Turn = e.Data[0];
                    if (Ndk.ACameraMetadata_getConstEntry(meta, Ndk.SIZES, out e) == 0)
                        for (uint k = 0; k + 3 < e.Count; k += 4) if (e.Data[k] == Ndk.YUV && e.Data[k + 3] == 0) d.Sizes.Add((e.Data[k + 1], e.Data[k + 2]));
                    Ndk.ACameraMetadata_free(meta);
                    string name = facing == 0 ? "Front camera" : facing == 1 ? "Back camera" : "Other camera";
                    int same = list.Count(x => x.Name.StartsWith(name));
                    d.Name = same == 0 ? name : name + " " + (same + 1);
                    if (d.Sizes.Count > 0) list.Add(d);
                }
            }
            finally { if (ids != null) Ndk.ACameraManager_deleteCameraIdList(ids); Ndk.ACameraManager_delete(m); }
            return list;
        }
    }

    unsafe class CameraNode : Node
    {
        readonly Param cam, quality, mirror;
        Thread thread; volatile bool stop;
        readonly VideoFrame[] pool = new VideoFrame[4]; int next;

        public CameraNode()
        {
            HasInput = false; OutKind = PortKind.Video;
            cam = Choice("Camera", CameraList, "Back camera", "Back camera");
            cam.OnChanged = Restart;
            quality = Choice("Quality", () => new List<Option> {
                new Option("0", "Best the camera has"), new Option("2160", "Up to 4K"), new Option("1080", "Up to 1080p"),
                new Option("720", "Up to 720p"), new Option("480", "Up to 480p") }, "720", "Up to 720p");
            quality.OnChanged = Restart;
            mirror = Toggle("Mirror (flip left/right)", false);
        }

        public override string SourceMeta { get { return "Camera: " + cam.Label; } }
        public override void Process(float[] input, float[] output) { Array.Clear(output, 0, output.Length); }

        static List<Option> CameraList()
        {
            var o = Cameras.List().Select(d => new Option(d.Name, d.Name)).ToList();
            if (o.Count == 0) o.Add(new Option("", "(no camera found)"));
            return o;
        }

        public override void Start() { Restart(); }
        public override void Stop() { stop = true; var t = thread; thread = null; if (t != null) t.Join(3000); }

        void Restart()
        {
            Stop();
            if (!Engine.Running) return;
            Error = null; Info = "Opening the camera…"; stop = false;
            thread = new Thread(Run) { IsBackground = true, Name = "camera" };
            thread.Start();
        }

        void Run()
        {
            while (!stop)
            {
                try { Error = RunOnce(); } catch (Exception e) { Error = "Camera: " + e.Message; }
                for (int i = 0; i < 20 && !stop; i++) Thread.Sleep(100);
            }
        }

        // the camera says these on a thread of its own; one flag for all cameras is enough: whoever is open tries again
        static volatile bool lost;
        [UnmanagedCallersOnly] static void Gone(void* c, IntPtr d) { lost = true; }
        [UnmanagedCallersOnly] static void Failed(void* c, IntPtr d, int e) { lost = true; }
        [UnmanagedCallersOnly] static void Nothing(void* c, IntPtr s) { }

        static void Must(int code) { if (code != 0) throw new Exception(code == -10003 || code == -13 ? "no permission" : "can't open it, another app may be using it (" + code + ")"); }

        // opens the camera and reads until stopped; returns why it stopped
        string RunOnce()
        {
            var devs = Cameras.List();
            // (a layout from a computer names a camera this phone doesn't have: the back one then)
            var dev = devs.FirstOrDefault(d => d.Name == cam.Key) ?? devs.FirstOrDefault(d => !d.Front) ?? devs.FirstOrDefault();
            if (dev == null) return "No camera found";
            int limit = int.Parse(quality.Key);
            var size = dev.Sizes.Where(s => limit <= 0 || Math.Min(s.W, s.H) <= limit)
                .OrderBy(s => Math.Abs(s.W * 9 - s.H * 16) < 200 ? 0 : 1).ThenByDescending(s => (long)s.W * s.H).DefaultIfEmpty(dev.Sizes[0]).First();

            IntPtr manager = Ndk.ACameraManager_create(), reader = IntPtr.Zero, device = IntPtr.Zero, outputs = IntPtr.Zero, output = IntPtr.Zero, target = IntPtr.Zero, request = IntPtr.Zero, session = IntPtr.Zero;
            var dc = (Ndk.DeviceCalls*)NativeMemory.AllocZeroed((nuint)sizeof(Ndk.DeviceCalls)); dc->Gone = &Gone; dc->Failed = &Failed;
            var sc = (Ndk.SessionCalls*)NativeMemory.AllocZeroed((nuint)sizeof(Ndk.SessionCalls)); sc->Closed = &Nothing; sc->Ready = &Nothing; sc->Active = &Nothing;
            lost = false;
            try
            {
                IntPtr window;
                Must(Ndk.AImageReader_new(size.W, size.H, Ndk.YUV, 3, out reader));
                Must(Ndk.AImageReader_getWindow(reader, out window));
                Must(Ndk.ACameraManager_openCamera(manager, dev.Id, dc, out device));
                Must(Ndk.ACaptureSessionOutputContainer_create(out outputs));
                Must(Ndk.ACaptureSessionOutput_create(window, out output));
                Must(Ndk.ACaptureSessionOutputContainer_add(outputs, output));
                Must(Ndk.ACameraOutputTarget_create(window, out target));
                Must(Ndk.ACameraDevice_createCaptureRequest(device, 3 /* video */, out request));
                Must(Ndk.ACaptureRequest_addTarget(request, target));
                Must(Ndk.ACameraDevice_createCaptureSession(device, outputs, sc, out session));
                IntPtr r = request;
                Must(Ndk.ACameraCaptureSession_setRepeatingRequest(session, IntPtr.Zero, 1, &r, IntPtr.Zero));

                var clock = System.Diagnostics.Stopwatch.StartNew(); long last = Fx.Ms(); int count = 0; double fps = 0;
                while (!stop)
                {
                    IntPtr image;
                    if (Ndk.AImageReader_acquireLatestImage(reader, out image) != 0 || image == IntPtr.Zero)
                    {
                        if (lost || Fx.Ms() - last > 5000) return "The camera stopped (another app may be using it)";
                        Thread.Sleep(4); continue;
                    }
                    last = Fx.Ms();
                    VideoFrame f = null;
                    try { if (Enabled) f = Read(image, dev); } finally { Ndk.AImage_delete(image); }
                    if (f == null) continue;
                    Error = null;
                    EmitFrame(f, SourceMeta);
                    count++;
                    if (clock.ElapsedMilliseconds >= 1000) { fps = count * 1000.0 / clock.ElapsedMilliseconds; count = 0; clock.Restart(); }
                    Info = f.W + "×" + f.H + " · " + fps.ToString("0") + " fps";
                }
                return null;
            }
            finally
            {
                if (session != IntPtr.Zero) Ndk.ACameraCaptureSession_close(session);
                if (request != IntPtr.Zero) Ndk.ACaptureRequest_free(request);
                if (target != IntPtr.Zero) Ndk.ACameraOutputTarget_free(target);
                if (device != IntPtr.Zero) Ndk.ACameraDevice_close(device);
                if (outputs != IntPtr.Zero) Ndk.ACaptureSessionOutputContainer_free(outputs);
                if (output != IntPtr.Zero) Ndk.ACaptureSessionOutput_free(output);
                if (reader != IntPtr.Zero) Ndk.AImageReader_delete(reader);
                Ndk.ACameraManager_delete(manager);
                NativeMemory.Free(dc); NativeMemory.Free(sc);
            }
        }

        // the camera's YUV picture as BGRA, turned the way the phone is held upright
        VideoFrame Read(IntPtr image, Cameras.Device dev)
        {
            int w, h, ys, cs, cp, n; byte* y0, u0, v0;
            Must(Ndk.AImage_getWidth(image, out w)); Must(Ndk.AImage_getHeight(image, out h));
            Must(Ndk.AImage_getPlaneData(image, 0, out y0, out n)); Must(Ndk.AImage_getPlaneData(image, 1, out u0, out n)); Must(Ndk.AImage_getPlaneData(image, 2, out v0, out n));
            Must(Ndk.AImage_getPlaneRowStride(image, 0, out ys)); Must(Ndk.AImage_getPlaneRowStride(image, 1, out cs)); Must(Ndk.AImage_getPlanePixelStride(image, 1, out cp));
            int turn = dev.Turn / 90 % 4, W = turn % 2 == 1 ? h : w, H = turn % 2 == 1 ? w : h;
            bool flip = mirror.On != dev.Front;   // the front camera shows you like a mirror, as every camera app does
            var f = pool[next];
            if (f == null || f.W != W || f.H != H) pool[next] = f = new VideoFrame(W, H);
            next = (next + 1) % pool.Length;
            IntPtr Y = (IntPtr)y0, U = (IntPtr)u0, V = (IntPtr)v0;
            Parallel.For(0, H, y =>
            {
                byte* py = (byte*)Y, pu = (byte*)U, pv = (byte*)V;
                fixed (byte* d0 = &f.Px[y * W * 4])
                    for (int x = 0; x < W; x++)
                    {
                        int X = flip ? W - 1 - x : x, sx, sy;
                        if (turn == 0) { sx = X; sy = y; }
                        else if (turn == 1) { sx = y; sy = h - 1 - X; }
                        else if (turn == 2) { sx = w - 1 - X; sy = h - 1 - y; }
                        else { sx = w - 1 - y; sy = X; }
                        int c = (sy >> 1) * cs + (sx >> 1) * cp, l = py[sy * ys + sx] << 8, u = pu[c] - 128, v = pv[c] - 128;   // (full range, like every phone camera)
                        int r = (l + 359 * v) >> 8, g = (l - 88 * u - 183 * v) >> 8, b = (l + 454 * u) >> 8;
                        byte* d = d0 + x * 4;
                        d[0] = (byte)Math.Clamp(b, 0, 255); d[1] = (byte)Math.Clamp(g, 0, 255); d[2] = (byte)Math.Clamp(r, 0, 255); d[3] = 255;
                    }
            });
            return f;
        }
    }
}

// The phone's sound: AAudio, Android's own C library for it (Android 8 and newer).
// Takes the place of linux/Platform/Audio.cs; the nodes in linux/Core use the same names.
// On a computer (dev.py, the tests) there is no AAudio: the microphone is a soft tone and the speaker is a clock.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace AppToMic
{
    static class AAudio
    {
        const string Lib = "libaaudio.so";
        public const int OUTPUT = 0, INPUT = 1, FLOAT = 2, SHARED = 1, LOW_LATENCY = 12, USAGE_MEDIA = 1, VOICE_RECOGNITION = 6, VOICE_COMMUNICATION = 7;

        [DllImport(Lib)] public static extern int AAudio_createStreamBuilder(out IntPtr b);
        [DllImport(Lib)] public static extern void AAudioStreamBuilder_setDirection(IntPtr b, int v);
        [DllImport(Lib)] public static extern void AAudioStreamBuilder_setDeviceId(IntPtr b, int v);
        [DllImport(Lib)] public static extern void AAudioStreamBuilder_setSampleRate(IntPtr b, int v);
        [DllImport(Lib)] public static extern void AAudioStreamBuilder_setChannelCount(IntPtr b, int v);
        [DllImport(Lib)] public static extern void AAudioStreamBuilder_setFormat(IntPtr b, int v);
        [DllImport(Lib)] public static extern void AAudioStreamBuilder_setSharingMode(IntPtr b, int v);
        [DllImport(Lib)] public static extern void AAudioStreamBuilder_setPerformanceMode(IntPtr b, int v);
        [DllImport(Lib)] public static extern void AAudioStreamBuilder_setBufferCapacityInFrames(IntPtr b, int v);
        [DllImport(Lib)] public static extern void AAudioStreamBuilder_setInputPreset(IntPtr b, int v);
        [DllImport(Lib)] public static extern void AAudioStreamBuilder_setUsage(IntPtr b, int v);
        [DllImport(Lib)] public static extern int AAudioStreamBuilder_openStream(IntPtr b, out IntPtr s);
        [DllImport(Lib)] public static extern int AAudioStreamBuilder_delete(IntPtr b);
        [DllImport(Lib)] public static extern int AAudioStream_requestStart(IntPtr s);
        [DllImport(Lib)] public static extern int AAudioStream_requestStop(IntPtr s);
        [DllImport(Lib)] public static extern int AAudioStream_close(IntPtr s);
        [DllImport(Lib)] public static extern int AAudioStream_setBufferSizeInFrames(IntPtr s, int frames);
        [DllImport(Lib)] public static extern int AAudioStream_getChannelCount(IntPtr s);
        [DllImport(Lib)] public static extern unsafe int AAudioStream_read(IntPtr s, float* data, int frames, long nanos);
        [DllImport(Lib)] public static extern unsafe int AAudioStream_write(IntPtr s, float* data, int frames, long nanos);
        [DllImport(Lib)] static extern IntPtr AAudio_convertResultToText(int code);

        public static readonly bool Here = NativeLibrary.TryLoad(Lib, out _);

        public static Exception Problem(string what, int code)
        {
            string why = Marshal.PtrToStringUTF8(AAudio_convertResultToText(code)) ?? code.ToString();
            return new Exception(why.Contains("DISCONNECTED") ? "The device went away, connecting again…" : what + " (" + why.Replace("AAUDIO_ERROR_", "").Replace('_', ' ').ToLowerInvariant() + ")");
        }
    }

    // One open microphone or speaker, 48 kHz stereo float.
    sealed unsafe class Stream48 : IDisposable
    {
        const long Wait = 500_000_000;   // half a second, then look whether to stop
        readonly IntPtr s; readonly bool input;
        readonly Stopwatch clock = Stopwatch.StartNew(); long done; double phase;   // without AAudio

        public Stream48(bool input, int device, int preset, int latencyFrames)
        {
            this.input = input;
            if (!AAudio.Here) return;
            IntPtr b; int e = AAudio.AAudio_createStreamBuilder(out b);
            if (e < 0) throw AAudio.Problem("No sound on this phone", e);
            try
            {
                AAudio.AAudioStreamBuilder_setDirection(b, input ? AAudio.INPUT : AAudio.OUTPUT);
                if (device > 0) AAudio.AAudioStreamBuilder_setDeviceId(b, device);
                AAudio.AAudioStreamBuilder_setSampleRate(b, Audio.RATE);
                AAudio.AAudioStreamBuilder_setChannelCount(b, Audio.CHANNELS);
                AAudio.AAudioStreamBuilder_setFormat(b, AAudio.FLOAT);
                AAudio.AAudioStreamBuilder_setSharingMode(b, AAudio.SHARED);
                AAudio.AAudioStreamBuilder_setPerformanceMode(b, AAudio.LOW_LATENCY);
                AAudio.AAudioStreamBuilder_setBufferCapacityInFrames(b, latencyFrames * 4);
                if (input) AAudio.AAudioStreamBuilder_setInputPreset(b, preset); else AAudio.AAudioStreamBuilder_setUsage(b, AAudio.USAGE_MEDIA);
                e = AAudio.AAudioStreamBuilder_openStream(b, out s);
                if (e < 0) throw AAudio.Problem(input ? "Can't open the microphone" : "Can't open the speaker", e);
            }
            finally { AAudio.AAudioStreamBuilder_delete(b); }
            if (!input) AAudio.AAudioStream_setBufferSizeInFrames(s, latencyFrames);
            e = AAudio.AAudioStream_requestStart(s);
            if (e < 0) { AAudio.AAudioStream_close(s); throw AAudio.Problem(input ? "Can't start the microphone" : "Can't start the speaker", e); }
        }

        // reads or writes all of it; false: asked to stop
        public bool Move(float[] data, int frames, Func<bool> stop)
        {
            if (!AAudio.Here)
            {
                done += frames;
                while (clock.Elapsed.TotalSeconds * Audio.RATE < done) { if (stop()) return false; Thread.Sleep(1); }
                if (input) for (int i = 0; i < frames; i++) { phase += 440.0 / Audio.RATE; data[2 * i] = data[2 * i + 1] = (float)(0.1 * Math.Sin(phase * 2 * Math.PI)); }
                return true;
            }
            int at = 0, quiet = 0;
            fixed (float* p = data)
                while (at < frames)
                {
                    if (stop()) return false;
                    int n = input ? AAudio.AAudioStream_read(s, p + at * 2, frames - at, Wait) : AAudio.AAudioStream_write(s, p + at * 2, frames - at, Wait);
                    if (n < 0) throw AAudio.Problem(input ? "The microphone stopped" : "The speaker stopped", n);
                    if (n == 0 && ++quiet > 6) throw new Exception(input ? "No sound from the microphone, trying again…" : "The speaker doesn't answer, trying again…");
                    at += n;
                }
            return true;
        }

        public void Dispose()
        {
            if (s == IntPtr.Zero) return;
            AAudio.AAudioStream_requestStop(s);
            AAudio.AAudioStream_close(s);
        }
    }

    static class Audio
    {
        public const int RENDER = 0, CAPTURE = 1;
        public const int RATE = 48000, CHANNELS = 2;
        public const string CableSink = "apptomic", CallMic = "call";   // CableSink: what a layout from a computer calls its virtual microphone

        // what the phone has, told by phone_app.py (Android lists them in Java only)
        public class Device { public int Id; public string Key, Name; public bool Sink; }
        public static volatile List<Device> Devices = new List<Device>();

        public static void BoostThread() { try { Thread.CurrentThread.Priority = ThreadPriority.Highest; } catch { } }

        public static List<DeviceInfo> GetDevices(int flow)
        {
            var list = new List<DeviceInfo>();
            if (flow == RENDER) list.Add(FindCableInput());
            else list.Add(new DeviceInfo { Id = CallMic, Name = "Microphone for calls (takes out echo)" });
            list.AddRange(Devices.Where(d => d.Sink == (flow == RENDER)).Select(d => new DeviceInfo { Id = d.Key, Name = d.Name }));
            return list;
        }

        // where an output plays when nothing else was picked: Android decides (headphones when there are some)
        public static DeviceInfo FindCableInput(bool create = true) { return new DeviceInfo { Id = "phone", Name = "Speaker or headphones" }; }
        public static string RealDefaultSource() { return "phone"; }
        public static string VirtualMicName(string sink) { return ""; }
        public static List<AppItem> FindApps() { return new List<AppItem>(); }

        // the phone's number for a device; 0: let Android choose; -1: not connected
        public static int IdOf(string key, bool sink)
        {
            if (string.IsNullOrEmpty(key) || key == "phone" || key == CallMic) return 0;
            var d = Devices.FirstOrDefault(x => x.Key == key && x.Sink == sink);
            return d == null ? -1 : d.Id;
        }
    }

    // ------------------------------------------------------------------ microphone thread
    class CaptureWorker
    {
        public readonly Ring Ring = new Ring(Audio.RATE);
        public volatile string Error;
        public volatile float Boost = 1;
        public volatile string Binary;
        public bool FollowDefault;
        readonly string device;
        Thread thread; volatile bool stop;

        public CaptureWorker(int pid, string deviceId) { device = deviceId; }
        public void Start() { thread = new Thread(Run) { IsBackground = true, Name = "capture" }; thread.Start(); }
        public void Stop() { stop = true; if (thread != null) thread.Join(2000); }

        // goes on by itself when the stream breaks off (headphones pulled out, another app took the microphone)
        void Run()
        {
            Audio.BoostThread();
            var f = new float[Engine.BLOCK * 2];
            while (!stop)
            {
                try
                {
                    int id = Audio.IdOf(device, false);
                    if (id < 0) throw new Exception("This microphone isn't connected");
                    using (var s = new Stream48(true, id, device == Audio.CallMic ? AAudio.VOICE_COMMUNICATION : AAudio.VOICE_RECOGNITION, Engine.BLOCK * 2))
                        while (s.Move(f, Engine.BLOCK, () => stop)) { Ring.Write(f, Engine.BLOCK); if (Error != null) Error = null; }
                }
                catch (Exception e) { if (!stop) Error = e.Message; }
                for (int i = 0; i < 5 && !stop; i++) Thread.Sleep(100);
            }
        }
    }

    // ------------------------------------------------------------------ speaker thread
    class RenderWorker
    {
        public readonly Ring Ring = new Ring(Audio.RATE);
        public volatile string Error;
        readonly string device;
        Thread thread; volatile bool stop;

        public RenderWorker(string deviceId) { device = deviceId; }
        public void Start() { thread = new Thread(Run) { IsBackground = true, Name = "render" }; thread.Start(); }
        public void Stop() { stop = true; if (thread != null) thread.Join(2000); }

        void Run()
        {
            Audio.BoostThread();
            while (!stop)
            {
                try { Play(); }
                catch (Exception e) { if (!stop) Error = e.Message; }
                for (int i = 0; i < 5 && !stop; i++) Thread.Sleep(100);
            }
        }

        // The first output to open is the clock of the whole graph: writing waits until the phone wants more.
        void Play()
        {
            const int B = Engine.BLOCK;
            int id = Audio.IdOf(device, true);
            if (id < 0) throw new Exception("This speaker isn't connected");
            try
            {
                using (var s = new Stream48(false, id, 0, B * 4))
                {
                    var f = new float[B * 2];
                    bool primed = false, master;
                    do
                    {
                        master = Engine.TryClaimClock(this);
                        int n;
                        if (master)
                        {
                            for (int guard = 0; Ring.Count < B && !stop && guard < 20; guard++) Engine.ProduceBlock();
                            n = Ring.Read(f, B);
                        }
                        else
                        {
                            int queued = Ring.Count;
                            if (queued > B * 6) { Ring.Skip(queued - B * 2); queued = B * 2; }   // drifted behind: catch up
                            if (!primed && queued >= B * 2) primed = true;
                            n = primed ? Ring.Read(f, B) : 0;
                            if (n == 0) primed = false;
                        }
                        if (n < B) Array.Clear(f, n * 2, (B - n) * 2);
                        if (Error != null) Error = null;
                    } while (s.Move(f, B, () => stop));
                }
            }
            finally { Engine.ReleaseClock(this); }
        }
    }
}

// Metadata and logging nodes.
//   Metadata: replaces the internal metadata (where the signal came from) on audio or text.
//   Save:     records audio to WAV (metadata embedded; stays playable after a power cut) or appends text to a daily log with timestamp + metadata.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace AppToMic
{
    static class KindParam
    {
        public static List<Option> Options()
        {
            return new List<Option> { new Option("audio", "Audio"), new Option("text", "Text") };
        }
        public static PortKind Of(Param p) { return p.Key == "text" ? PortKind.Text : PortKind.Audio; }
    }

    // ================================================================== metadata replace
    class MetaNode : Node
    {
        readonly Param kind, meta;

        public MetaNode()
        {
            kind = Choice("Works on", KindParam.Options, "audio", "Audio");
            kind.OnChanged = () => SetKinds(KindParam.Of(kind));
            meta = Text("Metadata", "(type the replacement)");
            meta.Label2 = "Set";
        }

        public override void Loaded() { SetKinds(KindParam.Of(kind)); }
        public override string MetaOverride { get { return Enabled && meta.Key.Trim().Length > 0 ? meta.Key.Trim().Replace("\r\n", " ") : null; } }   // off: passes metadata unchanged

        public override void Process(float[] input, float[] output)
        {
            Array.Copy(input, output, input.Length);
            if (InKind == PortKind.Audio) Info = "In: " + (InMeta.Length > 0 ? InMeta : "(nothing)");
        }

        public override void OnText(string text, string m, string lang)
        {
            Info = "In: " + (m.Length > 0 ? m : "(nothing)");
            EmitText(text, m, lang);   // EmitText applies MetaOverride
        }
    }

    // ================================================================== mix
    // Joins wires: everything plugged into the input comes out of the output (audio is added together,
    // text messages are passed along). Handy for tidying up wiring.
    class MixNode : Node
    {
        readonly Param kind;
        public MixNode()
        {
            kind = Choice("Works on", KindParam.Options, "audio", "Audio");
            kind.OnChanged = () => SetKinds(KindParam.Of(kind));
        }
        public override void Loaded() { SetKinds(KindParam.Of(kind)); }
        public override void OnText(string text, string meta, string lang) { EmitText(text, meta, lang); }
    }

    // ================================================================== delay (audio buffer)
    // Keeps the last minute of sound and plays it back late by the set time. It keeps recording while switched
    // off (the sound then passes straight through), so switching it back on plays from the buffer at once.
    class DelayNode : Node
    {
        const int MaxSeconds = 60;
        readonly Param delay;
        float[] ring;            // stereo, interleaved
        int write;               // next frame to write
        long filled;             // frames recorded so far (until the buffer is full)

        public DelayNode()
        {
            delay = F("Delay", 0.01f, MaxSeconds, 2, "s", 2, true);
        }

        public override bool BypassWhenOff { get { return false; } }
        public override void Reset() { if (ring != null) Array.Clear(ring, 0, ring.Length); write = 0; filled = 0; }
        public override void Start() { if (ring == null) ring = new float[SR * MaxSeconds * 2]; }   // 23 MB: not on the sound thread

        public override void Process(float[] input, float[] output)
        {
            int size = SR * MaxSeconds;
            if (ring == null) ring = new float[size * 2];
            int d = Math.Max(1, Math.Min(size - 1, (int)Math.Round(delay.Value * SR)));
            for (int i = 0; i < B; i++)
            {
                ring[2 * write] = input[2 * i]; ring[2 * write + 1] = input[2 * i + 1];
                int r = write - d; if (r < 0) r += size;
                if (Enabled) { output[2 * i] = ring[2 * r]; output[2 * i + 1] = ring[2 * r + 1]; }
                else { output[2 * i] = input[2 * i]; output[2 * i + 1] = input[2 * i + 1]; }
                if (++write == size) write = 0;
            }
            if (filled < size) filled += B;
            if (!Enabled) Info = "Off: sound passes through (still recording)";
            else if (filled < d) Info = "Filling: " + (filled / (double)SR).ToString("0.0") + " of " + (d / (double)SR).ToString("0.0") + " s";
            else Info = "Playing " + (d / (double)SR).ToString(d < SR ? "0.00" : "0.0") + " s late";
        }
    }
    // ================================================================== switch
    // Lets audio or text through while on, blocks it while off: quicker than unplugging wires.
    class SwitchNode : Node
    {
        readonly Param kind, on;
        float g = 1;

        public SwitchNode()
        {
            kind = Choice("Works on", KindParam.Options, "audio", "Audio");
            kind.OnChanged = () => SetKinds(KindParam.Of(kind));
            on = Toggle("On (let through)", true);
        }

        public override void Loaded() { SetKinds(KindParam.Of(kind)); }
        public override bool BypassWhenOff { get { return false; } }   // the green input switches it, like the toggle

        public override void Process(float[] input, float[] output)
        {
            float target = on.On && Enabled ? 1 : 0, step = 1f / (SR * 0.01f);   // 10 ms fade so switching doesn't click
            for (int i = 0; i < B; i++)
            {
                if (g < target) g = Math.Min(target, g + step); else if (g > target) g = Math.Max(target, g - step);
                output[2 * i] = input[2 * i] * g; output[2 * i + 1] = input[2 * i + 1] * g;
            }
            Info = on.On && Enabled ? "Letting through" : "Blocking";
        }

        public override void OnText(string text, string meta, string lang)
        {
            if (on.On && Enabled) EmitText(text, meta, lang);
            Info = on.On ? "Letting through" : "Blocked: " + text;
        }
    }

    // ================================================================== coupler
    // Either 2 inputs → 1 output (picks which input gets through) or 1 input → 2 outputs (picks which
    // output it goes to). Only the active side, A or B, carries anything.
    class SplitterNode : Node
    {
        readonly Param kind, dir, active;
        float gA = 1, gB;

        public SplitterNode()
        {
            kind = Choice("Works on", KindParam.Options, "audio", "Audio");
            kind.OnChanged = ApplyShape;
            dir = Choice("Shape", () => new List<Option> { new Option("merge", "2 inputs → 1 output"), new Option("split", "1 input → 2 outputs") },
                "merge", "2 inputs → 1 output");
            dir.OnChanged = ApplyShape;
            active = Choice("Active", () => new List<Option> { new Option("A", "A is active"), new Option("B", "B is active") }, "A", "A is active");
            Button("Swap A ↔ B", () => { bool a = active.Key == "A"; active.Key = a ? "B" : "A"; active.Label = a ? "B is active" : "A is active"; });
            ApplyShape();
        }

        bool Merge { get { return dir.Key != "split"; } }
        bool UseB { get { return Owner != null && HasEnableWire() ? !Enabled : active.Key == "B"; } }
        public override bool BypassWhenOff { get { return false; } }   // the green input picks A (on) or B (off)
        bool HasEnableWire() { lock (Owner.Lock) return Owner.Links.Exists(l => l.To == this && l.Port == 3); }

        void ApplyShape()
        {
            In2 = Merge; Out2 = !Merge;
            SetKinds(KindParam.Of(kind));   // also drops wires that no longer fit
        }

        public override void Loaded() { ApplyShape(); }

        public override void Process(float[] input, float[] output)
        {
            float tA = UseB ? 0 : 1, step = 1f / (SR * 0.01f);   // 10 ms crossfade
            for (int i = 0; i < B; i++)
            {
                gA += Math.Max(-step, Math.Min(step, tA - gA)); gB = 1 - gA;
                if (Merge)
                {
                    output[2 * i] = input[2 * i] * gA + In2Buf[2 * i] * gB;
                    output[2 * i + 1] = input[2 * i + 1] * gA + In2Buf[2 * i + 1] * gB;
                }
                else
                {
                    output[2 * i] = input[2 * i] * gA; output[2 * i + 1] = input[2 * i + 1] * gA;
                    Out2Buf[2 * i] = input[2 * i] * gB; Out2Buf[2 * i + 1] = input[2 * i + 1] * gB;
                }
            }
            if (Merge) OutMeta = UseB ? In2Meta : InMeta;
            else { OutMeta = InMeta; Out2Meta = InMeta; }
            Info = Merge ? (UseB ? "Passing input B" : "Passing input A") : (UseB ? "Sending to output B" : "Sending to output A");
        }

        public override void OnTextAt(string text, string meta, string lang, int port)
        {
            if (Merge)
            {
                if ((port == 2) == UseB) EmitText(text, meta, lang);
            }
            else EmitText(text, meta, lang, UseB ? 1 : 0);
        }
    }

    // ================================================================== save
    class SaveNode : Node
    {
        public override bool BypassWhenOff { get { return false; } }
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Audio Nodes logs");
        readonly Param kind, on, folder;
        WavWriter wav;
        string lastMeta;

        public SaveNode()
        {
            HasOutput = false;
            kind = Choice("Save", KindParam.Options, "audio", "Audio");
            kind.OnChanged = () => { SetKinds(KindParam.Of(kind)); Restart(); };
            on = Toggle("Saving", true);
            on.OnChanged = Restart;
            Button("Open folder", () =>
            {
                try { string f = MakeFolder(); System.Diagnostics.Process.Start("explorer.exe", "\"" + f + "\""); } catch (Exception e) { Error = "Can't open the folder: " + e.Message; }
            });
            folder = Text("Folder", "(folder name: click to set)");   // last: wires into settings are saved by position
            folder.OnChanged = Restart;
        }

        // The folder typed into a node: a name is a folder inside `inside`, a full path or ~/… is used as it is.
        public static string FolderFor(string typed, string inside)
        {
            string f = (typed ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (f.Length == 0) return inside;
            if (f == "~" || f.StartsWith("~/") || f.StartsWith("~\\")) f = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + f.Substring(1);
            return Path.Combine(inside, f);
        }

        string MakeFolder()
        {
            string f = FolderFor(folder.Key, Folder);
            Directory.CreateDirectory(f);
            return f;
        }

        public override void Loaded() { SetKinds(KindParam.Of(kind)); }

        void Restart() { if (Engine.Running) { Stop(); Start(); } else Info = null; }

        public override void Start()
        {
            Error = null; lastMeta = null;
            if (!on.On) { Info = "Not saving"; return; }
            if (InKind == PortKind.Text) { Info = "Saving text to " + TextFile(); return; }
            try
            {
                wav = new WavWriter(WavWriter.FreeName(MakeFolder(), DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss") + " audio", ".wav"));
                Info = "Recording " + Path.GetFileName(wav.Path);
            }
            catch (Exception e) { Error = "Can't save: " + e.Message; }
        }

        public override void Stop()
        {
            var w = wav; wav = null;
            if (w != null) w.Close();
        }

        public override void Process(float[] input, float[] output)
        {
            Array.Clear(output, 0, output.Length);
            var w = wav;
            if (w == null || InKind != PortKind.Audio) return;
            if (w.Error != null) { Error = "Can't save: " + w.Error; return; }
            if (!Enabled) { Info = "Paused (on input off)"; return; }
            if (InMeta != lastMeta) { lastMeta = InMeta; w.Note(InMeta); }
            w.Write(input);
            Info = "Recording " + TimeSpan.FromSeconds(w.Frames / (double)SR).ToString(@"hh\:mm\:ss") + (InMeta.Length > 0 ? " · " + InMeta : "");
        }

        string TextFile() { return Path.Combine(FolderFor(folder.Key, Folder), DateTime.Now.ToString("yyyy-MM-dd") + " text log.txt"); }

        public override void OnText(string text, string meta, string lang)
        {
            if (!on.On || !Enabled) return;
            try
            {
                MakeFolder();
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\t" + (meta.Length > 0 ? meta : "(no metadata)") + "\t" + text.Replace("\r", " ").Replace("\n", " ");
                lock (typeof(SaveNode)) File.AppendAllText(TextFile(), line + Environment.NewLine, Encoding.UTF8);
                Info = "Saved: " + text;
            }
            catch (Exception e) { Error = "Can't save: " + e.Message; }
        }
    }

    // 48 kHz 16-bit stereo WAV that survives a crash or a power cut: once a second the sound so far is forced onto the
    // disk, and after it the sizes in the header, so the file on the disk is always a complete WAV up to about the last
    // second. Everything slow happens on a background thread. Past 4 GB (about 6 hours) the header turns into
    // RF64, the WAV for big files; the room for its 64-bit sizes is kept free (JUNK) from the start.
    // Metadata changes are kept with their time and written into the file's INFO chunk (comment field) when it is closed.
    class WavWriter
    {
        const int HeaderSize = 80, SyncMs = 1000;
        public static long BigFrom = uint.MaxValue - (1 << 20);   // file size from which RF64 is used (tests lower it)
        public readonly string Path;
        public volatile string Error;   // set when writing failed (disk full, drive gone): nothing more is written
        readonly FileStream fs;
        readonly object l = new object();
        readonly Queue<short[]> q = new Queue<short[]>();
        readonly Thread thread;
        readonly DateTime started = DateTime.Now;
        readonly List<string> notes = new List<string>();
        bool closing;
        long dataBytes, syncedBytes;
        public long Frames;

        public WavWriter(string path)
        {
            Path = path;
            fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            thread = new Thread(Run) { IsBackground = true, Name = "wav" };
            thread.Start();
        }

        // "<folder>/<name><ext>", with a number added when that file is already there
        public static string FreeName(string folder, string name, string ext)
        {
            string p = System.IO.Path.Combine(folder, name + ext);
            for (int i = 2; File.Exists(p); i++) p = System.IO.Path.Combine(folder, name + " (" + i + ")" + ext);
            return p;
        }

        public void Note(string meta)
        {
            var at = TimeSpan.FromSeconds(Frames / (double)Audio.RATE).ToString(@"hh\:mm\:ss");
            lock (l) notes.Add(at + " " + (meta.Length > 0 ? meta : "(no metadata)"));
        }

        public void Write(float[] block)
        {
            if (Error != null) return;
            var s = new short[block.Length];
            for (int i = 0; i < block.Length; i++) s[i] = (short)Math.Max(-32768, Math.Min(32767, block[i] * 32767f));
            Frames += block.Length / 2;
            lock (l) { q.Enqueue(s); Monitor.Pulse(l); }
        }

        void Run()
        {
            try
            {
                WriteHeader(0);
                fs.Flush(true);
                var bytes = new byte[Engine.BLOCK * 4];
                var since = Stopwatch.StartNew();
                while (true)
                {
                    short[] s = null; bool last = false;
                    lock (l)
                    {
                        if (q.Count == 0 && !closing) Monitor.Wait(l, SyncMs);   // wakes up by itself: the end before a pause gets to the disk too
                        if (q.Count > 0) s = q.Dequeue();
                        else last = closing;
                    }
                    if (last) break;
                    if (s != null)
                    {
                        if (bytes.Length < s.Length * 2) bytes = new byte[s.Length * 2];
                        Buffer.BlockCopy(s, 0, bytes, 0, s.Length * 2);
                        fs.Write(bytes, 0, s.Length * 2);
                        dataBytes += s.Length * 2;
                    }
                    if (since.ElapsedMilliseconds >= SyncMs) { Sync(); since.Restart(); }
                }
                Sync();
                WriteInfo();
            }
            catch (Exception e) { Error = e.Message; lock (l) q.Clear(); }
            finally { try { fs.Dispose(); } catch { } }
        }

        // sound first, then the header that counts it: whichever moment the power goes, the header never promises too much
        void Sync()
        {
            if (dataBytes == syncedBytes) return;
            fs.Flush(true);
            WriteHeader(HeaderSize + dataBytes);
            fs.Flush(true);
            syncedBytes = dataBytes;
        }

        // Finishes the file. Waits for it up to waitMs (-1: as long as it takes); the background thread goes on after that.
        public void Close(int waitMs = 3000)
        {
            lock (l) { closing = true; Monitor.Pulse(l); }
            thread.Join(waitMs);
        }

        void WriteInfo()
        {
            string comment = "Recorded by Audio Nodes.";
            lock (l) if (notes.Count > 0) comment += " Metadata: " + string.Join("; ", notes);
            var info = new MemoryStream();
            Action<string, string> sub = (id, val) =>
            {
                var b = Encoding.UTF8.GetBytes(val + "\0");
                info.Write(Encoding.ASCII.GetBytes(id), 0, 4);
                info.Write(BitConverter.GetBytes(b.Length), 0, 4);
                info.Write(b, 0, b.Length);
                if ((b.Length & 1) == 1) info.WriteByte(0);
            };
            sub("ICRD", started.ToString("yyyy-MM-dd HH:mm:ss"));
            sub("ICMT", comment);
            sub("ISFT", "Audio Nodes");
            var body = info.ToArray();
            fs.Write(Encoding.ASCII.GetBytes("LIST"), 0, 4);
            fs.Write(BitConverter.GetBytes(body.Length + 4), 0, 4);
            fs.Write(Encoding.ASCII.GetBytes("INFO"), 0, 4);
            fs.Write(body, 0, body.Length);
            fs.Flush(true);
            WriteHeader(HeaderSize + dataBytes + 12 + body.Length);
            fs.Flush(true);
        }

        // writes the header for a file of `total` bytes, then goes back to the end
        void WriteHeader(long total)
        {
            bool big = total >= BigFrom;
            var h = new MemoryStream();
            var w = new BinaryWriter(h);
            w.Write(Encoding.ASCII.GetBytes(big ? "RF64" : "RIFF")); w.Write(big ? uint.MaxValue : (uint)Math.Max(HeaderSize - 8, total - 8));
            w.Write(Encoding.ASCII.GetBytes("WAVE"));
            w.Write(Encoding.ASCII.GetBytes(big ? "ds64" : "JUNK")); w.Write(28);
            if (big) { w.Write(total - 8); w.Write(dataBytes); w.Write(dataBytes / 4); w.Write(0); }
            else w.Write(new byte[28]);
            w.Write(Encoding.ASCII.GetBytes("fmt ")); w.Write(16); w.Write((short)1); w.Write((short)2);
            w.Write(Audio.RATE); w.Write(Audio.RATE * 4); w.Write((short)4); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(big ? uint.MaxValue : (uint)dataBytes);
            w.Flush();
            fs.Seek(0, SeekOrigin.Begin);
            fs.Write(h.ToArray(), 0, HeaderSize);
            fs.Seek(0, SeekOrigin.End);
        }
    }
}

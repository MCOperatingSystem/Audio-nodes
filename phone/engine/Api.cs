// What the screens (main.js) can do with the engine, through phone_app.py: an_call takes {"do": "name", …} and
// answers JSON. Everything runs on the Ui thread, one call after another.
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace AppToMic
{
    static class Api
    {
        static Graph graph = new Graph();
        static readonly Engine engine = new Engine();
        static string LayoutFile { get { return Path.Combine(AppPaths.Config, "layout.atm"); } }
        static string LayoutFolder { get { return Path.Combine(AppPaths.Root, "layouts"); } }
        static readonly List<string> undo = new List<string>();
        static string saved = "";
        const float NodeW = 200;

        [UnmanagedCallersOnly(EntryPoint = "an_start")]
        public static void Start(IntPtr root, IntPtr tools)
        {
            AppPaths.Root = Marshal.PtrToStringUTF8(root);
            Directory.CreateDirectory(AppPaths.Documents);
            Directory.CreateDirectory(AppPaths.Config);
            Directory.CreateDirectory(LayoutFolder);
            Environment.SetEnvironmentVariable("HOME", Path.Combine(AppPaths.Root, "home"));
            Environment.SetEnvironmentVariable("PATH", Marshal.PtrToStringUTF8(tools) + ":" + (Environment.GetEnvironmentVariable("PATH") ?? ""));
            Param.OnUi = Ui.Post;
            try { if (File.Exists(LayoutFile)) graph = Graph.Load(LayoutFile); } catch (Exception e) { Console.Error.WriteLine(e); graph = new Graph(); }
            saved = graph.ToText();
            Ui.Start(() =>
            {
                if (Engine.Running) foreach (var n in Nodes()) try { n.Watch(); } catch { }
                Keep();
            });
        }

        [UnmanagedCallersOnly(EntryPoint = "an_call")]
        public static IntPtr Call(IntPtr text)
        {
            string answer;
            try
            {
                using (var doc = JsonDocument.Parse(Marshal.PtrToStringUTF8(text)))
                {
                    var a = doc.RootElement;
                    answer = a.Str("do") == "live" ? Live() : Ui.Do(() => Do(a));
                }
            }
            catch (Exception e) { answer = Json(w => { w.WriteStartObject(); w.WriteString("error", e is Said ? e.Message : e.ToString()); w.WriteBoolean("said", e is Said); w.WriteEndObject(); }); }
            return Marshal.StringToCoTaskMemUTF8(answer);
        }

        [UnmanagedCallersOnly(EntryPoint = "an_free")]
        public static void Free(IntPtr p) { Marshal.FreeCoTaskMem(p); }

        // the picture a Preview node shows, as a JPEG (0 bytes: none yet)
        [UnmanagedCallersOnly(EntryPoint = "an_picture")]
        public static IntPtr Picture(int id, int widest, IntPtr length)
        {
            byte[] jpg = null;
            try { var n = Find(id) as PreviewNode; var f = n == null ? null : n.last; if (f != null) jpg = Phone.Jpeg(f, widest); }
            catch (Exception e) { Console.Error.WriteLine(e); }
            Marshal.WriteInt32(length, jpg == null ? 0 : jpg.Length);
            if (jpg == null) return IntPtr.Zero;
            var p = Marshal.AllocCoTaskMem(jpg.Length);
            Marshal.Copy(jpg, 0, p, jpg.Length);
            return p;
        }

        class Said : Exception { public Said(string text) : base(text) { } }   // a sentence for the person

        static List<Node> Nodes() { lock (graph.Lock) return graph.Nodes.ToList(); }
        static Node Find(int id) { lock (graph.Lock) return graph.Nodes.FirstOrDefault(n => n.Id == id); }
        static Node Need(JsonElement a, string name = "id") { var n = Find(a.Int(name)); if (n == null) throw new Said("That node isn't there any more."); return n; }
        static Param Setting(JsonElement a) { return Need(a).Params[a.Int("setting")]; }

        static float Num(JsonElement a, string name) { return a.TryGetProperty(name, out var v) ? v.GetSingle() : 0; }

        static string Json(Action<Utf8JsonWriter> f)
        {
            var b = new ArrayBufferWriter<byte>();
            using (var w = new Utf8JsonWriter(b)) f(w);
            return Encoding.UTF8.GetString(b.WrittenSpan);
        }

        static void Keep()
        {
            string now = graph.ToText();
            if (now == saved) return;
            graph.Save(LayoutFile); saved = now;
        }

        // call before a change that "Undo" takes back
        static void Mark() { undo.Add(graph.ToText()); if (undo.Count > 40) undo.RemoveAt(0); }

        static void Use(Graph g)
        {
            bool was = Engine.Running;
            if (was) engine.Stop(); else foreach (var n in Nodes()) n.Stop();
            graph = g;
            if (was) engine.Start(graph);
        }

        static string Do(JsonElement a)
        {
            switch (a.Str("do"))
            {
                case "layout": return Layout();
                case "types": return Types();
                case "devices":
                    Audio.Devices = a.GetProperty("list").EnumerateArray().Select(d => new Audio.Device { Id = d.Int("id"), Key = d.Str("key"), Name = d.Str("name"), Sink = d.GetProperty("sink").GetBoolean() }).ToList();
                    return "{}";
                case "run":
                    if (a.GetProperty("on").GetBoolean()) { if (!Engine.Running) engine.Start(graph); } else engine.Stop();
                    Keep(); return Layout();

                // ---- nodes and wires
                case "add":
                {
                    Mark();
                    var n = NodeTypes.Create(a.Str("type")); n.X = Num(a, "x"); n.Y = Num(a, "y");
                    n.Loaded(); graph.Add(n);
                    return Layout(n.Id);
                }
                case "remove": Mark(); foreach (var id in Ids(a)) { var n = Find(id); if (n != null) graph.Remove(n); } return Layout();
                case "copy":
                {
                    Mark();
                    var old = Need(a); var n = NodeTypes.Create(old.Type);
                    for (int i = 0; i < n.Params.Count && i < old.Params.Count; i++) n.Params[i].Load(old.Params[i].Save());
                    if (old.TitleCustom) { n.Title = old.Title; n.TitleCustom = true; }
                    n.Category = old.Category; n.X = old.X + 30; n.Y = old.Y + 90;
                    n.Loaded(); graph.Add(n);
                    return Layout(n.Id);
                }
                case "move":
                    foreach (var m in a.GetProperty("to").EnumerateArray()) { var n = Find(m[0].GetInt32()); if (n != null) { n.X = m[1].GetSingle(); n.Y = m[2].GetSingle(); } }
                    return "{}";
                case "name":
                {
                    var n = Need(a); string t = (a.Str("text") ?? "").Replace("\n", " ").Trim();
                    n.TitleCustom = t.Length > 0; n.Title = t.Length > 0 ? t : NodeTypes.All.First(x => x.Type == n.Type).Name;
                    return Layout();
                }
                case "group": Need(a).Category = Node.CleanCategory(a.Str("text")); return Layout();
                case "fits": return Fits(Need(a, "from"), a.Int("port"), Need(a, "to"));
                case "connect":
                    Mark();
                    if (!graph.Connect(Need(a, "from"), Need(a, "to"), a.Int("into"), a.Int("port")))
                    {
                        undo.RemoveAt(undo.Count - 1);
                        throw new Said(graph.WouldLoop(Need(a, "from"), Need(a, "to"), a.Int("into"), a.Int("port")) ? "That wire would go in a circle." : "These two are already connected.");
                    }
                    return Layout();
                case "disconnect":
                    Mark();
                    lock (graph.Lock)
                    {
                        var l = graph.Links.FirstOrDefault(x => x.From.Id == a.Int("from") && x.To.Id == a.Int("to") && x.Port == a.Int("into") && x.FromPort == a.Int("port"));
                        if (l != null) graph.Disconnect(l);
                    }
                    return Layout();
                case "tidy":
                    Mark();
                    // columns further apart than they are wide enough for fingers; heights as the screens draw them
                    var high = a.GetProperty("heights");
                    Tidy.Arrange(graph, Nodes(), NodeW, n => high.TryGetProperty(n.Id.ToString(), out var v) ? v.GetSingle() : 90, l => 22, l => 22);
                    return Layout();

                // ---- settings
                case "set":
                {
                    var p = Setting(a); var v = a.GetProperty("value");
                    if (p.Kind == ParamKind.Float) p.Value = v.GetSingle();
                    else if (p.Kind == ParamKind.Toggle) p.On = v.GetBoolean();
                    else if (p.Kind == ParamKind.Text) p.Key = v.GetString();
                    else { p.Key = v.GetString(); p.Label = a.Str("label") ?? p.Key; }
                    if (p.OnChanged != null) p.OnChanged();
                    return p.Kind == ParamKind.Float ? Json(w => w.WriteStringValue(p.Display())) : Layout();
                }
                case "options": return Json(w => { w.WriteStartArray(); foreach (var o in Setting(a).Options()) { w.WriteStartArray(); w.WriteStringValue(o.Key); w.WriteStringValue(o.Label); w.WriteEndArray(); } w.WriteEndArray(); });
                case "press":
                    Ui.Asked = null;
                    Setting(a).OnChanged();
                    return Layout();
                case "answer":
                {
                    var q = Ui.Asked; Ui.Asked = null;
                    if (q != null) q.Then(a.Str("text"));
                    return Layout();
                }

                // ---- whole layouts
                case "undo":
                    if (undo.Count == 0) throw new Said("Nothing to undo.");
                    Use(Graph.FromText(undo[undo.Count - 1])); undo.RemoveAt(undo.Count - 1);
                    return Layout();
                case "text": return Json(w => w.WriteStringValue(graph.ToText()));
                case "use":
                {
                    var g = Graph.FromText(a.Str("text"));
                    if (g.Nodes.Count == 0 && !string.IsNullOrWhiteSpace(a.Str("text"))) throw new Said("That isn't an Audio Nodes layout.");
                    Mark(); Use(g); Keep();
                    return Layout();
                }
            }
            throw new Exception("do: " + a.Str("do"));
        }

        static IEnumerable<int> Ids(JsonElement a) { return a.GetProperty("ids").EnumerateArray().Select(x => x.GetInt32()).ToList(); }

        // ---------------------------------------------------------------- answers
        static string Types()
        {
            return Json(w =>
            {
                w.WriteStartArray();
                foreach (var g in NodeTypes.All.Where(t => Phone.Works(t.Type)).GroupBy(t => t.Category))
                {
                    w.WriteStartObject(); w.WriteString("name", g.Key); w.WriteStartArray("types");
                    foreach (var t in g)
                    {
                        var n = NodeTypes.Create(t.Type);
                        w.WriteStartObject(); w.WriteString("type", t.Type); w.WriteString("name", t.Name);
                        w.WriteString("in", n.HasInput ? n.InKind.ToString() : ""); w.WriteString("out", n.HasOutput ? n.OutKind.ToString() : "");
                        w.WriteEndObject();
                    }
                    w.WriteEndArray(); w.WriteEndObject();
                }
                w.WriteEndArray();
            });
        }

        // the inputs of a node, by port number, with a name a person understands
        static List<KeyValuePair<int, string>> Inputs(Node n)
        {
            var l = new List<KeyValuePair<int, string>>();
            Action<int, string> add = (p, s) => l.Add(new KeyValuePair<int, string>(p, s));
            if (n.HasInput) add(0, n.In2 && n.In2Kind == null ? "A" : KindName(n.InKind));
            if (n.In2) add(2, n.In2Kind == null ? "B" : KindName(n.KindIn2));
            if (n.LangIn) add(1, "Language");
            if (n.HasEnable) add(3, "On / off");
            for (int i = 0; i < n.BitIns; i++) add(Node.BitPort + i, "Bit " + i + " (" + (1 << i) + ")");
            for (int i = 0; i < n.Params.Count; i++) if (n.Params[i].Wireable) add(Node.SetPort + i, n.Params[i].Name);
            return l;
        }

        static string KindName(PortKind k) { return k == PortKind.Audio ? "Sound" : k == PortKind.Binary ? "On / off signal" : k == PortKind.Number ? "Number" : k.ToString(); }

        static string Fits(Node from, int fromPort, Node to)
        {
            return Json(w =>
            {
                w.WriteStartArray();
                foreach (var i in Inputs(to)) if (Graph.Fits(from, to, i.Key, fromPort)) { w.WriteStartArray(); w.WriteNumberValue(i.Key); w.WriteStringValue(i.Value); w.WriteEndArray(); }
                w.WriteEndArray();
            });
        }

        static string Layout(int added = 0)
        {
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteBoolean("running", Engine.Running);
                w.WriteBoolean("undo", undo.Count > 0);
                if (added > 0) w.WriteNumber("added", added);
                if (Ui.Asked != null)
                {
                    w.WriteStartObject("asks");
                    w.WriteString("kind", Ui.Asked.Kind); w.WriteString("title", Ui.Asked.Title); w.WriteString("text", Ui.Asked.Text ?? "");
                    w.WriteStartArray("types"); foreach (var t in Ui.Asked.Types ?? new string[0]) w.WriteStringValue(t); w.WriteEndArray();
                    w.WriteEndObject();
                }
                lock (graph.Lock)
                {
                    w.WriteStartArray("nodes");
                    foreach (var n in graph.Nodes) One(w, n);
                    w.WriteEndArray();
                    w.WriteStartArray("wires");
                    foreach (var l in graph.Links)
                    {
                        w.WriteStartObject();
                        w.WriteNumber("from", l.From.Id); w.WriteNumber("port", l.FromPort); w.WriteNumber("to", l.To.Id); w.WriteNumber("into", l.Port);
                        w.WriteString("kind", l.From.KindOut(l.FromPort).ToString());
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            });
        }

        static void One(Utf8JsonWriter w, Node n)
        {
            w.WriteStartObject();
            w.WriteNumber("id", n.Id); w.WriteString("type", n.Type); w.WriteString("title", n.Title); w.WriteString("group", n.Category);
            w.WriteBoolean("named", n.TitleCustom); w.WriteBoolean("control", n.IsControl); w.WriteBoolean("works", Phone.Works(n.Type));
            w.WriteNumber("x", n.X); w.WriteNumber("y", n.Y);
            w.WriteStartArray("ins");
            foreach (var i in Inputs(n).Where(i => i.Key < 3)) Port(w, i.Key, i.Value, i.Key == 0 ? n.InKind : i.Key == 1 ? PortKind.Language : n.KindIn2);
            w.WriteEndArray();
            w.WriteStartArray("outs");
            if (n.HasOutput) Port(w, 0, n.Out2 && n.Out2Kind == n.OutKind ? "A" : KindName(n.OutKind), n.OutKind);
            if (n.Out2) Port(w, 1, n.Out2Kind == n.OutKind ? "B" : KindName(n.Out2Kind), n.Out2Kind);
            for (int i = 0; i < n.BitOuts; i++) Port(w, Node.BitPort + i, (1 << i).ToString(), PortKind.Binary);
            w.WriteEndArray();
            w.WriteStartArray("settings");
            for (int i = 0; i < n.Params.Count; i++)
            {
                var p = n.Params[i];
                w.WriteStartObject();
                w.WriteString("name", p.Name); w.WriteString("kind", p.Kind.ToString()); w.WriteString("shown", p.Display());
                if (p.Kind == ParamKind.Float)
                {
                    w.WriteNumber("value", p.Value); w.WriteNumber("min", p.Min); w.WriteNumber("max", p.Max); w.WriteNumber("usual", p.Default);
                    w.WriteBoolean("log", p.Log); w.WriteNumber("decimals", p.Decimals); w.WriteString("unit", p.Unit);
                }
                else if (p.Kind == ParamKind.Toggle) w.WriteBoolean("value", p.On);
                else { w.WriteString("value", p.Key); w.WriteString("label", p.Label); if (p.Lines) w.WriteBoolean("lines", true); }
                int port = Node.SetPort + i;
                if (graph.Links.Any(l => l.To == n && l.Port == port)) w.WriteBoolean("wired", true);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }

        static void Port(Utf8JsonWriter w, int port, string name, PortKind kind)
        {
            w.WriteStartObject(); w.WriteNumber("port", port); w.WriteString("name", name); w.WriteString("kind", kind.ToString()); w.WriteEndObject();
        }

        // what changes by itself, asked many times a second: [id, loudness 0…1, message, is it a problem, on/off out, settings that are wired]
        static string Live()
        {
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteBoolean("running", Engine.Running);
                long now = System.Diagnostics.Stopwatch.GetTimestamp();
                lock (graph.Lock)
                {
                    w.WriteStartArray("nodes");
                    foreach (var n in graph.Nodes)
                    {
                        float pk = n.Peak; n.Peak = 0;
                        string error = Installer.StatusFor(n) ?? (Engine.Running ? n.Error : null);
                        w.WriteStartArray();
                        w.WriteNumberValue(n.Id);
                        w.WriteNumberValue(pk <= 0.001f || float.IsNaN(pk) ? 0 : Math.Round(Math.Clamp((20 * Math.Log10(pk) + 60) / 60, 0, 1), 3));
                        w.WriteStringValue(error ?? n.Status ?? "");
                        w.WriteBooleanValue(error != null);
                        w.WriteBooleanValue(n.Bin);
                        w.WriteStartArray();
                        // (Playing, Recording and the like switch themselves off; wired settings move)
                        foreach (var p in n.Params) { if (p.Kind == ParamKind.Toggle) w.WriteBooleanValue(p.On); else if (p.Kind == ParamKind.Float) w.WriteNumberValue(p.Value); else w.WriteNullValue(); }
                        w.WriteEndArray();
                        w.WriteEndArray();
                    }
                    w.WriteEndArray();
                    w.WriteStartArray("lit");
                    for (int i = 0; i < graph.Links.Count; i++) if (now - graph.Links[i].Active < System.Diagnostics.Stopwatch.Frequency / 4) w.WriteNumberValue(i);
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            });
        }
    }
}

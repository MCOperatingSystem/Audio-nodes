// The parts of the computer version that the nodes in linux/Core ask for and that are different on a phone:
// folders, questions to the person, programs. The screens answer the questions (see Api.cs).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SkiaSharp;

namespace AppToMic
{
    static class AppPaths
    {
        public static string Root = "";     // the app's own folder, set before anything else
        public static string Config { get { return Path.Combine(Root, "config"); } }
        public static string Data { get { return Path.Combine(Root, "engine"); } }
        public static string Program { get { return Root; } }
        public static string Documents { get { return Path.Combine(Root, "home", "Documents"); } }
        public static void Open(string path) { }
    }

    static class Installer
    {
        public static string FfmpegExe { get { return "ffmpeg"; } }
        public static string StatusFor(Node n) { return Phone.Works(n.Type) ? null : "This one only works on a computer"; }
        public static void EnsureFor(IEnumerable<Node> nodes) { }
        public static void Ensure(string need) { }
        public static void RenameCamera(string name, Action then) { }
    }

    static class AppMute
    {
        public const float Boost = 1;
        public static void Hold(string exe) { }
        public static void Release(string exe) { }
    }

    class AppOutputNode : Node { public AppOutputNode() { HasOutput = false; } }
    class ScreenNode : Node { public ScreenNode() { HasInput = false; OutKind = PortKind.Video; } }

    // the Preview node's picture; the screens fetch it as a JPEG
    class PreviewWindow
    {
        public string Title;
        public bool IsClosed { get { return true; } }
        public PreviewWindow(string title) { Title = title; }
        public void Show() { }
        public void Activate() { }
        public void ShowFrame(VideoFrame f) { }
    }

    static class Phone
    {
        // these need another app's sound or a virtual device (Android has neither), or the computer version's speech engine
        static readonly HashSet<string> computerOnly = new HashSet<string> { "app", "midi", "appout", "stt", "tts", "translate", "langdetect", "youtube", "screen", "windowout", "vcam" };
        public static bool Works(string type) { return !computerOnly.Contains(type); }

        public static byte[] Jpeg(VideoFrame f, int widest)
        {
            var info = new SKImageInfo(f.W, f.H, SKColorType.Bgra8888, SKAlphaType.Premul);
            var pin = GCHandle.Alloc(f.Px, GCHandleType.Pinned);
            try
            {
                using (var pic = SKImage.FromPixels(info, pin.AddrOfPinnedObject(), f.W * 4))
                {
                    double k = Math.Min(1, widest / (double)Math.Max(f.W, f.H));
                    if (k == 1) using (var d = pic.Encode(SKEncodedImageFormat.Jpeg, 80)) return d.ToArray();
                    using (var small = new SKBitmap(new SKImageInfo(Math.Max(1, (int)(f.W * k)), Math.Max(1, (int)(f.H * k)), SKColorType.Bgra8888, SKAlphaType.Premul)))
                    {
                        pic.ScalePixels(small.PeekPixels(), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
                        using (var d = small.Encode(SKEncodedImageFormat.Jpeg, 75)) return d.ToArray();
                    }
                }
            }
            finally { pin.Free(); }
        }
    }

    // One thread does everything the person does, like the window's thread on a computer.
    static class Ui
    {
        public static readonly object Main = null;
        static readonly BlockingCollection<Action> work = new BlockingCollection<Action>();
        static Thread thread;

        public static void Start(Action everyTwoSeconds)
        {
            thread = new Thread(() =>
            {
                long next = Fx.Ms() + 2000;
                while (true)
                {
                    Action a;
                    if (work.TryTake(out a, (int)Math.Max(1, next - Fx.Ms()))) try { a(); } catch (Exception e) { Console.Error.WriteLine(e); }
                    if (Fx.Ms() < next) continue;
                    next = Fx.Ms() + 2000;
                    try { everyTwoSeconds(); } catch (Exception e) { Console.Error.WriteLine(e); }
                }
            }) { IsBackground = true, Name = "ui" };
            thread.Start();
        }

        public static void Post(Action a) { work.Add(a); }

        public static T Do<T>(Func<T> f)
        {
            if (Thread.CurrentThread == thread) return f();
            var t = new TaskCompletionSource<T>();
            Post(() => { try { t.SetResult(f()); } catch (Exception e) { t.SetException(e); } });
            return t.Task.GetAwaiter().GetResult();
        }

        // ---- questions: the screens see them in the answer to the button that asked, and reply to "answer"
        public class Question { public string Kind, Title, Text; public string[] Types; public Action<string> Then; }
        public static Question Asked;

        public static Task<string> Prompt(object owner, string title, string text, string okText, bool multiline, bool enterIsOk)
        {
            var t = new TaskCompletionSource<string>();
            Asked = new Question { Kind = "text", Title = title, Text = text, Then = s => t.TrySetResult(s) };
            return t.Task;
        }

        public static void PickFile(string title, string typeName, string[] patterns, Action<string> picked)
        {
            Asked = new Question { Kind = "file", Title = title, Types = typeName == "Pictures" ? new[] { "image/*" } : typeName == "Videos" ? new[] { "video/*" } : new[] { "audio/*", "video/*" }, Then = s => { if (s != null) picked(s); } };
        }
    }
}

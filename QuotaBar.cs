using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Automation;
using System.Windows.Forms;

namespace CodexQuotaBar
{
    static class Json
    {
        public static string Encode(object value) { return new JavaScriptSerializer().Serialize(value); }
        public static Dictionary<string, object> Decode(string value) { return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(value); }
        public static Dictionary<string, object> Obj(object value) { return value as Dictionary<string, object>; }
        public static object Get(Dictionary<string, object> obj, string key) { object v; return obj != null && obj.TryGetValue(key, out v) ? v : null; }
        public static double? Number(object value) { double d; return value != null && Double.TryParse(Convert.ToString(value), out d) && !Double.IsNaN(d) && !Double.IsInfinity(d) ? (double?)d : null; }
    }

    sealed class QuotaWindow
    {
        public double? Remaining;
        public double? Minutes;
        public double? Reset;
        public static QuotaWindow Parse(object value)
        {
            var obj = Json.Obj(value);
            if (obj == null) return null;
            var used = Json.Number(Json.Get(obj, "usedPercent"));
            return new QuotaWindow { Remaining = used.HasValue ? Math.Max(0, Math.Min(100, 100 - used.Value)) : (double?)null,
                Minutes = Json.Number(Json.Get(obj, "windowDurationMins")), Reset = Json.Number(Json.Get(obj, "resetsAt")) };
        }
        public string Label
        {
            get {
                if (!Minutes.HasValue) return "额度";
                if (Minutes.Value == 10080) return "周额度";
                if (Minutes.Value % 1440 == 0) return (Minutes.Value / 1440).ToString("0.#") + "天额度";
                if (Minutes.Value % 60 == 0) return (Minutes.Value / 60).ToString("0.#") + "小时";
                return Minutes.Value.ToString("0.#") + "分钟";
            }
        }
        public string Text { get { return Label + "剩余 " + (Remaining.HasValue ? Remaining.Value.ToString("0.#") + "%" : "未知"); } }
        DateTime? ResetBeijingTime
        {
            get {
                if (!Reset.HasValue || Reset.Value <= 0) return null;
                try {
                    var utc = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(Reset.Value);
                    return TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("China Standard Time"));
                } catch { return null; }
            }
        }
        public string ResetText { get { var t = ResetBeijingTime; return t.HasValue ? t.Value.ToString("MM/dd HH:mm") : null; } }
        public string ResetTimeText { get { var t = ResetBeijingTime; return t.HasValue ? t.Value.ToString("HH:mm") : null; } }
        public double? ElapsedRatio(DateTime utcNow)
        {
            if (!Reset.HasValue || Reset.Value <= 0 || !Minutes.HasValue || Minutes.Value <= 0) return null;
            try {
                double totalSec = Minutes.Value * 60.0;
                double leftSec = (new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(Reset.Value) - utcNow).TotalSeconds;
                return Math.Max(0.0, Math.Min(1.0, 1.0 - leftSec / totalSec));
            } catch { return null; }
        }
        public string Countdown(DateTime utcNow)
        {
            if (!Reset.HasValue || Reset.Value <= 0) return null;
            try {
                var left = new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(Reset.Value) - utcNow;
                if (left <= TimeSpan.Zero) return "等待额度重置";
                if (left.TotalDays >= 1) return ((int)left.TotalDays) + "天" + left.Hours + "小时后重置";
                if (left.TotalHours >= 1) return ((int)left.TotalHours) + "小时" + left.Minutes + "分钟后重置";
                return Math.Max(1, (int)Math.Ceiling(left.TotalMinutes)) + "分钟后重置";
            } catch { return null; }
        }
    }

    sealed class QuotaSnapshot
    {
        public Dictionary<string, Dictionary<string, object>> Buckets = new Dictionary<string, Dictionary<string, object>>();
        public DateTime Updated;
        public static QuotaSnapshot Parse(Dictionary<string, object> result)
        {
            var s = new QuotaSnapshot { Updated = DateTime.Now };
            var map = Json.Obj(Json.Get(result, "rateLimitsByLimitId"));
            if (map != null) foreach (var pair in map) { var bucket = Json.Obj(pair.Value); if (bucket != null) s.Buckets[pair.Key] = bucket; }
            if (s.Buckets.Count == 0) {
                var single = Json.Obj(Json.Get(result, "rateLimits"));
                if (single != null) s.Buckets[Convert.ToString(Json.Get(single, "limitId")) ?? "codex"] = single;
            }
            return s;
        }
        public string Choose(string preferred)
        {
            if (!String.IsNullOrEmpty(preferred) && Buckets.ContainsKey(preferred)) return preferred;
            if (Buckets.ContainsKey("codex")) return "codex";
            return Buckets.Keys.FirstOrDefault();
        }
        public List<QuotaWindow> Windows(string id)
        {
            var list = new List<QuotaWindow>();
            if (id == null || !Buckets.ContainsKey(id)) return list;
            foreach (var key in new[] { "primary", "secondary" }) {
                var w = QuotaWindow.Parse(Json.Get(Buckets[id], key)); if (w != null) list.Add(w);
            }
            return list;
        }
        public string Line(string id)
        {
            var windows = Windows(id);
            if (windows.Count == 0) return "此账户暂未返回额度数据";
            var text = String.Join("   ·   ", windows.Select(w => w.Text));
            var resetWindow = BarDesign.PickResetWindow(windows);
            if (resetWindow != null) text += "   ·   " + resetWindow.ResetText + " 重置";
            return text;
        }
    }

    sealed class AppServer : IDisposable
    {
        Process process;
        readonly object gate = new object();
        readonly Dictionary<int, TaskCompletionSource<Dictionary<string, object>>> pending = new Dictionary<int, TaskCompletionSource<Dictionary<string, object>>>();
        int sequence;
        bool disposed;
        public async Task Connect(string executable)
        {
            var info = new ProcessStartInfo(executable, "app-server --stdio") { UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Program.Root };
            process = new Process { StartInfo = info, EnableRaisingEvents = true };
            process.Exited += delegate { FailPending(); };
            if (!process.Start()) throw new IOException("无法启动 Codex 额度接口");
            process.StandardInput.AutoFlush = true;
            Task.Run(async delegate {
                try { string line; while ((line = await process.StandardOutput.ReadLineAsync()) != null) {
                    Dictionary<string, object> msg; try { msg = Json.Decode(line); } catch { continue; }
                    var id = Json.Number(Json.Get(msg, "id")); if (!id.HasValue) continue;
                    TaskCompletionSource<Dictionary<string, object>> waiter = null;
                    lock (gate) { if (pending.TryGetValue((int)id.Value, out waiter)) pending.Remove((int)id.Value); }
                    if (waiter == null) continue;
                    if (Json.Get(msg, "error") != null) waiter.TrySetException(new IOException("Codex 额度接口请求失败"));
                    else waiter.TrySetResult(Json.Obj(Json.Get(msg, "result")) ?? new Dictionary<string, object>());
                }} catch { } finally { FailPending(); }
            });
            // Drain diagnostics without saving potentially sensitive server messages.
            Task.Run(async delegate { try { while (await process.StandardError.ReadLineAsync() != null) { } } catch { } });
            await Request("initialize", new { clientInfo = new { name = "codex_quota_bar", title = "Codex Quota Bar", version = "1.0.0" } });
            lock (gate) process.StandardInput.WriteLine(Json.Encode(new { method = "initialized", @params = new { } }));
        }
        async Task<Dictionary<string, object>> Request(string method, object parameters)
        {
            var waiter = new TaskCompletionSource<Dictionary<string, object>>(); int id;
            lock (gate) {
                if (disposed || process == null || process.HasExited) throw new IOException("额度连接已断开");
                id = ++sequence; pending[id] = waiter;
                try { process.StandardInput.WriteLine(Json.Encode(new { id = id, method = method, @params = parameters })); }
                catch { pending.Remove(id); throw; }
            }
            if (await Task.WhenAny(waiter.Task, Task.Delay(20000)) != waiter.Task) {
                lock (gate) pending.Remove(id);
                throw new TimeoutException("额度请求超时");
            }
            return await waiter.Task;
        }
        public async Task<QuotaSnapshot> Read() { return QuotaSnapshot.Parse(await Request("account/rateLimits/read", null)); }
        void FailPending()
        {
            lock (gate) { foreach (var p in pending.Values) p.TrySetException(new IOException("额度连接已断开")); pending.Clear(); }
        }
        public void Dispose()
        {
            disposed = true; FailPending();
            if (process == null) return;
            try { process.StandardInput.Close(); if (!process.WaitForExit(700)) process.Kill(); } catch { }
            process.Dispose();
        }
    }

    sealed class ComposerAnchor
    {
        public Rectangle Editor;
        public Rectangle Slot;
        public Rectangle Owner;
        public int Dpi;
        public string Mode;
        public List<object> Controls = new List<object>();
        public bool Valid { get { return !Editor.IsEmpty && Slot.Width > 0 && Slot.Height > 0; } }
        public Rectangle EditorAt(Rectangle owner) { return new Rectangle(owner.Left+Editor.Left-Owner.Left,owner.Top+Editor.Top-Owner.Top,Editor.Width,Editor.Height); }
        public Rectangle SlotAt(Rectangle owner) { return new Rectangle(owner.Left+Slot.Left-Owner.Left,owner.Top+Slot.Top-Owner.Top,Slot.Width,Slot.Height); }
        public bool Matches(Rectangle owner, int dpi) { return Owner.Size==owner.Size && Dpi==dpi; }
    }

    sealed class AnchorReader : IDisposable
    {
        Process worker;
        public string LastResult="not-started";
        public async Task<ComposerAnchor> Read(IntPtr window)
        {
            try {
                if(worker==null || worker.HasExited) {
                    worker=Process.Start(new ProcessStartInfo(Path.Combine(Program.Root,"CodexQuotaBar.exe"),"--anchor-worker "+Process.GetCurrentProcess().Id) {
                        UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
                        StandardOutputEncoding=Encoding.UTF8,WorkingDirectory=Program.Root });
                    worker.StandardInput.AutoFlush=true;
                }
                worker.StandardInput.WriteLine(window.ToInt64());
                var read=worker.StandardOutput.ReadLineAsync();
                if(await Task.WhenAny(read,Task.Delay(5000))!=read) { LastResult="timeout"; Dispose(); return null; }
                var line=await read; if(line==null) { LastResult="worker-exited"; Dispose(); return null; }
                var result=new JavaScriptSerializer().Deserialize<ComposerAnchor>(line);
                LastResult=result.Valid ? "located" : "no-editor-or-toolbar"; return result;
            } catch(Exception e) { LastResult=e.GetType().Name; Dispose(); return null; }
        }
        public void Dispose()
        {
            var previous=worker; worker=null;
            if(previous==null) return;
            try { if(!previous.HasExited) previous.Kill(); } catch { }
            Task.Run(delegate { previous.Dispose(); });
        }
    }

    static class QuotaPlacement
    {
        public static Rectangle Fit(Rectangle slot, Size size, double scale, double offsetX, double offsetY)
        {
            if(size.Width>slot.Width || size.Height>slot.Height || size.Width<=0 || size.Height<=0) return Rectangle.Empty;
            int x = slot.Left + (int)Math.Round(offsetX*scale);
            int y = slot.Top + (slot.Height-size.Height)/2 + (int)Math.Round(offsetY*scale);
            return new Rectangle(Math.Max(slot.Left,Math.Min(x,slot.Right-size.Width)),Math.Max(slot.Top,Math.Min(y,slot.Bottom-size.Height)),size.Width,size.Height);
        }
        public static Rectangle PlaceCustom(Rectangle owner, Rectangle slot, Size size, double scale, double offsetX, double offsetY)
        {
            if (owner.IsEmpty || size.Width <= 0 || size.Height <= 0) return Rectangle.Empty;
            int x = slot.Left + (int)Math.Round(offsetX * scale);
            int y = slot.Top + (slot.Height - size.Height) / 2 + (int)Math.Round(offsetY * scale);
            int maxX = Math.Max(owner.Left, owner.Right - size.Width);
            int maxY = Math.Max(owner.Top, owner.Bottom - size.Height);
            return new Rectangle(Math.Max(owner.Left, Math.Min(x, maxX)), Math.Max(owner.Top, Math.Min(y, maxY)), size.Width, size.Height);
        }
    }

    static class Native
    {
        public delegate bool EnumCallback(IntPtr window, IntPtr parameter);
        [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; public Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumCallback callback, IntPtr parameter);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr handle);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr handle);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr handle, out Rect rect);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr handle, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr handle);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr handle, StringBuilder text, int max);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLong64(IntPtr w, int n, IntPtr value);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong32(IntPtr w, int n, int value);
        public static void Owner(IntPtr window, IntPtr owner) { if (IntPtr.Size == 8) SetWindowLong64(window, -8, owner); else SetWindowLong32(window, -8, owner.ToInt32()); }
        public static int Dpi(IntPtr window) { try { return (int)GetDpiForWindow(window); } catch { return 96; } }
        public static Color? SurfaceColor(IntPtr window, Rectangle bar, Rectangle owner)
        {
            // Sample a few neighboring background pixels only, without capturing or storing a screenshot.
            var pixels = new List<Color>();
            var dc = GetDC(IntPtr.Zero); if (dc == IntPtr.Zero) return null;
            try {
                var anchors = new[] { new Point(bar.Left - 8, bar.Top + bar.Height / 2),
                    new Point(bar.Right + 8, bar.Top + bar.Height / 2), new Point(bar.Left + bar.Width / 2, bar.Bottom + 4) };
                foreach (var anchor in anchors) foreach (int dx in new[] { -2, 2 }) foreach (int dy in new[] { 0 }) {
                    var point = new Point(anchor.X + dx, anchor.Y + dy);
                    if (!owner.Contains(point) || GetAncestor(WindowFromPoint(point), 2) != window) continue;
                    var rgb = GetPixel(dc, point.X, point.Y); if (rgb == 0xFFFFFFFF) continue;
                    pixels.Add(Color.FromArgb((int)(rgb & 255), (int)((rgb >> 8) & 255), (int)((rgb >> 16) & 255)));
                }
            } finally { ReleaseDC(IntPtr.Zero, dc); }
            if (pixels.Count < 4) return null;
            return pixels.OrderByDescending(c => pixels.Count(p => Math.Abs(c.R-p.R) + Math.Abs(c.G-p.G) + Math.Abs(c.B-p.B) < 12)).First();
        }
        public static bool IsCodex(IntPtr window)
        {
            if (window == IntPtr.Zero || !IsWindowVisible(window)) return false;
            var name = new StringBuilder(128); GetClassName(window, name, name.Capacity);
            if (!name.ToString().StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) return false;
            uint pid; GetWindowThreadProcessId(window, out pid);
            try { using (var p = Process.GetProcessById((int)pid)) {
                if (String.Equals(p.ProcessName, "Codex", StringComparison.OrdinalIgnoreCase)) return true;
                // Current Store builds retain the Codex package name but run ChatGPT.exe.
                if (String.Equals(p.ProcessName, "ChatGPT", StringComparison.OrdinalIgnoreCase)) {
                    var path = p.MainModule.FileName;
                    return path.IndexOf("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) >= 0;
                }
                return false;
            }} catch { return false; }
        }
        public static List<IntPtr> Windows()
        {
            var windows = new List<IntPtr>(); EnumWindows(delegate(IntPtr w, IntPtr x) { if (IsCodex(w)) windows.Add(w); return true; }, IntPtr.Zero); return windows;
        }
        public static Rectangle Composer(IntPtr window)
        {
            return ReadComposer(window).Editor;
        }
        public static ComposerAnchor ReadComposer(IntPtr window)
        {
            // Read control geometry and toolbar button labels, never editable values or chat text.
            var result = new ComposerAnchor();
            try {
                Rect bounds; if (!GetWindowRect(window, out bounds)) return result;
                var r = bounds.ToRectangle();
                result.Owner = r; result.Dpi = Dpi(window);
                var root = AutomationElement.FromHandle(window);
                var cache = new CacheRequest();
                cache.Add(AutomationElement.BoundingRectangleProperty); cache.Add(AutomationElement.IsOffscreenProperty);
                using(cache.Activate()) {
                var edits = root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
                Rectangle best = Rectangle.Empty;
                AutomationElement bestElement=null;
                foreach (AutomationElement edit in edits) {
                    if (edit.Cached.IsOffscreen) continue;
                    var b = edit.Cached.BoundingRectangle;
                    if (b.IsEmpty) continue;
                    var candidate = Rectangle.FromLTRB((int)b.Left, (int)b.Top, (int)b.Right, (int)b.Bottom);
                    if (candidate.Width < 180 || candidate.Height < 22 || candidate.Height > r.Height * 0.4 || candidate.Top < r.Top + r.Height * 0.5 || candidate.Bottom > r.Bottom - 12) continue;
                    if (candidate.Top > best.Top) { best = candidate; bestElement=edit; }
                }
                result.Editor = best;
                if (best.IsEmpty) return result;
                // Prefer the composer's containing group instead of querying every chat action button.
                var scope=root; var ancestor=bestElement;
                for(int depth=0;depth<6;depth++) {
                    ancestor=TreeWalker.ControlViewWalker.GetParent(ancestor);
                    if(ancestor==null) break;
                    var b=ancestor.Current.BoundingRectangle;
                    if(b.Height>r.Height*.5) break;
                    if(b.Left<=best.Left && b.Right>=best.Right && b.Bottom>=best.Bottom+20*result.Dpi/96.0) { scope=ancestor; break; }
                }
                var buttons = scope.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                var candidates = new List<Tuple<string,Rectangle>>();
                foreach(AutomationElement button in buttons) {
                    try {
                        if (button.Cached.IsOffscreen) continue;
                        var b = button.Cached.BoundingRectangle;
                        if (b.IsEmpty) continue;
                        var rect = Rectangle.FromLTRB((int)b.Left,(int)b.Top,(int)b.Right,(int)b.Bottom);
                        if (rect.Width<=0 || rect.Height<=0 || rect.Left < best.Left-30 || rect.Right>best.Right+30 || rect.Top<best.Bottom-8 || rect.Bottom>r.Bottom || rect.Height>100) continue;
                        string name = button.Current.Name ?? "";
                        candidates.Add(Tuple.Create(name,rect));
                        result.Controls.Add(new { name = name, left = rect.Left, top = rect.Top, right = rect.Right, bottom = rect.Bottom });
                    } catch { }
                }
                var permissions = candidates.FirstOrDefault(p => p.Item1.Contains("帮我批准") || p.Item1.Contains("权限") || p.Item1.IndexOf("approval",StringComparison.OrdinalIgnoreCase)>=0 || p.Item1.IndexOf("permission",StringComparison.OrdinalIgnoreCase)>=0);
                if(permissions != null) {
                    var p = permissions.Item2;
                    var right = candidates.Where(c => c.Item2.Left>p.Right+5 && Math.Abs((c.Item2.Top+c.Item2.Bottom)-(p.Top+p.Bottom))<Math.Max(c.Item2.Height,p.Height)).OrderBy(c=>c.Item2.Left).FirstOrDefault();
                    int gap = (int)(8*result.Dpi/96.0);
                    result.Slot = Rectangle.FromLTRB(p.Right+gap,p.Top,right == null ? best.Right-gap : right.Item2.Left-gap,p.Bottom);
                    result.Mode = "permission-toolbar";
                }
                else if(candidates.Count>1) {
                    // Alternate language/label: use the largest actual gap in the bottom button row.
                    var bottom = candidates.OrderByDescending(c=>c.Item2.Bottom).First().Item2;
                    var row = candidates.Where(c=>Math.Abs((c.Item2.Top+c.Item2.Bottom)-(bottom.Top+bottom.Bottom))<bottom.Height).OrderBy(c=>c.Item2.Left).ToList();
                    int gap = (int)(8*result.Dpi/96.0);
                    for(int i=1;i<row.Count;i++) {
                        var left=row[i-1].Item2; var right=row[i].Item2;
                        int width=right.Left-left.Right-2*gap;
                        if(width>result.Slot.Width) result.Slot=Rectangle.FromLTRB(left.Right+gap,Math.Max(left.Top,right.Top),right.Left-gap,Math.Min(left.Bottom,right.Bottom));
                    }
                    result.Mode="toolbar-gap";
                }
                return result;
                }
            } catch { return result; }
        }
    }

    sealed class Settings
    {
        public bool CustomPosition;
        public string Bucket = "codex";
        public string Theme = "auto";
        public string Skin = "petstage";
        public string PetMascot = "clawd";
        public int PositionVersion = 2;
        public double AnchorOffsetX;
        public double AnchorOffsetY;
        public bool StageCustomPosition;
        public double StageOffsetX;
        public double StageOffsetY;
        public bool NotifyAlerts = true;
        public static Settings Load()
        {
            try {
                var obj = Json.Decode(File.ReadAllText(Path.Combine(Program.Root, "settings.json"), Encoding.UTF8));
                var mascot = Convert.ToString(Json.Get(obj, "PetMascot"));
                var alertsObj = Json.Get(obj, "NotifyAlerts");
                return new Settings { CustomPosition = Json.Number(Json.Get(obj,"PositionVersion")) == 2 && Object.Equals(Json.Get(obj, "CustomPosition"), true), Bucket = Convert.ToString(Json.Get(obj, "Bucket")) ?? "codex",
                    AnchorOffsetX = Json.Number(Json.Get(obj,"AnchorOffsetX")) ?? 0, AnchorOffsetY = Json.Number(Json.Get(obj,"AnchorOffsetY")) ?? 0,
                    StageCustomPosition = Object.Equals(Json.Get(obj, "StageCustomPosition"), true),
                    StageOffsetX = Json.Number(Json.Get(obj, "StageOffsetX")) ?? 0, StageOffsetY = Json.Number(Json.Get(obj, "StageOffsetY")) ?? 0,
                    NotifyAlerts = alertsObj == null ? true : Object.Equals(alertsObj, true),
                    PetMascot = (mascot == "cat" || mascot == "whale") ? mascot : "clawd",
                    Theme = String.IsNullOrEmpty(Convert.ToString(Json.Get(obj, "Theme"))) ? "auto" : Convert.ToString(Json.Get(obj, "Theme")),
                    Skin = String.IsNullOrEmpty(Convert.ToString(Json.Get(obj, "Skin"))) ? "petstage" : Convert.ToString(Json.Get(obj, "Skin")) };
            } catch { return new Settings(); }
        }
        public void Save() { try { File.WriteAllText(Path.Combine(Program.Root, "settings.json"), Json.Encode(this), Encoding.UTF8); } catch { } }
    }

    static class PixelMascots
    {
        public sealed class Frame
        {
            public int Ox;
            public int Oy;
            public string[] Rows;
        }

        static readonly Dictionary<char, Color> SharedPalette = new Dictionary<char, Color> {
            { 'k', ColorTranslator.FromHtml("#9c958c") },
            { 'w', ColorTranslator.FromHtml("#fbf8f1") },
            { 'g', ColorTranslator.FromHtml("#a8a194") },
            { 'B', ColorTranslator.FromHtml("#5b8fb9") },
            { 'b', ColorTranslator.FromHtml("#cfe3ee") },
            { 'r', ColorTranslator.FromHtml("#cc4f45") },
            { 'y', ColorTranslator.FromHtml("#e8b64a") },
            { 'h', Color.FromArgb(178, 184, 194) },
            { 'D', ColorTranslator.FromHtml("#6f8ca6") },
            { 'Z', ColorTranslator.FromHtml("#232120") },
            { 'E', ColorTranslator.FromHtml("#d6e8ff") }
        };

        public static readonly Dictionary<char, Color> ClawdPalette = BuildPalette("#d97757", "#bf684c", "#141413", null, null);
        public static readonly Dictionary<char, Color> CatPalette = BuildPalette("#947fd6", "#735eb5", "#141413", null, null);
        public static readonly Dictionary<char, Color> WhalePalette = BuildPalette("#4e6fff", "#3450cf", "#141413", "#e5f0ff", "#a8cbff");

        static Dictionary<char, Color> BuildPalette(string primary, string shade, string eye, string belly, string bellyEdge)
        {
            var p = new Dictionary<char, Color>(SharedPalette);
            p['#'] = ColorTranslator.FromHtml(primary);
            p['s'] = ColorTranslator.FromHtml(shade);
            p['o'] = ColorTranslator.FromHtml(eye);
            if (belly != null) p['U'] = ColorTranslator.FromHtml(belly);
            if (bellyEdge != null) p['T'] = ColorTranslator.FromHtml(bellyEdge);
            return p;
        }

        static Frame F(int ox, int oy, params string[] rows)
        {
            return new Frame { Ox = ox, Oy = oy, Rows = rows };
        }

        static string Rep(char ch, int n) { return new string(ch, n); }

        // Exact 16x10 pixel grammar from RMvdesi/obsidian-prism (dual-mascot-rig.js)
        static readonly Frame ShadowW12 = F(2, 10, "hhhhhhhhhhhh");
        static readonly Frame ClawdBodyStand = F(2, 0, "############", "############", "############", "############", "############", "############", "############", "############");
        static readonly Frame ClawdBodySquash = F(1, 2, ".ssssssssssss.", "##############", "##############", "##############", "##############", "##############", "##############");
        static readonly Frame ClawdBodyFlat = F(2, 7, "ssssssssssss", "############", "############");

        static readonly Frame EyesOpen = F(4, 2, "o......o", "o......o");
        static readonly Frame EyesWide = F(3, 2, "oo......oo", "oo......oo");
        static readonly Frame EyesHappy = F(3, 2, ".o......o.", "o.o....o.o");
        static readonly Frame EyesBlink = F(3, 3, "ss......ss");
        static readonly Frame EyesFlat = F(4, 8, "oo....oo");
        static readonly Frame MouthSmall = F(6, 5, ".ss.");

        static readonly Frame LegsStand = F(2, 8, ".#.#....#.#.", ".#.#....#.#.");
        static readonly Frame LegsCrouch = F(2, 9, ".#.#....#.#.");
        static readonly Frame LegsWalkA = F(2, 8, ".#.s....#.s.", ".#......#...");
        static readonly Frame LegsWalkB = F(2, 8, ".s.#....s.#.", "...#......#.");

        static readonly Frame ClawLStub = F(0, 5, "##", "##");
        static readonly Frame ClawLFlat = F(0, 8, "ss");
        static readonly Frame ClawRStub = F(14, 5, "##", "##");
        static readonly Frame ClawRUp = F(14, -2, "##", "##", ".#");
        static readonly Frame ClawRFlat = F(14, 8, "ss");

        static readonly Frame CatEarsStand = F(2, -1, "#..........#", "##........##");
        static readonly Frame CatEarsLoaf = F(2, 1, "#..........#", "##........##");
        static readonly Frame CatBodyStand = F(2, 1, "############", "############", "############", "############", "############", "############", "############");
        static readonly Frame CatBodyLoaf = F(1, 4, ".ssssssssssss.", "##############", "##############", "##############", "##############", "##############");
        static readonly Frame CatEyesOpen = F(4, 3, "o......o", "o......o");
        static readonly Frame CatEyesBlink = F(3, 4, "ss......ss");
        static readonly Frame CatEyesLoafShut = F(3, 6, "oo......oo");
        static readonly Frame CatTailUp = F(14, 3, ".s", ".#", ".#", "##");
        static readonly Frame CatTailSway = F(14, 3, ".#", ".#", "s#", "#.");
        static readonly Frame CatTailLoaf = F(14, 6, ".#", ".#", "s#");

        static readonly Frame WhaleBodyStand = F(2, 1, ".##########.", "############", "############", "############", "############", "##UUUUUUUU##", "#UUUUUUUUUU#", ".#UUUUUUUU#.", "..TTTTTTTT..");
        static readonly Frame WhaleBodyLoaf = F(2, 4, ".ssssssssss.", "############", "############", "##UUUUUUUU##", "#UUUUUUUUUU#", ".TTTTTTTTTT.");
        static readonly Frame WhalePawsNone = F(0, 6, ".s", "ss");
        static readonly Frame WhalePawsFlap = F(0, 5, "ss", ".s");
        static readonly Frame WhaleTailUp = F(13, 1, "..#..#", "..####", "...##.", "...#..", ".###..", "##s...");
        static readonly Frame WhaleTailSway = F(13, 2, "...#..#", "..####.", "..##...", ".###...", "##s....");
        static readonly Frame WhaleTailLoaf = F(13, 5, "..#.#.", ".###..", "##s...");
        static readonly Frame WhaleEyesLoafShut = F(3, 5, "oo......oo");

        static readonly Frame PropHeart = F(5, -7, ".r.r.", "rrrrr", ".rrr.", "..r..");
        static readonly Frame PropSweat = F(13, -4, ".B.", "BbB", "BbB", ".B.");
        static readonly Frame PropShades = F(3, 2, "ZZZZ..ZZZZ", "ZEZZ..ZEZZ");
        static readonly Frame PropBowlEmpty = F(12, 8, "DgggD", ".DDD.");
        static readonly Frame PropDozeZ0 = F(12, -3, "kkk", ".k.", "kkk");
        static readonly Frame PropDozeZ1 = F(13, -7, "kkkk", "..k.", ".k..", "kkkk");

        public static int HungerTier(double? remaining)
        {
            if (!remaining.HasValue) return 1;
            if (remaining.Value >= 70) return 0; // 饱腹
            if (remaining.Value >= 30) return 1; // 正常
            if (remaining.Value >= 10) return 2; // 好饿预警
            return 3; // 饿晕冷却
        }

        static readonly Dictionary<Color, SolidBrush> BrushCache = new Dictionary<Color, SolidBrush>();
        static SolidBrush CachedBrush(Color col)
        {
            SolidBrush b;
            if (!BrushCache.TryGetValue(col, out b)) { b = new SolidBrush(col); BrushCache[col] = b; }
            return b;
        }

        public static void DrawFrame(Graphics g, float ox, float oy, float px, Dictionary<char, Color> pal, Frame frame, bool flipX = false, GraphicsPath regionPath = null)
        {
            if ((g == null && regionPath == null) || frame == null || frame.Rows == null) return;
            for (int r = 0; r < frame.Rows.Length; r++) {
                string row = frame.Rows[r];
                for (int c = 0; c < row.Length; c++) {
                    char ch = row[c];
                    if (ch == '.') continue;
                    Color col;
                    if (!pal.TryGetValue(ch, out col)) continue;
                    int gx = frame.Ox + c;
                    if (flipX) gx = 15 - gx;
                    float rx = ox + gx * px, ry = oy + (frame.Oy + r) * px;
                    if (regionPath != null) regionPath.AddRectangle(new RectangleF(rx, ry, px, px));
                    if (g != null) g.FillRectangle(CachedBrush(col), rx, ry, px, px);
                }
            }
        }

        public static void DrawClawd(Graphics g, float ox, float oy, float px, int tier, int anim, bool holdingSign, bool walking = false, bool flipX = false, GraphicsPath regionPath = null)
        {
            var pal = ClawdPalette;
            DrawFrame(g, ox, oy, px, pal, ShadowW12, flipX, regionPath);
            if (tier == 3) {
                DrawFrame(g, ox, oy, px, pal, ClawdBodyFlat, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, EyesFlat, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, ClawLFlat, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, ClawRFlat, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, (anim % 2 == 0) ? PropDozeZ0 : PropDozeZ1, false, regionPath);
                return;
            }
            float bobY = (walking && anim % 2 == 1) ? -px * 0.6f : ((tier == 0 && !walking && anim % 4 == 1) ? -px : 0f);
            float y = oy + bobY;
            if (tier == 2 && !holdingSign) {
                DrawFrame(g, ox, y, px, pal, walking ? (anim % 2 == 0 ? LegsWalkA : LegsWalkB) : LegsCrouch, flipX, regionPath);
                DrawFrame(g, ox, y, px, pal, ClawdBodySquash, flipX, regionPath);
                DrawFrame(g, ox, y, px, pal, EyesWide, flipX, regionPath);
                DrawFrame(g, ox, y, px, pal, MouthSmall, flipX, regionPath);
                DrawFrame(g, ox, y + (anim % 2 == 1 ? px : 0f), px, pal, PropSweat, flipX, regionPath);
            } else {
                DrawFrame(g, ox, y, px, pal, walking ? (anim % 2 == 0 ? LegsWalkA : LegsWalkB) : LegsStand, flipX, regionPath);
                DrawFrame(g, ox, y, px, pal, ClawdBodyStand, flipX, regionPath);
                if (tier == 0) {
                    DrawFrame(g, ox, y, px, pal, (anim % 8 == 7) ? EyesBlink : EyesHappy, flipX, regionPath);
                    if (!holdingSign && anim % 6 < 2) DrawFrame(g, ox, y, px, pal, PropHeart, false, regionPath);
                } else if (tier == 2) {
                    DrawFrame(g, ox, y, px, pal, EyesWide, flipX, regionPath);
                    DrawFrame(g, ox, y + (anim % 2 == 1 ? px : 0f), px, pal, PropSweat, flipX, regionPath);
                } else {
                    DrawFrame(g, ox, y, px, pal, (anim % 9 == 8) ? EyesBlink : EyesOpen, flipX, regionPath);
                    DrawFrame(g, ox, y, px, pal, PropShades, flipX, regionPath);
                }
            }
            DrawFrame(g, ox, y, px, pal, ClawLStub, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, holdingSign ? ClawRUp : ClawRStub, flipX && !holdingSign, regionPath);
        }

        public static void DrawCat(Graphics g, float ox, float oy, float px, int tier, int anim, bool walking = false, bool flipX = false, GraphicsPath regionPath = null)
        {
            var pal = CatPalette;
            DrawFrame(g, ox, oy, px, pal, ShadowW12, flipX, regionPath);
            if (tier == 3) {
                DrawFrame(g, ox, oy, px, pal, CatEarsLoaf, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, CatBodyLoaf, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, CatEyesLoafShut, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, CatTailLoaf, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, (anim % 2 == 1) ? PropDozeZ0 : PropDozeZ1, false, regionPath);
                return;
            }
            float bobY = (walking && anim % 2 == 0) ? -px * 0.5f : ((tier == 0 && !walking && anim % 4 == 0) ? -px * 0.5f : 0f);
            float y = oy + bobY;
            DrawFrame(g, ox, y, px, pal, CatEarsStand, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, walking ? (anim % 2 == 0 ? LegsWalkA : LegsWalkB) : LegsStand, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, CatBodyStand, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, (anim % 7 == 6) ? CatEyesBlink : CatEyesOpen, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, (anim % 2 == 0) ? CatTailUp : CatTailSway, flipX, regionPath);
            if (tier == 0 && anim % 6 >= 3) DrawFrame(g, ox, y, px, pal, PropHeart, false, regionPath);
            if (tier == 2) DrawFrame(g, ox, oy, px, pal, PropBowlEmpty, flipX, regionPath);
        }

        public static void DrawWhale(Graphics g, float ox, float oy, float px, int tier, int anim, bool walking = false, bool flipX = false, GraphicsPath regionPath = null)
        {
            var pal = WhalePalette;
            DrawFrame(g, ox, oy, px, pal, ShadowW12, flipX, regionPath);
            if (tier == 3) {
                DrawFrame(g, ox, oy, px, pal, WhaleBodyLoaf, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, WhaleEyesLoafShut, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, WhaleTailLoaf, flipX, regionPath);
                DrawFrame(g, ox, oy, px, pal, (anim % 2 == 0) ? PropDozeZ0 : PropDozeZ1, false, regionPath);
                return;
            }
            float bobY = (walking && anim % 2 == 1) ? -px * 0.5f : ((tier == 0 && !walking && anim % 4 == 1) ? -px * 0.5f : 0f);
            float y = oy + bobY;
            DrawFrame(g, ox, y, px, pal, WhaleBodyStand, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, (anim % 8 == 5) ? CatEyesBlink : CatEyesOpen, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, (anim % 2 == 0) ? WhalePawsNone : WhalePawsFlap, flipX, regionPath);
            DrawFrame(g, ox, y, px, pal, (anim % 2 == 0) ? WhaleTailUp : WhaleTailSway, flipX, regionPath);
        }
    }

    sealed class PetActor
    {
        public int Kind; // 0 = Whale, 1 = Clawd, 2 = Cat
        public float X;
        public float TargetX;
        public bool FacingLeft;
        public bool Walking;
        public int PauseTicks;
        public int AnimOffset;

        public void Step(Random rng, float maxX, bool freezeForSign, bool sleeping)
        {
            if (sleeping || freezeForSign) { Walking = false; return; }
            if (Walking) {
                float dx = TargetX - X;
                float speed = Kind == 0 ? 1.8f : (Kind == 2 ? 2.6f : 2.2f);
                if (Math.Abs(dx) <= speed) {
                    X = TargetX;
                    Walking = false;
                    PauseTicks = rng.Next(8, 26);
                } else {
                    X += Math.Sign(dx) * speed;
                    FacingLeft = dx < 0;
                }
            } else {
                if (PauseTicks > 0) { PauseTicks--; return; }
                float lo = 8f, hi = Math.Max(lo + 10f, maxX);
                TargetX = lo + (float)rng.NextDouble() * (hi - lo);
                FacingLeft = TargetX < X;
                Walking = Math.Abs(TargetX - X) > 6f;
                if (!Walking) PauseTicks = rng.Next(6, 16);
            }
        }
    }

    static class BarDesign
    {
        public static Color Mix(Color a, Color b, double weight) { return Color.FromArgb((int)(a.R*(1-weight)+b.R*weight), (int)(a.G*(1-weight)+b.G*weight), (int)(a.B*(1-weight)+b.B*weight)); }
        public static bool IsLight(Color color) { return color.R * .2126 + color.G * .7152 + color.B * .0722 > 145; }
        public static GraphicsPath Round(RectangleF rect, float radius)
        {
            var path = new GraphicsPath(); float d = radius * 2;
            path.AddArc(rect.Left, rect.Top, d, d, 180, 90); path.AddArc(rect.Right-d, rect.Top, d, d, 270, 90);
            path.AddArc(rect.Right-d, rect.Bottom-d, d, d, 0, 90); path.AddArc(rect.Left, rect.Bottom-d, d, d, 90, 90); path.CloseFigure(); return path;
        }
        static string Label(QuotaWindow w) { return (w.Label == "周额度" ? "周" : w.Label.Replace("额度", "")) + "剩余"; }
        static string Value(QuotaWindow w) { return w.Remaining.HasValue ? w.Remaining.Value.ToString("0.#") + "%" : "未知"; }
        static void TimeIcon(Graphics g, float x, float centerY, float s, Color color, bool calendar)
        {
            if(g==null) return;
            using(var pen=new Pen(color,1.25f*s)) {
                pen.StartCap=pen.EndCap=LineCap.Round; pen.LineJoin=LineJoin.Round;
                if(!calendar) {
                    g.DrawEllipse(pen,x,centerY-6*s,12*s,12*s);
                    g.DrawLines(pen,new[] { new PointF(x+6*s,centerY-3.5f*s),new PointF(x+6*s,centerY),new PointF(x+8.5f*s,centerY+1.5f*s) });
                } else {
                    using(var box=Round(new RectangleF(x,centerY-5*s,12*s,11*s),1.4f*s)) g.DrawPath(pen,box);
                    g.DrawLine(pen,x,centerY-1.5f*s,x+12*s,centerY-1.5f*s);
                    g.DrawLine(pen,x+3*s,centerY-7*s,x+3*s,centerY-3.5f*s);
                    g.DrawLine(pen,x+9*s,centerY-7*s,x+9*s,centerY-3.5f*s);
                }
            }
        }
        public static QuotaWindow PickResetWindow(List<QuotaWindow> windows)
        {
            if (windows == null) return null;
            return windows.FirstOrDefault(w => w.ResetText != null && w.Remaining.HasValue && w.Remaining.Value <= 0)
                ?? windows.FirstOrDefault(w => w.ResetText != null);
        }
        static string CompactCountdown(QuotaWindow w, DateTime utcNow)
        {
            var raw = (w.Countdown(utcNow) ?? "").Replace("后重置", "");
            return raw.Replace("小时", "时").Replace("分钟", "分");
        }
        static string CountdownTemplate(string text, bool compact)
        {
            if (compact) return text.Contains("天") ? "00天00时" : (text.Contains("时") ? "00时00分" : "00分");
            return text.Contains("天") ? "00天00小时" : (text.Contains("小时") ? "00小时00分钟" : "00分钟");
        }
        public static bool IsAppleSkin(string skin) { return String.Equals(skin, "apple", StringComparison.OrdinalIgnoreCase) || String.Equals(skin, "island", StringComparison.OrdinalIgnoreCase) || String.Equals(skin, "dualreset", StringComparison.OrdinalIgnoreCase); }
        public static bool IsIslandSkin(string skin) { return String.Equals(skin, "island", StringComparison.OrdinalIgnoreCase); }
        public static bool IsDualResetSkin(string skin) { return String.Equals(skin, "dualreset", StringComparison.OrdinalIgnoreCase); }
        public static bool IsPetBarSkin(string skin) { return String.Equals(skin, "petbar", StringComparison.OrdinalIgnoreCase); }
        public static bool IsPetStageSkin(string skin) { return String.Equals(skin, "petstage", StringComparison.OrdinalIgnoreCase); }
        public static bool IsPetSkin(string skin) { return IsPetBarSkin(skin) || IsPetStageSkin(skin); }
        public static bool SupportsHoverCard(string skin) { return IsIslandSkin(skin) || IsPetStageSkin(skin) || IsPetBarSkin(skin) || IsDualResetSkin(skin); }
        public static readonly Color StageTransparentKey = Color.FromArgb(1, 2, 3);

        public static QuotaWindow PrimaryPetWindow(List<QuotaWindow> windows)
        {
            if (windows == null || windows.Count == 0) return null;
            return windows.FirstOrDefault(w => w.Remaining.HasValue && w.Remaining.Value <= 10)
                ?? windows.FirstOrDefault(w => w.Label == "周额度")
                ?? windows[0];
        }

        static void HungerSignStyle(int tier, bool stale, out Color bg, out Color border, out Color fg, out string suffix)
        {
            if (stale) {
                bg = Color.FromArgb(255, 243, 205); border = Color.FromArgb(217, 155, 0); fg = Color.FromArgb(74, 48, 0); suffix = ""; return;
            }
            if (tier == 0) {
                bg = Color.FromArgb(52, 199, 89); border = Color.FromArgb(30, 130, 56); fg = Color.White; suffix = " 饱"; return;
            }
            if (tier == 1) {
                bg = Color.FromArgb(236, 244, 255); border = Color.FromArgb(91, 143, 185); fg = Color.FromArgb(20, 20, 19); suffix = ""; return;
            }
            if (tier == 2) {
                bg = Color.FromArgb(255, 193, 7); border = Color.FromArgb(180, 110, 0); fg = Color.FromArgb(20, 20, 19); suffix = " 好饿!"; return;
            }
            bg = Color.FromArgb(66, 36, 38); border = Color.FromArgb(255, 69, 58); fg = Color.FromArgb(255, 214, 210); suffix = "";
        }

        public static Size PetStageSize(double scale)
        {
            float s = (float)scale;
            return new Size((int)Math.Ceiling(186 * s), (int)Math.Ceiling(56 * s));
        }

        public static int DrawPetStage(Graphics g, Size size, double scale, List<QuotaWindow> windows, string status, bool stale, bool signVisible, int animFrame, PetActor[] pets = null, GraphicsPath regionPath = null, string mascot = "clawd", bool excited = false)
        {
            if (g == null && regionPath == null) return PetStageSize(scale).Width;
            float s = (float)scale;
            if (g != null) g.Clear(StageTransparentKey);
            float px = Math.Max(1.5f, (float)Math.Round(2.0 * scale));
            var primary = PrimaryPetWindow(windows);
            double? rem = primary != null ? primary.Remaining : null;
            int tier = stale ? 2 : PixelMascots.HungerTier(rem);
            int holderKind = mascot == "whale" ? 0 : (mascot == "cat" ? 2 : 1);

            var oldSmooth = g != null ? g.SmoothingMode : SmoothingMode.None;
            var oldPixel = g != null ? g.PixelOffsetMode : PixelOffsetMode.Default;
            if (g != null) {
                g.SmoothingMode = SmoothingMode.None;
                g.PixelOffsetMode = PixelOffsetMode.Half;
            }

            float baseY = size.Height - 2 * s - 11 * px;
            float logicalW = size.Width / s;
            float maxPetX = Math.Max(4f * s, size.Width - 18 * px);
            float whaleX = Math.Min(maxPetX, 8 * s), clawdX = Math.Min(maxPetX, 62 * s), catX = Math.Min(maxPetX, 122 * s);
            bool whaleWalk = false, whaleFlip = false;
            bool clawdWalk = false, clawdFlip = false;
            bool catWalk = false, catFlip = false;
            int whaleAnim = animFrame, clawdAnim = animFrame, catAnim = animFrame;

            if (pets != null && pets.Length >= 3) {
                whaleX = Math.Max(2 * s, Math.Min(maxPetX, pets[0].X * s)); whaleWalk = pets[0].Walking; whaleFlip = pets[0].FacingLeft; whaleAnim = animFrame + pets[0].AnimOffset;
                clawdX = Math.Max(2 * s, Math.Min(maxPetX, pets[1].X * s)); clawdWalk = pets[1].Walking; clawdFlip = pets[1].FacingLeft; clawdAnim = animFrame + pets[1].AnimOffset;
                catX = Math.Max(2 * s, Math.Min(maxPetX, pets[2].X * s)); catWalk = pets[2].Walking; catFlip = pets[2].FacingLeft; catAnim = animFrame + pets[2].AnimOffset;
            }

            int effTier = excited && tier != 3 ? 0 : tier;
            bool showAll = logicalW >= 165f;
            bool showTwo = logicalW >= 110f && logicalW < 165f;
            if (showAll || (showTwo && holderKind != 2) || holderKind == 0)
                PixelMascots.DrawWhale(g, whaleX, baseY, px, effTier, whaleAnim, whaleWalk, whaleFlip && !(signVisible && holderKind == 0), regionPath);
            if (showAll || (showTwo && holderKind != 1) || holderKind == 2)
                PixelMascots.DrawCat(g, catX, baseY, px, effTier, catAnim, catWalk, catFlip && !(signVisible && holderKind == 2), regionPath);
            if (showAll || showTwo || holderKind == 1)
                PixelMascots.DrawClawd(g, clawdX, baseY, px, effTier, clawdAnim, signVisible && holderKind == 1 && tier != 3, clawdWalk, clawdFlip && !(signVisible && holderKind == 1), regionPath);

            float holderX = holderKind == 0 ? whaleX : (holderKind == 2 ? catX : clawdX);
            if (signVisible) {
                Color bg, border, fg; string suffix;
                HungerSignStyle(tier, stale, out bg, out border, out fg, out suffix);
                string signText;
                if (stale) signText = "待更新";
                else if (primary == null || !rem.HasValue) signText = "暂无额度";
                else if (tier == 3) {
                    var rw = PickResetWindow(windows);
                    string cd = rw != null ? CompactCountdown(rw, DateTime.UtcNow) : null;
                    signText = String.IsNullOrEmpty(cd) ? "0% 饿晕" : ("0% · " + cd + "开饭");
                } else {
                    signText = rem.Value.ToString("0.#") + "%" + suffix;
                }

                using (var measureBitmap = g == null ? new Bitmap(1, 1) : null)
                using (var measureG = g == null ? Graphics.FromImage(measureBitmap) : null)
                using (var font = new Font("Microsoft YaHei UI", Math.Max(9f, 10.5f * s), FontStyle.Bold, GraphicsUnit.Pixel))
                using (var format = (StringFormat)StringFormat.GenericTypographic.Clone()) {
                    var mg = g ?? measureG;
                    mg.TextRenderingHint = System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;
                    format.FormatFlags |= StringFormatFlags.NoWrap;
                    var textSize = mg.MeasureString(signText, font, PointF.Empty, format);
                    float padX = 6 * s, padY = 3 * s;
                    float boxW = textSize.Width + padX * 2;
                    float boxH = textSize.Height + padY * 2;
                    float signX = Math.Max(2 * s, Math.Min(size.Width - boxW - 2 * s, holderX + 14 * px - boxW / 2f));
                    float signY = Math.Max(2 * s, baseY - boxH - 4 * px);
                    float postX = holderX + 14 * px;
                    float bw = Math.Max(1.5f, 1.5f * s);
                    if (tier != 3) {
                        var postRect = new RectangleF(postX, signY + boxH, Math.Max(2f, px), Math.Max(2f, baseY - 2 * px - (signY + boxH) + px));
                        if (regionPath != null) regionPath.AddRectangle(postRect);
                        if (g != null) using (var postBrush = new SolidBrush(ColorTranslator.FromHtml("#8b5e3c"))) g.FillRectangle(postBrush, postRect);
                    }
                    if (regionPath != null) regionPath.AddRectangle(new RectangleF(signX - bw, signY - bw, boxW + bw * 2, boxH + bw * 2));
                    if (g != null) {
                        using (var bgBrush = new SolidBrush(bg))
                        using (var borderPen = new Pen(border, bw)) {
                            g.FillRectangle(bgBrush, signX, signY, boxW, boxH);
                            g.DrawRectangle(borderPen, signX, signY, boxW, boxH);
                        }
                        using (var fgBrush = new SolidBrush(fg)) {
                            g.DrawString(signText, font, fgBrush, new PointF(signX + padX, signY + padY), format);
                        }
                    }
                }
            }
            if (g != null) {
                g.SmoothingMode = oldSmooth;
                g.PixelOffsetMode = oldPixel;
            }
            return size.Width;
        }

        public static int DrawPetBar(Graphics graphics, Size size, double scale, Color background, bool hover, List<QuotaWindow> windows, string status, bool stale, int detail, int animFrame, string mascot = "clawd", bool excited = false)
        {
            float s = (float)scale;
            bool light = IsLight(background);
            var ink = light ? Color.FromArgb(29, 29, 31) : Color.FromArgb(245, 245, 247);
            var muted = light ? Color.FromArgb(110, 110, 115) : Color.FromArgb(152, 152, 157);
            var timeInk = light ? Color.FromArgb(72, 72, 74) : Color.FromArgb(209, 209, 214);
            var surface = light ? (hover ? Color.FromArgb(245, 245, 247) : Color.FromArgb(252, 252, 254)) : (hover ? Color.FromArgb(52, 52, 56) : Color.FromArgb(42, 42, 46));
            var pillBorder = light ? Color.FromArgb(214, 214, 218) : Color.FromArgb(72, 72, 76);
            var rules = light ? Color.FromArgb(224, 224, 228) : Color.FromArgb(68, 68, 72);
            var warning = light ? Color.FromArgb(255, 149, 0) : Color.FromArgb(255, 159, 10);

            var primary = PrimaryPetWindow(windows);
            double? rem = primary != null ? primary.Remaining : null;
            int tier = stale ? 2 : PixelMascots.HungerTier(rem);

            Color signBg, signBorder, signFg; string unusedSuffix;
            HungerSignStyle(tier, stale, out signBg, out signBorder, out signFg, out unusedSuffix);

            string signText = stale ? "待更新" : (primary == null || !rem.HasValue ? "暂无" : rem.Value.ToString("0.#") + "%");

            using (var measureBitmap = new Bitmap(1, 1))
            using (var measure = Graphics.FromImage(measureBitmap))
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var regular = new Font("Microsoft YaHei UI", 12 * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var signFont = new Font("Microsoft YaHei UI", 10.5f * s, FontStyle.Bold, GraphicsUnit.Pixel)) {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                measure.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                Func<string, Font, float> textWidth = (v, f) => measure.MeasureString(v, f, PointF.Empty, format).Width;
                float ascent = regular.Size * regular.FontFamily.GetCellAscent(regular.Style) / regular.FontFamily.GetEmHeight(regular.Style);
                float descent = regular.Size * regular.FontFamily.GetCellDescent(regular.Style) / regular.FontFamily.GetEmHeight(regular.Style);
                float baseline = size.Height / 2f + (ascent - descent) / 2f;
                float textTop = (float)Math.Round(baseline - ascent);

                float px = Math.Max(1.2f, 1.5f * s);
                float petWidth = 16 * px;
                float signWidth = Math.Max(textWidth("100%", signFont), textWidth(signText, signFont)) + 10 * s;
                float leftPad = 10 * s;
                float rightPad = 14 * s;

                if (graphics != null) {
                    graphics.Clear(background);
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                    float radius = Math.Max(4f, (size.Height - 1f) / 2f);
                    using (var shape = Round(new RectangleF(.5f, .5f, size.Width - 1f, size.Height - 1f), radius)) {
                        using (var fill = new SolidBrush(surface)) graphics.FillPath(fill, shape);
                        using (var border = new Pen(pillBorder, Math.Max(1f, .9f * s))) graphics.DrawPath(border, shape);
                    }
                    var oldSmooth = graphics.SmoothingMode;
                    var oldPixel = graphics.PixelOffsetMode;
                    graphics.SmoothingMode = SmoothingMode.None;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    float petY = size.Height - 3 * s - 10 * px;
                    int effTier = excited && tier != 3 ? 0 : tier;
                    if (mascot == "cat") PixelMascots.DrawCat(graphics, leftPad, petY, px, effTier, animFrame);
                    else if (mascot == "whale") PixelMascots.DrawWhale(graphics, leftPad, petY, px, effTier, animFrame);
                    else PixelMascots.DrawClawd(graphics, leftPad, petY, px, effTier, animFrame, tier != 3);
                    float signX = leftPad + petWidth + 2 * s;
                    float signH = 16 * s;
                    float signY = (size.Height - signH) / 2f;
                    using (var sb = new SolidBrush(signBg))
                    using (var sp = new Pen(signBorder, Math.Max(1f, 1.2f * s))) {
                        graphics.FillRectangle(sb, signX, signY, signWidth, signH);
                        graphics.DrawRectangle(sp, signX, signY, signWidth, signH);
                    }
                    graphics.SmoothingMode = oldSmooth;
                    graphics.PixelOffsetMode = oldPixel;
                    var sSize = graphics.MeasureString(signText, signFont, PointF.Empty, format);
                    using (var sfb = new SolidBrush(signFg)) {
                        graphics.DrawString(signText, signFont, sfb, new PointF(signX + (signWidth - sSize.Width) / 2f, signY + (signH - sSize.Height) / 2f), format);
                    }
                }

                float x = leftPad + petWidth + 2 * s + signWidth;
                Action<string, Color> drawText = delegate(string val, Color col) {
                    float w = textWidth(val, regular);
                    if (graphics != null) {
                        using (var b = new SolidBrush(col)) graphics.DrawString(val, regular, b, new PointF(x, textTop), format);
                    }
                    x += w;
                };
                Action divider = delegate {
                    x += 8 * s;
                    if (graphics != null) using (var pen = new Pen(rules, Math.Max(1f, s))) graphics.DrawLine(pen, x, size.Height / 2f - 5 * s, x, size.Height / 2f + 5 * s);
                    x += 8 * s;
                };

                var resetWindows = windows.Where(w => w.ResetText != null).ToList();
                if (stale && detail > 0) { divider(); drawText("待更新", warning); }
                else if (!stale && detail > 0 && resetWindows.Count > 0) {
                    divider();
                    TimeIcon(graphics, x, size.Height / 2f, s, muted, false); x += 18 * s;
                    var rw = PickResetWindow(resetWindows);
                    string countdown = (rw.Countdown(DateTime.UtcNow) ?? "").Replace("后重置", "");
                    drawText(countdown, timeInk);
                    if (detail > 1 && rw.ResetText != null && (graphics == null || x + 34 * s + rightPad + textWidth(rw.ResetText, regular) <= size.Width)) {
                        divider();
                        TimeIcon(graphics, x, size.Height / 2f, s, muted, true); x += 18 * s;
                        drawText(rw.ResetText, timeInk);
                    }
                }
                x += rightPad;
                return (int)Math.Ceiling(x);
            }
        }
        static Color SemanticAccent(QuotaWindow w, bool stale, bool light)
        {
            var warning = light ? Color.FromArgb(255, 149, 0) : Color.FromArgb(255, 159, 10);
            var danger = light ? Color.FromArgb(255, 59, 48) : Color.FromArgb(255, 69, 58);
            var healthy = light ? Color.FromArgb(52, 199, 89) : Color.FromArgb(48, 209, 88);
            var muted = light ? Color.FromArgb(110, 110, 115) : Color.FromArgb(152, 152, 157);
            if (stale) return warning;
            if (!w.Remaining.HasValue) return muted;
            if (w.Remaining.Value <= 10) return danger;
            if (w.Remaining.Value <= 25) return warning;
            return healthy;
        }
        public static Size CardSize(double scale, List<QuotaWindow> windows)
        {
            float s = (float)scale;
            int rows = windows == null || windows.Count == 0 ? 0 : windows.Count;
            float h = 14 * s + 22 * s + 10 * s + (rows == 0 ? 28 * s : rows * 44 * s + (rows - 1) * 10 * s) + 12 * s;
            return new Size((int)Math.Round(276 * s), (int)Math.Ceiling(h));
        }
        public static RectangleF DrawCard(Graphics g, Size size, double scale, Color background, List<QuotaWindow> windows, string bucket, string status, bool stale, bool refreshHovered)
        {
            float s = (float)scale;
            bool light = IsLight(background);
            var ink = light ? Color.FromArgb(29, 29, 31) : Color.FromArgb(245, 245, 247);
            var muted = light ? Color.FromArgb(110, 110, 115) : Color.FromArgb(152, 152, 157);
            var cardBg = light ? Color.FromArgb(252, 252, 254) : Color.FromArgb(42, 42, 46);
            var border = light ? Color.FromArgb(214, 214, 218) : Color.FromArgb(74, 74, 78);
            var highlight = light ? Color.FromArgb(210, 255, 255, 255) : Color.FromArgb(28, 255, 255, 255);
            var trackBg = light ? Color.FromArgb(232, 232, 237) : Color.FromArgb(62, 62, 68);
            var btnBg = refreshHovered ? (light ? Color.FromArgb(235, 235, 240) : Color.FromArgb(66, 66, 72)) : (light ? Color.FromArgb(244, 244, 248) : Color.FromArgb(54, 54, 59));
            var refreshRect = new RectangleF(size.Width - 60 * s, 12 * s, 46 * s, 21 * s);
            if (g == null) return refreshRect;
            g.Clear(background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            float r = 13 * s;
            using (var shape = Round(new RectangleF(.5f, .5f, size.Width - 1f, size.Height - 1f), r)) {
                using (var fill = new SolidBrush(cardBg)) g.FillPath(fill, shape);
                using (var pen = new Pen(border, Math.Max(1f, s))) g.DrawPath(pen, shape);
            }
            using (var inner = Round(new RectangleF(1.5f, 1.5f, size.Width - 3f, size.Height - 3f), Math.Max(4f, r - 1f)))
            using (var rim = new Pen(highlight, 1f)) g.DrawPath(rim, inner);
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var titleFont = new Font("Microsoft YaHei UI", 12 * s, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var bodyFont = new Font("Microsoft YaHei UI", 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var smallFont = new Font("Microsoft YaHei UI", 10.5f * s, FontStyle.Regular, GraphicsUnit.Pixel)) {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                float pad = 14 * s;
                var leadAccent = windows != null && windows.Count > 0 ? SemanticAccent(windows[0], stale, light) : muted;
                using (var dotBrush = new SolidBrush(leadAccent)) g.FillEllipse(dotBrush, pad, 18.5f * s, 7 * s, 7 * s);
                string title = (String.IsNullOrEmpty(bucket) ? "Codex" : bucket.ToUpperInvariant()) + " 额度";
                using (var titleBrush = new SolidBrush(ink)) g.DrawString(title, titleFont, titleBrush, new PointF(pad + 12 * s, 14.5f * s), format);
                using (var btnShape = Round(refreshRect, refreshRect.Height / 2f)) {
                    using (var btnFill = new SolidBrush(btnBg)) g.FillPath(btnFill, btnShape);
                    using (var btnPen = new Pen(border, 1f)) g.DrawPath(btnPen, btnShape);
                }
                using (var btnText = new SolidBrush(refreshHovered ? ink : muted)) {
                    var sz = g.MeasureString("刷新", smallFont, PointF.Empty, format);
                    g.DrawString("刷新", smallFont, btnText, new PointF(refreshRect.X + (refreshRect.Width - sz.Width) / 2f, refreshRect.Y + (refreshRect.Height - sz.Height) / 2f), format);
                }
                float y = 14 * s + 22 * s + 10 * s;
                if (windows == null || windows.Count == 0) {
                    using (var b = new SolidBrush(muted)) g.DrawString(status ?? "暂无数据", bodyFont, b, new PointF(pad, y), format);
                    return refreshRect;
                }
                float innerWidth = size.Width - pad * 2;
                for (int i = 0; i < windows.Count; i++) {
                    var w = windows[i];
                    var accent = SemanticAccent(w, stale, light);
                    string name = w.Label == "周额度" ? "周额度" : (w.Label + "限额");
                    using (var b = new SolidBrush(ink)) g.DrawString(name, bodyFont, b, new PointF(pad, y), format);
                    string resetLabel = (w.Minutes.HasValue && w.Minutes.Value < 1440 ? w.ResetTimeText : w.ResetText);
                    string rightTop = Value(w) + (resetLabel != null ? " · " + resetLabel + " 重置" : "");
                    var rightSize = g.MeasureString(rightTop, bodyFont, PointF.Empty, format);
                    using (var b = new SolidBrush(ink)) g.DrawString(rightTop, bodyFont, b, new PointF(size.Width - pad - rightSize.Width, y), format);
                    float barY = y + 18 * s;
                    float barH = 5.5f * s;
                    using (var track = Round(new RectangleF(pad, barY, innerWidth, barH), barH / 2f))
                    using (var tb = new SolidBrush(trackBg)) g.FillPath(tb, track);
                    double pct = w.Remaining.HasValue ? Math.Max(0, Math.Min(100, w.Remaining.Value)) : 0;
                    float fillW = (float)(innerWidth * pct / 100.0);
                    if (fillW > 0.5f) {
                        fillW = Math.Max(barH, fillW);
                        using (var fillPath = Round(new RectangleF(pad, barY, Math.Min(innerWidth, fillW), barH), barH / 2f))
                        using (var fb = new SolidBrush(accent)) g.FillPath(fb, fillPath);
                    }
                    var elapsed = w.ElapsedRatio(DateTime.UtcNow);
                    if (!stale && elapsed.HasValue) {
                        float tickX = pad + (float)(innerWidth * (1.0 - elapsed.Value));
                        using (var tickPen = new Pen(light ? Color.FromArgb(160, 29, 29, 31) : Color.FromArgb(200, 255, 255, 255), Math.Max(1.5f, 1.5f * s))) {
                            g.DrawLine(tickPen, tickX, barY - 1.5f * s, tickX, barY + barH + 1.5f * s);
                        }
                    }
                    string sub = stale ? "数据待更新" : (w.Countdown(DateTime.UtcNow) ?? "暂无重置时间");
                    if (!stale && elapsed.HasValue && w.Remaining.HasValue) {
                        double usedRatio = (100.0 - w.Remaining.Value) / 100.0;
                        if (usedRatio > elapsed.Value + 0.15) sub += " · 消耗偏快";
                        else if (usedRatio + 0.10 < elapsed.Value) sub += " · 余量充裕";
                    }
                    using (var sb = new SolidBrush(muted)) g.DrawString(sub, smallFont, sb, new PointF(pad, barY + barH + 5 * s), format);
                    y += 54 * s;
                }
            }
            return refreshRect;
        }
        public static int DrawDualResetBar(Graphics graphics, Size size, double scale, Color background, bool hover, List<QuotaWindow> windows, string status, bool stale, int detail)
        {
            float s = (float)scale;
            bool light = IsLight(background);
            var ink = light ? Color.FromArgb(29, 29, 31) : Color.FromArgb(245, 245, 247);
            var muted = light ? Color.FromArgb(110, 110, 115) : Color.FromArgb(152, 152, 157);
            var timeInk = light ? Color.FromArgb(72, 72, 74) : Color.FromArgb(209, 209, 214);
            var surface = light ? (hover ? Color.FromArgb(245, 245, 247) : Color.FromArgb(252, 252, 254)) : (hover ? Color.FromArgb(52, 52, 56) : Color.FromArgb(42, 42, 46));
            var pillBorder = light ? Color.FromArgb(214, 214, 218) : Color.FromArgb(72, 72, 76);
            var innerHighlight = light ? Color.FromArgb(200, 255, 255, 255) : Color.FromArgb(26, 255, 255, 255);
            var rules = light ? Color.FromArgb(224, 224, 228) : Color.FromArgb(68, 68, 72);
            var warning = light ? Color.FromArgb(255, 149, 0) : Color.FromArgb(255, 159, 10);

            float leftPad = 11 * s, rightPad = 15 * s, ringSize = 10.5f * s, ringStroke = 1.8f * s;
            using (var measureBitmap = new Bitmap(1, 1))
            using (var measure = Graphics.FromImage(measureBitmap))
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var regular = new Font("Microsoft YaHei UI", 12 * s, FontStyle.Regular, GraphicsUnit.Pixel)) {
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                measure.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                Func<string, float> textWidth = v => measure.MeasureString(v, regular, PointF.Empty, format).Width;
                float ascent = regular.Size * regular.FontFamily.GetCellAscent(regular.Style) / regular.FontFamily.GetEmHeight(regular.Style);
                float descent = regular.Size * regular.FontFamily.GetCellDescent(regular.Style) / regular.FontFamily.GetEmHeight(regular.Style);
                float baseline = size.Height / 2f + (ascent - descent) / 2f;
                float textTop = (float)Math.Round(baseline - ascent);

                if (graphics != null) {
                    graphics.Clear(background);
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                    float radius = Math.Max(4f, (size.Height - 1f) / 2f);
                    using (var shape = Round(new RectangleF(.5f, .5f, size.Width - 1f, size.Height - 1f), radius)) {
                        using (var fill = new SolidBrush(surface)) graphics.FillPath(fill, shape);
                        using (var border = new Pen(pillBorder, Math.Max(1f, .9f * s))) graphics.DrawPath(border, shape);
                    }
                    if (size.Width > 8 && size.Height > 8) {
                        using (var inner = Round(new RectangleF(1.5f, 1.5f, size.Width - 3f, size.Height - 3f), Math.Max(3f, radius - 1f)))
                        using (var rim = new Pen(innerHighlight, 1f)) graphics.DrawPath(rim, inner);
                    }
                }

                float x = leftPad;
                Action<string, Color> drawText = delegate(string val, Color col) {
                    float w = textWidth(val);
                    if (graphics != null) {
                        var saved = graphics.Save();
                        graphics.SetClip(new RectangleF(x, 0, Math.Max(0, size.Width - rightPad - x), size.Height), CombineMode.Intersect);
                        using (var b = new SolidBrush(col)) graphics.DrawString(val, regular, b, new PointF(x, textTop), format);
                        graphics.Restore(saved);
                    }
                    x += w;
                };
                Action divider = delegate {
                    x += 8 * s;
                    if (graphics != null) using (var pen = new Pen(rules, Math.Max(1f, s))) graphics.DrawLine(pen, x, size.Height / 2f - 5 * s, x, size.Height / 2f + 5 * s);
                    x += 8 * s;
                };

                if (windows.Count == 0) drawText(status, muted);
                for (int i = 0; i < windows.Count; i++) {
                    var w = windows[i];
                    if (i > 0) divider();
                    var accent = SemanticAccent(w, stale, light);
                    if (graphics != null) {
                        var circle = new RectangleF(x, size.Height / 2f - ringSize / 2f, ringSize, ringSize);
                        using (var pen = new Pen(Mix(surface, ink, .11), ringStroke)) graphics.DrawEllipse(pen, circle);
                        if (w.Remaining.HasValue && w.Remaining.Value > 0) using (var pen = new Pen(accent, ringStroke)) {
                            pen.StartCap = pen.EndCap = LineCap.Round;
                            graphics.DrawArc(pen, circle, -90, (float)(w.Remaining.Value * 3.6));
                        }
                    }
                    string shortName = w.Label == "周额度" ? "周" : w.Label.Replace("额度", "");
                    x += 16 * s;
                    drawText(shortName, muted);
                    x += 4 * s;
                    drawText(Value(w), stale ? muted : ink);
                    string resetPoint = (w.Minutes.HasValue && w.Minutes.Value < 1440 && w.ResetTimeText != null) ? w.ResetTimeText : w.ResetText;
                    if (!stale && detail > 0 && !String.IsNullOrEmpty(resetPoint)) {
                        drawText(" · ", muted);
                        drawText(detail > 1 ? (resetPoint + "重置") : resetPoint, timeInk);
                    }
                }
                if (stale && detail > 0) { divider(); drawText("待更新", warning); }
                x += rightPad;
                if (graphics != null && hover) using (var brush = new SolidBrush(muted)) {
                    for (int i = 0; i < 3; i++) graphics.FillEllipse(brush, size.Width - rightPad + i * 3 * s, size.Height / 2f - s, 1.6f * s, 1.6f * s);
                }
                return (int)Math.Ceiling(x);
            }
        }

        public static int Layout(Graphics graphics, Size size, double scale, Color background, bool hover, List<QuotaWindow> windows, string status, bool stale, int detail = 2, string skin = "classic", bool signVisible = true, int animFrame = 0, PetActor[] pets = null, string mascot = "clawd", bool excited = false)
        {
            if (IsPetStageSkin(skin)) return DrawPetStage(graphics, size, scale, windows, status, stale, signVisible, animFrame, pets, null, mascot, excited);
            if (IsPetBarSkin(skin)) return DrawPetBar(graphics, size, scale, background, hover, windows, status, stale, detail, animFrame, mascot, excited);
            if (IsDualResetSkin(skin)) return DrawDualResetBar(graphics, size, scale, background, hover, windows, status, stale, detail);
            float s = (float)scale;
            bool light = IsLight(background);
            bool apple = IsAppleSkin(skin);
            bool island = IsIslandSkin(skin);
            var ink = apple
                ? (light ? Color.FromArgb(29, 29, 31) : Color.FromArgb(245, 245, 247))
                : (light ? Color.FromArgb(35, 38, 42) : Color.FromArgb(224, 225, 228));
            var muted = apple
                ? (light ? Color.FromArgb(110, 110, 115) : Color.FromArgb(152, 152, 157))
                : Mix(background, ink, .62);
            var timeInk = apple
                ? (light ? Color.FromArgb(72, 72, 74) : Color.FromArgb(209, 209, 214))
                : Mix(background, ink, .88);
            var surface = apple
                ? (light ? (hover ? Color.FromArgb(245, 245, 247) : Color.FromArgb(252, 252, 254)) : (hover ? Color.FromArgb(52, 52, 56) : Color.FromArgb(42, 42, 46)))
                : (hover ? Mix(background, ink, .045) : background);
            var pillBorder = light ? Color.FromArgb(214, 214, 218) : Color.FromArgb(72, 72, 76);
            var innerHighlight = light ? Color.FromArgb(200, 255, 255, 255) : Color.FromArgb(26, 255, 255, 255);
            var warning = apple
                ? (light ? Color.FromArgb(255, 149, 0) : Color.FromArgb(255, 159, 10))
                : (light ? Color.FromArgb(166, 112, 34) : Color.FromArgb(218, 174, 98));
            var danger = light ? Color.FromArgb(255, 59, 48) : Color.FromArgb(255, 69, 58);
            var healthy = light ? Color.FromArgb(52, 199, 89) : Color.FromArgb(48, 209, 88);
            var rules = apple
                ? (light ? Color.FromArgb(224, 224, 228) : Color.FromArgb(68, 68, 72))
                : Mix(background, ink, .20);
            float leftPad = (apple ? 11 : 8) * s;
            float rightPad = (apple ? 15 : 18) * s;
            float ringSize = (apple ? 10.5f : 10f) * s;
            float ringStroke = (apple ? 1.8f : 1.6f) * s;
            using (var measureBitmap = new Bitmap(1,1))
            using (var measure = Graphics.FromImage(measureBitmap))
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var regular = new Font("Microsoft YaHei UI", 12*s, FontStyle.Regular, GraphicsUnit.Pixel)) {
                // One font instance for every run: identical numeral height, hinting and origin.
                var strong=regular; var small=regular;
                format.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                measure.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                Func<string,Font,float> textWidth = (value,font) => measure.MeasureString(value,font,PointF.Empty,format).Width;
                Func<Font,float> ascent = font => font.Size*font.FontFamily.GetCellAscent(font.Style)/font.FontFamily.GetEmHeight(font.Style);
                float descent = regular.Size*regular.FontFamily.GetCellDescent(regular.Style)/regular.FontFamily.GetEmHeight(regular.Style);
                float baseline = size.Height/2f+(ascent(regular)-descent)/2f;
                if (graphics != null) {
                    graphics.Clear(background); graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                    if (apple) {
                        float radius = Math.Max(4f, (size.Height - 1f) / 2f);
                        using (var shape = Round(new RectangleF(.5f, .5f, size.Width - 1f, size.Height - 1f), radius)) {
                            using (var fill = new SolidBrush(surface)) graphics.FillPath(fill, shape);
                            using (var border = new Pen(pillBorder, Math.Max(1f, .9f * s))) graphics.DrawPath(border, shape);
                        }
                        if (size.Width > 8 && size.Height > 8) {
                            using (var inner = Round(new RectangleF(1.5f, 1.5f, size.Width - 3f, size.Height - 3f), Math.Max(3f, radius - 1f)))
                            using (var rim = new Pen(innerHighlight, 1f)) graphics.DrawPath(rim, inner);
                        }
                    } else if (hover) using (var shape = Round(new RectangleF(.5f, .5f, size.Width-1, size.Height-1), 7*s)) {
                        using (var fill = new SolidBrush(surface)) graphics.FillPath(fill, shape);
                        using (var border = new Pen(Mix(background, ink, .085))) graphics.DrawPath(border, shape);
                    }
                }
                float x = leftPad;
                float textTop=(float)Math.Round(baseline-ascent(regular));
                // Shared pixel-snapped origin keeps all numerals on the same visible baseline.
                Action<string, Font, Color> text = delegate(string value, Font font, Color color) {
                    float width = textWidth(value,font);
                    if (graphics != null) {
                        var saved=graphics.Save();
                        graphics.SetClip(new RectangleF(x,0,Math.Max(0,size.Width-rightPad-x),size.Height),CombineMode.Intersect);
                        using(var brush=new SolidBrush(color)) graphics.DrawString(value,regular,brush,new PointF(x,textTop),format);
                        graphics.Restore(saved);
                    }
                    x += width;
                };
                Action divider = delegate {
                    x += 8*s;
                    if (graphics != null) using (var pen = new Pen(rules, apple ? Math.Max(1f, s) : 1f)) graphics.DrawLine(pen, x, size.Height/2f-5*s, x, size.Height/2f+5*s);
                    x += 8*s;
                };
                if (windows.Count == 0) text(status, regular, muted);
                for (int i=0; i<windows.Count; i++) {
                    var w = windows[i]; if (i > 0) divider();
                    var accent = apple
                        ? SemanticAccent(w, stale, light)
                        : (stale || (w.Remaining.HasValue && w.Remaining.Value <= 10) ? warning : Mix(background, ink, .70));
                    if (graphics != null) {
                        var circle = new RectangleF(x, size.Height/2f-ringSize/2f, ringSize, ringSize);
                        using (var pen = new Pen(Mix(apple ? surface : background, ink, apple ? .11 : .13), ringStroke)) graphics.DrawEllipse(pen, circle);
                        if (w.Remaining.HasValue && w.Remaining.Value > 0) using (var pen = new Pen(accent, ringStroke)) {
                            pen.StartCap = pen.EndCap = LineCap.Round;
                            graphics.DrawArc(pen, circle, -90, (float)(w.Remaining.Value*3.6));
                        }
                    }
                    string winLabel = island ? (w.Label == "周额度" ? "周" : w.Label.Replace("额度", "")) : Label(w);
                    x += 16*s; text(winLabel, regular, muted); x += 4*s;
                    float valueStart=x;
                    text(Value(w), w.Remaining.HasValue ? strong : regular, stale ? muted : ink);
                    x=Math.Max(x,valueStart+textWidth("100%",strong));
                }
                var resetWindows = windows.Where(w => w.ResetText != null).ToList();
                var iconColor = apple ? muted : timeInk;
                if (stale && detail>0) { divider(); text("待更新", small, warning); }
                else if (!island && !stale && detail>0 && resetWindows.Count > 0) {
                    divider();
                    TimeIcon(graphics,x,size.Height/2f,s,iconColor,false); x+=18*s;
                    bool compactDual = resetWindows.Count > 1 && detail == 1;
                    for (int i = 0; i < resetWindows.Count; i++) {
                        if (i > 0) text(" · ", small, muted);
                        string countdown = compactDual
                            ? CompactCountdown(resetWindows[i], DateTime.UtcNow)
                            : (resetWindows[i].Countdown(DateTime.UtcNow) ?? "").Replace("后重置", "");
                        float countdownStart = x;
                        text(countdown, small, timeInk);
                        x = Math.Max(x, countdownStart + textWidth(CountdownTemplate(countdown, compactDual), small));
                    }
                    string calendarText = resetWindows.Count > 1
                        ? String.Join(" · ", resetWindows.Select(w => (w.Minutes.HasValue && w.Minutes.Value < 1440 && w.ResetTimeText != null) ? w.ResetTimeText : w.ResetText))
                        : resetWindows[0].ResetText;
                    float resetWidth = textWidth(calendarText, small);
                    if (detail>1 && (graphics == null || x + 34*s + rightPad + resetWidth <= size.Width)) {
                        divider();
                        TimeIcon(graphics,x,size.Height/2f,s,iconColor,true); x+=18*s;
                        text(calendarText, small, timeInk);
                    }
                }
                x += rightPad;
                if (graphics != null && hover) using (var brush = new SolidBrush(muted)) {
                    for(int i=0; i<3; i++) graphics.FillEllipse(brush, size.Width - rightPad + i*3*s, size.Height/2f-s, 1.6f*s, 1.6f*s);
                }
                return (int)Math.Ceiling(x);
            }
        }
    }

    static class AutoStart
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name = "CodexQuotaBar";
        static string UserId { get { return System.Security.Principal.WindowsIdentity.GetCurrent().User.Value; } }
        public static string TaskName { get { return Name+"-"+UserId; } }
        public static string Command { get { return "\""+Path.Combine(Program.Root,"CodexQuotaBar.exe")+"\" --background"; } }
        static dynamic Scheduler()
        {
            dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
            service.Connect(); return service;
        }
        public static bool Enabled {
            get { try {
                dynamic task=Scheduler().GetFolder(@"\").GetTask(TaskName);
                dynamic action=task.Definition.Actions.Item(1);
                return task.Enabled && String.Equals((string)action.Path,Path.Combine(Program.Root,"CodexQuotaBar.exe"),StringComparison.OrdinalIgnoreCase);
            } catch { return false; } }
        }
        public static void Set(bool enabled)
        {
            dynamic service=Scheduler(); dynamic folder=service.GetFolder(@"\");
            if(enabled) {
                dynamic task=service.NewTask(0);
                task.RegistrationInfo.Description="Codex 额度条：当前用户登录后等待 Codex，自动显示剩余额度。";
                task.Principal.UserId=UserId; task.Principal.LogonType=3; task.Principal.RunLevel=0;
                dynamic trigger=task.Triggers.Create(9);
                trigger.UserId=UserId; trigger.Delay="PT20S"; trigger.Enabled=true;
                dynamic action=task.Actions.Create(0);
                action.Path=Path.Combine(Program.Root,"CodexQuotaBar.exe");
                action.Arguments="--background"; action.WorkingDirectory=Program.Root;
                task.Settings.Enabled=true; task.Settings.StartWhenAvailable=true;
                task.Settings.DisallowStartIfOnBatteries=false; task.Settings.StopIfGoingOnBatteries=false;
                task.Settings.ExecutionTimeLimit="PT0S"; task.Settings.MultipleInstances=2;
                task.Settings.RestartInterval="PT1M"; task.Settings.RestartCount=3;
                folder.RegisterTaskDefinition(TaskName,task,6,UserId,null,3,null);
                if(!Enabled) throw new IOException("自动启动任务验证失败");
            } else {
                try { folder.GetTask(TaskName); folder.DeleteTask(TaskName,0); }
                catch(COMException e) { if(e.ErrorCode!=unchecked((int)0x80070002)) throw; }
            }
            // Migrate only our own old Run entry, after successful task registration.
            using(var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Key)) {
                key.DeleteValue(Name,false);
            }
            Program.LogLifecycle(enabled ? "autostart-enabled" : "autostart-disabled");
        }
    }

    sealed class ModernMenuItem
    {
        public string Id;
        public string Text;
        public string Badge;
        public string Icon;
        public bool IsSeparator;
        public string SectionHeader;
        public bool IsToggle;
        public bool Checked;
        public bool Danger;
        public Action OnClick;
        public List<ModernMenuItem> Children;
        public RectangleF Bounds;
    }

    sealed class ModernSubMenu : Form
    {
        public bool Light;
        public double ScaleFactor = 1.25;
        public Action OnItemInvoked;
        public Action OnHoverEnter;
        List<ModernMenuItem> items = new List<ModernMenuItem>();
        int hoverIndex = -1;

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x00000080; return p; } }

        public ModernSubMenu()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            MouseEnter += delegate { if (OnHoverEnter != null) OnHoverEnter(); };
            MouseMove += delegate(object sender, MouseEventArgs e) {
                if (OnHoverEnter != null) OnHoverEnter();
                int next = HitIndex(e.Location);
                if (next != hoverIndex) { hoverIndex = next; Cursor = next >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            };
            MouseLeave += delegate {
                if (hoverIndex != -1) { hoverIndex = -1; Cursor = Cursors.Default; Invalidate(); }
            };
            MouseClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button != MouseButtons.Left) return;
                int idx = HitIndex(e.Location);
                if (idx >= 0 && idx < items.Count && items[idx].OnClick != null) {
                    var cb = items[idx].OnClick;
                    Hide();
                    if (OnItemInvoked != null) OnItemInvoked();
                    cb();
                }
            };
        }

        int HitIndex(Point pt)
        {
            for (int i = 0; i < items.Count; i++) {
                if (!items[i].IsSeparator && items[i].Bounds.Contains(pt)) return i;
            }
            return -1;
        }

        public void ShowAt(Point anchorTopRight, Point anchorTopLeft, Rectangle workArea, List<ModernMenuItem> nextItems, bool light, double scale)
        {
            Light = light; ScaleFactor = Math.Max(1.0, Math.Min(3.0, scale));
            items = nextItems ?? new List<ModernMenuItem>();
            hoverIndex = -1;
            float s = (float)ScaleFactor;
            float pad = 6 * s, rowH = 30 * s;
            float maxTextW = 120 * s;
            using (var mb = new Bitmap(1, 1))
            using (var mg = Graphics.FromImage(mb))
            using (var f = new Font("Microsoft YaHei UI", 13 * s, FontStyle.Regular, GraphicsUnit.Pixel)) {
                foreach (var it in items) {
                    if (!String.IsNullOrEmpty(it.Text)) maxTextW = Math.Max(maxTextW, mg.MeasureString(it.Text, f).Width);
                }
            }
            int w = (int)Math.Ceiling(maxTextW + 52 * s);
            int h = (int)Math.Ceiling(pad * 2 + items.Count * rowH);
            float y = pad;
            foreach (var it in items) {
                it.Bounds = new RectangleF(pad, y, w - pad * 2, rowH);
                y += rowH;
            }
            int x = anchorTopRight.X - 2;
            if (x + w > workArea.Right) x = Math.Max(workArea.Left, anchorTopLeft.X - w + 2);
            int py = Math.Max(workArea.Top, Math.Min(anchorTopRight.Y, workArea.Bottom - h));
            Bounds = new Rectangle(x, py, w, h);
            using (var shape = BarDesign.Round(new RectangleF(0, 0, w, h), 12 * s)) {
                var prev = Region; Region = new Region(shape); if (prev != null) prev.Dispose();
            }
            if (!Visible) Show();
            Native.SetWindowPos(Handle, new IntPtr(-1), x, py, w, h, 0x0010);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float s = (float)ScaleFactor;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            var bg = Light ? Color.FromArgb(252, 252, 254) : Color.FromArgb(34, 35, 40);
            var border = Light ? Color.FromArgb(214, 214, 218) : Color.FromArgb(68, 70, 78);
            var hoverBg = Light ? Color.FromArgb(236, 238, 243) : Color.FromArgb(52, 54, 62);
            var ink = Light ? Color.FromArgb(29, 29, 31) : Color.FromArgb(245, 245, 247);
            var accent = Light ? Color.FromArgb(52, 199, 89) : Color.FromArgb(48, 209, 88);

            g.Clear(bg);
            using (var shape = BarDesign.Round(new RectangleF(.5f, .5f, Width - 1f, Height - 1f), 12 * s))
            using (var bp = new Pen(border, Math.Max(1f, s))) g.DrawPath(bp, shape);

            using (var font = new Font("Microsoft YaHei UI", 13 * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone()) {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                for (int i = 0; i < items.Count; i++) {
                    var it = items[i];
                    if (i == hoverIndex) {
                        using (var hp = BarDesign.Round(it.Bounds, 7 * s))
                        using (var hb = new SolidBrush(hoverBg)) g.FillPath(hb, hp);
                    }
                    if (it.Checked) {
                        float cx = it.Bounds.X + 13 * s, cy = it.Bounds.Y + it.Bounds.Height / 2f;
                        using (var cp = new Pen(accent, Math.Max(1.6f, 1.6f * s))) {
                            cp.StartCap = cp.EndCap = LineCap.Round; cp.LineJoin = LineJoin.Round;
                            g.DrawLines(cp, new[] { new PointF(cx - 3.5f * s, cy + 0.5f * s), new PointF(cx - 0.8f * s, cy + 3.2f * s), new PointF(cx + 4.2f * s, cy - 2.8f * s) });
                        }
                    }
                    var sz = g.MeasureString(it.Text, font, PointF.Empty, format);
                    using (var tb = new SolidBrush(ink)) g.DrawString(it.Text, font, tb, new PointF(it.Bounds.X + 26 * s, it.Bounds.Y + (it.Bounds.Height - sz.Height) / 2f), format);
                }
            }
        }
    }

    sealed class ModernMenu : Form
    {
        public bool Light;
        public double ScaleFactor = 1.25;
        public Action OnMenuClosed;
        readonly ModernSubMenu subMenu = new ModernSubMenu();
        readonly System.Windows.Forms.Timer closeGuard = new System.Windows.Forms.Timer { Interval = 90 };
        readonly System.Windows.Forms.Timer subDelayTimer = new System.Windows.Forms.Timer { Interval = 240 };
        List<ModernMenuItem> items = new List<ModernMenuItem>();
        int hoverIndex = -1;
        int openSubIndex = -1;

        public ModernMenu()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            subMenu.OnItemInvoked = delegate { CloseAll(); };
            subMenu.OnHoverEnter = delegate { subDelayTimer.Stop(); };
            subDelayTimer.Tick += delegate {
                subDelayTimer.Stop();
                if (!Visible) return;
                if (subMenu.Visible && subMenu.Bounds.Contains(Cursor.Position)) return;
                if (hoverIndex >= 0 && hoverIndex < items.Count && items[hoverIndex].Children != null && items[hoverIndex].Children.Count > 0) {
                    if (openSubIndex != hoverIndex) {
                        openSubIndex = hoverIndex;
                        var r = items[hoverIndex].Bounds;
                        var work = Screen.FromPoint(Location).WorkingArea;
                        subMenu.ShowAt(new Point(Left + (int)r.Right, Top + (int)r.Top - 4), new Point(Left + (int)r.Left, Top + (int)r.Top - 4), work, items[hoverIndex].Children, Light, ScaleFactor);
                        Invalidate();
                    }
                } else if (openSubIndex != -1) {
                    openSubIndex = -1;
                    subMenu.Hide();
                    Invalidate();
                }
            };
            closeGuard.Tick += delegate {
                closeGuard.Stop();
                if (!Visible) return;
                var fg = Native.GetForegroundWindow();
                if (fg != Handle && fg != subMenu.Handle) CloseAll();
            };
            Deactivate += delegate { closeGuard.Start(); };
            MouseMove += delegate(object sender, MouseEventArgs e) {
                int next = HitIndex(e.Location);
                if (next != hoverIndex) {
                    hoverIndex = next;
                    Cursor = (next >= 0 && !items[next].IsSeparator && items[next].SectionHeader == null) ? Cursors.Hand : Cursors.Default;
                    if (openSubIndex != -1) {
                        if (next == openSubIndex) subDelayTimer.Stop();
                        else subDelayTimer.Start();
                    } else if (next >= 0 && items[next].Children != null && items[next].Children.Count > 0) {
                        openSubIndex = next;
                        var r = items[next].Bounds;
                        var work = Screen.FromPoint(Location).WorkingArea;
                        subMenu.ShowAt(new Point(Left + (int)r.Right, Top + (int)r.Top - 4), new Point(Left + (int)r.Left, Top + (int)r.Top - 4), work, items[next].Children, Light, ScaleFactor);
                    }
                    Invalidate();
                }
            };
            MouseLeave += delegate {
                if (openSubIndex == -1 && hoverIndex != -1) { hoverIndex = -1; Cursor = Cursors.Default; Invalidate(); }
            };
            MouseClick += delegate(object sender, MouseEventArgs e) {
                if (e.Button != MouseButtons.Left) return;
                int idx = HitIndex(e.Location);
                if (idx < 0 || idx >= items.Count) return;
                var it = items[idx];
                if (it.IsSeparator || it.SectionHeader != null) return;
                if (it.Children != null && it.Children.Count > 0) {
                    openSubIndex = idx;
                    var r = it.Bounds;
                    var work = Screen.FromPoint(Location).WorkingArea;
                    subMenu.ShowAt(new Point(Left + (int)r.Right, Top + (int)r.Top - 4), new Point(Left + (int)r.Left, Top + (int)r.Top - 4), work, it.Children, Light, ScaleFactor);
                    return;
                }
                if (it.OnClick != null) {
                    var cb = it.OnClick;
                    if (it.IsToggle) {
                        it.Checked = !it.Checked;
                        Invalidate();
                        cb();
                    } else {
                        CloseAll();
                        cb();
                    }
                }
            };
        }

        public bool IsAnyVisible { get { return Visible || subMenu.Visible; } }

        public void CloseAll()
        {
            closeGuard.Stop(); subDelayTimer.Stop();
            openSubIndex = -1; hoverIndex = -1;
            if (subMenu.Visible) subMenu.Hide();
            if (Visible) Hide();
            if (OnMenuClosed != null) OnMenuClosed();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            closeGuard.Dispose(); subDelayTimer.Dispose(); subMenu.Close(); subMenu.Dispose();
            base.OnFormClosed(e);
        }

        int HitIndex(Point pt)
        {
            for (int i = 0; i < items.Count; i++) {
                var it = items[i];
                if (!it.IsSeparator && it.SectionHeader == null && it.Bounds.Contains(pt)) return i;
            }
            return -1;
        }

        public void ShowAt(Point screenPt, Rectangle workArea, List<ModernMenuItem> nextItems, bool light, double scale)
        {
            Light = light;
            ScaleFactor = Math.Max(1.0, Math.Min(3.0, scale));
            items = nextItems ?? new List<ModernMenuItem>();
            hoverIndex = -1; openSubIndex = -1;
            subMenu.Hide();
            float s = (float)ScaleFactor;
            float pad = 7 * s, rowH = 32 * s, sepH = 9 * s, hdrH = 22 * s;
            int w = (int)Math.Ceiling(256 * s);
            float y = pad;
            foreach (var it in items) {
                if (it.IsSeparator) { it.Bounds = new RectangleF(pad, y, w - pad * 2, sepH); y += sepH; }
                else if (it.SectionHeader != null) { it.Bounds = new RectangleF(pad, y, w - pad * 2, hdrH); y += hdrH; }
                else { it.Bounds = new RectangleF(pad, y, w - pad * 2, rowH); y += rowH; }
            }
            int h = (int)Math.Ceiling(y + pad);
            int x = Math.Max(workArea.Left + 4, Math.Min(screenPt.X, workArea.Right - w - 4));
            int py = screenPt.Y + h <= workArea.Bottom - 4 ? screenPt.Y : Math.Max(workArea.Top + 4, screenPt.Y - h);
            Bounds = new Rectangle(x, py, w, h);
            using (var shape = BarDesign.Round(new RectangleF(0, 0, w, h), 14 * s)) {
                var prev = Region; Region = new Region(shape); if (prev != null) prev.Dispose();
            }
            if (!Visible) Show();
            Native.SetWindowPos(Handle, new IntPtr(-1), x, py, w, h, 0x0010);
            Native.SetForegroundWindow(Handle);
            Invalidate();
        }

        void DrawIcon(Graphics g, string icon, float x, float cy, float s, Color col)
        {
            using (var p = new Pen(col, Math.Max(1.4f, 1.4f * s))) {
                p.StartCap = p.EndCap = LineCap.Round; p.LineJoin = LineJoin.Round;
                float r = 5.5f * s;
                if (icon == "refresh") {
                    g.DrawArc(p, x, cy - r, r * 2, r * 2, 35, 285);
                } else if (icon == "bucket") {
                    g.DrawEllipse(p, x, cy - r, r * 2, r * 2);
                    g.DrawEllipse(p, x + 3 * s, cy - 2.5f * s, 5 * s, 5 * s);
                } else if (icon == "skin") {
                    using (var gp = BarDesign.Round(new RectangleF(x, cy - r, r * 2, r * 2), 3 * s)) g.DrawPath(p, gp);
                } else if (icon == "pet") {
                    g.DrawRectangle(p, x + 1 * s, cy - 4 * s, 9 * s, 7 * s);
                    g.DrawLine(p, x + 3.5f * s, cy + 3 * s, x + 3.5f * s, cy + 5.5f * s);
                    g.DrawLine(p, x + 7.5f * s, cy + 3 * s, x + 7.5f * s, cy + 5.5f * s);
                } else if (icon == "theme") {
                    g.DrawEllipse(p, x + 1 * s, cy - 4.5f * s, 9 * s, 9 * s);
                } else if (icon == "bell") {
                    g.DrawArc(p, x + 1.5f * s, cy - 5 * s, 8 * s, 8 * s, 180, 180);
                    g.DrawLine(p, x + 1 * s, cy + 3 * s, x + 10 * s, cy + 3 * s);
                } else if (icon == "power") {
                    g.DrawArc(p, x + 1 * s, cy - 4.5f * s, 9 * s, 9 * s, -55, 290);
                    g.DrawLine(p, x + 5.5f * s, cy - 6 * s, x + 5.5f * s, cy - 1 * s);
                } else if (icon == "eye") {
                    g.DrawEllipse(p, x, cy - 3.5f * s, 11 * s, 7 * s);
                } else if (icon == "reset") {
                    g.DrawArc(p, x + 1 * s, cy - 4.5f * s, 9 * s, 9 * s, 140, 260);
                } else if (icon == "info") {
                    g.DrawEllipse(p, x + 0.5f * s, cy - 5 * s, 10 * s, 10 * s);
                    g.DrawLine(p, x + 5.5f * s, cy - 1 * s, x + 5.5f * s, cy + 3 * s);
                } else if (icon == "exit") {
                    g.DrawLine(p, x + 2 * s, cy - 4.5f * s, x + 2 * s, cy + 4.5f * s);
                    g.DrawLine(p, x + 5 * s, cy, x + 11 * s, cy);
                    g.DrawLines(p, new[] { new PointF(x + 8.5f * s, cy - 2.5f * s), new PointF(x + 11 * s, cy), new PointF(x + 8.5f * s, cy + 2.5f * s) });
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            float s = (float)ScaleFactor;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            var bg = Light ? Color.FromArgb(252, 252, 254) : Color.FromArgb(34, 35, 40);
            var border = Light ? Color.FromArgb(214, 214, 218) : Color.FromArgb(68, 70, 78);
            var hoverBg = Light ? Color.FromArgb(236, 238, 243) : Color.FromArgb(52, 54, 62);
            var ink = Light ? Color.FromArgb(29, 29, 31) : Color.FromArgb(245, 245, 247);
            var muted = Light ? Color.FromArgb(124, 126, 134) : Color.FromArgb(148, 150, 158);
            var sepCol = Light ? Color.FromArgb(230, 232, 237) : Color.FromArgb(54, 56, 64);
            var pillBg = Light ? Color.FromArgb(232, 240, 254) : Color.FromArgb(48, 62, 86);
            var pillFg = Light ? Color.FromArgb(37, 99, 235) : Color.FromArgb(147, 197, 253);
            var danger = Light ? Color.FromArgb(220, 53, 69) : Color.FromArgb(255, 92, 88);
            var toggleOn = Light ? Color.FromArgb(52, 199, 89) : Color.FromArgb(59, 130, 246);
            var toggleOff = Light ? Color.FromArgb(210, 212, 218) : Color.FromArgb(72, 74, 84);

            g.Clear(bg);
            using (var shape = BarDesign.Round(new RectangleF(.5f, .5f, Width - 1f, Height - 1f), 14 * s))
            using (var bp = new Pen(border, Math.Max(1f, s))) g.DrawPath(bp, shape);

            using (var font = new Font("Microsoft YaHei UI", 13f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var smallFont = new Font("Microsoft YaHei UI", 11f * s, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone()) {
                format.FormatFlags |= StringFormatFlags.NoWrap;
                for (int i = 0; i < items.Count; i++) {
                    var it = items[i];
                    if (it.IsSeparator) {
                        float sy = it.Bounds.Y + it.Bounds.Height / 2f;
                        using (var sp = new Pen(sepCol, 1f)) g.DrawLine(sp, it.Bounds.X + 8 * s, sy, it.Bounds.Right - 8 * s, sy);
                        continue;
                    }
                    if (it.SectionHeader != null) {
                        var hsz = g.MeasureString(it.SectionHeader, smallFont, PointF.Empty, format);
                        using (var hb = new SolidBrush(muted)) g.DrawString(it.SectionHeader, smallFont, hb, new PointF(it.Bounds.X + 10 * s, it.Bounds.Y + (it.Bounds.Height - hsz.Height) / 2f + 1 * s), format);
                        continue;
                    }
                    if (i == hoverIndex || i == openSubIndex) {
                        using (var hp = BarDesign.Round(it.Bounds, 7 * s))
                        using (var hb = new SolidBrush(hoverBg)) g.FillPath(hb, hp);
                    }
                    Color textCol = it.Danger ? danger : ink;
                    Color iconCol = it.Danger ? danger : muted;
                    float cy = it.Bounds.Y + it.Bounds.Height / 2f;
                    if (!String.IsNullOrEmpty(it.Icon)) DrawIcon(g, it.Icon, it.Bounds.X + 11 * s, cy, s, iconCol);

                    var sz = g.MeasureString(it.Text, font, PointF.Empty, format);
                    using (var tb = new SolidBrush(textCol)) g.DrawString(it.Text, font, tb, new PointF(it.Bounds.X + 30 * s, it.Bounds.Y + (it.Bounds.Height - sz.Height) / 2f), format);

                    if (it.IsToggle) {
                        float tw = 30 * s, th = 17 * s;
                        float tx = it.Bounds.Right - tw - 10 * s, ty = cy - th / 2f;
                        using (var tp = BarDesign.Round(new RectangleF(tx, ty, tw, th), th / 2f))
                        using (var tb = new SolidBrush(it.Checked ? toggleOn : toggleOff)) g.FillPath(tb, tp);
                        float ks = th - 4 * s;
                        float kx = it.Checked ? (tx + tw - ks - 2 * s) : (tx + 2 * s);
                        using (var kb = new SolidBrush(Color.White)) g.FillEllipse(kb, kx, ty + 2 * s, ks, ks);
                    } else {
                        float rightX = it.Bounds.Right - 10 * s;
                        if (it.Children != null && it.Children.Count > 0) {
                            using (var ap = new Pen(muted, Math.Max(1.4f, 1.4f * s))) {
                                ap.StartCap = ap.EndCap = LineCap.Round; ap.LineJoin = LineJoin.Round;
                                g.DrawLines(ap, new[] { new PointF(rightX - 4 * s, cy - 3.5f * s), new PointF(rightX, cy), new PointF(rightX - 4 * s, cy + 3.5f * s) });
                            }
                            rightX -= 12 * s;
                        }
                        if (!String.IsNullOrEmpty(it.Badge)) {
                            var bsz = g.MeasureString(it.Badge, smallFont, PointF.Empty, format);
                            float bw = bsz.Width + 12 * s, bh = 19 * s;
                            float bx = rightX - bw, by = cy - bh / 2f;
                            using (var bp = BarDesign.Round(new RectangleF(bx, by, bw, bh), bh / 2f))
                            using (var bb = new SolidBrush(pillBg)) g.FillPath(bb, bp);
                            using (var btb = new SolidBrush(pillFg)) g.DrawString(it.Badge, smallFont, btb, new PointF(bx + 6 * s, by + (bh - bsz.Height) / 2f), format);
                        }
                    }
                }
            }
        }
    }

    sealed class HoverCard : Form
    {
        double scale = 1;
        Color surface = Color.FromArgb(249, 249, 249);
        List<QuotaWindow> windows = new List<QuotaWindow>();
        string bucket = "codex";
        string status = "";
        bool stale;
        bool refreshHovered;
        RectangleF refreshRect;
        public Action OnRefresh;
        public Action OnHoverLeave;
        public HoverCard()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            MouseMove += delegate(object s, MouseEventArgs e) {
                bool next = refreshRect.Contains(e.Location);
                if (next != refreshHovered) { refreshHovered = next; Cursor = next ? Cursors.Hand : Cursors.Default; Invalidate(); }
            };
            MouseLeave += delegate {
                if (refreshHovered) { refreshHovered = false; Cursor = Cursors.Default; Invalidate(); }
                if (OnHoverLeave != null) OnHoverLeave();
            };
            MouseClick += delegate(object s, MouseEventArgs e) {
                if (e.Button == MouseButtons.Left && refreshRect.Contains(e.Location) && OnRefresh != null) OnRefresh();
            };
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x00000080; return p; } }
        public void ShowAt(Rectangle anchorBounds, Rectangle workArea, double nextScale, Color nextSurface, List<QuotaWindow> nextWindows, string nextBucket, string nextStatus, bool nextStale)
        {
            scale = nextScale; surface = nextSurface; windows = nextWindows ?? new List<QuotaWindow>();
            bucket = nextBucket; status = nextStatus; stale = nextStale;
            var size = BarDesign.CardSize(scale, windows);
            int gap = (int)Math.Round(6 * scale);
            int x = anchorBounds.Left + (anchorBounds.Width - size.Width) / 2;
            x = Math.Max(workArea.Left, Math.Min(x, workArea.Right - size.Width));
            int y = anchorBounds.Top - size.Height - gap;
            if (y < workArea.Top) y = Math.Min(workArea.Bottom - size.Height, anchorBounds.Bottom + gap);
            var nextBounds = new Rectangle(x, y, size.Width, size.Height);
            if (Bounds != nextBounds) {
                Bounds = nextBounds;
                using (var shape = BarDesign.Round(new RectangleF(0, 0, size.Width, size.Height), (float)(13 * scale))) {
                    var previous = Region; Region = new Region(shape); if (previous != null) previous.Dispose();
                }
            }
            if (!Visible) Show();
            Native.SetWindowPos(Handle, new IntPtr(-1), x, y, size.Width, size.Height, 0x0010);
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            refreshRect = BarDesign.DrawCard(e.Graphics, Size, scale, surface, windows, bucket, status, stale, refreshHovered);
        }
    }

    sealed class Bar : Form
    {
        readonly Settings settings = Settings.Load();
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ModernMenu menu = new ModernMenu();
        readonly ToolTip tooltip = new ToolTip { AutoPopDelay = 20000 };
        readonly System.Windows.Forms.Timer tracker = new System.Windows.Forms.Timer { Interval = 250 };
        readonly System.Windows.Forms.Timer refresh = new System.Windows.Forms.Timer { Interval = 60000 };
        readonly System.Windows.Forms.Timer hoverDelay = new System.Windows.Forms.Timer { Interval = 260 };
        readonly System.Windows.Forms.Timer petTimer = new System.Windows.Forms.Timer { Interval = 220 };
        readonly HoverCard hoverCard = new HoverCard();
        AppServer server;
        readonly AnchorReader anchorReader=new AnchorReader();
        QuotaSnapshot snapshot;
        IntPtr target;
        ComposerAnchor composerAnchor;
        Rectangle lastOwner;
        int lastDpi;
        DateTime anchorValidated = DateTime.MinValue;
        int detailLevel = 2;
        Rectangle currentSlot;
        DateTime anchorChecked = DateTime.MinValue;
        DateTime lastWindowSearch = DateTime.MinValue;
        bool anchorBusy, refreshing, paused, dragging, closing;
        string status = "正在读取 Codex 额度…";
        string error;
        Point dragStart, formStart;
        double scale = 1;
        bool light;
        bool hovered;
        Color surface;
        DateTime surfaceChecked = DateTime.MinValue;
        DateTime stateWritten = DateTime.MinValue;
        long countdownMinute = -1;
        string lastRenderKey;
        string lastRegionSkin;
        int petFrame;
        DateTime signUntil = DateTime.Now.AddSeconds(6);
        DateTime nextAutoSign = DateTime.Now.AddSeconds(26);
        DateTime reactUntil = DateTime.MinValue;
        string lastPercentKey;
        string lastStageRegionKey;
        readonly Dictionary<string, double> lastWindowRemaining = new Dictionary<string, double>();
        readonly Random petRng = new Random();
        readonly PetActor[] pets = new[] {
            new PetActor { Kind = 0, X = 120, TargetX = 120, PauseTicks = 6, AnimOffset = 0 },
            new PetActor { Kind = 1, X = 220, TargetX = 220, PauseTicks = 10, AnimOffset = 2 },
            new PetActor { Kind = 2, X = 320, TargetX = 320, PauseTicks = 14, AnimOffset = 4 }
        };
        bool petsInitialized;
        public Bar()
        {
            Text = "Codex 额度条"; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true;
            AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true; Size = new Size(340, 26);
            Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Regular, GraphicsUnit.Pixel);
            try { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")) light = Convert.ToInt32(k.GetValue("AppsUseLightTheme", 0)) == 1; } catch { }
            surface = light ? Color.FromArgb(249,249,249) : Color.FromArgb(33,33,33);
            settings.Save();
            menu.OnMenuClosed = delegate { BeginInvoke((Action)delegate { if (!closing) { Track(); Invalidate(); } }); };
            tray.Icon = SystemIcons.Information; tray.Text = "Codex 额度条：正在连接"; tray.Visible = true;
            tray.MouseUp += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Right) OpenMenu(Cursor.Position);
            };
            tray.DoubleClick += async delegate { paused = false; await RefreshQuota(); Track(); };
            tracker.Tick += delegate { Track(); };
            refresh.Tick += async delegate { if(Native.IsCodex(target)) await RefreshQuota(); };
            hoverCard.OnRefresh = async delegate { await RefreshQuota(); SyncHoverCard(); };
            hoverCard.OnHoverLeave = delegate { hoverDelay.Start(); };
            hoverDelay.Tick += delegate {
                hoverDelay.Stop();
                if (!Bounds.Contains(Cursor.Position) && (!hoverCard.Visible || !hoverCard.Bounds.Contains(Cursor.Position))) hoverCard.Hide();
            };
            MouseEnter += delegate { if (menu.IsAnyVisible) return; hovered = true; hoverDelay.Stop(); if (BarDesign.IsPetStageSkin(settings.Skin)) signUntil = DateTime.Now.AddSeconds(6); if (BarDesign.SupportsHoverCard(settings.Skin)) SyncHoverCard(); Invalidate(); };
            MouseLeave += delegate { hovered = false; if (hoverCard.Visible) hoverDelay.Start(); Invalidate(); };
            petTimer.Tick += delegate {
                if (!Visible || closing || menu.IsAnyVisible || !BarDesign.IsPetSkin(settings.Skin)) return;
                petFrame = (petFrame + 1) % 240;
                if (BarDesign.IsPetStageSkin(settings.Skin)) {
                    var now = DateTime.Now;
                    if (now >= nextAutoSign) {
                        signUntil = now.AddSeconds(6);
                        nextAutoSign = now.AddSeconds(26);
                    }
                    bool showSign = hovered || now < signUntil;
                    bool excited = now < reactUntil;
                    var quotaWins = snapshot == null ? new List<QuotaWindow>() : snapshot.Windows(settings.Bucket);
                    var pw = BarDesign.PrimaryPetWindow(quotaWins);
                    int tier = Stale ? 2 : PixelMascots.HungerTier(pw != null ? pw.Remaining : null);
                    int holderKind = settings.PetMascot == "whale" ? 0 : (settings.PetMascot == "cat" ? 2 : 1);
                    float logicalW = (float)(Width / Math.Max(0.75, scale));
                    float maxX = Math.Max(40f, logicalW - 44f);
                    bool anyMoved = false;
                    foreach (var p in pets) {
                        float prevX = p.X;
                        p.Step(petRng, maxX, showSign && p.Kind == holderKind, tier == 3);
                        if (Math.Abs(p.X - prevX) > 0.01f) anyMoved = true;
                    }
                    string rKey = tier + ":" + showSign + ":" + excited + ":" + holderKind + ":" + (anyMoved ? petFrame.ToString() : "idle");
                    if (anyMoved || rKey != lastStageRegionKey) {
                        lastStageRegionKey = rKey;
                        UpdatePetStageRegion(quotaWins, showSign, excited);
                    }
                }
                Invalidate();
            };
            MouseDown += delegate(object sender, MouseEventArgs e) {
                if (e.Button == MouseButtons.Right) { OpenMenu(Cursor.Position); return; }
                if (e.Button != MouseButtons.Left) return;
                if (!BarDesign.IsPetStageSkin(settings.Skin) && e.X > Width - 18*scale) { OpenMenu(PointToScreen(new Point(Width - (int)(18*scale), Height))); return; }
                dragging = true; Capture = true; dragStart = Cursor.Position; formStart = Location;
            };
            MouseMove += delegate { if (dragging) Location = new Point(formStart.X + Cursor.Position.X - dragStart.X, formStart.Y + Cursor.Position.Y - dragStart.Y); };
            MouseUp += delegate {
                if (!dragging) return; dragging = false; Capture = false;
                if (Math.Abs(Cursor.Position.X-dragStart.X) + Math.Abs(Cursor.Position.Y-dragStart.Y) < 4) {
                    if (BarDesign.IsPetSkin(settings.Skin)) {
                        reactUntil = DateTime.Now.AddSeconds(2);
                        signUntil = DateTime.Now.AddSeconds(6);
                        Invalidate();
                    }
                    return;
                }
                if(!currentSlot.IsEmpty) {
                    if (BarDesign.IsPetStageSkin(settings.Skin)) {
                        settings.StageOffsetX = (Left-currentSlot.Left)/scale;
                        settings.StageOffsetY = (Top-currentSlot.Top-(currentSlot.Height-Height)/2.0)/scale;
                        settings.StageCustomPosition = true;
                    } else {
                        settings.AnchorOffsetX = (Left-currentSlot.Left)/scale;
                        settings.AnchorOffsetY = (Top-currentSlot.Top-(currentSlot.Height-Height)/2.0)/scale;
                        settings.CustomPosition = true;
                    }
                    settings.Save(); Track();
                }
            };
            Shown += delegate { Hide(); tracker.Start(); refresh.Start(); petTimer.Start(); Program.LogLifecycle("watcher-ready"); Track(); };
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x00000080; return p; } }
        async Task RefreshQuota()
        {
            if (refreshing || closing) return; refreshing = true;
            try {
                if (server == null) {
                    var path = Program.FindCodex(); if (path == null) throw new IOException("未找到 Codex，请先安装或启动 Codex");
                    server = new AppServer(); await server.Connect(path);
                }
                snapshot = await server.Read(); error = null;
                settings.Bucket = snapshot.Choose(settings.Bucket);
                status = snapshot.Line(settings.Bucket); UpdateBuckets();
                var wins = snapshot.Windows(settings.Bucket);
                var pw = BarDesign.PrimaryPetWindow(wins);
                string pKey = pw != null && pw.Remaining.HasValue ? pw.Remaining.Value.ToString("0.#") : "none";
                if (lastPercentKey != pKey) { lastPercentKey = pKey; signUntil = DateTime.Now.AddSeconds(6); }
                foreach (var w in wins) {
                    if (!w.Remaining.HasValue) continue;
                    double prev;
                    if (settings.NotifyAlerts && lastWindowRemaining.TryGetValue(w.Label, out prev)) {
                        if (prev > 20 && w.Remaining.Value <= 20)
                            tray.ShowBalloonTip(5000, "Codex 额度提醒", w.Label + "仅剩 " + w.Remaining.Value.ToString("0.#") + "%，注意控制节奏。", ToolTipIcon.Warning);
                        else if (prev <= 50 && w.Remaining.Value >= 99)
                            tray.ShowBalloonTip(4000, "Codex 额度已重置", w.Label + "已恢复至 " + w.Remaining.Value.ToString("0.#") + "%。", ToolTipIcon.Info);
                    }
                    lastWindowRemaining[w.Label] = w.Remaining.Value;
                }
            } catch (Exception e) {
                error = e is TimeoutException ? "连接超时" : "额度连接失败，请确认 Codex 已登录";
                if (snapshot == null) status = error + "（右键重试）";
                if (server != null) { server.Dispose(); server = null; }
            } finally { refreshing = false; if (!closing) { UpdateText(); Invalidate(); Track(); } }
        }
        string SkinShortName(string skin)
        {
            if (skin == "petstage") return "像素桌宠";
            if (skin == "petbar") return "举牌条";
            if (skin == "dualreset") return "双额度";
            if (skin == "classic") return "极简";
            if (skin == "apple") return "胶囊";
            return "灵动卡";
        }
        string ThemeShortName(string theme)
        {
            if (theme == "dark") return "深色";
            if (theme == "light") return "浅色";
            return "自动";
        }
        string MascotShortName(string mascot)
        {
            if (mascot == "cat") return "紫猫";
            if (mascot == "whale") return "蓝鲸";
            return "Clawd";
        }
        void OpenMenu(Point screenPt)
        {
            hoverCard.Hide();
            var list = new List<ModernMenuItem>();
            list.Add(new ModernMenuItem { Text = "立即刷新", Icon = "refresh", OnClick = delegate { var _ = RefreshQuota(); } });

            var bucketChildren = new List<ModernMenuItem>();
            if (snapshot != null) {
                foreach (var key in snapshot.Buckets.Keys) {
                    var id = key;
                    var name = Convert.ToString(Json.Get(snapshot.Buckets[key], "limitName"));
                    bucketChildren.Add(new ModernMenuItem {
                        Text = String.IsNullOrEmpty(name) ? key : name,
                        Checked = id == settings.Bucket,
                        OnClick = delegate { settings.Bucket = id; settings.Save(); status = snapshot.Line(id); UpdateText(); Invalidate(); }
                    });
                }
            }
            list.Add(new ModernMenuItem { Text = "选择额度类型", Icon = "bucket", Badge = settings.Bucket ?? "codex", Children = bucketChildren });

            list.Add(new ModernMenuItem { SectionHeader = "显示设置" });
            var skinChildren = new List<ModernMenuItem>();
            foreach (var choice in new[] { new[] {"petstage", "像素桌宠（输入框边缘）"}, new[] {"petbar", "像素宠物举牌条"}, new[] {"dualreset", "双额度与重置点"}, new[] {"classic", "经典极简"}, new[] {"apple", "苹果胶囊"}, new[] {"island", "苹果灵动卡片"} }) {
                var key = choice[0];
                skinChildren.Add(new ModernMenuItem {
                    Text = choice[1], Checked = settings.Skin == key,
                    OnClick = delegate {
                        settings.Skin = key; settings.Save(); surfaceChecked = DateTime.MinValue;
                        if (!BarDesign.SupportsHoverCard(settings.Skin)) hoverCard.Hide();
                        if (BarDesign.IsPetStageSkin(settings.Skin)) { signUntil = DateTime.Now.AddSeconds(6); nextAutoSign = DateTime.Now.AddSeconds(26); }
                        Track(); Invalidate();
                    }
                });
            }
            list.Add(new ModernMenuItem { Text = "皮肤", Icon = "skin", Badge = SkinShortName(settings.Skin), Children = skinChildren });

            var mascotChildren = new List<ModernMenuItem>();
            foreach (var choice in new[] { new[] {"clawd", "Clawd（橘色方块）"}, new[] {"cat", "紫猫（Cat）"}, new[] {"whale", "蓝鲸（Whale）"} }) {
                var key = choice[0];
                mascotChildren.Add(new ModernMenuItem {
                    Text = choice[1], Checked = settings.PetMascot == key,
                    OnClick = delegate {
                        settings.PetMascot = key; settings.Save(); lastStageRegionKey = null;
                        signUntil = DateTime.Now.AddSeconds(6);
                        Track(); Invalidate();
                    }
                });
            }
            list.Add(new ModernMenuItem { Text = "举牌宠物", Icon = "pet", Badge = MascotShortName(settings.PetMascot), Children = mascotChildren });

            var themeChildren = new List<ModernMenuItem>();
            foreach (var choice in new[] { new[] {"auto", "融入 Codex 背景"}, new[] {"dark", "深色"}, new[] {"light", "浅色"} }) {
                var key = choice[0];
                themeChildren.Add(new ModernMenuItem {
                    Text = choice[1], Checked = settings.Theme == key,
                    OnClick = delegate { settings.Theme = key; settings.Save(); surfaceChecked = DateTime.MinValue; Track(); Invalidate(); }
                });
            }
            list.Add(new ModernMenuItem { Text = "外观", Icon = "theme", Badge = ThemeShortName(settings.Theme), Children = themeChildren });

            list.Add(new ModernMenuItem { SectionHeader = "系统" });
            list.Add(new ModernMenuItem { Text = "低额度与重置提醒", Icon = "bell", IsToggle = true, Checked = settings.NotifyAlerts, OnClick = delegate { settings.NotifyAlerts = !settings.NotifyAlerts; settings.Save(); } });
            list.Add(new ModernMenuItem { Text = "随 Windows 登录启动", Icon = "power", IsToggle = true, Checked = AutoStart.Enabled, OnClick = delegate {
                try { AutoStart.Set(!AutoStart.Enabled); }
                catch(Exception) { tray.ShowBalloonTip(5000,"Codex 额度条","自动启动设置失败，请稍后重试。",ToolTipIcon.Warning); }
            } });
            list.Add(new ModernMenuItem { Text = "暂时隐藏", Icon = "eye", IsToggle = true, Checked = paused, OnClick = delegate { paused = !paused; Track(); } });
            list.Add(new ModernMenuItem { Text = "恢复默认位置", Icon = "reset", OnClick = delegate {
                settings.CustomPosition = false; settings.AnchorOffsetX = settings.AnchorOffsetY = 0;
                settings.StageCustomPosition = false; settings.StageOffsetX = settings.StageOffsetY = 0;
                settings.Save(); Track();
            } });
            list.Add(new ModernMenuItem { Text = "打开说明", Icon = "info", OnClick = delegate { Process.Start(new ProcessStartInfo(Path.Combine(Program.Root, "使用说明.md")) { UseShellExecute = true }); } });
            list.Add(new ModernMenuItem { IsSeparator = true });
            list.Add(new ModernMenuItem { Text = "退出额度条", Icon = "exit", Danger = true, OnClick = delegate { Close(); } });

            var work = Screen.FromPoint(screenPt).WorkingArea;
            menu.ShowAt(screenPt, work, list, BarDesign.IsLight(surface), Math.Max(1.1, scale));
        }
        void UpdateBuckets()
        {
        }
        bool Stale { get { return snapshot != null && (error != null || DateTime.Now - snapshot.Updated > TimeSpan.FromMinutes(3)); } }
        string Display { get { return status + (Stale ? "  ·  数据待更新" : ""); } }
        void UpdateText()
        {
            var detail = Display;
            if (snapshot != null) {
                detail += "\n" + (settings.Bucket ?? "Codex") + " · 上次读取 " + snapshot.Updated.ToString("HH:mm:ss");
                foreach (var w in snapshot.Windows(settings.Bucket)) if (w.ResetText != null) detail += "\n" + w.Label + "：" + w.Countdown(DateTime.UtcNow) + " · " + w.ResetText + "（北京时间）";
            }
            if (error != null) detail += "\n" + error;
            tooltip.SetToolTip(this, detail + "\n左键拖动调整位置；右键设置；每分钟刷新");
            var text = "Codex · " + Display; tray.Text = text.Length > 63 ? text.Substring(0, 63) : text;
        }
        void Track()
        {
            if (Program.StopSignal != null && Program.StopSignal.WaitOne(0)) { Close(); return; }
            long minute = DateTime.UtcNow.Ticks / TimeSpan.TicksPerMinute;
            if (countdownMinute != minute) { countdownMinute = minute; UpdateText(); Invalidate(); }
            if (Program.DebugState && DateTime.Now - stateWritten > TimeSpan.FromSeconds(1)) {
                stateWritten = DateTime.Now;
                try { File.WriteAllText(Path.Combine(Program.Root, "runtime-state.json"), Json.Encode(new { running = true,
                    pid = Process.GetCurrentProcess().Id, handle = Handle.ToInt64(), target = target.ToInt64(), foreground = Native.GetForegroundWindow().ToInt64(), targetFound = target != IntPtr.Zero, visible = Visible,
                    paused = paused, dragging = dragging, anchorBusy = anchorBusy, anchorResult = anchorReader.LastResult, anchorChecked = anchorChecked.ToString("o"), anchorValidated = anchorValidated.ToString("o"),
                    inputLocated = composerAnchor != null && composerAnchor.Valid, detailLevel = detailLevel,
                    slot = new { x = currentSlot.Left, y = currentSlot.Top, width = currentSlot.Width, height = currentSlot.Height },
                    bounds = new { x = Left, y = Top, width = Width, height = Height },
                    display = Display, theme = settings.Theme, background = ColorTranslator.ToHtml(surface), updatedAt = stateWritten.ToString("s") }), Encoding.UTF8); } catch { }
                var renderKey = Display + ":" + Size + ":" + surface + ":" + countdownMinute + ":" + Visible + ":" + detailLevel + ":" + settings.Skin;
                if (snapshot != null && renderKey != lastRenderKey) {
                    // Render our own component even while the user is in another app; never steal focus.
                    var previewScale = Visible ? scale : 1.75;
                    var previewBackground = Visible ? surface : Color.FromArgb(43,43,43);
                    var previewWindows = snapshot.Windows(settings.Bucket);
                    var previewSize = BarDesign.IsPetStageSkin(settings.Skin)
                        ? BarDesign.PetStageSize(previewScale)
                        : new Size(BarDesign.Layout(null, Size.Empty, previewScale, previewBackground, false, previewWindows, status, Stale, detailLevel, settings.Skin), (int)((BarDesign.IsPetBarSkin(settings.Skin) ? 30 : 26) * previewScale));
                    try { using (var bitmap = new Bitmap(previewSize.Width, previewSize.Height)) {
                        using(var graphics = Graphics.FromImage(bitmap)) BarDesign.Layout(graphics, previewSize, previewScale, previewBackground, false, previewWindows, status, Stale, detailLevel, settings.Skin, true, petFrame);
                        bitmap.Save(Path.Combine(Program.Root, "额度条预览.png"), System.Drawing.Imaging.ImageFormat.Png);
                        lastRenderKey = renderKey;
                    }} catch { }
                }
            }
            if (closing || dragging || menu.IsAnyVisible) return;
            var foreground = Native.GetForegroundWindow();
            if (Native.IsCodex(foreground) && target != foreground) SetTarget(foreground);
            if (!Native.IsCodex(target) && DateTime.Now - lastWindowSearch > TimeSpan.FromSeconds(2)) {
                lastWindowSearch = DateTime.Now; SetTarget(Native.Windows().FirstOrDefault());
            }
            if(target==IntPtr.Zero && !refreshing && server!=null) { ReleaseServer(); }
            if (target == IntPtr.Zero || paused || Native.IsIconic(target) || (foreground != target && foreground != Handle && foreground != hoverCard.Handle && !menu.IsAnyVisible)) { if (Visible) Hide(); hoverCard.Hide(); return; }
            Native.Rect nativeRect; if (!Native.GetWindowRect(target, out nativeRect)) { Hide(); return; }
            var rect = nativeRect.ToRectangle(); if (rect.Width < 250 || rect.Height < 200) { Hide(); return; }
            var dpi = Native.Dpi(target);
            if(lastOwner.Size!=rect.Size || lastDpi!=dpi) {
                composerAnchor=null; currentSlot=Rectangle.Empty; anchorChecked=DateTime.MinValue;
                if(Visible) Hide();
            }
            lastOwner=rect; lastDpi=dpi;
            if(!anchorBusy && DateTime.Now-anchorChecked>TimeSpan.FromMilliseconds(600)) ReadAnchor(target);
            if(composerAnchor==null || !composerAnchor.Valid || !composerAnchor.Matches(rect,dpi) || DateTime.Now-anchorValidated>TimeSpan.FromSeconds(6)) { if(Visible) Hide(); return; }
            currentSlot=Rectangle.Intersect(composerAnchor.SlotAt(rect),rect);
            currentSlot=Rectangle.Intersect(currentSlot,Screen.FromHandle(target).WorkingArea);
            if(currentSlot.IsEmpty) { Hide(); return; }
            // Toolbar geometry also responds to the app's zoom, unlike monitor DPI alone.
            scale = Math.Max(0.75,Math.Min(3,composerAnchor.Slot.Height/28.0));
            bool isPetStage = BarDesign.IsPetStageSkin(settings.Skin);
            int height = isPetStage ? BarDesign.PetStageSize(scale).Height : (int)((BarDesign.IsPetBarSkin(settings.Skin) ? 30 : 26) * scale);
            using (var font = new Font("Microsoft YaHei UI", (float)(12 * scale), FontStyle.Regular, GraphicsUnit.Pixel)) {
                if (Math.Abs(Font.Size - font.Size) > 0.1) { var old = Font; Font = (Font)font.Clone(); old.Dispose(); }
            }
            var quotaWindows = snapshot == null ? new List<QuotaWindow>() : snapshot.Windows(settings.Bucket);
            var ownerArea = Rectangle.Intersect(rect, Screen.FromHandle(target).WorkingArea);
            int width = 0, x = 0, y = 0, previousDetail = detailLevel;
            if (isPetStage) {
                var stageSize = BarDesign.PetStageSize(scale);
                var editor = composerAnchor.EditorAt(rect);
                width = Math.Min(ownerArea.Width, Math.Max(stageSize.Width, editor.Width));
                height = stageSize.Height;
                if (!petsInitialized) {
                    petsInitialized = true;
                    float logicalW = (float)(width / Math.Max(0.75, scale));
                    pets[0].X = pets[0].TargetX = Math.Max(12f, logicalW - 190f);
                    pets[1].X = pets[1].TargetX = Math.Max(68f, logicalW - 130f);
                    pets[2].X = pets[2].TargetX = Math.Max(124f, logicalW - 70f);
                }
                int defaultX = editor.Left;
                int defaultY = editor.Top - height + (int)Math.Round(2 * scale);
                if (settings.StageCustomPosition) {
                    x = currentSlot.Left + (int)Math.Round(settings.StageOffsetX * scale);
                    y = currentSlot.Top + (currentSlot.Height - height) / 2 + (int)Math.Round(settings.StageOffsetY * scale);
                } else {
                    x = defaultX; y = defaultY;
                }
                x = Math.Max(ownerArea.Left, Math.Min(x, Math.Max(ownerArea.Left, ownerArea.Right - width)));
                y = Math.Max(ownerArea.Top, Math.Min(y, Math.Max(ownerArea.Top, ownerArea.Bottom - height)));
            } else {
                int customY = currentSlot.Top + (currentSlot.Height - height) / 2 + (int)Math.Round(settings.AnchorOffsetY * scale);
                bool inRow = !settings.CustomPosition || (customY < currentSlot.Bottom && customY + height > currentSlot.Top);
                int rightLimit = currentSlot.Right - (int)Math.Round(12 * scale);
                int leftStart = settings.CustomPosition ? Math.Max(ownerArea.Left, currentSlot.Left + (int)Math.Round(settings.AnchorOffsetX * scale)) : currentSlot.Left;
                int maxWidth = inRow ? Math.Max(80, rightLimit - leftStart) : Math.Max(80, ownerArea.Width - (int)Math.Round(16 * scale));
                for(detailLevel=2;detailLevel>=0;detailLevel--) {
                    width=BarDesign.Layout(null,Size.Empty,scale,surface,false,quotaWindows,status,Stale,detailLevel,settings.Skin);
                    if(width<=maxWidth) break;
                }
                if(detailLevel<0) { Hide(); return; }
                var placement = !settings.CustomPosition
                    ? QuotaPlacement.Fit(currentSlot, new Size(width, height), scale, 0, 0)
                    : QuotaPlacement.PlaceCustom(ownerArea, currentSlot, new Size(width, height), scale, settings.AnchorOffsetX, settings.AnchorOffsetY);
                if(placement.IsEmpty) { Hide(); return; }
                x=placement.Left; y=placement.Top;
                if (inRow) x = Math.Min(x, Math.Max(ownerArea.Left, rightLimit - width));
                if(previousDetail!=detailLevel) Invalidate();
            }
            var nextBounds = new Rectangle(x, y, width, height);
            if (Bounds != nextBounds || lastRegionSkin != settings.Skin) {
                Bounds = nextBounds; lastRegionSkin = settings.Skin;
                if (isPetStage) {
                    lastStageRegionKey = null;
                    UpdatePetStageRegion(quotaWindows, hovered || DateTime.Now < signUntil, DateTime.Now < reactUntil);
                } else {
                    float corner = (BarDesign.IsAppleSkin(settings.Skin) || BarDesign.IsPetBarSkin(settings.Skin)) ? Math.Max(4f, height / 2f) : (float)(7 * scale);
                    using (var shape = BarDesign.Round(new RectangleF(0,0,width,height), corner)) {
                        var previous = Region; Region = new Region(shape); if (previous != null) previous.Dispose();
                    }
                }
            }
            if (DateTime.Now - surfaceChecked > TimeSpan.FromSeconds(2)) {
                surfaceChecked = DateTime.Now;
                Color next = surface;
                if (settings.Theme == "dark") next = Color.FromArgb(33,33,33);
                else if (settings.Theme == "light") next = Color.FromArgb(249,249,249);
                else if (foreground == target && !menu.IsAnyVisible) next = Native.SurfaceColor(target, Bounds, rect) ?? surface;
                if (next != surface) { surface = next; Invalidate(); }
            }
            // An independent watcher has no owner to keep it above Codex. HWND_TOP can remain
            // behind the foreground app; promote only while our foreground guard allows showing.
            if (!Visible) Show(); Native.SetWindowPos(Handle, new IntPtr(-1), x, y, width, height, 0x0010);
            if (hoverCard.Visible) SyncHoverCard();
        }
        void UpdatePetStageRegion(List<QuotaWindow> quotaWins, bool showSign, bool excited)
        {
            using (var path = new GraphicsPath(FillMode.Winding)) {
                BarDesign.DrawPetStage(null, Size, scale, quotaWins, status, Stale, showSign, petFrame, pets, path, settings.PetMascot, excited);
                var previous = Region;
                Region = path.PointCount > 0 ? new Region(path) : null;
                if (previous != null) previous.Dispose();
            }
        }
        void SyncHoverCard()
        {
            if (closing || dragging || !Visible || !BarDesign.SupportsHoverCard(settings.Skin) || target == IntPtr.Zero) { hoverCard.Hide(); return; }
            var work = Screen.FromHandle(target).WorkingArea;
            var list = snapshot == null ? new List<QuotaWindow>() : snapshot.Windows(settings.Bucket);
            hoverCard.ShowAt(Bounds, work, scale, surface, list, settings.Bucket, status, Stale);
        }
        void SetTarget(IntPtr window)
        {
            bool changed = target != window;
            target = window; composerAnchor = null; currentSlot = Rectangle.Empty; anchorChecked = DateTime.MinValue;
            lastOwner=Rectangle.Empty; lastDpi=0;
            // Keep the watcher alive when Codex closes; an owned native window can be destroyed with its owner.
            Native.Owner(Handle, IntPtr.Zero);
            if(changed && window!=IntPtr.Zero) { var pendingRefresh=RefreshQuota(); }
        }
        async void ReadAnchor(IntPtr window)
        {
            anchorBusy = true; anchorChecked = DateTime.Now;
            try {
                // The accessibility provider can stall; never block the UI or queue more probes.
                var found = await anchorReader.Read(window);
                if (closing || target != window) return;
                Native.Rect wr;
                if (found!=null && Native.GetWindowRect(window, out wr) && found.Matches(wr.ToRectangle(),Native.Dpi(window))) {
                    if(composerAnchor==null || composerAnchor.Slot!=found.Slot) surfaceChecked=DateTime.MinValue;
                    composerAnchor=found; anchorValidated=DateTime.Now;
                }
            } finally { anchorBusy = false; }
            if(!closing) Track();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var now = DateTime.Now;
            bool showSign = hovered || now < signUntil;
            bool excited = now < reactUntil;
            BarDesign.Layout(e.Graphics, Size, scale, surface, hovered, snapshot == null ? new List<QuotaWindow>() : snapshot.Windows(settings.Bucket), status, Stale, Math.Max(0,detailLevel), settings.Skin, showSign, petFrame, pets, settings.PetMascot, excited);
        }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Program.LogLifecycle("watcher-stopped");
            closing = true; tracker.Stop(); refresh.Stop(); hoverDelay.Stop(); petTimer.Stop(); tray.Visible = false;
            hoverCard.Close(); hoverCard.Dispose(); hoverDelay.Dispose(); petTimer.Dispose();
            anchorReader.Dispose(); ReleaseServer(); tracker.Dispose(); refresh.Dispose(); tooltip.Dispose(); tray.Dispose(); menu.Close(); menu.Dispose();
            if (Program.DebugState) try { File.WriteAllText(Path.Combine(Program.Root, "runtime-state.json"), Json.Encode(new { running = false }), Encoding.UTF8); } catch { }
            base.OnFormClosed(e);
        }
        void ReleaseServer()
        {
            var previous=server; server=null;
            // Pipe teardown can wait for a pending read; never block the window tracker or exit.
            if(previous!=null) Task.Run(delegate { previous.Dispose(); });
        }
    }

    static class Program
    {
        public static string Root = AppDomain.CurrentDomain.BaseDirectory;
        public static EventWaitHandle StopSignal;
        public static bool DebugState;
        public static string FindCodex()
        {
            var config = Path.Combine(Root, "codex-path.txt");
            if (File.Exists(config)) { var path = File.ReadAllText(config).Trim(); if (File.Exists(path)) return path; }
            var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\OpenAI\Codex\bin\codex.exe");
            if (File.Exists(standard)) return standard;
            foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')) {
                try { var candidate = Path.Combine(folder.Trim('"'), "codex.exe"); if (File.Exists(candidate)) return candidate; } catch { }
            }
            return null;
        }
        static void Report(string path, object value) { File.WriteAllText(path, Json.Encode(value), Encoding.UTF8); }
        public static void LogLifecycle(string state)
        {
            try {
                var path=Path.Combine(Root,"startup.log");
                var previous=File.Exists(path) ? File.ReadAllLines(path) : new string[0];
                var lines=previous.Skip(Math.Max(0,previous.Length-99)).ToList();
                lines.Add(DateTimeOffset.Now.ToString("o")+" pid="+Process.GetCurrentProcess().Id+" "+state);
                File.WriteAllLines(path,lines,Encoding.UTF8);
            } catch { }
        }
        [STAThread] static int Main(string[] args)
        {
            try { return Run(args); }
            catch(Exception e) { LogLifecycle("fatal "+e.GetType().Name+" code="+e.HResult); return 1; }
        }
        static int Run(string[] args)
        {
            try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { }
            if(args.Length==2 && args[0]=="--anchor-worker") {
                int parentId=Int32.Parse(args[1]);
                Task.Run(delegate { try { using(var parent=Process.GetProcessById(parentId)) parent.WaitForExit(); } catch { } Environment.Exit(0); });
                using(var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8))
                using(var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false))) {
                    output.AutoFlush=true;
                    string request;
                    while((request=input.ReadLine())!=null) {
                        long handle; if(!Int64.TryParse(request,out handle)) continue;
                        var anchor=Task.Run(() => Native.ReadComposer(new IntPtr(handle))).GetAwaiter().GetResult();
                        anchor.Controls.Clear();
                        output.WriteLine(Json.Encode(anchor));
                    }
                }
                return 0;
            }
            if(args.Contains("--enable-autostart") || args.Contains("--disable-autostart")) {
                try { AutoStart.Set(args.Contains("--enable-autostart")); }
                catch(Exception e) { LogLifecycle("autostart-failed "+e.GetType().Name+" code="+e.HResult); if(!args.Contains("--configure-only")) MessageBox.Show("无法设置自动启动，请查看 startup.log。","Codex 额度条"); return 1; }
                if(args.Contains("--disable-autostart") || args.Contains("--configure-only")) return 0;
            }
            if (args.Contains("--quit")) {
                try { using (var signal = EventWaitHandle.OpenExisting("Local\\CodexQuotaBar-v1-stop")) signal.Set(); } catch (WaitHandleCannotBeOpenedException) { }
                return 0;
            }
            if (args.Contains("--self-test")) { try { SelfTest.Run(); Report(Path.Combine(Root, "test-result.json"), new { passed = true }); return 0; }
                catch (Exception e) { Report(Path.Combine(Root, "test-result.json"), new { passed = false, error = e.Message }); return 1; } }
            if (args.Contains("--diagnose")) return Diagnose().GetAwaiter().GetResult();
            if (args.Contains("--layout-probe")) {
                var windows = Native.Windows(); var window = windows.FirstOrDefault();
                var probe = Task.Run(() => Native.ReadComposer(window));
                if(!probe.Wait(10000)) { Report(Path.Combine(Root,"layout-probe.json"),new { error="timeout" }); return 1; }
                Report(Path.Combine(Root,"layout-probe.json"),probe.Result); return 0;
            }
            bool created; using (var mutex = new Mutex(true, "Local\\CodexQuotaBar-v1", out created)) {
                if (!created) { LogLifecycle("already-running"); return 0; }
                LogLifecycle(args.Contains("--background") ? "background-start" : "manual-start");
                DebugState = args.Contains("--debug-state") || File.Exists(Path.Combine(Root,"enable-debug.flag"));
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                using (StopSignal = new EventWaitHandle(false, EventResetMode.ManualReset, "Local\\CodexQuotaBar-v1-stop")) {
                    StopSignal.Reset(); Application.Run(new Bar());
                }
            }
            return 0;
        }
        static async Task<int> Diagnose()
        {
            var windows = Native.Windows(); var composer = Rectangle.Empty;
            if (windows.Count > 0) {
                var anchor = Task.Run(() => Native.Composer(windows[0]));
                if (await Task.WhenAny(anchor, Task.Delay(8000)) == anchor) composer = await anchor;
            }
            try { using (var server = new AppServer()) {
                var executable = FindCodex(); if (executable == null) throw new IOException("未找到 codex.exe");
                await server.Connect(executable); var snapshot = await server.Read(); var id = snapshot.Choose("codex");
                Native.Rect bounds = new Native.Rect(); if (windows.Count > 0) Native.GetWindowRect(windows[0], out bounds);
                Report(Path.Combine(Root, "diagnostics.json"), new { connected = true, windowCount = windows.Count, composerFound = !composer.IsEmpty,
                    composer = new { x = composer.X, y = composer.Y, width = composer.Width, height = composer.Height },
                    window = new { left = bounds.Left, top = bounds.Top, right = bounds.Right, bottom = bounds.Bottom },
                    bucket = id, display = snapshot.Line(id), updatedAt = snapshot.Updated.ToString("s") }); return 0;
            }} catch (Exception e) { Report(Path.Combine(Root, "diagnostics.json"), new { connected = false, windowCount = windows.Count, error = e.GetType().Name }); return 1; }
        }
    }

    static class SelfTest
    {
        static void Check(bool condition, string description) { if (!condition) throw new Exception(description); }
        public static void Run()
        {
            var snapshot = QuotaSnapshot.Parse(Json.Decode(@"{""rateLimitsByLimitId"":{""codex_other"":{""primary"":{""usedPercent"":10,""windowDurationMins"":60}},""codex"":{""primary"":{""usedPercent"":21,""windowDurationMins"":10080,""resetsAt"":1791613008},""secondary"":null}}}"));
            Check(snapshot.Choose(null) == "codex", "应优先选择 codex 额度");
            Check(snapshot.Line("codex").StartsWith("周额度剩余 79%"), "已用额度应正确换算为剩余额度");
            Check(snapshot.Windows("codex").Count == 1 && !snapshot.Line("codex").Contains("5小时"), "未返回的窗口不得虚构");
            Check(snapshot.Choose("codex_other") == "codex_other", "保留用户选择的额度类型");
            Check(QuotaWindow.Parse(Json.Decode(@"{""usedPercent"":null}")).Remaining == null, "缺失额度应显示未知");
            Check(QuotaWindow.Parse(Json.Decode(@"{""usedPercent"":120}")).Remaining == 0, "额度不能小于零");
            Check(QuotaWindow.Parse(Json.Decode(@"{""usedPercent"":-20}")).Remaining == 100, "额度不能大于100");
            var dual = QuotaSnapshot.Parse(Json.Decode(@"{""rateLimits"":{""limitId"":""codex"",""primary"":{""usedPercent"":35,""windowDurationMins"":300},""secondary"":{""usedPercent"":60,""windowDurationMins"":10080}}}"));
            Check(dual.Line("codex") == "5小时剩余 65%   ·   周额度剩余 40%", "支持双窗口及旧版格式");
            var empty = QuotaSnapshot.Parse(Json.Decode(@"{""rateLimits"":null}"));
            Check(empty.Choose(null) == null && empty.Line(null).Contains("暂未返回"), "无数据不能显示满额");
            var resetWindow = new QuotaWindow { Reset = 1791613008 };
            var resetUtc = new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(resetWindow.Reset.Value);
            Check(resetWindow.Countdown(resetUtc.AddDays(-2).AddHours(-3)) == "2天3小时后重置", "倒计时显示天和小时");
            Check(resetWindow.Countdown(resetUtc.AddHours(-3).AddMinutes(-12)) == "3小时12分钟后重置", "不足一天显示小时和分钟");
            Check(resetWindow.Countdown(resetUtc.AddSeconds(-20)) == "1分钟后重置", "不足一分钟不显示零分钟");
            Check(resetWindow.Countdown(resetUtc) == "等待额度重置", "已到重置时间不能虚构满额或负数倒计时");
            Check(new QuotaWindow().Countdown(resetUtc) == null, "缺失重置时间不推算倒计时");
            Check(resetWindow.ResetText != null && resetWindow.ResetTimeText != null && resetWindow.ResetText.EndsWith(resetWindow.ResetTimeText), "短窗口时间格式应与完整重置时间一致");
            var owner = new Rectangle(2508,48,2544,1620);
            var anchor = new ComposerAnchor { Owner=owner, Dpi=168, Editor=new Rectangle(3160,1476,1247,77), Slot=new Rectangle(3375,1560,698,49) };
            var original=QuotaPlacement.Fit(anchor.Slot,new Size(600,45),1.75,0,0);
            Check(original.Left==3375 && original.Top==1562 && anchor.Slot.Contains(original), "贴合权限与模型按钮之间的工具栏空白");
            var movedOwner=new Rectangle(owner.X-700,owner.Y+50,owner.Width,owner.Height);
            var moved=QuotaPlacement.Fit(anchor.SlotAt(movedOwner),new Size(600,45),1.75,0,0);
            Check(moved.Left==original.Left-700 && moved.Top==original.Top+50, "移动窗口时保持输入框相对位置");
            Check(anchor.Matches(movedOwner,168), "仅移动位置时缓存仍有效");
            Check(!anchor.Matches(new Rectangle(owner.X,owner.Y,2100,1280),168), "窗口缩小时拒绝旧坐标");
            Check(!anchor.Matches(owner,144), "切换屏幕缩放时拒绝旧坐标");
            var narrowSlot=new Rectangle(880,1110,360,42);
            var clamped=QuotaPlacement.Fit(narrowSlot,new Size(250,39),1.5,-500,800);
            Check(narrowSlot.Contains(clamped), "拖动偏移不能越过工具栏边界");
            Check(QuotaPlacement.Fit(narrowSlot,new Size(600,39),1.5,0,0).IsEmpty, "过宽时不能覆盖相邻按钮");
            var customMoved = QuotaPlacement.PlaceCustom(owner, anchor.Slot, new Size(600, 45), 1.75, -100, -120);
            Check(customMoved.Top < anchor.Slot.Top && owner.Contains(customMoved), "手动拖动到工具栏外时应保留在窗口内新位置");
            int fullWidth=BarDesign.Layout(null,Size.Empty,1.75,Color.FromArgb(43,43,43),false,snapshot.Windows("codex"),"",false,2);
            int shortWidth=BarDesign.Layout(null,Size.Empty,1.75,Color.FromArgb(43,43,43),false,snapshot.Windows("codex"),"",false,0);
            Check(fullWidth>narrowSlot.Width && shortWidth<narrowSlot.Width, "窄窗口可降为仅显示额度的紧凑模式");
            var dualReset = QuotaSnapshot.Parse(Json.Decode(@"{""rateLimits"":{""limitId"":""codex"",""primary"":{""usedPercent"":100,""windowDurationMins"":300,""resetsAt"":1791613008},""secondary"":{""usedPercent"":16,""windowDurationMins"":10080,""resetsAt"":1792217808}}}"));
            var dualWindows = dualReset.Windows("codex");
            int dualFull = BarDesign.Layout(null,Size.Empty,1.75,Color.FromArgb(43,43,43),false,dualWindows,"",false,2);
            int dualMid = BarDesign.Layout(null,Size.Empty,1.75,Color.FromArgb(43,43,43),false,dualWindows,"",false,1);
            int dualShort = BarDesign.Layout(null,Size.Empty,1.75,Color.FromArgb(43,43,43),false,dualWindows,"",false,0);
            Check(dualFull > dualMid && dualMid > dualShort, "双窗口模式应显示倒计时与重置时间");
            Check(dualMid <= 674, "双窗口紧凑倒计时应能放入默认工具栏空隙而不遮挡按钮");
            int appleMid = BarDesign.Layout(null,Size.Empty,1.75,Color.FromArgb(43,43,43),false,dualWindows,"",false,1,"apple");
            Check(appleMid <= 674, "苹果胶囊皮肤紧凑倒计时也应能放入默认工具栏空隙");
            int islandWidth = BarDesign.Layout(null,Size.Empty,1.75,Color.FromArgb(43,43,43),false,dualWindows,"",false,2,"island");
            Check(islandWidth < appleMid, "灵动卡片皮肤胶囊应比常驻全信息版更紧凑");
            var cardSize = BarDesign.CardSize(1.75, dualWindows);
            Check(cardSize.Width > 0 && cardSize.Height > 100, "悬停卡片应计算出合理的展开尺寸");
            Check(BarDesign.PickResetWindow(dualWindows) == dualWindows[0], "双窗口优先展示主窗口重置时间");
            var weeklyExhausted = QuotaSnapshot.Parse(Json.Decode(@"{""rateLimits"":{""limitId"":""codex"",""primary"":{""usedPercent"":20,""windowDurationMins"":300,""resetsAt"":1791613008},""secondary"":{""usedPercent"":100,""windowDurationMins"":10080,""resetsAt"":1792217808}}}")).Windows("codex");
            Check(BarDesign.PickResetWindow(weeklyExhausted) == weeklyExhausted[1], "周额度耗尽时优先展示周额度重置时间");
            Check(PixelMascots.HungerTier(75) == 0 && PixelMascots.HungerTier(45) == 1 && PixelMascots.HungerTier(18) == 2 && PixelMascots.HungerTier(0) == 3, "饥饿度四档阈值划分正确");
            int petBarW = BarDesign.Layout(null, Size.Empty, 1.75, Color.FromArgb(43,43,43), false, dualWindows, "", false, 2, "petbar");
            Check(petBarW > 120, "像素宠物举牌条应计算出合理宽度");
            int dualResetW = BarDesign.Layout(null, Size.Empty, 1.75, Color.FromArgb(43,43,43), false, dualWindows, "", false, 2, "dualreset");
            Check(dualResetW > 150, "双额度与重置点皮肤应计算出合理宽度");
            var stageSz = BarDesign.PetStageSize(1.75);
            Check(stageSz.Width > 200 && stageSz.Height > 70, "输入框边缘像素桌宠舞台尺寸合理");
            using (var petBmp = new Bitmap(stageSz.Width, stageSz.Height))
            using (var petG = Graphics.FromImage(petBmp)) {
                BarDesign.Layout(petG, stageSz, 1.75, Color.FromArgb(43,43,43), false, dualWindows, "", false, 2, "petstage", true, 0);
            }
            using (var barBmp = new Bitmap(petBarW, (int)(30 * 1.75)))
            using (var barG = Graphics.FromImage(barBmp)) {
                BarDesign.Layout(barG, barBmp.Size, 1.75, Color.FromArgb(43,43,43), false, dualWindows, "", false, 2, "petbar", true, 0);
            }
        }
    }
}

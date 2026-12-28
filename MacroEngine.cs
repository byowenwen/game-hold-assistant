using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal enum ScriptScope { Window, Desktop, Global }

// Low-level mouse events are in physical pixels. Keep the helper UI at its
// original DPI and use the monitor's pixel space only for target geometry.
internal struct MousePixels : IDisposable
{
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    private static bool unavailable;
    private IntPtr previous;

    internal static MousePixels Enter()
    {
        var scope = new MousePixels();
        if (!unavailable)
        {
            try { scope.previous = SetThreadDpiAwarenessContext(new IntPtr(-3)); } // PER_MONITOR_AWARE
            catch (EntryPointNotFoundException) { unavailable = true; }
        }
        return scope;
    }
    public void Dispose()
    {
        if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
    }
}

internal static class GamePicture
{
    // Index is stored in scripts. Append new ratios without reordering.
    private static readonly Size[] Ratios = { Size.Empty, new Size(16, 9), new Size(16, 10), new Size(4, 3), new Size(21, 9) };
    internal static int Count { get { return Ratios.Length; } }
    internal static string Name(int index)
    {
        return index == 0 ? "铺满窗口" : Ratios[index].Width + "∶" + Ratios[index].Height;
    }
    internal static Rectangle Fit(Rectangle client, int index)
    {
        if (index == 0) return client;
        Size ratio = Ratios[index];
        double scale = Math.Min((double)client.Width / ratio.Width, (double)client.Height / ratio.Height);
        int w = (int)Math.Round(scale * ratio.Width), h = (int)Math.Round(scale * ratio.Height);
        return new Rectangle(client.Left + (client.Width - w) / 2, client.Top + (client.Height - h) / 2, w, h);
    }
}

internal sealed class GameWindow
{
    internal ScriptScope Scope;
    internal IntPtr Handle;
    internal uint Pid;
    internal string Title;
    internal string WindowClass;
    public override string ToString() { return Scope == ScriptScope.Desktop ? "Windows 桌面" : Title + "  [" + Pid + "]"; }
    internal string PreviewTitle { get { return "[" + Pid + "]  " + Title; } }

    private delegate bool WindowVisitor(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowVisitor cb, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr w, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr w);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr w, StringBuilder s, int size);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr w, out Rectangle rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr w, ref Point p);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point pt);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Point pt, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr w, int flags);

    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr w);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr w, StringBuilder s, int size);
    private static readonly int Self = Process.GetCurrentProcess().Id;

    // Explorer hosts the icon view in either Progman or a separate WorkerW.
    // Check its process as well, so a taskbar, folder or unrelated app never counts.
    private static bool AcceptScreenWindow(IntPtr root, ScriptScope scope)
    {
        uint pid, shellPid;
        if (root == IntPtr.Zero || GetWindowThreadProcessId(root, out pid) == 0 || pid == Self) return false;
        if (scope == ScriptScope.Global) return true;
        IntPtr shell = GetShellWindow();
        if (shell == IntPtr.Zero || GetWindowThreadProcessId(shell, out shellPid) == 0 || shellPid != pid) return false;
        if (root == shell) return true;
        var name = new StringBuilder(64);
        GetClassName(root, name, name.Capacity);
        return name.ToString() == "WorkerW" || name.ToString() == "Progman";
    }

    private static GameWindow Describe(IntPtr w, bool allowUntitled)
    {
        uint pid;
        if (w == IntPtr.Zero || !IsWindowVisible(w) || w == GetShellWindow() || w == GetDesktopWindow() ||
            GetWindowThreadProcessId(w, out pid) == 0 || pid == Self) return null;
        var text = new StringBuilder(256);
        GetClassName(w, text, text.Capacity);
        string windowClass = text.ToString();
        switch (windowClass)
        {
            case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd": case "Progman":
            case "WorkerW": case "#32768": case "tooltips_class32": return null;
        }
        if (GetWindowText(w, text, text.Capacity) == 0)
        {
            if (!allowUntitled) return null;
            text.Clear().Append("未命名窗口");
        }
        return new GameWindow { Handle = w, Pid = pid, Title = text.ToString(), WindowClass = windowClass };
    }

    internal static GameWindow AtPoint(Point point)
    {
        // GA_ROOT resolves child controls such as browser renderers to the owning window.
        IntPtr root = GetAncestor(WindowFromPoint(point), 2);
        return IsIconic(root) ? null : Describe(root, true);
    }

    internal bool Activate() { return Alive && SetForegroundWindow(Handle); }

    internal static List<GameWindow> List(bool includeUntitled = false)
    {
        var result = new List<GameWindow>();
        EnumWindows(delegate(IntPtr w, IntPtr unused) {
            var candidate = Describe(w, includeUntitled);
            if (candidate != null) result.Add(candidate);
            return true;
        }, IntPtr.Zero);
        return result;
    }

    internal bool Alive
    {
        get
        {
            if (Scope != ScriptScope.Window) return Scope == ScriptScope.Global || GetShellWindow() != IntPtr.Zero;
            uint pid;
            return GetWindowThreadProcessId(Handle, out pid) != 0 && pid == Pid && IsWindowVisible(Handle);
        }
    }
    internal bool Active
    {
        get { bool unused; return CheckFocus(out unused); }
    }
    internal bool CheckFocus(out bool noForeground)
    {
        IntPtr current = GetForegroundWindow();
        noForeground = current == IntPtr.Zero;
        if (Scope != ScriptScope.Window) return AcceptScreenWindow(current, Scope);
        return current == Handle && Alive && !IsIconic(Handle);
    }
    internal bool Bounds(out Rectangle r)
    {
        if (Scope != ScriptScope.Window)
        {
            r = SystemInformation.VirtualScreen;
            return r.Width > 1 && r.Height > 1;
        }
        Point origin = Point.Empty;
        if (!GetClientRect(Handle, out r) || !ClientToScreen(Handle, ref origin)) return false;
        r.Location = origin;
        return r.Width > 1 && r.Height > 1;
    }
    internal bool Owns(Point p)
    {
        IntPtr root = GetAncestor(WindowFromPoint(p), 2);
        if (Scope == ScriptScope.Window) return root == Handle;
        return MonitorFromPoint(p, 0) != IntPtr.Zero && AcceptScreenWindow(root, Scope);
    }
}

// Only fixed-aspect scripts need GHA3. Never store titles, handles or recording permissions.
internal sealed class PlaybackSettings
{
    internal readonly ScriptScope Scope;
    internal readonly int Rounds, GapMs;
    internal readonly decimal Speed;
    internal readonly int Picture;

    internal PlaybackSettings(ScriptScope scope, int rounds, int gapMs, decimal speed, int picture = 0)
    {
        if (picture < 0 || picture >= GamePicture.Count || (scope != ScriptScope.Window && picture != 0))
            throw new InvalidDataException();
        Picture = picture;
        if (!Enum.IsDefined(typeof(ScriptScope), scope) || rounds < 0 || rounds > 99999 ||
            gapMs < 0 || gapMs > 3600000 || speed < 0.25m || speed > 4m) throw new InvalidDataException();
        Scope = scope;
        Rounds = rounds;
        GapMs = gapMs;
        Speed = decimal.Round(speed, 2, MidpointRounding.AwayFromZero);
    }
    internal string Summary
    {
        get
        {
            string scope = Scope == ScriptScope.Global ? "全局" : Scope == ScriptScope.Desktop ? "桌面" : "指定窗口";
            if (Picture != 0) scope += " " + GamePicture.Name(Picture);
            return scope + "  ·  " + (Rounds == 0 ? "无限循环" : Rounds + " 轮") + "  ·  " +
                GapMs + " ms  ·  " + Speed.ToString("0.##") + "×";
        }
    }
    internal bool Matches(PlaybackSettings other)
    {
        return other != null && Scope == other.Scope && Rounds == other.Rounds && GapMs == other.GapMs &&
            Speed == other.Speed && Picture == other.Picture;
    }
    internal string Header
    {
        get
        {
            string fields = string.Format(CultureInfo.InvariantCulture, "{0},{1},{2},{3}", (int)Scope, Rounds, GapMs, (int)(Speed * 100));
            return Picture == 0 ? "GHA2," + fields : "GHA3," + fields + "," + Picture.ToString(CultureInfo.InvariantCulture);
        }
    }
    internal static PlaybackSettings ReadHeader(string header)
    {
        if (header == "GHA1") return null;
        string[] fields = (header ?? "").Split(',');
        if (!(fields.Length == 5 && fields[0] == "GHA2") && !(fields.Length == 6 && fields[0] == "GHA3"))
            throw new InvalidDataException();
        int[] values = new int[fields.Length - 1];
        for (int i = 0; i < values.Length; i++)
            if (!int.TryParse(fields[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out values[i]))
                throw new InvalidDataException();
        return new PlaybackSettings((ScriptScope)values[0], values[1], values[2], values[3] / 100m,
            values.Length == 5 ? values[4] : 0);
    }
}

// A script contains only timed input edges and coordinates, never executable commands.
internal sealed class InputStep
{
    internal int Delay, X = -1, Y = -1;
    internal Keys Key;
    internal bool Down;
    internal bool Mouse { get { return Key >= Keys.LButton && Key <= Keys.XButton2 && Key != Keys.Cancel; } }
    internal static readonly Dictionary<Keys, string> Names = BuildNames();
    private static Dictionary<Keys, string> BuildNames()
    {
        var names = new Dictionary<Keys, string> {
            {Keys.LButton,"鼠标左键"},{Keys.RButton,"鼠标右键"},{Keys.MButton,"鼠标中键"},
            {Keys.XButton1,"鼠标侧键 1"},{Keys.XButton2,"鼠标侧键 2"},
            {Keys.Space,"空格"},{Keys.LShiftKey,"左 Shift"},{Keys.RShiftKey,"右 Shift"},
            {Keys.LControlKey,"左 Ctrl"},{Keys.RControlKey,"右 Ctrl"},{Keys.LMenu,"左 Alt"},{Keys.RMenu,"右 Alt"},
            {Keys.Up,"↑"},{Keys.Down,"↓"},{Keys.Left,"←"},{Keys.Right,"→"},{Keys.Enter,"Enter"},
            {Keys.Escape,"Esc"},{Keys.Tab,"Tab"},{Keys.Back,"退格"},{Keys.Insert,"Insert"},{Keys.Delete,"Delete"},
            {Keys.Home,"Home"},{Keys.End,"End"},{Keys.PageUp,"Page Up"},{Keys.PageDown,"Page Down"},
            {Keys.Add,"小键盘 +"},{Keys.Subtract,"小键盘 -"},{Keys.Multiply,"小键盘 *"},{Keys.Divide,"小键盘 /"},
            {Keys.Decimal,"小键盘 ."}, {Keys.OemMinus,"-"}, {Keys.Oemplus,"="}, {Keys.Oemtilde,"~"},
            {Keys.OemOpenBrackets,"["},{Keys.OemCloseBrackets,"]"},{Keys.OemPeriod,"."},{Keys.Oemcomma,","},
            {Keys.OemSemicolon,";"},{Keys.OemQuotes,"'"},{Keys.OemQuestion,"/"},{Keys.OemPipe,"\\"}
        };
        for (Keys k = Keys.A; k <= Keys.Z; k++) names[k] = k.ToString();
        for (int i = 0; i <= 9; i++) { names[Keys.D0 + i] = i.ToString(); names[Keys.NumPad0 + i] = "小键盘 " + i; }
        for (Keys k = Keys.F1; k <= Keys.F12; k++) names[k] = k.ToString();
        return names;
    }
    internal static Keys Modifier(Keys key)
    {
        if (key == Keys.LControlKey || key == Keys.RControlKey) return Keys.Control;
        if (key == Keys.LShiftKey || key == Keys.RShiftKey) return Keys.Shift;
        if (key == Keys.LMenu || key == Keys.RMenu) return Keys.Alt;
        return Keys.None;
    }
    internal string ActionName { get { return Key == Keys.None ? "移动" : Down ? "按下" : "松开"; } }
    internal string Position { get { return X < 0 ? "—" : (X / 100.0).ToString("0.##") + "%, " + (Y / 100.0).ToString("0.##") + "%"; } }
    internal InputStep Copy() { return (InputStep)MemberwiseClone(); }

    internal static void Save(string path, List<InputStep> steps, PlaybackSettings options)
    {
        if (steps.Count == 0 || steps.Count > MacroEngine.Limit || options == null) throw new InvalidDataException();
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new StreamWriter(temp, false, Encoding.UTF8))
            {
                file.WriteLine(options.Header);
                foreach (var e in steps) file.WriteLine("{0},{1},{2},{3},{4}", e.Delay, (int)e.Key, e.Down ? 1 : 0, e.X, e.Y);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    internal static List<InputStep> Load(string path, out PlaybackSettings options)
    {
        if (new FileInfo(path).Length > 2000000) throw new InvalidDataException();
        var result = new List<InputStep>();
        using (var file = new StreamReader(path))
        {
            options = PlaybackSettings.ReadHeader(file.ReadLine());
            string line;
            while ((line = file.ReadLine()) != null)
            {
                string[] f = line.Split(',');
                int[] a = new int[5];
                if (f.Length != 5 || result.Count >= MacroEngine.Limit) throw new InvalidDataException();
                for (int i = 0; i < 5; i++) if (!int.TryParse(f[i], out a[i])) throw new InvalidDataException();
                var e = new InputStep { Delay = a[0], Key = (Keys)a[1], Down = a[2] == 1, X = a[3], Y = a[4] };
                if (e.Delay < 0 || e.Delay > 3600000 || a[2] < 0 || a[2] > 1 ||
                    (e.Key != Keys.None && !Names.ContainsKey(e.Key)) || (e.Key == Keys.None && e.X < 0) ||
                    e.X < -1 || e.Y < -1 || e.X > 10000 || e.Y > 10000 || (e.X < 0) != (e.Y < 0) ||
                    (!e.Mouse && e.Key != Keys.None && e.X >= 0)) throw new InvalidDataException();
                result.Add(e);
            }
        }
        if (result.Count == 0) throw new InvalidDataException();
        return result;
    }
}

internal sealed class MacroEngine : IDisposable
{
    internal enum Mode { Idle, Record, Play }
    internal const int Limit = 20000;
    internal Mode State { get; private set; }
    internal bool Paused { get; private set; }
    internal bool Busy { get { return State != Mode.Idle; } }
    private GameWindow editorTarget, playbackTarget;
    internal GameWindow Target
    {
        get { return playbackTarget ?? editorTarget; }
        set { editorTarget = value; }
    }
    internal ScriptScope Scope { get { return Target == null ? ScriptScope.Window : Target.Scope; } }
    internal readonly List<InputStep> Steps = new List<InputStep>();
    internal readonly HashSet<Keys> RecordKeys = new HashSet<Keys>();
    internal bool GlobalKeyboard = true;
    internal readonly List<GameWindow> FullKeyWindows = new List<GameWindow>();
    internal bool RecordMotion;
    internal Func<bool> ModifiersHeld;
    private bool waitForModifiers;
    internal event Action<string> Changed;
    private readonly Timer timer = new Timer { Interval = 10 };
    private readonly Stopwatch elapsed = new Stopwatch();
    private readonly Stopwatch focusGap = new Stopwatch();
    private const int FocusGraceMs = 250;
    private readonly List<Keys> held = new List<Keys>(), recorded = new List<Keys>(), resume = new List<Keys>();
    private List<InputStep> sequence;
    private int index, rounds, done, roundDelayMs, picture;
    private long latest, motionTime;
    private double speed, due;
    private bool waiting, full;
    private IntPtr mouseHook;
    private NativeInput.KeyboardProc mouseProc;
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseEvent { internal Point Point; internal int Data, Flags, Time; internal UIntPtr Extra; }
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint key, uint type);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    internal MacroEngine() { timer.Tick += delegate { Tick(); }; }
    private void Notify(string s) { if (Changed != null) Changed(s); }
    internal string Activity
    {
        get
        {
            if (waitForModifiers && !Paused) return "请松开组合键";
            if (waiting) return Scope == ScriptScope.Desktop ? "等待切回桌面" :
                Scope == ScriptScope.Global ? "等待切出助手" : "等待切回目标窗口";
            if (Paused) return "已暂停";
            if (State == Mode.Record) return "录制中";
            double remaining = due - elapsed.Elapsed.TotalMilliseconds;
            if (State == Mode.Play && index == 0 && done > 0 && remaining > 0)
                return "轮间等待 " + (remaining / 1000).ToString("0.0") + " 秒";
            if (State == Mode.Play) return "回放中";
            return "就绪";
        }
    }
    internal string Progress
    {
        get
        {
            if (State == Mode.Record) return Steps.Count + " 步";
            return "第 " + (done + 1) + " / " + (rounds == 0 ? "∞" : rounds.ToString()) + " 轮";
        }
    }
    internal void Begin(Mode mode, List<InputStep> events, int loops, double factor, int delayBetweenRounds,
        GameWindow pinnedTarget = null, int pictureIndex = 0)
    {
        var target = pinnedTarget ?? editorTarget;
        if (Busy || target == null || !target.Alive) { Notify("请先选择正在运行的目标窗口。"); return; }
        if (mode == Mode.Record)
        {
            mouseProc = MouseInput;
            mouseHook = NativeInput.SetWindowsHookEx(14, mouseProc, NativeInput.GetModuleHandle(null), 0);
            if (mouseHook == IntPtr.Zero) { Notify("无法开始鼠标录制，请重试。"); return; }
            Steps.Clear();
        }
        else if (events == null || events.Count == 0) { Notify("请先录制或读取脚本。"); return; }
        playbackTarget = pinnedTarget;
        picture = target.Scope == ScriptScope.Window ? pictureIndex : 0;
        State = mode;
        sequence = events;
        index = done = 0;
        latest = motionTime = 0;
        speed = factor;
        rounds = loops;
        roundDelayMs = delayBetweenRounds;
        full = false;
        due = mode == Mode.Record ? 0 : events[0].Delay / speed;
        waitForModifiers = mode != Mode.Record && ModifiersHeld != null && ModifiersHeld();
        waiting = !Target.Active || waitForModifiers;
        focusGap.Reset();
        elapsed.Reset();
        if (!waiting) elapsed.Start();
        timer.Start();
        Notify(Activity);
    }
    private void Add(InputStep e)
    {
        long now = elapsed.ElapsedMilliseconds;
        e.Delay = (int)Math.Min(3600000, now - latest);
        latest = now;
        Steps.Add(e);
        if (Steps.Count >= Limit - 256) full = true;
    }
    private void Edge(InputStep e)
    {
        if (e.Down == recorded.Contains(e.Key)) return;
        if (e.Down) recorded.Add(e.Key); else recorded.Remove(e.Key);
        Add(e);
    }
    // Text-producing keys stay scoped to windows explicitly chosen for this session.
    private bool GlobalActionKey(Keys key)
    {
        if (InputStep.Modifier(key) != Keys.None || (key >= Keys.F1 && key <= Keys.F12)) return true;
        switch (key)
        {
            case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down:
            case Keys.Home: case Keys.End: case Keys.PageUp: case Keys.PageDown:
            case Keys.Insert: case Keys.Delete: case Keys.Back: case Keys.Tab:
            case Keys.Escape: case Keys.Space: case Keys.Enter:
                return true;
            case Keys.A: case Keys.C: case Keys.V: case Keys.X: case Keys.Z:
            case Keys.Y: case Keys.S: case Keys.F:
                if ((recorded.Contains(Keys.LControlKey) || recorded.Contains(Keys.RControlKey)) &&
                    !recorded.Contains(Keys.LMenu) && !recorded.Contains(Keys.RMenu)) return true;
                break;
        }
        foreach (var window in FullKeyWindows)
            if (window.Scope != ScriptScope.Global && window.Active) return true;
        return false;
    }

    // The first click after a mode switch may arrive before the next timer tick.
    private bool RecordingReady()
    {
        if (State != Mode.Record || full) return false;
        if (elapsed.IsRunning) return true;
        if (waiting || Paused || Scope != ScriptScope.Window || !focusGap.IsRunning ||
            focusGap.ElapsedMilliseconds >= FocusGraceMs || !Target.Active) return false;
        focusGap.Reset();
        elapsed.Start();
        return true;
    }
    internal void RecordKey(Keys key, bool down)
    {
        if (!RecordingReady() || !RecordKeys.Contains(key)) return;
        if (Scope == ScriptScope.Global)
        {
            if (!GlobalKeyboard) return;
            // Release a recorded edge even if focus or a modifier changed during the hold.
            if (down && (!Target.Active || !GlobalActionKey(key))) return;
        }
        else if (!Target.Active) return;
        Edge(new InputStep { Key = key, Down = down });
    }
    // A command chord can start with modifier presses already seen by the recorder.
    internal void DiscardCommandModifiers(Keys mods)
    {
        if (State != Mode.Record) return;
        int delay = 0;
        while (Steps.Count > 0)
        {
            var last = Steps[Steps.Count - 1];
            if (!last.Down || (InputStep.Modifier(last.Key) & mods) == 0) break;
            recorded.Remove(last.Key);
            delay += last.Delay;
            Steps.RemoveAt(Steps.Count - 1);
        }
        latest = Math.Max(0, latest - delay);
    }

    private IntPtr MouseInput(int code, IntPtr message, IntPtr data)
    {
        if (code == 0 && RecordingReady() && Target.Active)
        {
            var m = (MouseEvent)Marshal.PtrToStructure(data, typeof(MouseEvent));
            if ((m.Flags & 1) == 0) RecordMouse(message.ToInt32(), m);
        }
        return NativeInput.CallNextHookEx(IntPtr.Zero, code, message, data);
    }
    private bool PictureBounds(out Rectangle rect)
    {
        if (!Target.Bounds(out rect)) return false;
        rect = GamePicture.Fit(rect, picture);
        return rect.Width > 1 && rect.Height > 1;
    }
    private void RecordMouse(int msg, MouseEvent m)
    {
        var e = new InputStep();
        switch (msg)
        {
            case 0x200: if (!RecordMotion || elapsed.ElapsedMilliseconds - motionTime < 35) return; break;
            case 0x201: case 0x202: e.Key = Keys.LButton; break;
            case 0x204: case 0x205: e.Key = Keys.RButton; break;
            case 0x207: case 0x208: e.Key = Keys.MButton; break;
            case 0x20B: case 0x20C: e.Key = (m.Data >> 16) == 1 ? Keys.XButton1 : Keys.XButton2; break;
            default: return;
        }
        e.Down = msg == 0x201 || msg == 0x204 || msg == 0x207 || msg == 0x20B;
        Rectangle r;
        using (MousePixels.Enter())
        {
            if (!PictureBounds(out r) || !r.Contains(m.Point) || !Target.Owns(m.Point))
            {
                if (!e.Down && e.Mouse && recorded.Contains(e.Key)) Edge(e);
                return;
            }
        }
        e.X = (int)Math.Round((m.Point.X - r.X) * 10000.0 / (r.Width - 1));
        e.Y = (int)Math.Round((m.Point.Y - r.Y) * 10000.0 / (r.Height - 1));
        if (e.Mouse) Edge(e); else { motionTime = elapsed.ElapsedMilliseconds; Add(e); }
    }
    private void CloseEdges()
    {
        while (recorded.Count > 0) Edge(new InputStep { Key = recorded[recorded.Count - 1] });
    }
    private static bool Emit(Keys key, bool down)
    {
        var input = new NativeInput.Input();
        var mouse = new NativeInput.Mouse { Extra = NativeInput.OwnInput };
        switch (key)
        {
            case Keys.LButton: mouse.Flags = down ? 2u : 4u; break;
            case Keys.RButton: mouse.Flags = down ? 8u : 16u; break;
            case Keys.MButton: mouse.Flags = down ? 32u : 64u; break;
            case Keys.XButton1: case Keys.XButton2:
                mouse.Flags = down ? 128u : 256u;
                mouse.Data = key == Keys.XButton1 ? 1u : 2u;
                break;
            default:
                uint scan = MapVirtualKey((uint)key, 4);
                input.Type = 1;
                input.Data.Key.Extra = NativeInput.OwnInput;
                input.Data.Key.Scan = (ushort)(scan & 255);
                input.Data.Key.Flags = (down ? 0u : 2u) | (scan > 255 ? 1u : 0u);
                if (scan != 0) input.Data.Key.Flags |= 8u;
                else input.Data.Key.VirtualKey = (ushort)key;
                break;
        }
        if (input.Type == 0) input.Data.Mouse = mouse;
        return NativeInput.SendInput(1, ref input, Marshal.SizeOf(typeof(NativeInput.Input))) == 1;
    }
    private bool Release()
    {
        for (int i = held.Count - 1; i >= 0; i--)
            if (Emit(held[i], false)) held.RemoveAt(i);
        return held.Count == 0;
    }
    private bool Dispatch(InputStep e)
    {
        if (!Target.Active) return false;
        if (e.Mouse || e.Key == Keys.None)
        using (MousePixels.Enter())
        {
            Rectangle rect;
            if (!PictureBounds(out rect)) return false;
            Point p = e.X < 0 ? Cursor.Position : new Point(rect.Left + (int)Math.Round(e.X * (rect.Width - 1) / 10000.0),
                rect.Top + (int)Math.Round(e.Y * (rect.Height - 1) / 10000.0));
            if (!rect.Contains(p) || !Target.Owns(p)) return false;
            if (e.X >= 0 && !SetCursorPos(p.X, p.Y)) return false;
            if (e.Key == Keys.None) return true;
        }
        if (held.Contains(e.Key) == e.Down) return true;
        if (!Target.Active || !Emit(e.Key, e.Down)) return false;
        if (e.Down) held.Add(e.Key); else held.Remove(e.Key);
        return true;
    }
    internal void Pause()
    {
        if (!Busy) return;
        focusGap.Reset();
        if (Paused)
        {
            Paused = false;
            waiting = true;
            Notify(Activity);
            return;
        }
        waiting = false;
        elapsed.Stop();
        Paused = true;
        CloseEdges();
        resume.Clear();
        resume.AddRange(held);
        if (!Release()) { Stop("松开按键失败"); return; }
        Notify(Activity);
    }
    internal bool Stop(string reason)
    {
        bool wasBusy = Busy;
        timer.Stop();
        elapsed.Stop();
        if (mouseHook != IntPtr.Zero) { NativeInput.UnhookWindowsHookEx(mouseHook); mouseHook = IntPtr.Zero; }
        CloseEdges();
        resume.Clear();
        waiting = Paused = waitForModifiers = false;
        State = Mode.Idle;
        playbackTarget = null;
        bool ok = Release();
        if (wasBusy || !ok) Notify(ok ? reason : "有按键未松开，请再次停止或手动松开。");
        return ok;
    }
    internal bool NeedsRelease { get { return held.Count != 0; } }
    private void Tick()
    {
        if (!Busy) return;
        if (!Target.Alive) { Stop("目标窗口已关闭。"); return; }
        if (full) { Stop("已达到录制上限，请保存当前脚本。"); return; }
        if (Paused) return;
        // Avoid applying a shortcut's Ctrl/Shift/Alt to the first playback step.
        if (waitForModifiers)
        {
            if (ModifiersHeld()) return;
            waitForModifiers = false;
        }
        // Windows may briefly have no foreground window during a switch. Freeze
        // the clock instead of sending input or requiring a manual resume.
        bool noForeground;
        bool active = Target.CheckFocus(out noForeground);
        bool windowRecording = State == Mode.Record && Scope == ScriptScope.Window;
        if (windowRecording && focusGap.IsRunning && focusGap.ElapsedMilliseconds >= FocusGraceMs)
        {
            Pause();
            return;
        }
        if (!waiting && noForeground && (Scope == ScriptScope.Global || windowRecording))
        {
            if (!focusGap.IsRunning)
            {
                elapsed.Stop();
                if (windowRecording) CloseEdges();
                focusGap.Start();
            }
            if (focusGap.ElapsedMilliseconds >= FocusGraceMs) Pause();
            return;
        }
        if (!active)
        {
            if (!waiting) Pause();
            return;
        }
        if (focusGap.IsRunning) { focusGap.Reset(); elapsed.Start(); }
        if (waiting)
        {
            waiting = false;
            foreach (Keys key in resume)
                if (!Dispatch(new InputStep { Key = key, Down = true })) { Stop("无法恢复，请检查窗口和鼠标位置。"); return; }
            resume.Clear();
            elapsed.Start();
            Notify(Activity);
        }
        if (State == Mode.Record) return;
        for (int batch = 0; batch < 48 && elapsed.Elapsed.TotalMilliseconds >= due; batch++)
        {
            if (index == sequence.Count)
            {
                if (!Release()) { Stop("无法释放按键。"); return; }
                done++;
                if (rounds > 0 && done >= rounds) { Stop("已完成 " + done + " 轮。"); return; }
                index = 0;
                // The initial recorded wait belongs to the first start. Between rounds
                // the user specifies the entire gap, independent of replay speed.
                due = elapsed.Elapsed.TotalMilliseconds + roundDelayMs;
                return;
            }
            if (!Dispatch(sequence[index]))
            {
                Stop(Scope == ScriptScope.Desktop ? "已停止。请确认坐标位于桌面图标或空白处，且未被窗口遮挡。" :
                    Scope == ScriptScope.Global ? "已停止。请检查屏幕坐标和窗口权限，避开助手自身。" :
                    "已停止，请检查窗口权限和鼠标是否在目标窗口内。");
                return;
            }
            index++;
            if (index < sequence.Count) due += sequence[index].Delay / speed;
        }
    }
    public void Dispose() { Stop("已停止。"); timer.Dispose(); }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class Actions
{
    internal const int LeftHold = 0, CtrlHold = 1, RightHold = 2;
    internal const int LeftRepeat = 3, RightRepeat = 4, Stop = 5;
}

internal static class NativeInput
{
    internal static readonly UIntPtr OwnInput = new UIntPtr(0x484F4C44u);
    internal delegate IntPtr KeyboardProc(int code, IntPtr message, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    internal struct KeyEvent
    {
        public int Key, Scan, Flags, Time;
        public UIntPtr Extra;
    }

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern IntPtr SetWindowsHookEx(int type, KeyboardProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")]
    internal static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    internal static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")]
    internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    internal static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)]
    internal struct Mouse
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public UIntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Keyboard
    {
        public ushort VirtualKey, Scan;
        public uint Flags, Time;
        public UIntPtr Extra;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct Payload
    {
        [FieldOffset(0)] public Mouse Mouse;
        [FieldOffset(0)] public Keyboard Key;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Input
    {
        public uint Type;
        public Payload Data;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, ref Input input, int size);

    [DllImport("user32.dll", SetLastError = true)]
    internal static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    internal static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    internal static Input MakeInput(int action, bool down)
    {
        Input input = new Input();
        if (action == Actions.LeftHold)
            input.Data.Mouse.Flags = down ? 0x0002u : 0x0004u;
        else if (action == Actions.RightHold)
            input.Data.Mouse.Flags = down ? 0x0008u : 0x0010u;
        else if (action == Actions.CtrlHold)
        {
            input.Type = 1;
            input.Data.Key.Scan = 0x1D; // Left Ctrl, set 1 scan code.
            input.Data.Key.Extra = OwnInput;
            input.Data.Key.Flags = down ? 0x0008u : 0x000Au;
        }
        else throw new ArgumentOutOfRangeException("action");
        return input;
    }

    internal static bool Send(int action, bool down)
    {
        Input input = MakeInput(action, down);
        return SendInput(1, ref input, Marshal.SizeOf(typeof(Input))) == 1;
    }
}

internal sealed class AssistantWindow : Form
{
    private const int ShortcutMessage = 0x8001;
    private const int CaptureMessage = 0x8002;
    private static readonly Keys[] ModifierKeysTracked = { Keys.LControlKey, Keys.RControlKey,
        Keys.LShiftKey, Keys.RShiftKey, Keys.LMenu, Keys.RMenu, Keys.LWin, Keys.RWin };
    private readonly HashSet<Keys> pressedModifiers = new HashSet<Keys>();
    private readonly HashSet<Keys> consumed = new HashSet<Keys>();
    private NativeInput.KeyboardProc keyboardProc;
    private IntPtr keyboardHook;
    private int captureRow = -1;
    private int captureVersion;
    private static readonly Color Ink = Color.FromArgb(27, 43, 52);
    private static readonly Color Teal = Color.FromArgb(0, 105, 90);
    private static readonly Color Muted = Color.FromArgb(76, 94, 104);
    private readonly Keys[] keys = { Keys.F8, Keys.F9, Keys.Alt | Keys.D3,
        Keys.Alt | Keys.D4, Keys.Alt | Keys.D5, Keys.F10 };
    private readonly int[] binding = { -1, -1, -1, -1, -1, -1 };
    private readonly bool[] held = new bool[3];
    private readonly Button[] selectors = new Button[6];
    private readonly Label[] statuses = new Label[6];
    private const int MaxRate = 1200;
    private sealed class ClickSequence
    {
        internal readonly int Button;
        internal int Rate = 120;
        internal bool Running;
        internal double NextDown, ReleaseAt;
        internal double Period { get { return 60000.0 / Rate; } }
        internal ClickSequence(int button) { Button = button; }
    }
    private readonly ClickSequence[] clicks = {
        new ClickSequence(Actions.LeftHold), new ClickSequence(Actions.RightHold) };
    private readonly System.Windows.Forms.Timer clickTimer = new System.Windows.Forms.Timer();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly Label notice;
    private readonly Func<int, bool, bool> send;
    private readonly string settings;
    private bool readFailed;

    internal AssistantWindow(Func<int, bool, bool> send, string settings)
    {
        this.send = send;
        this.settings = settings;
        LoadKeys();
        Text = "游戏长按助手";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Icon = Icon.ExtractAssociatedIcon(typeof(AssistantWindow).Assembly.Location);
        SuspendLayout();
        Font = new Font("Microsoft YaHei UI", 10);
        AutoScaleMode = AutoScaleMode.None;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Color.White;
        int em = Font.Height;
        TableLayoutPanel grid = new TableLayoutPanel();
        grid.SuspendLayout();
        grid.AutoSize = true;
        grid.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        grid.Padding = new Padding(em);
        grid.ColumnCount = 4;
        grid.RowCount = 11;
        for (int col = 0; col < grid.ColumnCount; col++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int row = 0; row < grid.RowCount; row++) grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(grid);
        Label title = AddLabel(grid, "游戏长按助手", 0, 0, 19, Ink, true);
        grid.SetColumnSpan(title, 4);
        Label hint = AddLabel(grid, "按一次启动，再按一次停止。同一鼠标键可以在长按和连点之间切换。", 0, 1, 10, Muted, false);
        hint.Margin = new Padding(0, 0, 0, em);
        grid.SetColumnSpan(hint, 4);
        string[] headings = { "操作", "快捷键", "每分钟点击次数", "状态" };
        for (int col = 0; col < headings.Length; col++)
            AddLabel(grid, headings[col], col, 2, 9, Muted, false);
        string[] actions = { "左键长按", "左 Ctrl 长按", "右键长按", "左键连点", "右键连点", "全部停止" };
        for (int i = 0; i < keys.Length; i++)
        {
            int row = i;
            int gridRow = 3 + i;
            AddLabel(grid, actions[i], 0, gridRow, 11, Ink, true);
            Button edit = new Button();
            edit.Text = Display(keys[i]);
            edit.AccessibleName = "修改" + actions[i] + "快捷键";
            edit.AutoSize = true;
            edit.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            edit.MinimumSize = new Size(TextRenderer.MeasureText("Ctrl + Shift + Alt + NumPad9", Font).Width + em, 0);
            edit.Dock = DockStyle.Fill;
            edit.Margin = new Padding(0, em / 5, em, em / 5);
            edit.Click += delegate { StartCapture(row); };
            grid.Controls.Add(edit, 1, gridRow);
            selectors[i] = edit;
            statuses[i] = AddLabel(grid, "", 3, gridRow, 10, Muted, false);
            statuses[i].MinimumSize = new Size(TextRenderer.MeasureText("快捷键冲突", statuses[i].Font).Width, 0);
            if (row == Actions.LeftRepeat || row == Actions.RightRepeat)
            {
                ClickSequence sequence = clicks[row - Actions.LeftRepeat];
                NumericUpDown rate = new NumericUpDown();
                rate.AccessibleName = actions[i] + "每分钟点击次数";
                rate.Minimum = 1;
                rate.Maximum = MaxRate;
                rate.Value = sequence.Rate;
                rate.Width = 5 * em;
                rate.Anchor = AnchorStyles.Left;
                rate.Margin = new Padding(0, em / 5, em, em / 5);
                rate.ValueChanged += delegate
                {
                    sequence.Rate = (int)rate.Value;
                    if (sequence.Running) sequence.NextDown = clock.Elapsed.TotalMilliseconds + sequence.Period;
                    SaveSettings();
                };
                grid.Controls.Add(rate, 2, gridRow);
            }
        }
        Button release = new Button();
        release.Text = "全部停止";
        release.AutoSize = true;
        release.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        release.Padding = new Padding(em / 2, em / 5, em / 2, em / 5);
        release.Anchor = AnchorStyles.Left;
        release.Margin = new Padding(0, em / 2, 0, em / 4);
        release.FlatStyle = FlatStyle.Flat;
        release.FlatAppearance.BorderSize = 0;
        release.BackColor = Teal;
        release.ForeColor = Color.White;
        release.Click += delegate { CancelCapture(); ReleaseAll(); };
        grid.Controls.Add(release, 0, 9);
        notice = AddLabel(grid, "", 0, 10, 9, Muted, false);
        notice.MaximumSize = new Size(Math.Max(26 * em, hint.PreferredWidth), 0);
        grid.SetColumnSpan(notice, 4);
        grid.ResumeLayout(true);
        ResumeLayout(true);
        clickTimer.Interval = 15;
        clickTimer.Tick += delegate { TickClicks(); };
    }

    private static bool Supported(Keys chord)
    {
        Keys k = chord & Keys.KeyCode;
        if ((chord & ~(Keys.KeyCode | Keys.Control | Keys.Shift | Keys.Alt)) != 0) return false;
        return (k >= Keys.A && k <= Keys.Z) || (k >= Keys.D0 && k <= Keys.D9) ||
            (k >= Keys.F1 && k <= Keys.F11) || (k >= Keys.NumPad0 && k <= Keys.NumPad9) ||
            (k >= Keys.PageUp && k <= Keys.Down) || k == Keys.Insert || k == Keys.Delete ||
            k == Keys.Scroll || k == Keys.Space;
    }

    private static string Display(Keys chord)
    {
        Keys key = chord & Keys.KeyCode;
        string name = key >= Keys.D0 && key <= Keys.D9 ? ((int)key - (int)Keys.D0).ToString() : key.ToString();
        return ((chord & Keys.Control) != 0 ? "Ctrl + " : "") +
            ((chord & Keys.Shift) != 0 ? "Shift + " : "") +
            ((chord & Keys.Alt) != 0 ? "Alt + " : "") + name;
    }

    private Label AddLabel(TableLayoutPanel grid, string text, int column, int row, float size, Color color, bool bold)
    {
        Label label = new Label();
        label.Text = text;
        label.Font = new Font(Font.FontFamily, size, bold ? FontStyle.Bold : FontStyle.Regular);
        label.ForeColor = color;
        label.TextAlign = ContentAlignment.MiddleLeft;
        label.AutoSize = true;
        label.Anchor = AnchorStyles.Left;
        label.Margin = new Padding(0, Font.Height / 5, Font.Height, Font.Height / 5);
        grid.Controls.Add(label, column, row);
        return label;
    }

    private void LoadKeys()
    {
        try
        {
            if (!File.Exists(settings)) return;
            string[] lines = File.ReadAllLines(settings);
            Keys[] parsed = new Keys[keys.Length];
            bool legacy = lines.Length == 3;
            if (!legacy && lines.Length != keys.Length + clicks.Length) { readFailed = true; return; }
            for (int i = 0; i < (legacy ? 3 : keys.Length); i++)
            {
                Keys k;
                if (!Enum.TryParse(lines[i], out k) ||
                    !Supported(k) || Array.IndexOf(parsed, k) >= 0)
                { readFailed = true; return; }
                parsed[legacy && i == 2 ? Actions.Stop : i] = k;
            }
            if (legacy)
            {
                for (int i = Actions.RightHold; i <= Actions.RightRepeat; i++)
                {
                    Keys candidate = keys[i];
                    for (Keys fallback = Keys.F1; Array.IndexOf(parsed, candidate) >= 0; fallback++)
                        candidate = Keys.Control | Keys.Shift | fallback;
                    parsed[i] = candidate;
                }
            }
            else
            {
                for (int i = 0; i < clicks.Length; i++)
                {
                    int rate;
                    if (int.TryParse(lines[keys.Length + i], out rate) && rate >= 1 && rate <= MaxRate)
                        clicks[i].Rate = rate;
                }
            }
            parsed.CopyTo(keys, 0);
        }
        catch (IOException) { readFailed = true; }
        catch (UnauthorizedAccessException) { readFailed = true; }
    }

    private void SaveSettings()
    {
        string temp = settings + ".tmp";
        try
        {
            var lines = new List<string>(Array.ConvertAll(keys, k => k.ToString()));
            foreach (ClickSequence sequence in clicks) lines.Add(sequence.Rate.ToString());
            File.WriteAllLines(temp, lines);
            if (File.Exists(settings)) File.Replace(temp, settings, null);
            else File.Move(temp, settings);
            notice.Text = "设置已保存。";
        }
        catch (Exception ex)
        {
            if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
            notice.Text = "设置已生效。配置文件暂时无法写入，本次设置未保存。";
        }
    }

    private int Register(Keys chord)
    {
        int mods = ((chord & Keys.Alt) != 0 ? 1 : 0) | ((chord & Keys.Control) != 0 ? 2 : 0) |
            ((chord & Keys.Shift) != 0 ? 4 : 0);
        int key = (int)(chord & Keys.KeyCode);
        int id = (mods << 8) | key;
        return NativeInput.RegisterHotKey(Handle, id, (uint)(0x4000 | mods), (uint)key) ? id : -1;
    }

    private void Unregister(int id)
    {
        if (id < 0) return;
        NativeInput.UnregisterHotKey(Handle, id);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        keyboardProc = OnKeyboard;
        keyboardHook = NativeInput.SetWindowsHookEx(13, keyboardProc, NativeInput.GetModuleHandle(null), 0);
        if (keyboardHook == IntPtr.Zero)
        {
            notice.Text = "Windows 无法启用键盘监听，请关闭后重新打开助手。";
            foreach (Button button in selectors) button.Enabled = false;
            foreach (Label status in statuses) status.Text = "未启用";
            return;
        }
        foreach (Keys key in ModifierKeysTracked)
            if (NativeInput.GetAsyncKeyState((int)key) < 0) pressedModifiers.Add(key);
        for (int i = 0; i < keys.Length; i++) binding[i] = Register(keys[i]);
        UpdateStatus();
        notice.Text = Array.IndexOf(binding, -1) >= 0 ? "有快捷键被占用，请在对应行换一个键。" :
            readFailed ? "无法读取原配置，已使用默认快捷键。" : "点击快捷键可改键，支持 Ctrl、Shift、Alt 自由组合。";
    }

    private void StartCapture(int row)
    {
        CancelCapture();
        if (!ReleaseAll()) return;
        captureRow = row;
        selectors[row].Text = "请按快捷键…";
        notice.Text = "按住修饰键，再按字母、数字或功能键。例如 Ctrl + Shift + K。Esc 取消。";
    }

    private void CancelCapture()
    {
        if (captureRow < 0) return;
        selectors[captureRow].Text = Display(keys[captureRow]);
        captureRow = -1;
        captureVersion++;
        notice.Text = "已取消改键。";
    }

    protected override void OnDeactivate(EventArgs e)
    {
        CancelCapture();
        base.OnDeactivate(e);
    }

    private void FinishCapture(Keys next)
    {
        int row = captureRow;
        CancelCapture();
        if ((next & Keys.KeyCode) == Keys.Escape) return;
        if (!Supported(next)) { notice.Text = "此按键不支持。点击快捷键可重新设置。"; return; }
        if (next == keys[row] && binding[row] >= 0) { notice.Text = "快捷键已确认。"; return; }
        int existing = Array.IndexOf(keys, next);
        int id = existing >= 0 && existing != row ? -1 : Register(next);
        if (id < 0) { notice.Text = "组合键已被占用，原快捷键仍然有效。"; return; }
        Unregister(binding[row]);
        binding[row] = id;
        keys[row] = next;
        selectors[row].Text = Display(next);
        UpdateStatus();
        SaveSettings();
    }

    private IntPtr OnKeyboard(int code, IntPtr message, IntPtr data)
    {
        if (code == 0)
        {
            var ev = (NativeInput.KeyEvent)Marshal.PtrToStructure(data, typeof(NativeInput.KeyEvent));
            if (ev.Extra != NativeInput.OwnInput && HandleKey((Keys)ev.Key, (ev.Flags & 0x80) == 0))
                return new IntPtr(1);
        }
        return NativeInput.CallNextHookEx(IntPtr.Zero, code, message, data);
    }

    private bool HandleKey(Keys key, bool down)
    {
        if (Array.IndexOf(ModifierKeysTracked, key) >= 0)
        {
            if (down) pressedModifiers.Add(key);
            else pressedModifiers.Remove(key);
            // Physical Ctrl release must not cancel a latched left Ctrl.
            return key == Keys.LControlKey && !down && held[Actions.CtrlHold];
        }
        if (!down) return consumed.Remove(key);
        if (consumed.Contains(key)) return true;
        if (pressedModifiers.Contains(Keys.LWin) || pressedModifiers.Contains(Keys.RWin)) return false;
        Keys chord = key;
        if (pressedModifiers.Contains(Keys.LControlKey) || pressedModifiers.Contains(Keys.RControlKey)) chord |= Keys.Control;
        if (pressedModifiers.Contains(Keys.LShiftKey) || pressedModifiers.Contains(Keys.RShiftKey)) chord |= Keys.Shift;
        if (pressedModifiers.Contains(Keys.LMenu) || pressedModifiers.Contains(Keys.RMenu)) chord |= Keys.Alt;
        int row = Array.IndexOf(keys, chord);
        bool capture = captureRow >= 0;
        if (!capture && (row < 0 || binding[row] < 0)) return false;
        // Keep file I/O and input injection outside the low-level callback.
        if (!NativeInput.PostMessage(Handle, capture ? CaptureMessage : ShortcutMessage, (IntPtr)(int)chord,
                (IntPtr)(capture ? captureVersion : row))) return false;
        consumed.Add(key);
        return true;
    }

    private bool SetHeld(int action, bool down)
    {
        if (held[action] == down) return true;
        // If the user still holds left Ctrl, its eventual physical key-up releases it.
        bool physicalCtrlRetainsKey = action == Actions.CtrlHold && !down && pressedModifiers.Contains(Keys.LControlKey);
        if (!physicalCtrlRetainsKey && !send(action, down))
        {
            notice.Text = "Windows 未接受输入。请切回游戏重试，或手动按下并松开对应键。";
            return false;
        }
        held[action] = down;
        return true;
    }

    private bool StopClicks(ClickSequence sequence)
    {
        sequence.Running = false;
        return SetHeld(sequence.Button, false);
    }

    private bool PressClick(ClickSequence sequence, double now)
    {
        // Give games time to observe both edges. Skip missed beats after a UI stall.
        if (!SetHeld(sequence.Button, true))
        {
            sequence.Running = false;
            return false;
        }
        sequence.ReleaseAt = now + Math.Min(40, sequence.Period / 2);
        sequence.NextDown += sequence.Period;
        if (sequence.NextDown <= now) sequence.NextDown = now + sequence.Period;
        return true;
    }

    private void TickClicks()
    {
        double now = clock.Elapsed.TotalMilliseconds;
        foreach (ClickSequence sequence in clicks)
        {
            if (!sequence.Running) continue;
            if (held[sequence.Button])
            {
                if (now >= sequence.ReleaseAt && !SetHeld(sequence.Button, false))
                {
                    sequence.Running = false;
                    UpdateStatus();
                }
            }
            else if (now >= sequence.NextDown && !PressClick(sequence, now)) UpdateStatus();
        }
        clickTimer.Enabled = clicks[0].Running || clicks[1].Running;
    }

    private bool Toggle(int row)
    {
        if (row == Actions.CtrlHold) return SetHeld(row, !held[row]);
        bool repeat = row == Actions.LeftRepeat || row == Actions.RightRepeat;
        ClickSequence sequence = clicks[row == Actions.LeftHold || row == Actions.LeftRepeat ? 0 : 1];
        if (sequence.Running) return StopClicks(sequence) && (repeat || SetHeld(row, true));
        if (!repeat) return SetHeld(row, !held[row]);
        if (!SetHeld(sequence.Button, false)) return false;
        double now = clock.Elapsed.TotalMilliseconds;
        sequence.NextDown = now;
        sequence.Running = true;
        return PressClick(sequence, now);
    }

    private void UpdateStatus()
    {
        for (int i = 0; i < statuses.Length; i++)
        {
            bool repeat = i == Actions.LeftRepeat || i == Actions.RightRepeat;
            bool active = repeat ? clicks[i - Actions.LeftRepeat].Running : i < held.Length && held[i];
            if ((i == Actions.LeftHold && clicks[0].Running) || (i == Actions.RightHold && clicks[1].Running))
                active = false;
            statuses[i].Text = binding[i] < 0 ? "快捷键冲突" : active ? (repeat ? "正在连点" : "正在长按")
                : i == Actions.Stop ? "可用" : "未启动";
            statuses[i].ForeColor = active ? Color.Firebrick : Muted;
        }
    }

    private bool ReleaseAll()
    {
        clickTimer.Stop();
        foreach (ClickSequence sequence in clicks) sequence.Running = false;
        bool released = true;
        for (int i = 0; i < held.Length; i++)
            if (!SetHeld(i, false)) released = false;
        UpdateStatus();
        if (!released) return false;
        notice.Text = "已停止所有连点并松开长按。";
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == CaptureMessage)
        {
            if (captureRow >= 0 && m.LParam.ToInt32() == captureVersion)
                FinishCapture((Keys)m.WParam.ToInt32());
            return;
        }
        if (m.Msg == ShortcutMessage)
        {
            int row = m.LParam.ToInt32();
            if (captureRow >= 0 || row < 0 || row >= keys.Length || keys[row] != (Keys)m.WParam.ToInt32()) return;
            if (row == Actions.Stop) ReleaseAll();
            else
            {
                if (Toggle(row)) notice.Text = "按 " + Display(keys[Actions.Stop]) + " 可停止全部操作。";
                UpdateStatus();
                clickTimer.Enabled = clicks[0].Running || clicks[1].Running;
            }
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!ReleaseAll() && e.CloseReason == CloseReason.UserClosing)
            e.Cancel = true;
        base.OnFormClosing(e);
        if (!e.Cancel)
        {
            foreach (int id in binding) Unregister(id);
            if (keyboardHook != IntPtr.Zero) NativeInput.UnhookWindowsHookEx(keyboardHook);
            clickTimer.Dispose();
        }
    }
}

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    private static void Main()
    {
        bool first;
        using (Mutex mutex = new Mutex(true, @"Local\GameHoldAssistant_B41DA4C8", out first))
        {
            if (!first)
            {
                MessageBox.Show("助手已在运行，可从任务栏打开。", "游戏长按助手");
                return;
            }
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string settings = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "快捷键.ini");
            using (AssistantWindow window = new AssistantWindow(NativeInput.Send, settings))
                Application.Run(window);
        }
    }
}

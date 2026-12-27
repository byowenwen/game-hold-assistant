using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class Actions
{
    internal const int LeftHold = 0, CtrlHold = 1, RightHold = 2;
    internal const int LeftRepeat = 3, RightRepeat = 4, Stop = 5, Visibility = 6;
    internal const int StopInputs = 7, StopSpeed = 8, FirstSpeed = 9, MaxSpeeds = 8, Count = FirstSpeed + MaxSpeeds;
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
    internal static extern uint SendInput(uint count, ref Input input, int size);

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

internal sealed class WorkspaceSplitter : SplitContainer
{
    private bool hovered;

    internal WorkspaceSplitter()
    {
        BackColor = Color.White;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        bool over = SplitterRectangle.Contains(e.Location);
        if (over == hovered) return;
        hovered = over;
        Invalidate(SplitterRectangle);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hovered = false;
        Invalidate(SplitterRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Panel1Collapsed || Panel2Collapsed) return;
        Rectangle r = SplitterRectangle;
        if (r.Width < 1 || r.Height < 1) return;
        e.Graphics.FillRectangle(Brushes.White, r);
        int x = r.Left + r.Width / 2;
        int y = r.Top + r.Height / 2;
        using (Pen line = new Pen(Color.FromArgb(210, 223, 222)))
            e.Graphics.DrawLine(line, x, r.Top, x, r.Bottom - 1);
        using (Pen grip = new Pen(hovered || Focused ? Color.FromArgb(0, 105, 90) : Color.FromArgb(128, 162, 158),
            Math.Max(3, r.Width / 3)))
        {
            var state = e.Graphics.Save();
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            grip.StartCap = grip.EndCap = System.Drawing.Drawing2D.LineCap.Round;
            int half = Math.Min(Font.Height * 2 / 3, r.Height / 2);
            e.Graphics.DrawLine(grip, x, y - half, x, y + half);
            e.Graphics.Restore(state);
        }
    }
}

internal sealed class SpeedEditor : NumericUpDown, IMessageFilter
{
    protected override void OnEnter(EventArgs e)
    {
        base.OnEnter(e);
        Application.AddMessageFilter(this);
    }

    protected override void OnLeave(EventArgs e)
    {
        Application.RemoveMessageFilter(this);
        base.OnLeave(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Application.RemoveMessageFilter(this);
        base.Dispose(disposing);
    }

    public bool PreFilterMessage(ref Message message)
    {
        // Labels and pane backgrounds receive mouse clicks without taking focus.
        const int LeftDown = 0x0201, RightDown = 0x0204, MiddleDown = 0x0207, TitleLeftDown = 0x00A1;
        if (message.Msg != LeftDown && message.Msg != RightDown &&
            message.Msg != MiddleDown && message.Msg != TitleLeftDown) return false;
        Control target = Control.FromChildHandle(message.HWnd);
        Form form = FindForm();
        if (ContainsFocus && form != null && target != null && target.FindForm() == form &&
            target != this && !Contains(target))
        {
            CommitText();
            form.ActiveControl = null;
        }
        return false;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        var wheel = e as HandledMouseEventArgs;
        if (wheel != null) wheel.Handled = true;
    }

    protected override void OnValidated(EventArgs e)
    {
        CommitText();
        base.OnValidated(e);
    }

    private void CommitText()
    {
        // Reformat even when the typed number is equal to the previous value.
        decimal number = decimal.Round(Value, DecimalPlaces, MidpointRounding.AwayFromZero);
        Value = number;
        Text = number.ToString("F2", CultureInfo.CurrentCulture);
        UserEdit = false;
    }
}

internal sealed class GameSpeedDisplay : TableLayoutPanel
{
    private readonly Label multiplier = new Label();
    private readonly Label gameName = new Label();
    internal event Action PopOut;

    internal GameSpeedDisplay(Font font, bool canPopOut)
    {
        Font = font;
        int em = font.Height;
        BackColor = Color.FromArgb(239, 247, 245);
        Padding = new Padding(em / 2, em / 4, em / 2, em / 4);
        multiplier.Font = new Font(font.FontFamily, 25, FontStyle.Bold);
        Height = Padding.Vertical + multiplier.PreferredHeight + font.Height + em / 2;
        MinimumSize = new Size(0, Height);
        ColumnCount = 2;
        RowCount = 2;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.Absolute, font.Height + em / 4));
        AccessibleName = "当前游戏速度";
        if (canPopOut)
        {
            var open = new LinkLabel { Text = "独立窗口", AutoSize = true, Anchor = AnchorStyles.Top | AnchorStyles.Right,
                LinkColor = Color.FromArgb(0, 105, 90), Margin = Padding.Empty };
            open.LinkClicked += delegate { if (PopOut != null) PopOut(); };
            Controls.Add(open, 1, 0);
        }
        multiplier.AutoSize = true;
        multiplier.ForeColor = Color.FromArgb(0, 105, 90);
        multiplier.Dock = DockStyle.Fill;
        multiplier.TextAlign = ContentAlignment.MiddleLeft;
        multiplier.Margin = Padding.Empty;
        multiplier.AccessibleName = "当前游戏倍率";
        Controls.Add(multiplier, 0, 0);
        gameName.AutoEllipsis = true;
        gameName.Dock = DockStyle.Fill;
        gameName.TextAlign = ContentAlignment.MiddleLeft;
        gameName.Margin = Padding.Empty;
        gameName.ForeColor = Color.FromArgb(76, 94, 104);
        gameName.AccessibleName = "当前游戏进程";
        Controls.Add(gameName, 0, 1);
        SetColumnSpan(gameName, 2);
        SetReading("CE 未连接", null);
    }

    internal void SetReading(string context, string speed)
    {
        multiplier.Text = speed ?? "—";
        gameName.Text = context;
    }
}

internal sealed partial class AssistantWindow : Form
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
    private static readonly Keys[] DefaultKeys = {
        Keys.Alt | Keys.D1, Keys.Alt | Keys.D2, Keys.Alt | Keys.D3,
        Keys.Alt | Keys.Q, Keys.Alt | Keys.W, Keys.Control | Keys.Alt | Keys.S, Keys.Alt | Keys.X,
        Keys.Alt | Keys.S, Keys.Control | Keys.S,
        Keys.Control | Keys.D1, Keys.Control | Keys.D2, Keys.Control | Keys.D3,
        Keys.Control | Keys.D4, Keys.Control | Keys.D5, Keys.Control | Keys.D6,
        Keys.Control | Keys.D7, Keys.Control | Keys.D8 };
    private readonly Keys[] keys = (Keys[])DefaultKeys.Clone();
    private readonly decimal[] speeds = { 1m, 2m, 4m, 6m, 8m, 10m, 12m, 16m };
    private readonly Button[] speedButtons = new Button[Actions.MaxSpeeds];
    private readonly ComboBox speedCountBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
        AccessibleName = "游戏变速档位数量" };
    private int speedCount = 3;
    private bool fitSpeedRows;
    private int ActiveRows { get { return Actions.FirstSpeed + speedCount; } }
    private readonly NumericUpDown[] profileEditors = new NumericUpDown[2 + Actions.MaxSpeeds];
    private bool restoringProfile;
    private readonly int[] binding = new int[Actions.Count];
    private readonly bool[] held = new bool[3];
    private readonly Button[] selectors = new Button[Actions.Count];
    private readonly Label[] statuses = new Label[Actions.Count];
    private readonly NotifyIcon hiddenIcon = new NotifyIcon();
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
    private readonly CeWorkspace ceWorkspace;
    private enum CePosition { Right, Left, Tab }
    private CePosition cePosition = CePosition.Right;
    private string ceVersion;
    private string cePath;
    private enum MenuPosition { Left, Center, Right }
    private MenuPosition menuPosition = MenuPosition.Left;
    private readonly FlowLayoutPanel menu = new FlowLayoutPanel { AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
    private readonly Panel inputs = new Panel { Dock = DockStyle.Fill };
    private readonly Panel game = new Panel { Dock = DockStyle.Fill, Visible = false };
    private readonly RadioButton inputTab, gameTab;
    private readonly Button sidebarToggle = new Button { Text = "收起 CE", AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, UseVisualStyleBackColor = true };
    private readonly SplitContainer split = new WorkspaceSplitter { Dock = DockStyle.Fill };
    private readonly Panel inputPane = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White };
    private int inputWidth;
    private bool sidebarCollapsed;
    private int savedCeWidth, collapsedWidthChange;
    private readonly Func<int, bool, bool> send;
    private readonly string settings;
    private bool readFailed;

    internal AssistantWindow(Func<int, bool, bool> send, string settings)
    {
        this.send = send;
        this.settings = settings;
        for (int i = 0; i < binding.Length; i++) binding[i] = -1;
        LoadKeys();
        Text = "游戏长按助手";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        Icon = Icon.ExtractAssociatedIcon(typeof(AssistantWindow).Assembly.Location);
        hiddenIcon.Icon = Icon;
        hiddenIcon.Text = "游戏长按助手（双击显示）";
        hiddenIcon.DoubleClick += delegate { ShowAssistant(); };
        SuspendLayout();
        Font = new Font("Microsoft YaHei UI", 10);
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.White;
        int em = Font.Height;
        TableLayoutPanel grid = new TableLayoutPanel();
        grid.SuspendLayout();
        grid.AutoSize = true;
        grid.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        grid.Padding = new Padding(em, em, 0, em);
        grid.ColumnCount = 4;
        int speedHeading = 3 + Actions.FirstSpeed;
        int footerRow = speedHeading + 1 + speeds.Length;
        grid.RowCount = footerRow + 4;
        for (int col = 0; col < grid.ColumnCount; col++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int row = 0; row < grid.RowCount; row++) grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var speed = new Label { Text = "CE 未连接", Dock = DockStyle.Bottom,
            TextAlign = ContentAlignment.MiddleLeft, Height = 2 * em, Padding = new Padding(em / 2, 0, 0, 0) };
        inputs.Controls.Add(split);
        split.Panel2Collapsed = true;
        split.SplitterWidth = Math.Max(8, em / 2);
        split.Panel1.Controls.Add(inputPane);
        inputPane.Controls.Add(grid);
        ceWorkspace = new CeWorkspace(speed) { PreferredVersion = ceVersion, CustomPath = cePath };
        ceWorkspace.ReadyToClose += delegate { BeginInvoke(new Action(Close)); };
        ceWorkspace.BackColor = SystemColors.Control;
        game.Controls.Add(ceWorkspace);
        Panel settingsPage = CreateSettingsPage();
        Panel recordingPage = MacroPage();
        InitMacros();
        var pages = new Panel { Dock = DockStyle.Fill, TabIndex = 1 };
        pages.Controls.AddRange(new Control[] { inputs, game, recordingPage, settingsPage });
        pages.Controls.Add(menu);
        menu.BringToFront();
        menu.SizeChanged += delegate
        {
            game.Padding = recordingPage.Padding = settingsPage.Padding = new Padding(0, menu.Height, 0, 0);
            AlignMenu();
        };
        pages.ClientSizeChanged += delegate { AlignMenu(); };
        split.Layout += delegate { AlignMenu(); };
        split.SplitterMoving += delegate(object sender, SplitterCancelEventArgs e) { AlignMenu(e.SplitX); };
        split.SplitterMoved += delegate { AlignMenu(); };
        split.MouseCaptureChanged += delegate { AlignMenu(); };
        inputTab = AddTab("长按与连点", inputs);
        gameTab = AddTab("CE 变速与数值", game);
        scriptTab = AddTab("脚本录制", recordingPage);
        AddTab("设置", settingsPage);
        sidebarToggle.Click += delegate { ToggleSidebar(); };
        menu.Controls.Add(sidebarToggle);
        inputTab.Checked = true;
        Controls.Add(pages);
        Controls.Add(speed);
        Label title = AddLabel(grid, "游戏长按助手", 0, 0, 19, Ink, true);
        grid.SetColumnSpan(title, 4);
        Label hint = AddLabel(grid, "按一次启动，再按一次停止。同一鼠标键可以在长按和连点之间切换。", 0, 1, 10, Muted, false);
        hint.Margin = new Padding(0, 0, 0, em);
        grid.SetColumnSpan(hint, 4);
        string[] headings = { "操作", "快捷键", "每分钟点击次数", "状态" };
        for (int col = 0; col < headings.Length; col++)
            AddLabel(grid, headings[col], col, 2, 9, Muted, false);
        string[] speedHeadings = { "游戏倍速", "切换快捷键", "倍率（×）", "状态" };
        for (int col = 0; col < speedHeadings.Length; col++)
            AddLabel(grid, speedHeadings[col], col, speedHeading, 10, Ink, true).Margin = new Padding(0, em / 2, em, em / 5);
        string[] actions = { "左键长按", "左 Ctrl 长按", "右键长按", "左键连点", "右键连点", "全部停止", "显示 / 隐藏助手",
            "停止连点与长按", "停止变速", "档位一", "档位二", "档位三", "档位四", "档位五", "档位六", "档位七", "档位八" };
        for (int i = 0; i < keys.Length; i++)
        {
            int row = i;
            int gridRow = i < Actions.FirstSpeed ? 3 + i : 4 + i;
            if (i < Actions.FirstSpeed) AddLabel(grid, actions[i], 0, gridRow, 11, Ink, true);
            Button edit = new Button();
            edit.Text = Display(keys[i]);
            edit.AccessibleName = "修改" + actions[i] + "快捷键";
            edit.AutoSize = true;
            edit.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            edit.Dock = DockStyle.Fill;
            edit.Margin = new Padding(0, em / 5, em, em / 5);
            edit.Click += delegate { StartCapture(row); };
            edit.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right) ClearBinding(row);
            };
            grid.Controls.Add(edit, 1, gridRow);
            selectors[i] = edit;
            statuses[i] = AddLabel(grid, "", 3, gridRow, 10, Muted, false);
            if (row == Actions.LeftRepeat || row == Actions.RightRepeat)
            {
                ClickSequence sequence = clicks[row - Actions.LeftRepeat];
                NumericUpDown rate = new NumericUpDown();
                profileEditors[row - Actions.LeftRepeat] = rate;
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
                    if (!restoringProfile) SaveSettings();
                };
                grid.Controls.Add(rate, 2, gridRow);
            }
            if (row >= Actions.FirstSpeed)
            {
                int slot = row - Actions.FirstSpeed;
                var toggle = new Button { Tag = actions[i], AccessibleName = actions[i] + "切换倍率",
                    FlatStyle = FlatStyle.Flat, Dock = DockStyle.Fill, AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = edit.Margin };
                toggle.Click += delegate
                {
                    CancelCapture();
                    ValidateChildren();
                    notice.Text = ceWorkspace.ToggleSpeed(speeds[slot]);
                };
                speedButtons[slot] = toggle;
                grid.Controls.Add(toggle, 0, gridRow);
                var rate = new SpeedEditor { Minimum = 0.1m, Maximum = 16m, DecimalPlaces = 2,
                    Increment = 0.25m, Value = speeds[slot], Width = 5 * em, Anchor = AnchorStyles.Left,
                    AccessibleName = actions[row] + "游戏倍率" };
                profileEditors[clicks.Length + slot] = rate;
                rate.ValueChanged += delegate
                {
                    speeds[slot] = rate.Value;
                    RefreshSpeedButton(slot);
                    if (!restoringProfile) SaveSettings();
                };
                grid.Controls.Add(rate, 2, gridRow);
                RefreshSpeedButton(slot);
            }
        }
        var stops = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, em / 2, 0, em / 4) };
        grid.Controls.Add(stops, 0, footerRow);
        grid.SetColumnSpan(stops, 4);
        AddStopButton(stops, "全部停止", true, StopAll);
        AddStopButton(stops, "停止连点并松开长按", false, delegate { ReleaseAll(); });
        AddStopButton(stops, "停止变速", false, delegate { notice.Text = ceWorkspace.StopSpeed(""); });
        var readout = new GameSpeedDisplay(Font, true) { Dock = DockStyle.Fill,
            Margin = new Padding(0, em / 2, 0, em / 4) };
        grid.Controls.Add(readout, 0, footerRow + 1);
        grid.SetColumnSpan(readout, 4);
        Form speedWindow = null;
        GameSpeedDisplay floatingReadout = null;
        string currentGame = "CE 未连接", currentSpeed = null;
        ceWorkspace.SpeedReadingChanged += delegate(string context, string rate)
        {
            currentGame = context;
            currentSpeed = rate;
            for (int i = 0; i < speeds.Length; i++) RefreshSpeedButton(i);
            readout.SetReading(context, rate);
            if (floatingReadout != null) floatingReadout.SetReading(context, rate);
        };
        readout.PopOut += delegate
        {
            if (speedWindow != null) { speedWindow.Activate(); return; }
            floatingReadout = new GameSpeedDisplay(Font, false) { Dock = DockStyle.Fill };
            speedWindow = new Form { Text = "当前游戏速度", TopMost = true, ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual, FormBorderStyle = FormBorderStyle.FixedToolWindow,
                ClientSize = new Size(14 * em, floatingReadout.Height), Font = Font };
            Rectangle area = Screen.FromControl(this).WorkingArea;
            speedWindow.Location = new Point(area.Right - speedWindow.Width - em, area.Top + em);
            floatingReadout.SetReading(currentGame, currentSpeed);
            speedWindow.Controls.Add(floatingReadout);
            speedWindow.FormClosed += delegate { floatingReadout = null; speedWindow = null; };
            speedWindow.Show();
        };
        FormClosed += delegate { if (speedWindow != null) speedWindow.Close(); };
        grid.Controls.Add(pinnedPanel, 0, footerRow + 2);
        grid.SetColumnSpan(pinnedPanel, 4);
        RefreshPins();
        notice = AddLabel(grid, "", 0, footerRow + 3, 9, Muted, false);
        ceWorkspace.SpeedFeedback += delegate(string text) { notice.Text = text; };
        notice.Margin = new Padding(0, em / 5, 0, em / 5);
        grid.SetColumnSpan(notice, 4);
        ShowSpeedRows(speedCount);
        grid.ResumeLayout(true);
        Size natural = grid.PreferredSize;
        // The grid only measures visible rows after leaving the settings page.
        inputs.VisibleChanged += delegate
        {
            if (!fitSpeedRows || !inputs.Visible) return;
            fitSpeedRows = false;
            if (WindowState != FormWindowState.Normal) return;
            Rectangle area = Screen.FromControl(this).WorkingArea;
            int needed = grid.PreferredSize.Height + menu.Height + speed.Height + Height - ClientSize.Height + em;
            int height = Math.Min(needed, area.Height);
            if (height > Height)
                SetBounds(Left, Math.Min(Top, area.Bottom - height), Width, height);
        };
        // Wrap spanning text to the viewport; only the actual control columns require scrolling.
        inputPane.ClientSizeChanged += delegate
        {
            int width = Math.Max(6 * em, inputPane.ClientSize.Width - grid.Padding.Horizontal);
            Size limit = new Size(width, 0);
            if (hint.MaximumSize != limit) hint.MaximumSize = limit;
            if (notice.MaximumSize != limit) notice.MaximumSize = limit;
        };
        inputWidth = natural.Width + SystemInformation.VerticalScrollBarWidth;
        int initialWidth = cePosition == CePosition.Tab ? natural.Width + em : inputWidth + 32 * em;
        ClientSize = new Size(Math.Min(Screen.FromControl(this).WorkingArea.Width - em, initialWidth),
            Math.Min(Screen.FromControl(this).WorkingArea.Height - 3 * em, natural.Height + 5 * em));
        gameTab.CheckedChanged += delegate
        {
            if (!gameTab.Checked) return;
            Rectangle area = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(area.Width, Math.Max(Width, 42 * em)), Math.Min(area.Height, Math.Max(Height, 30 * em)));
            Left = Math.Max(area.Left, Math.Min(Left, area.Right - Width));
            Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - Height));
            ceWorkspace.StartEngine();
        };
        ResumeLayout(true);
        Shown += delegate { if (cePosition != CePosition.Tab) ceWorkspace.StartEngine(); };
        clickTimer.Interval = 15;
        clickTimer.Tick += delegate { TickClicks(); };
    }

    private void AddStopButton(FlowLayoutPanel parent, string text, bool primary, Action action)
    {
        int em = Font.Height;
        var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(em / 2, em / 5, em / 2, em / 5), Margin = new Padding(0, 0, em / 3, 0),
            FlatStyle = FlatStyle.Flat, BackColor = primary ? Teal : Color.White, ForeColor = primary ? Color.White : Teal };
        button.FlatAppearance.BorderColor = Teal;
        button.Click += delegate { CancelCapture(); action(); };
        parent.Controls.Add(button);
    }

    private RadioButton AddTab(string title, Panel page)
    {
        var tab = new RadioButton { Text = title, Appearance = Appearance.Button, AutoSize = true,
            TextAlign = ContentAlignment.MiddleCenter, Margin = Padding.Empty, UseVisualStyleBackColor = true,
            AccessibleRole = AccessibleRole.PageTab };
        tab.CheckedChanged += delegate { if (tab.Checked) CancelCapture(); page.Visible = tab.Checked; };
        menu.Controls.Add(tab);
        return tab;
    }

    private void AlignMenu()
    {
        AlignMenu(split.SplitterDistance);
    }

    private void AlignMenu(int divider)
    {
        if (menu.Parent == null) return;
        int available = Math.Max(0, menu.Parent.ClientSize.Width - menu.Width);
        int left = 0;
        if (menuPosition == MenuPosition.Right) left = available;
        if (menuPosition == MenuPosition.Center)
        {
            if (cePosition == CePosition.Tab) left = available / 2;
            else if (sidebarCollapsed)
            {
                // Keep the former divider as the anchor, accounting for the compact window's new width.
                int inset = savedCeWidth + split.SplitterWidth - collapsedWidthChange;
                left = cePosition == CePosition.Left ? inset : available - inset;
            }
            else if (cePosition == CePosition.Left) left = divider + split.SplitterWidth;
            else left = divider - menu.Width;
        }
        menu.Left = Math.Max(0, Math.Min(left, available));
        bool singlePane = cePosition == CePosition.Tab || sidebarCollapsed;
        split.Panel1.Padding = new Padding(0, singlePane || menu.Left < divider ? menu.Height : 0, 0, 0);
        split.Panel2.Padding = new Padding(0, singlePane || menu.Right > divider + split.SplitterWidth ? menu.Height : 0, 0, 0);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (pickingWindow && (keyData & Keys.KeyCode) == Keys.Escape)
        {
            CancelWindowPick();
            return true;
        }
        if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab))
        {
            int count = menu.Controls.Count;
            int step = (keyData & Keys.Shift) == 0 ? 1 : count - 1;
            for (int i = 0; i < count; i++)
            {
                var current = menu.Controls[i] as RadioButton;
                if (current == null || !current.Checked) continue;
                for (int offset = 1; offset <= count; offset++)
                {
                    var tab = menu.Controls[(i + step * offset) % count] as RadioButton;
                    if (tab == null || !tab.Visible) continue;
                    tab.Checked = true;
                    tab.Focus();
                    break;
                }
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void RefreshSpeedButton(int slot)
    {
        var button = speedButtons[slot];
        bool active = speeds[slot] != 1m && ceWorkspace.CurrentRate == speeds[slot];
        button.Text = active ? "恢复 1×" : button.Tag + "  " + speeds[slot].ToString("0.##") + "×";
        button.BackColor = active ? Color.Firebrick : Color.White;
        button.ForeColor = active ? Color.White : Teal;
        button.FlatAppearance.BorderColor = active ? Color.Firebrick : Teal;
    }

    private void ShowSpeedRows(int count)
    {
        if (count > speedCount && !inputs.Visible) fitSpeedRows = true;
        speedCount = count;
        speedCountBox.SelectedItem = count;
        Control grid = speedButtons[0].Parent;
        grid.SuspendLayout();
        for (int i = 0; i < speeds.Length; i++)
        {
            int row = Actions.FirstSpeed + i;
            speedButtons[i].Visible = selectors[row].Visible = statuses[row].Visible =
                profileEditors[clicks.Length + i].Visible = i < count;
        }
        grid.ResumeLayout(true);
    }

    private void ChangeSpeedCount(int count)
    {
        CancelCapture();
        int oldEnd = ActiveRows;
        ShowSpeedRows(count);
        for (int row = ActiveRows; row < oldEnd; row++)
        {
            Unregister(binding[row]);
            binding[row] = -1;
        }
        if (keyboardHook != IntPtr.Zero)
            for (int row = oldEnd; row < ActiveRows; row++) binding[row] = Register(keys[row]);
        UpdateStatus();
        if (!SaveSettings()) profileNotice.Text = notice.Text;
    }

    private const string CeDownload = "https://www.cheatengine.org/downloads.php";
    private const string ScriptDownload = "https://github.com/byowenwen/game-hold-assistant/releases/latest/download/GameHoldStatus.lua";
    private const string CeHistory = "https://github.com/cheat-engine/cheat-engine/releases/tag/";

    private LinkLabel SetupLink(string text, Action action)
    {
        var link = new LinkLabel { Text = text, AutoSize = true, LinkColor = Teal,
            Margin = new Padding(Font.Height / 2, 2, 0, 2), Anchor = AnchorStyles.Left };
        link.LinkClicked += delegate { action(); };
        return link;
    }

    private LinkLabel WebLink(string text, string url, Label hint)
    {
        return SetupLink(text, delegate
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception)
            {
                hint.Text = "无法打开浏览器，请手动访问 " + url;
                hint.ForeColor = Color.Firebrick;
            }
        });
    }

    private void ShowCeGuide()
    {
        int em = Font.Height;
        Rectangle area = Screen.FromControl(this).WorkingArea;
        using (var guide = new Form { Text = "CE 连接教程", Font = Font, BackColor = Color.White,
            AutoScaleMode = AutoScaleMode.None, ShowInTaskbar = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, Icon = Icon,
            ClientSize = new Size(Math.Min(28 * em, area.Width - 2 * em), Math.Min(29 * em, area.Height - 4 * em)) })
        {
            var body = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = false,
                FlowDirection = FlowDirection.TopDown, Padding = new Padding(em, em / 2, em, em) };
            int width = guide.ClientSize.Width - 3 * em - SystemInformation.VerticalScrollBarWidth;
            var hint = new Label { AutoSize = true, ForeColor = Muted, MaximumSize = new Size(width, 0) };
            Action<string, string> step = delegate(string title, string detail)
            {
                body.Controls.Add(new Label { Text = title, ForeColor = Ink, Font = new Font(Font, FontStyle.Bold),
                    AutoSize = true, Margin = new Padding(3, em / 2, 3, 4) });
                body.Controls.Add(new Label { Text = detail, ForeColor = Ink, MaximumSize = new Size(width, 0),
                    AutoSize = true, UseMnemonic = false });
            };
            step("1   安装 Windows 64 位 CE", "推荐 7.7。7.4 已实测，7.5 仅核对过接口。旧版发布页可能只提供源码。已安装可跳过。");
            var links = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(width, 0) };
            links.Controls.Add(WebLink("官网下载 CE", CeDownload, hint));
            links.Controls.Add(WebLink("7.5 发布页", CeHistory + "7.5", hint));
            links.Controls.Add(WebLink("7.4 发布页", CeHistory + "7.4", hint));
            body.Controls.Add(links);
            step("2   选择并连接 CE", "在「设置 → CE 版本」点击「连接 CE」。若没有检测到，点击「选择 CE…」，选中安装目录里的 Cheat Engine.exe 或 cheatengine-x86_64.exe。助手会记住路径并连接。");
            step("3   自动配置脚本", "助手已内置脚本，缺少时会自动放入 CE 的 autorun 文件夹。若 Windows 提示需要写入权限，请确认后允许。已有同名文件会保留。");
            step("4   选择游戏", "点击 CE 左上角的电脑图标，选中正在运行的游戏。助手显示进程名和倍率后就可以切换档位。已启动的 CE 不会被强制关闭，切换路径后请保存工作并重启助手。");
            step("自动配置失败？", "可重新点击「连接 CE」，或手动将 GameHoldStatus.lua 放入 CE 安装目录下的 autorun 文件夹。若加载模块时报错，可尝试纯英文安装路径。");
            body.Controls.Add(WebLink("手动下载 GameHoldStatus.lua", ScriptDownload, hint));
            body.Controls.Add(hint);
            var close = new Button { Text = "关闭", DialogResult = DialogResult.Cancel,
                Dock = DockStyle.Bottom, Height = 2 * em, FlatStyle = FlatStyle.Flat, BackColor = Teal, ForeColor = Color.White };
            guide.Controls.Add(body);
            guide.Controls.Add(close);
            guide.CancelButton = close;
            guide.ShowDialog(this);
        }
    }

    private void ConnectSelectedCe(string exe, Label hint)
    {
        bool missing = !File.Exists(CeScript.Destination(exe));
        string issue;
        if (!CeScript.Prepare(exe, out issue))
        {
            hint.ForeColor = Color.Firebrick;
            hint.Text = issue;
            return;
        }
        hint.ForeColor = Teal;
        if (ceWorkspace.Running && (missing ||
            !string.Equals(ceWorkspace.RunningPath, exe, StringComparison.OrdinalIgnoreCase)))
        {
            hint.Text = "配置已就绪。当前 CE 仍在运行，请保存工作并重启助手。";
            return;
        }
        hint.Text = missing ? "已自动安装配套脚本。" : "配套脚本已就绪。";
        if (cePosition == CePosition.Tab) gameTab.Checked = true;
        else
        {
            if (sidebarCollapsed) ToggleSidebar();
            inputTab.Checked = true;
            ceWorkspace.StartEngine();
        }
    }

    private TableLayoutPanel SettingsSection()
    {
        var section = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.White, ForeColor = Ink, Padding = new Padding(Font.Height),
            Margin = Padding.Empty, ColumnCount = 1, GrowStyle = TableLayoutPanelGrowStyle.AddRows };
        section.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return section;
    }

    private Label SettingsTitle(string title)
    {
        return new Label { Text = title, AutoSize = true, Font = new Font(Font.FontFamily, 12, FontStyle.Bold),
            ForeColor = Ink, Margin = new Padding(0, 0, 0, Font.Height / 2), Anchor = AnchorStyles.Left };
    }

    private Label SettingLabel(string title)
    {
        return new Label { Text = title, AutoSize = true, ForeColor = Muted, Anchor = AnchorStyles.Left,
            Margin = new Padding(0, Font.Height / 3, Font.Height / 2, Font.Height / 3) };
    }

    private Button SettingButton(string text, Action action, bool primary = false)
    {
        int em = Font.Height;
        var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlatStyle = FlatStyle.Flat, ForeColor = primary ? Color.White : Teal,
            BackColor = primary ? Teal : Color.White, Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Padding = new Padding(em / 3, em / 10, em / 3, em / 10), Margin = new Padding(em / 3, 3, 0, 3) };
        button.FlatAppearance.BorderColor = primary ? Teal : Color.FromArgb(187, 209, 206);
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(0, 85, 73) : Color.FromArgb(236, 248, 245);
        button.Click += delegate { action(); };
        return button;
    }

    private void AddCeOptions(TableLayoutPanel options)
    {
        int em = Font.Height;
        options.ColumnCount = 3;
        options.ColumnStyles.Insert(0, new ColumnStyle(SizeType.AutoSize));
        options.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var hint = new Label { AutoSize = true, Dock = DockStyle.Top, ForeColor = Teal, UseMnemonic = false,
            Padding = new Padding(em / 2, em / 3, em / 2, em / 3), Margin = new Padding(0, em / 2, 0, 0) };
        hint.ForeColorChanged += delegate
        {
            hint.BackColor = hint.ForeColor == Color.Firebrick ? Color.FromArgb(255, 242, 240) : Color.FromArgb(236, 247, 244);
        };
        hint.BackColor = Color.FromArgb(236, 247, 244);
        var title = SettingsTitle("CE 连接");
        options.Controls.Add(title, 0, 0);
        var header = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right, WrapContents = false, Margin = new Padding(0, 0, 0, em / 2) };
        header.Controls.Add(SetupLink("连接教程", ShowCeGuide));
        header.Controls.Add(WebLink("下载 CE", CeDownload, hint));
        options.Controls.Add(header, 1, 0);
        options.SetColumnSpan(header, 2);
        options.Controls.Add(SettingLabel("CE 版本"), 0, 1);
        options.Controls.Add(SettingLabel("程序路径"), 0, 2);
        var versions = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, AccessibleName = "CE 版本" };
        versions.Items.Add("自动选择（优先新版）");
        versions.Items.AddRange(CeWorkspace.Versions);
        options.Controls.Add(versions, 1, 1);
        var path = new TextBox { ReadOnly = true, Multiline = true, AutoSize = false, AccessibleName = "CE 程序路径",
            Anchor = AnchorStyles.Left | AnchorStyles.Right, BackColor = Color.White,
            ForeColor = Muted, BorderStyle = BorderStyle.None, Margin = new Padding(5, em / 3, 3, em / 3) };
        options.Controls.Add(path, 1, 2);
        options.Controls.Add(hint, 0, 3);
        options.SetColumnSpan(hint, 3);
        bool fitting = false;
        Action fitPath = delegate
        {
            if (!path.Visible || fitting) return;
            fitting = true;
            path.BeginInvoke(new Action(delegate
            {
                fitting = false;
                if (path.IsDisposed || !path.Visible) return;
                int lines = path.GetLineFromCharIndex(path.TextLength) + 1;
                path.MinimumSize = new Size(0, Math.Max(lines, 1) * em + 3);
                path.Height = path.MinimumSize.Height;
                options.PerformLayout();
            }));
        };
        path.ClientSizeChanged += delegate { fitPath(); };
        Button connect = null;
        Func<string> refresh = delegate
        {
            Version version;
            string issue;
            string exe = ceWorkspace.ResolveEngine(out version, out issue);
            bool custom = !string.IsNullOrEmpty(cePath);
            int index = CeWorkspace.Versions.Length + 1;
            if (versions.Items.Count > index) versions.Items.RemoveAt(index);
            if (custom) versions.Items.Add("自定义路径" + (version == null ? "" : " · " + version));
            versions.SelectedIndex = custom ? index : Array.IndexOf(CeWorkspace.Versions, ceVersion) + 1;
            path.Text = custom ? cePath : exe ?? "未选择";
            fitPath();
            bool running = ceWorkspace.Running;
            bool same = running && string.Equals(ceWorkspace.RunningPath, exe, StringComparison.OrdinalIgnoreCase);
            connect.Text = exe == null ? "重新检测" : same ? "查看 CE" : "连接 CE";
            if (exe == null && !custom)
                issue = "未找到 CE" + (ceVersion == null ? "" : " " + ceVersion) + "，请手动选择安装路径。";
            hint.ForeColor = exe == null ? Color.Firebrick : Teal;
            hint.Text = issue ?? (same ? "CE " + version + " 已启动    ·    配套脚本已就绪"
                : running ? "已选择 CE " + version + "，请保存工作并重启助手以切换。"
                : "已检测到 CE " + version + "    ·    配套脚本已就绪");
            return exe;
        };
        Func<bool> save = delegate
        {
            ceWorkspace.CustomPath = cePath;
            ceWorkspace.PreferredVersion = ceVersion;
            refresh();
            if (SaveSettings()) return true;
            hint.Text = notice.Text;
            return false;
        };
        versions.SelectionChangeCommitted += delegate
        {
            if (versions.SelectedIndex > CeWorkspace.Versions.Length) return;
            ceVersion = versions.SelectedIndex == 0 ? null : CeWorkspace.Versions[versions.SelectedIndex - 1];
            cePath = null;
            save();
        };
        var browse = SettingButton("选择 CE…", delegate
        {
            using (var picker = new OpenFileDialog { Title = "选择 CE 程序，自动配置脚本并连接",
                Filter = "Cheat Engine|cheatengine-x86_64.exe;Cheat Engine.exe", RestoreDirectory = true })
            {
                if (File.Exists(path.Text)) picker.InitialDirectory = Path.GetDirectoryName(path.Text);
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string file = Path.Combine(Path.GetDirectoryName(picker.FileName), CeWorkspace.EngineFile);
                Version version;
                string issue;
                CeWorkspace.InspectEngine(file, out version, out issue);
                if (version == null) { hint.ForeColor = Color.Firebrick; hint.Text = issue; return; }
                cePath = file;
                ceVersion = null;
                bool saved = save();
                ConnectSelectedCe(file, hint);
                if (!saved) hint.Text += " 本次路径未保存，请检查助手目录权限。";
            }
        });
        options.Controls.Add(browse, 2, 2);
        connect = SettingButton("连接 CE", delegate
        {
            string exe = refresh();
            if (exe != null) ConnectSelectedCe(exe, hint);
        }, true);
        options.Controls.Add(connect, 2, 1);
        options.VisibleChanged += delegate { if (options.Visible) refresh(); };
    }

    private Panel CreateSettingsPage()
    {
        int em = Font.Height;
        int gap = 3 * em / 4;
        var page = new Panel { Dock = DockStyle.Fill, Visible = false, BackColor = Color.White };
        var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, BackColor = Color.FromArgb(243, 246, 248),
            AutoScroll = true, WrapContents = true };
        page.Controls.Add(layout);
        var connection = SettingsSection();
        var options = SettingsSection();
        var records = SettingsSection();
        AddCeOptions(connection);
        options.Controls.Add(SettingsTitle("变速与布局"));
        var countRow = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top,
            ColumnCount = 2, Margin = new Padding(0, 0, 0, em / 3) };
        countRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        countRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        countRow.Controls.Add(SettingLabel("游戏变速档位数量"));
        speedCountBox.Items.AddRange(new object[] { 3, 5, 8 });
        speedCountBox.Width = 6 * em;
        speedCountBox.Margin = Padding.Empty;
        speedCountBox.Anchor = AnchorStyles.Right;
        speedCountBox.FormattingEnabled = true;
        speedCountBox.Format += delegate(object sender, ListControlConvertEventArgs e) { e.Value = e.ListItem + " 档"; };
        speedCountBox.SelectedItem = speedCount;
        speedCountBox.SelectionChangeCommitted += delegate { ChangeSpeedCount((int)speedCountBox.SelectedItem); };
        countRow.Controls.Add(speedCountBox);
        options.Controls.Add(countRow);
        options.Controls.Add(SettingLabel("CE 显示位置"));
        var positions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = false,
            Margin = new Padding(0, 0, 0, em / 3) };
        options.Controls.Add(positions);
        string[] names = { "主界面右侧", "主界面左侧", "独立标签页" };
        foreach (CePosition position in Enum.GetValues(typeof(CePosition)))
        {
            var choice = new RadioButton { Text = names[(int)position], AutoSize = true, Checked = position == cePosition,
                Margin = new Padding(0, 3, em / 2, 3) };
            positions.Controls.Add(choice);
            choice.CheckedChanged += delegate
            {
                if (!choice.Checked || cePosition == position) return;
                cePosition = position;
                ApplyCePosition();
                if (position != CePosition.Tab) ceWorkspace.StartEngine();
                SaveSettings();
            };
        }
        options.Controls.Add(SettingLabel("顶部菜单位置"));
        var alignment = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top, WrapContents = false, Margin = Padding.Empty };
        options.Controls.Add(alignment);
        string[] menuNames = { "靠左", "居中（跟随分隔栏）", "靠右" };
        foreach (MenuPosition position in Enum.GetValues(typeof(MenuPosition)))
        {
            var choice = new RadioButton { Text = menuNames[(int)position], AutoSize = true, Checked = position == menuPosition,
                Margin = new Padding(0, 3, em / 2, 3) };
            alignment.Controls.Add(choice);
            choice.CheckedChanged += delegate
            {
                if (!choice.Checked || menuPosition == position) return;
                menuPosition = position;
                AlignMenu();
                SaveSettings();
            };
        }
        AddProfileControls(records);
        layout.Controls.AddRange(new Control[] { connection, options, records });
        options.Anchor = records.Anchor = AnchorStyles.Left | AnchorStyles.Top | AnchorStyles.Bottom;
        connection.Margin = records.Margin = new Padding(0, 0, 0, gap);
        // Let each section measure its own height, wrapping the lower pair on narrow windows.
        Action arrange = delegate
        {
            int available = layout.ClientSize.Width;
            if (available <= 0) return;
            int width = Math.Min(50 * em, Math.Max(20 * em, available - 2 * gap));
            int left = Math.Max(0, (available - width) / 2);
            bool wide = width >= 41 * em + gap;
            int column = wide ? (width - gap) / 2 : width;
            layout.SuspendLayout();
            layout.Padding = new Padding(left, gap, 0, 0);
            options.Margin = new Padding(0, 0, wide ? gap : 0, gap);
            connection.MinimumSize = connection.MaximumSize = new Size(width, 0);
            options.MinimumSize = options.MaximumSize = new Size(column, 0);
            records.MinimumSize = records.MaximumSize = new Size(wide ? width - gap - column : width, 0);
            layout.ResumeLayout(true);
        };
        bool queued = false;
        EventHandler reflow = delegate
        {
            if (!layout.Visible || queued) return;
            queued = true;
            layout.BeginInvoke(new Action(delegate
            {
                queued = false;
                if (!layout.IsDisposed && layout.Visible) arrange();
            }));
        };
        layout.ClientSizeChanged += reflow;
        layout.VisibleChanged += reflow;
        return page;
    }

    private void ApplyCePosition()
    {
        // Reparent the managed host before removing a tab. Its native CE child stays attached.
        inputTab.Checked = true;
        sidebarCollapsed = false;
        sidebarToggle.Text = "收起 CE";
        sidebarToggle.Visible = cePosition != CePosition.Tab;
        split.Panel1Collapsed = false;
        if (cePosition == CePosition.Tab)
        {
            gameTab.Visible = true;
            game.Controls.Add(ceWorkspace);
            split.Panel1.Controls.Add(inputPane);
            split.Panel2Collapsed = true;
            AlignMenu();
            return;
        }
        bool right = cePosition == CePosition.Right;
        var controls = right ? split.Panel1 : split.Panel2;
        var cePanel = right ? split.Panel2 : split.Panel1;
        controls.Controls.Add(inputPane);
        cePanel.Controls.Add(ceWorkspace);
        gameTab.Visible = false;
        Rectangle area = Screen.FromControl(this).WorkingArea;
        if (WindowState == FormWindowState.Normal)
        {
            Width = Math.Min(area.Width, Math.Max(Width, inputWidth + Font.Height * 32));
            Height = Math.Min(area.Height, Math.Max(Height, Font.Height * 27));
            Left = Math.Max(area.Left, Math.Min(Left, area.Right - Width));
            Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - Height));
        }
        split.Panel2Collapsed = false;
        split.FixedPanel = right ? FixedPanel.Panel1 : FixedPanel.Panel2;
        int available = split.ClientSize.Width - split.SplitterWidth;
        int controlsWidth = Math.Min(inputWidth, Math.Max(available / 2, available - Font.Height * 27));
        if (available >= split.Panel1MinSize + split.Panel2MinSize)
            split.SplitterDistance = Math.Max(split.Panel1MinSize,
                Math.Min(available - split.Panel2MinSize, right ? controlsWidth : available - controlsWidth));
        AlignMenu();
    }

    private void ToggleSidebar()
    {
        if (cePosition == CePosition.Tab) return;
        inputTab.Checked = true;
        bool ceLeft = cePosition == CePosition.Left;
        Rectangle area = Screen.FromControl(this).WorkingArea;
        if (!sidebarCollapsed)
        {
            savedCeWidth = (ceLeft ? split.Panel1 : split.Panel2).Width;
            sidebarCollapsed = true;
            if (ceLeft) split.Panel1Collapsed = true;
            else split.Panel2Collapsed = true;
            int oldWidth = Width;
            if (WindowState == FormWindowState.Normal)
            {
                int compact = Math.Max(menu.PreferredSize.Width + Width - ClientSize.Width,
                    Width - savedCeWidth - split.SplitterWidth);
                compact = Math.Min(compact, Width);
                SetBounds(ceLeft ? Right - compact : Left, Top, compact, Height);
            }
            collapsedWidthChange = oldWidth - Width;
        }
        else
        {
            if (WindowState == FormWindowState.Normal && collapsedWidthChange > 0)
            {
                int expanded = Math.Min(area.Width, Width + collapsedWidthChange);
                int x = Math.Max(area.Left, Math.Min(ceLeft ? Right - expanded : Left, area.Right - expanded));
                SetBounds(x, Top, expanded, Height);
            }
            sidebarCollapsed = false;
            if (ceLeft) split.Panel1Collapsed = false;
            else split.Panel2Collapsed = false;
            int available = split.ClientSize.Width - split.SplitterWidth;
            if (available >= split.Panel1MinSize + split.Panel2MinSize)
                split.SplitterDistance = Math.Max(split.Panel1MinSize, Math.Min(available - split.Panel2MinSize,
                    ceLeft ? savedCeWidth : available - savedCeWidth));
        }
        sidebarToggle.Text = sidebarCollapsed ? "展开 CE" : "收起 CE";
        AlignMenu();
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
        if (chord == Keys.None) return "未绑定";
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
        label.Margin = new Padding(0, Font.Height / 5, column == grid.ColumnCount - 1 ? 0 : Font.Height, Font.Height / 5);
        grid.Controls.Add(label, column, row);
        return label;
    }

    private static int ReadSpeedCount(ref string[] lines)
    {
        const string prefix = "SpeedCount=";
        if (lines.Length == 0 || !lines[lines.Length - 1].StartsWith(prefix, StringComparison.Ordinal)) return 0;
        int count;
        if (!int.TryParse(lines[lines.Length - 1].Substring(prefix.Length), out count)
            || (count != 3 && count != 5 && count != 8)) throw new InvalidDataException();
        Array.Resize(ref lines, lines.Length - 1);
        return count;
    }

    private void LoadKeys()
    {
        try
        {
            if (!File.Exists(settings)) return;
            string[] lines = File.ReadAllLines(settings);
            const string pathPrefix = "CePath=";
            if (lines.Length > 0 && lines[lines.Length - 1].StartsWith(pathPrefix, StringComparison.Ordinal))
            {
                cePath = lines[lines.Length - 1].Substring(pathPrefix.Length);
                Array.Resize(ref lines, lines.Length - 1);
            }
            int count = ReadSpeedCount(ref lines);
            const string versionPrefix = "CeVersion=";
            if (lines.Length > 0 && lines[lines.Length - 1].StartsWith(versionPrefix, StringComparison.Ordinal))
            {
                string saved = lines[lines.Length - 1].Substring(versionPrefix.Length);
                if (Array.IndexOf(CeWorkspace.Versions, saved) >= 0) ceVersion = saved;
                Array.Resize(ref lines, lines.Length - 1);
            }
            const string menuPrefix = "MenuPosition=";
            if (lines.Length > 0 && lines[lines.Length - 1].StartsWith(menuPrefix, StringComparison.Ordinal))
            {
                MenuPosition saved;
                if (Enum.TryParse(lines[lines.Length - 1].Substring(menuPrefix.Length), out saved)
                    && Enum.IsDefined(typeof(MenuPosition), saved)) menuPosition = saved;
                Array.Resize(ref lines, lines.Length - 1);
            }
            const string prefix = "CePosition=";
            if (lines.Length > 0 && lines[lines.Length - 1].StartsWith(prefix, StringComparison.Ordinal))
            {
                CePosition saved;
                if (Enum.TryParse(lines[lines.Length - 1].Substring(prefix.Length), out saved)
                    && Enum.IsDefined(typeof(CePosition), saved)) cePosition = saved;
                Array.Resize(ref lines, lines.Length - 1);
            }
            Keys[] parsed = new Keys[keys.Length];
            bool[] present = new bool[keys.Length];
            bool legacy = lines.Length == 3;
            const int oldFirstSpeed = 7;
            int storedSpeeds = count == 0 ? 3 : speeds.Length;
            int speedFormatKeys = lines.Length - clicks.Length - storedSpeeds;
            if (count != 0 && speedFormatKeys != keys.Length) { readFailed = true; return; }
            bool oldSpeedFormat = speedFormatKeys == oldFirstSpeed + storedSpeeds;
            bool withSpeeds = oldSpeedFormat || speedFormatKeys == Actions.FirstSpeed + storedSpeeds;
            int keyCount = legacy ? 3 : withSpeeds ? speedFormatKeys : lines.Length - clicks.Length;
            if (!legacy && !withSpeeds && keyCount != Actions.Visibility && keyCount != oldFirstSpeed) { readFailed = true; return; }
            for (int i = 0; i < keyCount; i++)
            {
                Keys k;
                if (!TryReadBinding(lines[i], parsed, out k))
                { readFailed = true; return; }
                int row = legacy && i == 2 ? Actions.Stop : i;
                if (oldSpeedFormat && i >= oldFirstSpeed) row = Actions.FirstSpeed + i - oldFirstSpeed;
                parsed[row] = k;
                present[row] = true;
            }
            for (int i = 0; i < parsed.Length; i++)
            {
                if (present[i]) continue;
                Keys candidate = keys[i];
                for (Keys fallback = Keys.F1; Array.IndexOf(parsed, candidate) >= 0; fallback++)
                    candidate = Keys.Control | Keys.Shift | fallback;
                parsed[i] = candidate;
            }
            if (!legacy)
            {
                for (int i = 0; i < clicks.Length; i++)
                {
                    int rate;
                    if (int.TryParse(lines[keyCount + i], out rate) && rate >= 1 && rate <= MaxRate)
                        clicks[i].Rate = rate;
                }
            }
            parsed.CopyTo(keys, 0);
            if (count != 0) speedCount = count;
            if (withSpeeds)
                for (int i = 0; i < storedSpeeds; i++)
                {
                    decimal rate;
                    if (decimal.TryParse(lines[keyCount + clicks.Length + i], NumberStyles.Number, CultureInfo.InvariantCulture, out rate)
                        && rate >= 0.1m && rate <= 16m) speeds[i] = decimal.Round(rate, 2);
                }
        }
        catch (InvalidDataException) { readFailed = true; }
        catch (IOException) { readFailed = true; }
        catch (UnauthorizedAccessException) { readFailed = true; }
    }

    private bool SaveSettings()
    {
        string temp = settings + ".tmp";
        try
        {
            var lines = new List<string>(Array.ConvertAll(keys, k => k.ToString()));
            foreach (ClickSequence sequence in clicks) lines.Add(sequence.Rate.ToString());
            foreach (decimal speed in speeds) lines.Add(speed.ToString(CultureInfo.InvariantCulture));
            lines.Add("CePosition=" + cePosition);
            lines.Add("MenuPosition=" + menuPosition);
            if (ceVersion != null) lines.Add("CeVersion=" + ceVersion);
            lines.Add("SpeedCount=" + speedCount);
            if (!string.IsNullOrEmpty(cePath)) lines.Add("CePath=" + cePath);
            File.WriteAllLines(temp, lines);
            if (File.Exists(settings)) File.Replace(temp, settings, null);
            else File.Move(temp, settings);
            notice.Text = "设置已保存。";
            return true;
        }
        catch (Exception ex)
        {
            if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
            notice.Text = "设置已生效。配置文件暂时无法写入，本次设置未保存。";
            return false;
        }
    }

    private int Register(Keys chord)
    {
        if (chord == Keys.None) return -1;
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
        ApplyCePosition();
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
        for (int i = 0; i < ActiveRows; i++) binding[i] = Register(keys[i]);
        UpdateStatus();
        notice.Text = readFailed ? "无法读取原配置，已使用默认快捷键。" : "左键点击快捷键可改键，右键点击可解绑。";
        for (int i = 0; i < ActiveRows; i++)
            if (keys[i] != Keys.None && binding[i] < 0) notice.Text = "有快捷键被占用，请在对应行换一个键。";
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
        CancelWindowPick();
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
        if (FindScriptKey(next) != null) { notice.Text = "此快捷键已用于脚本，请先修改脚本快捷键。"; return; }
        int id = existing >= 0 && existing < ActiveRows && existing != row ? -1 : Register(next);
        if (id < 0) { notice.Text = "组合键已被占用，原快捷键仍然有效。"; return; }
        if (existing >= ActiveRows)
        {
            keys[existing] = Keys.None;
            selectors[existing].Text = Display(Keys.None);
        }
        Unregister(binding[row]);
        binding[row] = id;
        keys[row] = next;
        selectors[row].Text = Display(next);
        UpdateStatus();
        if (SaveSettings() && existing >= ActiveRows)
            notice.Text = "已将隐藏档位 " + (existing - Actions.FirstSpeed + 1) + " 的快捷键移至当前操作。";
    }

    private IntPtr OnKeyboard(int code, IntPtr message, IntPtr data)
    {
        if (code == 0)
        {
            var ev = (NativeInput.KeyEvent)Marshal.PtrToStructure(data, typeof(NativeInput.KeyEvent));
            if (ev.Extra != NativeInput.OwnInput)
            {
                Keys key = (Keys)ev.Key;
                bool down = (ev.Flags & 0x80) == 0;
                bool physical = (ev.Flags & 0x10) == 0;
                if (physical && CaptureScriptKey(key, down)) return new IntPtr(1);
                if (physical && down && HandleMacroKey(key)) return new IntPtr(1);
                if (HandleKey(key, down)) return new IntPtr(1);
                bool switchWindow = key == Keys.Tab && (CurrentMods & Keys.Alt) != 0;
                if (physical && (!down || (!WindowsKeyHeld && (!switchWindow || macro.Scope == ScriptScope.Global))))
                    macro.RecordKey(key, down);
            }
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
        if (profileDialogOpen || editingMacro) return false;
        if (consumed.Contains(key)) return true;
        if (WindowsKeyHeld) return false;
        Keys chord = key | CurrentMods;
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
            statuses[i].Text = keys[i] == Keys.None ? "未绑定" : binding[i] < 0 ? "快捷键冲突" : active ? (repeat ? "正在连点" : "正在长按")
                : i >= Actions.Stop ? "可用" : "未启动";
            statuses[i].ForeColor = active ? Color.Firebrick : Muted;
        }
    }

    private bool ReleaseAll()
    {
        clickTimer.Stop();
        foreach (ClickSequence sequence in clicks) sequence.Running = false;
        bool released = macro.Stop("已停止。");
        for (int i = 0; i < held.Length; i++)
            if (!SetHeld(i, false)) released = false;
        UpdateStatus();
        if (!released) return false;
        notice.Text = "已停止所有连点并松开长按。";
        return true;
    }

    private void StopAll()
    {
        bool released = ReleaseAll();
        string inputs = released ? "连点已停止，长按已松开。" : "连点已停止，部分长按未能松开，请重试。";
        notice.Text = ceWorkspace.StopSpeed(inputs);
    }

    private void ShowAssistant()
    {
        WindowState = FormWindowState.Normal;
        Show();
        Activate();
        hiddenIcon.Visible = false;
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
            if (profileDialogOpen || editingMacro || captureRow >= 0 || row < 0 || row >= ActiveRows || keys[row] != (Keys)m.WParam.ToInt32()) return;
            if (row == Actions.Visibility)
            {
                if (!Visible || WindowState == FormWindowState.Minimized) ShowAssistant();
                else
                {
                    hiddenIcon.Visible = true;
                    Hide();
                }
            }
            else if (row == Actions.Stop) StopAll();
            else if (row == Actions.StopInputs) ReleaseAll();
            else if (row == Actions.StopSpeed) notice.Text = ceWorkspace.StopSpeed("");
            else if (row >= Actions.FirstSpeed)
            {
                ValidateChildren();
                notice.Text = ceWorkspace.RequestSpeed(speeds[row - Actions.FirstSpeed]);
            }
            else
            {
                if (!macro.Stop("已切换到长按与连点。")) return;
                if (Toggle(row)) notice.Text = keys[Actions.Stop] == Keys.None ? "点击“全部停止”可停止全部操作。"
                    : "按 " + Display(keys[Actions.Stop]) + " 可停止全部操作。";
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
        if (!e.Cancel && HasUnsavedMacro && e.CloseReason == CloseReason.UserClosing)
        {
            if (!ConfirmDiscard(true)) { e.Cancel = true; return; }
            dirty = false;
            loadedPlayback = null;
        }
        if (!e.Cancel && e.CloseReason == CloseReason.UserClosing && ceWorkspace.AwaitClose())
            e.Cancel = true;
        if (!e.Cancel)
        {
            DisposeMacros();
            ceWorkspace.Dispose();
            foreach (int id in binding) Unregister(id);
            if (keyboardHook != IntPtr.Zero) NativeInput.UnhookWindowsHookEx(keyboardHook);
            clickTimer.Dispose();
            hiddenIcon.Dispose();
        }
    }
}

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == CeScript.InstallArgument)
        {
            Environment.ExitCode = CeScript.InstallOnly(args[1]);
            return;
        }
        bool first;
        using (Mutex mutex = new Mutex(true, @"Local\GameHoldAssistant_B41DA4C8", out first))
        {
            if (!first)
            {
                MessageBox.Show("助手已在运行。可从任务栏打开，也可双击通知区里的助手图标恢复隐藏的窗口。", "游戏长按助手");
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

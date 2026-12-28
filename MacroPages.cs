using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class ActionIndicator : Form
{
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr h);
    internal bool Showing
    {
        get
        {
            return IsHandleCreated && IsWindowVisible(Handle);
        }
    }

    internal void Present(Rectangle area, string caption, Color background)
    {
        PresentAt(new Point(area.Right - Width - 10, area.Top + 10), caption, background);
    }

    internal void PresentAt(Point location, string caption, Color background)
    {
        BackColor = background;
        if (Text != caption)
        {
            Text = caption;
            Invalidate();
        }

        // SWP_NOACTIVATE | SWP_SHOWWINDOW. Never take focus from the selected game.
        int x = location.X, y = location.Y;
        if (!Showing || Left != x || Top != y)
            SetWindowPos(Handle, new IntPtr(-1), x, y, Width, Height, 0x50);
    }

    internal void Dismiss()
    {
        if (Showing)
            SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x97);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Color.White,
            TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    protected override bool ShowWithoutActivation
    {
        get
        {
            return true;
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x080800A0;
            return p;
        }
    }

    internal ActionIndicator(Font font)
    {
        Font = font;
        DoubleBuffered = true;
        Opacity = 0.95;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Size = new Size(font.Height * 18, font.Height * 2);
    }
}

internal sealed partial class AssistantWindow
{
    private readonly MacroEngine macro = new MacroEngine();
    private readonly ComboBox targetSelector = DropList();
    private readonly ComboBox pictureRatio = DropList();
    private readonly RadioButton windowScope = new RadioButton { Text = "指定窗口", AutoSize = true, Checked = true };
    private readonly RadioButton desktopScope = new RadioButton { Text = "桌面模式", AutoSize = true };
    private readonly RadioButton globalScope = new RadioButton { Text = "全局模式", AutoSize = true };
    private Button chooseKeys;
    private readonly CheckBox globalKeyboard = Check("录制键盘");
    private Button fullKeyWindows;
    private Label scopeHelp;
    private int PictureIndex { get { return windowScope.Checked ? Math.Max(0, pictureRatio.SelectedIndex) : 0; } }
    private string CoordinateName { get { return !windowScope.Checked ? "屏幕坐标" : PictureIndex == 0 ? "窗口坐标" : "画面坐标"; } }
    private readonly Label status = new Label();
    private readonly List<Control> macroEditors = new List<Control>();
    private readonly ComboBox library = DropList();
    private readonly CheckBox motion = Check("录制鼠标轨迹");
    private readonly NumericUpDown loops = Number(0, 99999, 1);
    private readonly CheckBox infinite = Check("无限循环");
    private readonly NumericUpDown roundDelay = Number(0, 3600000, 50);
    private readonly SpeedEditor rate = new SpeedEditor
    {
        DecimalPlaces = 2,
        Minimum = 0.25m,
        Maximum = 4,
        Value = 1,
        Increment = 0.25m
    };
    private readonly StepListView timeline = new StepListView();
    private readonly Timer indicatorTimer = new Timer
    {
        Interval = 200
    };
    private ActionIndicator indicator;
    private Button record, play;
    private bool syncingTargets, dirty, editingMacro;
    private string scriptFolder;
    // The library dropdown can point at a different file from the one being edited.
    private string loadedScript;
    private PlaybackSettings loadedPlayback;
    private WindowProgram loadedProgram;
    private PlaybackSettings CurrentPlayback()
    {
        var scope = globalScope.Checked ? ScriptScope.Global : desktopScope.Checked ? ScriptScope.Desktop : ScriptScope.Window;
        return new PlaybackSettings(scope, (int)loops.Value, (int)roundDelay.Value, rate.Value, PictureIndex);
    }
    private bool HasUnsavedMacro
    {
        get
        {
            return dirty || (loadedPlayback != null && (!loadedPlayback.Matches(CurrentPlayback()) ||
                (windowScope.Checked && editorProgram != loadedProgram &&
                    (editorProgram == null || !editorProgram.SameProgram(loadedProgram)))));
        }
    }
    private void RestorePlayback(PlaybackSettings options)
    {
        pictureRatio.SelectedIndex = options == null ? 0 : options.Picture;
        if (options == null) return;
        var scope = options.Scope == ScriptScope.Global ? globalScope :
            options.Scope == ScriptScope.Desktop ? desktopScope : windowScope;
        scope.Checked = true;
        loops.Value = options.Rounds;
        roundDelay.Value = options.GapMs;
        rate.Value = options.Speed;
    }
    private static ComboBox DropList()
    {
        return new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList
        };
    }

    private static CheckBox Check(string text)
    {
        return new CheckBox
        {
            Text = text,
            AutoSize = true,
            Anchor = AnchorStyles.Left
        };
    }

    private static NumericUpDown Number(decimal min, decimal max, decimal value)
    {
        return new NumericUpDown
        {
            Minimum = min,
            Maximum = max,
            Value = value,
            Anchor = AnchorStyles.Left
        };
    }

    private FlowLayoutPanel Line(params Control[] controls)
    {
        var line = new FlowLayoutPanel
        {
            Anchor = AnchorStyles.Left,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 3, 0, 3)
        };
        foreach (Control c in controls)
        {
            c.Anchor = AnchorStyles.Left;
            line.Controls.Add(c);
        }

        return line;
    }

    private ComboBox KeyList(ComboBox list, Keys selected)
    {
        list.Width = 7 * Font.Height;
        list.DisplayMember = "Value";
        foreach (var pair in InputStep.Names)
        {
            list.Items.Add(pair);
            if (pair.Key == selected)
                list.SelectedIndex = list.Items.Count - 1;
        }

        return list;
    }

    private static Keys Chosen(ComboBox list)
    {
        return ((KeyValuePair<Keys, string>)list.SelectedItem).Key;
    }

    private FlowLayoutPanel MacroCard(string title)
    {
        var card = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.White,
            ForeColor = Ink,
            Padding = new Padding(Font.Height),
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false
        };
        card.Controls.Add(SettingsTitle(title));
        return card;
    }

    private Panel MacroPage()
    {
        int em = Font.Height;
        var page = new Panel
        {
            Dock = DockStyle.Fill,
            Visible = false,
            BackColor = Color.White
        };
        var viewport = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            BackColor = Color.FromArgb(243, 246, 248)
        };
        var canvas = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };
        viewport.Controls.Add(canvas);
        page.Controls.Add(viewport);
        var setup = MacroCard("运行范围");
        var scopes = Line(windowScope, desktopScope, globalScope);
        foreach (Control option in scopes.Controls)
            option.Margin = new Padding(3, 3, em, 3);
        pictureRatio.Width = 6 * em;
        pictureRatio.AccessibleName = "游戏画面比例";
        for (int i = 0; i < GamePicture.Count; i++) pictureRatio.Items.Add(GamePicture.Name(i));
        pictureRatio.SelectedIndex = 0;
        var pictureOptions = Line(SettingLabel("画面比例"), pictureRatio);
        scopes.Controls.Add(pictureOptions);
        setup.Controls.Add(scopes);
        macroEditors.Add(scopes);
        globalKeyboard.Checked = macro.GlobalKeyboard;
        fullKeyWindows = SettingButton("完整按键窗口（0）", ChooseFullKeyWindows);
        var keyboardOptions = Line(globalKeyboard, fullKeyWindows);
        keyboardOptions.Visible = false;
        setup.Controls.Add(keyboardOptions);
        macroEditors.Add(keyboardOptions);
        globalKeyboard.CheckedChanged += delegate {
            macro.GlobalKeyboard = globalKeyboard.Checked;
            fullKeyWindows.Enabled = globalKeyboard.Checked;
            chooseKeys.Enabled = globalKeyboard.Checked;
            UpdateScopeHelp();
            RefreshCommandLabels();
            ShowMacroStatus(TargetPrompt);
        };
        var selector = targetSelector;
        selector.Width = 15 * em;
        selector.AccessibleName = "选择目标游戏窗口";
        selector.DropDown += delegate {
            selector.DropDownWidth = Math.Max(selector.Width, Math.Min(32 * em, Screen.FromControl(selector).WorkingArea.Width));
        };
        selector.SelectionChangeCommitted += delegate
        {
            if (syncingTargets || macro.Busy || !windowScope.Checked)
                return;
            macro.Target = selector.SelectedItem as GameWindow;
            RememberEditorWindow(macro.Target);
        };
        var refresh = SettingButton("刷新", ReloadTargets);
        var finder = CreateWindowFinder();
        var pick = Line(selector, finder, refresh);
        macroEditors.Add(pick);
        setup.Controls.Add(pick);
        status.AutoSize = true;
        status.Dock = DockStyle.Top;
        status.Margin = new Padding(0, em / 3, 0, 0);
        status.Padding = new Padding(em / 2, em / 3, em / 2, em / 3);
        status.BackColor = Color.FromArgb(236, 247, 244);
        status.ForeColor = Teal;
        status.Text = TargetPrompt;
        setup.Controls.Add(status);
        canvas.Controls.Add(setup);
        AddRecorderPage(canvas);
        pictureRatio.SelectedIndexChanged += delegate {
            timeline.Columns[3].Text = CoordinateName;
            UpdateScopeHelp();
        };
        EventHandler scopeChanged = delegate(object sender, EventArgs args) {
            if (macro.Busy || !((RadioButton)sender).Checked) return;
            CancelWindowPick();
            pictureOptions.Visible = windowScope.Checked;
            pick.Visible = windowScope.Checked;
            if (windowScope.Checked)
            {
                macro.Target = editorProgram == null ? targetSelector.SelectedItem as GameWindow : editorProgram.Selected;
                ReloadTargets();
            }
            else
            {
                macro.Target = new GameWindow { Scope = desktopScope.Checked ? ScriptScope.Desktop : ScriptScope.Global };
            }
            timeline.Columns[3].Text = CoordinateName;
            keyboardOptions.Visible = globalScope.Checked;
            chooseKeys.Enabled = !globalScope.Checked || macro.GlobalKeyboard;
            if (globalScope.Checked) RefreshFullKeyWindows();
            UpdateScopeHelp();
            RefreshCommandLabels();
            ShowMacroStatus(TargetPrompt);
            if (HasPins) RefreshPins();
        };
        windowScope.CheckedChanged += scopeChanged;
        desktopScope.CheckedChanged += scopeChanged;
        globalScope.CheckedChanged += scopeChanged;
        Action size = delegate
        {
            int gap = em / 2;
            int available = viewport.ClientSize.Width - em;
            bool wide = available >= 46 * em;
            int width = Math.Max(20 * em, Math.Min(wide ? 56 * em : 35 * em, available));
            int left = Math.Max(0, (viewport.ClientSize.Width - width) / 2);
            canvas.SuspendLayout();
            canvas.Padding = new Padding(left, em / 2, 0, 0);
            canvas.MaximumSize = new Size(width + left, 0);
            selector.Width = Math.Max(6 * em, width - setup.Padding.Horizontal - selector.Margin.Horizontal
                - finder.Width - finder.Margin.Horizontal - refresh.PreferredSize.Width - refresh.Margin.Horizontal - 2);
            for (int i = 0; i < canvas.Controls.Count; i++)
            {
                var card = canvas.Controls[i];
                int col = wide && (i == 1 || i == 2) ? (width - gap) / 2 : width;
                foreach (Control row in card.Controls)
                {
                    int inner = col - card.Padding.Horizontal - row.Margin.Horizontal;
                    row.MaximumSize = new Size(inner, row == timeline ? 8 * em : 0);
                    if (row == timeline)
                        row.MinimumSize = row.MaximumSize;
                    if (row == status)
                        row.MinimumSize = new Size(inner, 0);
                }

                card.Anchor = wide && (i == 1 || i == 2) ? AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left : AnchorStyles.Top | AnchorStyles.Left;
                card.Margin = new Padding(0, 0, wide && i == 1 ? gap : 0, gap);
                card.MinimumSize = card.MaximumSize = new Size(col, 0);
                canvas.SetFlowBreak(card, !wide || i != 1);
            }

            canvas.ResumeLayout(true);
        };
        bool queued = false;
        viewport.ClientSizeChanged += delegate
        {
            if (!canvas.Visible || queued)
                return;
            queued = true;
            canvas.BeginInvoke(new Action(delegate
            {
                queued = false;
                if (!canvas.IsDisposed && canvas.Visible)
                    size();
            }));
        };
        canvas.VisibleChanged += delegate
        {
            if (!canvas.Visible)
                return;
            size();
            if (!macro.Busy)
                ReloadTargets();
        };
        return page;
    }

    private Label windowFinder;
    private bool pickingWindow;
    private ActionIndicator pickerPreview;
    private ContextMenuStrip pickerMenu;

    private Control CreateWindowFinder()
    {
        int em = Font.Height;
        var finder = new Label {
            Text = "拖选窗口", AccessibleName = "按住准星拖到目标窗口，松开选择",
            TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Cross,
            ForeColor = Teal, BackColor = Color.FromArgb(236, 247, 244),
            Padding = new Padding(em + em / 2, 0, em / 4, 0),
            Size = new Size(TextRenderer.MeasureText("拖选窗口", Font).Width + 2 * em, em + em * 2 / 3),
            Margin = new Padding(em / 3, 3, 0, 3)
        };
        windowFinder = finder;
        finder.Paint += delegate(object sender, PaintEventArgs e) {
            int r = em * 2 / 5, x = em * 4 / 5, y = finder.Height / 2;
            Color color = finder.Enabled ? finder.ForeColor : SystemColors.GrayText;
            ControlPaint.DrawBorder(e.Graphics, finder.ClientRectangle, Color.FromArgb(153, 201, 194), ButtonBorderStyle.Solid);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var pen = new Pen(color, Math.Max(1f, em / 14f)))
            {
                e.Graphics.DrawEllipse(pen, x-r, y-r, r*2, r*2);
                int outer = r + em / 6, inner = r / 2;
                foreach (int sign in new[] { -1, 1 })
                {
                    e.Graphics.DrawLine(pen, x + sign*inner, y, x + sign*outer, y);
                    e.Graphics.DrawLine(pen, x, y + sign*inner, x, y + sign*outer);
                }
                e.Graphics.FillEllipse(pen.Brush, x-2, y-2, 4, 4);
            }
        };
        finder.MouseDown += delegate(object sender, MouseEventArgs e) {
            if (e.Button == MouseButtons.Right) { CancelWindowPick(); return; }
            if (e.Button != MouseButtons.Left || macro.Busy || pickingWindow) return;
            CancelCapture();
            targetSelector.Focus();
            finder.Capture = true;
            if (!finder.Capture) return;
            pickingWindow = true;
            finder.BackColor = Teal;
            finder.ForeColor = Color.White;
            ShowMacroStatus("拖到目标程序上松开鼠标，按 Esc 取消。");
        };
        finder.MouseMove += delegate(object sender, MouseEventArgs e) {
            if (!pickingWindow) return;
            Cursor.Current = Cursors.Cross;
            PreviewWindow(finder.PointToScreen(e.Location));
        };
        finder.MouseUp += delegate(object sender, MouseEventArgs e) {
            if (pickingWindow && e.Button == MouseButtons.Left)
                FinishWindowPick(finder.PointToScreen(e.Location));
        };
        finder.MouseCaptureChanged += delegate { if (!finder.Capture) CancelWindowPick(); };
        finder.VisibleChanged += delegate { if (!finder.Visible) CancelWindowPick(); };
        return finder;
    }

    private void PreviewWindow(Point point)
    {
        var target = GameWindow.AtPoint(point);
        if (pickerPreview == null) pickerPreview = new ActionIndicator(Font);
        Rectangle area = Screen.FromPoint(point).WorkingArea;
        int offset = Font.Height;
        int x = point.X + offset, y = point.Y + offset;
        if (x + pickerPreview.Width > area.Right) x = point.X - offset - pickerPreview.Width;
        if (y + pickerPreview.Height > area.Bottom) y = point.Y - offset - pickerPreview.Height;
        pickerPreview.PresentAt(new Point(x, y), target == null ? "拖到目标窗口上  ·  Esc 取消" : target.PreviewTitle,
            target == null ? Ink : Teal);
    }

    private void CancelWindowPick()
    {
        if (!pickingWindow) return;
        pickingWindow = false;
        if (pickerPreview != null) pickerPreview.Dismiss();
        windowFinder.Capture = false;
        windowFinder.ForeColor = Teal;
        windowFinder.BackColor = Color.FromArgb(236, 247, 244);
        Cursor.Current = Cursors.Default;
        if (!macro.Busy) ShowMacroStatus(macro.Target == null ? TargetPrompt : "已取消拖选，保留原目标窗口。");
    }

    private void SelectPickedWindow(GameWindow target, bool remember = true)
    {
        // Match by handle and process, never by title: two windows can have identical titles.
        for (int i = 0; target != null && i < targetSelector.Items.Count; i++)
        {
            var existing = (GameWindow)targetSelector.Items[i];
            if (existing.Handle != target.Handle) continue;
            targetSelector.Items.RemoveAt(i);
            break;
        }
        if (target != null) targetSelector.Items.Insert(0, target);
        targetSelector.SelectedItem = macro.Target = target;
        if (remember && target != null) RememberEditorWindow(target);
        else ShowMacroStatus(TargetPrompt);
    }

    private void FinishWindowPick(Point point)
    {
        var target = GameWindow.AtPoint(point);
        CancelWindowPick();
        if (macro.Busy) return;
        if (target == null || !target.Alive)
        {
            ShowMacroStatus(macro.Target == null ? "请按住准星拖到其他窗口上再松开。" : "未选到新窗口，已保留原目标。");
            return;
        }
        var old = macro.Target;
        var oldProgram = editorProgram;
        var oldDefault = ProgramFor("");
        SelectPickedWindow(target);
        // Open the menu after WinForms has released the mouse capture for this drag.
        BeginInvoke(new Action(delegate {
            if (IsDisposed || !windowFinder.Visible || macro.Busy || pickingWindow || macro.Target != target) return;
            if (pickerMenu != null) pickerMenu.Dispose();
            pickerMenu = new ContextMenuStrip { Font = Font, ShowImageMargin = false };
            var title = target.PreviewTitle;
            if (title.Length > 40) title = title.Substring(0, 39) + "…";
            pickerMenu.Items.Add("已选中  " + title.Replace("&", "&&")).Enabled = false;
            pickerMenu.Items.Add(new ToolStripSeparator());
            pickerMenu.Items.Add("切换到目标窗口", null, delegate {
                if (!target.Activate()) ShowMacroStatus("请手动切换到目标窗口，或刷新后重新选择。");
            });
            pickerMenu.Items.Add("撤销本次选择", null, delegate {
                if (!macro.Busy && macro.Target == target)
                {
                    editorProgram = oldProgram;
                    StoreProgram("", oldDefault);
                    SelectPickedWindow(old != null && old.Alive ? old : null, false);
                }
            });
            pickerMenu.Items.Add("关闭菜单", null, delegate { pickerMenu.Close(); });
            pickerMenu.Show(point);
        }));
    }

    private void ReloadTargets()
    {
        if (macro.Busy || !windowScope.Checked)
            return;
        MatchPrograms();
        syncingTargets = true;
        var windows = GameWindow.List();
        GameWindow old = macro.Target;
        macro.Target = windows.Find(w => old != null && w.Handle == old.Handle && w.Pid == old.Pid);
        if (macro.Target == null && old != null && old.Alive)
        {
            // An untitled window picked directly may not appear in the normal list.
            windows.Add(old);
            macro.Target = old;
        }
        targetSelector.Items.Clear();
        foreach (var w in windows) targetSelector.Items.Add(w);
        targetSelector.SelectedItem = macro.Target;
        syncingTargets = false;
        if (macro.Target == null)
            ShowMacroStatus(TargetPrompt);
    }

    private FlowLayoutPanel Transport(params Button[] start)
    {
        var row = Line(start);
        pauseButton = SettingButton("暂停", macro.Pause);
        pauseButton.Enabled = false;
        row.Controls.Add(pauseButton);
        stopButton = SettingButton("停止", delegate { ReleaseAll(); });
        stopButton.ForeColor = Color.Firebrick;
        row.Controls.Add(stopButton);
        foreach (Control button in row.Controls)
        {
            button.Margin = new Padding(3);
            button.Padding = new Padding(Font.Height / 5, Font.Height / 10, Font.Height / 5, Font.Height / 10);
        }

        return row;
    }

    private void AddRecorderPage(FlowLayoutPanel canvas)
    {
        int em = Font.Height;
        var card = MacroCard("脚本录制");
        record = SettingButton("录制", delegate
        {
            MacroCommand(Keys.F7);
        }, true);
        play = SettingButton("回放", delegate
        {
            MacroCommand(Keys.F8);
        });
        card.Controls.Add(Transport(record, play));
        rate.Width = loops.Width = 4 * em;
        decimal lastFiniteCount = loops.Value;
        loops.ValueChanged += delegate {
            if (loops.Value > 0) lastFiniteCount = loops.Value;
            infinite.Checked = loops.Value == 0;
        };
        infinite.CheckedChanged += delegate {
            loops.Enabled = !infinite.Checked;
            loops.Value = infinite.Checked ? 0 : lastFiniteCount;
        };
        var options = Line(SettingLabel("轮数"), loops, SettingLabel("速度 ×"), rate, infinite);
        card.Controls.Add(options);
        macroEditors.Add(options);
        roundDelay.Width = 5 * em;
        roundDelay.Increment = 50;
        roundDelay.AccessibleName = "轮间延迟（毫秒）";
        var delays = Line(SettingLabel("轮间延迟"), roundDelay, SettingLabel("毫秒"), motion);
        card.Controls.Add(delays);
        macroEditors.Add(delays);
        foreach (Keys key in InputStep.Names.Keys)
            if ((int)key > 6) macro.RecordKeys.Add(key);
        var change = SettingButton("修改快捷键", delegate { });
        change.Click += delegate { ShortcutMenu(change); };
        chooseKeys = SettingButton("选择录制键", ChooseRecordKeys);
        var limits = Line(chooseKeys, change);
        card.Controls.Add(limits);
        macroEditors.Add(limits);
        scopeHelp = SettingLabel("");
        scopeHelp.Dock = DockStyle.Top;
        UpdateScopeHelp();
        card.Controls.Add(scopeHelp);
        canvas.Controls.Add(card);
        var editor = MacroCard("动作列表");
        macroEditors.Add(editor);
        timeline.View = View.Details;
        timeline.FullRowSelect = true;
        timeline.MultiSelect = true;
        timeline.HideSelection = false;
        timeline.GridLines = false;
        timeline.VirtualMode = true;
        timeline.Height = 8 * em;
        timeline.Columns.Add("等待 ms", 4 * em);
        timeline.Columns.Add("动作", 5 * em / 2);
        timeline.Columns.Add("按键", 9 * em / 2);
        timeline.Columns.Add("窗口坐标", 7 * em);
        timeline.SizeChanged += delegate { FitTimeline(); };
        timeline.RetrieveVirtualItem += delegate (object s, RetrieveVirtualItemEventArgs a)
        {
            if (a.ItemIndex >= macro.Steps.Count)
            {
                a.Item = new ListViewItem("");
                return;
            }

            var e = macro.Steps[a.ItemIndex];
            a.Item = new ListViewItem(new[] { e.Delay.ToString(), e.ActionName, e.Key == Keys.None ? "指针" : InputStep.Names[e.Key], e.Position });
        };
        timeline.MouseDoubleClick += delegate(object sender, MouseEventArgs e) {
            if (e.Button == MouseButtons.Left && !timeline.ToggleMode && timeline.GetItemAt(e.X, e.Y) != null)
                EditStep(false);
        };
        editor.Controls.Add(timeline);
        var edits = Line(SettingButton("插入", delegate
        {
            EditStep(true);
        }), SettingButton("编辑", delegate
        {
            EditStep(false);
        }), SettingButton("上移", delegate
        {
            MoveStep(-1);
        }), SettingButton("下移", delegate
        {
            MoveStep(1);
        }), SettingButton("删除", delegate
        {
            MoveStep(0);
        }), SettingButton("清空", ClearSteps));
        foreach (Control b in edits.Controls)
            b.Padding = new Padding(2, em / 10, 2, em / 10);
        editor.Controls.Add(edits);
        ConfigureStepMenu(editor);
        canvas.Controls.Add(editor);
        var files = MacroCard("本地脚本");
        library.Width = 10 * em;
        files.Controls.Add(Line(library, SettingButton("读取", LoadMacro),
            SettingButton("保存", delegate { SaveEditedMacro(false); }, true),
            SettingButton("另存为", delegate { SaveEditedMacro(true); }), SettingButton("改名", delegate
        {
            ManageMacro(false);
        }), SettingButton("删除脚本", delegate
        {
            ManageMacro(true);
        })));
        files.Controls.Add(Line(SettingButton("添加到长按与连点", PinScript, true),
            SettingLabel("随脚本保存运行范围、画面比例和回放设置")));
        macroEditors.Add(files);
        canvas.Controls.Add(files);
    }

    private void UpdateScopeHelp()
    {
        scopeHelp.Text = macro.Scope == ScriptScope.Global ?
            (macro.GlobalKeyboard ? "可跨窗口录制方向键、空格、F 键和常用 Ctrl 组合。\n单独录字母或数字，请先选「完整按键窗口」。" :
                "当前只录制鼠标，回放仍可使用键鼠动作。\n切回助手自动暂停。") :
            macro.Scope == ScriptScope.Desktop ?
            "仅操作桌面图标和空白处，打开程序后暂停。\n屏幕坐标按所有显示器的总宽高计算。" :
            (PictureIndex == 0 ? "有黑边时，录制前请选择游戏画面比例。" :
            "按居中画面定位，忽略黑边。换比例后请重新录制。") + "\n切出窗口自动暂停。录制时请勿输入密码。";
    }

    private void ShowMacroStatus(string text)
    {
        status.Text = text;
        status.ForeColor = macro.Busy && !macro.Paused ? Color.Firebrick : Teal;
    }

    private void ShowIndicator()
    {
        if (!macro.Busy)
            return;
        if (macro.State == MacroEngine.Mode.Record && timeline.VirtualListSize != macro.Steps.Count)
        {
            timeline.VirtualListSize = macro.Steps.Count;
            FitTimeline();
            UpdateStepHint();
            if (timeline.Visible && macro.Steps.Count > 0)
                timeline.EnsureVisible(macro.Steps.Count - 1);
        }

        if (indicator == null)
            indicator = new ActionIndicator(Font);
        var area = macro.Scope == ScriptScope.Window ? Screen.FromHandle(macro.Target.Handle).WorkingArea :
            Screen.FromPoint(Cursor.Position).WorkingArea;
        string hint = macro.Paused ? CommandText(Keys.F10) + " 继续" : macro.Progress;
        string scope = macro.Scope == ScriptScope.Global && macro.State == MacroEngine.Mode.Record ?
            (macro.GlobalKeyboard ? "全局键鼠" : "全局鼠标") : ScopeName;
        string caption = (macro.Scope == ScriptScope.Window ? "" : scope + "  ·  ") +
            macro.Activity + "  ·  " + hint + "  ·  " + CommandText(Keys.F9) + " 停止";
        indicator.Width = Math.Max(18 * Font.Height, TextRenderer.MeasureText(caption, Font).Width + Font.Height);
        indicator.Present(area, caption, !macro.Paused && (macro.State == MacroEngine.Mode.Record ||
            macro.Scope == ScriptScope.Global) ? Color.Firebrick : Ink);
    }

    private MacroEngine.Mode previousMode;
    private void MacroStatus(string message)
    {
        if (macro.State == MacroEngine.Mode.Record && previousMode != macro.State)
        {
            loadedScript = null;
            loadedPlayback = null;
            dirty = false;
            RefreshSteps(-1);
        }

        if (!macro.Busy && previousMode == MacroEngine.Mode.Record)
        {
            dirty = macro.Steps.Count > 0;
            RefreshSteps(-1);
            message += "  共 " + macro.Steps.Count + " 步。";
        }

        bool stateChanged = previousMode != macro.State;
        previousMode = macro.State;
        if (playingPin != null)
        {
            notice.Text = playingPin.Name + " · " + message;
            if (!macro.Busy) playingPin = null;
        }
        if (stateChanged && HasPins) RefreshPins();
        foreach (var c in macroEditors) c.Enabled = !macro.Busy;
        pauseButton.Enabled = macro.Busy;
        record.Enabled = !macro.Busy || macro.State == MacroEngine.Mode.Record;
        play.Enabled = !macro.Busy || macro.State == MacroEngine.Mode.Play;
        RefreshCommandLabels();
        indicatorTimer.Enabled = macro.Busy;
        if (macro.Busy)
            ShowIndicator();
        else if (indicator != null)
            indicator.Dismiss();
        ShowMacroStatus(message);
    }

    private void MacroCommand(Keys key)
    {
        if (key == Keys.F9)
        {
            ReleaseAll();
            return;
        }

        if (key == Keys.F10)
        {
            macro.Pause();
            return;
        }

        if (key != Keys.F7 && key != Keys.F8) return;
        var mode = key == Keys.F7 ? MacroEngine.Mode.Record : MacroEngine.Mode.Play;
        if (macro.Busy)
        {
            if (macro.State == mode)
                macro.Stop("已停止。");
            return;
        }

        if (macro.Target == null || !macro.Target.Alive)
        {
            ShowMacroStatus("请刷新并选择目标窗口。");
            return;
        }

        if (mode == MacroEngine.Mode.Record && HasUnsavedMacro)
        {
            ShowAssistant();
            if (!ConfirmMacro("重新录制", "放弃尚未保存的动作并重新录制？"))
                return;
        }

        if (keyboardHook == IntPtr.Zero)
        {
            ShowMacroStatus("无法启用紧急停止键，请重启助手后重试。");
            return;
        }

        CancelCapture();
        if (!ReleaseAll())
            return;
        macro.RecordMotion = motion.Checked;
        BeginScript(mode, macro.Steps);
    }

    private void BeginScript(MacroEngine.Mode mode, List<InputStep> actions)
    {
        macro.Begin(mode, actions, (int)loops.Value, (double)rate.Value, (int)roundDelay.Value, null, PictureIndex);
    }

    private void FitTimeline()
    {
        int available = timeline.Width - 2 * SystemInformation.Border3DSize.Width - SystemInformation.VerticalScrollBarWidth;
        int last = Math.Max(5 * Font.Height, available - timeline.Columns[0].Width - timeline.Columns[1].Width - timeline.Columns[2].Width - 2);
        if (timeline.Columns[3].Width != last) timeline.Columns[3].Width = last;
    }

    private void RefreshSteps(int index)
    {
        timeline.SelectedIndices.Clear();
        timeline.VirtualListSize = macro.Steps.Count;
        FitTimeline();
        timeline.Invalidate();
        if (index >= 0 && index < macro.Steps.Count)
        {
            timeline.SelectRow(index);
            timeline.EnsureVisible(index);
        }
        UpdateStepHint();
    }

    private bool ConfirmMacro(string title, string text)
    {
        string unused = "";
        return ProfileDialog(title, text, "确认", false, ref unused);
    }

    private bool MacroDialog(string title, Control content)
    {
        using (var f = new Form
        {
            Text = title,
            StartPosition = FormStartPosition.CenterParent,
            Font = Font,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            ShowInTaskbar = false,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Color.White
        }

        )
        {
            var stack = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                Padding = new Padding(Font.Height)
            };
            var ok = SettingButton("确定", delegate
            {
                f.DialogResult = DialogResult.OK;
            }, true);
            var cancel = SettingButton("取消", delegate
            {
                f.DialogResult = DialogResult.Cancel;
            });
            stack.Controls.Add(content);
            stack.Controls.Add(Line(ok, cancel));
            f.Controls.Add(stack);
            f.CancelButton = cancel;
            f.AcceptButton = ok;
            editingMacro = true;
            try
            {
                return f.ShowDialog(this) == DialogResult.OK;
            }
            finally
            {
                editingMacro = false;
                stack.Controls.Remove(content);
            }
        }
    }

    private void RefreshFullKeyWindows()
    {
        macro.FullKeyWindows.RemoveAll(w => !w.Alive);
        fullKeyWindows.Text = "完整按键窗口（" + macro.FullKeyWindows.Count + "）";
    }

    private void ChooseFullKeyWindows()
    {
        if (macro.Busy || !macro.GlobalKeyboard) return;
        RefreshFullKeyWindows();
        var windows = GameWindow.List();
        windows.Insert(0, new GameWindow { Scope = ScriptScope.Desktop });
        foreach (var saved in macro.FullKeyWindows)
            if (!windows.Exists(w => w.Handle == saved.Handle && w.Pid == saved.Pid)) windows.Add(saved);
        int em = Font.Height;
        using (var panel = new FlowLayoutPanel {
            AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false
        })
        {
            var hint = SettingLabel("仅在勾选的窗口处于前台时录制字母、数字和标点。\n可多选，本次启动有效。录制中请勿输入密码。");
            var list = new CheckedListBox { Width = 23 * em, Height = 11 * em, CheckOnClick = true,
                HorizontalScrollbar = true, AccessibleName = "允许录制完整按键的窗口" };
            foreach (var window in windows)
                list.Items.Add(window, macro.FullKeyWindows.Exists(w => w.Handle == window.Handle && w.Pid == window.Pid));
            panel.Controls.Add(hint);
            panel.Controls.Add(list);
            if (!MacroDialog("选择完整按键窗口", panel)) return;
            macro.FullKeyWindows.Clear();
            foreach (GameWindow window in list.CheckedItems) macro.FullKeyWindows.Add(window);
            RefreshFullKeyWindows();
            ShowMacroStatus("已选择 " + macro.FullKeyWindows.Count + " 个完整按键窗口。切回助手自动暂停，" +
                CommandText(Keys.F9) + " 紧急停止。");
        }
    }

    private void ChooseRecordKeys()
    {
        using (var choices = new CheckedListBox
        {
            CheckOnClick = true,
            Width = 15 * Font.Height,
            Height = 13 * Font.Height
        }

        )
        {
            var codes = new List<Keys>();
            foreach (var p in InputStep.Names)
            {
                if ((int)p.Key <= 6 || FindScriptKey(p.Key) != null || Array.IndexOf(keys, p.Key) >= 0)
                    continue;
                codes.Add(p.Key);
                choices.Items.Add(p.Value, macro.RecordKeys.Contains(p.Key));
            }

            if (!MacroDialog("选择要录制的按键", choices))
                return;
            foreach (var code in codes) macro.RecordKeys.Remove(code);
            foreach (int i in choices.CheckedIndices)
                macro.RecordKeys.Add(codes[i]);
            ShowMacroStatus("已选择 " + macro.RecordKeys.Count + " 个键。本次启动期间有效。");
        }
    }

    private void EditStep(bool insert, int anchor = -1)
    {
        if (macro.Busy) return;
        int count = timeline.SelectedIndices.Count;
        if (!insert && count > 1) { EditSelectedSteps(SelectedSteps()); return; }
        int i = anchor >= 0 ? anchor : count == 0 ? -1 : timeline.SelectedIndices[count - 1];
        if (insert && macro.Steps.Count >= MacroEngine.Limit)
        {
            ShowMacroStatus("动作数量已达上限。");
            return;
        }

        if (!insert && i < 0)
        {
            ShowMacroStatus("请先选择一个动作。");
            return;
        }

        var e = insert ? new InputStep
        {
            Delay = 100,
            Key = Keys.Space,
            Down = true
        }

        : macro.Steps[i].Copy();
        var delay = Number(0, 3600000, e.Delay);
        var key = KeyList(DropList(), e.Key);
        var action = DropList();
        action.Items.AddRange(new object[] { "按下", "松开", "移动", "点击" });
        var control = Check("Ctrl");
        var shiftKey = Check("Shift");
        var altKey = Check("Alt");
        bool click = false;
        Keys modifiers = Keys.None;
        action.SelectedIndex = insert ? 3 : e.Key == Keys.None ? 2 : e.Down ? 0 : 1;
        var xy = Check("指定" + CoordinateName + "（%）");
        xy.Checked = e.X >= 0;
        var x = Number(0, 100, e.X < 0 ? 50 : e.X / 100m);
        var y = Number(0, 100, e.Y < 0 ? 50 : e.Y / 100m);
        x.DecimalPlaces = y.DecimalPlaces = 2;
        x.Width = y.Width = 4 * Font.Height;
        using (var stack = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false
        }

        )
        {
            stack.Controls.Add(Line(SettingLabel("动作前等待（毫秒）"), delay));
            var detect = SettingButton("检测按键", delegate {
                Keys chord = DetectChord(stack.FindForm(), true);
                if (chord == Keys.None) return;
                if (action.SelectedIndex == 2) action.SelectedIndex = 3;
                SetDetectedKey(key, chord, control, shiftKey, altKey);
            });
            stack.Controls.Add(Line(action, key, detect));
            stack.Controls.Add(Line(control, shiftKey, altKey));
            stack.Controls.Add(SettingLabel("点击会自动生成按下和松开动作。"));
            stack.Controls.Add(xy);
            stack.Controls.Add(Line(SettingLabel("X"), x, SettingLabel("Y"), y));
            Action sync = delegate
            {
                bool move = action.SelectedIndex == 2;
                key.Enabled = control.Enabled = shiftKey.Enabled = altKey.Enabled = !move;
                xy.Enabled = !move && key.SelectedIndex >= 0 && (int)Chosen(key) <= 6;
                x.Enabled = y.Enabled = move || (xy.Enabled && xy.Checked);
            };
            action.SelectedIndexChanged += delegate
            {
                sync();
            };
            key.SelectedIndexChanged += delegate
            {
                sync();
            };
            xy.CheckedChanged += delegate
            {
                sync();
            };
            sync();
            if (!MacroDialog(insert ? "在选中动作后插入" : "编辑动作", stack))
                return;
            if (action.SelectedIndex != 2 && key.SelectedIndex < 0)
            {
                ShowMacroStatus("未选择按键，未保存。");
                return;
            }

            e.Delay = (int)delay.Value;
            e.Key = action.SelectedIndex == 2 ? Keys.None : Chosen(key);
            click = action.SelectedIndex == 3;
            e.Down = click || action.SelectedIndex == 0;
            modifiers = (control.Checked ? Keys.Control : 0) | (shiftKey.Checked ? Keys.Shift : 0) | (altKey.Checked ? Keys.Alt : 0);
            e.X = x.Enabled ? (int)(x.Value * 100) : -1;
            e.Y = y.Enabled ? (int)(y.Value * 100) : -1;
        }

        var steps = ExpandStep(e, click, (modifiers & Keys.Control) != 0, (modifiers & Keys.Shift) != 0, (modifiers & Keys.Alt) != 0);
        if (macro.Steps.Count + steps.Count - (insert ? 0 : 1) > MacroEngine.Limit)
        {
            ShowMacroStatus("动作数量已达上限。");
            return;
        }
        if (insert) i = i < 0 ? macro.Steps.Count : i + 1;
        else macro.Steps.RemoveAt(i);
        macro.Steps.InsertRange(i, steps);
        dirty = true;
        RefreshSteps(i);
        ShowMacroStatus("动作已修改，点击「另存为」保存。");
    }

    private void ClearSteps()
    {
        if (macro.Busy) return;
        if (macro.Steps.Count > 0 && ConfirmDiscard(false))
        {
            macro.Steps.Clear();
            RefreshSteps(-1);
            loadedScript = null;
            loadedPlayback = null;
            dirty = false;
            ShowMacroStatus("已清空。");
        }
    }

    private void FileAction(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            if (!(ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is ArgumentException))
                throw;
            ScriptFeedback("脚本操作失败，请检查名称、文件内容和目录权限。");
        }
    }

    private void ReloadLibrary(string selected)
    {
        library.Items.Clear();
        if (Directory.Exists(scriptFolder))
            foreach (string file in Directory.GetFiles(scriptFolder, "*.gha"))
                if (string.Equals(Path.GetExtension(file), ".gha", StringComparison.OrdinalIgnoreCase))
                    library.Items.Add(Path.GetFileNameWithoutExtension(file));
        library.SelectedItem = selected;
        if (library.SelectedIndex < 0 && library.Items.Count > 0)
            library.SelectedIndex = 0;
    }

    private string ScriptPath(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException();
        return Path.Combine(scriptFolder, name + ".gha");
    }

    private bool SaveEditedMacro(bool saveAs)
    {
        if (macro.Steps.Count == 0)
        {
            ShowMacroStatus("当前没有可以保存的动作。");
            return false;
        }

        string name = loadedScript;
        if (saveAs || name == null)
        {
            name = "脚本 " + DateTime.Now.ToString("MMdd-HHmmss");
            if (!ProfileDialog("另存为", "本地脚本名称", "保存", true, ref name))
                return false;
        }
        bool saved = false;
        FileAction(delegate
        {
            string path = ScriptPath(name);
            var options = CurrentPlayback();
            if (File.Exists(path) && !ConfirmMacro("覆盖脚本", "更新「" + name + "」的动作和回放设置？\n" + options.Summary))
                return;
            Directory.CreateDirectory(scriptFolder);
            InputStep.Save(path, macro.Steps, options);
            StoreProgram(name, options.Scope == ScriptScope.Window ? editorProgram : null);
            ReloadLibrary(name);
            loadedScript = name;
            loadedPlayback = options;
            loadedProgram = ProgramFor(name);
            dirty = false;
            saved = true;
            var pin = PinNamed(name);
            if (pin != null)
            {
                ConfigurePin(pin, options, true);
                RefreshPins();
            }
            ShowMacroStatus("已保存「" + name + "」  ·  " + options.Summary);
        });
        return saved;
    }

    private void LoadMacro()
    {
        if (library.SelectedIndex < 0)
        {
            ShowMacroStatus("请先保存或选择脚本。");
            return;
        }

        if (HasUnsavedMacro && !ConfirmMacro("读取脚本", "替换当前未保存的动作和回放设置？"))
            return;
        FileAction(delegate
        {
            PlaybackSettings options;
            var items = InputStep.Load(ScriptPath(library.Text), out options);
            RestorePlayback(options);
            timeline.VirtualListSize = 0;
            macro.Steps.Clear();
            macro.Steps.AddRange(items);
            RefreshSteps(0);
            loadedScript = library.Text;
            loadedPlayback = options ?? CurrentPlayback();
            if (options != null && options.Scope == ScriptScope.Window)
            {
                UseEditorProgram(ProgramFor(loadedScript));
                MatchPrograms();
            }
            loadedProgram = windowScope.Checked ? editorProgram : null;
            dirty = false;
            ShowMacroStatus("已读取 " + items.Count + " 个动作。 " + (options == null ?
                "旧版脚本沿用当前回放设置，点击「保存」可写入脚本。" : options.Summary) +
                (windowScope.Checked && editorProgram != null ? "  ·  " + editorProgram.Status : ""));
        });
    }

    private void ManageMacro(bool remove)
    {
        if (library.SelectedIndex < 0)
        {
            ShowMacroStatus("请先选择脚本。");
            return;
        }

        string name = library.Text, old = ScriptPath(name);
        if (remove)
        {
            if (ConfirmMacro("删除脚本", "确定从本机删除「" + name + "」？"))
                FileAction(delegate
                {
                    File.Delete(old);
                    StoreProgram(name, null);
                    if (string.Equals(name, loadedScript, StringComparison.OrdinalIgnoreCase))
                    {
                        loadedScript = null;
                        loadedPlayback = null;
                    }
                    var pin = PinNamed(name);
                    if (pin != null)
                    {
                        scriptBindings.Remove(pin);
                        RefreshPins();
                        SaveScriptBindings("已同步移除常用脚本。");
                    }
                    ReloadLibrary(null);
                    ShowMacroStatus("已删除本地文件，当前动作保留。");
                });
        }
        else if (ProfileDialog("脚本改名", "新的脚本名称", "保存", true, ref name) && name != library.Text)
            FileAction(delegate
            {
                File.Move(old, ScriptPath(name));
                var remembered = ProgramFor(library.Text);
                programs.Remove(library.Text);
                StoreProgram(name, remembered);
                if (string.Equals(library.Text, loadedScript, StringComparison.OrdinalIgnoreCase)) loadedScript = name;
                var pin = PinNamed(library.Text);
                if (pin != null)
                {
                    pin.Name = name;
                    RefreshPins();
                    SaveScriptBindings("常用脚本名称已同步。");
                }
                ReloadLibrary(name);
                ShowMacroStatus("已修改名称。");
            });
    }

    private void InitMacros()
    {
        scriptFolder = Path.Combine(Path.GetDirectoryName(settings), "键鼠脚本");
        FileAction(LoadPrograms);
        FileAction(LoadScriptBindings);
        macro.ModifiersHeld = delegate { return CurrentMods != Keys.None; };
        RefreshCommandLabels();
        status.Text = TargetPrompt;
        macro.Changed += MacroStatus;
        indicatorTimer.Tick += delegate
        {
            ShowIndicator();
        };
        FileAction(delegate { ReloadLibrary(null); });
        programTimer.Tick += delegate { MatchPrograms(); };
        Shown += delegate { MatchPrograms(); programTimer.Start(); };
    }

    private void DisposeMacros()
    {
        programTimer.Dispose();
        CancelWindowPick();
        if (pickerPreview != null) pickerPreview.Dispose();
        if (pickerMenu != null) pickerMenu.Dispose();
        macro.Dispose();
        indicatorTimer.Dispose();
        if (indicator != null)
            indicator.Dispose();
    }
}

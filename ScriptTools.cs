using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

internal sealed partial class AssistantWindow
{
    // Command IDs stay fixed when the user changes the physical shortcut.
    private sealed class ScriptBinding
    {
        internal readonly Keys Command;
        internal string Name;
        internal Keys Chord;
        internal ScriptBinding(string name, Keys command)
        {
            Name = name;
            Command = Chord = command;
        }
    }

    private readonly List<ScriptBinding> scriptBindings = new List<ScriptBinding> {
        new ScriptBinding("录制", Keys.F7),
        new ScriptBinding("回放", Keys.F8), new ScriptBinding("停止", Keys.F9),
        new ScriptBinding("暂停 / 继续", Keys.F10)
    };
    private readonly FlowLayoutPanel pinnedPanel = new FlowLayoutPanel {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
        WrapContents = false, Margin = Padding.Empty
    };
    private RadioButton scriptTab;
    private ScriptBinding playingPin;
    private Button stopButton, pauseButton;
    private Form detecting;
    private Action<Keys> acceptChord;
    private bool detectAction;
    private bool WindowsKeyHeld { get { return pressedModifiers.Contains(Keys.LWin) || pressedModifiers.Contains(Keys.RWin); } }
    private Keys CurrentMods
    {
        get
        {
            Keys result = Keys.None;
            foreach (Keys modifier in pressedModifiers) result |= InputStep.Modifier(modifier);
            return result;
        }
    }

    private ScriptBinding FindScriptKey(Keys chord)
    {
        return chord == Keys.None ? null : scriptBindings.Find(b => b.Chord == chord);
    }
    private ScriptBinding PinNamed(string name)
    {
        return scriptBindings.Find(b => b.Command == Keys.None && string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase));
    }
    private bool HasPins { get { return scriptBindings.Exists(b => b.Command == Keys.None); } }

    private ScriptBinding ScriptCommand(Keys command)
    {
        return scriptBindings.Find(b => b.Command == command);
    }

    private string CommandText(Keys command)
    {
        return Display(ScriptCommand(command).Chord).Replace(" ", "");
    }
    private string ScopeName
    {
        get { return macro.Scope == ScriptScope.Desktop ? "桌面模式" : macro.Scope == ScriptScope.Global ? "全局模式" : "指定窗口"; }
    }
    private string TargetPrompt
    {
        get
        {
            string stop = CommandText(Keys.F9) + " 紧急停止。";
            if (macro.Scope == ScriptScope.Desktop)
                return "按 Win + D 显示桌面，单击空白处后按 " + CommandText(Keys.F7) + " 录制或 " + CommandText(Keys.F8) + " 回放。" + stop;
            if (macro.Scope == ScriptScope.Global)
                return "切到桌面或其他程序，按 " + CommandText(Keys.F7) + (macro.GlobalKeyboard ? " 录制键鼠，" : " 录制鼠标，") +
                    CommandText(Keys.F8) + " 跨窗口回放。切回助手自动暂停。" + stop;
            return (macro.Target == null ? "请选择目标窗口。" : "切到目标窗口后即可使用快捷键。") + "切出时自动暂停，" + stop;
        }
    }

    private bool HandleMacroKey(Keys key)
    {
        if (consumed.Contains(key) || WindowsKeyHeld || detecting != null || InputStep.Modifier(key) != Keys.None)
            return false;
        Keys mods = CurrentMods;
        var binding = FindScriptKey(key | mods);
        // Stop must also work if the player is holding an extra modifier.
        var stop = ScriptCommand(Keys.F9);
        if ((macro.Busy || macro.NeedsRelease) && Array.IndexOf(keys, key | mods) < 0 && key == (stop.Chord & Keys.KeyCode) &&
            (mods & stop.Chord) == (stop.Chord & Keys.Modifiers)) binding = stop;
        if (binding == null) return false;
        if (binding != stop || (!macro.Busy && !macro.NeedsRelease))
        {
            if (editingMacro || profileDialogOpen || captureRow >= 0) return false;
            if (binding.Command == Keys.F9 || binding.Command == Keys.F10)
            {
                if (!macro.Busy) return false;
            }
            else if (macro.Target == null || !macro.Target.Active) return false;
        }
        if (macro.State == MacroEngine.Mode.Record) macro.DiscardCommandModifiers(mods);
        consumed.Add(key);
        BeginInvoke(new Action(delegate {
            if (IsDisposed || Disposing) return;
            if (binding == stop) { ReleaseAll(); return; }
            if (editingMacro || profileDialogOpen || captureRow >= 0) return;
            if (!macro.Busy && (macro.Target == null || !macro.Target.Active)) return;
            if (binding.Command == Keys.None) RunPin(binding);
            else MacroCommand(binding.Command);
        }));
        return true;
    }

    // Only the explicit capture dialog can receive a keyboard or mouse assignment.
    private bool CaptureScriptKey(Keys key, bool down)
    {
        if (detecting == null || !detecting.ContainsFocus || acceptChord == null || WindowsKeyHeld) return false;
        if (InputStep.Modifier(key) != Keys.None)
        {
            if (!down && detectAction && pressedModifiers.Contains(key))
                acceptChord(key | (CurrentMods & ~InputStep.Modifier(key)));
            return false;
        }
        if (!down || consumed.Contains(key) || !InputStep.Names.ContainsKey(key)) return false;
        consumed.Add(key);
        acceptChord(key | CurrentMods);
        return true;
    }

    private Keys DetectChord(IWin32Window owner, bool action)
    {
        if (keyboardHook == IntPtr.Zero || macro.Busy) return Keys.None;
        bool previous = editingMacro;
        Keys value = Keys.None;
        int em = Font.Height;
        using (var dialog = new Form { Text = action ? "检测按键" : "设置快捷键", Font = Font,
            ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false, MaximizeBox = false, ClientSize = new Size(21*em, 6*em), BackColor = Color.White })
        {
            var zone = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.FromArgb(236,247,244), ForeColor = Teal,
                Text = action ? "按下键盘按键，或在这里点击鼠标按键\n可以同时按住 Ctrl、Shift、Alt"
                              : "请按下快捷键，可搭配 Ctrl、Shift、Alt\n关闭窗口取消修改" };
            dialog.Controls.Add(zone);
            detectAction = action;
            detecting = dialog;
            editingMacro = true;
            acceptChord = delegate(Keys chord) {
                if (value != Keys.None) return;
                value = chord;
                dialog.BeginInvoke(new Action(delegate { if (!dialog.IsDisposed) dialog.DialogResult = DialogResult.OK; }));
            };
            if (action) zone.MouseDown += delegate(object s, MouseEventArgs e) {
                Keys key = e.Button == MouseButtons.Left ? Keys.LButton : e.Button == MouseButtons.Right ? Keys.RButton :
                    e.Button == MouseButtons.Middle ? Keys.MButton : e.Button == MouseButtons.XButton1 ? Keys.XButton1 : Keys.XButton2;
                acceptChord(key | CurrentMods);
            };
            try { return dialog.ShowDialog(owner) == DialogResult.OK ? value : Keys.None; }
            finally { detecting = null; acceptChord = null; editingMacro = previous; }
        }
    }

    private static void SetDetectedKey(ComboBox list, Keys chord, CheckBox control, CheckBox shiftBox, CheckBox altBox)
    {
        if (chord == Keys.None) return;
        for (int i = 0; i < list.Items.Count; i++)
            if (((KeyValuePair<Keys,string>)list.Items[i]).Key == (chord & Keys.KeyCode)) list.SelectedIndex = i;
        control.Checked = (chord & Keys.Control) != 0;
        shiftBox.Checked = (chord & Keys.Shift) != 0;
        altBox.Checked = (chord & Keys.Alt) != 0;
    }

    private static List<InputStep> ExpandStep(InputStep step, bool click, bool control, bool shiftKey, bool altKey)
    {
        var result = new List<InputStep>();
        if (step.Key == Keys.None) { result.Add(step); return result; }
        var modifiers = new List<Keys>();
        Keys own = InputStep.Modifier(step.Key);
        if (control && own != Keys.Control) modifiers.Add(Keys.LControlKey);
        if (shiftKey && own != Keys.Shift) modifiers.Add(Keys.LShiftKey);
        if (altKey && own != Keys.Alt) modifiers.Add(Keys.LMenu);
        int delay = step.Delay;
        step.Delay = 0;
        if (step.Down)
            foreach (Keys k in modifiers) result.Add(new InputStep { Key = k, Down = true });
        result.Add(step);
        if (click)
        {
            var up = step.Copy();
            up.Down = false;
            up.Delay = 40;
            result.Add(up);
        }
        if (click || !step.Down)
            for (int j = modifiers.Count-1; j >= 0; j--) result.Add(new InputStep { Key = modifiers[j] });
        result[0].Delay = delay;
        return result;
    }

    private void RefreshCommandLabels()
    {
        record.Text = (macro.State == MacroEngine.Mode.Record ? "结束 " :
            macro.Scope == ScriptScope.Global && !macro.GlobalKeyboard ? "录制鼠标 " : "录制 ") + CommandText(Keys.F7);
        play.Text = (macro.State == MacroEngine.Mode.Play ? "结束 " : "回放 ") + CommandText(Keys.F8);
        pauseButton.Text = (macro.Paused ? "继续 " : "暂停 ") + CommandText(Keys.F10);
        stopButton.Text = "停止 " + CommandText(Keys.F9);
    }

    private void ShortcutMenu(Control source)
    {
        var menu = new ContextMenuStrip();
        foreach (var item in scriptBindings)
        {
            if (item.Command == Keys.None) continue;
            var binding = item;
            menu.Items.Add(binding.Name + "    " + Display(binding.Chord), null,
                delegate { BeginInvoke(new Action(delegate { AssignScriptKey(binding, false); })); });
        }
        menu.Closed += delegate { BeginInvoke(new Action(menu.Dispose)); };
        menu.Show(source, 0, source.Height);
    }
    private void AssignScriptKey(ScriptBinding item, bool clear)
    {
        if (macro.Busy) return;
        CancelCapture();
        Keys chord = clear ? Keys.None : DetectChord(this, false);
        if (chord == item.Chord || (!clear && chord == Keys.None)) return;
        if (!clear && (Array.IndexOf(keys, chord) >= 0 || FindScriptKey(chord) != null ||
            (chord & Keys.KeyCode) == (ScriptCommand(Keys.F9).Chord & Keys.KeyCode) && item.Command != Keys.F9 ||
            item.Command == Keys.F9 && scriptBindings.Exists(b => b != item && (b.Chord & Keys.KeyCode) == (chord & Keys.KeyCode))))
        {
            ScriptFeedback("快捷键与现有操作或停止键冲突，请换一个。");
            return;
        }
        item.Chord = chord;
        RefreshCommandLabels();
        RefreshPins();
        SaveScriptBindings("快捷键已更新。");
    }
    private void ScriptFeedback(string text)
    {
        ShowMacroStatus(text);
        if (notice != null) notice.Text = text;
    }

    private void SaveScriptBindings(string text)
    {
        FileAction(delegate {
            Directory.CreateDirectory(scriptFolder);
            string path = Path.Combine(scriptFolder, "shortcuts.ini");
            var lines = new List<string>();
            foreach (var b in scriptBindings)
                lines.Add((int)b.Command + "\t" + (int)b.Chord + "\t" + b.Name);
            File.WriteAllLines(path + ".tmp", lines);
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
            ScriptFeedback(text);
        });
    }
    private void LoadScriptBindings()
    {
        string path = Path.Combine(scriptFolder, "shortcuts.ini");
        if (File.Exists(path))
        {
            foreach (string line in File.ReadAllLines(path))
            {
                string[] parts = line.Split('\t');
                int id, code;
                if (parts.Length != 3 || !int.TryParse(parts[0], out id) || !int.TryParse(parts[1], out code)) continue;
                Keys chord = (Keys)code;
                if (chord != Keys.None && ((chord & ~(Keys.Control | Keys.Shift | Keys.Alt | Keys.KeyCode)) != 0 ||
                    (int)(chord & Keys.KeyCode) <= 6 || !InputStep.Names.ContainsKey(chord & Keys.KeyCode) ||
                    InputStep.Modifier(chord & Keys.KeyCode) != Keys.None)) continue;
                // Match by stable command ID so retired commands cannot shift saved bindings.
                if (id != 0)
                {
                    var command = ScriptCommand((Keys)id);
                    if (command != null && chord != Keys.None) command.Chord = chord;
                    continue;
                }
                if (PinNamed(parts[2]) == null && File.Exists(ScriptPath(parts[2])))
                    scriptBindings.Add(new ScriptBinding(parts[2], Keys.None) { Chord = chord });
            }
        }
        var taken = new HashSet<Keys>(keys);
        foreach (var b in scriptBindings)
        {
            if (b.Chord == Keys.None || taken.Add(b.Chord)) continue;
            b.Chord = Keys.None;
            if (b.Command == Keys.None) continue;
            for (Keys k = Keys.F7; k <= Keys.F12; k++)
                if (taken.Add(k)) { b.Chord = k; break; }
            if (b.Chord == Keys.None)
                for (Keys k = Keys.A; k <= Keys.Z; k++)
                    if (taken.Add(Keys.Control | Keys.Shift | k)) { b.Chord = Keys.Control | Keys.Shift | k; break; }
        }
    }

    private void PinScript()
    {
        if (dirty || library.SelectedIndex < 0)
        {
            SaveMacro();
            if (dirty || library.SelectedIndex < 0) return;
        }
        string name = library.Text;
        FileAction(delegate {
            InputStep.Load(ScriptPath(name));
            var item = PinNamed(name);
            if (item == null)
            {
                item = new ScriptBinding(name, Keys.None);
                scriptBindings.Add(item);
                SaveScriptBindings("已添加到长按与连点。点击「未绑定」设置快捷键。");
            }
            else ScriptFeedback("此脚本已在长按与连点中。");
            RefreshPins();
            fitSpeedRows = true;
            inputTab.Checked = true;
            inputPane.ScrollControlIntoView(pinnedPanel.Controls[pinnedPanel.Controls.Count - 1]);
        });
    }

    private void RefreshPins()
    {
        pinnedPanel.SuspendLayout();
        while (pinnedPanel.Controls.Count > 0) pinnedPanel.Controls[0].Dispose();
        pinnedPanel.Visible = HasPins;
        int em = Font.Height;
        if (HasPins)
        {
            var title = SettingsTitle("常用脚本");
            title.Margin = new Padding(0, em/3, em, 0);
            var choose = SettingButton(ScopeName, delegate {
                scriptTab.Checked = true;
                if (macro.Scope == ScriptScope.Window) targetSelector.Focus();
                else if (macro.Scope == ScriptScope.Desktop) desktopScope.Focus();
                else globalScope.Focus();
            });
            pinnedPanel.Controls.Add(Line(title, choose));
        }
        foreach (var item in scriptBindings)
        {
            if (item.Command != Keys.None) continue;
            var pin = item;
            var name = new Label { Text = pin.Name, AutoEllipsis = true, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft, Width = 6*em, Height = 2*em, ForeColor = Ink };
            var hotkey = new Button { Text = Display(pin.Chord).Replace(" ", ""), Width = 7*em, Height = 2*em, AutoEllipsis = true,
                AccessibleName = "修改 " + pin.Name + " 快捷键" };
            hotkey.Click += delegate { AssignScriptKey(pin, false); };
            hotkey.MouseUp += delegate(object s, MouseEventArgs e) {
                if (e.Button == MouseButtons.Right) AssignScriptKey(pin, true);
            };
            var start = SettingButton(playingPin == pin ? "停止" : "运行", delegate { RunPin(pin); }, true);
            var remove = SettingButton("移除", delegate {
                if (macro.Busy) return;
                scriptBindings.Remove(pin);
                SaveScriptBindings("已从长按与连点移除，本地脚本仍保留。");
                RefreshPins();
            });
            hotkey.Enabled = remove.Enabled = !macro.Busy;
            start.Enabled = !macro.Busy || playingPin == pin;
            pinnedPanel.Controls.Add(Line(name, hotkey, start, remove));
        }
        pinnedPanel.ResumeLayout(true);
    }

    private void RunPin(ScriptBinding pin)
    {
        if (macro.Busy)
        {
            if (playingPin == pin) ReleaseAll();
            else ScriptFeedback("请先停止当前操作。");
            return;
        }
        if (macro.Target == null || !macro.Target.Alive)
        {
            scriptTab.Checked = true;
            ShowMacroStatus("请先选择目标窗口，再运行常用脚本。");
            targetSelector.Focus();
            return;
        }
        if (keyboardHook == IntPtr.Zero || !ReleaseAll()) return;
        FileAction(delegate {
            // Never replace an unsaved recording with the pinned script.
            var actions = InputStep.Load(ScriptPath(pin.Name));
            playingPin = pin;
            BeginScript(MacroEngine.Mode.Play, actions);
            if (macro.Busy) ScriptFeedback(pin.Name + " · " + macro.Activity);
            else playingPin = null;
        });
    }
}

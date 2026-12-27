using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed partial class AssistantWindow
{
    private enum PromptKind { Edit, Clear, Exit }

    // Owned forms keep confirmations silent, including Enter, Esc and the title-bar close button.
    private sealed class ScriptPrompt : Form
    {
        internal readonly Button Confirm;
        internal readonly Button Cancel;
        internal readonly Panel Body;

        internal ScriptPrompt(AssistantWindow owner, PromptKind kind, string title, string heading,
            string detail, string action, int bodyHeight)
        {
            Font = owner.Font;
            AutoScaleMode = AutoScaleMode.None;
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
            BackColor = Color.White;
            int em = Font.Height, pad = em, width = (kind == PromptKind.Edit ? 24 : 20) * em;
            int header = (kind == PromptKind.Edit ? 4 : 5) * em;
            int footerTop = header + bodyHeight;
            ClientSize = new Size(width, footerTop + 3 * em);
            Color accent = kind == PromptKind.Clear ? Color.FromArgb(190, 54, 54) :
                kind == PromptKind.Exit ? Color.FromArgb(179, 99, 13) : Teal;
            var mark = new Panel { Bounds = new Rectangle(pad, em, 2 * em, 2 * em) };
            mark.Paint += delegate(object sender, PaintEventArgs e) { DrawMark(e.Graphics, kind, accent, mark.Width); };
            Controls.Add(mark);
            int left = mark.Right + em * 2 / 3;
            Controls.Add(new Label {
                Text = heading, Font = new Font(Font.FontFamily, 13, FontStyle.Bold), ForeColor = Ink,
                Bounds = new Rectangle(left, em * 4 / 5, width - left - pad, em * 3 / 2),
                TextAlign = ContentAlignment.MiddleLeft
            });
            Controls.Add(new Label {
                Text = detail, ForeColor = Muted,
                Bounds = new Rectangle(left, em * 5 / 2, width - left - pad, header - em * 5 / 2)
            });
            Body = new Panel { Bounds = new Rectangle(pad, header, width - 2 * pad, bodyHeight) };
            Controls.Add(Body);
            var bar = new Panel { BackColor = Color.FromArgb(246, 248, 249),
                Bounds = new Rectangle(0, footerTop, width, 3 * em) };
            bar.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 1, BackColor = Color.FromArgb(227, 234, 237) });
            Controls.Add(bar);

            Confirm = owner.SettingButton(action, delegate { }, true);
            Cancel = owner.SettingButton(kind == PromptKind.Exit ? "继续编辑" : "取消",
                delegate { DialogResult = DialogResult.Cancel; });
            foreach (var button in new[] { Confirm, Cancel })
            {
                button.AutoSize = false;
                button.Anchor = AnchorStyles.Top | AnchorStyles.Right;
                button.Padding = Padding.Empty;
                button.Top = em * 2 / 3;
                button.Height = em * 5 / 3;
                button.Width = Math.Max(4 * em, TextRenderer.MeasureText(button.Text, Font).Width + em * 3 / 2);
                bar.Controls.Add(button);
            }
            Confirm.Left = width - pad - Confirm.Width;
            Cancel.Left = Confirm.Left - em / 2 - Cancel.Width;
            CancelButton = Cancel;
            if (kind == PromptKind.Edit)
            {
                AcceptButton = Confirm;
            }
            else
            {
                Confirm.BackColor = Confirm.FlatAppearance.BorderColor = Color.FromArgb(190, 53, 53);
                Confirm.FlatAppearance.MouseOverBackColor = Color.FromArgb(163, 39, 39);
                Confirm.FlatAppearance.MouseDownBackColor = Color.FromArgb(141, 31, 31);
                Confirm.DialogResult = DialogResult.OK;
                AcceptButton = Cancel;
                Shown += delegate { Cancel.Focus(); };
            }
        }

        private static void DrawMark(Graphics g, PromptKind kind, Color color, int size)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(size / 48f, size / 48f);
            using (var tint = new SolidBrush(Color.FromArgb(24, color)))
            using (var pen = new Pen(color, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round,
                LineJoin = LineJoin.Round })
            {
                g.FillEllipse(tint, 0, 0, 47, 47);
                if (kind == PromptKind.Clear)
                {
                    g.DrawLines(pen, new[] { new Point(16,20), new Point(17,34), new Point(31,34), new Point(32,20) });
                    g.DrawLine(pen, 13, 16, 35, 16);
                    g.DrawLine(pen, 21, 12, 27, 12);
                    g.DrawLine(pen, 22, 21, 22, 29);
                    g.DrawLine(pen, 26, 21, 26, 29);
                }
                else if (kind == PromptKind.Exit)
                {
                    g.DrawLines(pen, new[] { new Point(23,13), new Point(14,13), new Point(14,35), new Point(23,35) });
                    g.DrawLine(pen, 21, 24, 35, 24);
                    g.DrawLines(pen, new[] { new Point(29,18), new Point(35,24), new Point(29,30) });
                }
                else
                {
                    g.DrawPolygon(pen, new[] { new Point(14,34), new Point(16,27), new Point(30,13),
                        new Point(35,18), new Point(21,32) });
                    g.DrawLine(pen, 27, 16, 32, 21);
                    g.DrawLine(pen, 26, 34, 35, 34);
                }
            }
        }
    }

    private bool ShowScriptPrompt(ScriptPrompt prompt)
    {
        bool previous = editingMacro;
        editingMacro = true;
        try { return prompt.ShowDialog(this) == DialogResult.OK; }
        finally { editingMacro = previous; }
    }

    private bool ConfirmDiscard(bool exit)
    {
        string count = macro.Steps.Count + " 条动作";
        using (var prompt = new ScriptPrompt(this, exit ? PromptKind.Exit : PromptKind.Clear,
            exit ? "退出助手" : "清空动作",
            exit ? "脚本尚未保存" : "清空全部 " + count + "？",
            exit ? "当前脚本有 " + count + "。退出后，未保存的修改将丢失。" :
                "清空后无法撤销。已保存的本地脚本和常用脚本不会受影响。",
            exit ? "放弃并退出" : "清空动作", 0))
            return ShowScriptPrompt(prompt);
    }

    private enum BatchAction { Keep, Press, Release, Move, Click }

    private sealed class StepChanges
    {
        internal int? Delay;
        internal BatchAction Action;
        internal Keys? Key;
        internal Keys Modifiers;
        internal Point? Position;

        // Prepare a replacement before touching the live list. A click or chord can expand
        // one source row into several, while an unselected row always stays intact.
        internal string Prepare(List<InputStep> source, int[] rows, out List<InputStep> output, out List<int> selection)
        {
            output = new List<InputStep>(source.Count);
            selection = new List<int>(rows.Length);
            int selected = 0;
            bool positionUsed = false, keyUsed = false;
            for (int index = 0; index < source.Count; index++)
            {
                if (selected == rows.Length || rows[selected] != index)
                {
                    output.Add(source[index]);
                    continue;
                }
                selected++;
                InputStep step = source[index].Copy();
                if (Delay.HasValue) step.Delay = Delay.Value;
                if (Action == BatchAction.Move)
                {
                    step.Key = Keys.None;
                    step.Down = false;
                }
                else if (step.Key != Keys.None || Action != BatchAction.Keep)
                {
                    if (Key.HasValue) { step.Key = Key.Value; keyUsed = true; }
                    if (step.Key == Keys.None) return "要把移动动作改成按键动作，请同时勾选并指定按键。";
                    if (Action != BatchAction.Keep) step.Down = Action != BatchAction.Release;
                }

                if (!step.Mouse && step.Key != Keys.None)
                {
                    step.X = step.Y = -1;
                }
                else if (Position.HasValue && (step.Mouse || Position.Value.X >= 0))
                {
                    step.X = Position.Value.X;
                    step.Y = Position.Value.Y;
                    positionUsed = true;
                }
                if (step.Key == Keys.None && step.X < 0) return "移动动作需要坐标，请勾选坐标项并填写 X 和 Y。";

                int first = output.Count;
                if (Action == BatchAction.Click || Modifiers != Keys.None)
                    output.AddRange(ExpandStep(step, Action == BatchAction.Click,
                        (Modifiers & Keys.Control) != 0, (Modifiers & Keys.Shift) != 0, (Modifiers & Keys.Alt) != 0));
                else output.Add(step);
                if (output.Count + source.Count - index - 1 > MacroEngine.Limit)
                    return "展开后将超过 " + MacroEngine.Limit + " 条动作，请减少选择数量。";
                for (int i = first; i < output.Count; i++) selection.Add(i);
            }
            if (Key.HasValue && !keyUsed) return "所选行都是移动动作。要设置按键，请同时修改动作。";
            if (Position.HasValue && !positionUsed) return "坐标只适用于鼠标按键或移动动作，请检查所选动作。";
            return null;
        }
    }

    private static void PlaceField(Panel parent, Control field, int left, int center, int width = 0)
    {
        field.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        parent.Controls.Add(field);
        if (width > 0) field.Width = width;
        field.Location = new Point(left, center - field.Height / 2);
    }

    private void EditSelectedSteps(int[] rows)
    {
        int em = Font.Height;
        var first = macro.Steps[rows[0]];
        Keys firstKey = Keys.None;
        InputStep point = null;
        foreach (int row in rows)
        {
            var step = macro.Steps[row];
            if (step.Key != Keys.None && firstKey == Keys.None) firstKey = step.Key;
            if (step.X >= 0 && point == null) point = step;
        }

        using (var dialog = new ScriptPrompt(this, PromptKind.Edit, "批量编辑",
            "批量编辑 " + rows.Length + " 条动作", "只修改勾选的项目，其他值保留各行原有设置。", "应用修改", 14 * em))
        {
            var body = dialog.Body;
            var applyDelay = Check("等待时间");
            var applyAction = Check("动作");
            var applyKey = Check("按键");
            var applyPosition = Check(CoordinateName);
            var delay = Number(0, 3600000, first.Delay);
            var action = DropList();
            action.Items.AddRange(new object[] { "按下", "松开", "移动", "点击" });
            action.SelectedIndex = first.Key == Keys.None ? 2 : first.Down ? 0 : 1;
            var key = KeyList(DropList(), firstKey == Keys.None ? Keys.Space : firstKey);
            var ctrl = Check("Ctrl");
            var shiftBox = Check("Shift");
            var altBox = Check("Alt");
            var detect = SettingButton("检测按键", delegate {
                SetDetectedKey(key, DetectChord(dialog, true), ctrl, shiftBox, altBox);
            });
            var x = Number(0, 100, point == null ? 50 : point.X / 100m);
            var y = Number(0, 100, point == null ? 50 : point.Y / 100m);
            x.DecimalPlaces = y.DecimalPlaces = 2;
            var pointer = Check("鼠标按键使用当前指针位置");
            var note = new Label { ForeColor = Muted, Bounds = new Rectangle(0, 23 * em / 2, body.Width, 5 * em / 2),
                TextAlign = ContentAlignment.MiddleLeft };
            body.Controls.Add(note);
            foreach (int bottom in new[] { 5, 10, 17, 23 })
                body.Controls.Add(new Panel { BackColor = Color.FromArgb(231, 236, 239),
                    Bounds = new Rectangle(0, bottom * em / 2, body.Width, 1) });

            int col = 6 * em;
            PlaceField(body, applyDelay, 0, 5 * em / 4);
            PlaceField(body, delay, col, 5 * em / 4, 7 * em);
            PlaceField(body, SettingLabel("毫秒"), 14 * em, 5 * em / 4);
            PlaceField(body, applyAction, 0, 15 * em / 4);
            PlaceField(body, action, col, 15 * em / 4, 7 * em);
            PlaceField(body, applyKey, 0, 6 * em);
            PlaceField(body, key, col, 6 * em);
            PlaceField(body, detect, 14 * em, 6 * em);
            PlaceField(body, ctrl, col, 15 * em / 2);
            PlaceField(body, shiftBox, 10 * em, 15 * em / 2);
            PlaceField(body, altBox, 14 * em, 15 * em / 2);
            PlaceField(body, applyPosition, 0, 19 * em / 2);
            PlaceField(body, SettingLabel("X"), col, 19 * em / 2);
            PlaceField(body, x, 7 * em, 19 * em / 2, 5 * em);
            PlaceField(body, SettingLabel("%"), 12 * em, 19 * em / 2);
            PlaceField(body, SettingLabel("Y"), 14 * em, 19 * em / 2);
            PlaceField(body, y, 15 * em, 19 * em / 2, 5 * em);
            PlaceField(body, SettingLabel("%"), 20 * em, 19 * em / 2);
            PlaceField(body, pointer, col, 11 * em);

            EventHandler sync = delegate {
                delay.Enabled = applyDelay.Checked;
                action.Enabled = applyAction.Checked;
                bool move = action.Enabled && action.SelectedIndex == 2;
                applyKey.Enabled = !move;
                key.Enabled = detect.Enabled = ctrl.Enabled = shiftBox.Enabled = altBox.Enabled = !move && applyKey.Checked;
                pointer.Enabled = applyPosition.Checked && !move;
                x.Enabled = y.Enabled = applyPosition.Checked && !(pointer.Enabled && pointer.Checked);
                dialog.Confirm.Enabled = delay.Enabled || action.Enabled || key.Enabled || applyPosition.Checked;
                note.ForeColor = Muted;
                note.Text = action.Enabled && action.SelectedIndex == 3 ? "每条选中动作都会变成一次点击，自动生成按下和松开。" :
                    move ? "移动动作需要" + CoordinateName + "，原有按键将移除。" :
                    key.Enabled && (int)Chosen(key) > 6 ? "改成键盘按键后，将移除对应的鼠标坐标。" :
                    applyPosition.Checked ? CoordinateName + "按宽高的百分比计算，只应用于鼠标动作。" :
                    "只勾选等待时间，即可统一间隔并保留按下和松开动作。";
            };
            foreach (var box in new[] { applyDelay, applyAction, applyKey, applyPosition, pointer })
                box.CheckedChanged += sync;
            action.SelectedIndexChanged += sync;
            key.SelectedIndexChanged += sync;
            sync(null, EventArgs.Empty);

            List<InputStep> updated = null;
            List<int> selection = null;
            dialog.Confirm.Click += delegate {
                var changes = new StepChanges();
                if (delay.Enabled) changes.Delay = (int)delay.Value;
                if (action.Enabled) changes.Action = (BatchAction)(action.SelectedIndex + 1);
                if (key.Enabled)
                {
                    changes.Key = Chosen(key);
                    changes.Modifiers = (ctrl.Checked ? Keys.Control : 0) | (shiftBox.Checked ? Keys.Shift : 0) |
                        (altBox.Checked ? Keys.Alt : 0);
                }
                if (applyPosition.Checked)
                    changes.Position = x.Enabled ? new Point((int)(x.Value * 100), (int)(y.Value * 100)) : new Point(-1, -1);
                string error = changes.Prepare(macro.Steps, rows, out updated, out selection);
                if (error != null)
                {
                    note.ForeColor = Color.FromArgb(180, 46, 46);
                    note.Text = error;
                    return;
                }
                dialog.DialogResult = DialogResult.OK;
            };
            if (!ShowScriptPrompt(dialog) || updated == null) return;
            macro.Steps.Clear();
            macro.Steps.AddRange(updated);
            dirty = true;
            RefreshSteps(-1);
            SetStepSelection(selection);
            ShowMacroStatus("已修改 " + rows.Length + " 条动作，点击「另存为」保存。");
        }
    }
}

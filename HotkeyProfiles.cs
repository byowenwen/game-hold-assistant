using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

internal sealed partial class AssistantWindow
{
    private sealed class ProfileSlot
    {
        internal string Path, Name;
        internal Keys[] Keys;
        internal decimal[] Numbers;
        internal int SpeedCount;
        internal readonly Label Label = new Label();
        internal Button Save, Load, Rename;
    }

    private readonly Label profileNotice = new Label { AutoSize = true };
    private bool profileDialogOpen;

    private static bool TryReadBinding(string value, Keys[] existing, out Keys key)
    {
        return Enum.TryParse(value, out key) && (key == Keys.None ||
            (Supported(key) && Array.IndexOf(existing, key) < 0));
    }

    private void ClearBinding(int row)
    {
        CancelCapture();
        if (keys[row] == Keys.None) return;
        if (row == Actions.LeftRepeat || row == Actions.RightRepeat)
        {
            ClickSequence sequence = clicks[row - Actions.LeftRepeat];
            if (sequence.Running && !StopClicks(sequence)) return;
            clickTimer.Enabled = clicks[0].Running || clicks[1].Running;
        }
        else if (row < held.Length && held[row])
        {
            bool repeating = (row == Actions.LeftHold && clicks[0].Running) ||
                (row == Actions.RightHold && clicks[1].Running);
            if (!repeating && !SetHeld(row, false)) return;
        }
        Unregister(binding[row]);
        binding[row] = -1;
        keys[row] = Keys.None;
        selectors[row].Text = Display(Keys.None);
        UpdateStatus();
        if (SaveSettings()) notice.Text = "快捷键已解绑。";
    }

    private void AddProfileControls(TableLayoutPanel options)
    {
        options.Controls.Add(SettingsTitle("快捷键记录"));
        for (int i = 1; i <= 3; i++)
        {
            var slot = new ProfileSlot { Path = Path.ChangeExtension(settings, "记录" + i + ".ini"), Name = "记录 " + i };
            var row = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 4,
                Margin = new Padding(0, 0, 0, Font.Height / 5) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int col = 1; col < 4; col++) row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            slot.Label.AutoEllipsis = true;
            slot.Label.Height = Font.Height + 4;
            slot.Label.TextAlign = ContentAlignment.MiddleLeft;
            slot.Label.Margin = Padding.Empty;
            slot.Label.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            row.Controls.Add(slot.Label);
            slot.Save = SettingButton("保存", delegate { SaveProfile(slot); });
            slot.Load = SettingButton("读取", delegate { LoadProfile(slot); });
            slot.Rename = SettingButton("改名", delegate { RenameProfile(slot); });
            row.Controls.AddRange(new Control[] { slot.Save, slot.Load, slot.Rename });
            options.Controls.Add(row);
            try
            {
                string[] lines = File.ReadAllLines(slot.Path);
                slot.SpeedCount = ReadSpeedCount(ref lines);
                int slots = slot.SpeedCount == 0 ? 3 : speeds.Length;
                int numericStart = 1 + Actions.FirstSpeed + slots;
                if ((lines.Length != numericStart && lines.Length != numericStart + clicks.Length + slots)
                    || string.IsNullOrWhiteSpace(lines[0]))
                    throw new InvalidDataException();
                var parsed = new Keys[numericStart - 1];
                for (int k = 0; k < parsed.Length; k++)
                {
                    Keys chord;
                    if (!TryReadBinding(lines[k + 1], parsed, out chord)) throw new InvalidDataException();
                    parsed[k] = chord;
                }
                if (lines.Length > numericStart)
                {
                    var numbers = new decimal[lines.Length - numericStart];
                    for (int j = 0; j < numbers.Length; j++)
                    {
                        decimal value;
                        if (!decimal.TryParse(lines[numericStart + j], NumberStyles.AllowDecimalPoint,
                            CultureInfo.InvariantCulture, out value)) throw new InvalidDataException();
                        bool valid = j < clicks.Length ? value >= 1 && value <= MaxRate && value == decimal.Truncate(value)
                            : value >= 0.1m && value <= 16m && value == decimal.Round(value, 2);
                        if (!valid) throw new InvalidDataException();
                        numbers[j] = value;
                    }
                    slot.Numbers = numbers;
                }
                slot.Name = lines[0];
                slot.Keys = parsed;
            }
            catch (FileNotFoundException) { }
            catch (Exception ex)
            {
                if (!(ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException)) throw;
                profileNotice.Text = "部分记录无法读取，请检查记录文件。";
            }
            RefreshSlot(slot);
        }
        var reset = SettingButton("重置快捷键", ResetHotkeys);
        reset.Anchor = AnchorStyles.Left;
        reset.Margin = new Padding(0, Font.Height / 3, 0, 0);
        options.Controls.Add(reset);
        profileNotice.Dock = DockStyle.Top;
        profileNotice.Margin = new Padding(0, Font.Height / 3, 0, 0);
        profileNotice.ForeColor = Muted;
        profileNotice.TextChanged += delegate { profileNotice.Visible = profileNotice.Text.Length > 0; };
        profileNotice.Visible = profileNotice.Text.Length > 0;
        options.Controls.Add(profileNotice);
    }

    private static void RefreshSlot(ProfileSlot slot)
    {
        bool occupied = File.Exists(slot.Path);
        slot.Label.Text = slot.Name + (slot.Keys != null ? "" : occupied ? "（无法读取）" : "（空）");
        slot.Save.Text = occupied ? "覆盖" : "保存";
        slot.Load.Enabled = slot.Rename.Enabled = slot.Keys != null;
    }

    private void SaveProfile(ProfileSlot slot)
    {
        string name = slot.Name;
        if (File.Exists(slot.Path) && !ProfileDialog("覆盖记录", "用当前快捷键、点击频率和全部倍速设置覆盖“" + name + "”？", "覆盖", false, ref name)) return;
        WriteProfile(slot, name, keys, Array.ConvertAll(profileEditors, editor => editor.Value), speedCount);
    }

    private void RenameProfile(ProfileSlot slot)
    {
        string name = slot.Name;
        if (ProfileDialog("修改记录名称", "记录名称", "保存", true, ref name) && name != slot.Name)
            WriteProfile(slot, name, slot.Keys, slot.Numbers, slot.SpeedCount);
    }

    private void WriteProfile(ProfileSlot slot, string name, Keys[] values, decimal[] numbers, int count)
    {
        var lines = new List<string> { name };
        lines.AddRange(Array.ConvertAll(values, k => k.ToString()));
        if (numbers != null) lines.AddRange(Array.ConvertAll(numbers, n => n.ToString(CultureInfo.InvariantCulture)));
        if (count != 0) lines.Add("SpeedCount=" + count);
        string temp = slot.Path + ".tmp";
        try
        {
            File.WriteAllLines(temp, lines);
            if (File.Exists(slot.Path)) File.Replace(temp, slot.Path, null);
            else File.Move(temp, slot.Path);
        }
        catch (Exception ex)
        {
            if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
            profileNotice.Text = "保存失败，请检查程序目录是否可写。";
            return;
        }
        slot.Name = name;
        slot.Keys = (Keys[])values.Clone();
        slot.Numbers = numbers;
        slot.SpeedCount = count;
        RefreshSlot(slot);
        profileNotice.Text = "已保存“" + name + "”。";
    }

    private void LoadProfile(ProfileSlot slot)
    {
        string name = slot.Name;
        string scope = slot.Numbers == null ? "快捷键？此旧记录会保留当前点击频率和倍速档位。"
            : slot.SpeedCount == 0 ? "快捷键、点击频率和前三档倍率？其余档位会保留。"
            : "快捷键、点击频率和全部倍速设置（显示 " + slot.SpeedCount + " 档）？";
        if (!ProfileDialog("读取快捷键记录", "读取“" + name + "”并替换当前" + scope, "读取并替换", false, ref name)) return;
        ApplyBindings(slot.Keys, slot.Numbers, "已读取“" + name + "”。", slot.SpeedCount);
    }

    private void ResetHotkeys()
    {
        string unused = "";
        if (ProfileDialog("重置快捷键", "将全部快捷键恢复为默认绑定？点击频率、倍速档位和已存记录会保留。", "重置", false, ref unused))
            ApplyBindings(DefaultKeys, null, "快捷键已恢复为默认绑定。");
    }

    private void ApplyBindings(Keys[] target, decimal[] numbers, string success, int count = 0)
    {
        if (keyboardHook == IntPtr.Zero) { profileNotice.Text = "键盘监听未启用，请重新打开助手。"; return; }
        if (count == 0) count = speedCount;
        if (target.Length < keys.Length)
        {
            // A three-preset profile has no bindings or values for rows four to eight.
            var merged = (Keys[])keys.Clone();
            target.CopyTo(merged, 0);
            for (int i = target.Length; i < merged.Length; i++)
                if (Array.IndexOf(target, merged[i]) >= 0) merged[i] = Keys.None;
            target = merged;
        }
        var next = new int[keys.Length];
        var acquired = new List<int>();
        // Reuse registrations by chord so swapped rows can be applied together.
        for (int i = 0; i < keys.Length; i++)
        {
            Keys chord = target[i];
            if (i >= Actions.FirstSpeed + count) { next[i] = -1; continue; }
            if (FindScriptKey(chord) != null)
            {
                acquired.ForEach(Unregister);
                profileNotice.Text = Display(chord) + " 已用于脚本，请先更改脚本快捷键。";
                return;
            }
            int old = Array.IndexOf(keys, chord);
            next[i] = old >= 0 ? binding[old] : -1;
            if (chord == Keys.None || next[i] >= 0) continue;
            next[i] = Register(chord);
            if (next[i] < 0)
            {
                acquired.ForEach(Unregister);
                profileNotice.Text = Display(chord) + " 已被占用，当前绑定已保留。";
                return;
            }
            acquired.Add(next[i]);
        }
        if (!ReleaseAll())
        {
            acquired.ForEach(Unregister);
            profileNotice.Text = notice.Text;
            return;
        }
        foreach (int id in binding) if (id >= 0 && Array.IndexOf(next, id) < 0) Unregister(id);
        next.CopyTo(binding, 0);
        target.CopyTo(keys, 0);
        if (numbers != null)
        {
            restoringProfile = true;
            try
            {
                for (int i = 0; i < numbers.Length; i++) profileEditors[i].Value = numbers[i];
            }
            finally { restoringProfile = false; }
        }
        for (int i = 0; i < keys.Length; i++) selectors[i].Text = Display(keys[i]);
        ShowSpeedRows(count);
        UpdateStatus();
        profileNotice.Text = SaveSettings() ? success : notice.Text;
    }

    // A regular owned form avoids the system sound played by a message box.
    private bool ProfileDialog(string title, string prompt, string action, bool rename, ref string name)
    {
        using (var dialog = new Form { Text = title, Font = Font, StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, ShowInTaskbar = false, MinimizeBox = false,
            MaximizeBox = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink })
        {
            var body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(Font.Height) };
            body.Controls.Add(new Label { Text = prompt, AutoSize = true, MaximumSize = new Size(Font.Height * 20, 0) });
            var input = new TextBox { Width = Font.Height * 15, MaxLength = 32, Text = name };
            body.Controls.Add(input);
            input.Visible = rename;
            var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var cancel = new Button { Text = "取消", DialogResult = DialogResult.Cancel, AutoSize = true };
            var ok = new Button { Text = action, DialogResult = DialogResult.OK, AutoSize = true };
            input.TextChanged += delegate { ok.Enabled = !string.IsNullOrWhiteSpace(input.Text); };
            buttons.Controls.AddRange(new Control[] { cancel, ok });
            body.Controls.Add(buttons);
            dialog.Controls.Add(body);
            dialog.CancelButton = cancel;
            dialog.AcceptButton = rename ? ok : cancel;
            dialog.Shown += delegate { if (rename) { input.Focus(); input.SelectAll(); } else cancel.Focus(); };
            profileDialogOpen = true;
            // Let even a bound single letter or Space be typed into the name field.
            if (rename) foreach (int id in binding) Unregister(id);
            try
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return false;
                if (rename) name = input.Text.Trim();
                return true;
            }
            finally
            {
                if (rename && keyboardHook != IntPtr.Zero)
                {
                    for (int i = 0; i < ActiveRows; i++) binding[i] = Register(keys[i]);
                    UpdateStatus();
                }
                profileDialogOpen = false;
            }
        }
    }
}

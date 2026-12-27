using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class StepListView : ListView
{
    internal bool ToggleMode;
    internal event Action<int, Point> ShowMenu;
    private int rightRow = -1;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

    internal void SelectRow(int index)
    {
        SelectedIndices.Add(index);
        MarkRow(index);
    }

    internal void MarkRow(int index)
    {
        Items[index].Focused = true;
        // Set the native selection anchor so the next Shift-click starts at this row.
        SendMessage(Handle, 0x1043, IntPtr.Zero, new IntPtr(index));
    }

    protected override void WndProc(ref Message m)
    {
        const int LeftDown = 0x201, RightDown = 0x204, RightUp = 0x205;
        bool toggle = m.Msg == LeftDown && ToggleMode && ModifierKeys == Keys.None;
        if (m.Msg == RightDown || toggle)
        {
            Point p = new Point(m.LParam.ToInt32());
            var item = GetItemAt(p.X, p.Y);
            int row = item == null ? -1 : item.Index;
            Focus();
            if (toggle)
            {
                if (row >= 0)
                {
                    if (SelectedIndices.Contains(row)) SelectedIndices.Remove(row);
                    else SelectedIndices.Add(row);
                    MarkRow(row);
                }
            }
            else
            {
                // Preserve a group when the user right-clicks within the selection.
                rightRow = row;
                if (row >= 0 && !SelectedIndices.Contains(row))
                {
                    SelectedIndices.Clear();
                    SelectRow(row);
                }
            }
            return;
        }
        if (m.Msg == RightUp)
        {
            if (ShowMenu != null) ShowMenu(rightRow, new Point(m.LParam.ToInt32()));
            rightRow = -1;
            return;
        }
        base.WndProc(ref m);
    }
}

internal sealed partial class AssistantWindow
{
    private readonly ContextMenuStrip stepMenu = new ContextMenuStrip();
    private Label stepHint;
    private bool updatingSelection;

    private void UpdateStepHint()
    {
        if (updatingSelection || stepHint == null || timeline.IsDisposed) return;
        string hint = timeline.ToggleMode ? "多选模式 · 单击切换，Esc 退出" : "Shift 连选 · Ctrl 多选 · 右键更多";
        stepHint.Text = "已选 " + timeline.SelectedIndices.Count + " / " + timeline.VirtualListSize + "    " + hint;
        stepHint.ForeColor = timeline.ToggleMode ? Teal : Muted;
    }

    private void ConfigureStepMenu(FlowLayoutPanel editor)
    {
        stepHint = SettingLabel("");
        editor.Controls.Add(stepHint);
        UpdateStepHint();
        timeline.SelectedIndexChanged += delegate { UpdateStepHint(); };
        timeline.VirtualItemsSelectionRangeChanged += delegate { UpdateStepHint(); };
        timeline.Disposed += delegate { stepMenu.Dispose(); };
        stepMenu.Font = Font;
        var multiple = new ToolStripMenuItem("多选模式（单击切换）") { CheckOnClick = true };
        multiple.CheckedChanged += delegate {
            timeline.ToggleMode = multiple.Checked;
            UpdateStepHint();
        };
        stepMenu.Items.Add(multiple);
        var all = stepMenu.Items.Add("全选", null, delegate { SelectSteps(0, macro.Steps.Count); });
        var invert = stepMenu.Items.Add("反选", null, delegate { SelectSteps(0, macro.Steps.Count, true); });
        var none = stepMenu.Items.Add("取消选择", null, delegate { timeline.SelectedIndices.Clear(); UpdateStepHint(); });
        int anchor = -1;
        var above = stepMenu.Items.Add("选择上方全部", null, delegate { SelectSteps(0, anchor); });
        var below = stepMenu.Items.Add("选择下方全部", null, delegate { SelectSteps(anchor + 1, macro.Steps.Count); });
        stepMenu.Items.Add(new ToolStripSeparator());
        var insert = stepMenu.Items.Add("在此后插入", null, delegate { EditStep(true, anchor); });
        var edit = stepMenu.Items.Add("编辑", null, delegate { EditStep(false); });
        var up = stepMenu.Items.Add("上移", null, delegate { MoveStep(-1); });
        var down = stepMenu.Items.Add("下移", null, delegate { MoveStep(1); });
        stepMenu.Items.Add(new ToolStripSeparator());
        var keep = stepMenu.Items.Add("仅保留选中", null, delegate { DeleteSteps(true); });
        var delete = stepMenu.Items.Add("删除选中", null, delegate { DeleteSteps(false); });
        delete.ForeColor = Color.Firebrick;

        Action<int, Point> open = delegate(int row, Point point) {
            if (macro.Busy || editingMacro) return;
            int count = macro.Steps.Count, selected = timeline.SelectedIndices.Count;
            anchor = row >= 0 && row < count ? row : -1;
            above.Enabled = anchor > 0;
            below.Enabled = anchor >= 0 && anchor < count - 1;
            all.Enabled = selected < count;
            invert.Enabled = count > 0;
            none.Enabled = delete.Enabled = selected > 0;
            edit.Enabled = selected > 0;
            edit.Text = selected > 1 ? "批量编辑（" + selected + " 条）" : "编辑";
            keep.Enabled = selected > 0 && selected < count;
            up.Enabled = selected > 0 && !timeline.SelectedIndices.Contains(0);
            down.Enabled = selected > 0 && !timeline.SelectedIndices.Contains(count - 1);
            insert.Enabled = count < MacroEngine.Limit;
            insert.Text = anchor >= 0 ? "在此后插入" : "插入";
            stepMenu.Show(timeline, point);
        };
        timeline.ShowMenu += open;
        timeline.KeyDown += delegate(object sender, KeyEventArgs e) {
            if (macro.Busy) return;
            if (e.KeyData == (Keys.Control | Keys.A)) SelectSteps(0, macro.Steps.Count);
            else if (e.KeyData == Keys.Enter || e.KeyData == Keys.F2) EditStep(false);
            else if (e.KeyData == Keys.Delete) DeleteSteps(false);
            else if (e.KeyData == Keys.Escape)
            {
                multiple.Checked = false;
                timeline.SelectedIndices.Clear();
                UpdateStepHint();
            }
            else if (e.KeyData == Keys.Apps || e.KeyData == (Keys.Shift | Keys.F10))
            {
                var focus = timeline.FocusedItem;
                open(focus == null ? -1 : focus.Index, focus == null ? Point.Empty : focus.Bounds.Location);
            }
            else return;
            e.SuppressKeyPress = true;
        };
    }

    // Ranges are half-open and exclude the clicked row for the above/below commands.
    private void SelectSteps(int start, int end, bool invert = false)
    {
        if (macro.Busy || start < 0 || end > macro.Steps.Count || end < start) return;
        var rows = new List<int>(end - start);
        var skip = invert ? new HashSet<int>(SelectedSteps()) : null;
        for (int i = start; i < end; i++)
            if (skip == null || !skip.Contains(i)) rows.Add(i);
        SetStepSelection(rows);
    }

    private int[] SelectedSteps()
    {
        var rows = new int[timeline.SelectedIndices.Count];
        timeline.SelectedIndices.CopyTo(rows, 0);
        return rows;
    }

    private void SetStepSelection(IList<int> rows)
    {
        updatingSelection = true;
        timeline.BeginUpdate();
        try
        {
            timeline.SelectedIndices.Clear();
            foreach (int row in rows) timeline.SelectedIndices.Add(row);
            if (rows.Count > 0) timeline.MarkRow(rows[0]);
        }
        finally
        {
            timeline.EndUpdate();
            updatingSelection = false;
            UpdateStepHint();
        }
    }

    private void MoveStep(int delta)
    {
        if (macro.Busy) return;
        if (delta == 0) { DeleteSteps(false); return; }
        int[] rows = SelectedSteps();
        if (rows.Length == 0 || rows[0] + delta < 0 || rows[rows.Length-1] + delta >= macro.Steps.Count) return;
        // Move up in ascending order, down in descending order to preserve relative order.
        for (int n = 0; n < rows.Length; n++)
        {
            int j = delta < 0 ? n : rows.Length - n - 1;
            int i = rows[j];
            var step = macro.Steps[i];
            macro.Steps[i] = macro.Steps[i + delta];
            macro.Steps[i + delta] = step;
            rows[j] += delta;
        }
        dirty = true;
        SetStepSelection(rows);
        timeline.Invalidate();
        timeline.EnsureVisible(delta < 0 ? rows[0] : rows[rows.Length-1]);
        ShowMacroStatus("已移动 " + rows.Length + " 条动作。");
    }

    private void DeleteSteps(bool keepSelected)
    {
        if (macro.Busy) return;
        int[] rows = SelectedSteps();
        if (rows.Length == 0) return;
        if (rows.Length == macro.Steps.Count)
        {
            if (!keepSelected) ClearSteps();
            return;
        }
        var selected = new HashSet<int>(rows);
        int index = 0;
        int removed = macro.Steps.RemoveAll(delegate(InputStep step) { return selected.Contains(index++) != keepSelected; });
        dirty = true;
        RefreshSteps(keepSelected ? 0 : Math.Min(rows[0], macro.Steps.Count - 1));
        ShowMacroStatus("已删除 " + removed + " 条，保留 " + macro.Steps.Count + " 条。点击「另存为」保存。");
    }
}

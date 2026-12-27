using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

// Local association only. A shared .gha cannot request a process or start a program.
internal sealed class WindowProgram
{
    internal readonly string Exe, Class, Fingerprint;
    internal GameWindow Selected;
    internal bool Ambiguous;

    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    internal WindowProgram(string exe, string windowClass, string fingerprint)
    {
        Exe = exe;
        Class = windowClass;
        Fingerprint = fingerprint;
    }

    // WinForms and WPF append process-specific identifiers to their class names.
    private static string StableClass(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.StartsWith("HwndWrapper[", StringComparison.Ordinal)) return "HwndWrapper";
        int suffix = value.IndexOf(".app.", StringComparison.Ordinal);
        if (suffix > 0 && value.StartsWith("WindowsForms", StringComparison.Ordinal)) return value.Substring(0, suffix);
        return value;
    }

    private static string ImagePath(uint pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return null;
        try
        {
            int size = 32768;
            var path = new StringBuilder(size);
            return QueryFullProcessImageName(h, 0, path, ref size) ? path.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    private static string LocationId(string path)
    {
        using (var sha = SHA256.Create())
            return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
    }

    internal static WindowProgram Capture(GameWindow target)
    {
        if (target == null || target.Scope != ScriptScope.Window || !target.Alive) return null;
        string path = ImagePath(target.Pid);
        string cls = StableClass(target.WindowClass);
        if (string.IsNullOrEmpty(path) || cls.Length == 0 || cls.IndexOfAny(new[] { '\r', '\n', '\t' }) >= 0) return null;
        return new WindowProgram(Path.GetFileName(path), cls, LocationId(path)) { Selected = target };
    }

    internal bool SameProgram(WindowProgram other)
    {
        return other != null && Fingerprint == other.Fingerprint && Class == other.Class;
    }

    internal bool Ready { get { return Selected != null && Selected.Alive; } }

    internal void Resolve(List<GameWindow> windows, Dictionary<uint, string> locations)
    {
        Selected = null;
        Ambiguous = false;
        foreach (var w in windows)
        {
            if (StableClass(w.WindowClass) != Class) continue;
            string id;
            if (!locations.TryGetValue(w.Pid, out id))
            {
                string path = ImagePath(w.Pid);
                id = string.IsNullOrEmpty(path) ? null : LocationId(path);
                locations[w.Pid] = id;
            }
            if (id != Fingerprint || !w.Alive) continue;
            if (Selected != null)
            {
                Selected = null;
                Ambiguous = true;
                break;
            }
            Selected = w;
        }
    }

    internal string Status
    {
        get { return (Ready ? "已匹配 " : Ambiguous ? "多个窗口，请选择 " : "等待程序 ") + Exe; }
    }
}

internal sealed partial class AssistantWindow
{
    // Empty key = last manually chosen application. Other keys are local script names.
    private readonly Dictionary<string, WindowProgram> programs =
        new Dictionary<string, WindowProgram>(StringComparer.OrdinalIgnoreCase);
    private readonly Timer programTimer = new Timer { Interval = 2000 };
    private WindowProgram editorProgram;
    private string ProgramFile { get { return Path.Combine(scriptFolder, "window-targets.ini"); } }

    private WindowProgram ProgramFor(string name)
    {
        WindowProgram result;
        return programs.TryGetValue(name ?? "", out result) ? result : null;
    }

    private void LoadPrograms()
    {
        if (!File.Exists(ProgramFile)) return;
        foreach (string line in File.ReadLines(ProgramFile))
        {
            string[] f = line.Split('\t');
            if (f.Length != 4 || f[1].Length == 0 || f[2].Length == 0 || f[3].Length != 44 ||
                f[1].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
            if (f[0].Length > 0 && (string.IsNullOrWhiteSpace(f[0]) || f[0] == "." || f[0] == ".." ||
                f[0].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !File.Exists(ScriptPath(f[0])))) continue;
            programs[f[0]] = new WindowProgram(f[1], f[2], f[3]);
        }
        editorProgram = ProgramFor("");
    }

    private void StoreProgram(string name, WindowProgram program)
    {
        if (program == null)
        {
            if (!programs.Remove(name)) return;
        }
        else programs[name] = program;
        bool stored = false;
        FileAction(delegate {
            Directory.CreateDirectory(scriptFolder);
            var lines = new List<string>();
            foreach (var pair in programs)
            {
                var p = pair.Value;
                lines.Add(pair.Key + "\t" + p.Exe + "\t" + p.Class + "\t" + p.Fingerprint);
            }
            string temp = ProgramFile + ".tmp";
            File.WriteAllLines(temp, lines);
            if (File.Exists(ProgramFile)) File.Replace(temp, ProgramFile, null);
            else File.Move(temp, ProgramFile);
            stored = true;
        });
        if (!stored && IsHandleCreated)
            BeginInvoke(new Action(delegate {
                if (!IsDisposed) ScriptFeedback("程序匹配设置仅本次有效，请检查键鼠脚本目录的写入权限。");
            }));
    }

    private void RememberEditorWindow(GameWindow target)
    {
        editorProgram = WindowProgram.Capture(target);
        StoreProgram("", editorProgram);
        ShowMacroStatus(editorProgram == null ? "已选择窗口，无法识别程序路径，仅本次有效。" :
            "已记住 " + editorProgram.Exe + "。" +
            (loadedScript != null && HasUnsavedMacro ? "点击「保存」将此程序关联到当前脚本。" : "切到目标窗口后即可使用快捷键。"));
    }

    private void UseEditorProgram(WindowProgram program)
    {
        editorProgram = program;
        if (!windowScope.Checked) return;
        SelectPickedWindow(program == null ? null : program.Selected, false);
    }

    // Resolve on the UI timer, never from the keyboard hook. All waiting scripts
    // share one window enumeration and at most one path query per candidate PID.
    private void MatchPrograms()
    {
        if (macro.Busy || editingMacro || profileDialogOpen || pickingWindow || targetSelector.DroppedDown) return;
        var pending = new HashSet<WindowProgram>();
        if (windowScope.Checked && editorProgram != null && !editorProgram.Ready) pending.Add(editorProgram);
        foreach (var pin in scriptBindings)
        {
            if (pin.Command != Keys.None || pin.Options == null || pin.Options.Scope != ScriptScope.Window) continue;
            var p = ProgramFor(pin.Name);
            if (p != null && !p.Ready) pending.Add(p);
        }
        if (pending.Count == 0) return;

        var windows = GameWindow.List(true);
        var locations = new Dictionary<uint, string>();
        bool changed = false;
        foreach (var p in pending)
        {
            bool wasAmbiguous = p.Ambiguous;
            bool hadWindow = p.Selected != null;
            p.Resolve(windows, locations);
            if (p.Selected == null && !hadWindow && wasAmbiguous == p.Ambiguous) continue;
            changed = true;
            if (windowScope.Checked && p == editorProgram) UseEditorProgram(p);
        }
        if (changed && HasPins) RefreshPins();
    }
}

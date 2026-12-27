using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

// Hosts only the CE instance launched by this window. The native CE controls
// retain ownership of process selection, table editing and save prompts.
internal sealed class CeWorkspace : UserControl
{
    internal static readonly string[] Versions = { "7.7", "7.5", "7.4" };
    internal string PreferredVersion { get; set; }
    internal string CustomPath { get; set; }
    internal bool Running { get { return engine != null && !engine.HasExited; } }
    internal string RunningPath { get { return Running ? engine.StartInfo.FileName : null; } }
    internal const string EngineFile = "cheatengine-x86_64.exe";
    private readonly Panel surface = new Panel();
    private readonly Label message = new Label();
    private readonly Button connect = new Button();
    private readonly Label summary;
    private readonly Timer monitor = new Timer();
    private readonly Stopwatch waiting = new Stopwatch();
    private Process engine;
    private string prefix;
    private IntPtr reporter, child, originalParent;
    private int originalStyle;
    private Rect originalBounds;
    private bool failed;
    private bool closeRequested, closeSent;
    private readonly Stopwatch closeReply = new Stopwatch();
    private readonly SendAsyncProc closeCallback;
    internal event Action ReadyToClose;
    private int selectedPid;
    private IntPtr speedInput;
    private string pendingId;
    private decimal pendingSpeed;
    internal decimal? CurrentRate { get; private set; }
    private bool pendingStop;
    private string pendingPrefix;
    private readonly Stopwatch responseTime = new Stopwatch();
    internal event Action<string> SpeedFeedback;
    internal event Action<string, string> SpeedReadingChanged;
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint messageId, UIntPtr unused,
        string text, uint flags, uint timeout, out UIntPtr result);
    private const int Style = -16, Child = 0x40000000;
    private const int Popup = unchecked((int)0x80000000);
    private const int Frame = 0x00CF0000;
    private struct Rect { internal int Left, Top, Right, Bottom; }
    private delegate bool EnumProc(IntPtr window, IntPtr data);
    private delegate void SendAsyncProc(IntPtr window, uint messageId, UIntPtr data, IntPtr result);
    [DllImport("user32.dll", EntryPoint = "SendMessageCallbackW", SetLastError = true)]
    private static extern bool SendMessageCallback(IntPtr window, uint messageId, UIntPtr wparam,
        IntPtr lparam, SendAsyncProc callback, UIntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int count);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetStyle(IntPtr window, int field);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)] private static extern int SetStyle(IntPtr window, int field, int value);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetParent(IntPtr window, IntPtr parent);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect bounds);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    internal CeWorkspace(Label summary)
    {
        this.summary = summary;
        closeCallback = delegate { closeReply.Restart(); };
        Dock = DockStyle.Fill;
        surface.Dock = DockStyle.Fill;
        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(4) };
        connect.Text = "连接 CE";
        connect.AutoSize = true;
        connect.Click += delegate { StartEngine(true); };
        message.AutoSize = true;
        message.Anchor = AnchorStyles.Left;
        top.Controls.Add(connect);
        top.Controls.Add(message);
        Controls.Add(surface);
        Controls.Add(top);
        surface.Resize += delegate { Fit(); };
        monitor.Interval = 400;
        monitor.Tick += delegate { Poll(); };
    }

    internal static bool InspectEngine(string exe, out Version version, out string error)
    {
        version = null;
        error = "未找到 " + EngineFile + "，请在设置中重新选择 CE。";
        if (string.IsNullOrEmpty(exe) || exe.Length < 4 || exe[1] != ':' || exe[2] != '\\'
            || !File.Exists(exe) || !string.Equals(Path.GetFileName(exe), EngineFile, StringComparison.OrdinalIgnoreCase))
            return false;
        error = "无法读取 CE 版本，请检查文件和访问权限。";
        FileVersionInfo info;
        try { info = FileVersionInfo.GetVersionInfo(exe); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (Win32Exception) { return false; }
        var detected = new Version(info.FileMajorPart, info.FileMinorPart);
        if (Array.IndexOf(Versions, detected.ToString()) < 0 ||
            !string.Equals(info.FileDescription, "Cheat Engine", StringComparison.OrdinalIgnoreCase))
        {
            error = "未识别为支持的 CE 版本，请选择 7.7、7.5 或 7.4。";
            return false;
        }
        version = detected;
        if (!File.Exists(CeScript.Destination(exe)))
        {
            error = "已找到 CE " + version + "，点击「连接 CE」即可自动安装配套脚本。";
            return false;
        }
        error = null;
        return true;
    }

    internal string ResolveEngine(out Version version, out string error)
    {
        if (!string.IsNullOrEmpty(CustomPath))
        {
            InspectEngine(CustomPath, out version, out error);
            return version == null ? null : CustomPath;
        }
        string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return FindEngine(root, PreferredVersion, out version, out error);
    }

    internal static string FindEngine(string root, string preferred, out Version version, out string error)
    {
        version = null;
        error = "未找到 64 位 CE" + (preferred == null ? "" : " " + preferred) + "。请在「设置 → CE 版本」点击「选择 CE…」。";
        string candidate = null;
        bool candidateReady = false;
        var folders = new System.Collections.Generic.List<string> { "Cheat Engine" };
        foreach (string label in Versions) folders.Add("Cheat Engine " + label);
        foreach (string name in folders)
        {
            string folder = Path.Combine(root, name);
            string exe = Path.Combine(folder, EngineFile);
            Version detected;
            string issue;
            bool ready = InspectEngine(exe, out detected, out issue);
            if (detected == null || (preferred != null && preferred != detected.ToString())) continue;
            // Prefer an already configured CE. Otherwise offer the newest one for setup.
            if (candidateReady && !ready) continue;
            if (ready == candidateReady && version != null && detected <= version) continue;
            version = detected;
            candidate = exe;
            candidateReady = ready;
            error = issue;
        }
        return candidate;
    }

    internal void StartEngine(bool configure = false)
    {
        if (engine != null && !engine.HasExited)
        {
            if (failed) { failed = false; waiting.Restart(); monitor.Start(); }
            return;
        }
        Version version;
        string error;
        string exe = ResolveEngine(out version, out error);
        // Scanning on startup only reports missing scripts. Install on explicit connection.
        if (exe != null && error != null && configure) CeScript.Prepare(exe, out error);
        if (exe == null || error != null)
        {
            Report(error);
            return;
        }
        string session = Guid.NewGuid().ToString("N");
        var start = new ProcessStartInfo(exe, version >= new Version(7, 7) ? "nosplash" : "") {
            UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe),
            WindowStyle = ProcessWindowStyle.Hidden };
        start.EnvironmentVariables["GAME_HOLD_SESSION"] = session;
        start.EnvironmentVariables["GAME_HOLD_HOST"] = Handle.ToInt64().ToString(CultureInfo.InvariantCulture);
        try
        {
            if (engine != null) engine.Dispose();
            engine = Process.Start(start);
            connect.Text = "CE " + version;
            prefix = "GHA/" + session + "/";
            reporter = IntPtr.Zero;
            selectedPid = 0;
            speedInput = IntPtr.Zero;
            pendingId = null;
            failed = false;
            connect.Enabled = false;
            Report("正在连接 CE…");
            waiting.Restart();
            monitor.Start();
        }
        catch (Win32Exception e)
        {
            Report(e.NativeErrorCode == 740
                ? "CE " + version + " 需要管理员权限，请右键以管理员身份运行助手。"
                : "CE 启动失败：" + e.Message);
            connect.Enabled = true;
        }
    }

    private static string Caption(IntPtr window)
    {
        var text = new StringBuilder(256);
        GetWindowText(window, text, text.Capacity);
        return text.ToString();
    }

    private bool Owned(IntPtr window)
    {
        uint pid;
        return window != IntPtr.Zero && GetWindowThreadProcessId(window, out pid) != 0 && pid == engine.Id;
    }

    private void Report(string text)
    {
        selectedPid = 0;
        speedInput = IntPtr.Zero;
        if (pendingId != null) FinishRequest("游戏或 CE 已断开，倍率切换未确认。");
        SetReading(text, null);
        message.Text = text;
    }

    private void SetReading(string context, string speed)
    {
        if (speed == null) CurrentRate = null;
        string text = speed == null ? context : context + "  ·  CE 倍速 " + speed;
        if (summary.Text == text) return;
        summary.Text = text;
        if (SpeedReadingChanged != null) SpeedReadingChanged(context, speed);
    }

    internal string RequestSpeed(decimal rate)
    {
        return SendSpeed(rate, false, "");
    }

    internal string ToggleSpeed(decimal rate)
    {
        // A second click can arrive before CE confirms the first request.
        decimal? target = pendingId != null ? pendingSpeed : CurrentRate;
        return rate == 1m || target == rate ? StopSpeed("") : RequestSpeed(rate);
    }

    internal string StopSpeed(string inputStatus)
    {
        return inputStatus + SendSpeed(1m, true, inputStatus);
    }

    private string SendSpeed(decimal rate, bool stop, string feedbackPrefix)
    {
        if (engine == null || engine.HasExited || selectedPid <= 0)
            return stop ? "当前没有已连接的游戏需要恢复原速。" : "请先在 CE 面板中选择游戏。";
        if (!Owned(speedInput)) return "CE 倍速组件未就绪，请重新打开助手。";
        if (rate < 0.1m || rate > 16m) return "倍率超出范围。";
        string id = Guid.NewGuid().ToString("N");
        string value = stop ? "stop" : ((int)(rate * 100)).ToString(CultureInfo.InvariantCulture);
        string command = string.Format(CultureInfo.InvariantCulture, "{0}:{1}:{2}", id, selectedPid, value);
        UIntPtr result;
        if (SendMessageTimeout(speedInput, 0x000C, UIntPtr.Zero, command, 0x0002, 200, out result) == IntPtr.Zero
            || result == UIntPtr.Zero) return "CE 未接收切换请求。";
        pendingId = id;
        pendingSpeed = rate;
        pendingStop = stop;
        pendingPrefix = feedbackPrefix;
        responseTime.Restart();
        return stop ? "正在停止变速并恢复 1×…" : "正在切换到 " + rate.ToString("0.##") + "×…";
    }

    private void FinishRequest(string text)
    {
        pendingId = null;
        if (SpeedFeedback != null) SpeedFeedback(pendingPrefix + text);
    }

    private void Poll()
    {
        if (engine.HasExited)
        {
            monitor.Stop();
            child = reporter = IntPtr.Zero;
            engine.Dispose();
            engine = null;
            connect.Text = "连接 CE";
            connect.Enabled = true;
            Report("CE 已退出");
            if (closeRequested && ReadyToClose != null) ReadyToClose();
            return;
        }
        if (closeSent && closeReply.Elapsed.TotalSeconds > 2)
        {
            closeSent = closeRequested = false;
            closeReply.Reset();
        }
        if (!Owned(reporter))
        {
            reporter = IntPtr.Zero;
            EnumWindows(delegate(IntPtr w, IntPtr unused) {
                if (!Owned(w) || !Caption(w).StartsWith(prefix, StringComparison.Ordinal)) return true;
                reporter = w;
                return false;
            }, IntPtr.Zero);
        }
        string state = Caption(reporter);
        if (!state.StartsWith(prefix, StringComparison.Ordinal))
        {
            Report(waiting.Elapsed.TotalSeconds < 15 ? "正在连接 CE…" : "等待 CE 就绪，请检查启动提示和 autorun 中的 GameHoldStatus.lua。");
            return;
        }
        string[] values = state.Substring(prefix.Length).Split('/');
        long handle;
        int pid;
        if (values.Length < 3 || !long.TryParse(values[0], out handle) || !int.TryParse(values[1], out pid)) return;
        IntPtr window = new IntPtr(handle);
        if (!Owned(window)) return;
        if (child != window)
        {
            if (Owned(child)) Detach();
            try { Attach(window); }
            catch (Win32Exception e)
            {
                failed = true;
                monitor.Stop();
                connect.Enabled = true;
                Report("嵌入失败：" + e.Message + "。请确认助手与 CE 权限相同。");
                return;
            }
        }
        connect.Enabled = false;
        if (closeRequested && !closeSent) SendClose();
        if (pendingId != null && selectedPid != pid) FinishRequest("目标游戏已改变，请重新选择倍率。");
        selectedPid = pid;
        long requestHandle;
        speedInput = values.Length >= 5 && long.TryParse(values[3], out requestHandle)
            ? new IntPtr(requestHandle) : IntPtr.Zero;
        if (pid <= 0)
        {
            SetReading("未选择游戏", null);
            message.Text = "点击 CE 左上角的电脑图标，选择正在运行的游戏。";
            return;
        }
        string name;
        try { using (var game = Process.GetProcessById(pid)) name = game.ProcessName; }
        catch (ArgumentException) { Report("游戏已退出"); return; }
        catch (InvalidOperationException) { Report("游戏已退出"); return; }
        catch (Win32Exception) { name = "PID " + pid; }
        double rate;
        bool known = double.TryParse(values[2], NumberStyles.Float, CultureInfo.InvariantCulture, out rate);
        CurrentRate = known && rate >= 0 && rate <= 16.001 ? (decimal?)Math.Round(rate, 3) : null;
        string speed = known ? rate.ToString("0.###") + "×" : "未知";
        SetReading(name, speed);
        if (pendingId != null)
        {
            if (values.Length >= 5 && values[4].StartsWith(pendingId + ":", StringComparison.Ordinal))
            {
                bool applied = values[4] == pendingId + ":ok" && Math.Abs(rate - (double)pendingSpeed) < 0.0001;
                string success = pendingStop ? "变速已停止，已恢复 1×。" : "已切换到 " + speed + "。";
                FinishRequest(applied ? success : "CE 未确认目标倍率，当前读数为 " + speed + "。");
            }
            else if (responseTime.Elapsed.TotalSeconds > 4) FinishRequest("CE 尚未确认切换，请查看底部倍率。");
        }
        message.Text = "倍率按钮可直接切换，数值修改使用下方 CE 面板。";
    }

    private void Attach(IntPtr window)
    {
        originalStyle = GetStyle(window, Style);
        GetWindowRect(window, out originalBounds);
        if (SetStyle(window, Style, (originalStyle & ~(Popup | Frame)) | Child) == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        originalParent = SetParent(window, surface.Handle);
        if (GetParent(window) != surface.Handle)
        {
            int err = Marshal.GetLastWin32Error();
            SetStyle(window, Style, originalStyle);
            throw new Win32Exception(err);
        }
        child = window;
        Fit();
    }

    protected override void WndProc(ref Message m)
    {
        // Let the companion reveal its main form only after it belongs to the host.
        if (m.Msg == 0x8003)
        {
            m.Result = child != IntPtr.Zero && child == m.WParam && GetParent(child) == surface.Handle
                ? new IntPtr(1) : IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    internal bool AwaitClose()
    {
        if (engine == null || engine.HasExited) return false;
        closeRequested = true;
        if (Owned(child) && !closeSent) SendClose();
        if (failed && !Owned(child)) engine.CloseMainWindow();
        monitor.Start();
        return true;
    }

    private void SendClose()
    {
        closeReply.Reset();
        closeSent = SendMessageCallback(child, 0x0010, UIntPtr.Zero, IntPtr.Zero, closeCallback, UIntPtr.Zero);
        if (!closeSent) { closeRequested = false; message.Text = "CE 未接收关闭请求，请重试。"; }
    }

    private void Fit()
    {
        if (child != IntPtr.Zero)
            SetWindowPos(child, IntPtr.Zero, 0, 0, surface.ClientSize.Width, surface.ClientSize.Height, 0x4034);
    }

    private void Detach()
    {
        SetParent(child, originalParent);
        SetStyle(child, Style, originalStyle);
        SetWindowPos(child, IntPtr.Zero, originalBounds.Left, originalBounds.Top,
            originalBounds.Right - originalBounds.Left, originalBounds.Bottom - originalBounds.Top, 0x4034);
        child = IntPtr.Zero;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            monitor.Dispose();
            if (engine != null)
            {
                if (!engine.HasExited && Owned(child))
                {
                    IntPtr window = child;
                    Detach();
                    NativeInput.PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
                }
                else if (!engine.HasExited)
                {
                    try
                    {
                        engine.WaitForInputIdle(1500);
                        engine.Refresh();
                        if (!engine.HasExited) engine.CloseMainWindow();
                    }
                    catch (InvalidOperationException) { } // CE exited during startup.
                }
                engine.Dispose();
                engine = null;
            }
        }
        base.Dispose(disposing);
    }
}

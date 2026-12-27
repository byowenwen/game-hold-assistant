using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;

// Only a user-initiated connection may install the bundled companion.
internal static class CeScript
{
    internal const string InstallArgument = "--install-ce-companion";
    internal const string FileName = "GameHoldStatus.lua";

    internal static string Destination(string exe)
    {
        return Path.Combine(Path.GetDirectoryName(exe), "autorun", FileName);
    }

    // The elevated entry point accepts only a CE executable, never script content
    // or an arbitrary destination. Validate the installation again in that process.
    internal static void Install(string exe)
    {
        Version version;
        string issue;
        if (CeWorkspace.InspectEngine(exe, out version, out issue)) return;
        if (version == null || !string.Equals(exe, Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择有效的 64 位 CE 程序。");

        string target = Destination(exe);
        string folder = Path.GetDirectoryName(target);
        for (var dir = new DirectoryInfo(folder); dir != null; dir = dir.Parent)
            if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("安装路径包含目录链接，请选择实际安装目录。");

        using (Stream resource = typeof(CeScript).Assembly.GetManifestResourceStream(FileName))
        {
            if (resource == null || resource.Length == 0)
                throw new InvalidDataException("缺少内置脚本，请重新下载完整版助手。");
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, "GameHold-" + Guid.NewGuid().ToString("N") + ".tmp");
            // Publish the complete file without overwriting an existing script.
            var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (output) resource.CopyTo(output);
                File.Move(temp, target);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal static int InstallOnly(string exe)
    {
        try { Install(exe); return 0; }
        catch (Exception) { return 1; }
    }

    internal static bool Prepare(string exe, out string error)
    {
        error = null;
        try
        {
            try { Install(exe); }
            catch (UnauthorizedAccessException)
            {
                // Only the one-time copy needs permission, not the main window.
                var start = new ProcessStartInfo(Application.ExecutablePath,
                    InstallArgument + " \"" + exe + "\"") { UseShellExecute = true, Verb = "runas" };
                using (var copy = Process.Start(start))
                {
                    if (copy == null) throw new IOException();
                    copy.WaitForExit();
                    if (copy.ExitCode != 0) throw new IOException();
                }
            }
            Version version;
            return CeWorkspace.InspectEngine(exe, out version, out error);
        }
        catch (InvalidDataException ex) { error = ex.Message; }
        catch (Win32Exception ex)
        {
            error = ex.NativeErrorCode == 1223 ? "已取消授权，点击「连接 CE」可重试。" : "未能配置脚本：" + ex.Message;
        }
        catch (IOException) { error = "写入脚本失败，请检查 autorun 目录和磁盘空间，或在连接教程中手动下载。"; }
        catch (UnauthorizedAccessException) { error = "没有写入权限，请检查 CE 安装目录权限。"; }
        return false;
    }
}

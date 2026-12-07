using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;

namespace NovaZip
{
    /// <summary>
    /// 安装态登记：install.json + HKCU 卸载项 + 快捷方式。
    /// 应用内更新只替换 exe，因此每次启动都要把「本机登记的版本」对齐到当前 exe 的版本，
    /// 否则 Windows「应用和功能」里会一直显示旧版本。
    /// </summary>
    internal static class InstallMetadata
    {
        public const string ProductName = "NovaZip";
        public const string Publisher = "xiao-danbao";
        public const string ProjectUrl = "https://github.com/xiao-danbao/NovaZip";

        private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NovaZip";

        public static string InstallDir =>
            AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        public static string ExecutablePath => Path.Combine(InstallDir, "NovaZip.exe");
        public static string ManifestPath => Path.Combine(InstallDir, "install.json");
        public static string ChangelogPath => Path.Combine(InstallDir, "更新日志.txt");
        public static string PendingChangelogPath => Path.Combine(InstallDir, "pending-changelog.txt");

        /// <summary>是否以安装器方式安装（有登记信息）。便携版直接放一个 exe 时不登记。</summary>
        public static bool IsRegistered
        {
            get
            {
                try
                {
                    using var key = Registry.CurrentUser.OpenSubKey(UninstallKeyPath);
                    if (key != null) return true;
                }
                catch
                {
                    // 注册表不可读时退回到清单文件判断
                }

                return File.Exists(ManifestPath);
            }
        }

        /// <summary>启动时在后台线程对齐登记版本，不阻塞首帧。</summary>
        public static void SyncInBackground() =>
            ThreadPool.QueueUserWorkItem(_ => SyncNow());

        /// <summary>
        /// 把 install.json、卸载项、快捷方式、更新日志统一改成当前 exe 的版本。
        /// 更新替换 exe 后第一次启动就会走到这里，因此「本地版本」永远跟程序一致。
        /// </summary>
        public static void SyncNow()
        {
            try
            {
                if (!IsRegistered) return;

                ApplyPendingChangelog();

                var version = UpdateService.CurrentVersionText;
                WriteManifest(version);
                WriteRegistry(version);
                RefreshShortcuts();
            }
            catch
            {
                // 登记失败不影响正常使用，下次启动再试
            }
        }

        /// <summary>更新下载完成后写入新版更新日志，等新版本启动时替换旧文件。</summary>
        public static void StageChangelog(string notes)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(notes)) return;
                if (!IsRegistered) return;
                File.WriteAllText(PendingChangelogPath, notes, new UTF8Encoding(false));
            }
            catch
            {
                // 写不进去就保持旧日志，不影响更新
            }
        }

        private static void ApplyPendingChangelog()
        {
            try
            {
                if (!File.Exists(PendingChangelogPath)) return;
                File.Copy(PendingChangelogPath, ChangelogPath, true);
                File.Delete(PendingChangelogPath);
            }
            catch
            {
                // 文件被占用时下个版本启动再试
            }
        }

        public static void WriteManifest(string version)
        {
            var payload = new
            {
                name = ProductName,
                version,
                installDir = InstallDir,
                executable = ExecutablePath,
                updatedUtc = DateTime.UtcNow.ToString("O")
            };

            File.WriteAllText(ManifestPath, JsonSerializer.Serialize(payload,
                new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        }

        public static void WriteRegistry(string version)
        {
            using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath, true);
            if (key == null) return;

            key.SetValue("DisplayName", ProductName, RegistryValueKind.String);
            key.SetValue("DisplayVersion", version, RegistryValueKind.String);
            key.SetValue("Publisher", Publisher, RegistryValueKind.String);
            key.SetValue("DisplayIcon", ExecutablePath + ",0", RegistryValueKind.String);
            key.SetValue("InstallLocation", InstallDir + Path.DirectorySeparatorChar, RegistryValueKind.String);
            key.SetValue("UninstallString", $"\"{ExecutablePath}\" --uninstall", RegistryValueKind.String);
            key.SetValue("QuietUninstallString", $"\"{ExecutablePath}\" --uninstall --silent", RegistryValueKind.String);
            key.SetValue("URLInfoAbout", ProjectUrl, RegistryValueKind.String);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);

            // 安装日期只在第一次登记时写入，后续同步不覆盖
            if (string.IsNullOrEmpty(key.GetValue("InstallDate") as string))
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);

            var sizeKb = DirectorySizeKb(InstallDir);
            if (sizeKb > 0) key.SetValue("EstimatedSize", sizeKb, RegistryValueKind.DWord);
        }

        private static int DirectorySizeKb(string dir)
        {
            try
            {
                long total = 0;
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(file).Length; } catch { }
                }

                return (int)Math.Min(int.MaxValue, total / 1024);
            }
            catch
            {
                return 0;
            }
        }

        public static string DesktopShortcut =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "NovaZip.lnk");

        public static string StartMenuShortcut => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), "NovaZip.lnk");

        /// <summary>快捷方式已存在时才刷新，未勾选创建快捷方式的用户不会被强行加回来。</summary>
        public static void RefreshShortcuts()
        {
            foreach (var lnk in new[] { DesktopShortcut, StartMenuShortcut })
            {
                try
                {
                    if (File.Exists(lnk)) CreateShortcut(lnk, ExecutablePath);
                }
                catch
                {
                    // 单个快捷方式失败不影响另一个
                }
            }
        }

        public static void CreateShortcut(string lnkPath, string target)
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return;

            object? shell = null;
            object? shortcut = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                if (shell == null) return;

                shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
                    new object[] { lnkPath });
                if (shortcut == null) return;

                var type = shortcut.GetType();
                type.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { target });
                type.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut,
                    new object[] { Path.GetDirectoryName(target) ?? InstallDir });
                type.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut,
                    new object[] { target + ",0" });
                type.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut,
                    new object[] { "NovaZip 现代解压" });
                type.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
            }
            finally
            {
                if (shortcut != null) Marshal.FinalReleaseComObject(shortcut);
                if (shell != null) Marshal.FinalReleaseComObject(shell);
            }
        }

        /// <summary>卸载：删快捷方式与注册表，再让脚本在进程退出后删除整个安装目录。</summary>
        public static bool Uninstall(bool silent)
        {
            if (!IsRegistered)
                return false;

            try
            {
                foreach (var lnk in new[] { DesktopShortcut, StartMenuShortcut })
                {
                    try { if (File.Exists(lnk)) File.Delete(lnk); } catch { }
                }

                try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKeyPath, false); } catch { }

                var script = Path.Combine(Path.GetTempPath(), "novazip-uninstall-" + Guid.NewGuid().ToString("N") + ".cmd");
                File.WriteAllText(script, """
@echo off
setlocal
set "TARGET=%~1"
set "OLDPID=%~2"
:wait
tasklist /FI "PID eq %OLDPID%" 2>nul | find "%OLDPID%" >nul
if not errorlevel 1 (
  timeout /t 1 /nobreak >nul
  goto wait
)
timeout /t 1 /nobreak >nul
rd /s /q "%TARGET%" >nul 2>nul
(goto) 2>nul & del "%~f0"
""", new UTF8Encoding(false));

                var arguments = $"/c \"\"{script}\" \"{InstallDir}\" {Environment.ProcessId}\"";
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetTempPath()
                });

                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}

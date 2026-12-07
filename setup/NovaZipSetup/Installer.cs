using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace NovaZipSetup
{
    public sealed class InstallOptions
    {
        public string Dir = "";
        public bool DesktopShortcut = true;
        public bool StartMenuShortcut = true;
        public bool Silent;
        public bool Launch;
    }

    /// <summary>
    /// 安装器核心：解出内嵌的 payload、复制到目标目录、写 install.json / 卸载项 / 快捷方式。
    /// 与主程序 InstallMetadata 保持同一套登记格式，主程序更新后会按自己的版本刷新这里写下的信息。
    /// </summary>
    internal static class Installer
    {
        public const string ProductName = "NovaZip";
        public const string Publisher = "xiao-danbao";
        public const string ProjectUrl = "https://github.com/xiao-danbao/NovaZip";

        private const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\NovaZip";
        private const string PayloadResource = "NovaZipSetup.payload.zip";

        public static string SetupVersion =>
            Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

        /// <summary>默认安装位置：已有安装则沿用，否则优先 D:\Program Files\NovaZip。</summary>
        public static string DefaultDirectory()
        {
            var existing = ExistingInstallDirectory();
            if (!string.IsNullOrEmpty(existing)) return existing;

            if (Directory.Exists(@"D:\"))
                return @"D:\Program Files\NovaZip";

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NovaZip");
        }

        public static string ExistingInstallDirectory()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(UninstallKeyPath);
                var location = key?.GetValue("InstallLocation") as string;
                if (!string.IsNullOrWhiteSpace(location) && Directory.Exists(location))
                    return location.TrimEnd(Path.DirectorySeparatorChar);
            }
            catch
            {
                // 注册表不可读时按默认路径
            }

            return "";
        }

        public static string InstalledVersion(string dir)
        {
            try
            {
                var exe = Path.Combine(dir, "NovaZip.exe");
                if (File.Exists(exe))
                    return NormalizeVersion(FileVersionInfo.GetVersionInfo(exe).FileVersion);
            }
            catch
            {
                // 读不到版本就当空目录处理
            }

            return "";
        }

        /// <summary>1.5.0.0 → 1.5.0，和程序内显示的三段版本保持一致。</summary>
        public static string NormalizeVersion(string? fileVersion)
        {
            if (string.IsNullOrWhiteSpace(fileVersion)) return "";
            return Version.TryParse(fileVersion, out var version) ? version.ToString(3) : fileVersion;
        }

        public static string? ValidateDirectory(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return "请填写安装位置";
            if (!Path.IsPathFullyQualified(dir)) return "请使用完整路径，例如 D:\\Program Files\\NovaZip";

            var trimmed = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length <= 2) return "不能直接安装到磁盘根目录";

            var root = Path.GetPathRoot(trimmed) ?? "";
            if (string.IsNullOrEmpty(root)) return "安装位置无效";

            try
            {
                var info = new DriveInfo(root);
                if (!info.IsReady) return "目标磁盘不可用";
                if (info.AvailableFreeSpace < 260L * 1024 * 1024) return "目标磁盘剩余空间不足 260 MB";
            }
            catch
            {
                return "安装位置无效";
            }

            var system = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (trimmed.StartsWith(system, StringComparison.OrdinalIgnoreCase))
                return "不能安装到 Windows 系统目录";

            return null;
        }

        public static async Task InstallAsync(InstallOptions options, IProgress<string>? progress = null,
            CancellationToken token = default)
        {
            var dir = options.Dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var error = ValidateDirectory(dir);
            if (error != null) throw new InvalidOperationException(error);

            progress?.Report("正在准备安装包…");

            var temp = Path.Combine(Path.GetTempPath(), "NovaZipSetup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);

            try
            {
                await Task.Run(() =>
                {
                    using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResource)
                                        ?? throw new InvalidOperationException("安装包数据缺失，请重新下载安装器");

                    using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
                    archive.ExtractToDirectory(temp, true);

                    progress?.Report("正在写入程序文件…");
                    CopyDirectory(temp, dir, progress, token);

                    progress?.Report("正在创建快捷方式…");
                    var exe = Path.Combine(dir, "NovaZip.exe");
                    if (options.DesktopShortcut) CreateShortcut(DesktopShortcut, exe);
                    if (options.StartMenuShortcut) CreateShortcut(StartMenuShortcut, exe);

                    progress?.Report("正在登记安装信息…");
                    var version = NormalizeVersion(FileVersionInfo.GetVersionInfo(exe).FileVersion);
                    if (version.Length == 0) version = SetupVersion;
                    WriteManifest(dir, version);
                    WriteRegistry(dir, version, options.Silent);
                }, token);

                progress?.Report("安装完成");
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }

            if (options.Launch)
            {
                var exe = Path.Combine(dir, "NovaZip.exe");
                if (File.Exists(exe))
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = dir });
            }
        }

        private static void CopyDirectory(string source, string target, IProgress<string>? progress,
            CancellationToken token)
        {
            Directory.CreateDirectory(target);

            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(source, file);
                var destination = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

                if (File.Exists(destination))
                {
                    try { File.SetAttributes(destination, FileAttributes.Normal); } catch { }
                }

                File.Copy(file, destination, true);
            }
        }

        public static string DesktopShortcut =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "NovaZip.lnk");

        public static string StartMenuShortcut =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "NovaZip.lnk");

        private static void CreateShortcut(string lnkPath, string target)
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
                    new object[] { Path.GetDirectoryName(target) ?? "" });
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

        private static void WriteManifest(string dir, string version)
        {
            var payload = new
            {
                name = ProductName,
                version,
                installDir = dir,
                executable = Path.Combine(dir, "NovaZip.exe"),
                updatedUtc = DateTime.UtcNow.ToString("O")
            };

            File.WriteAllText(Path.Combine(dir, "install.json"), JsonSerializer.Serialize(payload,
                new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        }

        private static void WriteRegistry(string dir, string version, bool silent)
        {
            var exe = Path.Combine(dir, "NovaZip.exe");
            using var key = Registry.CurrentUser.CreateSubKey(UninstallKeyPath, true);
            if (key == null) return;

            key.SetValue("DisplayName", ProductName, RegistryValueKind.String);
            key.SetValue("DisplayVersion", version, RegistryValueKind.String);
            key.SetValue("Publisher", Publisher, RegistryValueKind.String);
            key.SetValue("DisplayIcon", exe + ",0", RegistryValueKind.String);
            key.SetValue("InstallLocation", dir + Path.DirectorySeparatorChar, RegistryValueKind.String);
            key.SetValue("UninstallString", $"\"{exe}\" --uninstall", RegistryValueKind.String);
            key.SetValue("QuietUninstallString", $"\"{exe}\" --uninstall --silent", RegistryValueKind.String);
            key.SetValue("URLInfoAbout", ProjectUrl, RegistryValueKind.String);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"), RegistryValueKind.String);

            long total = 0;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(file).Length; } catch { }
                }
            }
            catch
            {
                // 统计失败时不写 EstimatedSize
            }

            if (total > 0)
                key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, total / 1024), RegistryValueKind.DWord);
        }
    }
}

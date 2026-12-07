using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Forms = System.Windows.Forms;

namespace NovaZipSetup
{
    public partial class MainWindow : Window
    {
        private readonly InstallOptions _options;
        private bool _installing;
        private bool _finished;
        private string _installedDir = "";

        public MainWindow(InstallOptions options)
        {
            InitializeComponent();

            _options = options;
            VersionText.Text = $"版本 {Installer.SetupVersion} · 支持自选安装位置";
            PathBox.Text = string.IsNullOrWhiteSpace(options.Dir) ? Installer.DefaultDirectory() : options.Dir;
            PathBox.TextChanged += (_, _) => UpdateNotice();
            UpdateNotice();
        }

        private void UpdateNotice()
        {
            var dir = PathBox.Text.Trim();
            var existing = Installer.InstalledVersion(dir);

            NoticeText.Text = existing.Length > 0
                ? $"该目录已安装 NovaZip {existing}，安装会原地覆盖为 {Installer.SetupVersion}，个人设置与压缩包不会被改动。"
                : $"将安装 NovaZip {Installer.SetupVersion}（约 150 MB）。安装完成后可在应用内直接切换版本更新，无需重新下载安装器。";
        }

        private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || _installing) return;

            try { DragMove(); } catch { }
        }

        private void Browse_Click(object sender, RoutedEventArgs e)
        {
            using var dialog = new Forms.FolderBrowserDialog
            {
                Description = "选择 NovaZip 的安装位置",
                UseDescriptionForTitle = true,
                SelectedPath = Directory.Exists(PathBox.Text) ? PathBox.Text : Installer.DefaultDirectory(),
                ShowNewFolderButton = true
            };

            if (dialog.ShowDialog() == Forms.DialogResult.OK)
                PathBox.Text = Path.Combine(dialog.SelectedPath, "NovaZip");
        }

        private async void Install_Click(object sender, RoutedEventArgs e)
        {
            if (_finished)
            {
                Finish();
                return;
            }

            if (_installing) return;

            var dir = PathBox.Text.Trim().Trim('"');
            var error = Installer.ValidateDirectory(dir);
            if (error != null)
            {
                MessageBox.Show(this, error, "安装位置无效", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 目录非空但没有 NovaZip：确认不是误选了别的软件目录
            if (Directory.Exists(dir) && Installer.InstalledVersion(dir).Length == 0 &&
                Directory.EnumerateFileSystemEntries(dir).Any())
            {
                if (MessageBox.Show(this,
                        $"目录不是空的：\n{dir}\n\n继续会把 NovaZip 的文件写进去，是否继续？",
                        "确认安装位置", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;
            }

            // 程序正在运行时会锁住 exe，先请用户关闭
            var running = Process.GetProcessesByName("NovaZip")
                .Where(p => p.Id != Environment.ProcessId).ToArray();
            if (running.Length > 0)
            {
                if (MessageBox.Show(this, "NovaZip 正在运行，安装前需要先关闭它。是否现在关闭并继续？",
                        "NovaZip 正在运行", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;

                foreach (var process in running)
                {
                    try { process.CloseMainWindow(); } catch { }
                }

                await Task.Delay(800);
                foreach (var process in running)
                {
                    try { if (!process.HasExited) process.Kill(); } catch { }
                }
            }

            _installing = true;
            InstallButton.IsEnabled = false;
            CancelButton.IsEnabled = false;
            PathBox.IsEnabled = false;
            DesktopShortcutBox.IsEnabled = false;
            StartMenuShortcutBox.IsEnabled = false;
            ProgressPanel.Visibility = Visibility.Visible;
            InstallProgress.Value = 0;

            var options = new InstallOptions
            {
                Dir = dir,
                DesktopShortcut = DesktopShortcutBox.IsChecked == true,
                StartMenuShortcut = StartMenuShortcutBox.IsChecked == true
            };

            var progress = new Progress<string>(message =>
            {
                StatusText.Text = message;
                InstallProgress.Value = message switch
                {
                    var m when m.Contains("准备") => 8,
                    var m when m.Contains("写入") => 45,
                    var m when m.Contains("快捷方式") => 82,
                    var m when m.Contains("登记") => 92,
                    var m when m.Contains("完成") => 100,
                    _ => InstallProgress.Value
                };
            });

            try
            {
                await Installer.InstallAsync(options, progress);
                _installedDir = dir;
                _finished = true;

                InstallPanel.Visibility = Visibility.Collapsed;
                DonePanel.Visibility = Visibility.Visible;
                DoneText.Text = $"已安装到 {dir}\n卸载可直接在 Windows「应用和功能」里操作。";
                InstallButton.Content = "完成";
                InstallButton.IsEnabled = true;
                CancelButton.Visibility = Visibility.Collapsed;
                OpenFolderButton.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                _installing = false;
                InstallButton.IsEnabled = true;
                CancelButton.IsEnabled = true;
                PathBox.IsEnabled = true;
                DesktopShortcutBox.IsEnabled = true;
                StartMenuShortcutBox.IsEnabled = true;
                ProgressPanel.Visibility = Visibility.Collapsed;
                MessageBox.Show(this, "安装失败：" + ex.Message, "NovaZip 安装程序",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Finish()
        {
            if (_installedDir.Length > 0 && LaunchBox.IsChecked == true)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(Path.Combine(_installedDir, "NovaZip.exe"))
                    {
                        UseShellExecute = true,
                        WorkingDirectory = _installedDir
                    });
                }
                catch
                {
                    // 启动失败不影响安装结果
                }
            }

            Close();
        }

        private void OpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (_installedDir.Length == 0 || !Directory.Exists(_installedDir)) return;
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_installedDir}\"") { UseShellExecute = true });
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            if (_installing) return;
            Close();
        }
    }
}

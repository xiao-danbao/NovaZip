using System.Windows;

namespace NovaZipSetup
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var options = ParseArguments(e.Args);
            if (options.Silent)
            {
                // 静默模式不能阻塞 UI 线程等待 InstallAsync，否则续体会回不到调度器而死锁
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                _ = RunSilentAsync(options);
                return;
            }

            var window = new MainWindow(options);
            MainWindow = window;
            window.Show();
        }

        private static InstallOptions ParseArguments(string[] args)
        {
            var options = new InstallOptions { Dir = Installer.DefaultDirectory() };

            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg.Equals("/S", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("-s", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("/silent", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("--silent", StringComparison.OrdinalIgnoreCase))
                {
                    options.Silent = true;
                    continue;
                }

                if (arg.Equals("--launch", StringComparison.OrdinalIgnoreCase))
                {
                    options.Launch = true;
                    continue;
                }

                var value = "";
                if (arg.StartsWith("/DIR=", StringComparison.OrdinalIgnoreCase)) value = arg[5..];
                else if (arg.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase)) value = arg[6..];
                else if (arg.StartsWith("/D=", StringComparison.OrdinalIgnoreCase)) value = arg[3..];
                else if ((arg.Equals("/DIR", StringComparison.OrdinalIgnoreCase) ||
                          arg.Equals("--dir", StringComparison.OrdinalIgnoreCase)) && i + 1 < args.Length)
                {
                    value = args[++i];
                }

                if (value.Length > 0)
                    options.Dir = value.Trim('"');
            }

            return options;
        }

        private static async Task RunSilentAsync(InstallOptions options)
        {
            var code = 1;
            try
            {
                options.Launch = false;
                await Installer.InstallAsync(options);
                code = 0;
            }
            catch
            {
                // 静默安装失败用退出码表达，不弹窗
            }

            Current.Shutdown(code);
        }
    }
}

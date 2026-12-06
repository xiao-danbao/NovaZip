using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace NovaZip
{
    /// <summary>
    /// 把最小化 / 最大化 / 还原交给 Windows 自己处理。
    ///
    /// 直接赋值 WindowState 时，WPF 底层调用 ShowWindow(SW_MINIMIZE / SW_MAXIMIZE)，
    /// 走的是「瞬时改状态」的路径，DWM 不会播放窗口过渡动画；
    /// 而发送 WM_SYSCOMMAND(SC_*) 会进入 DefWindowProc 的系统命令分支，
    /// 由系统按当前动画设置（MinAnimate）播放原生最小化 / 最大化 / 还原动画。
    ///
    /// 两条路径最终都经过同一套 WindowChrome + WM_GETMINMAXINFO 几何计算，
    /// 实测最大化窗口矩形完全一致，因此不会改变界面布局或内容裁切。
    /// </summary>
    internal static class NativeWindowCommands
    {
        private const int WM_SYSCOMMAND = 0x0112;
        private const int SC_MINIMIZE = 0xF020;
        private const int SC_MAXIMIZE = 0xF030;
        private const int SC_RESTORE = 0xF120;

        public static void Minimize(Window window) => SendSystemCommand(window, SC_MINIMIZE);

        public static void Maximize(Window window) => SendSystemCommand(window, SC_MAXIMIZE);

        public static void Restore(Window window) => SendSystemCommand(window, SC_RESTORE);

        private static void SendSystemCommand(Window window, int command)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            SendMessage(hwnd, WM_SYSCOMMAND, (IntPtr)command, IntPtr.Zero);
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    }
}

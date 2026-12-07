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

        private const int GWL_STYLE = -16;
        private const int WS_CAPTION = 0x00C00000; // WS_BORDER | WS_DLGFRAME
        private const int WS_SYSMENU = 0x00080000;
        private const int SWP_NOSIZE = 0x0001;
        private const int SWP_NOMOVE = 0x0002;
        private const int SWP_NOZORDER = 0x0004;
        private const int SWP_NOACTIVATE = 0x0010;
        private const int SWP_FRAMECHANGED = 0x0020;

        /// <summary>
        /// 让窗口具备系统窗口动画的资格。
        ///
        /// WPF 用 WindowStyle="None" 时会一并摘掉 WS_CAPTION，窗口变成"无标题的厚边框窗口"；
        /// 这种窗口 DWM 不给最小化 / 最大化过渡（实测最小化是一帧跳变，补上 WS_CAPTION 后变成 ~300ms 渐变）。
        /// 但补 WS_CAPTION 的同时系统会在扩展玻璃区画出自己的最小化 / 最大化 / 关闭按钮（和自绘按钮叠成重影），
        /// 所以同时摘掉 WS_SYSMENU：DWM 便不再画系统按钮，而 SC_CLOSE / Alt+F4 仍可正常关闭（已实测）。
        ///
        /// 客户区仍由 WindowChrome 的 WM_NCCALCSIZE 占满整窗，布局与外观不受影响。
        /// </summary>
        public static void EnsureSystemAnimationEligibility(Window window)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            int style = GetWindowLong(hwnd, GWL_STYLE);
            int target = (style | WS_CAPTION) & ~WS_SYSMENU;
            if (target == style)
            {
                return;
            }

            SetWindowLong(hwnd, GWL_STYLE, target);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        }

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

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, int flags);
    }
}

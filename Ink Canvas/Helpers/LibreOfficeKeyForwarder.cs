using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 把翻页按键（方向键 / PageUp / PageDown）转发给正在放映的 LibreOffice Impress 窗口。
    /// 背景：Ink Canvas 的画笔层会抢键盘焦点，翻页笔发出的方向键到不了 LibreOffice。
    /// 本类不依赖 WPF，只用 Win32 API（user32.dll），Windows 7 可用。
    ///
    /// 实测结论（详见 Agent.md [28]）：
    ///   1. 用 PostMessage 直接给放映窗口发 WM_KEYDOWN（不切焦点）即可翻一页。
    ///   2. 不能同时发 WM_KEYUP —— LibreOffice 会把 down+up 各翻一页，共翻两页。
    ///   3. 绝不能切焦点（SetForegroundWindow/keybd_event）—— 那会让 Ink Canvas 窗口
    ///      从全屏缩成小窗并位移，还会导致放映窗口消失。这条路线已废弃。
    /// </summary>
    public static class LibreOfficeKeyForwarder
    {
        // 虚拟键码（Win32 VK_*）
        public const int VK_PRIOR = 0x21; // PageUp
        public const int VK_NEXT = 0x22;  // PageDown
        public const int VK_LEFT = 0x25;
        public const int VK_UP = 0x26;
        public const int VK_RIGHT = 0x27;
        public const int VK_DOWN = 0x28;

        private const uint WM_KEYDOWN = 0x0100;
        private const int SM_CXSCREEN = 0;
        private const int SM_CYSCREEN = 1;

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder text, int maxCount);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint MapVirtualKey(uint code, uint mapType);

        /// <summary>是不是我们负责转发的翻页键。</summary>
        public static bool IsNavigationKey(int vk)
        {
            return vk == VK_PRIOR || vk == VK_NEXT || vk == VK_LEFT
                   || vk == VK_UP || vk == VK_RIGHT || vk == VK_DOWN;
        }

        /// <summary>
        /// 找到正在全屏放映的 LibreOffice 窗口。
        /// 规则：属于 soffice 进程、窗口类名是 SALTMPSUBFRAME（或 SALFRAME）、可见；
        /// 优先选面积覆盖整个屏幕的那个。找不到返回 IntPtr.Zero。
        /// </summary>
        public static IntPtr FindSlideShowWindow()
        {
            int screenW = GetSystemMetrics(SM_CXSCREEN);
            int screenH = GetSystemMetrics(SM_CYSCREEN);
            IntPtr best = IntPtr.Zero;

            EnumWindows(delegate (IntPtr hWnd, IntPtr lParam)
            {
                try
                {
                    if (!IsWindowVisible(hWnd)) return true;

                    var cls = new StringBuilder(256);
                    GetClassName(hWnd, cls, cls.Capacity);
                    if (cls.ToString() != "SALTMPSUBFRAME" && cls.ToString() != "SALFRAME") return true;

                    uint pid;
                    GetWindowThreadProcessId(hWnd, out pid);
                    string name;
                    using (var p = Process.GetProcessById((int)pid))
                    {
                        name = p.ProcessName.ToLowerInvariant();
                    }
                    if (name != "soffice.bin" && name != "soffice") return true;

                    RECT r;
                    if (!GetWindowRect(hWnd, out r)) return true;
                    bool fullScreen = (r.Right - r.Left) >= screenW && (r.Bottom - r.Top) >= screenH;
                    if (fullScreen)
                    {
                        best = hWnd;
                        return false; // 找到全屏的就停
                    }
                }
                catch
                {
                    // 进程可能刚好退出，忽略这个窗口
                }
                return true;
            }, IntPtr.Zero);

            return best;
        }

        /// <summary>
        /// 把一个翻页键转发给 LibreOffice 放映窗口。
        /// 返回 true 表示找到了放映窗口并已发送；false 表示没有放映中的 LibreOffice（调用方应放行按键）。
        /// </summary>
        public static bool TrySendKey(int vk)
        {
            if (!IsNavigationKey(vk)) return false;

            IntPtr hWnd = FindSlideShowWindow();
            if (hWnd == IntPtr.Zero) return false;

            uint scan = MapVirtualKey((uint)vk, 0); // MAPVK_VK_TO_VSC
            uint extended = 1u << 24;               // 方向键/PageUp/Down 属扩展键，bit24 置 1
            uint lParamDown = 1u | (scan << 16) | extended;

            // 只发 WM_KEYDOWN（实测：单独 WM_KEYDOWN 翻一页；WM_KEYUP 会再翻一页）
            PostMessage(hWnd, WM_KEYDOWN, (IntPtr)vk, (IntPtr)lParamDown);
            return true;
        }
    }
}

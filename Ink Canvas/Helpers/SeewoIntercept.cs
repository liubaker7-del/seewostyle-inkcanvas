using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Ink_Canvas.Helpers
{
    /// <summary>希沃白板风格的画笔色板（12 色，与色板面板 4×3 排列一致）</summary>
    public static class SeewoPalette
    {
        public static readonly string[] Colors = new[]
        {
            "#FFFF1A00", "#FF0B0B0B", "#FFF58A00", "#FFFFC800",
            "#FF3318A6", "#FF1E6BD6", "#FF2B7A0B", "#FF3CCB3C",
            "#FFFF2BD6", "#FF5E9FB5", "#FF8B7370", "#FFFFFFFF"
        };

        /// <summary>粗细预设：细 / 中 / 粗 → InkWidthSlider.Value</summary>
        public static readonly double[] Widths = new[] { 2.0, 5.0, 10.0 };
        public static readonly string[] WidthNames = new[] { "细", "中", "粗" };

        /// <summary>若该希沃色板下标对应原版六色之一（0=黑 1=红 2=绿 3=蓝 4=黄 5=白），返回原版 inkColor 枚举；否则 -1。</summary>
        public static int MapToLegacyInkColor(int idx)
        {
            switch (idx)
            {
                case 1: return 0; // #FF0B0B0B 黑
                case 0: return 1; // #FFFF1A00 红
                case 7: return 2; // #FF3CCB3C 绿
                case 5: return 3; // #FF1E6BD6 蓝
                case 3: return 4; // #FFFFC800 黄
                case 11: return 5; // #FFFFFFFF 白
                default: return -1;
            }
        }

        public static int WidthIndex(double value)
        {
            int best = 0; double bestDiff = double.MaxValue;
            for (int i = 0; i < Widths.Length; i++)
            {
                double d = Math.Abs(Widths[i] - value);
                if (d < bestDiff) { bestDiff = d; best = i; }
            }
            return best;
        }
    }

    /// <summary>“希沃白板 5”拦截策略：发现即静默查杀并接管；用户点“退回希沃白板5”后仅本次放行。</summary>
    public class SeewoInterceptPolicy
    {
        /// <summary>本次启动的希沃白板5是否已被用户放行（放行后不再查杀，直到它退出）。</summary>
        public bool PassGranted { get; private set; }
        /// <summary>当前被追杀的 EasiNote 进程 id（0 = 无）</summary>
        public int PassPid { get; set; }

        public void GrantPass(int pid)
        {
            // 放行语义：放行期间对 EasiNote 一律不杀，直到进程列表为空再复位
            // （EasiNote 常经启动器拉子进程，启动 pid 对不上，按 pid 绑定会被下一个 tick 杀掉）。
            PassGranted = true;
        }

        /// <summary>进程列表为空时复位放行状态。currentPid 参数保留兼容旧签名。</summary>
        public void ResetIfExited(int currentPid)
        {
            if (PassGranted && currentPid == 0) { PassGranted = false; PassPid = 0; }
        }

        /// <summary>是否应查杀该进程。</summary>
        public bool ShouldKill(int pid)
        {
            if (PassGranted) return false; // 放行期间一律不杀
            return pid > 0;
        }

        public void OnKilled() { PassGranted = false; PassPid = 0; }

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        /// <summary>检测给定的希沃白板进程中是否存在可见且未最小化的主窗口。</summary>
        public static bool IsSeewoVisible(Process[] procs)
        {
            if (procs == null || procs.Length == 0) return false;
            try
            {
                var pids = new HashSet<uint>();
                foreach (var p in procs)
                {
                    try
                    {
                        pids.Add((uint)p.Id);
                        var hwnd = p.MainWindowHandle;
                        if (hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && !IsIconic(hwnd))
                            return true;
                    }
                    catch { }
                }
                bool found = false;
                EnumWindows((hwnd, lParam) =>
                {
                    try
                    {
                        if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
                        GetWindowThreadProcessId(hwnd, out uint winPid);
                        if (!pids.Contains(winPid)) return true;
                        if (GetWindowRect(hwnd, out RECT rc) && (rc.Right - rc.Left) > 200 && (rc.Bottom - rc.Top) > 200)
                        {
                            found = true;
                            return false;
                        }
                    }
                    catch { }
                    return true;
                }, IntPtr.Zero);
                return found;
            }
            catch { }
            return false;
        }

        public static string FindSeewoExe()
        {
            try
            {
                foreach (var baseDir in new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles })
                {
                    string root = Path.Combine(Environment.GetFolderPath(baseDir), @"Seewo\EasiNote5");
                    if (!Directory.Exists(root)) continue;
                    var exes = Directory.GetFiles(root, "EasiNote.exe", SearchOption.AllDirectories);
                    if (exes.Length > 0) return exes[0];
                }
            }
            catch { }
            return null;
        }
    }
}

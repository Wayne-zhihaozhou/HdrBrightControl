using System;
using System.Runtime.InteropServices;

namespace HdrBrightControl
{
    /// <summary>
    /// 把前台窗口的输入法强制切换为中文（微软拼音）。
    /// 1. 前台线程键盘布局不是中文（0x0804）时，向其窗口发送 WM_INPUTLANGCHANGEREQUEST 请求切换。
    /// 2. 已是中文布局时，尽力通过 IME 窗口把输入法从英文模式切回中文模式（WM_IME_CONTROL）。
    /// 第 2 步对 TSF 输入法（微软拼音）属于尽力而为，失败不影响第 1 步的结果。
    /// </summary>
    public static class ImeSwitcher
    {
        private const int LangChineseSimplified = 0x0804;
        private const uint WM_INPUTLANGCHANGEREQUEST = 0x0050;
        private const uint WM_IME_CONTROL = 0x0283;
        private const int IMC_SETCONVERSIONMODE = 0x0002;
        private const int IME_CMODE_NATIVE = 0x0001;
        private const uint KLF_ACTIVATE = 0x00000001;
        private const uint SMTO_ABORTIFHUNG = 0x0002;
        private const uint SendTimeoutMs = 300;

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern IntPtr GetKeyboardLayout(uint idThread);

        [DllImport("user32.dll")]
        private static extern int GetKeyboardLayoutList(int nBuff, [Out] IntPtr[]? lpList);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadKeyboardLayout(string pwszKLID, uint Flags);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam,
            uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);

        public readonly record struct Result(bool Ok, string Detail);

        public static Result ForceChinese()
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return new Result(false, "无前台窗口");

            uint threadId = GetWindowThreadProcessId(hwnd, out _);
            IntPtr current = GetKeyboardLayout(threadId);

            if (((long)current & 0xFFFF) != LangChineseSimplified)
            {
                IntPtr chinese = FindChineseLayout();
                if (chinese == IntPtr.Zero) return new Result(false, "未找到中文键盘布局（请先安装微软拼音）");

                if (!PostMessage(hwnd, WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, chinese))
                    return new Result(false, "发送输入法切换请求失败（目标窗口可能以管理员身份运行）");

                return new Result(true, "已切换到中文输入法");
            }

            TrySetNativeMode(hwnd);
            return new Result(true, "已是中文输入法");
        }

        private static IntPtr FindChineseLayout()
        {
            int count = GetKeyboardLayoutList(0, null);
            if (count > 0)
            {
                var layouts = new IntPtr[count];
                int written = GetKeyboardLayoutList(count, layouts);
                for (int i = 0; i < written; i++)
                    if (((long)layouts[i] & 0xFFFF) == LangChineseSimplified)
                        return layouts[i];
            }
            return LoadKeyboardLayout("00000804", KLF_ACTIVATE);
        }

        private static void TrySetNativeMode(IntPtr hwnd)
        {
            try
            {
                IntPtr imeWnd = ImmGetDefaultIMEWnd(hwnd);
                if (imeWnd == IntPtr.Zero) return;

                SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETCONVERSIONMODE, (IntPtr)IME_CMODE_NATIVE,
                    SMTO_ABORTIFHUNG, SendTimeoutMs, out _);
            }
            catch
            {
                // 尽力而为：部分程序的 IME 窗口不响应跨进程模式设置。
            }
        }
    }
}

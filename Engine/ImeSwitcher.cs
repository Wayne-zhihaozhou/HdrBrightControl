using System;
using System.Runtime.InteropServices;

namespace HdrBrightControl
{
    /// <summary>
    /// 把前台窗口的输入法强制切换为中文（微软拼音）。
    /// 1. 前台线程键盘布局不是中文（0x0804）时，向其窗口发送 WM_INPUTLANGCHANGEREQUEST 请求切换。
    /// 2. 已是中文布局时，尽力通过 IME 窗口把输入法从英文模式切回中文模式（WM_IME_CONTROL）。
    /// 第 2 步对 TSF 输入法（微软拼音）属于尽力而为，失败不影响第 1 步的结果。
    /// 每一步都通过 log 回调输出详细日志，便于排查。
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

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadKeyboardLayout(string pwszKLID, uint Flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam,
            uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetDefaultIMEWnd(IntPtr hWnd);

        public readonly record struct Result(bool Ok, string Detail);

        public static Result ForceChinese(Action<string> log)
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
            {
                log("无前台窗口 – 无法切换。");
                return new Result(false, "无前台窗口");
            }

            uint threadId = GetWindowThreadProcessId(hwnd, out uint pid);
            IntPtr current = GetKeyboardLayout(threadId);
            int lang = (int)((long)current & 0xFFFF);
            log($"前台窗口 0x{hwnd:X}，进程 {pid}，线程 {threadId}，当前键盘布局 0x{(long)current:X8}（语言 0x{lang:X4}）。");

            if (lang != LangChineseSimplified)
            {
                IntPtr chinese = FindChineseLayout(log);
                if (chinese == IntPtr.Zero)
                {
                    log("未找到中文键盘布局 – 切换失败（请先安装微软拼音）。");
                    return new Result(false, "未找到中文键盘布局（请先安装微软拼音）");
                }

                if (!PostMessage(hwnd, WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, chinese))
                {
                    int error = Marshal.GetLastWin32Error();
                    log($"WM_INPUTLANGCHANGEREQUEST 发送失败（Win32 错误 {error}）– 目标窗口可能以管理员身份运行。");
                    return new Result(false, "发送输入法切换请求失败（目标窗口可能以管理员身份运行）");
                }

                log($"已发送 WM_INPUTLANGCHANGEREQUEST → 中文布局 0x{(long)chinese:X8}（异步生效，由目标窗口处理）。");
                return new Result(true, "已切换到中文输入法");
            }

            log("当前已是中文布局 – 尝试确保输入法处于中文（非英文）模式。");
            TrySetNativeMode(hwnd, log);
            return new Result(true, "已是中文输入法");
        }

        private static IntPtr FindChineseLayout(Action<string> log)
        {
            int count = GetKeyboardLayoutList(0, null);
            if (count > 0)
            {
                var layouts = new IntPtr[count];
                int written = GetKeyboardLayoutList(count, layouts);
                for (int i = 0; i < written; i++)
                {
                    if (((long)layouts[i] & 0xFFFF) == LangChineseSimplified)
                    {
                        log($"在已安装的 {written} 个键盘布局中找到中文布局 0x{(long)layouts[i]:X8}。");
                        return layouts[i];
                    }
                }
                log($"已安装的 {written} 个键盘布局中没有中文 – 尝试加载 00000804。");
            }
            else
            {
                log("无法枚举键盘布局 – 尝试直接加载 00000804。");
            }

            IntPtr loaded = LoadKeyboardLayout("00000804", KLF_ACTIVATE);
            log(loaded != IntPtr.Zero
                ? $"LoadKeyboardLayout 成功：0x{(long)loaded:X8}。"
                : $"LoadKeyboardLayout 失败（Win32 错误 {Marshal.GetLastWin32Error()}）。");
            return loaded;
        }

        private static void TrySetNativeMode(IntPtr hwnd, Action<string> log)
        {
            try
            {
                IntPtr imeWnd = ImmGetDefaultIMEWnd(hwnd);
                if (imeWnd == IntPtr.Zero)
                {
                    log("未获取到默认 IME 窗口 – 跳过中文模式设置。");
                    return;
                }

                IntPtr ret = SendMessageTimeout(imeWnd, WM_IME_CONTROL, (IntPtr)IMC_SETCONVERSIONMODE, (IntPtr)IME_CMODE_NATIVE,
                    SMTO_ABORTIFHUNG, SendTimeoutMs, out IntPtr result);
                if (ret == IntPtr.Zero)
                    log($"IME 窗口 0x{imeWnd:X} 设置中文模式失败/超时（Win32 错误 {Marshal.GetLastWin32Error()}）。");
                else
                    log($"IME 窗口 0x{imeWnd:X} 已设置中文模式（IMC_SETCONVERSIONMODE=NATIVE，返回 0x{(long)result:X}）。");
            }
            catch (Exception ex)
            {
                log("设置中文模式异常：" + ex.Message);
            }
        }
    }
}

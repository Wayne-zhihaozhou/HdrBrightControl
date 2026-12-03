using System;
using System.Runtime.InteropServices;
using System.Text;

namespace HdrBrightControl
{
    /// <summary>
    /// 检测当前系统键盘焦点是否落在文本输入框中（任意程序）。
    /// 两层检测：
    ///   1. Win32 GetGUIThreadInfo – 前台线程存在系统光标（caret）或焦点控件是经典编辑框类名。
    ///   2. UI Automation – 现代程序（浏览器 / WPF / UWP）的焦点元素 ControlType 为 Edit。
    /// 只应在 MTA 后台线程调用（见 InputFocusMonitor），不要在 UI 线程调用，以免界面卡顿。
    /// </summary>
    public static class InputFocusDetector
    {
        private const int UIA_ControlTypePropertyId = 30003;
        private const int UIA_EditControlTypeId = 50004;

        private static readonly Guid CUIAutomationClsid = new("ff48dba4-60ef-4201-aa87-54103eef594e");

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hwndActive;
            public IntPtr hwndFocus;
            public IntPtr hwndCapture;
            public IntPtr hwndMenuOwner;
            public IntPtr hwndMoveSize;
            public IntPtr hwndCaret;
            public RECT rcCaret;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO lpgui);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        // 只声明 vtable 前缀即可调用所需方法（COM 接口按槽位顺序匹配）。
        // IUIAutomation 的前 6 个槽位：CompareElements … GetFocusedElement。
        [ComImport]
        [Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomation
        {
            void CompareElements();
            void CompareRuntimeIds();
            void GetRootElement();
            void ElementFromHandle();
            void ElementFromPoint();
            IUIAutomationElement? GetFocusedElement();
        }

        // IUIAutomationElement 的前 8 个槽位：SetFocus … GetCurrentPropertyValue。
        [ComImport]
        [Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationElement
        {
            void SetFocus();
            void GetRuntimeId();
            void FindFirst();
            void FindAll();
            void FindFirstBuildCache();
            void FindAllBuildCache();
            void BuildUpdatedCache();
            object GetCurrentPropertyValue(int propertyId);
        }

        private static IUIAutomation? _automation;
        private static bool _automationFailed;

        public readonly record struct Result(bool InInputBox, string Source);

        public static Result Detect()
        {
            try
            {
                if (DetectWin32(out string source)) return new Result(true, source);
                if (DetectUiAutomation(out source)) return new Result(true, source);
            }
            catch
            {
                // 检测失败按“无输入焦点”处理，下一轮重试。
            }
            return new Result(false, string.Empty);
        }

        private static bool DetectWin32(out string source)
        {
            source = string.Empty;

            IntPtr foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero) return false;

            uint threadId = GetWindowThreadProcessId(foreground, out _);
            var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
            if (!GetGUIThreadInfo(threadId, ref info)) return false;

            // 系统光标只会在文本输入时创建（记事本、经典 Edit、WinForms 等）。
            if (info.hwndCaret != IntPtr.Zero)
            {
                source = "caret";
                return true;
            }

            if (info.hwndFocus == IntPtr.Zero) return false;

            string className = ClassNameOf(info.hwndFocus);
            if (IsEditClass(className))
            {
                source = "class:" + className;
                return true;
            }
            return false;
        }

        private static string ClassNameOf(IntPtr hWnd)
        {
            var buffer = new StringBuilder(256);
            return GetClassName(hWnd, buffer, buffer.Capacity) > 0 ? buffer.ToString() : string.Empty;
        }

        private static bool IsEditClass(string className) =>
            className.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
            className.Equals("TextBox", StringComparison.OrdinalIgnoreCase) ||
            className.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase) ||
            className.StartsWith("Scintilla", StringComparison.OrdinalIgnoreCase);

        private static bool DetectUiAutomation(out string source)
        {
            source = string.Empty;

            IUIAutomation? automation = GetAutomation();
            if (automation == null) return false;

            IUIAutomationElement? element;
            try
            {
                element = automation.GetFocusedElement();
            }
            catch (COMException)
            {
                return false;
            }
            if (element == null) return false;

            object value;
            try
            {
                value = element.GetCurrentPropertyValue(UIA_ControlTypePropertyId);
            }
            catch (COMException)
            {
                return false;
            }

            if (value is int controlType && controlType == UIA_EditControlTypeId)
            {
                source = "uia:Edit";
                return true;
            }
            return false;
        }

        private static IUIAutomation? GetAutomation()
        {
            if (_automation != null || _automationFailed) return _automation;

            try
            {
                Type? type = Type.GetTypeFromCLSID(CUIAutomationClsid);
                _automation = type == null ? null : Activator.CreateInstance(type) as IUIAutomation;
            }
            catch
            {
                _automation = null;
            }

            if (_automation == null) _automationFailed = true;
            return _automation;
        }
    }
}

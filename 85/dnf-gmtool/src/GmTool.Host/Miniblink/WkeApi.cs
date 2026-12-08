using System;
using System.Runtime.InteropServices;
using System.Text;

namespace GmTool.Host.Miniblink
{
    public enum WkeWindowType
    {
        Popup = 0,
        Transparent = 1,
        Control = 2
    }

    public enum WkeConsoleLevel
    {
        Log = 1,
        Warning = 2,
        Error = 3,
        Debug = 4,
        Info = 5
    }

    public enum WkeLoadingResult
    {
        Succeeded = 0,
        Failed = 1,
        Canceled = 2
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate long WkeJsNativeFunction(IntPtr es, IntPtr param);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool WkeLoadUrlBeginCallback(IntPtr webView, IntPtr param, IntPtr urlPtr, IntPtr job);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void WkeDocumentReadyCallback(IntPtr webView, IntPtr param);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void WkeLoadingFinishCallback(
        IntPtr webView,
        IntPtr param,
        IntPtr url,
        WkeLoadingResult result,
        IntPtr failedReason);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void WkeAlertBoxCallback(IntPtr webView, IntPtr param, IntPtr msg);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    public delegate bool WkeConfirmBoxCallback(IntPtr webView, IntPtr param, IntPtr msg);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void WkeConsoleCallback(
        IntPtr webView,
        IntPtr param,
        WkeConsoleLevel level,
        IntPtr message,
        IntPtr sourceName,
        uint sourceLine,
        IntPtr stackTrace);

    public static class WkeApi
    {
        private const string DllName = "node.dll";

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeInitialize();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeFinalize();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr wkeCreateWebWindow(
            WkeWindowType type,
            IntPtr parent,
            int x,
            int y,
            int width,
            int height);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeDestroyWebWindow(IntPtr webView);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr wkeGetWindowHandle(IntPtr webView);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeShowWindow(IntPtr webView, [MarshalAs(UnmanagedType.I1)] bool show);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeMoveWindow(IntPtr webView, int x, int y, int width, int height);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeLoadFileW(IntPtr webView, [MarshalAs(UnmanagedType.LPWStr)] string fileName);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeLoadHTML(IntPtr webView, byte[] utf8Html);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeSetNavigationToNewWindowEnable(IntPtr webView, [MarshalAs(UnmanagedType.I1)] bool enable);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeSetMemoryCacheEnable(IntPtr webView, [MarshalAs(UnmanagedType.I1)] bool enable);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeSetNpapiPluginsEnabled(IntPtr webView, [MarshalAs(UnmanagedType.I1)] bool enable);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern long wkeRunJS(IntPtr webView, byte[] utf8Script);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeJsBindFunction(
            byte[] utf8Name,
            WkeJsNativeFunction fn,
            IntPtr param,
            uint argCount);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int jsArgCount(IntPtr es);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern long jsArg(IntPtr es, int argIdx);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr jsToTempString(IntPtr es, long val);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern long jsUndefined();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr wkeGlobalExec(IntPtr webView);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeOnDocumentReady(IntPtr webView, WkeDocumentReadyCallback callback, IntPtr param);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeOnLoadingFinish(IntPtr webView, WkeLoadingFinishCallback callback, IntPtr param);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeOnAlertBox(IntPtr webView, WkeAlertBoxCallback callback, IntPtr param);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeOnConfirmBox(IntPtr webView, WkeConfirmBoxCallback callback, IntPtr param);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeOnConsole(IntPtr webView, WkeConsoleCallback callback, IntPtr param);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr wkeGetString(IntPtr wkeStr);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void wkeSetDebugConfig(IntPtr webView, byte[] utf8DebugString, byte[] utf8Param);

        public static byte[] ToUtf8Z(string text)
        {
            if (string.IsNullOrEmpty(text)) return new byte[] { 0 };
            int byteCount = Encoding.UTF8.GetByteCount(text);
            byte[] withNull = new byte[byteCount + 1];
            Encoding.UTF8.GetBytes(text, 0, text.Length, withNull, 0);
            return withNull;
        }

        public static string PtrToUtf8(IntPtr ptr)
        {
            if (ptr == IntPtr.Zero) return string.Empty;
            int len = 0;
            while (Marshal.ReadByte(ptr, len) != 0)
            {
                len++;
            }
            if (len == 0) return string.Empty;
            byte[] buf = new byte[len];
            Marshal.Copy(ptr, buf, 0, len);
            return Encoding.UTF8.GetString(buf);
        }
    }
}

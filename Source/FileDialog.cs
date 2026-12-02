using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Monocle;

namespace CustomSfxReplacer;

/// <summary>
/// Windows 原生「打开文件」对话框（comdlg32）。不依赖 WinForms。
/// 全屏时先临时切窗口化，避免对话框被全屏窗口压在后面。
/// </summary>
internal static class FileDialog
{
    private const int OFN_HIDEREADONLY = 0x00000004;
    private const int OFN_NOCHANGEDIR = 0x00000008;
    private const int OFN_FILEMUSTEXIST = 0x00001000;
    private const int OFN_EXPLORER = 0x00080000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileName
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public string lpstrFilter;
        public string lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public IntPtr lpstrFile;
        public int nMaxFile;
        public IntPtr lpstrFileTitle;
        public int nMaxFileTitle;
        public string lpstrInitialDir;
        public string lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public string lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int FlagsEx;
    }

    [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetOpenFileNameW(ref OpenFileName ofn);

    public static string PickAudioFile()
    {
        var wasFullscreen = false;
        try
        {
            if (Engine.Graphics != null)
            {
                wasFullscreen = Engine.Graphics.IsFullScreen;
                if (wasFullscreen)
                {
                    Engine.Graphics.IsFullScreen = false;
                    Engine.Graphics.ApplyChanges();
                }
            }
        }
        catch
        {
            // 切窗口失败也继续弹框，至少不崩游戏。
        }

        const int maxFile = 2048;
        var buffer = Marshal.AllocHGlobal(maxFile * sizeof(char));
        try
        {
            for (var i = 0; i < maxFile; i++)
            {
                Marshal.WriteInt16(buffer, i * 2, 0);
            }

            var owner = IntPtr.Zero;
            try
            {
                owner = Process.GetCurrentProcess().MainWindowHandle;
            }
            catch
            {
                owner = IntPtr.Zero;
            }

            var ofn = new OpenFileName
            {
                lStructSize = Marshal.SizeOf<OpenFileName>(),
                hwndOwner = owner,
                lpstrFilter = "音频文件 (*.wav;*.ogg;*.mp3)\0*.wav;*.ogg;*.mp3\0所有文件 (*.*)\0*.*\0\0",
                nFilterIndex = 1,
                lpstrFile = buffer,
                nMaxFile = maxFile,
                lpstrTitle = "选择要导入的音效",
                Flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_NOCHANGEDIR | OFN_HIDEREADONLY,
            };

            if (!GetOpenFileNameW(ref ofn))
            {
                return null;
            }

            var result = Marshal.PtrToStringUni(buffer);
            return string.IsNullOrWhiteSpace(result) ? null : result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            if (wasFullscreen)
            {
                try
                {
                    if (Engine.Graphics != null)
                    {
                        Engine.Graphics.IsFullScreen = true;
                        Engine.Graphics.ApplyChanges();
                    }
                }
                catch
                {
                    // 恢复全屏失败不影响音效功能。
                }
            }
        }
    }
}

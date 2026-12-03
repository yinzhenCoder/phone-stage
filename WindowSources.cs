using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace PhoneStage
{
    internal sealed class WindowSource
    {
        public IntPtr Handle;
        public uint ProcessId;
        public string Title;
        public string ProcessName;
        public string Key;
        public string PhoneKind;
        public bool Minimized;

        public override string ToString()
        {
            return Title + "  (" + ProcessName + ")";
        }
    }

    internal static class WindowSources
    {
        private const int Cloaked = 14;
        private static readonly int CurrentProcessId = Process.GetCurrentProcess().Id;

        public static List<WindowSource> Find()
        {
            var windows = new List<WindowSource>();
            var names = new Dictionary<uint, string>();
            EnumWindows(delegate(IntPtr handle, IntPtr unused) {
                if (!IsWindowVisible(handle)) return true;
                uint id;
                GetWindowThreadProcessId(handle, out id);
                if (id == 0 || id == CurrentProcessId) return true;

                int visibility;
                if (DwmGetWindowAttribute(handle, Cloaked, out visibility, sizeof(int)) == 0 && visibility != 0)
                    return true;

                var buffer = new StringBuilder(512);
                if (GetWindowText(handle, buffer, buffer.Capacity) == 0) return true;
                string title = buffer.ToString().Trim();
                if (title.Length == 0 || title == "Program Manager") return true;

                string name;
                if (!names.TryGetValue(id, out name)) {
                    try {
                        using (Process process = Process.GetProcessById((int)id)) name = process.ProcessName;
                    } catch (ArgumentException) {
                        return true;
                    } catch (InvalidOperationException) {
                        return true;
                    }
                    names[id] = name;
                }

                windows.Add(new WindowSource {
                    Handle = handle, Title = title, ProcessId = id, ProcessName = name,
                    PhoneKind = PhoneKind(name, title), Minimized = IsIconic(handle), Key = name + ":" + title,
                });
                return true;
            }, IntPtr.Zero);

            foreach (var group in windows.GroupBy(window => window.Key, StringComparer.OrdinalIgnoreCase)) {
                if (group.Count() == 1) continue;
                // Identical titles cannot identify a device across a restart. Keep their roles separate.
                foreach (WindowSource window in group)
                    window.Key += ":" + window.ProcessId + ":" + window.Handle.ToInt64();
            }
            return windows.OrderBy(window => window.PhoneKind == "安卓" ? 0 : window.PhoneKind == "iPhone" ? 1 : 2)
                .ThenBy(window => window.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string PhoneKind(string process, string title)
        {
            if (process.Equals("scrcpy", StringComparison.OrdinalIgnoreCase)) return "安卓";
            if (process.Equals("iPhoneMirror", StringComparison.OrdinalIgnoreCase)
                && title.StartsWith("iPhoneMirror — ", StringComparison.OrdinalIgnoreCase)) return "iPhone";
            return "";
        }

        public static Size ClientSize(IntPtr source)
        {
            NativeRect rect;
            if (GetClientRect(source, out rect)) return new Size(rect.Right - rect.Left, rect.Bottom - rect.Top);
            return Size.Empty;
        }

        public static bool IsMinimized(IntPtr handle)
        {
            return IsIconic(handle);
        }

        public static Size ViewerLaunchSize(IntPtr anchor)
        {
            Rectangle workArea = Screen.FromHandle(anchor).WorkingArea;
            double scale = Math.Max(1, GetDpiForWindow(anchor) / 96.0);
            int height = (int)(workArea.Height / scale);
            int width = Math.Min((int)(workArea.Width / scale), (int)((height - 43) * 9.0 / 20) + 14);
            return new Size(width, height);
        }

        public static void FitViewingWindow(WindowSource window, Size frame)
        {
            IntPtr handle = window.Handle;
            uint pid;
            GetWindowThreadProcessId(handle, out pid);
            NativeRect bounds;
            if (pid != window.ProcessId || IsIconic(handle) || IsZoomed(handle) || !GetWindowRect(handle, out bounds)) return;

            Size viewport = ClientSize(handle);
            EnumChildWindows(handle, delegate(IntPtr child, IntPtr unused) {
                var name = new StringBuilder(64);
                GetClassName(child, name, name.Capacity);
                if (!IsWindowVisible(child) || name.ToString() != "Chrome_RenderWidgetHostHWND") return true;
                Size size = ClientSize(child);
                if (size.Width <= 0 || size.Height <= 0) return true;
                viewport = size;
                return false;
            }, IntPtr.Zero);
            if (viewport.Width <= 0 || viewport.Height <= 0) return;

            int borderWidth = Math.Max(0, bounds.Right - bounds.Left - viewport.Width);
            int borderHeight = Math.Max(0, bounds.Bottom - bounds.Top - viewport.Height);
            // ScreenStream leaves four CSS pixels above and below the image.
            borderHeight += (int)Math.Ceiling(8 * GetDpiForWindow(handle) / 96.0);
            Rectangle workingArea = Screen.FromHandle(handle).WorkingArea;
            Rectangle available = new Rectangle(0, 0, workingArea.Width - borderWidth, workingArea.Height - borderHeight);
            if (available.Width <= 0 || available.Height <= 0) return;

            Rectangle image = StageForm.FitFrame(available, frame);
            int width = image.Width + borderWidth;
            int height = image.Height + borderHeight;
            int x = Math.Max(workingArea.Left, Math.Min(bounds.Left, workingArea.Right - width));
            int y = Math.Max(workingArea.Top, Math.Min(bounds.Top, workingArea.Bottom - height));
            const uint noZOrderOrActivation = 0x0014;
            SetWindowPos(handle, IntPtr.Zero, x, y, width, height, noZOrderOrActivation);
        }

        public static bool ShowThumbnail(IntPtr thumbnail, Rectangle rectangle)
        {
            const int destination = 0x1, opacity = 0x4, visible = 0x8, clientArea = 0x10;
            var props = new ThumbnailProperties {
                Flags = destination | opacity | visible | clientArea,
                Destination = new NativeRect {
                    Left = rectangle.Left, Top = rectangle.Top, Right = rectangle.Right, Bottom = rectangle.Bottom,
                },
                Opacity = 255, Visible = true, SourceClientAreaOnly = true,
            };
            return DwmUpdateThumbnailProperties(thumbnail, ref props) == 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct ThumbnailProperties
        {
            public int Flags;
            public NativeRect Destination, Source;
            public byte Opacity;
            [MarshalAs(UnmanagedType.Bool)] public bool Visible;
            [MarshalAs(UnmanagedType.Bool)] public bool SourceClientAreaOnly;
        }

        private delegate bool WindowCallback(IntPtr handle, IntPtr data);

        [DllImport("user32.dll")] private static extern bool EnumWindows(WindowCallback callback, IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, WindowCallback callback, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr handle, StringBuilder name, int maxCount);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle, out NativeRect rect);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr handle, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr handle, StringBuilder text, int capacity);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr handle, out NativeRect rect);
        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr handle, int attribute, out int value, int size);
        [DllImport("dwmapi.dll")]
        private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref ThumbnailProperties properties);
        [DllImport("dwmapi.dll")] public static extern int DwmRegisterThumbnail(IntPtr target, IntPtr source, out IntPtr thumbnail);
        [DllImport("dwmapi.dll")] public static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    }
}

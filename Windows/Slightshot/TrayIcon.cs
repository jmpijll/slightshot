using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Slightshot;

internal enum TrayBalloonIcon { None = 0, Info = 1, Warning = 2, Error = 3 }

/// Native Win32 Shell_NotifyIconW tray icon paired with a WPF ContextMenu.
/// Eliminates the System.Windows.Forms / System.Drawing dependency and updates
/// its icon & menu cleanly on Light/Dark taskbar theme changes and Explorer restarts.
internal sealed class TrayIcon : IDisposable
{
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint NifInfo = 0x00000010;
    private const int WmUser = 0x0400;
    private const int CallbackMessage = WmUser + 0x51;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;
    private const int NinBalloonUserClick = WmUser + 5;
    private const uint IconId = 1;

    private readonly HwndSource messageWindow;
    private readonly uint taskbarCreatedMessage;
    private readonly Action onDoubleClick;
    private readonly Action onBalloonClick;
    private readonly Func<ContextMenu> createMenu;
    private ContextMenu? activeMenu;
    private IntPtr iconHandle;
    private bool added;
    private bool disposed;
    private bool lastDarkTaskbar;

    internal TrayIcon(string tooltip, Func<ContextMenu> createMenu, Action onDoubleClick, Action onBalloonClick)
    {
        this.createMenu = createMenu;
        this.onDoubleClick = onDoubleClick;
        this.onBalloonClick = onBalloonClick;
        taskbarCreatedMessage = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        messageWindow = new HwndSource(new HwndSourceParameters("Slightshot tray host") { Width = 0, Height = 0 });
        messageWindow.AddHook(WindowProc);
        lastDarkTaskbar = Appearance.IsDark(taskbar: true);
        iconHandle = CreateTrayHIcon(lastDarkTaskbar);
        AddIcon(tooltip);
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    internal void RefreshTheme()
    {
        if (disposed) return;
        bool dark = Appearance.IsDark(taskbar: true);
        if (dark == lastDarkTaskbar && iconHandle != IntPtr.Zero) return;
        lastDarkTaskbar = dark;
        IntPtr next = CreateTrayHIcon(dark);
        IntPtr old = iconHandle;
        iconHandle = next;
        if (added)
        {
            var data = CreateData(NifIcon);
            Shell_NotifyIcon(NimModify, ref data);
        }
        if (old != IntPtr.Zero) NativeMethods.DestroyIcon(old);
    }

    internal void ShowBalloon(string title, string body, TrayBalloonIcon icon)
    {
        if (disposed || !added) return;
        var data = CreateData(NifInfo);
        data.InfoTitle = Truncate(title, 63);
        data.Info = Truncate(body, 255);
        data.InfoFlags = (uint)icon;
        Shell_NotifyIcon(NimModify, ref data);
    }

    internal void CloseMenu()
    {
        if (activeMenu is { IsOpen: true } menu) menu.IsOpen = false;
    }

    private void AddIcon(string tooltip)
    {
        var data = CreateData(NifMessage | NifIcon | NifTip);
        data.CallbackMessage = CallbackMessage;
        data.Tip = Truncate(tooltip, 127);
        added = Shell_NotifyIcon(NimAdd, ref data);
    }

    private NotifyIconData CreateData(uint flags) => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyIconData>(),
        Window = messageWindow.Handle,
        Id = IconId,
        Flags = flags,
        Icon = iconHandle
    };

    private IntPtr WindowProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (disposed) return IntPtr.Zero;
        if (taskbarCreatedMessage != 0 && (uint)msg == taskbarCreatedMessage)
        {
            AddIcon("Slightshot");
            handled = true;
            return IntPtr.Zero;
        }
        if (msg == NativeMethods.WmSettingChange)
        {
            RefreshTheme();
            return IntPtr.Zero;
        }
        if (msg == CallbackMessage)
        {
            int eventId = (int)(lParam.ToInt64() & 0xFFFF);
            switch (eventId)
            {
                case WmLButtonDblClk:
                    CloseMenu();
                    onDoubleClick();
                    handled = true;
                    break;
                case WmRButtonUp:
                case WmContextMenu:
                    ShowContextMenu();
                    handled = true;
                    break;
                case NinBalloonUserClick:
                    onBalloonClick();
                    handled = true;
                    break;
            }
        }
        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        CloseMenu();
        var menu = createMenu();
        ApplyMenuTheme(menu);
        activeMenu = menu;
        menu.Closed += (_, _) => { if (ReferenceEquals(activeMenu, menu)) activeMenu = null; };
        menu.Placement = PlacementMode.MousePoint;
        // Foreground the hidden owner so clicking outside the menu dismisses it immediately.
        NativeMethods.SetForegroundWindow(messageWindow.Handle);
        menu.IsOpen = true;
        NativeMethods.PostMessage(messageWindow.Handle, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private static void ApplyMenuTheme(ContextMenu menu)
    {
        bool dark = Appearance.IsDark();
        menu.Background = Appearance.Brush(dark ? "#26262A" : "#FFFFFF");
        menu.Foreground = Appearance.Brush(dark ? "#F3F3F5" : "#1C1C1E");
        menu.BorderBrush = Appearance.Brush(dark ? "#4A4A50" : "#D0D0D6");
        menu.BorderThickness = new Thickness(1);
        foreach (var item in menu.Items)
        {
            if (item is MenuItem mi)
                mi.Foreground = menu.Foreground;
            else if (item is Separator sep)
                sep.Background = Appearance.Brush(dark ? "#44444A" : "#E2E2E8");
        }
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (disposed) return;
        Application.Current?.Dispatcher.BeginInvoke(RefreshTheme);
    }

    internal static unsafe IntPtr CreateTrayHIcon(bool darkTaskbar)
    {
        const int size = 32;
        using Stream stream = typeof(App).Assembly.GetManifestResourceStream("Slightshot.MenuBarTemplate.png")
            ?? throw new InvalidOperationException("Missing embedded tray icon resource.");
        var decoded = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawImage(decoded, new Rect(0, 0, size, size));
        var rendered = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        var pixels = new byte[size * size * 4];
        rendered.CopyPixels(pixels, size * 4, 0);
        byte shade = (byte)Math.Round((darkTaskbar ? 0.92 : 0.12) * 255);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte alpha = pixels[i + 3];
            byte premul = (byte)((shade * alpha + 127) / 255);
            pixels[i] = premul;
            pixels[i + 1] = premul;
            pixels[i + 2] = premul;
        }

        IntPtr screen = RecordingNative.GetDC(IntPtr.Zero);
        IntPtr colorBitmap = IntPtr.Zero, maskBitmap = IntPtr.Zero;
        try
        {
            var info = new RecordingNative.BitmapInfo
            {
                Header = new RecordingNative.BitmapInfoHeader
                {
                    Size = 40, Width = size, Height = -size, Planes = 1, BitCount = 32
                }
            };
            colorBitmap = RecordingNative.CreateDIBSection(screen, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (colorBitmap == IntPtr.Zero || bits == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create tray icon DIB.");
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            maskBitmap = NativeMethods.CreateBitmap(size, size, 1, 1, IntPtr.Zero);
            if (maskBitmap == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create tray icon mask.");
            var iconInfo = new NativeMethods.IconInfo { IsIcon = true, Color = colorBitmap, Mask = maskBitmap };
            IntPtr icon = NativeMethods.CreateIconIndirect(ref iconInfo);
            if (icon == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create tray icon.");
            return icon;
        }
        finally
        {
            if (colorBitmap != IntPtr.Zero) NativeMethods.DeleteObject(colorBitmap);
            if (maskBitmap != IntPtr.Zero) NativeMethods.DeleteObject(maskBitmap);
            if (screen != IntPtr.Zero) RecordingNative.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        CloseMenu();
        if (added)
        {
            var data = CreateData(0);
            Shell_NotifyIcon(NimDelete, ref data);
            added = false;
        }
        if (iconHandle != IntPtr.Zero) { NativeMethods.DestroyIcon(iconHandle); iconHandle = IntPtr.Zero; }
        messageWindow.RemoveHook(WindowProc);
        messageWindow.Dispose();
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public IntPtr Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State;
        public uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid GuidItem;
        public IntPtr BalloonIcon;
    }
}

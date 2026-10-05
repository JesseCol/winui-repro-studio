// repro: MenuFlyout over the system tray from a zero-sized HWND
// wasdk: 2.3.1
// payload: none
//
// Question: can a normal application copy the desktop context menu's invisible
//           XAML Island host strategy without using the private desktop z-band?
// Answer:   yes on WASDK 2.3.1 on Windows 11. The normal topmost z-order was
//           enough to open the MenuFlyout while the raw host remained exactly
//           0x0. In the recorded run, the constrained popup overlapped 18
//           physical pixels of the notification area; the unconstrained popup
//           overlapped its full 48-pixel height.
//
// The Windows desktop menu uses a zero-sized WS_POPUP in ZBID_DESKTOP. This
// probe substitutes the normal topmost z-order, but otherwise follows the same
// shape: a raw 0x0 HWND, WS_EX_NOREDIRECTIONBITMAP, DesktopWindowXamlSource,
// and a FlyoutShowOptions.Position relative to the monitor work-area origin.

using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml.Hosting;
using Windows.Foundation;
using Windows.Graphics;

class Repro
{
    const string Xaml = """
        <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Padding="24" Spacing="12">
            <TextBlock Text="Zero-sized XAML Island flyout host"
                       Style="{StaticResource TitleTextBlockStyle}" />
            <TextBlock TextWrapping="Wrap"
                       Text="Both cases use a raw 0x0 Win32 popup. The only difference is whether the DesktopWindowXamlSource constrains popups to the work area." />
            <StackPanel Orientation="Horizontal" Spacing="8">
                <Button x:Name="Constrained" Content="Constrained"
                        AutomationProperties.AutomationId="ShowConstrainedIslandMenu" />
                <Button x:Name="Unconstrained" Content="Unconstrained"
                        AutomationProperties.AutomationId="ShowUnconstrainedIslandMenu" />
            </StackPanel>
            <TextBlock x:Name="Result" TextWrapping="Wrap" />
        </StackPanel>
        """;

    const uint WsPopup = 0x80000000;
    const uint WsExTopmost = 0x00000008;
    const uint WsExToolWindow = 0x00000080;
    const uint WsExNoRedirectionBitmap = 0x00200000;
    const uint SwpNoSize = 0x0001;
    const uint SwpNoZOrder = 0x0004;
    const uint SwpNoActivate = 0x0010;
    const uint SwpShowWindow = 0x0040;
    const int SwShow = 5;

    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public override string ToString() =>
            $"({Left}, {Top})-({Right}, {Bottom}) [{Right - Left}x{Bottom - Top}]";
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowExW(
        uint extendedStyle,
        string className,
        string windowName,
        uint style,
        int x,
        int y,
        int width,
        int height,
        IntPtr parent,
        IntPtr menu,
        IntPtr instance,
        IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool DestroyWindow(IntPtr window);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll")]
    static extern bool UpdateWindow(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetWindowPos(
        IntPtr window,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(IntPtr window, StringBuilder className, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowW(string className, string windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowExW(
        IntPtr parent, IntPtr childAfter, string className, string windowName);

    static void Setup(FrameworkElement root)
    {
        var constrained = (Button)root.FindName("Constrained");
        var unconstrained = (Button)root.FindName("Unconstrained");
        var result = (TextBlock)root.FindName("Result");

        IntPtr hostWindow = IntPtr.Zero;
        DesktopWindowXamlSource island = null;
        MenuFlyout menu = null;

        void CloseCurrent()
        {
            menu?.Hide();
            island?.Dispose();
            if (hostWindow != IntPtr.Zero)
            {
                DestroyWindow(hostWindow);
            }

            menu = null;
            island = null;
            hostWindow = IntPtr.Zero;
        }

        void Show(bool constrainToWorkArea)
        {
            CloseCurrent();

            var placement = GetTrayPlacement();
            hostWindow = CreateWindowExW(
                WsExTopmost | WsExNoRedirectionBitmap,
                "STATIC",
                "",
                WsPopup,
                0,
                0,
                0,
                0,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero);

            if (hostWindow == IntPtr.Zero)
            {
                result.Text =
                    $"CreateWindowExW failed: {Marshal.GetLastWin32Error()}";
                return;
            }

            uint dpi = GetDpiForWindow(hostWindow);
            if (dpi == 0)
            {
                dpi = 96;
            }

            island = new DesktopWindowXamlSource
            {
                ShouldConstrainPopupsToWorkArea = constrainToWorkArea,
            };
            island.Initialize(
                Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hostWindow));

            var anchor = new Grid();
            menu = new MenuFlyout
            {
                ShouldConstrainToRootBounds = false,
            };
            menu.Items.Add(new MenuFlyoutItem { Text = "Open" });
            menu.Items.Add(new MenuFlyoutItem { Text = "Settings" });
            menu.Items.Add(new MenuFlyoutItem { Text = "Exit" });

            IntPtr openedHost = hostWindow;
            menu.Opened += (_, _) =>
            {
                var timer = root.DispatcherQueue.CreateTimer();
                timer.Interval = TimeSpan.FromMilliseconds(250);
                timer.IsRepeating = false;
                timer.Tick += (_, _) =>
                {
                    if (hostWindow != openedHost)
                    {
                        return;
                    }

                    GetWindowRect(openedHost, out NativeRect hostRect);
                    string text =
                        $"Host HWND: 0x{openedHost:X}, bounds: {hostRect}.{Environment.NewLine}" +
                        $"ShouldConstrainPopupsToWorkArea = {constrainToWorkArea}.";

                    if (TryMeasurePopup(out NativeRect popupRect, out NativeRect trayRect,
                        out int overlapWidth, out int overlapHeight))
                    {
                        text += Environment.NewLine +
                            $"Popup: {popupRect}.{Environment.NewLine}" +
                            $"Notification area: {trayRect}.{Environment.NewLine}" +
                            $"Intersection: {overlapWidth}x{overlapHeight} physical pixels.";
                    }
                    else
                    {
                        text += Environment.NewLine +
                            "Could not measure the popup or notification area.";
                    }

                    result.Text = text;
                    Log(text);
                };
                timer.Start();
            };

            anchor.Loaded += (_, _) =>
            {
                root.DispatcherQueue.TryEnqueue(() =>
                    menu.ShowAt(null, new FlyoutShowOptions
                    {
                        Placement = FlyoutPlacementMode.Auto,
                        Position = new Point(
                            (placement.ScreenPoint.X - 5) * 96.0f / dpi,
                            (placement.ScreenPoint.Y - 5) * 96.0f / dpi),
                        ShowMode = FlyoutShowMode.Standard,
                    }));
            };

            island.Content = anchor;

            IntPtr islandWindow = Microsoft.UI.Win32Interop.GetWindowFromWindowId(
                island.SiteBridge.WindowId);
            SetWindowPos(
                islandWindow,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                SwpNoActivate | SwpShowWindow | SwpNoZOrder);

            ShowWindow(hostWindow, SwShow);
            UpdateWindow(hostWindow);

            SetWindowPos(
                hostWindow,
                IntPtr.Zero,
                placement.WorkArea.X,
                placement.WorkArea.Y,
                0,
                0,
                SwpNoSize | SwpNoZOrder | SwpNoActivate);

            GetWindowRect(hostWindow, out NativeRect rect);
            result.Text =
                $"Waiting for the menu. Host HWND: 0x{hostWindow:X}, bounds: {rect}.";
        }

        constrained.Click += (_, _) => Show(true);
        unconstrained.Click += (_, _) => Show(false);
        root.Unloaded += (_, _) => CloseCurrent();
    }

    static (
        PointInt32 ScreenPoint,
        RectInt32 WorkArea,
        FlyoutPlacementMode MenuPlacement) GetTrayPlacement()
    {
        var display = DisplayArea.Primary;
        RectInt32 outer = display.OuterBounds;
        RectInt32 work = display.WorkArea;
        int outerRight = outer.X + outer.Width;
        int outerBottom = outer.Y + outer.Height;

        if (work.Y > outer.Y)
        {
            return (
                new PointInt32(outerRight - 2, outer.Y + 2),
                work,
                FlyoutPlacementMode.BottomEdgeAlignedRight);
        }

        if (work.X > outer.X)
        {
            return (
                new PointInt32(outer.X + 2, outerBottom - 2),
                work,
                FlyoutPlacementMode.TopEdgeAlignedLeft);
        }

        return (
            new PointInt32(outerRight - 2, outerBottom - 2),
            work,
            FlyoutPlacementMode.TopEdgeAlignedRight);
    }

    static bool TryMeasurePopup(
        out NativeRect popupRect,
        out NativeRect trayRect,
        out int overlapWidth,
        out int overlapHeight)
    {
        IntPtr popup = IntPtr.Zero;
        uint currentProcessId = (uint)Environment.ProcessId;

        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window))
            {
                return true;
            }

            GetWindowThreadProcessId(window, out uint processId);
            if (processId != currentProcessId)
            {
                return true;
            }

            var className = new StringBuilder(128);
            GetClassNameW(window, className, className.Capacity);
            if (className.ToString() == "Microsoft.UI.Content.PopupWindowSiteBridge")
            {
                popup = window;
                return false;
            }

            return true;
        }, IntPtr.Zero);

        IntPtr taskbar = FindWindowW("Shell_TrayWnd", null);
        IntPtr tray = taskbar == IntPtr.Zero
            ? IntPtr.Zero
            : FindWindowExW(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);

        NativeRect measuredPopup = default;
        NativeRect measuredTray = default;
        bool measured =
            popup != IntPtr.Zero &&
            tray != IntPtr.Zero &&
            GetWindowRect(popup, out measuredPopup) &&
            GetWindowRect(tray, out measuredTray);

        if (!measured)
        {
            popupRect = default;
            trayRect = default;
            overlapWidth = 0;
            overlapHeight = 0;
            return false;
        }

        popupRect = measuredPopup;
        trayRect = measuredTray;
        overlapWidth = Math.Max(
            0,
            Math.Min(popupRect.Right, trayRect.Right) -
            Math.Max(popupRect.Left, trayRect.Left));
        overlapHeight = Math.Max(
            0,
            Math.Min(popupRect.Bottom, trayRect.Bottom) -
            Math.Max(popupRect.Top, trayRect.Top));
        return true;
    }
}

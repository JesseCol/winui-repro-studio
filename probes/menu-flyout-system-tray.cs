// repro: MenuFlyout at the system tray
// wasdk: 2.3.1
// payload: none
//
// Question: can a WinUI MenuFlyout be positioned over the system tray even
//           though its target FrameworkElement is elsewhere on the screen?
// Answer:   yes on WASDK 2.3.1 on Windows 11. ShowAt accepted an out-of-bounds
//           FlyoutShowOptions.Position. The popup HWND extended 18 physical
//           pixels into the primary notification-area rectangle in the recorded
//           run. This proves the placement is possible, not that an out-of-bounds
//           position is a documented compatibility contract.
//
// How it tells: the probe finds the primary TrayNotifyWnd rectangle, converts
// that screen point into coordinates relative to the preview root, opens the
// MenuFlyout, then compares the popup HWND rectangle with the tray rectangle.
//
// Run: dotnet run -- probes\menu-flyout-system-tray.cs

using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml.Automation;
using Windows.Foundation;
using WinRT.Interop;

class Repro
{
    const string Xaml = """
        <StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    Padding="24" Spacing="12" MaxWidth="760">
            <TextBlock Text="MenuFlyout at the system tray"
                       Style="{StaticResource TitleTextBlockStyle}" />
            <TextBlock TextWrapping="Wrap"
                       Text="A MenuFlyout normally anchors to a FrameworkElement. This repro supplies a position outside that element so the requested point lands in the primary notification area." />
            <StackPanel Orientation="Horizontal" Spacing="8">
                <Button x:Name="TrayButton" Content="Show at system tray"
                        AutomationProperties.AutomationId="ShowMenuAtTray"
                        AutomationProperties.Name="Show menu at system tray" />
                <Button x:Name="CursorButton" Content="Show at cursor in 3 seconds"
                        AutomationProperties.AutomationId="ShowMenuAtCursor"
                        AutomationProperties.Name="Show menu at cursor in 3 seconds" />
                <Button x:Name="NormalButton" Content="Show normally"
                        AutomationProperties.AutomationId="ShowMenuNormally"
                        AutomationProperties.Name="Show menu normally" />
            </StackPanel>
            <TextBlock Text="For the cursor test, click the button and move the pointer to another screen point. Tray overlap is measured against the primary notification area."
                       TextWrapping="Wrap" />
            <InfoBar x:Name="StatusBar" IsOpen="True" IsClosable="False"
                     Title="Choose a placement test." />
            <TextBox x:Name="Result" Header="Measured result" IsReadOnly="True"
                     AcceptsReturn="True" TextWrapping="Wrap" MinHeight="220"
                     AutomationProperties.AutomationId="MeasuredResult" />
        </StackPanel>
        """;

    [StructLayout(LayoutKind.Sequential)]
    struct NativePoint
    {
        public int X;
        public int Y;
    }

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

    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowW(string className, string windowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowExW(
        IntPtr parent, IntPtr childAfter, string className, string windowName);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll")]
    static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(IntPtr hwnd, StringBuilder className, int maxCount);

    static void Setup(FrameworkElement root, Window window)
    {
        var trayButton = (Button)root.FindName("TrayButton");
        var cursorButton = (Button)root.FindName("CursorButton");
        var normalButton = (Button)root.FindName("NormalButton");
        var status = (InfoBar)root.FindName("StatusBar");
        var result = (TextBox)root.FindName("Result");
        IntPtr ownerHwnd = WindowNative.GetWindowHandle(window);

        MenuFlyout CreateMenu(
            string requestedLocation,
            NativePoint requestedPoint,
            NativeRect trayRect,
            bool measure = true)
        {
            var menu = new MenuFlyout();
            foreach (string label in new[] { "Open", "Settings", "Exit" })
            {
                var item = new MenuFlyoutItem { Text = label };
                AutomationProperties.SetAutomationId(item, "TrayMenu" + label);
                item.Click += (_, _) => result.Text =
                    $"Clicked {label}.{Environment.NewLine}{result.Text}";
                menu.Items.Add(item);
            }

            if (measure)
            {
                menu.Opened += (_, _) =>
                {
                    var timer = root.DispatcherQueue.CreateTimer();
                    timer.Interval = TimeSpan.FromMilliseconds(250);
                    timer.IsRepeating = false;
                    timer.Tick += (_, _) =>
                    {
                        string measurement = MeasureWindows(
                            ownerHwnd,
                            requestedLocation,
                            requestedPoint,
                            trayRect,
                            out bool overlapsTray);
                        result.Text = measurement;
                        status.Severity = overlapsTray
                            ? InfoBarSeverity.Success
                            : InfoBarSeverity.Warning;
                        status.Title = overlapsTray
                            ? "MenuFlyout overlaps the notification area"
                            : "MenuFlyout stayed outside the notification area";
                        status.Message = overlapsTray
                            ? "The popup HWND intersects the tray rectangle."
                            : "WinUI or Windows constrained this placement.";
                        Log(measurement);
                    };
                    timer.Start();
                };
            }
            return menu;
        }

        void ShowAtScreenPoint(string label, NativePoint screenPoint)
        {
            if (!TryGetNotificationArea(out NativeRect trayRect, out string traySource))
            {
                result.Text = "Could not find the primary taskbar notification area.";
                return;
            }

            var clientOrigin = new NativePoint();
            if (!ClientToScreen(ownerHwnd, ref clientOrigin))
            {
                result.Text = "ClientToScreen failed.";
                return;
            }

            double scale = GetDpiForWindow(ownerHwnd) / 96.0;
            Point rootOffset = root.TransformToVisual(null).TransformPoint(new Point(0, 0));
            double rootScreenX = clientOrigin.X + rootOffset.X * scale;
            double rootScreenY = clientOrigin.Y + rootOffset.Y * scale;
            var relativePoint = new Point(
                (screenPoint.X - rootScreenX) / scale,
                (screenPoint.Y - rootScreenY) / scale);

            result.Text =
                $"Requesting {label} at screen ({screenPoint.X}, {screenPoint.Y}).{Environment.NewLine}" +
                $"Notification area ({traySource}): {trayRect}{Environment.NewLine}" +
                $"Position relative to the preview root: ({relativePoint.X:F1}, {relativePoint.Y:F1}) DIPs.";

            var menu = CreateMenu(label, screenPoint, trayRect);
            menu.ShowAt(root, new FlyoutShowOptions
            {
                Placement = FlyoutPlacementMode.Top,
                Position = relativePoint,
                ShowMode = FlyoutShowMode.Standard,
            });
        }

        trayButton.Click += (_, _) =>
        {
            if (!TryGetNotificationArea(out NativeRect trayRect, out _))
            {
                result.Text = "Could not find the primary taskbar notification area.";
                return;
            }

            ShowAtScreenPoint(
                "the primary notification area",
                new NativePoint
                {
                    X = trayRect.Left + (trayRect.Right - trayRect.Left) / 2,
                    Y = trayRect.Top + (trayRect.Bottom - trayRect.Top) / 2,
                });
        };

        cursorButton.Click += (_, _) =>
        {
            cursorButton.IsEnabled = false;
            result.Text = "Move the pointer to the desired screen position...";
            var timer = root.DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(3);
            timer.IsRepeating = false;
            timer.Tick += (_, _) =>
            {
                cursorButton.IsEnabled = true;
                if (GetCursorPos(out NativePoint cursor))
                {
                    ShowAtScreenPoint("the cursor", cursor);
                }
                else
                {
                    result.Text = "GetCursorPos failed.";
                }
            };
            timer.Start();
        };

        normalButton.Click += (_, _) =>
        {
            var menu = CreateMenu(
                "the normal button",
                default,
                GetNotificationAreaOrDefault(),
                measure: false);
            menu.ShowAt(normalButton);
        };
    }

    static NativeRect GetNotificationAreaOrDefault() =>
        TryGetNotificationArea(out NativeRect rect, out _) ? rect : default;

    static bool TryGetNotificationArea(out NativeRect rect, out string source)
    {
        IntPtr taskbar = FindWindowW("Shell_TrayWnd", null);
        IntPtr notify = taskbar == IntPtr.Zero
            ? IntPtr.Zero
            : FindWindowExW(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);

        if (notify != IntPtr.Zero && GetWindowRect(notify, out rect))
        {
            source = "TrayNotifyWnd";
            return true;
        }

        if (taskbar != IntPtr.Zero && GetWindowRect(taskbar, out NativeRect taskbarRect))
        {
            int width = taskbarRect.Right - taskbarRect.Left;
            int height = taskbarRect.Bottom - taskbarRect.Top;
            rect = width >= height
                ? new NativeRect
                {
                    Left = Math.Max(taskbarRect.Left, taskbarRect.Right - 260),
                    Top = taskbarRect.Top,
                    Right = taskbarRect.Right,
                    Bottom = taskbarRect.Bottom,
                }
                : new NativeRect
                {
                    Left = taskbarRect.Left,
                    Top = Math.Max(taskbarRect.Top, taskbarRect.Bottom - 260),
                    Right = taskbarRect.Right,
                    Bottom = taskbarRect.Bottom,
                };
            source = "taskbar fallback";
            return true;
        }

        rect = default;
        source = "not found";
        return false;
    }

    static string MeasureWindows(
        IntPtr ownerHwnd,
        string requestedLocation,
        NativePoint requestedPoint,
        NativeRect trayRect,
        out bool popupOverlapsTray)
    {
        var lines = new List<string>
        {
            $"Requested {requestedLocation}: ({requestedPoint.X}, {requestedPoint.Y})",
            $"Notification area: {trayRect}",
            "Visible top-level windows in the Runner process:",
        };

        uint currentProcess = (uint)Environment.ProcessId;
        int popupCount = 0;
        bool overlapsAny = false;
        int overlapWidth = 0;
        int overlapHeight = 0;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint processId);
            if (processId != currentProcess || !IsWindowVisible(hwnd))
            {
                return true;
            }

            var className = new StringBuilder(256);
            GetClassNameW(hwnd, className, className.Capacity);
            if (!GetWindowRect(hwnd, out NativeRect windowRect))
            {
                return true;
            }

            bool isOwner = hwnd == ownerHwnd;
            bool overlapsTray = Intersects(windowRect, trayRect);
            bool isPopup = className.ToString().Contains(
                "PopupWindowSiteBridge",
                StringComparison.Ordinal);
            if (!isOwner && isPopup)
            {
                popupCount++;
                if (overlapsTray)
                {
                    overlapsAny = true;
                    overlapWidth = Math.Max(
                        0,
                        Math.Min(windowRect.Right, trayRect.Right) -
                        Math.Max(windowRect.Left, trayRect.Left));
                    overlapHeight = Math.Max(
                        0,
                        Math.Min(windowRect.Bottom, trayRect.Bottom) -
                        Math.Max(windowRect.Top, trayRect.Top));
                }
            }

            lines.Add(
                $"  0x{hwnd:X} {className} {windowRect}" +
                $" owner={isOwner}, overlaps tray={overlapsTray}");
            return true;
        }, IntPtr.Zero);

        lines.Add(popupCount == 0
            ? "No separate visible popup HWND was found."
            : $"Found {popupCount} visible non-owner top-level window(s).");
        popupOverlapsTray = overlapsAny;
        lines.Add(overlapsAny
            ? $"Answer: YES. Popup/tray intersection: {overlapWidth}x{overlapHeight} physical pixels."
            : "Answer: NO in this run. The popup did not intersect the tray rectangle.");
        return string.Join(Environment.NewLine, lines);
    }

    static bool Intersects(NativeRect left, NativeRect right) =>
        left.Left < right.Right && left.Right > right.Left &&
        left.Top < right.Bottom && left.Bottom > right.Top;
}

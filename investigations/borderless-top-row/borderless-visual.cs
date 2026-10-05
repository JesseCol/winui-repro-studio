// repro: Borderless Window top-row visual probe
// sdk: match
// theme: Light
// Set BORDERLESS_OUTPUT and BORDERLESS_ENABLE_FIX before launching.
// Capture uses the desktop DC, not PrintWindow or RenderTargetBitmap.

using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

class Repro
{
    const string Xaml = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <TextBlock Text="Borderless visual probe is running."
                       Margin="24" TextWrapping="Wrap" />
        </Grid>
        """;

    static string Output => Environment.GetEnvironmentVariable("BORDERLESS_OUTPUT")
        ?? throw new InvalidOperationException("BORDERLESS_OUTPUT must be set.");
    static bool EnableFix => Environment.GetEnvironmentVariable("BORDERLESS_ENABLE_FIX") == "1";
    static Window subject;
    static Microsoft.UI.Dispatching.DispatcherQueueTimer timer;
    static readonly List<string> observations = new();
    static readonly string[] Cases = { "bordered", "borderless-resizable", "borderless-fixed", "frameless-native-styles", "fullscreen" };
    static int phase;
    static bool captureNext;

    static void OnProcessLaunch()
    {
        Directory.CreateDirectory(Output);
        if (EnableFix)
        {
            EnableXamlOptionalChange(8948);
        }
        File.WriteAllText(System.IO.Path.Combine(Output, "launch.txt"),
            $"FixWindowTopBorder requested={EnableFix}");
        File.WriteAllText(System.IO.Path.Combine(Output, "runner-pid.txt"),
            System.Diagnostics.Process.GetCurrentProcess().Id.ToString());
    }

    static void Setup(FrameworkElement root)
    {
        try
        {
            subject = new Window();
            subject.ExtendsContentIntoTitleBar = true;
            var grid = new Grid
            {
                RequestedTheme = ElementTheme.Light,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Coral)
            };
            grid.Children.Add(new TextBlock
            {
                Text = "Window.ExtendsContentIntoTitleBar = true",
                Margin = new Thickness(24, 64, 24, 24),
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black),
                TextWrapping = TextWrapping.Wrap
            });
            subject.Content = grid;

            var modulePath = new StringBuilder(4096);
            var module = GetModuleHandleW("Microsoft.ui.xaml.dll");
            if (module == IntPtr.Zero || GetModuleFileNameW(module, modulePath, modulePath.Capacity) == 0)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot identify loaded WinUI.");
            }
            using (var stream = File.OpenRead(modulePath.ToString()))
            {
                File.WriteAllText(System.IO.Path.Combine(Output, "runtime.txt"),
                    $"{modulePath}\r\nSHA256={Convert.ToHexString(SHA256.HashData(stream))}");
            }
            observations.Add("case\tstyle\tframeMask\tncEnabled\tncHRESULT\tforeground\tclientX\tclientY\tbodyRGB\ttopRGB");
            timer = root.DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(1);
            timer.Tick += OnTick;
            timer.Start();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    static void OnTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        try
        {
            if (!captureNext)
            {
                subject.Title = $"Borderless probe: {Cases[phase]}, fix={EnableFix}";
                if (phase == Cases.Length - 1)
                {
                    subject.AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
                }
                else
                {
                    subject.AppWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
                    var presenter = (OverlappedPresenter)subject.AppWindow.Presenter;
                    presenter.SetBorderAndTitleBar(phase == 0, phase == 0);
                    presenter.IsResizable = phase < 2;
                    subject.AppWindow.MoveAndResize(new RectInt32(140, 100, 480, 320));
                    if (phase == 3)
                    {
                        var targetHwnd = WinRT.Interop.WindowNative.GetWindowHandle(subject);
                        long nativeStyle = GetWindowLongPtrW(targetHwnd, -16).ToInt64();
                        if (SetWindowLongPtrW(targetHwnd, -16, new IntPtr(nativeStyle & ~0x00c40000L)) == IntPtr.Zero ||
                            !SetWindowPos(targetHwnd, IntPtr.Zero, 0, 0, 0, 0, 0x37))
                        {
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "Removing native frame styles failed.");
                        }
                    }
                }
                subject.Activate();
                captureNext = true;
                return;
            }

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(subject);
            if (GetForegroundWindow() != hwnd)
            {
                throw new InvalidOperationException("The subject window is not foreground.");
            }
            Marshal.ThrowExceptionForHR(DwmFlush());
            var style = unchecked((uint)GetWindowLongPtrW(hwnd, -16).ToInt64());
            if (phase == 3 && (style & 0x00c40000) != 0)
            {
                throw new InvalidOperationException($"The native frameless probe still has frame styles: {style:X8}.");
            }
            int ncEnabled = 0;
            int ncHr = DwmGetWindowAttribute(hwnd, 1, out ncEnabled, sizeof(int));
            Point origin = new Point();
            if (!ClientToScreen(hwnd, ref origin) || !GetClientRect(hwnd, out Rect client))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            var screen = GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "GetDC failed.");
            }
            try
            {
                uint body = GetPixel(screen, origin.X + client.Right / 2, origin.Y + client.Bottom - 32);
                uint top = GetPixel(screen, origin.X + client.Right / 2, origin.Y);
                if (body != 0x00507fff || top == 0xffffffff)
                {
                    throw new InvalidOperationException($"Desktop is not rendering the expected coral subject: body={body:X8}, top={top:X8}.");
                }
                var observation = $"{Cases[phase]}\t{style:X8}\t{style & 0x00840000:X8}\t{ncEnabled}\t{ncHr:X8}\t{GetForegroundWindow() == hwnd}\t{origin.X}\t{origin.Y}\t{body:X6}\t{top:X6}";
                observations.Add(observation);
                Log(observation);
                Marshal.ThrowExceptionForHR(DwmGetWindowAttributeRect(hwnd, 9, out Rect bounds, Marshal.SizeOf<Rect>()));
                if (phase != Cases.Length - 1)
                {
                    bounds.Left -= 6;
                    bounds.Top -= 6;
                    bounds.Right += 6;
                    bounds.Bottom += 6;
                }
                Capture(screen, bounds, System.IO.Path.Combine(Output, Cases[phase] + ".bmp"));
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screen);
            }

            File.WriteAllLines(System.IO.Path.Combine(Output, "observations.tsv"), observations);
            phase++;
            captureNext = false;
            if (phase == Cases.Length)
            {
                timer.Stop();
                subject.Close();
                File.WriteAllText(System.IO.Path.Combine(Output, "complete.txt"), "PASS");
                Application.Current.Exit();
            }
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    static void Fail(Exception ex)
    {
        timer?.Stop();
        Log(ex.ToString());
        Directory.CreateDirectory(Output);
        File.WriteAllText(System.IO.Path.Combine(Output, "complete.txt"), "FAIL\r\n" + ex);
        Application.Current.Exit();
    }

    static void Capture(IntPtr screen, Rect bounds, string path)
    {
        int width = bounds.Right - bounds.Left;
        int height = bounds.Bottom - bounds.Top;
        var info = new BitmapInfo
        {
            Size = 40,
            Width = width,
            Height = -height,
            Planes = 1,
            BitCount = 32
        };
        var dc = CreateCompatibleDC(screen);
        if (dc == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateCompatibleDC failed.");
        }
        IntPtr bitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;
        try
        {
            bitmap = CreateDIBSection(screen, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateDIBSection failed.");
            }
            oldBitmap = SelectObject(dc, bitmap);
            if (oldBitmap == IntPtr.Zero || oldBitmap == new IntPtr(-1))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SelectObject failed.");
            }
            if (!BitBlt(dc, 0, 0, width, height, screen, bounds.Left, bounds.Top, 0x00cc0020))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "BitBlt failed.");
            }
            byte[] pixels = new byte[checked(width * height * 4)];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            using var writer = new BinaryWriter(File.Create(path));
            writer.Write((ushort)0x4d42);
            writer.Write(checked(54 + pixels.Length));
            writer.Write(0);
            writer.Write(54);
            writer.Write(40);
            writer.Write(width);
            writer.Write(-height);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(0);
            writer.Write(pixels.Length);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(pixels);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero && oldBitmap != new IntPtr(-1))
            {
                SelectObject(dc, oldBitmap);
            }
            if (bitmap != IntPtr.Zero)
            {
                DeleteObject(bitmap);
            }
            DeleteDC(dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant, Color;
    }

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", SetLastError = true)] static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
    [DllImport("user32.dll", SetLastError = true)] static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr hwnd, int index);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowLongPtrW(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)] static extern uint GetModuleFileNameW(IntPtr module, StringBuilder name, int size);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out int value, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] static extern int DwmGetWindowAttributeRect(IntPtr hwnd, uint attribute, out Rect value, int size);
    [DllImport("gdi32.dll", SetLastError = true)] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll", SetLastError = true)] static extern bool BitBlt(IntPtr dc, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
    [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
}

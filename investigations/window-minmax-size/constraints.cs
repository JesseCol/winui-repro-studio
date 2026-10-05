// repro: Window constraint state and geometry investigation
// wasdk: 2.5.1
// sdk: match

using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using WinRT.Interop;

class Repro
{
    const string Xaml = """
        <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <TextBlock Text="Running isolated window constraint probes..." />
        </Grid>
        """;

    static string output;
    static int completed;
    static Window activeTestWindow;

    static void Setup(FrameworkElement root, Window host)
    {
        var directory = @"D:\winui-repro-studio\investigations\window-minmax-size";
        Directory.CreateDirectory(directory);
        var tag = Environment.GetEnvironmentVariable("CONSTRAINT_PROBE_TAG")
            ?? DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        output = System.IO.Path.Combine(directory, tag + ".jsonl");
        if (File.Exists(output))
            throw new InvalidOperationException("Refusing to overwrite " + output);

        if (!host.DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                await Task.Delay(500);
                Record(new
                {
                    kind = "environment",
                    pid = Environment.ProcessId,
                    os = Environment.OSVersion.ToString(),
                    architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                    monitors = GetSystemMetrics(80),
                    managedWinUI = typeof(Window).Assembly.FullName,
                    modules = Process.GetCurrentProcess().Modules.Cast<ProcessModule>()
                        .Where(m => m.ModuleName.Contains("xaml", StringComparison.OrdinalIgnoreCase)
                            || m.ModuleName.Contains("WindowsAppRuntime", StringComparison.OrdinalIgnoreCase))
                        .Select(m => new { m.ModuleName, m.FileName, m.FileVersionInfo.FileVersion,
                            m.FileVersionInfo.ProductVersion }).ToArray(),
                    windowProperties = new[] { "Width", "Height", "MinWidth", "MinHeight", "MaxWidth", "MaxHeight" }
                        .ToDictionary(n => n, n => typeof(Window).GetProperty(n) != null)
                });
                await RunCases();
                Record(new { kind = "complete", cases = completed, pid = Environment.ProcessId });
                Log($"Completed {completed} cases: {output}");
            }
            catch (Exception ex)
            {
                Record(new { kind = "failure", error = ex.ToString(), cases = completed });
                Log("PROBE FAILED: " + ex);
            }
            finally
            {
                activeTestWindow?.Close();
                activeTestWindow = null;
                host.Close();
            }
        }))
            throw new InvalidOperationException("Could not enqueue probe");
    }

    static async Task RunCases()
    {
        foreach (var axis in new[] { "width", "height" })
        {
            foreach (var minimized in new[] { false, true })
            {
                await Case($"{axis}-{(minimized ? "minimized" : "restored")}-minimum", async p =>
                {
                    if (minimized) await p.Step("minimize", () => p.Presenter.Minimize());
                    await p.Step("set-minimum-700", () => SetMin(p.Presenter, axis, 700));
                    if (minimized) await p.Step("restore", () => p.Presenter.Restore());
                    await p.Step("relax-minimum-200", () => SetMin(p.Presenter, axis, 200));
                    await p.Step("clear-minimum", () => SetMin(p.Presenter, axis, null));
                });
                await Case($"{axis}-{(minimized ? "minimized" : "restored")}-maximum", async p =>
                {
                    if (minimized) await p.Step("minimize", () => p.Presenter.Minimize());
                    await p.Step("set-maximum-300", () => SetMax(p.Presenter, axis, 300));
                    if (minimized) await p.Step("restore", () => p.Presenter.Restore());
                    await p.Step("relax-maximum-900", () => SetMax(p.Presenter, axis, 900));
                    await p.Step("clear-maximum", () => SetMax(p.Presenter, axis, null));
                });
            }
        }

        await Case("minimized-both-minima", async p =>
        {
            await p.Step("minimize", () => p.Presenter.Minimize());
            await p.Step("min-width-700", () => p.Presenter.PreferredMinimumWidth = 700);
            await p.Step("min-height-600", () => p.Presenter.PreferredMinimumHeight = 600);
            await p.Step("restore", () => p.Presenter.Restore());
        });
        await Case("minimized-clear-before-restore", async p =>
        {
            await p.Step("minimize", () => p.Presenter.Minimize());
            await p.Step("min-width-700", () => p.Presenter.PreferredMinimumWidth = 700);
            await p.Step("clear-min-width", () => p.Presenter.PreferredMinimumWidth = null);
            await p.Step("restore", () => p.Presenter.Restore());
        });
        foreach (var maxFirst in new[] { false, true })
        {
            await Case("conflict-" + (maxFirst ? "max-first" : "min-first"), async p =>
            {
                if (maxFirst)
                {
                    await p.Step("max-width-300", () => p.Presenter.PreferredMaximumWidth = 300);
                    await p.Step("min-width-700", () => p.Presenter.PreferredMinimumWidth = 700);
                }
                else
                {
                    await p.Step("min-width-700", () => p.Presenter.PreferredMinimumWidth = 700);
                    await p.Step("max-width-300", () => p.Presenter.PreferredMaximumWidth = 300);
                }
                await p.Step("repeat-max-width-300", () => p.Presenter.PreferredMaximumWidth = 300);
                await p.Step("resize-500-400", () => p.App.Resize(new SizeInt32(500, 400)));
            });
        }
        await Case("equal-width-limits", async p =>
        {
            await p.Step("min-width-600", () => p.Presenter.PreferredMinimumWidth = 600);
            await p.Step("max-width-600", () => p.Presenter.PreferredMaximumWidth = 600);
            await p.Step("resize-900-400", () => p.App.Resize(new SizeInt32(900, 400)));
            await p.Step("resize-400-400", () => p.App.Resize(new SizeInt32(400, 400)));
        });
        await Case("zero-presenter-maximum", async p =>
        {
            await p.Step("max-width-zero", () => p.Presenter.PreferredMaximumWidth = 0);
            await p.Step("max-height-zero", () => p.Presenter.PreferredMaximumHeight = 0);
            await p.Step("resize-700-600", () => p.App.Resize(new SizeInt32(700, 600)));
        });
        foreach (var axis in new[] { "width", "height" })
        {
            foreach (var before in new[] { false, true })
            {
                await Case($"{axis}-maximum-{(before ? "before" : "while")}-maximized", async p =>
                {
                    if (before) await p.Step("set-maximum-300", () => SetMax(p.Presenter, axis, 300));
                    await p.Step("maximize", () => p.Presenter.Maximize());
                    if (!before) await p.Step("set-maximum-300", () => SetMax(p.Presenter, axis, 300));
                    await p.Step("restore", () => p.Presenter.Restore());
                });
            }
        }
        await Case("minimum-while-maximized", async p =>
        {
            await p.Step("maximize", () => p.Presenter.Maximize());
            await p.Step("min-width-700", () => p.Presenter.PreferredMinimumWidth = 700);
            await p.Step("restore", () => p.Presenter.Restore());
        });
        await Case("maximum-clear-while-maximized", async p =>
        {
            await p.Step("maximize", () => p.Presenter.Maximize());
            await p.Step("max-width-300", () => p.Presenter.PreferredMaximumWidth = 300);
            await p.Step("clear-max-width", () => p.Presenter.PreferredMaximumWidth = null);
            await p.Step("restore", () => p.Presenter.Restore());
            await p.Step("maximize-again", () => p.Presenter.Maximize());
        });
        await Case("resize-disabled", async p =>
        {
            await p.Step("disable-user-resizing", () => p.Presenter.IsResizable = false);
            await p.Step("min-width-700", () => p.Presenter.PreferredMinimumWidth = 700);
            await p.Step("app-resize-400-400", () => p.App.Resize(new SizeInt32(400, 400)));
        });
        await Case("client-and-native-resize", async p =>
        {
            await p.Step("min-width-700", () => p.Presenter.PreferredMinimumWidth = 700);
            await p.Step("resize-client-200-300", () => p.App.ResizeClient(new SizeInt32(200, 300)));
            await p.Step("native-resize-400-400", () =>
                Check(SetWindowPos(p.Hwnd, IntPtr.Zero, 0, 0, 400, 400, 0x16), "SetWindowPos"));
        });
    }

    static void SetMin(OverlappedPresenter presenter, string axis, int? value)
    {
        if (axis == "width") presenter.PreferredMinimumWidth = value;
        else presenter.PreferredMinimumHeight = value;
    }

    static void SetMax(OverlappedPresenter presenter, string axis, int? value)
    {
        if (axis == "width") presenter.PreferredMaximumWidth = value;
        else presenter.PreferredMaximumHeight = value;
    }

    static async Task Case(string name, Func<Probe, Task> run)
    {
        var window = new Window { Title = "Constraint probe: " + name, Content = new Grid() };
        activeTestWindow = window;
        try
        {
            var p = new Probe(name, window);
            window.Activate();
            await Task.Delay(200);
            p.App.MoveAndResize(new RectInt32(100, 100, 500, 400));
            await Task.Delay(200);
            p.Snapshot("baseline", "settled");
            await run(p);
            completed++;
        }
        finally
        {
            window.Close();
            activeTestWindow = null;
        }
        await Task.Delay(100);
    }

    class Probe
    {
        public readonly string Name;
        public readonly Window Window;
        public readonly AppWindow App;
        public readonly OverlappedPresenter Presenter;
        public readonly IntPtr Hwnd;
        int events;

        public Probe(string name, Window window)
        {
            Name = name;
            Window = window;
            App = window.AppWindow;
            Presenter = (OverlappedPresenter)App.Presenter;
            Hwnd = WindowNative.GetWindowHandle(window);
            window.SizeChanged += (_, args) => { events++; };
        }

        public async Task Step(string action, Action change)
        {
            change();
            Snapshot(action, "immediate");
            await Task.Delay(250);
            Snapshot(action, "settled");
        }

        public void Snapshot(string action, string timing)
        {
            var placement = new Placement { length = (uint)Marshal.SizeOf<Placement>() };
            Check(GetWindowPlacement(Hwnd, ref placement), "GetWindowPlacement");
            Check(GetWindowRect(Hwnd, out var outer), "GetWindowRect");
            Check(GetClientRect(Hwnd, out var client), "GetClientRect");
            var dpi = GetDpiForWindow(Hwnd);
            if (dpi == 0) throw new InvalidOperationException("GetDpiForWindow returned zero");
            var appSize = App.Size;
            var appClient = App.ClientSize;
            Record(new
            {
                kind = "snapshot", name = Name, action, timing,
                state = Presenter.State.ToString(),
                iconic = IsIconic(Hwnd), zoomed = IsZoomed(Hwnd), visible = IsWindowVisible(Hwnd),
                outer = RectData(outer), client = RectData(client),
                normal = RectData(placement.normal), showCmd = placement.showCmd,
                placementFlags = placement.flags,
                appOuter = new { width = appSize.Width, height = appSize.Height },
                appClient = new { width = appClient.Width, height = appClient.Height },
                dpi, sizeEvents = events,
                minWidth = Presenter.PreferredMinimumWidth, minHeight = Presenter.PreferredMinimumHeight,
                maxWidth = Presenter.PreferredMaximumWidth, maxHeight = Presenter.PreferredMaximumHeight,
                windowSize = new[] { "Width", "Height", "MinWidth", "MinHeight", "MaxWidth", "MaxHeight" }
                    .ToDictionary(n => n, n => ReadOptionalProperty(Window, n))
            });
        }
    }

    static object ReadOptionalProperty(Window window, string name)
    {
        var property = typeof(Window).GetProperty(name);
        if (property == null) return new { available = false };
        try { return new { available = true, value = property.GetValue(window)?.ToString() }; }
        catch (TargetInvocationException ex)
        {
            return new { available = true, error = ex.InnerException?.ToString() ?? ex.ToString() };
        }
    }

    static object RectData(Rect rect) => new
    {
        x = rect.left, y = rect.top, width = rect.right - rect.left, height = rect.bottom - rect.top
    };
    static void Record(object value) => File.AppendAllText(output, JsonSerializer.Serialize(value) + Environment.NewLine);
    static void Check(bool result, string api)
    {
        if (!result) throw new Win32Exception(Marshal.GetLastWin32Error(), api);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int x, y; }
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int left, top, right, bottom; }
    [StructLayout(LayoutKind.Sequential)]
    struct Placement
    {
        public uint length, flags, showCmd;
        public Point minimum, maximum;
        public Rect normal;
    }
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetWindowPlacement(IntPtr hwnd, ref Placement placement);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}

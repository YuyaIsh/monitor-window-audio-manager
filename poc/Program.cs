using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using NAudio.CoreAudioApi;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

internal static class Probe
{
    private sealed record PathReading(string Target, string Route, int Width, int Height, int X, int Y);

    private static readonly byte[] IdentityKey =
        Environment.GetEnvironmentVariable("P0_PRIVATE_IDENTITY_KEY") is { Length: > 0 } key
            ? Encoding.UTF8.GetBytes(key)
            : RandomNumberGenerator.GetBytes(32);

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["snapshot"])
            {
                Print(ReadDisplays());
                ReadAudio();
            }
            else if (args is ["audio-watch"])
            {
                WatchAudio();
            }
            else if (args is ["check"])
            {
                PathReading baseline = new("A", "HDMI/1", 1920, 1080, 0, 0);
                Require(Compare([baseline], [baseline with { Width = 1280 }]) == "mode or position changed");
                Require(Compare([baseline], []) == "active routes changed");
                Require(Compare([baseline], [baseline with { Route = "HDMI/2" }]) == "active routes changed");
                Console.WriteLine("Synthetic resolution, removal, and HDMI route checks passed.");
            }
            else if (args is ["watch"] or ["placement"] or ["watch-secondary"])
            {
                Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                using var window = new TestWindow(args[0]);
                Application.Run(window);
                return window.ExitCode;
            }
            else
            {
                Console.Error.WriteLine("Use snapshot, audio-watch, check, watch, watch-secondary, or placement.");
                return 2;
            }
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Probe failed ({error.GetType().Name}, HRESULT 0x{error.HResult:X8}).");
            return 1;
        }
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("PoC assertion failed.");
    }

    private static unsafe PathReading[] ReadDisplays()
    {
        const QUERY_DISPLAY_CONFIG_FLAGS flags = QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            WIN32_ERROR result = PInvoke.GetDisplayConfigBufferSizes(flags, out uint pathCount, out uint modeCount);
            Check(result);
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            fixed (DISPLAYCONFIG_PATH_INFO* pathArray = paths)
            fixed (DISPLAYCONFIG_MODE_INFO* modeArray = modes)
                result = PInvoke.QueryDisplayConfig(flags, &pathCount, pathArray, &modeCount, modeArray, null);

            if (result == WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER)
                continue;
            Check(result);

            var readings = new List<PathReading>();
            foreach (var path in paths.Take((int)pathCount))
            {
                var name = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                        size = (uint)sizeof(DISPLAYCONFIG_TARGET_DEVICE_NAME),
                        adapterId = path.targetInfo.adapterId,
                        id = path.targetInfo.id
                    }
                };
                Check((WIN32_ERROR)PInvoke.DisplayConfigGetDeviceInfo(&name.header));
                string devicePath = name.monitorDevicePath.ToString();
                string target = devicePath.Length == 0 ? "unknown" :
                    Convert.ToHexString(HMACSHA256.HashData(IdentityKey, Encoding.Unicode.GetBytes(devicePath)))[..16];
                var adapter = path.targetInfo.adapterId;
                string route = $"{path.targetInfo.outputTechnology}/{adapter.HighPart:X8}{adapter.LowPart:X8}/{path.sourceInfo.id}/{path.targetInfo.id}/{name.connectorInstance}";
                uint index = path.sourceInfo.Anonymous.modeInfoIdx;
                Require(index < modeCount);
                var mode = modes[index].Anonymous.sourceMode;
                readings.Add(new(target, route, (int)mode.width, (int)mode.height, mode.position.x, mode.position.y));
            }
            return readings.OrderBy(path => path.Route, StringComparer.Ordinal).ToArray();
        }
        throw new Win32Exception((int)WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER);
    }

    private static void Check(WIN32_ERROR result)
    {
        if (result != WIN32_ERROR.ERROR_SUCCESS)
            throw new Win32Exception((int)result);
    }

    private static string Compare(PathReading[] previous, PathReading[] current)
    {
        if (!previous.Select(path => (path.Target, path.Route)).SequenceEqual(current.Select(path => (path.Target, path.Route))))
            return "active routes changed";

        return previous.SequenceEqual(current) ? "unchanged" : "mode or position changed";
    }

    private static void Print(PathReading[] readings)
    {
        Console.WriteLine($"Active paths: {readings.Length}");
        for (int index = 0; index < readings.Length; index++)
        {
            var path = readings[index];
            string technology = path.Route.Split('/')[0];
            Console.WriteLine($"  [{index + 1}] {technology} {path.Width}x{path.Height} at ({path.X},{path.Y})"
                + (Environment.GetEnvironmentVariable("P0_PRIVATE_IDENTITY_KEY") is null ? "" : $" private tag={path.Target}"));
        }
    }

    private static readonly (DataFlow Flow, Role Role)[] AudioRoles =
    [
        (DataFlow.Render, Role.Console),
        (DataFlow.Render, Role.Multimedia),
        (DataFlow.Render, Role.Communications),
        (DataFlow.Capture, Role.Console),
        (DataFlow.Capture, Role.Multimedia),
        (DataFlow.Capture, Role.Communications)
    ];

    private static string[] ReadAudioRoles(MMDeviceEnumerator enumerator)
    {
        return AudioRoles.Select(pair =>
        {
            using var device = enumerator.GetDefaultAudioEndpoint(pair.Flow, pair.Role);
            return device.ID;
        }).ToArray();
    }

    private static void ReadAudio()
    {
        using var enumerator = new MMDeviceEnumerator();
        var endpoints = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        Console.WriteLine($"Active render endpoints: {endpoints.Count}");
        string[] values = ReadAudioRoles(enumerator);
        foreach (var flow in new[] { DataFlow.Render, DataFlow.Capture })
        {
            var ids = new List<string>();
            foreach (int index in Enumerable.Range(0, AudioRoles.Length).Where(i => AudioRoles[i].Flow == flow))
            {
                int alias = ids.IndexOf(values[index]);
                if (alias < 0)
                {
                    alias = ids.Count;
                    ids.Add(values[index]);
                }
                Console.WriteLine($"{flow}/{AudioRoles[index].Role}: local alias {alias + 1}");
            }
        }
    }

    private static void WatchAudio()
    {
        using var enumerator = new MMDeviceEnumerator();
        string[] baseline = ReadAudioRoles(enumerator);
        string[] previous = baseline;
        bool[] changed = new bool[baseline.Length];

        Console.WriteLine("Captured all six audio role defaults in memory. Watching for 30 seconds.");
        for (int sample = 1; sample <= 60; sample++)
        {
            Thread.Sleep(500);
            string[] current = ReadAudioRoles(enumerator);
            for (int index = 0; index < current.Length; index++)
            {
                if (StringComparer.Ordinal.Equals(current[index], previous[index]))
                    continue;

                changed[index] = true;
                var role = AudioRoles[index];
                bool atBaseline = StringComparer.Ordinal.Equals(current[index], baseline[index]);
                Console.WriteLine($"Sample {sample}: {role.Flow}/{role.Role} {(atBaseline ? "returned to baseline" : "changed away from baseline")}");
            }

            previous = current;
        }

        for (int index = 0; index < previous.Length; index++)
        {
            var role = AudioRoles[index];
            bool atBaseline = StringComparer.Ordinal.Equals(previous[index], baseline[index]);
            Console.WriteLine($"{role.Flow}/{role.Role}: sampled change={changed[index]}, final baseline match={atBaseline}");
        }
    }

    private sealed class TestWindow : Form
    {
        private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
        private readonly string mode;
        private readonly System.Diagnostics.Stopwatch elapsed = new();
        private PathReading[] previous = [];
        private WINDOWPLACEMENT saved;
        private RECT originalRect;
        private RECT previousRect;
        private Screen targetScreen = null!;
        private int startupSamples;
        private int restoreSamples;
        private int displayMessages;
        private int deviceMessages;

        public int ExitCode { get; private set; }

        public TestWindow(string mode)
        {
            this.mode = mode;
            Text = "P0 disposable window";
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            targetScreen = mode == "watch-secondary"
                ? Screen.AllScreens.FirstOrDefault(screen => !screen.Primary)
                    ?? throw new InvalidOperationException("A secondary screen is required.")
                : Screen.PrimaryScreen!;
            Bounds = new Rectangle(targetScreen.WorkingArea.X + 48, targetScreen.WorkingArea.Y + 48, 320, 220);
            KeyPreview = true;
            KeyDown += (_, key) =>
            {
                if (key.KeyCode == Keys.R && startupSamples == 3 && restoreSamples == 0)
                    Guard(() =>
                    {
                        if (ReadRect().Equals(originalRect))
                        {
                            Console.WriteLine("Restore not tested: window already at baseline.");
                            return;
                        }
                        Restore();
                        VerifyBaseline("Immediate restore");
                        restoreSamples = 3;
                    });
            };
            timer.Tick += (_, _) => Guard(Sample);
            FormClosed += (_, _) => timer.Dispose();
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Guard(() =>
            {
                elapsed.Start();
                previous = ReadDisplays();
                Print(previous);
                saved.length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>();
                var hwnd = new HWND(Handle);
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063))
                    throw new PlatformNotSupportedException("Per-monitor V2 requires Windows 10 build 15063 or later.");
                bool perMonitorV2 = PInvoke.AreDpiAwarenessContextsEqual(
                    PInvoke.GetWindowDpiAwarenessContext(hwnd),
                    // WinUser.h defines DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 as -4.
                    new Windows.Win32.UI.HiDpi.DPI_AWARENESS_CONTEXT(-4));
                Console.WriteLine($"Window DPI: {PInvoke.GetDpiForWindow(hwnd)}; PerMonitorV2={perMonitorV2}");
                Require(perMonitorV2);
                if (!PInvoke.GetWindowPlacement(hwnd, ref saved))
                    throw new Win32Exception();
                originalRect = ReadRect();
                if (mode == "placement")
                {
                    Location += new Size(80, 64);
                    var displaced = ReadRect();
                    Require(!originalRect.Equals(displaced));
                    Restore();
                    VerifyBaseline("Immediate restore");
                    Console.WriteLine("Disposable window moved and returned to its exact original rectangle.");
                    BeginInvoke(Close);
                    return;
                }
                previousRect = originalRect;
                Console.WriteLine($"Saved disposable window at {FormatRect(originalRect)}.");
                VerifyBaseline("Initial placement");
                timer.Start();
            });
        }

        protected override unsafe void WndProc(ref Message message)
        {
            if (message.Msg is 0x0046 or 0x0047 && message.LParam != 0)
            {
                WINDOWPOS position = *(WINDOWPOS*)message.LParam;
                string phase = message.Msg == 0x0046 ? "WM_WINDOWPOSCHANGING" : "WM_WINDOWPOSCHANGED";
                Console.WriteLine($"+{elapsed.Elapsed.TotalSeconds:F3}s: {phase} x={position.x} y={position.y} width={position.cx} height={position.cy} flags=0x{(uint)position.flags:X} cross-thread={PInvoke.InSendMessageEx(null) != 0}");
            }
            if (message.Msg == 0x02E0 && message.LParam != 0)
                Console.WriteLine($"+{elapsed.Elapsed.TotalSeconds:F3}s: WM_DPICHANGED suggested={FormatRect(*(RECT*)message.LParam)}");
            if (message.Msg == 0x007E) // WM_DISPLAYCHANGE
                displayMessages++;
            if (message.Msg == 0x0219) // WM_DEVICECHANGE
                deviceMessages++;
            base.WndProc(ref message);
        }

        private RECT ReadRect()
        {
            if (!PInvoke.GetWindowRect(new HWND(Handle), out var rectangle))
                throw new Win32Exception();
            return rectangle;
        }

        private void Restore()
        {
            var before = ReadRect();
            if (!PInvoke.SetWindowPlacement(new HWND(Handle), in saved))
                throw new Win32Exception();
            Console.WriteLine($"Placement: {FormatRect(before)} -> {FormatRect(ReadRect())}");
        }

        private void VerifyBaseline(string phase)
        {
            var rectangle = ReadRect();
            bool edgesMatch = originalRect.Equals(rectangle);
            bool targetMatch = Screen.FromHandle(Handle).Equals(targetScreen)
                && targetScreen.Bounds.Contains(Rectangle.FromLTRB(rectangle.left, rectangle.top, rectangle.right, rectangle.bottom));
            bool normal = WindowState == FormWindowState.Normal && Visible;
            Console.WriteLine($"{phase}: edges match={edgesMatch}, target match={targetMatch}, visible normal={normal}");
            Require(edgesMatch && targetMatch && normal);
        }

        private static string FormatRect(RECT rect) =>
            $"({rect.left},{rect.top})-({rect.right},{rect.bottom})";

        private void Sample()
        {
            var current = ReadDisplays();
            string change = Compare(previous, current);
            if (change != "unchanged" || displayMessages != 0 || deviceMessages != 0)
            {
                Console.WriteLine($"+{elapsed.Elapsed.TotalSeconds:F0}s: {change}, WM_DISPLAYCHANGE={displayMessages}, WM_DEVICECHANGE={deviceMessages}");
                Print(current);
            }
            var rectangle = ReadRect();
            if (!rectangle.Equals(previousRect))
                Console.WriteLine($"+{elapsed.Elapsed.TotalSeconds:F0}s: window moved {FormatRect(previousRect)} -> {FormatRect(rectangle)}");
            if (startupSamples < 3)
            {
                VerifyBaseline("Startup sample");
                if (++startupSamples == 3)
                    Console.WriteLine("Startup placement stable. Press R after a deliberate displacement to verify restoration.");
            }
            if (restoreSamples > 0)
            {
                VerifyBaseline("Settling sample");
                if (--restoreSamples == 0)
                    Console.WriteLine("Exact restoration verified after settling.");
            }
            previousRect = rectangle;
            previous = current;
            displayMessages = 0;
            deviceMessages = 0;
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(90))
            {
                Console.WriteLine("Watch complete (90 seconds).");
                Close();
            }
        }

        private void Guard(Action run)
        {
            try
            {
                run();
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"Window probe failed ({error.GetType().Name}, HRESULT 0x{error.HResult:X8}).");
                ExitCode = 1;
                BeginInvoke(Close);
            }
        }
    }
}

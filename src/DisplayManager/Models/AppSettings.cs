namespace DisplayManager.Models;

internal sealed record AppSettings(
    int SchemaVersion, bool LaunchAtStartup, MonitorConfiguration[] MonitorConfigurations)
{
    internal const int CurrentSchemaVersion = 1;
}

internal sealed record MonitorConfiguration(
    Guid Id, string Name, Monitor[] Monitors, AudioSettings? AudioSettings,
    Guid? DefaultLayoutId, WindowLayout[] WindowLayouts);

internal sealed record Monitor(
    string DeviceId, string Name, int X, int Y, int Width, int Height,
    MonitorRotation Rotation, bool IsPrimary, int Dpi);

internal enum MonitorRotation
{
    Identity,
    Rotate90,
    Rotate180,
    Rotate270
}

internal sealed record AudioSettings(string DeviceId, string DeviceName);

internal sealed record WindowLayout(
    Guid Id, string Name, MonitorWorkArea[] MonitorWorkAreas, WindowPlacement[] Windows);

internal sealed record MonitorWorkArea(
    string MonitorDeviceId, int X, int Y, int Width, int Height, int Dpi);

internal sealed record WindowPlacement(
    string AppIdentity, string WindowClass, string WindowTitle, string MonitorDeviceId,
    int X, int Y, int Width, int Height, WindowState State);

internal enum WindowState
{
    Normal,
    Maximized,
    Minimized
}

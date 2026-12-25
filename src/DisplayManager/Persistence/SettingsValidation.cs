using System.IO;
using DisplayManager.Models;

namespace DisplayManager.Persistence;

internal static class SettingsValidation
{
    internal static void Validate(AppSettings settings)
    {
        if (settings.SchemaVersion != AppSettings.CurrentSchemaVersion)
            throw new UnsupportedSettingsSchemaException();

        var configurationIds = new HashSet<Guid>();
        var layoutIds = new HashSet<Guid>();
        foreach (var configuration in RequireArray(settings.MonitorConfigurations))
        {
            if (configuration.Id == Guid.Empty || !configurationIds.Add(configuration.Id) ||
                string.IsNullOrWhiteSpace(configuration.Name))
                throw new InvalidDataException("Invalid monitor configuration.");

            var monitorIds = new HashSet<string>(StringComparer.Ordinal);
            var primaryCount = 0;
            foreach (var monitor in RequireArray(configuration.Monitors))
            {
                if (string.IsNullOrWhiteSpace(monitor.DeviceId) || !monitorIds.Add(monitor.DeviceId) ||
                    monitor.Name is null || !Enum.IsDefined(monitor.Rotation) || monitor.Dpi <= 0 ||
                    !ValidBounds(monitor.X, monitor.Y, monitor.Width, monitor.Height))
                    throw new InvalidDataException("Invalid monitor.");

                if (monitor.IsPrimary)
                    primaryCount++;
            }

            if (primaryCount != 1)
                throw new InvalidDataException("A monitor configuration must have one primary monitor.");

            if (configuration.AudioSettings is { } audio &&
                (string.IsNullOrWhiteSpace(audio.DeviceId) || audio.DeviceName is null))
                throw new InvalidDataException("Invalid audio endpoint.");

            var layouts = RequireArray(configuration.WindowLayouts);
            if (layouts.Length == 0 ? configuration.DefaultLayoutId is not null :
                !layouts.Any(layout => layout.Id == configuration.DefaultLayoutId))
                throw new InvalidDataException("The default layout must belong to its configuration.");

            foreach (var layout in layouts)
            {
                if (layout.Id == Guid.Empty || !layoutIds.Add(layout.Id) ||
                    string.IsNullOrWhiteSpace(layout.Name))
                    throw new InvalidDataException("Invalid window layout.");

                ValidateLayout(layout, monitorIds);
            }
        }
    }

    private static void ValidateLayout(WindowLayout layout, HashSet<string> monitorIds)
    {
        var workAreaIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var area in RequireArray(layout.MonitorWorkAreas))
        {
            if (!monitorIds.Contains(area.MonitorDeviceId) || !workAreaIds.Add(area.MonitorDeviceId) ||
                area.Dpi <= 0 || !ValidBounds(area.X, area.Y, area.Width, area.Height))
                throw new InvalidDataException("Invalid monitor work area.");
        }

        foreach (var window in RequireArray(layout.Windows))
        {
            if (string.IsNullOrWhiteSpace(window.AppIdentity) ||
                string.IsNullOrWhiteSpace(window.WindowClass) || window.WindowTitle is null ||
                !workAreaIds.Contains(window.MonitorDeviceId) || !Enum.IsDefined(window.State) ||
                !ValidBounds(window.X, window.Y, window.Width, window.Height))
                throw new InvalidDataException("Invalid window placement.");
        }
    }

    private static T[] RequireArray<T>(T[]? items) where T : class =>
        items is not null && Array.IndexOf(items, null) < 0
            ? items
            : throw new InvalidDataException("A required settings array or item is null.");

    // Negative positions are valid on the desktop and in saved placements.
    private static bool ValidBounds(int x, int y, int width, int height) =>
        width > 0 && height > 0 && (long)x + width <= int.MaxValue && (long)y + height <= int.MaxValue;
}

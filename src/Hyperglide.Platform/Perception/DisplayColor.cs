using Windows.Win32.Devices.Display;
namespace Hyperglide.Platform;

/// <summary>Whether a monitor composes in HDR, and how bright white is there.</summary>
internal readonly record struct DisplayColor(bool Hdr, double SdrWhite)
{
    public static readonly DisplayColor Standard = new(false, 1);

    public static unsafe DisplayColor Of(string deviceName)
    {
        const QUERY_DISPLAY_CONFIG_FLAGS active = QUERY_DISPLAY_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS;
        if (PInvoke.GetDisplayConfigBufferSizes(active, out uint pathCount, out uint modeCount) != WIN32_ERROR.ERROR_SUCCESS) return Standard;
        var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
        var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
        if (PInvoke.QueryDisplayConfig(active, ref pathCount, paths, ref modeCount, modes) != WIN32_ERROR.ERROR_SUCCESS) return Standard;
        foreach (var path in paths.AsSpan(0, (int)pathCount))
        {
            DISPLAYCONFIG_SOURCE_DEVICE_NAME source = default;
            source.header = new() { type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, size = (uint)sizeof(DISPLAYCONFIG_SOURCE_DEVICE_NAME), adapterId = path.sourceInfo.adapterId, id = path.sourceInfo.id };
            if (PInvoke.DisplayConfigGetDeviceInfo(&source.header) != 0 || source.viewGdiDeviceName.ToString() != deviceName) continue;

            DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO color = default;
            color.header = new() { type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO, size = (uint)sizeof(DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO), adapterId = path.targetInfo.adapterId, id = path.targetInfo.id };
            if (PInvoke.DisplayConfigGetDeviceInfo(&color.header) != 0 || (color.Anonymous.value & 2) == 0) return Standard;

            DISPLAYCONFIG_SDR_WHITE_LEVEL white = default;
            white.header = new() { type = DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL, size = (uint)sizeof(DISPLAYCONFIG_SDR_WHITE_LEVEL), adapterId = path.targetInfo.adapterId, id = path.targetInfo.id };
            double level = PInvoke.DisplayConfigGetDeviceInfo(&white.header) == 0 && white.SDRWhiteLevel > 0 ? white.SDRWhiteLevel / 1000.0 : 1;
            return new(true, level);
        }
        return Standard;
    }

    /// <summary>scRGB half floats → sRGB bytes. The desktop's white becomes 255; HDR highlights above it clip.</summary>
    public static byte[] ToneTable(double sdrWhite)
    {
        var table = new byte[65536];
        for (int i = 0; i < table.Length; i++)
        {
            double v = (double)BitConverter.UInt16BitsToHalf((ushort)i) / sdrWhite;
            if (double.IsNaN(v) || v <= 0) continue;
            v = v >= 1 ? 1 : v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055;
            table[i] = (byte)Math.Round(v * 255);
        }
        return table;
    }
}

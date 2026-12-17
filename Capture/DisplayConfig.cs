using System.Runtime.InteropServices;

namespace DeskCast.Capture;

/// <summary>
///     Reads what the Windows display configuration knows about a monitor: its friendly name and, with HDR on,
///     the SDR white level. Desktop Duplication hands an HDR desktop over as linear scRGB (1.0 = 80 nits), and
///     ordinary SDR content sits at the user's "SDR content brightness", not at 1.0. Dividing by that level
///     brings the desktop back to what the user sees.
/// </summary>
internal static class DisplayConfig
{
    private const uint QdcOnlyActivePaths = 0x2;
    private const int GetSourceName = 1;
    private const int GetTargetName = 2;
    private const int GetSdrWhiteLevel = 11;

    public sealed record MonitorDetails(string FriendlyName, double SdrWhiteScale);

    /// <summary>Details for the GDI device name of an output (like <c>\\.\DISPLAY1</c>); null when unknown.</summary>
    public static MonitorDetails? For(string gdiDeviceName)
    {
        try
        {
            if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out var nPaths, out var nModes) != 0) return null;
            var paths = new PathInfo[nPaths];
            var modes = new ModeInfo[nModes];
            if (QueryDisplayConfig(QdcOnlyActivePaths, ref nPaths, paths, ref nModes, modes, IntPtr.Zero) != 0) return null;

            for (var i = 0; i < nPaths; i++)
            {
                var p = paths[i];
                var source = new SourceDeviceName
                {
                    Header = new Header { Type = GetSourceName, Size = Marshal.SizeOf<SourceDeviceName>(), AdapterLow = p.SourceAdapterLow, AdapterHigh = p.SourceAdapterHigh, Id = p.SourceId }
                };
                if (DisplayConfigGetDeviceInfo(ref source) != 0) continue;
                if (!string.Equals(source.ViewGdiDeviceName, gdiDeviceName, StringComparison.OrdinalIgnoreCase)) continue;

                var name = "";
                var target = new TargetDeviceName
                {
                    Header = new Header { Type = GetTargetName, Size = Marshal.SizeOf<TargetDeviceName>(), AdapterLow = p.TargetAdapterLow, AdapterHigh = p.TargetAdapterHigh, Id = p.TargetId }
                };
                if (DisplayConfigGetDeviceInfo(ref target) == 0) name = target.MonitorFriendlyDeviceName ?? "";

                var white = 1.0;
                var sdr = new SdrWhiteLevel
                {
                    Header = new Header { Type = GetSdrWhiteLevel, Size = Marshal.SizeOf<SdrWhiteLevel>(), AdapterLow = p.TargetAdapterLow, AdapterHigh = p.TargetAdapterHigh, Id = p.TargetId }
                };
                if (DisplayConfigGetDeviceInfo(ref sdr) == 0 && sdr.Level >= 1000) white = sdr.Level / 1000.0;
                return new MonitorDetails(name, white);
            }
        }
        catch (Exception)
        {
            // older Windows without these queries: fall back below
        }

        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo
    {
        public uint SourceAdapterLow;
        public int SourceAdapterHigh;
        public uint SourceId;
        public uint SourceModeInfoIdx;
        public uint SourceStatusFlags;
        public uint TargetAdapterLow;
        public int TargetAdapterHigh;
        public uint TargetId;
        public uint TargetModeInfoIdx;
        public int OutputTechnology;
        public int Rotation;
        public int Scaling;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public int ScanLineOrdering;
        public int TargetAvailable;
        public uint TargetStatusFlags;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct ModeInfo
    {
        public int InfoType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public int Type;
        public int Size;
        public uint AdapterLow;
        public int AdapterHigh;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceDeviceName
    {
        public Header Header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string ViewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetDeviceName
    {
        public Header Header;
        public uint Flags;
        public int OutputTechnology;
        public ushort EdidManufactureId;
        public ushort EdidProductCodeId;
        public uint ConnectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string MonitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string MonitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SdrWhiteLevel
    {
        public Header Header;
        public uint Level;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out int numPaths, out int numModes);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref int numPaths, [Out] PathInfo[] paths, ref int numModes,
        [Out] ModeInfo[] modes, IntPtr topologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref SourceDeviceName info);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref TargetDeviceName info);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref SdrWhiteLevel info);
}

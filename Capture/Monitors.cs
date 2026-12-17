using Vortice.DXGI;

namespace DeskCast.Capture;

/// <summary>One monitor as Desktop Duplication sees it. Bounds are physical pixels on the virtual desktop.</summary>
public sealed record MonitorInfo(int Number, string DeviceName, string FriendlyName, Rectangle Bounds)
{
    public bool Primary => Bounds.X == 0 && Bounds.Y == 0;

    public string Label
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(FriendlyName) ? "Display" : FriendlyName;
            return $"{Number}  ·  {name}  ·  {Bounds.Width} × {Bounds.Height}{(Primary ? "  ·  primary" : "")}";
        }
    }
}

public static class Monitors
{
    /// <summary>All monitors attached to the desktop, in adapter/output order.</summary>
    public static List<MonitorInfo> All()
    {
        var list = new List<MonitorInfo>();
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
            {
                using (adapter)
                {
                    for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                    {
                        using (output)
                        {
                            var d = output.Description;
                            if (!d.AttachedToDesktop) continue;
                            var r = d.DesktopCoordinates;
                            var bounds = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                            if (list.Any(m => m.DeviceName == d.DeviceName)) continue;
                            var friendly = DisplayConfig.For(d.DeviceName)?.FriendlyName ?? "";
                            list.Add(new MonitorInfo(list.Count + 1, d.DeviceName, friendly, bounds));
                        }
                    }
                }
            }
        }
        catch (Exception)
        {
            // no DXGI (remote session without a GPU): fall back to what WinForms knows
        }

        if (list.Count == 0)
            foreach (var s in Screen.AllScreens)
                list.Add(new MonitorInfo(list.Count + 1, s.DeviceName, "", s.Bounds));
        return list;
    }

    /// <summary>The monitor that holds most of <paramref name="r"/>; the first one when none does.</summary>
    public static MonitorInfo? Containing(IReadOnlyList<MonitorInfo> monitors, Rectangle r)
    {
        MonitorInfo? best = null;
        long bestArea = -1;
        foreach (var m in monitors)
        {
            var i = Rectangle.Intersect(m.Bounds, r);
            long area = i.IsEmpty ? 0 : (long)i.Width * i.Height;
            if (area > bestArea)
            {
                best = m;
                bestArea = area;
            }
        }

        return bestArea > 0 ? best : monitors.FirstOrDefault();
    }
}

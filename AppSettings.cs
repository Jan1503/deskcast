using System.Text.Json;
using System.Text.Json.Serialization;
using DeskCast.Capture;
using PixPlane;

namespace DeskCast;

public enum SourceKind
{
    Monitor,
    Area,
    Window
}

/// <summary>One receiver on the wall: a 256×128 panel (bit planes) or a verpixeld receiver (plain RGB, any size).</summary>
public sealed class WallPanel
{
    public const int PanelWidth = 256;
    public const int PanelHeight = 128;

    public string Name { get; set; } = "";
    public string Host { get; set; } = "";
    public int Port { get; set; } = 7777;
    public int X { get; set; }
    public int Y { get; set; }

    /// <summary>Size the receiver reports; 0 = a 256×128 panel.</summary>
    public int Width { get; set; }

    public int Height { get; set; }

    /// <summary>Plain RGB frames (a verpixeld receiver) instead of panel bit planes.</summary>
    public bool Rgb { get; set; }

    public bool Enabled { get; set; } = true;

    [JsonIgnore] public int PixelWidth => Width > 0 ? Width : PanelWidth;
    [JsonIgnore] public int PixelHeight => Height > 0 ? Height : PanelHeight;
    [JsonIgnore] public Rectangle Bounds => new(X, Y, PixelWidth, PixelHeight);
    [JsonIgnore] public string Label => string.IsNullOrWhiteSpace(Name) ? Host : Name;

    public WallPanel Clone() => (WallPanel)MemberwiseClone();
}

/// <summary>What DeskCast remembers between runs (%APPDATA%\DeskCast\settings.json).</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(), new RectangleConverter() }
    };

    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeskCast");

    /// <summary>Where the settings live; <c>--config</c> points it elsewhere.</summary>
    public static string FilePath { get; set; } = Path.Combine(Folder, "settings.json");

    // ---- source ----
    public SourceKind Source { get; set; } = SourceKind.Monitor;
    public string MonitorDevice { get; set; } = "";

    /// <summary>The area on the virtual desktop, physical pixels.</summary>
    public Rectangle Area { get; set; }

    public bool ShowAreaFrame { get; set; } = true;
    public string WindowTitle { get; set; } = "";
    public string WindowProcess { get; set; } = "";
    public FitMode Fit { get; set; } = FitMode.Fit;

    /// <summary>Keep DeskCast's own window out of the picture.</summary>
    public bool HideSelf { get; set; } = true;

    // ---- picture ----
    public int Fps { get; set; } = 30;

    /// <summary>0.05 .. 1.</summary>
    public double Brightness { get; set; } = 1.0;

    /// <summary>1 = linear (off).</summary>
    public double Gamma { get; set; } = 1.0;

    public double Contrast { get; set; } = 1.0;
    public double GainR { get; set; } = 1.0;
    public double GainG { get; set; } = 1.0;
    public double GainB { get; set; } = 1.0;
    public bool ShowCursor { get; set; } = true;

    /// <summary>Height of the pointer's box on the wall, in LED pixels.</summary>
    public int CursorSize { get; set; } = 20;

    // ---- target ----
    public List<WallPanel> Panels { get; set; } = [];
    public int ColorBits { get; set; } = 14;
    public double TargetMbps { get; set; } = 19;
    public bool SwapRedBlue { get; set; } = true;
    public List<SeamColumn> Seam { get; set; } = [];

    /// <summary>verpixeld web address, like https://nas:5006. Empty = no link.</summary>
    public string VerpixeldUrl { get; set; } = "";

    public string VerpixeldWall { get; set; } = "";

    /// <summary>Pause verpixeld's output while streaming and resume it afterwards.</summary>
    public bool PauseVerpixeld { get; set; } = true;

    // ---- window ----
    public Rectangle WindowBounds { get; set; }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch (Exception)
        {
            // a broken file starts over
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception)
        {
            // not worth bothering anyone about
        }
    }

    public IReadOnlyList<WallPanel> ActivePanels() => Panels.Where(p => p.Enabled && !string.IsNullOrWhiteSpace(p.Host)).ToList();

    /// <summary>The virtual wall: the box around all enabled panels (256×128 when there are none).</summary>
    public Size WallSize() => MeasureWall(ActivePanels());

    public static Size MeasureWall(IEnumerable<WallPanel> panels)
    {
        int w = 0, h = 0;
        foreach (var p in panels)
        {
            w = Math.Max(w, p.X + p.PixelWidth);
            h = Math.Max(h, p.Y + p.PixelHeight);
        }

        return w == 0 ? new Size(WallPanel.PanelWidth, WallPanel.PanelHeight) : new Size(Math.Min(w, 4096), Math.Min(h, 4096));
    }

    public PanelColorSettings Color() => new()
    {
        Curve = Math.Abs(Gamma - 1) > 0.001 ? "gamma" : "none",
        Gamma = Gamma,
        Contrast = Contrast,
        Brightness = Math.Clamp(Brightness, 0, 4),
        GainR = GainR,
        GainG = GainG,
        GainB = GainB,
        SwapRedBlue = SwapRedBlue
    };
}

/// <summary>Writes a rectangle as [x, y, width, height].</summary>
internal sealed class RectangleConverter : JsonConverter<Rectangle>
{
    public override Rectangle Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var v = JsonSerializer.Deserialize<int[]>(ref reader) ?? [];
        return v.Length == 4 ? new Rectangle(v[0], v[1], v[2], v[3]) : Rectangle.Empty;
    }

    public override void Write(Utf8JsonWriter writer, Rectangle value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, new[] { value.X, value.Y, value.Width, value.Height });
}

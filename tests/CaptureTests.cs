using DeskCast;
using DeskCast.Capture;
using Vortice.DXGI;
using Xunit;

namespace DeskCast.Tests;

public class PlacementTests
{
    [Fact]
    public void Fit_letterboxes_a_wide_source()
    {
        var p = Placement.Of(new Size(5120, 2160), new Size(256, 128), FitMode.Fit);
        Assert.Equal(new Rectangle(0, 10, 256, 108), p.Dest);
        Assert.Equal(new RectangleF(0, 0, 5120, 2160), p.SourceCrop);
    }

    [Fact]
    public void Fill_crops_what_sticks_out()
    {
        // 16:9 is narrower than the 2:1 wall: full width, top and bottom cut off
        var p = Placement.Of(new Size(1920, 1080), new Size(256, 128), FitMode.Fill);
        Assert.Equal(new Rectangle(0, 0, 256, 128), p.Dest);
        Assert.Equal(1920, p.SourceCrop.Width, 3);
        Assert.Equal(960, p.SourceCrop.Height, 3);
        Assert.Equal(60, p.SourceCrop.Y, 3);
    }

    [Fact]
    public void Stretch_uses_everything()
    {
        var p = Placement.Of(new Size(1000, 1000), new Size(512, 128), FitMode.Stretch);
        Assert.Equal(new Rectangle(0, 0, 512, 128), p.Dest);
        Assert.Equal(new PointF(256, 64), p.ToWall(new PointF(500, 500)));
    }

    [Fact]
    public void Wall_is_the_box_around_the_panels()
    {
        var size = AppSettings.MeasureWall([
            new WallPanel { Host = "a", X = 0, Y = 0 },
            new WallPanel { Host = "b", X = 256, Y = 0 },
            new WallPanel { Host = "c", X = 0, Y = 128, Rgb = true, Width = 384, Height = 192 }
        ]);
        Assert.Equal(new Size(512, 320), size);
    }
}

public class ScalerTests
{
    [Fact]
    public void Shrinking_averages_the_area()
    {
        // 4x2 source: left half black, right half white -> 2x1 must be one black, one white pixel
        float[] src =
        [
            0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1,
            0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1
        ];
        var wall = new byte[2 * 1 * 4];
        new FrameScaler().Scale(src, 4, 2, new RectangleF(0, 0, 4, 2), new Rectangle(0, 0, 2, 1), linear: false, wall, 2);
        Assert.Equal(0, wall[0]);
        Assert.Equal(255, wall[4]);
        Assert.Equal(255, wall[7]);
    }

    [Fact]
    public void Half_pixel_coverage_gives_grey()
    {
        // 3 source pixels into 2: the middle one is shared half/half
        float[] src = [0, 0, 0, 1, 1, 1, 1, 1, 1];
        var wall = new byte[2 * 4];
        new FrameScaler().Scale(src, 3, 1, new RectangleF(0, 0, 3, 1), new Rectangle(0, 0, 2, 1), linear: false, wall, 2);
        Assert.InRange(wall[0], 84, 86); // (1 * 0 + 0.5 * 1) / 1.5 = 1/3
        Assert.Equal(255, wall[4]);
    }

    [Fact]
    public void Linear_light_gets_the_srgb_curve()
    {
        float[] src = [0.214f, 0.214f, 0.214f];
        var wall = new byte[4];
        new FrameScaler().Scale(src, 1, 1, new RectangleF(0, 0, 1, 1), new Rectangle(0, 0, 1, 1), linear: true, wall, 1);
        Assert.InRange(wall[0], 126, 129); // 0.214 linear is about 50 % sRGB
    }
}

public class CursorTests
{
    [Fact]
    public void Monochrome_masks_become_black_white_clear_and_invert()
    {
        // 8x1 pointer: AND row then XOR row, one byte per row
        byte[] buf = [0b0011_0000, 0b0101_0000];
        var info = new OutduplPointerShapeInfo { Type = (uint)PointerShapeType.Monochrome, Width = 8, Height = 2, Pitch = 1 };
        var c = CursorImage.FromShape(buf, info)!;
        Assert.Equal(1, c.Height);
        Assert.Equal(255, c.Bgra[3]);                  // x0: AND 0 XOR 0 -> black
        Assert.Equal(0, c.Bgra[0]);
        Assert.Equal(255, c.Bgra[4 + 0]);              // x1: AND 0 XOR 1 -> white
        Assert.Equal(0, c.Bgra[2 * 4 + 3]);            // x2: AND 1 XOR 0 -> clear
        Assert.Equal(255, c.Invert[3]);                // x3: AND 1 XOR 1 -> invert
    }

    [Fact]
    public void Painting_puts_the_hot_spot_where_asked()
    {
        var wall = new byte[64 * 32 * 4];
        CursorPainter.Paint(wall, 64, 32, CursorImage.Arrow, new PointF(20, 10), 16, new Rectangle(0, 0, 64, 32));
        // the arrow's tip (black outline) sits at the hot spot, nothing is painted above-left of it
        Assert.Equal(0, wall[(9 * 64 + 19) * 4]);
        var painted = 0;
        for (var i = 0; i < wall.Length; i += 4)
            if (wall[i] > 0) painted++;
        Assert.InRange(painted, 10, 200);              // the white body, shrunk to half size
        Assert.True(wall[(14 * 64 + 21) * 4] > 100);   // inside the arrow
    }

    [Fact]
    public void Painting_is_clipped_to_the_picture()
    {
        var wall = new byte[16 * 16 * 4];
        CursorPainter.Paint(wall, 16, 16, CursorImage.Arrow, new PointF(10, 10), 32, new Rectangle(0, 0, 8, 16));
        for (var y = 0; y < 16; y++)
        for (var x = 8; x < 16; x++)
            Assert.Equal(0, wall[(y * 16 + x) * 4]);
    }
}

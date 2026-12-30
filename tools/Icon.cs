using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

class IconMaker
{
    static void Main()
    {
        var sizes = new[]
        {
            16,
            24,
            32,
            48,
            64,
            128,
            256
        };
        using (var writer = new BinaryWriter(File.Create("build/Fragment.ico")))
        {
            writer.Write((short)0);
            writer.Write((short)1);
            writer.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            foreach (var size in sizes)
            {
                using (var bmp = new Bitmap(size, size))
                using (var g = Graphics.FromImage(bmp))
                using (var png = new MemoryStream())
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.ScaleTransform(size / 64f, size / 64f);
                    for (int i = 2; i >= 0; i--)
                    {
                        int y = 4 + 11 * i;
                        using (var b = new SolidBrush(ColorTranslator.FromHtml(new[] { "#FF733D", "#F54B16", "#B32F0A" }[i])))
                        using (var pen = new Pen(Color.FromArgb(245, 244, 241), 2.6f)
                        {
                            LineJoin = LineJoin.Round
                        }

                        )
                        {
                            var vertices = new[]
                            {
                                new Point(32, y),
                                new Point(61, y + 14),
                                new Point(61, y + 18),
                                new Point(32, y + 32),
                                new Point(3, y + 18),
                                new Point(3, y + 14)
                            };
                            g.FillPolygon(b, vertices);
                            g.DrawPolygon(pen, vertices);
                        }
                    }

                    using (var pen = new Pen(Color.White, 3.8f)
                    {
                        LineJoin = LineJoin.Round,
                        StartCap = LineCap.Round,
                        EndCap = LineCap.Round
                    }

                    )
                    {
                        g.DrawLine(pen, 32, 11, 32, 24);
                        g.DrawLines(pen, new[] { new Point(25, 18), new Point(32, 24), new Point(39, 18) });
                    }

                    bmp.Save(png, ImageFormat.Png);
                    writer.Write((byte)size);
                    writer.Write((byte)size);
                    writer.Write((short)0);
                    writer.Write((short)1);
                    writer.Write((short)32);
                    writer.Write((int)png.Length);
                    writer.Write(offset);
                    var pos = writer.BaseStream.Position;
                    writer.BaseStream.Position = offset;
                    writer.Write(png.ToArray());
                    offset += (int)png.Length;
                    writer.BaseStream.Position = pos;
                }
            }
        }
    }
}

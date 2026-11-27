// Art.cs - the window background, DRAWN in code (original; no game art, no image files - owner 2026-11-27):
// a dark night gradient, a soft blood-red glow from the left, a plain gold crescent and a few faint stars behind the
// title. The crescent is the same mark as the app icon (make_icon.ps1).
using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace DuskLauncher
{
    public static class Art
    {
        public static Bitmap Compose(Size size, int bannerHeight)
        {
            if (size.Width <= 0 || size.Height <= 0) return null;
            var bmp = new Bitmap(size.Width, size.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int areaH = size.Height;
                // night: a little lighter at the top
                using (var b = new LinearGradientBrush(new Rectangle(0, 0, size.Width, areaH + 1), Color.FromArgb(30, 22, 30), Theme.Bg, 90f))
                    g.FillRectangle(b, 0, 0, size.Width, areaH);
                // blood-red glow from the left, behind the title
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(Dpi.R(-260, -220, 760, 520));
                    using (var b = new PathGradientBrush(path) { CenterColor = Color.FromArgb(95, 120, 14, 22), SurroundColors = new[] { Color.FromArgb(0, 120, 14, 22) } })
                        g.FillPath(b, path);
                }
                // faint stars (fixed pattern)
                var rnd = new Random(1907);
                for (int i = 0; i < 70; i++)
                {
                    int x = rnd.Next(size.Width), y = rnd.Next(Math.Max(1, Math.Min(areaH, Dpi.I(600)) - Dpi.I(60)));
                    int a = 25 + rnd.Next(60); float s = Dpi.F(rnd.Next(3) == 0 ? 2f : 1.2f);
                    using (var b = new SolidBrush(Color.FromArgb(a, 230, 215, 190))) g.FillEllipse(b, x, y, s, s);
                }
                // the crescent with a soft halo, inside the title band (between the title and the player name)
                var disc = new RectangleF(size.Width - Dpi.I(330), Dpi.I(14), Dpi.I(76), Dpi.I(76));
                using (var halo = new GraphicsPath())
                {
                    halo.AddEllipse(RectangleF.Inflate(disc, Dpi.F(36), Dpi.F(36)));
                    using (var b = new PathGradientBrush(halo) { CenterColor = Color.FromArgb(38, 201, 166, 98), SurroundColors = new[] { Color.FromArgb(0, 201, 166, 98) } })
                        g.FillPath(b, halo);
                }
                using (var moon = Crescent((int)disc.Width + 2, 0.30f, Color.FromArgb(150, 236, 210, 150), Color.FromArgb(90, 160, 120, 60)))
                    g.DrawImage(moon, disc.X - 1, disc.Y - 1);
                // keep the content area calm
                using (var b = new LinearGradientBrush(new Rectangle(0, bannerHeight - 10, size.Width, Math.Max(2, areaH - bannerHeight + 11)), Color.FromArgb(0, 8, 4, 6), Color.FromArgb(120, 8, 4, 6), 90f))
                    g.FillRectangle(b, 0, bannerHeight - 10, size.Width, Math.Max(1, areaH - bannerHeight + 10));
                if (size.Height > areaH) using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, 0, areaH, size.Width, size.Height - areaH);
            }
            return bmp;
        }

        // a crescent on a transparent square: a filled disc, then an offset disc ERASED with anti-aliased edges
        // (a clip region would leave a jagged inner edge). shift = how far the cut disc sits to the right (0..1).
        public static Bitmap Crescent(int px, float shift, Color light, Color dark)
        {
            // drawn at 4x and scaled down: the erased inner edge is smooth only when supersampled
            int big = px * 4;
            using (var hi = new Bitmap(big, big, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(hi))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    var d = new RectangleF(4, 4, big - 8, big - 8);
                    using (var b = new LinearGradientBrush(d, light, dark, 60f)) g.FillEllipse(b, d);
                    g.CompositingMode = CompositingMode.SourceCopy;   // write transparency, do not blend
                    using (var b = new SolidBrush(Color.Transparent))
                        g.FillEllipse(b, d.X + d.Width * shift, d.Y - d.Height * 0.08f, d.Width * 0.98f, d.Height * 0.98f);
                }
                var bmp = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(hi, new Rectangle(0, 0, px, px));
                }
                return bmp;
            }
        }

        // a translucent dark card behind a group of controls
        public static void Card(Graphics g, Rectangle r, int alpha = 170)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Round(r, Dpi.I(6)))
            {
                using (var b = new SolidBrush(Color.FromArgb(alpha, 16, 11, 13))) g.FillPath(b, path);
                using (var p = new Pen(Color.FromArgb(120, Theme.Line))) g.DrawPath(p, path);
            }
        }
    }
}

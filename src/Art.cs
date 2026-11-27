// Art.cs - the owner's chosen game art (embedded resource DuskLauncher.background.jpg, no loose file) as the window
// background: scaled to cover the window, then darkened so text stays readable (lighter under the title, darker below).
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;

namespace DuskLauncher
{
    public static class Art
    {
        static Image source;
        public static Image Source
        {
            get
            {
                if (source == null)
                {
                    var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("DuskLauncher.background.jpg");
                    if (s != null) { var ms = new MemoryStream(); s.CopyTo(ms); source = Image.FromStream(ms); }
                }
                return source;
            }
        }

        // the background for a client area of this size (null when the resource is missing)
        public static Bitmap Compose(Size size, int bannerHeight)
        {
            var src = Source;
            if (src == null || size.Width <= 0 || size.Height <= 0) return null;
            var bmp = new Bitmap(size.Width, size.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Theme.Bg);
                // cover: scale so the art fills the art area (the first 600 px; the details pane below stays dark)
                int areaH = Math.Min(size.Height, 600);
                float k = Math.Max(size.Width / (float)src.Width, areaH / (float)src.Height);
                int w = (int)(src.Width * k), h = (int)(src.Height * k);
                g.DrawImage(src, new Rectangle((size.Width - w) / 2, (areaH - h) / 2, w, h));
                // darken: light under the title, strong behind the content
                using (var b = new LinearGradientBrush(new Rectangle(0, 0, size.Width, areaH + 1), Color.FromArgb(95, 8, 4, 6), Color.FromArgb(205, 8, 4, 6), 90f))
                {
                    var blend = new ColorBlend
                    {
                        Positions = new[] { 0f, bannerHeight / (float)areaH, Math.Min(1f, (bannerHeight + 40) / (float)areaH), 1f },
                        Colors = new[] { Color.FromArgb(80, 8, 4, 6), Color.FromArgb(120, 8, 4, 6), Color.FromArgb(185, 10, 6, 8), Color.FromArgb(215, 10, 6, 8) }
                    };
                    b.InterpolationColors = blend;
                    g.FillRectangle(b, 0, 0, size.Width, areaH);
                }
                // a little blood-red from the left, as the old banner had
                using (var b = new LinearGradientBrush(new Rectangle(0, 0, size.Width, areaH), Color.FromArgb(70, 90, 10, 18), Color.FromArgb(0, 90, 10, 18), 0f))
                    g.FillRectangle(b, 0, 0, size.Width, areaH);
                if (size.Height > areaH) using (var b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, 0, areaH, size.Width, size.Height - areaH);
            }
            return bmp;
        }

        // a translucent dark card behind a group of controls
        public static void Card(Graphics g, Rectangle r, int alpha = 170)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Round(r, 6))
            {
                using (var b = new SolidBrush(Color.FromArgb(alpha, 16, 11, 13))) g.FillPath(b, path);
                using (var p = new Pen(Color.FromArgb(120, Theme.Line))) g.DrawPath(p, path);
            }
        }
    }
}

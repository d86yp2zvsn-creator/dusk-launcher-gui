// Theme.cs - dark night palette with blood red and old gold, owner-drawn buttons / cards / progress bar.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DuskLauncher
{
    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(14, 11, 13);
        public static readonly Color Panel = Color.FromArgb(24, 19, 22);
        public static readonly Color PanelHi = Color.FromArgb(36, 27, 30);
        public static readonly Color Line = Color.FromArgb(70, 54, 40);
        public static readonly Color Gold = Color.FromArgb(201, 166, 98);
        public static readonly Color GoldDim = Color.FromArgb(140, 112, 66);
        public static readonly Color Blood = Color.FromArgb(128, 18, 24);
        public static readonly Color BloodHi = Color.FromArgb(168, 28, 34);
        public static readonly Color Text = Color.FromArgb(232, 224, 214);
        public static readonly Color Muted = Color.FromArgb(150, 140, 130);
        public static readonly Color Good = Color.FromArgb(132, 178, 110);
        public static readonly Color Bad = Color.FromArgb(214, 90, 78);
        static string Serif { get { return FontAvailable("Palatino Linotype") ? "Palatino Linotype" : "Georgia"; } }
        public static readonly Font Title = new Font(Serif, 26f, FontStyle.Bold);
        public static readonly Font Heading = new Font(Serif, 11f, FontStyle.Bold);
        public static readonly Font Body = new Font("Segoe UI", 10f);
        public static readonly Font BodyBold = new Font("Segoe UI Semibold", 10.5f);
        public static readonly Font Small = new Font("Segoe UI", 8.75f);
        public static readonly Font Big = new Font(Serif, 16f, FontStyle.Bold);

        static bool FontAvailable(string n) { using (var f = new InstalledFontCollection()) foreach (var ff in f.Families) if (ff.Name == n) return true; return false; }

        public static void Style(TextBox t) { t.BackColor = PanelHi; t.ForeColor = Text; t.BorderStyle = BorderStyle.FixedSingle; t.Font = Body; }
        public static void Style(ComboBox c) { c.BackColor = PanelHi; c.ForeColor = Text; c.FlatStyle = FlatStyle.Popup; c.Font = Body; c.DropDownStyle = ComboBoxStyle.DropDownList; }
        public static Label Section(string t) { return new Label { Text = t.ToUpperInvariant(), ForeColor = GoldDim, Font = Heading, AutoSize = true }; }
        public static DuskButton SmallButton(string t) { return new DuskButton { Text = t, Kind = DuskButton.Style.Plain, Size = new Size(110, 28), Font = Small }; }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);
        public static void DarkTitleBar(Form f)
        {
            try { int on = 1; if (DwmSetWindowAttribute(f.Handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref on, 4); } catch { }
        }

        public static GraphicsPath Round(Rectangle r, int rad)
        {
            var p = new GraphicsPath(); int d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
    }

    public sealed class DuskButton : Control
    {
        public enum Style { Play, Plain }
        public Style Kind = Style.Plain;
        bool hot, down;
        public DuskButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Cursor = Cursors.Hand; ForeColor = Theme.Text; BackColor = Color.Transparent;
        }
        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Round(r, Kind == Style.Play ? 6 : 4))
            {
                Color top, bot, border;
                if (Kind == Style.Play)
                {
                    top = !Enabled ? Color.FromArgb(60, 40, 42) : down ? Theme.Blood : hot ? Color.FromArgb(190, 36, 40) : Theme.BloodHi;
                    bot = !Enabled ? Color.FromArgb(40, 28, 30) : Color.FromArgb(70, 8, 12);
                    border = Enabled ? Theme.Gold : Theme.Line;
                }
                else
                {
                    top = hot && Enabled ? Theme.PanelHi : Theme.Panel; bot = Theme.Panel;
                    border = hot && Enabled ? Theme.GoldDim : Theme.Line;
                }
                using (var b = new LinearGradientBrush(r, top, bot, 90f)) g.FillPath(b, path);
                using (var p = new Pen(border, Kind == Style.Play ? 2f : 1f)) g.DrawPath(p, path);
            }
            var col = !Enabled ? Theme.Muted : Kind == Style.Play ? Color.FromArgb(246, 226, 180) : Theme.Text;
            TextRenderer.DrawText(g, Text, Font, r, col, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    // one selectable "How do you want to play?" entry
    public sealed class ModeCard : Control
    {
        public bool Selected; public string Blurb; bool hot;
        public ModeCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand; Height = 58; BackColor = Theme.Bg;
        }
        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 5);
            using (var path = Theme.Round(r, 5))
            {
                using (var b = new SolidBrush(Selected ? Color.FromArgb(46, 22, 26) : hot ? Theme.PanelHi : Theme.Panel)) g.FillPath(b, path);
                using (var p = new Pen(Selected ? Theme.Gold : Theme.Line, Selected ? 1.6f : 1f)) g.DrawPath(p, path);
            }
            // radio mark
            var c = new Rectangle(16, r.Height / 2 - 8, 16, 16);
            using (var p = new Pen(Selected ? Theme.Gold : Theme.Muted, 1.5f)) g.DrawEllipse(p, c);
            if (Selected) using (var b = new SolidBrush(Theme.BloodHi)) g.FillEllipse(b, Rectangle.Inflate(c, -4, -4));
            TextRenderer.DrawText(g, Text, Theme.BodyBold, new Point(44, 8), Selected ? Theme.Gold : Theme.Text);
            TextRenderer.DrawText(g, Blurb, Theme.Small, new Point(45, 30), Theme.Muted);
        }
    }

    public sealed class DuskProgress : Control
    {
        double v = -1; public double Value { get { return v; } set { v = value; Invalidate(); } }
        public DuskProgress() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Height = 6; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Theme.Bg);
            if (v < 0) return;
            using (var b = new SolidBrush(Theme.PanelHi)) g.FillRectangle(b, 0, 0, Width, Height);
            int w = (int)(Width * Math.Max(0, Math.Min(1, v)));
            if (w > 0) using (var b = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, w), Height), Theme.Blood, Theme.Gold, 0f)) g.FillRectangle(b, 0, 0, w, Height);
        }
    }

    // the banner: dark crimson night with the title in old gold
    public sealed class Banner : Control
    {
        public string Right1 = "", Right2 = "";
        public Banner() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Height = 104; Dock = DockStyle.Top; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var r = ClientRectangle;
            using (var b = new LinearGradientBrush(r, Color.FromArgb(58, 8, 14), Theme.Bg, 0f)) g.FillRectangle(b, r);
            // a pale moon
            using (var b = new PathGradientBrush(new[] { new Point(r.Width - 260, -60), new Point(r.Width - 60, -60), new Point(r.Width - 60, 140), new Point(r.Width - 260, 140) }))
            { b.CenterColor = Color.FromArgb(40, 230, 200, 150); b.SurroundColors = new[] { Color.FromArgb(0, 0, 0, 0) }; g.FillRectangle(b, r.Width - 260, 0, 200, r.Height); }
            using (var b = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.DrawString("THE DUSKBLOODS", Theme.Title, b, 30, 22);
            using (var b = new LinearGradientBrush(new Rectangle(28, 18, 400, 50), Color.FromArgb(240, 214, 150), Theme.GoldDim, 90f)) g.DrawString("THE DUSKBLOODS", Theme.Title, b, 28, 20);
            TextRenderer.DrawText(g, "O N L I N E   B E T A", Theme.Small, new Point(34, 68), Theme.GoldDim);
            using (var p = new Pen(Theme.Line)) g.DrawLine(p, 0, r.Height - 1, r.Width, r.Height - 1);
            TextRenderer.DrawText(g, Right1, Theme.BodyBold, new Rectangle(r.Width - 330, 30, 300, 22), Theme.Text, TextFormatFlags.Right);
            TextRenderer.DrawText(g, Right2, Theme.Small, new Rectangle(r.Width - 330, 54, 300, 20), Theme.Muted, TextFormatFlags.Right);
        }
    }
}

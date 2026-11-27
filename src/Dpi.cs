// Dpi.cs - display scaling (tester bug 2026-11-27: at 125-175 % Windows scaling the fixed 900x600 layout overlapped).
// The process is SYSTEM DPI aware (app.manifest). Fonts are in points, so Windows draws them larger by itself; every
// position / size / drawn shape is multiplied by S = system DPI / 96 (Form.Scale for built controls, I() for controls
// made later and for painting). Test switches (no effect for players unless set):
//   DUSK_LAUNCHER_SCALE=1.5        render as at 150 % on this PC (fonts are multiplied too)
//   DUSK_LAUNCHER_SCREEN=1366x768  act as on a screen of that size (window size clamped to it)
using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace DuskLauncher
{
    public static class Dpi
    {
        public static float Override = 1f;      // test emulation factor
        public static Size FakeScreen = Size.Empty;
        static float sys = -1;

        public static void ReadTestSwitches()
        {
            float f;
            var s = Environment.GetEnvironmentVariable("DUSK_LAUNCHER_SCALE");
            if (!string.IsNullOrEmpty(s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f) && f >= 0.75f && f <= 3f) Override = f;
            var sc = Environment.GetEnvironmentVariable("DUSK_LAUNCHER_SCREEN");
            int x;
            if (!string.IsNullOrEmpty(sc) && (x = sc.IndexOf('x')) > 0)
            {
                int w, h;
                if (int.TryParse(sc.Substring(0, x), out w) && int.TryParse(sc.Substring(x + 1), out h) && w >= 640 && h >= 480) FakeScreen = new Size(w, h);
            }
        }

        public static float System
        {
            get
            {
                if (sys < 0) { try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) sys = g.DpiX / 96f; } catch { sys = 1f; } }
                return sys;
            }
        }
        public static float S { get { return System * Override; } }
        public static int I(int v) { return (int)Math.Round(v * S); }
        public static float F(float v) { return v * S; }
        public static float Pt(float points) { return points * Override; }   // fonts: Windows applies the real DPI itself
        public static Size Sz(int w, int h) { return new Size(I(w), I(h)); }
        public static Rectangle R(int x, int y, int w, int h) { return new Rectangle(I(x), I(y), I(w), I(h)); }

        // the usable desktop (taskbar excluded) of the screen the window is on, or the test screen
        public static Rectangle WorkArea(Control c)
        {
            if (FakeScreen != Size.Empty) return new Rectangle(0, 0, FakeScreen.Width, FakeScreen.Height - 40);
            return c != null && c.IsHandleCreated ? Screen.FromControl(c).WorkingArea : Screen.PrimaryScreen.WorkingArea;
        }

        // scale a form built at 96 DPI, make it resizable with a minimum size, and fit it on the screen
        public static void Fit(Form f, Size minDesign)
        {
            f.AutoScaleMode = AutoScaleMode.None;
            if (Math.Abs(S - 1f) > 0.01f) f.Scale(new SizeF(S, S));
            var wa = WorkArea(null);
            var frame = f.Size - f.ClientSize;
            var min = new Size(Math.Min(I(minDesign.Width) + frame.Width, wa.Width), Math.Min(I(minDesign.Height) + frame.Height, wa.Height));
            f.MinimumSize = min;
            var size = new Size(Math.Min(f.Width, wa.Width), Math.Min(f.Height, wa.Height));
            f.Size = size;
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(wa.X + Math.Max(0, (wa.Width - size.Width) / 2), wa.Y + Math.Max(0, (wa.Height - size.Height) / 2));
        }
    }
}

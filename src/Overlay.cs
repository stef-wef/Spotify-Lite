using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Windows.Media;

namespace SpotifyOverlay
{
    static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        internal static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        internal static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        internal static readonly uint WM_SHOW_EXISTING = RegisterWindowMessage("WM_SPOTIFY_LITE_SHOW_EXISTING");

        [STAThread]
        static int Main(string[] args)
        {
            int rate;
            if (args != null && args.Length == 3 && args[0] == Equalizer.MeasureSwitch && int.TryParse(args[1], out rate)) return Equalizer.MeasureAlone(rate, args[2]);
            try
            {
                // .NET notes in this file which methods the start needs and compiles them on a second core the next time
                System.Runtime.ProfileOptimization.SetProfileRoot(AppDomain.CurrentDomain.BaseDirectory);
                System.Runtime.ProfileOptimization.StartProfile("startup.prof");
            }
            catch { }
            try { SetProcessDPIAware(); } catch { }
            GdiHelpers.ReadSystemScale();
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
            ServicePointManager.DefaultConnectionLimit = 6; // 2 by default: a click would wait for a list that is loading
            ServicePointManager.Expect100Continue = false;  // send the content right away instead of asking first
            ServicePointManager.UseNagleAlgorithm = false;  // and do not hold small packets back
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool autoLogin = false;
            bool withWindows = false; // the name of the switch is from versions that started invisible
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--login", StringComparison.OrdinalIgnoreCase))
                    {
                        autoLogin = true;
                    }
                    else if (string.Equals(args[i], "--hidden", StringComparison.OrdinalIgnoreCase))
                    {
                        withWindows = true;
                    }
                }
            }

            bool createdNew;
            using (System.Threading.Mutex mutex = new System.Threading.Mutex(true, "Local\\SpotifyLiteOverlay_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    if (!withWindows) PostMessage((IntPtr)0xFFFF, WM_SHOW_EXISTING, IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }
                Application.Run(new OverlayForm(autoLogin, withWindows));
            }
            return 0;
        }
    }

    // --- Language: German on a German Windows, otherwise English ---
    // Both texts stand side by side in the code, so neither of them can be forgotten.
    internal static class Lang
    {
        public static bool German = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";
        public static string T(string german, string english) { return German ? german : english; }
    }

    // --- Typefaces: Inter comes with the app (see build.bat), otherwise the Segoe of this Windows ---
    internal static class Typeface
    {
        [DllImport("gdi32.dll")] private static extern IntPtr AddFontMemResourceEx(IntPtr data, uint length, IntPtr reserved, out uint count);

        private static readonly PrivateFontCollection own = new PrivateFontCollection();
        private static readonly bool inter = Load("Inter-Regular.ttf") && Load("Inter-SemiBold.ttf") && Own("Inter") != null && Own("Inter SemiBold") != null;
        public static readonly string Text = inter ? "Inter" : Pick("Segoe UI Variable Text", "Segoe UI");
        public static readonly string Strong = inter ? "Inter SemiBold" : Pick("Segoe UI Variable Text Semibold", "Segoe UI Semibold");

        // GDI+ measures with it, GDI draws with it: each of them wants to be told
        private static bool Load(string name)
        {
            try
            {
                using (Stream s = typeof(Typeface).Assembly.GetManifestResourceStream(name))
                {
                    if (s == null) return false;
                    int length = (int)s.Length;
                    IntPtr memory = Marshal.AllocCoTaskMem(length); // stays in use until the app ends
                    byte[] part = new byte[32768]; // in parts: an array of the whole font would stay in memory for long
                    int n;
                    for (int at = 0; at < length && (n = s.Read(part, 0, part.Length)) > 0; at += n) Marshal.Copy(part, 0, IntPtr.Add(memory, at), n);
                    own.AddMemoryFont(memory, length);
                    uint count;
                    return AddFontMemResourceEx(memory, (uint)length, IntPtr.Zero, out count) != IntPtr.Zero && count > 0;
                }
            }
            catch { return false; }
        }

        private static FontFamily Own(string name)
        {
            foreach (FontFamily f in own.Families) if (f.Name == name) return f;
            return null;
        }

        public static Font Make(string family, float pixels, FontStyle style)
        {
            // Wider letters than Segoe, and the strong one is a typeface of its own that must not be thickened again
            if (inter) return new Font(Own(family), pixels * 0.965f, FontStyle.Regular, GraphicsUnit.Pixel);
            return new Font(family, pixels, style, GraphicsUnit.Pixel);
        }

        private static string Pick(string wanted, string otherwise)
        {
            try { using (FontFamily f = new FontFamily(wanted)) return f.Name == wanted ? wanted : otherwise; }
            catch { return otherwise; }
        }
    }

    internal static class GdiHelpers
    {
        public static float SystemScale = 1f; // "Scale" in the Windows display settings: 2 for 200 %
        public static float UiScale = 1f; // SystemScale times the overlay size chosen by the user
        public static int S(int v) { return (int)Math.Round(v * UiScale); }

        public static void ReadSystemScale()
        {
            try { using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) SystemScale = Math.Max(1f, g.DpiX / 96f); }
            catch { }
        }

        // Points for a screen without scaling. Pixels as the unit, because Windows makes fonts in points
        // bigger by itself, and only the fonts: they would no longer fit into the overlay.
        public static Font MakeFont(string family, float points, FontStyle style) { return MakeFont(family, points, style, UiScale); }
        public static Font MakeFont(string family, float points, FontStyle style, float scale)
        {
            return Typeface.Make(family, points * scale * 96f / 72f, style);
        }

        public static GraphicsPath CreateRoundRect(RectangleF r, float radius)
        {
            GraphicsPath p = new GraphicsPath();
            float d = radius * 2f;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 0.5f)
            {
                p.AddRectangle(r);
                return p;
            }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // A picture with smooth round corners; a clipping region would leave steps
        public static void FillPicture(Graphics g, Image img, RectangleF r, GraphicsPath shape, ImageAttributes attr)
        {
            using (TextureBrush b = attr == null ? new TextureBrush(img, WrapMode.TileFlipXY) : new TextureBrush(img, new RectangleF(0, 0, img.Width, img.Height), attr))
            {
                b.WrapMode = WrapMode.TileFlipXY;
                b.TranslateTransform(r.X, r.Y);
                b.ScaleTransform(r.Width / img.Width, r.Height / img.Height);
                g.FillPath(b, shape);
            }
        }

        public static GraphicsPath CreatePill(float x, float y, float w, float h)
        {
            GraphicsPath p = new GraphicsPath();
            if (w <= 0.5f || h <= 0.5f)
            {
                p.AddRectangle(new RectangleF(x, y, Math.Max(0.5f, w), Math.Max(0.5f, h)));
                return p;
            }
            if (w >= h)
            {
                float d = h;
                p.AddArc(x, y, d, d, 90, 180);
                p.AddArc(x + w - d, y, d, d, 270, 180);
            }
            else
            {
                float d = w;
                p.AddArc(x, y, d, d, 180, 180);
                p.AddArc(x, y + h - d, d, d, 0, 180);
            }
            p.CloseFigure();
            return p;
        }

        // WebClient would wait up to 100 seconds for a server that does not answer
        public static byte[] DownloadBytes(string url, int timeout = 8000)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = timeout;
            req.ReadWriteTimeout = timeout;
            try
            {
                using (WebResponse resp = req.GetResponse())
                using (Stream st = resp.GetResponseStream())
                using (MemoryStream ms = new MemoryStream())
                {
                    st.CopyTo(ms);
                    return ms.ToArray();
                }
            }
            catch (WebException wex)
            {
                if (wex.Response != null) wex.Response.Close(); // otherwise the connection stays taken
                throw;
            }
        }

        public static Color Mix(Color a, Color b, float t)
        {
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            int r = (int)Math.Round(a.R + (b.R - a.R) * t);
            int g = (int)Math.Round(a.G + (b.G - a.G) * t);
            int bl = (int)Math.Round(a.B + (b.B - a.B) * t);
            return Color.FromArgb(r, g, bl);
        }

        // Blends along the color wheel (shorter way round), so the colors in between stay vivid instead of grey
        public static Color MixVivid(Color a, Color b, float t)
        {
            float h1, s1, l1, h2, s2, l2;
            RgbToHsl(a, out h1, out s1, out l1);
            RgbToHsl(b, out h2, out s2, out l2);
            if (s1 < 0.08f) h1 = h2; // greys have no hue of their own
            if (s2 < 0.08f) h2 = h1;
            const float full = 360f;
            float d = h2 - h1;
            if (d > full / 2f) d -= full;
            else if (d < -full / 2f) d += full;
            float h = (h1 + d * t + full) % full;
            return HslToRgb(h, s1 + (s2 - s1) * t, l1 + (l2 - l1) * t);
        }

        public static Color Fade(Color c, float alpha)
        {
            return alpha >= 1f ? c : Color.FromArgb((int)(c.A * Math.Max(0f, alpha)), c);
        }

        public static Color ContrastingForeground(Color c)
        {
            return Theme.ContrastToWhite(c) < 4.5 ? Color.FromArgb(12, 16, 14) : Color.White;
        }

        public static Color ShiftLightness(Color c, float delta)
        {
            float h, s, l;
            RgbToHsl(c, out h, out s, out l);
            l = Math.Max(0.05f, Math.Min(0.95f, l + delta));
            return HslToRgb(h, s, l);
        }

        public static Color ExtractAccentColor(Bitmap bmp)
        {
            Color fallback = Color.FromArgb(29, 185, 84);
            if (bmp == null) return fallback;

            try
            {
                int w = bmp.Width;
                int h = bmp.Height;
                float bestScore = -1f;
                float bestH = 0f, bestS = 0f, bestL = 0f;

                // Bucket by hue (24 bins) weighted by vibrancy so dominant vibrant tone wins over single noisy pixels
                float[] binWeight = new float[24];
                float[] binSumS = new float[24];
                float[] binSumL = new float[24];
                float[] binSumH = new float[24];

                int step = Math.Max(1, Math.Min(w, h) / 24);
                for (int y = 0; y < h; y += step)
                {
                    for (int x = 0; x < w; x += step)
                    {
                        Color px = bmp.GetPixel(x, y);
                        float ch, cs, cl;
                        RgbToHsl(px, out ch, out cs, out cl);
                        if (cl < 0.14f || cl > 0.88f || cs < 0.18f) continue;

                        float score = cs * (1f - Math.Abs(cl - 0.52f) * 1.4f);
                        if (score <= 0f) continue;

                        int bin = (int)Math.Floor(ch / 15f) % 24;
                        if (bin < 0) bin = 0;
                        binWeight[bin] += score;
                        binSumS[bin] += cs * score;
                        binSumL[bin] += cl * score;
                        binSumH[bin] += ch * score;
                    }
                }

                int bestBin = -1;
                for (int i = 0; i < 24; i++)
                {
                    if (binWeight[i] > bestScore)
                    {
                        bestScore = binWeight[i];
                        bestBin = i;
                    }
                }

                if (bestBin < 0 || bestScore <= 0.15f) return fallback;

                bestH = binSumH[bestBin] / bestScore;
                bestS = binSumS[bestBin] / bestScore;
                bestL = binSumL[bestBin] / bestScore;

                bestS = Math.Max(0.55f, Math.Min(0.90f, bestS));
                bestL = Math.Max(0.46f, Math.Min(0.60f, bestL));
                return HslToRgb(bestH, bestS, bestL);
            }
            catch
            {
                return fallback;
            }
        }

        private static void RgbToHsl(Color c, out float h, out float s, out float l)
        {
            float r = c.R / 255f;
            float g = c.G / 255f;
            float b = c.B / 255f;
            float max = Math.Max(r, Math.Max(g, b));
            float min = Math.Min(r, Math.Min(g, b));
            l = (max + min) / 2f;

            if (Math.Abs(max - min) < 0.0001f)
            {
                h = 0f;
                s = 0f;
                return;
            }

            float d = max - min;
            s = l > 0.5f ? d / (2f - max - min) : d / (max + min);

            if (Math.Abs(max - r) < 0.0001f)
                h = (g - b) / d + (g < b ? 6f : 0f);
            else if (Math.Abs(max - g) < 0.0001f)
                h = (b - r) / d + 2f;
            else
                h = (r - g) / d + 4f;

            h *= 60f;
        }

        private static Color HslToRgb(float h, float s, float l)
        {
            if (s <= 0.0001f)
            {
                int gray = (int)Math.Round(l * 255f);
                return Color.FromArgb(gray, gray, gray);
            }
            float q = l < 0.5f ? l * (1f + s) : l + s - l * s;
            float p = 2f * l - q;
            float hk = (h % 360f) / 360f;
            if (hk < 0f) hk += 1f;
            float r = HueToRgb(p, q, hk + 1f / 3f);
            float g = HueToRgb(p, q, hk);
            float b = HueToRgb(p, q, hk - 1f / 3f);
            return Color.FromArgb(
                Math.Max(0, Math.Min(255, (int)Math.Round(r * 255f))),
                Math.Max(0, Math.Min(255, (int)Math.Round(g * 255f))),
                Math.Max(0, Math.Min(255, (int)Math.Round(b * 255f))));
        }

        private static float HueToRgb(float p, float q, float t)
        {
            if (t < 0f) t += 1f;
            if (t > 1f) t -= 1f;
            if (t < 1f / 6f) return p + (q - p) * 6f * t;
            if (t < 1f / 2f) return q;
            if (t < 2f / 3f) return p + (q - p) * (2f / 3f - t) * 6f;
            return p;
        }
    }

    // --- Colors of the app in dark and light mode ---
    // The controls are built with the dark colors; Recolor turns everything they hold into the current mode,
    // so switching needs no restart. New colors belong in this list, otherwise they stay the same in light mode.
    internal static class Theme
    {
        private static bool light = false;
        private static readonly Dictionary<int, int> toLight = new Dictionary<int, int>();
        private static readonly Dictionary<int, int> toDark = new Dictionary<int, int>();

        private struct Tone
        {
            public Color InDark, InLight;
            public Color Now { get { return light ? InLight : InDark; } }
        }

        private static readonly Tone main = Pair(0xFF101111, 0xFFFEFEFE);
        private static readonly Tone surface = Pair(0xFF181B1A, 0xFFF3F6F4);
        private static readonly Tone artBack = Pair(0xFF181B19, 0xFFF3F6F5);
        private static readonly Tone input = Pair(0xFF1B1E1D, 0xFFF5F7F6);
        private static readonly Tone cardHover = Pair(0xFF242826, 0xFFE7ECE9);
        private static readonly Tone rowHover = Pair(0xFF202422, 0xFFEBEFEC);   // also the fine dividing lines
        private static readonly Tone rowPress = Pair(0xFF2A2F2D, 0xFFDEE4E0);
        private static readonly Tone rowBorder = Pair(0xFF2E3431, 0xFFDADFDC);
        private static readonly Tone badge = Pair(0xFF191C1B, 0xFFF1F4F2);
        private static readonly Tone borderOuter = Pair(0xFF2A302C, 0xFFD6DCD8);
        private static readonly Tone borderInput = Pair(0xFF2C312E, 0xFFD5DBD7);
        private static readonly Tone borderButton = Pair(0xFF262B28, 0xFFDAE0DC);
        private static readonly Tone borderTab = Pair(0xFF242926, 0xFFDBE1DD);
        private static readonly Tone borderCover = Pair(0x2DFFFFFF, 0x24000000);
        private static readonly Tone borderThumb = Pair(0x2AFFFFFF, 0x22000000);
        private static readonly Tone buttonHover = Pair(0xFF262A28, 0xFFE9EDEB);
        private static readonly Tone buttonPress = Pair(0xFF323734, 0xFFDCE2DE);
        private static readonly Tone buttonText = Pair(0xFFE6ECE8, 0xFF262C29);
        private static readonly Tone tabText = Pair(0xFFCCD4D0, 0xFF3E4642);
        private static readonly Tone textPrimary = Pair(0xFFF4F6F5, 0xFF141816);
        private static readonly Tone textMuted = Pair(0xFF9CA4A0, 0xFF4B534F);
        private static readonly Tone textMutedHover = Pair(0xFFB6BEBA, 0xFF363D39);
        private static readonly Tone textDim = Pair(0xFF858D89, 0xFF565E5A);
        private static readonly Tone icon = Pair(0xFF7C8480, 0xFF78807C);
        private static readonly Tone track = Pair(0xFF2E3230, 0x3C000000);         // see-through: the header has the color of the album
        private static readonly Tone trackMini = Pair(0xFF3A3F3C, 0x38000000);
        private static readonly Tone scrollIdle = Pair(0xFF383E3B, 0xFFC4CCC7);
        private static readonly Tone scrollHover = Pair(0xFF68726D, 0xFF8C9691);
        private static readonly Tone green = Pair(0xFF1DB954, 0xFF11843A);
        private static readonly Tone greenHover = Pair(0xFF24D662, 0xFF0F7633);
        private static readonly Tone greenPress = Pair(0xFF169B44, 0xFF0D662D);
        private static readonly Tone activeHover = Pair(0xFF24D060, 0xFF0F7634);
        private static readonly Tone activePress = Pair(0xFF189E46, 0xFF0D662E);
        private static readonly Tone sliderHover = Pair(0xFF26DA66, 0xFF0F7735);
        private static readonly Tone onAccent = Pair(0xFF0C100E, 0xFFFFFFFE);
        private static readonly Tone closeHover = Pair(0xFF2E2222, 0xFFFCE4E4);
        private static readonly Tone closeText = Pair(0xFFF58282, 0xFFC83030);
        private static readonly Tone danger = Pair(0xFFF0786E, 0xFFBE3228);

        public static bool Light { get { return light; } set { light = value; } }

        public static Color Main { get { return main.Now; } }                 // window
        public static Color Surface { get { return surface.Now; } }           // buttons, menus
        public static Color ArtBack { get { return artBack.Now; } }
        public static Color Input { get { return input.Now; } }               // text fields
        public static Color CardHover { get { return cardHover.Now; } }
        public static Color RowHover { get { return rowHover.Now; } }
        public static Color RowPress { get { return rowPress.Now; } }
        public static Color RowBorder { get { return rowBorder.Now; } }
        public static Color Badge { get { return badge.Now; } }
        public static Color BorderOuter { get { return borderOuter.Now; } }
        public static Color BorderInner { get { return rowHover.Now; } }      // dividing lines
        public static Color BorderInput { get { return borderInput.Now; } }
        public static Color BorderButton { get { return borderButton.Now; } }
        public static Color BorderTab { get { return borderTab.Now; } }
        public static Color BorderCover { get { return borderCover.Now; } }
        public static Color BorderThumb { get { return borderThumb.Now; } }
        public static Color ButtonHover { get { return buttonHover.Now; } }
        public static Color ButtonPress { get { return buttonPress.Now; } }
        public static Color ButtonText { get { return buttonText.Now; } }
        public static Color TabText { get { return tabText.Now; } }
        public static Color TextPrimary { get { return textPrimary.Now; } }
        public static Color TextMuted { get { return textMuted.Now; } }
        public static Color TextMutedHover { get { return textMutedHover.Now; } }
        public static Color TextDim { get { return textDim.Now; } }
        public static Color Icon { get { return icon.Now; } }
        public static Color Track { get { return track.Now; } }               // empty part of a slider
        public static Color TrackMini { get { return trackMini.Now; } }
        public static Color ScrollIdle { get { return scrollIdle.Now; } }
        public static Color ScrollHover { get { return scrollHover.Now; } }
        public static Color Green { get { return green.Now; } }
        public static Color GreenHover { get { return greenHover.Now; } }
        public static Color GreenPress { get { return greenPress.Now; } }
        public static Color ActiveHover { get { return activeHover.Now; } }
        public static Color ActivePress { get { return activePress.Now; } }
        public static Color SliderHover { get { return sliderHover.Now; } }
        public static Color OnAccent { get { return onAccent.Now; } }         // text on the accent color
        public static Color CloseHover { get { return closeHover.Now; } }
        public static Color CloseText { get { return closeText.Now; } }
        public static Color Danger { get { return danger.Now; } }

        public static Color MenuBack { get { return light ? Main : Surface; } }
        public static Color MenuHover { get { return light ? RowHover : RowBorder; } }

        private static Tone Pair(uint inDark, uint inLight)
        {
            toLight.Add((int)inDark, (int)inLight);
            toDark.Add((int)inLight, (int)inDark);
            Tone t = new Tone();
            t.InDark = Color.FromArgb((int)inDark);
            t.InLight = Color.FromArgb((int)inLight);
            return t;
        }

        // Accent color as it may be used on the background: bright album colors get darker on white, dark ones lighter on
        // black, until they can be read. On white they stay dark enough for white text (see ContrastingForeground).
        public static Color Accent(Color c)
        {
            if (!light)
            {
                for (int i = 0; i < 60 && ContrastToWhite(c) > 3.3; i++) c = GdiHelpers.ShiftLightness(c, 0.012f);
                return c;
            }
            for (int i = 0; i < 60 && ContrastToWhite(c) < 5.0; i++) c = GdiHelpers.ShiftLightness(c, -0.012f);
            return c;
        }

        // Accent color for large soft areas; the darkened one would look dirty on white
        public static Color Glow(Color accent)
        {
            return light ? GdiHelpers.ShiftLightness(accent, 0.22f) : accent;
        }

        public static double ContrastToWhite(Color c)
        {
            return 1.05 / (0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B) + 0.05);
        }

        private static double Linear(int v)
        {
            double x = v / 255.0;
            return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }

        // Counterpart in the current mode of a color from the other one; colors not in the list stay as they are
        private static Color Convert(Color c)
        {
            int other;
            return (light ? toLight : toDark).TryGetValue(c.ToArgb(), out other) ? Color.FromArgb(other) : c;
        }

        // Call once after each change of Light. Covers BackColor, ForeColor and all colors, brushes and pens in the
        // fields of this app's own controls.
        public static void Recolor(Control c)
        {
            foreach (Control child in c.Controls) Recolor(child); // children first, as long as they inherit the old colors
            Color back = Convert(c.BackColor), fore = Convert(c.ForeColor);
            if (back != c.BackColor) c.BackColor = back;
            if (fore != c.ForeColor) c.ForeColor = fore;
            if (c is Form) return;
            for (Type t = c.GetType(); t != null && t.Assembly == typeof(Theme).Assembly; t = t.BaseType)
            {
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    object v = f.GetValue(c);
                    SolidBrush brush = v as SolidBrush;
                    Pen pen = v as Pen;
                    if (v is Color) f.SetValue(c, Convert((Color)v));
                    else if (brush != null) brush.Color = Convert(brush.Color);
                    else if (pen != null) pen.Color = Convert(pen.Color);
                }
            }
        }
    }

    // --- Rounded corners, border and shadow for menus and dialogs ---
    internal static class WindowLook
    {
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        // Windows 11 does it smoothly by itself. Returns false on older versions: then CutCorners is needed.
        public static bool Round(IntPtr handle, Color border)
        {
            try
            {
                int corners = 2; // round
                if (DwmSetWindowAttribute(handle, 33, ref corners, 4) != 0) return false;
                int color = border.R | (border.G << 8) | (border.B << 16);
                DwmSetWindowAttribute(handle, 34, ref color, 4);
                return true;
            }
            catch { return false; }
        }

        public static void CutCorners(Control c, float radius)
        {
            Region old = c.Region;
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(0, 0, c.Width, c.Height), radius)) c.Region = new Region(path);
            if (old != null) old.Dispose();
        }

        [DllImport("user32.dll")] private static extern bool SystemParametersInfo(int action, int param, ref bool value, int flags);

        // Switched off in Windows: nothing fades or glides
        public static bool Animated
        {
            get
            {
                bool on = true;
                SystemParametersInfo(0x1042, 0, ref on, 0);
                return on;
            }
        }
    }

    // --- Menus, dialogs and their pages fade out instead of being gone at once ---
    // A copy of the window as it looked last fades above the place where it was. The window itself is closed right away,
    // so nothing waits for the picture, and clicks go through it. The fading runs beside the UI thread, because closing
    // often starts something that keeps that one busy for a moment.
    internal sealed class FadingCopy : NativeWindow
    {
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int how);
        [DllImport("user32.dll")] private static extern bool ValidateRect(IntPtr hwnd, IntPtr rect);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, int key, byte alpha, int flags);
        [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr hwnd, IntPtr region);
        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fromX, int fromY, int how);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("dwmapi.dll")] private static extern int DwmFlush();

        private const int WM_CLOSE = 0x10, WM_PAINT = 0xF, WM_ERASEBKGND = 0x14, WM_NCDESTROY = 0x82;
        private static readonly List<FadingCopy> open = new List<FadingCopy>(); // UI thread; Windows Forms itself does not keep them
        private IntPtr dc, picture, oldObject;
        private int width, height;

        public static void Leave(IntPtr window, Color border, double opacity, float ms)
        {
            RECT r;
            if (opacity < 0.05 || !WindowLook.Animated || !GetWindowRect(window, out r) || r.Right <= r.Left || r.Bottom <= r.Top) return;
            try { new FadingCopy().Start(window, r, border, opacity, ms); }
            catch (System.ComponentModel.Win32Exception) { } // no window for it: then without fading
        }

        private void Start(IntPtr window, RECT r, Color border, double opacity, float ms)
        {
            width = r.Right - r.Left;
            height = r.Bottom - r.Top;
            CreateParams cp = new CreateParams();
            cp.X = r.Left;
            cp.Y = r.Top;
            cp.Width = width;
            cp.Height = height;
            cp.Style = unchecked((int)0x80000000);
            cp.ClassStyle = 0x20000; // shadow, as the window had
            cp.ExStyle = 0x80000 | 0x20 | 0x8000000 | 0x80 | 0x8; // see DrawerGhost
            CreateHandle(cp);
            open.Add(this);

            IntPtr from = GetWindowDC(window);
            dc = CreateCompatibleDC(from);
            picture = CreateCompatibleBitmap(from, width, height);
            oldObject = SelectObject(dc, picture);
            BitBlt(dc, 0, 0, width, height, from, 0, 0, 0xCC0020);
            ReleaseDC(window, from);

            if (!WindowLook.Round(this.Handle, border))
            {
                IntPtr region = CreateRectRgn(0, 0, 0, 0); // the corners cut off
                if (GetWindowRgn(window, region) < 2 || SetWindowRgn(this.Handle, region, false) == 0) DeleteObject(region);
            }
            SetLayeredWindowAttributes(this.Handle, 0, (byte)(255 * opacity), 2);
            ShowWindow(this.Handle, 8); // without activating it
            Draw();

            IntPtr copy = this.Handle;
            // A thread of its own: the shared ones may all be waiting for the network, and the copy would stay on the screen
            System.Threading.Thread fade = new System.Threading.Thread(delegate()
            {
                Stopwatch since = Stopwatch.StartNew();
                for (float t = 0f; t < 1f; t = since.ElapsedMilliseconds / ms)
                {
                    SetLayeredWindowAttributes(copy, 0, (byte)(255 * opacity * (1f - t * t * (3f - 2f * t))), 2);
                    if (DwmFlush() != 0) System.Threading.Thread.Sleep(10); // with each picture of the screen
                }
                SetLayeredWindowAttributes(copy, 0, 0, 2);
                PostMessage(copy, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            });
            fade.IsBackground = true;
            fade.Start();
        }

        private void Draw()
        {
            IntPtr to = GetWindowDC(this.Handle);
            BitBlt(to, 0, 0, width, height, dc, 0, 0, 0xCC0020);
            ReleaseDC(this.Handle, to);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_ERASEBKGND) { m.Result = new IntPtr(1); return; }
            if (m.Msg == WM_PAINT)
            {
                if (dc != IntPtr.Zero) Draw();
                ValidateRect(this.Handle, IntPtr.Zero);
                return;
            }
            if (m.Msg == WM_NCDESTROY)
            {
                open.Remove(this);
                SelectObject(dc, oldObject);
                DeleteObject(picture);
                DeleteDC(dc);
                dc = IntPtr.Zero;
            }
            base.WndProc(ref m);
        }
    }

    internal class MediaItem
    {
        public string Title;
        public string Subtitle;
        public string Duration;
        public string Uri;
        public string ContextUri;
        public string PlaylistId;
        public string ImageUrl;
        public int TrackIndex;
        public bool IsPlaylist;
        public bool IsFromSearchOrLoose;
        public bool IsRecentSearch;
        public string OwnerId;       // playlists
        public bool IsCollaborative; // playlists
        public string SnapshotId;    // playlists: changes whenever the songs change
        public int StartMs;          // where to go on after a restart of the player
        public int ListOrder;        // playlists: place in the list Spotify sends
        public DateTime AddedUtc;    // songs of a list: when they were added to it
        public string ListedUri;     // songs of a list: its name there, where Spotify plays another version
        public string[] PlayOrder;   // songs of a sorted playlist: what plays before and after it
    }

    internal class TrackClickEventArgs : EventArgs
    {
        public MediaItem Item;
        public int Index;
        public bool ClickedBadge;
        public bool ClickedRightAction;

        public TrackClickEventArgs(MediaItem item, int index, bool clickedBadge, bool clickedRightAction)
        {
            Item = item;
            Index = index;
            ClickedBadge = clickedBadge;
            ClickedRightAction = clickedRightAction;
        }
    }

    internal class BufferedPanel : Panel
    {
        public BufferedPanel()
        {
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw, true);
        }
    }

    // --- Anti-Aliased Rounded Album Art Control ---
    internal class RoundedAlbumArt : Control
    {
        private Image artImage;
        private Color bgSurface = Theme.ArtBack;
        public Color AccentColor = Theme.Green;
        private Color borderCol = Theme.BorderCover;

        public RoundedAlbumArt()
        {
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.ResizeRedraw, true);
            this.BackColor = Color.Transparent;
        }

        private Image previousArt; // only while the new cover fades in
        private float fade = 1f;

        public void SetImage(Image img)
        {
            if (previousArt != null) previousArt.Dispose();
            previousArt = artImage;
            artImage = img;
            SetFade(previousArt == null ? 1f : 0f);
        }

        // 0 = old cover, 1 = new cover
        public void SetFade(float value)
        {
            fade = value;
            if (fade >= 1f && previousArt != null)
            {
                previousArt.Dispose();
                previousArt = null;
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            float f = GdiHelpers.UiScale;
            float w = Width / f, h = Height / f;
            g.ScaleTransform(f, f);
            RectangleF rect = new RectangleF(0, 0, w, h);
            using (GraphicsPath gp = GdiHelpers.CreateRoundRect(rect, 9.5f))
            using (GraphicsPath edge = GdiHelpers.CreateRoundRect(RectangleF.Inflate(rect, -0.5f, -0.5f), 9f))
            {
                GraphicsState st = g.Save();

                if (artImage != null)
                {
                    if (previousArt == null)
                    {
                        GdiHelpers.FillPicture(g, artImage, rect, gp, null);
                    }
                    else
                    {
                        GdiHelpers.FillPicture(g, previousArt, rect, gp, null);
                        using (ImageAttributes attr = new ImageAttributes())
                        {
                            ColorMatrix cm = new ColorMatrix();
                            cm.Matrix33 = fade;
                            attr.SetColorMatrix(cm);
                            GdiHelpers.FillPicture(g, artImage, rect, gp, attr);
                        }
                    }
                }
                else
                {
                    using (SolidBrush bg = new SolidBrush(bgSurface))
                    {
                        g.FillPath(bg, gp);
                    }
                    g.ScaleTransform(w / 48f, h / 48f); // the logo is drawn for 48 x 48, the small view has a smaller cover
                    using (SolidBrush b = new SolidBrush(AccentColor))
                    {
                        g.FillEllipse(b, 12.5f, 12.5f, 23, 23);
                    }
                    using (Pen p = new Pen(bgSurface, 2f))
                    {
                        p.StartCap = LineCap.Round;
                        p.EndCap = LineCap.Round;
                        g.DrawArc(p, 17, 20.5f, 14, 7, 200, 140);
                        g.DrawArc(p, 18.5f, 25, 11, 5.5f, 200, 140);
                    }
                }

                g.Restore(st);
                using (Pen border = new Pen(borderCol, 1f))
                {
                    g.DrawPath(border, edge);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && previousArt != null)
            {
                previousArt.Dispose();
                previousArt = null;
            }
            if (disposing && artImage != null)
            {
                artImage.Dispose();
                artImage = null;
            }
            base.Dispose(disposing);
        }
    }

    // --- Anti-Aliased Rounded Search Input Wrapper ---
    internal class RoundedSearchBox : Panel
    {
        public bool IsFocused = false;
        public Color BorderFocus = Theme.Green;
        private Color fillCol = Theme.Input;
        private Color borderIdle = Theme.BorderInput;
        private Color iconIdle = Theme.Icon;

        public RoundedSearchBox()
        {
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.ResizeRedraw, true);
            this.BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float f = GdiHelpers.UiScale;
            g.ScaleTransform(f, f);
            RectangleF rect = new RectangleF(0.5f, 0.5f, Width / f - 1f, Height / f - 1f);
            using (GraphicsPath gp = GdiHelpers.CreateRoundRect(rect, 10f))
            using (SolidBrush br = new SolidBrush(fillCol))
            using (Pen pen = new Pen(IsFocused ? BorderFocus : borderIdle, IsFocused ? 1.5f : 1f))
            {
                g.FillPath(br, gp);
                g.DrawPath(pen, gp);
            }

            // Crisp mini vector magnifying glass on the left
            Color ic = IsFocused ? BorderFocus : iconIdle;
            using (Pen p = new Pen(ic, 1.5f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawEllipse(p, 12f, 11f, 10f, 10f);
                g.DrawLine(p, 20.5f, 19.5f, 24f, 23f);
            }
        }
    }

    // --- Sleek Custom-Drawn Flat Pill/Circle Icon Button ---
    internal class ModernButton : Control
    {
        public string Glyph = "";
        public Color BaseBack = Color.Transparent;
        public Color HoverBack = Theme.ButtonHover;
        public Color PressBack = Theme.ButtonPress;
        public Color ActiveBack = Theme.Green;
        public Color ActiveHoverBack = Theme.ActiveHover;
        public Color ActivePressBack = Theme.ActivePress;
        public Color PrimaryBack = Theme.Green;
        public Color PrimaryHoverBack = Theme.GreenHover;
        public Color PrimaryPressBack = Theme.GreenPress;
        public Color ForeNormal = Theme.ButtonText;
        public Color ForeHover = Color.Empty;
        public Color ForeActive = Theme.OnAccent;
        public Color BorderNormal = Color.Empty;
        public bool IsActive = false;
        public bool IsCircle = false;
        public bool IsPrimary = false;
        public float Alpha = 1f; // fades the whole button (vector glyphs only)
        public bool Upside = false; // arrow the other way round: the list opens upwards
        public float Turn = -1f; // 0..1: on the way from normal (arrow down) to active (arrow up); -1 = not used
        public int CornerRadius = 8;
        public Font GlyphFont;
        private float wave = 1f; // strength of the outer sound wave of the speaker

        public void SetWave(float value)
        {
            value = Math.Max(0f, Math.Min(1f, value));
            if (value == wave) return;
            wave = value;
            Invalidate();
        }

        private bool hovering = false;
        private bool pressing = false;

        // --- Colors, size and symbol change softly instead of jumping. One timer for all buttons, only while one of them moves ---
        private static readonly List<ModernButton> movingButtons = new List<ModernButton>();
        private static Timer movingTimer;
        private static long movingTick = 0;
        private float over = 0f, down = 0f; // 0..1: under the mouse, pressed
        protected float On = 0f;            // 0..1: active or primary
        private bool wasPrimary = false;
        private bool painted = false;
        private string shownGlyph = "", oldGlyph = "";
        private float swap = 1f;            // 0..1: from the old symbol to the new one

        private bool IsLit { get { return IsPrimary || IsActive; } }

        private void StartMove()
        {
            if (movingButtons.Contains(this)) return;
            movingButtons.Add(this);
            if (movingTimer == null)
            {
                movingTimer = new Timer();
                movingTimer.Interval = 10;
                movingTimer.Tick += delegate { MoveAll(); };
            }
            if (movingTimer.Enabled) return;
            movingTick = Stopwatch.GetTimestamp();
            movingTimer.Start();
        }

        private static void MoveAll()
        {
            long now = Stopwatch.GetTimestamp();
            float dt = Math.Min(34f, (now - movingTick) * 1000f / Stopwatch.Frequency);
            movingTick = now;
            for (int i = movingButtons.Count - 1; i >= 0; i--)
            {
                ModernButton b = movingButtons[i];
                bool more = b.Step(b.Visible && !b.IsDisposed ? dt : 1000f);
                if (!more) movingButtons.RemoveAt(i);
                if (!b.IsDisposed) b.Invalidate();
            }
            if (movingButtons.Count == 0) movingTimer.Stop();
        }

        private bool Step(float dt)
        {
            bool more = Glide(ref over, hovering ? 1f : 0f, dt, hovering ? 40f : 75f);
            more |= Glide(ref down, pressing ? 1f : 0f, dt, pressing ? 18f : 70f);
            more |= Glide(ref On, IsLit ? 1f : 0f, dt, 55f);
            swap = Math.Min(1f, swap + dt / 220f);
            return more || swap < 1f;
        }

        private static bool Glide(ref float value, float to, float dt, float ms)
        {
            value += (to - value) * (1f - (float)Math.Exp(-dt / ms));
            if (Math.Abs(to - value) < 0.02f) value = to;
            return value != to;
        }

        // Also from or to a transparent color
        private static Color Blend(Color a, Color b, float t)
        {
            if (t <= 0f) return a;
            if (t >= 1f) return b;
            if (a.A == 0) return GdiHelpers.Fade(b, t);
            if (b.A == 0) return GdiHelpers.Fade(a, 1f - t);
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), GdiHelpers.Mix(a, b, t));
        }

        private static bool CanSwap(string g)
        {
            return g == "▶" || g == "⏸" || g == "♥" || g == "♡" || g == "🔁" || g == "🔂" || g == "♾";
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            painted = false; // appears as it is now
            if (!this.Visible) hovering = pressing = false;
            base.OnVisibleChanged(e);
        }

        public ModernButton()
        {
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.ResizeRedraw, true);
            this.BackColor = Color.Transparent;
            this.Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { hovering = true; StartMove(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovering = false; pressing = false; StartMove(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressing = true; StartMove(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressing = false; StartMove(); base.OnMouseUp(e); }

        // Windows Forms reports a click for the right and the middle button too
        protected override void OnClick(EventArgs e)
        {
            MouseEventArgs m = e as MouseEventArgs;
            if (m == null || m.Button == MouseButtons.Left) base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            string glyph = Glyph ?? "";
            if (!painted)
            {
                painted = true;
                over = hovering ? 1f : 0f;
                down = 0f;
                On = IsLit ? 1f : 0f;
                swap = 1f;
            }
            else if (glyph != shownGlyph && CanSwap(glyph) && CanSwap(shownGlyph))
            {
                oldGlyph = shownGlyph;
                swap = 0f;
            }
            shownGlyph = glyph;
            if (On != (IsLit ? 1f : 0f) || swap < 1f) StartMove();
            if (IsLit) wasPrimary = IsPrimary;

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            float shrink = down * (IsCircle ? 0.06f : 0.04f); // gives way a little under the finger
            rect.Inflate(-rect.Width * shrink / 2f, -rect.Height * shrink / 2f);
            Color rest = Blend(Blend(BaseBack, HoverBack, over), PressBack, down);
            Color lit = wasPrimary
                ? Blend(Blend(PrimaryBack, PrimaryHoverBack, over), PrimaryPressBack, down)
                : Blend(Blend(ActiveBack, ActiveHoverBack, over), ActivePressBack, down);
            Color fill = Blend(rest, lit, On);

            if (Turn >= 0f) fill = GdiHelpers.Mix(hovering ? HoverBack : BaseBack, hovering ? ActiveHoverBack : ActiveBack, Turn);
            fill = GdiHelpers.Fade(fill, Alpha);
            if (fill.A > 0)
            {
                using (SolidBrush br = new SolidBrush(fill))
                {
                    if (IsCircle) g.FillEllipse(br, rect);
                    else using (GraphicsPath gp = GdiHelpers.CreateRoundRect(rect, CornerRadius * GdiHelpers.UiScale)) g.FillPath(br, gp);
                }
            }

            if (On < 1f && BorderNormal != Color.Empty)
            {
                using (Pen bp = new Pen(GdiHelpers.Fade(BorderNormal, Alpha * (1f - On)), 1f))
                {
                    if (IsCircle) g.DrawEllipse(bp, rect);
                    else using (GraphicsPath gp = GdiHelpers.CreateRoundRect(rect, CornerRadius * GdiHelpers.UiScale)) g.DrawPath(bp, gp);
                }
            }

            Color fg = Blend(Blend(ForeNormal, ForeHover != Color.Empty ? ForeHover : ForeNormal, over), ForeActive, On);
            if (Turn >= 0f) fg = GdiHelpers.Mix(ForeNormal, ForeActive, Turn);
            fg = GdiHelpers.Fade(fg, Alpha);

            if (IsVectorGlyph(Glyph))
            {
                float f = GdiHelpers.UiScale;
                if (swap < 1f) DrawScaled(g, oldGlyph, GdiHelpers.Fade(fg, 1f - Math.Min(1f, swap * 2f)), f * (1f - 0.35f * swap));
                // The new symbol comes a little too big and settles
                float back = swap - 1f, size = swap >= 1f ? 1f : 0.6f + 0.4f * (1f + 2.7f * back * back * back + 1.7f * back * back);
                DrawScaled(g, !Upside ? Glyph : Glyph == "⌄" ? "⌃" : Glyph == "⌃" ? "⌄" : Glyph, swap >= 1f ? fg : GdiHelpers.Fade(fg, Math.Min(1f, swap * 1.6f)), f * size * (1f - 0.08f * down));
            }
            else if (!string.IsNullOrEmpty(Glyph))
            {
                Font f = GlyphFont != null ? GlyphFont : this.Font;
                Rectangle tr = new Rectangle(0, 0, Width, Height);
                TextRenderer.DrawText(g, Glyph, f, tr, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
        }

        // For buttons that draw themselves
        protected void FollowState()
        {
            if (!painted) On = IsLit ? 1f : 0f;
            painted = true;
            if (On != (IsLit ? 1f : 0f)) StartMove();
        }
        // Around the center of the button
        private void DrawScaled(Graphics g, string glyph, Color color, float scale)
        {
            if (color.A == 0) return;
            float f = GdiHelpers.UiScale;
            GraphicsState before = g.Save();
            g.TranslateTransform(Width / 2f, Height / 2f);
            g.ScaleTransform(scale, scale);
            g.TranslateTransform(-Width / f / 2f, -Height / f / 2f);
            DrawVectorGlyph(g, glyph, color, Width / f, Height / f, IsCircle, Upside && Turn >= 0f ? 1f - Turn : Turn, wave);
            g.Restore(before);
        }

        private static bool IsVectorGlyph(string g)
        {
            return g == "▶" || g == "⏸" || g == "⏮" || g == "⏭"
                || g == "🔍" || g == "✕" || g == "×" || g == "🔀"
                || g == "🔊" || g == "🔉" || g == "🔇"
                || g == "♥" || g == "♡" || g == "🔁" || g == "🔂" || g == "♾" || g == "⋯" || g == "📱"
                || g == "+" || g == "⌄" || g == "⌃" || g == "☰" || g == "⇅" || g == "🎤";
        }

        private static void DrawVectorGlyph(Graphics g, string glyph, Color color, float w, float h, bool isCircle, float turn, float wave)
        {
            float cx = w / 2f;
            float cy = h / 2f;

            if (glyph == "▶")
            {
                float s = isCircle ? 6.2f : 5.0f;
                float ox = 1.0f;
                PointF[] pts = new PointF[] {
                    new PointF(cx - s * 0.72f + ox, cy - s),
                    new PointF(cx - s * 0.72f + ox, cy + s),
                    new PointF(cx + s * 1.05f + ox, cy)
                };
                using (SolidBrush br = new SolidBrush(color)) g.FillPolygon(br, pts);
            }
            else if (glyph == "⏸")
            {
                float barW = isCircle ? 3.2f : 2.6f;
                float barH = isCircle ? 12.0f : 9.6f;
                float gap = isCircle ? 3.2f : 2.6f;
                using (SolidBrush br = new SolidBrush(color))
                {
                    g.FillRectangle(br, cx - gap / 2f - barW, cy - barH / 2f, barW, barH);
                    g.FillRectangle(br, cx + gap / 2f, cy - barH / 2f, barW, barH);
                }
            }
            else if (glyph == "⏮")
            {
                float s = 4.6f;
                using (SolidBrush br = new SolidBrush(color))
                {
                    g.FillRectangle(br, cx - 5.2f, cy - s, 1.9f, s * 2f);
                    PointF[] pts = new PointF[] {
                        new PointF(cx + 4.8f, cy - s),
                        new PointF(cx + 4.8f, cy + s),
                        new PointF(cx - 2.6f, cy)
                    };
                    g.FillPolygon(br, pts);
                }
            }
            else if (glyph == "⏭")
            {
                float s = 4.6f;
                using (SolidBrush br = new SolidBrush(color))
                {
                    g.FillRectangle(br, cx + 3.3f, cy - s, 1.9f, s * 2f);
                    PointF[] pts = new PointF[] {
                        new PointF(cx - 4.8f, cy - s),
                        new PointF(cx - 4.8f, cy + s),
                        new PointF(cx + 2.6f, cy)
                    };
                    g.FillPolygon(br, pts);
                }
            }
            else if (glyph == "🔍")
            {
                using (Pen p = new Pen(color, 1.75f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    g.DrawEllipse(p, cx - 6.2f, cy - 6.2f, 10.2f, 10.2f);
                    g.DrawLine(p, cx + 2.4f, cy + 2.4f, cx + 6.4f, cy + 6.4f);
                }
            }
            else if (glyph == "✕" || glyph == "×")
            {
                float s = glyph == "×" ? 3.8f : 4.6f;
                using (Pen p = new Pen(color, 1.65f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    g.DrawLine(p, cx - s, cy - s, cx + s, cy + s);
                    g.DrawLine(p, cx + s, cy - s, cx - s, cy + s);
                }
            }
            else if (glyph == "🔀")
            {
                using (Pen p = new Pen(color, 1.55f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;
                    // Top-left to bottom-right curve
                    g.DrawLine(p, cx - 6f, cy - 3.5f, cx - 2.2f, cy - 3.5f);
                    g.DrawLine(p, cx - 2.2f, cy - 3.5f, cx + 2.2f, cy + 3.5f);
                    g.DrawLine(p, cx + 2.2f, cy + 3.5f, cx + 5.8f, cy + 3.5f);
                    // Bottom-left to top-right curve
                    g.DrawLine(p, cx - 6f, cy + 3.5f, cx - 2.2f, cy + 3.5f);
                    g.DrawLine(p, cx - 2.2f, cy + 3.5f, cx + 2.2f, cy - 3.5f);
                    g.DrawLine(p, cx + 2.2f, cy - 3.5f, cx + 5.8f, cy - 3.5f);
                    // Tiny arrowheads
                    g.DrawLine(p, cx + 3.6f, cy - 5.5f, cx + 6.0f, cy - 3.5f);
                    g.DrawLine(p, cx + 3.6f, cy - 1.5f, cx + 6.0f, cy - 3.5f);
                    g.DrawLine(p, cx + 3.6f, cy + 1.5f, cx + 6.0f, cy + 3.5f);
                    g.DrawLine(p, cx + 3.6f, cy + 5.5f, cx + 6.0f, cy + 3.5f);
                }
            }
            else if (glyph == "♥" || glyph == "♡")
            {
                using (GraphicsPath heart = new GraphicsPath())
                {
                    heart.AddBezier(cx, cy + 6f, cx - 10f, cy - 0.6f, cx - 5.4f, cy - 8.6f, cx, cy - 3f);
                    heart.AddBezier(cx, cy - 3f, cx + 5.4f, cy - 8.6f, cx + 10f, cy - 0.6f, cx, cy + 6f);
                    heart.CloseFigure();
                    using (Pen p = new Pen(color, 1.55f))
                    {
                        p.LineJoin = LineJoin.Round;
                        if (glyph == "♥") using (SolidBrush br = new SolidBrush(color)) g.FillPath(br, heart);
                        g.DrawPath(p, heart);
                    }
                }
            }
            else if (glyph == "♾")
            {
                using (Pen p = new Pen(color, 1.7f))
                using (GraphicsPath loop = new GraphicsPath())
                {
                    loop.AddBezier(cx, cy, cx + 2.6f, cy - 3.4f, cx + 4f, cy - 3.7f, cx + 4.6f, cy - 3.7f);
                    loop.AddBezier(cx + 4.6f, cy - 3.7f, cx + 8.4f, cy - 3.7f, cx + 8.4f, cy + 3.7f, cx + 4.6f, cy + 3.7f);
                    loop.AddBezier(cx + 4.6f, cy + 3.7f, cx + 2f, cy + 3.7f, cx - 2f, cy - 3.7f, cx - 4.6f, cy - 3.7f);
                    loop.AddBezier(cx - 4.6f, cy - 3.7f, cx - 8.4f, cy - 3.7f, cx - 8.4f, cy + 3.7f, cx - 4.6f, cy + 3.7f);
                    loop.AddBezier(cx - 4.6f, cy + 3.7f, cx - 4f, cy + 3.7f, cx - 2.6f, cy + 3.4f, cx, cy);
                    loop.CloseFigure();
                    p.LineJoin = LineJoin.Round;
                    g.DrawPath(p, loop);
                }
            }
            else if (glyph == "🔁" || glyph == "🔂")
            {
                using (Pen p = new Pen(color, 1.55f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;
                    g.DrawLines(p, new PointF[] { new PointF(cx - 6f, cy - 0.2f), new PointF(cx - 6f, cy - 3.6f), new PointF(cx + 5.6f, cy - 3.6f) });
                    g.DrawLines(p, new PointF[] { new PointF(cx + 3.6f, cy - 5.8f), new PointF(cx + 5.8f, cy - 3.6f), new PointF(cx + 3.6f, cy - 1.4f) });
                    g.DrawLines(p, new PointF[] { new PointF(cx + 6f, cy + 0.2f), new PointF(cx + 6f, cy + 3.6f), new PointF(cx - 5.6f, cy + 3.6f) });
                    g.DrawLines(p, new PointF[] { new PointF(cx - 3.6f, cy + 1.4f), new PointF(cx - 5.8f, cy + 3.6f), new PointF(cx - 3.6f, cy + 5.8f) });
                    if (glyph == "🔂") g.DrawLines(p, new PointF[] { new PointF(cx - 1.1f, cy - 0.5f), new PointF(cx + 0.2f, cy - 1.4f), new PointF(cx + 0.2f, cy + 1.6f) });
                }
            }
            else if (glyph == "⋯")
            {
                using (SolidBrush br = new SolidBrush(color))
                {
                    for (int i = -1; i <= 1; i++) g.FillEllipse(br, cx + i * 5f - 1.4f, cy - 1.4f, 2.8f, 2.8f);
                }
            }
            else if (glyph == "+" || glyph == "⌄" || glyph == "⌃" || glyph == "☰")
            {
                using (Pen p = new Pen(color, 1.7f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;
                    if (glyph == "+")
                    {
                        g.DrawLine(p, cx - 5.4f, cy, cx + 5.4f, cy);
                        g.DrawLine(p, cx, cy - 5.4f, cx, cy + 5.4f);
                    }
                    else if (glyph == "☰")
                    {
                        // Queue: lines with a small play triangle
                        g.DrawLine(p, cx - 6.2f, cy - 4.4f, cx + 6.2f, cy - 4.4f);
                        g.DrawLine(p, cx - 6.2f, cy, cx + 0.2f, cy);
                        g.DrawLine(p, cx - 6.2f, cy + 4.4f, cx + 0.2f, cy + 4.4f);
                        using (SolidBrush br = new SolidBrush(color))
                            g.FillPolygon(br, new PointF[] { new PointF(cx + 2.8f, cy - 1.4f), new PointF(cx + 2.8f, cy + 5.8f), new PointF(cx + 8f, cy + 2.2f) });
                    }
                    else
                    {
                        float d = turn >= 0f ? 1f - 2f * turn : glyph == "⌄" ? 1f : -1f;
                        g.DrawLines(p, new PointF[] { new PointF(cx - 5f, cy - 2.4f * d), new PointF(cx, cy + 2.6f * d), new PointF(cx + 5f, cy - 2.4f * d) });
                    }
                }
            }
            else if (glyph == "⇅")
            {
                using (Pen p = new Pen(color, 1.6f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;
                    g.DrawLine(p, cx - 3.4f, cy + 5f, cx - 3.4f, cy - 5f);
                    g.DrawLines(p, new PointF[] { new PointF(cx - 6f, cy - 2.4f), new PointF(cx - 3.4f, cy - 5f), new PointF(cx - 0.8f, cy - 2.4f) });
                    g.DrawLine(p, cx + 3.4f, cy - 5f, cx + 3.4f, cy + 5f);
                    g.DrawLines(p, new PointF[] { new PointF(cx + 0.8f, cy + 2.4f), new PointF(cx + 3.4f, cy + 5f), new PointF(cx + 6f, cy + 2.4f) });
                }
            }
            else if (glyph == "🎤")
            {
                using (Pen p = new Pen(color, 1.55f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    // Held at an angle: round head, slim handle
                    p.LineJoin = LineJoin.Round;
                    GraphicsState before = g.Save();
                    g.TranslateTransform(cx, cy);
                    g.ScaleTransform(0.8f, 0.8f);
                    g.TranslateTransform(-12f, -12f);
                    p.Width = 1.9f;
                    g.DrawArc(p, 11f, 3f, 10f, 10f, 168.5f, 293f);
                    using (GraphicsPath handle = new GraphicsPath())
                    {
                        handle.AddLine(15f, 12.9f, 11.1f, 9f);
                        handle.AddArc(3f, 17f, 4f, 4f, 225f, -180f);
                        handle.CloseFigure();
                        g.DrawPath(p, handle);
                    }
                    g.Restore(before);
                }
            }
            else if (glyph == "📱")
            {
                using (Pen p = new Pen(color, 1.4f))
                {
                    p.LineJoin = LineJoin.Round;
                    g.DrawLines(p, new PointF[] { new PointF(cx + 0.6f, cy + 2.4f), new PointF(cx - 7f, cy + 2.4f), new PointF(cx - 7f, cy - 5.4f), new PointF(cx + 5.4f, cy - 5.4f), new PointF(cx + 5.4f, cy - 3.6f) });
                    g.DrawLine(p, cx - 4.6f, cy + 5.2f, cx + 0.4f, cy + 5.2f);
                    g.DrawRectangle(p, cx + 2.6f, cy - 1.6f, 4.8f, 7.4f);
                }
            }
            else if (glyph == "🔊" || glyph == "🔉" || glyph == "🔇")
            {
                // Speaker body
                PointF[] spk = new PointF[] {
                    new PointF(cx - 6.0f, cy - 2.4f),
                    new PointF(cx - 3.0f, cy - 2.4f),
                    new PointF(cx + 0.4f, cy - 5.4f),
                    new PointF(cx + 0.4f, cy + 5.4f),
                    new PointF(cx - 3.0f, cy + 2.4f),
                    new PointF(cx - 6.0f, cy + 2.4f)
                };
                using (SolidBrush br = new SolidBrush(color)) g.FillPolygon(br, spk);

                using (Pen p = new Pen(color, 1.45f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    if (glyph == "🔇")
                    {
                        g.DrawLine(p, cx + 2.6f, cy - 2.6f, cx + 6.8f, cy + 2.6f);
                        g.DrawLine(p, cx + 6.8f, cy - 2.6f, cx + 2.6f, cy + 2.6f);
                    }
                    else
                    {
                        g.DrawArc(p, cx - 0.8f, cy - 3.2f, 4.6f, 6.4f, -55, 110);
                        if (wave > 0f)
                        {
                            p.Color = GdiHelpers.Fade(color, wave);
                            g.DrawArc(p, cx + 0.2f, cy - 5.4f, 6.8f, 10.8f, -55, 110);
                        }
                    }
                }
            }
        }
    }

    // --- Sleek Custom-Drawn Flat Pill Slider (Progress & Volume) ---
    internal class ModernSlider : Control
    {
        public float Value = 0f; // 0.0 .. 1.0
        public Color TrackColor = Theme.Track;
        public Color FillColor = Theme.Green;
        public Color FillHoverColor = Theme.SliderHover;
        public Color ThumbColor = Color.White; // dark mode; a white thumb would vanish in light mode
        public int BarHeight = 4;
        public bool AlwaysShowThumb = false;
        public float Alpha = 1f;
        public bool IsInteractive = true;

        public event EventHandler<float> ValueChangedByUser;
        public event EventHandler<float> ValueCommittedByUser;

        // The drawn position follows Value in a few milliseconds instead of jumping; one timer, only while something moves
        [DllImport("dwmapi.dll")] private static extern int DwmFlush();
        [DllImport("winmm.dll")] private static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] private static extern int timeEndPeriod(int ms);
        public event EventHandler ShownChanged;
        private float shown = 0f;   // drawn position
        private float grown = 0f;   // 0 = at rest, 1 = under the mouse: size and color of the thumb
        private Timer motionTimer;
        private long lastStep = 0;

        public float Shown { get { return shown; } }
        public bool Held { get { return dragging; } }

        private bool hovering = false;
        private bool dragging = false;

        public ModernSlider()
        {
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.ResizeRedraw, true);
            this.BackColor = Color.Transparent;
            this.Cursor = Cursors.Hand;
        }

        public void SetValue(float v)
        {
            if (dragging) return;
            float clamped = Math.Max(0f, Math.Min(1f, v));
            if (Math.Abs(clamped - Value) > 0.001f)
            {
                Value = clamped;
                // The running song moves by less than a pixel each time, that needs no animation
                bool far = Math.Abs(Value - shown) * Width > 2f * GdiHelpers.UiScale;
                if (far || Moving) StartMotion();
                else Show(Value);
            }
        }

        private bool Moving { get { return motionTimer != null && motionTimer.Enabled; } }

        private void Show(float value)
        {
            shown = value;
            Invalidate();
            if (ShownChanged != null) ShownChanged(this, EventArgs.Empty);
        }

        private void StartMotion()
        {
            if (Moving) return;
            if (!this.Visible || !this.IsHandleCreated) { EndMotion(); return; }
            if (motionTimer == null)
            {
                motionTimer = new Timer();
                motionTimer.Interval = 10;
                motionTimer.Tick += delegate
                {
                    Step();
                    if (Moving) DwmFlush(); // one step per screen frame
                };
            }
            lastStep = 0;
            timeBeginPeriod(1);
            motionTimer.Start();
        }

        private void EndMotion()
        {
            if (Moving)
            {
                motionTimer.Stop();
                timeEndPeriod(1);
            }
            grown = hovering || dragging ? 1f : 0f;
            Show(Value);
        }

        private void Step()
        {
            if (!this.Visible) { EndMotion(); return; }
            long now = Stopwatch.GetTimestamp();
            float dt = lastStep == 0 ? 8f : Math.Min(34f, (now - lastStep) * 1000f / Stopwatch.Frequency);
            lastStep = now;
            float goal = hovering || dragging ? 1f : 0f;
            grown += (goal - grown) * (1f - (float)Math.Exp(-dt / 45f));
            float next = shown + (Value - shown) * (1f - (float)Math.Exp(-dt / (dragging ? 14f : 55f))); // close to the mouse while held
            if (Math.Abs(Value - next) * Width < 0.15f && Math.Abs(goal - grown) < 0.02f) EndMotion();
            else Show(next);
            this.Update();
        }

        // Mouse messages come before timers: without this a fast hand would leave no time for drawing
        private void Follow()
        {
            StartMotion();
            if (Moving && lastStep != 0 && (Stopwatch.GetTimestamp() - lastStep) * 1000 / Stopwatch.Frequency >= 7) Step();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && motionTimer != null)
            {
                if (Moving) timeEndPeriod(1);
                motionTimer.Dispose();
                motionTimer = null;
            }
            base.Dispose(disposing);
        }

        private float PosToVal(int x)
        {
            float pad = 6f * GdiHelpers.UiScale;
            float usable = Math.Max(1f, Width - pad * 2);
            return Math.Max(0f, Math.Min(1f, (x - pad) / usable));
        }

        protected override void OnMouseEnter(EventArgs e) { hovering = true; StartMotion(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovering = false; StartMotion(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (!IsInteractive || e.Button != MouseButtons.Left) return;
            dragging = true;
            Value = PosToVal(e.X);
            StartMotion();
            if (ValueChangedByUser != null) ValueChangedByUser(this, Value);
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
            {
                Value = PosToVal(e.X);
                Follow();
                if (ValueChangedByUser != null) ValueChangedByUser(this, Value);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging)
            {
                dragging = false;
                Value = PosToVal(e.X);
                StartMotion();
                if (ValueChangedByUser != null) ValueChangedByUser(this, Value);
                if (ValueCommittedByUser != null) ValueCommittedByUser(this, Value);
            }
            base.OnMouseUp(e);
        }

        // E.g. another window came to the front: the mouse button will never be reported as released here
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!dragging || this.Capture) return;
            dragging = false;
            StartMotion();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float f = GdiHelpers.UiScale;
            float w = Width / f, h = Height / f;
            g.ScaleTransform(f, f);
            int pad = 6;
            float trackW = Math.Max(1f, w - pad * 2);
            float trackY = (h - BarHeight) / 2f;

            using (SolidBrush br = new SolidBrush(GdiHelpers.Fade(TrackColor, Alpha)))
            using (GraphicsPath gp = GdiHelpers.CreatePill(pad, trackY, trackW, BarHeight))
            {
                g.FillPath(br, gp);
            }

            float fillW = trackW * Math.Max(0f, Math.Min(1f, shown));
            Color fc = GdiHelpers.Mix(FillColor, FillHoverColor, grown);
            if (fillW > 1f)
            {
                using (SolidBrush br = new SolidBrush(GdiHelpers.Fade(fc, Alpha)))
                using (GraphicsPath gp = GdiHelpers.CreatePill(pad, trackY, fillW, BarHeight))
                {
                    g.FillPath(br, gp);
                }
            }

            float d = AlwaysShowThumb ? (Theme.Light ? 11f + grown : 10f + 2f * grown) : 11f * grown;
            if (d < 1f) return;
            float cx = pad + fillW;
            float cy = h / 2f;
            if (Theme.Light)
            {
                // White edge around the thumb: it stands out from the bar and from every album color
                using (SolidBrush br = new SolidBrush(GdiHelpers.Fade(Color.White, Alpha))) g.FillEllipse(br, cx - d / 2f, cy - d / 2f, d, d);
                d -= Math.Min(3f, d * 0.3f);
            }
            using (SolidBrush br = new SolidBrush(GdiHelpers.Fade(Theme.Light ? fc : ThumbColor, Alpha)))
            {
                g.FillEllipse(br, cx - d / 2f, cy - d / 2f, d, d);
            }
        }
    }

    // --- Drawer while it opens or closes ---
    // A see-through window next to the header. Windows shows its shape and its content in one step, so no
    // frame has the one without the other. The rows glide in one after the other from the header, and the
    // outer end (footer, or the tabs when it opens upwards) rides along with the moving edge.
    internal class DrawerGhost : Form
    {
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int W, H; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFO { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, X, Y, Used, Important, Colors; }
        [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref POINT pos, ref SIZE size, IntPtr src, ref POINT srcPos, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO info, int usage, out IntPtr bits, IntPtr section, int offset);

        public float Progress;    // 0 = closed, 1 = open (already eased)
        public float RowTime;     // 0..1, evenly over the opening; the rows follow it one after the other
        public bool Opening;
        public bool Up;           // the drawer is above the header: everything mirrored
        public bool Still;        // only the picture as it is, with round corners below
        public int RowsTop;       // first list row
        public int FooterHeight;
        public Color Back;
        public Color Border;
        public Color Glow;        // tint next to the header, runs out over GlowHeight; 0: none
        public int GlowHeight;
        private Bitmap picture;
        private Bitmap frame;
        private IntPtr dc, dib, oldObject;

        public DrawerGhost()
        {
            this.FormBorderStyle = FormBorderStyle.None;
            this.ShowInTaskbar = false;
            this.StartPosition = FormStartPosition.Manual;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x20 | 0x8000000 | 0x80 | 0x8; // layered, clicks go through, never active, not in Alt+Tab, always on top as its owner
                return cp;
            }
        }

        public void SetPicture(Bitmap p)
        {
            if (picture != null) picture.Dispose();
            picture = p;
            if (frame != null && (p == null || frame.Width != p.Width || frame.Height != p.Height)) FreeFrame();
            if (p == null || frame != null) return;
            BITMAPINFO info = new BITMAPINFO();
            info.Size = 40;
            info.Width = p.Width;
            info.Height = -p.Height;
            info.Planes = 1;
            info.BitCount = 32;
            IntPtr bits;
            dc = CreateCompatibleDC(IntPtr.Zero);
            dib = CreateDIBSection(dc, ref info, 0, out bits, IntPtr.Zero, 0);
            oldObject = SelectObject(dc, dib);
            frame = new Bitmap(p.Width, p.Height, p.Width * 4, PixelFormat.Format32bppPArgb, bits);
        }

        private void FreeFrame()
        {
            frame.Dispose();
            frame = null;
            SelectObject(dc, oldObject);
            DeleteObject(dib);
            DeleteDC(dc);
        }

        public void Render(int left, int top, double opacity)
        {
            using (Graphics g = Graphics.FromImage(frame)) Draw(g, frame.Width, frame.Height);
            POINT pos = new POINT(), zero = new POINT();
            pos.X = left;
            pos.Y = top;
            SIZE size = new SIZE();
            size.W = frame.Width;
            size.H = frame.Height;
            BLENDFUNCTION blend = new BLENDFUNCTION();
            blend.Alpha = (byte)Math.Round(255 * opacity);
            blend.Format = 1;
            UpdateLayeredWindow(this.Handle, IntPtr.Zero, ref pos, ref size, dc, ref zero, 0, ref blend, 2);
        }

        private void Draw(Graphics g, int w, int h)
        {
            g.Clear(Color.Transparent);
            if (Still)
            {
                float r = 16f * GdiHelpers.UiScale;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(0, -2f * r, w, h + 2f * r), r)) GdiHelpers.FillPicture(g, picture, new RectangleF(0, 0, w, h), path, null);
                g.PixelOffsetMode = PixelOffsetMode.Default;
                return;
            }
            float open = (float)Math.Round(h * Progress); // whole pixels, as the outline of the header
            if (open < 1f) return;
            float radius = 16f * GdiHelpers.UiScale;
            // The side at the header has no corners of its own: the shape goes on beyond it
            RectangleF shape = Up ? new RectangleF(0f, h - open, w, open + 2f * radius) : new RectangleF(0f, -2f * radius, w, open + 2f * radius);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(shape, radius))
            using (SolidBrush b = new SolidBrush(Back)) g.FillPath(b, path);

            using (GraphicsPath inner = GdiHelpers.CreateRoundRect(RectangleF.Inflate(shape, -1f, -1f), radius - 1f)) g.SetClip(inner);
            g.SmoothingMode = SmoothingMode.None;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            DrawGlow(g, w, 1f);
            int row = GdiHelpers.S(52);
            int rowsEnd = h - FooterHeight;
            int rows = (rowsEnd - RowsTop + row - 1) / row;
            for (int i = 0; i < rows; i++)
            {
                int y = RowsTop + i * row;
                DrawSlice(g, w, y, y, Math.Min(row, rowsEnd - y), Appear(Up ? rows - i : i + 1), true);
            }
            float edge = Math.Max(0f, Math.Min(1f, Progress * 2f - 0.2f));
            if (Up)
            {
                DrawSlice(g, w, rowsEnd, rowsEnd, FooterHeight, Appear(0), true);
                DrawSlice(g, w, 0, h - (int)Math.Round(open), RowsTop, edge, false);
            }
            else
            {
                float top = Appear(0);
                DrawSlice(g, w, 0, 0, RowsTop, top, true);
                if (top > 0f) DrawGlow(g, w, 1f - top); // under the veil it would be missing
                DrawSlice(g, w, rowsEnd, (int)Math.Round(open) - FooterHeight, FooterHeight, edge, false);
            }
            g.ResetClip();
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(0.5f, shape.Y + 0.5f, w - 1f, shape.Height - 1f), radius - 0.5f))
            using (Pen p = new Pen(Border, 1f)) g.DrawPath(p, path);
        }

        private void DrawGlow(Graphics g, int w, float strength)
        {
            int alpha = (int)(Glow.A * strength);
            if (GlowHeight < 1 || alpha < 1) return;
            using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, -1, 1, GlowHeight + 1), Color.FromArgb(alpha, Glow), Color.FromArgb(0, Glow), LinearGradientMode.Vertical))
            {
                g.FillRectangle(b, 0, 0, w, GlowHeight);
            }
        }

        // Opening: each slice, counted from the header, starts a little later. Closing: all of them fade together.
        private float Appear(int index)
        {
            float q = Opening ? (RowTime - 0.05f * index) / 0.5f : (Progress - 0.1f) / 0.8f;
            q = Math.Max(0f, Math.Min(1f, q));
            return q * q * (3f - 2f * q);
        }

        private void DrawSlice(Graphics g, int w, int from, int to, int height, float visible, bool glide)
        {
            if (visible <= 0f) return;
            if (glide) to += (Up ? 1 : -1) * (int)Math.Round((1f - visible) * GdiHelpers.S(22));
            Rectangle r = new Rectangle(0, to, w, height);
            // Tabs and footer pass over the rows and have to cover them
            if (!glide) using (SolidBrush b = new SolidBrush(Back)) g.FillRectangle(b, r);
            g.DrawImage(picture, r, new Rectangle(0, from, w, height), GraphicsUnit.Pixel);
            if (visible < 1f) using (SolidBrush veil = new SolidBrush(Color.FromArgb((int)(255 * (1f - visible)), Back))) g.FillRectangle(veil, r);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) SetPicture(null);
            base.Dispose(disposing);
        }
    }

    // --- Smooth corners of the overlay ---
    // The shape of a window has hard steps: a pixel belongs to it or not. So the window keeps only the pixels that lie
    // completely inside, and the partly covered ones along the four arcs come from tiny see-through windows.
    internal class SmoothCorners : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int W, H; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BLENDFUNCTION { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)] private struct BITMAPINFO { public int Size, Width, Height; public short Planes, BitCount; public int Compression, SizeImage, X, Y, Used, Important, Colors; }
        [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref POINT pos, ref SIZE size, IntPtr src, ref POINT srcPos, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, int flags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int how);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFO info, int usage, out IntPtr bits, IntPtr section, int offset);
        [DllImport("gdi32.dll")] private static extern IntPtr ExtCreateRegion(IntPtr transform, int size, int[] data);

        private readonly NativeWindow[] windows = new NativeWindow[4]; // top left, top right, bottom left, bottom right
        private readonly bool[] shown = new bool[4];
        private float radius = -1f;
        private int n;          // side of a corner in pixels
        private byte[] cover;   // top left corner, row by row: how much of each pixel lies inside
        private int[] inset;    // for each row: pixels at its start that are not completely inside
        private int[] pixels;
        private IntPtr dc, dib, oldObject, bits;

        private void Prepare(float r)
        {
            if (r == radius) return;
            FreePicture();
            radius = r;
            n = (int)Math.Ceiling(r);
            cover = new byte[n * n];
            inset = new int[n];
            pixels = new int[n * n];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    int inside = 0;
                    for (int i = 0; i < 256; i++)
                    {
                        float dx = r - (x + (i % 16 + 0.5f) / 16f), dy = r - (y + (i / 16 + 0.5f) / 16f);
                        if (dx <= 0f || dy <= 0f || dx * dx + dy * dy <= r * r) inside++;
                    }
                    if (inside < 256) inset[y] = x + 1;
                    cover[y * n + x] = (byte)(inside == 256 ? 255 : Math.Min(254, inside)); // 255: belongs to the window itself
                }
            }
            BITMAPINFO info = new BITMAPINFO();
            info.Size = 40;
            info.Width = n;
            info.Height = -n;
            info.Planes = 1;
            info.BitCount = 32;
            dc = CreateCompatibleDC(IntPtr.Zero);
            dib = CreateDIBSection(dc, ref info, 0, out bits, IntPtr.Zero, 0);
            oldObject = SelectObject(dc, dib);
        }

        private void FreePicture()
        {
            if (dc == IntPtr.Zero) return;
            SelectObject(dc, oldObject);
            DeleteObject(dib);
            DeleteDC(dc);
            dc = IntPtr.Zero;
        }

        // The pixels that belong to the window itself
        public Region Inside(Rectangle shape, float r)
        {
            Prepare(r);
            int count = 2 * n + 1, at = 8;
            int[] data = new int[8 + 4 * count];
            data[0] = 32;
            data[1] = 1;
            data[2] = count;
            data[3] = 16 * count;
            data[4] = shape.Left; data[5] = shape.Top; data[6] = shape.Right; data[7] = shape.Bottom;
            for (int i = 0; i < count; i++)
            {
                int cut = i < n ? inset[i] : (i == n ? 0 : inset[2 * n - i]);
                data[at++] = shape.Left + cut;
                data[at++] = i <= n ? shape.Top + i : shape.Bottom - (2 * n + 1 - i);
                data[at++] = shape.Right - cut;
                data[at++] = i < n ? shape.Top + i + 1 : (i == n ? shape.Bottom - n : shape.Bottom - (2 * n - i));
            }
            IntPtr h = ExtCreateRegion(IntPtr.Zero, 4 * data.Length, data);
            try { return Region.FromHrgn(h); }
            finally { DeleteObject(h); }
        }

        // shape is relative to the window; what lies outside its height belongs to somebody else. color: by height in the window
        public void Draw(Form owner, Rectangle shape, float r, Func<int, Color> color)
        {
            Prepare(r);
            for (int i = 0; i < 4; i++)
            {
                bool right = (i & 1) != 0, bottom = (i & 2) != 0;
                int left = right ? shape.Right - n : shape.Left, top = bottom ? shape.Bottom - n : shape.Top;
                if (top + n <= 0 || top >= owner.Height) { Hide(i); continue; }
                for (int y = 0; y < n; y++)
                {
                    bool own = top + y >= 0 && top + y < owner.Height;
                    int row = (bottom ? n - 1 - y : y) * n;
                    Color c = own ? color(top + y) : Color.Empty;
                    for (int x = 0; x < n; x++)
                    {
                        int a = own ? cover[row + (right ? n - 1 - x : x)] : 0;
                        if (a == 255) a = 0; // the window itself is there
                        pixels[y * n + x] = a << 24 | c.R * a / 255 << 16 | c.G * a / 255 << 8 | c.B * a / 255;
                    }
                }
                Marshal.Copy(pixels, 0, bits, pixels.Length);
                POINT pos = new POINT(), zero = new POINT();
                pos.X = owner.Left + left;
                pos.Y = owner.Top + top;
                SIZE size = new SIZE();
                size.W = size.H = n;
                BLENDFUNCTION blend = new BLENDFUNCTION();
                blend.Alpha = (byte)Math.Round(255 * owner.Opacity);
                blend.Format = 1;
                UpdateLayeredWindow(WindowFor(i, owner), IntPtr.Zero, ref pos, ref size, dc, ref zero, 0, ref blend, 2);
                if (!shown[i]) ShowWindow(windows[i].Handle, 8); // without activating it
                shown[i] = true;
            }
        }

        public void Move(Form owner, Rectangle shape)
        {
            for (int i = 0; i < 4; i++)
            {
                if (!shown[i]) continue;
                int left = (i & 1) != 0 ? shape.Right - n : shape.Left, top = (i & 2) != 0 ? shape.Bottom - n : shape.Top;
                SetWindowPos(windows[i].Handle, IntPtr.Zero, owner.Left + left, owner.Top + top, 0, 0, 0x1 | 0x4 | 0x10);
            }
        }

        public void Hide()
        {
            for (int i = 0; i < 4; i++) Hide(i);
        }

        private void Hide(int i)
        {
            if (shown[i] && windows[i].Handle != IntPtr.Zero) ShowWindow(windows[i].Handle, 0);
            shown[i] = false;
        }

        private IntPtr WindowFor(int i, Form owner)
        {
            if (windows[i] == null) windows[i] = new NativeWindow();
            if (windows[i].Handle == IntPtr.Zero)
            {
                shown[i] = false;
                CreateParams cp = new CreateParams();
                cp.Parent = owner.Handle; // its owner: they stay directly above it
                cp.Style = unchecked((int)0x80000000);
                cp.ExStyle = 0x80000 | 0x20 | 0x8000000 | 0x80 | (owner.TopMost ? 0x8 : 0); // see DrawerGhost
                windows[i].CreateHandle(cp);
            }
            return windows[i].Handle;
        }

        public void Dispose()
        {
            for (int i = 0; i < 4; i++) if (windows[i] != null && windows[i].Handle != IntPtr.Zero) windows[i].DestroyHandle();
            FreePicture();
        }
    }

    // --- Silky-Smooth 100% Double-Buffered Custom Track & Playlist List ---
    // Replaces standard WinForms ListBox: zero WM_ERASEBKGND flicker, zero native scrollbar,
    // zero per-paint Font/Brush leaks, targeted dirty-rect hover invalidation, smooth scrolling.
    internal class ModernTrackList : Control
    {
        public event EventHandler<TrackClickEventArgs> ItemActivated;
        public event EventHandler<TrackClickEventArgs> ContextRequested; // right click

        private static int ItemHeight { get { return GdiHelpers.S(52); } }
        private static int ScrollHitWidth { get { return GdiHelpers.S(14); } }

        private List<MediaItem> items = new List<MediaItem>();
        private string currentTrackUri = "";
        private bool isPlaying = false;
        private string emptyText = "";

        private float scrollY = 0f;
        private float targetScrollY = 0f;
        private int hovered = -1;
        private int hoveredIndex
        {
            get { return hovered; }
            set
            {
                if (hovered == value) return;
                Touch(ItemAt(hovered));
                Touch(ItemAt(value));
                hovered = value;
            }
        }
        private int pressedIndex = -1;

        private bool scrollHover = false;
        private bool scrollDragging = false;
        private float dragStartMouseY = 0f;
        private float dragStartScrollY = 0f;

        private Timer scrollTimer;

        // --- Rows in motion: a new list gliding in, and a song dragged to another place ---
        // One timer for both; it runs only while something really moves, one step per screen frame.
        [DllImport("dwmapi.dll")] private static extern int DwmFlush();
        [DllImport("winmm.dll")] private static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] private static extern int timeEndPeriod(int ms);
        private const float EnterRowMs = 180f;
        private Timer motionTimer;
        private long motionLastTick = 0;
        private float enterMs = -1f;      // -1: no list is gliding in
        private bool replacedEmpty = true;

        public event EventHandler OrderChanged; // the person dragged a song, Items holds the new order
        private bool canReorder = false;
        private float pressY = 0f;
        private int dragIndex = -1;       // row on top of the others: held by the mouse or gliding to its place
        private bool dragActive = false;  // held by the mouse
        private int dragTo = -1;
        private float dragMouseY = 0f;
        private float dragGrabY = 0f;     // where the row was taken
        private float[] rowShift = null;  // distance of each row from its place

        // --- Small changes of single rows: under the mouse, the button of the playlist choice, a cover that has arrived ---
        private class RowLook
        {
            public float Over;          // 0..1: under the mouse
            public float Fill;          // 0..1: the round button is filled
            public int Sign, OldSign;   // what is drawn in it, see SignOf
            public float Swap = 1f;     // 0..1: from the old sign to the new one
        }

        private readonly Dictionary<MediaItem, RowLook> looks = new Dictionary<MediaItem, RowLook>(); // only rows that are changing
        private readonly Dictionary<string, float> newThumbs = new Dictionary<string, float>();       // covers fading in, 0..1
        public bool Calm = false; // the drawer moves: nothing else does

        // Rows gliding together after a song has gone
        private const float CloseMs = 260f;
        private float closeMs = -1f;
        private float[] closeFrom = null;  // distance of each row from its place at the beginning
        private readonly List<KeyValuePair<MediaItem, float>> leaving = new List<KeyValuePair<MediaItem, float>>(); // gone songs and where they were

        private MediaItem ItemAt(int index) { return index >= 0 && index < items.Count ? items[index] : null; }

        // Call before the change: remembers how the row looks now
        private void Touch(MediaItem item)
        {
            if (item == null || Calm || !this.Visible || !this.IsHandleCreated) return;
            if (!looks.ContainsKey(item)) looks[item] = LookNow(item);
            StartMotion();
        }

        private RowLook LookNow(MediaItem item)
        {
            RowLook look = new RowLook();
            bool isHover = item == ItemAt(hovered);
            look.Over = isHover ? 1f : 0f;
            look.Sign = look.OldSign = SignOf(item, isHover);
            look.Fill = IsFilled(look.Sign, isHover) ? 1f : 0f;
            return look;
        }

        // 0 plus, 1 on its way, 2 check mark, 3 minus
        private int SignOf(MediaItem item, bool isHover)
        {
            if (!pickMode) return 0;
            int mark = PickMark(item.PlaylistId);
            return mark < 0 ? 0 : mark == 0 ? 1 : OffersRemoval(mark, isHover) ? 3 : 2;
        }

        private static bool IsFilled(int sign, bool isHover) { return sign >= 2 || (sign == 0 && isHover); }

        private static bool Glide(ref float value, float to, float dt, float ms)
        {
            value += (to - value) * (1f - (float)Math.Exp(-dt / ms));
            if (Math.Abs(to - value) < 0.02f) value = to;
            return value != to;
        }

        // False as soon as no row changes any more
        private bool StepLooks(float dt)
        {
            if (looks.Count == 0 && newThumbs.Count == 0) return false;
            int first = Math.Max(0, (int)(scrollY / ItemHeight));
            for (int i = first; i < items.Count && i <= first + VisibleRows; i++)
            {
                if (items[i] != null && (looks.ContainsKey(items[i]) || (items[i].ImageUrl != null && newThumbs.ContainsKey(items[i].ImageUrl)))) InvalidateRow(i);
            }
            MediaItem under = ItemAt(hovered);
            foreach (MediaItem item in new List<MediaItem>(looks.Keys))
            {
                RowLook look = looks[item];
                bool isHover = item == under;
                int sign = SignOf(item, isHover);
                if (sign != look.Sign)
                {
                    look.OldSign = look.Sign;
                    look.Sign = sign;
                    look.Swap = 0f;
                }
                bool more = Glide(ref look.Over, isHover ? 1f : 0f, dt, isHover ? 28f : 55f);
                more |= Glide(ref look.Fill, IsFilled(sign, isHover) ? 1f : 0f, dt, 50f);
                look.Swap = Math.Min(1f, look.Swap + dt / 220f);
                if (!more && look.Swap >= 1f) looks.Remove(item);
            }
            foreach (string url in new List<string>(newThumbs.Keys))
            {
                float shown = newThumbs[url] + dt / 180f;
                if (shown >= 1f) newThumbs.Remove(url);
                else newThumbs[url] = shown;
            }
            return looks.Count > 0 || newThumbs.Count > 0;
        }

        // Call after SetItems and ScrollTo: the rows that are still there glide from where they were, the others fade away
        public void CloseGaps(List<MediaItem> before, float scrollBefore)
        {
            if (items.Count == 0 || Calm || !this.Visible || !this.IsHandleCreated) return;
            Dictionary<MediaItem, int> was = new Dictionary<MediaItem, int>();
            for (int i = 0; i < before.Count; i++) was[before[i]] = i;
            closeFrom = new float[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                int old;
                if (!was.TryGetValue(items[i], out old)) continue;
                was.Remove(items[i]);
                closeFrom[i] = Clamp((old * ItemHeight - scrollBefore) - (i * ItemHeight - scrollY), -Height, Height);
            }
            leaving.Clear();
            foreach (KeyValuePair<MediaItem, int> gone in was)
            {
                float top = gone.Value * ItemHeight - scrollBefore;
                if (top > -ItemHeight && top < Height) leaving.Add(new KeyValuePair<MediaItem, float>(gone.Key, top));
            }
            closeMs = 0f;
            StartMotion();
        }

        // Way that is left after closeMs, 1..0
        private float CloseLeft
        {
            get
            {
                float t = Clamp(closeMs / CloseMs, 0f, 1f);
                return 1f - t * t * (3f - 2f * t);
            }
        }

        // Choosing a playlist for a song: own look, "+" instead of play
        private bool pickMode = false;
        private readonly Dictionary<string, int> pickMarks = new Dictionary<string, int>(); // playlist id -> how often the song is in it (0: on its way)
        private DateTime pickAddedUtc = DateTime.MinValue; // the check mark is seen first, then what a further click does

        public bool PickMode
        {
            get { return pickMode; }
            set
            {
                if (pickMode == value) return;
                pickMode = value;
                pickMarks.Clear();
                looks.Clear();
                Invalidate();
            }
        }

        public bool CanReorder
        {
            get { return canReorder; }
            set
            {
                if (canReorder == value) return;
                canReorder = value;
                EndMotion();
            }
        }

        // -1: not in it, or not known yet
        public int PickMark(string playlistId)
        {
            int count;
            return pickMarks.TryGetValue(playlistId ?? "", out count) ? count : -1;
        }

        public void SetPickMark(string playlistId, int count, bool justAdded = false)
        {
            foreach (MediaItem item in items) if (item != null && item.PlaylistId == playlistId) Touch(item);
            if (count >= 0) pickMarks[playlistId ?? ""] = count;
            else pickMarks.Remove(playlistId ?? "");
            if (justAdded) pickAddedUtc = DateTime.UtcNow;
            Invalidate();
        }

        private bool OffersRemoval(int mark, bool isHover) { return mark > 0 && isHover && (DateTime.UtcNow - pickAddedUtc).TotalMilliseconds > 1500; }

        private string PickText(MediaItem item, bool isHover)
        {
            int mark = PickMark(item.PlaylistId);
            if (OffersRemoval(mark, isHover)) return mark == 1 ? Lang.T("Klicken zum Entfernen", "Click to remove") : Lang.T("Klicken entfernt alle " + mark, "Click removes all " + mark);
            string count = item.Duration ?? "";
            if (mark <= 0) return count != "" ? count : item.Subtitle;
            return (count != "" ? count + "  •  " : "") + (mark == 1 ? Lang.T("Schon drin", "Already in it") : Lang.T(mark + "× drin", mark + "× in it"));
        }

        public void ClearPickMarks() { pickMarks.Clear(); looks.Clear(); Invalidate(); }

        // True if the last SetItems filled an empty list
        public bool ReplacedEmpty { get { return replacedEmpty; } }

        // The visible rows glide in from the right, one after the other
        public void PlayEntrance()
        {
            if (items.Count == 0 || !this.Visible) return;
            enterMs = 0f;
            StartMotion();
        }

        // Everything to its final place at once; a song still held by the mouse goes back
        public void EndMotion()
        {
            if (enterMs < 0f && dragIndex < 0 && closeMs < 0f && looks.Count == 0 && newThumbs.Count == 0) return;
            looks.Clear();
            newThumbs.Clear();
            closeMs = -1f;
            closeFrom = null;
            leaving.Clear();
            enterMs = -1f;
            dragActive = false;
            dragIndex = -1;
            rowShift = null;
            StopMotion();
            Invalidate();
        }

        private void StartMotion()
        {
            if (motionTimer == null)
            {
                motionTimer = new Timer();
                motionTimer.Interval = 10;
                motionTimer.Tick += delegate { StepMotion(); };
            }
            if (motionTimer.Enabled) return;
            motionLastTick = 0;
            timeBeginPeriod(1);
            motionTimer.Start();
        }

        private void StopMotion()
        {
            if (motionTimer == null || !motionTimer.Enabled) return;
            motionTimer.Stop();
            timeEndPeriod(1);
        }

        private void StepMotion()
        {
            if (!this.Visible) { EndMotion(); return; }
            // Counts at most two screen frames per step: after a delay it goes on from there instead of jumping
            long now = Stopwatch.GetTimestamp();
            float dt = motionLastTick == 0 ? 8f : Math.Min(34f, (now - motionLastTick) * 1000f / Stopwatch.Frequency);
            motionLastTick = now;
            bool entering = enterMs >= 0f;
            if (entering)
            {
                enterMs += dt;
                if (enterMs >= EnterRowMs + EnterStepMs * (VisibleRows - 1)) enterMs = -1f;
            }
            if (closeMs >= 0f && (closeMs += dt) >= CloseMs)
            {
                closeMs = -1f;
                closeFrom = null;
                leaving.Clear();
                UpdateHoverFromCursor();
                Invalidate();
            }
            bool all = enterMs >= 0f || dragIndex >= 0 || closeMs >= 0f || entering;
            bool moving = dragIndex >= 0 && StepDrag(dt);
            bool changing = StepLooks(dt);
            if (enterMs < 0f && closeMs < 0f && !moving && !changing) StopMotion();
            if (all) Invalidate();
            if (scrollTimer.Enabled) return; // scrolling draws everything anyway, once per screen frame
            this.Update();
            DwmFlush();
        }

        private int VisibleRows { get { return Height / ItemHeight + 1; } }

        // Delay from row to row; shorter in a tall list, so that the whole way stays under 400 ms
        private float EnterStepMs { get { return Math.Min(27f, 200f / VisibleRows); } }

        // 0 = not there yet, 1 = in place
        private float Entered(int index)
        {
            if (enterMs < 0f) return 1f;
            int row = Math.Min(VisibleRows - 1, index - (int)Math.Floor(scrollY / ItemHeight));
            float q = 1f - Clamp((enterMs - EnterStepMs * row) / EnterRowMs, 0f, 1f);
            return 1f - q * q * q;
        }

        private bool IsCurrent(MediaItem item)
        {
            return item != null && !item.IsPlaylist && !string.IsNullOrEmpty(currentTrackUri) && item.Uri == currentTrackUri;
        }

        private float DragTop { get { return Clamp(dragMouseY - dragGrabY, -ItemHeight * 0.3f, Height - ItemHeight * 0.7f); } }

        private void StartDrag(int index)
        {
            StopScroll();
            targetScrollY = scrollY;
            rowShift = new float[items.Count];
            dragGrabY = pressY - (index * ItemHeight - scrollY);
            dragIndex = dragTo = index;
            dragActive = true;
            pressedIndex = -1;
            hoveredIndex = -1;
            this.Capture = true;
            this.Cursor = Cursors.SizeNS;
        }

        // Way the row has to make for the dragged one
        private float ShiftFor(int i)
        {
            if (!dragActive || i == dragIndex) return 0f;
            if (i > dragIndex && i <= dragTo) return -ItemHeight;
            if (i < dragIndex && i >= dragTo) return ItemHeight;
            return 0f;
        }

        // False as soon as nothing moves any more
        private bool StepDrag(float dt)
        {
            bool moving = false;
            if (dragActive)
            {
                // At the edges the list scrolls, faster the further out the mouse is
                float zone = ItemHeight * 0.6f;
                float push = dragMouseY < zone ? (dragMouseY - zone) / zone : (dragMouseY > Height - zone ? (dragMouseY - Height + zone) / zone : 0f);
                float y = Clamp(scrollY + Clamp(push, -1.6f, 1.6f) * ItemHeight * 0.008f * dt, 0f, MaxScroll);
                if (push != 0f && y != scrollY)
                {
                    scrollY = targetScrollY = y;
                    moving = true;
                }
                dragTo = (int)Clamp((DragTop + scrollY + ItemHeight / 2f) / ItemHeight, 0f, items.Count - 1);
            }
            float k = 1f - (float)Math.Exp(-dt / 45f);
            for (int i = 0; i < rowShift.Length; i++)
            {
                float diff = ShiftFor(i) - rowShift[i];
                if (diff == 0f) continue;
                if (Math.Abs(diff) < 0.5f) rowShift[i] += diff;
                else { rowShift[i] += diff * k; moving = true; }
            }
            if (!dragActive && !moving)
            {
                dragIndex = -1;
                rowShift = null;
                UpdateHoverFromCursor();
            }
            return moving;
        }

        // From here on the row glides from the mouse to its place
        private void DropDrag(bool keep)
        {
            int from = dragIndex;
            int to = keep ? dragTo : from;
            float top = DragTop + scrollY;
            if (to != from)
            {
                List<float> shifts = new List<float>(rowShift);
                for (int i = 0; i < shifts.Count; i++) shifts[i] -= ShiftFor(i);
                shifts.RemoveAt(from);
                shifts.Insert(to, 0f);
                rowShift = shifts.ToArray();
                MediaItem moved = items[from];
                items.RemoveAt(from);
                items.Insert(to, moved);
                ContentVersion++;
            }
            rowShift[to] = top - to * ItemHeight;
            dragActive = false;
            dragIndex = to;
            this.Capture = false;
            this.Cursor = Cursors.Default;
            StartMotion();
            if (to != from && OrderChanged != null) OrderChanged(this, EventArgs.Empty);
        }

        // Escape: the song goes back. False if none is being dragged.
        public bool CancelDrag()
        {
            if (!dragActive) return false;
            DropDrag(false);
            return true;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (this.Capture) return;
            if (dragActive) CancelDrag(); // e.g. another window came to the front
            if (scrollDragging) { scrollDragging = false; Invalidate(); }
        }

        // Cached GDI resources (created once, disposed in Dispose)
        private Font fontTitle;
        private Font fontSubtitle;
        private Font fontDuration;
        private Font fontEmpty;


        private Color colBg = Theme.Main;
        private Color colAccent = Theme.Green;
        private Color colAccentFg = Theme.OnAccent;
        private Color colTextPrimary = Theme.TextPrimary;
        private Color colTextMuted = Theme.TextMuted;
        private Color colTextMutedHover = Theme.TextMutedHover;
        private Color colTextDim = Theme.TextDim;

        private readonly SolidBrush brCardHover;
        private readonly SolidBrush brCardPress;
        private SolidBrush brCardPlaying;
        private SolidBrush brCardPlayingHover;
        private SolidBrush brCardPlayingPress;
        private readonly SolidBrush brBadgeIdle;
        private SolidBrush brBadgeActive;
        private SolidBrush brBadgeHover;
        private SolidBrush brGlyphActive;
        private readonly SolidBrush brGlyphWhite;
        private readonly SolidBrush brGlyphMuted;
        private readonly SolidBrush brThumbScrim;
        private readonly SolidBrush brScrollTrack;
        private readonly SolidBrush brScrollThumbIdle;
        private readonly SolidBrush brScrollThumbHover;
        private SolidBrush brScrollThumbDrag;

        private readonly Pen penCardHoverBorder;
        private Pen penCardPlayingBorder;
        private Pen penCardPlayingHoverBorder;
        private readonly Pen penBadgeIdleBorder;
        private readonly Pen penThumbBorder;
        private readonly Pen penGlyphMuted;
        private Pen penGlyphActive;

        // Bounded async thumbnail cache (max 80 entries at 76x76 px, max 4 parallel downloads).
        // The cache itself belongs to the UI thread: a picture must not be disposed while OnPaint draws it.
        private const int MaxThumbCache = 80;
        private const int MaxThumbWorkers = 4;
        private readonly Dictionary<string, Bitmap> thumbCache = new Dictionary<string, Bitmap>();
        private readonly LinkedList<string> thumbOrder = new LinkedList<string>();
        private readonly object thumbLock = new object(); // guards the three below
        private readonly HashSet<string> thumbInFlight = new HashSet<string>();
        private readonly List<string> thumbQueue = new List<string>(); // newest last, loaded first: those rows are on the screen
        private int thumbWorkers = 0;
        private volatile bool isDisposedFlag = false;

        public ModernTrackList()
        {
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw |
                ControlStyles.Selectable, true);
            this.BackColor = colBg;

            CreateFonts();

            brCardHover = new SolidBrush(Theme.RowHover);
            brCardPress = new SolidBrush(Theme.RowPress);
            brBadgeIdle = new SolidBrush(Theme.Badge);
            brGlyphWhite = new SolidBrush(Color.White);
            brGlyphMuted = new SolidBrush(colTextMuted);
            brThumbScrim = new SolidBrush(Color.FromArgb(148, 10, 12, 11));
            brScrollTrack = new SolidBrush(Theme.Surface);
            brScrollThumbIdle = new SolidBrush(Theme.ScrollIdle);
            brScrollThumbHover = new SolidBrush(Theme.ScrollHover);

            penCardHoverBorder = new Pen(Theme.RowBorder, 1f);
            penBadgeIdleBorder = new Pen(Theme.BorderButton, 1f);
            penThumbBorder = new Pen(Theme.BorderThumb, 1f);
            penGlyphMuted = new Pen(colTextMuted, 1.55f);
            penGlyphMuted.StartCap = LineCap.Round;
            penGlyphMuted.EndCap = LineCap.Round;

            RebuildAccentResources(colAccent, colAccentFg);

            scrollTimer = new Timer();
            scrollTimer.Interval = 10;
            scrollTimer.Tick += ScrollTimer_Tick;
        }

        private void CreateFonts()
        {
            float f = GdiHelpers.UiScale;
            fontTitle = GdiHelpers.MakeFont(Typeface.Strong, 9.2f, FontStyle.Bold);
            fontSubtitle = GdiHelpers.MakeFont(Typeface.Text, 8.1f, FontStyle.Regular);
            fontDuration = GdiHelpers.MakeFont(Typeface.Text, 8.2f, FontStyle.Regular);
            fontEmpty = GdiHelpers.MakeFont(Typeface.Text, 9.0f, FontStyle.Regular);
        }

        // After a change of GdiHelpers.UiScale
        public void ApplyScale()
        {
            fontTitle.Dispose();
            fontSubtitle.Dispose();
            fontDuration.Dispose();
            fontEmpty.Dispose();
            CreateFonts();
            EndMotion();
            StopScroll();
            scrollY = targetScrollY = 0f;
            Invalidate();
        }

        private void RebuildAccentResources(Color accent, Color accentFg)
        {
            colAccent = accent;
            colAccentFg = accentFg;

            if (brCardPlaying != null) brCardPlaying.Dispose();
            if (brCardPlayingHover != null) brCardPlayingHover.Dispose();
            if (brCardPlayingPress != null) brCardPlayingPress.Dispose();
            if (brBadgeActive != null) brBadgeActive.Dispose();
            if (brBadgeHover != null) brBadgeHover.Dispose();
            if (brGlyphActive != null) brGlyphActive.Dispose();
            if (brScrollThumbDrag != null) brScrollThumbDrag.Dispose();
            if (penCardPlayingBorder != null) penCardPlayingBorder.Dispose();
            if (penCardPlayingHoverBorder != null) penCardPlayingHoverBorder.Dispose();
            if (penGlyphActive != null) penGlyphActive.Dispose();

            Color cardBg = GdiHelpers.Mix(colBg, accent, 0.14f);
            Color cardBgHover = GdiHelpers.Mix(colBg, accent, 0.22f);
            Color cardBgPress = GdiHelpers.Mix(colBg, accent, 0.28f);
            Color borderCol = GdiHelpers.Mix(colBg, accent, 0.34f);
            Color borderHoverCol = GdiHelpers.Mix(colBg, accent, 0.50f);

            brCardPlaying = new SolidBrush(cardBg);
            brCardPlayingHover = new SolidBrush(cardBgHover);
            brCardPlayingPress = new SolidBrush(cardBgPress);
            brBadgeActive = new SolidBrush(accent);
            brBadgeHover = new SolidBrush(GdiHelpers.ShiftLightness(accent, 0.06f));
            brGlyphActive = new SolidBrush(accentFg);
            brScrollThumbDrag = new SolidBrush(accent);

            penCardPlayingBorder = new Pen(borderCol, 1f);
            penCardPlayingHoverBorder = new Pen(borderHoverCol, 1f);
            penGlyphActive = new Pen(accentFg, 1.7f);
            penGlyphActive.StartCap = LineCap.Round;
            penGlyphActive.EndCap = LineCap.Round;
        }

        public void SetAccentColor(Color accent, Color accentFg)
        {
            if (accent.ToArgb() == colAccent.ToArgb() && accentFg.ToArgb() == colAccentFg.ToArgb()) return;
            RebuildAccentResources(accent, accentFg);
            if (pickMode || dragIndex >= 0 || scrollDragging) { Invalidate(); return; }
            // Many times during a song change: only the rows that show this color
            for (int i = Math.Max(0, (int)(scrollY / ItemHeight)); i < items.Count && i * ItemHeight - scrollY < Height; i++)
            {
                if (items[i] != null && (i == hovered || IsRunning(items[i]))) InvalidateRow(i);
            }
        }

        // After Theme.Recolor: the colors mixed from background and accent
        public void ApplyTheme()
        {
            RebuildAccentResources(colAccent, colAccentFg);
            Invalidate();
        }

        private Bitmap GetOrRequestThumb(string url)
        {
            if (string.IsNullOrEmpty(url) || isDisposedFlag) return null;
            Bitmap existing;
            if (thumbCache.TryGetValue(url, out existing)) return existing;

            lock (thumbLock)
            {
                if (!thumbInFlight.Add(url)) return null;
                thumbQueue.Add(url);
                if (thumbQueue.Count > MaxThumbCache)
                {
                    // Scrolled past long ago; asked for again when the row comes back
                    thumbInFlight.Remove(thumbQueue[0]);
                    thumbQueue.RemoveAt(0);
                }
                if (thumbWorkers >= MaxThumbWorkers) return null;
                thumbWorkers++;
            }
            Task.Run((Action)LoadThumbs);
            return null;
        }

        // Background thread, ends when nothing is waiting any more
        private void LoadThumbs()
        {
            while (true)
            {
                string url;
                lock (thumbLock)
                {
                    if (isDisposedFlag || thumbQueue.Count == 0) { thumbWorkers--; return; }
                    url = thumbQueue[thumbQueue.Count - 1];
                    thumbQueue.RemoveAt(thumbQueue.Count - 1);
                }

                Bitmap thumb = null;
                try
                {
                    using (MemoryStream ms = new MemoryStream(GdiHelpers.DownloadBytes(url)))
                    using (Image raw = Image.FromStream(ms))
                    {
                        thumb = new Bitmap(76, 76);
                        using (Graphics g = Graphics.FromImage(thumb))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            g.DrawImage(raw, 0, 0, 76, 76);
                        }
                    }
                    Bitmap done = thumb;
                    this.BeginInvoke((Action)delegate { StoreThumb(url, done); });
                }
                catch
                {
                    if (thumb != null) thumb.Dispose();
                    lock (thumbLock) { thumbInFlight.Remove(url); }
                }
            }
        }

        // UI thread
        private void StoreThumb(string url, Bitmap thumb)
        {
            lock (thumbLock) { thumbInFlight.Remove(url); }
            if (isDisposedFlag || thumbCache.ContainsKey(url)) { thumb.Dispose(); return; }
            thumbCache[url] = thumb;
            thumbOrder.AddLast(url);
            if (!Calm && this.Visible)
            {
                newThumbs[url] = 0f;
                StartMotion();
            }
            while (thumbOrder.Count > MaxThumbCache)
            {
                string oldest = thumbOrder.First.Value;
                thumbOrder.RemoveFirst();
                thumbCache[oldest].Dispose();
                thumbCache.Remove(oldest);
            }
            for (int r = 0; r < items.Count; r++)
            {
                if (items[r] != null && items[r].ImageUrl == url) InvalidateRow(r);
            }
        }

        private float TotalContentHeight
        {
            get { return items.Count * (float)ItemHeight; }
        }

        private float MaxScroll
        {
            get { return Math.Max(0f, TotalContentHeight - Height); }
        }

        public int ContentVersion = 0;
        public List<MediaItem> Items { get { return items; } }
        public float ScrollPosition { get { return scrollY; } }

        public void ScrollTo(float y)
        {
            scrollY = targetScrollY = Clamp(y, 0f, MaxScroll);
            Invalidate();
        }

        public void SetItems(List<MediaItem> newItems, string emptyMessage)
        {
            ContentVersion++;
            EndMotion();
            replacedEmpty = items.Count == 0;
            items = newItems != null ? new List<MediaItem>(newItems) : new List<MediaItem>();
            emptyText = emptyMessage ?? "";
            scrollY = 0f;
            targetScrollY = 0f;
            StopScroll();
            pressedIndex = -1;
            scrollDragging = false;
            UpdateHoverFromCursor();
            Invalidate();
        }

        // Adds further pages of a long list without touching the scroll position.
        public void AppendItems(List<MediaItem> moreItems)
        {
            if (moreItems == null || moreItems.Count == 0) return;
            ContentVersion++;
            items.AddRange(moreItems);
            Invalidate();
        }

        public void ClearItems(string emptyMessage)
        {
            EndMotion();
            items = new List<MediaItem>();
            emptyText = emptyMessage ?? "";
            scrollY = 0f;
            targetScrollY = 0f;
            StopScroll();
            hoveredIndex = -1;
            pressedIndex = -1;
            scrollHover = false;
            scrollDragging = false;
            Invalidate();
        }

        // The playlist the music comes from is marked like a running song
        private string playingContext = "";

        public string PlayingContext
        {
            get { return playingContext; }
            set
            {
                if (playingContext == (value ?? "")) return;
                playingContext = value ?? "";
                Invalidate();
            }
        }

        private bool IsRunning(MediaItem item)
        {
            if (item.IsPlaylist) return !pickMode && playingContext != "" && item.ContextUri == playingContext;
            return !string.IsNullOrEmpty(currentTrackUri) && item.Uri == currentTrackUri;
        }

        private bool overCover = false; // the mouse is on the cover of the row below it

        private static bool IsCover(int x) { return x >= GdiHelpers.S(8) && x <= GdiHelpers.S(48); }

        public void SetPlaybackState(string trackUri, bool playing)
        {
            string prevUri = currentTrackUri;
            bool prevPlay = isPlaying;
            currentTrackUri = trackUri ?? "";
            isPlaying = playing;

            if (prevUri == currentTrackUri && prevPlay == isPlaying) return;

            for (int i = 0; i < items.Count; i++)
            {
                string u = items[i].Uri;
                if ((!string.IsNullOrEmpty(u) && (u == prevUri || u == currentTrackUri)) || IsRunning(items[i]))
                {
                    InvalidateRow(i);
                }
            }
        }

        public void HandleWheelDelta(int delta)
        {
            float maxS = MaxScroll;
            if (maxS <= 0f) return;
            if (dragActive) StartMotion(); // the place under the mouse changes
            else EndMotion();

            float step = -(delta / 120f) * (ItemHeight * 1.85f);
            targetScrollY = Clamp(targetScrollY + step, 0f, maxS);
            StartScroll();
        }

        private long scrollLastTick = 0;

        private void StartScroll()
        {
            if (scrollTimer.Enabled) return;
            scrollLastTick = 0;
            timeBeginPeriod(1);
            scrollTimer.Start();
        }

        private void StopScroll()
        {
            if (!scrollTimer.Enabled) return;
            scrollTimer.Stop();
            timeEndPeriod(1);
        }

        private void ScrollTimer_Tick(object sender, EventArgs e)
        {
            float diff = targetScrollY - scrollY;
            if (Math.Abs(diff) < 0.45f)
            {
                scrollY = targetScrollY;
                StopScroll();
            }
            else
            {
                // By the time that has passed: the same speed however often the timer comes
                long now = Stopwatch.GetTimestamp();
                float dt = scrollLastTick == 0 ? 16f : Math.Min(34f, (now - scrollLastTick) * 1000f / Stopwatch.Frequency);
                scrollLastTick = now;
                scrollY += diff * (1f - (float)Math.Exp(-dt / 37.5f));
            }
            UpdateHoverFromCursor();
            Invalidate();
            this.Update();
            if (scrollTimer.Enabled) DwmFlush(); // one step per screen frame
        }

        private void UpdateHoverFromCursor()
        {
            if (scrollDragging || dragActive) return;
            Point pt = this.PointToClient(Cursor.Position);
            if (!this.ClientRectangle.Contains(pt))
            {
                hoveredIndex = -1;
                scrollHover = false;
                return;
            }
            if (MaxScroll > 0f && pt.X >= Width - ScrollHitWidth)
            {
                hoveredIndex = -1;
                scrollHover = true;
                this.Cursor = Cursors.Default;
            }
            else
            {
                scrollHover = false;
                hoveredIndex = GetIndexAtY(pt.Y);
                this.Cursor = hoveredIndex >= 0 ? Cursors.Hand : Cursors.Default;
            }
        }

        private int GetIndexAtY(int clientY)
        {
            if (items.Count == 0 || clientY < 0 || clientY >= Height) return -1;
            int idx = (int)Math.Floor((clientY + scrollY) / ItemHeight);
            if (idx < 0 || idx >= items.Count) return -1;
            return idx;
        }

        private void InvalidateRow(int idx)
        {
            if (idx < 0 || idx >= items.Count) return;
            int top = (int)Math.Floor(idx * ItemHeight - scrollY) - 2;
            int h = ItemHeight + 4;
            if (top + h < 0 || top > Height) return;
            Invalidate(new Rectangle(0, top, Width, h));
        }

        private void InvalidateScrollStrip()
        {
            Invalidate(new Rectangle(Width - ScrollHitWidth, 0, ScrollHitWidth, Height));
        }

        private RectangleF GetScrollThumbRect(bool expanded)
        {
            float maxS = MaxScroll;
            if (maxS <= 0f) return RectangleF.Empty;

            float trackTop = 4f;
            float trackH = Math.Max(1f, Height - 8f);
            float thumbH = Math.Max(28f * GdiHelpers.UiScale, trackH * ((float)Height / TotalContentHeight));
            if (thumbH > trackH) thumbH = trackH;
            float ratio = maxS > 0f ? (scrollY / maxS) : 0f;
            float thumbY = trackTop + ratio * (trackH - thumbH);
            float thumbW = (expanded ? 6f : 4.5f) * GdiHelpers.UiScale;
            float thumbX = Width - 6f * GdiHelpers.UiScale - thumbW / 2f;
            return new RectangleF(thumbX, thumbY, thumbW, thumbH);
        }

        protected override void OnPaintBackground(PaintEventArgs pevent)
        {
            // Intentionally empty: OnPaint draws full client area into double buffer (zero flicker)
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            HandleWheelDelta(e.Delta);
            base.OnMouseWheel(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (canReorder && !dragActive && pressedIndex >= 0 && e.Button == MouseButtons.Left && Math.Abs(e.Y - pressY) > GdiHelpers.S(5)
                && items.Count > 1 && pressedIndex < items.Count && !IsCurrent(items[pressedIndex]))
            {
                StartDrag(pressedIndex);
            }
            if (dragActive)
            {
                dragMouseY = e.Y;
                StartMotion();
                base.OnMouseMove(e);
                return;
            }
            if (scrollDragging)
            {
                float maxS = MaxScroll;
                if (maxS > 0f)
                {
                    RectangleF thumb = GetScrollThumbRect(true);
                    float trackTravel = Math.Max(1f, (Height - 8f) - thumb.Height);
                    float deltaY = e.Y - dragStartMouseY;
                    scrollY = Clamp(dragStartScrollY + (deltaY / trackTravel) * maxS, 0f, maxS);
                    targetScrollY = scrollY;
                    StopScroll();
                    Invalidate();
                }
                base.OnMouseMove(e);
                return;
            }

            bool overScroll = (MaxScroll > 0f && e.X >= Width - ScrollHitWidth);
            if (overScroll)
            {
                if (this.Cursor != Cursors.Default) this.Cursor = Cursors.Default;
                if (hoveredIndex != -1)
                {
                    int old = hoveredIndex;
                    hoveredIndex = -1;
                    InvalidateRow(old);
                }
                if (!scrollHover)
                {
                    scrollHover = true;
                    InvalidateScrollStrip();
                }
            }
            else
            {
                if (scrollHover)
                {
                    scrollHover = false;
                    InvalidateScrollStrip();
                }

                int idx = GetIndexAtY(e.Y);
                Cursor wantCursor = (idx >= 0) ? Cursors.Hand : Cursors.Default;
                if (this.Cursor != wantCursor) this.Cursor = wantCursor;

                bool cover = idx >= 0 && IsCover(e.X);
                if (cover != overCover)
                {
                    overCover = cover;
                    if (idx >= 0) InvalidateRow(idx);
                }

                if (idx != hoveredIndex)
                {
                    int old = hoveredIndex;
                    hoveredIndex = idx;
                    if (old >= 0) InvalidateRow(old);
                    if (hoveredIndex >= 0) InvalidateRow(hoveredIndex);
                }
            }

            base.OnMouseMove(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (CancelDrag()) return; // another button while a song is held
            EndMotion();
            if (e.Button != MouseButtons.Left)
            {
                int row = e.Button == MouseButtons.Right ? GetIndexAtY(e.Y) : -1;
                if (row >= 0 && ContextRequested != null) ContextRequested(this, new TrackClickEventArgs(items[row], row, false, false));
                base.OnMouseDown(e);
                return;
            }

            if (MaxScroll > 0f && e.X >= Width - ScrollHitWidth)
            {
                RectangleF thumb = GetScrollThumbRect(true);
                if (e.Y >= thumb.Top - 3f && e.Y <= thumb.Bottom + 3f)
                {
                    scrollDragging = true;
                    dragStartMouseY = e.Y;
                    dragStartScrollY = scrollY;
                    StopScroll();
                    this.Capture = true;
                    InvalidateScrollStrip();
                }
                else
                {
                    // Click on track -> jump smoothly to clicked position
                    float trackTravel = Math.Max(1f, (Height - 8f) - thumb.Height);
                    float targetRatio = Clamp((e.Y - 4f - thumb.Height / 2f) / trackTravel, 0f, 1f);
                    targetScrollY = targetRatio * MaxScroll;
                    StartScroll();
                }
                base.OnMouseDown(e);
                return;
            }

            int idx = GetIndexAtY(e.Y);
            if (idx >= 0)
            {
                pressedIndex = idx;
                pressY = e.Y;
                InvalidateRow(pressedIndex);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragActive)
            {
                if (e.Button == MouseButtons.Left)
                {
                    dragMouseY = e.Y;
                    StepDrag(0f); // the place may have changed since the last frame
                    DropDrag(true);
                }
                base.OnMouseUp(e);
                return;
            }
            if (scrollDragging)
            {
                scrollDragging = false;
                this.Capture = false;
                UpdateHoverFromCursor();
                Invalidate();
                base.OnMouseUp(e);
                return;
            }

            if (pressedIndex >= 0)
            {
                int clicked = pressedIndex;
                pressedIndex = -1;
                InvalidateRow(clicked);

                int releaseIdx = GetIndexAtY(e.Y);
                if (e.Button == MouseButtons.Left && releaseIdx == clicked && clicked < items.Count)
                {
                    bool clickedBadge = IsCover(e.X);
                    bool clickedRight = (items[clicked] != null && items[clicked].IsRecentSearch && e.X >= Width - GdiHelpers.S(44));
                    if (ItemActivated != null)
                    {
                        ItemActivated(this, new TrackClickEventArgs(items[clicked], clicked, clickedBadge, clickedRight));
                    }
                }
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (!scrollDragging && !dragActive)
            {
                int oldHover = hoveredIndex;
                int oldPress = pressedIndex;
                hoveredIndex = -1;
                pressedIndex = -1;
                if (oldHover >= 0) InvalidateRow(oldHover);
                if (oldPress >= 0 && oldPress != oldHover) InvalidateRow(oldPress);
                if (scrollHover)
                {
                    scrollHover = false;
                    InvalidateScrollStrip();
                }
            }
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;

            // Fill background BEFORE enabling AntiAlias so clip-rect edges never blend with black (zero 1px seams)
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.Clear(colBg);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            if (items.Count == 0)
            {
                if (!string.IsNullOrEmpty(emptyText))
                {
                    int side = GdiHelpers.S(24);
                    Rectangle r = new Rectangle(side, 0, Width - 2 * side, Height);
                    TextRenderer.DrawText(g, emptyText, fontEmpty, r, colTextDim,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                }
                return;
            }

            bool hasScroll = MaxScroll > 0f;
            int rightPad = GdiHelpers.S(hasScroll ? 14 : 4);
            float f = GdiHelpers.UiScale;

            int firstIdx = Math.Max(0, (int)Math.Floor((scrollY + e.ClipRectangle.Top - 2) / ItemHeight));
            int lastIdx = Math.Min(items.Count - 1, (int)Math.Ceiling((scrollY + e.ClipRectangle.Bottom + 2) / ItemHeight));

            bool lifted = dragIndex >= 0 && dragIndex < items.Count && rowShift != null; // this row is drawn last, above the others
            if (lifted)
            {
                firstIdx = Math.Max(0, firstIdx - 1);
                lastIdx = Math.Min(items.Count - 1, lastIdx + 1);
            }

            bool closing = closeMs >= 0f && closeFrom != null;
            float closeLeft = closing ? CloseLeft : 0f;
            if (closing)
            {
                int more = (int)Math.Ceiling(Height * closeLeft / ItemHeight);
                firstIdx = Math.Max(0, firstIdx - more);
                lastIdx = Math.Min(items.Count - 1, lastIdx + more);
            }
            int gone = closing ? leaving.Count : 0; // drawn first, below the others

            for (int n = firstIdx - gone; n <= lastIdx + (lifted ? 1 : 0); n++)
            {
                bool isLifted = n > lastIdx;
                bool isGone = n < firstIdx;
                int i = isGone ? -1 : isLifted ? dragIndex : n;
                if (lifted && !isLifted && i == dragIndex) continue;
                MediaItem item = isGone ? leaving[firstIdx - 1 - n].Key : items[i];
                if (item == null) continue;

                float entered = isGone ? Clamp(1f - closeMs / (CloseMs * 0.45f), 0f, 1f) : Entered(i);
                if (entered <= 0f) continue;
                int dx = isGone ? 0 : (int)Math.Round((1f - entered) * GdiHelpers.S(40));
                float rowTop = isGone ? leaving[firstIdx - 1 - n].Value : i * ItemHeight - scrollY;
                if (isLifted && dragActive) rowTop = DragTop;
                else if (lifted && i < rowShift.Length) rowTop += rowShift[i];
                else if (closing && !isGone && i < closeFrom.Length && closeFrom[i] != 0f)
                {
                    rowTop += closeFrom[i] * closeLeft;
                    if (rowTop > Height || rowTop < -ItemHeight) continue;
                    g.SmoothingMode = SmoothingMode.None;
                    using (SolidBrush under = new SolidBrush(colBg)) g.FillRectangle(under, 0, (int)Math.Round(rowTop), Width, ItemHeight); // covers the song that has gone
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                }
                bool isNowPlaying = IsRunning(item);
                bool isHover = (!isGone && i == hoveredIndex && !scrollDragging);
                bool isPress = (!isGone && i == pressedIndex);
                RowLook look;
                if (!looks.TryGetValue(item, out look)) look = null;
                float over = isGone || scrollDragging ? 0f : look != null ? look.Over : isHover ? 1f : 0f;

                // Rounded row card
                RectangleF cardRect = new RectangleF(2.5f + dx, rowTop + 2.5f, Width - 2.5f - rightPad, ItemHeight - 5f);
                if (!isPress && !isNowPlaying && over > 0f && over < 1f)
                {
                    using (GraphicsPath gp = GdiHelpers.CreateRoundRect(cardRect, 9.5f * f))
                    using (SolidBrush fill = new SolidBrush(GdiHelpers.Fade(brCardHover.Color, over)))
                    using (Pen border = new Pen(GdiHelpers.Fade(penCardHoverBorder.Color, over), 1f))
                    {
                        g.FillPath(fill, gp);
                        g.DrawPath(border, gp);
                    }
                }
                else if (isPress || isHover || isNowPlaying)
                {
                    SolidBrush fillBr;
                    Pen borderPen = null;

                    if (isNowPlaying)
                    {
                        fillBr = isPress ? brCardPlayingPress : (isHover ? brCardPlayingHover : brCardPlaying);
                        borderPen = isHover ? penCardPlayingHoverBorder : penCardPlayingBorder;
                    }
                    else
                    {
                        fillBr = isPress ? brCardPress : brCardHover;
                        borderPen = penCardHoverBorder;
                    }

                    using (GraphicsPath gp = GdiHelpers.CreateRoundRect(cardRect, 9.5f * f))
                    {
                        g.FillPath(fillBr, gp);
                        if (borderPen != null) g.DrawPath(borderPen, gp);
                    }
                }
                if (isLifted || (pickMode && over < 1f && !isPress))
                {
                    using (GraphicsPath gp = GdiHelpers.CreateRoundRect(cardRect, 9.5f * f))
                    {
                        if (isLifted) g.FillPath(brCardPress, gp);
                        g.DrawPath(isLifted ? penCardPlayingHoverBorder : penBadgeIdleBorder, gp);
                    }
                }

                // Left rounded cover thumbnail or icon badge (38x38), on whole pixels: otherwise its edges are blurred
                float badgeSize = GdiHelpers.S(38);
                RectangleF badgeRect = new RectangleF(GdiHelpers.S(9) - 0.5f + dx, (float)Math.Round(rowTop + (ItemHeight - badgeSize) / 2f) - 0.5f, badgeSize, badgeSize);
                Bitmap thumb = (!item.IsRecentSearch && !string.IsNullOrEmpty(item.ImageUrl))
                    ? GetOrRequestThumb(item.ImageUrl)
                    : null;

                float arrived;
                if (thumb == null || !newThumbs.TryGetValue(item.ImageUrl, out arrived)) arrived = 1f;
                if (thumb != null && arrived < 1f)
                {
                    using (GraphicsPath bp = GdiHelpers.CreateRoundRect(badgeRect, 8f * f))
                    using (ImageAttributes attr = new ImageAttributes())
                    {
                        g.FillPath(brBadgeIdle, bp);
                        GraphicsState idle = ScaleAround(g, badgeRect);
                        DrawBadgeIcon(g, badgeRect, item.IsPlaylist, false, false, false, false);
                        g.Restore(idle);
                        ColorMatrix cm = new ColorMatrix();
                        cm.Matrix33 = arrived;
                        attr.SetColorMatrix(cm);
                        GdiHelpers.FillPicture(g, thumb, badgeRect, bp, attr);
                    }
                }
                else if (thumb != null)
                {
                    using (GraphicsPath bp = GdiHelpers.CreateRoundRect(badgeRect, 8f * f))
                    using (GraphicsPath edge = GdiHelpers.CreateRoundRect(RectangleF.Inflate(badgeRect, -0.5f, -0.5f), 8f * f - 0.5f))
                    {
                        InterpolationMode oldInterp = g.InterpolationMode;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        GdiHelpers.FillPicture(g, thumb, badgeRect, bp, null);
                        g.InterpolationMode = oldInterp;

                        if (isHover && overCover && item.IsPlaylist && !pickMode)
                        {
                            g.FillPath(brBadgeActive, bp); // a click here plays the playlist
                        }
                        else if (isNowPlaying) g.FillPath(brThumbScrim, bp);
                        else if (over > 0f && !pickMode) // the plus at the right end is enough
                        {
                            using (SolidBrush scrim = new SolidBrush(GdiHelpers.Fade(brThumbScrim.Color, over))) g.FillPath(scrim, bp);
                        }
                        g.DrawPath(penThumbBorder, edge);
                    }

                    if (isNowPlaying || (isHover && !pickMode))
                    {
                        GraphicsState icon = ScaleAround(g, badgeRect);
                        DrawThumbOverlayIcon(g, badgeRect, item.IsPlaylist, isNowPlaying, isPlaying, isHover);
                        g.Restore(icon);
                    }
                }
                else
                {
                    bool badgeHighlighted = !item.IsRecentSearch && (isNowPlaying || (isHover && !pickMode));
                    using (GraphicsPath bp = GdiHelpers.CreateRoundRect(badgeRect, 8f * f))
                    {
                        SolidBrush bFill = badgeHighlighted
                            ? (isNowPlaying && isHover ? brBadgeHover : brBadgeActive)
                            : brBadgeIdle;
                        g.FillPath(bFill, bp);
                        if (!badgeHighlighted) g.DrawPath(penBadgeIdleBorder, bp);
                    }

                    GraphicsState icon = ScaleAround(g, badgeRect);
                    DrawBadgeIcon(g, badgeRect, item.IsPlaylist, item.IsRecentSearch, isNowPlaying, isPlaying, isHover && !pickMode);
                    g.Restore(icon);
                }

                // Title & Subtitle
                int textX = GdiHelpers.S(56);
                int durReserved = GdiHelpers.S(pickMode ? 48 : (string.IsNullOrEmpty(item.Duration) ? 10 : item.IsPlaylist ? 78 : 58));
                int textW = Math.Max(40, (Width - rightPad) - textX - durReserved);
                textX += dx;

                Color titleColor = isNowPlaying ? colAccent : colTextPrimary;
                Color subColor = isHover ? colTextMutedHover : colTextMuted;

                Rectangle titleRect = new Rectangle(textX, (int)Math.Round(rowTop + 8 * f), textW, GdiHelpers.S(19));
                Rectangle subRect = new Rectangle(textX, (int)Math.Round(rowTop + 28 * f), textW, GdiHelpers.S(16));

                TextRenderer.DrawText(g, item.Title ?? "", fontTitle, titleRect, titleColor,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                // "Already in it" and so on come in softly
                if (pickMode && look != null && look.Swap < 1f && (look.Sign >= 2 || look.OldSign >= 2)) subColor = GdiHelpers.Mix(isHover ? brCardHover.Color : colBg, subColor, look.Swap);
                TextRenderer.DrawText(g, (pickMode ? PickText(item, isHover) : item.Subtitle) ?? "", fontSubtitle, subRect, subColor,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                // Right duration / track count
                if (pickMode)
                {
                    DrawPickButton(g, new RectangleF(Width - rightPad - 37f * f + dx, rowTop + ItemHeight / 2f - 12f * f, 24f * f, 24f * f), look ?? LookNow(item));
                }
                else if (canReorder && (isHover || isLifted) && items.Count > 1 && !isNowPlaying)
                {
                    // Handle: this row can be dragged
                    float gx = Width - rightPad - 17f * f, gy = rowTop + ItemHeight / 2f;
                    for (int line = -1; line <= 1; line++) g.DrawLine(penGlyphMuted, gx - 6f * f, gy + line * 4f * f, gx + 6f * f, gy + line * 4f * f);
                }
                else if (!string.IsNullOrEmpty(item.Duration))
                {
                    Rectangle durRect = new Rectangle(Width - rightPad - GdiHelpers.S(72) + dx, (int)Math.Round(rowTop), GdiHelpers.S(62), ItemHeight);
                    Color durCol = isNowPlaying ? colAccent : (isHover ? colTextMuted : colTextDim);
                    TextRenderer.DrawText(g, item.Duration, fontDuration, durRect, durCol,
                        TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }

                if (entered < 1f)
                {
                    // Fading in: the background still lies over the row
                    g.SmoothingMode = SmoothingMode.None;
                    using (SolidBrush veil = new SolidBrush(Color.FromArgb((int)(255 * (1f - entered)), colBg))) g.FillRectangle(veil, 0, (int)Math.Floor(rowTop), Width, ItemHeight);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                }
            }

            // Sleek Custom-Drawn Thin Dark Rounded Scrollbar
            if (hasScroll)
            {
                bool expanded = scrollHover || scrollDragging;
                if (expanded)
                {
                    using (GraphicsPath trackGp = GdiHelpers.CreatePill(Width - 9f * f, 4f, 6f * f, Height - 8f))
                    {
                        g.FillPath(brScrollTrack, trackGp);
                    }
                }

                RectangleF thumbRect = GetScrollThumbRect(expanded);
                if (thumbRect.Height > 0f)
                {
                    SolidBrush thumbBr = scrollDragging
                        ? brScrollThumbDrag
                        : (scrollHover ? brScrollThumbHover : brScrollThumbIdle);
                    using (GraphicsPath thumbGp = GdiHelpers.CreatePill(thumbRect.X, thumbRect.Y, thumbRect.Width, thumbRect.Height))
                    {
                        g.FillPath(thumbBr, thumbGp);
                    }
                }
            }
        }

        // Icons are drawn with fixed offsets around the middle of r
        private static GraphicsState ScaleAround(Graphics g, RectangleF r)
        {
            GraphicsState st = g.Save();
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            g.TranslateTransform(cx, cy);
            g.ScaleTransform(GdiHelpers.UiScale, GdiHelpers.UiScale);
            g.TranslateTransform(-cx, -cy);
            return st;
        }

        // Right end of a row while a playlist is chosen: plus, on its way, added
        private void DrawPickButton(Graphics g, RectangleF r, RowLook look)
        {
            // The check mark arrives with a small swell
            if (look.Sign == 2 && look.Swap < 1f)
            {
                float swell = (float)Math.Sin(Math.PI * look.Swap) * 1.6f * GdiHelpers.UiScale;
                r = RectangleF.Inflate(r, swell, swell);
            }
            if (look.Fill < 1f) g.DrawEllipse(look.Sign == 1 ? penCardPlayingHoverBorder : penCardHoverBorder, r);
            if (look.Fill > 0f) using (SolidBrush fill = new SolidBrush(GdiHelpers.Fade(colAccent, look.Fill))) g.FillEllipse(fill, r);

            Color color = GdiHelpers.Mix(colTextMuted, colAccentFg, look.Fill);
            if (look.Swap >= 1f) { DrawSign(g, r, look.Sign, color, 1f); return; }
            DrawSign(g, r, look.OldSign, color, 1f - look.Swap * 2f);
            DrawSign(g, r, look.Sign, color, look.Swap * 2f - 1f);
        }

        // strength: 0..1, small and pale to full
        private static void DrawSign(Graphics g, RectangleF r, int sign, Color color, float strength)
        {
            if (strength <= 0f) return;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            float size = GdiHelpers.UiScale * (0.6f + 0.4f * strength);
            GraphicsState st = g.Save();
            g.TranslateTransform(cx, cy);
            g.ScaleTransform(size, size);
            Color c = GdiHelpers.Fade(color, strength);
            if (sign == 1)
            {
                using (SolidBrush b = new SolidBrush(c)) for (int d = -1; d <= 1; d++) g.FillEllipse(b, d * 4.6f - 1.2f, -1.2f, 2.4f, 2.4f);
            }
            else using (Pen p = new Pen(c, 1.65f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                if (sign == 2) g.DrawLines(p, new PointF[] { new PointF(-4.6f, 0.2f), new PointF(-1.4f, 3.4f), new PointF(4.8f, -3.4f) });
                else g.DrawLine(p, -4.4f, 0f, 4.4f, 0f);
                if (sign == 0) g.DrawLine(p, 0f, -4.4f, 0f, 4.4f);
            }
            g.Restore(st);
        }

        private void DrawThumbOverlayIcon(Graphics g, RectangleF r, bool isPlaylist, bool isNowPlaying, bool playing, bool isHover)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;

            if (isNowPlaying)
            {
                using (SolidBrush brAcc = new SolidBrush(isHover && overCover && isPlaylist ? colAccentFg : isHover || Theme.Light ? Color.White : colAccent))
                {
                    if (isHover)
                    {
                        if (playing) DrawPauseBars(g, cx, cy, brAcc);
                        else DrawPlayTriangle(g, cx, cy, brAcc);
                    }
                    else if (playing)
                    {
                        g.FillRectangle(brAcc, cx - 5.2f, cy - 1.0f, 2.5f, 6.2f);
                        g.FillRectangle(brAcc, cx - 1.25f, cy - 5.4f, 2.5f, 10.6f);
                        g.FillRectangle(brAcc, cx + 2.7f, cy - 2.6f, 2.5f, 7.8f);
                    }
                    else
                    {
                        DrawPlayTriangle(g, cx, cy, brAcc);
                    }
                }
                return;
            }

            if (isHover)
            {
                DrawPlayTriangle(g, cx, cy, overCover && isPlaylist ? brGlyphActive : brGlyphWhite);
            }
        }

        private void DrawBadgeIcon(Graphics g, RectangleF r, bool isPlaylist, bool isRecentSearch, bool isNowPlaying, bool playing, bool isHover)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;

            if (isRecentSearch)
            {
                // Clean minimalist vector clock/history icon
                using (Pen p = new Pen(isHover ? colAccent : colTextMuted, 1.55f))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    g.DrawEllipse(p, cx - 6.2f, cy - 6.2f, 12.4f, 12.4f);
                    g.DrawLine(p, cx, cy - 3.6f, cx, cy + 0.3f);
                    g.DrawLine(p, cx, cy + 0.3f, cx + 2.8f, cy + 2.0f);
                }
                return;
            }

            if (isPlaylist && !isNowPlaying && !(isHover && overCover))
            {
                Pen p = isHover ? penGlyphActive : penGlyphMuted;
                g.DrawLine(p, cx - 6f, cy - 4.2f, cx + 6f, cy - 4.2f);
                g.DrawLine(p, cx - 6f, cy, cx + 6f, cy);
                g.DrawLine(p, cx - 6f, cy + 4.2f, cx + 1.5f, cy + 4.2f);
                PointF[] tri = new PointF[] {
                    new PointF(cx + 3.4f, cy + 1.8f),
                    new PointF(cx + 3.4f, cy + 6.4f),
                    new PointF(cx + 7.2f, cy + 4.1f)
                };
                g.FillPolygon(isHover ? brGlyphActive : brGlyphMuted, tri);
                return;
            }

            if (isNowPlaying)
            {
                if (isHover)
                {
                    if (playing) DrawPauseBars(g, cx, cy, brGlyphActive);
                    else DrawPlayTriangle(g, cx, cy, brGlyphActive);
                }
                else if (playing)
                {
                    g.FillRectangle(brGlyphActive, cx - 5.2f, cy - 1.0f, 2.5f, 6.2f);
                    g.FillRectangle(brGlyphActive, cx - 1.25f, cy - 5.4f, 2.5f, 10.6f);
                    g.FillRectangle(brGlyphActive, cx + 2.7f, cy - 2.6f, 2.5f, 7.8f);
                }
                else
                {
                    DrawPlayTriangle(g, cx, cy, brGlyphActive);
                }
                return;
            }

            if (isHover)
            {
                DrawPlayTriangle(g, cx, cy, brGlyphActive);
            }
            else
            {
                g.DrawLine(penGlyphMuted, cx - 2.2f, cy + 3.6f, cx - 2.2f, cy - 4.4f);
                g.DrawLine(penGlyphMuted, cx + 4.2f, cy + 2.4f, cx + 4.2f, cy - 5.4f);
                g.DrawLine(penGlyphMuted, cx - 2.2f, cy - 4.4f, cx + 4.2f, cy - 5.4f);
                g.FillEllipse(brGlyphMuted, cx - 5.5f, cy + 1.6f, 4.3f, 3.6f);
                g.FillEllipse(brGlyphMuted, cx + 0.9f, cy + 0.4f, 4.3f, 3.6f);
            }
        }

        private static void DrawPlayTriangle(Graphics g, float cx, float cy, Brush br)
        {
            float s = 5.0f;
            float ox = 0.9f;
            PointF[] pts = new PointF[] {
                new PointF(cx - s * 0.72f + ox, cy - s),
                new PointF(cx - s * 0.72f + ox, cy + s),
                new PointF(cx + s * 1.05f + ox, cy)
            };
            g.FillPolygon(br, pts);
        }

        private static void DrawPauseBars(Graphics g, float cx, float cy, Brush br)
        {
            float barW = 2.8f;
            float barH = 10.2f;
            float gap = 2.8f;
            g.FillRectangle(br, cx - gap / 2f - barW, cy - barH / 2f, barW, barH);
            g.FillRectangle(br, cx + gap / 2f, cy - barH / 2f, barW, barH);
        }

        private static float Clamp(float v, float min, float max)
        {
            if (v < min) return min;
            if (v > max) return max;
            return v;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                isDisposedFlag = true;
                if (motionTimer != null) { StopMotion(); motionTimer.Dispose(); }
                if (scrollTimer != null) { StopScroll(); scrollTimer.Dispose(); scrollTimer = null; }
                foreach (Bitmap thumb in thumbCache.Values) thumb.Dispose();
                thumbCache.Clear();
                thumbOrder.Clear();
                fontTitle.Dispose();
                fontSubtitle.Dispose();
                fontDuration.Dispose();
                fontEmpty.Dispose();
                brCardHover.Dispose();
                brCardPress.Dispose();
                if (brCardPlaying != null) brCardPlaying.Dispose();
                if (brCardPlayingHover != null) brCardPlayingHover.Dispose();
                if (brCardPlayingPress != null) brCardPlayingPress.Dispose();
                brBadgeIdle.Dispose();
                if (brBadgeActive != null) brBadgeActive.Dispose();
                if (brBadgeHover != null) brBadgeHover.Dispose();
                if (brGlyphActive != null) brGlyphActive.Dispose();
                brGlyphWhite.Dispose();
                brGlyphMuted.Dispose();
                brThumbScrim.Dispose();
                brScrollTrack.Dispose();
                brScrollThumbIdle.Dispose();
                brScrollThumbHover.Dispose();
                if (brScrollThumbDrag != null) brScrollThumbDrag.Dispose();
                penCardHoverBorder.Dispose();
                if (penCardPlayingBorder != null) penCardPlayingBorder.Dispose();
                if (penCardPlayingHoverBorder != null) penCardPlayingHoverBorder.Dispose();
                penBadgeIdleBorder.Dispose();
                penThumbBorder.Dispose();
                penGlyphMuted.Dispose();
                if (penGlyphActive != null) penGlyphActive.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // --- Look of all menus, in dark and light mode ---
    internal class DarkMenuRenderer : ToolStripRenderer
    {
        private static readonly Font menuFont = GdiHelpers.MakeFont(Typeface.Text, 9.5f, FontStyle.Regular, GdiHelpers.SystemScale); // shared by all menus, never disposed

        private static float M { get { return GdiHelpers.SystemScale; } }
        private static int Px(int v) { return (int)Math.Round(v * M); }

        // Once for each menu and submenu, before items are added
        public static void Prepare(ToolStripDropDownMenu m)
        {
            m.Renderer = new DarkMenuRenderer();
            m.Font = menuFont;
            m.Padding = new Padding(1, Px(5), 1, Px(5));
            m.BackColor = Theme.MenuBack;
            m.ItemAdded += delegate(object s, ToolStripItemEventArgs e)
            {
                if (e.Item is ToolStripMenuItem) e.Item.Padding = new Padding(0, Px(5), 0, Px(5));
            };
            bool rounded = false;
            m.HandleCreated += delegate { rounded = WindowLook.Round(m.Handle, Theme.RowBorder); };
            m.Opening += delegate
            {
                m.BackColor = Theme.MenuBack;
                if (m.IsHandleCreated) rounded = WindowLook.Round(m.Handle, Theme.RowBorder);
            };
            // There at once as it is needed now, but it leaves softly
            m.Closing += delegate { if (m.Visible) FadingCopy.Leave(m.Handle, Theme.RowBorder, 1.0, 130f); };
            m.Opened += delegate { if (!rounded) WindowLook.CutCorners(m, 8f * M); };
            // The device menu gets more entries while it is open
            m.SizeChanged += delegate { if (!rounded && m.Visible) WindowLook.CutCorners(m, 8f * M); };
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (SolidBrush b = new SolidBrush(Theme.MenuBack)) e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip.Region == null) return; // Windows draws it
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(0.5f, 0.5f, e.ToolStrip.Width - 1f, e.ToolStrip.Height - 1f), 8f * M))
            using (Pen p = new Pen(Theme.RowBorder, 1f)) e.Graphics.DrawPath(p, path);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Enabled || !(e.Item.Selected || e.Item.Pressed)) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(5f * M, 1f, e.Item.Width - 10f * M, e.Item.Height - 2f), 6f * M))
            using (SolidBrush b = new SolidBrush(Theme.MenuHover)) e.Graphics.FillPath(b, path);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (Pen p = new Pen(Theme.RowBorder, 1f)) e.Graphics.DrawLine(p, Px(12), y, e.Item.Width - Px(13), y);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.ButtonText : Theme.TextDim;
            // Without room for check marks the text would stand at the very edge of the highlight
            ToolStripDropDownMenu menu = e.ToolStrip as ToolStripDropDownMenu;
            int inset = menu != null && !menu.ShowImageMargin ? Px(6) : 0;
            e.TextRectangle = new Rectangle(e.TextRectangle.X + inset, 0, e.TextRectangle.Width, e.Item.Height - 1);
            e.TextFormat |= TextFormatFlags.VerticalCenter;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            Rectangle r = e.ArrowRectangle;
            float cx = r.X + r.Width / 2f - 2f * M, cy = r.Y + r.Height / 2f;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen p = RoundPen(Theme.TextMuted, 1.5f * M))
            {
                e.Graphics.DrawLines(p, new PointF[] { new PointF(cx - 2f * M, cy - 4f * M), new PointF(cx + 2f * M, cy), new PointF(cx - 2f * M, cy + 4f * M) });
            }
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = e.ImageRectangle;
            float cx = r.X + r.Width / 2f + 4f * M, cy = e.Item.Height / 2f;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen p = RoundPen(Theme.Green, 2f * M))
            {
                e.Graphics.DrawLines(p, new PointF[] { new PointF(cx - 4.5f * M, cy), new PointF(cx - 1.2f * M, cy + 3.4f * M), new PointF(cx + 5f * M, cy - 3.8f * M) });
            }
        }

        private static Pen RoundPen(Color c, float width)
        {
            Pen p = new Pen(c, width);
            p.StartCap = p.EndCap = LineCap.Round;
            p.LineJoin = LineJoin.Round;
            return p;
        }
    }

    // --- Button for dialogs: also works with Tab, Enter and Space ---
    internal class DialogButton : ModernButton
    {
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override bool IsInputKey(Keys keyData)
        {
            return keyData == Keys.Enter || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
            }
            base.OnKeyDown(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Alpha = Enabled ? 1f : 0.45f;
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (!Focused || !ShowFocusCues) return;
            e.Graphics.ResetTransform();
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(2.5f, 2.5f, Width - 5f, Height - 5f), (CornerRadius - 2) * GdiHelpers.UiScale))
            using (Pen p = new Pen(IsPrimary ? ForeActive : Theme.TextMuted, 1.4f)) e.Graphics.DrawPath(p, path);
        }
    }

    // --- Button that opens a list: text on the left, arrow on the right ---
    internal class DropButton : DialogButton
    {
        public string Caption = "";

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); // without a symbol only the button itself
            Graphics g = e.Graphics;
            float f = GdiHelpers.UiScale;
            Color c = GdiHelpers.Fade(ForeNormal, Alpha);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen p = new Pen(GdiHelpers.Fade(Theme.TextMuted, Alpha), 1.6f * f))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                p.LineJoin = LineJoin.Round;
                float x = Width - 18f * f, y = Height / 2f + 0.5f;
                g.DrawLines(p, new PointF[] { new PointF(x - 4f * f, y - 2f * f), new PointF(x, y + 2f * f), new PointF(x + 4f * f, y - 2f * f) });
            }
            TextRenderer.DrawText(g, Caption, GlyphFont, new Rectangle(GdiHelpers.S(14), 0, Width - GdiHelpers.S(46), Height), c,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
    }

    // --- Text in dialogs ---
    // Starts exactly at its left edge, in line with the buttons (a Label of Windows Forms keeps a few pixels free), with
    // a little more room between the lines. An empty line counts half, and the lines of a numbered step stand below its text.
    internal class DialogText : Label
    {
        private const TextFormatFlags Plain = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;

        private struct Line { public string Text; public int X, Y; }

        private static int WidthOf(string s, Font font) { return TextRenderer.MeasureText(s, font, Size.Empty, Plain).Width; }

        private static List<Line> Wrap(string text, Font font, int width, out int height)
        {
            List<Line> lines = new List<Line>();
            int letters = TextRenderer.MeasureText("Xg", font, Size.Empty, Plain).Height, step = (int)Math.Round(letters * 1.14f), y = 0;
            height = 0;
            foreach (string raw in (text ?? "").Replace("\r", "").Split('\n'))
            {
                if (raw.Trim() == "") { y += step / 2; continue; }
                Match number = Regex.Match(raw, @"^\d+\. ");
                int indent = number.Success ? WidthOf(raw.Substring(0, number.Length) + "x", font) - WidthOf("x", font) : 0, x = 0;
                string rest = raw;
                while (rest != "")
                {
                    int fits = rest.Length;
                    while (WidthOf(rest.Substring(0, fits), font) > width - x)
                    {
                        int space = fits > 1 ? rest.LastIndexOf(' ', fits - 1) : -1;
                        if (space <= (x == 0 ? number.Length : 0)) // one long word, such as a link
                        {
                            while (fits > 1 && WidthOf(rest.Substring(0, fits), font) > width - x) fits--;
                            break;
                        }
                        fits = space;
                    }
                    Line line = new Line();
                    line.Text = rest.Substring(0, fits);
                    line.X = x;
                    line.Y = y;
                    lines.Add(line);
                    height = y + letters;
                    y += step;
                    x = indent;
                    rest = rest.Substring(fits).TrimStart(' ');
                }
            }
            return lines;
        }

        public static int HeightOf(string text, Font font, int width)
        {
            int height;
            Wrap(text, font, width, out height);
            return height;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int height;
            List<Line> lines = Wrap(this.Text, this.Font, this.Width, out height);
            bool middle = this.TextAlign == ContentAlignment.MiddleLeft || this.TextAlign == ContentAlignment.MiddleRight;
            int top = middle ? (this.Height - height) / 2 : 0;
            foreach (Line line in lines)
            {
                int x = this.TextAlign == ContentAlignment.MiddleRight ? this.Width - WidthOf(line.Text, this.Font) : line.X;
                TextRenderer.DrawText(e.Graphics, line.Text, this.Font, new Point(x, top + line.Y), this.ForeColor, Plain);
            }
        }
    }

    // --- Frame for dialogs in the look of the app ---
    // Borderless and rounded, with title and close button; can be dragged anywhere on the background or on texts.
    // Escape and the close button cancel. All positions and sizes are given at normal size and scaled with the overlay.
    // Usage: using (ThemedDialog d = new ThemedDialog("Titel", currentAccent, 400, 300)) { d.AddText(...); d.AddButton(...); d.ShowDialog(); }
    internal class ThemedDialog : Form
    {
        public const int Edge = 22;       // distance of the content from the left and right side
        public const int ContentTop = 54; // the content starts here

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        public readonly Font FontTitle;
        public readonly Font FontText;
        public readonly Font FontBold;
        private Color accent;
        private bool rounded = false;

        public ThemedDialog(string title, Color accentColor, int width, int height)
        {
            float f = GdiHelpers.UiScale;
            FontTitle = GdiHelpers.MakeFont(Typeface.Strong, 11.5f, FontStyle.Bold);
            FontText = GdiHelpers.MakeFont(Typeface.Text, 9f, FontStyle.Regular);
            FontBold = GdiHelpers.MakeFont(Typeface.Strong, 8.8f, FontStyle.Bold);
            accent = Theme.Accent(accentColor);

            this.Text = "Spotify Lite - " + title;
            this.AutoScaleMode = AutoScaleMode.None;
            this.FormBorderStyle = FormBorderStyle.None;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.TopMost = true;
            this.DoubleBuffered = true;
            this.Font = FontText;
            this.BackColor = Theme.Main;
            this.ForeColor = Theme.TextPrimary;
            this.ClientSize = new Size(GdiHelpers.S(width), GdiHelpers.S(height));
            this.MouseDown += Drag;

            Label head = AddText(title, Edge, 14, width - Edge - 60, 26, Theme.TextPrimary);
            head.Font = FontTitle;
            head.TextAlign = ContentAlignment.MiddleLeft;
            DialogButton close = new DialogButton();
            close.Glyph = "✕";
            close.CornerRadius = 9;
            close.HoverBack = Theme.CloseHover;
            close.ForeNormal = Theme.TextMuted;
            close.ForeHover = Theme.CloseText;
            close.TabStop = false;
            close.AccessibleName = Lang.T("Schliessen", "Close");
            close.Click += delegate { Cancel(); };
            Place(close, width - 44, 12, 30, 30);
        }

        // Adds any control; position and size at normal size
        public T Place<T>(T control, int x, int y, int width, int height) where T : Control
        {
            control.SetBounds(GdiHelpers.S(x), GdiHelpers.S(y), GdiHelpers.S(width), GdiHelpers.S(height));
            this.Controls.Add(control);
            return control;
        }

        public Label AddText(string text, int x, int y, int width, int height, Color color)
        {
            Label l = new DialogText();
            l.Text = text;
            l.UseMnemonic = false;
            l.BackColor = Color.Transparent;
            l.ForeColor = color;
            l.MouseDown += Drag;
            return Place(l, x, y, width, height);
        }

        // result other than None: a click closes the dialog with it. Primary = filled with the accent color.
        public DialogButton AddButton(string text, int x, int y, int width, int height, bool primary, DialogResult result)
        {
            return Prepare(new DialogButton(), text, x, y, width, height, primary, result);
        }

        public DropButton AddDrop(int x, int y, int width, int height)
        {
            return (DropButton)Prepare(new DropButton(), "", x, y, width, height, false, DialogResult.None);
        }

        private DialogButton Prepare(DialogButton b, string text, int x, int y, int width, int height, bool primary, DialogResult result)
        {
            b.Glyph = text;
            b.AccessibleName = text;
            b.AccessibleRole = AccessibleRole.PushButton;
            b.GlyphFont = FontBold;
            b.CornerRadius = 9;
            b.IsPrimary = primary;
            b.BaseBack = Theme.Surface;
            b.BorderNormal = Theme.BorderButton;
            Tint(b);
            if (result != DialogResult.None) b.Click += delegate { Finish(result); };
            return Place(b, x, y, width, height);
        }

        private void Tint(DialogButton b)
        {
            b.PrimaryBack = accent;
            b.PrimaryHoverBack = GdiHelpers.ShiftLightness(accent, Theme.Light ? -0.05f : 0.06f);
            b.PrimaryPressBack = GdiHelpers.ShiftLightness(accent, Theme.Light ? -0.09f : -0.07f);
            b.ForeActive = GdiHelpers.ContrastingForeground(accent);
        }

        // The color of the album changes while the dialog is open
        public void SetAccent(Color color)
        {
            accent = Theme.Accent(color);
            foreach (Control c in this.Controls)
            {
                DialogButton b = c as DialogButton;
                if (b != null) Tint(b);
            }
            if (rounded) WindowLook.Round(this.Handle, BorderColor);
            Invalidate(true);
        }

        // For dialogs whose height depends on their text. Once they are shown they glide to it.
        public void SetHeight(int height)
        {
            heightTo = GdiHelpers.S(height);
            if (!this.Visible || !WindowLook.Animated) { this.ClientSize = new Size(this.ClientSize.Width, heightTo); return; }
            heightFrom = this.ClientSize.Height;
            if (heightFrom == heightTo) return;
            if (sizing == null)
            {
                sizing = new Timer();
                sizing.Interval = 10;
                sizing.Tick += delegate { StepHeight(); };
            }
            heightAt = 0f;
            sizingTick = Stopwatch.GetTimestamp();
            sizing.Start();
        }

        private const float HeightMs = 200f;
        private Timer sizing = null;
        private int heightFrom, heightTo;
        private float heightAt = 1f; // 0..1
        private long sizingTick;

        private void StepHeight()
        {
            long now = Stopwatch.GetTimestamp();
            heightAt = Math.Min(1f, heightAt + Math.Min(34f, (now - sizingTick) * 1000f / Stopwatch.Frequency) / HeightMs);
            sizingTick = now;
            float left = 1f - heightAt;
            this.ClientSize = new Size(this.ClientSize.Width, (int)Math.Round(heightTo + (heightFrom - heightTo) * left * left * left));
            this.Update();
            if (heightAt >= 1f) sizing.Stop();
        }

        // Before other content is put into the open dialog: the old one fades out above it
        public void Turn()
        {
            if (this.Visible) FadingCopy.Leave(this.Handle, BorderColor, this.Opacity, 170f);
        }

        private Color BorderColor { get { return GdiHelpers.Mix(Theme.Main, accent, 0.30f); } }

        // The buttons at the end of a dialog: always on the right, the main one first. Without the second one: null.
        public DialogButton[] AddFooter(int y, string main, DialogResult mainResult, string second, DialogResult secondResult)
        {
            int right = (int)Math.Round(this.ClientSize.Width / GdiHelpers.UiScale) - Edge;
            DialogButton b = null;
            if (second != null)
            {
                b = AddButton(second, right - ButtonWidth(second), y, ButtonWidth(second), ButtonHeight, false, secondResult);
                right -= ButtonWidth(second) + 8;
            }
            DialogButton a = AddButton(main, right - ButtonWidth(main), y, ButtonWidth(main), ButtonHeight, true, mainResult);
            a.TabIndex = Math.Max(0, a.TabIndex - 1);
            if (b != null) b.TabIndex = a.TabIndex + 1;
            SetHeight(y + ButtonHeight + FooterSpace);
            return new DialogButton[] { a, b };
        }

        public const int ButtonHeight = 34, FooterSpace = 22, FooterGap = 20; // below the buttons and above them

        // Height of a wrapped text at normal size
        public int TextHeight(string text, int width)
        {
            return (int)Math.Ceiling(DialogText.HeightOf(text, FontText, GdiHelpers.S(width)) / GdiHelpers.UiScale) + 1;
        }

        public int ButtonWidth(string text)
        {
            return Math.Max(100, (int)Math.Ceiling(TextRenderer.MeasureText(text, FontBold).Width / GdiHelpers.UiScale) + 34);
        }

        // Replaces the message boxes of Windows. True for the first button; no = null shows only that one.
        public static bool Ask(IWin32Window owner, string title, string text, Color accentColor, string yes, string no)
        {
            const int width = 420, wide = width - 2 * Edge;
            using (ThemedDialog d = new ThemedDialog(title, accentColor, width, 200))
            {
                int height = d.TextHeight(text, wide);
                d.AddText(text, Edge, ContentTop, wide, height, Theme.TextMutedHover);
                d.ActiveControl = d.AddFooter(ContentTop + height + FooterGap, yes, DialogResult.OK, no, DialogResult.Cancel)[0];
                return d.ShowDialog(owner) == DialogResult.OK;
            }
        }

        private void Cancel() { Finish(DialogResult.Cancel); }

        // A dialog that leaves the overlay usable (Show instead of ShowDialog) does not close by its result alone
        public void Finish(DialogResult result)
        {
            this.DialogResult = result;
            if (!this.Modal) this.Close();
        }

        private void Drag(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(this.Handle, 0xA1, 2, 0); // as if the title bar was grabbed
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Cancel(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // shadow
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            rounded = WindowLook.Round(this.Handle, BorderColor);
            if (!rounded) WindowLook.CutCorners(this, 12f * GdiHelpers.UiScale);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (rounded || !this.IsHandleCreated) return;
            WindowLook.CutCorners(this, 12f * GdiHelpers.UiScale);
            Invalidate();
        }

        // Comes in softly and rises a little on the way, unless animations are switched off in Windows
        private const float AppearMs = 180f;

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (!WindowLook.Animated) return;
            this.Opacity = 0;
            int rise = this.StartPosition == FormStartPosition.Manual ? 0 : GdiHelpers.S(10); // opened again at its place: only fades
            Point at = new Point(this.Left, this.Top + rise), rest = this.Location;
            this.Location = at;
            float t = 0f;
            long last = 0;
            Timer appear = new Timer();
            appear.Interval = 10;
            appear.Tick += delegate
            {
                if (this.IsDisposed) { appear.Dispose(); return; }
                long now = Stopwatch.GetTimestamp();
                if (last != 0) t = Math.Min(1f, t + Math.Min(34f, (now - last) * 1000f / Stopwatch.Frequency) / AppearMs); // from the first picture on
                last = now;
                float left = 1f - t;
                left = left * left * left;
                if (this.Location != at) rise = 0; // somebody already moves it
                if (rise != 0) this.Location = at = new Point(rest.X, rest.Y + (int)Math.Round(rise * left));
                this.Opacity = 1f - left;
                if (t >= 1f) appear.Dispose();
            };
            appear.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            if (!e.Cancel && this.Visible && (e.CloseReason == CloseReason.None || e.CloseReason == CloseReason.UserClosing)) FadingCopy.Leave(this.Handle, BorderColor, this.Opacity, 150f);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // Same glow as in the header of the overlay
            int h = GdiHelpers.S(64);
            using (LinearGradientBrush glow = new LinearGradientBrush(new Rectangle(0, 0, 1, h), Color.FromArgb(40, Theme.Glow(accent)), Color.FromArgb(0, Theme.Glow(accent)), LinearGradientMode.Vertical))
            {
                e.Graphics.FillRectangle(glow, 0, 0, this.Width, h);
            }
            if (!rounded)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 12f * GdiHelpers.UiScale))
                using (Pen p = new Pen(BorderColor, 1f)) e.Graphics.DrawPath(p, path);
            }
            base.OnPaint(e);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            if (sizing != null) sizing.Dispose();
            FontTitle.Dispose();
            FontText.Dispose();
            FontBold.Dispose();
        }
    }

    // --- Field that shows a keyboard shortcut as keys; the owner handles KeyDown ---
    internal class HotkeyBox : Control
    {
        public Color FocusColor = Theme.Green;
        private bool hovering = false;
        private float over = 0f, focus = 0f; // 0..1: under the mouse, waits for keys
        private Timer moving = null;         // only while the colors change
        private long movingTick;

        private void StartMove()
        {
            if (!this.IsHandleCreated || !WindowLook.Animated)
            {
                over = hovering ? 1f : 0f;
                focus = Focused ? 1f : 0f;
                Invalidate();
                return;
            }
            if (moving == null)
            {
                moving = new Timer();
                moving.Interval = 10;
                moving.Tick += delegate { Step(); };
            }
            if (moving.Enabled) return;
            movingTick = Stopwatch.GetTimestamp();
            moving.Start();
        }

        private void Step()
        {
            long now = Stopwatch.GetTimestamp();
            float part = 1f - (float)Math.Exp(-Math.Min(34f, (now - movingTick) * 1000f / Stopwatch.Frequency) / 45f);
            movingTick = now;
            float overTo = hovering ? 1f : 0f, focusTo = Focused ? 1f : 0f;
            over += (overTo - over) * part;
            focus += (focusTo - focus) * part;
            if (Math.Abs(overTo - over) < 0.02f && Math.Abs(focusTo - focus) < 0.02f)
            {
                over = overTo;
                focus = focusTo;
                moving.Stop();
            }
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && moving != null) moving.Dispose();
            base.Dispose(disposing);
        }

        public HotkeyBox()
        {
            this.SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor |
                ControlStyles.Selectable |
                ControlStyles.ResizeRedraw, true);
            this.BackColor = Color.Transparent;
            this.Cursor = Cursors.Hand;
        }

        // Windows Forms gives the focus to its own controls only: without this no key ever arrived here
        protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }

        // Every key can be part of a shortcut; Tab alone goes on to the next field
        protected override bool IsInputKey(Keys keyData)
        {
            return (keyData & ~Keys.Shift) != Keys.Tab;
        }

        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); StartMove(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); StartMove(); base.OnLostFocus(e); }
        protected override void OnMouseEnter(EventArgs e) { hovering = true; StartMove(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovering = false; StartMove(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(1f, 1f, Width - 2f, Height - 2f), 9f * GdiHelpers.UiScale))
            using (SolidBrush b = new SolidBrush(GdiHelpers.Mix(GdiHelpers.Mix(Theme.Input, Theme.ButtonHover, over), GdiHelpers.Mix(Theme.Input, FocusColor, 0.10f), focus)))
            using (Pen p = new Pen(GdiHelpers.Mix(Theme.BorderInput, FocusColor, focus), 1f + 0.6f * focus))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }

            const TextFormatFlags middle = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            string[] keys = this.Text.Split('+');
            int gap = GdiHelpers.S(4), pad = GdiHelpers.S(8), total = -gap;
            int[] widths = new int[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                widths[i] = Math.Max(GdiHelpers.S(22), TextRenderer.MeasureText(g, keys[i], this.Font, Size.Empty, middle).Width + 2 * pad);
                total += widths[i] + gap;
            }
            // Hints, and shortcuts that are too long, as plain text
            if (this.Text.IndexOf(' ') >= 0 || this.Text == "" || total > Width - 2 * gap)
            {
                string text = this.Text != "" ? this.Text : Focused ? Lang.T("Tasten drücken...", "Press keys...") : Lang.T("Nicht belegt", "Not set");
                TextRenderer.DrawText(g, text, this.Font, this.ClientRectangle, this.Text != "" ? Theme.TextPrimary : Theme.TextDim, middle | TextFormatFlags.EndEllipsis);
                return;
            }
            int x = (Width - total) / 2, h = GdiHelpers.S(20), y = (Height - h) / 2;
            using (SolidBrush b = new SolidBrush(Theme.Light ? Theme.Main : Theme.RowPress))
            using (Pen p = new Pen(Theme.Light ? Theme.ScrollIdle : Theme.TrackMini, 1f))
            {
                for (int i = 0; i < keys.Length; i++)
                {
                    using (GraphicsPath cap = GdiHelpers.CreateRoundRect(new RectangleF(x + 0.5f, y + 0.5f, widths[i] - 1f, h - 1f), 5f * GdiHelpers.UiScale))
                    {
                        g.FillPath(b, cap);
                        g.DrawPath(p, cap);
                    }
                    TextRenderer.DrawText(g, keys[i], this.Font, new Rectangle(x, y, widths[i], h), Theme.TextPrimary, middle);
                    x += widths[i] + gap;
                }
            }
        }
    }

    // --- The ten bands of the equalizer as one curve: drag the points, turn the wheel or use the arrow keys ---
    internal class EqCurve : Control
    {
        public readonly float[] Gains = new float[EqProfile.Bands];
        public Color Accent = Theme.Green;
        public bool Dimmed = false; // the equalizer is off
        public event EventHandler Changed;
        private int hot = -1, held = -1, chosen = 5;
        private float pull = 0f;       // where the mouse holds the point, in dB; the value itself goes in steps
        private int grip = 0;          // distance of the mouse from the middle of the point
        private int turned = 0;        // of the wheel, not yet a full step (touchpads send small parts)
        private Point lastMouse = new Point(-1, -1);
        private readonly float[] shown = new float[EqProfile.Bands];  // on the way to Gains
        private readonly float[] marked = new float[EqProfile.Bands]; // 0..1: under the mouse or chosen with the keys
        private readonly float[] lane = new float[EqProfile.Bands];   // 0..1: only under the mouse
        private readonly float[] levels = new float[EqProfile.Bands]; // the music, 0..1, sinking slowly
        private readonly float[] heard = new float[EqProfile.Bands];
        private float lit = 1f; // 0 = drawn as switched off
        private bool first = true;
        private static readonly string[] Names = new string[] { "31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };

        // Runs only while something moves or music plays
        private readonly Timer motion = new Timer();
        private long lastStep = 0;

        // Only the bars move all the time. What lies below them (frame, lanes, texts) and above them (curve, points) is kept as a picture.
        private BufferedGraphicsContext store = null;
        private BufferedGraphics below = null; // not a Bitmap: Windows would draw dark text on a light Bitmap with rough edges
        private Bitmap above = null;
        private bool belowOld = true, aboveOld = true;
        private Color drawnAccent = Color.Empty;

        public EqCurve()
        {
            this.SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            this.BackColor = Theme.Main;
            this.Cursor = Cursors.Hand;
            this.AccessibleRole = AccessibleRole.Slider;
            Tell();
            motion.Interval = 10;
            motion.Tick += delegate { Step(); };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Equalizer.SoundCame = SoundCame;
            Equalizer.Listening = true;
            Wake();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Equalizer.Listening = false;
                Equalizer.SoundCame = null;
                motion.Dispose();
                DropPictures();
            }
            base.Dispose(disposing);
        }

        // From the thread of the sound: there is music again
        private void SoundCame()
        {
            try { BeginInvoke(new MethodInvoker(Wake)); }
            catch (InvalidOperationException) { } // the window is just closing
        }

        public void SetGains(float[] gains)
        {
            Array.Copy(gains, Gains, Gains.Length);
            if (first)
            {
                Array.Copy(Gains, shown, shown.Length);
                lit = Dimmed ? 0f : 1f;
            }
            first = false;
            Tell();
            Changes();
        }

        // A value, the marked point or the state is another one
        private void Changes()
        {
            belowOld = true;
            Invalidate();
            Wake();
        }

        private void Wake()
        {
            if (motion.Enabled || this.IsDisposed || !this.IsHandleCreated) return;
            lastStep = 0;
            motion.Start();
        }

        private static bool Glide(ref float value, float goal, float dt, float time, float near)
        {
            if (value == goal) return false;
            value += (goal - value) * (1f - (float)Math.Exp(-dt / time));
            if (Math.Abs(goal - value) < near) value = goal;
            return true;
        }

        private int Marked { get { return held >= 0 ? held : hot >= 0 ? hot : Focused ? chosen : -1; } }

        private void Step()
        {
            long now = Stopwatch.GetTimestamp();
            float dt = lastStep == 0 ? 10f : Math.Min(34f, (now - lastStep) * 1000f / Stopwatch.Frequency);
            lastStep = now;

            bool music = Equalizer.Levels(heard), bars = false;
            int strong = Marked;
            if (Glide(ref lit, Dimmed ? 0f : 1f, dt, 60f, 0.01f)) belowOld = aboveOld = true;
            for (int i = 0; i < EqProfile.Bands; i++)
            {
                if (Glide(ref shown[i], i == held ? pull : Gains[i], dt, i == held ? 14f : 75f, 0.03f)) aboveOld = true;
                if (Glide(ref marked[i], i == strong ? 1f : 0f, dt, 45f, 0.02f)) aboveOld = true;
                if (Glide(ref lane[i], i == hot ? 1f : 0f, dt, 45f, 0.02f)) bars = true;
                float before = levels[i];
                if (heard[i] > before) Glide(ref levels[i], heard[i], dt, 28f, 0.002f);
                else levels[i] = Math.Max(heard[i], before - dt * 0.001f);
                if (levels[i] != before) bars = true;
            }
            if (belowOld || aboveOld || bars) { Invalidate(); Update(); }
            else if (!music) motion.Stop();
        }

        // Mouse messages come before timers: without this a fast hand would leave no time for drawing
        private void Follow()
        {
            Wake();
            if (lastStep != 0 && (Stopwatch.GetTimestamp() - lastStep) * 1000 / Stopwatch.Frequency >= 10) Step();
        }

        private void Tell() { this.AccessibleName = Names[chosen] + " Hz: " + Text2(Gains[chosen]) + " dB"; }
        public static string Text2(float v) { return (v > 0.04f ? "+" : v < -0.04f ? "−" : "") + Math.Abs(v).ToString("0.#"); }

        private float PlotTop { get { return GdiHelpers.S(22); } }
        private float PlotBottom { get { return Height - GdiHelpers.S(54); } }
        private float X(double band) { float side = GdiHelpers.S(44); return (float)(side + (Width - side - GdiHelpers.S(24)) * band / (EqProfile.Bands - 1)); }
        private float Y(double gain) { return (float)((PlotTop + PlotBottom) / 2 - gain / EqProfile.MaxGain * (PlotBottom - PlotTop) / 2); }
        private int BandAt(int x) { return Math.Max(0, Math.Min(EqProfile.Bands - 1, (int)Math.Round((x - X(0)) / (X(1) - X(0))))); }

        private void Set(int band, float gain)
        {
            gain = Math.Max(-EqProfile.MaxGain, Math.Min(EqProfile.MaxGain, (float)Math.Round(gain * 2) / 2)); // half decibels
            bool other = gain != Gains[band];
            if (!other && chosen == band) return;
            chosen = band;
            Gains[band] = gain;
            Tell();
            Changes();
            if (other && Changed != null) Changed(this, EventArgs.Empty);
        }

        private void DragTo(int y)
        {
            float gain = ((PlotTop + PlotBottom) / 2 - (y - grip)) / ((PlotBottom - PlotTop) / 2) * EqProfile.MaxGain;
            pull = Math.Max(-EqProfile.MaxGain, Math.Min(EqProfile.MaxGain, gain));
            Set(held, pull);
            Follow();
        }

        private void Release()
        {
            if (held < 0) return;
            held = -1;
            Changes();
        }

        // The band under the mouse; -1: none, or the keys are in use
        private void PointAt(int band)
        {
            if (band == hot) return;
            hot = band;
            Changes();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left)
            {
                int band = BandAt(e.X);
                PointAt(band);
                if (e.Clicks > 1) Set(band, 0f);
                else
                {
                    // On the point itself: it is taken as it is and does not jump to the mouse
                    int off = e.Y - (int)Math.Round(Y(Gains[band]));
                    grip = Math.Abs(off) <= GdiHelpers.S(10) ? off : 0;
                    held = band;
                    DragTo(e.Y);
                }
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (e.Location != lastMouse) // Windows also sends this message when nothing has moved
            {
                lastMouse = e.Location;
                if (held >= 0) DragTo(e.Y);
                PointAt(held >= 0 ? held : BandAt(e.X));
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Release(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!this.Capture) Release(); }
        protected override void OnMouseLeave(EventArgs e) { PointAt(-1); base.OnMouseLeave(e); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Point p = PointToClient(Cursor.Position);
            if (held < 0 && ClientRectangle.Contains(p))
            {
                if (turned != 0 && Math.Sign(turned) != Math.Sign(e.Delta)) turned = 0;
                turned += e.Delta;
                int steps = turned / 120;
                turned -= steps * 120;
                int band = BandAt(p.X);
                PointAt(band);
                if (steps != 0) Set(band, Gains[band] + steps * 0.5f);
            }
            base.OnMouseWheel(e);
        }

        protected override void OnGotFocus(EventArgs e) { Changes(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { held = -1; Changes(); base.OnLostFocus(e); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            e.Handled = true;
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            {
                int next = Math.Max(0, Math.Min(EqProfile.Bands - 1, chosen + (e.KeyCode == Keys.Left ? -1 : 1)));
                Set(next, Gains[next]);
            }
            else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.PageUp) Set(chosen, Gains[chosen] + (e.KeyCode == Keys.Up ? 0.5f : 3f));
            else if (e.KeyCode == Keys.Down || e.KeyCode == Keys.PageDown) Set(chosen, Gains[chosen] - (e.KeyCode == Keys.Down ? 0.5f : 3f));
            else if (e.KeyCode == Keys.Delete || e.KeyCode == Keys.D0) Set(chosen, 0f);
            else e.Handled = false;
            if (e.Handled) PointAt(-1); // the keys count now, not the mouse that may still lie there
            base.OnKeyDown(e);
        }

        private void DropPictures()
        {
            if (below != null) { below.Dispose(); store.Dispose(); }
            if (above != null) above.Dispose();
            below = null;
            store = null;
            above = null;
            belowOld = aboveOld = true;
        }

        private float LaneWidth { get { return 26 * GdiHelpers.UiScale; } }
        private float LaneTop { get { return PlotTop - 8 * GdiHelpers.UiScale; } }
        private float LaneHeight { get { return PlotBottom - PlotTop + 16 * GdiHelpers.UiScale; } }

        protected override void OnPaintBackground(PaintEventArgs e) { } // the lower picture covers everything

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            float f = GdiHelpers.UiScale;
            if (Width < 1 || Height < 1) return;
            if (above == null || above.Size != this.Size)
            {
                DropPictures();
                store = new BufferedGraphicsContext();
                store.MaximumBuffer = new Size(Width + 1, Height + 1);
                below = store.Allocate(g, new Rectangle(0, 0, Width, Height));
                above = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
                above.SetResolution(g.DpiX, g.DpiY);
            }
            if (drawnAccent != Accent) { drawnAccent = Accent; belowOld = aboveOld = true; }
            Color line = GdiHelpers.Mix(Theme.TextDim, Accent, lit);
            if (belowOld) DrawBelow(below.Graphics, line);
            if (aboveOld) using (Graphics b = Graphics.FromImage(above)) DrawAbove(b, line);
            belowOld = aboveOld = false;

            below.Render(g);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // The music rises in the lanes
            float wide = LaneWidth, top = LaneTop, height = LaneHeight;
            using (LinearGradientBrush music = new LinearGradientBrush(new RectangleF(0, top - 1, 1, height + 2), Color.FromArgb(120, line), Color.FromArgb(34, line), LinearGradientMode.Vertical))
            {
                for (int i = 0; i < EqProfile.Bands; i++)
                {
                    if (lane[i] > 0f)
                        using (SolidBrush over = new SolidBrush(Color.FromArgb((int)(26 * lane[i]), line)))
                        using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(X(i) - wide / 2, top, wide, height), 9f * f)) g.FillPath(over, path);
                    float tall = levels[i] * height;
                    if (tall < 2 * f) continue;
                    using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(X(i) - wide / 2, top + height - tall, wide, tall), Math.Min(9f * f, tall / 2))) g.FillPath(music, path);
                }
            }
            g.DrawImageUnscaled(above, 0, 0);
        }

        private void DrawBelow(Graphics g, Color line)
        {
            float f = GdiHelpers.UiScale;
            g.Clear(Theme.Main);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 14f * f))
            using (LinearGradientBrush b = new LinearGradientBrush(new Rectangle(0, -1, 1, Height + 2), GdiHelpers.Mix(Theme.Input, line, 0.07f * lit), Theme.Input, LinearGradientMode.Vertical))
            using (Pen p = new Pen(Theme.BorderInput, 1f)) { g.FillPath(b, path); g.DrawPath(p, path); }

            const TextFormatFlags middle = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
            float wide = LaneWidth;
            using (SolidBrush back = new SolidBrush(Color.FromArgb(Theme.Light ? 14 : 12, Theme.TextPrimary)))
                for (int i = 0; i < EqProfile.Bands; i++)
                    using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(X(i) - wide / 2, LaneTop, wide, LaneHeight), 9f * f)) g.FillPath(back, path);
            using (Pen p = new Pen(GdiHelpers.Mix(Theme.Input, Theme.TextDim, 0.5f), 1f))
            {
                p.DashStyle = DashStyle.Dash;
                float y = (float)Math.Round(Y(0));
                g.DrawLine(p, X(0) - wide / 2, y, X(9) + wide / 2, y);
            }
            for (int db = -12; db <= 12; db += 12)
                TextRenderer.DrawText(g, Text2(db), this.Font, new Rectangle(0, (int)Y(db) - GdiHelpers.S(9), GdiHelpers.S(32), GdiHelpers.S(18)), Theme.TextDim, middle);
            int strong = Marked;
            for (int i = 0; i < EqProfile.Bands; i++)
            {
                Rectangle cell = new Rectangle((int)X(i) - GdiHelpers.S(22), Height - GdiHelpers.S(40), GdiHelpers.S(44), GdiHelpers.S(17));
                TextRenderer.DrawText(g, Text2(Gains[i]), this.Font, cell, i == strong ? Theme.TextPrimary : GdiHelpers.Mix(Theme.TextMuted, Theme.TextPrimary, Gains[i] != 0f ? lit : 0f), middle);
                cell.Y += GdiHelpers.S(16);
                TextRenderer.DrawText(g, Names[i], this.Font, cell, Theme.TextDim, middle);
            }
        }

        private void DrawAbove(Graphics g, Color line)
        {
            float f = GdiHelpers.UiScale;
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            PointF[] curve = new PointF[EqProfile.Bands];
            for (int i = 0; i < curve.Length; i++) curve[i] = new PointF(X(i), Y(shown[i]));
            using (GraphicsPath area = new GraphicsPath())
            using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(0, LaneTop - 1, 1, LaneHeight + 2), line, line, LinearGradientMode.Vertical))
            {
                // Strong far away from the middle line, clear next to it
                Color strong = Color.FromArgb((int)(50 + 100 * lit), line), weak = Color.FromArgb((int)(10 + 12 * lit), line);
                ColorBlend blend = new ColorBlend();
                blend.Positions = new float[] { 0f, 0.5f, 1f };
                blend.Colors = new Color[] { strong, weak, strong };
                b.InterpolationColors = blend;
                area.FillMode = FillMode.Winding;
                area.AddCurve(curve, 0.4f);
                area.AddLine(X(9), Y(0), X(0), Y(0));
                area.CloseFigure();
                g.FillPath(b, area);
            }
            // A soft glow around the line
            for (int k = lit > 0f ? 0 : 2; k < 3; k++)
            {
                using (Pen p = new Pen(Color.FromArgb(k == 0 ? (int)(26 * lit) : k == 1 ? (int)(48 * lit) : 255, line), (k == 0 ? 11f : k == 1 ? 6f : 2.6f) * f))
                {
                    p.LineJoin = LineJoin.Round;
                    p.StartCap = p.EndCap = LineCap.Round;
                    g.DrawCurve(p, curve, 0.4f);
                }
            }
            for (int i = 0; i < EqProfile.Bands; i++)
            {
                float x = X(i), y = Y(shown[i]), r = (6.5f + 1.5f * marked[i]) * f, core = (3f + marked[i]) * f, halo = (8f + 6f * marked[i]) * f;
                if (marked[i] > 0f) using (SolidBrush b = new SolidBrush(Color.FromArgb((int)(60 * marked[i]), line))) g.FillEllipse(b, x - halo, y - halo, 2 * halo, 2 * halo);
                using (SolidBrush b = new SolidBrush(line)) g.FillEllipse(b, x - r, y - r, 2 * r, 2 * r);
                using (SolidBrush b = new SolidBrush(Theme.Light ? Color.White : Theme.Main)) g.FillEllipse(b, x - core, y - core, 2 * core, 2 * core);
            }
        }
    }

    // --- On/off switch; IsPrimary = on ---
    internal class ToggleSwitch : DialogButton
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = Height - 1f, knob = h - 6 * GdiHelpers.UiScale, gap = (h - knob) / 2;
            FollowState();
            Color back = GdiHelpers.Mix(GdiHelpers.Mix(Theme.Main, Theme.TextDim, 0.55f), PrimaryBack, On);
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(0.5f, 0.5f, Width - 1f, h), h / 2))
            using (SolidBrush b = new SolidBrush(back))
            {
                g.FillPath(b, path);
                if (Focused && ShowFocusCues) using (Pen p = new Pen(Theme.TextPrimary, 1f)) g.DrawPath(p, path);
            }
            using (SolidBrush b = new SolidBrush(GdiHelpers.Mix(Color.White, ForeActive, On))) g.FillEllipse(b, 0.5f + gap + (Width - 1f - 2 * gap - knob) * On, 0.5f + gap, knob, knob);
        }
    }

    // --- Media keys of keyboards, mice and headsets while Soloist plays ---
    // Windows sends them to the program that has announced itself as a player. spotify_player does that itself, Soloist does not.
    internal sealed class MediaKeys
    {
        [ComImport, Guid("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        private interface IControlsInterop
        {
            [return: MarshalAs(UnmanagedType.IInspectable)]
            object GetForWindow(IntPtr window, [In] ref Guid iid);
        }

        private readonly SystemMediaTransportControls controls;
        private string shownTitle = null;
        private string shownArtist = null;

        // pressed is called on a background thread
        public MediaKeys(IntPtr window, Action<SystemMediaTransportControlsButton> pressed)
        {
            IControlsInterop interop = (IControlsInterop)WindowsRuntimeMarshal.GetActivationFactory(typeof(SystemMediaTransportControls));
            Guid iid = new Guid("99fa3ff4-1742-42a6-902e-087d41f965ec"); // ISystemMediaTransportControls
            controls = (SystemMediaTransportControls)interop.GetForWindow(window, ref iid);
            controls.IsPlayEnabled = true;
            controls.IsPauseEnabled = true;
            controls.IsNextEnabled = true;
            controls.IsPreviousEnabled = true;
            controls.ButtonPressed += delegate(SystemMediaTransportControls s, SystemMediaTransportControlsButtonPressedEventArgs e) { pressed(e.Button); };
        }

        public void Show(bool playing, string title, string artist)
        {
            if (title != shownTitle || artist != shownArtist)
            {
                SystemMediaTransportControlsDisplayUpdater display = controls.DisplayUpdater;
                display.Type = MediaPlaybackType.Music;
                display.MusicProperties.Title = title;
                display.MusicProperties.Artist = artist;
                display.Update();
                shownTitle = title;
                shownArtist = artist;
            }
            MediaPlaybackStatus status = playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            if (controls.PlaybackStatus != status) controls.PlaybackStatus = status;
            if (!controls.IsEnabled) controls.IsEnabled = true;
        }

        public void Hide()
        {
            if (controls.IsEnabled) controls.IsEnabled = false;
        }
    }

    public class OverlayForm : Form, IMessageFilter
    {
        // --- Win32 Interop ---
        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);
        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        private const int WM_HOTKEY = 0x0312;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int HOTKEY_ID = 9001; // first of HotkeyNames.Length ids

        private const byte VK_MEDIA_NEXT_TRACK = 0xB0;
        private const byte VK_MEDIA_PREV_TRACK = 0xB1;
        private const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        // --- Modern Spotify Obsidian Palette ---
        // Always the colors of the current mode, see Theme
        private static Color bgMain { get { return Theme.Main; } }
        private static Color bgSurface { get { return Theme.Surface; } }
        private static Color bgCardHover { get { return Theme.CardHover; } }
        private static Color bgInput { get { return Theme.Input; } }
        private Color borderOuter = Theme.BorderOuter;
        private static Color borderInner { get { return Theme.BorderInner; } }
        private static Color accentGreen { get { return Theme.Green; } }
        private Color currentAccent = Color.FromArgb(29, 185, 84);
        private Color currentAccentFg = Color.FromArgb(12, 16, 14);
        private Color lastExtractedAccent = Color.FromArgb(29, 185, 84); // as in the cover, before Theme.Accent
        private bool dynamicAlbumTheme = true;
        private bool lightMode = false; // saved setting
        // What lies behind shines through more on white
        private static double NormalOpacity { get { return Theme.Light ? 0.99 : 0.96; } }
        private static Color textPrimary { get { return Theme.TextPrimary; } }
        private static Color textMuted { get { return Theme.TextMuted; } }
        private static Color textDim { get { return Theme.TextDim; } }

        // --- Dimensions ---
        private const int W = 458;
        private const int H_COMPACT = 104;
        private const int SEARCH_ROW = 46; // height the search field takes up in the drawer
        private const int FILTER_ROW = 44; // height the field for searching in a playlist takes up above the list
        private const int H_EXPANDED = 548;

        // --- Shared Cached Fonts (zero GDI leaks) ---
        private Font fontTrack;
        private Font fontArtist;
        private Font fontBadge;
        private Font fontTime;
        private Font fontSearch;
        private Font fontPlaceholder;
        private Font fontTab;
        private Font fontBtnSmall;
        private Font fontBtnBold;
        private Font fontDrawerInfo;
        private Font fontFooter;

        // --- Header Controls ---
        private BufferedPanel headerPanel;
        private RoundedAlbumArt picArt;
        private Label lblTrack;
        private Label lblArtist;
        private Label lblTimeCur;
        private Label lblTimeDur;
        private ModernSlider seekSlider;
        private ModernButton btnShuffle;
        private ModernButton btnPrev;
        private ModernButton btnPlay;
        private ModernButton btnNext;
        private ModernButton btnMute;
        private ModernSlider volSlider;
        private ModernButton btnExpand;
        private ModernButton btnHide;
        private ModernButton btnLike;
        private ModernButton btnAdd;
        private ModernButton btnMenu;
        private ModernButton btnRepeat;

        // --- Drawer Controls ---
        private BufferedPanel drawerPanel;
        private RoundedSearchBox searchWrap;
        private TextBox txtSearch;
        private Label lblSearchPlaceholder;
        private ModernButton btnClearSearch;
        private ModernButton btnSearchGo;
        private ModernButton btnFindSongs;
        private ModernButton btnFindPlaylists;
        private ModernButton btnFilter;
        private ModernButton btnSort;
        private RoundedSearchBox filterWrap;
        private TextBox txtFilter;
        private Label lblFilterPlaceholder;
        private ModernButton btnCloseFilter;
        private ModernButton tabPlaylists;
        private ModernButton tabLiked;
        private ModernButton tabRecent;
        private ModernButton tabSearch;
        private ModernButton btnBackPlaylists;
        private ModernButton btnClearHistory;
        private Label lblDrawerInfo;
        private ModernTrackList trackList;
        private BufferedPanel footerPanel;
        private BufferedPanel statusDot;
        private Label lblFooterStatus;
        private ModernButton btnAutoplay;
        private ModernButton btnTerminal;
        private ModernButton btnQueue;
        private ModernButton btnDevice;

        private NotifyIcon trayIcon;
        private ContextMenuStrip mainMenu;
        private DateTime mainMenuClosedUtc = DateTime.MinValue;
        private bool mainMenuWasOpen = false;
        private ToolStripMenuItem menuDynamicColors;
        private ToolTip tip;
        private Timer pollTimer;

        // --- State ---
        private readonly Dictionary<Control, Rectangle> baseBounds = new Dictionary<Control, Rectangle>();
        private static readonly string[] HotkeyNames = new string[] { Lang.T("Zeigen / Verstecken", "Show / hide"), "Play / Pause", Lang.T("Nächster Song", "Next song"), Lang.T("Vorheriger Song", "Previous song"), Lang.T("Lauter", "Louder"), Lang.T("Leiser", "Quieter"), Lang.T("Song liken", "Like song") };
        private int[] hotkeys = new int[] { (1 << 16) | (int)Keys.M, 0, 0, 0, 0, 0, 0 }; // modifiers << 16 | key; 0 = off
        private const string AutostartKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AutostartSwitchKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string LibraryUrl = "https://api.spotify.com/v1/me/library";
        private volatile string userId = "";
        private volatile string chosenDeviceId = ""; // picked in the device menu; empty = this PC
        private DateTime chosenDeviceUtc = DateTime.MinValue;
        private DateTime lastQueueAddUtc = DateTime.MinValue;
        private volatile string playingContextUri = null; // running playlist or album
        private string repeatMode = "off";
        private volatile bool repeatBlocked = false; // Spotify forbids "repeat all", e.g. when no album or playlist is behind the song
        private volatile bool repeatTrackBlocked = false; // Spotify forbids "repeat this song"
        private volatile bool shuffleBlocked = false;
        // Choosing a playlist for a song (activeTab "pick") and the view to go back to afterwards
        private string pickUri = "";
        private string pickTitle = "";
        private string pickFromTab = "playlists";
        private bool pickOpenedDrawer = false;
        private List<MediaItem> pickFromItems = null; // null: load that tab again
        private string pickFromHeader = "";
        private bool pickFromBack = false;
        private float pickFromScroll = 0f;
        private string pickFromFilter = null; // text of the search inside the list, null: not open
        private float pickFromFilterScroll = 0f;
        private ListRest pickFromRest = null;
        private bool listLoading = false;
        private int listGeneration = 0; // view that listLoading belongs to
        private string shownStatus = null;
        private string artistBeforeStatus = "";
        private Timer statusTimer;
        private bool currentLiked = false;
        private volatile string likeCheckedUri = "";
        private volatile int likeGeneration = 0;
        private bool backShown = false;
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        private readonly IntPtr frontBefore = GetForegroundWindow(); // building the window already takes the keyboard
        private DateTime statusHoldUntilUtc = DateTime.MinValue;
        private DateTime sleepAtUtc = DateTime.MaxValue;
        private bool sleepEndOfTrack = false;
        private string sleepTrackUri = "";
        private int sleepLastRemainingMs = int.MaxValue;
        private int sleepGeneration = 0;
        private bool isExpanded = false;
        private bool isPlaying = false;
        private bool isShuffle = false;
        private bool isAutoplay = true;
        private bool isMuted = false;
        private float lastNonMuteVol = 0.8f;
        private bool allowExit = false;
        private bool backendOnline = false;
        private bool startedBackendMyself = false;
        private bool loginInProgress = false;
        private bool updateInProgress = false;
        private volatile bool pollInFlight = false;
        private volatile bool otherDevicePlaying = false;
        private volatile int viewGeneration = 0; // bumped whenever the drawer shows something else
        private int autoplayGeneration = 0;
        private int hiddenPollTicks = 0;
        private bool polledLastTick = false;
        private int lastProgressMs = 0;
        private DateTime lastProgressUtc = DateTime.MinValue;
        private DateTime playlistsLoadedUtc = DateTime.MinValue;
        private DateTime likedLoadedUtc = DateTime.MinValue;
        private readonly object autoplayLock = new object();
        private List<string> userQueued = new List<string>(); // songs this app has queued that have not played yet
        private List<MediaItem> pendingAutoplay = new List<MediaItem>(); // similar songs, queued shortly before the seed ends
        private string pendingAutoplaySeed = "";
        private volatile bool loginExpired = false;
        private volatile bool loginCancelRequested = false;
        private bool showAccountDialog = false;
        private Action afterLoginCancel = null;
        private DateTime rateLimitUntilUtc = DateTime.MinValue;
        private DateTime lastAutoRestartUtc = DateTime.MinValue;
        private readonly object logLock = new object();
        private readonly object tokenRefreshLock = new object();
        private readonly object tokenFileLock = new object(); // held only for reading or writing, never during a request
        private volatile int accountGeneration = 0; // bumped on signing out: answers for the old account no longer count
        private readonly object deviceLock = new object();
        private string cachedSpotifyLiteDeviceId = "";
        private bool cachedSpotifyLiteActive = false;
        private DateTime lastDeviceQueryUtc = DateTime.MinValue;
        private string activeDeviceName = "";
        private volatile bool accountTierChecked = false;
        private DateTime accountRetryUtc = DateTime.MinValue;
        private bool nonPremiumWarned = false;
        private bool audioErrorDialogShown = false;
        private string lastObservedTrackUri = "";
        private int lastObservedProgressMs = 0;
        private DateTime lastTrackChangeUtc = DateTime.MinValue;
        private int rapidSkipCount = 0;
        private DateTime lastBackendLogCheckUtc = DateTime.MinValue;
        private string lastReportedBackendError = "";
        private readonly string debugLogPath;
        private const int MaxDebugLogBytes = 131072;
        private const string AppVersion = "1.13.1";
        private const string UpdateUrlPrefix = "https://github.com/stef-wef/Spotify-Lite/";
        private const string UpdateManifestUrl = "https://github.com/stef-wef/Spotify-Lite/raw/main/version.json";
        private const string TokenFileName = "d420a117a32841c2b3474932e49fb54b_token.json";
        private const string WebApiClientId = "d420a117a32841c2b3474932e49fb54b";
        private const string WebApiRedirectUri = "http://127.0.0.1:8989/ncspot_login";
        private const string StreamingRedirectUri = "http://127.0.0.1:8989/login";
        private const string WebApiScopes = "user-read-private user-read-playback-state user-modify-playback-state user-read-currently-playing app-remote-control streaming playlist-read-private playlist-read-collaborative playlist-modify-private playlist-modify-public user-follow-modify user-follow-read user-read-playback-position user-top-read user-read-recently-played user-library-modify user-library-read";

        private void DebugLog(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            try
            {
                lock (logLock)
                {
                    if (string.IsNullOrEmpty(debugLogPath)) return;
                    if (File.Exists(debugLogPath))
                    {
                        FileInfo fi = new FileInfo(debugLogPath);
                        if (fi.Length > MaxDebugLogBytes)
                        {
                            byte[] all = File.ReadAllBytes(debugLogPath);
                            int keep = Math.Min(all.Length, MaxDebugLogBytes / 2);
                            int start = all.Length - keep;
                            while (start < all.Length && all[start] != (byte)'\n') start++;
                            if (start < all.Length) start++;
                            int len = all.Length - start;
                            using (FileStream fs = new FileStream(debugLogPath, FileMode.Create, FileAccess.Write, FileShare.Read))
                            {
                                byte[] hdr = Encoding.UTF8.GetBytes("[--- log auto-truncated ---]\r\n");
                                fs.Write(hdr, 0, hdr.Length);
                                if (len > 0) fs.Write(all, start, len);
                            }
                        }
                    }
                    string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + message + Environment.NewLine;
                    File.AppendAllText(debugLogPath, line, new UTF8Encoding(false));
                }
            }
            catch { }
        }

        private string GetLatestBackendLogPath()
        {
            try
            {
                string cacheDir = GetActiveCacheDir();
                if (!Directory.Exists(cacheDir)) return null;
                string[] files = Directory.GetFiles(cacheDir, "spotify-player-*.log");
                if (files == null || files.Length == 0) return null;
                string newest = files[0];
                DateTime newestTime = File.GetLastWriteTimeUtc(newest);
                for (int i = 1; i < files.Length; i++)
                {
                    DateTime wt = File.GetLastWriteTimeUtc(files[i]);
                    if (wt > newestTime)
                    {
                        newestTime = wt;
                        newest = files[i];
                    }
                }
                return newest;
            }
            catch
            {
                return null;
            }
        }

        private string[] ReadTailLinesShared(string path, int maxLines)
        {
            List<string> result = new List<string>();
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return result.ToArray();
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (StreamReader sr = new StreamReader(fs, Encoding.UTF8))
                {
                    // Only the end of the file: the engine log grows all day and is looked at every few seconds
                    long window = maxLines * 2048L;
                    if (fs.Length > window)
                    {
                        fs.Seek(-window, SeekOrigin.End);
                        sr.ReadLine(); // most likely cut in half
                    }
                    Queue<string> q = new Queue<string>();
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (q.Count >= maxLines) q.Dequeue();
                        q.Enqueue(line);
                    }
                    result.AddRange(q);
                }
            }
            catch { }
            return result.ToArray();
        }

        // Meant to be sent to somebody for help: no account names in it
        private string DiagnosticSnapshot()
        {
            StringBuilder snap = new StringBuilder();
            snap.AppendLine("=== DIAGNOSTIK-SNAPSHOT (v" + AppVersion + ") ===");
            snap.AppendLine("BaseDir: " + AppDomain.CurrentDomain.BaseDirectory);
            snap.AppendLine("PortableMode: " + IsPortableConfigMode());
            snap.AppendLine("CacheDir: " + GetActiveCacheDir());
            snap.AppendLine("SpotifyPlayerExe: " + ResolveSpotifyPlayerExe() + " (Exists=" + File.Exists(ResolveSpotifyPlayerExe()) + ")");
            snap.AppendLine("SpotifyPlayerRunning: " + IsSpotifyPlayerRunning());
            snap.AppendLine("HasWebToken: " + HasWebApiTokenInActiveCache() + " | HasStreamingCreds: " + HasStreamingCredentials());
            snap.AppendLine("CachedSpotifyLiteDeviceId: " + (string.IsNullOrEmpty(cachedSpotifyLiteDeviceId) ? "(keins)" : cachedSpotifyLiteDeviceId) + " | ActiveDevice: " + (string.IsNullOrEmpty(activeDeviceName) ? "(unbekannt)" : activeDeviceName));
            snap.AppendLine("WASAPI Volume: " + AudioMixerHelper.GetAppVolume(EngineProcess).ToString("0.00") + " | Muted: " + AudioMixerHelper.IsAppMuted(EngineProcess));

            snap.AppendLine("Engine: " + EngineProcess);
            snap.AppendLine("Equalizer: " + Equalizer.State + " | Gaps: " + Equalizer.Gaps + (Equalizer.Problem != "" ? " | " + Equalizer.Problem : ""));
            AppendSoloistLog(snap);
            string spLog = useSoloist ? null : GetLatestBackendLogPath();
            if (!string.IsNullOrEmpty(spLog))
            {
                snap.AppendLine("--- Letzte 80 Zeilen aus " + Path.GetFileName(spLog) + " ---");
                string[] tail = ReadTailLinesShared(spLog, 80);
                for (int i = 0; i < tail.Length; i++)
                {
                    string l = tail[i];
                    if (l.IndexOf("Bearer ", StringComparison.OrdinalIgnoreCase) >= 0) l = "[redacted bearer line]";
                    snap.AppendLine("  " + l);
                }
            }
            else if (!useSoloist)
            {
                snap.AppendLine("--- Kein spotify-player-*.log im Cache gefunden ---");
            }

            string btPath = !string.IsNullOrEmpty(spLog) ? Path.ChangeExtension(spLog, ".backtrace") : null;
            if (!string.IsNullOrEmpty(btPath) && File.Exists(btPath))
            {
                FileInfo btFi = new FileInfo(btPath);
                if (btFi.Length > 0)
                {
                    snap.AppendLine("--- Backtrace (" + Path.GetFileName(btPath) + ") ---");
                    string[] btTail = ReadTailLinesShared(btPath, 20);
                    for (int i = 0; i < btTail.Length; i++) snap.AppendLine("  " + btTail[i]);
                }
            }
            snap.AppendLine("=== ENDE SNAPSHOT ===");
            string text = System.Text.RegularExpressions.Regex.Replace(snap.ToString(), "(?i)(authenticated as )\\S+", "$1(Konto)");
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return home == "" ? text : text.Replace(home, "%USERPROFILE%");
        }

        private void OpenDebugLog()
        {
            try
            {
                DebugLog(DiagnosticSnapshot());

                if (!File.Exists(debugLogPath))
                {
                    File.WriteAllText(debugLogPath, "Spotify Lite Debug-Log erstellt.\r\n", new UTF8Encoding(false));
                }
                Process.Start(new ProcessStartInfo("notepad.exe", "\"" + debugLogPath + "\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Tell("Spotify Lite", Lang.T("Das Fehlerprotokoll lässt sich nicht öffnen:\n", "The error log cannot be opened:\n") + ex.Message);
            }
        }

        private bool IsPortableConfigMode()
        {
            return Directory.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config"));
        }

        private string GetPortableConfigDir()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config");
        }

        private string GetPortableCacheDir()
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "cache");
            try { if (IsPortableConfigMode() && !Directory.Exists(dir)) Directory.CreateDirectory(dir); } catch { }
            return dir;
        }

        private string GetActiveCacheDir()
        {
            if (IsPortableConfigMode()) return GetPortableCacheDir();
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "spotify-player");
        }

        private string GetBackendCliArgs()
        {
            if (IsPortableConfigMode())
            {
                return string.Format("-c \"{0}\" -C \"{1}\"", GetPortableConfigDir(), GetPortableCacheDir());
            }
            return "";
        }

        private string ResolveSpotifyPlayerExe()
        {
            string local = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "spotify_player.exe");
            if (File.Exists(local)) return local;

            string winget = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                @"Microsoft\WinGet\Packages\aome510.spotify-player_Microsoft.Winget.Source_8wekyb3d8bbwe\spotify_player.exe");
            if (File.Exists(winget)) return winget;

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            string[] dirs = pathEnv.Split(Path.PathSeparator);
            for (int i = 0; i < dirs.Length; i++)
            {
                string d = dirs[i].Trim();
                if (string.IsNullOrEmpty(d)) continue;
                try
                {
                    string cand = Path.Combine(d, "spotify_player.exe");
                    if (File.Exists(cand)) return cand;
                }
                catch { }
            }
            return local;
        }
        private string activeTab = "playlists"; // playlists | liked | recent | search | queue | pick
        private string currentTrackUri = "";
        private string lastArtUrl = "";
        private string failedArtUrl = ""; // this cover did not load, next try at artRetryUtc
        private DateTime artRetryUtc = DateTime.MinValue;
        private int currentDurationMs = 0;
        private DateTime lastVolWrite = DateTime.MinValue;

        private List<MediaItem> cachedPlaylists = new List<MediaItem>();
        private List<MediaItem> cachedLiked = new List<MediaItem>();

        private List<string> recentSearches = new List<string>();
        private bool showingRecentSearches = false;

        private readonly string settingsPath;
        private readonly string recentSearchesPath;
        private bool autoLoginOnStart = false;

        public OverlayForm() : this(false, false)
        {
        }

        public OverlayForm(bool autoLogin, bool withWindows)
        {
            autoLoginOnStart = autoLogin;
            debugLogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "debug.log");
            settingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "overlay_settings.txt");
            recentSearchesPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "recent_searches.txt");
            playlistUsagePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "playlist_usage.txt");
            LoadPlaylistUsage();
            DebugLog("Startup v" + AppVersion + " | autoLogin=" + autoLogin + " | portable=" + IsPortableConfigMode() + " | baseDir=" + AppDomain.CurrentDomain.BaseDirectory + " | cacheDir=" + GetActiveCacheDir());
            LoadRecentSearches();

            GdiHelpers.UiScale = 1f; // built at normal size, ApplyUiSize scales afterwards
            CreateFonts();

            this.Text = "Spotify Lite";
            this.FormBorderStyle = FormBorderStyle.None;
            this.TopMost = true;
            this.ShowInTaskbar = false;
            this.Width = W;
            this.Height = H_COMPACT;
            this.BackColor = bgMain;
            this.Opacity = NormalOpacity;
            this.DoubleBuffered = true;
            this.SetStyle(ControlStyles.ResizeRedraw, true);
            this.Font = fontArtist;

            this.StartPosition = FormStartPosition.Manual;
            LoadWindowPosition();

            try
            {
                string icoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SpotifyLite.ico");
                if (File.Exists(icoPath)) this.Icon = new Icon(icoPath);
            }
            catch { }

            tip = new ToolTip();
            tip.AutoPopDelay = 4000;
            tip.InitialDelay = 450;

            fadeTimer.Interval = 10; // Windows makes 16 ms of it, about one screen frame
            fadeTimer.Tick += FadeTimer_Tick;
            BuildHeader();
            BuildDrawer();
            BuildTray();
            ApplyRoundedRegion();
            RememberBounds(this);
            InitMiniView();
            ApplyUiSize(Math.Min(savedUiScale * GdiHelpers.SystemScale, LargestScale()));
            if (lyricsOn) { SetDrawerRoom(false); ApplyRoundedRegion(); }
            ApplyLightMode(); // built dark up to here

            // Started by Windows: visible, but the window in front keeps the keyboard
            if (withWindows)
            {
                this.Shown += delegate { if (frontBefore != IntPtr.Zero && GetForegroundWindow() == this.Handle) SetForegroundWindow(frontBefore); };
            }

            this.Paint += OverlayForm_Paint;
            this.MouseDown += DragWindow_MouseDown;
            this.LocationChanged += delegate { corners.Move(this, Rectangle.Round(ShapeRect())); SaveWindowPosition(); UpdateArrow(); if (drawerMoving) drawerGhost.Location = GhostPlace(); else if (ghostTimer != null && ghostTimer.Enabled) HideGhost(); };
            this.Load += delegate
            {
                RegisterHotkeys();
                LoadEqualizer();
                Application.AddMessageFilter(this);
                EnsureHiddenBackendRunning();
                SyncBackendVolume();
                if ((autoLoginOnStart && !HasCompleteLogin()) || (IsPortableConfigMode() && HasWebApiTokenInActiveCache() && !HasStreamingCredentials()))
                {
                    StartInteractiveLogin();
                }
                else
                {
                    PollNowPlayingAsync();
                }

                // Non-blocking silent startup update check from GitHub
                Task.Run(delegate
                {
                    System.Threading.Thread.Sleep(3000);
                    CheckForUpdatesAsync(false);
                    RefreshSoloist();
                });
            };
            this.FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                SaveWindowPosition();
                if (!allowExit && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    this.Hide();
                }
                else
                {
                    Application.RemoveMessageFilter(this);
                    UnregisterHotkeys();
                    if (equalizerDialog != null) equalizerDialog.Close();
                    Equalizer.Stop();
                    if (startedBackendMyself) StopBackend();
                    if (trayIcon != null) trayIcon.Visible = false;
                }
            };

            pollTimer = new Timer();
            pollTimer.Interval = 1800;
            pollTimer.Tick += delegate
            {
                if (DateTime.UtcNow >= sleepAtUtc) PauseForSleep();
                UpdateMediaKeys(); // also notices a change of the player
                UpdateEqualizer();
                // Hidden overlay: poll every 4th tick only (saves CPU and Spotify rate limit)
                if (!this.Visible && (++hiddenPollTicks % 4) != 0) return;
                if (this.Visible && AdvanceProgressLocally()) return;
                PollNowPlayingAsync();
            };
            this.VisibleChanged += delegate { if (this.Visible) { ShowFullView(); UpdateArrow(); } DrawCorners(); FollowLyrics(); };
            this.VisibleChanged += delegate { if (this.Visible && this.IsHandleCreated && pollTimer != null) PollNowPlayingAsync(); };
            pollTimer.Start();
        }

        // Visible overlay: every other tick moves the progress bar without asking Spotify, which halves
        // the requests. Returns false when a real poll is due.
        private bool AdvanceProgressLocally()
        {
            int ms = lastProgressMs + (int)(DateTime.UtcNow - lastProgressUtc).TotalMilliseconds;
            polledLastTick = !polledLastTick;
            if (polledLastTick || (isPlaying && ms > currentDurationMs)) { polledLastTick = true; return false; }
            if (!isPlaying) return true;
            if (!seekSlider.Held) lblTimeCur.Text = FormatMs(ms);
            SetProgress((float)ms / currentDurationMs);
            return true;
        }

        public bool PreFilterMessage(ref Message m)
        {
            if ((m.Msg == WM_MOUSEMOVE || m.Msg == WM_LBUTTONDOWN) && miniTo == 1f && PointerInside())
            {
                AnimateMini(0f, 260);
                WatchPointer(0);
            }
            if ((m.Msg == WM_MOUSEMOVE || m.Msg == WM_LBUTTONUP) && DragMouse(m.Msg)) return true;
            if ((m.Msg == WM_MOUSEMOVE || m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONUP) && CornerMouse(m.Msg, Cursor.Position, Control.FromHandle(m.HWnd))) return true;
            if (m.Msg == WM_MOUSEWHEEL && VolumeWheel(Cursor.Position, (short)((m.WParam.ToInt64() >> 16) & 0xFFFF))) return true;
            if (m.Msg == WM_MOUSEWHEEL && this.Visible && isExpanded && trackList != null && trackList.IsHandleCreated)
            {
                Point pt = trackList.PointToClient(Cursor.Position);
                if (trackList.ClientRectangle.Contains(pt))
                {
                    int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                    trackList.HandleWheelDelta(delta);
                    return true;
                }
            }
            return false;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                return cp;
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && trackList.CancelDrag()) return true;
            if (keyData == Keys.Escape && isExpanded && filterOpen)
            {
                CloseFilter();
                return true;
            }
            if (keyData == Keys.Escape && isExpanded)
            {
                ToggleDrawer();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void WndProc(ref Message m)
        {
            int hotkey = m.Msg == WM_HOTKEY ? m.WParam.ToInt32() - HOTKEY_ID : -1;
            if (hotkey >= 0 && hotkey < hotkeys.Length)
            {
                RunHotkey(hotkey);
            }
            else if (Program.WM_SHOW_EXISTING != 0 && m.Msg == (int)Program.WM_SHOW_EXISTING)
            {
                if (!this.Visible) this.Show();
                this.TopMost = true;
                this.Activate();
            }
            base.WndProc(ref m);
        }

        // --- Mini view ---
        // Without the mouse the overlay shrinks to cover, title and progress. The window itself keeps its size
        // and place; only its visible shape and the header controls move, so nothing jumps and the saved
        // position stays the same. No timer runs while the overlay is small.
        private const int MINI_W = 236;
        private const int MINI_H = 56;
        private const int LeaveDelayMs = 1000;
        private bool autoMini = true;
        private float mini = 0f;       // 0 = full, 1 = small
        private float miniFrom = 0f;
        private float miniTo = 0f;
        private bool miniRight = false; // corner it shrinks to: the one closest to the screen edge
        private bool miniBottom = false;
        private int miniDurationMs = 1;
        private float miniElapsed = 0f; // ms of the animation that were really shown
        private long miniLastTick = 0;
        private DateTime awaySinceUtc = DateTime.MinValue;
        private Timer miniTimer;
        private Timer leaveTimer;

        private static float Lerp(float a, float b, float t) { return a + (b - a) * t; }

        private RectangleF MiniRect()
        {
            return new RectangleF(miniRight ? S(W - MINI_W) : 0, miniBottom ? HeaderHeight - MiniHeight : 0, S(MINI_W), MiniHeight);
        }

        // Visible part of the window
        private RectangleF ShapeRect()
        {
            return Rectangle.Round(ExactShape()); // whole pixels, so that straight edges stay sharp
        }

        private RectangleF ExactShape()
        {
            if (drawerMoving)
            {
                // Only the header; no corners where the moving drawer joins it
                float beyond = Math.Min(DrawerJoin, drawerPanel.Height * drawerOpen);
                return new RectangleF(0, drawerUp ? -beyond : 0, this.Width, HeaderHeight + beyond);
            }
            int height = lyricsMoving && !isExpanded ? HeaderHeight : this.Height;
            if (mini <= 0f) return new RectangleF(0, 0, this.Width, height);
            RectangleF to = MiniRect();
            return new RectangleF(Lerp(0, to.X, mini), Lerp(0, to.Y, mini), Lerp(this.Width, to.Width, mini), Lerp(height, to.Height, mini));
        }

        private bool PointerInside()
        {
            Point p = Cursor.Position;
            return ShapeRect().Contains(p.X - this.Left, p.Y - this.Top);
        }

        private void InitMiniView()
        {
            miniTimer = new Timer();
            miniTimer.Interval = 10;
            miniTimer.Tick += delegate
            {
                // As in StepDrawer: after a delay it goes on from there instead of jumping
                long now = Stopwatch.GetTimestamp();
                miniElapsed += miniLastTick == 0 ? 8f : Math.Min(34f, (now - miniLastTick) * 1000f / Stopwatch.Frequency);
                miniLastTick = now;
                float t = this.Visible ? Math.Min(1f, miniElapsed / miniDurationMs) : 1f;
                float e = miniTo == 0f ? 1f - (float)Math.Pow(1f - t, 2) : t; // growing starts quickly and settles gently
                SetMini(t >= 1f ? miniTo : Lerp(miniFrom, miniTo, e * e * (3f - 2f * e)));
                if (t >= 1f) StopMini();
            };
            leaveTimer = new Timer();
            leaveTimer.Interval = 200;
            leaveTimer.Tick += delegate
            {
                if (!autoMini || !this.Visible || miniTo == 1f) { leaveTimer.Stop(); return; }
                bool busy = isExpanded || drawerMoving || lyricsMoving || openMenus > 0 || Control.MouseButtons != MouseButtons.None
                    || !this.CanFocus || loginInProgress || updateInProgress; // CanFocus: false while a dialog is open
                if (busy || PointerInside())
                {
                    awaySinceUtc = DateTime.UtcNow;
                    return;
                }
                if ((DateTime.UtcNow - awaySinceUtc).TotalMilliseconds < LeaveDelayMs) return;
                if (!HasCompleteLogin()) { awaySinceUtc = DateTime.UtcNow.AddSeconds(5); return; } // the login hint must stay visible
                Rectangle wa = Screen.FromControl(this).WorkingArea;
                if (mini == 0f)
                {
                    miniRight = this.Left + this.Width / 2 > wa.Left + wa.Width / 2;
                    miniBottom = this.Top + this.Height / 2 > wa.Top + wa.Height / 2;
                }
                AnimateMini(1f, 380);
                leaveTimer.Stop();
            };
        }

        // Counts the time without the mouse from now on
        private void WatchPointer(int extraMs)
        {
            if (leaveTimer == null || !autoMini) return;
            awaySinceUtc = DateTime.UtcNow.AddMilliseconds(extraMs);
            leaveTimer.Start();
        }

        private void AnimateMini(float target, int fullDurationMs)
        {
            miniFrom = mini;
            miniTo = target;
            miniDurationMs = Math.Max(60, (int)(fullDurationMs * Math.Abs(target - mini)));
            miniElapsed = 0f;
            miniLastTick = 0;
            if (miniTimer.Enabled) return;
            timeBeginPeriod(1);
            miniTimer.Start();
        }

        private void StopMini()
        {
            if (!miniTimer.Enabled) return;
            miniTimer.Stop();
            timeEndPeriod(1);
        }

        // Full view at once, for everything that needs the normal layout
        private void ShowFullView()
        {
            if (miniTimer == null) return;
            StopMini();
            miniTo = 0f;
            if (mini != 0f) SetMini(0f);
            WatchPointer(1500);
        }

        private void SetMini(float value)
        {
            mini = value;
            RectangleF to = MiniRect();
            headerPanel.SuspendLayout();
            MoveHeaderControl(picArt, to, 8, 8, 40, 40);
            PlaceTitle();

            // Buttons are gone in the first third of the way, before cover and text pass over them
            float alpha = Math.Max(0f, 1f - mini * 3f);
            foreach (Control c in headerPanel.Controls)
            {
                if (c == picArt || c == lblTrack || c == lblArtist) continue;
                ModernButton b = c as ModernButton;
                ModernSlider sl = c as ModernSlider;
                if (b != null) b.Alpha = alpha;
                else if (sl != null) sl.Alpha = alpha;
                else c.ForeColor = GdiHelpers.Mix(bgMain, textDim, alpha);
                bool show = alpha > 0f;
                if (c.Visible != show) c.Visible = show;
            }
            headerPanel.ResumeLayout(false);
            ApplyRoundedRegion();
            headerPanel.Invalidate(true);
            this.Update();
        }

        private void MoveHeaderControl(Control c, RectangleF to, int x, int y, int w, int h)
        {
            Rectangle r = baseBounds[c];
            float up = badgeLift * badgeLift * (3f - 2f * badgeLift) * GdiHelpers.UiScale * (c == lblTrack ? 7f : c == lblArtist ? 10f : 0f); // room for the badge
            c.Bounds = new Rectangle(
                (int)Math.Round(Lerp(S(r.X), to.X + S(x), mini)), (int)Math.Round(Lerp(S(r.Y) - up, to.Y + S(y), mini)),
                (int)Math.Round(Lerp(S(r.Width), S(w), mini)), (int)Math.Round(Lerp(S(r.Height), S(h), mini)));
        }

        // --- "Lossless" below the artist, only while Soloist itself reports it for the running song ---
        private float badgeAlpha = 0f, badgeLift = 0f; // 0 to 1: the badge, and title and artist making room for it
        private bool badgeOn = false;
        private DateTime badgeRoomUntilUtc = DateTime.MinValue; // between two songs the quality is unknown for a moment
        private Timer badgeTimer;
        private long badgeLastTick = 0;

        private void UpdateBadge()
        {
            bool lossless;
            string name = QualityName(out lossless);
            if (!lossless && badgeOn) badgeRoomUntilUtc = DateTime.UtcNow.AddSeconds(3);
            if (!lossless && (name != "" || !EngineAnswers)) badgeRoomUntilUtc = DateTime.MinValue;
            badgeOn = lossless;
            if (badgeAlpha == (badgeOn ? 1f : 0f) && badgeLift == badgeAlpha) return;
            if (badgeTimer == null)
            {
                badgeTimer = new Timer();
                badgeTimer.Interval = 10;
                badgeTimer.Tick += delegate { StepBadge(); };
            }
            if (badgeTimer.Enabled) return;
            badgeLastTick = Stopwatch.GetTimestamp();
            badgeTimer.Start();
        }

        private void StepBadge()
        {
            bool room = badgeOn || DateTime.UtcNow < badgeRoomUntilUtc;
            long now = Stopwatch.GetTimestamp();
            float step = this.Visible ? Math.Min(34f, (now - badgeLastTick) * 1000f / Stopwatch.Frequency) / 200f : 1f;
            badgeLastTick = now;
            float lift = Math.Max(0f, Math.Min(1f, badgeLift + (room ? step : -step)));
            float alpha = Math.Max(0f, Math.Min(1f, badgeAlpha + (badgeOn ? (lift > 0.5f ? step : 0f) : -2f * step)));
            if (lift != badgeLift)
            {
                badgeLift = lift;
                PlaceTitle();
            }
            if (alpha != badgeAlpha)
            {
                badgeAlpha = alpha;
                headerPanel.Invalidate(new Rectangle(S(70), S(44), S(120), S(22)));
            }
            if (badgeAlpha == (badgeOn ? 1f : 0f) && badgeLift == badgeAlpha) badgeTimer.Stop();
        }

        private void PlaceTitle()
        {
            RectangleF to = MiniRect();
            MoveHeaderControl(lblArtist, to, 57, 26, MINI_W - 69, 18);
            MoveHeaderControl(lblTrack, to, 57, 6, MINI_W - 69, 22);
            // The title is in front: where it reaches into the line below, it hides the top of the artist
            int height = lblArtist.Top - lblTrack.Top;
            if (lblTrack.Height > height) lblTrack.Height = height;
        }

        private void DrawBadge(Graphics g)
        {
            float alpha = badgeAlpha * Math.Max(0f, 1f - mini * 3f);
            if (alpha <= 0f) return;
            float u = GdiHelpers.UiScale;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            float width = g.MeasureString("Lossless", fontBadge, PointF.Empty, StringFormat.GenericTypographic).Width + 12f * u;
            RectangleF r = new RectangleF(S(75), S(47), width, 14f * u);
            using (SolidBrush br = new SolidBrush(GdiHelpers.Fade(textPrimary, alpha * 0.13f)))
            using (GraphicsPath gp = GdiHelpers.CreateRoundRect(r, 4f * u)) g.FillPath(br, gp);
            using (StringFormat f = new StringFormat(StringFormat.GenericTypographic))
            using (SolidBrush br = new SolidBrush(GdiHelpers.Fade(textPrimary, alpha * 0.85f)))
            {
                f.Alignment = StringAlignment.Center;
                f.LineAlignment = StringAlignment.Center;
                g.DrawString("Lossless", fontBadge, br, r, f);
            }
        }

        private RectangleF MiniProgressRect()
        {
            RectangleF to = MiniRect();
            return new RectangleF(to.X + S(60), to.Y + S(47), S(MINI_W - 74), 3f * GdiHelpers.UiScale);
        }

        private void DrawMiniProgress(Graphics g)
        {
            float alpha = Math.Max(0f, mini * 2f - 1f);
            if (alpha <= 0f) return;
            RectangleF r = MiniProgressRect();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush br = new SolidBrush(GdiHelpers.Fade(Theme.TrackMini, alpha)))
            using (GraphicsPath gp = GdiHelpers.CreatePill(r.X, r.Y, r.Width, r.Height)) g.FillPath(br, gp);
            float done = r.Width * Math.Max(0f, Math.Min(1f, seekSlider.Value));
            if (done <= r.Height) return;
            using (SolidBrush br = new SolidBrush(GdiHelpers.Fade(currentAccent, alpha)))
            using (GraphicsPath gp = GdiHelpers.CreatePill(r.X, r.Y, done, r.Height)) g.FillPath(br, gp);
        }

        private void SetProgress(float value)
        {
            seekSlider.SetValue(value);
            if (mini <= 0f) return;
            RectangleF r = MiniProgressRect();
            r.Inflate(2f, 2f);
            headerPanel.Invalidate(Rectangle.Ceiling(r));
        }

        private float savedUiScale = 1f; // without the scaling of Windows

        private void LoadWindowPosition()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int x = wa.Right - (int)(W * GdiHelpers.SystemScale) - 20;
            int y = wa.Top + 18;
            try
            {
                if (File.Exists(settingsPath))
                {
                    string[] parts = File.ReadAllText(settingsPath).Trim().Split(',');
                    // Format: x,y[,autoplay,albumColors[,size,hotkey;hotkey;...]] (v1.3.0, v1.4.0)
                    if (parts.Length >= 7) autoMini = parts[6].Trim() != "0"; // v1.6.0
                    useSoloist = parts.Length >= 8 && parts[7].Trim() == "1"; // v1.7.0
                    lightMode = parts.Length >= 9 && parts[8].Trim() == "1"; // v1.7.0
                    playlistSort = ReadSort(parts, 9);
                    likedSort = ReadSort(parts, 10);
                    lyricsOn = parts.Length >= 12 && parts[11].Trim() == "1"; // v1.13.0
                    if (lyricsOn) lyricsRoomTime = 1f;
                    if (parts.Length >= 6)
                    {
                        int percent;
                        int.TryParse(parts[4], out percent);
                        if (percent >= 75 && percent <= 160) savedUiScale = percent / 100f;
                        string[] keys = parts[5].Split(';');
                        for (int i = 0; i < hotkeys.Length && i < keys.Length; i++) int.TryParse(keys[i], out hotkeys[i]);
                    }
                    if (parts.Length >= 4)
                    {
                        isAutoplay = parts[2].Trim() != "0";
                        dynamicAlbumTheme = parts[3].Trim() != "0";
                    }
                    if (parts.Length >= 2)
                    {
                        int sx, sy;
                        if (int.TryParse(parts[0], out sx) && int.TryParse(parts[1], out sy))
                        {
                            Rectangle test = new Rectangle(sx, sy, 80, 40);
                            bool onScreen = false;
                            foreach (Screen sc in Screen.AllScreens)
                            {
                                if (sc.WorkingArea.IntersectsWith(test)) { onScreen = true; break; }
                            }
                            if (onScreen) { x = sx; y = sy; }
                        }
                    }
                }
            }
            catch { }
            this.Location = new Point(x, y);
        }

        private static int ReadSort(string[] parts, int at) // v1.11.0
        {
            int sort;
            return parts.Length > at && int.TryParse(parts[at], out sort) && sort >= SortAsListed && sort <= SortArtist ? sort : SortAsListed;
        }

        private void SaveWindowPosition()
        {
            try
            {
                if (this.Visible && !resizing && !beingDragged && !lyricsMoving) SaveSettings();
            }
            catch { }
        }

        // While the window is dragged, only the final place is written to the file
        private bool beingDragged = false;

        private void SaveSettings()
        {
            try
            {
                string text = this.Left + "," + (this.Top + headerPanel.Top) + "," + (isAutoplay ? "1" : "0") + "," + (dynamicAlbumTheme ? "1" : "0")
                    + "," + (int)Math.Round(savedUiScale * 100) + "," + string.Join(";", Array.ConvertAll<int, string>(hotkeys, Convert.ToString))
                    + "," + (autoMini ? "1" : "0") + "," + (useSoloist ? "1" : "0") + "," + (lightMode ? "1" : "0")
                    + "," + playlistSort + "," + likedSort + "," + (lyricsOn ? "1" : "0");
                SaveSafely(settingsPath, delegate(string file) { File.WriteAllText(file, text); });
            }
            catch { }
        }

        private readonly SmoothCorners corners = new SmoothCorners();

        private void ApplyRoundedRegion()
        {
            Region oldRegion = this.Region;
            this.Region = corners.Inside(Rectangle.Round(ShapeRect()), 16f * GdiHelpers.UiScale);
            if (oldRegion != null) oldRegion.Dispose();
            DrawCorners();
        }

        private void DrawCorners()
        {
            if (!this.Visible || !this.IsHandleCreated) { corners.Hide(); return; }
            Color glow = Theme.Glow(currentAccent);
            int above, below;
            HeaderGlow(out above, out below);
            corners.Draw(this, Rectangle.Round(ShapeRect()), 16f * GdiHelpers.UiScale, delegate(int y)
            {
                float at = (y - headerPanel.Top) / (float)HeaderHeight;
                return at < 0f || at >= 1f ? borderOuter : GdiHelpers.Mix(borderOuter, glow, (above + (below - above) * at) / 255f);
            });
        }

        // Strength of the album color at the upper and lower end of the header
        private void HeaderGlow(out int above, out int below)
        {
            int strong = Theme.Light ? LightGlow : 46, weak = Theme.Light ? LightGlowEdge : 0;
            float turn = drawerUp ? drawerOpen : 0f;
            above = (int)(strong * (1f - turn));
            below = (int)(weak + (strong - weak) * turn);
        }
        private void OverlayForm_Paint(object sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF shape = ShapeRect();
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(shape.X + 0.5f, shape.Y + 0.5f, shape.Width - 1f, shape.Height - 1f), 16f * GdiHelpers.UiScale - 0.5f))
            using (Pen p = new Pen(borderOuter, 1f))
            {
                e.Graphics.DrawPath(p, path);
            }
        }

        private const int LightGlow = 150;
        private const int LightGlowEdge = 72; // where the header ends and the drawer begins

        private Rectangle DrawerGlowArea()
        {
            return !Theme.Light || drawerUp ? Rectangle.Empty : new Rectangle(0, 0, drawerPanel.Width, S(76));
        }

        private void BuildHeader()
        {
            headerPanel = new BufferedPanel();
            headerPanel.Location = new Point(0, 0);
            headerPanel.Size = new Size(W, H_COMPACT);
            headerPanel.BackColor = Color.Transparent;
            headerPanel.MouseDown += DragWindow_MouseDown;
            headerPanel.Paint += delegate(object s, PaintEventArgs e)
            {
                // Ambient glow from the current album's dominant color, strongest at the outer edge, away from the list.
                // On white it has to be much stronger to be seen, and runs on behind the tabs (see BuildDrawer).
                int above, below;
                HeaderGlow(out above, out below);
                using (LinearGradientBrush glow = new LinearGradientBrush(
                    new Point(0, 0),
                    new Point(0, HeaderHeight),
                    Color.FromArgb(above, Theme.Glow(currentAccent)),
                    Color.FromArgb(below, Theme.Glow(currentAccent))))
                {
                    glow.WrapMode = WrapMode.TileFlipXY; // the panel is higher than that while the lyrics open
                    e.Graphics.FillRectangle(glow, 0, 0, headerPanel.Width, headerPanel.Height);
                }
                if (fadeTimer.Enabled) DrawSongWave(e.Graphics);
                DrawBadge(e.Graphics);
                DrawLyrics(e.Graphics);
                if (mini > 0f) DrawMiniProgress(e.Graphics);
            };

            // Row 1: Anti-Aliased Rounded Album Art + Title/Artist + Action buttons
            picArt = new RoundedAlbumArt();
            picArt.Location = new Point(14, 13);
            picArt.Size = new Size(48, 48);
            picArt.Cursor = Cursors.SizeAll;
            picArt.MouseDown += DragWindow_MouseDown;

            lblTrack = new Label();
            lblTrack.Text = "Spotify Lite";
            lblTrack.UseMnemonic = false;
            lblTrack.ForeColor = textPrimary;
            lblTrack.BackColor = Color.Transparent;
            lblTrack.Font = fontTrack;
            lblTrack.Location = new Point(72, 14);
            lblTrack.Size = new Size(169, 22);
            lblTrack.AutoEllipsis = true;
            lblTrack.Cursor = Cursors.SizeAll;
            lblTrack.MouseDown += DragWindow_MouseDown;

            lblArtist = new Label();
            lblArtist.Text = Lang.T("Bereit • Klicke auf den Pfeil", "Ready • Click the arrow");
            lblArtist.UseMnemonic = false;
            lblArtist.ForeColor = textMuted;
            lblArtist.BackColor = Color.Transparent;
            lblArtist.Font = fontArtist;
            lblArtist.Location = new Point(72, 37);
            lblArtist.Size = new Size(169, 18);
            lblArtist.AutoEllipsis = true;
            lblArtist.Cursor = Cursors.SizeAll;
            lblArtist.MouseDown += DragWindow_MouseDown;

            btnLyrics = new ModernButton();
            btnLyrics.Glyph = "🎤";
            btnLyrics.AccessibleName = Lang.T("Songtext", "Lyrics");
            btnLyrics.Location = new Point(243, 16);
            btnLyrics.Size = new Size(26, 32);
            btnLyrics.CornerRadius = 9;
            btnLyrics.ForeNormal = textMuted;
            btnLyrics.ForeHover = textPrimary;
            btnLyrics.IsActive = lyricsOn;
            btnLyrics.Click += delegate { ToggleLyrics(); };
            tip.SetToolTip(btnLyrics, Lang.T("Songtext ein / aus (von lrclib.net)", "Lyrics on / off (from lrclib.net)"));

            btnLike = new ModernButton();
            btnLike.Glyph = "♡";
            btnLike.Location = new Point(270, 16);
            btnLike.Size = new Size(26, 32);
            btnLike.CornerRadius = 9;
            btnLike.ForeNormal = textMuted;
            btnLike.Click += delegate { SetLiked(currentTrackUri, lblTrack.Text, !currentLiked); };
            tip.SetToolTip(btnLike, Lang.T("Zu Lieblingssongs hinzufügen / entfernen", "Add to / remove from liked songs"));

            btnAdd = new ModernButton();
            btnAdd.Glyph = "+";
            btnAdd.Location = new Point(297, 16);
            btnAdd.Size = new Size(26, 32);
            btnAdd.CornerRadius = 9;
            btnAdd.ForeNormal = textMuted;
            btnAdd.ForeHover = textPrimary;
            btnAdd.Click += delegate
            {
                if (isExpanded && activeTab == "pick") ClosePlaylistPicker();
                else ShowPlaylistPicker(currentTrackUri, lblTrack.Text);
            };
            tip.SetToolTip(btnAdd, Lang.T("Diesen Song zu einer Playlist hinzufügen", "Add this song to a playlist"));

            btnQueue = new ModernButton();
            btnQueue.Glyph = "☰";
            btnQueue.Location = new Point(324, 16);
            btnQueue.Size = new Size(26, 32);
            btnQueue.CornerRadius = 9;
            btnQueue.ForeNormal = textMuted;
            btnQueue.ForeHover = textPrimary;
            btnQueue.Click += delegate { ToggleQueueView(); };
            tip.SetToolTip(btnQueue, Lang.T("Warteschlange: was als Nächstes läuft", "Queue: what plays next"));

            btnMenu = new ModernButton();
            btnMenu.Glyph = "⋯";
            btnMenu.Location = new Point(351, 16);
            btnMenu.Size = new Size(28, 32);
            btnMenu.CornerRadius = 9;
            btnMenu.ForeNormal = textMuted;
            btnMenu.ForeHover = textPrimary;
            // Pressing the button closes an open menu before the click arrives here: then it stays closed
            btnMenu.MouseDown += delegate { mainMenuWasOpen = mainMenu.Visible || (DateTime.UtcNow - mainMenuClosedUtc).TotalMilliseconds < 150; };
            btnMenu.Click += delegate
            {
                if (mainMenuWasOpen) mainMenu.Close();
                else mainMenu.Show(btnMenu, new Point(0, btnMenu.Height + 2));
                mainMenuWasOpen = false;
            };
            tip.SetToolTip(btnMenu, Lang.T("Einstellungen", "Settings"));

            btnExpand = new ModernButton();
            btnExpand.Glyph = "⌄";
            btnExpand.Location = new Point(383, 16);
            btnExpand.Size = new Size(30, 32);
            btnExpand.CornerRadius = 9;
            btnExpand.BaseBack = bgSurface;
            btnExpand.BorderNormal = Theme.BorderButton;
            btnExpand.ForeNormal = textPrimary;
            btnExpand.Click += delegate { ToggleDrawer(); };
            tip.SetToolTip(btnExpand, Lang.T("Playlists und Suche auf- oder zuklappen", "Show or hide playlists and search"));

            btnHide = new ModernButton();
            btnHide.Glyph = "✕";
            btnHide.Location = new Point(416, 16);
            btnHide.Size = new Size(28, 32);
            btnHide.CornerRadius = 9;
            btnHide.BaseBack = Color.Transparent;
            btnHide.HoverBack = Theme.CloseHover;
            btnHide.ForeNormal = textMuted;
            btnHide.ForeHover = Theme.CloseText;
            btnHide.Click += delegate { this.Hide(); };
            tip.SetToolTip(btnHide, Lang.T("Ausblenden (Symbol neben der Uhr zeigt es wieder)", "Hide (the icon next to the clock brings it back)"));

            // Row 2: Progress Bar (left) + Playback Controls + Volume (single balanced bar)
            lblTimeCur = new Label();
            lblTimeCur.Text = "0:00";
            lblTimeCur.ForeColor = textDim;
            lblTimeCur.BackColor = Color.Transparent;
            lblTimeCur.Font = fontTime;
            lblTimeCur.TextAlign = ContentAlignment.MiddleRight;
            lblTimeCur.Location = new Point(1, 69);
            lblTimeCur.Size = new Size(43, 14); // room for 1:02:03

            seekSlider = new ModernSlider();
            seekSlider.Location = new Point(44, 67);
            seekSlider.Size = new Size(104, 18);
            seekSlider.BarHeight = 4;
            seekSlider.ValueChangedByUser += delegate(object s, float v)
            {
                if (currentDurationMs > 0)
                {
                    int targetMs = (int)(currentDurationMs * v);
                    lblTimeCur.Text = FormatMs(targetMs);
                }
            };
            seekSlider.ValueCommittedByUser += delegate(object s, float v)
            {
                if (currentDurationMs > 0)
                {
                    int targetMs = (int)(currentDurationMs * v);
                    lblTimeCur.Text = FormatMs(targetMs);
                    lastProgressMs = targetMs;
                    lastProgressUtc = DateTime.UtcNow;
                    SeekToAsync(targetMs);
                    ScheduleAppRepeat();
                    FollowLyrics();
                }
            };

            lblTimeDur = new Label();
            lblTimeDur.Text = "0:00";
            lblTimeDur.ForeColor = textDim;
            lblTimeDur.BackColor = Color.Transparent;
            lblTimeDur.Font = fontTime;
            lblTimeDur.TextAlign = ContentAlignment.MiddleLeft;
            lblTimeDur.Location = new Point(149, 69);
            lblTimeDur.Size = new Size(43, 14);

            btnShuffle = new ModernButton();
            btnShuffle.Glyph = "🔀";
            btnShuffle.Location = new Point(192, 61);
            btnShuffle.Size = new Size(26, 28);
            btnShuffle.CornerRadius = 8;
            btnShuffle.ForeNormal = textMuted;
            btnShuffle.ForeHover = textPrimary;
            btnShuffle.Click += delegate { ToggleShuffleAsync(); };
            tip.SetToolTip(btnShuffle, Lang.T("Zufällige Reihenfolge", "Shuffle"));

            btnPrev = new ModernButton();
            btnPrev.Glyph = "⏮";
            btnPrev.Location = new Point(220, 61);
            btnPrev.Size = new Size(28, 28);
            btnPrev.CornerRadius = 8;
            btnPrev.Click += delegate { ApiControlAsync("POST", "https://api.spotify.com/v1/me/player/previous", VK_MEDIA_PREV_TRACK); };
            tip.SetToolTip(btnPrev, Lang.T("Vorheriger Song", "Previous song"));

            btnPlay = new ModernButton();
            btnPlay.Glyph = "▶";
            btnPlay.IsCircle = true;
            btnPlay.IsPrimary = true;
            btnPlay.Location = new Point(251, 58);
            btnPlay.Size = new Size(34, 34);
            btnPlay.Click += delegate { TogglePlay(); };
            tip.SetToolTip(btnPlay, "Play / Pause");

            btnNext = new ModernButton();
            btnNext.Glyph = "⏭";
            btnNext.Location = new Point(288, 61);
            btnNext.Size = new Size(28, 28);
            btnNext.CornerRadius = 8;
            btnNext.Click += delegate { ApiControlAsync("POST", "https://api.spotify.com/v1/me/player/next", VK_MEDIA_NEXT_TRACK); };
            tip.SetToolTip(btnNext, Lang.T("Nächster Song", "Next song"));

            btnRepeat = new ModernButton();
            btnRepeat.Glyph = "🔁";
            btnRepeat.Location = new Point(318, 61);
            btnRepeat.Size = new Size(26, 28);
            btnRepeat.CornerRadius = 8;
            btnRepeat.ForeNormal = textMuted;
            btnRepeat.ForeHover = textPrimary;
            btnRepeat.Click += delegate { ToggleRepeat(); };
            btnRepeat.MouseDoubleClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ToggleRepeat(); }; // Windows reports the second quick click only here
            btnRepeat.MouseUp += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Right) ToggleRepeatAll(); };
            tip.SetToolTip(btnRepeat, Lang.T("Song einmal wiederholen\nDoppelklick: immer wieder, bis du ausschaltest oder überspringst\nRechtsklick: ganze Playlist oder Album", "Repeat the song once\nDouble click: again and again, until you switch it off or skip\nRight click: whole playlist or album"));

            btnMute = new ModernButton();
            btnMute.Glyph = "🔊";
            btnMute.Location = new Point(350, 62);
            btnMute.Size = new Size(24, 26);
            btnMute.CornerRadius = 7;
            btnMute.ForeNormal = textMuted;
            btnMute.ForeHover = textPrimary;
            btnMute.Click += delegate { ToggleMute(); };
            tip.SetToolTip(btnMute, Lang.T("Ton aus / an", "Mute / unmute"));

            volSlider = new ModernSlider();
            volSlider.Location = new Point(374, 62);
            volSlider.Size = new Size(72, 28); // higher than it looks: easier to catch
            volSlider.BarHeight = 5;
            volSlider.AlwaysShowThumb = true;
            volSlider.ShownChanged += delegate { btnMute.SetWave((volSlider.Shown - 0.35f) / 0.2f); };
            volSlider.SetValue(0.8f);
            volSlider.ValueChangedByUser += delegate(object s, float v) { SetVolumeByUser(v); };
            volSlider.ValueCommittedByUser += delegate(object s, float v)
            {
                if (v > 0.01f)
                {
                    EnsureConnectVolumeAudibleAsync();
                }
            };
            tip.SetToolTip(volSlider, Lang.T("Lautstärke (nur Spotify)", "Volume (Spotify only)"));

            headerPanel.Controls.Add(picArt);
            headerPanel.Controls.Add(lblTrack);
            headerPanel.Controls.Add(lblArtist);
            headerPanel.Controls.Add(btnLyrics);
            headerPanel.Controls.Add(btnLike);
            headerPanel.Controls.Add(btnAdd);
            headerPanel.Controls.Add(btnQueue);
            headerPanel.Controls.Add(btnMenu);
            headerPanel.Controls.Add(btnRepeat);
            headerPanel.Controls.Add(btnExpand);
            headerPanel.Controls.Add(btnHide);
            headerPanel.Controls.Add(lblTimeCur);
            headerPanel.Controls.Add(seekSlider);
            headerPanel.Controls.Add(lblTimeDur);
            headerPanel.Controls.Add(btnShuffle);
            headerPanel.Controls.Add(btnPrev);
            headerPanel.Controls.Add(btnPlay);
            headerPanel.Controls.Add(btnNext);
            headerPanel.Controls.Add(btnMute);
            headerPanel.Controls.Add(volSlider);

            this.Controls.Add(headerPanel);
        }

        private void BuildDrawer()
        {
            drawerPanel = new BufferedPanel();
            drawerPanel.Location = new Point(0, H_COMPACT);
            drawerPanel.Size = new Size(W, H_EXPANDED - H_COMPACT);
            drawerPanel.BackColor = Color.Transparent;
            drawerPanel.Visible = false;
            drawerPanel.Paint += delegate(object s, PaintEventArgs e)
            {
                Rectangle area = DrawerGlowArea();
                if (area.Height > 0)
                {
                    using (LinearGradientBrush glow = new LinearGradientBrush(new Rectangle(0, -1, 1, area.Height + 1), Color.FromArgb(LightGlowEdge, Theme.Glow(currentAccent)), Color.FromArgb(0, Theme.Glow(currentAccent)), LinearGradientMode.Vertical))
                    {
                        e.Graphics.FillRectangle(glow, area);
                    }
                }

                using (Pen p = new Pen(borderInner, 1f))
                {
                    int y = drawerUp ? drawerPanel.Height - 1 : 0;
                    e.Graphics.DrawLine(p, S(14), y, S(W - 14), y);
                }
            };

            // Anti-aliased rounded search pill container
            searchWrap = new RoundedSearchBox();
            searchWrap.Location = new Point(14, 50);
            searchWrap.Visible = false; // shown on the search tab only, see LayoutDrawer
            searchWrap.Size = new Size(W - 28, 36);

            txtSearch = new TextBox();
            txtSearch.BorderStyle = BorderStyle.None;
            txtSearch.BackColor = bgInput;
            txtSearch.ForeColor = textPrimary;
            txtSearch.Font = fontSearch;
            txtSearch.Location = new Point(32, 9);
            txtSearch.Size = new Size(W - 172, 20);
            txtSearch.TextChanged += delegate
            {
                bool empty = string.IsNullOrEmpty(txtSearch.Text);
                lblSearchPlaceholder.Visible = empty && !txtSearch.Focused;
                btnClearSearch.Visible = !empty;
                if (activeTab == "search") SearchTextChanged();
            };
            txtSearch.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && !showingRecentSearches && recentSearches.Count > 0 && txtSearch.Text.Trim() == "") OpenSearchHistory();
            };
            txtSearch.GotFocus += delegate
            {
                lblSearchPlaceholder.Visible = false;
                searchWrap.IsFocused = true;
                searchWrap.Invalidate();
            };
            txtSearch.LostFocus += delegate
            {
                lblSearchPlaceholder.Visible = string.IsNullOrEmpty(txtSearch.Text);
                searchWrap.IsFocused = false;
                searchWrap.Invalidate();
            };
            txtSearch.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    RunSearchAsync(txtSearch.Text.Trim());
                }
            };

            lblSearchPlaceholder = new Label();
            lblSearchPlaceholder.Text = Lang.T("Song oder Künstler suchen...", "Search songs or artists...");
            lblSearchPlaceholder.ForeColor = textDim;
            lblSearchPlaceholder.BackColor = bgInput;
            lblSearchPlaceholder.Font = fontPlaceholder;
            lblSearchPlaceholder.Location = new Point(32, 9);
            lblSearchPlaceholder.Size = new Size(220, 18);
            lblSearchPlaceholder.Cursor = Cursors.IBeam;
            lblSearchPlaceholder.Click += delegate
            {
                txtSearch.Focus();
                if (!showingRecentSearches && recentSearches.Count > 0) OpenSearchHistory();
            };

            btnClearSearch = new ModernButton();
            btnClearSearch.Glyph = "×";
            btnClearSearch.Location = new Point(searchWrap.Width - 102, 6);
            btnClearSearch.Size = new Size(24, 24);
            btnClearSearch.CornerRadius = 12;
            btnClearSearch.IsCircle = true;
            btnClearSearch.ForeNormal = textMuted;
            btnClearSearch.ForeHover = textPrimary;
            btnClearSearch.Visible = false;
            btnClearSearch.Click += delegate
            {
                txtSearch.Text = ""; // shows the recent searches
                txtSearch.Focus();
            };

            btnSearchGo = new ModernButton();
            btnSearchGo.Glyph = Lang.T("Suchen", "Search");
            btnSearchGo.IsPrimary = true;
            btnSearchGo.CornerRadius = 8;
            btnSearchGo.Location = new Point(searchWrap.Width - 73, 5);
            btnSearchGo.Size = new Size(68, 26);
            btnSearchGo.GlyphFont = fontBtnBold;
            btnSearchGo.Click += delegate { RunSearchAsync(txtSearch.Text.Trim()); };

            searchWrap.Controls.Add(txtSearch);
            searchWrap.Controls.Add(lblSearchPlaceholder);
            searchWrap.Controls.Add(btnClearSearch);
            searchWrap.Controls.Add(btnSearchGo);
            lblSearchPlaceholder.BringToFront();

            // What to search for, in the row below the field
            btnFindSongs = MakeTab("Songs", 14, 94, 58, true);
            btnFindSongs.Click += delegate { SetSearchKind(false); };
            btnFindPlaylists = MakeTab("Playlists", 76, 94, 72, false);
            btnFindPlaylists.Click += delegate { SetSearchKind(true); };
            foreach (ModernButton b in new ModernButton[] { btnFindSongs, btnFindPlaylists })
            {
                b.Height = 24;
                b.CornerRadius = 12;
                b.GlyphFont = fontBtnSmall;
                b.Visible = false;
            }

            // Balanced Pill Tabs (14 .. 444 aligned with searchWrap & trackList)
            tabPlaylists = MakeTab("Playlists", 14, 12, 108, true);
            tabPlaylists.Click += delegate { SwitchTab("playlists"); };

            tabLiked = MakeTab(Lang.T("Lieblingssongs", "Liked songs"), 130, 12, 146, false);
            tabLiked.Click += delegate { SwitchTab("liked"); };

            tabRecent = MakeTab(Lang.T("Zuletzt", "Recent"), 284, 12, 112, false);
            tabRecent.Click += delegate { SwitchTab("recent"); };

            tabSearch = MakeTab("🔍", 404, 12, 40, false);
            tabSearch.AccessibleName = Lang.T("Suche", "Search");
            tabSearch.Click += delegate { SwitchTab("search"); };
            tip.SetToolTip(tabSearch, Lang.T("Songs und Playlists suchen", "Search songs and playlists"));

            // Back button + sub-header
            btnBackPlaylists = new ModernButton();
            btnBackPlaylists.Glyph = Lang.T("← Zurück", "← Back");
            btnBackPlaylists.Location = new Point(14, 94);
            btnBackPlaylists.Size = new Size(78, 24);
            btnBackPlaylists.CornerRadius = 7;
            btnBackPlaylists.BaseBack = bgSurface;
            btnBackPlaylists.BorderNormal = Theme.BorderButton;
            btnBackPlaylists.ForeNormal = accentGreen;
            btnBackPlaylists.GlyphFont = fontBtnSmall;
            btnBackPlaylists.Visible = false;
            btnBackPlaylists.Click += delegate
            {
                if (activeTab == "pick") ClosePlaylistPicker();
                else if (playlistFromSearch)
                {
                    SwitchTab("search");
                    trackList.ScrollTo(searchScroll);
                }
                else SwitchTab("playlists");
            };

            btnClearHistory = new ModernButton();
            btnClearHistory.Glyph = Lang.T("Leeren", "Clear");
            btnClearHistory.Location = new Point(W - 76, 94);
            btnClearHistory.Size = new Size(62, 24);
            btnClearHistory.CornerRadius = 7;
            btnClearHistory.BaseBack = bgSurface;
            btnClearHistory.BorderNormal = Theme.BorderButton;
            btnClearHistory.ForeNormal = textMuted;
            btnClearHistory.ForeHover = textPrimary;
            btnClearHistory.GlyphFont = fontBtnSmall;
            btnClearHistory.Visible = false;
            btnClearHistory.Click += delegate { ClearRecentSearches(); ShowRecentSearches(); };
            tip.SetToolTip(btnClearHistory, Lang.T("Alle letzten Suchanfragen löschen", "Clear all recent searches"));

            // Search inside the open playlist: the button is in the row above the list, the field opens below it
            btnFilter = new ModernButton();
            btnFilter.Glyph = "🔍";
            btnFilter.Location = new Point(W - 44, 94);
            btnFilter.Size = new Size(30, 24);
            btnFilter.CornerRadius = 7;
            btnFilter.ForeNormal = textMuted;
            btnFilter.ForeHover = textPrimary;
            btnFilter.ActiveBack = accentGreen;
            btnFilter.Visible = false;
            btnFilter.Click += delegate { if (filterOpen) CloseFilter(); else OpenFilter(""); };
            tip.SetToolTip(btnFilter, Lang.T("In dieser Liste suchen", "Search in this list"));

            btnSort = new ModernButton();
            btnSort.Glyph = "⇅";
            btnSort.AccessibleName = Lang.T("Sortieren", "Sort");
            btnSort.Location = new Point(W - 78, 94);
            btnSort.Size = new Size(30, 24);
            btnSort.CornerRadius = 7;
            btnSort.ForeNormal = textMuted;
            btnSort.ForeHover = textPrimary;
            btnSort.ActiveBack = accentGreen;
            btnSort.Visible = false;
            btnSort.MouseDown += delegate { sortMenuWasOpen = (DateTime.UtcNow - sortMenuClosedUtc).TotalMilliseconds < 150; };
            btnSort.Click += delegate { if (!sortMenuWasOpen) ShowSortMenu(); sortMenuWasOpen = false; };
            tip.SetToolTip(btnSort, Lang.T("Songs sortieren", "Sort the songs"));

            filterWrap = new RoundedSearchBox();
            filterWrap.Location = new Point(14, 124);
            filterWrap.Size = new Size(W - 28, 36);
            filterWrap.Visible = false;

            txtFilter = new TextBox();
            txtFilter.BorderStyle = BorderStyle.None;
            txtFilter.BackColor = bgInput;
            txtFilter.ForeColor = textPrimary;
            txtFilter.Font = fontSearch;
            txtFilter.Location = new Point(32, 9);
            txtFilter.Size = new Size(W - 100, 20);
            txtFilter.TextChanged += delegate
            {
                lblFilterPlaceholder.Visible = txtFilter.Text == "";
                ApplyFilter();
            };
            txtFilter.GotFocus += delegate { filterWrap.IsFocused = true; filterWrap.Invalidate(); };
            txtFilter.LostFocus += delegate { filterWrap.IsFocused = false; filterWrap.Invalidate(); };
            txtFilter.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) e.SuppressKeyPress = true; // filtered already, no beep
            };

            lblFilterPlaceholder = new Label();
            lblFilterPlaceholder.Text = Lang.T("Titel oder Künstler in dieser Liste...", "Song or artist in this list...");
            lblFilterPlaceholder.ForeColor = textDim;
            lblFilterPlaceholder.BackColor = bgInput;
            lblFilterPlaceholder.Font = fontPlaceholder;
            lblFilterPlaceholder.Location = new Point(34, 9);
            lblFilterPlaceholder.Size = new Size(280, 18);
            lblFilterPlaceholder.Cursor = Cursors.IBeam;
            lblFilterPlaceholder.Click += delegate { txtFilter.Focus(); };

            btnCloseFilter = new ModernButton();
            btnCloseFilter.Glyph = "×";
            btnCloseFilter.Location = new Point(filterWrap.Width - 32, 6);
            btnCloseFilter.Size = new Size(24, 24);
            btnCloseFilter.CornerRadius = 12;
            btnCloseFilter.IsCircle = true;
            btnCloseFilter.ForeNormal = textMuted;
            btnCloseFilter.ForeHover = textPrimary;
            btnCloseFilter.Click += delegate { CloseFilter(); };

            filterWrap.Controls.Add(txtFilter);
            filterWrap.Controls.Add(lblFilterPlaceholder);
            filterWrap.Controls.Add(btnCloseFilter);
            lblFilterPlaceholder.BringToFront();

            lblDrawerInfo = new Label();
            lblDrawerInfo.Text = Lang.T("Deine Playlists", "Your playlists");
            lblDrawerInfo.UseMnemonic = false;
            lblDrawerInfo.ForeColor = textMuted;
            lblDrawerInfo.BackColor = Color.Transparent;
            lblDrawerInfo.Font = fontDrawerInfo;
            lblDrawerInfo.TextAlign = ContentAlignment.MiddleLeft;
            lblDrawerInfo.Location = new Point(16, 97);
            lblDrawerInfo.Size = new Size(W - 32, 18);
            lblDrawerInfo.AutoEllipsis = true;

            // Custom 100% Double-Buffered Track List (zero flicker, custom dark thin scrollbar)
            trackList = new ModernTrackList();
            trackList.Location = new Point(12, 122);
            trackList.Size = new Size(W - 24, 284);

            trackList.ItemActivated += TrackList_ItemActivated;
            trackList.ContextRequested += TrackList_ContextRequested;
            trackList.OrderChanged += delegate { ApplyQueueOrder(new List<MediaItem>(trackList.Items)); };

            // Clean Footer
            footerPanel = new BufferedPanel();
            footerPanel.Location = new Point(0, drawerPanel.Height - 38);
            footerPanel.Size = new Size(W, 38);
            footerPanel.BackColor = Color.Transparent;
            footerPanel.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(borderInner, 1f))
                {
                    e.Graphics.DrawLine(p, S(14), 0, S(W - 14), 0);
                }
            };

            statusDot = new BufferedPanel();
            statusDot.Location = new Point(16, 15);
            statusDot.Size = new Size(8, 8);
            statusDot.BackColor = Color.Transparent;
            statusDot.Paint += delegate(object s, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush b = new SolidBrush(backendOnline ? currentAccent : textDim))
                {
                    e.Graphics.FillEllipse(b, 0, 0, statusDot.Width - 1, statusDot.Height - 1);
                }
            };

            lblFooterStatus = new Label();
            lblFooterStatus.Text = Lang.T("Verbinde...", "Connecting...");
            lblFooterStatus.UseMnemonic = false;
            lblFooterStatus.ForeColor = textDim;
            lblFooterStatus.BackColor = Color.Transparent;
            lblFooterStatus.Font = fontFooter;
            lblFooterStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblFooterStatus.Location = new Point(29, 10);
            lblFooterStatus.Size = new Size(W - 202, 18);
            lblFooterStatus.AutoEllipsis = true;

            btnDevice = new ModernButton();
            btnDevice.Glyph = "📱";
            btnDevice.Location = new Point(W - 168, 7);
            btnDevice.Size = new Size(28, 24);
            btnDevice.CornerRadius = 8;
            btnDevice.ForeNormal = textMuted;
            btnDevice.ForeHover = textPrimary;
            btnDevice.MouseDown += delegate { deviceMenuWasOpen = (DateTime.UtcNow - deviceMenuClosedUtc).TotalMilliseconds < 150; };
            btnDevice.Click += delegate { if (!deviceMenuWasOpen) ShowDeviceMenu(); deviceMenuWasOpen = false; };
            tip.SetToolTip(btnDevice, Lang.T("Auf welchem Gerät die Musik spielt", "Choose where the music plays"));

            btnAutoplay = new ModernButton();
            btnAutoplay.Glyph = Lang.T("∞ Ähnliche Songs", "∞ Similar songs");
            btnAutoplay.Location = new Point(W - 134, 7);
            btnAutoplay.Size = new Size(120, 24);
            btnAutoplay.CornerRadius = 12;
            btnAutoplay.BaseBack = bgSurface;
            btnAutoplay.BorderNormal = Theme.BorderButton;
            btnAutoplay.ActiveBack = accentGreen;
            btnAutoplay.IsActive = isAutoplay;
            btnAutoplay.GlyphFont = fontBtnSmall;
            btnAutoplay.Click += delegate
            {
                isAutoplay = !isAutoplay;
                btnAutoplay.IsActive = isAutoplay;
                btnAutoplay.Invalidate();
                SaveSettings();
                ShowStatus(isAutoplay ? Lang.T("Danach folgen ähnliche Songs", "Similar songs will follow") : Lang.T("Danach folgt nichts von selbst", "Nothing follows by itself"));
            };
            tip.SetToolTip(btnAutoplay, Lang.T("Nach einem Song aus der Suche spielen automatisch ähnliche Songs weiter", "After a song from the search, similar songs keep playing"));

            // Only there while it is needed, see SetPlayerButton
            btnTerminal = new ModernButton();
            btnTerminal.Visible = false;
            btnTerminal.Location = new Point(W - 134, 7);
            btnTerminal.Size = new Size(120, 24);
            btnTerminal.CornerRadius = 12;
            btnTerminal.BaseBack = bgSurface;
            btnTerminal.BorderNormal = Theme.BorderButton;
            btnTerminal.ForeNormal = accentGreen;
            btnTerminal.GlyphFont = fontBtnSmall;
            btnTerminal.Click += delegate
            {
                if (!HasCompleteLogin())
                {
                    // After an expired login the browser may be signed in with another account: start clean
                    if (loginExpired && !loginInProgress) SwitchAccountAndLogin();
                    else StartInteractiveLogin();
                }
                else RestartByUser();
            };


            footerPanel.Controls.Add(statusDot);
            footerPanel.Controls.Add(lblFooterStatus);
            footerPanel.Controls.Add(btnDevice);
            footerPanel.Controls.Add(btnAutoplay);
            footerPanel.Controls.Add(btnTerminal);

            drawerPanel.Controls.Add(searchWrap);
            drawerPanel.Controls.Add(tabPlaylists);
            drawerPanel.Controls.Add(tabLiked);
            drawerPanel.Controls.Add(tabRecent);
            drawerPanel.Controls.Add(tabSearch);
            drawerPanel.Controls.Add(btnBackPlaylists);
            drawerPanel.Controls.Add(btnClearHistory);
            drawerPanel.Controls.Add(btnFindSongs);
            drawerPanel.Controls.Add(btnFindPlaylists);
            drawerPanel.Controls.Add(btnFilter);
            drawerPanel.Controls.Add(btnSort);
            drawerPanel.Controls.Add(filterWrap);
            drawerPanel.Controls.Add(lblDrawerInfo);
            drawerPanel.Controls.Add(trackList);
            drawerPanel.Controls.Add(footerPanel);

            this.Controls.Add(drawerPanel);
        }

        // Signing in or starting the stopped player: takes the place of the two other buttons, "" gives it back
        private bool playerButtonShown = false;

        private void SetPlayerButton(string text)
        {
            if (btnTerminal.Glyph == text) return;
            btnTerminal.Glyph = text;
            btnTerminal.AccessibleName = text;
            playerButtonShown = text != "";
            btnTerminal.Visible = playerButtonShown;
            btnAutoplay.Visible = btnDevice.Visible = !playerButtonShown;
            btnTerminal.Invalidate();
        }

        private static string SignInText { get { return Lang.T("Anmelden", "Sign in"); } }
        private static string StartPlayerText { get { return Lang.T("↻ Neu starten", "↻ Restart"); } }

        private ModernButton MakeTab(string text, int x, int y, int width, bool active)
        {
            ModernButton b = new ModernButton();
            b.Glyph = text;
            b.Location = new Point(x, y);
            b.Size = new Size(width, 28);
            b.CornerRadius = 14;
            b.BaseBack = bgSurface;
            b.BorderNormal = Theme.BorderTab;
            b.ActiveBack = accentGreen;
            b.HoverBack = bgCardHover;
            b.ForeNormal = Theme.TabText;
            b.ForeHover = textPrimary;
            b.IsActive = active;
            b.GlyphFont = fontTab;
            return b;
        }

        private void UpdateTabStyles()
        {
            tabPlaylists.IsActive = (activeTab == "playlists"); tabPlaylists.Invalidate();
            tabLiked.IsActive = (activeTab == "liked"); tabLiked.Invalidate();
            tabRecent.IsActive = (activeTab == "recent"); tabRecent.Invalidate();
            tabSearch.IsActive = (activeTab == "search"); tabSearch.Invalidate();
            btnQueue.IsActive = (isExpanded && activeTab == "queue"); btnQueue.Invalidate();
            btnAdd.IsActive = (isExpanded && activeTab == "pick"); btnAdd.Invalidate();
            trackList.PickMode = activeTab == "pick";
            trackList.CanReorder = activeTab == "queue";
            lblDrawerInfo.ForeColor = activeTab == "pick" ? textPrimary : textMuted;
            LayoutDrawer();
        }

        // Without the search field everything below the tabs moves up and the list gets the space.
        // The field for searching in a playlist takes its space from the list.
        private void LayoutDrawer()
        {
            bool search = activeTab == "search";
            if (searchWrap.Visible != search) searchWrap.Visible = search;
            int up = search ? 0 : S(SEARCH_ROW);
            int down = filterOpen ? S(FILTER_ROW) : 0;
            foreach (Control c in new Control[] { btnBackPlaylists, btnClearHistory, btnFilter, btnSort, filterWrap, trackList })
            {
                int top = S(baseBounds[c].Y) - up + (c == trackList ? down : 0);
                if (c.Top != top) c.Top = top;
            }
            int lyrics = LyricsHeight;
            drawerPanel.Height = S(baseBounds[drawerPanel].Height) - lyrics;
            footerPanel.Top = S(baseBounds[footerPanel].Y) - lyrics;
            int height = S(baseBounds[trackList].Height) + up - down - lyrics;
            if (trackList.Height != height) trackList.Height = height;
            if (filterWrap.Visible != filterOpen) filterWrap.Visible = filterOpen;
            LayoutDrawerHeader();
        }

        // Everything on screen from one mode to the other
        private void ApplyLightMode()
        {
            if (lightMode == Theme.Light) return;
            Point place = equalizerDialog != null ? equalizerDialog.Location : Point.Empty;
            bool reopen = equalizerDialog != null;
            if (reopen) equalizerDialog.Close(); // built in the old colors
            fadeTimer.Stop();
            picArt.SetFade(1f);
            Theme.Light = lightMode;
            Theme.Recolor(this);
            this.Opacity = NormalOpacity;
            trackList.ApplyTheme();
            currentAccent = Color.Empty; // apply it in any case
            ApplyAccentColor(dynamicAlbumTheme ? lastExtractedAccent : accentGreen);
            SetMini(mini); // its text colors depend on the background
            this.Invalidate(true);
            if (reopen) ShowEqualizerDialog(place);
        }

        private void ApplyAccentColor(Color accent)
        {
            accent = Theme.Accent(accent);
            if (accent.ToArgb() == currentAccent.ToArgb()) return;

            currentAccent = accent;
            currentAccentFg = GdiHelpers.ContrastingForeground(accent);
            borderOuter = GdiHelpers.Mix(bgMain, accent, 0.24f);
            UpdateLyricsColor();

            Color hoverCol = GdiHelpers.ShiftLightness(accent, Theme.Light ? -0.05f : 0.06f);
            Color pressCol = GdiHelpers.ShiftLightness(accent, Theme.Light ? -0.09f : -0.07f);

            picArt.AccentColor = accent;
            picArt.Invalidate();

            ModernButton[] primaryButtons = new ModernButton[] { btnPlay, btnSearchGo };
            for (int i = 0; i < primaryButtons.Length; i++)
            {
                primaryButtons[i].PrimaryBack = accent;
                primaryButtons[i].PrimaryHoverBack = hoverCol;
                primaryButtons[i].PrimaryPressBack = pressCol;
                primaryButtons[i].ForeActive = currentAccentFg;
                primaryButtons[i].Invalidate();
            }

            ModernButton[] activeButtons = new ModernButton[] {
                btnExpand, btnShuffle, btnRepeat, btnLyrics, btnAdd, btnQueue, btnAutoplay, tabPlaylists, tabLiked, tabRecent, tabSearch,
                btnFindSongs, btnFindPlaylists, btnFilter, btnSort
            };
            for (int i = 0; i < activeButtons.Length; i++)
            {
                activeButtons[i].ActiveBack = accent;
                activeButtons[i].ActiveHoverBack = hoverCol;
                activeButtons[i].ActivePressBack = pressCol;
                activeButtons[i].ForeActive = currentAccentFg;
                activeButtons[i].Invalidate();
            }

            SetHeart(currentLiked);
            btnBackPlaylists.ForeNormal = accent;
            btnBackPlaylists.Invalidate();
            btnTerminal.ForeNormal = accent;
            btnTerminal.Invalidate();

            searchWrap.BorderFocus = accent;
            searchWrap.Invalidate();
            filterWrap.BorderFocus = accent;
            filterWrap.Invalidate();

            seekSlider.FillColor = accent;
            seekSlider.FillHoverColor = hoverCol;
            seekSlider.Invalidate();

            volSlider.FillColor = accent;
            volSlider.FillHoverColor = hoverCol;
            volSlider.Invalidate();

            trackList.SetAccentColor(accent, currentAccentFg);
            statusDot.Invalidate();
            headerPanel.Invalidate();
            if (equalizerAccent != null) equalizerAccent();
            if (Theme.Light && isExpanded) drawerPanel.Invalidate(DrawerGlowArea(), true);
            this.Invalidate();
            DrawCorners();
        }

        // --- Lyrics ---
        // Previous, current and next line below the buttons, in the small view too. The texts with their times come
        // from lrclib.net, a free service without an account. It is asked only while the lyrics are switched on.
        private const string LyricsUrl = "https://lrclib.net/api/";
        private const int LYRICS_H = 90;      // room in the full view; the open drawer gives it up, so the window stays as high
        private const int LYRICS_MINI_H = 76; // room in the small view
        private const int LyricsLeadMs = 200; // the line starts to move a little early, so it is there in time
        private bool lyricsOn = false;        // saved setting
        private ModernButton btnLyrics;
        private Font fontLyric;
        private Font fontLyricSmall;
        private float lyricsRoomTime = 0f;    // 0..1: the room in the full view is opening
        private float lyricsFillTime = 0f;    // 0..1: the room in the small view, only for songs with lyrics
        private bool lyricsFill = false;
        private bool lyricsMoving = false;    // the room in the full view is changing
        private bool? lyricsUp = null;        // without room below, the closed overlay grows upwards
        private Color lyricsColor = Color.FromArgb(29, 185, 84);
        private string lyricsUri = "";        // song that lyricsShown or the search belongs to
        private LyricSet lyricsShown = null;  // null: not known yet
        private bool lyricsLoading = false;
        private DateTime lyricsRetryUtc = DateTime.MinValue;
        private float lyricsAlpha = 1f;       // a new text fades in
        private int lyricsLine = 0;
        private float lyricsAt = 0f;          // line in the middle, with fractions while it moves
        private float lyricsAtFrom = 0f;
        private float lyricsAtTime = 1f;
        private Timer lyricsTimer;            // moves things, runs only meanwhile
        private Timer lyricsNextTimer;        // waits for the next line
        private long lyricsLastTick = 0;
        private readonly Dictionary<string, LyricSet> lyricsKnown = new Dictionary<string, LyricSet>();
        private readonly Queue<string> lyricsOrder = new Queue<string>();

        internal sealed class LyricSet
        {
            public readonly List<int> Times = new List<int>();
            public readonly List<string> Lines = new List<string>();
            public string Note = ""; // shown instead of the lines
        }

        private static float Smooth(float t) { return t * t * (3f - 2f * t); }
        private int LyricsHeight { get { return (int)Math.Round(S(LYRICS_H) * Smooth(lyricsRoomTime)); } }
        private int HeaderHeight { get { return S(H_COMPACT) + LyricsHeight; } }
        private int MiniHeight { get { return S(MINI_H) + (int)Math.Round(S(LYRICS_MINI_H) * Smooth(lyricsFillTime)); } }

        private void ToggleLyrics()
        {
            ShowFullView();
            if (drawerMoving) { drawerOpen = isExpanded ? 1f : 0f; EndDrawerMove(); }
            if (ghostTimer != null && ghostTimer.Enabled) HideGhost();
            lyricsOn = !lyricsOn;
            btnLyrics.IsActive = lyricsOn;
            btnLyrics.Invalidate();
            if (lyricsOn)
            {
                lyricsUri = "";
                lyricsShown = null;
                PollNowPlayingAsync();
            }
            else lyricsFill = false;
            if (!lyricsMoving)
            {
                if (!isExpanded)
                {
                    // Off again: back to where it came from
                    if (lyricsOn || lyricsUp == null) lyricsUp = Screen.FromControl(this).WorkingArea.Bottom - this.Bottom < S(LYRICS_H);
                    // Room for the final size at once. The shape of the window hides it until it is needed.
                    lyricsMoving = true;
                    this.Height = S(H_COMPACT) + S(LYRICS_H);
                    headerPanel.Height = this.Height;
                }
            }
            lyricsMoving = true;
            FollowLyrics();
            MoveLyrics();
        }

        private void MoveLyrics()
        {
            if (lyricsTimer == null)
            {
                lyricsTimer = new Timer();
                lyricsTimer.Interval = 10;
                lyricsTimer.Tick += delegate
                {
                    long now = Stopwatch.GetTimestamp();
                    float dt = this.Visible ? Math.Min(34f, (now - lyricsLastTick) * 1000f / Stopwatch.Frequency) : 5000f;
                    lyricsLastTick = now;
                    StepLyrics(dt);
                };
            }
            if (lyricsTimer.Enabled) return;
            lyricsLastTick = Stopwatch.GetTimestamp();
            lyricsTimer.Start();
        }

        private static bool Approach(ref float value, bool up, float step)
        {
            float to = up ? 1f : 0f;
            if (value == to) return false;
            value = up ? Math.Min(1f, value + step) : Math.Max(0f, value - step);
            return true;
        }

        private void StepLyrics(float dt)
        {
            if (lyricsMoving)
            {
                int before = LyricsHeight;
                Approach(ref lyricsRoomTime, lyricsOn, dt / 340f);
                bool done = lyricsRoomTime == (lyricsOn ? 1f : 0f);
                if (isExpanded)
                {
                    headerPanel.SetBounds(0, drawerUp ? S(H_EXPANDED) - HeaderHeight : 0, S(W), HeaderHeight);
                    if (!drawerUp) drawerPanel.Top = HeaderHeight;
                    LayoutDrawer();
                }
                else if (lyricsUp == true) this.Top -= LyricsHeight - before;
                if (done)
                {
                    lyricsMoving = false;
                    SetDrawerRoom(isExpanded);
                    SaveSettings();
                }
                ApplyRoundedRegion();
                headerPanel.Invalidate(true);
                if (isExpanded) drawerPanel.Invalidate(true);
                this.Update();
                if (done) UpdateArrow();
            }

            bool room = Approach(ref lyricsFillTime, lyricsFill, dt / 300f);
            if (room && mini > 0f && !miniTimer.Enabled) SetMini(mini);

            bool text = Approach(ref lyricsAlpha, true, dt / 260f);
            if (Approach(ref lyricsAtTime, true, dt / 420f))
            {
                float back = 1f - lyricsAtTime;
                lyricsAt = Lerp(lyricsAtFrom, lyricsLine, 1f - back * back * back);
                text = true;
            }
            if (text) headerPanel.Invalidate(LyricsArea());
            if (!lyricsMoving && !room && !text) lyricsTimer.Stop();
        }

        private Rectangle LyricsArea()
        {
            if (mini <= 0f) return new Rectangle(0, S(H_COMPACT), headerPanel.Width, headerPanel.Height - S(H_COMPACT));
            RectangleF to = MiniRect();
            return Rectangle.Ceiling(new RectangleF(to.X, to.Y + S(MINI_H) - 1, to.Width, to.Height - S(MINI_H) + 1));
        }

        // Called whenever song, position, playing or visibility change, and by its own timer for the next line
        private void FollowLyrics()
        {
            if (lyricsNextTimer != null) lyricsNextTimer.Stop();
            if (!lyricsOn) return;
            if (lyricsUri != currentTrackUri)
            {
                lyricsUri = currentTrackUri;
                lyricsShown = null;
                lyricsLoading = false;
                lyricsRetryUtc = DateTime.MinValue;
                if (currentTrackUri == "") lyricsFill = false;
                headerPanel.Invalidate(LyricsArea());
            }
            if (lyricsShown == null || lyricsShown.Lines.Count == 0 || !this.Visible) return;

            int ms = lastProgressMs + (isPlaying ? (int)(DateTime.UtcNow - lastProgressUtc).TotalMilliseconds : 0) + LyricsLeadMs;
            List<int> times = lyricsShown.Times;
            int line = times.BinarySearch(ms);
            if (line < 0) line = Math.Max(0, ~line - 1);
            while (line + 1 < times.Count && times[line + 1] <= ms) line++;
            // Spotify's position can be a little behind the own clock: do not go back for that
            if (line == lyricsLine - 1 && times[lyricsLine] - ms < 700) line = lyricsLine;
            if (line != lyricsLine)
            {
                bool next = Math.Abs(line - lyricsLine) == 1;
                lyricsAtFrom = next ? lyricsAt : line + (line > lyricsLine ? -1f : 1f);
                lyricsLine = line;
                lyricsAt = lyricsAtFrom;
                lyricsAtTime = 0f;
                MoveLyrics();
            }
            if (!isPlaying || line + 1 >= times.Count) return;
            if (lyricsNextTimer == null)
            {
                lyricsNextTimer = new Timer();
                lyricsNextTimer.Tick += delegate { FollowLyrics(); };
            }
            lyricsNextTimer.Interval = Math.Max(10, Math.Min(60000, times[line + 1] - ms));
            lyricsNextTimer.Start();
        }

        // UI thread, after every poll
        private void LyricsForSong(string uri, string title, string artist, string album, int durationMs)
        {
            if (!lyricsOn) return;
            FollowLyrics();
            if (lyricsShown != null || lyricsLoading || DateTime.UtcNow < lyricsRetryUtc || string.IsNullOrEmpty(uri)) return;
            LyricSet known;
            if (lyricsKnown.TryGetValue(uri, out known)) { ShowLyrics(known); return; }
            if (!uri.StartsWith("spotify:track:", StringComparison.Ordinal) || string.IsNullOrEmpty(title) || string.IsNullOrEmpty(artist))
            {
                LyricSet none = new LyricSet();
                none.Note = NoLyricsText;
                ShowLyrics(none);
                return;
            }
            lyricsLoading = true;
            Task.Run(delegate
            {
                System.Threading.Thread.Sleep(350); // several quick skips ask only for the last song
                if (uri != currentTrackUri) { SafeUi(delegate { if (uri == lyricsUri) lyricsLoading = false; }); return; }
                LyricSet found = null;
                int wait = 20;
                try { found = FindLyrics(title, artist, album, durationMs); }
                catch (Exception ex)
                {
                    WebException wex = ex as WebException;
                    HttpWebResponse resp = wex != null ? wex.Response as HttpWebResponse : null;
                    if (resp != null)
                    {
                        if ((int)resp.StatusCode == 429 && (!int.TryParse(resp.Headers["Retry-After"], out wait) || wait < 20)) wait = 60;
                        resp.Close();
                    }
                    DebugLog("Lyrics: " + ex.Message);
                }
                SafeUi(delegate
                {
                    if (found != null && !lyricsKnown.ContainsKey(uri))
                    {
                        lyricsKnown[uri] = found;
                        lyricsOrder.Enqueue(uri);
                        if (lyricsOrder.Count > 12) lyricsKnown.Remove(lyricsOrder.Dequeue());
                    }
                    if (uri != lyricsUri || !lyricsOn) return;
                    lyricsLoading = false;
                    if (found != null) ShowLyrics(found);
                    else
                    {
                        lyricsRetryUtc = DateTime.UtcNow.AddSeconds(wait);
                        lyricsFill = false;
                        MoveLyrics();
                    }
                });
            });
        }

        private static string NoLyricsText { get { return Lang.T("Kein Songtext gefunden", "No lyrics found"); } }

        private void ShowLyrics(LyricSet set)
        {
            lyricsShown = set;
            lyricsFill = set.Lines.Count > 0;
            lyricsAlpha = 0f;
            lyricsLine = 0;
            lyricsAt = 0f;
            lyricsAtTime = 1f;
            FollowLyrics();
            lyricsAt = lyricsLine; // starts at the right line instead of running there
            lyricsAtTime = 1f;
            MoveLyrics();
        }

        // Worker thread
        private LyricSet FindLyrics(string title, string artist, string album, int durationMs)
        {
            int seconds = (int)Math.Round(durationMs / 1000.0);
            Dictionary<string, object> hit = AskLyrics("get?artist_name=" + Uri.EscapeDataString(artist) + "&track_name=" + Uri.EscapeDataString(title)
                + (string.IsNullOrEmpty(album) ? "" : "&album_name=" + Uri.EscapeDataString(album)) + "&duration=" + seconds) as Dictionary<string, object>;
            LyricSet set = ReadLyrics(hit);
            if (set != null) return set;

            // Other spelling: "Song - Remastered 2011", "Song (feat. X)"
            string plain = Regex.Replace(title, @"\s+-\s.*$|\s*[\(\[](feat|ft|with|remaster)[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase).Trim();
            IList all = AskLyrics("search?track_name=" + Uri.EscapeDataString(plain == "" ? title : plain) + "&artist_name=" + Uri.EscapeDataString(artist)) as IList;
            double best = 3.01; // another version of the song would have other times
            if (all != null)
            {
                foreach (object o in all)
                {
                    Dictionary<string, object> d = o as Dictionary<string, object>;
                    if (d == null || !d.ContainsKey("duration") || d["duration"] == null) continue;
                    double off = Math.Abs(Convert.ToDouble(d["duration"], System.Globalization.CultureInfo.InvariantCulture) - durationMs / 1000.0);
                    if (off >= best) continue;
                    LyricSet candidate = ReadLyrics(d);
                    if (candidate == null) continue;
                    set = candidate;
                    best = off;
                }
            }
            if (set != null) return set;
            set = new LyricSet();
            set.Note = NoLyricsText;
            return set;
        }

        // null: nothing there
        private static object AskLyrics(string query)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(LyricsUrl + query);
            req.UserAgent = "SpotifyLite/" + AppVersion + " (https://github.com/stef-wef/Spotify-Lite)"; // the service asks for it
            req.Timeout = req.ReadWriteTimeout = 8000;
            req.AutomaticDecompression = DecompressionMethods.GZip;
            try
            {
                using (WebResponse resp = req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    return NewSerializer().DeserializeObject(sr.ReadToEnd());
            }
            catch (WebException wex)
            {
                HttpWebResponse resp = wex.Response as HttpWebResponse;
                if (resp == null || resp.StatusCode != HttpStatusCode.NotFound) throw;
                resp.Close();
                return null;
            }
        }

        private LyricSet ReadLyrics(Dictionary<string, object> d)
        {
            if (d == null) return null;
            if (d.ContainsKey("instrumental") && d["instrumental"] is bool && (bool)d["instrumental"])
            {
                LyricSet quiet = new LyricSet();
                quiet.Note = Lang.T("Instrumental, ohne Gesang", "Instrumental, no vocals");
                return quiet;
            }
            LyricSet set = ParseLyrics(SafeStr(d, "syncedLyrics"));
            return set.Lines.Count > 0 ? set : null;
        }

        // Lines like "[01:23.45]text", also with several times. A pause becomes a note symbol.
        internal static LyricSet ParseLyrics(string text)
        {
            List<KeyValuePair<int, string>> found = new List<KeyValuePair<int, string>>();
            int offset = 0;
            foreach (string raw in (text ?? "").Split('\n'))
            {
                Match shift = Regex.Match(raw, @"^\s*\[offset:\s*([+-]?\d{1,6})\s*\]", RegexOptions.IgnoreCase);
                if (shift.Success) { offset = int.Parse(shift.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture); continue; }
                Match m = Regex.Match(raw, @"^\s*((?:\[\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?\]\s*)+)(.*)$");
                if (!m.Success) continue;
                string line = Regex.Replace(m.Groups[2].Value, @"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>", " ");
                line = Regex.Replace(line, @"\uD83C[\uDC00-\uDFFF]|[\uD83D\uD83E].|[\uFE0F\u200D]", ""); // emoji would be empty boxes here
                line = Regex.Replace(line, @"\s+", " ").Trim();
                if (line.Length > 300) line = line.Substring(0, 300);
                foreach (Match t in Regex.Matches(m.Groups[1].Value, @"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]"))
                {
                    int ms = (int.Parse(t.Groups[1].Value) * 60 + int.Parse(t.Groups[2].Value)) * 1000;
                    if (t.Groups[3].Success) ms += int.Parse(t.Groups[3].Value.PadRight(3, '0'));
                    int at = found.Count;
                    while (at > 0 && found[at - 1].Key > ms) at--;
                    found.Insert(at, new KeyValuePair<int, string>(ms, line));
                }
            }
            LyricSet set = new LyricSet();
            bool words = false;
            foreach (KeyValuePair<int, string> p in found)
            {
                string line = p.Value == "" ? "♪" : p.Value;
                if (line != "♪") words = true;
                else if (set.Lines.Count > 0 && set.Lines[set.Lines.Count - 1] == "♪") continue;
                set.Times.Add(Math.Max(0, p.Key - offset));
                set.Lines.Add(line);
            }
            if (!words) return new LyricSet();
            if (set.Times[0] > 1500 && set.Lines[0] != "♪")
            {
                set.Times.Insert(0, 0);
                set.Lines.Insert(0, "♪");
            }
            return set;
        }

        // The accent color, darker or lighter where the glow of the header would make it hard to read
        private void UpdateLyricsColor()
        {
            double behind = Theme.ContrastToWhite(GdiHelpers.Mix(bgMain, Theme.Glow(currentAccent), (Theme.Light ? LightGlow : 46) / 255f));
            Color c = currentAccent;
            for (int i = 0; i < 60; i++)
            {
                double own = Theme.ContrastToWhite(c);
                if ((Theme.Light ? own / behind : behind / own) >= 4.6) break;
                c = GdiHelpers.ShiftLightness(c, Theme.Light ? -0.012f : 0.012f);
            }
            lyricsColor = c;
        }

        private void DrawLyrics(Graphics g)
        {
            float full = Math.Max(0f, lyricsRoomTime * 2f - 1f) * Math.Max(0f, 1f - mini * 3f);
            if (full > 0f)
            {
                using (Pen p = new Pen(GdiHelpers.Fade(textPrimary, full * 0.10f), 1f)) g.DrawLine(p, S(14), S(H_COMPACT), S(W - 14), S(H_COMPACT));
                DrawLyricLines(g, S(16), S(H_COMPACT), S(W - 32), new float[] { 17f, 45f, 73f }, full, 1f, 1f);
            }
            float small = lyricsFillTime * lyricsFillTime * Math.Max(0f, mini * 2f - 1f);
            if (small > 0f)
            {
                RectangleF to = MiniRect();
                DrawLyricLines(g, to.X + S(12), to.Y + S(MINI_H), S(MINI_W - 24), new float[] { 11f, 36f, 61f }, small, 0.76f, 0.91f);
            }
        }

        // rows: middle of the previous, the current and the next line
        private void DrawLyricLines(Graphics g, float x, float top, float width, float[] rows, float alpha, float big, float small)
        {
            if (lyricsShown == null || lyricsUri != currentTrackUri) return;
            float u = GdiHelpers.UiScale;
            alpha *= lyricsAlpha;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAlias; // the letters change their size, a grid would make them tremble
            if (lyricsShown.Lines.Count == 0)
            {
                DrawLyric(g, lyricsShown.Note, fontLyricSmall, GdiHelpers.Fade(textMuted, alpha), x, top + rows[1] * u, width, small, 1);
                return;
            }
            for (int i = Math.Max(0, (int)Math.Floor(lyricsAt) - 1); i < lyricsShown.Lines.Count && i <= lyricsAt + 2f; i++)
            {
                float d = i - lyricsAt, away = Math.Abs(d);
                if (away >= 1.6f) continue;
                float y = d < 0f ? Lerp(rows[1], rows[0], Math.Min(1f, away)) : Lerp(rows[1], rows[2], Math.Min(1f, away));
                if (away > 1f) y += (d < 0f ? -1f : 1f) * (away - 1f) * 16f;
                float near = Math.Max(0f, 1f - away), far = away > 1f ? 1f - (away - 1f) / 0.6f : 1f - near;
                string line = lyricsShown.Lines[i];
                if (near <= 0f)
                {
                    DrawLyric(g, line, fontLyricSmall, GdiHelpers.Fade(textMuted, alpha * far), x, top + y * u, width, small, 1);
                    continue;
                }
                // Between small and big both looks have the same width and pass into each other
                float need = MeasureLyric(g, line, fontLyric), wide = need * big, slim = MeasureLyric(g, line, fontLyricSmall) * small;
                bool two = wide * 0.76f > width;
                float full = big * (two ? 0.68f : Math.Min(1f, width / wide * 0.995f));
                float at = two ? 0f : Lerp(slim, need * full, near);
                float fade = Math.Max(0f, Math.Min(1f, two ? near * 2.2f - 1.1f : near * 2f - 0.5f)), old = two ? Math.Max(0f, 1f - near * 1.8f) : 1f - fade;
                if (old > 0f) DrawLyric(g, line, fontLyricSmall, GdiHelpers.Fade(GdiHelpers.Mix(textMuted, lyricsColor, near), alpha * old), x, top + y * u, width, two ? small : small * at / slim, 1);
                if (fade > 0f) DrawLyric(g, line, fontLyric, GdiHelpers.Fade(lyricsColor, alpha * fade), x, top + y * u, width, two ? full : at / need, two ? 2 : 1);
            }
        }

        private static float MeasureLyric(Graphics g, string text, Font font)
        {
            return Math.Max(1f, g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width);
        }

        private static void DrawLyric(Graphics g, string text, Font font, Color color, float x, float middle, float width, float scale, int rows)
        {
            if (color.A == 0) return;
            using (StringFormat f = new StringFormat(StringFormat.GenericTypographic))
            using (SolidBrush br = new SolidBrush(color))
            {
                f.FormatFlags = rows == 1 ? StringFormatFlags.NoWrap : StringFormatFlags.LineLimit;
                f.LineAlignment = StringAlignment.Center;
                f.Trimming = rows == 1 ? StringTrimming.EllipsisCharacter : StringTrimming.EllipsisWord;
                GraphicsState before = g.Save();
                g.TranslateTransform(x, middle);
                g.ScaleTransform(scale, scale);
                float height = font.GetHeight(g) * (rows + 0.35f);
                g.DrawString(text, font, br, new RectangleF(0f, -height / 2f, width / scale + 1f, height), f);
                g.Restore(before);
            }
        }
        // --- Song change: colors and cover fade over while a wave of light runs out from the cover ---
        private const int SongFadeMs = 900;
        private readonly Timer fadeTimer = new Timer(); // runs only during the transition
        private Color fadeFrom;
        private Color fadeTo;
        private DateTime fadeStartUtc;
        private float fadeProgress = 0f;

        // The wave runs from left to right; after "previous song" the other way round
        private DateTime skippedBackUtc = DateTime.MinValue;
        private bool waveBack = false;

        private void StartSongTransition(Color target)
        {
            target = Theme.Accent(target);
            waveBack = (DateTime.UtcNow - skippedBackUtc).TotalSeconds < 8; // several quick presses all count
            if (!this.Visible)
            {
                fadeTimer.Stop();
                picArt.SetFade(1f);
                ApplyAccentColor(target);
                return;
            }
            fadeFrom = currentAccent;
            fadeTo = target;
            fadeStartUtc = DateTime.UtcNow;
            fadeProgress = 0f;
            fadeTimer.Start();
        }

        private void FadeTimer_Tick(object sender, EventArgs e)
        {
            fadeProgress = (float)Math.Min(1.0, (DateTime.UtcNow - fadeStartUtc).TotalMilliseconds / SongFadeMs);
            if (fadeProgress >= 1f || !this.Visible)
            {
                fadeTimer.Stop();
                picArt.SetFade(1f);
                ApplyAccentColor(fadeTo);
            }
            else
            {
                float eased = fadeProgress * fadeProgress * (3f - 2f * fadeProgress);
                picArt.SetFade(eased);
                ApplyAccentColor(GdiHelpers.MixVivid(fadeFrom, fadeTo, eased));
            }
            headerPanel.Invalidate(true);
        }

        private void DrawSongWave(Graphics g)
        {
            float eased = 1f - (1f - fadeProgress) * (1f - fadeProgress);
            RectangleF shape = ShapeRect();
            float band = shape.Width * 0.45f;
            float x = waveBack ? shape.Right - eased * (shape.Width + band) : shape.X - band + eased * (shape.Width + band);
            int alpha = (int)(120 * Math.Sin(Math.PI * fadeProgress));
            if (alpha < 3) return;
            Color light = GdiHelpers.ShiftLightness(fadeTo, 0.08f);
            RectangleF r = new RectangleF(x, 0, band, headerPanel.Height);
            using (LinearGradientBrush br = new LinearGradientBrush(new RectangleF(r.X - 1f, r.Y, r.Width + 2f, r.Height), Color.Transparent, light, LinearGradientMode.Horizontal))
            {
                ColorBlend blend = new ColorBlend();
                blend.Positions = new float[] { 0f, waveBack ? 0.35f : 0.65f, 1f };
                blend.Colors = new Color[] { Color.FromArgb(0, light), Color.FromArgb(alpha, light), Color.FromArgb(0, light) };
                br.InterpolationColors = blend;
                g.FillRectangle(br, r);
            }
        }

        // Written next to it and then swapped: a crash meanwhile leaves the old file intact
        private static void SaveSafely(string path, Action<string> write)
        {
            string fresh = path + ".new";
            try
            {
                write(fresh);
                if (!MoveFileEx(fresh, path, 1)) throw new IOException(); // 1: replace the one that is there, in one step
            }
            catch
            {
                try { File.Delete(fresh); } catch { }
                write(path);
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool MoveFileEx(string from, string to, int flags);

        private static void SaveLines(string path, List<string> lines)
        {
            SaveSafely(path, delegate(string file) { File.WriteAllLines(file, lines, Encoding.UTF8); });
        }

        private void LoadRecentSearches()
        {
            recentSearches.Clear();
            try
            {
                if (!File.Exists(recentSearchesPath)) return;
                string[] lines = File.ReadAllLines(recentSearchesPath, Encoding.UTF8);
                for (int i = 0; i < lines.Length && recentSearches.Count < 10; i++)
                {
                    string q = lines[i] != null ? lines[i].Trim() : "";
                    if (string.IsNullOrEmpty(q)) continue;
                    bool exists = false;
                    for (int j = 0; j < recentSearches.Count; j++)
                    {
                        if (string.Equals(recentSearches[j], q, StringComparison.OrdinalIgnoreCase))
                        {
                            exists = true;
                            break;
                        }
                    }
                    if (!exists) recentSearches.Add(q);
                }
            }
            catch { }
        }

        private void SaveRecentSearches()
        {
            try
            {
                SaveLines(recentSearchesPath, recentSearches);
            }
            catch { }
        }

        private void AddRecentSearch(string query)
        {
            if (string.IsNullOrEmpty(query)) return;
            string q = query.Trim();
            if (string.IsNullOrEmpty(q)) return;

            for (int i = recentSearches.Count - 1; i >= 0; i--)
            {
                if (string.Equals(recentSearches[i], q, StringComparison.OrdinalIgnoreCase))
                {
                    recentSearches.RemoveAt(i);
                }
            }
            recentSearches.Insert(0, q);
            while (recentSearches.Count > 10) recentSearches.RemoveAt(recentSearches.Count - 1);
            SaveRecentSearches();
        }

        private void RemoveRecentSearch(string query)
        {
            for (int i = recentSearches.Count - 1; i >= 0; i--)
            {
                if (string.Equals(recentSearches[i], query, StringComparison.OrdinalIgnoreCase))
                {
                    recentSearches.RemoveAt(i);
                }
            }
            SaveRecentSearches();
        }

        private void ClearRecentSearches()
        {
            recentSearches.Clear();
            SaveRecentSearches();
        }

        // Earlier searches that fit the typed text; all of them if the field is empty or holds one of them
        private List<string> MatchingSearches()
        {
            string q = txtSearch.Text.Trim();
            List<string> hits = new List<string>();
            for (int i = 0; i < recentSearches.Count; i++)
            {
                if (string.Equals(recentSearches[i], q, StringComparison.OrdinalIgnoreCase)) return new List<string>(recentSearches);
                if (recentSearches[i].IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) hits.Add(recentSearches[i]);
            }
            return hits;
        }

        private void OpenSearchHistory()
        {
            activeTab = "search";
            UpdateTabStyles();
            ShowRecentSearches();
        }

        private void ShowRecentSearches()
        {
            viewGeneration++;
            showingRecentSearches = true;
            List<MediaItem> list = new List<MediaItem>();
            List<string> hits = MatchingSearches();
            for (int i = 0; i < hits.Count; i++)
            {
                MediaItem mi = new MediaItem();
                mi.IsRecentSearch = true;
                mi.Title = hits[i];
                mi.Subtitle = Lang.T("Letzte Suche", "Recent search");
                mi.Duration = "×";
                list.Add(mi);
            }
            SetDrawerHeader(recentSearches.Count > 0 ? Lang.T("Letzte Suchanfragen", "Recent searches") : "", false);
            int typed = txtSearch.Text.Trim().Length;
            trackList.SetItems(list, typed >= SearchMinChars ? Lang.T("Suche läuft...", "Searching...") : typed > 0 ? Lang.T("Tippe weiter oder drücke Enter...", "Keep typing or press Enter...")
                : searchPlaylists ? Lang.T("Gib oben den Namen einer Playlist ein...", "Type the name of a playlist above...") : Lang.T("Gib oben einen Song oder Künstler ein...", "Type a song or artist above..."));
            AnimateNewList("history");
            MarkRunning(isPlaying);
        }

        // canSearch: the list can be searched with the magnifier. Whoever sets a header shows another list, so an
        // open field closes.
        private void SetDrawerHeader(string text, bool showBack, bool canSearch = false)
        {
            backShown = showBack;
            canFilter = canSearch;
            listRest = null;
            DropFilter();
            SetListTitle(text);
            LayoutDrawerHeader();
        }

        // Row above the list: [back] or [Songs][Playlists], title ........ [clear] or [magnifier]
        private void LayoutDrawerHeader()
        {
            bool clear = showingRecentSearches && recentSearches.Count > 0;
            bool search = activeTab == "search";
            btnBackPlaylists.Visible = backShown;
            btnClearHistory.Visible = clear;
            btnFindSongs.Visible = btnFindPlaylists.Visible = search;
            btnFilter.Visible = btnSort.Visible = canFilter;
            if (btnFilter.IsActive != filterOpen) { btnFilter.IsActive = filterOpen; btnFilter.Invalidate(); }
            bool sorted = SongSort != SortAsListed;
            if (btnSort.IsActive != sorted) { btnSort.IsActive = sorted; btnSort.Invalidate(); }
            int left = search ? 156 : backShown ? 98 : 16;
            int right = clear ? W - 82 : canFilter ? W - 84 : W - 16;
            lblDrawerInfo.Bounds = new Rectangle(S(left), S(97) - (search ? 0 : S(SEARCH_ROW)), S(right - left), S(18));
        }

        // --- Search inside an open list (playlist or liked songs) ---
        private bool canFilter = false;
        private volatile bool filterOpen = false;
        private List<MediaItem> filterSource = null; // all songs of the list while the field is open
        private float filterScroll = 0f;
        private string listTitle = "";
        private ListRest listRest = null;  // songs of the shown list that are not loaded yet
        private ListRest likedRest = null; // the same for cachedLiked

        // Lists end after 2000 songs (or at an error); the rest is only fetched when somebody searches in them.
        private sealed class ListRest
        {
            public string Url;
            public int PageSize;
            public int Next; // offset of the first missing entry
            public Func<object, int, MediaItem> Parse;
            public Func<int, string> Header;
            public List<MediaItem> All;
            public bool Busy;
            public bool Done;
        }

        // --- Order of the songs in an open playlist and in the liked songs ---
        // Two settings: a playlist is listed as its owner arranged it, the liked songs with the newest first.
        private const int SortAsListed = 0, SortNewest = 1, SortOldest = 2, SortTitle = 3, SortArtist = 4;
        private volatile int playlistSort = SortAsListed;
        private volatile int likedSort = SortAsListed;
        private DateTime sortMenuClosedUtc = DateTime.MinValue;
        private bool sortMenuWasOpen = false;
        private int SongSort { get { return activeTab == "liked" ? likedSort : playlistSort; } }

        private void ShowSortMenu()
        {
            ContextMenuStrip m = NewMenu(true);
            m.Closed += delegate { sortMenuClosedUtc = DateTime.UtcNow; };
            if (activeTab == "liked") AddSort(m, SortAsListed, Lang.T("Neu hinzugefügt zuerst", "Recently added first"));
            else
            {
                AddSort(m, SortAsListed, Lang.T("Reihenfolge der Playlist", "Playlist order"));
                AddSort(m, SortNewest, Lang.T("Neu hinzugefügt zuerst", "Recently added first"));
            }
            AddSort(m, SortOldest, Lang.T("Alt hinzugefügt zuerst", "Oldest added first"));
            m.Items.Add("-");
            AddSort(m, SortTitle, Lang.T("Titel", "Title"));
            AddSort(m, SortArtist, Lang.T("Künstler", "Artist"));
            m.Show(btnSort, new Point(btnSort.Width, btnSort.Height + 2), ToolStripDropDownDirection.BelowLeft);
        }

        private void AddSort(ContextMenuStrip m, int sort, string text)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text, null, delegate { SetSongSort(sort); });
            item.Checked = SongSort == sort;
            m.Items.Add(item);
        }

        private void SetSongSort(int sort)
        {
            if (sort == SongSort) return;
            if (activeTab == "liked") likedSort = sort;
            else playlistSort = sort;
            SaveSettings();
            LayoutDrawerHeader();
            if (listLoading && listGeneration == viewGeneration) return; // sorted when all songs are there
            SortShown(true);
            LoadListRest();
        }

        // A new list, the given one keeps its order
        private List<MediaItem> Sorted(List<MediaItem> songs)
        {
            int sort = SongSort;
            List<MediaItem> list = new List<MediaItem>(songs);
            StringComparer names = StringComparer.CurrentCultureIgnoreCase;
            list.Sort(delegate(MediaItem a, MediaItem b)
            {
                int c = sort == SortNewest ? b.AddedUtc.CompareTo(a.AddedUtc)
                    : sort == SortOldest ? a.AddedUtc.CompareTo(b.AddedUtc)
                    : sort == SortTitle ? names.Compare(a.Title, b.Title)
                    : sort == SortArtist ? names.Compare(a.Subtitle, b.Subtitle) : 0;
                return c != 0 ? c : a.TrackIndex.CompareTo(b.TrackIndex);
            });
            return list;
        }

        // toTop: another order was chosen. Otherwise more songs arrived, the list stays where it is.
        private void SortShown(bool toTop)
        {
            if (!canFilter) return;
            float at = trackList.ScrollPosition;
            if (filterOpen)
            {
                filterSource = Sorted(filterSource);
                if (toTop) filterScroll = 0f;
                ApplyFilter();
            }
            else trackList.SetItems(Sorted(trackList.Items), "");
            trackList.ScrollTo(toTop ? 0f : at);
            if (toTop && isExpanded && !drawerMoving) trackList.PlayEntrance();
        }

        // Spotify only knows the order of the playlist itself. For a sorted one it gets the songs around the chosen one.
        private const int OrderBefore = 20, OrderMost = 100;

        private string[] OrderAround(MediaItem item)
        {
            if (activeTab != "playlists" || !backShown || SongSort == SortAsListed || string.IsNullOrEmpty(item.Uri)) return null;
            List<MediaItem> all = filterOpen ? filterSource : trackList.Items;
            int at = all.IndexOf(item);
            if (at < 0) return null;
            int first = Math.Max(0, at - OrderBefore);
            string[] uris = new string[Math.Min(OrderMost, all.Count - first)];
            for (int i = 0; i < uris.Length; i++) uris[i] = all[first + i].Uri;
            return uris;
        }

        private volatile string[] runningOrder = null; // songs of the sorted playlist that plays, Spotify does not name it then
        private volatile string runningOrderOf = "";

        private void OpenFilter(string text)
        {
            if (!canFilter || filterOpen) return;
            filterSource = new List<MediaItem>(trackList.Items);
            filterScroll = trackList.ScrollPosition;
            filterOpen = true;
            LayoutDrawer();
            txtFilter.Text = text;
            txtFilter.SelectionStart = text.Length;
            txtFilter.Focus();
            LoadListRest();
        }

        // Back to the whole list, where it was before
        private void CloseFilter()
        {
            if (!filterOpen) return;
            bool filtered = FilterWords().Length > 0;
            List<MediaItem> all = filterSource;
            DropFilter();
            if (filtered) trackList.SetItems(all, "");
            trackList.ScrollTo(filtered ? filterScroll : trackList.ScrollPosition);
            lblDrawerInfo.Text = listTitle;
        }

        private void DropFilter()
        {
            if (!filterOpen) return;
            filterOpen = false;
            filterSource = null;
            txtFilter.Text = "";
            LayoutDrawer();
        }

        private string[] FilterWords()
        {
            return txtFilter.Text.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        }

        // Every word has to be in the title or the artist; accents do not matter ("beyonce")
        private static bool MatchesFilter(MediaItem item, string[] words)
        {
            System.Globalization.CompareInfo ci = System.Globalization.CultureInfo.InvariantCulture.CompareInfo;
            System.Globalization.CompareOptions how = System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;
            for (int i = 0; i < words.Length; i++)
            {
                if (ci.IndexOf(item.Title ?? "", words[i], how) < 0 && ci.IndexOf(item.Subtitle ?? "", words[i], how) < 0) return false;
            }
            return true;
        }

        private void ApplyFilter()
        {
            if (!filterOpen) return;
            string[] words = FilterWords();
            trackList.SetItems(words.Length == 0 ? filterSource : filterSource.FindAll(delegate(MediaItem m) { return MatchesFilter(m, words); }), "");
            ShowFilterState();
        }

        // Title with the number of hits, and what an empty list means
        private void ShowFilterState()
        {
            if (FilterWords().Length == 0) { lblDrawerInfo.Text = listTitle; return; }
            bool loading = (listLoading && listGeneration == viewGeneration) || (listRest != null && listRest.Busy);
            bool missing = listRest != null && !listRest.Done;
            int hits = trackList.Items.Count;
            lblDrawerInfo.Text = hits + Lang.T(" von ", " of ") + filterSource.Count + Lang.T(" Songs", " songs") + (loading ? Lang.T(", lädt weiter...", ", still loading...") : missing ? Lang.T(", nicht alle geladen", ", not all loaded") : "");
            if (hits == 0) trackList.ClearItems(loading ? Lang.T("Suche in den restlichen Songs...", "Searching the remaining songs...") : Lang.T("Kein Song passt zu \"", "No song matches \"") + txtFilter.Text.Trim() + "\"");
        }

        private void SetListTitle(string text)
        {
            listTitle = text;
            if (filterOpen) ShowFilterState();
            else lblDrawerInfo.Text = text;
        }

        // A further page of the shown list
        private void AppendToList(List<MediaItem> page)
        {
            if (filterOpen)
            {
                filterSource.AddRange(page);
                string[] words = FilterWords();
                if (words.Length > 0) page = page.FindAll(delegate(MediaItem m) { return MatchesFilter(m, words); });
            }
            trackList.AppendItems(page);
        }

        private void LoadListRest()
        {
            ListRest rest = listRest;
            if ((!filterOpen && SongSort == SortAsListed) || rest == null || rest.Busy || rest.Done) return;
            int gen = viewGeneration;
            rest.Busy = true;
            ShowFilterState();
            Task.Run(delegate
            {
                bool failed = false;
                bool stopped = false;
                try
                {
                    ForEachPage(rest.Url, rest.PageSize, 10000, delegate(IList entries, int offset)
                    {
                        List<MediaItem> page = new List<MediaItem>();
                        for (int i = 0; i < entries.Count; i++)
                        {
                            MediaItem mi = rest.Parse(entries[i], offset + i);
                            if (mi != null) page.Add(mi);
                        }
                        SafeUi(delegate
                        {
                            rest.All.AddRange(page);
                            rest.Next = offset + rest.PageSize;
                            if (gen != viewGeneration) return;
                            AppendToList(page);
                            SetListTitle(rest.Header(rest.All.Count));
                        });
                        System.Threading.Thread.Sleep(250); // stay clear of the rate limit
                        stopped = gen != viewGeneration || (!filterOpen && SongSort == SortAsListed);
                        return !stopped;
                    }, rest.Next);
                }
                catch (Exception ex)
                {
                    failed = true;
                    DebugLog("LoadListRest failed: " + ex.Message);
                }
                SafeUi(delegate
                {
                    rest.Busy = false;
                    rest.Done = !failed && !stopped;
                    if (listRest != rest) return;
                    if (SongSort != SortAsListed) SortShown(false);
                    SetListTitle(rest.Header(rest.All.Count) + (failed ? Lang.T(", nicht alle geladen", ", not all loaded") : ""));
                    if (stopped) LoadListRest(); // closed and opened again meanwhile
                });
            });
        }

        private void TrackList_ItemActivated(object sender, TrackClickEventArgs e)
        {
            if (e == null || e.Item == null) return;
            MediaItem item = e.Item;

            if (item.IsRecentSearch)
            {
                if (e.ClickedRightAction)
                {
                    RemoveRecentSearch(item.Title);
                    ShowRecentSearches();
                }
                else
                {
                    txtSearch.Text = item.Title;
                    txtSearch.SelectionStart = txtSearch.Text.Length;
                    RunSearchAsync(item.Title);
                }
                return;
            }
            if (activeTab == "search") AddRecentSearch(shownQuery);

            if (item.IsPlaylist && activeTab == "pick")
            {
                PickPlaylist(item);
                return;
            }

            if (item.IsPlaylist && e.ClickedBadge)
            {
                // The cover plays, the rest of the row opens the playlist
                if (item.ContextUri == playingContextUri && !string.IsNullOrEmpty(playingContextUri)) TogglePlay();
                else PlayWholePlaylist(item);
                return;
            }

            if (item.IsPlaylist)
            {
                if (activeTab == "search")
                {
                    // Opens like an own playlist; "back" leads to the results again
                    searchScroll = trackList.ScrollPosition;
                    playlistFromSearch = true;
                    activeTab = "playlists";
                    showingRecentSearches = false;
                    UpdateTabStyles();
                }
                LoadPlaylistTracksAsync(item);
                return;
            }

            bool isNowPlaying = (!string.IsNullOrEmpty(currentTrackUri) && item.Uri == currentTrackUri);
            if (isNowPlaying && e.ClickedBadge)
            {
                string ep = isPlaying
                    ? "https://api.spotify.com/v1/me/player/pause"
                    : "https://api.spotify.com/v1/me/player/play";
                ApiControlAsync("PUT", ep, VK_MEDIA_PLAY_PAUSE);
                return;
            }
            if (isNowPlaying && !isPlaying)
            {
                ApiControlAsync("PUT", "https://api.spotify.com/v1/me/player/play", VK_MEDIA_PLAY_PAUSE);
                return;
            }

            item.PlayOrder = OrderAround(item);
            PlayTrackAsync(item);
        }

        // --- Opening and closing the drawer ---
        [DllImport("dwmapi.dll")] private static extern int DwmFlush();
        [DllImport("winmm.dll")] private static extern int timeBeginPeriod(int ms);
        [DllImport("winmm.dll")] private static extern int timeEndPeriod(int ms);
        [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr h, IntPtr rect, IntPtr region, int flags);
        private DrawerGhost drawerGhost;
        private Timer drawerTimer;
        private bool drawerMoving = false;
        private float drawerOpen = 0f; // 0 = closed, 1 = open
        private float drawerFrom = 0f;
        private int drawerMs = 1;
        private int drawerPictureVersion = 0;
        private float drawerElapsed = 0f; // ms of the animation that were really shown
        private long drawerLastTick = 0;

        private bool drawerUp = false; // the open drawer is above the header

        // Near the lower edge of the screen there is no room below
        private bool ShouldOpenUp()
        {
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int top = this.Top + headerPanel.Top;
            int above = top - wa.Top;
            int below = wa.Bottom - top - HeaderHeight;
            int need = S(H_EXPANDED) - HeaderHeight;
            return below < need && above > below;
        }

        // A big overlay in the middle of the screen has not enough room on either side: move it just as far as needed
        private void MakeRoomForDrawer()
        {
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int top = this.Top + headerPanel.Top;
            int need = S(H_EXPANDED) - HeaderHeight;
            int to = drawerUp ? Math.Max(top, wa.Top + need) : Math.Min(top, wa.Bottom - HeaderHeight - need);
            if (to != top) this.Top += to - top;
        }

        private void UpdateArrow()
        {
            if (btnExpand == null || !this.IsHandleCreated) return;
            bool up = isExpanded || drawerMoving ? drawerUp : ShouldOpenUp();
            if (btnExpand.Upside == up) return;
            btnExpand.Upside = up;
            btnExpand.Invalidate();
        }

        // Window with or without room for the drawer; the header keeps its place on the screen
        private void SetDrawerRoom(bool open)
        {
            int more = S(H_EXPANDED) - HeaderHeight;
            int headerY = this.Top + headerPanel.Top;
            int shift = open && drawerUp ? more : 0;
            headerPanel.SetBounds(0, shift, S(W), HeaderHeight);
            LayoutDrawer();
            drawerPanel.Top = open && drawerUp ? 0 : HeaderHeight;
            this.SetBounds(this.Left, headerY - shift, S(W), open ? S(H_EXPANDED) : HeaderHeight);
        }

        // Moves to the state in isExpanded, also from halfway back. While it moves, the window itself is only as
        // big as the header; the drawer is drawn by drawerGhost.
        private void MoveDrawer()
        {
            trackList.EndMotion(); // the picture of the drawer shows the rows in place
            trackList.Calm = true;
            if (ghostTimer != null && ghostTimer.Enabled) HideGhost();
            if (!drawerMoving && isExpanded)
            {
                drawerUp = ShouldOpenUp();
                MakeRoomForDrawer();
            }
            if (!this.Visible || !this.IsHandleCreated)
            {
                drawerOpen = isExpanded ? 1f : 0f;
                EndDrawerMove();
                return;
            }
            if (!drawerMoving)
            {
                drawerOpen = isExpanded ? 0f : 1f;
                if (drawerGhost == null)
                {
                    drawerGhost = new DrawerGhost();
                    drawerGhost.Owner = this; // stays above this window
                    drawerTimer = new Timer();
                    drawerTimer.Interval = 10;
                    drawerTimer.Tick += delegate { StepDrawer(); };
                }
                drawerPanel.Visible = true;
                TakeDrawerPicture();
                drawerGhost.Up = drawerUp;
                drawerGhost.Opening = isExpanded;
                RenderDrawer(isExpanded ? 0f : 1f);
                drawerGhost.Show();
                if (!isExpanded) DwmFlush(); // it has to be visible before the real drawer goes away
                drawerMoving = true;
                ChangeRoomUnseen(false);
                RedrawNow();
                GdiFlush();
                if (drawerUp) DwmFlush();
                UncoverHeader();
                timeBeginPeriod(1);
            }
            drawerGhost.Opening = isExpanded;
            drawerFrom = drawerOpen;
            float way = Math.Abs((isExpanded ? 1f : 0f) - drawerOpen);
            drawerMs = Math.Max(120, (int)((isExpanded ? 440 : 320) * way));
            drawerElapsed = 0f;
            drawerLastTick = 0;
            drawerTimer.Start();
        }


        private void TakeDrawerPicture()
        {
            Bitmap b = new Bitmap(drawerPanel.Width, drawerPanel.Height, PixelFormat.Format32bppPArgb);
            // Edges and texts are smoothed against what is behind them, which would be black without a background
            if (Theme.Light) drawerPanel.BackColor = bgMain;
            drawerPanel.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
            if (Theme.Light) drawerPanel.BackColor = Color.Transparent;
            drawerPictureVersion = trackList.ContentVersion;
            drawerGhost.SetPicture(b);
            drawerGhost.RowsTop = trackList.Top;
            drawerGhost.FooterHeight = footerPanel.Height;
        }

        // Up to this length of the drawer the corners of the header still belong to its shape
        private float DrawerJoin { get { return 40f * GdiHelpers.UiScale; } }

        private void RenderDrawer(float rowTime)
        {
            drawerGhost.Progress = drawerOpen;
            drawerGhost.RowTime = rowTime;
            drawerGhost.Back = bgMain;
            drawerGhost.Border = borderOuter;
            drawerGhost.Glow = Color.FromArgb(LightGlowEdge, Theme.Glow(currentAccent));
            drawerGhost.GlowHeight = DrawerGlowArea().Height;
            Point at = GhostPlace();
            drawerGhost.Render(at.X, at.Y, this.Opacity);
        }

        private Point GhostPlace()
        {
            int headerY = this.Top + headerPanel.Top;
            return new Point(this.Left, drawerUp ? headerY - drawerPanel.Height : headerY + HeaderHeight);
        }

        private void RedrawNow()
        {
            RedrawWindow(this.Handle, IntPtr.Zero, IntPtr.Zero, 0x1 | 0x80 | 0x100); // everything, at once
        }

        private void StepDrawer()
        {
            // Counts at most two screen frames per step: after a delay it goes on from there instead of jumping
            long now = Stopwatch.GetTimestamp();
            if (drawerLastTick != 0) drawerElapsed += Math.Min(34f, (now - drawerLastTick) * 1000f / Stopwatch.Frequency);
            drawerLastTick = now;
            float t = Math.Min(1f, drawerElapsed / drawerMs);
            float to = isExpanded ? 1f : 0f;
            if (t >= 1f || !this.Visible)
            {
                drawerOpen = to;
                EndDrawerMove();
                return;
            }
            float eased = isExpanded ? 1f - (float)Math.Pow(1f - t, 1.6) : t; // opening lands more softly
            bool joining = drawerPanel.Height * drawerOpen < DrawerJoin;
            drawerOpen = Lerp(drawerFrom, to, eased * eased * (3f - 2f * eased));
            // A list that arrives on the way in is shown at once; on the way out the old picture stays
            if (isExpanded && trackList.ContentVersion != drawerPictureVersion) TakeDrawerPicture();
            if (joining || drawerPanel.Height * drawerOpen < DrawerJoin)
            {
                ApplyRoundedRegion();
                headerPanel.Invalidate(); // the outline of the round corners would stay until the end
            }
            RenderDrawer(Lerp(drawerFrom, 1f, t));
            btnExpand.Turn = drawerOpen;
            btnExpand.Invalidate();
            if (drawerUp) { headerPanel.Invalidate(true); DrawCorners(); } // its glow moves to the other side
            this.Update();
            DwmFlush(); // one step per screen frame
        }

        private void EndDrawerMove()
        {
            bool wasMoving = drawerMoving;
            trackList.Calm = false;
            if (drawerTimer != null) drawerTimer.Stop();
            drawerMoving = false;
            btnExpand.Turn = -1f;
            if (wasMoving && this.Visible) RenderDrawer(1f);
            drawerPanel.Visible = isExpanded;
            if (wasMoving && isExpanded && this.Visible) ChangeRoomUnseen(true);
            else
            {
                SetDrawerRoom(isExpanded);
                if (!isExpanded) drawerUp = false;
                ApplyRoundedRegion();
            }
            UpdateArrow();
            if (!wasMoving) { this.Invalidate(true); return; }
            RedrawNow();
            GdiFlush(); // Windows collects drawing commands; without this some of them came after the picture had gone
            timeEndPeriod(1);
            if (!this.Visible || !isExpanded)
            {
                if (this.Visible) DwmFlush();
                HideGhost();
                return;
            }
            // The real drawer is there. Its picture lies over it a little longer and fades out, so nothing blinks.
            DwmFlush();
            if (headerCover != null && headerCover.Visible) DwmFlush();
            UncoverHeader();
            if (ghostTimer == null)
            {
                ghostTimer = new Timer();
                ghostTimer.Interval = 15;
                ghostTimer.Tick += delegate
                {
                    ghostFade -= 0.14f;
                    if (ghostFade <= 0f || !this.Visible) HideGhost();
                    else drawerGhost.Render(GhostPlace().X, GhostPlace().Y, this.Opacity * Math.Min(1f, ghostFade));
                };
            }
            ghostFade = 1.4f; // the first frames unchanged
            ghostTimer.Start();
        }

        private Timer ghostTimer;
        private float ghostFade = 0f;

        private void HideGhost()
        {
            if (ghostTimer != null) ghostTimer.Stop();
            if (drawerGhost == null) return;
            drawerGhost.Hide();
            drawerGhost.SetPicture(null);
        }

        private void ToggleDrawer()
        {
            ShowFullView();
            if (lyricsMoving) StepLyrics(5000f);
            isExpanded = !isExpanded;
            MoveDrawer();
            if (!isExpanded && activeTab == "pick") RestoreViewBeforePicker();

            btnExpand.Glyph = isExpanded ? "⌃" : "⌄";
            btnExpand.IsActive = isExpanded;
            btnExpand.Invalidate();
            UpdateTabStyles();
            if (isExpanded && activeTab == "queue") LoadQueueAsync(false); // not kept up to date while closed

            if (isExpanded && cachedPlaylists.Count == 0 && activeTab == "playlists" && !backShown)
            {
                LoadPlaylistsAsync();
            }
            if (isExpanded)
            {
                MarkRunning(isPlaying);
                this.Activate();
                if (activeTab == "search") txtSearch.Focus();
            }
        }

        private void ToggleQueueView()
        {
            if (isExpanded && activeTab != "queue")
            {
                LoadQueueAsync(false);
                return;
            }
            activeTab = "queue";
            ToggleDrawer(); // loads the queue when it opens
        }

        private void SwitchTab(string tab)
        {
            viewGeneration++;
            activeTab = tab;
            playlistFromSearch = false;
            UpdateTabStyles();

            if (tab == "playlists")
            {
                if (cachedPlaylists.Count > 0 && IsFresh(playlistsLoadedUtc)) ShowPlaylistsList();
                else LoadPlaylistsAsync();
            }
            else if (tab == "liked")
            {
                if (cachedLiked.Count > 0 && IsFresh(likedLoadedUtc))
                {
                    PopulateList(Sorted(cachedLiked), Lang.T("Deine Lieblingssongs (", "Your liked songs (") + cachedLiked.Count + ")", false, Lang.T("Keine Lieblingssongs gefunden", "No liked songs found"));
                    listRest = likedRest;
                    LoadListRest();
                }
                else LoadLikedTracksAsync();
            }
            else if (tab == "recent")
            {
                LoadRecentTracksAsync(); // always fresh
            }
            else if (tab == "queue")
            {
                LoadQueueAsync(false);
            }
            else if (tab == "search")
            {
                string q = txtSearch.Text.Trim();
                bool known = q != "" && FindSearch(q) != null;
                if (!known) ShowRecentSearches();
                if (known || q.Length >= SearchMinChars) RunSearch(q, 1);
                txtSearch.Focus();
            }
        }

        // Lists are reloaded after a few minutes so changes made on the phone show up
        private static bool IsFresh(DateTime loadedUtc)
        {
            return (DateTime.UtcNow - loadedUtc).TotalMinutes < 5;
        }

        private void ShowPlaylistsList()
        {
            viewGeneration++;
            showingRecentSearches = false;
            SortPlaylists(cachedPlaylists);
            PopulateList(cachedPlaylists, Lang.T("Deine Playlists (", "Your playlists (") + cachedPlaylists.Count + ")", false, Lang.T("Keine Playlists gefunden", "No playlists found"));
        }

        private void PopulateList(List<MediaItem> items, string headerText, bool showBack, string emptyMessage)
        {
            showingRecentSearches = false;
            bool songs = items.Count > 0 && !string.IsNullOrEmpty(items[0].Uri);
            SetDrawerHeader(headerText, showBack, songs && (activeTab == "liked" || (activeTab == "playlists" && showBack)));
            trackList.SetItems(items, emptyMessage);
            AnimateNewList(activeTab + (showBack ? "|open" : ""));
            MarkRunning(isPlaying);
        }

        // The running song and the playlist it comes from
        private void MarkRunning(bool playing)
        {
            trackList.PlayingContext = playingContextUri;
            trackList.SetPlaybackState(currentTrackUri, playing);
        }

        private string shownView = "";

        // Call after SetItems. The rows glide in when another list appears, not when the same one is refreshed.
        private void AnimateNewList(string view)
        {
            bool other = view != shownView || (trackList.ReplacedEmpty && view != "history"); // typing filters the history all the time
            shownView = view;
            if (other && isExpanded && !drawerMoving) trackList.PlayEntrance(); // the opening drawer has its own animation
        }

        // --- Spotify Web API ---
        private string GetActiveTokenPath()
        {
            return Path.Combine(GetActiveCacheDir(), TokenFileName);
        }

        private string GetActiveCredentialsPath()
        {
            return Path.Combine(GetActiveCacheDir(), "credentials.json");
        }

        private bool HasWebApiTokenInActiveCache()
        {
            return IsUsableTokenFile(GetActiveTokenPath());
        }

        private bool IsUsableTokenFile(string p)
        {
            try
            {
                if (loginExpired || string.IsNullOrEmpty(p) || !File.Exists(p)) return false;
                string json = ReadTokenFile(p);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(json);
                if (dict == null) return false;
                string at = SafeStr(dict, "access_token");
                string rt = SafeStr(dict, "refresh_token");
                return !string.IsNullOrEmpty(at) && !string.IsNullOrEmpty(rt);
            }
            catch
            {
                return false;
            }
        }

        private bool HasStreamingCredentials()
        {
            if (useSoloist) return true; // Soloist keeps its own login
            try
            {
                string p = GetActiveCredentialsPath();
                if (!File.Exists(p)) return false;
                FileInfo fi = new FileInfo(p);
                if (fi.Length <= 10) return false;
                string json = File.ReadAllText(p, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(json);
                return dict != null && !string.IsNullOrEmpty(SafeStr(dict, "auth_data"));
            }
            catch
            {
                return false;
            }
        }

        private bool HasCompleteLogin()
        {
            if (IsPortableConfigMode())
            {
                return HasWebApiTokenInActiveCache() && HasStreamingCredentials();
            }
            // File check only: this runs on the UI thread and must never wait for a token refresh.
            return HasWebToken() && HasStreamingCredentials();
        }

        private bool HasWebToken()
        {
            return IsUsableTokenFile(FindTokenFilePath());
        }

        private string FindTokenFilePath()
        {
            if (IsPortableConfigMode())
            {
                string p = Path.Combine(GetPortableCacheDir(), TokenFileName);
                return File.Exists(p) ? p : null;
            }
            string p1 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "spotify-player", TokenFileName);
            if (File.Exists(p1)) return p1;
            string p2 = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ncspot", "rspotify_token.json");
            if (File.Exists(p2) && !File.Exists(SignedOutMark)) return p2;
            return null;
        }

        private string ReadTokenFile(string path)
        {
            lock (tokenFileLock) return File.ReadAllText(path, Encoding.UTF8);
        }

        private bool TokenFileHolds(string path, string refreshToken)
        {
            if (!File.Exists(path)) return false;
            return SafeStr(new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(ReadTokenFile(path)), "refresh_token") == refreshToken;
        }

        // Saves a refreshed token. False if the login it belongs to is gone: somebody signed out or changed the account
        // during the request. Losing the new token would end the login, so a file that is in use is tried again.
        private bool ReplaceTokenFile(string path, string usedRefreshToken, string json)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    lock (tokenFileLock)
                    {
                        if (!TokenFileHolds(path, usedRefreshToken)) return false;
                        string tmpPath = path + ".tmp";
                        File.WriteAllText(tmpPath, json, new UTF8Encoding(false));
                        File.Copy(tmpPath, path, true);
                        try { File.Delete(tmpPath); } catch { }
                        return true;
                    }
                }
                catch (IOException)
                {
                    if (attempt == 5) throw;
                }
                System.Threading.Thread.Sleep(100);
            }
        }

        private string ReadAccessToken()
        {
            string tokenPath = FindTokenFilePath();
            if (string.IsNullOrEmpty(tokenPath)) return null;
            try
            {
                string json = ReadTokenFile(tokenPath);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(json);
                if (dict == null) return null;

                string expiresAtStr = SafeStr(dict, "expires_at");
                DateTime expiresAtUtc;
                if (!string.IsNullOrEmpty(expiresAtStr)
                    && DateTime.TryParse(expiresAtStr, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out expiresAtUtc))
                {
                    if (expiresAtUtc <= DateTime.UtcNow.AddSeconds(120))
                    {
                        string refreshed = RefreshWebApiToken(tokenPath, SafeStr(dict, "refresh_token"), SafeStr(dict, "scope"), null);
                        if (!string.IsNullOrEmpty(refreshed)) return refreshed;
                    }
                }

                string at = SafeStr(dict, "access_token");
                return string.IsNullOrEmpty(at) ? null : at;
            }
            catch
            {
                return null;
            }
        }

        private string RefreshWebApiToken(string tokenPath, string refreshToken, string existingScope, string rejectedToken)
        {
            if (string.IsNullOrEmpty(refreshToken) || string.IsNullOrEmpty(tokenPath)) return null;
            lock (tokenRefreshLock)
            {
                try
                {
                    // Re-check file in case another thread already refreshed it
                    if (File.Exists(tokenPath))
                    {
                        JavaScriptSerializer checkSer = new JavaScriptSerializer();
                        Dictionary<string, object> cur = checkSer.Deserialize<Dictionary<string, object>>(ReadTokenFile(tokenPath));
                        DateTime curExp;
                        if (cur != null && DateTime.TryParse(SafeStr(cur, "expires_at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out curExp))
                        {
                            if (curExp > DateTime.UtcNow.AddSeconds(120))
                            {
                                string curAt = SafeStr(cur, "access_token");
                                if (!string.IsNullOrEmpty(curAt) && curAt != rejectedToken) return curAt;
                            }
                            string curRt = SafeStr(cur, "refresh_token");
                            if (!string.IsNullOrEmpty(curRt)) refreshToken = curRt;
                        }
                    }

                    string formBody = "grant_type=refresh_token"
                        + "&refresh_token=" + Uri.EscapeDataString(refreshToken)
                        + "&client_id=" + Uri.EscapeDataString(WebApiClientId);
                    byte[] bodyBytes = Encoding.UTF8.GetBytes(formBody);

                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://accounts.spotify.com/api/token");
                    req.Method = "POST";
                    req.ContentType = "application/x-www-form-urlencoded";
                    req.ContentLength = bodyBytes.Length;
                    req.Timeout = 8000;
                    req.ReadWriteTimeout = 8000;
                    using (Stream st = req.GetRequestStream()) st.Write(bodyBytes, 0, bodyBytes.Length);

                    string respJson;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        respJson = sr.ReadToEnd();
                    }

                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> parsed = ser.Deserialize<Dictionary<string, object>>(respJson);
                    string newAccess = SafeStr(parsed, "access_token");
                    string newRefresh = SafeStr(parsed, "refresh_token");
                    string newScope = SafeStr(parsed, "scope");
                    if (string.IsNullOrEmpty(newRefresh)) newRefresh = refreshToken;
                    if (string.IsNullOrEmpty(newScope)) newScope = string.IsNullOrEmpty(existingScope) ? WebApiScopes : existingScope;
                    int expiresIn = 3600;
                    if (parsed != null && parsed.ContainsKey("expires_in") && parsed["expires_in"] != null)
                    {
                        try { expiresIn = Convert.ToInt32(parsed["expires_in"]); } catch { expiresIn = 3600; }
                    }
                    if (string.IsNullOrEmpty(newAccess)) return null;

                    Dictionary<string, object> tokenObj = new Dictionary<string, object>();
                    tokenObj["access_token"] = newAccess;
                    tokenObj["expires_in"] = expiresIn;
                    tokenObj["expires_at"] = DateTime.UtcNow.AddSeconds(expiresIn)
                        .ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture);
                    tokenObj["refresh_token"] = newRefresh;
                    tokenObj["scope"] = newScope;

                    if (!ReplaceTokenFile(tokenPath, refreshToken, ser.Serialize(tokenObj)))
                    {
                        DebugLog("Refreshed token dropped: signed out or another account meanwhile.");
                        return null;
                    }

                    DebugLog("Web API token refreshed successfully (expires_in=" + expiresIn + "s).");
                    return newAccess;
                }
                catch (Exception ex)
                {
                    int code;
                    string body = ReadWebExceptionDetails(ex as WebException, out code);
                    if (code == 400 && body.IndexOf("invalid_grant", StringComparison.OrdinalIgnoreCase) >= 0 && TokenFileHolds(tokenPath, refreshToken))
                    {
                        loginExpired = true; // Spotify ended this login: the button turns into "Login"
                    }
                    DebugLog("Web API token refresh failed: HTTP " + code + " " + ex.Message);
                    return null;
                }
            }
        }

        private string ForceRefreshWebApiToken(string rejectedToken)
        {
            string tokenPath = FindTokenFilePath();
            if (string.IsNullOrEmpty(tokenPath)) return null;
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(ReadTokenFile(tokenPath));
                if (dict == null) return null;
                return RefreshWebApiToken(tokenPath, SafeStr(dict, "refresh_token"), SafeStr(dict, "scope"), rejectedToken);
            }
            catch
            {
                return null;
            }
        }

        private static string ReadWebExceptionDetails(WebException wex, out int statusCode)
        {
            statusCode = 0;
            if (wex == null) return "";

            // The response body can only be read once, but callers up the stack need it again
            // (e.g. to recognise PREMIUM_REQUIRED), so the first reader stores it on the exception.
            string cached = wex.Data["SpotifyLiteBody"] as string;
            if (cached != null)
            {
                HttpWebResponse seen = wex.Response as HttpWebResponse;
                if (seen != null) { try { statusCode = (int)seen.StatusCode; } catch { } }
                return cached;
            }
            string details = ReadWebExceptionBody(wex, out statusCode);
            wex.Data["SpotifyLiteBody"] = details;
            return details;
        }

        private static string ReadWebExceptionBody(WebException wex, out int statusCode)
        {
            statusCode = 0;
            try
            {
                HttpWebResponse resp = wex.Response as HttpWebResponse;
                if (resp != null)
                {
                    statusCode = (int)resp.StatusCode;
                    using (Stream st = resp.GetResponseStream())
                    {
                        if (st != null)
                        {
                            using (StreamReader sr = new StreamReader(st, Encoding.UTF8))
                            {
                                string body = sr.ReadToEnd();
                                if (body.Length > 260) body = body.Substring(0, 260) + "...";
                                return body.Replace("\r", " ").Replace("\n", " ");
                            }
                        }
                    }
                }
            }
            catch { }
            return wex.Message;
        }

        private string ApiRequest(string method, string url, string jsonBody)
        {
            string direct = jsonBody == null ? AskEngine(method, url) : null;
            if (direct != null) return direct;
            try
            {
                return ApiRequestInternal(method, url, jsonBody, true);
            }
            catch (WebException wex)
            {
                // Spotify answers reads with a sporadic 5xx; one retry is enough. Never repeat writes.
                int code;
                ReadWebExceptionDetails(wex, out code);
                if (method != "GET" || code < 500) throw;
                System.Threading.Thread.Sleep(500);
                return ApiRequestInternal(method, url, jsonBody, true);
            }
        }

        private static JavaScriptSerializer NewSerializer()
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue; // a page of 100 tracks can exceed the 2 MB default
            return ser;
        }

        // Reads a paged Spotify list. onPage receives the raw entries and the running offset and
        // returns false to stop (e.g. because the user already opened another list).
        private void ForEachPage(string url, int pageSize, int maxItems, Func<IList, int, bool> onPage, int start = 0, Func<bool> stillWanted = null)
        {
            for (int offset = start; offset < maxItems; offset += pageSize)
            {
                string pageUrl = AppendQueryParam(AppendQueryParam(url, "limit", pageSize.ToString()), "offset", offset.ToString());
                string json = ApiRequestPatient("GET", pageUrl, null, stillWanted);
                if (string.IsNullOrEmpty(json)) return;
                Dictionary<string, object> root = NewSerializer().Deserialize<Dictionary<string, object>>(json);
                if (root != null && !root.ContainsKey("items") && root.ContainsKey("tracks"))
                {
                    root = root["tracks"] as Dictionary<string, object>; // search result wrapper
                }
                IList items = root != null && root.ContainsKey("items") ? root["items"] as IList : null;
                if (items == null || items.Count == 0) return;
                if (!onPage(items, offset)) return;
                if (string.IsNullOrEmpty(SafeStr(root, "next"))) return;
            }
        }

        // Playlist entries carry the song as "item" (new API) or "track" (old API).
        private static Dictionary<string, object> UnwrapTrack(object entry)
        {
            Dictionary<string, object> wrap = entry as Dictionary<string, object>;
            if (wrap == null) return null;
            Dictionary<string, object> tr = wrap.ContainsKey("item") ? wrap["item"] as Dictionary<string, object> : null;
            if (tr == null && wrap.ContainsKey("track")) tr = wrap["track"] as Dictionary<string, object>;
            return tr;
        }

        // While music runs on another device, the overlay shows that device's song, so pause, skip,
        // seek and shuffle must act there as well instead of on the idle PC.
        private string GetControlDeviceId()
        {
            if (otherDevicePlaying) return "";
            string chosen = chosenDeviceId;
            return chosen != "" ? chosen : EnsureSpotifyLiteDeviceId(false, false);
        }

        private string ApiRequestInternal(string method, string url, string jsonBody, bool allowAuthRetry)
        {
            string token = ReadAccessToken();
            if (string.IsNullOrEmpty(token)) return null;

            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate; // lists arrive much smaller
            req.Headers.Add("Authorization", "Bearer " + token);
            req.Timeout = 6000;
            req.ReadWriteTimeout = 8000; // default 5 minutes: a stalled answer would stop all polling that long

            if (jsonBody != null)
            {
                byte[] data = Encoding.UTF8.GetBytes(jsonBody);
                req.ContentType = "application/json";
                req.ContentLength = data.Length;
                using (Stream st = req.GetRequestStream()) st.Write(data, 0, data.Length);
            }
            else if (method == "POST" || method == "PUT")
            {
                req.ContentLength = 0;
            }

            try
            {
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    return sr.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                int code = 0;
                int retryAfterSecs = 0;
                HttpWebResponse errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    code = (int)errResp.StatusCode;
                    if (code == 429)
                    {
                        string ra = errResp.Headers["Retry-After"];
                        if (!int.TryParse(ra, out retryAfterSecs)) retryAfterSecs = 3;
                        retryAfterSecs = Math.Max(1, retryAfterSecs);
                        rateLimitUntilUtc = DateTime.UtcNow.AddSeconds(retryAfterSecs);
                    }
                }

                string details = ReadWebExceptionDetails(wex, out code);
                if (code == 401 && allowAuthRetry)
                {
                    DebugLog("API 401 on " + method + " " + url + " -> attempting token refresh.");
                    string newTok = ForceRefreshWebApiToken(token);
                    if (!string.IsNullOrEmpty(newTok))
                    {
                        return ApiRequestInternal(method, url, jsonBody, false);
                    }
                }

                if (code == 429)
                {
                    DebugLog("API 429 rate-limit on " + method + " " + url + " (Retry-After=" + retryAfterSecs + "s): " + details);
                }
                else
                {
                    DebugLog("API error HTTP " + code + " on " + method + " " + url + ": " + details);
                }
                throw;
            }
        }

        private string AppendQueryParam(string url, string key, string value)
        {
            if (string.IsNullOrEmpty(value)) return url;
            string sep = url.IndexOf('?') >= 0 ? "&" : "?";
            return url + sep + key + "=" + Uri.EscapeDataString(value);
        }

        private string EnsureSpotifyLiteDeviceId(bool transferIfInactive, bool forceRefresh)
        {
            if (!forceRefresh)
            {
                lock (deviceLock)
                {
                    if (EngineAnswers && !string.IsNullOrEmpty(cachedSpotifyLiteDeviceId)) return cachedSpotifyLiteDeviceId;
                    if (!string.IsNullOrEmpty(cachedSpotifyLiteDeviceId)
                        && (DateTime.UtcNow - lastDeviceQueryUtc).TotalSeconds < 12
                        && (!transferIfInactive || cachedSpotifyLiteActive))
                    {
                        return cachedSpotifyLiteDeviceId;
                    }
                }
            }

            JavaScriptSerializer ser = new JavaScriptSerializer();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                // Asking during a pause only gets another refusal. A command must not come too late, a start may wait.
                double pauseMs = (rateLimitUntilUtc - DateTime.UtcNow).TotalMilliseconds;
                if (pauseMs > (transferIfInactive || forceRefresh ? LongestPauseMs : 15000)) break;
                if (pauseMs > 0) System.Threading.Thread.Sleep((int)pauseMs + 300);
                try
                {
                    string devJson = ApiRequest("GET", "https://api.spotify.com/v1/me/player/devices", null);
                    if (!string.IsNullOrEmpty(devJson))
                    {
                        Dictionary<string, object> dRoot = ser.Deserialize<Dictionary<string, object>>(devJson);
                        IList devs = dRoot != null && dRoot.ContainsKey("devices") ? dRoot["devices"] as IList : null;
                        if (devs != null)
                        {
                            string foundId = "";
                            bool foundActive = false;
                            int foundVol = -1;
                            for (int i = 0; i < devs.Count; i++)
                            {
                                Dictionary<string, object> d = devs[i] as Dictionary<string, object>;
                                if (d == null) continue;
                                string dName = SafeStr(d, "name");
                                if (IsThisPc(dName))
                                {
                                    foundId = SafeStr(d, "id");
                                    foundActive = d.ContainsKey("is_active") && d["is_active"] is bool && (bool)d["is_active"];
                                    if (d.ContainsKey("volume_percent") && d["volume_percent"] != null)
                                    {
                                        try { foundVol = Convert.ToInt32(d["volume_percent"]); } catch { foundVol = -1; }
                                    }
                                    break;
                                }
                            }

                            if (!string.IsNullOrEmpty(foundId))
                            {
                                lock (deviceLock)
                                {
                                    cachedSpotifyLiteDeviceId = foundId;
                                    cachedSpotifyLiteActive = foundActive;
                                    lastDeviceQueryUtc = DateTime.UtcNow;
                                }

                                if (transferIfInactive && !foundActive)
                                {
                                    DebugLog("Transferring playback to Spotify Lite device (" + foundId + ", devices=" + devs.Count + ").");
                                    try
                                    {
                                        Dictionary<string, object> tp = new Dictionary<string, object>();
                                        tp["device_ids"] = new string[] { foundId };
                                        tp["play"] = false;
                                        ApiRequest("PUT", "https://api.spotify.com/v1/me/player", ser.Serialize(tp));
                                        System.Threading.Thread.Sleep(250);
                                        lock (deviceLock) { cachedSpotifyLiteActive = true; }
                                    }
                                    catch (Exception tex)
                                    {
                                        DebugLog("Transfer playback failed: " + tex.Message);
                                    }
                                }

                                if (foundVol == 0 && !isMuted)
                                {
                                    DebugLog("Spotify Lite Connect volume was 0% -> restoring to 80%.");
                                    try
                                    {
                                        ApiRequest("PUT", AppendQueryParam("https://api.spotify.com/v1/me/player/volume?volume_percent=80", "device_id", foundId), null);
                                    }
                                    catch { }
                                }

                                return foundId;
                            }
                            else
                            {
                                DebugLog("Spotify Lite not in /devices (attempt " + (attempt + 1) + "/3, total devices=" + devs.Count + ").");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    DebugLog("Device lookup failed (attempt " + (attempt + 1) + "): " + ex.Message);
                }

                if (attempt == 0 && !IsSpotifyPlayerRunning() && HasCompleteLogin())
                {
                    SafeUi(delegate { EnsureHiddenBackendRunning(); });
                }
                if (attempt < 2) System.Threading.Thread.Sleep(750);
            }

            lock (deviceLock)
            {
                return cachedSpotifyLiteDeviceId;
            }
        }

        private void EnsureConnectVolumeAudibleAsync()
        {
            Task.Run(delegate
            {
                try
                {
                    string devId = EnsureSpotifyLiteDeviceId(false, false);
                    if (string.IsNullOrEmpty(devId)) return;
                    string json = ApiRequest("GET", "https://api.spotify.com/v1/me/player", null);
                    if (string.IsNullOrEmpty(json)) return;
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
                    Dictionary<string, object> dev = root != null && root.ContainsKey("device") ? root["device"] as Dictionary<string, object> : null;
                    if (dev != null && dev.ContainsKey("volume_percent") && dev["volume_percent"] != null)
                    {
                        int vp = Convert.ToInt32(dev["volume_percent"]);
                        if (vp < 40)
                        {
                            DebugLog("Spotify Connect device volume low (" + vp + "%) -> setting to 85% so WASAPI slider controls cleanly.");
                            ApiRequest("PUT", AppendQueryParam("https://api.spotify.com/v1/me/player/volume?volume_percent=85", "device_id", devId), null);
                        }
                    }
                }
                catch { }
            });
        }

        private void CheckAccountTierAsync()
        {
            if (accountTierChecked || DateTime.UtcNow < accountRetryUtc) return;
            accountTierChecked = true;
            accountRetryUtc = DateTime.UtcNow.AddSeconds(30);
            int account = accountGeneration;
            Task.Run(delegate
            {
                bool answered = false;
                try
                {
                    string json = ApiRequest("GET", "https://api.spotify.com/v1/me", null);
                    if (string.IsNullOrEmpty(json))
                    {
                        if (account == accountGeneration) accountTierChecked = false; // a later poll asks again
                        return;
                    }
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
                    if (root == null || account != accountGeneration) return;
                    answered = true;
                    string product = SafeStr(root, "product");
                    string country = SafeStr(root, "country");
                    userId = SafeStr(root, "id");
                    accountProduct = product;
                    DebugLog("Account check: product=" + product + " | country=" + country);

                    if (!string.IsNullOrEmpty(product) && !string.Equals(product, "premium", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeUi(delegate
                        {
                            lblFooterStatus.Text = Lang.T("Dafür braucht es Spotify Premium (", "Spotify Premium is required (") + product + ")";
                            if (!nonPremiumWarned)
                            {
                                nonPremiumWarned = true;
                                Tell(Lang.T("Spotify Premium fehlt", "Spotify Premium is missing"),
                                    Lang.T("Dein Spotify-Konto hat kein Premium (Tarif: ", "Your Spotify account has no Premium (plan: ") + product + ").\n\n"
                                    + Lang.T("Spotify erlaubt das Abspielen in Spotify Lite nur mit Premium. Du kannst die normale Spotify-App öffnen und dort Musik hören. Play, Pause und Weiter gehen dann auch von hier aus.", "Spotify allows playing in Spotify Lite with Premium only. You can open the normal Spotify app and listen there. Play, pause and next then also work from here."));
                            }
                        });
                    }
                }
                catch (Exception ex)
                {
                    DebugLog("Account tier check failed: " + ex.Message);
                    int code;
                    ReadWebExceptionDetails(ex as WebException, out code);
                    answered = code >= 400 && code < 500 && code != 401 && code != 429; // a clear no
                }
                // E.g. no network yet right after Windows has started: a later poll asks again
                if (!answered && account == accountGeneration) accountTierChecked = false;
            });
        }

        private volatile string accountProduct = "";

        private static readonly string RefusedFooter = Lang.T("Spotify gibt Songs für dieses Konto nicht frei", "Spotify does not release songs for this account");
        private static readonly string BusyFooter = Lang.T("Spotify hatte kurz einen Aussetzer", "Spotify had a short hiccup");

        // Names the reason found in the engine log instead of listing every possible one
        private static string ExplainSkipping(string[] log, string product, out string footer)
        {
            bool refused = false, busy = false, timeout = false, isExplicit = false;
            for (int i = 0; i < log.Length; i++)
            {
                // "0 2" is a short failure of the service that passes by itself; "0 1" is a no for this account
                bool isBusy = log[i].IndexOf("error audio key 0 2", StringComparison.OrdinalIgnoreCase) >= 0;
                busy |= isBusy;
                refused |= !isBusy && log[i].IndexOf("error audio key", StringComparison.OrdinalIgnoreCase) >= 0;
                timeout |= log[i].IndexOf("key response timeout", StringComparison.OrdinalIgnoreCase) >= 0;
                isExplicit |= log[i].IndexOf("which client setting forbids", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            if (refused)
            {
                footer = RefusedFooter;
                bool premium = string.Equals(product, "premium", StringComparison.OrdinalIgnoreCase);
                return Lang.T("Spotify gibt die Songs für dieses Konto nicht zum Abspielen frei. Darum werden sie ohne Ton übersprungen.\n\n", "Spotify does not release the songs for this account. That is why they are skipped without sound.\n\n")
                    + (product == "" ? "" : Lang.T("Tarif dieses Kontos: ", "Plan of this account: ") + product + "\n\n")
                    + (premium || product == "" // not known yet
                        ? Lang.T("Spotify lässt den eingebauten Player nur noch für einen Teil der Konten zu. Es gibt eine Lösung, mit der du trotzdem Musik hörst.", "Spotify allows the built-in player for some accounts only. There is a way to hear music anyway.")
                        : Lang.T("Zum Abspielen braucht das Konto Spotify Premium.", "Playing music requires Spotify Premium."));
            }
            if (busy)
            {
                footer = BusyFooter;
                return "";
            }
            if (timeout)
            {
                footer = Lang.T("Keine Antwort von Spotify, bitte Verbindung prüfen", "No answer from Spotify, check the connection");
                return Lang.T("Spotify hat nicht rechtzeitig geantwortet, darum werden Songs ohne Ton übersprungen. Meist blockiert etwas im Netzwerk die Verbindung.\n\n", "Spotify did not answer in time, so songs are skipped without sound. Usually something in the network blocks the connection.\n\n")
                    + Lang.T("Zum Prüfen:\n1. VPN, Tailscale mit Exit Node, AdGuard oder Pi-hole kurz ausschalten.\n", "Please check:\n1. Turn off VPN, Tailscale with an exit node, AdGuard or Pi-hole for a moment.\n")
                    + Lang.T("2. Firewall: spotify_player.exe erlauben.\n3. Danach über die drei Punkte den Player neu starten.", "2. Firewall: allow spotify_player.exe.\n3. Then restart the player from the three dots menu.");
            }
            if (isExplicit)
            {
                footer = Lang.T("Konto-Filter überspringt explizite Songs", "Account filter skips explicit songs");
                return Lang.T("Songs mit dem Hinweis \"Explicit\" sind in diesem Spotify-Konto gesperrt und werden darum übersprungen.\n\n", "Songs marked \"Explicit\" are blocked in this Spotify account and are therefore skipped.\n\n")
                    + Lang.T("Lösung: In der offiziellen Spotify-App unter Einstellungen die Wiedergabe expliziter Inhalte erlauben. Bei einem Family-Konto kann das der Inhaber festlegen.", "Solution: allow explicit content in the settings of the official Spotify app. In a Family plan the owner may decide this.");
            }
            footer = Lang.T("Kein Ton, Grund im Fehlerprotokoll", "No sound, see the error log");
            return Lang.T("Songs lassen sich nicht laden und werden darum ohne Ton übersprungen.\n\n", "Songs cannot be loaded and are therefore skipped without sound.\n\n")
                + Lang.T("Zum Prüfen:\n1. Internetverbindung, VPN und Werbeblocker (*.spotify.com zulassen).\n", "Please check:\n1. Internet connection, VPN and ad blocker (allow *.spotify.com).\n")
                + Lang.T("2. Über die drei Punkte den Player neu starten und einen anderen Song versuchen.\n", "2. Restart the player from the three dots menu and try another song.\n")
                + Lang.T("3. Bleibt es so, steht der genaue Grund im Fehlerprotokoll.", "3. If it stays that way, the error log names the exact reason.");
        }

        // --- Spotify refuses the songs for the built-in player ---
        // It would run through the whole playlist without a sound. Where Soloist has been set up it takes over by itself,
        // otherwise the music pauses and the help explains what to do.
        private DateTime refusalHandledUtc = DateTime.MinValue;
        private MediaItem lastStarted = null;
        private DateTime lastStartedUtc = DateTime.MinValue;

        // How many songs were refused in the last minute and since the last time something was done about it
        private static int CountRefusals(string[] log, DateTime handledUtc)
        {
            DateTime from = DateTime.UtcNow.AddSeconds(-60);
            int count = 0;
            foreach (string line in NewerLines(log, handledUtc > from ? handledUtc : from))
            {
                if (line.IndexOf("error audio key 0 1", StringComparison.OrdinalIgnoreCase) >= 0) count++;
            }
            return count;
        }

        // Each line of the engine log starts with its time; lines without one belong to the line before
        private static string[] NewerLines(string[] log, DateTime fromUtc)
        {
            for (int i = 0; i < log.Length; i++)
            {
                DateTime at;
                int space = log[i].IndexOf(' ');
                if (space < 0 || !DateTime.TryParse(log[i].Substring(0, space), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out at) || at <= fromUtc) continue;
                string[] newer = new string[log.Length - i];
                Array.Copy(log, i, newer, 0, newer.Length);
                return newer;
            }
            return new string[0];
        }
        private void PauseSkipping()
        {
            DebugLog("Songs are refused: music paused instead of skipping on.");
            autoplayGeneration++; // nothing that is still on its way may start it again
            try
            {
                string own = EnsureSpotifyLiteDeviceId(false, false);
                if (own != "") ApiRequestPatient("PUT", AppendQueryParam("https://api.spotify.com/v1/me/player/pause", "device_id", own), null); // never another device
            }
            catch (Exception ex)
            {
                DebugLog("Pause after refusal: " + ex.Message);
                SafeUi(delegate { if (!useSoloist && !engineBusy) { StopBackend(); EnsureHiddenBackendRunning(); } }); // a fresh player is silent
            }
            SafeUi(delegate { ShowPlaying(false); });
        }

        private int soloistRefusedAccount = -1;
        private DateTime soloistRefusedUtc = DateTime.MinValue;
        private DateTime appTriedUtc = DateTime.MinValue;

        // Background thread. If the normal Spotify app is open on this PC, the song plays there without any question.
        private bool UseOpenSpotifyApp()
        {
            int account = accountGeneration, gen = switchGen;
            try
            {
                List<PlayDevice> found = ReadDevices(ApiRequestPatient("GET", "https://api.spotify.com/v1/me/player/devices", null));
                PlayDevice app = found.Find(IsSpotifyApp);
                if (app == null || account != accountGeneration || gen != switchGen) return false;
                DebugLog("Songs are refused: the Spotify app on this PC is open and takes over.");
                SafeUi(delegate
                {
                    if (account != accountGeneration || gen != switchGen) return;
                    switchGen++;
                    knownDevices = found;
                    chosenDeviceId = app.Id;
                    chosenDeviceUtc = DateTime.UtcNow;
                    ShowStatus(Lang.T("Spielt jetzt über die Spotify-App", "Now playing through the Spotify app"));
                    PlayAgainAfterRefusal();
                });
                return true;
            }
            catch (Exception ex)
            {
                DebugLog("Looking for the Spotify app: " + ex.Message);
                return false;
            }
        }

        private static bool IsSpotifyApp(PlayDevice d) { return !d.ThisPc && d.Usable && IsNameOfThisPc(d.Name); }

        // The Spotify app uses the name of the computer; MachineName is cut after 15 characters
        private static bool IsNameOfThisPc(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (string.Equals(name, Environment.MachineName, StringComparison.OrdinalIgnoreCase)) return true;
            try { return string.Equals(name, Dns.GetHostName(), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        private void PlayAgainAfterRefusal()
        {
            SafeUi(delegate
            {
                MediaItem item = lastStarted;
                if (item == null || (DateTime.UtcNow - lastStartedUtc).TotalMinutes > 10)
                {
                    if (string.IsNullOrEmpty(currentTrackUri)) return;
                    item = new MediaItem();
                    item.Title = lblTrack.Text;
                    item.Uri = currentTrackUri;
                    item.ContextUri = playingContextUri ?? "";
                }
                PlayTrackAsync(item);
            });
        }

        private void CheckBackendLogForAudioErrors(bool triggeredByRapidSkip)
        {
            if (useSoloist && triggeredByRapidSkip && !engineBusy && !pairingCheck)
                SafeUi(delegate { ShowStatus(Lang.T("Kein Ton, Grund im Fehlerprotokoll", "No sound, see the error log")); });
            if (useSoloist || engineBusy || pairingCheck) return; // the log belongs to the standard engine
            if (chosenDeviceId != "" || otherDevicePlaying) return; // nor to music on another device
            if (!triggeredByRapidSkip && (DateTime.UtcNow - lastBackendLogCheckUtc).TotalSeconds < 6) return;
            lastBackendLogCheckUtc = DateTime.UtcNow;

            try
            {
                string logPath = GetLatestBackendLogPath();
                if (string.IsNullOrEmpty(logPath)) return;
                DateTime from = DateTime.UtcNow.AddMinutes(-2); // older trouble is over
                if (refusalHandledUtc > from) from = refusalHandledUtc;
                string[] tail = NewerLines(ReadTailLinesShared(logPath, 40), from);
                if (tail.Length == 0) return;

                string foundKeyErr = "";
                string foundAudioErr = "";
                int symphoniaCount = 0;

                for (int i = tail.Length - 1; i >= 0; i--)
                {
                    string line = tail[i];
                    if (line.IndexOf("Audio key", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("audio key", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("Unable to load key", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("Symphonia Decoder Error", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("Skipping to next track", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        symphoniaCount++;
                        if (string.IsNullOrEmpty(foundKeyErr)) foundKeyErr = line;
                    }
                    else if (line.IndexOf("StreamError", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("DefaultStreamConfigError", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("No audio device", StringComparison.OrdinalIgnoreCase) >= 0
                        || line.IndexOf("failed to open audio", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (string.IsNullOrEmpty(foundAudioErr)) foundAudioErr = line;
                    }
                }

                string detected = !string.IsNullOrEmpty(foundKeyErr) ? foundKeyErr : foundAudioErr;
                if (string.IsNullOrEmpty(detected)) return; // fast manual skipping is not an audio error
                bool refused = CountRefusals(tail, refusalHandledUtc) >= 2;
                if (!refused && !triggeredByRapidSkip && symphoniaCount < 4 && string.IsNullOrEmpty(foundAudioErr)) return;

                if (!string.IsNullOrEmpty(detected) && detected != lastReportedBackendError)
                {
                    lastReportedBackendError = detected;
                    DebugLog("AUDIO DIAGNOSTIC DETECTED (rapidSkip=" + triggeredByRapidSkip + "): " + detected);
                }
                if (refused)
                {
                    refusalHandledUtc = DateTime.UtcNow;
                    int account = accountGeneration;
                    // A Soloist of another account is not tried again with every song
                    if (soloistRefusedAccount != accountGeneration || (DateTime.UtcNow - soloistRefusedUtc).TotalMinutes > 15)
                    {
                        if (BringSoloistBack())
                        {
                            PlayAgainAfterRefusal();
                            return;
                        }
                        soloistRefusedAccount = account;
                        soloistRefusedUtc = DateTime.UtcNow;
                    }
                    if (account != accountGeneration) return; // signed out meanwhile
                    if ((DateTime.UtcNow - appTriedUtc).TotalMinutes > 2) // when the app does not take the song, explain it instead of trying again and again
                    {
                        if (UseOpenSpotifyApp())
                        {
                            appTriedUtc = DateTime.UtcNow;
                            return;
                        }
                    }
                    PauseSkipping();
                }
                string footer;
                string keyHint = ExplainSkipping(tail, accountProduct, out footer);
                if (!string.IsNullOrEmpty(foundAudioErr)) footer = Lang.T("Kein Ton, Grund im Fehlerprotokoll", "No sound, see the error log");

                SafeUi(delegate
                {
                    if (refused) ShowStatus(footer); // also in the closed widget: the music has just stopped
                    lblFooterStatus.Text = footer;
                    if (footer == BusyFooter) return; // passes by itself, not worth a window
                    if (!audioErrorDialogShown)
                    {
                        audioErrorDialogShown = true;
                        string hint;
                        if (!string.IsNullOrEmpty(foundAudioErr))
                        {
                            hint = Lang.T("Das Audiogerät von Windows lässt sich nicht öffnen.\n\n", "The Windows audio device cannot be opened.\n\n")
                                + Lang.T("Lösung:\n", "Solution:\n")
                                + Lang.T("1. In den Sound-Einstellungen von Windows beim Ausgabegerät 16 Bit und 44100 oder 48000 Hz wählen.\n", "1. In the Windows sound settings, set the output device to 16 bit and 44100 or 48000 Hz.\n")
                                + Lang.T("2. Danach über die drei Punkte den Player neu starten.", "2. Then restart the player from the three dots menu.");
                        }
                        else
                        {
                            hint = keyHint;
                        }
                        if (footer == RefusedFooter && (accountProduct == "premium" || accountProduct == ""))
                        {
                            if (Ask(Lang.T("Kein Ton", "No sound"), hint + Lang.T("\n\nHilfe dazu jetzt öffnen? (später jederzeit über die drei Punkte)", "\n\nYou can open the help any time from the three dots menu."), Lang.T("Hilfe öffnen", "Open help"), Lang.T("Später", "Later"))) ShowSoloistDialog();
                            return;
                        }
                        hint += Lang.T("\n\nDas Fehlerprotokoll findest du jederzeit über die drei Punkte.", "\n\nYou can open the error log any time from the three dots menu.");
                        if (Ask(Lang.T("Kein Ton", "No sound"), hint, Lang.T("Fehlerprotokoll öffnen", "Open error log"), Lang.T("Schliessen", "Close"))) OpenDebugLog();
                    }
                });
            }
            catch { }
        }

        private void SafeUi(Action action)
        {
            if (this.IsDisposed || !this.IsHandleCreated) return;
            try { this.BeginInvoke(action); } catch { }
        }

        private volatile bool controlPending = false;
        private DateTime manualSkipUtc = DateTime.MinValue;

        // A click shows at once. Until Spotify confirms it, answers with the state before are ignored.
        private string clickedUri = "";                              // UI thread
        private DateTime clickedUntilUtc = DateTime.MinValue;
        private volatile bool pressedPlay = false;
        private DateTime pressedUntilUtc = DateTime.MinValue;
        private int pressGen = 0;
        private readonly object pressLock = new object();

        private void ShowPlaying(bool playing)
        {
            if (!playing && isPlaying) lastProgressMs += (int)(DateTime.UtcNow - lastProgressUtc).TotalMilliseconds;
            if (playing) Equalizer.Wake();
            lastProgressUtc = DateTime.UtcNow;
            isPlaying = playing;
            btnPlay.Glyph = playing ? "⏸" : "▶";
            btnPlay.Invalidate();
            if (isExpanded) MarkRunning(playing);
            UpdateMediaKeys();
            FollowLyrics();
        }

        private void ShowClickedSong(MediaItem item)
        {
            if (string.IsNullOrEmpty(item.Uri)) return;
            clickedUri = item.Uri;
            clickedUntilUtc = DateTime.UtcNow.AddSeconds(20); // shortened as soon as the start is through
            pressedUntilUtc = DateTime.MinValue;
            lock (autoplayLock) { userQueued.Remove(item.Uri); }
            currentTrackUri = item.Uri;
            lastProgressMs = 0;
            if (!string.IsNullOrEmpty(item.Title)) lblTrack.Text = item.Title;
            if (!string.IsNullOrEmpty(item.Subtitle)) lblArtist.Text = item.Subtitle;
            lblTimeCur.Text = FormatMs(0);
            SetProgress(0f);
            ShowPlaying(true);
        }

        private void ForgetClickedSong()
        {
            clickedUri = "";
            clickedUntilUtc = DateTime.MinValue;
            PollNowPlayingAsync();
        }

        private void ApiControlAsync(string method, string url, byte fallbackKey)
        {
            // Spotify is holding back requests and one press is already waiting: do not pile up more of them
            if (controlPending && DateTime.UtcNow < rateLimitUntilUtc) { ShowStatus(Lang.T("Einen Moment, gleich geht es weiter", "Just a moment")); return; }
            if (wantedNext != null && url.EndsWith("/next", StringComparison.Ordinal))
            {
                EndSongRepeat();
                if (!wantedMoving) SkipToWanted();
                return;
            }
            controlPending = true;
            if (method == "POST") EndSongRepeat(); // skipped by hand
            if (method == "POST") skippedBackUtc = url.EndsWith("/previous", StringComparison.Ordinal) ? DateTime.UtcNow : DateTime.MinValue;
            string uriBefore = currentTrackUri;
            bool isPlay = url.IndexOf("/player/play", StringComparison.OrdinalIgnoreCase) >= 0;
            int press = method == "PUT" ? ++pressGen : 0;
            if (method == "PUT")
            {
                pressedPlay = isPlay;
                pressedUntilUtc = DateTime.UtcNow.AddSeconds(20);
                if (currentTrackUri != "") ShowPlaying(isPlay);
            }
            Task.Run(delegate
            {
                bool locked = false;
                try
                {
                    if (method == "POST") WaitForQuickStart();
                    else
                    {
                        System.Threading.Monitor.Enter(pressLock, ref locked);
                        if (press != pressGen) return; // pressed again meanwhile, only the last press counts
                    }
                    string devId = isPlay ? GetStartDeviceId() : GetControlDeviceId();
                    string targetUrl = AppendQueryParam(url, "device_id", devId);
                    if (method == "POST")
                    {
                        // next / previous: a manual skip, not a playback fault
                        rapidSkipCount = 0;
                        lastObservedTrackUri = "";
                        manualSkipUtc = DateTime.UtcNow;
                        if (url.EndsWith("/next", StringComparison.Ordinal) && (!otherDevicePlaying || chosenDeviceId != "")) QueuePendingAutoplay();
                    }
                    try
                    {
                        ApiRequestPatient(method, targetUrl, null);
                    }
                    catch (WebException wex)
                    {
                        int code;
                        ReadWebExceptionDetails(wex, out code);
                        if (code == 404)
                        {
                            chosenDeviceId = ""; // the picked device is gone
                            devId = EnsureSpotifyLiteDeviceId(true, true);
                            targetUrl = AppendQueryParam(url, "device_id", devId);
                            ApiRequest(method, targetUrl, null);
                        }
                        else
                        {
                            throw;
                        }
                    }

                    if (isPlay && !isMuted && volSlider.Value > 0.01f)
                    {
                        AudioMixerHelper.SetAppVolume(VolumeProcess, volSlider.Value);
                    }

                    // Spotify reports the change a little late: ask again soon instead of showing the old song for seconds
                    controlPending = false;
                    if (locked)
                    {
                        if (press == pressGen) pressedUntilUtc = DateTime.UtcNow.AddSeconds(2);
                        locked = false;
                        System.Threading.Monitor.Exit(pressLock);
                    }
                    if (skippedBackUtc != DateTime.MinValue) skippedBackUtc = DateTime.UtcNow;
                    int[] waits = new int[] { 220, 450, 700, 1000 };
                    for (int i = 0; i < waits.Length; i++)
                    {
                        System.Threading.Thread.Sleep(waits[i]);
                        if (method == "POST" ? currentTrackUri != uriBefore : pressedUntilUtc == DateTime.MinValue) break;
                        SafeUi(delegate { PollNowPlayingAsync(); });
                    }
                }
                catch (Exception ex)
                {
                    DebugLog("ApiControlAsync fallback media key (" + url + "): " + ex.Message);
                    // Soloist does not listen to media keys, they would only reach other programs
                    if (useSoloist) SafeUi(delegate { ShowStatus(Lang.T("Spotify antwortet gerade nicht", "Spotify is not answering right now")); });
                    else SendMediaKey(fallbackKey);
                    if (press != 0 && press == pressGen) pressedUntilUtc = DateTime.MinValue;
                    SafeUi(delegate { PollNowPlayingAsync(); });
                }
                finally
                {
                    if (locked) System.Threading.Monitor.Exit(pressLock);
                    controlPending = false;
                }
            });
        }

        private readonly object seekLock = new object();
        private volatile int seekGen = 0;  // UI thread counts
        private int seeksOpen = 0;         // not answered yet

        // One after the other, and only the newest: otherwise a slow older jump could arrive last and win
        private void SeekToAsync(int positionMs)
        {
            int gen = ++seekGen;
            string uri = currentTrackUri;
            System.Threading.Interlocked.Increment(ref seeksOpen);
            Task.Run(delegate
            {
                try
                {
                    lock (seekLock)
                    {
                        if (gen != seekGen || uri != currentTrackUri) return;
                        string devId = GetControlDeviceId();
                        string url = AppendQueryParam("https://api.spotify.com/v1/me/player/seek?position_ms=" + positionMs, "device_id", devId);
                        ApiRequestPatient("PUT", url, null);
                    }
                }
                catch (Exception ex)
                {
                    DebugLog("SeekToAsync failed: " + ex.Message);
                }
                finally { System.Threading.Interlocked.Decrement(ref seeksOpen); }
            });
        }

        private void ToggleShuffleAsync()
        {
            if (shuffleBlocked) { ShowStatus(Lang.T("Bei diesem Song nicht möglich", "Not possible with this song")); return; }
            bool nextState = !isShuffle;
            isShuffle = nextState;
            btnShuffle.IsActive = nextState;
            btnShuffle.Invalidate();
            Task.Run(delegate
            {
                try
                {
                    string devId = GetControlDeviceId();
                    string url = AppendQueryParam("https://api.spotify.com/v1/me/player/shuffle?state=" + (nextState ? "true" : "false"), "device_id", devId);
                    ApiRequestPatient("PUT", url, null);
                }
                catch (Exception ex)
                {
                    SafeUi(delegate { isShuffle = btnShuffle.IsActive = !nextState; btnShuffle.Invalidate(); ShowStatus(Lang.T("Reihenfolge nicht geändert", "Shuffle not changed")); });
                    DebugLog("ToggleShuffleAsync failed: " + ex.Message);
                }
            });
        }

        private void ToggleMute()
        {
            lastVolWrite = DateTime.UtcNow;
            if (isMuted)
            {
                isMuted = false;
                volSlider.SetValue(lastNonMuteVol > 0.01f ? lastNonMuteVol : 0.7f);
                ApplyVolume(volSlider.Value);
                EnsureConnectVolumeAudibleAsync();
            }
            else
            {
                lastNonMuteVol = volSlider.Value > 0.01f ? volSlider.Value : 0.7f;
                isMuted = true;
                volSlider.SetValue(0f);
                ApplyVolume(0f);
            }
            btnMute.Glyph = isMuted ? "🔇" : (volSlider.Value < 0.45f ? "🔉" : "🔊");
            btnMute.Invalidate();
        }

        // Waits out a rate limit, unless something newer was started meanwhile (false)
        private bool StartPlayback(string url, string body, int gen, MediaItem item = null)
        {
            for (int attempt = 1; ; attempt++)
            {
                if (gen != autoplayGeneration) return false;
                try
                {
                    ApiRequest("PUT", url, body);
                    return true;
                }
                catch (WebException wex)
                {
                    int code;
                    ReadWebExceptionDetails(wex, out code);
                    double waitMs = (rateLimitUntilUtc - DateTime.UtcNow).TotalMilliseconds;
                    if (code == 429 && item != null && gen == autoplayGeneration && QuickStart(item, url, body, gen)) return true;
                    if (code != 429 || waitMs > LongestPauseMs || attempt == 5) throw;
                    System.Threading.Thread.Sleep((int)Math.Max(0, waitMs) + 300);
                }
            }
        }

        // Spotify is holding back Web API requests. Soloist can start a single song without them, so the music begins at
        // once; its playlist or album follows as soon as Spotify answers again.
        private volatile int quickGen = -1;

        private void WaitForQuickStart()
        {
            for (int i = 0; i < 60 && quickGen == autoplayGeneration; i++) System.Threading.Thread.Sleep(200);
        }

        private bool QuickStart(MediaItem item, string url, string body, int gen)
        {
            SoloistLink l = engineLink;
            if (!EngineAnswers || string.IsNullOrEmpty(item.Uri) || !item.Uri.StartsWith("spotify:track:", StringComparison.Ordinal)) return false;
            if (url.IndexOf("device_id=" + Uri.EscapeDataString(cachedSpotifyLiteDeviceId), StringComparison.Ordinal) < 0) return false;
            if (!l.Command("play", "uri", item.Uri)) return false;
            DebugLog("Started directly while Spotify holds back requests, the list follows.");
            if (string.IsNullOrEmpty(item.ContextUri)) return true;
            quickGen = gen;
            Task.Run(delegate
            {
                try
                {
                    System.Threading.Thread.Sleep(1200);
                    string song = l.SongUri; // can be another edition of the same song
                    for (int tries = 0; tries < 6; )
                    {
                        double waitMs = (rateLimitUntilUtc - DateTime.UtcNow).TotalMilliseconds;
                        if (waitMs > 0) System.Threading.Thread.Sleep((int)waitMs + 200);
                        if (gen != autoplayGeneration || !l.Active || l.SongUri != song) return;
                        if (!l.Playing) { System.Threading.Thread.Sleep(400); continue; } // continuing would undo the pause
                        Dictionary<string, object> full = NewSerializer().Deserialize<Dictionary<string, object>>(body);
                        full["position_ms"] = l.PositionMs + 120;
                        tries++;
                        try { ApiRequest("PUT", url, NewSerializer().Serialize(full)); return; }
                        catch (WebException wex)
                        {
                            int code;
                            ReadWebExceptionDetails(wex, out code);
                            if (code != 429) return;
                        }
                    }
                }
                catch (Exception ex) { DebugLog("List after a direct start: " + ex.Message); }
                finally { if (quickGen == gen) quickGen = -1; }
            });
            return true;
        }

        private void PlayTrackAsync(MediaItem item)
        {
            lblFooterStatus.Text = Lang.T("Starte: ", "Starting: ") + item.Title;
            skippedBackUtc = DateTime.MinValue;
            lastStarted = item;
            lastStartedUtc = DateTime.UtcNow;
            int playGen = ++autoplayGeneration; // a newer click makes this start obsolete
            if (item.Uri != (repeatUri != "" ? repeatUri : currentTrackUri)) EndSongRepeat();
            lock (autoplayLock) { pendingAutoplay.Clear(); pendingAutoplaySeed = ""; }
            string[] order = item.PlayOrder;
            runningOrderOf = item.ContextUri;
            runningOrder = order;
            if (order != null) MarkPlaylistUsed(item.ContextUri, DateTime.UtcNow, null);
            ShowClickedSong(item);
            Task.Run(delegate
            {
                bool through = false;
                try
                {
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    string contextBody = null;
                    if (!string.IsNullOrEmpty(item.ContextUri))
                    {
                        Dictionary<string, object> offset = new Dictionary<string, object>();
                        offset["uri"] = item.Uri;
                        Dictionary<string, object> payload = new Dictionary<string, object>();
                        payload["context_uri"] = item.ContextUri;
                        if (!string.IsNullOrEmpty(item.Uri)) payload["offset"] = offset; // no Uri = whole playlist
                        if (item.StartMs > 0) payload["position_ms"] = item.StartMs;
                        contextBody = ser.Serialize(payload);
                    }

                    Dictionary<string, object> urisPayload = new Dictionary<string, object>();
                    urisPayload["uris"] = new string[] { item.Uri };
                    if (item.StartMs > 0) urisPayload["position_ms"] = item.StartMs;
                    string urisBody = ser.Serialize(urisPayload);

                    string primaryBody = contextBody != null ? contextBody : urisBody;
                    string otherBody = urisBody; // when Spotify refuses the first one
                    if (order != null)
                    {
                        Dictionary<string, object> from = new Dictionary<string, object>();
                        from["position"] = Array.IndexOf(order, item.Uri);
                        urisPayload["uris"] = order;
                        urisPayload["offset"] = from;
                        otherBody = primaryBody;
                        primaryBody = ser.Serialize(urisPayload);
                    }

                    // Target this PC so playback never hijacks a silent phone/TV, unless the user picked that device
                    string devId = GetStartDeviceId();
                    string playUrl = AppendQueryParam("https://api.spotify.com/v1/me/player/play", "device_id", devId);
                    DebugLog("PlayTrackAsync: uri=" + item.Uri + " | context=" + (item.ContextUri ?? "(none)") + " | device_id=" + (string.IsNullOrEmpty(devId) ? "(none)" : devId));

                    if (playGen != autoplayGeneration) return;
                    bool started = false;
                    try
                    {
                        started = (DateTime.UtcNow < rateLimitUntilUtc && QuickStart(item, playUrl, primaryBody, playGen)) || StartPlayback(playUrl, primaryBody, playGen, item);
                    }
                    catch (WebException wex)
                    {
                        int code;
                        ReadWebExceptionDetails(wex, out code);
                        if (code == 404)
                        {
                            // Device ID may have changed after backend restart -> refresh & transfer
                            chosenDeviceId = "";
                            devId = EnsureSpotifyLiteDeviceId(true, true);
                            if (playGen != autoplayGeneration) return;
                            playUrl = AppendQueryParam("https://api.spotify.com/v1/me/player/play", "device_id", devId);
                            try
                            {
                                started = StartPlayback(playUrl, primaryBody, playGen);
                            }
                            catch (WebException)
                            {
                                if (contextBody != null && !string.IsNullOrEmpty(item.Uri))
                                {
                                    started = StartPlayback(playUrl, otherBody, playGen);
                                }
                                else throw;
                            }
                        }
                        else if ((code == 400 || code == 403) && contextBody != null && !string.IsNullOrEmpty(item.Uri))
                        {
                            DebugLog("PlayTrackAsync: HTTP " + code + ", trying " + (order == null ? "the song alone." : "the playlist in its own order."));
                            started = StartPlayback(playUrl, otherBody, playGen);
                        }
                        else
                        {
                            throw;
                        }
                    }

                    if (!started) return; // something newer was started
                    through = true;
                    if (!isMuted && volSlider.Value > 0.01f)
                    {
                        AudioMixerHelper.SetAppVolume(VolumeProcess, volSlider.Value);
                    }

                    // Reset rapid-skip baseline on manual track selection
                    lastObservedTrackUri = item.Uri;
                    lastObservedProgressMs = 0;
                    lastTrackChangeUtc = DateTime.UtcNow;
                    rapidSkipCount = 0;

                    System.Threading.Thread.Sleep(300);
                    SafeUi(delegate
                    {
                        if (playGen != autoplayGeneration) return;
                        if (clickedUri != "") clickedUntilUtc = DateTime.UtcNow.AddSeconds(3);
                        lblFooterStatus.Text = (isAutoplay && item.IsFromSearchOrLoose)
                            ? Lang.T("Suche ähnliche Songs...", "Finding similar songs...")
                            : ReadyText();
                        PollNowPlayingAsync();
                    });

                    // Autoplay: if launched from Search / Liked / Recent, queue 5 similar tracks!
                    if (isAutoplay && item.IsFromSearchOrLoose && !string.IsNullOrEmpty(item.Uri))
                    {
                        QueueRecommendations(item, playGen);
                    }
                }
                catch (WebException wex)
                {
                    int code;
                    string details = ReadWebExceptionDetails(wex, out code);
                    string errTxt = code > 0 ? (Lang.T("Spotify meldet Fehler ", "Spotify error ") + code) : Lang.T("Song startet nicht", "The song does not start");
                    if (code == 403 && details.IndexOf("PREMIUM", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        errTxt = Lang.T("Dafür braucht es Spotify Premium", "Spotify Premium is required");
                    }
                    else if (code == 404)
                    {
                        errTxt = Lang.T("Player nicht verbunden (drei Punkte, neu starten)", "Player not connected (three dots, restart)");
                    }
                    DebugLog("PlayTrackAsync failed: HTTP " + code + " - " + details);
                    SafeUi(delegate { ShowStatus(errTxt); });
                }
                catch (Exception ex)
                {
                    DebugLog("PlayTrackAsync exception: " + ex.Message);
                    SafeUi(delegate { lblFooterStatus.Text = Lang.T("Song startet nicht, siehe Fehlerprotokoll", "The song does not start, see the error log"); });
                }
                finally
                {
                    if (!through) SafeUi(delegate { if (playGen == autoplayGeneration) ForgetClickedSong(); });
                }
            });
        }

        // Loads a paged list into the drawer: the first page appears at once, the rest is appended.
        // urls are alternatives for the same list; the next one is tried when Spotify refuses the first.
        private void LoadListAsync(string[] urls, int pageSize, int maxItems, string loadingHeader, string loadingText, bool showBack,
            Func<object, int, MediaItem> parse, Func<int, string> header, string emptyText, MediaItem fallbackItem, Action<List<MediaItem>> cache, bool sortPlaylists = false, bool sortSongs = false)
        {
            int gen = ++viewGeneration;
            bool hold = sortPlaylists || (sortSongs && SongSort != SortAsListed); // sorted lists appear once complete
            if (hold && sortSongs) maxItems = 10000; // the newest song can be the last one
            listLoading = true;
            listGeneration = gen;
            showingRecentSearches = false;
            SetDrawerHeader(loadingHeader, showBack);
            trackList.ClearItems(loadingText);
            Task.Run(delegate
            {
                // Say why nothing happens
                System.Threading.Thread.Sleep(1500);
                SafeUi(delegate
                {
                    if (gen == viewGeneration && listLoading && trackList.Items.Count == 0 && DateTime.UtcNow < rateLimitUntilUtc)
                        trackList.ClearItems(Lang.T("Einen Moment, die Liste lädt gleich...", "One moment, the list is loading..."));
                });
            });

            Task.Run(delegate
            {
                List<MediaItem> all = new List<MediaItem>();
                bool failed = false;
                bool refused = false; // Spotify does not hand out this list (as opposed to a temporary fault)
                string usedUrl = "";
                int next = 0;      // offset of the first entry that is not loaded
                bool full = false; // the last page had no gap, there can be more
                for (int u = 0; u < urls.Length; u++)
                {
                    failed = false;
                    usedUrl = urls[u];
                    try
                    {
                        ForEachPage(urls[u], pageSize, maxItems, delegate(IList entries, int offset)
                        {
                            List<MediaItem> page = new List<MediaItem>();
                            for (int i = 0; i < entries.Count; i++)
                            {
                                MediaItem mi = parse(entries[i], offset + i);
                                if (mi != null) page.Add(mi);
                            }
                            all.AddRange(page);
                            next = offset + pageSize;
                            full = entries.Count >= pageSize;
                            int count = all.Count;
                            SafeUi(delegate
                            {
                                if (gen != viewGeneration) return;
                                if (hold)
                                {
                                    if (sortSongs && offset > 0) SetListTitle(header(count));
                                    return;
                                }
                                if (offset == 0)
                                {
                                    PopulateList(page, header(count), showBack, loadingText);
                                }
                                else
                                {
                                    AppendToList(page);
                                    SetListTitle(header(count));
                                }
                            });
                            if (next >= pageSize * 5) System.Threading.Thread.Sleep(100); // long list: no burst of requests
                            return gen == viewGeneration;
                        }, 0, delegate { return gen == viewGeneration; });
                    }
                    catch (Exception ex)
                    {
                        failed = true;
                        DebugLog("LoadListAsync failed after " + all.Count + " items (" + urls[u] + "): " + ex.Message);
                        int code;
                        ReadWebExceptionDetails(ex as WebException, out code);
                        refused = all.Count == 0 && (code == 403 || code == 404 || code == 410);
                        if (refused) continue;
                    }
                    break;
                }

                SafeUi(delegate
                {
                    if (gen != viewGeneration) return;
                    listLoading = false;
                    if (!failed && cache != null) cache(all);
                    if (sortSongs && all.Count > 0)
                    {
                        if (hold) PopulateList(Sorted(all), header(all.Count), showBack, "");
                        else if (SongSort != SortAsListed) SortShown(true); // chosen while it was loading
                    }
                    if (canFilter && (failed || (full && next >= maxItems)))
                    {
                        listRest = new ListRest();
                        listRest.Url = usedUrl;
                        listRest.PageSize = pageSize;
                        listRest.Next = next;
                        listRest.Parse = parse;
                        listRest.Header = header;
                        listRest.All = all;
                    }
                    if (activeTab == "liked") likedRest = listRest;
                    if (sortPlaylists && all.Count > 0)
                    {
                        SortPlaylists(all);
                        PopulateList(all, header(all.Count), showBack, "");
                    }
                    if (all.Count > 0)
                    {
                        SetListTitle(header(all.Count) + (failed ? Lang.T(", nicht alle geladen", ", not all loaded") : ""));
                        LoadListRest(); // when somebody is searching in the list already
                    }
                    else if (refused && fallbackItem != null)
                    {
                        List<MediaItem> only = new List<MediaItem>();
                        only.Add(fallbackItem);
                        PopulateList(only, fallbackItem.Title, showBack, "");
                    }
                    else
                    {
                        PopulateList(all, header(0), showBack, !HasWebToken() ? Lang.T("Nach dem Anmelden erscheint hier deine Musik", "Your music appears here after signing in") : failed ? Lang.T("Laden hat nicht geklappt, siehe Fehlerprotokoll", "Loading failed, see the error log") : emptyText);
                    }
                });
            });
        }

        private MediaItem ParsePlaylist(object entry)
        {
            Dictionary<string, object> pl = entry as Dictionary<string, object>;
            if (pl == null) return null;
            MediaItem mi = new MediaItem();
            mi.IsPlaylist = true;
            mi.Title = SafeStr(pl, "name");
            mi.PlaylistId = SafeStr(pl, "id");
            mi.ContextUri = SafeStr(pl, "uri");
            mi.SnapshotId = SafeStr(pl, "snapshot_id");
            mi.IsCollaborative = SafeStr(pl, "collaborative") == "True";
            Dictionary<string, object> owner = pl.ContainsKey("owner") ? pl["owner"] as Dictionary<string, object> : null;
            mi.OwnerId = SafeStr(owner, "id");
            mi.Subtitle = owner != null ? "Playlist • " + SafeStr(owner, "display_name") : "Playlist";
            // "items" is the new name of "tracks"
            Dictionary<string, object> tracks = pl.ContainsKey("items") ? pl["items"] as Dictionary<string, object> : null;
            if (tracks == null && pl.ContainsKey("tracks")) tracks = pl["tracks"] as Dictionary<string, object>;
            string total = SafeStr(tracks, "total");
            mi.Duration = total != "" ? total + Lang.T(" Titel", total == "1" ? " song" : " songs") : "";
            IList plImgs = pl.ContainsKey("images") ? pl["images"] as IList : null;
            if (plImgs != null && plImgs.Count > 0)
            {
                mi.ImageUrl = SafeStr(plImgs[plImgs.Count - 1] as Dictionary<string, object>, "url");
            }
            return mi;
        }

        private void LoadPlaylistsAsync()
        {
            LoadListAsync(new string[] { "https://api.spotify.com/v1/me/playlists" }, 50, 1000,
                Lang.T("Playlists werden geladen...", "Loading playlists..."), Lang.T("Playlists werden geladen...", "Loading playlists..."), false,
                delegate(object entry, int index)
                {
                    if (index == 0) LoadRecentlyPlayedPlaylists();
                    return ParsePlaylist(entry);
                },
                delegate(int n) { return Lang.T("Deine Playlists (", "Your playlists (") + n + ")"; },
                Lang.T("Keine Playlists gefunden", "No playlists found"), null,
                delegate(List<MediaItem> list) { NotePlaylistChanges(list); cachedPlaylists = list; playlistsLoadedUtc = DateTime.UtcNow; }, true);
        }

        private MediaItem openPlaylist = null; // the last one opened

        private void LoadPlaylistTracksAsync(MediaItem playlist)
        {
            openPlaylist = playlist;
            string baseUrl = "https://api.spotify.com/v1/playlists/" + Uri.EscapeDataString(playlist.PlaylistId);

            // Spotify does not list the songs of some playlists (e.g. its own mixes), but can still play them.
            MediaItem playWhole = new MediaItem();
            playWhole.Title = playlist.Title;
            playWhole.Subtitle = Lang.T("Ganze Playlist abspielen (Spotify zeigt die Titel nicht)", "Play the whole playlist (Spotify does not list its songs)");
            playWhole.Uri = "";
            playWhole.ContextUri = playlist.ContextUri;
            playWhole.ImageUrl = playlist.ImageUrl;
            playWhole.Duration = "";

            // Only what ParseListed reads, Spotify would send about four times as much
            string song = "(uri,name,duration_ms,linked_from(uri),artists(name),album(uri,images))";
            string fields = "?fields=next,items(added_at,item" + song + ",track" + song + ")";
            LoadListAsync(new string[] { baseUrl + "/items" + fields, baseUrl + "/tracks" + fields }, 100, 2000,
                Lang.T("Lade ", "Loading ") + playlist.Title + "...", Lang.T("Songs werden geladen...", "Loading songs..."), true,
                delegate(object entry, int index) { return ParseListed(entry, playlist.ContextUri, index); },
                delegate(int n) { return playlist.Title + " (" + n + Lang.T(" Titel)", " songs)"); },
                Lang.T("Diese Playlist ist leer", "This playlist is empty"), playWhole, null, false, true);
        }

        // A song with the time it was added to the list
        private MediaItem ParseListed(object entry, string contextUri, int index)
        {
            MediaItem mi = ParseTrack(UnwrapTrack(entry), contextUri, index);
            if (mi == null) return null;
            DateTime added;
            if (ParseUtc(SafeStr(entry as Dictionary<string, object>, "added_at"), out added)) mi.AddedUtc = added;
            Dictionary<string, object> song = UnwrapTrack(entry);
            string listed = song.ContainsKey("linked_from") ? SafeStr(song["linked_from"] as Dictionary<string, object>, "uri") : "";
            mi.ListedUri = listed != "" ? listed : mi.Uri;
            return mi;
        }

        private void LoadLikedTracksAsync()
        {
            LoadListAsync(new string[] { "https://api.spotify.com/v1/me/tracks" }, 50, 2000,
                Lang.T("Lieblingssongs werden geladen...", "Loading liked songs..."), Lang.T("Lieblingssongs werden geladen...", "Loading liked songs..."), false,
                delegate(object entry, int index) { return ParseListed(entry, null, index); },
                delegate(int n) { return Lang.T("Deine Lieblingssongs (", "Your liked songs (") + n + ")"; },
                Lang.T("Keine Lieblingssongs gefunden", "No liked songs found"), null,
                delegate(List<MediaItem> list) { cachedLiked = list; likedLoadedUtc = DateTime.UtcNow; }, false, true);
        }

        private void LoadRecentTracksAsync()
        {
            LoadListAsync(new string[] { "https://api.spotify.com/v1/me/player/recently-played" }, 30, 30,
                Lang.T("Zuletzt gespielte Songs werden geladen...", "Loading recent songs..."), Lang.T("Songs werden geladen...", "Loading songs..."), false,
                delegate(object entry, int index) { return ParseTrack(UnwrapTrack(entry), null, index); },
                delegate(int n) { return Lang.T("Zuletzt gespielt (", "Recently played (") + n + ")"; },
                Lang.T("Noch nichts gespielt", "Nothing played yet"), null, null);
        }

        // --- Search ---
        // Results appear while typing: one page after a short pause, the further pages after a longer one or
        // after Enter. What is on the screen stays until the new results are there.
        private const int SearchMinChars = 2;
        private const int SearchPage = 10; // Spotify allows at most 10 results per request
        private const int SearchPages = 3;
        private const int SearchDelayMs = 400;
        private const int SearchMoreDelayMs = 800; // after the first pause

        private sealed class SearchResult
        {
            public string Key;
            public string Query;
            public bool Playlists;
            public List<MediaItem> Items = new List<MediaItem>();
            public int Next = 0; // offset of the next page
            public bool Complete;
            public bool Busy;
            public DateTime AtUtc;
        }

        private readonly List<SearchResult> searchCache = new List<SearchResult>(); // the last few, newest first
        private SearchResult activeSearch = null; // the wanted one, shown or on its way
        private int searchGeneration = 0; // view that activeSearch belongs to
        private int searchWant = 0;       // pages
        private bool searchPlaylists = false;
        private string shownQuery = "";
        private Timer searchTimer = null;
        private bool searchPaused = false; // the first pause is over
        private bool playlistFromSearch = false;
        private float searchScroll = 0f;

        private void SearchTextChanged()
        {
            string q = txtSearch.Text.Trim();
            if (searchTimer != null) searchTimer.Stop();
            if (q == "") { ShowRecentSearches(); return; }
            if (showingRecentSearches) ShowRecentSearches(); // the ones that fit
            if (q.Length < SearchMinChars) return;
            searchPaused = false;
            StartSearchTimer(SearchDelayMs);
        }

        private void StartSearchTimer(int ms)
        {
            if (searchTimer == null)
            {
                searchTimer = new Timer();
                searchTimer.Tick += delegate { SearchTimerTick(); };
            }
            searchTimer.Stop();
            searchTimer.Interval = ms;
            searchTimer.Start();
        }

        private void SearchTimerTick()
        {
            searchTimer.Stop();
            string q = txtSearch.Text.Trim();
            if (activeTab != "search" || q == "") return;
            bool more = searchPaused;
            searchPaused = true;
            RunSearch(q, more ? SearchPages : 1);
            if (!more && !searchTimer.Enabled) StartSearchTimer(SearchMoreDelayMs);
        }

        // Enter, the button or an earlier search: at once, and remembered
        private void RunSearchAsync(string query)
        {
            if (string.IsNullOrEmpty(query)) return;
            if (searchTimer != null) searchTimer.Stop();
            AddRecentSearch(query);
            if (activeTab != "search")
            {
                activeTab = "search";
                UpdateTabStyles();
                SetDrawerHeader("", false);
                trackList.ClearItems(Lang.T("Suche läuft...", "Searching..."));
            }
            RunSearch(query, SearchPages);
        }

        private void SetSearchKind(bool playlists)
        {
            if (searchPlaylists == playlists) { txtSearch.Focus(); return; }
            searchPlaylists = playlists;
            btnFindSongs.IsActive = !playlists; btnFindSongs.Invalidate();
            btnFindPlaylists.IsActive = playlists; btnFindPlaylists.Invalidate();
            lblSearchPlaceholder.Text = playlists ? Lang.T("Playlist suchen...", "Search playlists...") : Lang.T("Song oder Künstler suchen...", "Search songs or artists...");
            txtSearch.Focus();
            string q = txtSearch.Text.Trim();
            if (q == "") { ShowRecentSearches(); return; }
            if (q.Length < SearchMinChars) return;
            searchPaused = true;
            StartSearchTimer(SearchMoreDelayMs);
            RunSearch(q, 1);
        }

        private string SearchKey(string query)
        {
            return (searchPlaylists ? "p:" : "s:") + query.ToLowerInvariant();
        }

        private SearchResult FindSearch(string query)
        {
            string key = SearchKey(query);
            searchCache.RemoveAll(delegate(SearchResult r) { return (DateTime.UtcNow - r.AtUtc).TotalMinutes > 10; });
            return searchCache.Find(delegate(SearchResult r) { return r.Key == key; });
        }

        private void RunSearch(string query, int pages)
        {
            if (activeSearch != null && activeSearch.Key == SearchKey(query) && searchGeneration == viewGeneration)
            {
                searchWant = Math.Max(searchWant, pages);
                LoadSearchPage(activeSearch);
                return;
            }
            searchGeneration = ++viewGeneration; // answers to an older text no longer count
            searchWant = pages;
            SearchResult known = FindSearch(query);
            activeSearch = known;
            if (known != null)
            {
                ShowSearch(known);
            }
            else
            {
                activeSearch = new SearchResult();
                activeSearch.Key = SearchKey(query);
                activeSearch.Query = query;
                activeSearch.Playlists = searchPlaylists;
                if (pages > 1) SetListTitle(Lang.T("Suche nach \"", "Searching for \"") + query + "\"...");
                if (trackList.Items.Count == 0) trackList.ClearItems(Lang.T("Suche läuft...", "Searching..."));
            }
            LoadSearchPage(activeSearch);
        }

        private void ShowSearch(SearchResult r)
        {
            shownQuery = r.Query;
            PopulateList(r.Items, SearchTitle(r), false, (r.Playlists ? Lang.T("Keine Playlists für \"", "No playlists for \"") : Lang.T("Keine Songs für \"", "No songs for \"")) + r.Query + "\"");
        }

        private static string SearchTitle(SearchResult r)
        {
            return "\"" + r.Query + "\" (" + r.Items.Count + ")";
        }

        // One page at a time; the next one only if it is still wanted when this one has arrived
        private void LoadSearchPage(SearchResult r)
        {
            if (r.Busy || r.Complete || r.Next >= searchWant * SearchPage) return;
            double waitMs = (rateLimitUntilUtc - DateTime.UtcNow).TotalMilliseconds;
            if (waitMs > 0)
            {
                SetListTitle(Lang.T("Einen Moment, Suche lädt gleich...", "One moment, searching..."));
                StartSearchTimer((int)Math.Min(30000, waitMs) + 300);
                return;
            }
            r.Busy = true;
            int offset = r.Next;
            Task.Run(delegate
            {
                List<MediaItem> page = new List<MediaItem>();
                bool more = false;
                bool failed = false;
                int code = 0;
                try
                {
                    string json = ApiRequest("GET", "https://api.spotify.com/v1/search?type=" + (r.Playlists ? "playlist" : "track")
                        + "&q=" + Uri.EscapeDataString(r.Query) + "&limit=" + SearchPage + "&offset=" + offset, null);
                    if (json == null) throw new InvalidOperationException("not logged in");
                    Dictionary<string, object> root = NewSerializer().Deserialize<Dictionary<string, object>>(json);
                    string part = r.Playlists ? "playlists" : "tracks";
                    root = root != null && root.ContainsKey(part) ? root[part] as Dictionary<string, object> : null;
                    IList entries = root != null && root.ContainsKey("items") ? root["items"] as IList : null;
                    for (int i = 0; entries != null && i < entries.Count; i++)
                    {
                        // Spotify sends null for playlists it does not want to show
                        MediaItem mi = r.Playlists ? ParsePlaylist(entries[i]) : ParseTrack(entries[i] as Dictionary<string, object>, null, offset + i);
                        if (mi != null && (!r.Playlists || mi.PlaylistId != "")) page.Add(mi);
                    }
                    more = entries != null && entries.Count > 0 && SafeStr(root, "next") != "";
                }
                catch (Exception ex)
                {
                    failed = true;
                    DebugLog("Search failed: " + ex.Message);
                    ReadWebExceptionDetails(ex as WebException, out code);
                }
                SafeUi(delegate
                {
                    r.Busy = false;
                    bool wanted = r == activeSearch && searchGeneration == viewGeneration;
                    if (failed)
                    {
                        if (!wanted) return;
                        if (code == 429) { LoadSearchPage(r); return; } // waits
                        activeSearch = null; // Enter tries again
                        if (offset == 0) PopulateList(new List<MediaItem>(), Lang.T("Suche", "Search"), false, Lang.T("Suchen hat nicht geklappt, siehe Fehlerprotokoll", "Searching failed, see the error log"));
                        else SetListTitle(SearchTitle(r));
                        return;
                    }
                    r.Items.AddRange(page);
                    r.Next = offset + SearchPage;
                    r.Complete = !more || r.Next >= SearchPages * SearchPage;
                    if (offset == 0)
                    {
                        r.AtUtc = DateTime.UtcNow;
                        searchCache.Insert(0, r);
                        if (searchCache.Count > 5) searchCache.RemoveAt(5);
                    }
                    if (!wanted) return;
                    if (offset == 0) ShowSearch(r);
                    else
                    {
                        trackList.AppendItems(page);
                        SetListTitle(SearchTitle(r));
                    }
                    LoadSearchPage(r);
                });
            });
        }

        private static volatile int enginePid = 0; // found last time: asking for one process is much lighter than listing all

        private static bool IsEngine(int id)
        {
            if (id == 0 || !ProgramName(id).Equals(EngineProcess, StringComparison.OrdinalIgnoreCase)) return false;
            return !useSoloist || string.Equals(ProgramPath(id), SoloistExe, StringComparison.OrdinalIgnoreCase);
        }
        private static bool IsSpotifyPlayerRunning()
        {
            if (IsEngine(enginePid)) return true;
            enginePid = 0;
            Process[] procs = Process.GetProcessesByName(EngineProcess);
            bool running = false;
            for (int i = 0; i < procs.Length; i++)
            {
                string path = useSoloist && !running ? ProgramPath(procs[i].Id) : "";
                running |= path == "" || string.Equals(path, SoloistExe, StringComparison.OrdinalIgnoreCase); // somebody may run Soloist for something else
                if (running && enginePid == 0) enginePid = procs[i].Id;
                procs[i].Dispose();
            }
            return running;
        }

        // Not one that somebody has started in a terminal
        private bool IsOwnPlayerRunning()
        {
            string own = useSoloist ? SoloistExe : ResolveSpotifyPlayerExe();
            bool found = false;
            foreach (Process p in Process.GetProcessesByName(EngineProcess))
            {
                found |= string.Equals(ProgramPath(p.Id), own, StringComparison.OrdinalIgnoreCase);
                p.Dispose();
            }
            return found;
        }

        private void PollNowPlayingAsync()
        {
            if (loginInProgress || engineBusy) return;

            bool completeLogin = HasCompleteLogin();
            if (!completeLogin)
            {
                SetPlayerButton(SignInText);
                if (backendOnline)
                {
                    backendOnline = false;
                    statusDot.Invalidate();
                }
                bool hasWebOnly = HasWebToken();
                if (hasWebOnly && !HasStreamingCredentials())
                {
                    lblArtist.Text = Lang.T("Bitte fertig anmelden (3 Punkte)", "Please finish signing in (3 dots)");
                    lblFooterStatus.Text = Lang.T("Schritt 2 von 2 fehlt noch", "Step 2 of 2 is missing");
                }
                else
                {
                    lblArtist.Text = Lang.T("Bitte anmelden (drei Punkte)", "Please sign in (three dots)");
                    lblFooterStatus.Text = Lang.T("Bitte zuerst bei Spotify anmelden", "Please sign in to Spotify first");
                }
                return;
            }


            bool spRunning = IsSpotifyPlayerRunning();
            bool noPremium = accountProduct != "" && !string.Equals(accountProduct, "premium", StringComparison.OrdinalIgnoreCase); // the player ends itself then
            if (!spRunning && !noPremium && (DateTime.UtcNow - lastAutoRestartUtc).TotalSeconds > 30)
            {
                lastAutoRestartUtc = DateTime.UtcNow;
                DebugLog("Poll detected spotify_player.exe stopped unexpectedly -> auto-restarting backend.");
                EnsureHiddenBackendRunning();
                spRunning = IsSpotifyPlayerRunning();
            }

            SetPlayerButton(spRunning ? "" : StartPlayerText);
            if (spRunning != backendOnline)
            {
                backendOnline = spRunning;
                statusDot.Invalidate();
                lblFooterStatus.Text = spRunning ? ReadyText() : Lang.T("Der Player läuft nicht", "The player is not running");
            }

            if (!hushing && (this.Visible || pendingVolume >= 0f) && (DateTime.UtcNow - lastVolWrite).TotalSeconds > 2.5)
            {
                SyncBackendVolume();
            }

            CheckAccountTierAsync();

            KeepEngineLink();
            bool direct = EngineAnswers;
            if (pollInFlight) { pollAgain |= direct; return; }
            if (!direct && DateTime.UtcNow < rateLimitUntilUtc) return;
            pollInFlight = true;
            int account = accountGeneration;
            int seekSeen = seekGen;
            bool seekOpen = System.Threading.Thread.VolatileRead(ref seeksOpen) > 0;

            Task.Run(delegate
            {
                try
                {
                    string json = ApiRequest("GET", "https://api.spotify.com/v1/me/player", null);
                    if (string.IsNullOrEmpty(json))
                    {
                        // No active player any more: do not keep showing (and controlling) the old state
                        otherDevicePlaying = false;
                        lock (deviceLock) { cachedSpotifyLiteActive = false; }
                        SafeUi(delegate
                        {
                            if (!isPlaying || DateTime.UtcNow < clickedUntilUtc || DateTime.UtcNow < pressedUntilUtc) return;
                            isPlaying = false;
                            btnPlay.Glyph = "▶";
                            btnPlay.Invalidate();
                            MarkRunning(false);
                            FollowLyrics();
                        });
                        CheckBackendLogForAudioErrors(false);
                        return;
                    }

                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
                    if (root == null) return;

                    bool playing = root.ContainsKey("is_playing") && root["is_playing"] is bool && (bool)root["is_playing"];
                    bool shuffle = root.ContainsKey("shuffle_state") && root["shuffle_state"] is bool && (bool)root["shuffle_state"];
                    string repeat = SafeStr(root, "repeat_state");
                    Dictionary<string, object> context = root.ContainsKey("context") ? root["context"] as Dictionary<string, object> : null;
                    string contextType = SafeStr(context, "type");
                    playingContextUri = contextType == "playlist" || contextType == "album" ? SafeStr(context, "uri") : null;
                    if (playing && contextType == "playlist") MarkPlaylistUsed(playingContextUri, DateTime.UtcNow, null);
                    string[] ordered = runningOrder;
                    if (ordered != null && contextType != "playlist" && Array.IndexOf(ordered, SafeStr(root.ContainsKey("item") ? root["item"] as Dictionary<string, object> : null, "uri")) >= 0) playingContextUri = runningOrderOf;
                    Dictionary<string, object> actions = root.ContainsKey("actions") ? root["actions"] as Dictionary<string, object> : null;
                    Dictionary<string, object> forbidden = actions != null && actions.ContainsKey("disallows") ? actions["disallows"] as Dictionary<string, object> : null;
                    repeatBlocked = SafeStr(forbidden, "toggling_repeat_context") == "True";
                    repeatTrackBlocked = SafeStr(forbidden, "toggling_repeat_track") == "True";
                    shuffleBlocked = SafeStr(forbidden, "toggling_shuffle") == "True";
                    int progMs = root.ContainsKey("progress_ms") && root["progress_ms"] != null ? Convert.ToInt32(root["progress_ms"]) : 0;

                    Dictionary<string, object> dev = root.ContainsKey("device") ? root["device"] as Dictionary<string, object> : null;
                    string devName = dev != null ? SafeStr(dev, "name") : "";
                    string devId = dev != null ? SafeStr(dev, "id") : "";
                    int devVol = -1;
                    if (dev != null && dev.ContainsKey("volume_percent") && dev["volume_percent"] != null)
                    {
                        try { devVol = Convert.ToInt32(dev["volume_percent"]); } catch { devVol = -1; }
                    }
                    activeDeviceName = devName;

                    bool isSpotifyLiteActiveNow = !string.IsNullOrEmpty(devName)
                        && IsThisPc(devName);
                    otherDevicePlaying = playing && !string.IsNullOrEmpty(devName) && !isSpotifyLiteActiveNow;
                    if (!isSpotifyLiteActiveNow)
                    {
                        lock (deviceLock) { cachedSpotifyLiteActive = false; }
                    }
                    if (isSpotifyLiteActiveNow && !string.IsNullOrEmpty(devId))
                    {
                        lock (deviceLock)
                        {
                            cachedSpotifyLiteDeviceId = devId;
                            cachedSpotifyLiteActive = true;
                            lastDeviceQueryUtc = DateTime.UtcNow;
                        }
                        if (playing && (DateTime.UtcNow - chosenDeviceUtc).TotalSeconds > 10) chosenDeviceId = ""; // back on this PC
                        if (devVol == 0 && playing && !isMuted)
                        {
                            DebugLog("Active Spotify Lite device has Connect volume 0% while playing -> restoring to 80%.");
                            try
                            {
                                ApiRequest("PUT", AppendQueryParam("https://api.spotify.com/v1/me/player/volume?volume_percent=80", "device_id", devId), null);
                            }
                            catch { }
                        }
                    }

                    Dictionary<string, object> item = root.ContainsKey("item") ? root["item"] as Dictionary<string, object> : null;
                    if (item == null) return;

                    string uri = SafeStr(item, "uri");
                    string title = SafeStr(item, "name");
                    string artist = GetArtistsString(item);
                    string firstArtist = "";
                    IList artists = item.ContainsKey("artists") ? item["artists"] as IList : null;
                    if (artists != null && artists.Count > 0) firstArtist = SafeStr(artists[0] as Dictionary<string, object>, "name");
                    int durMs = item.ContainsKey("duration_ms") && item["duration_ms"] != null ? Convert.ToInt32(item["duration_ms"]) : 1;

                    // Rapid-skip watchdog: detect tracks auto-skipping every few seconds with ~0 progress
                    if (!string.IsNullOrEmpty(uri) && playing && isSpotifyLiteActiveNow)
                    {
                        if (!string.IsNullOrEmpty(lastObservedTrackUri) && uri != lastObservedTrackUri)
                        {
                            double secsSinceChange = (DateTime.UtcNow - lastTrackChangeUtc).TotalSeconds;
                            if (secsSinceChange > 0.4 && secsSinceChange < 12.0 && lastObservedProgressMs < 10000 && (DateTime.UtcNow - manualSkipUtc).TotalSeconds > 6)
                            {
                                rapidSkipCount++;
                                DebugLog("Rapid track change detected (#" + rapidSkipCount + "): prevProg=" + lastObservedProgressMs + "ms, dt=" + secsSinceChange.ToString("0.0") + "s -> " + title);
                                if (rapidSkipCount >= 3)
                                {
                                    CheckBackendLogForAudioErrors(true);
                                    rapidSkipCount = 0;
                                }
                            }
                            else
                            {
                                rapidSkipCount = 0;
                            }
                            lastTrackChangeUtc = DateTime.UtcNow;
                        }
                        else if (string.IsNullOrEmpty(lastObservedTrackUri))
                        {
                            lastTrackChangeUtc = DateTime.UtcNow;
                        }
                        lastObservedTrackUri = uri;
                        lastObservedProgressMs = progMs;
                        if (progMs > 12000) rapidSkipCount = 0;
                    }
                    CheckBackendLogForAudioErrors(false);

                    if ((isSpotifyLiteActiveNow || chosenDeviceId != "") && playing && repeat != "track" && uri != repeatUri && uri == pendingAutoplaySeed && durMs - progMs < 25000 && wantedNext == null)
                    {
                        QueuePendingAutoplay();
                    }

                    string artUrl = "";
                    Dictionary<string, object> album = item.ContainsKey("album") ? item["album"] as Dictionary<string, object> : null;
                    IList imgs = album != null && album.ContainsKey("images") ? album["images"] as IList : null;
                    if (imgs != null && imgs.Count > 0)
                    {
                        int idx = imgs.Count >= 2 ? imgs.Count - 2 : imgs.Count - 1;
                        Dictionary<string, object> img = imgs[idx] as Dictionary<string, object>;
                        if (img != null) artUrl = SafeStr(img, "url");
                    }

                    Image loadedArt = null;
                    bool hasExtractedColor = false;
                    Color extractedAccent = accentGreen;
                    if (!string.IsNullOrEmpty(artUrl) && artUrl != lastArtUrl && (artUrl != failedArtUrl || DateTime.UtcNow >= artRetryUtc))
                    {
                        try
                        {
                            using (MemoryStream ms = new MemoryStream(GdiHelpers.DownloadBytes(artUrl, 3000)))
                            using (Image raw = Image.FromStream(ms))
                            {
                                // Downscale cleanly to 96x96 (2x retina for 48px) -> tiny RAM + razor sharp
                                Bitmap thumb = new Bitmap(96, 96);
                                using (Graphics g = Graphics.FromImage(thumb))
                                {
                                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                    g.SmoothingMode = SmoothingMode.AntiAlias;
                                    g.DrawImage(raw, 0, 0, 96, 96);
                                }
                                extractedAccent = GdiHelpers.ExtractAccentColor(thumb);
                                hasExtractedColor = true;
                                loadedArt = thumb;
                            }
                            lastArtUrl = artUrl;
                        }
                        catch
                        {
                            // Not again with every poll: the title and the time wait for the picture
                            artRetryUtc = DateTime.UtcNow.AddSeconds(artUrl == failedArtUrl ? 30 : 4); // the second time soon
                            failedArtUrl = artUrl;
                        }
                    }

                    if (uri != currentTrackUri) lock (autoplayLock) { userQueued.Remove(uri); }

                    bool ownPlays = playing && isSpotifyLiteActiveNow;
                    SafeUi(delegate
                    {
                        if (account != accountGeneration)
                        {
                            if (loadedArt != null) { loadedArt.Dispose(); lastArtUrl = ""; }
                            return;
                        }
                        if (ownPlays) ownPlayedUtc = DateTime.UtcNow;
                        // Spotify reports a click a little late: do not jump back to the state before it
                        if (uri == clickedUri) clickedUri = "";
                        if (clickedUri != "" && DateTime.UtcNow < clickedUntilUtc)
                        {
                            if (loadedArt != null) { loadedArt.Dispose(); lastArtUrl = ""; }
                            return;
                        }
                        clickedUri = "";
                        if (DateTime.UtcNow < pressedUntilUtc)
                        {
                            if (playing == pressedPlay) pressedUntilUtc = DateTime.MinValue;
                            else playing = pressedPlay;
                        }
                        bool songChanged = uri != currentTrackUri;
                        bool songEnded = SongLeftMs() < 2500;
                        // Asked before a jump in the song was through: that position is the old one
                        if (!songChanged && (seekOpen || seekSeen != seekGen))
                            progMs = lastProgressMs + (isPlaying ? (int)(DateTime.UtcNow - lastProgressUtc).TotalMilliseconds : 0);
                        string uriBefore = currentTrackUri;
                        currentTrackUri = uri;
                        currentAlbumUri = SafeStr(album, "uri");
                        isPlaying = playing;
                        isShuffle = shuffle;
                        currentDurationMs = durMs;
                        lastProgressMs = progMs;
                        lastProgressUtc = DateTime.UtcNow;

                        string wantPlayGlyph = playing ? "⏸" : "▶";
                        if (btnPlay.Glyph != wantPlayGlyph)
                        {
                            btnPlay.Glyph = wantPlayGlyph;
                            btnPlay.Invalidate();
                        }
                        if (btnShuffle.IsActive != shuffle)
                        {
                            btnShuffle.IsActive = shuffle;
                            btnShuffle.Invalidate();
                        }

                        if (repeat != "") NoteServerRepeat(repeat, uri);
                        CheckSleepEndOfTrack(uri, durMs - progMs);
                        CheckSongRepeat(uri, songEnded, !songChanged && songEnded && progMs < durMs / 2);
                        CheckWantedOrder(uriBefore, uri, songChanged);

                        bool holdStatus = DateTime.UtcNow < statusHoldUntilUtc;
                        string t = string.IsNullOrEmpty(title) ? "Spotify Lite" : title;
                        string a = string.IsNullOrEmpty(artist) ? "spotify_player" : artist;
                        if (lblTrack.Text != t) lblTrack.Text = t;
                        mediaTitle = t;
                        mediaArtist = artist ?? "";
                        UpdateMediaKeys();
                        if (lblArtist.Text != a && (isExpanded || !holdStatus)) lblArtist.Text = a;
                        else if (lblArtist.Text == shownStatus) artistBeforeStatus = a;
                        UpdateBadge();
                        if (!seekSlider.Held) lblTimeCur.Text = FormatMs(progMs);
                        lblTimeDur.Text = FormatMs(durMs);

                        if (!string.IsNullOrEmpty(devName) && !isSpotifyLiteActiveNow && playing && !holdStatus)
                        {
                            lblFooterStatus.Text = Lang.T("Spielt auf: ", "Playing on: ") + devName;
                        }

                        float pct = durMs > 0 ? Math.Min(1f, Math.Max(0f, (float)progMs / durMs)) : 0f;
                        SetProgress(pct);
                        LyricsForSong(uri, title, firstArtist, SafeStr(album, "name"), durMs);

                        if (loadedArt != null)
                        {
                            picArt.SetImage(loadedArt);
                        }
                        if (hasExtractedColor)
                        {
                            lastExtractedAccent = extractedAccent;
                            StartSongTransition(dynamicAlbumTheme ? extractedAccent : accentGreen);
                        }

                        if (isExpanded)
                        {
                            MarkRunning(isPlaying);
                            if (songChanged && isExpanded && activeTab == "queue") LoadQueueAsync(true);
                        }
                    });

                    pollInFlight = false; // the heart comes from the Web API and may take a while
                    if (!string.IsNullOrEmpty(uri) && uri != likeCheckedUri && !likeCheckRunning && DateTime.UtcNow >= rateLimitUntilUtc)
                    {
                        likeCheckRunning = true;
                        try { RefreshLikedState(uri); }
                        finally { likeCheckRunning = false; }
                    }
                }
                catch { }
                finally
                {
                    pollInFlight = false;
                    if (pollAgain)
                    {
                        pollAgain = false;
                        SafeUi(delegate { PollNowPlayingAsync(); });
                    }
                }
            });
        }

        private string FormatMs(int ms)
        {
            if (ms < 0) ms = 0;
            TimeSpan ts = TimeSpan.FromMilliseconds(ms);
            if (ts.TotalHours >= 1) return string.Format("{0}:{1:00}:{2:00}", (int)ts.TotalHours, ts.Minutes, ts.Seconds);
            return string.Format("{0}:{1:00}", ts.Minutes, ts.Seconds);
        }

        private MediaItem ParseTrack(Dictionary<string, object> tr, string contextUri, int index)
        {
            if (tr == null) return null;
            string uri = SafeStr(tr, "uri");
            // Local files exist only on the PC they were added on; the audio engine cannot play them.
            if (string.IsNullOrEmpty(uri) || uri.StartsWith("spotify:local:", StringComparison.Ordinal)) return null;

            // librespot/spotify_player 403 workaround: always send album/playlist context_uri + offset
            string resolvedContext = contextUri;
            string thumbUrl = "";
            if (tr.ContainsKey("album"))
            {
                Dictionary<string, object> album = tr["album"] as Dictionary<string, object>;
                if (album != null)
                {
                    if (string.IsNullOrEmpty(resolvedContext))
                    {
                        string albumUri = SafeStr(album, "uri");
                        if (!string.IsNullOrEmpty(albumUri)) resolvedContext = albumUri;
                    }
                    IList alImgs = album.ContainsKey("images") ? album["images"] as IList : null;
                    if (alImgs != null && alImgs.Count > 0)
                    {
                        Dictionary<string, object> smallImg = alImgs[alImgs.Count - 1] as Dictionary<string, object>;
                        if (smallImg != null) thumbUrl = SafeStr(smallImg, "url");
                    }
                }
            }

            MediaItem mi = new MediaItem();
            mi.IsPlaylist = false;
            mi.IsFromSearchOrLoose = string.IsNullOrEmpty(contextUri);
            mi.Title = SafeStr(tr, "name");
            mi.Subtitle = GetArtistsString(tr);
            mi.Uri = uri;
            mi.ContextUri = resolvedContext;
            mi.ImageUrl = thumbUrl;
            mi.TrackIndex = index;

            int ms = tr.ContainsKey("duration_ms") && tr["duration_ms"] != null ? Convert.ToInt32(tr["duration_ms"]) : 0;
            mi.Duration = FormatMs(ms);
            return mi;
        }

        // Spotify offers no way to clear the queue. Suggestions are therefore queued only when the seed
        // song is about to end or is skipped; otherwise they would play into the next selection.
        private void QueuePendingAutoplay()
        {
            List<MediaItem> uris;
            lock (autoplayLock)
            {
                uris = pendingAutoplay;
                pendingAutoplay = new List<MediaItem>();
                pendingAutoplaySeed = "";
            }
            if (uris.Count == 0 || !isAutoplay) return;

            string devId = GetControlDeviceId();
            int queued = 0;
            for (int i = 0; i < uris.Count; i++)
            {
                try
                {
                    ApiRequestPatient("POST", AppendQueryParam("https://api.spotify.com/v1/me/player/queue?uri=" + Uri.EscapeDataString(uris[i].Uri), "device_id", devId), null);
                    lock (autoplayLock) { userQueued.Add(uris[i].Uri); }
                    queued++;
                }
                catch (Exception ex) { DebugLog("Autoplay queue failed: " + ex.Message); }
            }
            DebugLog("Autoplay: queued " + queued + " songs.");
        }

        // Looks up five similar songs for a loosely started track. gen makes the result
        // void as soon as the user starts something else.
        private void QueueRecommendations(MediaItem seed, int gen)
        {
            try
            {
                string[] parts = seed.Uri.Split(':');
                string trackId = parts.Length == 3 ? parts[2] : "";
                if (string.IsNullOrEmpty(trackId)) return;

                List<MediaItem> uris = new List<MediaItem>();
                try
                {
                    string json = ApiRequest("GET", "https://api.spotify.com/v1/recommendations?limit=6&seed_tracks=" + Uri.EscapeDataString(trackId), null);
                    Dictionary<string, object> root = string.IsNullOrEmpty(json) ? null : NewSerializer().Deserialize<Dictionary<string, object>>(json);
                    CollectTracks(root != null && root.ContainsKey("tracks") ? root["tracks"] as IList : null, seed.Uri, uris);
                }
                catch (Exception ex)
                {
                    DebugLog("Recommendations unavailable: " + ex.Message);
                }

                if (uris.Count == 0)
                {
                    // Fallback: more songs by the same artist
                    string artist = (seed.Subtitle ?? "").Split(new string[] { ", " }, StringSplitOptions.None)[0].Replace("\"", "");
                    if (artist != "")
                    {
                        ForEachPage("https://api.spotify.com/v1/search?type=track&q=" + Uri.EscapeDataString("artist:\"" + artist + "\""), 10, 10,
                            delegate(IList items, int offset) { CollectTracks(items, seed.Uri, uris); return false; });
                    }
                }

                if (uris.Count > 5) uris.RemoveRange(5, uris.Count - 5);
                lock (autoplayLock)
                {
                    if (gen != autoplayGeneration) return;
                    pendingAutoplay = uris;
                    pendingAutoplaySeed = seed.Uri;
                }

                SafeUi(delegate
                {
                    if (gen != autoplayGeneration) return;
                    lblFooterStatus.Text = uris.Count > 0
                        ? uris.Count + Lang.T(" ähnliche Songs folgen", " similar songs follow")
                        : ReadyText();
                });
            }
            catch (Exception ex)
            {
                DebugLog("QueueRecommendations failed: " + ex.Message);
            }
        }

        private void CollectTracks(IList tracks, string excludeUri, List<MediaItem> target)
        {
            if (tracks == null) return;
            for (int i = 0; i < tracks.Count; i++)
            {
                MediaItem mi = ParseTrack(tracks[i] as Dictionary<string, object>, null, i);
                if (mi != null && mi.Uri != excludeUri && !target.Exists(delegate(MediaItem x) { return x.Uri == mi.Uri; })) target.Add(mi);
            }
        }

        private string GetArtistsString(Dictionary<string, object> tr)
        {
            IList artists = tr.ContainsKey("artists") ? tr["artists"] as IList : null;
            if (artists == null || artists.Count == 0) return "";
            List<string> names = new List<string>();
            for (int i = 0; i < artists.Count; i++)
            {
                Dictionary<string, object> a = artists[i] as Dictionary<string, object>;
                if (a != null)
                {
                    string n = SafeStr(a, "name");
                    if (!string.IsNullOrEmpty(n)) names.Add(n);
                }
            }
            return string.Join(", ", names.ToArray());
        }

        private string SafeStr(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return "";
            return d[key].ToString();
        }

        // --- Short status messages ---
        // Shown in the footer, or in the artist line while the drawer is closed. The poll leaves them alone for a moment.
        private void ShowStatus(string text)
        {
            statusHoldUntilUtc = DateTime.UtcNow.AddSeconds(3);
            lblFooterStatus.Text = text;
            if (!isExpanded)
            {
                if (lblArtist.Text != shownStatus) artistBeforeStatus = lblArtist.Text;
                lblArtist.Text = text;
            }
            shownStatus = text;
            if (statusTimer == null)
            {
                statusTimer = new Timer();
                statusTimer.Interval = 4000;
                statusTimer.Tick += delegate
                {
                    statusTimer.Stop();
                    if (lblArtist.Text == shownStatus) lblArtist.Text = artistBeforeStatus; // without a running song no poll does it
                    if (lblFooterStatus.Text == shownStatus)
                    {
                        lblFooterStatus.Text = backendOnline ? ReadyText() : Lang.T("Der Player läuft nicht", "The player is not running");
                    }
                };
            }
            statusTimer.Stop();
            statusTimer.Start();
        }

        // Runs a Spotify request in the background and reports the outcome. doneText may be null.
        private void RunAction(string doneText, Action work)
        {
            Task.Run(delegate
            {
                string msg = doneText;
                try
                {
                    work();
                }
                catch (Exception ex)
                {
                    int code;
                    ReadWebExceptionDetails(ex as WebException, out code);
                    DebugLog("Action failed: HTTP " + code + " " + ex.Message);
                    msg = code == 404 ? Lang.T("Es läuft nichts. Starte zuerst einen Song.", "Nothing is playing. Start a song first.")
                        : code == 403 ? Lang.T("Spotify erlaubt das hier nicht", "Spotify does not allow this here")
                        : code == 429 ? Lang.T("Bitte gleich nochmals versuchen", "Please try again in a moment")
                        : Lang.T("Hat nicht geklappt, siehe Fehlerprotokoll", "That did not work, see the error log");
                }
                if (msg != null) SafeUi(delegate { ShowStatus(msg); });
            });
        }

        // Spotify counts in windows of 30 seconds, so no pause is longer than that
        private const int LongestPauseMs = 35000;

        // Like ApiRequest, but waits out short rate limits. A 429 was not executed, so repeating writes is safe too.
        private string ApiRequestPatient(string method, string url, string jsonBody, Func<bool> stillWanted = null)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    string result = ApiRequest(method, url, jsonBody);
                    if (result == null) throw new InvalidOperationException("not logged in");
                    return result;
                }
                catch (WebException wex)
                {
                    int code;
                    ReadWebExceptionDetails(wex, out code);
                    double waitMs = (rateLimitUntilUtc - DateTime.UtcNow).TotalMilliseconds;
                    // Player commands nobody can take back any more must not come too late
                    bool late = method != "GET" && stillWanted == null && url.Contains("/me/player");
                    if (code != 429 || waitMs > (late ? 15000 : LongestPauseMs) || attempt == 5) throw;
                    System.Threading.Thread.Sleep((int)Math.Max(0, waitMs) + 300);
                    if (stillWanted != null && !stillWanted()) return null;
                }
            }
        }
        // --- Liked songs (heart) ---
        private void SetHeart(bool liked)
        {
            currentLiked = liked;
            btnLike.Glyph = liked ? "♥" : "♡";
            btnLike.ForeNormal = liked ? currentAccent : textMuted;
            btnLike.Invalidate();
        }

        // Called on the poll thread, once per song.
        private void RefreshLikedState(string uri)
        {
            int gen = likeGeneration;
            bool liked = false;
            try
            {
                string json = ApiRequest("GET", LibraryUrl + "/contains?uris=" + Uri.EscapeDataString(uri), null);
                liked = json != null && json.IndexOf("true", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch (WebException wex)
            {
                int code;
                ReadWebExceptionDetails(wex, out code);
                if (code == 429 || code == 0) return; // the next poll tries again
            }
            likeCheckedUri = uri;
            SafeUi(delegate { if (gen == likeGeneration && uri == currentTrackUri) SetHeart(liked); });
        }

        private readonly object likeLock = new object();
        private readonly Dictionary<string, int> likeWanted = new Dictionary<string, int>(); // song -> its last click

        private bool IsLastLike(string uri, int gen)
        {
            int last;
            lock (likeWanted) return likeWanted.TryGetValue(uri, out last) && last == gen;
        }

        private void SetLiked(string uri, string title, bool like)
        {
            if (string.IsNullOrEmpty(uri)) return;
            int gen = ++likeGeneration;
            lock (likeWanted) likeWanted[uri] = gen;
            if (uri == currentTrackUri) SetHeart(like); // show it at once, take it back if Spotify refuses
            RunAction(null, delegate
            {
                try
                {
                    // One after the other, and only the last click on a song: otherwise a slow older one could win
                    lock (likeLock)
                    {
                        if (!IsLastLike(uri, gen)) return;
                        ApiRequestPatient(like ? "PUT" : "DELETE", LibraryUrl + "?uris=" + Uri.EscapeDataString(uri), null);
                    }
                }
                catch
                {
                    if (!IsLastLike(uri, gen)) return; // the newer click decides
                    SafeUi(delegate { if (uri == currentTrackUri) SetHeart(!like); });
                    throw;
                }
                SafeUi(delegate
                {
                    if (IsLastLike(uri, gen)) ShowStatus(like ? Lang.T("Gespeichert: ", "Saved: ") + title : Lang.T("Entfernt: ", "Removed: ") + title);
                    likedLoadedUtc = DateTime.MinValue;
                    if (!like && activeTab == "liked") LoadLikedTracksAsync();
                });
            });
        }

        // --- Add to playlist ---
        // Shows the own playlists with their covers; a click adds the song and goes back to the view before
        private void ShowPlaylistPicker(string uri, string title)
        {
            if (string.IsNullOrEmpty(uri)) { ShowStatus(Lang.T("Es läuft gerade kein Song", "No song is playing")); return; }
            pickUri = uri;
            pickTitle = title;
            pickCount++;
            trackList.ClearPickMarks();
            if (activeTab != "pick")
            {
                pickFromTab = activeTab;
                pickFromBack = backShown;
                pickFromFilter = filterOpen ? txtFilter.Text : null;
                pickFromFilterScroll = trackList.ScrollPosition;
                CloseFilter(); // the whole list is kept, the search in it comes back afterwards
                pickFromRest = listRest;
                pickFromHeader = listTitle;
                pickFromScroll = trackList.ScrollPosition;
                // Queue and history are rebuilt, and so is a list that was still loading
                bool keep = activeTab != "queue" && !showingRecentSearches && trackList.Items.Count > 0
                    && (!listLoading || listGeneration != viewGeneration);
                pickFromItems = keep ? trackList.Items : null;
                pickOpenedDrawer = !isExpanded;
            }
            activeTab = "pick";
            if (!isExpanded) ToggleDrawer();
            UpdateTabStyles();

            string header = Lang.T("Zu Playlist hinzufügen: ", "Add to playlist: ") + title;
            if (cachedPlaylists.Count > 0 && userId != "" && IsFresh(playlistsLoadedUtc))
            {
                viewGeneration++;
                List<MediaItem> own = new List<MediaItem>();
                SortPlaylists(cachedPlaylists);
                for (int i = 0; i < cachedPlaylists.Count; i++)
                {
                    if (CanEditPlaylist(cachedPlaylists[i])) own.Add(cachedPlaylists[i]);
                }
                PopulateList(own, header, true, Lang.T("Keine eigene Playlist gefunden", "No playlist of your own found"));
                MarkPlaylistsWithSong(own);
                return;
            }

            List<MediaItem> every = new List<MediaItem>();
            LoadListAsync(new string[] { "https://api.spotify.com/v1/me/playlists" }, 50, 1000,
                header, Lang.T("Playlists werden geladen...", "Loading playlists..."), true,
                delegate(object entry, int index)
                {
                    if (userId == "")
                    {
                        userId = SafeStr(NewSerializer().Deserialize<Dictionary<string, object>>(ApiRequestPatient("GET", "https://api.spotify.com/v1/me", null)), "id");
                    }
                    if (index == 0) LoadRecentlyPlayedPlaylists();
                    MediaItem mi = ParsePlaylist(entry);
                    if (mi != null) every.Add(mi);
                    return mi != null && CanEditPlaylist(mi) ? mi : null;
                },
                delegate(int n) { return header; },
                Lang.T("Keine eigene Playlist gefunden", "No playlist of your own found"), null,
                delegate(List<MediaItem> own)
                {
                    NotePlaylistChanges(every);
                    cachedPlaylists = every;
                    playlistsLoadedUtc = DateTime.UtcNow;
                    List<MediaItem> sorted = new List<MediaItem>(own);
                    SortPlaylists(sorted);
                    MarkPlaylistsWithSong(sorted);
                }, true);
        }

        // Spotify allows changes to own and collaborative playlists only
        private bool CanEditPlaylist(MediaItem pl)
        {
            return pl.OwnerId == userId || pl.IsCollaborative;
        }

        private int pickCount = 0; // makes an older "close in a moment" void

        // --- Which playlists have the song already ---
        // Spotify cannot be asked that, so the app reads the songs of the own playlists while the picker is open, the
        // upper ones first. It keeps them in a small file until Spotify reports another version of the playlist.
        private sealed class PlaylistSongs
        {
            public string Snapshot = "";
            public string Songs = " "; // " id id id>listed ": where Spotify plays another version of a song, the one in the playlist follows
        }

        private Dictionary<string, PlaylistSongs> playlistSongs = null; // lock on songsLock; null: not read from the file yet
        private readonly object songsLock = new object();
        private readonly string playlistSongsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "playlist_songs.txt");
        private readonly Dictionary<string, DateTime> pickTouched = new Dictionary<string, DateTime>(); // UI thread; changed here since the picker was opened
        private int markRun = 0; // UI thread writes; an older check ends

        private static string ShortUri(string uri)
        {
            return uri.StartsWith("spotify:track:", StringComparison.Ordinal) ? uri.Substring(14) : uri;
        }

        // The entries of the song in the playlist, as they have to be named to remove them
        private static List<string> FindSong(string songs, string uri)
        {
            List<string> found = new List<string>();
            string id = ShortUri(uri);
            for (int at = songs.IndexOf(id, StringComparison.Ordinal); at > 0; at = songs.IndexOf(id, at + id.Length, StringComparison.Ordinal))
            {
                int end = at + id.Length;
                if (songs[at - 1] != ' ' && songs[at - 1] != '>') continue;
                if (songs[end] == ' ') found.Add(uri);
                else if (songs[end] == '>')
                {
                    string listed = songs.Substring(end + 1, songs.IndexOf(' ', end) - end - 1);
                    found.Add(listed.Contains(":") ? listed : "spotify:track:" + listed);
                }
            }
            return found;
        }

        private Dictionary<string, PlaylistSongs> KnownSongs() // call with the lock held
        {
            if (playlistSongs != null) return playlistSongs;
            playlistSongs = new Dictionary<string, PlaylistSongs>();
            try
            {
                if (File.Exists(playlistSongsPath))
                {
                    foreach (string line in File.ReadLines(playlistSongsPath, Encoding.UTF8))
                    {
                        string[] parts = line.Split('|');
                        if (parts.Length != 3 || !parts[2].StartsWith(" ") || !parts[2].EndsWith(" ")) continue;
                        PlaylistSongs s = new PlaylistSongs();
                        s.Snapshot = parts[1];
                        s.Songs = parts[2];
                        playlistSongs[parts[0]] = s;
                    }
                }
            }
            catch (Exception ex) { DebugLog("Songs of the playlists not read: " + ex.Message); }
            return playlistSongs;
        }

        // keep: the playlists there are; null keeps all
        private void SaveKnownSongs(List<MediaItem> keep)
        {
            lock (songsLock)
            {
                if (playlistSongs == null) return;
                if (keep != null)
                {
                    Dictionary<string, PlaylistSongs> left = new Dictionary<string, PlaylistSongs>();
                    PlaylistSongs s;
                    foreach (MediaItem pl in keep) if (playlistSongs.TryGetValue(pl.PlaylistId, out s)) left[pl.PlaylistId] = s;
                    playlistSongs = left;
                }
                try
                {
                    List<string> lines = new List<string>();
                    foreach (KeyValuePair<string, PlaylistSongs> kv in playlistSongs) lines.Add(kv.Key + "|" + kv.Value.Snapshot + "|" + kv.Value.Songs);
                    SaveLines(playlistSongsPath, lines);
                }
                catch { }
            }
        }

        private void ForgetKnownSongs()
        {
            markRun++;
            lock (songsLock)
            {
                playlistSongs = null;
                try { File.Delete(playlistSongsPath); } catch { }
            }
        }

        // null: not known, or the playlist has changed since
        private string SongsIfKnown(MediaItem pl)
        {
            lock (songsLock)
            {
                PlaylistSongs s;
                return !string.IsNullOrEmpty(pl.SnapshotId) && KnownSongs().TryGetValue(pl.PlaylistId, out s) && s.Snapshot == pl.SnapshotId ? s.Songs : null;
            }
        }

        private void KeepSongs(MediaItem pl, string songs)
        {
            if (string.IsNullOrEmpty(pl.SnapshotId)) return;
            PlaylistSongs s = new PlaylistSongs();
            s.Snapshot = pl.SnapshotId;
            s.Songs = songs;
            lock (songsLock) KnownSongs()[pl.PlaylistId] = s;
        }

        // Background thread. null: no longer wanted
        private string ReadSongs(MediaItem pl, Func<bool> wanted)
        {
            StringBuilder sb = new StringBuilder(" ");
            ForEachPage("https://api.spotify.com/v1/playlists/" + Uri.EscapeDataString(pl.PlaylistId) + "/items?fields=next,items(item(uri,linked_from(uri)),track(uri,linked_from(uri)))",
                100, 20000, delegate(IList entries, int offset)
                {
                    foreach (object entry in entries)
                    {
                        Dictionary<string, object> song = UnwrapTrack(entry);
                        string uri = SafeStr(song, "uri");
                        if (uri == "" || uri.StartsWith("spotify:local:", StringComparison.Ordinal)) continue;
                        sb.Append(ShortUri(uri));
                        string listed = song.ContainsKey("linked_from") ? SafeStr(song["linked_from"] as Dictionary<string, object>, "uri") : "";
                        if (listed != "" && listed != uri) sb.Append('>').Append(ShortUri(listed));
                        sb.Append(' ');
                    }
                    if (entries.Count == 100) System.Threading.Thread.Sleep(150); // stay clear of the rate limit
                    return wanted();
                }, 0, wanted);
            return wanted() ? sb.ToString() : null;
        }

        private void MarkPlaylistsWithSong(List<MediaItem> own)
        {
            int run = ++markRun;
            string uri = pickUri;
            pickTouched.Clear();
            List<MediaItem> list = new List<MediaItem>(own);
            List<MediaItem> all = new List<MediaItem>(cachedPlaylists);
            Func<bool> wanted = delegate { return run == markRun && activeTab == "pick"; };
            Action<MediaItem, string> mark = delegate(MediaItem pl, string songs)
            {
                int count = FindSong(songs, uri).Count;
                if (count > 0) SafeUi(delegate { if (wanted() && !pickTouched.ContainsKey(pl.PlaylistId)) trackList.SetPickMark(pl.PlaylistId, count); });
            };
            Task.Run(delegate
            {
                List<MediaItem> open = new List<MediaItem>();
                foreach (MediaItem pl in list)
                {
                    string songs = SongsIfKnown(pl);
                    if (songs != null) mark(pl, songs);
                    else if (!(pl.Duration ?? "").StartsWith("0 ")) open.Add(pl);
                }
                if (open.Count == 0) return;
                int failed = 0;
                foreach (MediaItem pl in open)
                {
                    if (!wanted()) break;
                    try
                    {
                        string version = pl.SnapshotId;
                        string songs = ReadSongs(pl, wanted);
                        if (songs == null) break;
                        lock (songsLock) { if (pl.SnapshotId == version) KeepSongs(pl, songs); } // not changed here meanwhile
                        mark(pl, songs);
                    }
                    catch (Exception ex)
                    {
                        DebugLog("Songs of a playlist not read: " + ex.Message);
                        if (++failed == 3) break;
                    }
                    System.Threading.Thread.Sleep(120);
                }
                if (run == markRun) SaveKnownSongs(all);
            });
        }

        // UI thread, after a change made here: number of songs and version without asking Spotify for all playlists again
        private void NoteOwnChange(MediaItem changed, int change, string songs, string snapshot)
        {
            List<MediaItem> same = cachedPlaylists.FindAll(delegate(MediaItem m) { return m.PlaylistId == changed.PlaylistId; });
            if (!same.Contains(changed)) same.Add(changed); // the list was loaded again meanwhile
            foreach (MediaItem pl in same)
            {
                int total;
                if (int.TryParse((pl.Duration ?? "").Split(' ')[0], out total))
                {
                    total = Math.Max(0, total + change);
                    pl.Duration = total + Lang.T(" Titel", total == 1 ? " song" : " songs");
                }
                lock (songsLock)
                {
                    pl.SnapshotId = snapshot;
                    if (songs != null) KeepSongs(pl, songs);
                }
            }
            if (snapshot == "") playlistsLoadedUtc = DateTime.MinValue;
            Task.Run(delegate { SaveKnownSongs(null); });
        }

        // A click adds the song, or takes it out where it is already. After adding, the row shows a check mark as soon
        // as Spotify has the song, then the view before comes back. Until then further playlists can be chosen.
        private void PickPlaylist(MediaItem pl)
        {
            int mark = trackList.PickMark(pl.PlaylistId);
            DateTime last;
            if (mark == 0 || (pickTouched.TryGetValue(pl.PlaylistId, out last) && (DateTime.UtcNow - last).TotalMilliseconds < 700)) return; // a double click counts once
            pickTouched[pl.PlaylistId] = DateTime.MaxValue;
            trackList.SetPickMark(pl.PlaylistId, 0);
            string uri = pickUri;
            int count = ++pickCount;
            if (mark > 0)
            {
                RemoveFromPlaylist(pl, uri, delegate(bool removed)
                {
                    if (activeTab != "pick" || pickUri != uri) return;
                    pickTouched[pl.PlaylistId] = DateTime.UtcNow;
                    trackList.SetPickMark(pl.PlaylistId, removed ? -1 : mark);
                });
                return;
            }
            AddToPlaylist(pl, uri, delegate(bool added, int already)
            {
                if (activeTab != "pick" || pickUri != uri) return;
                pickTouched[pl.PlaylistId] = DateTime.UtcNow;
                trackList.SetPickMark(pl.PlaylistId, added ? 1 : already > 0 ? already : -1, added);
                if (!added || count != pickCount) return;
                Timer close = new Timer();
                close.Interval = 900;
                close.Tick += delegate
                {
                    close.Dispose();
                    if (count == pickCount && activeTab == "pick") ClosePlaylistPicker();
                };
                close.Start();
            });
        }

        private void ClosePlaylistPicker()
        {
            if (pickOpenedDrawer && isExpanded) ToggleDrawer(); // restores the view as well
            else RestoreViewBeforePicker();
        }

        private void RestoreViewBeforePicker()
        {
            if (pickFromItems == null)
            {
                if (isExpanded) { SwitchTab(pickFromTab); return; }
                // Closed: do not load anything, the tab is filled when it is opened
                viewGeneration++;
                activeTab = pickFromTab == "queue" ? "queue" : "playlists";
                SortPlaylists(cachedPlaylists);
                PopulateList(cachedPlaylists, Lang.T("Deine Playlists (", "Your playlists (") + cachedPlaylists.Count + ")", false, Lang.T("Keine Playlists gefunden", "No playlists found"));
                UpdateTabStyles();
                return;
            }
            viewGeneration++;
            activeTab = pickFromTab;
            UpdateTabStyles();
            PopulateList(pickFromItems, pickFromHeader, pickFromBack, "");
            trackList.ScrollTo(pickFromScroll);
            pickFromItems = null;
            listRest = pickFromRest;
            pickFromRest = null;
            if (pickFromFilter != null)
            {
                OpenFilter(pickFromFilter);
                trackList.ScrollTo(pickFromFilterScroll);
            }
        }

        // done: added, or how often the song was in it before
        private void AddToPlaylist(MediaItem pl, string uri, Action<bool, int> done)
        {
            RunAction(null, delegate
            {
                string songs = SongsIfKnown(pl);
                if (songs == null)
                {
                    try { songs = ReadSongs(pl, delegate { return true; }); }
                    catch (Exception ex) { DebugLog("Songs of a playlist not read: " + ex.Message); } // then it is added without a look
                }
                int already = songs == null ? 0 : FindSong(songs, uri).Count;
                if (already > 0)
                {
                    KeepSongs(pl, songs);
                    SafeUi(delegate { done(false, already); ShowStatus(Lang.T("Schon in \"", "Already in \"") + pl.Title + "\""); });
                    return;
                }
                Dictionary<string, object> body = new Dictionary<string, object>();
                body["uris"] = new string[] { uri };
                string answer;
                try
                {
                    answer = ApiRequestPatient("POST", "https://api.spotify.com/v1/playlists/" + Uri.EscapeDataString(pl.PlaylistId) + "/items", NewSerializer().Serialize(body));
                }
                catch
                {
                    SafeUi(delegate { done(false, 0); });
                    throw;
                }
                string snapshot = answer == "" ? "" : SafeStr(NewSerializer().Deserialize<Dictionary<string, object>>(answer), "snapshot_id");
                MarkPlaylistUsed(pl.ContextUri, DateTime.UtcNow, snapshot);
                SafeUi(delegate
                {
                    NoteOwnChange(pl, 1, songs == null ? null : songs + ShortUri(uri) + " ", snapshot);
                    done(true, 0);
                    ShowStatus(Lang.T("Zu \"", "Added to \"") + pl.Title + Lang.T("\" hinzugefügt", "\""));
                });
            });
        }

        // The open playlist, if the song is shown in it and may be taken out
        private MediaItem PlaylistToTakeFrom(MediaItem item)
        {
            MediaItem pl = openPlaylist;
            return activeTab == "playlists" && backShown && pl != null && userId != "" && CanEditPlaylist(pl)
                && !string.IsNullOrEmpty(item.Uri) && item.ContextUri == pl.ContextUri ? pl : null;
        }

        private readonly HashSet<string> takingOut = new HashSet<string>(); // UI thread; on its way

        private void TakeOutOfOpenPlaylist(MediaItem pl, MediaItem item)
        {
            string key = pl.PlaylistId + " " + item.Uri;
            if (!takingOut.Add(key)) return;
            List<string> found = new List<string>();
            foreach (MediaItem m in filterOpen ? filterSource : trackList.Items) if (m.Uri == item.Uri) found.Add(m.ListedUri ?? m.Uri);
            RemoveFromPlaylist(pl, item.Uri, delegate { takingOut.Remove(key); }, found);
        }

        // UI thread. The song disappears from the playlist where it is shown or kept, the list stays where it is.
        private void DropFromLists(MediaItem pl, string uri)
        {
            Predicate<MediaItem> isGone = delegate(MediaItem m) { return !m.IsPlaylist && m.ContextUri == pl.ContextUri && m.Uri == uri; };
            bool shown = activeTab == "playlists" && backShown && openPlaylist != null && openPlaylist.ContextUri == pl.ContextUri;
            bool kept = pickFromItems != null && pickFromTab == "playlists" && pickFromBack && openPlaylist != null && openPlaylist.ContextUri == pl.ContextUri;
            if (!shown && !kept) return;
            List<MediaItem> whole = kept ? pickFromItems : filterOpen ? filterSource : trackList.Items;
            ListRest rest = kept ? pickFromRest : listRest;

            // Spotify finds a song to play by its place in the playlist
            HashSet<MediaItem> every = new HashSet<MediaItem>(whole);
            if (rest != null) every.UnionWith(rest.All);
            List<int> places = new List<int>();
            foreach (MediaItem m in every) if (isGone(m)) places.Add(m.TrackIndex);
            if (places.Count == 0) return;
            foreach (MediaItem m in every)
            {
                int before = 0;
                foreach (int place in places) if (place < m.TrackIndex) before++;
                m.TrackIndex -= before;
            }
            if (rest != null)
            {
                rest.All.RemoveAll(isGone);
                rest.Next = Math.Max(0, rest.Next - places.Count);
            }

            List<MediaItem> left = whole.FindAll(delegate(MediaItem m) { return !isGone(m); });
            string missing = Lang.T(", nicht alle geladen", ", not all loaded");
            string title = pl.Title + " (" + left.Count + Lang.T(" Titel)", " songs)");
            if (kept)
            {
                pickFromItems = left;
                pickFromHeader = title + (pickFromHeader.EndsWith(missing, StringComparison.Ordinal) ? missing : "");
                return;
            }
            float at = trackList.ScrollPosition;
            List<MediaItem> shownBefore = trackList.Items;
            if (filterOpen)
            {
                filterSource = left;
                ApplyFilter();
            }
            else trackList.SetItems(left, Lang.T("Diese Playlist ist leer", "This playlist is empty"));
            trackList.ScrollTo(at);
            trackList.CloseGaps(shownBefore, at);
            SetListTitle(title + (listTitle.EndsWith(missing, StringComparison.Ordinal) ? missing : ""));
        }

        // Takes out every copy of the song. listed: its entries, if they are known already
        private void RemoveFromPlaylist(MediaItem pl, string uri, Action<bool> done, List<string> listed = null)
        {
            RunAction(null, delegate
            {
                string answer, songs;
                List<string> found;
                try
                {
                    songs = SongsIfKnown(pl);
                    if (songs == null && listed == null) songs = ReadSongs(pl, delegate { return true; });
                    found = listed ?? FindSong(songs, uri);
                    List<object> items = new List<object>();
                    foreach (string entry in new HashSet<string>(found))
                    {
                        Dictionary<string, object> one = new Dictionary<string, object>();
                        one["uri"] = entry;
                        items.Add(one);
                    }
                    Dictionary<string, object> body = new Dictionary<string, object>();
                    body["items"] = items;
                    answer = items.Count == 0 ? "" : ApiRequestPatient("DELETE", "https://api.spotify.com/v1/playlists/" + Uri.EscapeDataString(pl.PlaylistId) + "/items", NewSerializer().Serialize(body));
                }
                catch
                {
                    SafeUi(delegate { done(false); });
                    throw;
                }
                string snapshot = answer == "" ? "" : SafeStr(NewSerializer().Deserialize<Dictionary<string, object>>(answer), "snapshot_id");
                MarkPlaylistUsed(pl.ContextUri, DateTime.UtcNow, snapshot);
                StringBuilder left = new StringBuilder(" ");
                foreach (string entry in (songs ?? "").Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (FindSong(" " + entry + " ", uri).Count == 0) left.Append(entry).Append(' ');
                }
                SafeUi(delegate
                {
                    NoteOwnChange(pl, -found.Count, songs == null ? null : left.ToString(), snapshot);
                    DropFromLists(pl, uri);
                    done(true);
                    ShowStatus(Lang.T("Aus \"", "Removed from \"") + pl.Title + Lang.T("\" entfernt", "\"") + (found.Count > 1 ? " (" + found.Count + "×)" : ""));
                });
            });
        }

        // --- Order of the playlists: last played or last changed first ---
        // Spotify does not send these times with the list, so the app keeps its own small file: playlists it sees
        // playing, the ones in the listening history (covers the phone), songs added here, and own playlists whose
        // version changed. For own playlists it asks once when the newest song was added.
        private sealed class PlaylistUsage
        {
            public DateTime UsedUtc = DateTime.MinValue;
            public string Snapshot = "";
        }

        private readonly Dictionary<string, PlaylistUsage> playlistUsage = new Dictionary<string, PlaylistUsage>(); // lock on itself
        private readonly string playlistUsagePath;
        private string lastMarkedPlaylist = "";

        private void LoadPlaylistUsage()
        {
            try
            {
                if (!File.Exists(playlistUsagePath)) return;
                foreach (string line in File.ReadAllLines(playlistUsagePath, Encoding.UTF8))
                {
                    string[] parts = line.Split('|');
                    long ticks;
                    if (parts.Length != 3 || !long.TryParse(parts[1], out ticks) || ticks < 0 || ticks > DateTime.MaxValue.Ticks) continue;
                    PlaylistUsage u = new PlaylistUsage();
                    u.UsedUtc = new DateTime(ticks, DateTimeKind.Utc);
                    u.Snapshot = parts[2];
                    playlistUsage[parts[0]] = u;
                }
            }
            catch (Exception ex) { DebugLog("Playlist order not read: " + ex.Message); }
        }

        private void SavePlaylistUsage() // call with the lock held
        {
            try
            {
                List<string> lines = new List<string>();
                foreach (KeyValuePair<string, PlaylistUsage> kv in playlistUsage) lines.Add(kv.Key + "|" + kv.Value.UsedUtc.Ticks + "|" + kv.Value.Snapshot);
                SaveLines(playlistUsagePath, lines);
            }
            catch { }
        }

        private PlaylistUsage UsageOf(string uri) // call with the lock held
        {
            PlaylistUsage u;
            if (!playlistUsage.TryGetValue(uri, out u)) playlistUsage[uri] = u = new PlaylistUsage();
            return u;
        }

        private void MarkPlaylistUsed(string uri, DateTime whenUtc, string snapshot)
        {
            if (string.IsNullOrEmpty(uri)) return;
            lock (playlistUsage)
            {
                PlaylistUsage u = UsageOf(uri);
                bool save = uri != lastMarkedPlaylist || !string.IsNullOrEmpty(snapshot) || (whenUtc - u.UsedUtc).TotalMinutes > 5;
                if (!save) return; // the player reports the same playlist every few seconds
                lastMarkedPlaylist = uri;
                if (whenUtc > u.UsedUtc) u.UsedUtc = whenUtc;
                if (!string.IsNullOrEmpty(snapshot)) u.Snapshot = snapshot;
                SavePlaylistUsage();
            }
        }

        // Runs in the background while the playlists load
        private void LoadRecentlyPlayedPlaylists()
        {
            try
            {
                string json = ApiRequest("GET", "https://api.spotify.com/v1/me/player/recently-played?limit=50", null);
                if (string.IsNullOrEmpty(json)) return;
                Dictionary<string, object> root = NewSerializer().Deserialize<Dictionary<string, object>>(json);
                IList plays = root != null && root.ContainsKey("items") ? root["items"] as IList : null;
                if (plays == null) return;
                lock (playlistUsage)
                {
                    foreach (object o in plays)
                    {
                        Dictionary<string, object> play = o as Dictionary<string, object>;
                        Dictionary<string, object> ctx = play != null && play.ContainsKey("context") ? play["context"] as Dictionary<string, object> : null;
                        if (SafeStr(ctx, "type") != "playlist") continue;
                        DateTime at;
                        if (!ParseUtc(SafeStr(play, "played_at"), out at)) continue;
                        PlaylistUsage u = UsageOf(SafeStr(ctx, "uri"));
                        if (at > u.UsedUtc) u.UsedUtc = at;
                    }
                    SavePlaylistUsage();
                }
            }
            catch (Exception ex) { DebugLog("Listening history not available for the playlist order: " + ex.Message); }
        }

        // Remembers the place Spotify gave each playlist and notices own ones that changed since the last look
        private void NotePlaylistChanges(List<MediaItem> list)
        {
            lock (playlistUsage)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    MediaItem pl = list[i];
                    pl.ListOrder = i;
                    // Spotify rewrites its own mixes all the time, so only own playlists count
                    if (userId == "" || pl.OwnerId != userId || string.IsNullOrEmpty(pl.SnapshotId)) continue;
                    PlaylistUsage u = UsageOf(pl.ContextUri);
                    if (u.Snapshot != "" && u.Snapshot != pl.SnapshotId) u.UsedUtc = DateTime.UtcNow;
                    u.Snapshot = pl.SnapshotId;
                }
                SavePlaylistUsage();
            }
            ReadLastAddedOnce(list);
        }

        private bool readingLastAdded = false;

        private void ReadLastAddedOnce(List<MediaItem> list)
        {
            if (readingLastAdded) return;
            List<MediaItem> open = new List<MediaItem>();
            lock (playlistUsage)
            {
                foreach (MediaItem pl in list)
                {
                    if (userId != "" && pl.OwnerId == userId && UsageOf(pl.ContextUri).UsedUtc == DateTime.MinValue) open.Add(pl);
                }
            }
            if (open.Count == 0) return;
            readingLastAdded = true;
            Task.Run(delegate
            {
                try
                {
                    foreach (MediaItem pl in open)
                    {
                        int total;
                        int.TryParse((pl.Duration ?? "").Split(' ')[0], out total);
                        DateTime at = new DateTime(1, DateTimeKind.Utc); // empty: known, but old
                        if (total > 0)
                        {
                            // New songs go to the end of a playlist
                            string json = ApiRequestPatient("GET", "https://api.spotify.com/v1/playlists/" + Uri.EscapeDataString(pl.PlaylistId)
                                + "/items?limit=1&fields=items(added_at)&offset=" + (total - 1), null);
                            Dictionary<string, object> root = json == "" ? null : NewSerializer().Deserialize<Dictionary<string, object>>(json);
                            IList songs = root != null && root.ContainsKey("items") ? root["items"] as IList : null;
                            DateTime parsed;
                            if (songs != null && songs.Count > 0 && ParseUtc(SafeStr(songs[0] as Dictionary<string, object>, "added_at"), out parsed)) at = parsed;
                        }
                        lock (playlistUsage)
                        {
                            PlaylistUsage u = UsageOf(pl.ContextUri);
                            if (at > u.UsedUtc) u.UsedUtc = at;
                        }
                        System.Threading.Thread.Sleep(300); // stay clear of the rate limit
                    }
                }
                catch (Exception ex) { DebugLog("Playlist times not complete, continues next time: " + ex.Message); }
                lock (playlistUsage) SavePlaylistUsage();
                SafeUi(delegate
                {
                    readingLastAdded = false;
                    // Show the order right away, unless the person is already further down in the list
                    if (activeTab == "playlists" && !backShown && !listLoading && trackList.ScrollPosition < 1f) ShowPlaylistsList();
                });
            });
        }

        private static bool ParseUtc(string s, out DateTime utc)
        {
            return DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out utc);
        }

        private void SortPlaylists(List<MediaItem> list)
        {
            lock (playlistUsage)
            {
                Dictionary<MediaItem, DateTime> used = new Dictionary<MediaItem, DateTime>();
                for (int i = 0; i < list.Count; i++)
                {
                    PlaylistUsage u;
                    used[list[i]] = playlistUsage.TryGetValue(list[i].ContextUri, out u) ? u.UsedUtc : DateTime.MinValue;
                }
                list.Sort(delegate(MediaItem a, MediaItem b)
                {
                    int c = used[b].CompareTo(used[a]);
                    return c != 0 ? c : a.ListOrder.CompareTo(b.ListOrder);
                });
            }
        }

        // --- Queue ---
        private void AddToQueue(MediaItem item)
        {
            RunAction(Lang.T("Als Nächstes: ", "Up next: ") + item.Title, delegate
            {
                ApiRequestPatient("POST", AppendQueryParam("https://api.spotify.com/v1/me/player/queue?uri=" + Uri.EscapeDataString(item.Uri), "device_id", GetControlDeviceId()), null);
                lock (autoplayLock) { userQueued.Add(item.Uri); }
                lock (wantedLock)
                {
                    wantedGone.Remove(item.Uri);
                    if (wantedNext != null) wantedNext.Insert(0, item);
                }
                lastQueueAddUtc = DateTime.UtcNow;
                SafeUi(delegate { if (activeTab == "queue") LoadQueueAsync(true); });
            });
        }

        // quiet: refresh in place after a song change, without the loading text
        private void LoadQueueAsync(bool quiet)
        {
            int gen = ++viewGeneration;
            activeTab = "queue";
            showingRecentSearches = false;
            UpdateTabStyles();
            if (!quiet)
            {
                SetDrawerHeader(Lang.T("Warteschlange wird geladen...", "Loading the queue..."), false);
                trackList.ClearItems(Lang.T("Warteschlange wird geladen...", "Loading the queue..."));
            }
            Task.Run(delegate
            {
                List<MediaItem> list = new List<MediaItem>();
                bool failed = false;
                try
                {
                    // Spotify lists a newly queued song only after a moment
                    double sinceAddMs = (DateTime.UtcNow - lastQueueAddUtc).TotalMilliseconds;
                    if (sinceAddMs < 2000 && !EngineAnswers) System.Threading.Thread.Sleep(2000 - (int)Math.Max(0, sinceAddMs));
                    string json = ApiRequestPatient("GET", "https://api.spotify.com/v1/me/player/queue", null);
                    Dictionary<string, object> root = json == "" ? null : NewSerializer().Deserialize<Dictionary<string, object>>(json);
                    IList queue = root != null && root.ContainsKey("queue") ? root["queue"] as IList : null;
                    List<string> mine;
                    List<MediaItem> similar;
                    lock (autoplayLock)
                    {
                        mine = new List<string>(userQueued);
                        similar = isAutoplay ? new List<MediaItem>(pendingAutoplay) : new List<MediaItem>();
                    }
                    // Similar songs are handed to Spotify late and then play after everything already queued.
                    // Spotify does not mark where queued songs end and the album goes on, so look for our own ones.
                    int queuedEnd = 0;
                    for (int m = 0; queue != null && m < mine.Count; m++)
                    {
                        for (int i = 0; i < queue.Count; i++)
                        {
                            if (SafeStr(queue[i] as Dictionary<string, object>, "uri") != mine[m]) continue;
                            queuedEnd = Math.Max(queuedEnd, i + 1);
                            break;
                        }
                    }
                    for (int i = 0; queue != null && i <= queue.Count; i++)
                    {
                        if (i == queuedEnd) list.AddRange(similar);
                        if (i == queue.Count) break;
                        // A click plays the song at once. Songs of the running playlist or album stay in it.
                        MediaItem mi = ParseTrack(queue[i] as Dictionary<string, object>, i < queuedEnd ? null : playingContextUri, i);
                        if (mi != null) list.Add(mi);
                    }
                    list = InWantedOrder(list);
                }
                catch (Exception ex)
                {
                    failed = true;
                    DebugLog("LoadQueueAsync failed: " + ex.Message);
                }
                SafeUi(delegate
                {
                    if (gen != viewGeneration || (failed && quiet)) return;
                    ShowQueueList(list, quiet, failed ? Lang.T("Laden hat nicht geklappt, siehe Fehlerprotokoll", "Loading failed, see the error log") : Lang.T("Die Warteschlange ist leer", "The queue is empty"));
                });
            });
        }

        private void ShowQueueList(List<MediaItem> list, bool keepPlace, string emptyText)
        {
            float place = keepPlace ? trackList.ScrollPosition : 0f;
            PopulateList(list, Lang.T("Als Nächstes (", "Up next (") + list.Count + ")" + (list.Count > 1 ? Lang.T(" • zum Sortieren ziehen", " • drag to reorder") : ""), false, emptyText);
            if (place > 0f) trackList.ScrollTo(place);
        }

        // --- Order of the queue ---
        // Spotify has no call to move a song in the queue, and the built-in player refuses free lists of songs. The app
        // therefore remembers the wanted order. Shortly before a song ends it queues the wanted next one, unless that
        // comes anyway. Songs that already had their turn come up once more later on and are skipped then.
        // Everything in wantedNext and wantedGone is guarded by wantedLock.
        private readonly object wantedLock = new object();
        private volatile List<MediaItem> wantedNext = null;           // null: Spotify's own order counts
        private readonly HashSet<string> wantedGone = new HashSet<string>();
        private int wantedGen = 0;
        private string wantedContext = "";
        private string wantedPlanned = "";                            // song whose end has been prepared (UI thread)
        private int wantedPlanGen = 0;
        private volatile bool wantedMoving = false;                   // the app is skipping right now
        private volatile List<string> wantedOver = new List<string>(); // songs Spotify still has before the wanted one
        private volatile List<string> wantedPassing = null;           // they are being passed: seen by a poll, but not played

        // UI thread, after a song was dropped at another place
        private void ApplyQueueOrder(List<MediaItem> order)
        {
            viewGeneration++; // a queue that is still loading has the old order
            lock (autoplayLock)
            {
                pendingAutoplay = new List<MediaItem>(); // they are part of the shown order
                pendingAutoplaySeed = "";
            }
            lock (wantedLock)
            {
                if (wantedNext == null) wantedGone.Clear();
                if (currentTrackUri != "") wantedGone.Add(currentTrackUri);
                wantedNext = order.FindAll(delegate(MediaItem m) { return !string.IsNullOrEmpty(m.Uri) && m.Uri != currentTrackUri; });
                foreach (MediaItem m in wantedNext) wantedGone.Remove(m.Uri);
            }
            wantedGen = autoplayGeneration;
            wantedContext = playingContextUri;
            wantedPlanned = "";
            wantedPlanGen++;
            ShowStatus(Lang.T("Reihenfolge geändert", "Order changed"));
            PlanWantedNext();
        }

        private void ForgetWantedOrder()
        {
            lock (wantedLock)
            {
                wantedNext = null;
                wantedGone.Clear();
            }
            wantedPlanned = "";
            wantedPlanGen++;
            wantedPassing = null;
        }

        // UI thread, after every poll
        private void CheckWantedOrder(string before, string uri, bool songChanged)
        {
            if (wantedNext == null) return;
            // Something else was started, here or on the phone
            if (wantedGen != autoplayGeneration || (playingContextUri != wantedContext && !string.IsNullOrEmpty(playingContextUri) && !string.IsNullOrEmpty(wantedContext))) { ForgetWantedOrder(); return; }
            if (songChanged)
            {
                bool again;
                List<string> over = wantedPassing;
                lock (wantedLock)
                {
                    if (wantedNext == null) return; // the background thread has just finished with it
                    if (before != "" && (over == null || !over.Contains(before))) wantedGone.Add(before);
                    if (over != null && over.Contains(uri)) return; // only on the way to the wanted song, its turn comes later
                    wantedPassing = null;
                    int at = wantedNext.FindIndex(delegate(MediaItem m) { return m.Uri == uri; });
                    if (at >= 0) wantedNext.RemoveAt(at);
                    again = at < 0 && wantedGone.Contains(uri);
                    wantedGone.Add(uri);
                }
                wantedPlanned = "";
                wantedPlanGen++;
                // It had its turn already and nobody went back to it: the preparation came too late
                if (again && !wantedMoving && isPlaying && (DateTime.UtcNow - skippedBackUtc).TotalSeconds > 8)
                {
                    SkipToWanted();
                    return;
                }
            }
            PlanWantedNext();
        }

        private void PlanWantedNext()
        {
            if (wantedNext == null || !isPlaying || wantedMoving || wantedPlanned == currentTrackUri || repeatMode == "track" || sleepEndOfTrack) return;
            int left = SongLeftMs();
            if (left > 12000 || left < 1500) return; // a later poll plans it
            wantedPlanned = currentTrackUri;
            int gen = ++wantedPlanGen;
            Task.Run(delegate
            {
                try
                {
                    int skips = PrepareWantedNext();
                    if (skips <= 0) return;
                    int wait = 0;
                    SafeUi(delegate
                    {
                        wait = SongLeftMs() - 700;
                        Task.Run(delegate
                        {
                            System.Threading.Thread.Sleep(Math.Max(0, Math.Min(wait, 15000)));
                            SafeUi(delegate { if (gen == wantedPlanGen && isPlaying && repeatMode != "track" && !sleepEndOfTrack && SongLeftMs() < 2500) SkipSongs(skips + 1); });
                        });
                    });
                }
                catch (Exception ex) { DebugLog("Queue order, next song not prepared: " + ex.Message); }
            });
        }

        // Next button, or a song that must not play again
        private void SkipToWanted()
        {
            wantedPlanGen++;
            wantedMoving = true;
            RunAction(null, delegate
            {
                int skips = 0;
                try { skips = PrepareWantedNext(); }
                catch (Exception ex) { DebugLog("Queue order: " + ex.Message); }
                SafeUi(delegate { SkipSongs(skips + 1); });
            });
        }

        // Background thread. Makes sure that the wanted song comes next and returns how many others are still before it.
        private int PrepareWantedNext()
        {
            string running;
            List<string> queue = ReadQueueUris(out running);
            string next = null;
            wantedOver = new List<string>();
            lock (wantedLock)
            {
                if (wantedNext == null) return 0;
                if (running != "" && wantedNext.Count > 0 && wantedNext[0].Uri == running)
                {
                    // It has just started by itself and no poll has seen it yet; otherwise it would play twice
                    wantedNext.RemoveAt(0);
                    wantedGone.Add(running);
                }
                lock (autoplayLock)
                {
                    foreach (MediaItem m in pendingAutoplay)
                    {
                        string found = m.Uri;
                        if (!wantedGone.Contains(found) && !wantedNext.Exists(delegate(MediaItem w) { return w.Uri == found; })) wantedNext.Add(m);
                    }
                    pendingAutoplay = new List<MediaItem>();
                    pendingAutoplaySeed = "";
                }
                if (queue.Count > 0)
                {
                    string first = queue[0];
                    // A song nobody knows here was queued on the phone: it goes first, as Spotify does it
                    if (!wantedGone.Contains(first) && !wantedNext.Exists(delegate(MediaItem w) { return w.Uri == first; })) return 0;
                }
                if (wantedNext.Count > 0) next = wantedNext[0].Uri;
                int before = 0;
                while (before < queue.Count && queue[before] != next && wantedGone.Contains(queue[before])) before++;
                wantedOver = queue.GetRange(0, before);
                if (next == null)
                {
                    if (before == 0) wantedNext = null; // from here on Spotify's order is right again
                    return before < queue.Count ? before : 0;
                }
                if (before < queue.Count && queue[before] == next) return before;
            }
            ApiRequestPatient("POST", AppendQueryParam("https://api.spotify.com/v1/me/player/queue?uri=" + Uri.EscapeDataString(next), "device_id", GetControlDeviceId()), null);
            System.Threading.Thread.Sleep(EngineAnswers ? 250 : 1300); // Spotify lists it only after a moment
            queue = ReadQueueUris(out running);
            int ahead = Math.Max(0, queue.IndexOf(next));
            wantedOver = queue.GetRange(0, ahead);
            return ahead;
        }

        // UI thread. Several songs in a row are passed silently.
        private void SkipSongs(int count)
        {
            wantedMoving = true;
            wantedPassing = count > 1 ? wantedOver : null;
            bool hush = count > 1 && !isMuted && !otherDevicePlaying && chosenDeviceId == "" && DateTime.UtcNow >= rateLimitUntilUtc;
            float volume = volSlider.Value;
            if (hush) hushing = true;
            RunAction(null, delegate
            {
                bool through = false;
                try
                {
                    rapidSkipCount = 0;
                    lastObservedTrackUri = "";
                    manualSkipUtc = DateTime.UtcNow;
                    if (hush)
                    {
                        lastVolWrite = DateTime.UtcNow.AddSeconds(8); // the slider stays where it is
                        hushedVolume = volume;
                        AudioMixerHelper.SetAppVolume(EngineProcess, 0f);
                    }
                    string url = AppendQueryParam("https://api.spotify.com/v1/me/player/next", "device_id", GetControlDeviceId());
                    for (int i = 0; i < count; i++)
                    {
                        ApiRequestPatient("POST", url, null);
                        if (i < count - 1) System.Threading.Thread.Sleep(120);
                    }
                    through = true;
                    System.Threading.Thread.Sleep(hush ? 350 : 200);
                }
                finally
                {
                    if (!through) wantedPassing = null; // stopped on the way: that song really plays now
                    if (hush)
                    {
                        hushedVolume = -1f;
                        AudioMixerHelper.SetAppVolume(EngineProcess, isMuted ? 0f : volSlider.Value);
                        lastVolWrite = DateTime.UtcNow;
                        hushing = false;
                    }
                    SafeUi(delegate { PollNowPlayingAsync(); });
                    System.Threading.Thread.Sleep(900);
                    wantedMoving = false;
                    SafeUi(delegate { PollNowPlayingAsync(); });
                }
            });
        }

        // The list as it will really play. Background thread.
        private List<MediaItem> InWantedOrder(List<MediaItem> list)
        {
            lock (wantedLock)
            {
                if (wantedNext == null || wantedGen != autoplayGeneration) return list;
                List<MediaItem> result = new List<MediaItem>(wantedNext);
                HashSet<string> known = new HashSet<string>(wantedGone);
                foreach (MediaItem m in wantedNext) known.Add(m.Uri);
                bool front = true;
                int added = 0;
                foreach (MediaItem m in list)
                {
                    if (known.Contains(m.Uri)) { front = false; continue; }
                    if (front) result.Insert(added++, m); // queued on the phone
                    else result.Add(m);
                }
                return result;
            }
        }

        private List<string> ReadQueueUris(out string running)
        {
            running = "";
            List<string> uris = EngineAnswers ? engineLink.QueueUris(out running) : null;
            if (uris != null) return uris;
            uris = new List<string>();
            string json = ApiRequestPatient("GET", "https://api.spotify.com/v1/me/player/queue", null);
            Dictionary<string, object> root = string.IsNullOrEmpty(json) ? null : NewSerializer().Deserialize<Dictionary<string, object>>(json);
            running = root != null && root.ContainsKey("currently_playing") ? SafeStr(root["currently_playing"] as Dictionary<string, object>, "uri") : "";
            IList queue = root != null && root.ContainsKey("queue") ? root["queue"] as IList : null;
            for (int i = 0; queue != null && i < queue.Count; i++) uris.Add(SafeStr(queue[i] as Dictionary<string, object>, "uri"));
            return uris;
        }
        // --- Repeat ---
        private void SetRepeatButton(string mode)
        {
            if (mode != "track") { repeatOnce = false; repeatAskedUri = ""; }
            string glyph = mode != "track" ? "🔁" : repeatOnce ? "🔂" : "♾";
            if (repeatMode == mode && btnRepeat.Glyph == glyph) return;
            repeatMode = mode;
            btnRepeat.Glyph = glyph;
            btnRepeat.IsActive = mode != "off";
            btnRepeat.Invalidate();
        }

        // One click: the song once more. Spotify only knows "again and again", so that is switched on and off again as soon
        // as the song has started from the beginning.
        private bool repeatOnce = false;
        private bool repeatWasEndless = false;    // before the first of two quick clicks
        private DateTime repeatClickUtc = DateTime.MinValue;
        private readonly object repeatLock = new object();

        // Spotify repeats only inside an album or playlist. A song of Autoplay has none behind it, there the player
        // state forbids it (disallows: toggling_repeat_context, toggling_repeat_track). Such a song is repeated by
        // the app: it jumps back to the start shortly before the end.
        private volatile string repeatUri = "";   // song the app repeats; empty: Spotify does it, or nobody
        private string repeatAlbum = "";
        private bool repeatReturned = false;      // the app has started the song again itself
        private bool repeatSlipped = false;       // the next song has started by itself while a jump was on its way
        private string currentAlbumUri = "";
        private string serverRepeat = "off";
        private string repeatAskedUri = "";
        private DateTime repeatAskedUtc = DateTime.MinValue;
        private volatile int repeatAskGen = 0;
        private int repeatGen = 0;                // makes a planned jump void
        private DateTime repeatHoldUtc = DateTime.MinValue; // until then the last jump is still on its way

        private void StopAppRepeat()
        {
            if (repeatUri == "") return;
            repeatUri = "";
            repeatGen++;
            SetRepeatButton(serverRepeat);
        }

        private void StartAppRepeat(string uri)
        {
            if (uri == "" || uri != currentTrackUri) { SetRepeatButton(serverRepeat); return; }
            repeatUri = uri;
            repeatAlbum = currentAlbumUri;
            repeatSlipped = false;
            repeatReturned = false;
            repeatHoldUtc = DateTime.MinValue;
            SetRepeatButton("track");
            ScheduleAppRepeat();
        }

        private int SongLeftMs()
        {
            return isPlaying ? currentDurationMs - lastProgressMs - (int)(DateTime.UtcNow - lastProgressUtc).TotalMilliseconds : int.MaxValue;
        }

        // UI thread, after every poll
        private void NoteServerRepeat(string mode, string uri)
        {
            serverRepeat = mode;
            if (repeatUri != "" && mode != "track") return; // the button shows the repeat of the app
            repeatUri = "";
            double asked = (DateTime.UtcNow - repeatAskedUtc).TotalSeconds;
            if (asked < 3) return; // may still be the state before the click
            if (asked < 12 && repeatMode == "track" && mode != "track" && uri == repeatAskedUri)
            {
                StartAppRepeat(uri); // Spotify took the request, but does not do it
                return;
            }
            SetRepeatButton(mode);
        }

        // UI thread, after every poll. songEnded: the song before was at its end, nobody skipped it. restarted: it runs from the beginning again.
        private void CheckSongRepeat(string uri, bool songEnded, bool restarted)
        {
            if (repeatUri == "")
            {
                if (repeatMode != "track" || repeatAskedUri == "") return; // not switched on here
                if (uri != repeatAskedUri || (repeatOnce && restarted)) EndSongRepeat(); // another song was picked, or it had its second turn
                return;
            }
            if (uri == repeatUri)
            {
                if (repeatOnce && (restarted || repeatReturned)) { EndSongRepeat(); return; }
                repeatSlipped = false;
                ScheduleAppRepeat();
            }
            else if (DateTime.UtcNow < repeatHoldUtc) repeatSlipped |= songEnded; // only this poll sees the change
            else if (songEnded || repeatSlipped) PlayRepeatedAgain(uri);
            else StopAppRepeat();
        }

        private void ScheduleAppRepeat()
        {
            int gen = ++repeatGen;
            if (repeatUri == "" || !isPlaying || sleepEndOfTrack || DateTime.UtcNow < repeatHoldUtc) return;
            int left = SongLeftMs();
            if (left > 9000) return; // a later poll plans it
            Task.Run(delegate
            {
                System.Threading.Thread.Sleep(Math.Max(0, left - 700));
                SafeUi(delegate { if (gen == repeatGen && repeatUri == currentTrackUri && isPlaying && !sleepEndOfTrack && SongLeftMs() < 2500) JumpToStart(); });
            });
        }

        private void JumpToStart()
        {
            repeatHoldUtc = DateTime.UtcNow.AddSeconds(3);
            Task.Run(delegate
            {
                try
                {
                    // Not patient: later it would hit the next song. If it fails, the next poll starts the song again.
                    ApiRequest("PUT", AppendQueryParam("https://api.spotify.com/v1/me/player/seek?position_ms=0", "device_id", GetControlDeviceId()), null);
                    System.Threading.Thread.Sleep(500);
                }
                catch (Exception ex)
                {
                    DebugLog("Repeat, jump to the start failed: " + ex.Message);
                    System.Threading.Thread.Sleep(1300); // no second try, the song is over by then
                }
                repeatHoldUtc = DateTime.MinValue;
                SafeUi(delegate { PollNowPlayingAsync(); });
            });
        }

        // The jump came too late and the next song is already running
        private void PlayRepeatedAgain(string slipped)
        {
            string uri = repeatUri;
            repeatSlipped = false;
            repeatReturned = true;
            repeatHoldUtc = DateTime.UtcNow.AddSeconds(6);
            string context = playingContextUri ?? repeatAlbum; // the built-in player refuses free lists of songs
            RunAction(null, delegate
            {
                try
                {
                    Dictionary<string, object> body = new Dictionary<string, object>();
                    if (!string.IsNullOrEmpty(context))
                    {
                        Dictionary<string, object> offset = new Dictionary<string, object>();
                        offset["uri"] = uri;
                        body["context_uri"] = context;
                        body["offset"] = offset;
                    }
                    else body["uris"] = new string[] { uri, slipped }; // the next song stays the next song
                    manualSkipUtc = DateTime.UtcNow; // not a playback fault
                    ApiRequestPatient("PUT", AppendQueryParam("https://api.spotify.com/v1/me/player/play", "device_id", GetControlDeviceId()), NewSerializer().Serialize(body));
                }
                catch
                {
                    SafeUi(StopAppRepeat);
                    throw;
                }
                System.Threading.Thread.Sleep(500);
                SafeUi(delegate { PollNowPlayingAsync(); });
            });
        }

        // One click: the song once more, or off if something is repeated. Two quick clicks: again and again, or off if it was that already
        private void ToggleRepeat()
        {
            bool quick = (DateTime.UtcNow - repeatClickUtc).TotalMilliseconds < SystemInformation.DoubleClickTime + 150;
            repeatClickUtc = quick ? DateTime.MinValue : DateTime.UtcNow;
            if (quick && !repeatWasEndless && currentTrackUri != "")
            {
                repeatOnce = false;
                if (repeatMode != "track") { AskRepeat("track", true); return; }
                SetRepeatButton("track");
                ShowStatus(RepeatText());
                return;
            }
            if (quick && repeatMode == "off") return;
            repeatWasEndless = repeatMode == "track" && !repeatOnce;
            if (repeatMode != "off") { AskRepeat("off", true); return; }
            if (currentTrackUri == "") { ShowStatus(Lang.T("Es läuft gerade kein Song", "No song is playing")); return; }
            repeatOnce = true;
            AskRepeat("track", true);
        }
        private void ToggleRepeatAll()
        {
            if (repeatMode != "context" && repeatBlocked) { ShowStatus(Lang.T("Geht nur bei einer Playlist oder einem Album", "Only works with a playlist or an album")); return; }
            AskRepeat(repeatMode == "context" ? "off" : "context", true);
        }

        // Skipped, another song picked, or repeated once
        private void EndSongRepeat()
        {
            if (repeatMode == "track") AskRepeat("off", false);
        }

        private string RepeatText()
        {
            return repeatMode == "off" ? Lang.T("Wiederholen aus", "Repeat off")
                : repeatMode == "context" ? Lang.T("Playlist oder Album wird wiederholt", "Repeating the playlist or album")
                : repeatOnce ? Lang.T("Song wird einmal wiederholt", "Repeating this song once")
                : Lang.T("Song wird immer wiederholt", "Repeating this song again and again");
        }

        private void AskRepeat(string next, bool tell)
        {
            string before = repeatMode;
            string uri = currentTrackUri;
            bool byApp = repeatUri != "";
            int asked = ++repeatAskGen;
            repeatAskedUtc = DateTime.UtcNow;
            repeatUri = "";
            repeatGen++;
            SetRepeatButton(next);
            if (next == "track") repeatAskedUri = uri;
            if (next == "track" && repeatTrackBlocked)
            {
                StartAppRepeat(uri);
                ShowStatus(RepeatText());
                return;
            }
            if (next == "off" && byApp && serverRepeat == "off") { if (tell) ShowStatus(RepeatText()); return; }
            RunAction(null, delegate
            {
                try
                {
                    lock (repeatLock) // one after the other, and only the last click counts
                    {
                        if (asked != repeatAskGen) return;
                        ApiRequestPatient("PUT", AppendQueryParam("https://api.spotify.com/v1/me/player/repeat?state=" + next, "device_id", GetControlDeviceId()), null);
                    }
                    SafeUi(delegate
                    {
                        if (asked != repeatAskGen) return;
                        serverRepeat = next;
                        if (tell) ShowStatus(RepeatText());
                    });
                }
                catch (Exception ex)
                {
                    int code;
                    ReadWebExceptionDetails(ex as WebException, out code);
                    if (code == 403 && next == "track")
                    {
                        SafeUi(delegate { if (asked == repeatAskGen) { StartAppRepeat(uri); ShowStatus(RepeatText()); } });
                        return;
                    }
                    SafeUi(delegate { if (asked == repeatAskGen) SetRepeatButton(before); });
                    throw;
                }
            });
        }
        // --- Playback device ---
        private class PlayDevice
        {
            public string Id, Name;
            public bool ThisPc, Active, Usable;
        }

        // Last known list: the menu opens with it at once and is brought up to date while it is open
        private List<PlayDevice> knownDevices = new List<PlayDevice>();
        private int deviceMenuGen = 0;
        private int switchGen = 0;
        private bool deviceMenuWasOpen = false; // the click that closes the menu must not open it again
        private DateTime deviceMenuClosedUtc = DateTime.MinValue;

        private void ShowDeviceMenu()
        {
            int gen = ++deviceMenuGen;
            int account = accountGeneration;
            ContextMenuStrip m = NewMenu(true);
            m.Closed += delegate { deviceMenuGen++; deviceMenuClosedUtc = DateTime.UtcNow; };
            FillDeviceMenu(m, Lang.T("Suche Geräte...", "Looking for devices..."));
            m.Show(btnDevice, new Point(btnDevice.Width, -S(4)), ToolStripDropDownDirection.AboveLeft);

            Task.Run(delegate
            {
                DateTime end = DateTime.UtcNow.AddSeconds(60);
                while (gen == deviceMenuGen && DateTime.UtcNow < end)
                {
                    double wait = 2500;
                    try
                    {
                        List<PlayDevice> found = ReadDevices(ApiRequest("GET", "https://api.spotify.com/v1/me/player/devices", null));
                        SafeUi(delegate
                        {
                            if (account != accountGeneration) return;
                            knownDevices = found;
                            if (gen != deviceMenuGen || m.IsDisposed) return;
                            bool others = false;
                            foreach (PlayDevice d in found) others |= !d.ThisPc;
                            RefillDeviceMenu(m, others ? "" : Lang.T("Keine weiteren Geräte gefunden", "No other devices found"));
                        });
                        return;
                    }
                    catch (Exception ex)
                    {
                        int code;
                        ReadWebExceptionDetails(ex as WebException, out code);
                        DebugLog("Device menu: HTTP " + code + " " + ex.Message);
                        if (code == 429) wait = Math.Max(500, (rateLimitUntilUtc - DateTime.UtcNow).TotalMilliseconds + 300);
                    }
                    SafeUi(delegate { if (gen == deviceMenuGen && !m.IsDisposed) RefillDeviceMenu(m, Lang.T("Einen Moment, Geräte laden gleich...", "One moment, loading devices...")); });
                    DateTime next = DateTime.UtcNow.AddMilliseconds(wait);
                    while (gen == deviceMenuGen && DateTime.UtcNow < next) System.Threading.Thread.Sleep(100);
                }
            });
        }

        private List<PlayDevice> ReadDevices(string json)
        {
            if (json == null) throw new InvalidOperationException("not logged in");
            List<PlayDevice> found = new List<PlayDevice>();
            Dictionary<string, object> root = NewSerializer().Deserialize<Dictionary<string, object>>(json);
            IList devs = root != null && root.ContainsKey("devices") ? root["devices"] as IList : null;
            for (int i = 0; devs != null && i < devs.Count; i++)
            {
                Dictionary<string, object> d = devs[i] as Dictionary<string, object>;
                if (d == null) continue;
                PlayDevice p = new PlayDevice();
                p.Id = SafeStr(d, "id");
                p.Name = SafeStr(d, "name").Trim();
                p.ThisPc = IsThisPc(p.Name);
                p.Active = SafeStr(d, "is_active") == "True";
                p.Usable = p.Id != "" && SafeStr(d, "is_restricted") != "True";
                // The engine that is not in use stays in Spotify's list for a while
                if (!p.ThisPc && p.Name.StartsWith("Spotify Lite", StringComparison.OrdinalIgnoreCase)) continue;
                if (p.Name == "" || Regex.IsMatch(p.Name, "^[0-9a-fA-F-]{24,}$")) p.Name = NameForType(SafeStr(d, "type"));
                found.Add(p);
            }
            return found;
        }

        // Some devices have no name, only a long number
        private static string NameForType(string type)
        {
            switch (type.ToLowerInvariant())
            {
                case "computer": return Lang.T("Computer ohne Namen", "Computer without a name");
                case "smartphone": return Lang.T("Handy ohne Namen", "Phone without a name");
                case "tablet": return Lang.T("Tablet ohne Namen", "Tablet without a name");
                case "tv": return Lang.T("Fernseher ohne Namen", "TV without a name");
                case "speaker": return Lang.T("Lautsprecher ohne Namen", "Speaker without a name");
                default: return Lang.T("Gerät ohne Namen", "Device without a name");
            }
        }

        private void FillDeviceMenu(ContextMenuStrip m, string note)
        {
            PlayDevice own = null;
            foreach (PlayDevice d in knownDevices) if (d.ThisPc && own == null) own = d;
            ToolStripMenuItem pc = new ToolStripMenuItem(Lang.T("Dieser PC (Spotify Lite)", "This PC (Spotify Lite)"));
            pc.Checked = own != null && own.Active;
            pc.Click += delegate
            {
                if (own != null && own.Usable) SwitchDevice(own);
                else if (IsSpotifyPlayerRunning())
                {
                    // Runs, but Spotify has not sent the list yet
                    BackToThisPc();
                    RunAction(null, delegate
                    {
                        lock (deviceLock) cachedSpotifyLiteDeviceId = "";
                        bool there = EnsureSpotifyLiteDeviceId(true, true) != "";
                        SafeUi(delegate { if (there) PollNowPlayingAsync(); else RestartHiddenBackend(false); });
                    });
                }
                else { chosenDeviceId = ""; RestartHiddenBackend(false); }
            };
            m.Items.Add(pc);
            foreach (PlayDevice d in knownDevices)
            {
                if (d.ThisPc) continue;
                PlayDevice device = d;
                ToolStripMenuItem mi = new ToolStripMenuItem(MenuText(d.Name.Length > 40 ? d.Name.Substring(0, 39) + "…" : d.Name));
                mi.Checked = d.Active;
                mi.Enabled = d.Usable;
                mi.Click += delegate { SwitchDevice(device); };
                m.Items.Add(mi);
            }
            if (note == "") return;
            ToolStripMenuItem info = new ToolStripMenuItem(note);
            info.Enabled = false;
            m.Items.Add(info);
        }

        // While it is open: keeps its lower edge, which is next to the button
        private void RefillDeviceMenu(ContextMenuStrip m, string note)
        {
            if (!m.Visible) return;
            Rectangle before = m.Bounds;
            bool above = before.Bottom <= btnDevice.PointToScreen(Point.Empty).Y + 1;
            m.SuspendLayout();
            List<ToolStripItem> old = new List<ToolStripItem>();
            foreach (ToolStripItem i in m.Items) old.Add(i);
            m.Items.Clear();
            FillDeviceMenu(m, note);
            bool marks = false;
            foreach (ToolStripItem i in m.Items) marks |= ((ToolStripMenuItem)i).Checked;
            m.ShowImageMargin = marks;
            m.ResumeLayout(true);
            foreach (ToolStripItem i in old) i.Dispose();
            Rectangle wa = Screen.FromRectangle(before).WorkingArea;
            m.Location = new Point(Math.Max(wa.Left, before.Right - m.Width), above ? Math.Max(wa.Top, before.Bottom - m.Height) : before.Top);
        }

        private void SwitchDevice(PlayDevice device)
        {
            int gen = ++switchGen; // of several quick clicks the last one counts
            bool play = isPlaying;
            string before = chosenDeviceId;
            chosenDeviceId = device.ThisPc ? "" : device.Id;
            chosenDeviceUtc = DateTime.UtcNow;
            foreach (PlayDevice d in knownDevices) d.Active = d == device;
            string name = device.ThisPc ? Lang.T("Dieser PC", "This PC") : device.Name;
            ShowStatus(Lang.T("Wechsle zu: ", "Switching to: ") + name);
            RunAction(null, delegate
            {
                Dictionary<string, object> body = new Dictionary<string, object>();
                body["device_ids"] = new string[] { device.Id };
                body["play"] = play;
                try
                {
                    ApiRequestPatient("PUT", "https://api.spotify.com/v1/me/player", NewSerializer().Serialize(body), delegate { return gen == switchGen; });
                }
                catch (Exception ex)
                {
                    if (gen != switchGen) return;
                    chosenDeviceId = before;
                    int code;
                    ReadWebExceptionDetails(ex as WebException, out code);
                    SafeUi(delegate { knownDevices = new List<PlayDevice>(); });
                    if (code != 404) throw;
                    DebugLog("Device is gone: HTTP 404");
                    SafeUi(delegate { ShowStatus(Lang.T("Dieses Gerät ist nicht mehr erreichbar", "This device is not available any more")); });
                    return;
                }
                if (gen != switchGen) return;
                lock (deviceLock) { cachedSpotifyLiteActive = device.ThisPc; }
                otherDevicePlaying = play && !device.ThisPc;
                SafeUi(delegate { ShowStatus(Lang.T("Spielt jetzt auf: ", "Now playing on: ") + name); });
                System.Threading.Thread.Sleep(600);
                SafeUi(delegate { PollNowPlayingAsync(); });
            });
        }

        // Waits until the normal Spotify app on this PC is in the list of devices and plays through it from then on
        private void SwitchToSpotifyApp()
        {
            int gen = ++switchGen; // a device picked by hand meanwhile counts more
            int account = accountGeneration;
            ShowStatus(Lang.T("Warte auf die Spotify-App...", "Waiting for the Spotify app..."));
            Task.Run(delegate
            {
                DateTime end = DateTime.UtcNow.AddSeconds(90);
                while (gen == switchGen && account == accountGeneration && DateTime.UtcNow < end)
                {
                    try
                    {
                        List<PlayDevice> found = ReadDevices(ApiRequestPatient("GET", "https://api.spotify.com/v1/me/player/devices", null));
                        PlayDevice app = found.Find(IsSpotifyApp);
                        if (app != null)
                        {
                            SafeUi(delegate
                            {
                                if (gen != switchGen || account != accountGeneration) return;
                                knownDevices = found;
                                SwitchDevice(app);
                            });
                            return;
                        }
                    }
                    catch (Exception ex) { DebugLog("Waiting for the Spotify app: " + ex.Message); }
                    System.Threading.Thread.Sleep(3000);
                }
                SafeUi(delegate { if (gen == switchGen && account == accountGeneration) ShowStatus(Lang.T("Spotify-App nicht gefunden. Dasselbe Konto?", "Spotify app not found. Same account?")); });
            });
        }

        // Device for starting music: the one picked in the device menu, otherwise always this PC.
        private string GetStartDeviceId()
        {
            string chosen = chosenDeviceId;
            return chosen != "" ? chosen : EnsureSpotifyLiteDeviceId(true, false);
        }

        // --- Sleep timer (uses the poll timer, no thread or timer of its own) ---
        private void SetSleepTimer(int minutes, bool endOfTrack)
        {
            sleepGeneration++;
            sleepAtUtc = minutes > 0 ? DateTime.UtcNow.AddMinutes(minutes) : DateTime.MaxValue;
            sleepEndOfTrack = endOfTrack;
            sleepTrackUri = endOfTrack ? currentTrackUri : "";
            sleepLastRemainingMs = int.MaxValue;
            ShowStatus(endOfTrack ? Lang.T("Stoppt am Ende dieses Songs", "Stops after this song")
                : (minutes > 0 ? Lang.T("Sleep-Timer: noch ", "Sleep timer: ") + minutes + Lang.T(" Minuten", " minutes") : Lang.T("Sleep-Timer aus", "Sleep timer off")));
        }

        private void PauseForSleep()
        {
            sleepGeneration++;
            sleepAtUtc = DateTime.MaxValue;
            sleepEndOfTrack = false;
            if (!isPlaying) return;
            // No media key fallback here: the key toggles and could start the music again
            RunAction(Lang.T("Sleep-Timer: Musik gestoppt", "Sleep timer: music stopped"), delegate
            {
                ApiRequestPatient("PUT", AppendQueryParam("https://api.spotify.com/v1/me/player/pause", "device_id", GetControlDeviceId()), null);
                SafeUi(delegate { PollNowPlayingAsync(); });
            });
        }

        // UI thread, after every poll
        private void CheckSleepEndOfTrack(string uri, int remainingMs)
        {
            if (!sleepEndOfTrack || !isPlaying) return;
            if (uri != sleepTrackUri)
            {
                if (sleepLastRemainingMs < 15000) { PauseForSleep(); return; } // the song ended between two polls
                sleepTrackUri = uri; // skipped by hand: stop after the new song
                sleepGeneration++;
            }
            sleepLastRemainingMs = remainingMs;
            int gen = ++sleepGeneration; // a pause planned before no longer counts
            if (remainingMs > 9000) return;
            Task.Run(delegate
            {
                System.Threading.Thread.Sleep(Math.Max(0, remainingMs - 700));
                SafeUi(delegate { if (gen == sleepGeneration && SongLeftMs() < 2500) PauseForSleep(); });
            });
        }

        // --- Size ---
        // Dragging any outer corner makes the overlay bigger or smaller; the opposite corner stays where it is.
        private const float MinUiScale = 0.75f, MaxUiScale = 1.6f;
        private bool resizing = false;
        private bool resizeLeft, resizeTop;
        private Point resizeFrom;
        private float resizeScale;
        private Control cornerHot = null; // shows the resize pointer at the moment
        private Cursor cornerCursor = null;

        private static int S(int v) { return GdiHelpers.S(v); }

        // 0 = none, otherwise 1 + (1 for the left side) + (2 for the top)
        private int CornerAt(Point p)
        {
            if (!this.Visible || mini != 0f || miniTo != 0f || drawerMoving || lyricsMoving) return 0;
            Rectangle r = this.Bounds;
            int zone = S(14);
            if (!r.Contains(p)) return 0;
            bool left = p.X < r.Left + zone, right = p.X >= r.Right - zone;
            bool top = p.Y < r.Top + zone, bottom = p.Y >= r.Bottom - zone;
            return (left || right) && (top || bottom) ? 1 + (left ? 1 : 0) + (top ? 2 : 0) : 0;
        }

        private bool CornerMouse(int msg, Point p, Control over)
        {
            if (resizing)
            {
                if (msg == WM_LBUTTONUP) EndResize();
                else if (msg == WM_MOUSEMOVE) ResizeTo(p);
                return true;
            }
            if (over == null || over.FindForm() != this) return false;
            int corner = CornerAt(p);
            if (cornerHot != null && (corner == 0 || cornerHot != over))
            {
                cornerHot.Cursor = cornerCursor;
                cornerHot = null;
            }
            if (corner == 0) return false;
            bool left = ((corner - 1) & 1) != 0, top = ((corner - 1) & 2) != 0;
            if (cornerHot == null)
            {
                cornerHot = over;
                cornerCursor = over.Cursor;
                over.Cursor = left == top ? Cursors.SizeNWSE : Cursors.SizeNESW;
            }
            if (msg != WM_LBUTTONDOWN) return false;
            resizing = true;
            resizeLeft = left;
            resizeTop = top;
            resizeFrom = p;
            resizeScale = GdiHelpers.UiScale;
            this.Capture = true;
            return true;
        }

        // The open overlay has to fit on the screen
        private float LargestScale()
        {
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            return Math.Min(wa.Width / (float)W, wa.Height / (float)H_EXPANDED);
        }

        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr h, IntPtr region, bool redraw);
        [DllImport("gdi32.dll")] private static extern bool GdiFlush();
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int fromX, int fromY, int how);
        [DllImport("user32.dll")] private static extern IntPtr GetDCEx(IntPtr h, IntPtr region, int flags);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);

        // New room of a growing window is black until everything in it is painted. So it gets the background color in the
        // same moment as the new shape, and only then the time-consuming painting begins.
        private void ShowNewRoom(List<Rectangle> room)
        {
            SetShapeQuietly();
            PaintAtOnce(room, null);
            DrawCorners();
        }

        // The new shape without letting Windows paint
        private void SetShapeQuietly()
        {
            using (Region r = corners.Inside(Rectangle.Round(ShapeRect()), 16f * GdiHelpers.UiScale))
            using (Graphics g = this.CreateGraphics()) SetWindowRgn(this.Handle, r.GetHrgn(g), false); // Windows owns it from here on
        }

        private void PaintAtOnce(List<Rectangle> room, Bitmap header)
        {
            IntPtr dc = GetDCEx(this.Handle, IntPtr.Zero, 0x2); // over the controls too
            if (dc == IntPtr.Zero) return;
            using (Graphics g = Graphics.FromHdc(dc))
            using (SolidBrush b = new SolidBrush(bgMain))
            {
                if (header != null) g.DrawImageUnscaled(header, 0, headerPanel.Top);
                foreach (Rectangle part in room) if (part.Width > 0 && part.Height > 0) g.FillRectangle(b, part);
            }
            ReleaseDC(this.Handle, dc);
            GdiFlush();
        }

        // What the header shows on the screen right now
        private Bitmap CopyHeader()
        {
            Bitmap copy = new Bitmap(headerPanel.Width, headerPanel.Height, PixelFormat.Format32bppRgb);
            IntPtr from = GetDCEx(this.Handle, IntPtr.Zero, 0x2);
            using (Graphics g = Graphics.FromImage(copy))
            {
                IntPtr to = g.GetHdc();
                BitBlt(to, 0, 0, copy.Width, copy.Height, from, 0, headerPanel.Top, 0xCC0020);
                g.ReleaseHdc(to);
            }
            ReleaseDC(this.Handle, from);
            return copy;
        }

        // Window with or without the drawer, while the moving picture of the drawer covers its place. When the drawer is
        // above, the header changes its place in the window. A picture of it covers that until UncoverHeader.
        private void ChangeRoomUnseen(bool open)
        {
            Bitmap header = null;
            if (drawerUp)
            {
                header = CopyHeader();
                if (headerCover == null)
                {
                    headerCover = new DrawerGhost();
                    headerCover.Still = true;
                    headerCover.Owner = this;
                }
                headerCover.SetPicture(header); // disposes it later
                headerCover.Render(this.Left, this.Top + headerPanel.Top, this.Opacity);
                headerCover.Show();
                DwmFlush(); // it has to be on the screen first
            }
            SetDrawerRoom(open);
            SetShapeQuietly();
            List<Rectangle> room = new List<Rectangle>();
            if (open) room.Add(drawerPanel.Bounds);
            PaintAtOnce(room, header);
            DrawCorners();
        }

        private DrawerGhost headerCover = null;

        private void UncoverHeader()
        {
            if (headerCover == null || !headerCover.Visible) return;
            headerCover.Hide();
            headerCover.SetPicture(null);
        }

        private float NormalScale() { return Math.Min(GdiHelpers.SystemScale, LargestScale()); }

        private void ResizeTo(Point p)
        {
            // How far the mouse went along the diagonal of the window
            float w = W, h = isExpanded ? H_EXPANDED : H_COMPACT + (lyricsOn ? LYRICS_H : 0);
            float dx = resizeLeft ? resizeFrom.X - p.X : p.X - resizeFrom.X;
            float dy = resizeTop ? resizeFrom.Y - p.Y : p.Y - resizeFrom.Y;
            float sys = GdiHelpers.SystemScale;
            float scale = Math.Max(MinUiScale * sys, Math.Min(MaxUiScale * sys, resizeScale + (dx * w + dy * h) / (w * w + h * h)));
            scale = Math.Min(LargestScale(), (float)Math.Round(scale / sys * 100f) / 100f * sys);
            if (scale == GdiHelpers.UiScale) return;
            Rectangle old = this.Bounds;
            ApplyUiSize(scale);
            this.Location = new Point(resizeLeft ? old.Right - this.Width : old.Left, resizeTop ? old.Bottom - this.Height : old.Top);
            RedrawNow();
        }

        private void EndResize()
        {
            resizing = false;
            if (GdiHelpers.UiScale != resizeScale) savedUiScale = GdiHelpers.UiScale / GdiHelpers.SystemScale;
            this.Capture = false;
            ApplyRoundedRegion();
            KeepOnScreen();
            SaveSettings();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (resizing && !this.Capture) EndResize();
        }

        private void KeepOnScreen()
        {
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            this.Location = new Point(
                Math.Max(wa.Left, Math.Min(this.Left, wa.Right - this.Width)),
                Math.Max(wa.Top, Math.Min(this.Top, wa.Bottom - this.Height)));
        }

        private bool VolumeWheel(Point p, int delta)
        {
            if (!this.Visible || mini != 0f || delta == 0) return false;
            Rectangle zone = Rectangle.Union(btnMute.Bounds, volSlider.Bounds);
            zone.Inflate(S(2), S(5));
            if (!zone.Contains(headerPanel.PointToClient(p))) return false;
            bool silent = volSlider.Value <= 0.01f;
            ChangeVolume(delta / 120f * 0.04f);
            if (silent && delta > 0) EnsureConnectVolumeAudibleAsync();
            return true;
        }

        private Font[] CurrentFonts()
        {
            return new Font[] { fontTrack, fontArtist, fontTime, fontSearch, fontPlaceholder, fontTab, fontBtnSmall, fontBtnBold, fontDrawerInfo, fontFooter, fontBadge, fontLyric, fontLyricSmall };
        }

        private void CreateFonts()
        {
            float f = GdiHelpers.UiScale;
            fontTrack = GdiHelpers.MakeFont(Typeface.Strong, 10.2f, FontStyle.Bold);
            fontArtist = GdiHelpers.MakeFont(Typeface.Text, 8.6f, FontStyle.Regular);
            fontBadge = GdiHelpers.MakeFont(Typeface.Strong, 7.0f, FontStyle.Bold);
            fontTime = GdiHelpers.MakeFont(Typeface.Text, 7.9f, FontStyle.Regular);
            fontSearch = GdiHelpers.MakeFont(Typeface.Text, 9.4f, FontStyle.Regular);
            fontPlaceholder = GdiHelpers.MakeFont(Typeface.Text, 9.1f, FontStyle.Regular);
            fontTab = GdiHelpers.MakeFont(Typeface.Strong, 8.4f, FontStyle.Bold);
            fontBtnSmall = GdiHelpers.MakeFont(Typeface.Strong, 7.9f, FontStyle.Bold);
            fontBtnBold = GdiHelpers.MakeFont(Typeface.Strong, 8.5f, FontStyle.Bold);
            fontDrawerInfo = GdiHelpers.MakeFont(Typeface.Strong, 8.4f, FontStyle.Regular);
            fontFooter = GdiHelpers.MakeFont(Typeface.Text, 8.0f, FontStyle.Regular);
            fontLyric = GdiHelpers.MakeFont(Typeface.Strong, 15f, FontStyle.Bold);
            fontLyricSmall = GdiHelpers.MakeFont(Typeface.Text, 9.4f, FontStyle.Regular);
        }

        // The controls are built at normal size; their bounds then serve as the template for every size.
        private void RememberBounds(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                baseBounds[c] = c.Bounds;
                RememberBounds(c);
            }
        }

        private void ApplyUiSize(float scale)
        {
            // Same size again: controls would keep their (equal) old fonts, which are disposed below
            if (scale == GdiHelpers.UiScale) return;
            if (ghostTimer != null && ghostTimer.Enabled) HideGhost();
            ShowFullView();
            if (drawerMoving) { drawerOpen = isExpanded ? 1f : 0f; EndDrawerMove(); }
            if (lyricsMoving) StepLyrics(5000f);
            Font[] old = CurrentFonts();
            GdiHelpers.UiScale = scale;
            CreateFonts();
            Font[] fresh = CurrentFonts();

            int headerY = this.Top + headerPanel.Top;
            Size before = this.Size;
            this.SuspendLayout();
            this.Font = fontArtist;
            foreach (KeyValuePair<Control, Rectangle> kv in baseBounds)
            {
                ModernButton b = kv.Key as ModernButton;
                // By reference: a new font can equal another old one in value
                int own = Array.FindIndex(old, delegate(Font o) { return ReferenceEquals(o, kv.Key.Font); });
                if (own >= 0) kv.Key.Font = fresh[own];
                int glyph = b == null ? -1 : Array.FindIndex(old, delegate(Font o) { return ReferenceEquals(o, b.GlyphFont); });
                if (glyph >= 0) b.GlyphFont = fresh[glyph];
                Rectangle r = kv.Value;
                kv.Key.Bounds = new Rectangle(S(r.X), S(r.Y), S(r.Width), S(r.Height));
            }
            PlaceTitle();
            trackList.ApplyScale();
            LayoutDrawer();
            this.Top = headerY; // the loop above has put the header back to the top
            if (!resizing) drawerUp = isExpanded && ShouldOpenUp();
            SetDrawerRoom(isExpanded);
            this.ResumeLayout(true);
            for (int i = 0; i < old.Length; i++) old[i].Dispose();

            if (!resizing) KeepOnScreen();
            if (resizing && this.Visible)
            {
                int r = (int)Math.Ceiling(16f * GdiHelpers.UiScale); // the corners it had were cut off too
                List<Rectangle> room = new List<Rectangle>();
                room.Add(new Rectangle(before.Width, 0, this.Width - before.Width, this.Height));
                room.Add(new Rectangle(0, before.Height, this.Width, this.Height - before.Height));
                for (int i = 0; i < 4; i++) room.Add(new Rectangle((i & 1) != 0 ? before.Width - r : 0, (i & 2) != 0 ? before.Height - r : 0, r, r));
                ShowNewRoom(room);
            }
            else ApplyRoundedRegion();
            UpdateArrow();
            this.Invalidate(true);
        }

        // --- Global hotkeys ---
        private string HotkeyText(int action) { return KeyText(hotkeys[action]); }

        [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint kind);

        private static string KeyName(Keys key)
        {
            switch (key)
            {
                case Keys.Left: return "←";
                case Keys.Right: return "→";
                case Keys.Up: return "↑";
                case Keys.Down: return "↓";
                case Keys.Space: return Lang.T("Leertaste", "Space");
                case Keys.PageUp: return Lang.T("Bild↑", "PgUp");
                case Keys.PageDown: return Lang.T("Bild↓", "PgDn");
                case Keys.Home: return Lang.T("Pos1", "Home");
                case Keys.End: return Lang.T("Ende", "End");
                case Keys.Insert: return Lang.T("Einfg", "Ins");
                case Keys.Enter: return "Enter";
            }
            string name = key.ToString();
            if (!name.StartsWith("Oem")) return name;
            char c = (char)(MapVirtualKey((uint)key, 2) & 0x7FFF); // the sign on the key
            return c == '+' ? "Plus" : c > ' ' ? char.ToUpper(c).ToString() : name;
        }

        private static string KeyText(int packed)
        {
            if (packed == 0) return "";
            Keys key = (Keys)(packed & 0xFFFF);
            int mod = packed >> 16;
            string name = key >= Keys.D0 && key <= Keys.D9 ? ((char)key).ToString() : KeyName(key);
            return ((mod & 2) != 0 ? Lang.T("Strg+", "Ctrl+") : "") + ((mod & 1) != 0 ? "Alt+" : "") + ((mod & 4) != 0 ? Lang.T("Umschalt+", "Shift+") : "") + name;
        }

        private string shownReady = "";

        // The quality of the song became known or changed
        private void RefreshReady()
        {
            UpdateBadge();
            if (shownReady != "" && lblFooterStatus.Text == shownReady) lblFooterStatus.Text = ReadyText();
        }

        private string ReadyText()
        {
            bool lossless;
            QualityName(out lossless);
            return shownReady = (lossless ? "Lossless" : Lang.T("Bereit", "Ready")) + (hotkeys[0] != 0 ? "  •  " + HotkeyText(0) : "");
        }

        // Returns the shortcuts that another program already uses.
        private string RegisterHotkeys()
        {
            string failed = "";
            for (int i = 0; i < hotkeys.Length; i++)
            {
                if (hotkeys[i] == 0) continue;
                if (!RegisterHotKey(this.Handle, HOTKEY_ID + i, (uint)(hotkeys[i] >> 16), (uint)(hotkeys[i] & 0xFFFF)))
                {
                    failed += "\n" + HotkeyText(i) + " (" + HotkeyNames[i] + ")";
                    DebugLog("Hotkey in use: " + HotkeyText(i));
                }
            }
            return failed;
        }

        private void UnregisterHotkeys()
        {
            for (int i = 0; i < hotkeys.Length; i++) UnregisterHotKey(this.Handle, HOTKEY_ID + i);
        }

        private void RunHotkey(int action)
        {
            switch (action)
            {
                case 0: ToggleVisibility(); break;
                case 1: TogglePlay(); break;
                case 2: ApiControlAsync("POST", "https://api.spotify.com/v1/me/player/next", VK_MEDIA_NEXT_TRACK); break;
                case 3: ApiControlAsync("POST", "https://api.spotify.com/v1/me/player/previous", VK_MEDIA_PREV_TRACK); break;
                case 4: ChangeVolume(0.05f); break;
                case 5: ChangeVolume(-0.05f); break;
                case 6: SetLiked(currentTrackUri, lblTrack.Text, !currentLiked); break;
            }
        }

        // --- Media keys, see MediaKeys ---
        private MediaKeys mediaKeys = null;
        private bool mediaKeysFailed = false; // Windows without media controls
        private string mediaTitle = "";
        private string mediaArtist = "";

        private void UpdateMediaKeys()
        {
            if (mediaKeysFailed || !this.IsHandleCreated) return;
            try { ShowMediaKeys(); }
            catch (Exception ex)
            {
                mediaKeysFailed = true;
                DebugLog("Media keys: " + ex.Message);
            }
        }

        // On its own: if Windows lacks the types, already the call fails, and that is caught above
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void ShowMediaKeys()
        {
            // Only with Soloist: spotify_player takes the keys itself, and a press must not count twice
            if (useSoloist)
            {
                if (mediaKeys == null) mediaKeys = new MediaKeys(this.Handle, delegate(SystemMediaTransportControlsButton b) { SafeUi(delegate { RunMediaKey(b); }); });
                mediaKeys.Show(isPlaying, mediaTitle != "" ? mediaTitle : "Spotify Lite", mediaArtist);
            }
            else if (mediaKeys != null) mediaKeys.Hide();
        }

        private void RunMediaKey(SystemMediaTransportControlsButton button)
        {
            if (!useSoloist) return;
            switch (button)
            {
                case SystemMediaTransportControlsButton.Play: if (!isPlaying) TogglePlay(); break;
                case SystemMediaTransportControlsButton.Pause: if (isPlaying) TogglePlay(); break;
                case SystemMediaTransportControlsButton.Next: RunHotkey(2); break;
                case SystemMediaTransportControlsButton.Previous: RunHotkey(3); break;
            }
        }

        private void TogglePlay()
        {
            ApiControlAsync("PUT", isPlaying ? "https://api.spotify.com/v1/me/player/pause" : "https://api.spotify.com/v1/me/player/play", VK_MEDIA_PLAY_PAUSE);
        }

        private void SetVolumeByUser(float v)
        {
            lastVolWrite = DateTime.UtcNow;
            isMuted = (v <= 0.01f);
            if (!isMuted) lastNonMuteVol = v;
            btnMute.Glyph = isMuted ? "🔇" : (v < 0.45f ? "🔉" : "🔊");
            btnMute.Invalidate();
            ApplyVolume(v);
        }

        private void ChangeVolume(float delta)
        {
            volSlider.SetValue(Math.Max(0f, Math.Min(1f, volSlider.Value + delta)));
            SetVolumeByUser(volSlider.Value);
        }

        private void ShowHotkeyDialog()
        {
            int[] edited = (int[])hotkeys.Clone();
            UnregisterHotkeys(); // otherwise the current shortcuts would fire instead of reaching the boxes
            try
            {
                const int width = 430, row = 40, firstRow = 84;
                int rowsEnd = firstRow + HotkeyNames.Length * row;
                using (ThemedDialog dlg = new ThemedDialog(Lang.T("Tastenkürzel", "Keyboard shortcuts"), currentAccent, width, rowsEnd))
                {
                    const int boxWidth = 236; // also for Ctrl, Alt and Shift with a long key
                    Label hint = dlg.AddText(Lang.T("Feld anklicken und Tasten drücken. Entf löscht das Kürzel.", "Click a field and press keys. Del clears the shortcut."), ThemedDialog.Edge, ThemedDialog.ContentTop, width - 2 * ThemedDialog.Edge, 20, textMuted);

                    HotkeyBox[] boxes = new HotkeyBox[HotkeyNames.Length];
                    for (int i = 0; i < HotkeyNames.Length; i++)
                    {
                        int index = i;
                        int y = firstRow + i * row;
                        Label l = dlg.AddText(HotkeyNames[i], ThemedDialog.Edge, y, width - 2 * ThemedDialog.Edge - boxWidth - 8, row, textPrimary);
                        l.TextAlign = ContentAlignment.MiddleLeft;
                        HotkeyBox t = new HotkeyBox();
                        t.FocusColor = currentAccent;
                        t.AccessibleName = HotkeyNames[i];
                        t.Text = HotkeyText(i);
                        t.KeyDown += delegate(object s, KeyEventArgs e)
                        {
                            Keys k = e.KeyCode;
                            if (k == Keys.Escape || (k == Keys.F4 && e.Alt)) return;
                            e.SuppressKeyPress = true;
                            if (k == Keys.ControlKey || k == Keys.ShiftKey || k == Keys.Menu || k == Keys.LWin || k == Keys.RWin) return;
                            int packed = 0;
                            if (k != Keys.Delete && k != Keys.Back)
                            {
                                bool alone = k >= Keys.F1 && k <= Keys.F24; // a plain letter would be blocked in every program
                                if (!e.Control && !e.Alt && !alone) { t.Text = Lang.T("Bitte mit Strg oder Alt", "Please with Ctrl or Alt"); return; }
                                packed = (((e.Alt ? 1 : 0) | (e.Control ? 2 : 0) | (e.Shift ? 4 : 0)) << 16) | (int)k;
                            }
                            for (int j = 0; j < edited.Length; j++)
                            {
                                if (packed != 0 && j != index && edited[j] == packed) { edited[j] = 0; boxes[j].Text = ""; }
                            }
                            edited[index] = packed;
                            t.Text = KeyText(packed);
                        };
                        t.LostFocus += delegate { t.Text = KeyText(edited[index]); }; // instead of the hint
                        boxes[i] = t;
                        dlg.Place(t, width - ThemedDialog.Edge - boxWidth, y + 4, boxWidth, row - 8);
                    }

                    dlg.AddFooter(rowsEnd + 16, Lang.T("Speichern", "Save"), DialogResult.OK, Lang.T("Abbrechen", "Cancel"), DialogResult.Cancel);
                    dlg.ActiveControl = hint;

                    if (dlg.ShowDialog() == DialogResult.OK)
                    {
                        hotkeys = edited;
                        SaveSettings();
                    }
                }
            }
            finally
            {
                string failed = RegisterHotkeys();
                ShowStatus(ReadyText());
                if (failed != "")
                {
                    Tell(Lang.T("Tastenkürzel", "Keyboard shortcuts"), Lang.T("Diese Kürzel benutzt schon ein anderes Programm:\n", "Another program already uses these shortcuts:\n") + failed);
                }
            }
        }

        // --- Equalizer: setting, own profiles, window ---
        private const int MaxProfiles = 50;
        private bool equalizerOn = false;
        private EqProfile equalizerNow = EqProfile.Presets()[0];
        private readonly List<EqProfile> ownProfiles = new List<EqProfile>();
        private ThemedDialog equalizerDialog = null;
        private Action equalizerAccent = null; // gives the open window the color of the album
        private static string EqualizerPath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "equalizer.txt"); } }

        // First line on or off, second line the current sound, then the own profiles
        private void LoadEqualizer()
        {
            Equalizer.Told = delegate(string text) { DebugLog("Equalizer: " + text); };
            try
            {
                if (!File.Exists(EqualizerPath)) return;
                string[] lines = File.ReadAllLines(EqualizerPath, Encoding.UTF8);
                equalizerOn = lines.Length > 0 && lines[0].Trim() == "on";
                EqProfile now = lines.Length > 1 ? EqProfile.Parse(lines[1], true) : null; // without a name: changed by hand, not saved as a profile
                if (now != null) equalizerNow = now;
                for (int i = 2; i < lines.Length && ownProfiles.Count < MaxProfiles; i++)
                {
                    EqProfile p = EqProfile.Parse(lines[i]);
                    if (p != null) ownProfiles.Add(p);
                }
            }
            catch (Exception ex) { DebugLog("Equalizer: " + ex.Message); }
        }

        private void SaveEqualizer()
        {
            try
            {
                List<string> lines = new List<string>();
                lines.Add(equalizerOn ? "on" : "off");
                lines.Add(equalizerNow.ToCode());
                foreach (EqProfile p in ownProfiles) lines.Add(p.ToCode());
                SaveLines(EqualizerPath, lines);
            }
            catch (Exception ex) { DebugLog("Equalizer: " + ex.Message); }
        }

        // Also from the timer: the player may have changed
        private void UpdateEqualizer()
        {
            // Always the own player, never the Spotify app, which has its own equalizer. Whether music plays elsewhere does not
            // matter: that is only known seconds later, and until then the music of the own player would sound without it.
            if (equalizerOn) Equalizer.SetSound(equalizerNow);
            Equalizer.Run(equalizerOn ? EngineProcess : null);
        }

        private string EqualizerState()
        {
            if (!equalizerOn) return Lang.T("Aus: Die Musik klingt wie immer.", "Off: the music sounds as usual.");
            if (otherDevicePlaying) return Lang.T("Wirkt hier nicht: Die Musik läuft auf einem anderen Gerät oder in der Spotify-App.", "No effect here: the music plays on another device or in the Spotify app.");
            switch (Equalizer.State)
            {
                case Equalizer.Status.Working: return Lang.T("Wirkt auf die Musik von Spotify Lite.", "Changes the music of Spotify Lite.");
                case Equalizer.Status.Failed: return Lang.T("Geht gerade nicht. Nötig ist Windows 10 ab Version 2004.", "Does not work right now. It needs Windows 10 version 2004 or later.");
                default: return Lang.T("Bereit: Wirkt, sobald Musik spielt.", "Ready: takes effect as soon as music plays.");
            }
        }

        private EqProfile FindProfile(string name)
        {
            foreach (EqProfile p in ownProfiles) if (string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase)) return p;
            return null;
        }

        // A name that is still free: "Rock", "Rock (2)", ...
        private string FreeName(string name)
        {
            string free = name;
            for (int i = 2; FindProfile(free) != null || IsPresetName(free); i++)
            {
                string end = " (" + i + ")";
                free = EqProfile.CleanName(name.Length + end.Length > EqProfile.MaxName ? name.Substring(0, EqProfile.MaxName - end.Length) : name) + end;
            }
            return free;
        }

        private static EqProfile FindPreset(string name)
        {
            foreach (EqProfile p in EqProfile.Presets()) if (string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase)) return p;
            return null;
        }

        private static bool IsPresetName(string name) { return FindPreset(name) != null; }

        // --- Lossless: only Soloist can play it. It says itself in which quality the song really arrives ---
        private bool raiseQuality = false; // UI thread; the next start of Soloist asks for Lossless

        private string QualityName(out bool lossless)
        {
            int bits = 0;
            SoloistLink l = engineLink;
            string tier = l != null && EngineAnswers ? l.Quality(out bits) : "";
            lossless = tier == "lossless";
            switch (tier)
            {
                case "lossless": return "Lossless" + (bits > 0 ? ", " + bits + " Bit" : "");
                case "very_high": return Lang.T("Sehr hoch", "Very high");
                case "high": return Lang.T("Hoch", "High");
                case "normal": return Lang.T("Normal", "Normal");
                case "low": return Lang.T("Niedrig", "Low");
            }
            return "";
        }

        // Spotify documents no switch for it. Soloist reads these values only when it starts, so it must not run now.
        private void AskForLossless()
        {
            try
            {
                string settings = Path.Combine(soloistDir, "data", "settings");
                List<string> files = new List<string>();
                files.Add(Path.Combine(settings, "prefs"));
                string users = Path.Combine(settings, "Users");
                if (Directory.Exists(users)) foreach (string d in Directory.GetDirectories(users)) files.Add(Path.Combine(d, "prefs"));
                foreach (string file in files)
                {
                    if (!File.Exists(file)) continue;
                    List<string> lines = new List<string>(File.ReadAllLines(file, Encoding.UTF8));
                    SetPref(lines, "audio.play_bitrate_enumeration", "5");
                    SetPref(lines, "audio.play_bitrate_non_metered_enumeration", "5");
                    if (file != files[0]) SetPref(lines, "audio.non_metered_quality_migrated_to_playback_settings", "false");
                    File.WriteAllText(file, string.Join("\n", lines.ToArray()) + "\n", new UTF8Encoding(false));
                }
            }
            catch (Exception ex) { DebugLog("Lossless: " + ex.Message); }
        }

        private static void SetPref(List<string> lines, string key, string value)
        {
            lines.RemoveAll(delegate(string s) { return s.StartsWith(key + "=", StringComparison.Ordinal) || s.Trim() == ""; });
            lines.Add(key + "=" + value);
        }

        private void ShowQualityDialog()
        {
            if (engineBusy || loginInProgress || pairingCheck) { ShowStatus(Lang.T("Bitte zuerst das Einrichten abschliessen", "Please finish the setup first")); return; }
            const int width = 420, wide = width - 2 * ThemedDialog.Edge, top = ThemedDialog.ContentTop;
            bool setUp = false;
            using (ThemedDialog d = new ThemedDialog("Lossless", currentAccent, width, 262))
            {
                Label now = d.AddText("", ThemedDialog.Edge, top, wide, 24, textPrimary);
                now.Font = d.FontTitle;
                Label info = d.AddText("", ThemedDialog.Edge, top + 32, wide, 20, textMuted);
                string turnOn = useSoloist ? Lang.T("Lossless einschalten", "Turn on Lossless") : SoloistReady ? Lang.T("Soloist einschalten", "Turn on Soloist") : Lang.T("Soloist einrichten", "Set up Soloist");
                DialogButton[] footer = d.AddFooter(206, turnOn, DialogResult.None, Lang.T("Schliessen", "Close"), DialogResult.Cancel);
                DialogButton go = footer[0], close = footer[1];
                DateTime asked = DateTime.MinValue;
                Action show = delegate
                {
                    bool lossless;
                    string name = QualityName(out lossless), title, text;
                    double since = (DateTime.UtcNow - asked).TotalSeconds;
                    bool offer = false;
                    if (!useSoloist)
                    {
                        title = Lang.T("Dafür braucht es Soloist", "This needs Soloist");
                        text = Lang.T("Der normale Player spielt höchstens 320 kbit/s. Lossless kann Soloist, der kleine Player von Spotify. Das Einrichten dauert einmal etwa fünf Minuten.\n\nDein Konto braucht Spotify Premium mit Lossless.", "The normal player plays 320 kbit/s at most. Soloist, the small player by Spotify, can play Lossless. Setting it up takes about five minutes once.\n\nYour account needs Spotify Premium with Lossless.");
                        offer = true;
                    }
                    else if (lossless)
                    {
                        title = Lang.T("Jetzt: ", "Now: ") + name;
                        text = Lang.T("Du hörst die beste Qualität. Das braucht mehr Internet, bis zu 1 GB in der Stunde. Über Bluetooth wird der Ton trotzdem wieder verkleinert.\n\nZurückstellen kann Spotify Lite das nicht, höchstens die Spotify-App bei der Geräteauswahl.", "You are hearing the best quality. It needs more internet, up to 1 GB an hour. Over Bluetooth the sound is compressed again anyway.\n\nSpotify Lite cannot turn it back down, at most the Spotify app can, where you choose the device.");
                    }
                    else if (since < 15)
                    {
                        title = Lang.T("Player startet neu...", "Restarting the player...");
                        text = Lang.T("Die Musik geht gleich weiter.", "The music goes on in a moment.");
                    }
                    else
                    {
                        title = name != "" ? Lang.T("Jetzt: ", "Now: ") + name : EngineAnswers ? Lang.T("Qualität noch nicht bekannt", "Quality not known yet") : Lang.T("Gerade spielt hier nichts", "Nothing is playing here");
                        text = asked == DateTime.MinValue
                            ? Lang.T("Mit Lossless kommt die Musik unverändert an, wie auf der CD oder besser (bis 24 Bit). Der Player startet dafür einmal kurz neu.\n\nEs gilt für Soloist auf diesem PC und braucht mehr Internet. Spotify Lite kann es danach nicht wieder zurückstellen.", "With Lossless the music arrives unchanged, like on a CD or better (up to 24 bit). The player restarts once for it.\n\nIt applies to Soloist on this PC and needs more internet. Spotify Lite cannot turn it back down afterwards.")
                            : name == "" ? Lang.T("Lossless ist angefragt. Spiele einen Song, dann steht hier, wie er wirklich ankommt.", "Lossless has been requested. Play a song and you see here how it really arrives.")
                            : Lang.T("Lossless ist angefragt, dieser Song kommt aber nicht so an. Probiere einen anderen Song. Bleibt es dabei, bietet Spotify Lossless für dein Konto oder Land nicht an.", "Lossless has been requested, but this song does not arrive that way. Try another song. If it stays like this, Spotify does not offer Lossless for your account or country.");
                        offer = asked == DateTime.MinValue;
                    }
                    if (now.Text == title && info.Text == text) return;
                    d.Turn();
                    now.Text = title;
                    info.Text = text;
                    int height = d.TextHeight(text, wide), end = top + 32 + height + ThemedDialog.FooterGap;
                    info.Height = S(height);
                    go.Top = close.Top = S(end);
                    go.Visible = offer;
                    d.SetHeight(end + ThemedDialog.ButtonHeight + ThemedDialog.FooterSpace);
                };
                go.Click += delegate
                {
                    if (!useSoloist) { setUp = true; d.Finish(DialogResult.OK); return; }
                    asked = DateTime.UtcNow;
                    raiseQuality = true;
                    RestartHiddenBackend(true);
                    d.ActiveControl = close;
                    show();
                };
                show();
                using (Timer look = new Timer())
                {
                    look.Interval = 400;
                    look.Tick += delegate { show(); };
                    look.Start();
                    d.ShowDialog();
                }
            }
            if (setUp) { if (SoloistReady) UseSoloist(true); else ShowSoloistDialog(); }
        }

        // --- Jam: only the Spotify app can start one. Its link is taken over here as soon as it is copied ---
        private string jamLink = "";
        private DateTime jamLinkUtc = DateTime.MinValue;

        private static string FindJamLink(string text)
        {
            if (text == null || text.Length > 2000) return "";
            Match m = Regex.Match(text, @"https://(open\.spotify\.com/(intl-[a-z]+/)?(socialsession|jam)/|spotify\.link/)[A-Za-z0-9_\-]+(\?[A-Za-z0-9_\-=&%.]*)?");
            return m.Success ? m.Value : "";
        }

        private static string SongLink(string uri)
        {
            Match m = Regex.Match(uri ?? "", "^spotify:(track|episode):([A-Za-z0-9]+)$");
            return m.Success ? "https://open.spotify.com/" + m.Groups[1].Value + "/" + m.Groups[2].Value : "";
        }

        private static bool CopyText(string text)
        {
            try { Clipboard.SetText(text); return true; }
            catch { return false; } // another program holds the clipboard
        }

        private void ShowJamDialog()
        {
            const int width = 420, wide = width - 2 * ThemedDialog.Edge, top = ThemedDialog.ContentTop, half = (wide - 8) / 2;
            if ((DateTime.UtcNow - jamLinkUtc).TotalHours > 8) jamLink = ""; // that evening is over
            using (ThemedDialog d = new ThemedDialog(Lang.T("Jam mit Freunden", "Jam with friends"), currentAccent, width, 326))
            {
                Label title = d.AddText("", ThemedDialog.Edge, top, wide, 22, textPrimary);
                title.Font = d.FontBold;
                Label info = d.AddText("", ThemedDialog.Edge, top + 26, wide, 142, textMuted);
                DialogButton open = d.AddFooter(230, Lang.T("Spotify-App öffnen", "Open Spotify app"), DialogResult.None, null, DialogResult.None)[0];
                DialogButton copy = d.AddButton(Lang.T("Link kopieren", "Copy link"), ThemedDialog.Edge, 230, half, 34, true, DialogResult.None);
                DialogButton other = d.AddButton(Lang.T("Neuer Jam", "New jam"), ThemedDialog.Edge + half + 8, 230, half, 34, false, DialogResult.None);
                DialogButton chat = d.AddButton("WhatsApp", ThemedDialog.Edge, 272, half, 34, false, DialogResult.None);
                DialogButton mail = d.AddButton(Lang.T("E-Mail", "Email"), ThemedDialog.Edge + half + 8, 272, half, 34, false, DialogResult.None);
                string old = jamLink; // after "new jam" the old link may still be in the clipboard
                Action show = delegate
                {
                    bool have = jamLink != "";
                    d.Turn();
                    title.Text = have ? Lang.T("Dein Jam-Link ist bereit", "Your jam link is ready") : Lang.T("Zusammen hören, jeder darf Songs hinzufügen", "Listen together, everyone can add songs");
                    info.Text = have
                        ? jamLink + "\n\n" + Lang.T("Schicke ihn deinen Freunden. Wer ihn öffnet, ist dabei. Von zu Hause aus mithören geht nur mit Spotify Premium.", "Send it to your friends. Whoever opens it joins. Listening from somewhere else needs Spotify Premium.")
                        : Lang.T("1. Öffne die Spotify-App. Nur sie kann einen Jam starten.\n\n2. Rechtsklick auf einen Song, dann \"Jam starten\".\n\n3. Dort auf \"Einladen\" und den Link kopieren. Er erscheint dann von selbst hier.", "1. Open the Spotify app. Only it can start a jam.\n\n2. Right-click a song, then \"Start a Jam\".\n\n3. Click \"Invite\" there and copy the link. It then appears here by itself.");
                    open.Visible = !have;
                    copy.Visible = other.Visible = chat.Visible = mail.Visible = have;
                    int height = d.TextHeight(info.Text, wide), end = top + 26 + height + ThemedDialog.FooterGap;
                    info.Height = S(height);
                    open.Top = copy.Top = other.Top = S(end);
                    chat.Top = mail.Top = S(end + ThemedDialog.ButtonHeight + 8);
                    d.SetHeight(end + (have ? 2 * ThemedDialog.ButtonHeight + 8 : ThemedDialog.ButtonHeight) + ThemedDialog.FooterSpace);
                };
                Func<string> invite = delegate { return Uri.EscapeDataString(Lang.T("Komm in meinen Spotify-Jam: ", "Join my Spotify jam: ") + jamLink); };
                open.Click += delegate { OpenPage("spotify:"); };
                copy.Click += delegate
                {
                    title.Text = CopyText(jamLink) ? Lang.T("Kopiert. Jetzt bei deinen Freunden einfügen.", "Copied. Now paste it to your friends.") : Lang.T("Kopieren hat nicht geklappt, bitte nochmals", "Copying did not work, please try again");
                };
                chat.Click += delegate { OpenPage("https://wa.me/?text=" + invite()); };
                mail.Click += delegate { OpenPage("mailto:?subject=Spotify%20Jam&body=" + invite()); };
                other.Click += delegate { old = jamLink; jamLink = ""; show(); };
                show();
                using (Timer look = new Timer())
                {
                    look.Interval = 700; // only while this dialog is open
                    look.Tick += delegate
                    {
                        if (jamLink != "") return;
                        string there = "";
                        try { if (Clipboard.ContainsText()) there = FindJamLink(Clipboard.GetText()); } catch { }
                        if (there == "" || there == old) return;
                        jamLink = there;
                        jamLinkUtc = DateTime.UtcNow;
                        show();
                    };
                    look.Start();
                    d.ShowDialog();
                }
            }
        }

        // null: cancelled
        private string AskText(string title, string hint, string text, int most)
        {
            const int width = 400, wide = width - 2 * ThemedDialog.Edge;
            using (ThemedDialog d = new ThemedDialog(title, currentAccent, width, 184))
            {
                d.AddText(hint, ThemedDialog.Edge, ThemedDialog.ContentTop, wide, 20, textMuted);
                BufferedPanel frame = d.Place(new BufferedPanel(), ThemedDialog.Edge, 80, wide, 34);
                frame.BackColor = Color.Transparent;
                frame.Paint += delegate(object s, PaintEventArgs e)
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(1f, 1f, frame.Width - 2f, frame.Height - 2f), 9f * GdiHelpers.UiScale))
                    using (SolidBrush b = new SolidBrush(Theme.Input))
                    using (Pen p = new Pen(Theme.Accent(currentAccent), 1.5f)) { e.Graphics.FillPath(b, path); e.Graphics.DrawPath(p, path); }
                };
                TextBox box = new TextBox();
                box.BorderStyle = BorderStyle.None;
                box.BackColor = Theme.Input;
                box.ForeColor = Theme.TextPrimary;
                box.Font = d.FontText;
                box.MaxLength = most;
                box.Text = text;
                box.AccessibleName = title;
                box.SetBounds(S(12), (frame.Height - box.PreferredHeight) / 2, frame.Width - S(24), box.PreferredHeight);
                frame.Controls.Add(box);
                box.KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; d.Finish(DialogResult.OK); } };
                d.AddFooter(80 + 34 + ThemedDialog.FooterGap, "OK", DialogResult.OK, Lang.T("Abbrechen", "Cancel"), DialogResult.Cancel);
                d.ActiveControl = box;
                box.SelectAll();
                return d.ShowDialog(equalizerDialog) == DialogResult.OK ? box.Text : null;
            }
        }

        // Finds a code in a line, also in the middle of a message
        private static EqProfile FindCode(string line)
        {
            line = line.Trim().TrimStart('\uFEFF');
            EqProfile p = EqProfile.Parse(line);
            if (p != null) return p;
            foreach (string word in line.Split(' ', '\t', '"', '<', '>', '`'))
                if ((p = EqProfile.Parse(word.Trim('.', ',', '!', '?', ':', '(', ')', '*', '\''))) != null) return p;
            return null;
        }

        // Codes from other people, one for each line. Returns how many were taken, -1: no room for more; the last one becomes the current sound.
        private int ImportProfiles(string text)
        {
            int taken = 0;
            bool full = false;
            if (text == null || text.Length > 65536) return 0;
            foreach (string line in text.Split('\n'))
            {
                EqProfile p = FindCode(line);
                if (p == null) continue;
                EqProfile known = FindProfile(p.Name) ?? FindPreset(p.Name);
                if (known != null && known.SameSound(p)) p = known;
                else if (ownProfiles.Count >= MaxProfiles) { full = true; continue; }
                else
                {
                    p.Name = FreeName(p.Name);
                    ownProfiles.Add(p);
                }
                equalizerNow = p.Copy();
                equalizerOn = true;
                taken++;
            }
            if (taken > 0) SaveEqualizer();
            return taken == 0 && full ? -1 : taken;
        }

        private void TellFull() { Tell("Equalizer", Lang.T("Mehr als 50 eigene Profile gehen nicht.", "No more than 50 own profiles are possible.")); }

        // place: null in the middle of the screen
        private void ShowEqualizerDialog(Point? place)
        {
            if (equalizerDialog != null) { equalizerDialog.Activate(); return; }
            const int width = 580, left = ThemedDialog.Edge, wide = width - 2 * left, row = 74, curveHeight = 272, curveTop = row + 46, below = curveTop + curveHeight + 14;
            string title = "Equalizer";
            ThemedDialog dlg = new ThemedDialog(title, currentAccent, width, below + 48);
            if (place.HasValue) { dlg.StartPosition = FormStartPosition.Manual; dlg.Location = place.Value; }
            Label state = dlg.AddText("", left, 41, wide - 110, 20, textMuted);
            ToggleSwitch power = dlg.Place(new ToggleSwitch(), width - 104, 15, 44, 24);
            power.AccessibleRole = AccessibleRole.CheckButton;
            power.BringToFront(); // the title reaches below it
            DropButton choose = dlg.AddDrop(left, row, 322, 34);
            DialogButton save = dlg.AddButton(Lang.T("Speichern", "Save"), left + 334, row, 106, 34, false, DialogResult.None);
            DialogButton more = dlg.AddButton(Lang.T("Mehr", "More"), left + 446, row, wide - 446, 34, false, DialogResult.None);
            EqCurve curve = dlg.Place(new EqCurve(), left, curveTop, wide, curveHeight);
            curve.Font = dlg.FontText;

            Label preampName = dlg.AddText(Lang.T("Vorverstärkung", "Preamp"), left, below, 104, 28, textMuted);
            preampName.TextAlign = ContentAlignment.MiddleLeft;
            ModernSlider preamp = dlg.Place(new ModernSlider(), left + 108, below + 4, 256, 20);
            preamp.AlwaysShowThumb = true;
            preamp.AccessibleName = preampName.Text;
            Label preampText = dlg.AddText("", left + 370, below, 62, 28, textPrimary);
            preampText.TextAlign = ContentAlignment.MiddleRight;
            DialogButton auto = dlg.AddButton("Auto", left + 446, below - 1, wide - 446, 30, false, DialogResult.None);
            tip.SetToolTip(auto, Lang.T("Senkt die Lautstärke so weit, dass nichts verzerrt", "Lowers the volume just enough that nothing gets distorted"));

            Action tint = delegate
            {
                Color accent = Theme.Accent(currentAccent);
                curve.Accent = accent;
                preamp.FillColor = accent;
                preamp.FillHoverColor = GdiHelpers.ShiftLightness(accent, 0.06f);
                dlg.SetAccent(accent);
            };
            Action show = delegate
            {
                power.AccessibleName = title + " " + (equalizerOn ? Lang.T("An", "On") : Lang.T("Aus", "Off"));
                power.IsPrimary = equalizerOn;
                bool unnamed = equalizerNow.Name == "";
                choose.Caption = unnamed ? Lang.T("Eigene Einstellung", "Own setting") : equalizerNow.Name;
                choose.AccessibleName = Lang.T("Profil: ", "Profile: ") + choose.Caption;
                if (save.IsPrimary != unnamed) { save.IsPrimary = unnamed; save.Invalidate(); } // there is something to save
                curve.Dimmed = !equalizerOn;
                curve.SetGains(equalizerNow.Gains);
                float level = equalizerNow.EffectivePreamp();
                preamp.SetValue((level + EqProfile.MaxGain) / (2 * EqProfile.MaxGain));
                preampText.Text = EqCurve.Text2(level) + " dB";
                auto.IsPrimary = equalizerNow.AutoPreamp;
                state.Text = EqualizerState();
                power.Invalidate(); choose.Invalidate(); auto.Invalidate();
            };
            // The file is written a moment after the last change, not for every step of the mouse
            Timer later = new Timer();
            later.Interval = 600;
            bool unsaved = false;
            later.Tick += delegate
            {
                if (unsaved) { unsaved = false; SaveEqualizer(); }
                string now = EqualizerState();
                if (state.Text != now) state.Text = now;
            };
            later.Start();
            Action changed = delegate { unsaved = true; later.Stop(); later.Start(); UpdateEqualizer(); show(); };
            Action<EqProfile> take = delegate(EqProfile p) { equalizerNow = p.Copy(); equalizerOn = true; changed(); };

            power.Click += delegate { equalizerOn = !equalizerOn; changed(); };

            curve.Changed += delegate
            {
                Array.Copy(curve.Gains, equalizerNow.Gains, EqProfile.Bands);
                equalizerNow.Name = "";
                equalizerOn = true;
                changed();
            };
            preamp.ValueChangedByUser += delegate(object s, float v)
            {
                equalizerNow.AutoPreamp = false;
                equalizerNow.Preamp = (float)Math.Round((v * 2 - 1) * EqProfile.MaxGain * 2) / 2;
                equalizerNow.Name = "";
                changed();
            };
            auto.Click += delegate
            {
                equalizerNow.Preamp = (float)Math.Round(Math.Max(-EqProfile.MaxGain, equalizerNow.EffectivePreamp()) * 10) / 10;
                equalizerNow.AutoPreamp = !equalizerNow.AutoPreamp;
                equalizerNow.Name = "";
                changed();
            };

            // Pressing a button closes its open menu first, see btnMenu
            DateTime closed = DateTime.MinValue;
            bool wasOpen = false;
            MouseEventHandler pressed = delegate { wasOpen = (DateTime.UtcNow - closed).TotalMilliseconds < 150; };
            choose.MouseDown += pressed;
            more.MouseDown += pressed;
            choose.Click += delegate
            {
                if (wasOpen) { wasOpen = false; return; }
                ContextMenuStrip m = NewMenu(true);
                m.Closed += delegate { closed = DateTime.UtcNow; };
                m.MinimumSize = new Size(choose.Width, 0);
                m.MaximumSize = new Size(0, Screen.FromControl(dlg).WorkingArea.Height * 2 / 3); // many own profiles: it scrolls
                if (ownProfiles.Count > 0) AddHeading(m, Lang.T("Eigene Profile", "Own profiles"));
                foreach (EqProfile p in ownProfiles) AddProfile(m, p, take);
                if (ownProfiles.Count > 0) AddHeading(m, Lang.T("Vorlagen", "Presets"));
                foreach (EqProfile p in EqProfile.Presets()) AddProfile(m, p, take);
                m.Show(choose, new Point(0, choose.Height + 2));
            };
            save.Click += delegate
            {
                string name = AskText(Lang.T("Profil speichern", "Save profile"), Lang.T("Wie soll das Profil heissen?", "What should the profile be called?"), equalizerNow.Name != "" && !IsPresetName(equalizerNow.Name) ? equalizerNow.Name : FreeName(Lang.T("Mein Profil", "My profile")), EqProfile.MaxName);
                name = EqProfile.CleanName(name);
                if (name == "") return;
                if (IsPresetName(name)) name = FreeName(name);
                EqProfile old = FindProfile(name);
                if (old == null && ownProfiles.Count >= MaxProfiles) { TellFull(); return; }
                if (old != null && !old.SameSound(equalizerNow) && !Ask(title, "\"" + old.Name + "\"" + Lang.T(" gibt es schon. Ersetzen?", " already exists. Replace it?"), Lang.T("Ersetzen", "Replace"), Lang.T("Abbrechen", "Cancel"))) return;
                equalizerNow.Name = name;
                if (old != null) ownProfiles[ownProfiles.IndexOf(old)] = equalizerNow.Copy();
                else ownProfiles.Add(equalizerNow.Copy());
                changed();
            };
            more.Click += delegate
            {
                if (wasOpen) { wasOpen = false; return; }
                ContextMenuStrip m = NewMenu(true);
                m.Closed += delegate { closed = DateTime.UtcNow; };
                m.Items.Add(Lang.T("Teilen: Code kopieren", "Share: copy code"), null, delegate
                {
                    EqProfile p = equalizerNow.Copy();
                    if (p.Name == "") p.Name = Lang.T("Mein Profil", "My profile");
                    try { Clipboard.SetText(p.ToCode()); state.Text = Lang.T("Code kopiert. Du kannst ihn jetzt verschicken.", "Code copied. You can send it now."); }
                    catch { state.Text = Lang.T("Kopieren ging nicht. Bitte noch einmal versuchen.", "Copying did not work. Please try again."); } // another program holds the clipboard
                    later.Stop();
                    later.Interval = 2500;
                    later.Start();
                });
                m.Items.Add(Lang.T("Code einfügen...", "Paste code..."), null, delegate
                {
                    string there = "";
                    try { there = Clipboard.GetText(); } catch { }
                    EqProfile found = null;
                    if (there.Length <= 65536) foreach (string line in there.Split('\n')) found = found ?? FindCode(line);
                    string code = AskText(Lang.T("Code einfügen", "Paste code"), Lang.T("Der Code beginnt mit SLEQ1.", "The code starts with SLEQ1."), found != null ? found.ToCode() : "", 600);
                    if (code == null) return;
                    int taken = ImportProfiles(code);
                    if (taken > 0) changed();
                    else if (taken < 0) TellFull();
                    else Tell(title, Lang.T("Das ist kein gültiger Code.", "This is not a valid code."));
                });
                m.Items.Add("-");
                m.Items.Add(Lang.T("In Datei speichern...", "Save to file..."), null, delegate { ExportProfile(dlg); });
                m.Items.Add(Lang.T("Aus Datei laden...", "Load from file..."), null, delegate
                {
                    using (OpenFileDialog open = new OpenFileDialog())
                    {
                        open.Filter = Lang.T("Equalizer-Profil", "Equalizer profile") + " (*.txt)|*.txt";
                        if (open.ShowDialog(dlg) != DialogResult.OK) return;
                        int taken = 0;
                        try { if (new FileInfo(open.FileName).Length <= 65536) taken = ImportProfiles(File.ReadAllText(open.FileName, Encoding.UTF8)); }
                        catch (Exception ex) { DebugLog("Equalizer: " + ex.Message); }
                        if (taken > 0) changed();
                        else if (taken < 0) TellFull();
                        else Tell(title, Lang.T("In dieser Datei ist kein gültiges Profil.", "There is no valid profile in this file."));
                    }
                });
                EqProfile own = equalizerNow.Name != "" ? FindProfile(equalizerNow.Name) : null;
                if (own != null)
                {
                    m.Items.Add("-");
                    m.Items.Add(Lang.T("Profil umbenennen...", "Rename profile..."), null, delegate
                    {
                        string name = EqProfile.CleanName(AskText(Lang.T("Profil umbenennen", "Rename profile"), Lang.T("Neuer Name:", "New name:"), own.Name, EqProfile.MaxName));
                        if (name == "" || name == own.Name) return;
                        EqProfile same = FindProfile(name);
                        if ((same != null && same != own) || IsPresetName(name)) name = FreeName(name);
                        own.Name = equalizerNow.Name = name;
                        changed();
                    });
                    m.Items.Add(Lang.T("Profil löschen", "Delete profile"), null, delegate
                    {
                        if (!Ask(title, "\"" + own.Name + "\"" + Lang.T(" wirklich löschen?", ": really delete it?"), Lang.T("Löschen", "Delete"), Lang.T("Abbrechen", "Cancel"))) return;
                        ownProfiles.Remove(own);
                        equalizerNow.Name = "";
                        changed();
                    });
                }
                m.Show(more, new Point(0, more.Height + 2));
            };
            later.Tick += delegate { if (later.Interval != 600) later.Interval = 600; };

            dlg.FormClosed += delegate
            {
                later.Dispose();
                if (unsaved) SaveEqualizer();
                tip.SetToolTip(auto, null);
                equalizerDialog = null;
                equalizerAccent = null;
            };
            show();
            tint();
            equalizerAccent = tint;
            equalizerDialog = dlg;
            dlg.ActiveControl = curve;
            dlg.Show(); // the overlay stays usable meanwhile
        }

        private static void AddHeading(ContextMenuStrip m, string text)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text);
            item.Enabled = false;
            m.Items.Add(item);
        }

        private void AddProfile(ContextMenuStrip m, EqProfile p, Action<EqProfile> take)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(p.Name.Replace("&", "&&"), null, delegate { take(p); });
            item.Checked = p.Name == equalizerNow.Name;
            m.Items.Add(item);
        }

        private void ExportProfile(Form owner)
        {
            using (SaveFileDialog d = new SaveFileDialog())
            {
                EqProfile p = equalizerNow.Copy();
                if (p.Name == "") p.Name = Lang.T("Mein Profil", "My profile");
                string file = "Equalizer " + p.Name;
                foreach (char c in Path.GetInvalidFileNameChars()) file = file.Replace(c, '_');
                d.FileName = file + ".txt";
                d.Filter = Lang.T("Equalizer-Profil", "Equalizer profile") + " (*.txt)|*.txt";
                if (d.ShowDialog(owner) != DialogResult.OK) return;
                try { File.WriteAllText(d.FileName, p.ToCode() + "\r\n", new UTF8Encoding(false)); }
                catch (Exception ex) { Tell("Equalizer", ex.Message); }
            }
        }

        // --- Start with Windows ---
        private static string AutostartCommand()
        {
            return "\"" + Application.ExecutablePath + "\" --hidden";
        }

        private static bool IsAutostartOn()
        {
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(AutostartKey))
            {
                if (k == null || !string.Equals(k.GetValue("SpotifyLite") as string, AutostartCommand(), StringComparison.OrdinalIgnoreCase)) return false;
            }
            // Windows has its own switch for it (settings, task manager): an odd first byte means off
            using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(AutostartSwitchKey))
            {
                byte[] state = k != null ? k.GetValue("SpotifyLite") as byte[] : null;
                return state == null || state.Length == 0 || (state[0] & 1) == 0;
            }
        }

        private void SetAutostart(bool on)
        {
            try
            {
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(AutostartKey))
                {
                    if (on) k.SetValue("SpotifyLite", AutostartCommand());
                    else k.DeleteValue("SpotifyLite", false);
                }
                using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(AutostartSwitchKey, true))
                {
                    if (k != null) k.DeleteValue("SpotifyLite", false);
                }
                ShowStatus(on ? Lang.T("Startet ab jetzt mit dem PC", "Now starts with the PC") : Lang.T("Startet nicht mehr mit dem PC", "No longer starts with the PC"));
            }
            catch (Exception ex)
            {
                DebugLog("Autostart: " + ex.Message);
                ShowStatus(Lang.T("Autostart liess sich nicht ändern", "Could not change this setting"));
            }
        }

        // --- Original sound or equal loudness (setting of the audio engine) ---
        private string BackendConfigPath()
        {
            string dir = IsPortableConfigMode() ? GetPortableConfigDir()
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "spotify-player");
            return Path.Combine(dir, "app.toml");
        }

        private bool IsNormalizationOn()
        {
            try { return Regex.IsMatch(File.ReadAllText(BackendConfigPath()), @"(?m)^\s*normalization\s*=\s*true"); }
            catch { return false; }
        }

        private void SetNormalization(bool on)
        {
            if (loginInProgress || engineBusy || pairingCheck) return; // needs a restart of the player
            try
            {
                string path = BackendConfigPath();
                string text = File.ReadAllText(path);
                string line = "normalization = " + (on ? "true" : "false");
                Regex existing = new Regex(@"(?m)^[ \t]*normalization[ \t]*=[ \t]*\w+");
                string changed = existing.IsMatch(text) ? existing.Replace(text, line, 1)
                    : new Regex(@"(?m)^\[device\][ \t]*").Replace(text, "[device]\n" + line, 1);
                if (changed == text) { ShowStatus(Lang.T("Einstellung nicht gefunden", "Setting not found")); return; }
                File.WriteAllText(path, changed, new UTF8Encoding(false));
                RestartHiddenBackend(true); // the engine reads the setting only at start
            }
            catch (Exception ex)
            {
                DebugLog("SetNormalization: " + ex.Message);
                ShowStatus(Lang.T("Einstellung liess sich nicht ändern", "Could not change the setting"));
            }
        }

        // --- Menus ---
        private static string MenuText(string s) { return (s ?? "").Replace("&", "&&"); }

        private static int openMenus = 0;

        private static ContextMenuStrip NewMenu(bool disposeOnClose)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            DarkMenuRenderer.Prepare(m);
            m.Opened += delegate { openMenus++; };
            m.Closed += delegate { openMenus--; };
            if (disposeOnClose)
            {
                // Built for one use: room for check marks only if there are any
                m.Opening += delegate
                {
                    bool marks = false;
                    foreach (ToolStripItem i in m.Items) marks |= i is ToolStripMenuItem && ((ToolStripMenuItem)i).Checked;
                    m.ShowImageMargin = marks;
                };
                // The click handler runs after Closed, so dispose a moment later
                m.Closed += delegate { try { m.BeginInvoke((Action)delegate { m.Dispose(); }); } catch { } };
            }
            return m;
        }

        private static ToolStripMenuItem AddSubMenu(ContextMenuStrip m, string text)
        {
            ToolStripMenuItem sub = new ToolStripMenuItem(text);
            DarkMenuRenderer.Prepare((ToolStripDropDownMenu)sub.DropDown);
            m.Items.Add(sub);
            return sub;
        }

        private void PlayWholePlaylist(MediaItem playlist)
        {
            MediaItem whole = new MediaItem();
            whole.Title = playlist.Title;
            whole.Uri = "";
            whole.ContextUri = playlist.ContextUri;
            PlayTrackAsync(whole);
        }

        private void TrackList_ContextRequested(object sender, TrackClickEventArgs e)
        {
            MediaItem item = e.Item;
            if (item == null || item.IsRecentSearch || activeTab == "pick") return;
            ContextMenuStrip m = NewMenu(true);
            if (item.IsPlaylist || string.IsNullOrEmpty(item.Uri))
            {
                m.Items.Add(Lang.T("Playlist abspielen", "Play playlist"), null, delegate { PlayWholePlaylist(item); });
                if (item.IsPlaylist) m.Items.Add(Lang.T("Playlist öffnen", "Open playlist"), null, delegate { TrackList_ItemActivated(sender, new TrackClickEventArgs(item, e.Index, false, false)); });
            }
            else
            {
                m.Items.Add(Lang.T("Abspielen", "Play"), null, delegate { TrackList_ItemActivated(sender, e); });
                m.Items.Add(Lang.T("Als Nächstes abspielen", "Play next"), null, delegate { AddToQueue(item); });
                m.Items.Add(Lang.T("Zu Playlist hinzufügen...", "Add to playlist..."), null, delegate { ShowPlaylistPicker(item.Uri, item.Title); });
                if (SongLink(item.Uri) != "") m.Items.Add(Lang.T("Link zum Song kopieren", "Copy link to the song"), null, delegate { ShowStatus(CopyText(SongLink(item.Uri)) ? Lang.T("Link kopiert", "Link copied") : Lang.T("Kopieren hat nicht geklappt", "Copying did not work")); });
                bool isLiked = activeTab == "liked" || (item.Uri == currentTrackUri && currentLiked);
                m.Items.Add(isLiked ? Lang.T("Aus Lieblingssongs entfernen", "Remove from liked songs") : Lang.T("Zu Lieblingssongs hinzufügen", "Add to liked songs"), null, delegate { SetLiked(item.Uri, item.Title, !isLiked); });
                MediaItem from = PlaylistToTakeFrom(item);
                if (from != null)
                {
                    // Spotify only takes out all copies of a song at once
                    int copies = (filterOpen ? filterSource : trackList.Items).FindAll(delegate(MediaItem s) { return s.Uri == item.Uri; }).Count;
                    ToolStripItem takeOut = m.Items.Add(copies > 1 ? Lang.T("Aus dieser Playlist entfernen (alle " + copies + ")", "Remove from this playlist (all " + copies + ")")
                        : Lang.T("Aus dieser Playlist entfernen", "Remove from this playlist"), null, delegate { TakeOutOfOpenPlaylist(from, item); });
                    // Places move when a song goes, so not while further pages are on their way
                    takeOut.Enabled = !(listLoading && listGeneration == viewGeneration) && (listRest == null || !listRest.Busy);
                }
            }
            m.Show(Cursor.Position);
        }

        private void BuildTray()
        {
            // Menu of the button in the overlay: settings only, everything else has its own button
            mainMenu = NewMenu(false);
            ContextMenuStrip menu = mainMenu;
            menu.Closed += delegate { mainMenuClosedUtc = DateTime.UtcNow; };
            ToolStripMenuItem signIn = new ToolStripMenuItem(Lang.T("Anmelden", "Sign in"), null, delegate { SwitchAccountAndLogin(); });
            ToolStripMenuItem signOut = new ToolStripMenuItem(Lang.T("Abmelden", "Sign out"), null, delegate { SignOutByUser(); });
            menu.Items.Add(signIn);
            menu.Items.Add(signOut);
            menu.Items.Add("-");
            menu.Items.Add("Equalizer...", null, delegate { ShowEqualizerDialog(null); });
            menu.Items.Add("Lossless...", null, delegate { ShowQualityDialog(); });
            menu.Items.Add(Lang.T("Jam mit Freunden...", "Jam with friends..."), null, delegate { ShowJamDialog(); });
            menu.Items.Add(Lang.T("Tastenkürzel...", "Keyboard shortcuts..."), null, delegate { ShowHotkeyDialog(); });
            menu.Items.Add("-"); // from here on: switches
            ToolStripMenuItem autostart = new ToolStripMenuItem(Lang.T("Beim Einschalten des PCs starten", "Start when the PC turns on"));
            autostart.Click += delegate { SetAutostart(!IsAutostartOn()); };
            menu.Items.Add(autostart);
            ToolStripMenuItem small = new ToolStripMenuItem(Lang.T("Klein machen, wenn die Maus weg ist", "Shrink when the mouse is away"));
            small.Click += delegate
            {
                autoMini = !autoMini;
                SaveSettings();
                ShowFullView();
            };
            menu.Items.Add(small);
            menuDynamicColors = new ToolStripMenuItem(Lang.T("Farben vom Albumcover", "Colors from the album cover"));
            menuDynamicColors.Checked = dynamicAlbumTheme;
            menuDynamicColors.CheckOnClick = true;
            menuDynamicColors.CheckedChanged += delegate
            {
                dynamicAlbumTheme = menuDynamicColors.Checked;
                SaveSettings();
                StartSongTransition(dynamicAlbumTheme ? lastExtractedAccent : accentGreen);
            };
            menu.Items.Add(menuDynamicColors);
            ToolStripMenuItem bright = new ToolStripMenuItem(Lang.T("Heller Modus", "Light mode"));
            bright.Click += delegate
            {
                lightMode = !lightMode;
                SaveSettings();
                ApplyLightMode();
            };
            menu.Items.Add(bright);
            ToolStripMenuItem loudness = new ToolStripMenuItem(Lang.T("Alle Songs gleich laut", "Same volume for all songs"));
            loudness.Click += delegate { SetNormalization(!IsNormalizationOn()); };
            menu.Items.Add(loudness);
            ToolStripMenuItem normalSize = new ToolStripMenuItem(Lang.T("Grösse zurücksetzen", "Reset size"), null, delegate { ApplyUiSize(NormalScale()); savedUiScale = 1f; SaveSettings(); });
            menu.Items.Add(normalSize);
            menu.Items.Add("-");
            menu.Items.Add(Lang.T("Hilfe, wenn kein Ton kommt...", "Help if there is no sound..."), null, delegate { ShowSoloistDialog(); });
            menu.Items.Add(Lang.T("Nach Updates suchen (v", "Check for updates (v") + AppVersion + ")", null, delegate { CheckForUpdatesAsync(true); });
            menu.Items.Add(Lang.T("Player neu starten", "Restart player"), null, delegate { RestartByUser(); });
            menu.Items.Add(Lang.T("Fehlerprotokoll öffnen", "Open error log"), null, delegate { OpenDebugLog(); });
            menu.Items.Add("-");
            EventHandler exit = delegate { Quit(); };
            menu.Items.Add(Lang.T("Beenden", "Quit"), null, exit);
            menu.Opening += delegate
            {
                bool login = !loginInProgress && HasCompleteLogin();
                signIn.Text = loginInProgress ? Lang.T("Anmelden (Browser neu öffnen)", "Sign in (open the browser again)") : Lang.T("Anmelden", "Sign in");
                signIn.Visible = !login;
                signOut.Visible = !loginInProgress && (login || File.Exists(GetActiveTokenPath()) || File.Exists(GetActiveCredentialsPath())); // also an expired or half login
                normalSize.Visible = GdiHelpers.UiScale != NormalScale();
                autostart.Checked = IsAutostartOn();
                small.Checked = autoMini;
                bright.Checked = lightMode;
                loudness.Checked = IsNormalizationOn();
            };

            // Menu of the symbol next to the clock
            ContextMenuStrip tray = NewMenu(false);
            ToolStripItem show = tray.Items.Add("", null, delegate { ToggleVisibility(); });
            ToolStripMenuItem sleep = AddSubMenu(tray, Lang.T("Sleep-Timer", "Sleep timer"));
            int[] minutes = new int[] { 15, 30, 45, 60, 90 };
            for (int i = 0; i < minutes.Length; i++)
            {
                int min = minutes[i];
                sleep.DropDownItems.Add(min + Lang.T(" Minuten", " minutes"), null, delegate { SetSleepTimer(min, false); });
            }
            ToolStripMenuItem sleepEnd = new ToolStripMenuItem(Lang.T("Am Ende des Songs", "At the end of the song"), null, delegate { SetSleepTimer(0, true); });
            ToolStripMenuItem sleepOff = new ToolStripMenuItem(Lang.T("Aus", "Off"), null, delegate { SetSleepTimer(0, false); });
            sleep.DropDownItems.Add(sleepEnd);
            sleep.DropDownItems.Add(sleepOff);

            tray.Items.Add("-");
            tray.Items.Add(Lang.T("Player neu starten", "Restart player"), null, delegate { RestartByUser(); });
            tray.Items.Add(Lang.T("Fehlerprotokoll öffnen", "Open error log"), null, delegate { OpenDebugLog(); });
            tray.Items.Add("-");
            tray.Items.Add(Lang.T("Beenden", "Quit"), null, exit);
            tray.Opening += delegate
            {
                show.Text = Lang.T("Widget zeigen / verstecken", "Show / hide widget") + (hotkeys[0] != 0 ? " (" + HotkeyText(0) + ")" : "");
                bool timed = sleepAtUtc != DateTime.MaxValue;
                sleep.Text = timed ? Lang.T("Sleep-Timer (noch ", "Sleep timer (") + Math.Max(1, (int)Math.Ceiling((sleepAtUtc - DateTime.UtcNow).TotalMinutes)) + Lang.T(" Min.)", " min left)") : Lang.T("Sleep-Timer", "Sleep timer");
                sleepEnd.Checked = sleepEndOfTrack;
                sleepOff.Checked = !timed && !sleepEndOfTrack;
            };

            trayIcon = new NotifyIcon();
            trayIcon.Text = "Spotify Lite";
            trayIcon.Icon = this.Icon != null ? this.Icon : SystemIcons.Application;
            trayIcon.ContextMenuStrip = tray;
            trayIcon.Visible = true;
            trayIcon.DoubleClick += delegate { ToggleVisibility(); };
        }

        private bool Ask(string title, string text, string yes, string no) { return ThemedDialog.Ask(null, title, text, currentAccent, yes, no); }
        private void Tell(string title, string text) { ThemedDialog.Ask(null, title, text, currentAccent, "OK", null); }

        private void Quit()
        {
            allowExit = true;
            if (trayIcon != null) trayIcon.Visible = false;
            // Before the exit: it goes through the open windows and fails when one of them disappears meanwhile
            if (equalizerDialog != null) equalizerDialog.Close();
            Application.Exit();
        }

        private ThemedDialog updateDialog = null;

        // Versions, what is new and the way of the download. zipUrl = "": this version is already the newest one.
        private void ShowUpdateDialog(string version, string notes, string zipUrl, string sha256)
        {
            if (updateDialog != null) { updateDialog.Activate(); return; }
            ThemedDialog dlg = null;
            try
            {
                const int width = 430, left = ThemedDialog.Edge, wide = width - 2 * left;
                bool newer = zipUrl != "";
                Color accent = Theme.Accent(currentAccent);
                dlg = new ThemedDialog(newer ? Lang.T("Update verfügbar", "Update available") : Lang.T("Alles aktuell", "Up to date"), currentAccent, width, 200);
                {
                    int y = ThemedDialog.ContentTop;
                    Label versions = dlg.AddText(newer ? AppVersion + "  →  " + version : "Version " + AppVersion, left, y, wide, 26, accent);
                    versions.Font = dlg.FontTitle;
                    y += 38;

                    bool heading = false;
                    foreach (string raw in notes.Split('\n'))
                    {
                        string line = raw.Trim().TrimStart('•', '-').Trim();
                        if (line == "") continue;
                        if (!heading)
                        {
                            heading = true;
                            dlg.AddText(newer ? Lang.T("Das ist neu", "What is new") : Lang.T("Neu in dieser Version", "New in this version"), left, y, wide, 20, textPrimary).Font = dlg.FontBold;
                            y += 26;
                        }
                        int height = dlg.TextHeight(line, wide - 16);
                        if (GdiHelpers.S(y + height + 130) > Screen.FromControl(this).WorkingArea.Height) // the buttons have to stay on the screen
                        {
                            dlg.AddText("…", left + 16, y, wide - 16, 20, Theme.TextMutedHover);
                            y += 26;
                            break;
                        }
                        dlg.AddText("•", left, y, 14, 20, accent).Font = dlg.FontBold;
                        dlg.AddText(line, left + 16, y, wide - 16, height, Theme.TextMutedHover);
                        y += height + 6;
                    }
                    y += heading ? 14 : 4;

                    bool closed = false;
                    if (newer)
                    {
                        string yes = Lang.T("Jetzt installieren", "Install now"), no = Lang.T("Später", "Later");
                        DialogButton[] footer = dlg.AddFooter(y, yes, DialogResult.None, no, DialogResult.Cancel);
                        DialogButton install = footer[0], later = footer[1];
                        dlg.ActiveControl = install;
                        Label state = dlg.AddText("", left, y, wide, 18, textMuted);
                        int percent = 0;
                        BufferedPanel bar = dlg.Place(new BufferedPanel(), left, y + 24, wide, 6);
                        bar.BackColor = Color.Transparent;
                        bar.Paint += delegate(object s, PaintEventArgs e)
                        {
                            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                            using (GraphicsPath track = GdiHelpers.CreatePill(0f, 0f, bar.Width - 1f, bar.Height - 1f))
                            using (SolidBrush b = new SolidBrush(Theme.Surface)) e.Graphics.FillPath(b, track);
                            using (GraphicsPath done = GdiHelpers.CreatePill(0f, 0f, Math.Max(bar.Height, (bar.Width - 1f) * percent / 100f), bar.Height - 1f))
                            using (SolidBrush b = new SolidBrush(accent)) e.Graphics.FillPath(b, done);
                        };
                        state.Visible = bar.Visible = false;
                        install.Click += delegate
                        {
                            if (state.Visible) return;
                            dlg.Turn();
                            state.Text = Lang.T("Update wird geladen...", "Downloading the update...");
                            state.Visible = bar.Visible = true;
                            install.Visible = later.Visible = false;
                            DownloadAndApplyUpdateAsync(zipUrl, version, sha256, delegate(int now)
                            {
                                if (closed) return false;
                                SafeUi(delegate
                                {
                                    if (closed) return;
                                    percent = now;
                                    if (now >= 100) state.Text = Lang.T("Wird installiert, das Widget startet gleich neu...", "Installing, the widget restarts in a moment...");
                                    bar.Invalidate();
                                });
                                return true;
                            }, delegate { if (!closed) dlg.Finish(DialogResult.Cancel); });
                        };
                    }
                    else dlg.ActiveControl = dlg.AddFooter(y, "OK", DialogResult.OK, null, DialogResult.None)[0];
                    dlg.FormClosed += delegate { closed = true; updateDialog = null; };
                    updateDialog = dlg;
                    dlg.Show(); // the overlay stays usable meanwhile
                }
            }
            catch
            {
                updateDialog = null;
                if (dlg != null) dlg.Dispose();
                throw;
            }
        }

        private static int CompareVersions(string a, string b)
        {
            int[] pa = ParseVersionParts(a);
            int[] pb = ParseVersionParts(b);
            for (int i = 0; i < 3; i++)
            {
                if (pa[i] != pb[i]) return pa[i] > pb[i] ? 1 : -1;
            }
            return 0;
        }

        private static int[] ParseVersionParts(string v)
        {
            int[] res = new int[] { 0, 0, 0 };
            if (string.IsNullOrEmpty(v)) return res;
            string clean = v.Trim().TrimStart('v', 'V');
            string[] segs = clean.Split('.');
            for (int i = 0; i < 3 && i < segs.Length; i++)
            {
                int val;
                if (int.TryParse(segs[i], out val)) res[i] = val;
            }
            return res;
        }

        private void CheckForUpdatesAsync(bool manualCheck)
        {
            if (updateInProgress) return;
            Task.Run(delegate
            {
                try
                {
                    string url = UpdateManifestUrl + "?t=" + DateTime.UtcNow.Ticks;
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                    req.Method = "GET";
                    req.Timeout = 4500;
                    req.UserAgent = "SpotifyLite/" + AppVersion;
                    req.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);

                    string json = "";
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        json = sr.ReadToEnd();
                    }

                    if (string.IsNullOrEmpty(json)) throw new Exception(Lang.T("Leere Antwort vom Update-Server.", "Empty answer from the update server."));

                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(json);
                    string remoteVersion = SafeStr(dict, "version");
                    string zipUrl = SafeStr(dict, "zip_url");
                    string notes = Lang.German || SafeStr(dict, "notes_en") == "" ? SafeStr(dict, "notes") : SafeStr(dict, "notes_en");
                    string sha256 = SafeStr(dict, "sha256");

                    if (CompareVersions(remoteVersion, AppVersion) > 0 && !string.IsNullOrEmpty(zipUrl))
                    {
                        DebugLog("Update available: v" + remoteVersion + " (current v" + AppVersion + ")");
                        SafeUi(delegate
                        {
                            ShowUpdateDialog(remoteVersion, notes, zipUrl, sha256);
                        });
                    }
                    else if (manualCheck)
                    {
                        SafeUi(delegate
                        {
                            ShowUpdateDialog(remoteVersion, remoteVersion == AppVersion ? notes : "", "", "");
                        });
                    }
                }
                catch (Exception ex)
                {
                    DebugLog("Update check failed: " + ex.Message);
                    if (manualCheck)
                    {
                        SafeUi(delegate
                        {
                            Tell(Lang.T("Suche nach Updates", "Check for updates"), Lang.T("Das hat nicht geklappt. Bitte prüfe die Internetverbindung.\n\n", "That did not work. Please check the internet connection.\n\n") + ex.Message);
                        });
                    }
                }
            });
        }

        private static string Sha256OfFile(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
            }
        }

        // Downloads, verifies and unpacks the update while the app keeps running. Only when a complete
        // package is ready does a small batch file swap the files; it restarts the app in every case.
        // progress gets the percentage and returns false to stop the download; failed runs before the error is shown.
        private void DownloadAndApplyUpdateAsync(string zipUrl, string newVersion, string expectedSha256, Func<int, bool> progress, Action failed)
        {
            if (updateInProgress) return;
            updateInProgress = true;

            Task.Run(delegate
            {
                string tempDir = Path.Combine(Path.GetTempPath(), "SpotifyLite_Update");
                string zipPath = Path.Combine(tempDir, "update.zip");
                string extractDir = Path.Combine(tempDir, "extracted");
                string batPath = Path.Combine(tempDir, "apply_update.bat");
                string appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');

                try
                {
                    if (!zipUrl.StartsWith(UpdateUrlPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new Exception(Lang.T("Unerwartete Download-Adresse.", "Unexpected download address."));
                    }

                    string probe = Path.Combine(appDir, "SpotifyOverlay.new"); // without write access the files could not be swapped later
                    File.WriteAllText(probe, "");
                    File.Delete(probe);

                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
                    Directory.CreateDirectory(tempDir);

                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(zipUrl);
                    req.UserAgent = "SpotifyLite/" + AppVersion;
                    req.Timeout = req.ReadWriteTimeout = 30000;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (Stream from = resp.GetResponseStream())
                    using (FileStream to = File.Create(zipPath))
                    {
                        byte[] part = new byte[65536];
                        long got = 0;
                        int read, shown = -1;
                        while ((read = from.Read(part, 0, part.Length)) > 0)
                        {
                            to.Write(part, 0, read);
                            got += read;
                            int now = resp.ContentLength > 0 ? (int)Math.Min(99, got * 100 / resp.ContentLength) : 50;
                            if (now == shown) continue;
                            shown = now;
                            if (!progress(now)) throw new OperationCanceledException();
                        }
                    }

                    if (!string.Equals(Sha256OfFile(zipPath), expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        throw new Exception(Lang.T("Die Datei ist unvollständig oder noch nicht überall verfügbar (Prüfsumme stimmt nicht). Bitte in ein paar Minuten nochmals versuchen.", "The file is incomplete or not available everywhere yet (wrong checksum). Please try again in a few minutes."));
                    }

                    ZipFile.ExtractToDirectory(zipPath, extractDir);
                    string newApp = Path.Combine(extractDir, "Spotify Lite", "app");
                    if (!File.Exists(Path.Combine(newApp, "SpotifyOverlay.exe")))
                    {
                        throw new Exception(Lang.T("Das Update-Paket enthält keine SpotifyOverlay.exe.", "The update package does not contain SpotifyOverlay.exe."));
                    }

                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("@echo off");
                    sb.AppendLine("chcp 65001 >nul");
                    sb.AppendLine("setlocal");
                    sb.AppendLine("cd /d \"%TEMP%\"");
                    sb.AppendLine("set \"NEWAPP=" + newApp.Replace("%", "%%") + "\"");
                    sb.AppendLine("set \"DEST=" + appDir.Replace("%", "%%") + "\"");
                    sb.AppendLine("set TRIES=0");
                    sb.AppendLine("ping -n 3 127.0.0.1 >nul");
                    sb.AppendLine("taskkill /F /IM SpotifyOverlay.exe >nul 2>&1");
                    sb.AppendLine("ping -n 2 127.0.0.1 >nul");
                    sb.AppendLine("copy /Y \"%DEST%\\SpotifyOverlay.exe\" \"%DEST%\\SpotifyOverlay.old\" >nul");
                    sb.AppendLine(":copyexe");
                    sb.AppendLine("copy /Y \"%NEWAPP%\\SpotifyOverlay.exe\" \"%DEST%\\SpotifyOverlay.exe\" >nul 2>&1");
                    sb.AppendLine("if not errorlevel 1 goto copied");
                    sb.AppendLine("set /a TRIES+=1");
                    sb.AppendLine("ping -n 2 127.0.0.1 >nul");
                    sb.AppendLine("if %TRIES% lss 10 goto copyexe");
                    sb.AppendLine("copy /Y \"%DEST%\\SpotifyOverlay.old\" \"%DEST%\\SpotifyOverlay.exe\" >nul 2>&1");
                    sb.AppendLine("goto restart");
                    sb.AppendLine(":copied");
                    sb.AppendLine("copy /Y \"%NEWAPP%\\SpotifyLite.ico\" \"%DEST%\\SpotifyLite.ico\" >nul 2>&1");
                    sb.AppendLine("if exist \"%DEST%\\config\" if not exist \"%DEST%\\config\\app.toml\" copy /Y \"%NEWAPP%\\config\\app.toml\" \"%DEST%\\config\\app.toml\" >nul 2>&1");
                    sb.AppendLine("if not exist \"%DEST%\\spotify_player.exe\" goto restart");
                    sb.AppendLine("fc /b \"%NEWAPP%\\spotify_player.exe\" \"%DEST%\\spotify_player.exe\" >nul 2>&1");
                    sb.AppendLine("if not errorlevel 1 goto restart");
                    sb.AppendLine("taskkill /F /IM spotify_player.exe >nul 2>&1");
                    sb.AppendLine("ping -n 2 127.0.0.1 >nul");
                    sb.AppendLine("copy /Y \"%NEWAPP%\\spotify_player.exe\" \"%DEST%\\spotify_player.exe\" >nul 2>&1");
                    sb.AppendLine(":restart");
                    sb.AppendLine("if not exist \"%DEST%\\SpotifyOverlay.exe\" copy /Y \"%DEST%\\SpotifyOverlay.old\" \"%DEST%\\SpotifyOverlay.exe\" >nul 2>&1");
                    sb.AppendLine("del \"%DEST%\\SpotifyOverlay.old\" >nul 2>&1");
                    sb.AppendLine("start \"\" /D \"%DEST%\" \"%DEST%\\SpotifyOverlay.exe\"");
                    sb.AppendLine("endlocal & rd /s /q \"" + tempDir.Replace("%", "%%") + "\" >nul 2>&1");

                    if (!progress(100)) throw new OperationCanceledException();
                    File.WriteAllText(batPath, sb.ToString(), new UTF8Encoding(false));
                    DebugLog("Applying update v" + newVersion + " via " + batPath);

                    SafeUi(delegate
                    {
                        ProcessStartInfo psi = new ProcessStartInfo();
                        psi.FileName = batPath;
                        psi.WindowStyle = ProcessWindowStyle.Hidden;
                        psi.CreateNoWindow = true;
                        psi.UseShellExecute = true;
                        try { Process.Start(psi); }
                        catch (Exception ex)
                        {
                            updateInProgress = false;
                            DebugLog("Update script could not be started: " + ex.Message);
                            failed();
                            lblFooterStatus.Text = Lang.T("Update hat nicht geklappt", "The update did not work");
                            return;
                        }

                        Quit();
                    });
                }
                catch (OperationCanceledException)
                {
                    updateInProgress = false;
                    DebugLog("Update stopped by user.");
                }
                catch (Exception ex)
                {
                    updateInProgress = false;
                    DebugLog("Update failed: " + ex.Message);
                    SafeUi(delegate
                    {
                        failed();
                        lblFooterStatus.Text = Lang.T("Update hat nicht geklappt", "The update did not work");
                        string why = ex.Message;
                        SafeUi(delegate { Tell(Lang.T("Update hat nicht geklappt", "The update did not work"), Lang.T("Deine bisherige Version läuft weiter.\n\n", "Your current version keeps running.\n\n") + why); }); // after the update window is closed
                    });
                }
            });
        }

        private void ToggleVisibility()
        {
            if (this.Visible) this.Hide();
            else { this.Show(); this.TopMost = true; }
        }

        private void DragWindow_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right)
            {
                mainMenu.Show(Cursor.Position.X + 2, Cursor.Position.Y + 2);
            }
            else if (e.Button == MouseButtons.Left)
            {
                beingDragged = true;
                windowGrab = new Point(Cursor.Position.X - this.Left, Cursor.Position.Y - this.Top - headerPanel.Top);
            }
        }

        // Moving the window. Not left to Windows: that keeps the size from the start of the drag, which cuts the drawer
        // off when it is just opening. The header stays under the pointer, whatever the drawer does meanwhile.
        private Point windowGrab;

        private bool DragMouse(int msg)
        {
            if (!beingDragged) return false;
            bool released = msg == WM_LBUTTONUP;
            // Without the button here the release has been missed, the pointer may be anywhere by now
            if (released || (Control.MouseButtons & MouseButtons.Left) != 0)
            {
                Point to = new Point(Cursor.Position.X - windowGrab.X, Cursor.Position.Y - windowGrab.Y - headerPanel.Top);
                if (to != this.Location) this.Location = to;
            }
            else released = true;
            if (released)
            {
                beingDragged = false;
                ReleaseCapture();
                SaveWindowPosition();
            }
            return true;
        }

        private void SendMediaKey(byte vk)
        {
            keybd_event(vk, 0, KEYEVENTF_EXTENDEDKEY, UIntPtr.Zero);
            keybd_event(vk, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static string ExtractSpotifyAuthUrl(string line)
        {
            if (string.IsNullOrEmpty(line)) return null;
            int idx = line.IndexOf("https://accounts.spotify.com/", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;

            int end = idx;
            while (end < line.Length)
            {
                char ch = line[end];
                if (char.IsWhiteSpace(ch) || ch == '"' || ch == '\'' || ch == '>' || ch == ')') break;
                end++;
            }
            if (end <= idx) return null;
            return line.Substring(idx, end - idx);
        }

        private static string Base64UrlEncode(byte[] bytes)
        {
            return Convert.ToBase64String(bytes)
                .Replace("+", "-")
                .Replace("/", "_")
                .Replace("=", "");
        }

        private static string GenerateRandomBase64Url(int byteLen)
        {
            byte[] buf = new byte[byteLen];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(buf);
            }
            return Base64UrlEncode(buf);
        }

        private static string ComputePkceChallenge(string verifier)
        {
            byte[] ascii = Encoding.ASCII.GetBytes(verifier);
            using (SHA256 sha = SHA256.Create())
            {
                return Base64UrlEncode(sha.ComputeHash(ascii));
            }
        }

        private static Dictionary<string, string> ParseQueryString(string query)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(query)) return map;
            if (query.StartsWith("?")) query = query.Substring(1);
            string[] pairs = query.Split('&');
            for (int i = 0; i < pairs.Length; i++)
            {
                if (string.IsNullOrEmpty(pairs[i])) continue;
                int eq = pairs[i].IndexOf('=');
                if (eq >= 0)
                {
                    string k = Uri.UnescapeDataString(pairs[i].Substring(0, eq).Replace('+', ' '));
                    string v = Uri.UnescapeDataString(pairs[i].Substring(eq + 1).Replace('+', ' '));
                    map[k] = v;
                }
                else
                {
                    string k = Uri.UnescapeDataString(pairs[i].Replace('+', ' '));
                    map[k] = "";
                }
            }
            return map;
        }

        private static void WriteHttpHtmlResponse(NetworkStream stream, string statusLine, string html)
        {
            try
            {
                byte[] body = Encoding.UTF8.GetBytes(html);
                string header = "HTTP/1.1 " + statusLine + "\r\n"
                    + "Content-Type: text/html; charset=utf-8\r\n"
                    + "Content-Length: " + body.Length + "\r\n"
                    + "Connection: close\r\n\r\n";
                byte[] headerBytes = Encoding.ASCII.GetBytes(header);
                stream.Write(headerBytes, 0, headerBytes.Length);
                stream.Write(body, 0, body.Length);
                stream.Flush();
            }
            catch { }
        }

        private bool RunWebApiPkceLogin(out string errMsg)
        {
            errMsg = "";
            string codeVerifier = GenerateRandomBase64Url(48);
            string codeChallenge = ComputePkceChallenge(codeVerifier);
            string state = GenerateRandomBase64Url(18);

            string authUrl = "https://accounts.spotify.com/authorize"
                + "?response_type=code"
                + "&client_id=" + Uri.EscapeDataString(WebApiClientId)
                + "&scope=" + Uri.EscapeDataString(WebApiScopes)
                + "&redirect_uri=" + Uri.EscapeDataString(WebApiRedirectUri)
                + "&state=" + Uri.EscapeDataString(state)
                + "&code_challenge_method=S256"
                + "&code_challenge=" + Uri.EscapeDataString(codeChallenge)
                + (showAccountDialog ? "&show_dialog=true" : "");

            string authCode = null;
            TcpListener listener = null;

            try
            {
                listener = new TcpListener(IPAddress.Loopback, 8989);
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Start();

                try
                {
                    Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });
                    SafeUi(delegate
                    {
                        lblArtist.Text = Lang.T("1/2: Im Browser anmelden", "1/2: Sign in in the browser");
                        lblFooterStatus.Text = Lang.T("Schritt 1 von 2: im Browser bestätigen...", "Step 1 of 2: confirm in the browser...");
                    });
                }
                catch
                {
                    SafeUi(delegate
                    {
                        try { Clipboard.SetText(authUrl); } catch { }
                        Tell(Lang.T("Anmelden", "Sign in"), Lang.T("Der Browser liess sich nicht öffnen.\n\nDer Link zum Anmelden ist kopiert. Öffne deinen Browser und füge ihn oben in die Adresszeile ein.",
                            "The browser could not be opened.\n\nThe sign-in link has been copied. Open your browser and paste it into the address bar."));
                    });
                }

                DateTime deadline = DateTime.UtcNow.AddMinutes(5);
                while (DateTime.UtcNow < deadline && string.IsNullOrEmpty(authCode) && !loginCancelRequested)
                {
                    if (!listener.Pending())
                    {
                        System.Threading.Thread.Sleep(100);
                        continue;
                    }

                    using (TcpClient client = listener.AcceptTcpClient())
                    {
                        client.ReceiveTimeout = 3000;
                        client.SendTimeout = 3000;
                        using (NetworkStream ns = client.GetStream())
                        {
                            byte[] buffer = new byte[8192];
                            int totalRead = 0;
                            try
                            {
                                while (totalRead < buffer.Length)
                                {
                                    int n = ns.Read(buffer, totalRead, buffer.Length - totalRead);
                                    if (n <= 0) break;
                                    totalRead += n;
                                    string partial = Encoding.ASCII.GetString(buffer, 0, totalRead);
                                    if (partial.IndexOf("\r\n\r\n", StringComparison.Ordinal) >= 0)
                                    {
                                        break;
                                    }
                                }
                            }
                            catch { }

                            if (totalRead <= 0) continue;

                            string reqText = Encoding.ASCII.GetString(buffer, 0, totalRead);
                            int lineEnd = reqText.IndexOf('\n');
                            string firstLine = (lineEnd >= 0 ? reqText.Substring(0, lineEnd) : reqText).Trim();
                            string[] parts = firstLine.Split(' ');
                            if (parts.Length < 2)
                            {
                                WriteHttpHtmlResponse(ns, "400 Bad Request", "<html><body>Ungueltige Anfrage</body></html>");
                                continue;
                            }

                            string target = parts[1];
                            int qIdx = target.IndexOf('?');
                            string reqPath = qIdx >= 0 ? target.Substring(0, qIdx) : target;
                            string reqQuery = qIdx >= 0 ? target.Substring(qIdx + 1) : "";

                            if (!string.Equals(reqPath, "/ncspot_login", StringComparison.OrdinalIgnoreCase))
                            {
                                WriteHttpHtmlResponse(ns, "404 Not Found", "<html><body>Not Found</body></html>");
                                continue;
                            }

                            Dictionary<string, string> qParams = ParseQueryString(reqQuery);
                            if (qParams.ContainsKey("error") && !string.IsNullOrEmpty(qParams["error"]))
                            {
                                errMsg = Lang.T("Anmeldung abgebrochen (", "Sign-in cancelled (") + qParams["error"] + ").";
                                WriteHttpHtmlResponse(
                                    ns,
                                    "200 OK",
                                    "<!DOCTYPE html><html><head><meta charset='utf-8'><title>Spotify Lite</title></head>"
                                    + "<body style='background:#101111;color:#f4f6f5;font-family:Segoe UI,sans-serif;text-align:center;padding:48px;'>"
                                    + "" + Lang.T("<h2>Anmeldung abgebrochen</h2><p>Du kannst dieses Fenster schliessen und es in Spotify Lite nochmals versuchen.</p>", "<h2>Sign-in cancelled</h2><p>You can close this window and try again in Spotify Lite.</p>") + "</body></html>");
                                return false;
                            }

                            if (!qParams.ContainsKey("code") || string.IsNullOrEmpty(qParams["code"]))
                            {
                                WriteHttpHtmlResponse(ns, "204 No Content", "");
                                continue;
                            }

                            if (!qParams.ContainsKey("state") || !string.Equals(qParams["state"], state, StringComparison.Ordinal))
                            {
                                WriteHttpHtmlResponse(ns, "400 Bad Request", "<html><body>State mismatch</body></html>");
                                continue;
                            }

                            authCode = qParams["code"];
                            WriteHttpHtmlResponse(
                                ns,
                                "200 OK",
                                "<!DOCTYPE html><html><head><meta charset='utf-8'><title>Spotify Lite</title></head>"
                                + "<body style='background:#101111;color:#f4f6f5;font-family:Segoe UI,sans-serif;text-align:center;padding:48px;'>"
                                + "<h2 style='color:#1db954;'>" + Lang.T("Hat geklappt!", "That worked!") + "</h2><p>"
                                + Lang.T("Du kannst diesen Tab schliessen. Falls noch ein zweiter Schritt nötig ist, öffnet Spotify Lite ihn von selbst.", "You can close this tab. If a second step is needed, Spotify Lite opens it by itself.") + "</p></body></html>");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                errMsg = Lang.T("Der lokale Port 8989 für die Anmeldung ist belegt: ", "The local port 8989 for signing in is in use: ") + ex.Message;
                return false;
            }
            finally
            {
                if (listener != null)
                {
                    try { listener.Stop(); } catch { }
                }
            }

            if (string.IsNullOrEmpty(authCode))
            {
                errMsg = Lang.T("Die Anmeldung hat zu lange gedauert (Schritt 1 von 2).", "Signing in took too long (step 1 of 2).");
                return false;
            }

            try
            {
                string formBody = "grant_type=authorization_code"
                    + "&code=" + Uri.EscapeDataString(authCode)
                    + "&redirect_uri=" + Uri.EscapeDataString(WebApiRedirectUri)
                    + "&client_id=" + Uri.EscapeDataString(WebApiClientId)
                    + "&code_verifier=" + Uri.EscapeDataString(codeVerifier);

                byte[] bodyBytes = Encoding.UTF8.GetBytes(formBody);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://accounts.spotify.com/api/token");
                req.Method = "POST";
                req.ContentType = "application/x-www-form-urlencoded";
                req.ContentLength = bodyBytes.Length;
                req.Timeout = 10000;
                using (Stream st = req.GetRequestStream())
                {
                    st.Write(bodyBytes, 0, bodyBytes.Length);
                }

                string respJson = "";
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    respJson = sr.ReadToEnd();
                }

                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> parsed = ser.Deserialize<Dictionary<string, object>>(respJson);
                string accessToken = SafeStr(parsed, "access_token");
                string refreshToken = SafeStr(parsed, "refresh_token");
                string scopeStr = SafeStr(parsed, "scope");
                if (string.IsNullOrEmpty(scopeStr)) scopeStr = WebApiScopes;
                int expiresIn = 3600;
                if (parsed != null && parsed.ContainsKey("expires_in") && parsed["expires_in"] != null)
                {
                    try { expiresIn = Convert.ToInt32(parsed["expires_in"]); } catch { expiresIn = 3600; }
                }

                if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(refreshToken))
                {
                    errMsg = Lang.T("Spotify hat die Anmeldung nicht bestätigt.", "Spotify did not confirm the sign-in.");
                    return false;
                }

                string expiresAt = DateTime.UtcNow.AddSeconds(expiresIn)
                    .ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", System.Globalization.CultureInfo.InvariantCulture);

                Dictionary<string, object> tokenObj = new Dictionary<string, object>();
                tokenObj["access_token"] = accessToken;
                tokenObj["expires_in"] = expiresIn;
                tokenObj["expires_at"] = expiresAt;
                tokenObj["refresh_token"] = refreshToken;
                tokenObj["scope"] = scopeStr;

                string cacheDir = GetActiveCacheDir();
                if (!Directory.Exists(cacheDir)) Directory.CreateDirectory(cacheDir);
                string tokenPath = GetActiveTokenPath();
                lock (tokenFileLock) File.WriteAllText(tokenPath, ser.Serialize(tokenObj), new UTF8Encoding(false));
                loginExpired = false;
                return true;
            }
            catch (Exception ex)
            {
                errMsg = Lang.T("Die Anmeldung hat nicht geklappt: ", "Signing in did not work: ") + ex.Message;
                return false;
            }
        }

        private bool RunStreamingCredentialsLogin(string exe, out int exitCode, out string errMsg)
        {
            exitCode = 0;
            errMsg = "";
            if (HasStreamingCredentials()) return true;

            SafeUi(delegate
            {
                SetPlayerButton(SignInText); // a closed browser page can be opened again
                lblArtist.Text = Lang.T("2/2: Im Browser bestätigen", "2/2: Confirm in the browser");
                lblFooterStatus.Text = Lang.T("Schritt 2 von 2: im Browser bestätigen...", "Step 2 of 2: confirm in the browser...");
            });

            string args = (GetBackendCliArgs() + " -o login_redirect_uri=" + StreamingRedirectUri).Trim();

            DataReceivedEventHandler handleLine = delegate(object sender, DataReceivedEventArgs e)
            {
                if (e == null || string.IsNullOrEmpty(e.Data)) return;
                string url = ExtractSpotifyAuthUrl(e.Data);
                if (string.IsNullOrEmpty(url)) return;

                // spotify_player.exe already calls open::that_in_background(auth_url);
                // do NOT call Process.Start(url) to avoid opening duplicate browser tabs.
                if (url.IndexOf("65b708073fc0480ea92a077233ca87bd", StringComparison.OrdinalIgnoreCase) >= 0
                    && url.IndexOf("ncspot_login", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    SafeUi(delegate
                    {
                        lblArtist.Text = Lang.T("2/2: Im Browser bestätigen", "2/2: Confirm in the browser");
                        lblFooterStatus.Text = Lang.T("Schritt 2 von 2: im Browser bestätigen...", "Step 2 of 2: confirm in the browser...");
                    });
                }
            };

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.Arguments = args;
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.RedirectStandardInput = true;

                using (Process proc = new Process())
                {
                    proc.StartInfo = psi;
                    proc.OutputDataReceived += handleLine;
                    proc.ErrorDataReceived += handleLine;
                    proc.Start();
                    proc.BeginOutputReadLine();
                    proc.BeginErrorReadLine();

                    DateTime deadline = DateTime.UtcNow.AddMinutes(5);
                    while (DateTime.UtcNow < deadline && !loginCancelRequested)
                    {
                        if (HasStreamingCredentials())
                        {
                            System.Threading.Thread.Sleep(600);
                            if (!proc.HasExited)
                            {
                                try { proc.Kill(); } catch { }
                            }
                            System.Threading.Thread.Sleep(300);
                            DebugLog("Login Phase 2 (streaming credentials.json) succeeded.");
                            return true;
                        }

                        if (proc.HasExited)
                        {
                            exitCode = proc.ExitCode;
                            System.Threading.Thread.Sleep(250);
                            if (HasStreamingCredentials()) return true;
                            if (!loginCancelRequested) errMsg = Lang.T("Schritt 2 von 2 wurde beendet (Code ", "Step 2 of 2 ended (code ") + exitCode + Lang.T("). Bitte prüfe die Internetverbindung und versuche es nochmals.", "). Please check the internet connection and try again.");
                            return false;
                        }

                        System.Threading.Thread.Sleep(250);
                    }

                    if (!proc.HasExited)
                    {
                        try { proc.Kill(); } catch { }
                    }
                    errMsg = Lang.T("Die Anmeldung hat zu lange gedauert (Schritt 2 von 2).", "Signing in took too long (step 2 of 2).");
                    return HasStreamingCredentials();
                }
            }
            catch (Exception ex)
            {
                errMsg = Lang.T("Die Anmeldung lässt sich nicht starten: ", "Signing in could not be started: ") + ex.Message;
                return false;
            }
        }

        private void StartInteractiveLogin()
        {
            if (loginInProgress)
            {
                // Browser tab closed or lost: stop the waiting login and open a new one
                afterLoginCancel = StartInteractiveLogin;
                loginCancelRequested = true;
                lblFooterStatus.Text = Lang.T("Anmeldung startet neu...", "Starting the sign-in again...");
                return;
            }
            string exe = ResolveSpotifyPlayerExe();
            if (!File.Exists(exe))
            {
                Tell("Spotify Lite", Lang.T("spotify_player.exe wurde nicht gefunden.\n\nBitte entpacke die ganze ZIP-Datei und starte Start_und_Installieren.bat.",
                    "spotify_player.exe was not found.\n\nPlease unpack the whole ZIP file and run Start_und_Installieren.bat."));
                return;
            }

            StopBackend();
            DebugLog("StartInteractiveLogin invoked (exe=" + exe + ").");
            loginInProgress = true;
            loginCancelRequested = false;
            accountTierChecked = false;
            accountRetryUtc = DateTime.MinValue;
            nonPremiumWarned = false;
            audioErrorDialogShown = false;
            lblTrack.Text = "Spotify Lite";
            lblArtist.Text = Lang.T("Der Browser wird geöffnet...", "Opening the browser...");
            lblFooterStatus.Text = Lang.T("Warte auf die Anmeldung...", "Waiting for the sign-in...");
            SetPlayerButton(SignInText + "...");

            Task.Run(delegate
            {
                int exitCode = 0;
                string errMsg = "";
                bool phase1Ok = HasWebApiTokenInActiveCache();
                bool phase2Ok = false;

                try
                {
                    if (!phase1Ok)
                    {
                        DebugLog("Login Phase 1 (Web API PKCE) starting...");
                        phase1Ok = RunWebApiPkceLogin(out errMsg);
                        DebugLog("Login Phase 1 result: ok=" + phase1Ok + (string.IsNullOrEmpty(errMsg) ? "" : (" | err=" + errMsg)));
                        if (phase1Ok)
                        {
                            // Give Windows a brief moment to fully release loopback port 8989 before Phase 2 binds it
                            System.Threading.Thread.Sleep(300);
                        }
                    }

                    // Set up, but not known whether it belongs to this account: that is so after signing out
                    bool tryBack = phase1Ok && !useSoloist && !loginCancelRequested && !File.Exists(SoloistMark("paired"));
                    if (phase1Ok && (useSoloist || (tryBack && BringSoloistBack()))) phase2Ok = true;
                    else if (phase1Ok)
                    {
                        DebugLog("Login Phase 2 (streaming credentials) starting...");
                        // The check above is not repeated with the first song
                        if (tryBack && !loginCancelRequested) { soloistRefusedAccount = accountGeneration; soloistRefusedUtc = DateTime.UtcNow; }
                        phase2Ok = RunStreamingCredentialsLogin(exe, out exitCode, out errMsg);
                        DebugLog("Login Phase 2 result: ok=" + phase2Ok + " | exitCode=" + exitCode + (string.IsNullOrEmpty(errMsg) ? "" : (" | err=" + errMsg)));
                    }
                }
                catch (Exception ex) // the login has to end in any case, otherwise nothing works any more
                {
                    DebugLog("Login: " + ex.Message);
                    errMsg = Lang.T("Die Anmeldung hat nicht geklappt: ", "Signing in did not work: ") + ex.Message;
                }

                SafeUi(delegate
                {
                    loginInProgress = false;
                    if (afterLoginCancel != null)
                    {
                        Action next = afterLoginCancel;
                        afterLoginCancel = null;
                        next();
                        return;
                    }
                    bool ok = HasCompleteLogin();
                    if (ok) showAccountDialog = false; // cancelled: the next try has to ask for the account too

                    if (exitCode == -1073741515) // 0xC0000135: missing VC++ runtime DLL
                    {
                        Tell(Lang.T("Windows-Komponente fehlt", "Windows component missing"),
                            Lang.T("Spotify Lite braucht noch \"Microsoft Visual C++ Redistributable x64\".\n\nBitte installiere es von dieser Adresse:\nhttps://aka.ms/vs/17/release/vc_redist.x64.exe",
                            "Spotify Lite also needs \"Microsoft Visual C++ Redistributable x64\".\n\nPlease install it from this address:\nhttps://aka.ms/vs/17/release/vc_redist.x64.exe"));
                    }
                    else if (!ok && !string.IsNullOrEmpty(errMsg))
                    {
                        Tell(Lang.T("Anmelden", "Sign in"), errMsg);
                    }

                    if (ok && phase2Ok)
                    {
                        lblArtist.Text = Lang.T("Bereit • Klicke auf den Pfeil", "Ready • Click the arrow"); // until a song is known
                        SetPlayerButton("");
                        lblTrack.Text = "Spotify Lite";
                        EnsureHiddenBackendRunning();
                        lblFooterStatus.Text = ReadyText();
                        cachedPlaylists.Clear();
                        if (isExpanded && activeTab == "playlists") LoadPlaylistsAsync();
                        PollNowPlayingAsync();
                    }
                    else
                    {
                        SetPlayerButton(SignInText);
                        if (HasWebApiTokenInActiveCache() && !HasStreamingCredentials())
                        {
                            lblArtist.Text = Lang.T("Bitte fertig anmelden (3 Punkte)", "Please finish signing in (3 dots)");
                            lblFooterStatus.Text = Lang.T("Schritt 2 von 2 fehlt noch", "Step 2 of 2 is missing");
                        }
                        else
                        {
                            lblArtist.Text = Lang.T("Bitte anmelden (drei Punkte)", "Please sign in (three dots)");
                            lblFooterStatus.Text = Lang.T("Anmeldung nicht abgeschlossen", "Sign-in not finished");
                        }
                    }
                });
            });
        }

        private void SwitchAccountAndLogin()
        {
            showAccountDialog = true; // otherwise Spotify silently reuses the account signed in in the browser
            if (loginInProgress)
            {
                afterLoginCancel = SwitchAccountAndLogin;
                loginCancelRequested = true;
                return;
            }
            SignOut();
            StartInteractiveLogin();
        }

        // Exists once somebody has signed out here: the login of another program on this PC is not taken over then
        private string SignedOutMark
        {
            get { return Path.Combine(GetActiveCacheDir(), "signed_out"); }
        }

        private void SignOutByUser()
        {
            if (loginInProgress) return;
            if (!Ask(Lang.T("Von Spotify abmelden?", "Sign out of Spotify?"),
                Lang.T("Die Musik in Spotify Lite stoppt. Du kannst dich jederzeit wieder anmelden, auch mit einem anderen Konto.", "The music in Spotify Lite stops. You can sign in again at any time, also with another account."),
                Lang.T("Abmelden", "Sign out"), Lang.T("Abbrechen", "Cancel"))) return;
            if (isPlaying && VolumeProcess == "Spotify")
            {
                // Plays in the Spotify app, which goes on running
                Task pause = Task.Run(delegate
                {
                    try { ApiRequest("PUT", "https://api.spotify.com/v1/me/player/pause", null); }
                    catch (Exception ex) { DebugLog("Pause before signing out: " + ex.Message); }
                });
                pause.Wait(2000);
            }
            SignOut();
            DebugLog("Signed out by user.");
            showAccountDialog = true;
            if (isExpanded) ToggleDrawer();
            PollNowPlayingAsync(); // shows that nobody is signed in
        }

        private void SignOut()
        {
            StopBackend();
            // It is paired with the old account. Whether the next one is the same shows after signing in, see BringSoloistBack.
            useSoloist = false;
            SaveSettings();
            lastStarted = null;
            try { File.Delete(SoloistMark("paired")); } catch { }
            try { File.WriteAllText(SignedOutMark, ""); } catch { }
            try
            {
                string cacheDir = GetActiveCacheDir();
                string tok = Path.Combine(cacheDir, TokenFileName);
                string creds = Path.Combine(cacheDir, "credentials.json");
                try { lock (tokenFileLock) { if (File.Exists(tok)) File.Delete(tok); } }
                catch (Exception ex) { DebugLog("Sign out: " + ex.Message); }
                if (File.Exists(creds)) File.Delete(creds);
            }
            catch (Exception ex) { DebugLog("Sign out: " + ex.Message); }

            cachedPlaylists.Clear();
            ForgetKnownSongs();
            cachedLiked.Clear();
            likedRest = null;
            searchCache.Clear();
            activeSearch = null;
            cachedSpotifyLiteDeviceId = "";
            ForgetAccount();
        }

        // UI thread. Nothing of the old account may stay on the screen or arrive late.
        private void ForgetAccount()
        {
            accountGeneration++;
            autoplayGeneration++;
            userId = "";
            accountProduct = "";
            chosenDeviceId = "";
            knownDevices = new List<PlayDevice>();
            deviceMenuGen++;
            switchGen++;
            playlistsLoadedUtc = DateTime.MinValue;
            likedLoadedUtc = DateTime.MinValue;
            pickFromItems = null;
            pickFromRest = null;
            lock (autoplayLock)
            {
                pendingAutoplay = new List<MediaItem>();
                pendingAutoplaySeed = "";
                userQueued.Clear();
            }
            StopAppRepeat();
            ForgetWantedOrder();

            currentTrackUri = "";
            currentAlbumUri = "";
            playingContextUri = null;
            clickedUri = "";
            clickedUntilUtc = pressedUntilUtc = DateTime.MinValue;
            likeGeneration++;
            likeCheckedUri = "";
            SetHeart(false);
            lastArtUrl = "";
            picArt.SetImage(null); // the logo
            picArt.SetFade(1f);
            lblTrack.Text = "Spotify Lite";
            currentDurationMs = lastProgressMs = 0;
            lblTimeCur.Text = lblTimeDur.Text = FormatMs(0);
            SetProgress(0f);

            isPlaying = false; // otherwise the progress bar runs on
            FollowLyrics();
            mediaTitle = "";
            mediaArtist = "";
            btnPlay.Glyph = "▶";
            btnPlay.Invalidate();
            viewGeneration++;
            activeTab = "playlists";
            UpdateTabStyles();
            PopulateList(new List<MediaItem>(), Lang.T("Deine Playlists", "Your playlists"), false, "");
        }

        // --- Second engine: Soloist, the official headless player from Spotify ---
        // Spotify does not allow passing it on, so everybody gets it from Spotify and uses an own key.
        // It lives next to the app folder, so that neither the ZIP nor the repository can ever contain a key.
        // Playback is controlled the same way as with the standard engine: over the Web API, by device name.
        private const string SoloistUrl = "https://soloist-builds.spotifycdn.com/soloist_release_windows_x86_64.zip";
        private const string SoloistKeyPage = "https://developer.spotify.com/dashboard/soloist";
        private const string SoloistTermsPage = "https://www.spotify.com/legal/end-user-agreement/";
        private const string SoloistDevice = "Spotify Lite (Soloist)";

        private const int SoloistExpired = 10; // exit code, a build works for 90 days
        private static bool useSoloist = false;
        private static string soloistDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SpotifyLite", "soloist");
        private volatile bool engineBusy = false; // the setup is using Soloist: no automatic start meanwhile
        private volatile bool pairingCheck = false; // the setup is looking for the device itself
        private readonly Queue<string> soloistLog = new Queue<string>();

        private static string EngineProcess { get { return useSoloist ? "soloist" : "spotify_player"; } }
        private static string SoloistExe { get { return Path.Combine(soloistDir, "bin", "soloist.exe"); } }
        private static bool SoloistReady { get { return File.Exists(SoloistExe) && File.Exists(SoloistMark("key")) && File.Exists(SoloistMark("paired")); } }
        private static string SoloistMark(string step) { return Path.Combine(soloistDir, step + ".ok"); }

        // The device of the running engine; the other engine can stay in the list for a moment after a change
        private static bool IsThisPc(string device)
        {
            bool soloist = device.IndexOf("(Soloist)", StringComparison.OrdinalIgnoreCase) >= 0;
            return device.IndexOf("Spotify Lite", StringComparison.OrdinalIgnoreCase) >= 0 && soloist == useSoloist;
        }

        private static string SoloistFolders()
        {
            return "--data-dir \"" + Path.Combine(soloistDir, "data") + "\"";
        }

        private string SoloistArgs()
        {
            return "--device-name \"" + SoloistDevice + "\" " + SoloistFolders() + " --cache-dir \"" + Path.Combine(soloistDir, "cache")
                + "\" --ws 127.0.0.1:0 --cache-size 300 --initial-volume 80 --volume-normalization " + (IsNormalizationOn() ? "normal" : "off");
        }

        // --- Direct line to the running Soloist ---
        // Commands and the current song do not take the way over the Web API, which Spotify holds back for seconds at
        // times. Without the line (standard engine, music on another device) everything goes over the Web API.
        private volatile SoloistLink engineLink = null;
        private volatile bool pollAgain = false;
        private volatile bool likeCheckRunning = false;
        private volatile bool linkNews = false;

        private static string SoloistPortFile { get { return Path.Combine(soloistDir, "data", "ws.port"); } }
        private bool EngineAnswers { get { SoloistLink l = engineLink; return l != null && useSoloist && chosenDeviceId == "" && l.Active; } }

        // UI thread
        private void KeepEngineLink()
        {
            SoloistLink l = engineLink;
            if (l != null && !useSoloist) { engineLink = null; l.Close(); UpdateBadge(); }
            if (l != null || !useSoloist) return;
            engineLink = new SoloistLink(SoloistPortFile, delegate
            {
                if (linkNews) return; // one poll shows several changes
                linkNews = true;
                SafeUi(delegate { linkNews = false; RefreshReady(); PollNowPlayingAsync(); });
            }, DebugLog);
        }

        // The answer of the player on this PC, or null when the Web API has to do it
        private string AskEngine(string method, string url)
        {
            const string player = "https://api.spotify.com/v1/me/player";
            if (!url.StartsWith(player, StringComparison.Ordinal) || !EngineAnswers) return null;
            SoloistLink l = engineLink;
            string rest = url.Substring(player.Length);
            int q = rest.IndexOf('?');
            string path = q < 0 ? rest : rest.Substring(0, q);
            Dictionary<string, string> args = new Dictionary<string, string>();
            foreach (string part in (q < 0 ? "" : rest.Substring(q + 1)).Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0) args[part.Substring(0, eq)] = Uri.UnescapeDataString(part.Substring(eq + 1));
            }
            string own = cachedSpotifyLiteDeviceId;
            if (args.ContainsKey("device_id") && args["device_id"] != own) return null;
            if (method == "GET") return path == "" ? l.PlayerJson(SoloistDevice, own) : (path == "/queue" ? l.QueueJson() : null);
            bool done = false;
            switch (path)
            {
                case "/play": done = l.Command("play", null, null); break;
                case "/pause": done = l.Command("pause", null, null); break;
                case "/next": done = l.Command("skip_next", null, null); break;
                case "/previous": done = l.Command("skip_prev", null, null); break;
                case "/seek": done = l.Command("seek", "position_ms", int.Parse(args["position_ms"])); break;
                case "/shuffle": done = l.Command("set_shuffle", "enabled", args["state"] == "true"); break;
                case "/repeat":
                    bool song = args["state"] == "track";
                    done = song
                        ? l.Command("set_repeat_context", "enabled", false) && l.Command("set_repeat_track", "enabled", true)
                        : l.Command("set_repeat_track", "enabled", false) && l.Command("set_repeat_context", "enabled", args["state"] == "context");
                    break;
                case "/queue":
                    done = args["uri"].StartsWith("spotify:track:", StringComparison.Ordinal) && l.Command("add_to_queue", "uri", args["uri"]);
                    break;
            }
            return done ? "" : null;
        }

        private Process StartSoloist(string args)
        {
            ProcessStartInfo psi = new ProcessStartInfo(SoloistExe, args);
            psi.WorkingDirectory = soloistDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardInput = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            Process p = new Process();
            p.StartInfo = psi;
            DataReceivedEventHandler keep = delegate(object s, DataReceivedEventArgs e)
            {
                if (string.IsNullOrEmpty(e.Data)) return;
                lock (soloistLog)
                {
                    soloistLog.Enqueue(e.Data);
                    while (soloistLog.Count > 80) soloistLog.Dequeue();
                }
            };
            p.OutputDataReceived += keep;
            p.ErrorDataReceived += keep;
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            return p;
        }

        // Only our own copy: somebody may run Soloist for something else
        // Process.MainModule does not work here: this app is a 32-bit program (needs less memory), the player is not
        [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int id);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll")] private static extern bool GetExitCodeProcess(IntPtr process, out int code);

        // Like Process.ProcessName, which reads the list of all processes for it; "" if it has ended or may not be asked
        internal static string ProgramName(int id)
        {
            IntPtr h = OpenProcess(0x1000, false, id);
            if (h == IntPtr.Zero) return "";
            try
            {
                int code;
                if (!GetExitCodeProcess(h, out code) || code != 259) return ""; // 259: still running
            }
            finally { CloseHandle(h); }
            return Path.GetFileNameWithoutExtension(ProgramPath(id));
        }

        internal static string ProgramPath(int id)
        {
            IntPtr h = OpenProcess(0x1000, false, id);
            if (h == IntPtr.Zero) return "";
            try
            {
                StringBuilder name = new StringBuilder(1024);
                int size = name.Capacity;
                return QueryFullProcessImageName(h, 0, name, ref size) ? name.ToString() : "";
            }
            finally { CloseHandle(h); }
        }

        private static void StopSoloist()
        {
            Process[] procs = Process.GetProcessesByName("soloist");
            for (int i = 0; i < procs.Length; i++)
            {
                try
                {
                    if (string.Equals(ProgramPath(procs[i].Id), SoloistExe, StringComparison.OrdinalIgnoreCase))
                    {
                        procs[i].Kill();
                        procs[i].WaitForExit(2000);
                    }
                }
                catch { }
                finally { procs[i].Dispose(); }
            }
        }

        private DateTime soloistRenewedUtc = DateTime.MinValue;

        private void WatchSoloistStart(Process p)
        {
            try
            {
                if (p.WaitForExit(2500))
                {
                    int code = p.ExitCode;
                    DebugLog("Soloist stopped right after the start, code " + code);
                    if (code == SoloistExpired && (DateTime.UtcNow - soloistRenewedUtc).TotalHours > 1) // never load it again and again
                    {
                        SafeUi(delegate { lblFooterStatus.Text = Lang.T("Soloist wird erneuert...", "Renewing Soloist..."); });
                        DownloadSoloist();
                        soloistRenewedUtc = DateTime.UtcNow; // only after success: without internet it may be tried again
                        SafeUi(delegate { EnsureHiddenBackendRunning(); });
                        return;
                    }
                    if (pairingCheck || !useSoloist || IsSpotifyPlayerRunning()) return;
                    SafeUi(delegate
                    {
                        backendOnline = false;
                        statusDot.Invalidate();
                        lblFooterStatus.Text = Lang.T("Soloist startet nicht, siehe Fehlerprotokoll", "Soloist does not start, see the error log");
                        SetPlayerButton(StartPlayerText);
                    });
                    return;
                }
                if (pairingCheck || !useSoloist || FindSoloistDevice(5)) return;
                DebugLog("Soloist is running, but not among the devices of this account.");
                SafeUi(delegate { if (useSoloist && !engineBusy) lblFooterStatus.Text = Lang.T("Soloist nicht gekoppelt (drei Punkte, Hilfe)", "Soloist is not paired (three dots, help)"); });
            }
            catch (Exception ex)
            {
                DebugLog("Soloist start: " + ex.Message);
            }
            finally { p.Dispose(); }
        }

        // Background thread. Turns on a Soloist that has been set up here before and makes sure that it belongs to the
        // account signed in now. If not, everything is as before, only the engine is stopped and has to be started again.
        private bool BringSoloistBack()
        {
            if (useSoloist || engineBusy || pairingCheck || !File.Exists(SoloistExe) || !File.Exists(SoloistMark("key"))) return false;
            pairingCheck = true;
            bool found = false;
            try
            {
                DebugLog("Soloist is set up on this PC, trying it.");
                SafeUi(delegate { lblFooterStatus.Text = Lang.T("Wechsle zu Soloist...", "Switching to Soloist..."); });
                StopBackend();
                useSoloist = true;
                lock (deviceLock) { cachedSpotifyLiteDeviceId = ""; cachedSpotifyLiteActive = false; }
                SafeUi(delegate { EnsureHiddenBackendRunning(); });
                DateTime end = DateTime.UtcNow.AddSeconds(25);
                while (!found && useSoloist && !(loginInProgress && loginCancelRequested) && DateTime.UtcNow < end)
                {
                    System.Threading.Thread.Sleep(1500);
                    try
                    {
                        foreach (PlayDevice d in ReadDevices(ApiRequestPatient("GET", "https://api.spotify.com/v1/me/player/devices", null))) found |= d.ThisPc;
                    }
                    catch (Exception ex) { DebugLog("Soloist check: " + ex.Message); }
                }
                if (found && useSoloist)
                {
                    File.WriteAllText(SoloistMark("paired"), "");
                    SafeUi(SaveSettings);
                    DebugLog("Soloist is back on.");
                    return true;
                }
                DebugLog("Soloist does not belong to this account.");
                if (useSoloist)
                {
                    StopBackend();
                    useSoloist = false;
                    try { File.Delete(SoloistMark("paired")); } catch { }
                }
                lock (deviceLock) { cachedSpotifyLiteDeviceId = ""; cachedSpotifyLiteActive = false; }
                return false;
            }
            finally
            {
                pairingCheck = false;
                if (!useSoloist) SafeUi(delegate { if (!loginInProgress) EnsureHiddenBackendRunning(); });
            }
        }

        private bool FindSoloistDevice(int rounds)
        {
            for (int i = 0; i < rounds && useSoloist; i++)
            {
                try
                {
                    // Waits out a rate limit: only a list without the device counts as an answer
                    foreach (PlayDevice d in ReadDevices(ApiRequestPatient("GET", "https://api.spotify.com/v1/me/player/devices", null)))
                    {
                        if (!d.ThisPc) continue;
                        lock (deviceLock) { cachedSpotifyLiteDeviceId = d.Id; cachedSpotifyLiteActive = d.Active; lastDeviceQueryUtc = DateTime.UtcNow; }
                        return true;
                    }
                }
                catch (Exception ex) { DebugLog("Looking for Soloist: " + ex.Message); }
                System.Threading.Thread.Sleep(1500);
            }
            return false;
        }

        private static readonly object soloistDownloadLock = new object();

        private static void DownloadSoloist()
        {
            lock (soloistDownloadLock) FetchSoloist(); // two at once would use the same files
        }

        private static void FetchSoloist()
        {
            Directory.CreateDirectory(soloistDir);
            string zip = Path.Combine(soloistDir, "soloist.zip"), unpacked = Path.Combine(soloistDir, "unpacked"), ready = Path.Combine(soloistDir, "bin.new");
            using (WebClient wc = new WebClient()) wc.DownloadFile(SoloistUrl, zip);
            if (Directory.Exists(unpacked)) Directory.Delete(unpacked, true);
            ZipFile.ExtractToDirectory(zip, unpacked);
            File.Delete(zip);
            string[] found = Directory.GetFiles(unpacked, "soloist.exe", SearchOption.AllDirectories);
            if (found.Length == 0) throw new InvalidDataException("soloist.exe fehlt im Download von Spotify");
            File.SetLastWriteTimeUtc(found[0], DateTime.UtcNow); // tells RefreshSoloist its age
            if (Directory.Exists(ready)) Directory.Delete(ready, true);
            Directory.Move(Path.GetDirectoryName(found[0]), ready);
            if (Directory.Exists(unpacked)) Directory.Delete(unpacked, true);
        }

        // A new build waits next to the running one until the engine starts again
        private void PutSoloistInPlace()
        {
            string ready = Path.Combine(soloistDir, "bin.new"), bin = Path.Combine(soloistDir, "bin");
            try
            {
                if (!Directory.Exists(ready)) return;
                string old = Path.Combine(soloistDir, "bin.old");
                if (Directory.Exists(old)) Directory.Delete(old, true);
                if (Directory.Exists(bin)) Directory.Move(bin, old);
                try { Directory.Move(ready, bin); }
                catch { if (Directory.Exists(old) && !Directory.Exists(bin)) Directory.Move(old, bin); throw; }
                try { Directory.Delete(old, true); } catch { }
            }
            catch (Exception ex) { DebugLog("Soloist update: " + ex.Message); }
        }

        // Builds expire after 90 days: fetch the next one long before that, it is used from the next start on
        private void RefreshSoloist()
        {
            try
            {
                if (!useSoloist || !File.Exists(SoloistExe) || (DateTime.UtcNow - File.GetLastWriteTimeUtc(SoloistExe)).TotalDays < 45) return;
                DownloadSoloist();
                DebugLog("Newer Soloist build downloaded, used from the next start on.");
            }
            catch (Exception ex) { DebugLog("Soloist update: " + ex.Message); }
        }

        // The key goes in over stdin: command lines are visible to other programs
        private int SaveSoloistKey(string key)
        {
            using (Process p = StartSoloist("setup-api-key " + SoloistFolders()))
            {
                byte[] line = Encoding.ASCII.GetBytes(key + "\n");
                p.StandardInput.BaseStream.Write(line, 0, line.Length);
                p.StandardInput.BaseStream.Flush();
                p.StandardInput.Close();
                if (p.WaitForExit(15000)) return p.ExitCode;
                try { p.Kill(); } catch { }
                return -1;
            }
        }

        private void AppendSoloistLog(StringBuilder snap)
        {
            string[] lines;
            lock (soloistLog) lines = soloistLog.ToArray();
            if (!useSoloist && lines.Length == 0) return;
            snap.AppendLine("SoloistReady: " + SoloistReady + " | Exists=" + File.Exists(SoloistExe));
            snap.AppendLine("--- Letzte Zeilen von Soloist ---");
            for (int i = 0; i < lines.Length; i++) snap.AppendLine("  " + MaskSecrets(lines[i]));
        }

        // Keys, tokens and account names must not end up in a log that is sent to somebody
        private static string MaskSecrets(string line)
        {
            line = Regex.Replace(line, @"[A-Za-z0-9_\-+/=]{20,}", "(verborgen)");
            line = Regex.Replace(line, @"[\w.\-+]+@[\w\-]+\.[\w.]+", "(Konto)");
            return Regex.Replace(line, @"(?i)\b(user\w*|account|logged in as|authenticated as)(\W{1,4})\S+", "$1$2(Konto)");
        }

        // UI thread. Music belongs to the player of this app again, also when a search for the Spotify app is still going on
        private void BackToThisPc()
        {
            switchGen++;
            chosenDeviceId = "";
            knownDevices = new List<PlayDevice>();
        }

        private void UseSoloist(bool on)
        {
            if (on == useSoloist) return;
            if (on && !SoloistReady) { ShowSoloistDialog(); return; }
            BackToThisPc();
            StopBackend();
            useSoloist = on;
            SaveSettings();
            RestartHiddenBackend(true);
        }

        // Help for accounts whose songs stay silent with the built-in player. One step after the other, each with one
        // main button; everything that needs no decision (download, saving, starting to pair) happens by itself.
        private void ShowSoloistDialog()
        {
            if (engineBusy || loginInProgress || pairingCheck) return;
            if (!HasWebToken()) { Tell("Spotify Lite", Lang.T("Bitte zuerst bei Spotify anmelden.", "Please sign in to Spotify first.")); return; }
            const int Width = 440, Wide = Width - 2 * ThemedDialog.Edge;
            bool closed = false, stopped = false, cancelled = false;
            using (ThemedDialog dlg = new ThemedDialog(Lang.T("Hilfe, wenn kein Ton kommt", "Help if there is no sound"), currentAccent, Width, 372))
            {
                List<Control> page = new List<Control>();
                int y = 0; // where the next text or row of buttons begins
                Action clear = delegate
                {
                    dlg.Turn();
                    foreach (Control c in page) c.Dispose(); // also takes it out of the dialog
                    page.Clear();
                    y = ThemedDialog.ContentTop;
                };
                Action<string, bool> text = delegate(string s, bool strong)
                {
                    int h = strong ? 20 : dlg.TextHeight(s, Wide);
                    Label l = dlg.AddText(s, ThemedDialog.Edge, y, Wide, h, strong ? textPrimary : textMuted);
                    if (strong) l.Font = dlg.FontBold;
                    page.Add(l);
                    y += h + (strong ? 4 : 14);
                };
                // All buttons of a row stand at the same height; done goes on below them
                Action<string, int, int, bool, Action> button = delegate(string s, int x, int w, bool primary, Action click)
                {
                    DialogButton b = dlg.AddButton(s, x, y, w, ThemedDialog.ButtonHeight, primary, DialogResult.None);
                    if (primary) dlg.ActiveControl = b;
                    // After the click event is over: the click may remove this very button
                    b.Click += delegate { dlg.BeginInvoke((MethodInvoker)delegate { if (!closed) click(); }); };
                    page.Add(b);
                };
                // The buttons of a page, on the right as in all dialogs; the page ends below them
                Action<string, Action, string, Action> footer = delegate(string main, Action mainClick, string second, Action secondClick)
                {
                    y += 6;
                    int right = Width - ThemedDialog.Edge - (second != null ? dlg.ButtonWidth(second) + 8 : 0);
                    button(main, right - dlg.ButtonWidth(main), dlg.ButtonWidth(main), true, mainClick);
                    if (second != null) button(second, right + 8, dlg.ButtonWidth(second), false, secondClick);
                    dlg.SetHeight(y + ThemedDialog.ButtonHeight + ThemedDialog.FooterSpace);
                };
                const int Left = ThemedDialog.Edge;
                Action start = null, askKey = null, pair = null, active = null;

                // Shows a waiting page, runs the step in the background and goes on with what it returns
                Action<string, string, Action, Func<Action>> run = delegate(string title, string info, Action cancel, Func<Action> step)
                {
                    clear();
                    text(title, true);
                    text(info, false);
                    // Without buttons it lasts only a moment: then the size stays
                    if (cancel != null) footer(Lang.T("Spotify-App öffnen", "Open Spotify app"), delegate { OpenPage("spotify:"); }, Lang.T("Abbrechen", "Cancel"), cancel);
                    Task.Run(delegate
                    {
                        Action next;
                        try { next = step(); }
                        catch (Exception ex)
                        {
                            DebugLog("Soloist setup: " + ex.Message);
                            next = null;
                        }
                        SafeUi(delegate
                        {
                            if (closed) return;
                            if (next != null) { next(); return; }
                            clear();
                            text(Lang.T("Das hat nicht geklappt", "That did not work"), true);
                            text(Lang.T("Bitte prüfe die Internetverbindung und versuche es nochmals. Der Grund steht im Fehlerprotokoll.", "Please check the internet connection and try again. The error log names the reason."), false);
                            footer(Lang.T("Zurück", "Back"), start, null, null);
                        });
                    });
                };
                // The setup and the engine cannot use the same folder at the same time
                Action stopEngine = delegate
                {
                    engineBusy = true;
                    stopped = true;
                    BackToThisPc();
                    StopBackend();
                };

                start = delegate
                {
                    if (useSoloist && !stopped) { active(); return; }
                    clear();
                    text(Lang.T("Spotify sperrt bei manchen Konten den eingebauten Player. Dann werden Songs ohne Ton übersprungen. So hörst du trotzdem Musik:", "Spotify blocks the built-in player for some accounts. Songs are then skipped without sound. This is how you hear music anyway:"), false);
                    text(Lang.T("Am einfachsten: die normale Spotify-App", "The easiest way: the normal Spotify app"), true);
                    text(Lang.T("Sie spielt im Hintergrund, Spotify Lite steuert sie. Sobald sie offen ist, schaltet Spotify Lite von selbst auf sie um.", "It plays in the background, Spotify Lite controls it. As soon as it is open, Spotify Lite switches to it by itself."), false);
                    button(Lang.T("Spotify-App öffnen", "Open Spotify app"), Left, (Wide - 8) / 2, true, delegate { OpenPage("spotify:"); SwitchToSpotifyApp(); });
                    y += ThemedDialog.ButtonHeight + 24;
                    text(Lang.T("Sparsamer: Soloist, der kleine Player von Spotify", "Lighter: Soloist, the small player by Spotify"), true);
                    text(SoloistReady ? Lang.T("Ist auf diesem PC schon eingerichtet.", "Already set up on this PC.") : Lang.T("Braucht einmal etwa fünf Minuten und einen kostenlosen Schlüssel von Spotify. Er wird direkt bei Spotify geladen (10 MB).", "Takes about five minutes once and a free key from Spotify. It is downloaded directly from Spotify (10 MB)."), false);
                    if (SoloistReady) button(Lang.T("Einschalten", "Turn on"), Left, (Wide - 8) / 2, false, delegate { stopped = false; engineBusy = false; dlg.DialogResult = DialogResult.OK; UseSoloist(true); });
                    else button(Lang.T("Soloist einrichten", "Set up Soloist"), Left, (Wide - 8) / 2, false, delegate
                    {
                        if (File.Exists(SoloistMark("key")) && File.Exists(SoloistExe))
                        {
                            BackToThisPc();
                            run(Lang.T("Soloist wird gestartet...", "Starting Soloist..."), Lang.T("Er war hier schon einmal eingerichtet. Einen Moment, bitte.", "It has been set up here before. One moment, please."), null, delegate { return BringSoloistBack() ? active : pair; });
                            return;
                        }
                        if (File.Exists(SoloistExe)) { askKey(); return; }
                        run(Lang.T("Soloist wird geladen...", "Downloading Soloist..."), Lang.T("Das dauert nur einen Moment.", "This takes only a moment."), null, delegate
                        {
                            DownloadSoloist();
                            PutSoloistInPlace();
                            return File.Exists(SoloistExe) ? askKey : null;
                        });
                    });
                    button(Lang.T("Nutzungsbedingungen", "Terms of use"), Left + (Wide + 8) / 2, (Wide - 8) / 2, false, delegate { OpenPage(SoloistTermsPage); });
                    dlg.SetHeight(y + ThemedDialog.ButtonHeight + ThemedDialog.FooterSpace);
                };

                askKey = delegate
                {
                    clear();
                    text(Lang.T("Schritt 1 von 2: dein Schlüssel", "Step 1 of 2: your key"), true);
                    text(Lang.T("1. Öffne die Seite und melde dich mit deinem Spotify-Konto an.\n\n2. Erstelle dort einen Schlüssel und kopiere ihn.\n\n3. Klicke hier auf \"Kopierten Schlüssel übernehmen\".\n\nEr bleibt nur auf diesem PC. Gib ihn niemandem weiter.", "1. Open the page and sign in with your Spotify account.\n\n2. Create a key there and copy it.\n\n3. Click \"Use the copied key\" here.\n\nIt stays on this PC only. Do not give it to anyone."), false);
                    y += 6;
                    button(Lang.T("Seite öffnen", "Open page"), Left, (Wide - 8) / 2, true, delegate { OpenPage(SoloistKeyPage); });
                    button(Lang.T("Zurück", "Back"), Left + (Wide + 8) / 2, (Wide - 8) / 2, false, start);
                    y += ThemedDialog.ButtonHeight + 8;
                    dlg.SetHeight(y + ThemedDialog.ButtonHeight + ThemedDialog.FooterSpace);
                    button(Lang.T("Kopierten Schlüssel übernehmen", "Use the copied key"), Left, Wide, false, delegate
                    {
                        string typed = "";
                        try { typed = Clipboard.GetText().Trim(); } catch { }
                        if (!Regex.IsMatch(typed, "^[!-~]{16,512}$") || typed.Contains("://"))
                        {
                            ThemedDialog.Ask(dlg, Lang.T("Kein Schlüssel kopiert", "No key copied"), Lang.T("Bitte klicke auf der Seite von Spotify nochmals auf Kopieren.", "Please click copy on the Spotify page once more."), currentAccent, "OK", null);
                            return;
                        }
                        try { Clipboard.Clear(); } catch { }
                        stopEngine();
                        run(Lang.T("Schlüssel wird gespeichert...", "Saving the key..."), "", null, delegate
                        {
                            int code = SaveSoloistKey(typed);
                            if (code != 0) { DebugLog("Soloist key: code " + code); return null; }
                            File.WriteAllText(SoloistMark("key"), "");
                            return pair;
                        });
                    });
                };

                Action<string> retry = delegate(string why)
                {
                    clear();
                    text(Lang.T("Noch nicht gekoppelt", "Not paired yet"), true);
                    text(why, false);
                    footer(Lang.T("Nochmals versuchen", "Try again"), pair, Lang.T("Anderer Schlüssel", "Another key"), askKey);
                };

                pair = delegate
                {
                    stopEngine();
                    cancelled = false;
                    run(Lang.T("Schritt 2 von 2: einmal auswählen", "Step 2 of 2: choose it once"),
                        Lang.T("1. Öffne die normale Spotify-App auf diesem PC. Sie muss mit demselben Konto angemeldet sein.\n\n2. Klicke dort unten rechts auf das Geräte-Symbol und wähle \"", "1. Open the normal Spotify app on this PC. It has to be signed in with the same account.\n\n2. Click the device icon at the bottom right there and choose \"") + SoloistDevice + Lang.T("\".\n\nDanach geht es hier von selbst weiter.", "\".\n\nThis window then continues by itself."),
                        delegate { cancelled = true; }, delegate
                    {
                        int code;
                        using (Process p = StartSoloist(SoloistArgs() + " --pair"))
                        {
                            DateTime end = DateTime.UtcNow.AddMinutes(10);
                            while (!p.WaitForExit(200) && !closed && !cancelled && DateTime.UtcNow < end) { }
                            bool done = p.HasExited;
                            if (!done) { StopSoloist(); p.WaitForExit(2000); }
                            code = done ? p.ExitCode : -1;
                        }
                        if (closed) return null;
                        DebugLog("Soloist pairing: code " + code + (cancelled ? " (cancelled)" : ""));
                        if (code == SoloistExpired)
                        {
                            DownloadSoloist();
                            PutSoloistInPlace();
                            return delegate { retry(Lang.T("Soloist war veraltet und ist jetzt neu geladen. Bitte versuche es nochmals.", "Soloist was outdated and has been downloaded again. Please try again.")); };
                        }
                        if (code == -1) return delegate { retry(Lang.T("Es wurde kein Gerät ausgewählt. Am besten klappt es mit der Spotify-App auf diesem PC. Mit dem Handy geht es nur, wenn Windows Soloist den Zugriff auf das Netzwerk erlaubt.", "No device was chosen. It works best with the Spotify app on this PC. With a phone it only works if Windows allows Soloist to use the network.")); };
                        if (code != 0) return delegate { retry(Lang.T("Spotify hat das Koppeln abgelehnt. Meist stimmt der Schlüssel nicht. Der genaue Grund steht im Fehlerprotokoll.", "Spotify refused the pairing. Usually the key is wrong. The error log names the exact reason.")); };

                        useSoloist = true;
                        pairingCheck = true;
                        engineBusy = false;
                        SafeUi(delegate { if (!closed) EnsureHiddenBackendRunning(); });
                        System.Threading.Thread.Sleep(1500);
                        bool found = FindSoloistDevice(8);
                        pairingCheck = false;
                        if (closed) return null;
                        if (found)
                        {
                            File.WriteAllText(SoloistMark("paired"), "");
                            SafeUi(SaveSettings);
                            stopped = false;
                            return active;
                        }
                        engineBusy = true;
                        StopBackend();
                        useSoloist = false;
                        return delegate { retry(Lang.T("Gekoppelt, aber mit einem anderen Konto. Bitte melde dich in der Spotify-App mit demselben Konto an wie in Spotify Lite.", "Paired, but with another account. Please sign in to the Spotify app with the same account as in Spotify Lite.")); };
                    });
                };

                active = delegate
                {
                    clear();
                    text(Lang.T("Fertig, Soloist ist eingeschaltet", "Done, Soloist is turned on"), true);
                    text(Lang.T("Spotify Lite spielt jetzt über den kleinen Player von Spotify. Du musst nichts weiter tun, auch nicht nach einem Neustart.", "Spotify Lite now plays through the small player by Spotify. There is nothing else to do, not even after a restart."), false);
                    footer(Lang.T("Schliessen", "Close"), delegate { dlg.DialogResult = DialogResult.OK; }, Lang.T("Zurück zum normalen Player", "Back to the normal player"), delegate { dlg.DialogResult = DialogResult.OK; UseSoloist(false); });
                };

                start();
                dlg.ShowDialog();
                closed = true;
            }
            engineBusy = false;
            if (stopped)
            {
                StopSoloist(); // a pairing that still waits
                if (useSoloist && !SoloistReady) useSoloist = false; // closed before the check was done
                SaveSettings();
                RestartHiddenBackend(false);
            }
        }

        private void OpenPage(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { DebugLog("OpenPage: " + ex.Message); }
        }

        private void EnsureHiddenBackendRunning()
        {
            if (engineBusy) return;
            if (IsSpotifyPlayerRunning())
            {
                if (!startedBackendMyself) startedBackendMyself = IsOwnPlayerRunning(); // left over from a run that was ended hard: it has to stop with this one
                return;
            }
            if (!HasCompleteLogin())
            {
                backendOnline = false;
                statusDot.Invalidate();
                lblTrack.Text = "Spotify Lite";
                bool hasWebOnly = HasWebToken();
                if (hasWebOnly && !HasStreamingCredentials())
                {
                    lblArtist.Text = Lang.T("Bitte fertig anmelden (3 Punkte)", "Please finish signing in (3 dots)");
                    lblFooterStatus.Text = Lang.T("Schritt 2 von 2 fehlt noch", "Step 2 of 2 is missing");
                }
                else
                {
                    lblArtist.Text = Lang.T("Bitte anmelden (drei Punkte)", "Please sign in (three dots)");
                    lblFooterStatus.Text = Lang.T("Bitte zuerst bei Spotify anmelden", "Please sign in to Spotify first");
                }
                SetPlayerButton(SignInText);
                return;
            }
            try
            {
                bool soloist = useSoloist;
                if (soloist) PutSoloistInPlace();
                string exe = soloist ? SoloistExe : ResolveSpotifyPlayerExe();
                if (soloist && !File.Exists(exe))
                {
                    DebugLog("Soloist is missing, back to the standard engine.");
                    useSoloist = false;
                    SaveSettings();
                    EnsureHiddenBackendRunning();
                    return;
                }
                if (!File.Exists(exe))
                {
                    DebugLog("EnsureHiddenBackendRunning: spotify_player.exe missing at " + exe);
                    lblFooterStatus.Text = Lang.T("spotify_player.exe fehlt", "spotify_player.exe is missing");
                    return;
                }
                string cliArgs = soloist ? SoloistArgs() : GetBackendCliArgs();
                Process startedProc;
                if (soloist)
                {
                    try { File.Delete(SoloistPortFile); } catch { } // left over when the last run was ended hard
                    if (raiseQuality) AskForLossless();
                    raiseQuality = false;
                    startedProc = StartSoloist(cliArgs);
                }
                else
                {
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = exe;
                    psi.Arguments = cliArgs;
                    psi.WorkingDirectory = Path.GetDirectoryName(exe);
                    psi.WindowStyle = ProcessWindowStyle.Hidden;
                    psi.CreateNoWindow = true;
                    psi.UseShellExecute = true;
                    startedProc = Process.Start(psi);
                }
                int startedPid = startedProc != null ? startedProc.Id : -1;
                DebugLog("EnsureHiddenBackendRunning: launched " + Path.GetFileName(exe) + " (PID=" + startedPid + ") args=" + cliArgs);
                startedBackendMyself = true;
                backendOnline = true;
                lock (deviceLock)
                {
                    cachedSpotifyLiteDeviceId = "";
                    cachedSpotifyLiteActive = false;
                    lastDeviceQueryUtc = DateTime.MinValue;
                }
                if (!loginInProgress) SetPlayerButton("");
                statusDot.Invalidate();
                lblFooterStatus.Text = loginInProgress ? Lang.T("Soloist wird geprüft...", "Checking Soloist...") : ReadyText();

                Task.Run(delegate
                {
                    if (soloist) { WatchSoloistStart(startedProc); return; }
                    System.Threading.Thread.Sleep(1400);
                    try
                    {
                        if (startedProc != null && startedProc.HasExited && !IsSpotifyPlayerRunning()) // not when it was restarted meanwhile
                        {
                            int ec = startedProc.ExitCode;
                            DebugLog("WARNING: spotify_player.exe exited quickly after launch! ExitCode=" + ec);
                            SafeUi(delegate
                            {
                                backendOnline = false;
                                statusDot.Invalidate();
                                lblFooterStatus.Text = accountProduct != "" && !string.Equals(accountProduct, "premium", StringComparison.OrdinalIgnoreCase)
                                    ? Lang.T("Dafür braucht es Spotify Premium", "Spotify Premium is required")
                                    : Lang.T("Player abgestürzt (Code ", "The player crashed (code ") + ec + ")";
                                SetPlayerButton(StartPlayerText);
                            });
                        }
                        else if (IsSpotifyPlayerRunning())
                        {
                            // Ensure Spotify Lite device is discovered & ready
                            EnsureSpotifyLiteDeviceId(false, true);
                        }
                    }
                    catch { }
                    finally
                    {
                        if (startedProc != null) { try { startedProc.Dispose(); } catch { } }
                    }
                });
            }
            catch (Exception ex)
            {
                DebugLog("EnsureHiddenBackendRunning exception: " + ex.Message);
            }
        }

        private void StopBackend()
        {
            RestoreHushedVolume(); // Windows remembers the volume of a program, also a silent one
            Equalizer.Stop(); // the timer starts it again
            StopSoloist();
            try
            {
                Process[] procs = Process.GetProcessesByName("spotify_player");
                for (int i = 0; i < procs.Length; i++)
                {
                    try { procs[i].Kill(); procs[i].WaitForExit(2000); } catch { } // a new one only starts when it is gone
                    finally { procs[i].Dispose(); }
                }
            }
            catch { }
        }

        // "Restart player" in the menus: stops the hidden player, starts it again and goes on with the song that was playing
        private void RestartByUser()
        {
            if (loginInProgress || engineBusy || pairingCheck)
            {
                ShowStatus(Lang.T("Bitte zuerst das Einrichten abschliessen", "Please finish the setup first"));
                return;
            }
            RestartHiddenBackend(true);
        }

        private int restartGeneration = 0;     // UI thread
        private MediaItem restartSong = null; // UI thread; waits for the new player
        private DateTime ownPlayedUtc = DateTime.MinValue; // UI thread; Spotify said last that this player is playing

        private void RestartHiddenBackend(bool goOn)
        {
            DebugLog("RestartHiddenBackend, go on with the song: " + goOn);
            int gen = ++restartGeneration;
            audioErrorDialogShown = false;
            rapidSkipCount = 0;
            lastReportedBackendError = "";
            bool elsewhere = otherDevicePlaying || chosenDeviceId != "";
            // Clicked again while it is still restarting: the song of the first click
            MediaItem song = !goOn || elsewhere ? null : isPlaying ? CurrentSong() : restartSong;
            restartSong = song;
            int playGen = autoplayGeneration, press = pressGen;
            StopBackend();
            if (!engineBusy && IsSpotifyPlayerRunning())
            {
                DebugLog("The old player is still running.");
                ShowStatus(Lang.T("Der Player lässt sich nicht beenden", "The player cannot be stopped"));
                return;
            }
            ShowStatus(Lang.T("Player startet neu...", "Restarting the player..."));
            Task.Run(delegate
            {
                System.Threading.Thread.Sleep(600);
                SafeUi(delegate { if (gen == restartGeneration) EnsureHiddenBackendRunning(); });
                System.Threading.Thread.Sleep(1500);
                bool ready = false;
                for (int i = 0; i < 6 && !ready && gen == restartGeneration; i++) ready = EnsureSpotifyLiteDeviceId(false, true) != "";
                SafeUi(delegate
                {
                    if (gen != restartGeneration) return;
                    restartSong = null;
                    if (loginInProgress || engineBusy || pairingCheck) return;
                    if (!ready) { ShowStatus(Lang.T("Player nicht gefunden, sonst neu anmelden", "Player not found, else sign in again")); return; }
                    ShowStatus(elsewhere ? Lang.T("Player neu gestartet, Musik läuft auf anderem Gerät", "Player restarted, music is on another device")
                        : Lang.T("Player ist neu gestartet", "The player has been restarted"));
                    if (song != null && playGen == autoplayGeneration && press == pressGen) PlayTrackAsync(song);
                });
                if (song == null || !ready) return;
                // Spotify can still have the old player in its list, then the song does not arrive
                DateTime sent = DateTime.UtcNow;
                System.Threading.Thread.Sleep(7000);
                // If it did play in between, somebody has paused it, for example on the phone
                SafeUi(delegate { if (ownPlayedUtc < sent.AddSeconds(1) && gen == restartGeneration && playGen + 1 == autoplayGeneration && press == pressGen && !isPlaying && !otherDevicePlaying) PlayTrackAsync(song); });
            });
        }

        // UI thread. The song on the screen with the place it has reached, or null
        private MediaItem CurrentSong()
        {
            if (string.IsNullOrEmpty(currentTrackUri)) return null;
            MediaItem item = new MediaItem();
            item.Title = lblTrack.Text;
            item.Subtitle = lblArtist.Text == shownStatus ? artistBeforeStatus : lblArtist.Text;
            item.Uri = currentTrackUri;
            item.ContextUri = playingContextUri ?? "";
            string[] order = runningOrder;
            if (order != null && item.ContextUri == runningOrderOf && Array.IndexOf(order, item.Uri) >= 0) item.PlayOrder = order;
            item.IsFromSearchOrLoose = item.ContextUri == "" || (lastStarted != null && lastStarted.Uri == item.Uri && lastStarted.IsFromSearchOrLoose);
            int ms = lastProgressMs + (isPlaying ? (int)(DateTime.UtcNow - lastProgressUtc).TotalMilliseconds : 0);
            item.StartMs = ms > 3000 && ms < currentDurationMs - 3000 ? ms : 0;
            return item;
        }

        // The normal Spotify app on this PC has its own volume in Windows
        private string VolumeProcess { get { return (otherDevicePlaying || chosenDeviceId != "") && IsNameOfThisPc(activeDeviceName) ? "Spotify" : EngineProcess; } }
        private float pendingVolume = -1f;           // UI thread; chosen before the player had made a sound
        private volatile float hushedVolume = -1f;   // the volume to go back to while songs are skipped silently

        // UI thread
        private void ApplyVolume(float v)
        {
            hushedVolume = -1f; // what the user picks counts
            pendingVolume = v; // until the player is found in the mixer: now, or later by SyncBackendVolume
            AudioMixerHelper.SetAppVolumeSoon(VolumeProcess, v, delegate(float set) { SafeUi(delegate { if (pendingVolume == set) pendingVolume = -1f; }); });
        }

        private void RestoreHushedVolume()
        {
            float v = hushedVolume;
            hushedVolume = -1f;
            if (v >= 0f) AudioMixerHelper.SetAppVolume(EngineProcess, v);
        }

        private void SyncBackendVolume()
        {
            if (System.Threading.Interlocked.Exchange(ref volReading, 1) == 1) return;
            string process = VolumeProcess;
            DateTime write = lastVolWrite;
            int version = AudioMixerHelper.VolumeVersion;
            float waiting = pendingVolume;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                float vol = -1f;
                bool there = false;
                if (write == lastVolWrite)
                {
                    there = waiting < 0f || AudioMixerHelper.SetAppVolume(process, waiting, version);
                    if (there) vol = AudioMixerHelper.GetAppVolume(process);
                }
                volReading = 0;
                // Changed by the person meanwhile: the value read is out of date
                SafeUi(delegate
                {
                    if (write != lastVolWrite || version != AudioMixerHelper.VolumeVersion) return;
                    if (there) pendingVolume = -1f;
                    ShowBackendVolume(vol);
                });
            });
        }

        private int volReading = 0;
        private volatile bool hushing = false; // songs are being passed silently: the volume of the player is not the wanted one

        private void ShowBackendVolume(float vol)
        {
            if (vol >= 0f)
            {
                volSlider.SetValue(vol);
                isMuted = (vol <= 0.01f);
                if (!isMuted) lastNonMuteVol = vol;
                string wantGlyph = isMuted ? "🔇" : (vol < 0.45f ? "🔉" : "🔊");
                if (btnMute.Glyph != wantGlyph)
                {
                    btnMute.Glyph = wantGlyph;
                    btnMute.Invalidate();
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (pollTimer != null) { pollTimer.Stop(); pollTimer.Dispose(); pollTimer = null; }
                if (engineLink != null) engineLink.Close();
                if (trayIcon != null) { trayIcon.Visible = false; trayIcon.Dispose(); trayIcon = null; }
                corners.Dispose();
                fadeTimer.Dispose();
            if (miniTimer != null) miniTimer.Dispose();
            if (badgeTimer != null) badgeTimer.Dispose();
            if (leaveTimer != null) leaveTimer.Dispose();
            if (drawerTimer != null) drawerTimer.Dispose();
            if (ghostTimer != null) ghostTimer.Dispose();
            if (searchTimer != null) searchTimer.Dispose();
            if (drawerGhost != null) drawerGhost.Dispose();
            if (headerCover != null) headerCover.Dispose();
                if (mainMenu != null) { mainMenu.Dispose(); mainMenu = null; }
                if (tip != null) { tip.Dispose(); tip = null; }
                if (fontTrack != null) fontTrack.Dispose();
                if (fontArtist != null) fontArtist.Dispose();
            if (fontBadge != null) fontBadge.Dispose();
            if (fontLyric != null) fontLyric.Dispose();
            if (fontLyricSmall != null) fontLyricSmall.Dispose();
            if (lyricsTimer != null) lyricsTimer.Dispose();
            if (lyricsNextTimer != null) lyricsNextTimer.Dispose();
                if (fontTime != null) fontTime.Dispose();
                if (fontSearch != null) fontSearch.Dispose();
                if (fontPlaceholder != null) fontPlaceholder.Dispose();
                if (fontTab != null) fontTab.Dispose();
                if (fontBtnSmall != null) fontBtnSmall.Dispose();
                if (fontBtnBold != null) fontBtnBold.Dispose();
                if (fontDrawerInfo != null) fontDrawerInfo.Dispose();
                if (fontFooter != null) fontFooter.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // --- WebSocket of a Soloist on this PC ---
    // Speaks the documented messages and hands the state on in the shape of the Web API, so the rest of the app does
    // not have to know where an answer comes from. Soloist listens on 127.0.0.1 only, on a port that Windows picks.
    internal sealed class SoloistLink
    {
        private readonly string portFile;
        private readonly Action changed;
        private readonly Action<string> log;
        private readonly object stateLock = new object();
        private readonly object commandLock = new object(); // one command at a time, its answer carries no number
        private readonly System.Threading.AutoResetEvent answered = new System.Threading.AutoResetEvent(false);
        private readonly System.Threading.AutoResetEvent listed = new System.Threading.AutoResetEvent(false);
        private volatile ClientWebSocket socket;
        private volatile bool closed = false;
        private volatile bool active = false;
        private volatile string refusal;
        private Dictionary<string, object> state = new Dictionary<string, object>();
        private Dictionary<string, object> queue;
        private double clockMs = 0; // clock of this PC minus clock of Spotify

        public SoloistLink(string portFile, Action changed, Action<string> log)
        {
            this.portFile = portFile;
            this.changed = changed;
            this.log = log;
            System.Threading.Thread t = new System.Threading.Thread(Run, 256 * 1024);
            t.IsBackground = true;
            t.Start();
        }

        // Music of this player is on, playing or paused, and its song is known
        public bool Active { get { return active; } }
        public bool Playing { get { lock (stateLock) return IsPlaying(); } }
        public string SongUri { get { lock (stateLock) return Text(Part(state, "item"), "uri"); } }
        public int PositionMs { get { lock (stateLock) return Position(); } }

        // low, normal, high, very_high or lossless; empty as long as it is not known
        public string Quality(out int bits)
        {
            lock (stateLock)
            {
                Dictionary<string, object> q = Part(state, "audio_quality");
                bits = q != null && q.ContainsKey("source_bit_depth") && q["source_bit_depth"] is int ? (int)q["source_bit_depth"] : 0;
                return Text(q, "tier") ?? "";
            }
        }

        public void Close()
        {
            closed = true;
            active = false;
            ClientWebSocket s = socket;
            if (s != null) { try { s.Abort(); } catch { } }
        }

        private void Run()
        {
            int idle = 0;
            while (!closed)
            {
                int port;
                try
                {
                    if (File.Exists(portFile) && int.TryParse(File.ReadAllText(portFile).Trim(), out port))
                    {
                        idle = 0;
                        Listen(port);
                    }
                }
                catch (Exception ex) { if (socket != null && !closed) log("Direct line to Soloist: " + ex.GetBaseException().Message); }
                bool was = active;
                active = false;
                ClientWebSocket s = socket;
                socket = null;
                if (s != null) s.Dispose();
                lock (stateLock) { state = new Dictionary<string, object>(); queue = null; }
                if (was && !closed) changed();
                if (!closed) System.Threading.Thread.Sleep(idle++ < 30 ? 300 : 2000);
            }
        }

        private void Listen(int port)
        {
            ClientWebSocket s = new ClientWebSocket();
            s.Options.Proxy = null;
            if (!s.ConnectAsync(new Uri("ws://127.0.0.1:" + port), System.Threading.CancellationToken.None).Wait(4000)) { s.Abort(); throw new TimeoutException(); }
            socket = s;
            log("Direct line to Soloist is open.");
            byte[] buffer = new byte[8192];
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = 8 * 1024 * 1024;
            while (!closed)
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    WebSocketReceiveResult r;
                    do
                    {
                        r = s.ReceiveAsync(new ArraySegment<byte>(buffer), System.Threading.CancellationToken.None).Result;
                        if (r.MessageType == WebSocketMessageType.Close) return;
                        ms.Write(buffer, 0, r.Count);
                    }
                    while (!r.EndOfMessage);
                    Dictionary<string, object> m = null;
                    try { m = ser.DeserializeObject(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length)) as Dictionary<string, object>; }
                    catch (ArgumentException) { }
                    if (m != null) Take(m);
                }
            }
        }

        private void Take(Dictionary<string, object> m)
        {
            string type = Text(m, "type");
            if (type == "command_result") { refusal = null; answered.Set(); return; }
            if (type == "error") { refusal = Text(m, "message"); answered.Set(); return; }
            if (type == "queue_changed")
            {
                lock (stateLock) queue = m;
                listed.Set();
                return;
            }
            lock (stateLock)
            {
                switch (type)
                {
                    case "playback_state": state = m; LearnClock(false); break;
                    case "auth_state":
                        if (!Flag(m, "logged_in")) state = new Dictionary<string, object>();
                        else state["is_active"] = Flag(m, "is_active");
                        break;
                    case "device_changed": state["is_active"] = Flag(m, "is_active"); break;
                    case "track_changed": state["item"] = Part(m, "item"); break;
                    case "context_changed": state["context"] = Part(m, "context"); break;
                    case "options_changed": state["options"] = Part(m, "options"); break;
                    case "volume_changed": if (m.ContainsKey("volume")) state["volume"] = m["volume"]; break;
                    case "position_sync": state["position"] = Part(m, "position"); LearnClock(true); break;
                    case "playback_changed":
                        // Stands still or runs on from here, until the exact position arrives
                        int at = Position();
                        state["status"] = Text(m, "status");
                        Dictionary<string, object> here = new Dictionary<string, object>();
                        here["position_ms"] = at;
                        here["timestamp_ms"] = NowMs() - clockMs;
                        here["speed"] = IsPlaying() ? 1.0 : 0.0;
                        state["position"] = here;
                        break;
                    default: return;
                }
                string status = Text(state, "status");
                active = Flag(state, "is_active") && (status == "playing" || status == "paused" || status == "buffering")
                    && Name(Part(state, "item")) != "" && Text(Part(state, "item"), "uri") != "";
            }
            changed();
        }

        // true: done. false: Soloist refused or is not there, then the Web API has to try.
        public bool Command(string command, string field, object value)
        {
            lock (commandLock)
            {
                if (!active) return false;
                answered.Reset();
                if (!Send(command, field, value)) return false;
                if (!answered.WaitOne(1500)) return true; // taken over; sending it again could skip two songs
                if (refusal == null) return true;
                log("Soloist refused " + command + ": " + refusal);
                return false;
            }
        }

        private bool Send(string command, string field, object value)
        {
            try
            {
                Dictionary<string, object> m = new Dictionary<string, object>();
                m["type"] = "command";
                m["command"] = command;
                if (field != null) m[field] = value;
                byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(m));
                return socket.SendAsync(new ArraySegment<byte>(data), WebSocketMessageType.Text, true, System.Threading.CancellationToken.None).Wait(1500);
            }
            catch (Exception ex)
            {
                log("Soloist, " + command + ": " + ex.GetBaseException().Message);
                return false;
            }
        }

        private IList Upcoming()
        {
            lock (commandLock)
            {
                if (!active) return null;
                listed.Reset();
                if (!Send("get_queue", "limit", 20) || !listed.WaitOne(1500)) return null;
                lock (stateLock) return queue != null && queue.ContainsKey("upcoming") ? queue["upcoming"] as IList : null;
            }
        }

        public List<string> QueueUris(out string running)
        {
            running = SongUri;
            IList list = Upcoming();
            if (list == null) return null;
            List<string> uris = new List<string>();
            foreach (object entry in list) uris.Add(Text(Part(entry as Dictionary<string, object>, "item"), "uri"));
            return uris;
        }

        // Like GET /me/player/queue; null when Soloist does not know all the names
        public string QueueJson()
        {
            IList list = Upcoming();
            if (list == null) return null;
            List<object> tracks = new List<object>();
            foreach (object entry in list)
            {
                Dictionary<string, object> item = Part(entry as Dictionary<string, object>, "item");
                if (Name(item) == "") return null;
                tracks.Add(Track(item));
            }
            Dictionary<string, object> root = new Dictionary<string, object>();
            lock (stateLock) root["currently_playing"] = Track(Part(state, "item"));
            root["queue"] = tracks;
            return new JavaScriptSerializer().Serialize(root);
        }

        // Like GET /me/player
        public string PlayerJson(string deviceName, string deviceId)
        {
            Dictionary<string, object> root = new Dictionary<string, object>();
            lock (stateLock)
            {
                if (!active) return null;
                Dictionary<string, object> options = Part(state, "options");
                Dictionary<string, object> context = Part(state, "context");
                Dictionary<string, object> can = Part(state, "available_actions");
                Dictionary<string, object> device = new Dictionary<string, object>();
                device["name"] = deviceName;
                device["id"] = deviceId;
                if (state.ContainsKey("volume")) device["volume_percent"] = state["volume"];
                root["device"] = device;
                root["is_playing"] = IsPlaying();
                root["shuffle_state"] = Flag(options, "shuffle");
                root["repeat_state"] = Text(options, "repeat");
                root["progress_ms"] = Position();
                if (Text(context, "uri") != "")
                {
                    Dictionary<string, object> c = new Dictionary<string, object>();
                    c["uri"] = Text(context, "uri");
                    c["type"] = Text(context, "entity_type");
                    root["context"] = c;
                }
                if (can != null && can.Count > 0)
                {
                    Dictionary<string, object> not = new Dictionary<string, object>();
                    if (!can.ContainsKey("shuffle")) not["toggling_shuffle"] = true;
                    if (!can.ContainsKey("set_repeat")) not["toggling_repeat_context"] = not["toggling_repeat_track"] = true;
                    Dictionary<string, object> actions = new Dictionary<string, object>();
                    actions["disallows"] = not;
                    root["actions"] = actions;
                }
                root["item"] = Track(Part(state, "item"));
            }
            return new JavaScriptSerializer().Serialize(root);
        }

        private static readonly string[] CoverSizes = new string[] { "xlarge", "large", "default", "small" }; // as in the Web API

        private static Dictionary<string, object> Track(Dictionary<string, object> entity)
        {
            Dictionary<string, object> about = Part(entity, "decorations");
            Dictionary<string, object> track = new Dictionary<string, object>();
            track["uri"] = Text(entity, "uri");
            track["name"] = Name(entity);
            Dictionary<string, object> playback = Part(about, "playback");
            if (playback != null && playback.ContainsKey("duration_ms")) track["duration_ms"] = (int)Number(playback, "duration_ms");
            List<object> artists = new List<object>();
            IList creators = about != null && about.ContainsKey("creators") ? about["creators"] as IList : null;
            for (int i = 0; creators != null && i < creators.Count; i++)
            {
                Dictionary<string, object> who = Part(creators[i] as Dictionary<string, object>, "entity");
                if (Name(who) == "") continue;
                Dictionary<string, object> artist = new Dictionary<string, object>();
                artist["name"] = Name(who);
                artist["uri"] = Text(who, "uri");
                artists.Add(artist);
            }
            track["artists"] = artists;
            Dictionary<string, object> parent = Part(Part(about, "parent"), "entity");
            Dictionary<string, object> album = new Dictionary<string, object>();
            album["uri"] = Text(parent, "uri");
            album["name"] = Name(parent);
            List<object> images = new List<object>();
            Dictionary<string, object> look = Part(about, "visual_identity");
            IList covers = look != null && look.ContainsKey("cover") ? look["cover"] as IList : null;
            foreach (string size in CoverSizes)
            {
                for (int i = 0; covers != null && i < covers.Count; i++)
                {
                    Dictionary<string, object> cover = covers[i] as Dictionary<string, object>;
                    if (Text(cover, "size") != size) continue;
                    Dictionary<string, object> image = new Dictionary<string, object>();
                    image["url"] = Text(cover, "url").Replace("spotify:image:", "https://i.scdn.co/image/");
                    images.Add(image);
                }
            }
            album["images"] = images;
            track["album"] = album;
            return track;
        }

        // --- State, everything below is called with stateLock held or on messages of its own ---
        private bool IsPlaying()
        {
            string status = Text(state, "status");
            return status == "playing" || status == "buffering";
        }

        private int Position()
        {
            Dictionary<string, object> p = Part(state, "position");
            double at = Number(p, "position_ms");
            if (Number(p, "timestamp_ms") > 0) at += Math.Max(0, NowMs() - clockMs - Number(p, "timestamp_ms")) * Number(p, "speed");
            double length = Number(Part(Part(Part(state, "item"), "decorations"), "playback"), "duration_ms");
            return (int)Math.Max(0, length > 0 ? Math.Min(length, at) : Math.Min(at, int.MaxValue));
        }

        // live: the message was sent at the very moment it describes, so it shows how far the clock of this PC is off
        private void LearnClock(bool live)
        {
            double stamp = Number(Part(state, "position"), "timestamp_ms");
            if (stamp <= 0) return;
            double off = NowMs() - stamp;
            if (live ? Math.Abs(off - clockMs) < 600000 : off < clockMs) clockMs = off;
        }

        private static double NowMs() { return (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds; }
        private static string Name(Dictionary<string, object> entity) { return Text(Part(Part(entity, "decorations"), "identity"), "name"); }

        private static Dictionary<string, object> Part(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }

        private static string Text(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        private static bool Flag(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v is bool && (bool)v;
        }

        private static double Number(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null && !(v is string) ? Convert.ToDouble(v) : 0;
        }
    }

    // --- Equalizer ---
    // The music is played by another program. Windows can hand its sound over (process loopback, since Windows 10 2004), so
    // neither a driver nor administrator rights are needed: the player itself is turned down to a thousandth (inaudible, but
    // still exact, because Windows calculates with floating point numbers), its sound is taken, filtered and played from here.
    internal sealed class EqProfile
    {
        public const int Bands = 10;
        public const float MaxGain = 12f;
        public const int MaxName = 40;
        private const string Mark = "SLEQ1";
        public static readonly float[] Frequencies = new float[] { 31.25f, 62.5f, 125f, 250f, 500f, 1000f, 2000f, 4000f, 8000f, 16000f };

        public string Name = "";
        public float[] Gains = new float[Bands];
        public float Preamp = 0f;
        public bool AutoPreamp = true; // as low as needed, so that nothing gets distorted

        public EqProfile() { }
        public EqProfile(string name, params float[] gains) { Name = name; Gains = gains; }

        public EqProfile Copy()
        {
            EqProfile p = new EqProfile(Name, (float[])Gains.Clone());
            p.Preamp = Preamp;
            p.AutoPreamp = AutoPreamp;
            return p;
        }

        public bool SameSound(EqProfile other)
        {
            for (int i = 0; i < Bands; i++) if (Math.Abs(Gains[i] - other.Gains[i]) > 0.05f) return false;
            return AutoPreamp == other.AutoPreamp && (AutoPreamp || Math.Abs(Preamp - other.Preamp) < 0.05f);
        }

        // One line of text: for the file with the profiles and for sharing. SLEQ1;name;preamp or auto;ten values in dB
        public string ToCode()
        {
            return Mark + ";" + Uri.EscapeDataString(Name) + ";" + (AutoPreamp ? "auto" : Number(Preamp)) + ";" + string.Join(",", Array.ConvertAll<float, string>(Gains, Number));
        }

        private static string Number(float v) { return v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture); }

        // Codes come from other people: only exactly this form counts, everything else is refused (null).
        public static EqProfile Parse(string code) { return Parse(code, false); }

        public static EqProfile Parse(string code, bool nameless)
        {
            if (code == null || code.Length > 600) return null;
            string[] parts = code.Trim().Split(';');
            if (parts.Length != 4 || parts[0] != Mark) return null;
            EqProfile p = new EqProfile();
            try { p.Name = CleanName(Uri.UnescapeDataString(parts[1])); }
            catch { return null; }
            if (p.Name == "" && !nameless) return null;
            p.AutoPreamp = parts[2] == "auto";
            if (!p.AutoPreamp && !ReadNumber(parts[2], out p.Preamp)) return null;
            string[] values = parts[3].Split(',');
            if (values.Length != Bands) return null;
            for (int i = 0; i < Bands; i++) if (!ReadNumber(values[i], out p.Gains[i])) return null;
            return p;
        }

        private static bool ReadNumber(string text, out float value)
        {
            value = 0f;
            if (text.Length == 0 || text.Length > 6) return false;
            if (!float.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out value)) return false;
            return value >= -MaxGain && value <= MaxGain; // false for NaN too
        }

        // No control or direction characters, no line breaks, not too long
        public static string CleanName(string name)
        {
            StringBuilder b = new StringBuilder();
            name = name ?? "";
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (i + 1 < name.Length && char.IsSurrogatePair(c, name[i + 1])) { b.Append(c).Append(name[++i]); continue; }
                if (char.IsSurrogate(c)) continue; // half an emoji: could not be written as a code
                System.Globalization.UnicodeCategory kind = char.GetUnicodeCategory(c);
                if (kind == System.Globalization.UnicodeCategory.Control || kind == System.Globalization.UnicodeCategory.Format || kind == System.Globalization.UnicodeCategory.LineSeparator || kind == System.Globalization.UnicodeCategory.ParagraphSeparator) continue;
                b.Append(c);
            }
            string clean = b.ToString().Trim();
            if (clean.Length > MaxName) clean = clean.Substring(0, char.IsHighSurrogate(clean[MaxName - 1]) ? MaxName - 1 : MaxName).Trim();
            return clean;
        }

        public static EqProfile[] Presets()
        {
            return new EqProfile[] {
                new EqProfile(Lang.T("Neutral", "Flat"), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
                new EqProfile(Lang.T("Mehr Bass", "Bass boost"), 6, 5.5f, 4.5f, 2.5f, 0.5f, 0, 0, 0, 0, 0),
                new EqProfile(Lang.T("Weniger Bass", "Less bass"), -7, -6, -4.5f, -2.5f, -0.5f, 0, 0, 0, 0, 0),
                new EqProfile(Lang.T("Mehr Höhen", "Treble boost"), 0, 0, 0, 0, 0, 0.5f, 2, 3.5f, 5, 5.5f),
                new EqProfile(Lang.T("Badewanne", "Loudness"), 5.5f, 4.5f, 2.5f, 0, -1.5f, -1.5f, 0, 2.5f, 4.5f, 5),
                new EqProfile("Pop", -1, 0.5f, 2, 3, 2.5f, 1, 0, 0.5f, 1.5f, 2),
                new EqProfile("Rock", 4.5f, 3.5f, 2, 0.5f, -1, -0.5f, 1, 2.5f, 3.5f, 4),
                new EqProfile("Hip-Hop", 5.5f, 5, 3, 1.5f, -0.5f, -0.5f, 1, 1.5f, 2, 2.5f),
                new EqProfile(Lang.T("Elektronisch", "Electronic"), 5, 4.5f, 2, 0, -2, 0.5f, 1, 2, 4, 4.5f),
                new EqProfile("Jazz", 3, 2, 1, 1.5f, -1, -1, 0, 1, 2.5f, 3),
                new EqProfile(Lang.T("Klassik", "Classical"), 3, 2.5f, 1.5f, 0.5f, -0.5f, -0.5f, 0, 1.5f, 2.5f, 3),
                new EqProfile(Lang.T("Akustisch", "Acoustic"), 3, 3, 2, 0.5f, 1, 1, 2, 2.5f, 2, 1.5f),
                new EqProfile(Lang.T("Stimme", "Voice"), -5, -4, -2, 0.5f, 2.5f, 4, 4, 3, 1, -1),
                new EqProfile(Lang.T("Kleine Lautsprecher", "Small speakers"), -6, -2, 3.5f, 4, 2, 0, 1, 2, 3, 2.5f),
                new EqProfile(Lang.T("Leise am Abend", "Late night"), -4, -3, -1, 1, 2, 2, 1.5f, 1, 0, -1)
            };
        }

        // --- Filters: one bell curve for each band (RBJ cookbook) ---
        public static void Bell(double frequency, double rate, double gain, double[] c)
        {
            double a = Math.Pow(10, gain / 40), w = 2 * Math.PI * Math.Min(frequency, rate * 0.45) / rate, alpha = Math.Sin(w) / (2 * 1.2), n = 1 + alpha / a;
            c[0] = (1 + alpha * a) / n;
            c[1] = -2 * Math.Cos(w) / n;
            c[2] = (1 - alpha * a) / n;
            c[3] = c[1];
            c[4] = (1 - alpha / a) / n;
        }

        // Loudness change in dB at a frequency, all bands together, without the preamp
        public static double Response(float[] gains, double frequency)
        {
            const double rate = 48000;
            double w = 2 * Math.PI * frequency / rate, cos = Math.Cos(w), cos2 = Math.Cos(2 * w), sum = 0;
            double[] c = new double[5];
            for (int i = 0; i < Bands; i++)
            {
                if (gains[i] == 0f) continue;
                Bell(Frequencies[i], rate, gains[i], c);
                double top = c[0] * c[0] + c[1] * c[1] + c[2] * c[2] + 2 * (c[0] * c[1] + c[1] * c[2]) * cos + 2 * c[0] * c[2] * cos2;
                double bottom = 1 + c[3] * c[3] + c[4] * c[4] + 2 * (c[3] + c[3] * c[4]) * cos + 2 * c[4] * cos2;
                sum += 10 * Math.Log10(top / bottom);
            }
            return sum;
        }

        public float EffectivePreamp()
        {
            if (!AutoPreamp) return Preamp;
            double most = 0;
            for (double f = 20; f < 20000; f *= 1.06) most = Math.Max(most, Response(Gains, f));
            return (float)-most;
        }
    }

    internal static class Equalizer
    {
        public enum Status { Off, Waiting, Working, Failed }

        private static readonly object gate = new object();
        private static readonly System.Threading.AutoResetEvent wake = new System.Threading.AutoResetEvent(false);
        private static System.Threading.Thread worker = null;
        private static volatile string process = null; // null: off
        private static volatile float[] target = new float[EqProfile.Bands + 1]; // gains and preamp; replaced as a whole
        private static volatile Status status = Status.Off;
        private static volatile string problem = "";
        private static volatile int gaps = 0;
        private static int workingSince = 0, failures = 0; // thread of the sound only
        public static volatile Action<string> Told = null; // for the error log
        private static string lastTold = "";
        private static int lastToldAt = 0;

        // The same thing at most once a minute
        private static void Tell(string text)
        {
            Action<string> told = Told;
            if (told == null || (text == lastTold && Environment.TickCount - lastToldAt < 60000)) return;
            lastTold = text;
            lastToldAt = Environment.TickCount;
            told(text);
        }

        public static Status State { get { return status; } }
        public static string Problem { get { return problem; } }
        public static int Gaps { get { return gaps; } }

        public static void SetSound(EqProfile p)
        {
            float[] t = new float[EqProfile.Bands + 1];
            Array.Copy(p.Gains, t, EqProfile.Bands);
            t[EqProfile.Bands] = p.EffectivePreamp();
            target = t;
        }

        // null: off. The thread exists only while the equalizer is on.
        public static void Run(string processName)
        {
            lock (gate)
            {
                if (process == processName) return;
                process = processName;
                if (processName != null && worker == null)
                {
                    status = Status.Waiting;
                    worker = new System.Threading.Thread(Work, 256 * 1024);
                    worker.IsBackground = true;
                    worker.SetApartmentState(System.Threading.ApartmentState.MTA);
                    worker.Priority = System.Threading.ThreadPriority.Highest;
                    worker.Start();
                }
            }
            wake.Set();
        }

        // Before the player or this program ends: the player gets its volume back
        public static void Stop()
        {
            System.Threading.Thread w;
            lock (gate) { w = worker; }
            Run(null);
            if (w != null) w.Join(2000);
        }

        // The music goes on after a pause
        public static void Wake() { if (process != null) { wokenAt = Environment.TickCount; wake.Set(); } }
        private static volatile int wokenAt = 0;
        private static int UntilNext { get { return Environment.TickCount - wokenAt < 4000 ? 60 : 500; } } // right after "play" more often

        private static void Work()
        {
            while (true)
            {
                string name;
                lock (gate)
                {
                    name = process;
                    if (name == null) // ends only here, so that switching off and on quickly needs no waiting
                    {
                        status = Status.Off;
                        worker = null;
                        return;
                    }
                }
                int pause;
                try { pause = Play(name); }
                catch (Exception ex)
                {
                    problem = ex.Message;
                    bool worked = status == Status.Working && Environment.TickCount - workingSince > 3000; // Windows took something away for a moment: again at once
                    failures = worked ? 1 : failures + 1;
                    status = failures < 3 ? Status.Waiting : Status.Failed; // a headset that is just being connected needs a moment
                    pause = failures == 1 ? 200 : failures == 2 ? 800 : 3000;
                    Tell(ex.Message);
                }
                finally { AudioMixerHelper.SetDuck(null); }
                if (pause > 0) wake.WaitOne(pause);
            }
        }

        // Runs until the player, the output device or the setting changes. Returns the pause in ms until the next try.
        private static int Play(string name)
        {
            const int IdleAfter = 3, SleepAfter = 30; // seconds of silence until the output stops and until everything stops
            int pid;
            string device, id;
            ISimpleAudioVolume session = AudioMixerHelper.FindSession(name, out pid, out device, out id);
            if (session == null) { status = Status.Waiting; return UntilNext; }

            IClient input = null, output = null;
            bool ducked = false;
            IntPtr task = IntPtr.Zero;
            using (System.Threading.AutoResetEvent ready = new System.Threading.AutoResetEvent(false))
            {
                try
                {
                    // Nothing is playing: do not even start
                    IMeter meter = (IMeter)session;
                    float peak;
                    if (meter.GetPeakValue(out peak) < 0) return 500;
                    if (peak < 1e-6f) { if (status != Status.Failed) status = Status.Waiting; return UntilNext; }

                    int rate, channels;
                    output = OpenOutput(device, out rate, out channels); // where the player plays, which need not be the standard device
                    float[] through = Measure(device, rate, channels);

                    Check(output.Initialize(0, AutoConvert, 3000000, 0, Format(rate), IntPtr.Zero));
                    IRender render = (IRender)Service(output, typeof(IRender));
                    uint room;
                    Check(output.GetBufferSize(out room));

                    input = OpenLoopback(pid);
                    Check(input.Initialize(0, Loopback | ByEvent | AutoConvert, 5000000, 0, Format(rate), IntPtr.Zero));
                    Check(input.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
                    ICapture capture = (ICapture)Service(input, typeof(ICapture));
                    uint index = 0;
                    task = AvSetMmThreadCharacteristics("Pro Audio", ref index);

                    int cushion = rate * 6 / 100; // 60 ms of music are always in stock; with 40 ms there were short breaks while the computer was busy
                    float[] sound = new float[rate]; // half a second
                    Filter filter = new Filter(rate);
                    WriteSilence(render, cushion);
                    Check(input.Start());
                    Check(output.Start());
                    AudioMixerHelper.SetDuck(name);
                    ducked = true;
                    workingSince = Environment.TickCount;
                    status = Status.Working;
                    problem = "";
                    failures = 0;

                    int discard = rate / 12; // the sound before the player was turned down
                    float fade = 0f;
                    int quiet = 0;
                    bool idle = false;
                    int lastCheck = Environment.TickCount;
                    while (true)
                    {
                        bool leaving = process != name;
                        ready.WaitOne(200); // every 10 ms; Windows keeps no more than 30 ms

                        float level;
                        if (session.GetMasterVolume(out level) < 0) return 0;
                        bool loud = level > AudioMixerHelper.Duck * 1.01f; // someone else has set the volume of the player
                        if (loud) { AudioMixerHelper.SetDuck(name); discard = rate / 12; fade = 0f; }

                        while (true)
                        {
                            IntPtr data;
                            uint frames, flags;
                            long place, time;
                            int hr = capture.GetBuffer(out data, out frames, out flags, out place, out time);
                            if (hr < 0) return 0;
                            if (hr != 0 || frames == 0) break;
                            int n = (int)Math.Min(frames, (uint)(sound.Length / 2));
                            bool silent = (flags & 2) != 0;
                            if (silent) Array.Clear(sound, 0, 2 * n); else Marshal.Copy(data, sound, 0, 2 * n);
                            Check(capture.ReleaseBuffer(frames));

                            float most = 0f;
                            for (int i = 0; i < 2 * n; i++) { float v = Math.Abs(sound[i]); if (v > most) most = v; }
                            // Louder than the player turned down can be: it is still audible itself, so nothing may come from here
                            if (most > AudioMixerHelper.Duck * 2.5f * Math.Max(through[0], through[1])) { discard = Math.Max(discard, n); fade = 0f; }
                            if (discard > 0) { discard -= n; Array.Clear(sound, 0, 2 * n); most = 0f; }

                            if (most < AudioMixerHelper.Duck * 1e-5f) most = 0f; // below -100 dB
                            quiet = most > 0f ? 0 : quiet + n;
                            if (idle)
                            {
                                if (most == 0f) continue;
                                idle = false;
                                WriteSilence(render, cushion);
                                Check(output.Start());
                            }
                            uint stock;
                            Check(output.GetCurrentPadding(out stock));
                            if (quiet > IdleAfter * rate && discard <= 0)
                            {
                                if (stock > 0) continue;
                                idle = true;
                                Check(output.Stop());
                                Check(output.Reset());
                                filter.Clear();
                                continue;
                            }
                            if (stock == 0) { WriteSilence(render, cushion); stock = (uint)cushion; if (most > 0f) gaps++; }
                            if (most == 0f && stock > 2 * cushion) continue; // catches up during a silence
                            if (stock + n > room) { gaps++; continue; }

                            filter.Set(target);
                            fade = filter.Apply(sound, n, 1f / (AudioMixerHelper.Duck * through[0]), 1f / (AudioMixerHelper.Duck * through[1]), fade);
                            if (leaving) for (int i = 0; i < 2 * n; i++) sound[i] *= 1f - (i / 2 + 1f) / n; // fades out instead of breaking off
                            if (Listening) Remember(sound, n, rate);
                            IntPtr to;
                            Check(render.GetBuffer((uint)n, out to));
                            Marshal.Copy(sound, 0, to, 2 * n);
                            Check(render.ReleaseBuffer((uint)n, 0));
                            if (leaving)
                            {
                                // Until it is played: Windows takes it in parts of 10 ms
                                for (int i = 0; i < 25 && output.GetCurrentPadding(out stock) >= 0 && stock > 0; i++) System.Threading.Thread.Sleep(5);
                                System.Threading.Thread.Sleep(15);
                                break;
                            }
                        }
                        if (leaving) return 0;

                        if (idle && quiet > SleepAfter * (long)rate) { status = Status.Waiting; return UntilNext; }
                        int now = Environment.TickCount;
                        if (now - lastCheck > 1000)
                        {
                            lastCheck = now;
                            int state;
                            if (((ISessionState)session).GetState(out state) < 0 || state == 2) return 0;
                            if (state == 1) continue;
                            // Silent here: after a restart or on another device the player has a new session
                            int newPid;
                            string newDevice, newId;
                            ISimpleAudioVolume current = AudioMixerHelper.FindSession(name, out newPid, out newDevice, out newId);
                            if (current == null) continue;
                            bool moved = newId != id && ((ISessionState)current).GetState(out state) >= 0 && state == 1;
                            Marshal.ReleaseComObject(current);
                            if (moved) { Tell(newDevice != device ? "the player plays on another device" : "the player has a new output"); return 0; }
                        }
                    }
                }
                finally
                {
                    if (output != null) { output.Stop(); Marshal.ReleaseComObject(output); }
                    if (input != null) { input.Stop(); Marshal.ReleaseComObject(input); }
                    if (task != IntPtr.Zero) AvRevertMmThreadCharacteristics(task);
                    if (ducked) AudioMixerHelper.Restore(session); // this one, also when the player plays elsewhere by now
                    Marshal.ReleaseComObject(session);
                }
            }
        }

        // The last moments of the finished sound for the bars in the window, only while that is open
        public static volatile bool Listening = false;
        public static volatile Action SoundCame = null; // called by the thread of the sound when music comes after a silence
        private const int HeardLength = 2048, HeardBits = 11;
        private static readonly float[] heard = new float[HeardLength];
        private static volatile int heardAt = 0, heardRate = 48000, heardParts = 0, heardTime = 0;
        private static int seenParts = 0;
        private static readonly float[] seenLevels = new float[EqProfile.Bands];

        private static void Remember(float[] s, int frames, int rate)
        {
            int at = heardAt, part = Math.Max(1, rate / 44100); // devices with 96 kHz and more: as fine in the bass as the others
            float most = 0f;
            for (int i = 0; i + part <= frames; i += part)
            {
                float sum = 0f;
                for (int k = 2 * i; k < 2 * (i + part); k++) sum += s[k];
                heard[at] = sum / (2 * part);
                most = Math.Max(most, Math.Abs(heard[at]));
                at = (at + 1) % HeardLength;
            }
            heardAt = at;
            heardRate = rate / part;
            if (most < 1e-5f) return; // silence
            int now = Environment.TickCount;
            bool again = heardParts == 0 || now - heardTime > HeardFor;
            heardTime = now;
            heardParts++;
            Action tell = SoundCame;
            if (again && tell != null) tell();
        }

        private const int HeardFor = 120; // ms; the music comes in parts, that long the last one counts

        // Loudness of the ten bands, 0..1 (-60 to -6 dB). Called by the window only. false: nothing is playing
        public static bool Levels(float[] levels)
        {
            int parts = heardParts;
            bool music = parts != 0 && Environment.TickCount - heardTime <= HeardFor;
            if (music && parts != seenParts) { seenParts = parts; Analyse(); }
            if (music) Array.Copy(seenLevels, levels, levels.Length);
            else Array.Clear(levels, 0, levels.Length);
            return music;
        }

        // Fourier transform; its tables are made once
        private static double[] re = null, im, cosines, sines, window;
        private static int[] places;

        private static void Analyse()
        {
            if (re == null)
            {
                im = new double[HeardLength];
                cosines = new double[HeardLength / 2];
                sines = new double[HeardLength / 2];
                window = new double[HeardLength];
                places = new int[HeardLength];
                for (int i = 0; i < HeardLength; i++)
                {
                    for (int k = 0; k < HeardBits; k++) if ((i & (1 << k)) != 0) places[i] |= 1 << (HeardBits - 1 - k);
                    window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / HeardLength);
                    if (i >= HeardLength / 2) continue;
                    cosines[i] = Math.Cos(2 * Math.PI * i / HeardLength);
                    sines[i] = -Math.Sin(2 * Math.PI * i / HeardLength);
                }
                re = new double[HeardLength];
            }
            int at = heardAt;
            for (int i = 0; i < HeardLength; i++) re[places[i]] = heard[(at + i) % HeardLength] * window[i];
            Array.Clear(im, 0, HeardLength);
            for (int size = 2; size <= HeardLength; size *= 2)
            {
                int half = size / 2, step = HeardLength / size;
                for (int k = 0; k < half; k++)
                {
                    double c = cosines[k * step], s = sines[k * step];
                    for (int a = k; a < HeardLength; a += size)
                    {
                        int b = a + half;
                        double x = re[b] * c - im[b] * s, y = re[b] * s + im[b] * c;
                        re[b] = re[a] - x; im[b] = im[a] - y;
                        re[a] += x; im[a] += y;
                    }
                }
            }
            double width = heardRate / (double)HeardLength;
            for (int band = 0; band < EqProfile.Bands; band++)
            {
                double power = 0, f = EqProfile.Frequencies[band];
                int from = Math.Max(1, (int)Math.Round(f / 1.4142 / width)), to = Math.Min(HeardLength / 2, Math.Max(from + 1, (int)Math.Round(f * 1.4142 / width)));
                for (int i = from; i < to; i++) power += re[i] * re[i] + im[i] * im[i];
                double db = 10 * Math.Log10(power / (HeardLength / 4.0) / (HeardLength / 4.0) / 1.5 + 1e-12);
                seenLevels[band] = (float)Math.Max(0, Math.Min(1, (db + 60) / 54));
            }
        }
        internal sealed class Filter
        {
            private readonly int rate;
            private readonly float[] now = new float[EqProfile.Bands + 1];
            private readonly double[][] c = new double[EqProfile.Bands][];
            private readonly double[] memory = new double[EqProfile.Bands * 4];
            private double gain = 1.0, nextGain = 1.0;
            private float envelope = 0f;
            private float[] goal = null;
            private bool gliding = false;

            public Filter(int rate)
            {
                this.rate = rate;
                for (int i = 0; i < c.Length; i++) c[i] = new double[5];
            }

            public void Clear() { Array.Clear(memory, 0, memory.Length); envelope = 0f; }

            public void Set(float[] want)
            {
                if (want == goal) return;
                bool first = goal == null;
                goal = want;
                gliding = true;
                if (!first) return;
                Glide(0);
                gain = nextGain;
            }

            // To the new values in tiny steps, so that moving a control makes no noise. 0 frames: at once
            private void Glide(int frames)
            {
                float step = frames == 0 ? 1f : 1f - (float)Math.Exp(-frames / (rate * 0.03));
                gliding = false;
                for (int i = 0; i <= EqProfile.Bands; i++)
                {
                    if (now[i] == goal[i]) continue;
                    now[i] = Math.Abs(goal[i] - now[i]) < 0.02f ? goal[i] : now[i] + (goal[i] - now[i]) * step;
                    if (now[i] != goal[i]) gliding = true;
                    if (i < EqProfile.Bands) EqProfile.Bell(EqProfile.Frequencies[i], rate, now[i], c[i]);
                }
                nextGain = Math.Pow(10, now[EqProfile.Bands] / 20);
            }

            public float Apply(float[] s, int frames, float left, float right, float fade)
            {
                for (int from = 0; from < frames; )
                {
                    int to = gliding ? Math.Min(frames, from + 32) : frames;
                    if (gliding) Glide(to - from);
                    fade = Apply(s, from, to, left, right, fade);
                    from = to;
                }
                return fade;
            }

            private float Apply(float[] s, int from, int to, float left, float right, float fade)
            {
                for (int b = 0; b < EqProfile.Bands; b++)
                {
                    if (now[b] == 0f) { Array.Clear(memory, b * 4, 4); continue; }
                    double c0 = c[b][0], c1 = c[b][1], c2 = c[b][2], c3 = c[b][3], c4 = c[b][4];
                    for (int side = 0; side < 2; side++)
                    {
                        double m1 = memory[b * 4 + side * 2], m2 = memory[b * 4 + side * 2 + 1];
                        for (int i = 2 * from + side; i < 2 * to; i += 2)
                        {
                            double x = s[i], y = c0 * x + m1;
                            m1 = c1 * x - c3 * y + m2;
                            m2 = c2 * x - c4 * y;
                            s[i] = (float)y;
                        }
                        // Numbers close to zero would make the processor slow
                        memory[b * 4 + side * 2] = Math.Abs(m1) < 1e-18 ? 0 : m1;
                        memory[b * 4 + side * 2 + 1] = Math.Abs(m2) < 1e-18 ? 0 : m2;
                    }
                }
                double gainStep = (nextGain - gain) / (to - from);
                float fadeStep = 1f / (rate * 0.05f), release = (float)Math.Exp(-1.0 / (rate * 0.12));
                for (int i = 2 * from; i < 2 * to; i += 2)
                {
                    gain += gainStep;
                    if (fade < 1f) fade = Math.Min(1f, fade + fadeStep);
                    float l = (float)(s[i] * left * gain), r = (float)(s[i + 1] * right * gain);
                    // Limiter: never above full level, whatever is set
                    float a = Math.Max(Math.Abs(l), Math.Abs(r));
                    envelope = a > envelope ? a : envelope * release;
                    float k = envelope > 0.99f ? 0.99f / envelope * fade : fade;
                    s[i] = l * k;
                    s[i + 1] = r * k;
                }
                gain = nextGain;
                if (envelope < 1e-12f) envelope = 0f;
                return fade;
            }
        }

        // Devices with more than two channels change the level on the way (surround, headsets). A tone far below the hearing
        // threshold, played and taken by this program itself, shows how much, for the left and the right side.
        private static string measured = "";
        private static float[] measuredThrough = null;

        private static float[] Measure(string device, int rate, int channels)
        {
            string key = device + "|" + rate + "|" + channels;
            if (measured != key) { measuredThrough = MeasureOutside(rate, device); measured = key; }
            return measuredThrough;
        }

        // Windows can only take the sound of a program together with that of the programs it has started. The player is one
        // of those, and its music is far louder than the tone. So this program is started once more, only for the measuring.
        public const string MeasureSwitch = "--measure-output";
        private const int MeasureScale = 4000; // both sides fit into the exit code

        private static float[] MeasureOutside(int rate, string device)
        {
            ProcessStartInfo info = new ProcessStartInfo(Application.ExecutablePath, MeasureSwitch + " " + rate + " \"" + device + "\"");
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            using (Process p = Process.Start(info))
            {
                int began = Environment.TickCount;
                while (!p.WaitForExit(50))
                {
                    if (process != null && Environment.TickCount - began < 6000) continue;
                    try { p.Kill(); } catch { }
                    throw new Exception("measure: no answer");
                }
                int code = p.ExitCode, left = code >> 16, right = code & 0xFFFF;
                if (code <= 0 || left == 0 || right == 0) throw new Exception("measure: failed");
                return new float[] { left / (float)MeasureScale, right / (float)MeasureScale };
            }
        }

        // In the second program. 0: it did not work
        public static int MeasureAlone(int rate, string device)
        {
            int code = 0;
            System.Threading.Thread t = new System.Threading.Thread(delegate()
            {
                try
                {
                    float[] through = MeasureHere(rate, device);
                    code = (int)Math.Round(through[0] * MeasureScale) << 16 | (int)Math.Round(through[1] * MeasureScale);
                }
                catch { }
            });
            t.IsBackground = true;
            t.SetApartmentState(System.Threading.ApartmentState.MTA);
            t.Start();
            return t.Join(5000) ? code : 0;
        }

        private static float[] MeasureHere(int rate, string device)
        {
            const double loud = 1e-4;
            int same, channels;
            IClient tone = null, ear = null;
            try
            {
                tone = OpenOutput(device, out same, out channels);
                Guid own = new Guid("5d1c5e0e-9a55-4c0f-8f0e-3b1f6f3f1a77"); // a session of its own, so that nobody has turned it down
                IntPtr id = Marshal.AllocHGlobal(16);
                try
                {
                    Marshal.Copy(own.ToByteArray(), 0, id, 16);
                    Check(tone.Initialize(0, AutoConvert, 10000000, 0, Format(rate), id));
                }
                finally { Marshal.FreeHGlobal(id); }
                Guid none = Guid.Empty;
                ISimpleAudioVolume volume = (ISimpleAudioVolume)Service(tone, typeof(ISimpleAudioVolume));
                volume.SetMasterVolume(1f, ref none);
                volume.SetMute(false, ref none);
                IRender render = (IRender)Service(tone, typeof(IRender));
                int length = rate * 45 / 100;
                float[] s = new float[2 * length];
                double w = 2 * Math.PI * 1000 / rate;
                for (int i = 0; i < length; i++) s[2 * i] = s[2 * i + 1] = (float)(loud * Math.Sin(w * i));
                IntPtr to;
                Check(render.GetBuffer((uint)length, out to));
                Marshal.Copy(s, 0, to, s.Length);
                Check(render.ReleaseBuffer((uint)length, 0));

                ear = OpenLoopback(Process.GetCurrentProcess().Id);
                Check(ear.Initialize(0, Loopback | AutoConvert, 10000000, 0, Format(rate), IntPtr.Zero));
                ICapture capture = (ICapture)Service(ear, typeof(ICapture));
                Check(ear.Start());
                Check(tone.Start());
                List<float> taken = new List<float>(rate);
                int began = Environment.TickCount;
                while (Environment.TickCount - began < 400)
                {
                    System.Threading.Thread.Sleep(5);
                    IntPtr data;
                    uint frames, flags;
                    long place, time;
                    int hr = capture.GetBuffer(out data, out frames, out flags, out place, out time);
                    Check(hr);
                    if (hr != 0 || frames == 0) continue;
                    float[] part = new float[2 * frames];
                    if ((flags & 2) == 0) Marshal.Copy(data, part, 0, part.Length);
                    taken.AddRange(part);
                    Check(capture.ReleaseBuffer(frames));
                }
                int n = rate * 15 / 100; // the last 150 ms of it
                float[] through = new float[2];
                if (taken.Count < 2 * n) throw new Exception("measure: no sound");
                for (int side = 0; side < 2; side++)
                {
                    double sin = 0, cos = 0;
                    int from = taken.Count - 2 * n;
                    for (int i = 0; i < n; i++)
                    {
                        double x = taken[from + 2 * i + side];
                        sin += x * Math.Sin(w * i);
                        cos += x * Math.Cos(w * i);
                    }
                    through[side] = (float)(2 * Math.Sqrt(sin * sin + cos * cos) / n / loud);
                    if (!(through[side] > 0.02f && through[side] < 8f)) throw new Exception("measure: " + through[side].ToString("0.000"));
                }
                return through;
            }
            finally
            {
                if (tone != null) { tone.Stop(); Marshal.ReleaseComObject(tone); }
                if (ear != null) { ear.Stop(); Marshal.ReleaseComObject(ear); }
            }
        }

        // --- Windows ---
        private const uint Loopback = 0x20000, ByEvent = 0x40000, AutoConvert = 0x88000000;

        private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

        // Two channels, floating point; WAVEFORMATEX, kept for the whole run
        private static byte[] Format(int rate)
        {
            byte[] f = new byte[18];
            BitConverter.GetBytes((short)3).CopyTo(f, 0);
            BitConverter.GetBytes((short)2).CopyTo(f, 2);
            BitConverter.GetBytes(rate).CopyTo(f, 4);
            BitConverter.GetBytes(rate * 8).CopyTo(f, 8);
            BitConverter.GetBytes((short)8).CopyTo(f, 12);
            BitConverter.GetBytes((short)32).CopyTo(f, 14);
            return f;
        }

        private static void WriteSilence(IRender render, int frames)
        {
            IntPtr to;
            Check(render.GetBuffer((uint)frames, out to));
            Check(render.ReleaseBuffer((uint)frames, 2));
        }

        private static object Service(IClient c, Type t)
        {
            Guid id = t.GUID;
            object o;
            Check(c.GetService(ref id, out o));
            return o;
        }

        private static IClient OpenOutput(string device, out int rate, out int channels)
        {
            IDevice d;
            IDevices all = (IDevices)new DeviceEnumerator();
            try { Check(all.GetDevice(device, out d)); }
            finally { Marshal.ReleaseComObject(all); }
            Guid id = typeof(IClient).GUID;
            object o;
            Check(d.Activate(ref id, 23, IntPtr.Zero, out o));
            Marshal.ReleaseComObject(d);
            IntPtr mix;
            Check(((IClient)o).GetMixFormat(out mix));
            channels = Marshal.ReadInt16(mix, 2);
            rate = Marshal.ReadInt32(mix, 4);
            Marshal.FreeCoTaskMem(mix);
            return (IClient)o;
        }

        private static IClient OpenLoopback(int pid)
        {
            // AUDIOCLIENT_ACTIVATION_PARAMS in a PROPVARIANT: the sound of this process and its children
            IntPtr mem = Marshal.AllocHGlobal(12 + 24);
            try
            {
                for (int i = 0; i < 36; i += 4) Marshal.WriteInt32(mem, i, 0);
                Marshal.WriteInt32(mem, 0, 1);
                Marshal.WriteInt32(mem, 4, pid);
                IntPtr blob = new IntPtr(mem.ToInt64() + 12);
                Marshal.WriteInt16(blob, 0, 65);
                Marshal.WriteInt32(blob, 8, 12);
                Marshal.WriteIntPtr(blob, IntPtr.Size == 8 ? 16 : 12, mem);
                Guid id = typeof(IClient).GUID;
                Opened opened = new Opened();
                IOperation op;
                Check(ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref id, blob, opened, out op));
                if (!opened.Done.WaitOne(3000)) throw new Exception("loopback: timeout");
                int hr;
                object o;
                Check(op.GetActivateResult(out hr, out o));
                Check(hr);
                return (IClient)o;
            }
            finally { Marshal.FreeHGlobal(mem); }
        }

        private sealed class Opened : IOpened, IAgile
        {
            public readonly System.Threading.ManualResetEvent Done = new System.Threading.ManualResetEvent(false);
            public void ActivateCompleted(IOperation op) { Done.Set(); }
        }

        [DllImport("Mmdevapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int ActivateAudioInterfaceAsync(string path, ref Guid iid, IntPtr parameters, IOpened done, out IOperation op);
        [DllImport("avrt.dll", CharSet = CharSet.Unicode, EntryPoint = "AvSetMmThreadCharacteristicsW")]
        private static extern IntPtr AvSetMmThreadCharacteristics(string task, ref uint index);
        [DllImport("avrt.dll")]
        private static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class DeviceEnumerator { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevices
        {
            int NotImpl1();
            int NotImpl2();
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IClient
        {
            [PreserveSig] int Initialize(int share, uint flags, long duration, long period, [MarshalAs(UnmanagedType.LPArray)] byte[] format, IntPtr session);
            [PreserveSig] int GetBufferSize(out uint frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out uint frames);
            [PreserveSig] int IsFormatSupported(int share, IntPtr format, out IntPtr closest);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long normal, out long least);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr handle);
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        }

        [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IRender
        {
            [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
            [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
        }

        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ICapture
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out long place, out long time);
            [PreserveSig] int ReleaseBuffer(uint frames);
        }

        [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMeter
        {
            [PreserveSig] int GetPeakValue(out float peak);
        }

        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISessionState
        {
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IOpened { void ActivateCompleted(IOperation op); }

        [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IOperation { [PreserveSig] int GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object o); }

        [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAgile { }
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        [PreserveSig]
        int SetMasterVolume(float fLevel, ref Guid EventContext);
        [PreserveSig]
        int GetMasterVolume(out float pfLevel);
        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);
        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    // --- Native WASAPI Per-App Volume Mixer (controls ONLY spotify_player.exe) ---
    internal static class AudioMixerHelper
    {
        // While the equalizer plays the music, the player itself is turned down to this part of the volume that is set.
        // The app never sets a volume that low, so after a crash it is clear that the volume has to be put right again.
        public const float Duck = 0.001f;
        private static volatile string ducked = null;

        // null: no program is turned down any more
        public static void SetDuck(string processName)
        {
            lock (applyLock)
            {
                string before = ducked;
                ducked = processName;
                if (before != null && before != processName) Reapply(before);
                if (processName != null) Reapply(processName);
            }
        }

        private static void Reapply(string processName)
        {
            ISimpleAudioVolume vol = GetVolumeObject(processName);
            if (vol == null) return;
            Put(vol, Part(processName));
            Marshal.ReleaseComObject(vol);
        }

        // Full volume again for exactly this session
        public static void Restore(ISimpleAudioVolume session)
        {
            lock (applyLock) { Put(session, 1f); }
        }

        private static void Put(ISimpleAudioVolume vol, float part)
        {
            try
            {
                float level;
                if (vol.GetMasterVolume(out level) < 0) return;
                Guid g = Guid.Empty;
                vol.SetMasterVolume(part * Real(level), ref g);
            }
            catch { }
        }

        private static float Part(string processName) { return string.Equals(ducked, processName, StringComparison.OrdinalIgnoreCase) ? Duck : 1f; }
        private static float Real(float level) { return level <= Duck * 1.01f ? Math.Min(1f, level / Duck) : level; }

        // device: where it plays; id: the same as long as it is the same session
        public static ISimpleAudioVolume FindSession(string processName, out int pid, out string device, out string id)
        {
            return GetVolumeObject(processName, out pid, out device, out id);
        }

        public static float GetAppVolume(string processName)
        {
            ISimpleAudioVolume vol = GetVolumeObject(processName);
            if (vol == null) return -1f;
            try
            {
                bool muted;
                vol.GetMute(out muted);
                if (muted) return 0f;
                float level;
                vol.GetMasterVolume(out level);
                if (level > 0f && level <= Duck * 1.01f && Part(processName) == 1f) lock (applyLock) { Reapply(processName); } // left over from a crash
                return Real(level);
            }
            catch { return -1f; }
            finally { Marshal.ReleaseComObject(vol); }
        }

        public static bool IsAppMuted(string processName)
        {
            ISimpleAudioVolume vol = GetVolumeObject(processName);
            if (vol == null) return false;
            try
            {
                bool muted;
                vol.GetMute(out muted);
                return muted;
            }
            catch { return false; }
            finally { Marshal.ReleaseComObject(vol); }
        }

        // Finding the program in the mixer takes too long for every step of the mouse: a background thread does it,
        // and of several values that come in meanwhile only the last one counts.
        private static readonly object soonLock = new object();
        private static readonly object applyLock = new object();
        private static string soonProcess = null;
        private static float soonLevel = 0f;
        private static Action<float> soonDone = null; // called with the value when the program was found
        private static bool soonRunning = false;
        private static int soonVersion = 0; // counts every value that was set

        public static int VolumeVersion { get { lock (soonLock) return soonVersion; } }

        private static bool lastApplied = false; // under applyLock

        public static void SetAppVolumeSoon(string processName, float level, Action<float> done)
        {
            lock (soonLock)
            {
                soonProcess = processName;
                soonLevel = level;
                soonDone = done;
                soonVersion++;
                if (soonRunning) return;
                soonRunning = true;
            }
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                while (true)
                {
                    lock (applyLock)
                    {
                        string process;
                        float value;
                        Action<float> told;
                        lock (soonLock)
                        {
                            process = soonProcess;
                            value = soonLevel;
                            told = soonDone;
                            soonProcess = null;
                            if (process == null) { soonRunning = false; return; }
                        }
                        lastApplied = Apply(process, value);
                        if (lastApplied && told != null) told(value);
                    }
                }
            });
        }

        // At once; replaces a value that is still waiting. false: the program has not played anything yet
        // onlyAt: nothing happens if another value was set since this version
        public static bool SetAppVolume(string processName, float level, int onlyAt = -1)
        {
            lock (soonLock)
            {
                if (onlyAt >= 0 && onlyAt != soonVersion) return false;
                if (onlyAt < 0) soonVersion++;
                soonProcess = processName;
                soonLevel = level;
            }
            lock (applyLock)
            {
                string process;
                float value;
                lock (soonLock) { process = soonProcess; value = soonLevel; soonProcess = null; }
                if (process != null) lastApplied = Apply(process, value);
                return lastApplied;
            }
        }

        private static bool Apply(string processName, float level)
        {
            if (level <= 0.005f) level = 0f;
            if (level > 1f) level = 1f;
            ISimpleAudioVolume vol = GetVolumeObject(processName);
            if (vol == null) return false;
            try
            {
                Guid g = Guid.Empty;
                vol.SetMasterVolume(level * Part(processName), ref g);
                vol.SetMute(level == 0f, ref g);
                return true;
            }
            catch { return false; }
            finally { Marshal.ReleaseComObject(vol); }
        }

        private static ISimpleAudioVolume GetVolumeObject(string processName)
        {
            int pid;
            string device, id;
            return GetVolumeObject(processName, out pid, out device, out id);
        }

        private static volatile int nothingElsewhere = Environment.TickCount - 2000;

        // The session that plays right now, on the standard device or another one. A program can have old silent ones as well,
        // and it can stay on its device when another one becomes the standard. None is playing: the one on the standard device.
        private static ISimpleAudioVolume GetVolumeObject(string processName, out int foundPid, out string device, out string id)
        {
            foundPid = 0;
            device = id = "";
            IMMDeviceEnumerator all = null;
            IMMDevice standard = null;
            IMMDeviceCollection others = null;
            ISimpleAudioVolume found = null;
            try
            {
                all = (IMMDeviceEnumerator)(new MMDeviceEnumerator());
                string first = "";
                bool playing = false;
                if (all.GetDefaultAudioEndpoint(0, 1, out standard) >= 0 && standard != null)
                {
                    standard.GetId(out first);
                    found = Search(standard, processName, false, out playing, out foundPid, out id);
                    device = first;
                }
                if (playing) return found;

                if (found != null && Environment.TickCount - nothingElsewhere < 2000) return found; // paused: asked again and again
                int count = 0;
                if (all.EnumAudioEndpoints(0, 1, out others) >= 0) others.GetCount(out count);
                for (int i = 0; i < count; i++)
                {
                    IMMDevice d = null;
                    try
                    {
                        if (others.Item(i, out d) < 0) continue;
                        string name, otherId;
                        int pid;
                        if (d.GetId(out name) < 0 || name == first) continue;
                        ISimpleAudioVolume other = Search(d, processName, true, out playing, out pid, out otherId);
                        if (other == null) continue;
                        if (found != null) Marshal.ReleaseComObject(found);
                        found = other;
                        foundPid = pid;
                        device = name;
                        id = otherId;
                        return found;
                    }
                    finally { if (d != null) Marshal.ReleaseComObject(d); }
                }
                nothingElsewhere = Environment.TickCount;
            }
            catch { }
            finally
            {
                if (others != null) Marshal.ReleaseComObject(others);
                if (standard != null) Marshal.ReleaseComObject(standard);
                if (all != null) Marshal.ReleaseComObject(all);
            }
            return found;
        }

        private static ISimpleAudioVolume Search(IMMDevice speakers, string processName, bool onlyPlaying, out bool playing, out int foundPid, out string id)
        {
            playing = false;
            foundPid = 0;
            id = "";
            IAudioSessionManager2 mgr = null;
            IAudioSessionEnumerator sessions = null;
            IAudioSessionControl found = null;
            try
            {
                Guid IID_IAudioSessionManager2 = typeof(IAudioSessionManager2).GUID;
                object o;
                speakers.Activate(ref IID_IAudioSessionManager2, 0, IntPtr.Zero, out o);
                mgr = (IAudioSessionManager2)o;
                mgr.GetSessionEnumerator(out sessions);
                int count;
                sessions.GetCount(out count);
                for (int i = 0; i < count && !playing; i++)
                {
                    IAudioSessionControl ctl = null;
                    bool keep = false;
                    try
                    {
                        sessions.GetSession(i, out ctl);
                        IAudioSessionControl2 ctl2 = ctl as IAudioSessionControl2;
                        uint pid;
                        int state;
                        if (ctl2 == null || ctl2.GetState(out state) < 0 || state == 2 || (state != 1 && (onlyPlaying || found != null))) continue;
                        ctl2.GetProcessId(out pid);
                        if (pid == 0) continue;
                        // Much lighter than the Process class, which reads the list of all processes for a name
                        string name = OverlayForm.ProgramName((int)pid);
                        if (name == "") using (Process p = Process.GetProcessById((int)pid)) name = p.ProcessName; // slow
                        if (!string.Equals(name, processName, StringComparison.OrdinalIgnoreCase)) continue;
                        ctl2.GetSessionInstanceIdentifier(out id);
                        foundPid = (int)pid;
                        playing = state == 1;
                        if (found != null) Marshal.ReleaseComObject(found);
                        found = ctl;
                        keep = true;
                    }
                    catch { }
                    finally { if (ctl != null && !keep) Marshal.ReleaseComObject(ctl); }
                }
            }
            catch { }
            finally
            {
                if (sessions != null) Marshal.ReleaseComObject(sessions);
                if (mgr != null) Marshal.ReleaseComObject(mgr);
            }
            return found as ISimpleAudioVolume;
        }
        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        }

        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig]
            int GetCount(out int count);
            [PreserveSig]
            int Item(int index, out IMMDevice device);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            int NotImpl1();
            [PreserveSig]
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            int NotImpl1();
            int NotImpl2();
            [PreserveSig]
            int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        }

        [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig]
            int GetCount(out int SessionCount);
            [PreserveSig]
            int GetSession(int SessionCount, out IAudioSessionControl Session);
        }

        [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl { }

        [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            [PreserveSig]
            int GetState(out int state);
            int NotImpl1(); int NotImpl2(); int NotImpl3();
            int NotImpl4(); int NotImpl5(); int NotImpl6(); int NotImpl7(); int NotImpl8();
            [PreserveSig]
            int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig]
            int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig]
            int GetProcessId(out uint pRetVal);
        }

    }
}

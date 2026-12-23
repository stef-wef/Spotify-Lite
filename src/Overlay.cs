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
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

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
        static void Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072; // TLS 1.2
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool autoLogin = false;
            bool startHidden = false; // autostart with Windows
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
                        startHidden = true;
                    }
                }
            }

            bool createdNew;
            using (System.Threading.Mutex mutex = new System.Threading.Mutex(true, "Local\\SpotifyLiteOverlay_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    if (!startHidden) PostMessage((IntPtr)0xFFFF, WM_SHOW_EXISTING, IntPtr.Zero, IntPtr.Zero);
                    return;
                }
                Application.Run(new OverlayForm(autoLogin, startHidden));
            }
        }
    }

    internal static class GdiHelpers
    {
        public static float UiScale = 1f; // overlay size chosen by the user
        public static int S(int v) { return (int)Math.Round(v * UiScale); }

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
            double luma = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
            return luma > 145.0 ? Color.FromArgb(12, 16, 14) : Color.White;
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
        public int ListOrder;        // playlists: place in the list Spotify sends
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
        private readonly Color bgSurface = Color.FromArgb(24, 27, 25);
        public Color AccentColor = Color.FromArgb(29, 185, 84);
        private readonly Color borderCol = Color.FromArgb(45, 255, 255, 255);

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
            RectangleF rect = new RectangleF(0.5f, 0.5f, w - 1f, h - 1f);
            using (GraphicsPath gp = GdiHelpers.CreateRoundRect(rect, 9f))
            {
                GraphicsState st = g.Save();
                g.SetClip(gp);

                if (artImage != null)
                {
                    if (previousArt == null)
                    {
                        g.DrawImage(artImage, new RectangleF(0, 0, w, h));
                    }
                    else
                    {
                        g.DrawImage(previousArt, new RectangleF(0, 0, w, h));
                        using (ImageAttributes attr = new ImageAttributes())
                        {
                            ColorMatrix cm = new ColorMatrix();
                            cm.Matrix33 = fade;
                            attr.SetColorMatrix(cm);
                            g.DrawImage(artImage, new Rectangle(0, 0, (int)Math.Ceiling(w), (int)Math.Ceiling(h)), 0, 0, artImage.Width, artImage.Height, GraphicsUnit.Pixel, attr);
                        }
                    }
                }
                else
                {
                    using (SolidBrush bg = new SolidBrush(bgSurface))
                    {
                        g.FillRectangle(bg, 0, 0, w, h);
                    }
                    using (SolidBrush b = new SolidBrush(AccentColor))
                    {
                        g.FillEllipse(b, 13, 13, 22, 22);
                    }
                    using (Pen p = new Pen(bgSurface, 2f))
                    {
                        p.StartCap = LineCap.Round;
                        p.EndCap = LineCap.Round;
                        g.DrawArc(p, 17, 19, 14, 7, 200, 140);
                        g.DrawArc(p, 18.5f, 23.5f, 11, 5.5f, 200, 140);
                    }
                }

                g.Restore(st);
                using (Pen border = new Pen(borderCol, 1f))
                {
                    g.DrawPath(border, gp);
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
        public Color BorderFocus = Color.FromArgb(29, 185, 84);
        private readonly Color fillCol = Color.FromArgb(27, 30, 29);
        private readonly Color borderIdle = Color.FromArgb(44, 49, 46);
        private readonly Color iconIdle = Color.FromArgb(124, 132, 128);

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
            using (Pen pen = new Pen(IsFocused ? BorderFocus : borderIdle, 1f))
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
        public Color HoverBack = Color.FromArgb(38, 42, 40);
        public Color PressBack = Color.FromArgb(50, 55, 52);
        public Color ActiveBack = Color.FromArgb(29, 185, 84);
        public Color ActiveHoverBack = Color.FromArgb(36, 208, 96);
        public Color ActivePressBack = Color.FromArgb(24, 158, 70);
        public Color PrimaryBack = Color.FromArgb(29, 185, 84);
        public Color PrimaryHoverBack = Color.FromArgb(36, 214, 98);
        public Color PrimaryPressBack = Color.FromArgb(22, 155, 68);
        public Color ForeNormal = Color.FromArgb(230, 236, 232);
        public Color ForeHover = Color.Empty;
        public Color ForeActive = Color.FromArgb(12, 16, 14);
        public Color BorderNormal = Color.Empty;
        public bool IsActive = false;
        public bool IsCircle = false;
        public bool IsPrimary = false;
        public float Alpha = 1f; // fades the whole button (vector glyphs only)
        public bool Upside = false; // arrow the other way round: the list opens upwards
        public float Turn = -1f; // 0..1: on the way from normal (arrow down) to active (arrow up); -1 = not used
        public int CornerRadius = 8;
        public Font GlyphFont;

        private bool hovering = false;
        private bool pressing = false;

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

        protected override void OnMouseEnter(EventArgs e) { hovering = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovering = false; pressing = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressing = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressing = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Color fill = BaseBack;

            if (IsPrimary)
            {
                fill = pressing ? PrimaryPressBack
                     : hovering ? PrimaryHoverBack
                     : PrimaryBack;
            }
            else if (IsActive)
            {
                fill = pressing ? ActivePressBack
                     : hovering ? ActiveHoverBack
                     : ActiveBack;
            }
            else if (pressing)
            {
                fill = PressBack;
            }
            else if (hovering)
            {
                fill = HoverBack;
            }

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

            if (!IsPrimary && !IsActive && BorderNormal != Color.Empty)
            {
                using (Pen bp = new Pen(GdiHelpers.Fade(BorderNormal, Alpha), 1f))
                {
                    if (IsCircle) g.DrawEllipse(bp, rect);
                    else using (GraphicsPath gp = GdiHelpers.CreateRoundRect(rect, CornerRadius * GdiHelpers.UiScale)) g.DrawPath(bp, gp);
                }
            }

            Color fg = (IsPrimary || IsActive)
                ? ForeActive
                : ((hovering && ForeHover != Color.Empty) ? ForeHover : ForeNormal);
            if (Turn >= 0f) fg = GdiHelpers.Mix(ForeNormal, ForeActive, Turn);
            fg = GdiHelpers.Fade(fg, Alpha);

            if (IsVectorGlyph(Glyph))
            {
                float f = GdiHelpers.UiScale;
                g.ScaleTransform(f, f);
                DrawVectorGlyph(g, !Upside ? Glyph : Glyph == "⌄" ? "⌃" : Glyph == "⌃" ? "⌄" : Glyph, fg, Width / f, Height / f, IsCircle, Upside && Turn >= 0f ? 1f - Turn : Turn);
            }
            else if (!string.IsNullOrEmpty(Glyph))
            {
                Font f = GlyphFont != null ? GlyphFont : this.Font;
                Rectangle tr = new Rectangle(0, 0, Width, Height);
                TextRenderer.DrawText(g, Glyph, f, tr, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
        }

        private static bool IsVectorGlyph(string g)
        {
            return g == "▶" || g == "⏸" || g == "⏮" || g == "⏭"
                || g == "🔍" || g == "✕" || g == "×" || g == "🔀"
                || g == "🔊" || g == "🔉" || g == "🔇"
                || g == "♥" || g == "♡" || g == "🔁" || g == "🔂" || g == "⋯" || g == "📱"
                || g == "+" || g == "⌄" || g == "⌃" || g == "☰";
        }

        private static void DrawVectorGlyph(Graphics g, string glyph, Color color, float w, float h, bool isCircle, float turn)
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
                        if (glyph == "🔊")
                        {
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
        public Color TrackColor = Color.FromArgb(46, 50, 48);
        public Color FillColor = Color.FromArgb(29, 185, 84);
        public Color FillHoverColor = Color.FromArgb(38, 218, 102);
        public Color ThumbColor = Color.White;
        public int BarHeight = 4;
        public bool AlwaysShowThumb = false;
        public float Alpha = 1f;
        public bool IsInteractive = true;

        public event EventHandler<float> ValueChangedByUser;
        public event EventHandler<float> ValueCommittedByUser;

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
                Invalidate();
            }
        }

        private float PosToVal(int x)
        {
            float pad = 6f * GdiHelpers.UiScale;
            float usable = Math.Max(1f, Width - pad * 2);
            return Math.Max(0f, Math.Min(1f, (x - pad) / usable));
        }

        protected override void OnMouseEnter(EventArgs e) { hovering = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hovering = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (!IsInteractive || e.Button != MouseButtons.Left) return;
            dragging = true;
            Value = PosToVal(e.X);
            Invalidate();
            if (ValueChangedByUser != null) ValueChangedByUser(this, Value);
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
            {
                Value = PosToVal(e.X);
                Invalidate();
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
                Invalidate();
                if (ValueChangedByUser != null) ValueChangedByUser(this, Value);
                if (ValueCommittedByUser != null) ValueCommittedByUser(this, Value);
            }
            base.OnMouseUp(e);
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

            float fillW = trackW * Math.Max(0f, Math.Min(1f, Value));
            if (fillW > 1f)
            {
                Color fc = (hovering || dragging) ? FillHoverColor : FillColor;
                using (SolidBrush br = new SolidBrush(GdiHelpers.Fade(fc, Alpha)))
                using (GraphicsPath gp = GdiHelpers.CreatePill(pad, trackY, fillW, BarHeight))
                {
                    g.FillPath(br, gp);
                }
            }

            if (AlwaysShowThumb || hovering || dragging)
            {
                float d = (hovering || dragging) ? 11f : 9f;
                float cx = pad + fillW;
                float cy = h / 2f;
                using (SolidBrush br = new SolidBrush(GdiHelpers.Fade(ThumbColor, Alpha)))
                {
                    g.FillEllipse(br, cx - d / 2f, cy - d / 2f, d, d);
                }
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
        public int RowsTop;       // first list row
        public int FooterHeight;
        public Color Back;
        public Color Border;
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
                cp.ExStyle |= 0x80000 | 0x20 | 0x8000000 | 0x80; // layered, clicks go through, never active, not in Alt+Tab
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
            float open = h * Progress;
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
                DrawSlice(g, w, 0, 0, RowsTop, Appear(0), true);
                DrawSlice(g, w, rowsEnd, (int)Math.Round(open) - FooterHeight, FooterHeight, edge, false);
            }
            g.ResetClip();
            g.PixelOffsetMode = PixelOffsetMode.Default;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(0.5f, shape.Y + 0.5f, w - 1f, shape.Height - 1f), radius))
            using (Pen p = new Pen(Border, 1f)) g.DrawPath(p, path);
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
        private int hoveredIndex = -1;
        private int pressedIndex = -1;

        private bool scrollHover = false;
        private bool scrollDragging = false;
        private float dragStartMouseY = 0f;
        private float dragStartScrollY = 0f;

        private Timer scrollTimer;

        // Cached GDI resources (created once, disposed in Dispose)
        private Font fontTitle;
        private Font fontSubtitle;
        private Font fontDuration;
        private Font fontEmpty;

        private readonly Color colBg = Color.FromArgb(16, 17, 17);
        private Color colAccent = Color.FromArgb(29, 185, 84);
        private Color colAccentFg = Color.FromArgb(12, 16, 14);
        private readonly Color colTextPrimary = Color.FromArgb(244, 246, 245);
        private readonly Color colTextMuted = Color.FromArgb(156, 164, 160);
        private readonly Color colTextMutedHover = Color.FromArgb(182, 190, 186);
        private readonly Color colTextDim = Color.FromArgb(110, 118, 114);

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

        // Bounded async thumbnail cache (max 80 entries at 68x68 px, max 4 parallel downloads)
        private const int MaxThumbCache = 80;
        private readonly object thumbLock = new object();
        private readonly Dictionary<string, Bitmap> thumbCache = new Dictionary<string, Bitmap>();
        private readonly LinkedList<string> thumbOrder = new LinkedList<string>();
        private readonly HashSet<string> thumbInFlight = new HashSet<string>();
        private readonly System.Threading.SemaphoreSlim thumbSemaphore = new System.Threading.SemaphoreSlim(4);
        private bool isDisposedFlag = false;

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

            brCardHover = new SolidBrush(Color.FromArgb(32, 36, 34));
            brCardPress = new SolidBrush(Color.FromArgb(42, 47, 45));
            brBadgeIdle = new SolidBrush(Color.FromArgb(25, 28, 27));
            brGlyphWhite = new SolidBrush(Color.White);
            brGlyphMuted = new SolidBrush(colTextMuted);
            brThumbScrim = new SolidBrush(Color.FromArgb(148, 10, 12, 11));
            brScrollTrack = new SolidBrush(Color.FromArgb(24, 27, 26));
            brScrollThumbIdle = new SolidBrush(Color.FromArgb(56, 62, 59));
            brScrollThumbHover = new SolidBrush(Color.FromArgb(104, 114, 109));

            penCardHoverBorder = new Pen(Color.FromArgb(46, 52, 49), 1f);
            penBadgeIdleBorder = new Pen(Color.FromArgb(38, 43, 40), 1f);
            penThumbBorder = new Pen(Color.FromArgb(42, 255, 255, 255), 1f);
            penGlyphMuted = new Pen(colTextMuted, 1.55f);
            penGlyphMuted.StartCap = LineCap.Round;
            penGlyphMuted.EndCap = LineCap.Round;

            RebuildAccentResources(colAccent, colAccentFg);

            scrollTimer = new Timer();
            scrollTimer.Interval = 15;
            scrollTimer.Tick += ScrollTimer_Tick;
        }

        private void CreateFonts()
        {
            float f = GdiHelpers.UiScale;
            fontTitle = new Font("Segoe UI Semibold", 9.2f * f, FontStyle.Bold);
            fontSubtitle = new Font("Segoe UI", 8.1f * f, FontStyle.Regular);
            fontDuration = new Font("Consolas", 7.8f * f, FontStyle.Regular);
            fontEmpty = new Font("Segoe UI", 9.0f * f, FontStyle.Regular);
        }

        // After a change of GdiHelpers.UiScale
        public void ApplyScale()
        {
            fontTitle.Dispose();
            fontSubtitle.Dispose();
            fontDuration.Dispose();
            fontEmpty.Dispose();
            CreateFonts();
            scrollTimer.Stop();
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
            Invalidate();
        }

        private Bitmap GetOrRequestThumb(string url, int rowIndex)
        {
            if (string.IsNullOrEmpty(url) || isDisposedFlag) return null;

            lock (thumbLock)
            {
                Bitmap existing;
                if (thumbCache.TryGetValue(url, out existing))
                {
                    return existing;
                }
                if (thumbInFlight.Contains(url)) return null;
                thumbInFlight.Add(url);
            }

            Task.Run(delegate
            {
                bool acquired = false;
                try
                {
                    thumbSemaphore.Wait();
                    acquired = true;
                    if (isDisposedFlag) return;

                    Bitmap thumb = null;
                    using (WebClient wc = new WebClient())
                    {
                        byte[] data = wc.DownloadData(url);
                        using (MemoryStream ms = new MemoryStream(data))
                        using (Image raw = Image.FromStream(ms))
                        {
                            thumb = new Bitmap(68, 68);
                            using (Graphics g = Graphics.FromImage(thumb))
                            {
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g.SmoothingMode = SmoothingMode.AntiAlias;
                                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                                g.DrawImage(raw, 0, 0, 68, 68);
                            }
                        }
                    }

                    if (thumb != null)
                    {
                        List<Bitmap> toDispose = new List<Bitmap>();
                        lock (thumbLock)
                        {
                            if (isDisposedFlag)
                            {
                                toDispose.Add(thumb);
                            }
                            else
                            {
                                if (thumbCache.ContainsKey(url))
                                {
                                    toDispose.Add(thumb);
                                }
                                else
                                {
                                    thumbCache[url] = thumb;
                                    thumbOrder.AddLast(url);
                                    while (thumbOrder.Count > MaxThumbCache)
                                    {
                                        string oldestKey = thumbOrder.First.Value;
                                        thumbOrder.RemoveFirst();
                                        Bitmap oldestBmp;
                                        if (thumbCache.TryGetValue(oldestKey, out oldestBmp))
                                        {
                                            thumbCache.Remove(oldestKey);
                                            if (oldestBmp != null) toDispose.Add(oldestBmp);
                                        }
                                    }
                                }
                            }
                        }
                        for (int k = 0; k < toDispose.Count; k++) toDispose[k].Dispose();

                        if (!isDisposedFlag && this.IsHandleCreated)
                        {
                            try
                            {
                                this.BeginInvoke((Action)delegate
                                {
                                    if (isDisposedFlag) return;
                                    for (int r = 0; r < items.Count; r++)
                                    {
                                        if (items[r] != null && items[r].ImageUrl == url)
                                        {
                                            InvalidateRow(r);
                                        }
                                    }
                                });
                            }
                            catch { }
                        }
                    }
                }
                catch { }
                finally
                {
                    lock (thumbLock) { thumbInFlight.Remove(url); }
                    if (acquired) { try { thumbSemaphore.Release(); } catch { } }
                }
            });

            return null;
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
            items = newItems != null ? new List<MediaItem>(newItems) : new List<MediaItem>();
            emptyText = emptyMessage ?? "";
            scrollY = 0f;
            targetScrollY = 0f;
            scrollTimer.Stop();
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
            items = new List<MediaItem>();
            emptyText = emptyMessage ?? "";
            scrollY = 0f;
            targetScrollY = 0f;
            scrollTimer.Stop();
            hoveredIndex = -1;
            pressedIndex = -1;
            scrollHover = false;
            scrollDragging = false;
            Invalidate();
        }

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
                if (!string.IsNullOrEmpty(u) && (u == prevUri || u == currentTrackUri))
                {
                    InvalidateRow(i);
                }
            }
        }

        public void HandleWheelDelta(int delta)
        {
            float maxS = MaxScroll;
            if (maxS <= 0f) return;

            float step = -(delta / 120f) * (ItemHeight * 1.85f);
            targetScrollY = Clamp(targetScrollY + step, 0f, maxS);
            if (!scrollTimer.Enabled) scrollTimer.Start();
        }

        private void ScrollTimer_Tick(object sender, EventArgs e)
        {
            float diff = targetScrollY - scrollY;
            if (Math.Abs(diff) < 0.45f)
            {
                scrollY = targetScrollY;
                scrollTimer.Stop();
            }
            else
            {
                scrollY += diff * 0.34f;
            }
            UpdateHoverFromCursor();
            Invalidate();
        }

        private void UpdateHoverFromCursor()
        {
            if (scrollDragging) return;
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
            float thumbH = Math.Max(28f, trackH * ((float)Height / TotalContentHeight));
            if (thumbH > trackH) thumbH = trackH;
            float ratio = maxS > 0f ? (scrollY / maxS) : 0f;
            float thumbY = trackTop + ratio * (trackH - thumbH);
            float thumbW = expanded ? 6f : 4.5f;
            float thumbX = Width - 6f - thumbW / 2f;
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
                    scrollTimer.Stop();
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
                    scrollTimer.Stop();
                    this.Capture = true;
                    InvalidateScrollStrip();
                }
                else
                {
                    // Click on track -> jump smoothly to clicked position
                    float trackTravel = Math.Max(1f, (Height - 8f) - thumb.Height);
                    float targetRatio = Clamp((e.Y - 4f - thumb.Height / 2f) / trackTravel, 0f, 1f);
                    targetScrollY = targetRatio * MaxScroll;
                    if (!scrollTimer.Enabled) scrollTimer.Start();
                }
                base.OnMouseDown(e);
                return;
            }

            int idx = GetIndexAtY(e.Y);
            if (idx >= 0)
            {
                pressedIndex = idx;
                InvalidateRow(pressedIndex);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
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
                    bool clickedBadge = (e.X >= GdiHelpers.S(8) && e.X <= GdiHelpers.S(48));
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
            if (!scrollDragging)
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
                    Rectangle r = new Rectangle(16, 0, Width - 32, Height);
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

            for (int i = firstIdx; i <= lastIdx; i++)
            {
                MediaItem item = items[i];
                if (item == null) continue;

                float rowTop = i * ItemHeight - scrollY;
                bool isNowPlaying = (!item.IsPlaylist && !string.IsNullOrEmpty(currentTrackUri) && item.Uri == currentTrackUri);
                bool isHover = (i == hoveredIndex && !scrollDragging);
                bool isPress = (i == pressedIndex);

                // Rounded row card
                RectangleF cardRect = new RectangleF(2.5f, rowTop + 2.5f, Width - 2.5f - rightPad, ItemHeight - 5f);
                if (isPress || isHover || isNowPlaying)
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

                // Left rounded cover thumbnail or icon badge (34x34)
                float badgeSize = 34f * f;
                RectangleF badgeRect = new RectangleF(10.5f * f, rowTop + (ItemHeight - badgeSize) / 2f, badgeSize, badgeSize);
                Bitmap thumb = (!item.IsRecentSearch && !string.IsNullOrEmpty(item.ImageUrl))
                    ? GetOrRequestThumb(item.ImageUrl, i)
                    : null;

                if (thumb != null)
                {
                    using (GraphicsPath bp = GdiHelpers.CreateRoundRect(badgeRect, 7f * f))
                    {
                        GraphicsState st = g.Save();
                        g.SetClip(bp);
                        InterpolationMode oldInterp = g.InterpolationMode;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(thumb, badgeRect);
                        g.InterpolationMode = oldInterp;

                        if (isNowPlaying || isHover)
                        {
                            g.FillRectangle(brThumbScrim, badgeRect);
                        }
                        g.Restore(st);
                        g.DrawPath(penThumbBorder, bp);
                    }

                    if (isNowPlaying || isHover)
                    {
                        GraphicsState icon = ScaleAround(g, badgeRect);
                        DrawThumbOverlayIcon(g, badgeRect, item.IsPlaylist, isNowPlaying, isPlaying, isHover);
                        g.Restore(icon);
                    }
                }
                else
                {
                    bool badgeHighlighted = !item.IsRecentSearch && (isNowPlaying || isHover);
                    using (GraphicsPath bp = GdiHelpers.CreateRoundRect(badgeRect, 8f * f))
                    {
                        SolidBrush bFill = badgeHighlighted
                            ? (isNowPlaying && isHover ? brBadgeHover : brBadgeActive)
                            : brBadgeIdle;
                        g.FillPath(bFill, bp);
                        if (!badgeHighlighted) g.DrawPath(penBadgeIdleBorder, bp);
                    }

                    GraphicsState icon = ScaleAround(g, badgeRect);
                    DrawBadgeIcon(g, badgeRect, item.IsPlaylist, item.IsRecentSearch, isNowPlaying, isPlaying, isHover);
                    g.Restore(icon);
                }

                // Title & Subtitle
                int textX = GdiHelpers.S(54);
                int durReserved = GdiHelpers.S(string.IsNullOrEmpty(item.Duration) ? 10 : 66);
                int textW = Math.Max(40, (Width - rightPad) - textX - durReserved);

                Color titleColor = isNowPlaying ? colAccent : colTextPrimary;
                Color subColor = isHover ? colTextMutedHover : colTextMuted;

                Rectangle titleRect = new Rectangle(textX, (int)Math.Round(rowTop + 8 * f), textW, GdiHelpers.S(19));
                Rectangle subRect = new Rectangle(textX, (int)Math.Round(rowTop + 28 * f), textW, GdiHelpers.S(16));

                TextRenderer.DrawText(g, item.Title ?? "", fontTitle, titleRect, titleColor,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                TextRenderer.DrawText(g, item.Subtitle ?? "", fontSubtitle, subRect, subColor,
                    TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);

                // Right duration / track count
                if (!string.IsNullOrEmpty(item.Duration))
                {
                    Rectangle durRect = new Rectangle(Width - rightPad - GdiHelpers.S(64), (int)Math.Round(rowTop + 18 * f), GdiHelpers.S(54), GdiHelpers.S(16));
                    Color durCol = isNowPlaying ? colAccent : (isHover ? colTextMuted : colTextDim);
                    TextRenderer.DrawText(g, item.Duration, fontDuration, durRect, durCol,
                        TextFormatFlags.Right | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                }
            }

            // Sleek Custom-Drawn Thin Dark Rounded Scrollbar
            if (hasScroll)
            {
                bool expanded = scrollHover || scrollDragging;
                if (expanded)
                {
                    using (GraphicsPath trackGp = GdiHelpers.CreatePill(Width - 9f, 4f, 6f, Height - 8f))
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

        private void DrawThumbOverlayIcon(Graphics g, RectangleF r, bool isPlaylist, bool isNowPlaying, bool playing, bool isHover)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;

            if (isNowPlaying)
            {
                using (SolidBrush brAcc = new SolidBrush(isHover ? Color.White : colAccent))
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
                DrawPlayTriangle(g, cx, cy, brGlyphWhite);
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

            if (isPlaylist)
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
                if (scrollTimer != null) { scrollTimer.Stop(); scrollTimer.Dispose(); scrollTimer = null; }
                lock (thumbLock)
                {
                    foreach (KeyValuePair<string, Bitmap> kv in thumbCache)
                    {
                        if (kv.Value != null) kv.Value.Dispose();
                    }
                    thumbCache.Clear();
                    thumbOrder.Clear();
                    thumbInFlight.Clear();
                }
                thumbSemaphore.Dispose();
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

    // --- Dark look for all menus ---
    internal class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        private class DarkColors : ProfessionalColorTable
        {
            private static readonly Color Bg = Color.FromArgb(24, 27, 26);
            private static readonly Color Hover = Color.FromArgb(46, 52, 49);
            public override Color ToolStripDropDownBackground { get { return Bg; } }
            public override Color ImageMarginGradientBegin { get { return Bg; } }
            public override Color ImageMarginGradientMiddle { get { return Bg; } }
            public override Color ImageMarginGradientEnd { get { return Bg; } }
            public override Color MenuBorder { get { return Hover; } }
            public override Color MenuItemBorder { get { return Hover; } }
            public override Color MenuItemSelected { get { return Hover; } }
            public override Color SeparatorDark { get { return Hover; } }
            public override Color SeparatorLight { get { return Bg; } }
        }

        public DarkMenuRenderer() : base(new DarkColors()) { }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Color.FromArgb(236, 240, 238) : Color.FromArgb(120, 128, 124);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Color.FromArgb(156, 164, 160);
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle r = e.ImageRectangle;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen p = new Pen(Color.FromArgb(29, 185, 84), 2f))
            {
                e.Graphics.DrawLines(p, new PointF[] { new PointF(cx - 4.5f, cy), new PointF(cx - 1.2f, cy + 3.4f), new PointF(cx + 5f, cy - 3.8f) });
            }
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

        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;
        private const int WM_HOTKEY = 0x0312;
        private const int WM_MOUSEMOVE = 0x0200;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int HOTKEY_ID = 9001; // first of HotkeyNames.Length ids

        private const byte VK_MEDIA_NEXT_TRACK = 0xB0;
        private const byte VK_MEDIA_PREV_TRACK = 0xB1;
        private const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        // --- Modern Spotify Obsidian Palette ---
        private readonly Color bgMain = Color.FromArgb(16, 17, 17);
        private readonly Color bgSurface = Color.FromArgb(24, 27, 26);
        private readonly Color bgCardHover = Color.FromArgb(36, 40, 38);
        private readonly Color bgInput = Color.FromArgb(27, 30, 29);
        private Color borderOuter = Color.FromArgb(42, 48, 44);
        private readonly Color borderInner = Color.FromArgb(32, 36, 34);
        private readonly Color accentGreen = Color.FromArgb(29, 185, 84);
        private Color currentAccent = Color.FromArgb(29, 185, 84);
        private Color currentAccentFg = Color.FromArgb(12, 16, 14);
        private Color lastExtractedAccent = Color.FromArgb(29, 185, 84);
        private bool dynamicAlbumTheme = true;
        private readonly Color textPrimary = Color.FromArgb(244, 246, 245);
        private readonly Color textMuted = Color.FromArgb(156, 164, 160);
        private readonly Color textDim = Color.FromArgb(110, 118, 114);

        // --- Dimensions ---
        private const int W = 458;
        private const int H_COMPACT = 104;
        private const int SEARCH_ROW = 46; // height the search field takes up in the drawer
        private const int H_EXPANDED = 548;

        // --- Shared Cached Fonts (zero GDI leaks) ---
        private Font fontTrack;
        private Font fontArtist;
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
        private ToolStripMenuItem menuDynamicColors;
        private ToolTip tip;
        private Timer pollTimer;

        // --- State ---
        private static readonly float[] UiSizes = new float[] { 0.85f, 1f, 1.25f };
        private readonly Dictionary<Control, Rectangle> baseBounds = new Dictionary<Control, Rectangle>();
        private static readonly string[] HotkeyNames = new string[] { "Zeigen / Verstecken", "Play / Pause", "Nächster Song", "Vorheriger Song", "Lauter", "Leiser", "Song liken" };
        private int[] hotkeys = new int[] { (1 << 16) | (int)Keys.M, 0, 0, 0, 0, 0, 0 }; // modifiers << 16 | key; 0 = off
        private const string AutostartKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string LibraryUrl = "https://api.spotify.com/v1/me/library";
        private volatile string userId = "";
        private volatile string chosenDeviceId = ""; // picked in the device menu; empty = this PC
        private DateTime chosenDeviceUtc = DateTime.MinValue;
        private DateTime lastQueueAddUtc = DateTime.MinValue;
        private volatile string playingContextUri = null; // running playlist or album
        private string repeatMode = "off";
        private volatile bool repeatBlocked = false; // Spotify forbids it, e.g. when no album or playlist is behind the song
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
        private bool listLoading = false;
        private int listGeneration = 0; // view that listLoading belongs to
        private string shownStatus = null;
        private Timer statusTimer;
        private bool currentLiked = false;
        private volatile string likeCheckedUri = "";
        private volatile int likeGeneration = 0;
        private bool backShown = false;
        private bool startHiddenOnce = false;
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
        private readonly object deviceLock = new object();
        private string cachedSpotifyLiteDeviceId = "";
        private bool cachedSpotifyLiteActive = false;
        private DateTime lastDeviceQueryUtc = DateTime.MinValue;
        private string activeDeviceName = "";
        private bool accountTierChecked = false;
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
        private const string AppVersion = "1.6.7";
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
            snap.AppendLine("WASAPI Volume: " + AudioMixerHelper.GetAppVolume("spotify_player").ToString("0.00") + " | Muted: " + AudioMixerHelper.IsAppMuted("spotify_player"));

            string spLog = GetLatestBackendLogPath();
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
            else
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
                MessageBox.Show("Debug-Log konnte nicht geöffnet werden:\n" + ex.Message, "Spotify Lite", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
        private int currentDurationMs = 0;
        private DateTime lastVolWrite = DateTime.MinValue;

        private List<MediaItem> cachedPlaylists = new List<MediaItem>();
        private List<MediaItem> cachedLiked = new List<MediaItem>();
        private List<MediaItem> cachedSearch = new List<MediaItem>();
        private List<string> recentSearches = new List<string>();
        private bool showingRecentSearches = false;

        private readonly string settingsPath;
        private readonly string recentSearchesPath;
        private bool autoLoginOnStart = false;

        public OverlayForm() : this(false, false)
        {
        }

        public OverlayForm(bool autoLogin, bool startHidden)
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
            this.Opacity = 0.96;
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

            fadeTimer.Interval = 30;
            fadeTimer.Tick += FadeTimer_Tick;
            BuildHeader();
            BuildDrawer();
            BuildTray();
            ApplyRoundedRegion();
            RememberBounds(this);
            InitMiniView();
            if (savedUiScale != 1f) ApplyUiSize(savedUiScale);

            if (startHidden && HasCompleteLogin())
            {
                startHiddenOnce = true;
                this.Opacity = 0;
                this.Shown += delegate
                {
                    if (!startHiddenOnce) return;
                    startHiddenOnce = false;
                    this.Hide();
                    this.Opacity = 0.96;
                };
            }

            this.Paint += OverlayForm_Paint;
            this.MouseDown += DragWindow_MouseDown;
            this.LocationChanged += delegate { SaveWindowPosition(); UpdateArrow(); };
            this.Load += delegate
            {
                RegisterHotkeys();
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
                    if (startedBackendMyself) StopBackend();
                    if (trayIcon != null) trayIcon.Visible = false;
                }
            };

            pollTimer = new Timer();
            pollTimer.Interval = 1800;
            pollTimer.Tick += delegate
            {
                if (DateTime.UtcNow >= sleepAtUtc) PauseForSleep();
                // Hidden overlay: poll every 4th tick only (saves CPU and Spotify rate limit)
                if (!this.Visible && (++hiddenPollTicks % 4) != 0) return;
                if (this.Visible && AdvanceProgressLocally()) return;
                PollNowPlayingAsync();
            };
            this.VisibleChanged += delegate { if (this.Visible) { ShowFullView(); UpdateArrow(); } };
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
            lblTimeCur.Text = FormatMs(ms);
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
        private DateTime miniStartUtc;
        private DateTime awaySinceUtc = DateTime.MinValue;
        private Timer miniTimer;
        private Timer leaveTimer;

        private static float Lerp(float a, float b, float t) { return a + (b - a) * t; }

        private RectangleF MiniRect()
        {
            return new RectangleF(miniRight ? S(W - MINI_W) : 0, miniBottom ? S(H_COMPACT - MINI_H) : 0, S(MINI_W), S(MINI_H));
        }

        // Visible part of the window
        private RectangleF ShapeRect()
        {
            if (drawerMoving)
            {
                // Only the header; no corners where the moving drawer joins it
                float beyond = Math.Min(DrawerJoin, drawerPanel.Height * drawerOpen);
                return new RectangleF(0, drawerUp ? -beyond : 0, this.Width, S(H_COMPACT) + beyond);
            }
            if (mini <= 0f) return new RectangleF(0, 0, this.Width, this.Height);
            RectangleF to = MiniRect();
            return new RectangleF(Lerp(0, to.X, mini), Lerp(0, to.Y, mini), Lerp(this.Width, to.Width, mini), Lerp(this.Height, to.Height, mini));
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
                float t = (float)Math.Min(1.0, (DateTime.UtcNow - miniStartUtc).TotalMilliseconds / miniDurationMs);
                if (!this.Visible) t = 1f;
                float eased = miniTo == 0f
                    ? 1f - (float)Math.Pow(1f - t, 3)     // grows quickly and settles gently
                    : t * t * (3f - 2f * t);
                SetMini(t >= 1f ? miniTo : Lerp(miniFrom, miniTo, eased));
                if (t >= 1f) miniTimer.Stop();
            };
            leaveTimer = new Timer();
            leaveTimer.Interval = 200;
            leaveTimer.Tick += delegate
            {
                if (!autoMini || !this.Visible || miniTo == 1f) { leaveTimer.Stop(); return; }
                bool busy = isExpanded || drawerMoving || openMenus > 0 || Control.MouseButtons != MouseButtons.None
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
            miniStartUtc = DateTime.UtcNow;
            miniTimer.Start();
        }

        // Full view at once, for everything that needs the normal layout
        private void ShowFullView()
        {
            if (miniTimer == null) return;
            miniTimer.Stop();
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
            MoveHeaderControl(lblTrack, to, 57, 6, MINI_W - 69, 22);
            MoveHeaderControl(lblArtist, to, 57, 26, MINI_W - 69, 18);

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
            c.Bounds = new Rectangle(
                (int)Math.Round(Lerp(S(r.X), to.X + S(x), mini)), (int)Math.Round(Lerp(S(r.Y), to.Y + S(y), mini)),
                (int)Math.Round(Lerp(S(r.Width), S(w), mini)), (int)Math.Round(Lerp(S(r.Height), S(h), mini)));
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
            using (SolidBrush br = new SolidBrush(GdiHelpers.Fade(Color.FromArgb(58, 63, 60), alpha)))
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

        private float savedUiScale = 1f;

        private void LoadWindowPosition()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int x = wa.Right - this.Width - 20;
            int y = wa.Top + 18;
            try
            {
                if (File.Exists(settingsPath))
                {
                    string[] parts = File.ReadAllText(settingsPath).Trim().Split(',');
                    // Format: x,y[,autoplay,albumColors[,size,hotkey;hotkey;...]] (v1.3.0, v1.4.0)
                    if (parts.Length >= 7) autoMini = parts[6].Trim() != "0"; // v1.6.0
                    if (parts.Length >= 6)
                    {
                        int percent;
                        int.TryParse(parts[4], out percent);
                        for (int i = 0; i < UiSizes.Length; i++)
                        {
                            if ((int)Math.Round(UiSizes[i] * 100) == percent) savedUiScale = UiSizes[i];
                        }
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

        private void SaveWindowPosition()
        {
            try
            {
                if (this.Visible) SaveSettings();
            }
            catch { }
        }

        private void SaveSettings()
        {
            try
            {
                File.WriteAllText(settingsPath, this.Left + "," + (this.Top + headerPanel.Top) + "," + (isAutoplay ? "1" : "0") + "," + (dynamicAlbumTheme ? "1" : "0")
                    + "," + (int)Math.Round(GdiHelpers.UiScale * 100) + "," + string.Join(";", Array.ConvertAll<int, string>(hotkeys, Convert.ToString))
                    + "," + (autoMini ? "1" : "0"));
            }
            catch { }
        }

        private void ApplyRoundedRegion()
        {
            Region oldRegion = this.Region;
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(ShapeRect(), 16f * GdiHelpers.UiScale))
            {
                this.Region = new Region(path);
            }
            if (oldRegion != null) oldRegion.Dispose();
        }

        private void OverlayForm_Paint(object sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF shape = ShapeRect();
            using (GraphicsPath path = GdiHelpers.CreateRoundRect(new RectangleF(shape.X + 0.5f, shape.Y + 0.5f, shape.Width - 1f, shape.Height - 1f), 16f * GdiHelpers.UiScale))
            using (Pen p = new Pen(borderOuter, 1f))
            {
                e.Graphics.DrawPath(p, path);
            }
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
                // Subtle ambient glow from the current album's dominant color
                int below = drawerUp ? (int)(46 * drawerOpen) : 0; // at the outer edge, away from the list
                using (LinearGradientBrush glow = new LinearGradientBrush(
                    new Point(0, 0),
                    new Point(0, headerPanel.Height),
                    Color.FromArgb(46 - below, currentAccent.R, currentAccent.G, currentAccent.B),
                    Color.FromArgb(below, currentAccent.R, currentAccent.G, currentAccent.B)))
                {
                    e.Graphics.FillRectangle(glow, 0, 0, headerPanel.Width, headerPanel.Height);
                }
                if (fadeTimer.Enabled) DrawSongWave(e.Graphics);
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
            lblTrack.Size = new Size(190, 22);
            lblTrack.AutoEllipsis = true;
            lblTrack.Cursor = Cursors.SizeAll;
            lblTrack.MouseDown += DragWindow_MouseDown;

            lblArtist = new Label();
            lblArtist.Text = "Bereit • Klicke auf den Pfeil";
            lblArtist.UseMnemonic = false;
            lblArtist.ForeColor = textMuted;
            lblArtist.BackColor = Color.Transparent;
            lblArtist.Font = fontArtist;
            lblArtist.Location = new Point(72, 37);
            lblArtist.Size = new Size(190, 18);
            lblArtist.AutoEllipsis = true;
            lblArtist.Cursor = Cursors.SizeAll;
            lblArtist.MouseDown += DragWindow_MouseDown;

            btnLike = new ModernButton();
            btnLike.Glyph = "♡";
            btnLike.Location = new Point(264, 16);
            btnLike.Size = new Size(28, 32);
            btnLike.CornerRadius = 9;
            btnLike.ForeNormal = textMuted;
            btnLike.Click += delegate { SetLiked(currentTrackUri, lblTrack.Text, !currentLiked); };
            tip.SetToolTip(btnLike, "Zu Lieblingssongs hinzufügen / entfernen");

            btnAdd = new ModernButton();
            btnAdd.Glyph = "+";
            btnAdd.Location = new Point(293, 16);
            btnAdd.Size = new Size(28, 32);
            btnAdd.CornerRadius = 9;
            btnAdd.ForeNormal = textMuted;
            btnAdd.ForeHover = textPrimary;
            btnAdd.Click += delegate
            {
                if (isExpanded && activeTab == "pick") ClosePlaylistPicker();
                else ShowPlaylistPicker(currentTrackUri, lblTrack.Text);
            };
            tip.SetToolTip(btnAdd, "Diesen Song zu einer Playlist hinzufügen");

            btnQueue = new ModernButton();
            btnQueue.Glyph = "☰";
            btnQueue.Location = new Point(322, 16);
            btnQueue.Size = new Size(28, 32);
            btnQueue.CornerRadius = 9;
            btnQueue.ForeNormal = textMuted;
            btnQueue.ForeHover = textPrimary;
            btnQueue.Click += delegate { ToggleQueueView(); };
            tip.SetToolTip(btnQueue, "Warteschlange: was als Nächstes läuft");

            btnMenu = new ModernButton();
            btnMenu.Glyph = "⋯";
            btnMenu.Location = new Point(351, 16);
            btnMenu.Size = new Size(28, 32);
            btnMenu.CornerRadius = 9;
            btnMenu.ForeNormal = textMuted;
            btnMenu.ForeHover = textPrimary;
            btnMenu.Click += delegate { mainMenu.Show(btnMenu, new Point(0, btnMenu.Height + 2)); };
            tip.SetToolTip(btnMenu, "Einstellungen");

            btnExpand = new ModernButton();
            btnExpand.Glyph = "⌄";
            btnExpand.Location = new Point(383, 16);
            btnExpand.Size = new Size(30, 32);
            btnExpand.CornerRadius = 9;
            btnExpand.BaseBack = bgSurface;
            btnExpand.BorderNormal = Color.FromArgb(38, 43, 40);
            btnExpand.ForeNormal = textPrimary;
            btnExpand.Click += delegate { ToggleDrawer(); };
            tip.SetToolTip(btnExpand, "Suche & Playlists ein-/ausklappen");

            btnHide = new ModernButton();
            btnHide.Glyph = "✕";
            btnHide.Location = new Point(416, 16);
            btnHide.Size = new Size(28, 32);
            btnHide.CornerRadius = 9;
            btnHide.BaseBack = Color.Transparent;
            btnHide.HoverBack = Color.FromArgb(46, 34, 34);
            btnHide.ForeNormal = textMuted;
            btnHide.ForeHover = Color.FromArgb(245, 130, 130);
            btnHide.Click += delegate { this.Hide(); };
            tip.SetToolTip(btnHide, "Ausblenden (Symbol neben der Uhr zeigt es wieder)");

            // Row 2: Progress Bar (left) + Playback Controls + Volume (single balanced bar)
            lblTimeCur = new Label();
            lblTimeCur.Text = "0:00";
            lblTimeCur.ForeColor = textDim;
            lblTimeCur.BackColor = Color.Transparent;
            lblTimeCur.Font = fontTime;
            lblTimeCur.TextAlign = ContentAlignment.MiddleRight;
            lblTimeCur.Location = new Point(10, 69);
            lblTimeCur.Size = new Size(34, 14);

            seekSlider = new ModernSlider();
            seekSlider.Location = new Point(44, 67);
            seekSlider.Size = new Size(126, 18);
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
                }
            };

            lblTimeDur = new Label();
            lblTimeDur.Text = "0:00";
            lblTimeDur.ForeColor = textDim;
            lblTimeDur.BackColor = Color.Transparent;
            lblTimeDur.Font = fontTime;
            lblTimeDur.TextAlign = ContentAlignment.MiddleLeft;
            lblTimeDur.Location = new Point(172, 69);
            lblTimeDur.Size = new Size(34, 14);

            btnShuffle = new ModernButton();
            btnShuffle.Glyph = "🔀";
            btnShuffle.Location = new Point(208, 61);
            btnShuffle.Size = new Size(26, 28);
            btnShuffle.CornerRadius = 8;
            btnShuffle.ForeNormal = textMuted;
            btnShuffle.ForeHover = textPrimary;
            btnShuffle.Click += delegate { ToggleShuffleAsync(); };
            tip.SetToolTip(btnShuffle, "Zufallswiedergabe (Shuffle)");

            btnPrev = new ModernButton();
            btnPrev.Glyph = "⏮";
            btnPrev.Location = new Point(237, 61);
            btnPrev.Size = new Size(28, 28);
            btnPrev.CornerRadius = 8;
            btnPrev.Click += delegate { ApiControlAsync("POST", "https://api.spotify.com/v1/me/player/previous", VK_MEDIA_PREV_TRACK); };
            tip.SetToolTip(btnPrev, "Vorheriger Song");

            btnPlay = new ModernButton();
            btnPlay.Glyph = "▶";
            btnPlay.IsCircle = true;
            btnPlay.IsPrimary = true;
            btnPlay.Location = new Point(269, 58);
            btnPlay.Size = new Size(34, 34);
            btnPlay.Click += delegate { TogglePlay(); };
            tip.SetToolTip(btnPlay, "Play / Pause");

            btnNext = new ModernButton();
            btnNext.Glyph = "⏭";
            btnNext.Location = new Point(307, 61);
            btnNext.Size = new Size(28, 28);
            btnNext.CornerRadius = 8;
            btnNext.Click += delegate { ApiControlAsync("POST", "https://api.spotify.com/v1/me/player/next", VK_MEDIA_NEXT_TRACK); };
            tip.SetToolTip(btnNext, "Nächster Song");

            btnRepeat = new ModernButton();
            btnRepeat.Glyph = "🔁";
            btnRepeat.Location = new Point(338, 61);
            btnRepeat.Size = new Size(26, 28);
            btnRepeat.CornerRadius = 8;
            btnRepeat.ForeNormal = textMuted;
            btnRepeat.ForeHover = textPrimary;
            btnRepeat.Click += delegate { ToggleRepeat(); };
            tip.SetToolTip(btnRepeat, "Wiederholen: aus, alles, ein Song");

            btnMute = new ModernButton();
            btnMute.Glyph = "🔊";
            btnMute.Location = new Point(370, 62);
            btnMute.Size = new Size(24, 26);
            btnMute.CornerRadius = 7;
            btnMute.ForeNormal = textMuted;
            btnMute.ForeHover = textPrimary;
            btnMute.Click += delegate { ToggleMute(); };
            tip.SetToolTip(btnMute, "Spotify stummschalten");

            volSlider = new ModernSlider();
            volSlider.Location = new Point(394, 67);
            volSlider.Size = new Size(52, 18);
            volSlider.BarHeight = 4;
            volSlider.AlwaysShowThumb = true;
            volSlider.Value = 0.8f;
            volSlider.ValueChangedByUser += delegate(object s, float v) { SetVolumeByUser(v); };
            volSlider.ValueCommittedByUser += delegate(object s, float v)
            {
                if (v > 0.01f)
                {
                    EnsureConnectVolumeAudibleAsync();
                }
            };
            tip.SetToolTip(volSlider, "Lautstärke (nur Spotify)");

            headerPanel.Controls.Add(picArt);
            headerPanel.Controls.Add(lblTrack);
            headerPanel.Controls.Add(lblArtist);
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
                if (txtSearch.Focused && (showingRecentSearches || MatchingSearches().Count > 0)) OpenSearchHistory();
            };
            txtSearch.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && !showingRecentSearches && recentSearches.Count > 0) OpenSearchHistory();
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
            lblSearchPlaceholder.Text = "Song oder Künstler suchen...";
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
                txtSearch.Text = "";
                cachedSearch = new List<MediaItem>();
                if (activeTab == "search") ShowRecentSearches();
                txtSearch.Focus();
            };

            btnSearchGo = new ModernButton();
            btnSearchGo.Glyph = "Suchen";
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

            // Balanced Pill Tabs (14 .. 444 aligned with searchWrap & trackList)
            tabPlaylists = MakeTab("Playlists", 14, 12, 96, true);
            tabPlaylists.Click += delegate { SwitchTab("playlists"); };

            tabLiked = MakeTab("Lieblingssongs", 118, 12, 128, false);
            tabLiked.Click += delegate { SwitchTab("liked"); };

            tabRecent = MakeTab("Zuletzt", 254, 12, 94, false);
            tabRecent.Click += delegate { SwitchTab("recent"); };

            tabSearch = MakeTab("Suche", 356, 12, 88, false);
            tabSearch.Click += delegate { SwitchTab("search"); };

            // Back button + sub-header
            btnBackPlaylists = new ModernButton();
            btnBackPlaylists.Glyph = "← Zurück";
            btnBackPlaylists.Location = new Point(14, 94);
            btnBackPlaylists.Size = new Size(78, 24);
            btnBackPlaylists.CornerRadius = 7;
            btnBackPlaylists.BaseBack = bgSurface;
            btnBackPlaylists.BorderNormal = Color.FromArgb(38, 43, 40);
            btnBackPlaylists.ForeNormal = accentGreen;
            btnBackPlaylists.GlyphFont = fontBtnSmall;
            btnBackPlaylists.Visible = false;
            btnBackPlaylists.Click += delegate
            {
                if (activeTab == "pick") ClosePlaylistPicker();
                else SwitchTab("playlists");
            };

            btnClearHistory = new ModernButton();
            btnClearHistory.Glyph = "Leeren";
            btnClearHistory.Location = new Point(W - 76, 94);
            btnClearHistory.Size = new Size(62, 24);
            btnClearHistory.CornerRadius = 7;
            btnClearHistory.BaseBack = bgSurface;
            btnClearHistory.BorderNormal = Color.FromArgb(38, 43, 40);
            btnClearHistory.ForeNormal = textMuted;
            btnClearHistory.ForeHover = textPrimary;
            btnClearHistory.GlyphFont = fontBtnSmall;
            btnClearHistory.Visible = false;
            btnClearHistory.Click += delegate { ClearRecentSearches(); ShowRecentSearches(); };
            tip.SetToolTip(btnClearHistory, "Alle letzten Suchanfragen löschen");

            lblDrawerInfo = new Label();
            lblDrawerInfo.Text = "Deine Playlists";
            lblDrawerInfo.UseMnemonic = false;
            lblDrawerInfo.ForeColor = textMuted;
            lblDrawerInfo.BackColor = Color.Transparent;
            lblDrawerInfo.Font = fontDrawerInfo;
            lblDrawerInfo.Location = new Point(16, 97);
            lblDrawerInfo.Size = new Size(W - 32, 18);
            lblDrawerInfo.AutoEllipsis = true;

            // Custom 100% Double-Buffered Track List (zero flicker, custom dark thin scrollbar)
            trackList = new ModernTrackList();
            trackList.Location = new Point(12, 122);
            trackList.Size = new Size(W - 24, 284);
            trackList.ItemActivated += TrackList_ItemActivated;
            trackList.ContextRequested += TrackList_ContextRequested;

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
            lblFooterStatus.Text = "Verbinde...";
            lblFooterStatus.UseMnemonic = false;
            lblFooterStatus.ForeColor = textDim;
            lblFooterStatus.BackColor = Color.Transparent;
            lblFooterStatus.Font = fontFooter;
            lblFooterStatus.Location = new Point(29, 11);
            lblFooterStatus.Size = new Size(194, 18);
            lblFooterStatus.AutoEllipsis = true;

            btnDevice = new ModernButton();
            btnDevice.Glyph = "📱";
            btnDevice.Location = new Point(W - 232, 7);
            btnDevice.Size = new Size(28, 24);
            btnDevice.CornerRadius = 8;
            btnDevice.ForeNormal = textMuted;
            btnDevice.ForeHover = textPrimary;
            btnDevice.Click += delegate { ShowDeviceMenu(); };
            tip.SetToolTip(btnDevice, "Wiedergabegerät wählen");

            btnAutoplay = new ModernButton();
            btnAutoplay.Glyph = "∞ Autoplay";
            btnAutoplay.Location = new Point(W - 198, 7);
            btnAutoplay.Size = new Size(90, 24);
            btnAutoplay.CornerRadius = 12;
            btnAutoplay.BaseBack = bgSurface;
            btnAutoplay.BorderNormal = Color.FromArgb(38, 43, 40);
            btnAutoplay.ActiveBack = accentGreen;
            btnAutoplay.IsActive = isAutoplay;
            btnAutoplay.GlyphFont = fontBtnSmall;
            btnAutoplay.Click += delegate
            {
                isAutoplay = !isAutoplay;
                btnAutoplay.IsActive = isAutoplay;
                btnAutoplay.Invalidate();
                SaveSettings();
                lblFooterStatus.Text = isAutoplay ? "Autoplay an (ähnliche Songs)" : "Autoplay aus";
            };
            tip.SetToolTip(btnAutoplay, "Ähnliche Lieder nach Suchtreffern automatisch abspielen");

            btnTerminal = new ModernButton();
            btnTerminal.Glyph = "↻ Engine";
            btnTerminal.Location = new Point(W - 102, 7);
            btnTerminal.Size = new Size(88, 24);
            btnTerminal.CornerRadius = 8;
            btnTerminal.BaseBack = bgSurface;
            btnTerminal.BorderNormal = Color.FromArgb(38, 43, 40);
            btnTerminal.ForeNormal = accentGreen;
            btnTerminal.GlyphFont = fontBtnSmall;
            btnTerminal.Click += delegate
            {
                if (!HasCompleteLogin()) StartInteractiveLogin();
                else RestartHiddenBackend();
            };
            tip.SetToolTip(btnTerminal, "Audio-Engine neu starten / Spotify Login");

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
            drawerPanel.Controls.Add(lblDrawerInfo);
            drawerPanel.Controls.Add(trackList);
            drawerPanel.Controls.Add(footerPanel);

            this.Controls.Add(drawerPanel);
        }

        private ModernButton MakeTab(string text, int x, int y, int width, bool active)
        {
            ModernButton b = new ModernButton();
            b.Glyph = text;
            b.Location = new Point(x, y);
            b.Size = new Size(width, 28);
            b.CornerRadius = 14;
            b.BaseBack = bgSurface;
            b.BorderNormal = Color.FromArgb(36, 41, 38);
            b.ActiveBack = accentGreen;
            b.HoverBack = bgCardHover;
            b.ForeNormal = Color.FromArgb(204, 212, 208);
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
            LayoutDrawer();
        }

        // Without the search field everything below the tabs moves up and the list gets the space
        private void LayoutDrawer()
        {
            bool search = activeTab == "search";
            if (searchWrap.Visible != search) searchWrap.Visible = search;
            int up = search ? 0 : S(SEARCH_ROW);
            foreach (Control c in new Control[] { btnBackPlaylists, btnClearHistory, trackList })
            {
                int top = S(baseBounds[c].Y) - up;
                if (c.Top != top) c.Top = top;
            }
            int height = S(baseBounds[trackList].Height) + up;
            if (trackList.Height != height) trackList.Height = height;
            LayoutDrawerHeader();
        }

        private void ApplyAccentColor(Color accent)
        {
            if (accent.ToArgb() == currentAccent.ToArgb()) return;

            currentAccent = accent;
            currentAccentFg = GdiHelpers.ContrastingForeground(accent);
            borderOuter = GdiHelpers.Mix(bgMain, accent, 0.24f);

            Color hoverCol = GdiHelpers.ShiftLightness(accent, 0.06f);
            Color pressCol = GdiHelpers.ShiftLightness(accent, -0.07f);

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
                btnExpand, btnShuffle, btnRepeat, btnAdd, btnQueue, btnAutoplay, tabPlaylists, tabLiked, tabRecent, tabSearch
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

            seekSlider.FillColor = accent;
            seekSlider.FillHoverColor = hoverCol;
            seekSlider.Invalidate();

            volSlider.FillColor = accent;
            volSlider.FillHoverColor = hoverCol;
            volSlider.Invalidate();

            trackList.SetAccentColor(accent, currentAccentFg);
            statusDot.Invalidate();
            headerPanel.Invalidate();
            this.Invalidate();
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
                File.WriteAllLines(recentSearchesPath, recentSearches.ToArray(), Encoding.UTF8);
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
                mi.Subtitle = "Letzte Suche";
                mi.Duration = "×";
                list.Add(mi);
            }
            SetDrawerHeader(recentSearches.Count > 0 ? "Letzte Suchanfragen" : "Suche", false);
            trackList.SetItems(list, txtSearch.Text.Trim() == "" ? "Gib oben einen Song oder Künstler ein..." : "Drücke Enter zum Suchen");
            trackList.SetPlaybackState(currentTrackUri, isPlaying);
        }

        private void SetDrawerHeader(string text, bool showBack)
        {
            backShown = showBack;
            lblDrawerInfo.Text = text;
            LayoutDrawerHeader();
        }

        // Row above the list: [back] title ........ [clear]
        private void LayoutDrawerHeader()
        {
            bool clear = showingRecentSearches && recentSearches.Count > 0;
            btnBackPlaylists.Visible = backShown;
            btnClearHistory.Visible = clear;
            int left = backShown ? 98 : 16;
            lblDrawerInfo.Bounds = new Rectangle(S(left), S(97) - (activeTab == "search" ? 0 : S(SEARCH_ROW)), S((clear ? W - 82 : W - 16) - left), S(18));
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

            if (item.IsPlaylist && activeTab == "pick")
            {
                AddToPlaylist(item, pickUri);
                ClosePlaylistPicker();
                return;
            }

            if (item.IsPlaylist)
            {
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
            int below = wa.Bottom - top - S(H_COMPACT);
            int need = S(H_EXPANDED) - S(H_COMPACT);
            return below < need && above > below;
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
            int more = S(H_EXPANDED) - S(H_COMPACT);
            int headerY = this.Top + headerPanel.Top;
            int shift = open && drawerUp ? more : 0;
            headerPanel.Top = shift;
            drawerPanel.Top = open && drawerUp ? 0 : S(H_COMPACT);
            this.SetBounds(this.Left, headerY - shift, S(W), S(open ? H_EXPANDED : H_COMPACT));
        }

        // Moves to the state in isExpanded, also from halfway back. While it moves, the window itself is only as
        // big as the header; the drawer is drawn by drawerGhost.
        private void MoveDrawer()
        {
            if (!drawerMoving && isExpanded) drawerUp = ShouldOpenUp();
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
                SetDrawerRoom(false);
                ApplyRoundedRegion();
                RedrawNow();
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
            drawerPanel.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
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
            int headerY = this.Top + headerPanel.Top;
            drawerGhost.Render(this.Left, drawerUp ? headerY - drawerPanel.Height : headerY + S(H_COMPACT), this.Opacity);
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
            bool corners = drawerPanel.Height * drawerOpen < DrawerJoin;
            drawerOpen = Lerp(drawerFrom, to, eased * eased * (3f - 2f * eased));
            // A list that arrives on the way in is shown at once; on the way out the old picture stays
            if (isExpanded && trackList.ContentVersion != drawerPictureVersion) TakeDrawerPicture();
            if (corners || drawerPanel.Height * drawerOpen < DrawerJoin) ApplyRoundedRegion();
            RenderDrawer(Lerp(drawerFrom, 1f, t));
            btnExpand.Turn = drawerOpen;
            btnExpand.Invalidate();
            if (drawerUp) headerPanel.Invalidate(true); // its glow moves to the other side
            this.Update();
            DwmFlush(); // one step per screen frame
        }

        private void EndDrawerMove()
        {
            bool wasMoving = drawerMoving;
            if (drawerTimer != null) drawerTimer.Stop();
            drawerMoving = false;
            btnExpand.Turn = -1f;
            if (wasMoving && this.Visible) RenderDrawer(1f);
            drawerPanel.Visible = isExpanded;
            SetDrawerRoom(isExpanded);
            if (!isExpanded) drawerUp = false;
            ApplyRoundedRegion();
            UpdateArrow();
            if (!wasMoving) { this.Invalidate(true); return; }
            RedrawNow();
            timeEndPeriod(1);
            if (this.Visible) DwmFlush(); // the real drawer is on the screen before its picture goes
            drawerGhost.Hide();
            drawerGhost.SetPicture(null);
        }

        private void ToggleDrawer()
        {
            ShowFullView();
            isExpanded = !isExpanded;
            MoveDrawer();
            if (!isExpanded && activeTab == "pick") RestoreViewBeforePicker();

            btnExpand.Glyph = isExpanded ? "⌃" : "⌄";
            btnExpand.IsActive = isExpanded;
            btnExpand.Invalidate();
            UpdateTabStyles();
            if (isExpanded && activeTab == "queue") LoadQueueAsync(false); // not kept up to date while closed

            if (isExpanded && cachedPlaylists.Count == 0 && activeTab == "playlists")
            {
                LoadPlaylistsAsync();
            }
            if (isExpanded)
            {
                trackList.SetPlaybackState(currentTrackUri, isPlaying);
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
            UpdateTabStyles();

            if (tab == "playlists")
            {
                if (cachedPlaylists.Count > 0 && IsFresh(playlistsLoadedUtc)) ShowPlaylistsList();
                else LoadPlaylistsAsync();
            }
            else if (tab == "liked")
            {
                if (cachedLiked.Count > 0 && IsFresh(likedLoadedUtc)) PopulateList(cachedLiked, "Deine Lieblingssongs (" + cachedLiked.Count + ")", false, "Keine Lieblingssongs gefunden");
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
                if (cachedSearch.Count > 0 && !string.IsNullOrEmpty(txtSearch.Text.Trim()))
                {
                    showingRecentSearches = false;
                    PopulateList(cachedSearch, "Suchergebnisse (" + cachedSearch.Count + ")", false, "Gib oben einen Song oder Künstler ein...");
                }
                else
                {
                    ShowRecentSearches();
                }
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
            PopulateList(cachedPlaylists, "Deine Playlists (" + cachedPlaylists.Count + ")", false, "Keine Playlists gefunden");
        }

        private void PopulateList(List<MediaItem> items, string headerText, bool showBack, string emptyMessage)
        {
            showingRecentSearches = false;
            SetDrawerHeader(headerText, showBack);
            trackList.SetItems(items, emptyMessage);
            trackList.SetPlaybackState(currentTrackUri, isPlaying);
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
                string json = File.ReadAllText(p, Encoding.UTF8);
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
            if (File.Exists(p2)) return p2;
            return null;
        }

        private string ReadAccessToken()
        {
            string tokenPath = FindTokenFilePath();
            if (string.IsNullOrEmpty(tokenPath)) return null;
            try
            {
                string json = File.ReadAllText(tokenPath, Encoding.UTF8);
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
                        Dictionary<string, object> cur = checkSer.Deserialize<Dictionary<string, object>>(File.ReadAllText(tokenPath, Encoding.UTF8));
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

                    string tmpPath = tokenPath + ".tmp";
                    File.WriteAllText(tmpPath, ser.Serialize(tokenObj), new UTF8Encoding(false));
                    File.Copy(tmpPath, tokenPath, true);
                    try { File.Delete(tmpPath); } catch { }

                    DebugLog("Web API token refreshed successfully (expires_in=" + expiresIn + "s).");
                    return newAccess;
                }
                catch (Exception ex)
                {
                    int code;
                    string body = ReadWebExceptionDetails(ex as WebException, out code);
                    if (code == 400 && body.IndexOf("invalid_grant", StringComparison.OrdinalIgnoreCase) >= 0)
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
                Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(tokenPath, Encoding.UTF8));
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
        private void ForEachPage(string url, int pageSize, int maxItems, Func<IList, int, bool> onPage)
        {
            for (int offset = 0; offset < maxItems; offset += pageSize)
            {
                string pageUrl = AppendQueryParam(AppendQueryParam(url, "limit", pageSize.ToString()), "offset", offset.ToString());
                string json = ApiRequestPatient("GET", pageUrl, null);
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
            req.Headers.Add("Authorization", "Bearer " + token);
            req.Timeout = 6000;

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
                        if (!int.TryParse(ra, out retryAfterSecs) || retryAfterSecs < 2) retryAfterSecs = 5;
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
                                if (dName.IndexOf("Spotify Lite", StringComparison.OrdinalIgnoreCase) >= 0)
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
            if (accountTierChecked) return;
            accountTierChecked = true;
            Task.Run(delegate
            {
                try
                {
                    string json = ApiRequest("GET", "https://api.spotify.com/v1/me", null);
                    if (string.IsNullOrEmpty(json)) return;
                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> root = ser.Deserialize<Dictionary<string, object>>(json);
                    if (root == null) return;
                    string product = SafeStr(root, "product");
                    string country = SafeStr(root, "country");
                    userId = SafeStr(root, "id");
                    accountProduct = product;
                    DebugLog("Account check: product=" + product + " | country=" + country);

                    if (!string.IsNullOrEmpty(product) && !string.Equals(product, "premium", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeUi(delegate
                        {
                            lblFooterStatus.Text = "Spotify Premium erforderlich (" + product + ")";
                            if (!nonPremiumWarned)
                            {
                                nonPremiumWarned = true;
                                MessageBox.Show(
                                    "Dein Spotify-Konto hat aktuell keinen Premium-Status (Tarif: " + product + ").\n\n"
                                    + "Für direktes Audio-Streaming über Spotify Lite wird von Spotify zwingend ein Spotify Premium Account benötigt.",
                                    "Spotify Lite - Hinweis",
                                    MessageBoxButtons.OK,
                                    MessageBoxIcon.Warning);
                            }
                        });
                    }
                }
                catch (Exception ex)
                {
                    DebugLog("Account tier check failed: " + ex.Message);
                }
            });
        }

        private volatile string accountProduct = "";

        // Names the reason found in the engine log instead of listing every possible one
        private static string ExplainSkipping(string[] log, string product, out string footer)
        {
            bool refused = false, timeout = false, isExplicit = false;
            for (int i = 0; i < log.Length; i++)
            {
                refused |= log[i].IndexOf("error audio key", StringComparison.OrdinalIgnoreCase) >= 0;
                timeout |= log[i].IndexOf("key response timeout", StringComparison.OrdinalIgnoreCase) >= 0;
                isExplicit |= log[i].IndexOf("which client setting forbids", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            if (refused)
            {
                footer = "Spotify gibt Songs für dieses Konto nicht frei";
                bool premium = string.Equals(product, "premium", StringComparison.OrdinalIgnoreCase);
                return "Spotify gibt die Songs für dieses Konto nicht zum Abspielen frei (Audio-Key abgelehnt). Darum werden sie ohne Ton übersprungen.\n\n"
                    + "Tarif dieses Kontos: " + (product == "" ? "unbekannt" : product) + "\n\n"
                    + (premium
                        ? "Das kommt vereinzelt auch mit Premium vor. Spotify Lite kann diese Sperre nicht aufheben.\n\n"
                            + "Zum Prüfen:\n1. Unten in der Liste auf \"Engine\" klicken und einen anderen Song versuchen.\n"
                            + "2. Klappt es an diesem PC mit einem anderen Premium-Konto, liegt es am Konto.\n"
                            + "3. In der offiziellen Spotify-App prüfen, ob der Song dort läuft."
                        : "Zum Abspielen braucht das Konto Spotify Premium.");
            }
            if (timeout)
            {
                footer = "Keine Antwort von Spotify — Verbindung prüfen";
                return "Spotify hat nicht rechtzeitig geantwortet, darum werden Songs ohne Ton übersprungen. Meist blockiert etwas im Netzwerk die Verbindung.\n\n"
                    + "Zum Prüfen:\n1. VPN, Tailscale mit Exit Node, AdGuard oder Pi-hole kurz ausschalten.\n"
                    + "2. Firewall: spotify_player.exe erlauben.\n3. Danach unten in der Liste auf \"Engine\" klicken.";
            }
            if (isExplicit)
            {
                footer = "Konto-Filter überspringt explizite Songs";
                return "Songs mit dem Hinweis \"Explicit\" sind in diesem Spotify-Konto gesperrt und werden darum übersprungen.\n\n"
                    + "Lösung: In der offiziellen Spotify-App unter Einstellungen die Wiedergabe expliziter Inhalte erlauben. Bei einem Family-Konto kann das der Inhaber festlegen.";
            }
            footer = "Audio-Fehler, Grund im Debug-Log";
            return "Songs lassen sich nicht laden und werden darum ohne Ton übersprungen.\n\n"
                + "Zum Prüfen:\n1. Internetverbindung, VPN und Werbeblocker (*.spotify.com zulassen).\n"
                + "2. Unten in der Liste auf \"Engine\" klicken und einen anderen Song versuchen.\n"
                + "3. Bleibt es so, steht der genaue Grund im Debug-Log.";
        }

        private void CheckBackendLogForAudioErrors(bool triggeredByRapidSkip)
        {
            if (!triggeredByRapidSkip && (DateTime.UtcNow - lastBackendLogCheckUtc).TotalSeconds < 6) return;
            lastBackendLogCheckUtc = DateTime.UtcNow;

            try
            {
                string logPath = GetLatestBackendLogPath();
                if (string.IsNullOrEmpty(logPath)) return;
                string[] tail = ReadTailLinesShared(logPath, 40);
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
                if (!triggeredByRapidSkip && symphoniaCount < 4 && string.IsNullOrEmpty(foundAudioErr)) return;

                if (!string.IsNullOrEmpty(detected) && detected != lastReportedBackendError)
                {
                    lastReportedBackendError = detected;
                    DebugLog("AUDIO DIAGNOSTIC DETECTED (rapidSkip=" + triggeredByRapidSkip + "): " + detected);
                }
                string footer;
                string keyHint = ExplainSkipping(tail, accountProduct, out footer);
                if (!string.IsNullOrEmpty(foundAudioErr)) footer = "Audio-Fehler, Grund im Debug-Log";

                SafeUi(delegate
                {
                    lblFooterStatus.Text = footer;
                    if (!audioErrorDialogShown)
                    {
                        audioErrorDialogShown = true;
                        string hint;
                        if (!string.IsNullOrEmpty(foundAudioErr))
                        {
                            hint = "Windows-Audiogerät konnte nicht initialisiert werden.\n\n"
                                + "Lösung:\n"
                                + "1. Windows Sound-Einstellungen -> Ausgabegerät -> Erweitert auf 16-Bit / 44100 Hz oder 48000 Hz stellen.\n"
                                + "2. Danach unten in der Liste auf \"Engine\" klicken.";
                        }
                        else
                        {
                            hint = keyHint;
                        }
                        hint += "\n\nDebug-Log jetzt öffnen? (später jederzeit über die drei Punkte)";
                        if (MessageBox.Show(hint, "Spotify Lite - Audio-Diagnose", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes) OpenDebugLog();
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

        private void ApiControlAsync(string method, string url, byte fallbackKey)
        {
            // Spotify is holding back requests and one press is already waiting: do not pile up more of them
            if (controlPending && DateTime.UtcNow < rateLimitUntilUtc) { ShowStatus("Spotify bremst kurz, gleich geht es weiter"); return; }
            controlPending = true;
            if (method == "POST") skippedBackUtc = url.EndsWith("/previous", StringComparison.Ordinal) ? DateTime.UtcNow : DateTime.MinValue;
            string uriBefore = currentTrackUri;
            bool playingBefore = isPlaying;
            Task.Run(delegate
            {
                try
                {
                    bool isPlay = url.IndexOf("/player/play", StringComparison.OrdinalIgnoreCase) >= 0;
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
                        AudioMixerHelper.SetAppVolume("spotify_player", volSlider.Value);
                    }

                    // Spotify reports the change a little late: ask again soon instead of showing the old song for seconds
                    controlPending = false;
                    if (skippedBackUtc != DateTime.MinValue) skippedBackUtc = DateTime.UtcNow;
                    int[] waits = new int[] { 220, 450, 700, 1000 };
                    for (int i = 0; i < waits.Length; i++)
                    {
                        System.Threading.Thread.Sleep(waits[i]);
                        if (currentTrackUri != uriBefore || isPlaying != playingBefore) break;
                        SafeUi(delegate { PollNowPlayingAsync(); });
                    }
                }
                catch (Exception ex)
                {
                    DebugLog("ApiControlAsync fallback media key (" + url + "): " + ex.Message);
                    SendMediaKey(fallbackKey);
                }
                finally { controlPending = false; }
            });
        }

        private void SeekToAsync(int positionMs)
        {
            Task.Run(delegate
            {
                try
                {
                    string devId = GetControlDeviceId();
                    string url = AppendQueryParam("https://api.spotify.com/v1/me/player/seek?position_ms=" + positionMs, "device_id", devId);
                    ApiRequestPatient("PUT", url, null);
                }
                catch (Exception ex)
                {
                    DebugLog("SeekToAsync failed: " + ex.Message);
                }
            });
        }

        private void ToggleShuffleAsync()
        {
            if (shuffleBlocked) { ShowStatus("Bei diesem Song nicht möglich"); return; }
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
                    SafeUi(delegate { isShuffle = btnShuffle.IsActive = !nextState; btnShuffle.Invalidate(); ShowStatus("Zufallswiedergabe nicht geändert"); });
                    DebugLog("ToggleShuffleAsync failed: " + ex.Message);
                }
            });
        }

        private void ToggleMute()
        {
            if (isMuted)
            {
                isMuted = false;
                volSlider.SetValue(lastNonMuteVol > 0.05f ? lastNonMuteVol : 0.7f);
                AudioMixerHelper.SetAppVolume("spotify_player", volSlider.Value);
                EnsureConnectVolumeAudibleAsync();
            }
            else
            {
                lastNonMuteVol = volSlider.Value > 0.05f ? volSlider.Value : 0.7f;
                isMuted = true;
                volSlider.SetValue(0f);
                AudioMixerHelper.SetAppVolume("spotify_player", 0f);
            }
            lastVolWrite = DateTime.UtcNow;
            btnMute.Glyph = isMuted ? "🔇" : (volSlider.Value < 0.45f ? "🔉" : "🔊");
            btnMute.Invalidate();
        }

        // Waits out a rate limit, unless something newer was started meanwhile (false)
        private bool StartPlayback(string url, string body, int gen)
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
                    if (code != 429 || waitMs > 15000 || attempt == 3) throw;
                    System.Threading.Thread.Sleep((int)Math.Max(0, waitMs) + 300);
                }
            }
        }

        private void PlayTrackAsync(MediaItem item)
        {
            lblFooterStatus.Text = "Starte: " + item.Title;
            skippedBackUtc = DateTime.MinValue;
            int playGen = ++autoplayGeneration; // a newer click makes this start obsolete
            lock (autoplayLock) { pendingAutoplay.Clear(); pendingAutoplaySeed = ""; }
            Task.Run(delegate
            {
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
                        contextBody = ser.Serialize(payload);
                    }

                    Dictionary<string, object> urisPayload = new Dictionary<string, object>();
                    urisPayload["uris"] = new string[] { item.Uri };
                    string urisBody = ser.Serialize(urisPayload);

                    string primaryBody = contextBody != null ? contextBody : urisBody;

                    // Target this PC so playback never hijacks a silent phone/TV, unless the user picked that device
                    string devId = GetStartDeviceId();
                    string playUrl = AppendQueryParam("https://api.spotify.com/v1/me/player/play", "device_id", devId);
                    DebugLog("PlayTrackAsync: uri=" + item.Uri + " | context=" + (item.ContextUri ?? "(none)") + " | device_id=" + (string.IsNullOrEmpty(devId) ? "(none)" : devId));

                    if (playGen != autoplayGeneration) return;
                    bool started = false;
                    try
                    {
                        started = StartPlayback(playUrl, primaryBody, playGen);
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
                                    started = StartPlayback(playUrl, urisBody, playGen);
                                }
                                else throw;
                            }
                        }
                        else if ((code == 400 || code == 403) && contextBody != null && !string.IsNullOrEmpty(item.Uri))
                        {
                            DebugLog("PlayTrackAsync context_uri returned HTTP " + code + " -> retrying with direct uris.");
                            started = StartPlayback(playUrl, urisBody, playGen);
                        }
                        else
                        {
                            throw;
                        }
                    }

                    if (!started) return; // something newer was started
                    if (!isMuted && volSlider.Value > 0.01f)
                    {
                        AudioMixerHelper.SetAppVolume("spotify_player", volSlider.Value);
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
                        if (!string.IsNullOrEmpty(item.Uri)) currentTrackUri = item.Uri;
                        isPlaying = true;
                        trackList.SetPlaybackState(currentTrackUri, isPlaying);
                        lblFooterStatus.Text = (isAutoplay && item.IsFromSearchOrLoose)
                            ? "Lade ähnliche Songs..."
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
                    string errTxt = code > 0 ? ("Spotify Fehler " + code) : "Fehler beim Starten";
                    if (code == 403 && details.IndexOf("PREMIUM", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        errTxt = "Spotify Premium erforderlich";
                    }
                    else if (code == 404)
                    {
                        errTxt = "Audio-Engine nicht verbunden (rechts neu starten)";
                    }
                    DebugLog("PlayTrackAsync failed: HTTP " + code + " - " + details);
                    SafeUi(delegate { lblFooterStatus.Text = errTxt; });
                }
                catch (Exception ex)
                {
                    DebugLog("PlayTrackAsync exception: " + ex.Message);
                    SafeUi(delegate { lblFooterStatus.Text = "Fehler beim Starten — siehe Debug-Log"; });
                }
            });
        }

        // Loads a paged list into the drawer: the first page appears at once, the rest is appended.
        // urls are alternatives for the same list; the next one is tried when Spotify refuses the first.
        private void LoadListAsync(string[] urls, int pageSize, int maxItems, string loadingHeader, string loadingText, bool showBack,
            Func<object, int, MediaItem> parse, Func<int, string> header, string emptyText, MediaItem fallbackItem, Action<List<MediaItem>> cache, bool sortPlaylists = false)
        {
            int gen = ++viewGeneration;
            listLoading = true;
            listGeneration = gen;
            showingRecentSearches = false;
            SetDrawerHeader(loadingHeader, showBack);
            trackList.ClearItems(loadingText);

            Task.Run(delegate
            {
                List<MediaItem> all = new List<MediaItem>();
                bool failed = false;
                bool refused = false; // Spotify does not hand out this list (as opposed to a temporary fault)
                for (int u = 0; u < urls.Length; u++)
                {
                    failed = false;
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
                            int count = all.Count;
                            SafeUi(delegate
                            {
                                if (gen != viewGeneration || sortPlaylists) return; // sorted lists appear once complete
                                if (offset == 0)
                                {
                                    PopulateList(page, header(count), showBack, loadingText);
                                }
                                else
                                {
                                    trackList.AppendItems(page);
                                    lblDrawerInfo.Text = header(count);
                                }
                            });
                            return gen == viewGeneration;
                        });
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
                    if (sortPlaylists && all.Count > 0)
                    {
                        SortPlaylists(all);
                        PopulateList(all, header(all.Count), showBack, "");
                    }
                    if (all.Count > 0)
                    {
                        lblDrawerInfo.Text = header(all.Count) + (failed ? " – nicht vollständig geladen" : "");
                    }
                    else if (refused && fallbackItem != null)
                    {
                        List<MediaItem> only = new List<MediaItem>();
                        only.Add(fallbackItem);
                        PopulateList(only, fallbackItem.Title, showBack, "");
                    }
                    else
                    {
                        PopulateList(all, header(0), showBack, failed ? "Fehler beim Laden — siehe Debug-Log" : emptyText);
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
            mi.Duration = total != "" ? total + " Titel" : "";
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
                "Lade Playlists...", "Lade Playlists...", false,
                delegate(object entry, int index)
                {
                    if (index == 0) LoadRecentlyPlayedPlaylists();
                    return ParsePlaylist(entry);
                },
                delegate(int n) { return "Deine Playlists (" + n + ")"; },
                "Keine Playlists gefunden", null,
                delegate(List<MediaItem> list) { NotePlaylistChanges(list); cachedPlaylists = list; playlistsLoadedUtc = DateTime.UtcNow; }, true);
        }

        private void LoadPlaylistTracksAsync(MediaItem playlist)
        {
            string baseUrl = "https://api.spotify.com/v1/playlists/" + Uri.EscapeDataString(playlist.PlaylistId);

            // Spotify does not list the songs of some playlists (e.g. its own mixes), but can still play them.
            MediaItem playWhole = new MediaItem();
            playWhole.Title = playlist.Title;
            playWhole.Subtitle = "Ganze Playlist abspielen (Titelliste nicht verfügbar)";
            playWhole.Uri = "";
            playWhole.ContextUri = playlist.ContextUri;
            playWhole.ImageUrl = playlist.ImageUrl;
            playWhole.Duration = "";

            LoadListAsync(new string[] { baseUrl + "/items", baseUrl + "/tracks" }, 100, 2000,
                "Lade " + playlist.Title + "...", "Lade Titel...", true,
                delegate(object entry, int index) { return ParseTrack(UnwrapTrack(entry), playlist.ContextUri, index); },
                delegate(int n) { return playlist.Title + " (" + n + " Titel)"; },
                "Diese Playlist ist leer", playWhole, null);
        }

        private void LoadLikedTracksAsync()
        {
            LoadListAsync(new string[] { "https://api.spotify.com/v1/me/tracks" }, 50, 2000,
                "Lade Lieblingssongs...", "Lade Lieblingssongs...", false,
                delegate(object entry, int index) { return ParseTrack(UnwrapTrack(entry), null, index); },
                delegate(int n) { return "Deine Lieblingssongs (" + n + ")"; },
                "Keine Lieblingssongs gefunden", null,
                delegate(List<MediaItem> list) { cachedLiked = list; likedLoadedUtc = DateTime.UtcNow; });
        }

        private void LoadRecentTracksAsync()
        {
            LoadListAsync(new string[] { "https://api.spotify.com/v1/me/player/recently-played" }, 30, 30,
                "Lade zuletzt gespielte Songs...", "Lade Verlauf...", false,
                delegate(object entry, int index) { return ParseTrack(UnwrapTrack(entry), null, index); },
                delegate(int n) { return "Zuletzt gespielt (" + n + ")"; },
                "Keine kürzlich gespielten Songs", null, null);
        }

        private void RunSearchAsync(string query)
        {
            if (string.IsNullOrEmpty(query)) return;
            AddRecentSearch(query);
            showingRecentSearches = false;
            activeTab = "search";
            cachedSearch = new List<MediaItem>();
            UpdateTabStyles();

            // Spotify now allows at most 10 results per request
            LoadListAsync(new string[] { "https://api.spotify.com/v1/search?type=track&q=" + Uri.EscapeDataString(query) }, 10, 30,
                "Suche nach \"" + query + "\"...", "Suche läuft...", false,
                delegate(object entry, int index) { return ParseTrack(entry as Dictionary<string, object>, null, index); },
                delegate(int n) { return "Suche: \"" + query + "\" (" + n + ")"; },
                "Keine Ergebnisse für \"" + query + "\"", null,
                delegate(List<MediaItem> list) { cachedSearch = list; });
        }

        private static bool IsSpotifyPlayerRunning()
        {
            Process[] procs = Process.GetProcessesByName("spotify_player");
            bool running = procs.Length > 0;
            for (int i = 0; i < procs.Length; i++) procs[i].Dispose();
            return running;
        }

        private void PollNowPlayingAsync()
        {
            if (loginInProgress) return;

            bool completeLogin = HasCompleteLogin();
            if (!completeLogin)
            {
                if (btnTerminal.Glyph != "Login")
                {
                    btnTerminal.Glyph = "Login";
                    btnTerminal.Invalidate();
                }
                if (backendOnline)
                {
                    backendOnline = false;
                    statusDot.Invalidate();
                }
                bool hasWebOnly = HasWebToken();
                if (hasWebOnly && !HasStreamingCredentials())
                {
                    lblArtist.Text = "Audio-Login fehlt • Klicke auf Login";
                    lblFooterStatus.Text = "Schritt 2/2 fehlt — Klicke auf Login";
                }
                else
                {
                    lblArtist.Text = "Nicht angemeldet • Klicke auf Login";
                    lblFooterStatus.Text = "Bitte zuerst bei Spotify anmelden";
                }
                return;
            }
            else if (btnTerminal.Glyph != "↻ Engine")
            {
                btnTerminal.Glyph = "↻ Engine";
                btnTerminal.Invalidate();
            }

            bool spRunning = IsSpotifyPlayerRunning();
            if (!spRunning && (DateTime.UtcNow - lastAutoRestartUtc).TotalSeconds > 30)
            {
                lastAutoRestartUtc = DateTime.UtcNow;
                DebugLog("Poll detected spotify_player.exe stopped unexpectedly -> auto-restarting backend.");
                EnsureHiddenBackendRunning();
                spRunning = IsSpotifyPlayerRunning();
            }

            if (spRunning != backendOnline)
            {
                backendOnline = spRunning;
                statusDot.Invalidate();
                lblFooterStatus.Text = spRunning ? ReadyText() : "Audio-Engine gestoppt (rechts starten)";
            }

            if ((DateTime.UtcNow - lastVolWrite).TotalSeconds > 2.5)
            {
                SyncBackendVolume();
            }

            CheckAccountTierAsync();

            if (pollInFlight || DateTime.UtcNow < rateLimitUntilUtc) return;
            pollInFlight = true;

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
                            if (!isPlaying) return;
                            isPlaying = false;
                            btnPlay.Glyph = "▶";
                            btnPlay.Invalidate();
                            trackList.SetPlaybackState(currentTrackUri, false);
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
                    Dictionary<string, object> actions = root.ContainsKey("actions") ? root["actions"] as Dictionary<string, object> : null;
                    Dictionary<string, object> forbidden = actions != null && actions.ContainsKey("disallows") ? actions["disallows"] as Dictionary<string, object> : null;
                    repeatBlocked = SafeStr(forbidden, "toggling_repeat_context") == "True";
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
                        && devName.IndexOf("Spotify Lite", StringComparison.OrdinalIgnoreCase) >= 0;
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

                    if ((isSpotifyLiteActiveNow || chosenDeviceId != "") && playing && repeat != "track" && uri == pendingAutoplaySeed && durMs - progMs < 25000)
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
                    if (!string.IsNullOrEmpty(artUrl) && artUrl != lastArtUrl)
                    {
                        try
                        {
                            using (WebClient wc = new WebClient())
                            {
                                byte[] data = wc.DownloadData(artUrl);
                                using (MemoryStream ms = new MemoryStream(data))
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
                            }
                            lastArtUrl = artUrl;
                        }
                        catch { }
                    }

                    if (uri != currentTrackUri) lock (autoplayLock) { userQueued.Remove(uri); }

                    SafeUi(delegate
                    {
                        bool songChanged = uri != currentTrackUri;
                        currentTrackUri = uri;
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

                        if (repeat != "") SetRepeatButton(repeat);
                        CheckSleepEndOfTrack(uri, durMs - progMs);

                        bool holdStatus = DateTime.UtcNow < statusHoldUntilUtc;
                        string t = string.IsNullOrEmpty(title) ? "Spotify Lite" : title;
                        string a = string.IsNullOrEmpty(artist) ? "spotify_player" : artist;
                        if (lblTrack.Text != t) lblTrack.Text = t;
                        if (lblArtist.Text != a && (isExpanded || !holdStatus)) lblArtist.Text = a;
                        lblTimeCur.Text = FormatMs(progMs);
                        lblTimeDur.Text = FormatMs(durMs);

                        if (!string.IsNullOrEmpty(devName) && !isSpotifyLiteActiveNow && playing && !holdStatus)
                        {
                            lblFooterStatus.Text = "Anderes Gerät: " + devName;
                        }

                        float pct = durMs > 0 ? Math.Min(1f, Math.Max(0f, (float)progMs / durMs)) : 0f;
                        SetProgress(pct);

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
                            trackList.SetPlaybackState(currentTrackUri, isPlaying);
                            if (songChanged && isExpanded && activeTab == "queue") LoadQueueAsync(true);
                        }
                    });

                    if (!string.IsNullOrEmpty(uri) && uri != likeCheckedUri) RefreshLikedState(uri);
                }
                catch { }
                finally
                {
                    pollInFlight = false;
                }
            });
        }

        private string FormatMs(int ms)
        {
            if (ms < 0) ms = 0;
            TimeSpan ts = TimeSpan.FromMilliseconds(ms);
            return string.Format("{0}:{1:00}", (int)ts.TotalMinutes, ts.Seconds);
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
                        ? "Autoplay: " + uris.Count + " ähnliche Songs folgen"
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
            if (!isExpanded) lblArtist.Text = text;
            shownStatus = text;
            if (statusTimer == null)
            {
                statusTimer = new Timer();
                statusTimer.Interval = 4000;
                statusTimer.Tick += delegate
                {
                    statusTimer.Stop();
                    if (lblFooterStatus.Text == shownStatus)
                    {
                        lblFooterStatus.Text = backendOnline ? ReadyText() : "Audio-Engine gestoppt (rechts starten)";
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
                    msg = code == 404 ? "Kein aktives Gerät. Starte zuerst einen Song."
                        : code == 403 ? "Spotify erlaubt das hier nicht"
                        : code == 429 ? "Spotify bremst gerade. Bitte gleich nochmal."
                        : "Hat nicht geklappt, siehe Debug-Log";
                }
                if (msg != null) SafeUi(delegate { ShowStatus(msg); });
            });
        }

        // Like ApiRequest, but waits out short rate limits. A 429 was not executed, so repeating writes is safe too.
        private string ApiRequestPatient(string method, string url, string jsonBody)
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
                    if (code != 429 || waitMs > 15000 || attempt == 3) throw;
                    System.Threading.Thread.Sleep((int)Math.Max(0, waitMs) + 300);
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

        private void SetLiked(string uri, string title, bool like)
        {
            if (string.IsNullOrEmpty(uri)) return;
            likeGeneration++;
            if (uri == currentTrackUri) SetHeart(like); // show it at once, take it back if Spotify refuses
            RunAction(like ? "Gespeichert: " + title : "Entfernt: " + title, delegate
            {
                try
                {
                    ApiRequestPatient(like ? "PUT" : "DELETE", LibraryUrl + "?uris=" + Uri.EscapeDataString(uri), null);
                }
                catch
                {
                    SafeUi(delegate { if (uri == currentTrackUri) SetHeart(!like); });
                    throw;
                }
                SafeUi(delegate
                {
                    likedLoadedUtc = DateTime.MinValue;
                    if (!like && activeTab == "liked") LoadLikedTracksAsync();
                });
            });
        }

        // --- Add to playlist ---
        // Shows the own playlists with their covers; a click adds the song and goes back to the view before
        private void ShowPlaylistPicker(string uri, string title)
        {
            if (string.IsNullOrEmpty(uri)) { ShowStatus("Es läuft gerade kein Song"); return; }
            pickUri = uri;
            pickTitle = title;
            if (activeTab != "pick")
            {
                pickFromTab = activeTab;
                pickFromBack = backShown;
                pickFromHeader = lblDrawerInfo.Text;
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

            string header = "Hinzufügen: " + title;
            if (cachedPlaylists.Count > 0 && userId != "" && IsFresh(playlistsLoadedUtc))
            {
                viewGeneration++;
                List<MediaItem> own = new List<MediaItem>();
                SortPlaylists(cachedPlaylists);
                for (int i = 0; i < cachedPlaylists.Count; i++)
                {
                    if (CanEditPlaylist(cachedPlaylists[i])) own.Add(cachedPlaylists[i]);
                }
                PopulateList(own, header, true, "Keine eigene Playlist gefunden");
                return;
            }

            List<MediaItem> every = new List<MediaItem>();
            LoadListAsync(new string[] { "https://api.spotify.com/v1/me/playlists" }, 50, 1000,
                header, "Lade Playlists...", true,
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
                "Keine eigene Playlist gefunden", null,
                delegate(List<MediaItem> own) { NotePlaylistChanges(every); cachedPlaylists = every; playlistsLoadedUtc = DateTime.UtcNow; }, true);
        }

        // Spotify allows changes to own and collaborative playlists only
        private bool CanEditPlaylist(MediaItem pl)
        {
            return pl.OwnerId == userId || pl.IsCollaborative;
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
                PopulateList(cachedPlaylists, "Deine Playlists (" + cachedPlaylists.Count + ")", false, "Keine Playlists gefunden");
                UpdateTabStyles();
                return;
            }
            viewGeneration++;
            activeTab = pickFromTab;
            UpdateTabStyles();
            PopulateList(pickFromItems, pickFromHeader, pickFromBack, "");
            trackList.ScrollTo(pickFromScroll);
            pickFromItems = null;
        }

        private void AddToPlaylist(MediaItem pl, string uri)
        {
            RunAction("Zu \"" + pl.Title + "\" hinzugefügt", delegate
            {
                Dictionary<string, object> body = new Dictionary<string, object>();
                body["uris"] = new string[] { uri };
                string answer = ApiRequestPatient("POST", "https://api.spotify.com/v1/playlists/" + Uri.EscapeDataString(pl.PlaylistId) + "/items", NewSerializer().Serialize(body));
                string snapshot = answer == "" ? "" : SafeStr(NewSerializer().Deserialize<Dictionary<string, object>>(answer), "snapshot_id");
                MarkPlaylistUsed(pl.ContextUri, DateTime.UtcNow, snapshot);
                playlistsLoadedUtc = DateTime.MinValue; // song count changed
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
                File.WriteAllLines(playlistUsagePath, lines.ToArray(), Encoding.UTF8);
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
            RunAction("Als Nächstes: " + item.Title, delegate
            {
                ApiRequestPatient("POST", AppendQueryParam("https://api.spotify.com/v1/me/player/queue?uri=" + Uri.EscapeDataString(item.Uri), "device_id", GetControlDeviceId()), null);
                lock (autoplayLock) { userQueued.Add(item.Uri); }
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
                SetDrawerHeader("Lade Warteschlange...", false);
                trackList.ClearItems("Lade Warteschlange...");
            }
            Task.Run(delegate
            {
                List<MediaItem> list = new List<MediaItem>();
                bool failed = false;
                try
                {
                    // Spotify lists a newly queued song only after a moment
                    double sinceAddMs = (DateTime.UtcNow - lastQueueAddUtc).TotalMilliseconds;
                    if (sinceAddMs < 2000) System.Threading.Thread.Sleep(2000 - (int)Math.Max(0, sinceAddMs));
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
                }                catch (Exception ex)
                {
                    failed = true;
                    DebugLog("LoadQueueAsync failed: " + ex.Message);
                }
                SafeUi(delegate
                {
                    if (gen != viewGeneration || (failed && quiet)) return;
                    PopulateList(list, "Als Nächstes (" + list.Count + ")", false,
                        failed ? "Fehler beim Laden, siehe Debug-Log" : "Die Warteschlange ist leer");
                });
            });
        }

        // --- Repeat ---
        private void SetRepeatButton(string mode)
        {
            if (repeatMode == mode) return;
            repeatMode = mode;
            btnRepeat.Glyph = mode == "track" ? "🔂" : "🔁";
            btnRepeat.IsActive = mode != "off";
            btnRepeat.Invalidate();
        }

        private void ToggleRepeat()
        {
            if (repeatBlocked) { ShowStatus("Bei diesem Song nicht möglich"); return; }
            string before = repeatMode;
            string next = repeatMode == "off" ? "context" : (repeatMode == "context" ? "track" : "off");
            SetRepeatButton(next);
            RunAction(next == "off" ? "Wiederholen aus" : (next == "track" ? "Song wird wiederholt" : "Alles wird wiederholt"), delegate
            {
                try
                {
                    ApiRequestPatient("PUT", AppendQueryParam("https://api.spotify.com/v1/me/player/repeat?state=" + next, "device_id", GetControlDeviceId()), null);
                }
                catch
                {
                    SafeUi(delegate { SetRepeatButton(before); });
                    throw;
                }
            });
        }

        // --- Playback device ---
        private void ShowDeviceMenu()
        {
            Point at = Cursor.Position;
            RunAction(null, delegate
            {
                Dictionary<string, object> root = NewSerializer().Deserialize<Dictionary<string, object>>(ApiRequestPatient("GET", "https://api.spotify.com/v1/me/player/devices", null));
                IList devs = root != null && root.ContainsKey("devices") ? root["devices"] as IList : null;
                SafeUi(delegate
                {
                    ContextMenuStrip m = NewMenu(true);
                    bool foundLite = false;
                    for (int i = 0; devs != null && i < devs.Count; i++)
                    {
                        Dictionary<string, object> d = devs[i] as Dictionary<string, object>;
                        string id = SafeStr(d, "id");
                        string name = SafeStr(d, "name");
                        bool lite = name.IndexOf("Spotify Lite", StringComparison.OrdinalIgnoreCase) >= 0;
                        foundLite |= lite;
                        ToolStripMenuItem mi = new ToolStripMenuItem(lite ? "Dieser PC (Spotify Lite)" : MenuText(name));
                        mi.Checked = SafeStr(d, "is_active") == "True";
                        mi.Enabled = id != "" && SafeStr(d, "is_restricted") != "True";
                        mi.Click += delegate { SwitchDevice(id, name, lite); };
                        m.Items.Add(mi);
                    }
                    if (!foundLite) m.Items.Add("Dieser PC: Audio-Engine starten", null, delegate { RestartHiddenBackend(); });
                    m.Show(at);
                });
            });
        }

        private void SwitchDevice(string id, string name, bool lite)
        {
            bool play = isPlaying;
            chosenDeviceId = lite ? "" : id;
            chosenDeviceUtc = DateTime.UtcNow;
            RunAction("Wiedergabe auf: " + name, delegate
            {
                Dictionary<string, object> body = new Dictionary<string, object>();
                body["device_ids"] = new string[] { id };
                body["play"] = play;
                ApiRequestPatient("PUT", "https://api.spotify.com/v1/me/player", NewSerializer().Serialize(body));
                lock (deviceLock) { cachedSpotifyLiteActive = lite; }
                otherDevicePlaying = play && !lite;
                System.Threading.Thread.Sleep(600);
                SafeUi(delegate { PollNowPlayingAsync(); });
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
            ShowStatus(endOfTrack ? "Stoppt am Ende dieses Songs"
                : (minutes > 0 ? "Sleep-Timer: noch " + minutes + " Minuten" : "Sleep-Timer aus"));
        }

        private void PauseForSleep()
        {
            sleepGeneration++;
            sleepAtUtc = DateTime.MaxValue;
            sleepEndOfTrack = false;
            if (!isPlaying) return;
            // No media key fallback here: the key toggles and could start the music again
            RunAction("Sleep-Timer: Musik gestoppt", delegate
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
            if (remainingMs > 9000) return;
            int gen = ++sleepGeneration;
            Task.Run(delegate
            {
                System.Threading.Thread.Sleep(Math.Max(0, remainingMs - 700));
                SafeUi(delegate { if (gen == sleepGeneration) PauseForSleep(); });
            });
        }

        // --- Size ---
        private static int S(int v) { return GdiHelpers.S(v); }

        private Font[] CurrentFonts()
        {
            return new Font[] { fontTrack, fontArtist, fontTime, fontSearch, fontPlaceholder, fontTab, fontBtnSmall, fontBtnBold, fontDrawerInfo, fontFooter };
        }

        private void CreateFonts()
        {
            float f = GdiHelpers.UiScale;
            fontTrack = new Font("Segoe UI Semibold", 10.2f * f, FontStyle.Bold);
            fontArtist = new Font("Segoe UI", 8.6f * f, FontStyle.Regular);
            fontTime = new Font("Consolas", 7.6f * f, FontStyle.Regular);
            fontSearch = new Font("Segoe UI", 9.4f * f, FontStyle.Regular);
            fontPlaceholder = new Font("Segoe UI", 9.1f * f, FontStyle.Regular);
            fontTab = new Font("Segoe UI Semibold", 8.4f * f, FontStyle.Bold);
            fontBtnSmall = new Font("Segoe UI Semibold", 7.9f * f, FontStyle.Bold);
            fontBtnBold = new Font("Segoe UI Semibold", 8.5f * f, FontStyle.Bold);
            fontDrawerInfo = new Font("Segoe UI Semibold", 8.4f * f, FontStyle.Regular);
            fontFooter = new Font("Segoe UI", 8.0f * f, FontStyle.Regular);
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
            ShowFullView();
            if (drawerMoving) { drawerOpen = isExpanded ? 1f : 0f; EndDrawerMove(); }
            Font[] old = CurrentFonts();
            GdiHelpers.UiScale = scale;
            CreateFonts();
            Font[] fresh = CurrentFonts();

            int headerY = this.Top + headerPanel.Top;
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
            trackList.ApplyScale();
            LayoutDrawer();
            this.Top = headerY; // the loop above has put the header back to the top
            drawerUp = isExpanded && ShouldOpenUp();
            SetDrawerRoom(isExpanded);
            this.ResumeLayout(true);
            for (int i = 0; i < old.Length; i++) old[i].Dispose();

            Rectangle wa = Screen.FromControl(this).WorkingArea;
            this.Location = new Point(
                Math.Max(wa.Left, Math.Min(this.Left, wa.Right - this.Width)),
                Math.Max(wa.Top, Math.Min(this.Top, wa.Bottom - this.Height)));
            ApplyRoundedRegion();
            UpdateArrow();
            this.Invalidate(true);
        }

        // --- Global hotkeys ---
        private string HotkeyText(int action)
        {
            int packed = hotkeys[action];
            if (packed == 0) return "";
            Keys key = (Keys)(packed & 0xFFFF);
            int mod = packed >> 16;
            string name = key >= Keys.D0 && key <= Keys.D9 ? ((char)key).ToString() : key.ToString();
            return ((mod & 2) != 0 ? "Strg+" : "") + ((mod & 1) != 0 ? "Alt+" : "") + ((mod & 4) != 0 ? "Umschalt+" : "") + name;
        }

        private string ReadyText()
        {
            return "Spotify Lite aktiv" + (hotkeys[0] != 0 ? "  •  " + HotkeyText(0) : "");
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
            AudioMixerHelper.SetAppVolume("spotify_player", v);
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
                using (Form dlg = new Form())
                {
                    dlg.Text = "Spotify Lite - Tastenkürzel";
                    dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                    dlg.MaximizeBox = false;
                    dlg.MinimizeBox = false;
                    dlg.TopMost = true;
                    dlg.StartPosition = FormStartPosition.CenterScreen;
                    dlg.BackColor = bgMain;
                    dlg.ForeColor = textPrimary;
                    dlg.ClientSize = new Size(380, 96 + HotkeyNames.Length * 32);

                    Label hint = new Label();
                    hint.Text = "Feld anklicken und Tasten drücken. Entf löscht das Kürzel.";
                    hint.SetBounds(16, 12, 350, 20);
                    dlg.Controls.Add(hint);

                    TextBox[] boxes = new TextBox[HotkeyNames.Length];
                    for (int i = 0; i < HotkeyNames.Length; i++)
                    {
                        int index = i;
                        Label l = new Label();
                        l.Text = HotkeyNames[i];
                        l.SetBounds(16, 43 + i * 32, 180, 20);
                        TextBox t = new TextBox();
                        t.ReadOnly = true;
                        t.ShortcutsEnabled = false;
                        t.BackColor = bgInput;
                        t.ForeColor = textPrimary;
                        t.SetBounds(200, 40 + i * 32, 164, 24);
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
                                if (!e.Control && !e.Alt && !alone) { t.Text = "Bitte mit Strg oder Alt"; edited[index] = 0; return; }
                                packed = (((e.Alt ? 1 : 0) | (e.Control ? 2 : 0) | (e.Shift ? 4 : 0)) << 16) | (int)k;
                            }
                            for (int j = 0; j < edited.Length; j++)
                            {
                                if (packed != 0 && j != index && edited[j] == packed) { edited[j] = 0; boxes[j].Text = ""; }
                            }
                            edited[index] = packed;
                            int[] keep = hotkeys;
                            hotkeys = edited;
                            t.Text = HotkeyText(index);
                            hotkeys = keep;
                        };
                        boxes[i] = t;
                        dlg.Controls.Add(l);
                        dlg.Controls.Add(t);
                    }

                    Button ok = new Button();
                    ok.Text = "Speichern";
                    ok.DialogResult = DialogResult.OK;
                    ok.SetBounds(180, dlg.ClientSize.Height - 42, 88, 28);
                    Button cancel = new Button();
                    cancel.Text = "Abbrechen";
                    cancel.DialogResult = DialogResult.Cancel;
                    cancel.SetBounds(276, dlg.ClientSize.Height - 42, 88, 28);
                    ok.FlatStyle = FlatStyle.Flat;
                    cancel.FlatStyle = FlatStyle.Flat;
                    dlg.Controls.Add(ok);
                    dlg.Controls.Add(cancel);
                    dlg.CancelButton = cancel;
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
                    MessageBox.Show("Diese Kürzel benutzt schon ein anderes Programm:\n" + failed, "Spotify Lite", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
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
                return k != null && string.Equals(k.GetValue("SpotifyLite") as string, AutostartCommand(), StringComparison.OrdinalIgnoreCase);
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
                ShowStatus(on ? "Startet ab jetzt unsichtbar mit Windows" : "Startet nicht mehr mit Windows");
            }
            catch (Exception ex)
            {
                DebugLog("Autostart: " + ex.Message);
                ShowStatus("Autostart liess sich nicht ändern");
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
            try
            {
                string path = BackendConfigPath();
                string text = File.ReadAllText(path);
                string line = "normalization = " + (on ? "true" : "false");
                Regex existing = new Regex(@"(?m)^[ \t]*normalization[ \t]*=[ \t]*\w+");
                string changed = existing.IsMatch(text) ? existing.Replace(text, line, 1)
                    : new Regex(@"(?m)^\[device\][ \t]*").Replace(text, "[device]\n" + line, 1);
                if (changed == text) { ShowStatus("Einstellung nicht gefunden"); return; }
                File.WriteAllText(path, changed, new UTF8Encoding(false));
                RestartHiddenBackend(); // the engine reads the setting only at start
            }
            catch (Exception ex)
            {
                DebugLog("SetNormalization: " + ex.Message);
                ShowStatus("Einstellung liess sich nicht ändern");
            }
        }

        // --- Menus ---
        private static string MenuText(string s) { return (s ?? "").Replace("&", "&&"); }

        private static int openMenus = 0;

        private static ContextMenuStrip NewMenu(bool disposeOnClose)
        {
            ContextMenuStrip m = new ContextMenuStrip();
            m.Renderer = new DarkMenuRenderer();
            m.BackColor = Color.FromArgb(24, 27, 26);
            m.Opened += delegate { openMenus++; };
            m.Closed += delegate { openMenus--; };
            if (disposeOnClose)
            {
                // The click handler runs after Closed, so dispose a moment later
                m.Closed += delegate { try { m.BeginInvoke((Action)delegate { m.Dispose(); }); } catch { } };
            }
            return m;
        }

        private static ToolStripMenuItem AddSubMenu(ContextMenuStrip m, string text)
        {
            ToolStripMenuItem sub = new ToolStripMenuItem(text);
            sub.DropDown.Renderer = m.Renderer;
            m.Items.Add(sub);
            return sub;
        }

        private void TrackList_ContextRequested(object sender, TrackClickEventArgs e)
        {
            MediaItem item = e.Item;
            if (item == null || item.IsRecentSearch || activeTab == "pick") return;
            ContextMenuStrip m = NewMenu(true);
            if (item.IsPlaylist || string.IsNullOrEmpty(item.Uri))
            {
                MediaItem whole = new MediaItem();
                whole.Title = item.Title;
                whole.Uri = "";
                whole.ContextUri = item.ContextUri;
                m.Items.Add("Playlist abspielen", null, delegate { PlayTrackAsync(whole); });
            }
            else
            {
                m.Items.Add("Abspielen", null, delegate { TrackList_ItemActivated(sender, e); });
                m.Items.Add("Als Nächstes abspielen", null, delegate { AddToQueue(item); });
                m.Items.Add("Zu Playlist hinzufügen...", null, delegate { ShowPlaylistPicker(item.Uri, item.Title); });
                bool isLiked = activeTab == "liked" || (item.Uri == currentTrackUri && currentLiked);
                m.Items.Add(isLiked ? "Aus Lieblingssongs entfernen" : "Zu Lieblingssongs hinzufügen", null, delegate { SetLiked(item.Uri, item.Title, !isLiked); });
            }
            m.Show(Cursor.Position);
        }

        private void BuildTray()
        {
            // Menu of the button in the overlay: settings only, everything else has its own button
            mainMenu = NewMenu(false);
            ContextMenuStrip menu = mainMenu;
            ToolStripMenuItem size = AddSubMenu(menu, "Grösse");
            string[] sizeNames = new string[] { "Klein", "Normal", "Gross" };
            for (int i = 0; i < sizeNames.Length; i++)
            {
                float scale = UiSizes[i];
                size.DropDownItems.Add(sizeNames[i], null, delegate { ApplyUiSize(scale); SaveSettings(); });
            }
            menu.Items.Add("Tastenkürzel...", null, delegate { ShowHotkeyDialog(); });
            ToolStripMenuItem autostart = new ToolStripMenuItem("Mit Windows starten");
            autostart.Click += delegate { SetAutostart(!IsAutostartOn()); };
            menu.Items.Add(autostart);
            ToolStripMenuItem small = new ToolStripMenuItem("Verkleinern ohne Maus");
            small.Click += delegate
            {
                autoMini = !autoMini;
                SaveSettings();
                ShowFullView();
            };
            menu.Items.Add(small);
            menuDynamicColors = new ToolStripMenuItem("Album-Farben (Dynamisch)");
            menuDynamicColors.Checked = dynamicAlbumTheme;
            menuDynamicColors.CheckOnClick = true;
            menuDynamicColors.CheckedChanged += delegate
            {
                dynamicAlbumTheme = menuDynamicColors.Checked;
                SaveSettings();
                StartSongTransition(dynamicAlbumTheme ? lastExtractedAccent : accentGreen);
            };
            menu.Items.Add(menuDynamicColors);
            ToolStripMenuItem loudness = new ToolStripMenuItem("Lautstärke der Songs angleichen");
            loudness.Click += delegate { SetNormalization(!IsNormalizationOn()); };
            menu.Items.Add(loudness);
            menu.Items.Add("-");
            menu.Items.Add("Bei Spotify anmelden / Konto wechseln", null, delegate { SwitchAccountAndLogin(); });
            menu.Items.Add("Nach Updates suchen (v" + AppVersion + ")", null, delegate { CheckForUpdatesAsync(true); });
            menu.Items.Add("Debug-Log öffnen", null, delegate { OpenDebugLog(); });
            menu.Items.Add("-");
            EventHandler exit = delegate
            {
                allowExit = true;
                trayIcon.Visible = false;
                Application.Exit();
            };
            menu.Items.Add("Beenden", null, exit);
            menu.Opening += delegate
            {
                for (int i = 0; i < UiSizes.Length; i++) ((ToolStripMenuItem)size.DropDownItems[i]).Checked = UiSizes[i] == GdiHelpers.UiScale;
                autostart.Checked = IsAutostartOn();
                small.Checked = autoMini;
                loudness.Checked = IsNormalizationOn();
            };

            // Menu of the symbol next to the clock
            ContextMenuStrip tray = NewMenu(false);
            ToolStripItem show = tray.Items.Add("", null, delegate { ToggleVisibility(); });
            ToolStripMenuItem sleep = AddSubMenu(tray, "Sleep-Timer");
            int[] minutes = new int[] { 15, 30, 45, 60, 90 };
            for (int i = 0; i < minutes.Length; i++)
            {
                int min = minutes[i];
                sleep.DropDownItems.Add(min + " Minuten", null, delegate { SetSleepTimer(min, false); });
            }
            ToolStripMenuItem sleepEnd = new ToolStripMenuItem("Am Ende des Songs", null, delegate { SetSleepTimer(0, true); });
            ToolStripMenuItem sleepOff = new ToolStripMenuItem("Aus", null, delegate { SetSleepTimer(0, false); });
            sleep.DropDownItems.Add(sleepEnd);
            sleep.DropDownItems.Add(sleepOff);

            tray.Items.Add("-");
            tray.Items.Add("Audio-Engine neu starten", null, delegate { RestartHiddenBackend(); });
            tray.Items.Add("Debug-Log öffnen", null, delegate { OpenDebugLog(); });
            tray.Items.Add("-");
            tray.Items.Add("Beenden", null, exit);
            tray.Opening += delegate
            {
                show.Text = "Overlay zeigen / verstecken" + (hotkeys[0] != 0 ? " (" + HotkeyText(0) + ")" : "");
                bool timed = sleepAtUtc != DateTime.MaxValue;
                sleep.Text = timed ? "Sleep-Timer (noch " + Math.Max(1, (int)Math.Ceiling((sleepAtUtc - DateTime.UtcNow).TotalMinutes)) + " Min.)" : "Sleep-Timer";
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

                    if (string.IsNullOrEmpty(json)) throw new Exception("Leere Antwort vom Update-Server.");

                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(json);
                    string remoteVersion = SafeStr(dict, "version");
                    string zipUrl = SafeStr(dict, "zip_url");
                    string notes = SafeStr(dict, "notes");
                    string sha256 = SafeStr(dict, "sha256");

                    if (CompareVersions(remoteVersion, AppVersion) > 0 && !string.IsNullOrEmpty(zipUrl))
                    {
                        DebugLog("Update available: v" + remoteVersion + " (current v" + AppVersion + ")");
                        SafeUi(delegate
                        {
                            string msg = "Eine neue Version von Spotify Lite ist verfügbar!\n\n"
                                + "Installiert: v" + AppVersion + "\n"
                                + "Neu:        v" + remoteVersion;
                            if (!string.IsNullOrEmpty(notes)) msg += "\n\nNeuerungen:\n" + notes;
                            msg += "\n\nMöchtest du das Update jetzt automatisch von GitHub installieren?";

                            DialogResult dr = MessageBox.Show(msg, "Spotify Lite - Update verfügbar", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                            if (dr == DialogResult.Yes)
                            {
                                DownloadAndApplyUpdateAsync(zipUrl, remoteVersion, sha256);
                            }
                        });
                    }
                    else if (manualCheck)
                    {
                        SafeUi(delegate
                        {
                            MessageBox.Show(
                                "Du nutzt bereits die neueste Version von Spotify Lite (v" + AppVersion + ").",
                                "Spotify Lite - Aktuell",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Information);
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
                            MessageBox.Show(
                                "Update-Prüfung fehlgeschlagen:\n" + ex.Message,
                                "Spotify Lite - Update",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Warning);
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
        private void DownloadAndApplyUpdateAsync(string zipUrl, string newVersion, string expectedSha256)
        {
            if (updateInProgress) return;
            updateInProgress = true;
            SafeUi(delegate { lblFooterStatus.Text = "Lade Update v" + newVersion + "..."; });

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
                        throw new Exception("Unerwartete Download-Adresse.");
                    }

                    if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
                    Directory.CreateDirectory(tempDir);

                    using (WebClient wc = new WebClient())
                    {
                        wc.Headers.Add("User-Agent", "SpotifyLite/" + AppVersion);
                        wc.DownloadFile(zipUrl, zipPath);
                    }

                    if (!string.Equals(Sha256OfFile(zipPath), expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        throw new Exception("Die Datei ist unvollständig oder noch nicht überall verfügbar (Prüfsumme stimmt nicht). Bitte in ein paar Minuten nochmals versuchen.");
                    }

                    ZipFile.ExtractToDirectory(zipPath, extractDir);
                    string newApp = Path.Combine(extractDir, "Spotify Lite", "app");
                    if (!File.Exists(Path.Combine(newApp, "SpotifyOverlay.exe")))
                    {
                        throw new Exception("Das Update-Paket enthält keine SpotifyOverlay.exe.");
                    }

                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("@echo off");
                    sb.AppendLine("chcp 65001 >nul");
                    sb.AppendLine("setlocal");
                    sb.AppendLine("cd /d \"%TEMP%\"");
                    sb.AppendLine("set \"NEWAPP=" + newApp + "\"");
                    sb.AppendLine("set \"DEST=" + appDir + "\"");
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
                    sb.AppendLine("endlocal & rd /s /q \"" + tempDir + "\" >nul 2>&1");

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
                            lblFooterStatus.Text = "Update fehlgeschlagen";
                            return;
                        }

                        allowExit = true;
                        if (trayIcon != null) trayIcon.Visible = false;
                        Application.Exit();
                    });
                }
                catch (Exception ex)
                {
                    updateInProgress = false;
                    DebugLog("Update failed: " + ex.Message);
                    SafeUi(delegate
                    {
                        lblFooterStatus.Text = "Update fehlgeschlagen";
                        MessageBox.Show(
                            "Das Update konnte nicht installiert werden. Deine bisherige Version läuft weiter.\n\n" + ex.Message,
                            "Spotify Lite - Update Fehler",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Error);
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
                ReleaseCapture();
                SendMessage(this.Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
            }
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
                        lblArtist.Text = "1/2: Im Browser anmelden";
                        lblFooterStatus.Text = "Schritt 1/2: Spotify-Login im Browser bestätigen...";
                    });
                }
                catch
                {
                    SafeUi(delegate
                    {
                        try { Clipboard.SetText(authUrl); } catch { }
                        MessageBox.Show(
                            "Der Browser konnte nicht automatisch geöffnet werden.\nDer Login-Link wurde in die Zwischenablage kopiert — einfach im Browser einfügen:\n\n" + authUrl,
                            "Spotify Lite Login (Schritt 1/2)",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information);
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
                                errMsg = "Spotify-Login abgebrochen (" + qParams["error"] + ").";
                                WriteHttpHtmlResponse(
                                    ns,
                                    "200 OK",
                                    "<!DOCTYPE html><html><head><meta charset='utf-8'><title>Spotify Lite</title></head>"
                                    + "<body style='background:#101111;color:#f4f6f5;font-family:Segoe UI,sans-serif;text-align:center;padding:48px;'>"
                                    + "<h2>Login abgebrochen</h2><p>Du kannst dieses Fenster schließen und es in Spotify Lite erneut versuchen.</p></body></html>");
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
                                "<!DOCTYPE html><html><head><meta charset='utf-8'><title>Spotify Lite - Schritt 1/2</title></head>"
                                + "<body style='background:#101111;color:#f4f6f5;font-family:Segoe UI,sans-serif;text-align:center;padding:48px;'>"
                                + "<h2 style='color:#1db954;'>Schritt 1/2 erfolgreich!</h2>"
                                + "<p>Spotify Lite öffnet jetzt automatisch <strong>Schritt 2/2</strong> (Audio-Verbindung).<br>Du kannst diesen Tab schließen.</p></body></html>");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                errMsg = "Lokaler Login-Port 8989 konnte nicht geöffnet werden: " + ex.Message;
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
                errMsg = "Zeitüberschreitung beim Spotify-Login (Schritt 1/2).";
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
                    errMsg = "Spotify hat kein gültiges Token zurückgegeben.";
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
                File.WriteAllText(tokenPath, ser.Serialize(tokenObj), new UTF8Encoding(false));
                loginExpired = false;
                return true;
            }
            catch (Exception ex)
            {
                errMsg = "Token-Austausch fehlgeschlagen: " + ex.Message;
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
                lblArtist.Text = "2/2: Im Browser bestätigen";
                lblFooterStatus.Text = "Schritt 2/2: Audio-Engine im Browser bestätigen...";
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
                        lblArtist.Text = "2/2: Im Browser bestätigen";
                        lblFooterStatus.Text = "Schritt 2/2: Audio-Engine im Browser bestätigen...";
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
                            return HasStreamingCredentials();
                        }

                        System.Threading.Thread.Sleep(250);
                    }

                    if (!proc.HasExited)
                    {
                        try { proc.Kill(); } catch { }
                    }
                    errMsg = "Zeitüberschreitung beim Audio-Login (Schritt 2/2).";
                    return HasStreamingCredentials();
                }
            }
            catch (Exception ex)
            {
                errMsg = "Audio-Login konnte nicht gestartet werden: " + ex.Message;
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
                lblFooterStatus.Text = "Login wird neu gestartet...";
                return;
            }
            string exe = ResolveSpotifyPlayerExe();
            if (!File.Exists(exe))
            {
                MessageBox.Show(
                    "spotify_player.exe wurde nicht gefunden.\nBitte entpacke die komplette ZIP-Datei und starte Start_und_Installieren.bat.",
                    "Spotify Lite",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }

            StopBackend();
            DebugLog("StartInteractiveLogin invoked (exe=" + exe + ").");
            loginInProgress = true;
            loginCancelRequested = false;
            accountTierChecked = false;
            nonPremiumWarned = false;
            audioErrorDialogShown = false;
            lblTrack.Text = "Spotify Lite";
            lblArtist.Text = "Öffne Browser für Spotify-Login...";
            lblFooterStatus.Text = "Warte auf Spotify-Login...";
            btnTerminal.Glyph = "Login...";
            btnTerminal.Invalidate();

            Task.Run(delegate
            {
                int exitCode = 0;
                string errMsg = "";
                bool phase1Ok = HasWebApiTokenInActiveCache();
                bool phase2Ok = false;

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

                if (phase1Ok)
                {
                    DebugLog("Login Phase 2 (streaming credentials) starting...");
                    phase2Ok = RunStreamingCredentialsLogin(exe, out exitCode, out errMsg);
                    DebugLog("Login Phase 2 result: ok=" + phase2Ok + " | exitCode=" + exitCode + (string.IsNullOrEmpty(errMsg) ? "" : (" | err=" + errMsg)));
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
                    showAccountDialog = false;
                    bool ok = HasCompleteLogin();

                    if (exitCode == -1073741515) // 0xC0000135: missing VC++ runtime DLL
                    {
                        MessageBox.Show(
                            "Für Spotify Lite fehlt eine Windows-Systemkomponente (Microsoft Visual C++ Redistributable x64).\n\nBitte installiere sie kurz unter:\nhttps://aka.ms/vs/17/release/vc_redist.x64.exe",
                            "Spotify Lite - Komponente fehlt",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Error);
                    }
                    else if (!ok && !string.IsNullOrEmpty(errMsg))
                    {
                        MessageBox.Show(
                            errMsg,
                            "Spotify Lite Login",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Warning);
                    }

                    if (ok && phase2Ok)
                    {
                        btnTerminal.Glyph = "↻ Engine";
                        btnTerminal.Invalidate();
                        EnsureHiddenBackendRunning();
                        cachedPlaylists.Clear();
                        if (isExpanded && activeTab == "playlists") LoadPlaylistsAsync();
                        PollNowPlayingAsync();
                    }
                    else
                    {
                        btnTerminal.Glyph = "Login";
                        btnTerminal.Invalidate();
                        if (HasWebApiTokenInActiveCache() && !HasStreamingCredentials())
                        {
                            lblArtist.Text = "Audio-Login fehlt • Klicke auf Login";
                            lblFooterStatus.Text = "Schritt 2/2 nicht abgeschlossen";
                        }
                        else
                        {
                            lblArtist.Text = "Nicht angemeldet • Klicke auf Login";
                            lblFooterStatus.Text = "Login nicht abgeschlossen";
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
            StopBackend();
            try
            {
                string cacheDir = GetActiveCacheDir();
                string tok = Path.Combine(cacheDir, TokenFileName);
                string creds = Path.Combine(cacheDir, "credentials.json");
                if (File.Exists(tok)) File.Delete(tok);
                if (File.Exists(creds)) File.Delete(creds);
            }
            catch { }

            cachedPlaylists.Clear();
            cachedLiked.Clear();
            cachedSearch.Clear();
            StartInteractiveLogin();
        }

        private void EnsureHiddenBackendRunning()
        {
            if (IsSpotifyPlayerRunning()) return;
            if (!HasCompleteLogin())
            {
                backendOnline = false;
                statusDot.Invalidate();
                lblTrack.Text = "Spotify Lite";
                bool hasWebOnly = HasWebToken();
                if (hasWebOnly && !HasStreamingCredentials())
                {
                    lblArtist.Text = "Audio-Login fehlt • Klicke auf Login";
                    lblFooterStatus.Text = "Schritt 2/2 fehlt — Klicke auf Login";
                }
                else
                {
                    lblArtist.Text = "Nicht angemeldet • Klicke auf Login";
                    lblFooterStatus.Text = "Bitte zuerst bei Spotify anmelden";
                }
                btnTerminal.Glyph = "Login";
                btnTerminal.Invalidate();
                return;
            }
            try
            {
                string exe = ResolveSpotifyPlayerExe();
                if (!File.Exists(exe))
                {
                    DebugLog("EnsureHiddenBackendRunning: spotify_player.exe missing at " + exe);
                    lblFooterStatus.Text = "spotify_player.exe fehlt";
                    return;
                }
                string cliArgs = GetBackendCliArgs();
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.Arguments = cliArgs;
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.CreateNoWindow = true;
                psi.UseShellExecute = true;
                Process startedProc = Process.Start(psi);
                int startedPid = startedProc != null ? startedProc.Id : -1;
                DebugLog("EnsureHiddenBackendRunning: launched spotify_player.exe (PID=" + startedPid + ") args=" + cliArgs);
                startedBackendMyself = true;
                backendOnline = true;
                lock (deviceLock)
                {
                    cachedSpotifyLiteDeviceId = "";
                    cachedSpotifyLiteActive = false;
                    lastDeviceQueryUtc = DateTime.MinValue;
                }
                btnTerminal.Glyph = "↻ Engine";
                btnTerminal.Invalidate();
                statusDot.Invalidate();
                lblFooterStatus.Text = ReadyText();

                Task.Run(delegate
                {
                    System.Threading.Thread.Sleep(1400);
                    try
                    {
                        if (startedProc != null && startedProc.HasExited)
                        {
                            int ec = startedProc.ExitCode;
                            DebugLog("WARNING: spotify_player.exe exited quickly after launch! ExitCode=" + ec);
                            SafeUi(delegate
                            {
                                backendOnline = false;
                                statusDot.Invalidate();
                                lblFooterStatus.Text = "Audio-Engine abgestürzt (Code " + ec + ")";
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
            try
            {
                Process[] procs = Process.GetProcessesByName("spotify_player");
                for (int i = 0; i < procs.Length; i++)
                {
                    try { procs[i].Kill(); } catch { }
                    finally { procs[i].Dispose(); }
                }
            }
            catch { }
        }

        private void RestartHiddenBackend()
        {
            DebugLog("RestartHiddenBackend invoked by user.");
            audioErrorDialogShown = false;
            rapidSkipCount = 0;
            lastReportedBackendError = "";
            lblFooterStatus.Text = "Starte Audio-Engine neu...";
            StopBackend();
            Task.Run(delegate
            {
                System.Threading.Thread.Sleep(600);
                SafeUi(delegate { EnsureHiddenBackendRunning(); });
            });
        }

        private void SyncBackendVolume()
        {
            float vol = AudioMixerHelper.GetAppVolume("spotify_player");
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
                if (trayIcon != null) { trayIcon.Visible = false; trayIcon.Dispose(); trayIcon = null; }
                fadeTimer.Dispose();
            if (miniTimer != null) miniTimer.Dispose();
            if (leaveTimer != null) leaveTimer.Dispose();
            if (drawerTimer != null) drawerTimer.Dispose();
            if (drawerGhost != null) drawerGhost.Dispose();
                if (mainMenu != null) { mainMenu.Dispose(); mainMenu = null; }
                if (tip != null) { tip.Dispose(); tip = null; }
                if (fontTrack != null) fontTrack.Dispose();
                if (fontArtist != null) fontArtist.Dispose();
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

    // --- Native WASAPI Per-App Volume Mixer (controls ONLY spotify_player.exe) ---
    internal static class AudioMixerHelper
    {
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
                return level;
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

        public static void SetAppVolume(string processName, float level)
        {
            if (level < 0f) level = 0f;
            if (level > 1f) level = 1f;
            ISimpleAudioVolume vol = GetVolumeObject(processName);
            if (vol == null) return;
            try
            {
                Guid g = Guid.Empty;
                vol.SetMasterVolume(level, ref g);
                vol.SetMute(level <= 0.005f, ref g);
            }
            catch { }
            finally { Marshal.ReleaseComObject(vol); }
        }

        private static ISimpleAudioVolume GetVolumeObject(string processName)
        {
            IMMDeviceEnumerator deviceEnumerator = null;
            IMMDevice speakers = null;
            IAudioSessionManager2 mgr = null;
            IAudioSessionEnumerator sessionEnumerator = null;

            try
            {
                deviceEnumerator = (IMMDeviceEnumerator)(new MMDeviceEnumerator());
                deviceEnumerator.GetDefaultAudioEndpoint(0, 1, out speakers);

                Guid IID_IAudioSessionManager2 = typeof(IAudioSessionManager2).GUID;
                object o;
                speakers.Activate(ref IID_IAudioSessionManager2, 0, IntPtr.Zero, out o);
                mgr = (IAudioSessionManager2)o;

                mgr.GetSessionEnumerator(out sessionEnumerator);
                int count;
                sessionEnumerator.GetCount(out count);

                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl ctl = null;
                    IAudioSessionControl2 ctl2 = null;
                    try
                    {
                        sessionEnumerator.GetSession(i, out ctl);
                        ctl2 = ctl as IAudioSessionControl2;
                        if (ctl2 != null)
                        {
                            uint pid;
                            ctl2.GetProcessId(out pid);
                            if (pid > 0)
                            {
                                try
                                {
                                    using (Process p = Process.GetProcessById((int)pid))
                                    {
                                        if (string.Equals(p.ProcessName, processName, StringComparison.OrdinalIgnoreCase))
                                        {
                                            return ctl as ISimpleAudioVolume;
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                        if (ctl != null) Marshal.ReleaseComObject(ctl);
                    }
                    catch
                    {
                        if (ctl != null) Marshal.ReleaseComObject(ctl);
                    }
                }
            }
            catch { }
            finally
            {
                if (sessionEnumerator != null) Marshal.ReleaseComObject(sessionEnumerator);
                if (mgr != null) Marshal.ReleaseComObject(mgr);
                if (speakers != null) Marshal.ReleaseComObject(speakers);
                if (deviceEnumerator != null) Marshal.ReleaseComObject(deviceEnumerator);
            }
            return null;
        }

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator { }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int NotImpl1();
            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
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
            int NotImpl0(); int NotImpl1(); int NotImpl2(); int NotImpl3();
            int NotImpl4(); int NotImpl5(); int NotImpl6(); int NotImpl7(); int NotImpl8();
            [PreserveSig]
            int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig]
            int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            [PreserveSig]
            int GetProcessId(out uint pRetVal);
        }

        [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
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
    }
}

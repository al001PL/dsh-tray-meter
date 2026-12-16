using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace DshTrayMeter
{
    // Icons are original vector drawings using the same visual language as the strip in the UI reference.
    internal static class TrayIcons
    {
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        public static Icon CreateTrayIcon(Color statusDot)
        {
            using (Bitmap bitmap = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                {
                    GraphicsUtil.Prepare(g);
                    g.Clear(Color.Transparent);
                    using (SolidBrush navy = new SolidBrush(Color.FromArgb(255, 22, 42, 74)))
                        g.FillEllipse(navy, 1f, 1f, 30f, 30f);
                    using (SolidBrush gold = new SolidBrush(Color.FromArgb(255, 246, 190, 72)))
                        g.FillEllipse(gold, 4f, 4f, 24f, 24f);
                    using (Font font = new Font("Segoe UI", 15.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (SolidBrush ink = new SolidBrush(Color.FromArgb(255, 58, 39, 6)))
                    using (StringFormat sf = new StringFormat())
                    {
                        sf.Alignment = StringAlignment.Center;
                        sf.LineAlignment = StringAlignment.Center;
                        g.DrawString("¥", font, ink, new RectangleF(4f, 4.5f, 24f, 23f), sf);
                    }
                    using (SolidBrush outline = new SolidBrush(Color.FromArgb(255, 22, 42, 74)))
                        g.FillEllipse(outline, 21.5f, 21.5f, 10.5f, 10.5f);
                    using (SolidBrush dot = new SolidBrush(statusDot))
                        g.FillEllipse(dot, 23f, 23f, 8f, 8f);
                }
                IntPtr handle = bitmap.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(handle))
                        return (Icon)temp.Clone();
                }
                finally
                {
                    DestroyIcon(handle);
                }
            }
        }

        public static void DrawWallet(Graphics g, RectangleF r, Color ink, Color background)
        {
            using (Pen pen = new Pen(ink, 1.8f))
            using (SolidBrush fill = new SolidBrush(ink))
            using (SolidBrush bg = new SolidBrush(background))
            {
                pen.LineJoin = LineJoin.Round;
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                using (GraphicsPath body = GraphicsUtil.RoundRect(new RectangleF(r.X + 1f, r.Y + 7f, r.Width - 2f, r.Height - 12f), 3.2f))
                    g.DrawPath(pen, body);
                g.DrawLines(pen, new PointF[] {
                    new PointF(r.X + 4f, r.Y + 7f),
                    new PointF(r.X + r.Width * 0.68f, r.Y + 3.2f),
                    new PointF(r.X + r.Width - 2.5f, r.Y + 7f)
                });
                g.FillEllipse(fill, r.X + r.Width * 0.66f, r.Y + r.Height * 0.48f, 6.2f, 6.2f);
                g.FillEllipse(bg, r.X + r.Width * 0.66f + 2f, r.Y + r.Height * 0.48f + 2f, 2.2f, 2.2f);
            }
        }

        public static void DrawCart(Graphics g, RectangleF r, Color ink)
        {
            using (Pen pen = new Pen(ink, 1.9f))
            using (SolidBrush fill = new SolidBrush(ink))
            {
                pen.LineJoin = LineJoin.Round;
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLines(pen, new PointF[] {
                    new PointF(r.X + 1.5f, r.Y + 3.5f),
                    new PointF(r.X + 5.2f, r.Y + 3.5f),
                    new PointF(r.X + 8.5f, r.Y + 17f)
                });
                PointF[] basket = new PointF[] {
                    new PointF(r.X + 6.4f, r.Y + 7.6f),
                    new PointF(r.X + r.Width - 1.5f, r.Y + 7.6f),
                    new PointF(r.X + r.Width - 4.2f, r.Y + 16.4f),
                    new PointF(r.X + 8.6f, r.Y + 16.4f)
                };
                g.FillPolygon(fill, basket);
                g.FillEllipse(fill, r.X + 8.2f, r.Y + 19.8f, 4.8f, 4.8f);
                g.FillEllipse(fill, r.X + r.Width - 8.5f, r.Y + 19.8f, 4.8f, 4.8f);
            }
        }

        public static void DrawSun(Graphics g, RectangleF r, Color ink)
        {
            float cx = r.X + r.Width / 2f;
            float cy = r.Y + r.Height / 2f;
            using (SolidBrush fill = new SolidBrush(ink))
            using (Pen pen = new Pen(ink, 2.1f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                float core = r.Width * 0.22f;
                g.FillEllipse(fill, cx - core, cy - core, core * 2f, core * 2f);
                for (int i = 0; i < 8; i++)
                {
                    double angle = i * Math.PI / 4.0;
                    float inner = r.Width * 0.34f;
                    float outer = r.Width * 0.48f;
                    g.DrawLine(pen,
                        cx + (float)Math.Cos(angle) * inner, cy + (float)Math.Sin(angle) * inner,
                        cx + (float)Math.Cos(angle) * outer, cy + (float)Math.Sin(angle) * outer);
                }
            }
        }

        public static void DrawMoon(Graphics g, RectangleF r, Color ink, Color background)
        {
            using (SolidBrush fill = new SolidBrush(ink))
            using (SolidBrush cut = new SolidBrush(background))
            {
                g.FillEllipse(fill, r.X + 3f, r.Y + 1.5f, r.Width - 5f, r.Height - 3f);
                g.FillEllipse(cut, r.X + r.Width * 0.44f, r.Y - 1.2f, r.Width * 0.82f, r.Height * 0.82f);
            }
        }
    }
}

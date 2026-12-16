using System;
using System.Drawing;
using Microsoft.Win32;

namespace DshTrayMeter
{
    internal sealed class Palette
    {
        public Color Background;
        public Color Card;
        public Color CardBorder;
        public Color Text;
        public Color SubText;
        public Color Muted;
        public Color Divider;
        public Color Accent;
        public Color Good;
        public Color Warn;
        public Color Bad;
        public Color Hover;
    }

    internal static class TrayTheme
    {
        public static bool IsLightSystem()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key == null) return false;
                    object value = key.GetValue("AppsUseLightTheme");
                    if (value == null) return false;
                    return Convert.ToInt32(value) != 0;
                }
            }
            catch
            {
                return false;
            }
        }

        public static Palette ForDashboard(bool light)
        {
            Palette p = new Palette();
            if (light)
            {
                p.Background = Color.FromArgb(252, 253, 255);
                p.Card = Color.FromArgb(243, 247, 252);
                p.CardBorder = Color.FromArgb(220, 229, 240);
                p.Text = Color.FromArgb(17, 24, 39);
                p.SubText = Color.FromArgb(76, 88, 108);
                p.Muted = Color.FromArgb(90, 104, 124);
                p.Divider = Color.FromArgb(224, 231, 240);
                p.Accent = Color.FromArgb(37, 99, 235);
                p.Good = Color.FromArgb(4, 120, 87);
                p.Warn = Color.FromArgb(180, 83, 9);
                p.Bad = Color.FromArgb(220, 38, 38);
                p.Hover = Color.FromArgb(232, 240, 255);
            }
            else
            {
                p.Background = Color.FromArgb(17, 23, 36);
                p.Card = Color.FromArgb(27, 36, 54);
                p.CardBorder = Color.FromArgb(43, 57, 80);
                p.Text = Color.FromArgb(242, 246, 252);
                p.SubText = Color.FromArgb(168, 183, 207);
                p.Muted = Color.FromArgb(125, 142, 168);
                p.Divider = Color.FromArgb(40, 54, 76);
                p.Accent = Color.FromArgb(110, 168, 255);
                p.Good = Color.FromArgb(74, 222, 128);
                p.Warn = Color.FromArgb(251, 191, 36);
                p.Bad = Color.FromArgb(248, 113, 113);
                p.Hover = Color.FromArgb(35, 48, 70);
            }
            return p;
        }
    }
}

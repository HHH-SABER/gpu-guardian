// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 HHH-SABER
//
// 显存管家 (GPU Guardian) - Windows local AI VRAM & background GPU task controller.
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("显存管家 (GPU Guardian)")]
[assembly: AssemblyDescription("本地大模型 / 网关 / GPU 后台任务显卡显存控制桌面工具")]
[assembly: AssemblyProduct("GPU Guardian")]
[assembly: AssemblyCopyright("Copyright (C) 2026 HHH-SABER · GPL-3.0-or-later")]
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]

namespace GpuGuardian
{
    internal static class Program
    {
        private const string MutexName = "Local\\GpuGuardian_SingleInstance_8F31C7";
        public static readonly uint WM_SHOW_EXISTING = NativeMethods.RegisterWindowMessage("GpuGuardian_Activate_8F31C7");

        [STAThread]
        private static void Main(string[] args)
        {
            string argLine = string.Join(" ", args);
            if (argLine.IndexOf("--selftest", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Service s = new Service();
                StatusSnapshot snap = s.GetStatus(true);
                string stDir = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "state");
                Directory.CreateDirectory(stDir);
                File.WriteAllLines(Path.Combine(stDir, "selftest.txt"), new string[] {
                    "SELFTEST OK (v2.0)",
                    string.Format("GPU: {0:F1}/{1:F1} GB, free={2:F1}, name={3}, driver={4}, power={5:F0}/{6:F0}W, fan={7}%",
                        snap.GpuUsedGb, snap.GpuTotalGb, snap.GpuFreeGb, snap.GpuName, snap.GpuDriver,
                        snap.GpuPowerDrawW, snap.GpuPowerLimitW, snap.GpuFanPct),
                    "Gateway=" + snap.GatewayRunning + " ActiveBackend=" + (snap.ActiveBackend ?? "") +
                    " BackendCount=" + snap.BackendPids.Count +
                    " Standalone=" + string.Join(",", snap.StandalonePorts.ConvertAll(delegate(int x) { return x.ToString(); }).ToArray()) +
                    " Embedding=" + snap.EmbeddingRunning + " TaskWorkers=" + snap.WhisperWorkerCount +
                    " ActiveShards=" + string.Join(",", snap.WhisperShardIds.ConvertAll(delegate(int x) { return x.ToString(); }).ToArray()),
                    "TaskPolicyWorkers=" + snap.WhisperPolicyWorkers + " Coverage=" + snap.CovCovered + "/" + snap.CovTotal + " (adopted=" + snap.CovAdopted + ")",
                    "EmbeddingPortOther=" + snap.Port8082OtherText,
                    "Rows=" + string.Join(" | ", snap.Rows.ConvertAll(delegate(ServiceStatus x) { return x.Name + ":" + x.StateText; }).ToArray()),
                    "OtherGpuCount=" + snap.OtherGpuItems.Count
                }, Encoding.UTF8);
                return;
            }

            NativeMethods.EnableDpiAwareness();
            Ui.InitDpi();

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    NativeMethods.NotifyExistingInstance(WM_SHOW_EXISTING);
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                bool minimized = argLine.IndexOf("--minimized", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                 argLine.IndexOf("-minimized", StringComparison.OrdinalIgnoreCase) >= 0;
                MainForm form = new MainForm();
                GuardianAppContext ctx = new GuardianAppContext(form, minimized);
                Application.Run(ctx);
            }
        }
    }

    internal class GuardianAppContext : ApplicationContext
    {
        private readonly MainForm _form;
        public GuardianAppContext(MainForm form, bool startHidden)
        {
            _form = form;
            if (!startHidden)
            {
                _form.Show();
            }
            else
            {
                // 强制创建句柄以立即注册全局快捷键，同时保持隐藏在托盘
                IntPtr ensureHandle = _form.Handle;
                if (ensureHandle == IntPtr.Zero) { }
            }
        }
    }

    internal static class NativeMethods
    {
        public static readonly IntPtr HWND_BROADCAST = new IntPtr(0xffff);
        private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new IntPtr(-4);

        [DllImport("user32.dll")]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll")]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        public static extern bool DestroyIcon(IntPtr handle);

        public static void EnableDpiAwareness()
        {
            try
            {
                if (SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2)) return;
            }
            catch { }
            try { SetProcessDPIAware(); } catch { }
        }

        public static void ApplyDarkTitleBar(IntPtr hwnd)
        {
            try
            {
                int useDark = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref useDark, 4) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref useDark, 4);
                int corner = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref corner, 4);
            }
            catch { }
        }

        public static void NotifyExistingInstance(uint showMsg)
        {
            try
            {
                if (showMsg != 0)
                    PostMessage(HWND_BROADCAST, showMsg, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }
    }

    internal static class Ui
    {
        public static float Scale = 1.0f;

        public static void InitDpi()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    if (g.DpiX >= 96f) Scale = g.DpiX / 96f;
                }
            }
            catch { Scale = 1.0f; }
        }

        public static int S(float px)
        {
            return (int)Math.Round(px * Scale);
        }

        public static float SF(float px)
        {
            return px * Scale;
        }
    }

    internal static class Theme
    {
        // Obsidian Slate palette
        public static readonly Color Bg = Color.FromArgb(11, 15, 23);
        public static readonly Color BarBg = Color.FromArgb(15, 20, 31);
        public static readonly Color BarBorder = Color.FromArgb(30, 38, 54);
        public static readonly Color Card = Color.FromArgb(19, 25, 38);
        public static readonly Color CardBorder = Color.FromArgb(35, 45, 66);
        public static readonly Color CardTopHighlight = Color.FromArgb(46, 59, 86);
        public static readonly Color RowBg = Color.FromArgb(24, 32, 48);
        public static readonly Color RowHover = Color.FromArgb(30, 41, 61);
        public static readonly Color RowBorder = Color.FromArgb(38, 50, 72);
        public static readonly Color TrackBg = Color.FromArgb(34, 44, 62);
        public static readonly Color SubSurface = Color.FromArgb(13, 18, 28);

        public static readonly Color TextMain = Color.FromArgb(241, 245, 249);
        public static readonly Color TextBody = Color.FromArgb(203, 213, 225);
        public static readonly Color TextDim = Color.FromArgb(148, 163, 184);
        public static readonly Color TextMuted = Color.FromArgb(100, 116, 139);

        public static readonly Color Cyan = Color.FromArgb(56, 189, 248);
        public static readonly Color Blue = Color.FromArgb(59, 130, 246);
        public static readonly Color BlueDark = Color.FromArgb(37, 99, 235);
        public static readonly Color Green = Color.FromArgb(16, 185, 129);
        public static readonly Color GreenBright = Color.FromArgb(52, 211, 153);
        public static readonly Color GreenDark = Color.FromArgb(5, 150, 105);
        public static readonly Color Amber = Color.FromArgb(245, 158, 11);
        public static readonly Color AmberBright = Color.FromArgb(251, 191, 36);
        public static readonly Color Red = Color.FromArgb(225, 29, 72);
        public static readonly Color RedBright = Color.FromArgb(244, 63, 94);
        public static readonly Color RedDark = Color.FromArgb(190, 18, 60);

        public static readonly Font TitleFont = new Font("Microsoft YaHei UI", 13.5F, FontStyle.Bold);
        public static readonly Font H2Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
        public static readonly Font HeroNumFont = new Font("Segoe UI", 24F, FontStyle.Bold);
        public static readonly Font HeroUnitFont = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Regular);
        public static readonly Font MetricValFont = new Font("Segoe UI", 11F, FontStyle.Bold);
        public static readonly Font MetricLblFont = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular);
        public static readonly Font BodyFont = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Regular);
        public static readonly Font BodyBoldFont = new Font("Microsoft YaHei UI", 8.8F, FontStyle.Bold);
        public static readonly Font SmallFont = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Regular);
        public static readonly Font SmallBoldFont = new Font("Microsoft YaHei UI", 7.8F, FontStyle.Bold);
        public static readonly Font MicroFont = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular);
        public static readonly Font MicroBoldFont = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Bold);
        public static readonly Font LogFont = CreateLogFont();

        private static Font CreateLogFont()
        {
            try
            {
                return new Font("Microsoft YaHei UI", 8.0F, FontStyle.Regular);
            }
            catch
            {
                return new Font(FontFamily.GenericSansSerif, 8.0F);
            }
        }

        public static void PrepareGraphics(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        }

        public static GraphicsPath RoundedRect(RectangleF bounds, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                path.AddRectangle(bounds);
                return path;
            }
            float r = Math.Min(radius, Math.Min(bounds.Width, bounds.Height) * 0.5f);
            if (r <= 0.5f)
            {
                path.AddRectangle(bounds);
                return path;
            }
            float d = r * 2f;
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static GraphicsPath RoundedRect(Rectangle bounds, int radius)
        {
            return RoundedRect(new RectangleF(bounds.X, bounds.Y, bounds.Width, bounds.Height), radius);
        }

        public static Color WithAlpha(Color c, int alpha)
        {
            return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), c.R, c.G, c.B);
        }

        public static void DrawPill(Graphics g, RectangleF r, Color fill, Color border, string text, Font font, Color textColor, bool withDot, Color dotColor)
        {
            using (GraphicsPath p = RoundedRect(r, r.Height * 0.5f))
            {
                using (SolidBrush br = new SolidBrush(fill)) g.FillPath(br, p);
                if (border.A > 0)
                {
                    using (Pen pen = new Pen(border, 1f)) g.DrawPath(pen, p);
                }
            }
            float textLeft = r.X;
            float textW = r.Width;
            if (withDot)
            {
                float dotD = Ui.SF(6f);
                float dotX = r.X + Ui.SF(9f);
                float dotY = r.Y + (r.Height - dotD) * 0.5f;
                using (SolidBrush halo = new SolidBrush(WithAlpha(dotColor, 70)))
                    g.FillEllipse(halo, dotX - Ui.SF(2f), dotY - Ui.SF(2f), dotD + Ui.SF(4f), dotD + Ui.SF(4f));
                using (SolidBrush db = new SolidBrush(dotColor))
                    g.FillEllipse(db, dotX, dotY, dotD, dotD);
                textLeft = dotX + dotD + Ui.SF(4f);
                textW = r.Right - textLeft - Ui.SF(6f);
            }
            using (SolidBrush tb = new SolidBrush(textColor))
            {
                StringFormat sf = new StringFormat();
                sf.Alignment = withDot ? StringAlignment.Near : StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(text, font, tb, new RectangleF(textLeft, r.Y, Math.Max(1f, textW), r.Height), sf);
            }
        }

        public static void DrawChipLogo(Graphics g, RectangleF bounds, bool drawStatusDot, Color statusDotColor)
        {
            float s = Math.Min(bounds.Width, bounds.Height);
            float ox = bounds.X + (bounds.Width - s) * 0.5f;
            float oy = bounds.Y + (bounds.Height - s) * 0.5f;
            RectangleF outer = new RectangleF(ox + 1f, oy + 1f, s - 2f, s - 2f);
            using (GraphicsPath bg = RoundedRect(outer, s * 0.24f))
            {
                using (LinearGradientBrush bgBr = new LinearGradientBrush(
                    outer, Color.FromArgb(24, 38, 66), Color.FromArgb(10, 16, 28), LinearGradientMode.ForwardDiagonal))
                    g.FillPath(bgBr, bg);
                using (LinearGradientBrush rim = new LinearGradientBrush(
                    outer, WithAlpha(Cyan, 195), WithAlpha(Green, 145), LinearGradientMode.ForwardDiagonal))
                using (Pen rp = new Pen(rim, Math.Max(1f, s * 0.025f)))
                    g.DrawPath(rp, bg);
            }

            float dm = s * 0.27f;
            RectangleF die = new RectangleF(ox + dm, oy + dm, s - dm * 2f, s - dm * 2f);
            float pl = s * 0.095f;
            float pw = Math.Max(1.0f, s * 0.036f);
            int pins = s <= 22f ? 3 : 4;
            using (Pen pp = new Pen(WithAlpha(Cyan, 210), pw))
            {
                pp.StartCap = LineCap.Round;
                pp.EndCap = LineCap.Round;
                for (int i = 0; i < pins; i++)
                {
                    float frac = (i + 1f) / (pins + 1f);
                    float px = die.Left + die.Width * frac;
                    float py = die.Top + die.Height * frac;
                    g.DrawLine(pp, px, die.Top - pl, px, die.Top + 1f);
                    g.DrawLine(pp, px, die.Bottom - 1f, px, die.Bottom + pl);
                    g.DrawLine(pp, die.Left - pl, py, die.Left + 1f, py);
                    g.DrawLine(pp, die.Right - 1f, py, die.Right + pl, py);
                }
            }

            using (GraphicsPath dp = RoundedRect(die, s * 0.085f))
            {
                using (LinearGradientBrush dbr = new LinearGradientBrush(
                    die, Color.FromArgb(24, 38, 64), Color.FromArgb(11, 18, 32), LinearGradientMode.Vertical))
                    g.FillPath(dbr, dp);
                using (Pen dpen = new Pen(WithAlpha(Cyan, 225), Math.Max(1f, s * 0.028f)))
                    g.DrawPath(dpen, dp);
            }

            float ipx = die.Width * 0.19f;
            float iw = die.Width - ipx * 2f;
            float bh = die.Height * 0.15f;
            float bgap = die.Height * 0.115f;
            float sy = die.Top + (die.Height - (bh * 3f + bgap * 2f)) * 0.5f;
            float[] rats = new float[] { 1.0f, 0.72f, 0.44f };
            Color[] cs = new Color[] { Cyan, GreenBright, AmberBright };
            for (int i = 0; i < 3; i++)
            {
                float y = sy + i * (bh + bgap);
                RectangleF tr = new RectangleF(die.Left + ipx, y, iw, bh);
                using (GraphicsPath tp = RoundedRect(tr, bh * 0.5f))
                using (SolidBrush tb = new SolidBrush(Color.FromArgb(120, 46, 62, 88)))
                    g.FillPath(tb, tp);
                RectangleF br = new RectangleF(die.Left + ipx, y, Math.Max(bh, iw * rats[i]), bh);
                using (GraphicsPath bp = RoundedRect(br, bh * 0.5f))
                using (SolidBrush fb = new SolidBrush(cs[i]))
                    g.FillPath(fb, bp);
            }

            if (drawStatusDot)
            {
                float d = Math.Max(8f, s * 0.34f);
                RectangleF dotR = new RectangleF(ox + s - d - 0.5f, oy + s - d - 0.5f, d, d);
                using (SolidBrush db = new SolidBrush(statusDotColor))
                    g.FillEllipse(db, dotR);
                using (Pen dpen = new Pen(Bg, Math.Max(1.5f, s * 0.06f)))
                    g.DrawEllipse(dpen, dotR);
            }
        }
    }

    internal class DoubleBufPanel : Panel
    {
        public DoubleBufPanel()
        {
            BackColor = Theme.Bg;
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
    }

    internal class GlassCard : Panel
    {
        public int CornerRadius = 12;
        public GlassCard()
        {
            BackColor = Theme.Card;
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            float rad = Ui.SF(CornerRadius);
            using (GraphicsPath p = Theme.RoundedRect(r, rad))
            {
                using (SolidBrush br = new SolidBrush(Theme.Card)) g.FillPath(br, p);
                // Crisp inner top edge highlight (keeps card fill solid & seamless behind child controls)
                Region old = g.Clip;
                g.SetClip(p);
                using (Pen topLine = new Pen(Color.FromArgb(26, 255, 255, 255), 1f))
                {
                    g.DrawLine(topLine, r.X + rad * 0.6f, r.Y + 1f, r.Right - rad * 0.6f, r.Y + 1f);
                }
                g.Clip = old;
                using (Pen pen = new Pen(Theme.CardBorder, 1f)) g.DrawPath(pen, p);
            }
        }
    }

    internal enum ButtonIconKind { None, Power, Restore }

    internal class ModernButton : Control
    {
        public Color FillStart;
        public Color FillEnd;
        public Color HoverStart;
        public Color HoverEnd;
        public Color BorderColor = Color.Transparent;
        public Color HoverBorderColor = Color.Transparent;
        public Color TextColor = Color.White;
        public Color SubTextColor = Color.FromArgb(220, 255, 255, 255);
        public string SubText = "";
        public int CornerRadius = 10;
        public ButtonIconKind IconKind = ButtonIconKind.None;

        private bool _hover;
        private bool _pressed;

        public ModernButton(string text, Color start, Color end, Color hStart, Color hEnd)
        {
            Text = text;
            FillStart = start;
            FillEnd = end;
            HoverStart = hStart;
            HoverEnd = hEnd;
            Font = Theme.BodyBoldFont;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled) { _pressed = true; Invalidate(); }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
            base.OnEnabledChanged(e);
        }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.PrepareGraphics(g);
            Color parentBg = Parent != null ? Parent.BackColor : Theme.Card;
            g.Clear(parentBg);

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color c1 = !Enabled ? Color.FromArgb(44, 52, 68) : (_pressed ? ControlPaint.Dark(FillStart, 0.12f) : (_hover ? HoverStart : FillStart));
            Color c2 = !Enabled ? Color.FromArgb(36, 43, 57) : (_pressed ? ControlPaint.Dark(FillEnd, 0.12f) : (_hover ? HoverEnd : FillEnd));
            Color bc = !Enabled ? Color.FromArgb(56, 66, 84) : (_hover && HoverBorderColor.A > 0 ? HoverBorderColor : BorderColor);
            Color tc = !Enabled ? Theme.TextMuted : TextColor;
            Color stc = !Enabled ? Theme.TextMuted : SubTextColor;

            using (GraphicsPath p = Theme.RoundedRect(r, Ui.SF(CornerRadius)))
            {
                using (LinearGradientBrush br = new LinearGradientBrush(r, c1, c2, LinearGradientMode.ForwardDiagonal))
                    g.FillPath(br, p);

                if (Enabled && IconKind != ButtonIconKind.None)
                {
                    Region old = g.Clip;
                    g.SetClip(p);
                    using (LinearGradientBrush sheen = new LinearGradientBrush(
                        new RectangleF(r.X, r.Y, r.Width, r.Height * 0.52f),
                        Color.FromArgb(_hover ? 36 : 22, 255, 255, 255),
                        Color.FromArgb(0, 255, 255, 255),
                        LinearGradientMode.Vertical))
                    {
                        g.FillRectangle(sheen, r.X, r.Y, r.Width, r.Height * 0.52f);
                    }
                    g.Clip = old;
                }

                if (bc.A > 0)
                {
                    using (Pen pen = new Pen(bc, 1f)) g.DrawPath(pen, p);
                }
            }

            if (!string.IsNullOrEmpty(SubText))
            {
                // Hero two-line button with crisp vector icon
                float titleH = Ui.SF(24f);
                float subH = Ui.SF(17f);
                float totalH = titleH + subH;
                float topY = (Height - totalH) * 0.5f;

                SizeF titleSz = g.MeasureString(Text, Font);
                float iconSpace = IconKind != ButtonIconKind.None ? Ui.SF(24f) : 0f;
                float groupW = iconSpace + titleSz.Width;
                float startX = (Width - groupW) * 0.5f;

                if (IconKind != ButtonIconKind.None)
                {
                    DrawVectorIcon(g, IconKind, startX + Ui.SF(2f), topY + (titleH - Ui.SF(16f)) * 0.5f, Ui.SF(16f), tc);
                }
                using (SolidBrush tb = new SolidBrush(tc))
                {
                    StringFormat sf = new StringFormat();
                    sf.Alignment = StringAlignment.Near;
                    sf.LineAlignment = StringAlignment.Center;
                    sf.FormatFlags = StringFormatFlags.NoWrap;
                    g.DrawString(Text, Font, tb, new RectangleF(startX + iconSpace, topY, Math.Max(1f, Width - startX - iconSpace), titleH), sf);
                }
                using (SolidBrush sb = new SolidBrush(stc))
                {
                    StringFormat sf2 = new StringFormat();
                    sf2.Alignment = StringAlignment.Center;
                    sf2.LineAlignment = StringAlignment.Center;
                    sf2.Trimming = StringTrimming.EllipsisCharacter;
                    sf2.FormatFlags = StringFormatFlags.NoWrap;
                    g.DrawString(SubText, Theme.MicroFont, sb, new RectangleF(Ui.SF(10f), topY + titleH, Math.Max(1f, Width - Ui.SF(20f)), subH), sf2);
                }
            }
            else
            {
                using (SolidBrush tb = new SolidBrush(tc))
                {
                    StringFormat sf = new StringFormat();
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    sf.FormatFlags = StringFormatFlags.NoWrap;
                    g.DrawString(Text, Font, tb, new RectangleF(Ui.SF(4f), 0, Math.Max(1f, Width - Ui.SF(8f)), Height), sf);
                }
            }
        }

        private void DrawVectorIcon(Graphics g, ButtonIconKind kind, float x, float y, float sz, Color c)
        {
            using (Pen p = new Pen(c, Math.Max(1.6f, Ui.SF(1.9f))))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                if (kind == ButtonIconKind.Power)
                {
                    float pad = sz * 0.12f;
                    g.DrawArc(p, x + pad, y + pad + sz * 0.05f, sz - pad * 2f, sz - pad * 2f, -52f, 284f);
                    float cx = x + sz * 0.5f;
                    g.DrawLine(p, cx, y + sz * 0.04f, cx, y + sz * 0.44f);
                }
                else if (kind == ButtonIconKind.Restore)
                {
                    float pad = sz * 0.10f;
                    g.DrawArc(p, x + pad, y + pad, sz - pad * 2f, sz - pad * 2f, 20f, 285f);
                    // Small arrowhead pointing clockwise
                    float ax = x + sz * 0.80f;
                    float ay = y + sz * 0.28f;
                    g.DrawLine(p, ax - sz * 0.22f, ay - sz * 0.02f, ax, ay);
                    g.DrawLine(p, ax + sz * 0.02f, ay - sz * 0.22f, ax, ay);
                }
            }
        }
    }

    internal class GpuHeroCard : GlassCard
    {
        private AppConfig _cfg = new AppConfig();
        private StatusSnapshot _snap;
        private readonly List<float> _vramHistory = new List<float>();
        private readonly List<float> _utilHistory = new List<float>();
        private const int MaxSamples = 60;
        private RectangleF _powerPillRect;
        private bool _powerPillInteractive;
        private bool _powerPillHover;
        public event Action RestorePowerClicked;

        public GpuHeroCard()
        {
            Cursor = Cursors.Default;
        }

        public void SetConfig(AppConfig cfg)
        {
            _cfg = cfg ?? new AppConfig();
        }

        public void UpdateSnapshot(StatusSnapshot s)
        {
            _snap = s;
            if (s != null && s.GpuValid)
            {
                float vp = Math.Max(0f, Math.Min(100f, 100f * s.GpuUsedMb / (float)Math.Max(1, s.GpuTotalMb)));
                float up = Math.Max(0f, Math.Min(100f, s.GpuUtil));
                _vramHistory.Add(vp);
                _utilHistory.Add(up);
                while (_vramHistory.Count > MaxSamples) _vramHistory.RemoveAt(0);
                while (_utilHistory.Count > MaxSamples) _utilHistory.RemoveAt(0);
            }
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool hit = _powerPillInteractive && _powerPillRect.Contains(e.Location);
            if (hit != _powerPillHover)
            {
                _powerPillHover = hit;
                Cursor = hit ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_powerPillHover)
            {
                _powerPillHover = false;
                Cursor = Cursors.Default;
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _powerPillInteractive && _powerPillRect.Contains(e.Location))
            {
                Action h = RestorePowerClicked;
                if (h != null) h();
            }
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.PrepareGraphics(g);

            // Header row: GPU Name + driver pill on left, Power Limit pill on right
            float padX = Ui.SF(18f);
            float padTop = Ui.SF(12f);
            float w = Width - padX * 2f;

            string gpuTitle = (_snap != null && !string.IsNullOrEmpty(_snap.GpuName)) ? _snap.GpuName : "显卡实时遥测";
            string driver = (_snap != null && !string.IsNullOrEmpty(_snap.GpuDriver)) ? ("驱动 " + _snap.GpuDriver) : "";

            // Header row: GPU Name + driver pill on left, Power Limit pill on right
            using (SolidBrush brTitle = new SolidBrush(Theme.TextMain))
            {
                SizeF nmSz = g.MeasureString(gpuTitle, Theme.H2Font);
                g.DrawString(gpuTitle, Theme.H2Font, brTitle, padX, padTop);
                if (!string.IsNullOrEmpty(driver))
                {
                    SizeF drSz = g.MeasureString(driver, Theme.MicroBoldFont);
                    RectangleF drR = new RectangleF(padX + nmSz.Width + Ui.SF(8f), padTop + Ui.SF(1f), drSz.Width + Ui.SF(12f), Ui.SF(18f));
                    Theme.DrawPill(g, drR, Theme.RowBg, Theme.RowBorder, driver, Theme.MicroBoldFont, Theme.TextDim, false, Color.Transparent);
                }
            }

            // Power Limit Pill (clickable when capped and power restore task is configured)
            _powerPillInteractive = false;
            if (_snap != null && _snap.GpuPowerLimitW > 1f)
            {
                bool capped = _cfg.PowerRestoreEnabled && _snap.GpuPowerLimitW < _cfg.PowerCappedThresholdWatts;
                bool canRestore = capped && !string.IsNullOrEmpty(_cfg.PowerRestoreTaskName);
                _powerPillInteractive = canRestore;
                string pText = canRestore
                    ? string.Format("限功率 {0:F0}W · 恢复 {1}W", _snap.GpuPowerLimitW, _cfg.PowerDefaultWatts)
                    : (capped
                        ? string.Format("限功率 {0:F0}W", _snap.GpuPowerLimitW)
                        : string.Format("功率上限 {0:F0}W", _snap.GpuPowerLimitW));
                SizeF ptSz = g.MeasureString(pText, Theme.MicroBoldFont);
                float pw = ptSz.Width + Ui.SF(capped ? 24f : 14f);
                float ph = Ui.SF(20f);
                _powerPillRect = new RectangleF(Width - padX - pw, padTop - Ui.SF(1f), pw, ph);
                Color pf = capped
                    ? (_powerPillHover ? Theme.WithAlpha(Theme.Amber, 72) : Theme.WithAlpha(Theme.Amber, 40))
                    : Theme.WithAlpha(Theme.Green, 26);
                Color pb = capped ? Theme.WithAlpha(Theme.Amber, _powerPillHover ? 230 : 150) : Theme.WithAlpha(Theme.Green, 90);
                Color ptc = capped ? Theme.AmberBright : Theme.GreenBright;
                Theme.DrawPill(g, _powerPillRect, pf, pb, pText, Theme.MicroBoldFont, ptc, capped, Theme.AmberBright);
            }
            else
            {
                _powerPillRect = RectangleF.Empty;
            }

            // Middle area: left = VRAM big readout + progress bar; right = Sparkline chart
            float midY = padTop + Ui.SF(27f);
            float midH = Ui.SF(84f);
            float rightChartW = Math.Max(Ui.SF(180f), Math.Min(Ui.SF(285f), w * 0.44f));
            float leftW = w - rightChartW - Ui.SF(18f);

            bool valid = _snap != null && _snap.GpuValid;
            float ratio = valid ? Math.Max(0f, Math.Min(1f, (float)_snap.GpuUsedMb / (float)Math.Max(1, _snap.GpuTotalMb))) : 0f;
            int pct = (int)Math.Round(ratio * 100f);

            string usedStr = valid ? _snap.GpuUsedGb.ToString("F1") : "--";
            string totalStr = valid ? string.Format(" GB  /  {0:F1} GB", _snap.GpuTotalGb) : " GB  /  -- GB";

            using (SolidBrush brMain = new SolidBrush(Theme.TextMain))
            using (SolidBrush brDim = new SolidBrush(Theme.TextDim))
            {
                SizeF uSz = g.MeasureString(usedStr, Theme.HeroNumFont);
                g.DrawString(usedStr, Theme.HeroNumFont, brMain, padX - Ui.SF(2f), midY + Ui.SF(4f));
                g.DrawString(totalStr, Theme.HeroUnitFont, brDim, padX + uSz.Width - Ui.SF(6f), midY + Ui.SF(22f));
            }

            // Percentage pill next to caption above bar
            string pctText = valid ? (pct + "% 已用") : "等待数据";
            Color accent = ratio < 0.55f ? Theme.GreenBright : (ratio < 0.82f ? Theme.AmberBright : Theme.RedBright);
            SizeF pcSz = g.MeasureString(pctText, Theme.MicroBoldFont);
            RectangleF pcR = new RectangleF(padX + leftW - pcSz.Width - Ui.SF(14f), midY + Ui.SF(49f), pcSz.Width + Ui.SF(14f), Ui.SF(18f));
            Theme.DrawPill(g, pcR, Theme.WithAlpha(accent, 34), Theme.WithAlpha(accent, 110), pctText, Theme.MicroBoldFont, accent, false, accent);

            using (SolidBrush brSub = new SolidBrush(Theme.TextMuted))
            {
                g.DrawString("显存占用进度", Theme.MicroFont, brSub, padX, midY + Ui.SF(51f));
            }

            // Sleek gradient VRAM progress bar
            RectangleF barTrack = new RectangleF(padX, midY + Ui.SF(72f), leftW, Ui.SF(9f));
            using (GraphicsPath tp = Theme.RoundedRect(barTrack, Ui.SF(5f)))
            using (SolidBrush tbr = new SolidBrush(Theme.TrackBg))
                g.FillPath(tbr, tp);

            float fw = barTrack.Width * ratio;
            if (fw > 2f)
            {
                fw = Math.Max(barTrack.Height, Math.Min(barTrack.Width, fw));
                RectangleF barFill = new RectangleF(barTrack.X, barTrack.Y, fw, barTrack.Height);
                Color bc1 = ratio < 0.55f ? Theme.Green : (ratio < 0.82f ? Theme.Cyan : Theme.Amber);
                Color bc2 = ratio < 0.55f ? Theme.Cyan : (ratio < 0.82f ? Theme.AmberBright : Theme.RedBright);
                using (GraphicsPath fp = Theme.RoundedRect(barFill, Ui.SF(5f)))
                using (LinearGradientBrush fbr = new LinearGradientBrush(barFill, bc1, bc2, LinearGradientMode.Horizontal))
                    g.FillPath(fbr, fp);
            }

            // Right sparkline chart panel
            RectangleF chartRect = new RectangleF(padX + leftW + Ui.SF(18f), midY + Ui.SF(4f), rightChartW, midH - Ui.SF(2f));
            DrawSparkline(g, chartRect);

            // Bottom 4 metric mini tiles
            float tileY = midY + midH + Ui.SF(12f);
            float tileH = Math.Max(Ui.SF(44f), Height - tileY - Ui.SF(12f));
            float gap = Ui.SF(10f);
            float tileW = (w - gap * 3f) / 4f;

            string freeVal = valid ? string.Format("{0:F1} GB", _snap.GpuFreeGb) : "--";
            string utilVal = valid ? string.Format("{0}%", _snap.GpuUtil) : "--";
            string tempVal = valid ? string.Format("{0}°C", _snap.GpuTemp) : "--";
            Color tempCol = valid ? (_snap.GpuTemp >= 80 ? Theme.RedBright : (_snap.GpuTemp >= 68 ? Theme.AmberBright : Theme.TextMain)) : Theme.TextMain;

            DrawTile(g, new RectangleF(padX, tileY, tileW, tileH), "空闲显存", freeVal, Theme.GreenBright, null, -1f);
            DrawTile(g, new RectangleF(padX + (tileW + gap), tileY, tileW, tileH), "核心利用率", utilVal, Theme.Cyan, valid ? (_snap.GpuUtil / 100f) : -1f, -1f);
            DrawTile(g, new RectangleF(padX + (tileW + gap) * 2f, tileY, tileW, tileH), "核心温度", tempVal, tempCol, null, -1f);

            string pwrVal = (valid && _snap.GpuPowerLimitW > 1f)
                ? string.Format("{0:F0}W / {1:F0}W", _snap.GpuPowerDrawW, _snap.GpuPowerLimitW)
                : "--";
            string fanSub = (valid && _snap.GpuFanPct >= 0) ? (_snap.GpuFanPct == 0 ? "风扇停转" : ("风扇 " + _snap.GpuFanPct + "%")) : "";
            float pwrRatio = (valid && _snap.GpuPowerLimitW > 1f) ? Math.Max(0f, Math.Min(1f, (float)(_snap.GpuPowerDrawW / _snap.GpuPowerLimitW))) : -1f;
            DrawTile(g, new RectangleF(padX + (tileW + gap) * 3f, tileY, tileW, tileH),
                string.IsNullOrEmpty(fanSub) ? "当前功耗" : ("功耗 · " + fanSub), pwrVal, Theme.TextMain, null, pwrRatio);
        }

        private void DrawTile(Graphics g, RectangleF r, string label, string value, Color valueColor, float? utilBar, float pwrBar)
        {
            using (GraphicsPath p = Theme.RoundedRect(r, Ui.SF(8f)))
            {
                using (SolidBrush br = new SolidBrush(Theme.SubSurface)) g.FillPath(br, p);
                using (Pen pen = new Pen(Theme.RowBorder, 1f)) g.DrawPath(pen, p);
            }
            float px = r.X + Ui.SF(10f);
            using (SolidBrush lb = new SolidBrush(Theme.TextMuted))
                g.DrawString(label, Theme.MicroFont, lb, px, r.Y + Ui.SF(6f));
            using (SolidBrush vb = new SolidBrush(valueColor))
            {
                StringFormat sf = new StringFormat();
                sf.FormatFlags = StringFormatFlags.NoWrap;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                g.DrawString(value, Theme.MetricValFont, vb, new RectangleF(px - Ui.SF(1f), r.Y + Ui.SF(20f), Math.Max(1f, r.Width - Ui.SF(14f)), Ui.SF(22f)), sf);
            }
            float barVal = utilBar.HasValue ? utilBar.Value : pwrBar;
            if (barVal >= 0f)
            {
                RectangleF tr = new RectangleF(px, r.Bottom - Ui.SF(7f), Math.Max(10f, r.Width - Ui.SF(20f)), Ui.SF(3f));
                using (SolidBrush tbr = new SolidBrush(Theme.TrackBg)) g.FillRectangle(tbr, tr);
                float fw = tr.Width * Math.Max(0f, Math.Min(1f, barVal));
                if (fw > 1f)
                {
                    Color fc = pwrBar >= 0f ? (barVal > 0.85f ? Theme.AmberBright : Theme.Cyan) : Theme.Cyan;
                    using (SolidBrush fbr = new SolidBrush(fc)) g.FillRectangle(fbr, tr.X, tr.Y, fw, tr.Height);
                }
            }
        }

        private void DrawSparkline(Graphics g, RectangleF r)
        {
            using (GraphicsPath p = Theme.RoundedRect(r, Ui.SF(8f)))
            {
                using (SolidBrush br = new SolidBrush(Theme.SubSurface)) g.FillPath(br, p);
                using (Pen pen = new Pen(Theme.RowBorder, 1f)) g.DrawPath(pen, p);
            }

            // Legend top bar
            float legY = r.Y + Ui.SF(6f);
            float dot = Ui.SF(6f);
            using (SolidBrush b1 = new SolidBrush(Theme.GreenBright)) g.FillEllipse(b1, r.X + Ui.SF(10f), legY + Ui.SF(3f), dot, dot);
            using (SolidBrush t1 = new SolidBrush(Theme.TextDim)) g.DrawString("显存", Theme.MicroFont, t1, r.X + Ui.SF(18f), legY - Ui.SF(1f));
            using (SolidBrush b2 = new SolidBrush(Theme.Cyan)) g.FillEllipse(b2, r.X + Ui.SF(52f), legY + Ui.SF(3f), dot, dot);
            using (SolidBrush t2 = new SolidBrush(Theme.TextDim)) g.DrawString("核心", Theme.MicroFont, t2, r.X + Ui.SF(60f), legY - Ui.SF(1f));
            using (SolidBrush tr = new SolidBrush(Theme.TextMuted))
            {
                StringFormat sf = new StringFormat();
                sf.Alignment = StringAlignment.Far;
                g.DrawString("近 3 分钟", Theme.MicroFont, tr, new RectangleF(r.X, legY - Ui.SF(1f), r.Width - Ui.SF(8f), Ui.SF(14f)), sf);
            }

            RectangleF plot = new RectangleF(r.X + Ui.SF(8f), r.Y + Ui.SF(22f), r.Width - Ui.SF(16f), r.Height - Ui.SF(30f));
            if (plot.Width < 20 || plot.Height < 20) return;

            using (Pen grid = new Pen(Color.FromArgb(40, 148, 163, 184), 1f))
            {
                grid.DashStyle = DashStyle.Dot;
                float midLine = plot.Y + plot.Height * 0.5f;
                g.DrawLine(grid, plot.Left, plot.Top, plot.Right, plot.Top);
                g.DrawLine(grid, plot.Left, midLine, plot.Right, midLine);
                g.DrawLine(grid, plot.Left, plot.Bottom, plot.Right, plot.Bottom);
            }
            using (SolidBrush gb = new SolidBrush(Color.FromArgb(115, 100, 116, 139)))
            {
                g.DrawString("100%", Theme.MicroFont, gb, plot.Left, plot.Top - Ui.SF(1f));
                g.DrawString("50%", Theme.MicroFont, gb, plot.Left, plot.Y + plot.Height * 0.5f - Ui.SF(1f));
            }

            if (_vramHistory.Count < 2)
            {
                using (SolidBrush tb = new SolidBrush(Theme.TextMuted))
                {
                    StringFormat sf = new StringFormat();
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("采样中…", Theme.MicroFont, tb, plot, sf);
                }
                return;
            }

            int n = _vramHistory.Count;
            PointF[] vPts = new PointF[n];
            PointF[] uPts = new PointF[n];
            for (int i = 0; i < n; i++)
            {
                float x = plot.Left + (plot.Width * i / (float)(MaxSamples - 1));
                if (n < MaxSamples)
                    x = plot.Right - (plot.Width * (n - 1 - i) / (float)(MaxSamples - 1));
                float vy = plot.Bottom - plot.Height * (_vramHistory[i] / 100f);
                float uy = plot.Bottom - plot.Height * (_utilHistory[i] / 100f);
                vPts[i] = new PointF(x, vy);
                uPts[i] = new PointF(x, uy);
            }

            // Filled area for VRAM
            using (GraphicsPath area = new GraphicsPath())
            {
                area.AddLine(vPts[0].X, plot.Bottom, vPts[0].X, vPts[0].Y);
                area.AddLines(vPts);
                area.AddLine(vPts[n - 1].X, vPts[n - 1].Y, vPts[n - 1].X, plot.Bottom);
                area.CloseFigure();
                using (LinearGradientBrush fill = new LinearGradientBrush(plot, Theme.WithAlpha(Theme.GreenBright, 68), Theme.WithAlpha(Theme.GreenBright, 4), LinearGradientMode.Vertical))
                    g.FillPath(fill, area);
            }
            using (Pen vp = new Pen(Theme.GreenBright, Math.Max(1.3f, Ui.SF(1.6f))))
            {
                vp.LineJoin = LineJoin.Round;
                g.DrawLines(vp, vPts);
            }
            using (Pen up = new Pen(Theme.WithAlpha(Theme.Cyan, 210), Math.Max(1.0f, Ui.SF(1.2f))))
            {
                up.LineJoin = LineJoin.Round;
                g.DrawLines(up, uPts);
            }
            // Latest sample dot
            PointF lastV = vPts[n - 1];
            using (SolidBrush halo = new SolidBrush(Theme.WithAlpha(Theme.GreenBright, 75)))
                g.FillEllipse(halo, lastV.X - Ui.SF(4.5f), lastV.Y - Ui.SF(4.5f), Ui.SF(9f), Ui.SF(9f));
            using (SolidBrush db = new SolidBrush(Theme.GreenBright))
                g.FillEllipse(db, lastV.X - Ui.SF(2.5f), lastV.Y - Ui.SF(2.5f), Ui.SF(5f), Ui.SF(5f));
        }
    }

    internal class ServiceRowControl : Control
    {
        public string ServiceName = "";
        public string StateText = "--";
        public string DetailText = "";
        public Color AccentColor = Theme.TextMuted;
        public float InlineProgress = -1f; // >= 0 draws mini progress bar on bottom-right
        public string InlineProgressText = "";
        private bool _hover;

        public ServiceRowControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Card;
        }

        public void SetData(ServiceStatus st)
        {
            ServiceName = st.Name;
            StateText = st.StateText;
            DetailText = st.Detail;
            AccentColor = st.Color;
            InlineProgress = st.InlineProgress;
            InlineProgressText = st.InlineProgressText;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.PrepareGraphics(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);

            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath p = Theme.RoundedRect(r, Ui.SF(9f)))
            {
                using (SolidBrush br = new SolidBrush(_hover ? Theme.RowHover : Theme.RowBg)) g.FillPath(br, p);
                // Left slim accent stripe clipped to rounded rect
                Region old = g.Clip;
                g.SetClip(p);
                Color barCol = AccentColor == Theme.TextDim ? Theme.TextMuted : AccentColor;
                using (SolidBrush ab = new SolidBrush(Theme.WithAlpha(barCol, 220)))
                    g.FillRectangle(ab, r.X, r.Y, Ui.SF(3.5f), r.Height);
                g.Clip = old;
                using (Pen pen = new Pen(_hover ? Color.FromArgb(56, 72, 102) : Theme.RowBorder, 1f)) g.DrawPath(pen, p);
            }

            float leftX = Ui.SF(15f);
            float rightPad = Ui.SF(12f);

            // Right status pill (vertically centered in row)
            SizeF stSz = g.MeasureString(StateText, Theme.MicroBoldFont);
            float pillW = Math.Max(Ui.SF(70f), stSz.Width + Ui.SF(26f));
            float pillH = Ui.SF(21f);
            float pillY = InlineProgress >= 0f ? Ui.SF(7f) : (Height - pillH) * 0.5f;
            RectangleF pillR = new RectangleF(Width - rightPad - pillW, pillY, pillW, pillH);
            bool muted = AccentColor == Theme.TextDim || AccentColor == Theme.TextMuted;
            Color pillFill = muted ? Color.FromArgb(30, 39, 56) : Theme.WithAlpha(AccentColor, 32);
            Color pillBorder = muted ? Color.FromArgb(52, 65, 88) : Theme.WithAlpha(AccentColor, 115);
            Color pillTxt = muted ? Theme.TextDim : AccentColor;
            Theme.DrawPill(g, pillR, pillFill, pillBorder, StateText, Theme.MicroBoldFont, pillTxt, true, muted ? Theme.TextMuted : AccentColor);

            float textBlockH = Ui.SF(36f);
            float nameY = Math.Max(Ui.SF(4f), (Height - textBlockH) * 0.5f - Ui.SF(1f));
            float detailY = nameY + Ui.SF(20f);

            // Name
            using (SolidBrush nb = new SolidBrush(Theme.TextMain))
            {
                StringFormat sf = new StringFormat();
                sf.FormatFlags = StringFormatFlags.NoWrap;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                g.DrawString(ServiceName, Theme.BodyBoldFont, nb, new RectangleF(leftX, nameY, Math.Max(10f, pillR.Left - leftX - Ui.SF(8f)), Ui.SF(20f)), sf);
            }

            // Optional mini inline progress bar (Whisper coverage)
            float detailMaxW = pillR.Left - leftX - Ui.SF(10f);
            if (InlineProgress >= 0f)
            {
                float barW = Math.Min(Ui.SF(118f), Math.Max(Ui.SF(68f), Width * 0.20f));
                float barH = Ui.SF(5f);
                float barY = detailY + Ui.SF(6f);
                RectangleF br = new RectangleF(Width - rightPad - barW, barY, barW, barH);
                using (GraphicsPath tp = Theme.RoundedRect(br, barH * 0.5f))
                using (SolidBrush tbr = new SolidBrush(Theme.TrackBg)) g.FillPath(tbr, tp);
                float fw = br.Width * Math.Max(0f, Math.Min(1f, InlineProgress));
                if (fw > 1f)
                {
                    RectangleF fr = new RectangleF(br.X, br.Y, Math.Max(barH, fw), barH);
                    using (GraphicsPath fp = Theme.RoundedRect(fr, barH * 0.5f))
                    using (SolidBrush fbr = new SolidBrush(InlineProgress >= 0.999f ? Theme.GreenBright : Theme.Cyan)) g.FillPath(fbr, fp);
                }
                if (!string.IsNullOrEmpty(InlineProgressText))
                {
                    SizeF psz = g.MeasureString(InlineProgressText, Theme.MicroFont);
                    using (SolidBrush pb = new SolidBrush(Theme.TextMuted))
                        g.DrawString(InlineProgressText, Theme.MicroFont, pb, br.Left - psz.Width - Ui.SF(6f), detailY + Ui.SF(1f));
                    detailMaxW = Math.Max(60f, br.Left - psz.Width - Ui.SF(14f) - leftX);
                }
                else
                {
                    detailMaxW = Math.Max(60f, br.Left - Ui.SF(12f) - leftX);
                }
            }

            Color detailCol = (DetailText.Contains("被占用") || DetailText.Contains("跳过") || DetailText.Contains("未配置")) ? Theme.AmberBright : Theme.TextMuted;
            using (SolidBrush db = new SolidBrush(detailCol))
            {
                StringFormat sf = new StringFormat();
                sf.FormatFlags = StringFormatFlags.NoWrap;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                g.DrawString(DetailText, Theme.MicroFont, db, new RectangleF(leftX, detailY, Math.Max(10f, detailMaxW), Ui.SF(17f)), sf);
            }
        }
    }

    internal abstract class DarkScrollView : Control
    {
        protected float ScrollY = 0f;
        protected float ContentHeight = 0f;
        private bool _draggingThumb;
        private float _dragStartY;
        private float _dragStartScroll;
        private bool _thumbHover;
        private RectangleF _thumbRect;
        private bool _stickToBottom = false;

        protected DarkScrollView(bool stickToBottom)
        {
            _stickToBottom = stickToBottom;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Theme.SubSurface;
        }

        protected float MaxScroll
        {
            get { return Math.Max(0f, ContentHeight - ClientSize.Height + Ui.SF(2f)); }
        }

        protected bool IsNearBottom
        {
            get { return MaxScroll <= 1f || ScrollY >= MaxScroll - Ui.SF(18f); }
        }

        protected void ClampScroll()
        {
            float ms = MaxScroll;
            if (ScrollY > ms) ScrollY = ms;
            if (ScrollY < 0f) ScrollY = 0f;
        }

        protected void ScrollToBottom()
        {
            ScrollY = MaxScroll;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            float step = Ui.SF(42f);
            ScrollY -= (e.Delta / 120f) * step;
            ClampScroll();
            Invalidate();
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left && _thumbRect.Width > 0 && _thumbRect.Contains(e.Location))
            {
                _draggingThumb = true;
                _dragStartY = e.Y;
                _dragStartScroll = ScrollY;
                Capture = true;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_draggingThumb)
            {
                float trackH = Math.Max(1f, Height - Ui.SF(12f) - _thumbRect.Height);
                float dy = e.Y - _dragStartY;
                ScrollY = _dragStartScroll + (dy / trackH) * MaxScroll;
                ClampScroll();
                Invalidate();
            }
            else
            {
                bool hit = _thumbRect.Width > 0 && _thumbRect.Contains(e.Location);
                if (hit != _thumbHover)
                {
                    _thumbHover = hit;
                    Invalidate();
                }
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_draggingThumb)
            {
                _draggingThumb = false;
                Capture = false;
                Invalidate();
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (_thumbHover && !_draggingThumb)
            {
                _thumbHover = false;
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnResize(EventArgs e)
        {
            bool wasBottom = _stickToBottom && IsNearBottom;
            base.OnResize(e);
            if (wasBottom) ScrollToBottom();
            else ClampScroll();
        }

        protected void DrawScrollbar(Graphics g)
        {
            float ms = MaxScroll;
            if (ms <= 1f || ContentHeight <= Height)
            {
                _thumbRect = RectangleF.Empty;
                return;
            }
            float padY = Ui.SF(6f);
            float trackH = Height - padY * 2f;
            float thumbW = (_thumbHover || _draggingThumb) ? Ui.SF(6.5f) : Ui.SF(4.5f);
            float thumbH = Math.Max(Ui.SF(24f), trackH * (Height / ContentHeight));
            float frac = ScrollY / ms;
            float thumbY = padY + (trackH - thumbH) * frac;
            float thumbX = Width - thumbW - Ui.SF(4f);
            _thumbRect = new RectangleF(thumbX - Ui.SF(4f), thumbY, thumbW + Ui.SF(8f), thumbH);

            RectangleF visual = new RectangleF(thumbX, thumbY, thumbW, thumbH);
            Color col = (_thumbHover || _draggingThumb) ? Color.FromArgb(190, 148, 163, 184) : Color.FromArgb(128, 100, 116, 139);
            using (GraphicsPath tp = Theme.RoundedRect(visual, thumbW * 0.5f))
            using (SolidBrush br = new SolidBrush(col))
                g.FillPath(br, tp);
        }

        protected void DrawRoundedSurface(Graphics g)
        {
            g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (GraphicsPath p = Theme.RoundedRect(r, Ui.SF(8f)))
            {
                using (SolidBrush br = new SolidBrush(Theme.SubSurface)) g.FillPath(br, p);
                using (Pen pen = new Pen(Theme.RowBorder, 1f)) g.DrawPath(pen, p);
            }
        }
    }

    internal class OtherGpuItem
    {
        public string RawName = "";
        public string FriendlyName = "";
        public int Count;
        public int VramMb = -1; // -1 if driver reports [N/A]
        public List<int> Pids = new List<int>();
    }

    internal class OtherGpuListControl : DarkScrollView
    {
        private List<OtherGpuItem> _items = new List<OtherGpuItem>();
        private int _hoverIdx = -1;
        private readonly ToolTip _tip = new ToolTip();

        public OtherGpuListControl() : base(false)
        {
            _tip.InitialDelay = 300;
            _tip.ReshowDelay = 120;
        }

        public void SetItems(List<OtherGpuItem> items)
        {
            _items = items ?? new List<OtherGpuItem>();
            ContentHeight = _items.Count * Ui.SF(30f) + Ui.SF(12f);
            ClampScroll();
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int idx = (int)Math.Floor((e.Y + ScrollY - Ui.SF(6f)) / Ui.SF(30f));
            if (idx < 0 || idx >= _items.Count || e.X > Width - Ui.SF(14f)) idx = -1;
            if (idx != _hoverIdx)
            {
                _hoverIdx = idx;
                if (idx >= 0)
                {
                    OtherGpuItem it = _items[idx];
                    string pids = it.Pids.Count > 0 ? string.Join(", ", it.Pids.Take(6).Select(delegate(int x) { return x.ToString(); }).ToArray()) : "";
                    string t = it.RawName + (it.Count > 1 ? (" (共 " + it.Count + " 个进程)") : "") + (pids != "" ? ("\nPID: " + pids) : "");
                    if (it.VramMb >= 0) t += string.Format("\nCUDA/计算显存: {0} MB", it.VramMb);
                    _tip.SetToolTip(this, t);
                }
                else
                {
                    _tip.SetToolTip(this, "");
                }
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverIdx = -1;
            base.OnMouseLeave(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.PrepareGraphics(g);
            DrawRoundedSurface(g);

            if (_items.Count == 0)
            {
                using (SolidBrush br = new SolidBrush(Theme.TextMuted))
                {
                    StringFormat sf = new StringFormat();
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString("当前无其他 GPU 进程", Theme.SmallFont, br, ClientRectangle, sf);
                }
                return;
            }

            RectangleF clipR = new RectangleF(Ui.SF(4f), Ui.SF(4f), Width - Ui.SF(8f), Height - Ui.SF(8f));
            Region old = g.Clip;
            g.SetClip(clipR);

            float rowH = Ui.SF(28f);
            float step = Ui.SF(30f);
            float startY = Ui.SF(6f) - ScrollY;
            for (int i = 0; i < _items.Count; i++)
            {
                float y = startY + i * step;
                if (y + rowH < 0 || y > Height) continue;
                OtherGpuItem it = _items[i];
                RectangleF rr = new RectangleF(Ui.SF(6f), y, Width - Ui.SF(20f), rowH);
                if (i == _hoverIdx)
                {
                    using (GraphicsPath hp = Theme.RoundedRect(rr, Ui.SF(6f)))
                    using (SolidBrush hb = new SolidBrush(Theme.RowHover))
                        g.FillPath(hb, hp);
                }

                // Shield/dot marker
                using (SolidBrush db = new SolidBrush(Color.FromArgb(140, 100, 116, 139)))
                    g.FillEllipse(db, rr.X + Ui.SF(7f), rr.Y + (rr.Height - Ui.SF(5f)) * 0.5f, Ui.SF(5f), Ui.SF(5f));

                float rightEdge = rr.Right - Ui.SF(4f);
                if (it.VramMb >= 0)
                {
                    string vt = it.VramMb >= 1024 ? string.Format("{0:F1}G", it.VramMb / 1024.0) : (it.VramMb + "M");
                    SizeF vs = g.MeasureString(vt, Theme.MicroBoldFont);
                    RectangleF vr = new RectangleF(rightEdge - vs.Width - Ui.SF(10f), rr.Y + Ui.SF(5f), vs.Width + Ui.SF(10f), Ui.SF(18f));
                    Theme.DrawPill(g, vr, Theme.WithAlpha(Theme.Cyan, 28), Theme.WithAlpha(Theme.Cyan, 90), vt, Theme.MicroBoldFont, Theme.Cyan, false, Theme.Cyan);
                    rightEdge = vr.Left - Ui.SF(6f);
                }
                if (it.Count > 1)
                {
                    string ct = "×" + it.Count;
                    SizeF cs = g.MeasureString(ct, Theme.MicroBoldFont);
                    RectangleF cr = new RectangleF(rightEdge - cs.Width - Ui.SF(10f), rr.Y + Ui.SF(5f), cs.Width + Ui.SF(10f), Ui.SF(18f));
                    Theme.DrawPill(g, cr, Color.FromArgb(30, 41, 59), Color.FromArgb(51, 65, 85), ct, Theme.MicroBoldFont, Theme.TextDim, false, Color.Transparent);
                    rightEdge = cr.Left - Ui.SF(6f);
                }

                float nameX = rr.X + Ui.SF(18f);
                float nameW = Math.Max(10f, rightEdge - nameX);
                using (SolidBrush nb = new SolidBrush(Theme.TextBody))
                {
                    StringFormat sf = new StringFormat();
                    sf.LineAlignment = StringAlignment.Center;
                    sf.FormatFlags = StringFormatFlags.NoWrap;
                    sf.Trimming = StringTrimming.EllipsisCharacter;
                    g.DrawString(it.FriendlyName, Theme.SmallFont, nb, new RectangleF(nameX, rr.Y, nameW, rr.Height), sf);
                }
            }

            g.Clip = old;
            DrawScrollbar(g);
        }
    }

    internal class LogEntry
    {
        public string Timestamp = "";
        public string Text = "";
        public Color TextColor = Theme.TextBody;
    }

    internal class DarkLogControl : DarkScrollView
    {
        private readonly List<LogEntry> _entries = new List<LogEntry>();
        private readonly List<float> _entryY = new List<float>();
        private readonly List<float> _entryH = new List<float>();
        private float _lastMeasureWidth = -1f;
        private bool _dirtyLayout = true;

        public DarkLogControl() : base(true) { }

        public void AppendEntry(string ts, string text, Color col)
        {
            bool atBottom = IsNearBottom;
            _entries.Add(new LogEntry { Timestamp = ts, Text = text, TextColor = col });
            while (_entries.Count > 320) _entries.RemoveAt(0);
            _dirtyLayout = true;
            if (IsHandleCreated)
            {
                using (Graphics g = CreateGraphics()) MeasureIfNeeded(g);
                if (atBottom) ScrollToBottom();
                else ClampScroll();
                Invalidate();
            }
        }

        public void Clear()
        {
            _entries.Clear();
            _dirtyLayout = true;
            ContentHeight = 0;
            ScrollY = 0;
            Invalidate();
        }

        public string GetAllText()
        {
            StringBuilder sb = new StringBuilder();
            foreach (LogEntry e in _entries)
            {
                sb.AppendLine("[" + e.Timestamp + "] " + e.Text);
            }
            return sb.ToString();
        }

        protected override void OnResize(EventArgs e)
        {
            _dirtyLayout = true;
            base.OnResize(e);
            Invalidate();
        }

        private void MeasureIfNeeded(Graphics g)
        {
            float innerW = Math.Max(40f, Width - Ui.SF(26f));
            if (!_dirtyLayout && Math.Abs(innerW - _lastMeasureWidth) < 1f) return;
            _dirtyLayout = false;
            _lastMeasureWidth = innerW;
            _entryY.Clear();
            _entryH.Clear();

            float y = Ui.SF(8f);
            float tsW = Ui.SF(54f);
            float textW = Math.Max(30f, innerW - tsW);
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            StringFormat sf = new StringFormat();
            sf.Trimming = StringTrimming.Character;
            foreach (LogEntry e in _entries)
            {
                SizeF sz = g.MeasureString(e.Text, Theme.LogFont, (int)Math.Ceiling(textW), sf);
                float h = Math.Max(Ui.SF(18f), sz.Height + Ui.SF(4f));
                _entryY.Add(y);
                _entryH.Add(h);
                y += h + Ui.SF(3f);
            }
            ContentHeight = y + Ui.SF(6f);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.PrepareGraphics(g);
            DrawRoundedSurface(g);
            bool wasDirty = _dirtyLayout;
            bool wasBottom = IsNearBottom;
            MeasureIfNeeded(g);
            if (wasDirty && wasBottom) ScrollY = MaxScroll;

            RectangleF clipR = new RectangleF(Ui.SF(4f), Ui.SF(4f), Width - Ui.SF(8f), Height - Ui.SF(8f));
            Region old = g.Clip;
            g.SetClip(clipR);

            float tsX = Ui.SF(10f);
            float tsW = Ui.SF(54f);
            float textX = tsX + tsW;
            float textW = Math.Max(30f, Width - textX - Ui.SF(16f));

            using (SolidBrush tsBr = new SolidBrush(Theme.TextMuted))
            {
                for (int i = 0; i < _entries.Count && i < _entryY.Count; i++)
                {
                    float y = _entryY[i] - ScrollY;
                    float h = _entryH[i];
                    if (y + h < 0 || y > Height) continue;
                    LogEntry en = _entries[i];
                    g.DrawString(en.Timestamp, Theme.MicroFont, tsBr, new RectangleF(tsX, y + Ui.SF(1.5f), tsW, Ui.SF(16f)));
                    using (SolidBrush tb = new SolidBrush(en.TextColor))
                    {
                        g.DrawString(en.Text, Theme.LogFont, tb, new RectangleF(textX, y, textW, h + Ui.SF(2f)));
                    }
                }
            }

            g.Clip = old;
            DrawScrollbar(g);
        }
    }

    internal class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable()) { }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? (e.Item.Selected ? Color.White : Theme.TextBody) : Theme.TextMuted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(e.ImageRectangle.X + 2, e.ImageRectangle.Y + 2, 14, 14);
            using (GraphicsPath p = Theme.RoundedRect(r, 3))
            using (SolidBrush br = new SolidBrush(Theme.WithAlpha(Theme.Green, 50)))
            using (Pen pen = new Pen(Theme.GreenBright, 1f))
            {
                g.FillPath(br, p);
                g.DrawPath(pen, p);
            }
            using (Pen cp = new Pen(Theme.GreenBright, 1.8f))
            {
                cp.StartCap = LineCap.Round;
                cp.EndCap = LineCap.Round;
                g.DrawLine(cp, r.X + 3, r.Y + 7, r.X + 6, r.Y + 10);
                g.DrawLine(cp, r.X + 6, r.Y + 10, r.X + 11, r.Y + 4);
            }
        }
    }

    internal class DarkColorTable : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Color.FromArgb(20, 27, 40); } }
        public override Color MenuBorder { get { return Color.FromArgb(44, 56, 78); } }
        public override Color MenuItemSelected { get { return Color.FromArgb(37, 50, 74); } }
        public override Color MenuItemBorder { get { return Color.FromArgb(56, 74, 106); } }
        public override Color ImageMarginGradientBegin { get { return Color.FromArgb(20, 27, 40); } }
        public override Color ImageMarginGradientMiddle { get { return Color.FromArgb(20, 27, 40); } }
        public override Color ImageMarginGradientEnd { get { return Color.FromArgb(20, 27, 40); } }
        public override Color SeparatorDark { get { return Color.FromArgb(38, 49, 68); } }
        public override Color SeparatorLight { get { return Color.FromArgb(20, 27, 40); } }
    }

    internal class ProcInfo
    {
        public int Pid;
        public int ParentPid;
        public string Name = "";
        public string CommandLine = "";
        public string ExePath = "";
    }

    internal class ServiceStatus
    {
        public string Name = "";
        public string StateText = "";
        public Color Color = Theme.TextMain;
        public string Detail = "";
        public float InlineProgress = -1f;
        public string InlineProgressText = "";
    }

    internal class StatusSnapshot
    {
        public bool GpuValid;
        public string GpuName = "NVIDIA GPU";
        public string GpuDriver = "";
        public int GpuUsedMb, GpuTotalMb, GpuFreeMb, GpuUtil;
        public int GpuTemp;
        public double GpuPowerDrawW;
        public double GpuPowerLimitW;
        public int GpuFanPct = -1;
        public double GpuUsedGb { get { return GpuUsedMb / 1024.0; } }
        public double GpuTotalGb { get { return GpuTotalMb / 1024.0; } }
        public double GpuFreeGb { get { return GpuFreeMb / 1024.0; } }

        public bool GatewayRunning;
        public int GatewayPid;
        public string ActiveBackend = "";
        public int GatewayIdleUnloadSec;
        public double GatewayLastUsedSec = -1;
        public List<ProcInfo> BackendProcs = new List<ProcInfo>();
        public List<int> BackendPids
        {
            get { return BackendProcs.Select(delegate(ProcInfo p) { return p.Pid; }).ToList(); }
        }
        public List<int> StandalonePorts = new List<int>();
        public bool EmbeddingRunning;
        public int EmbeddingPid;
        public string Port8082OtherText = "";

        public int WhisperWorkerCount;
        public int WhisperPolicyWorkers;
        public List<int> WhisperShardIds = new List<int>();
        public string WhisperMode = "unknown";
        public string WhisperDetail = "";
        public int CovTotal, CovCovered, CovRemaining, CovAdopted;

        public List<OtherGpuItem> OtherGpuItems = new List<OtherGpuItem>();
        public List<ServiceStatus> Rows = new List<ServiceStatus>();
        public bool AnyManagedGpuBusy;
    }

    internal class LastState
    {
        public string SavedAt = "";
        public bool Gateway = false;
        public string ActiveBackend = "";
        public bool Embedding = false;
        public bool Whisper = false;
        public List<int> StandalonePorts = new List<int>();
    }

    internal class AppSettings
    {
        public bool HotkeysEnabled = true;
        public bool AutoStart = false;
        public bool CloseToTray = true;
    }

    internal class AppConfig
    {
        public string GatewayUrl = "http://127.0.0.1:8081";
        public int GatewayPort = 8081;
        public string GatewayStartScript = "";
        public string GatewayKeyword = "gateway.py";
        public List<int> BackendPorts = new List<int> { 18081, 18082, 18083, 18084, 18085, 18086, 18087, 18088, 18089 };
        public List<int> StandalonePorts = new List<int> { 8083, 8085 };
        public Dictionary<string, string> StandaloneScripts = new Dictionary<string, string>();
        public int EmbeddingPort = 8082;
        public string EmbeddingStartScript = "";
        public string EmbeddingKeyword = "embedding_server.py";

        public string TaskName = "字幕 / GPU 后台任务";
        public string TaskBaseDir = "";
        public string TaskRunDir = "";
        public string TaskCtlScript = "";
        public string TaskProcessKeyword = "run_subtitles_gpu.py";
        public List<string> TaskHelperKeywords = new List<string> { "supervise_gpu_run.ps1", "pause_guard.ps1", "watch_gpu_run.ps1", "whisper_ctl.ps1" };
        public string TaskShardRegex = @"run_subtitles_gpu\.py""?\s+(\d+)\s+(\d+)";
        public string TaskMediaRegex = "";
        public List<string> TaskIgnoreDirs = new List<string> { "_scan", "_tmp" };
        public List<string> TaskIgnorePrefixes = new List<string>();
        public string TaskAdoptedFile = "adopted_online.json";
        public int TaskMaxShards = 3;

        public bool PowerRestoreEnabled = false;
        public int PowerDefaultWatts = 360;
        public int PowerCappedThresholdWatts = 350;
        public string PowerTargetFile = "";
        public string PowerRestoreTaskName = "";

        public string DefaultWarmupModel = "";
        public string ClientName = "本地 AI 客户端";
        public List<string> ProtectedProcessNames = new List<string> {
            "qq.exe", "wechat.exe", "weixin.exe", "explorer.exe",
            "msedge.exe", "chrome.exe", "firefox.exe", "steam.exe",
            "steamwebhelper.exe", "dwm.exe", "shellhost.exe", "systemsettings.exe"
        };
        public List<string> ProtectedCmdKeywords = new List<string>();
        public List<string> BackendProcessPrefixes = new List<string> { "strata", "basalt", "llama-server", "ollama_llama_server", "koboldcpp" };
        public List<string> BackendCmdKeywords = new List<string> { "llama", "vllm", "strata", "basalt" };
        public string WrapperParentRegex = @"run-gateway-service\.ps1|start-gateway\.ps1|start-strata-|start-nano-|start-basalt-|strata\.cmd|run_subtitles_gpu";
    }

    internal class Service
    {
        public readonly string InstallDir;
        public readonly string StateDir;
        public readonly string ConfigFile;
        public readonly string SnapshotFile;
        public readonly string SettingsFile;
        public readonly string LogFile;
        public readonly AppConfig Config;
        public readonly string WhisperBase;
        public readonly string WhisperRun;
        public readonly string WhisperCtl;
        private readonly object _coverageLock = new object();
        private readonly object _logFileLock = new object();
        private DateTime _lastCoverageTime = DateTime.MinValue;
        private int _covTotal, _covCovered, _covRemaining, _covLegacy, _covAdopted;

        public Service()
        {
            InstallDir = Path.GetDirectoryName(Application.ExecutablePath);
            StateDir = Path.Combine(InstallDir, "state");
            Directory.CreateDirectory(StateDir);
            ConfigFile = Path.Combine(StateDir, "config.json");
            SnapshotFile = Path.Combine(StateDir, "last_state.json");
            SettingsFile = Path.Combine(StateDir, "settings.json");
            LogFile = Path.Combine(StateDir, "guardian.log");
            Config = LoadConfig();
            WhisperBase = Config.TaskBaseDir ?? "";
            WhisperRun = Config.TaskRunDir ?? "";
            WhisperCtl = Config.TaskCtlScript ?? "";
        }

        private AppConfig LoadConfig()
        {
            AppConfig cfg = new AppConfig();
            try
            {
                if (!File.Exists(ConfigFile)) return cfg;
                JavaScriptSerializer js = new JavaScriptSerializer();
                Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(ConfigFile, Encoding.UTF8));
                if (d == null) return cfg;
                cfg.GatewayUrl = GetStr(d, "gatewayUrl", cfg.GatewayUrl).TrimEnd('/');
                cfg.GatewayPort = GetInt(d, "gatewayPort", cfg.GatewayPort);
                cfg.GatewayStartScript = GetStr(d, "gatewayStartScript", cfg.GatewayStartScript);
                cfg.GatewayKeyword = GetStr(d, "gatewayKeyword", cfg.GatewayKeyword);
                cfg.BackendPorts = GetIntList(d, "backendPorts", cfg.BackendPorts);
                cfg.StandalonePorts = GetIntList(d, "standalonePorts", cfg.StandalonePorts);
                cfg.StandaloneScripts = GetStrDict(d, "standaloneScripts", cfg.StandaloneScripts);
                cfg.EmbeddingPort = GetInt(d, "embeddingPort", cfg.EmbeddingPort);
                cfg.EmbeddingStartScript = GetStr(d, "embeddingStartScript", cfg.EmbeddingStartScript);
                cfg.EmbeddingKeyword = GetStr(d, "embeddingKeyword", cfg.EmbeddingKeyword);

                cfg.TaskName = GetStr(d, "taskName", cfg.TaskName);
                cfg.TaskBaseDir = GetStr(d, "taskBaseDir", cfg.TaskBaseDir);
                cfg.TaskRunDir = GetStr(d, "taskRunDir", cfg.TaskRunDir);
                cfg.TaskCtlScript = GetStr(d, "taskCtlScript", cfg.TaskCtlScript);
                cfg.TaskProcessKeyword = GetStr(d, "taskProcessKeyword", cfg.TaskProcessKeyword);
                cfg.TaskHelperKeywords = GetStrList(d, "taskHelperKeywords", cfg.TaskHelperKeywords);
                cfg.TaskShardRegex = GetStr(d, "taskShardRegex", cfg.TaskShardRegex);
                cfg.TaskMediaRegex = GetStr(d, "taskMediaRegex", cfg.TaskMediaRegex);
                cfg.TaskIgnoreDirs = GetStrList(d, "taskIgnoreDirs", cfg.TaskIgnoreDirs);
                cfg.TaskIgnorePrefixes = GetStrList(d, "taskIgnorePrefixes", cfg.TaskIgnorePrefixes);
                cfg.TaskAdoptedFile = GetStr(d, "taskAdoptedFile", cfg.TaskAdoptedFile);
                cfg.TaskMaxShards = Math.Max(1, GetInt(d, "taskMaxShards", cfg.TaskMaxShards));

                cfg.PowerRestoreEnabled = GetBool(d, "powerRestoreEnabled", cfg.PowerRestoreEnabled);
                cfg.PowerDefaultWatts = GetInt(d, "powerDefaultWatts", cfg.PowerDefaultWatts);
                cfg.PowerCappedThresholdWatts = GetInt(d, "powerCappedThresholdWatts", cfg.PowerCappedThresholdWatts);
                cfg.PowerTargetFile = GetStr(d, "powerTargetFile", cfg.PowerTargetFile);
                cfg.PowerRestoreTaskName = GetStr(d, "powerRestoreTaskName", cfg.PowerRestoreTaskName);

                cfg.DefaultWarmupModel = GetStr(d, "defaultWarmupModel", cfg.DefaultWarmupModel);
                cfg.ClientName = GetStr(d, "clientName", cfg.ClientName);
                cfg.ProtectedProcessNames = GetStrList(d, "protectedProcessNames", cfg.ProtectedProcessNames);
                cfg.ProtectedCmdKeywords = GetStrList(d, "protectedCmdKeywords", cfg.ProtectedCmdKeywords);
                cfg.BackendProcessPrefixes = GetStrList(d, "backendProcessPrefixes", cfg.BackendProcessPrefixes);
                cfg.BackendCmdKeywords = GetStrList(d, "backendCmdKeywords", cfg.BackendCmdKeywords);
                cfg.WrapperParentRegex = GetStr(d, "wrapperParentRegex", cfg.WrapperParentRegex);
            }
            catch { }
            return cfg;
        }

        private static string GetStr(Dictionary<string, object> d, string key, string fallback)
        {
            if (d.ContainsKey(key) && d[key] != null) return Convert.ToString(d[key]);
            return fallback;
        }

        private static int GetInt(Dictionary<string, object> d, string key, int fallback)
        {
            if (d.ContainsKey(key) && d[key] != null)
            {
                try { return Convert.ToInt32(d[key]); } catch { }
            }
            return fallback;
        }

        private static bool GetBool(Dictionary<string, object> d, string key, bool fallback)
        {
            if (d.ContainsKey(key) && d[key] != null)
            {
                try { return Convert.ToBoolean(d[key]); } catch { }
            }
            return fallback;
        }

        private static List<string> GetStrList(Dictionary<string, object> d, string key, List<string> fallback)
        {
            if (d.ContainsKey(key) && d[key] is System.Collections.ArrayList)
            {
                List<string> res = new List<string>();
                foreach (object item in (System.Collections.ArrayList)d[key])
                {
                    if (item != null) res.Add(Convert.ToString(item));
                }
                return res;
            }
            return fallback;
        }

        private static List<int> GetIntList(Dictionary<string, object> d, string key, List<int> fallback)
        {
            if (d.ContainsKey(key) && d[key] is System.Collections.ArrayList)
            {
                List<int> res = new List<int>();
                foreach (object item in (System.Collections.ArrayList)d[key])
                {
                    try { res.Add(Convert.ToInt32(item)); } catch { }
                }
                return res;
            }
            return fallback;
        }

        private static Dictionary<string, string> GetStrDict(Dictionary<string, object> d, string key, Dictionary<string, string> fallback)
        {
            if (d.ContainsKey(key) && d[key] is Dictionary<string, object>)
            {
                Dictionary<string, string> res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, object> kv in (Dictionary<string, object>)d[key])
                {
                    if (kv.Value != null) res[kv.Key] = Convert.ToString(kv.Value);
                }
                return res;
            }
            return fallback;
        }

        public void AppendLogFile(string formattedLine)
        {
            lock (_logFileLock)
            {
                try
                {
                    if (File.Exists(LogFile) && new FileInfo(LogFile).Length > 2 * 1024 * 1024)
                    {
                        byte[] bytes = File.ReadAllBytes(LogFile);
                        int keep = 512 * 1024;
                        int start = Math.Max(0, bytes.Length - keep);
                        while (start < bytes.Length && bytes[start] != (byte)'\n') start++;
                        if (start < bytes.Length) start++;
                        string tail = Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
                        File.WriteAllText(LogFile, "[日志自动滚动截断，保留最近 512 KB]\r\n" + tail, Encoding.UTF8);
                    }
                    File.AppendAllText(LogFile, formattedLine + Environment.NewLine, Encoding.UTF8);
                }
                catch { }
            }
        }

        public AppSettings LoadSettings()
        {
            try
            {
                if (File.Exists(SettingsFile))
                {
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(SettingsFile, Encoding.UTF8));
                    AppSettings st = new AppSettings();
                    if (d != null)
                    {
                        if (d.ContainsKey("HotkeysEnabled")) st.HotkeysEnabled = Convert.ToBoolean(d["HotkeysEnabled"]);
                        if (d.ContainsKey("AutoStart")) st.AutoStart = Convert.ToBoolean(d["AutoStart"]);
                        if (d.ContainsKey("CloseToTray")) st.CloseToTray = Convert.ToBoolean(d["CloseToTray"]);
                    }
                    return st;
                }
            }
            catch { }
            return new AppSettings();
        }

        public void SaveSettings(AppSettings st)
        {
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                string json = js.Serialize(new Dictionary<string, object>
                {
                    { "HotkeysEnabled", st.HotkeysEnabled },
                    { "AutoStart", st.AutoStart },
                    { "CloseToTray", st.CloseToTray }
                });
                File.WriteAllText(SettingsFile, json, Encoding.UTF8);
                SetAutoStart(st.AutoStart);
            }
            catch { }
        }

        public LastState ReadSnapshotPreview()
        {
            try
            {
                if (File.Exists(SnapshotFile))
                {
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    return js.Deserialize<LastState>(File.ReadAllText(SnapshotFile, Encoding.UTF8));
                }
            }
            catch { }
            return null;
        }

        public void SetAutoStart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key != null)
                    {
                        string val = "\"" + Application.ExecutablePath + "\" --minimized";
                        if (enable) key.SetValue("GpuGuardian", val);
                        else key.DeleteValue("GpuGuardian", false);
                    }
                }
            }
            catch { }
        }

        public static bool ContainsCi(string s, string sub)
        {
            return s != null && s.IndexOf(sub, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private bool IsProtectedProc(ProcInfo p)
        {
            string n = (p.Name ?? "").ToLowerInvariant();
            string cl = p.CommandLine ?? "";
            foreach (string pn in Config.ProtectedProcessNames)
            {
                if (!string.IsNullOrEmpty(pn) && n == pn.ToLowerInvariant()) return true;
            }
            foreach (string kw in Config.ProtectedCmdKeywords)
            {
                if (!string.IsNullOrEmpty(kw) && ContainsCi(cl, kw)) return true;
            }
            return false;
        }

        private bool IsWhisperProc(ProcInfo p)
        {
            if (IsProtectedProc(p) || string.IsNullOrEmpty(Config.TaskProcessKeyword)) return false;
            return ContainsCi(p.CommandLine, Config.TaskProcessKeyword);
        }

        private bool IsWhisperHelper(ProcInfo p)
        {
            string cl = p.CommandLine ?? "";
            if (p.Pid == Process.GetCurrentProcess().Id) return false;
            string n = (p.Name ?? "").ToLowerInvariant();
            if (!n.StartsWith("powershell") && !n.StartsWith("pwsh")) return false;
            foreach (string kw in Config.TaskHelperKeywords)
            {
                if (!string.IsNullOrEmpty(kw) && ContainsCi(cl, kw)) return true;
            }
            return false;
        }

        private bool IsGatewayProc(ProcInfo p)
        {
            if (IsProtectedProc(p) || string.IsNullOrEmpty(Config.GatewayKeyword)) return false;
            string n = (p.Name ?? "").ToLowerInvariant();
            if (!n.StartsWith("python")) return false;
            return ContainsCi(p.CommandLine, Config.GatewayKeyword) && !ContainsCi(p.CommandLine, "whisper");
        }

        private bool IsEmbeddingProc(ProcInfo p)
        {
            if (IsProtectedProc(p) || string.IsNullOrEmpty(Config.EmbeddingKeyword)) return false;
            string n = (p.Name ?? "").ToLowerInvariant();
            if (!n.StartsWith("python")) return false;
            return ContainsCi(p.CommandLine, Config.EmbeddingKeyword);
        }

        private bool IsBackendProc(ProcInfo p)
        {
            if (IsProtectedProc(p)) return false;
            string n = (p.Name ?? "").ToLowerInvariant();
            string cl = p.CommandLine ?? "";
            foreach (string pfx in Config.BackendProcessPrefixes)
            {
                if (!string.IsNullOrEmpty(pfx) && n.StartsWith(pfx.ToLowerInvariant())) return true;
            }
            if (n == "cmd.exe" && (ContainsCi(cl, "strata.cmd") || ContainsCi(cl, "strata serve")))
                return ContainsCi(cl, "serve") || ContainsCi(cl, "start-");
            if (n.StartsWith("python"))
            {
                if ((!string.IsNullOrEmpty(Config.GatewayKeyword) && ContainsCi(cl, Config.GatewayKeyword)) ||
                    (!string.IsNullOrEmpty(Config.TaskProcessKeyword) && ContainsCi(cl, Config.TaskProcessKeyword)) ||
                    (!string.IsNullOrEmpty(Config.EmbeddingKeyword) && ContainsCi(cl, Config.EmbeddingKeyword)))
                    return false;
                bool kwHit = false;
                foreach (string kw in Config.BackendCmdKeywords)
                {
                    if (!string.IsNullOrEmpty(kw) && ContainsCi(cl, kw)) { kwHit = true; break; }
                }
                if (kwHit && (ContainsCi(cl, "serve") || ContainsCi(cl, "--port")))
                    return true;
            }
            return false;
        }

        private List<ProcInfo> GetAllProcesses(out Dictionary<int, ProcInfo> byPid)
        {
            List<ProcInfo> list = new List<ProcInfo>();
            byPid = new Dictionary<int, ProcInfo>();
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(
                    "SELECT ProcessId, ParentProcessId, Name, CommandLine, ExecutablePath FROM Win32_Process"))
                {
                    foreach (ManagementObject mo in searcher.Get())
                    {
                        ProcInfo p = new ProcInfo();
                        p.Pid = Convert.ToInt32(mo["ProcessId"]);
                        p.ParentPid = Convert.ToInt32(mo["ParentProcessId"]);
                        p.Name = Convert.ToString(mo["Name"]) ?? "";
                        p.CommandLine = Convert.ToString(mo["CommandLine"]) ?? "";
                        p.ExePath = Convert.ToString(mo["ExecutablePath"]) ?? "";
                        list.Add(p);
                        byPid[p.Pid] = p;
                    }
                }
            }
            catch { }
            return list;
        }

        private Dictionary<int, List<int>> GetListeningPortsByPid()
        {
            Dictionary<int, List<int>> map = new Dictionary<int, List<int>>();
            try
            {
                string output = RunCommand("netstat.exe", "-ano -p tcp", 8000);
                string[] lines = output.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string line in lines)
                {
                    if (!line.Contains("LISTENING")) continue;
                    string[] parts = line.Trim().Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 5) continue;
                    int pid;
                    int port;
                    if (!int.TryParse(parts[parts.Length - 1], out pid)) continue;
                    string ep = parts[1];
                    int colon = ep.LastIndexOf(':');
                    if (colon < 0) continue;
                    if (!int.TryParse(ep.Substring(colon + 1), out port)) continue;
                    if (!map.ContainsKey(pid)) map[pid] = new List<int>();
                    map[pid].Add(port);
                }
            }
            catch { }
            return map;
        }

        private Dictionary<string, object> QueryGatewayHealth()
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(Config.GatewayUrl + "/health");
                req.Timeout = 1000;
                req.ReadWriteTimeout = 1000;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    return js.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
                }
            }
            catch { }
            return null;
        }

        public StatusSnapshot GetStatus(bool fullCoverage)
        {
            StatusSnapshot s = new StatusSnapshot();
            QueryGpu(s);

            Dictionary<int, ProcInfo> byPid;
            List<ProcInfo> procs = GetAllProcesses(out byPid);
            Dictionary<int, List<int>> ports = GetListeningPortsByPid();

            HashSet<int> managedPids = new HashSet<int>();
            List<ProcInfo> whisperProcs = new List<ProcInfo>();

            foreach (ProcInfo p in procs)
            {
                if (IsWhisperProc(p)) { whisperProcs.Add(p); managedPids.Add(p.Pid); }
                else if (IsGatewayProc(p)) { s.GatewayRunning = true; s.GatewayPid = p.Pid; managedPids.Add(p.Pid); }
                else if (IsEmbeddingProc(p)) { s.EmbeddingRunning = true; s.EmbeddingPid = p.Pid; managedPids.Add(p.Pid); }
                else if (IsBackendProc(p)) { s.BackendProcs.Add(p); managedPids.Add(p.Pid); }
            }

            if (s.GatewayRunning)
            {
                Dictionary<string, object> h = QueryGatewayHealth();
                if (h != null)
                {
                    if (h.ContainsKey("active_backend") && h["active_backend"] != null)
                        s.ActiveBackend = Convert.ToString(h["active_backend"]);
                    if (h.ContainsKey("idle_unload_seconds") && h["idle_unload_seconds"] != null)
                    {
                        try { s.GatewayIdleUnloadSec = Convert.ToInt32(h["idle_unload_seconds"]); } catch { }
                    }
                    if (h.ContainsKey("last_used_seconds_ago") && h["last_used_seconds_ago"] != null)
                    {
                        try { s.GatewayLastUsedSec = Convert.ToDouble(h["last_used_seconds_ago"]); } catch { }
                    }
                }
            }

            foreach (int port in Config.StandalonePorts)
            {
                foreach (KeyValuePair<int, List<int>> kv in ports)
                {
                    if (!kv.Value.Contains(port)) continue;
                    ProcInfo p;
                    if (!byPid.TryGetValue(kv.Key, out p)) continue;
                    if (IsBackendProc(p) || (IsModelLikePython(p) && !managedPids.Contains(p.Pid)))
                    {
                        if (!s.StandalonePorts.Contains(port)) s.StandalonePorts.Add(port);
                        managedPids.Add(p.Pid);
                    }
                }
            }

            foreach (int port in Config.BackendPorts)
            {
                foreach (KeyValuePair<int, List<int>> kv in ports)
                {
                    if (!kv.Value.Contains(port)) continue;
                    if (managedPids.Contains(kv.Key)) continue;
                    ProcInfo p;
                    if (!byPid.TryGetValue(kv.Key, out p)) continue;
                    if (IsModelLikePython(p) || IsBackendProc(p))
                    {
                        s.BackendProcs.Add(p);
                        managedPids.Add(p.Pid);
                    }
                }
            }

            foreach (KeyValuePair<int, List<int>> kv in ports)
            {
                if (!kv.Value.Contains(Config.EmbeddingPort)) continue;
                if (!s.EmbeddingRunning)
                {
                    ProcInfo p;
                    if (byPid.TryGetValue(kv.Key, out p))
                    {
                        s.Port8082OtherText = string.Format("端口 {0} 被 {1} (PID {2}) 占用（非模型，不会动它）", Config.EmbeddingPort, p.Name, p.Pid);
                    }
                }
            }

            s.WhisperShardIds = whisperProcs.Select(delegate(ProcInfo p) { return ExtractWhisperShard(p.CommandLine); })
                                            .Where(delegate(int x) { return x >= 0; }).Distinct().OrderBy(delegate(int x) { return x; }).ToList();
            if (s.WhisperShardIds.Count > 0)
                s.WhisperWorkerCount = s.WhisperShardIds.Count;
            else
                s.WhisperWorkerCount = whisperProcs.Select(delegate(ProcInfo p) { return p.ParentPid; }).Distinct().Count();
            s.WhisperMode = ReadWhisperMode();
            s.WhisperPolicyWorkers = ReadWhisperPolicyWorkers();

            lock (_coverageLock)
            {
                if (fullCoverage || (DateTime.Now - _lastCoverageTime).TotalSeconds > 20)
                {
                    CalcCoverage();
                    _lastCoverageTime = DateTime.Now;
                }
                s.CovTotal = _covTotal;
                s.CovCovered = _covCovered;
                s.CovRemaining = _covRemaining;
                s.CovAdopted = _covAdopted;
            }
            // 缺陷 4 修复：仅展示当前真实活跃分片，避免 2 路降档时残留分片 2 状态
            s.WhisperDetail = BuildWhisperDetail(s.WhisperShardIds, s.CovCovered, s.CovTotal, s.CovRemaining, s.CovAdopted);

            // 其他 GPU 进程（只读展示，支持友好中文名称 + 如驱动返回数值显存则自动显示）
            Dictionary<string, OtherGpuItem> groups = new Dictionary<string, OtherGpuItem>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string outStr = RunCommand("nvidia-smi.exe", "--query-compute-apps=pid,process_name,used_memory --format=csv,noheader,nounits", 4000);
                string[] lines = outStr.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string line in lines)
                {
                    string[] parts = line.Split(',');
                    if (parts.Length < 1) continue;
                    int pid;
                    if (!int.TryParse(parts[0].Trim(), out pid)) continue;
                    if (managedPids.Contains(pid)) continue;
                    string pname = parts.Length > 1 ? parts[1].Trim() : "未知";
                    string simple;
                    try { simple = Path.GetFileName(pname); } catch { simple = pname; }
                    if (simple.Equals("python.exe", StringComparison.OrdinalIgnoreCase)) simple = "python.exe (其他)";
                    int memMb = -1;
                    if (parts.Length >= 3)
                    {
                        int parsed;
                        if (int.TryParse(parts[2].Trim(), out parsed) && parsed >= 0) memMb = parsed;
                    }
                    OtherGpuItem item;
                    if (!groups.TryGetValue(simple, out item))
                    {
                        item = new OtherGpuItem { RawName = simple, FriendlyName = FriendlyProcName(simple) };
                        groups[simple] = item;
                    }
                    item.Count++;
                    item.Pids.Add(pid);
                    if (memMb >= 0) item.VramMb = (item.VramMb < 0 ? 0 : item.VramMb) + memMb;
                }
            }
            catch { }
            s.OtherGpuItems = groups.Values
                .OrderByDescending(delegate(OtherGpuItem x) { return x.VramMb >= 0 ? x.VramMb + 100000 : x.Count; })
                .ThenBy(delegate(OtherGpuItem x) { return x.FriendlyName; })
                .ToList();

            // 组装 5 行状态卡
            string gwState = s.GatewayRunning ? (!string.IsNullOrEmpty(s.ActiveBackend) ? "已加载模型" : "冷态待机") : "已停止";
            Color gwCol = s.GatewayRunning ? (!string.IsNullOrEmpty(s.ActiveBackend) ? Theme.Cyan : Theme.GreenBright) : Theme.TextDim;
            string gwDetail;
            if (!s.GatewayRunning) gwDetail = "关闭时 " + Config.ClientName + " 无法调用本地模型";
            else if (!string.IsNullOrEmpty(s.ActiveBackend))
                gwDetail = "PID " + s.GatewayPid + " · 激活后端：" + s.ActiveBackend;
            else
                gwDetail = "PID " + s.GatewayPid + (s.GatewayIdleUnloadSec > 0 ? (" · 空闲 " + s.GatewayIdleUnloadSec + "s 自动卸载") : " · 网关在线未占显存");
            s.Rows.Add(MakeRow(string.Format("统一网关 ({0})", Config.GatewayPort), gwState, gwCol, gwDetail, -1f, ""));

            s.Rows.Add(MakeRow("模型推理后端",
                s.BackendProcs.Count > 0 ? ("运行中 (" + s.BackendProcs.Count + ")") : "已卸载",
                s.BackendProcs.Count > 0 ? Theme.AmberBright : Theme.TextDim,
                s.BackendProcs.Count > 0 ? (!string.IsNullOrEmpty(s.ActiveBackend) ? ("当前推理后端：" + s.ActiveBackend) : "llama-server / Strata / Basalt / vLLM 等推理进程占用显存中") : "网关在线但未加载模型时不占显存",
                -1f, ""));

            string portHint = Config.StandalonePorts.Count > 0
                ? string.Join(" / ", Config.StandalonePorts.ConvertAll(delegate(int x) { return x.ToString(); }).ToArray())
                : "未配置";
            s.Rows.Add(MakeRow("本地直连模型",
                s.StandalonePorts.Count > 0 ? "运行中" : "已停止",
                s.StandalonePorts.Count > 0 ? Theme.AmberBright : Theme.TextDim,
                s.StandalonePorts.Count > 0 ? ("监听端口 " + string.Join(", ", s.StandalonePorts.ConvertAll(delegate(int x) { return x.ToString(); }).ToArray())) : ("直连模型端口 (" + portHint + ")"),
                -1f, ""));

            string emState = s.EmbeddingRunning ? "运行中" : (!string.IsNullOrEmpty(s.Port8082OtherText) ? "端口被占用" : "已停止");
            Color emColor = s.EmbeddingRunning ? Theme.Cyan : (!string.IsNullOrEmpty(s.Port8082OtherText) ? Theme.AmberBright : Theme.TextDim);
            string emDetail = s.EmbeddingRunning
                ? string.Format("PID {0} · 向量服务在线 ({1})", s.EmbeddingPid, Config.EmbeddingPort)
                : (!string.IsNullOrEmpty(s.Port8082OtherText) ? s.Port8082OtherText : string.Format("Embedding 向量服务 ({0})", Config.EmbeddingPort));
            s.Rows.Add(MakeRow("Embedding 服务", emState, emColor, emDetail, -1f, ""));

            string wState;
            Color wColor;
            if (s.WhisperWorkerCount > 0) { wState = "运行中 (" + s.WhisperWorkerCount + "路)"; wColor = Theme.GreenBright; }
            else if (s.WhisperMode == "pausing") { wState = "正在暂停"; wColor = Theme.AmberBright; }
            else if (s.WhisperMode == "paused") { wState = "已暂停"; wColor = Theme.AmberBright; }
            else if (s.WhisperMode == "completed") { wState = "已完成"; wColor = Theme.GreenBright; }
            else { wState = "已停止"; wColor = Theme.TextDim; }
            float covRatio = s.CovTotal > 0 ? (float)s.CovCovered / (float)s.CovTotal : -1f;
            string covText = s.CovTotal > 0 ? (s.CovCovered + "/" + s.CovTotal) : "";
            s.Rows.Add(MakeRow(Config.TaskName, wState, wColor, s.WhisperDetail, covRatio, covText));

            s.AnyManagedGpuBusy = (s.BackendProcs.Count > 0 || s.StandalonePorts.Count > 0 || s.WhisperWorkerCount > 0);
            return s;
        }

        private string FriendlyProcName(string raw)
        {
            string l = (raw ?? "").ToLowerInvariant();
            if (l == "msedgewebview2.exe") return "Edge WebView2";
            if (l == "wallpaper32.exe" || l == "wallpaper64.exe") return "Wallpaper Engine";
            if (l == "explorer.exe") return "Windows 资源管理器";
            if (l == "nvidia overlay.exe") return "NVIDIA Overlay";
            if (l == "wechatappex.exe") return "微信内置渲染";
            if (l == "weixin.exe" || l == "wechat.exe") return "微信";
            if (l == "qq.exe") return "QQ";
            if (l == "chrome.exe") return "Google Chrome";
            if (l == "msedge.exe") return "Microsoft Edge";
            if (l == "steamwebhelper.exe" || l == "steam.exe") return "Steam";
            if (l == "startmenuexperiencehost.exe") return "开始菜单";
            if (l == "searchhost.exe") return "Windows 搜索";
            if (l == "shellexperiencehost.exe" || l == "shellhost.exe") return "系统外壳组件";
            if (l == "textinputhost.exe") return "输入法界面";
            if (l == "crossdeviceresume.exe") return "跨设备继续";
            if (l == "phoneexperiencehost.exe" || l == "yourphoneappproxyhost.exe") return "手机连接";
            if (l == "widgetboard.exe") return "Windows 小组件";
            if (l == "applicationframehost.exe") return "应用窗口宿主";
            if (l == "sharex.exe") return "ShareX 截图";
            if (l == "xboxpcapp.exe" || l == "xboxpctray.exe") return "Xbox 应用";
            if (l.StartsWith("powertoys.")) return "PowerToys · " + raw.Replace("PowerToys.", "").Replace(".exe", "");
            if (l == "microsoft.cmdpal.ui.exe") return "Command Palette";
            return raw;
        }

        private bool IsModelLikePython(ProcInfo p)
        {
            if (IsProtectedProc(p)) return false;
            string n = (p.Name ?? "").ToLowerInvariant();
            if (!n.StartsWith("python")) return false;
            string cl = p.CommandLine ?? "";
            if ((!string.IsNullOrEmpty(Config.GatewayKeyword) && ContainsCi(cl, Config.GatewayKeyword)) ||
                (!string.IsNullOrEmpty(Config.TaskProcessKeyword) && ContainsCi(cl, Config.TaskProcessKeyword)) ||
                (!string.IsNullOrEmpty(Config.EmbeddingKeyword) && ContainsCi(cl, Config.EmbeddingKeyword)))
                return false;
            foreach (string kw in Config.BackendCmdKeywords)
            {
                if (!string.IsNullOrEmpty(kw) && ContainsCi(cl, kw)) return true;
            }
            return false;
        }

        private int ExtractWhisperShard(string cl)
        {
            if (string.IsNullOrEmpty(Config.TaskShardRegex)) return -1;
            try
            {
                Match m = Regex.Match(cl ?? "", Config.TaskShardRegex);
                if (m.Success)
                {
                    int v;
                    if (int.TryParse(m.Groups[1].Value, out v)) return v;
                }
            }
            catch { }
            return -1;
        }

        private Dictionary<string, object> ReadWhisperStateObj()
        {
            try
            {
                if (string.IsNullOrEmpty(WhisperRun)) return null;
                string f = Path.Combine(WhisperRun, "controller_state.json");
                if (File.Exists(f))
                {
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    return js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f, Encoding.UTF8));
                }
            }
            catch { }
            return null;
        }

        private string ReadWhisperMode()
        {
            Dictionary<string, object> d = ReadWhisperStateObj();
            if (d != null && d.ContainsKey("mode") && d["mode"] != null)
                return Convert.ToString(d["mode"]);
            return "unknown";
        }

        private int ReadWhisperPolicyWorkers()
        {
            try
            {
                if (string.IsNullOrEmpty(WhisperRun)) return 0;
                string f = Path.Combine(WhisperRun, "power_policy.json");
                if (File.Exists(f))
                {
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(f, Encoding.UTF8));
                    if (d != null && d.ContainsKey("workers") && d["workers"] != null)
                        return Convert.ToInt32(d["workers"]);
                }
            }
            catch { }
            return 0;
        }

        private string BuildWhisperDetail(List<int> activeShards, int covered, int total, int remaining, int adopted)
        {
            if (activeShards != null && activeShards.Count > 0)
            {
                List<string> parts = new List<string>();
                if (!string.IsNullOrEmpty(WhisperRun))
                {
                    foreach (int i in activeShards)
                    {
                        try
                        {
                            string sf = Path.Combine(WhisperRun, "shard_" + i + "_status.json");
                            if (!File.Exists(sf)) continue;
                            JavaScriptSerializer js = new JavaScriptSerializer();
                            Dictionary<string, object> d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(sf, Encoding.UTF8));
                            if (d != null && d.ContainsKey("state") && Convert.ToString(d["state"]) == "running" &&
                                d.ContainsKey("current") && d["current"] != null)
                            {
                                string cur = Convert.ToString(d["current"]);
                                if (cur.Length > 14) cur = cur.Substring(0, 14) + "…";
                                parts.Add("分片" + i + ": " + cur);
                            }
                        }
                        catch { }
                    }
                }
                if (parts.Count > 0) return string.Join("  |  ", parts.ToArray());
                return string.Format("正在运行 {0} 路后台转写分片", activeShards.Count);
            }
            if (string.IsNullOrEmpty(WhisperBase) || !Directory.Exists(WhisperBase))
                return "未配置任务目录（可选，见 state\\config.json）";
            if (total == 0) return "尚未扫描到待处理媒体文件";
            if (adopted > 0)
                return string.Format("任务文件已覆盖 {0}/{1}（剩余 {2}，含外部导入 {3}）", covered, total, remaining, adopted);
            return string.Format("任务文件已覆盖 {0}/{1}（剩余 {2}）", covered, total, remaining);
        }

        private void CalcCoverage()
        {
            int total = 0, covered = 0, legacy = 0, adoptedCount = 0;
            try
            {
                if (!string.IsNullOrEmpty(WhisperBase) && Directory.Exists(WhisperBase))
                {
                    string[] files = Directory.GetFiles(WhisperBase, "*.mp4", SearchOption.AllDirectories);
                    Dictionary<string, HashSet<string>> dirFiles = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                    HashSet<string> adopted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    try
                    {
                        if (!string.IsNullOrEmpty(WhisperRun) && !string.IsNullOrEmpty(Config.TaskAdoptedFile))
                        {
                            string af = Path.Combine(WhisperRun, Config.TaskAdoptedFile);
                            if (File.Exists(af))
                            {
                                JavaScriptSerializer js = new JavaScriptSerializer();
                                foreach (string s in js.Deserialize<List<string>>(File.ReadAllText(af, Encoding.UTF8)))
                                    adopted.Add(s);
                            }
                        }
                    }
                    catch { }
                    adoptedCount = adopted.Count;
                    foreach (string f in files)
                    {
                        string dir = Path.GetDirectoryName(f);
                        bool skip = false;
                        foreach (string sd in Config.TaskIgnoreDirs)
                        {
                            if (!string.IsNullOrEmpty(sd) && dir.IndexOf(sd, StringComparison.OrdinalIgnoreCase) >= 0) skip = true;
                        }
                        if (skip) continue;
                        string stem = Path.GetFileNameWithoutExtension(f);
                        if (!string.IsNullOrEmpty(Config.TaskMediaRegex))
                        {
                            Match scm = Regex.Match(stem, Config.TaskMediaRegex);
                            if (!scm.Success) continue;
                            if (scm.Groups.Count > 1)
                            {
                                string pfx = scm.Groups[1].Value.ToLowerInvariant();
                                bool ignored = false;
                                foreach (string ip in Config.TaskIgnorePrefixes)
                                {
                                    if (!string.IsNullOrEmpty(ip) && pfx == ip.ToLowerInvariant()) { ignored = true; break; }
                                }
                                if (ignored) continue;
                            }
                        }
                        total++;
                        string ja = Path.Combine(dir, stem + ".ja.srt");
                        string zh = Path.Combine(dir, stem + ".zh.srt");
                        bool ok = IsFileBig(ja) && IsFileBig(zh);
                        if (!ok)
                        {
                            if (!dirFiles.ContainsKey(dir))
                                dirFiles[dir] = new HashSet<string>(Directory.GetFiles(dir, "*.srt").Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
                            HashSet<string> names = dirFiles[dir];
                            if (names.Contains(stem + ".srt") || names.Contains(stem + ".zh.srt") || names.Contains(stem + ".ja.srt"))
                            {
                                ok = true; legacy++;
                            }
                        }
                        if (ok || adopted.Contains(stem)) covered++;
                    }
                }
            }
            catch { }
            lock (_coverageLock)
            {
                _covTotal = total;
                _covCovered = covered;
                _covRemaining = Math.Max(0, total - covered);
                _covLegacy = legacy;
                _covAdopted = adoptedCount;
            }
        }

        private bool IsFileBig(string p)
        {
            try { return File.Exists(p) && new FileInfo(p).Length > 100; } catch { return false; }
        }

        private ServiceStatus MakeRow(string n, string st, Color c, string detail, float prog, string progText)
        {
            ServiceStatus r = new ServiceStatus();
            r.Name = n; r.StateText = st; r.Color = c; r.Detail = detail;
            r.InlineProgress = prog; r.InlineProgressText = progText;
            return r;
        }

        private void QueryGpu(StatusSnapshot s)
        {
            try
            {
                string o = RunCommand("nvidia-smi.exe",
                    "--query-gpu=name,driver_version,memory.used,memory.total,memory.free,utilization.gpu,temperature.gpu,power.draw,power.limit,fan.speed --format=csv,noheader,nounits",
                    4000);
                string line = o.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (line != null)
                {
                    string[] p = line.Split(',');
                    if (p.Length >= 7)
                    {
                        s.GpuName = p[0].Trim();
                        s.GpuDriver = p[1].Trim();
                        int.TryParse(p[2].Trim(), out s.GpuUsedMb);
                        int.TryParse(p[3].Trim(), out s.GpuTotalMb);
                        int.TryParse(p[4].Trim(), out s.GpuFreeMb);
                        int.TryParse(p[5].Trim(), out s.GpuUtil);
                        double tv;
                        if (double.TryParse(p[6].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out tv))
                            s.GpuTemp = (int)Math.Round(tv);
                        if (p.Length >= 8) double.TryParse(p[7].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out s.GpuPowerDrawW);
                        if (p.Length >= 9) double.TryParse(p[8].Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out s.GpuPowerLimitW);
                        if (p.Length >= 10)
                        {
                            int fv;
                            if (int.TryParse(p[9].Trim(), out fv)) s.GpuFanPct = fv;
                        }
                        s.GpuValid = s.GpuTotalMb > 0;
                    }
                }
            }
            catch { }
        }

        // 缺陷 5 修复：异步读取 stdout 与 stderr，避免 4KB 管道缓冲死锁与 ReadToEnd 超时卡死
        public static string RunCommand(string file, string args, int timeoutMs)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(file, args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = Encoding.Default;
                psi.StandardErrorEncoding = Encoding.Default;
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    StringBuilder outSink = new StringBuilder();
                    object outLock = new object();
                    p.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        if (e.Data != null)
                        {
                            lock (outLock) outSink.AppendLine(e.Data);
                        }
                    };
                    p.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
                    {
                        // 仅异步排空 stderr，防止缓冲区阻塞
                    };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                    }
                    else
                    {
                        p.WaitForExit();
                    }
                    lock (outLock) return outSink.ToString();
                }
            }
            catch { return ""; }
        }

        // 可选联动：通过 Windows 计划任务恢复显卡默认功率上限
        public List<string> RestorePowerDefault()
        {
            List<string> logs = new List<string>();
            string msg = RestoreGpuPowerDefault();
            if (!string.IsNullOrEmpty(msg)) logs.Add(msg);
            return logs;
        }

        private string RestoreGpuPowerDefault()
        {
            if (!Config.PowerRestoreEnabled || string.IsNullOrEmpty(Config.PowerRestoreTaskName))
                return "";
            try
            {
                if (!string.IsNullOrEmpty(Config.PowerTargetFile))
                {
                    string dir = Path.GetDirectoryName(Config.PowerTargetFile);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                        File.WriteAllText(Config.PowerTargetFile, Config.PowerDefaultWatts.ToString(), Encoding.ASCII);
                }
                RunCommand("schtasks.exe", "/Run /TN \"" + Config.PowerRestoreTaskName + "\"", 10000);
                Thread.Sleep(900);
                StatusSnapshot check = new StatusSnapshot();
                QueryGpu(check);
                if (check.GpuPowerLimitW > 1f)
                    return string.Format("已联动恢复显卡功率上限（当前 {0:F0}W）。", check.GpuPowerLimitW);
                return string.Format("已触发计划任务 {0} 恢复 {1}W 功率上限。", Config.PowerRestoreTaskName, Config.PowerDefaultWatts);
            }
            catch (Exception ex)
            {
                return "恢复功率上限失败：" + ex.Message;
            }
        }

        private void KillPidTree(int pid, HashSet<int> alreadyKilled)
        {
            if (pid <= 0 || pid == Process.GetCurrentProcess().Id || alreadyKilled.Contains(pid)) return;
            alreadyKilled.Add(pid);
            RunCommand("taskkill.exe", string.Format("/PID {0} /T /F", pid), 6000);
        }

        public List<string> ReleaseAll(bool stopGateway)
        {
            List<string> logs = new List<string>();
            StatusSnapshot before = GetStatus(false);
            string preMode = before.WhisperMode;
            bool hadRunningWhisper = before.WhisperWorkerCount > 0 || preMode == "running" || preMode == "pausing";
            bool powerCapped = Config.PowerRestoreEnabled && before.GpuPowerLimitW > 1f && before.GpuPowerLimitW < Config.PowerCappedThresholdWatts;

            LastState snap = new LastState();
            snap.SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            snap.Gateway = before.GatewayRunning;
            snap.ActiveBackend = before.GatewayRunning ? (string.IsNullOrEmpty(before.ActiveBackend) ? GetActiveBackendFromGateway() : before.ActiveBackend) : "";
            snap.Embedding = before.EmbeddingRunning;
            snap.Whisper = before.WhisperWorkerCount > 0;
            snap.StandalonePorts = new List<int>(before.StandalonePorts);
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                File.WriteAllText(SnapshotFile, js.Serialize(snap), Encoding.UTF8);
                logs.Add(string.Format("已保存释放前状态：网关={0}，字幕={1}，Embedding={2}",
                    snap.Gateway ? "开" : "关", snap.Whisper ? "开" : "关", snap.Embedding ? "开" : "关"));
            }
            catch { }

            logs.AddRange(StopManagedTargets(!stopGateway, hadRunningWhisper, powerCapped));
            Thread.Sleep(600);
            StatusSnapshot after = GetStatus(false);
            if (after.GpuValid)
                logs.Add(string.Format("当前显存：已用 {0:F1} GB，空闲 {1:F1} GB（释放前空闲 {2:F1} GB）", after.GpuUsedGb, after.GpuFreeGb, before.GpuFreeGb));
            return logs;
        }

        public List<string> UnloadModelsKeepGateway()
        {
            StatusSnapshot before = GetStatus(false);
            string preMode = before.WhisperMode;
            bool hadRunningWhisper = before.WhisperWorkerCount > 0 || preMode == "running" || preMode == "pausing";
            bool powerCapped = Config.PowerRestoreEnabled && before.GpuPowerLimitW > 1f && before.GpuPowerLimitW < Config.PowerCappedThresholdWatts;

            LastState snap = new LastState();
            snap.SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
            snap.Gateway = before.GatewayRunning;
            snap.ActiveBackend = before.GatewayRunning ? (string.IsNullOrEmpty(before.ActiveBackend) ? GetActiveBackendFromGateway() : before.ActiveBackend) : "";
            snap.Embedding = before.EmbeddingRunning;
            snap.Whisper = before.WhisperWorkerCount > 0;
            snap.StandalonePorts = new List<int>(before.StandalonePorts);
            try
            {
                JavaScriptSerializer js = new JavaScriptSerializer();
                File.WriteAllText(SnapshotFile, js.Serialize(snap), Encoding.UTF8);
            }
            catch { }

            List<string> logs = new List<string>();
            Dictionary<int, ProcInfo> byPid;
            List<ProcInfo> all = GetAllProcesses(out byPid);
            HashSet<int> targets = new HashSet<int>();
            foreach (ProcInfo p in all)
            {
                if (IsBackendProc(p) || IsWhisperProc(p) || IsWhisperHelper(p)) targets.Add(p.Pid);
            }
            foreach (int p in EnumBackendListenerPids(all, byPid)) targets.Add(p);
            ExpandSafeParents(targets, byPid);
            HashSet<int> killed = new HashSet<int>();
            foreach (int pid in targets) KillPidTree(pid, killed);

            if (hadRunningWhisper)
            {
                UpdateWhisperStoppedState("released by GpuGuardian", true);
                CleanWhisperTmp();
            }
            if (hadRunningWhisper || powerCapped)
            {
                string pMsg = RestoreGpuPowerDefault();
                if (!string.IsNullOrEmpty(pMsg)) logs.Add(pMsg);
            }

            logs.Add(string.Format("已卸载所有模型后端并停止后台任务；网关 {0} 保持在线（不加载模型时不占显存）。", Config.GatewayPort));
            logs.Add("提示：如果之后 " + Config.ClientName + " 继续发送模型请求，网关会自动重新加载模型。");
            Thread.Sleep(700);
            StatusSnapshot after = GetStatus(false);
            if (after.GpuValid) logs.Add(string.Format("当前显存空闲 {0:F1} GB", after.GpuFreeGb));
            return logs;
        }

        private List<int> EnumBackendListenerPids(List<ProcInfo> all, Dictionary<int, ProcInfo> byPid)
        {
            List<int> res = new List<int>();
            Dictionary<int, List<int>> ports = GetListeningPortsByPid();
            foreach (KeyValuePair<int, List<int>> kv in ports)
            {
                foreach (int port in kv.Value)
                {
                    if (Config.BackendPorts.Contains(port) || Config.StandalonePorts.Contains(port))
                    {
                        ProcInfo p;
                        if (byPid.TryGetValue(kv.Key, out p) && (IsBackendProc(p) || IsModelLikePython(p)))
                            res.Add(p.Pid);
                    }
                }
            }
            return res;
        }

        private void ExpandSafeParents(HashSet<int> targets, Dictionary<int, ProcInfo> byPid)
        {
            List<int> snapshot = targets.ToList();
            foreach (int pid in snapshot)
            {
                int cur = pid;
                int guard = 0;
                while (guard++ < 8)
                {
                    ProcInfo p;
                    if (!byPid.TryGetValue(cur, out p) || p.ParentPid <= 0) break;
                    ProcInfo parent;
                    if (!byPid.TryGetValue(p.ParentPid, out parent)) break;
                    if (IsProtectedProc(parent)) break;
                    string pn = (parent.Name ?? "").ToLowerInvariant();
                    string pc = parent.CommandLine ?? "";
                    bool isWrapper = (pn.StartsWith("powershell") || pn.StartsWith("pwsh") || pn == "cmd.exe") &&
                        !string.IsNullOrEmpty(Config.WrapperParentRegex) &&
                        Regex.IsMatch(pc, Config.WrapperParentRegex, RegexOptions.IgnoreCase);
                    if (isWrapper)
                    {
                        targets.Add(parent.Pid);
                        cur = parent.Pid;
                    }
                    else break;
                }
            }
        }

        private List<string> StopManagedTargets(bool keepGateway, bool hadRunningWhisper, bool powerCapped)
        {
            List<string> logs = new List<string>();
            Dictionary<int, ProcInfo> byPid;
            List<ProcInfo> all = GetAllProcesses(out byPid);
            HashSet<int> targets = new HashSet<int>();

            foreach (ProcInfo p in all)
            {
                if (IsWhisperHelper(p))
                {
                    try { Process.GetProcessById(p.Pid).Kill(); } catch { }
                }
            }
            Thread.Sleep(150);

            all = GetAllProcesses(out byPid);
            foreach (ProcInfo p in all)
            {
                if (IsWhisperProc(p) || IsBackendProc(p)) targets.Add(p.Pid);
                if (!keepGateway && IsGatewayProc(p)) targets.Add(p.Pid);
                if (IsEmbeddingProc(p)) targets.Add(p.Pid);
            }
            foreach (int p in EnumBackendListenerPids(all, byPid)) targets.Add(p);
            ExpandSafeParents(targets, byPid);

            HashSet<int> killed = new HashSet<int>();
            foreach (int pid in targets.ToList()) KillPidTree(pid, killed);

            // 缺陷 2 修复：仅在确实停止了运行中的字幕时写入 released by GpuGuardian，避免覆盖 completed 或手动暂停
            if (hadRunningWhisper)
            {
                UpdateWhisperStoppedState("released by GpuGuardian", true);
                CleanWhisperTmp();
            }
            if (hadRunningWhisper || powerCapped)
            {
                string pMsg = RestoreGpuPowerDefault();
                if (!string.IsNullOrEmpty(pMsg)) logs.Add(pMsg);
            }
            Thread.Sleep(400);

            Dictionary<int, ProcInfo> afterPid;
            List<ProcInfo> after = GetAllProcesses(out afterPid);
            int left = 0;
            foreach (ProcInfo p in after)
            {
                if (IsWhisperProc(p) || IsBackendProc(p)) left++;
                if (!keepGateway && IsGatewayProc(p)) left++;
            }
            if (left == 0)
                logs.Add(keepGateway ? "模型与后台任务已停止（网关保持在线）。" : ("后台任务、模型后端、网关、Embedding 已全部停止，未触碰 " + Config.ClientName + " 和其他软件。"));
            else
                logs.Add(string.Format("已完成清理，仍有 {0} 个相关进程在退出中，稍等几秒会自动消失。", left));
            return logs;
        }

        // 缺陷 2 修复：放行由释放动作本身写入的 paused（note == "released by GpuGuardian"），严格尊重用户手动暂停
        private bool IsWhisperPaused()
        {
            Dictionary<string, object> d = ReadWhisperStateObj();
            if (d == null) return false;
            string m = d.ContainsKey("mode") && d["mode"] != null ? d["mode"].ToString() : "";
            string note = d.ContainsKey("note") && d["note"] != null ? d["note"].ToString() : "";
            if (m == "paused" && note == "released by GpuGuardian") return false;
            return m == "paused" || m == "pausing" || m == "stopping";
        }

        private void UpdateWhisperStoppedState(string reasonNote, bool onlyIfRunningOrPausing)
        {
            try
            {
                string ctrl = Path.Combine(WhisperRun, "controller_state.json");
                JavaScriptSerializer js = new JavaScriptSerializer();
                Dictionary<string, object> cd = new Dictionary<string, object>();
                string curMode = "";
                if (File.Exists(ctrl))
                {
                    Dictionary<string, object> old = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(ctrl, Encoding.UTF8));
                    if (old != null)
                    {
                        foreach (KeyValuePair<string, object> kv in old) cd[kv.Key] = kv.Value;
                        if (old.ContainsKey("mode") && old["mode"] != null) curMode = Convert.ToString(old["mode"]);
                    }
                }
                if (onlyIfRunningOrPausing && curMode != "running" && curMode != "pausing" && curMode != "stopping")
                {
                    // 保留 completed 或用户原本的 paused 记录，不篡改
                }
                else
                {
                    cd["mode"] = "paused";
                    cd["paused_at"] = DateTime.Now.ToString("o");
                    cd["note"] = reasonNote;
                    File.WriteAllText(ctrl, js.Serialize(cd), Encoding.UTF8);
                }

                for (int i = 0; i < Config.TaskMaxShards; i++)
                {
                    string sf = Path.Combine(WhisperRun, "shard_" + i + "_status.json");
                    if (!File.Exists(sf)) continue;
                    Dictionary<string, object> sd = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(sf, Encoding.UTF8));
                    if (sd == null) continue;
                    string st = sd.ContainsKey("state") ? Convert.ToString(sd["state"]) : "";
                    if (st == "running" || st == "pausing")
                    {
                        sd["state"] = "stopped";
                        sd["current"] = null;
                        File.WriteAllText(sf, js.Serialize(sd), Encoding.UTF8);
                    }
                }
            }
            catch { }
        }

        private void CleanWhisperTmp()
        {
            try
            {
                if (string.IsNullOrEmpty(WhisperBase) || !Directory.Exists(WhisperBase)) return;
                string[] tmps = Directory.GetFiles(WhisperBase, "*.srt.tmp", SearchOption.AllDirectories);
                foreach (string t in tmps)
                {
                    bool skip = false;
                    foreach (string sd in Config.TaskIgnoreDirs)
                    {
                        if (!string.IsNullOrEmpty(sd) && t.IndexOf(sd, StringComparison.OrdinalIgnoreCase) >= 0) skip = true;
                    }
                    if (!skip) { try { File.Delete(t); } catch { } }
                }
            }
            catch { }
        }

        private string GetActiveBackendFromGateway()
        {
            Dictionary<string, object> d = QueryGatewayHealth();
            if (d != null && d.ContainsKey("active_backend") && d["active_backend"] != null)
                return Convert.ToString(d["active_backend"]);
            return "";
        }

        private string ResolveWarmupModel(string requestedKey)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(Config.GatewayUrl + "/v1/models");
                req.Timeout = 3000;
                req.ReadWriteTimeout = 3000;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    JavaScriptSerializer js = new JavaScriptSerializer();
                    Dictionary<string, object> root = js.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
                    if (root != null && root.ContainsKey("data") && root["data"] is System.Collections.ArrayList)
                    {
                        List<string> ids = new List<string>();
                        foreach (object item in (System.Collections.ArrayList)root["data"])
                        {
                            Dictionary<string, object> m = item as Dictionary<string, object>;
                            if (m != null && m.ContainsKey("id") && m["id"] != null) ids.Add(Convert.ToString(m["id"]));
                        }
                        if (!string.IsNullOrEmpty(requestedKey) && ids.Contains(requestedKey)) return requestedKey;
                        if (!string.IsNullOrEmpty(Config.DefaultWarmupModel) && ids.Contains(Config.DefaultWarmupModel)) return Config.DefaultWarmupModel;
                        if (ids.Count > 0) return ids[0];
                    }
                }
            }
            catch { }
            return requestedKey;
        }

        public List<string> RestoreLastState()
        {
            List<string> logs = new List<string>();
            LastState snap = ReadSnapshotPreview();

            if (snap == null)
            {
                logs.Add(string.Format("没有找到释放前的记录，默认启动网关 {0}。", Config.GatewayPort));
                return StartGateway();
            }

            StatusSnapshot cur = GetStatus(false);
            bool restoreWhisper = snap.Whisper && !snap.Gateway && !IsWhisperPaused();
            bool restoreGateway = snap.Gateway || (!snap.Whisper && !restoreWhisper);

            if (snap.Whisper && !snap.Gateway && !restoreWhisper)
            {
                logs.Add("检测到释放后的后台任务已被手动暂停，跳过自动续跑。");
            }

            if (cur.WhisperWorkerCount > 0 && restoreGateway)
            {
                logs.Add("后台任务正在运行，为避免显存冲突，恢复网关前先停止后台任务。");
                bool cap = Config.PowerRestoreEnabled && cur.GpuPowerLimitW > 1f && cur.GpuPowerLimitW < Config.PowerCappedThresholdWatts;
                logs.AddRange(StopManagedTargets(true, true, cap));
                Thread.Sleep(500);
            }

            if (restoreGateway)
            {
                logs.AddRange(StartGateway());
                if (!string.IsNullOrEmpty(snap.ActiveBackend) && cur.WhisperWorkerCount == 0)
                {
                    string modelKey = snap.ActiveBackend;
                    logs.Add("正在后台预热加载上次使用的模型后端：" + modelKey + "（约 20–60 秒）…");
                    ThreadPool.QueueUserWorkItem(delegate(object obj)
                    {
                        string r = WarmupModel(modelKey);
                        OnBackgroundLog(r);
                    });
                }
            }
            else if (restoreWhisper)
            {
                logs.Add("恢复释放前的字幕转写任务（自动先停网关避免冲突）…");
                logs.AddRange(StartWhisper());
            }

            if (snap.Embedding)
            {
                StatusSnapshot afterEm = GetStatus(false);
                if (!string.IsNullOrEmpty(afterEm.Port8082OtherText))
                    logs.Add(string.Format("Embedding 未启动：{0}，请先退出占用 {1} 的软件（本工具不会强杀它）。", afterEm.Port8082OtherText, Config.EmbeddingPort));
                else
                    logs.AddRange(StartEmbedding());
            }

            foreach (int port in snap.StandalonePorts)
            {
                string script = GetStandaloneScript(port);
                if (script != null && File.Exists(script))
                {
                    RunPsHidden(script);
                    logs.Add("已后台启动端口 " + port + " 对应的本地模型脚本。");
                }
                else
                {
                    logs.Add("已跳过端口 " + port + "（未在 state\\config.json 配置对应启动脚本）。");
                }
            }
            return logs;
        }

        public event Action<string> BackgroundLog;
        private void OnBackgroundLog(string msg)
        {
            Action<string> h = BackgroundLog;
            if (h != null) h(msg);
        }

        private string WarmupModel(string modelKey)
        {
            try
            {
                string resolved = ResolveWarmupModel(modelKey);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(Config.GatewayUrl + "/v1/chat/completions");
                req.Method = "POST";
                req.ContentType = "application/json";
                req.Timeout = 240000;
                req.ReadWriteTimeout = 240000;
                string json = "{\"model\":\"" + EscapeJson(resolved) + "\",\"messages\":[{\"role\":\"user\",\"content\":\"ping\"}],\"max_tokens\":1,\"reasoning_effort\":\"none\",\"stream\":false}";
                byte[] data = Encoding.UTF8.GetBytes(json);
                req.ContentLength = data.Length;
                using (Stream s = req.GetRequestStream()) s.Write(data, 0, data.Length);
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    string aliasNote = (resolved != modelKey) ? ("，别名 " + resolved) : "";
                    return "模型后端已加载并预热完成（" + modelKey + aliasNote + "，HTTP " + (int)resp.StatusCode + "）。";
                }
            }
            catch (Exception ex)
            {
                return "预热模型请求返回：" + ex.Message + "（网关仍在运行，可稍后手动发送一次请求加载）。";
            }
        }

        private string EscapeJson(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        public List<string> StartGateway()
        {
            List<string> logs = new List<string>();
            StatusSnapshot cur = GetStatus(false);
            if (cur.GatewayRunning)
            {
                logs.Add(string.Format("网关 {0} 已经在运行。", Config.GatewayPort));
                return logs;
            }
            if (string.IsNullOrEmpty(Config.GatewayStartScript) || !File.Exists(Config.GatewayStartScript))
            {
                logs.Add("未配置或找不到网关启动脚本（请在 state\\config.json 设置 gatewayStartScript）。");
                return logs;
            }
            RunPsSync(Config.GatewayStartScript, 30);
            Thread.Sleep(800);
            StatusSnapshot after = GetStatus(false);
            logs.Add(after.GatewayRunning
                ? string.Format("网关 {0} 已启动（{1} 现在可以调用本地模型，首次请求会加载模型到显存）。", Config.GatewayPort, Config.ClientName)
                : "已调用网关启动脚本，请稍候刷新查看。");
            return logs;
        }

        public List<string> StartWhisper()
        {
            List<string> logs = new List<string>();
            StatusSnapshot cur = GetStatus(false);
            if (cur.WhisperWorkerCount > 0)
            {
                logs.Add("后台任务已经在运行中。");
                return logs;
            }
            if (string.IsNullOrEmpty(WhisperCtl) || !File.Exists(WhisperCtl))
            {
                logs.Add("未配置或找不到任务控制脚本（请在 state\\config.json 设置 taskCtlScript）。");
                return logs;
            }
            RunPsSync(WhisperCtl, 45, "-Action start");
            int workers = ReadWhisperPolicyWorkers();
            if (workers > 0)
                logs.Add(string.Format("已调用任务启动脚本（{0} 路断点续跑，并自动保持网关关闭）。", workers));
            else
                logs.Add("已调用任务启动脚本（按策略断点续跑，并自动保持网关关闭）。");
            return logs;
        }

        public List<string> PauseWhisper()
        {
            List<string> logs = new List<string>();
            StatusSnapshot cur = GetStatus(false);
            if (cur.WhisperWorkerCount == 0)
            {
                logs.Add("当前没有正在运行的后台任务。");
                return logs;
            }
            if (string.IsNullOrEmpty(WhisperCtl) || !File.Exists(WhisperCtl))
            {
                logs.Add("未配置或找不到任务控制脚本（请在 state\\config.json 设置 taskCtlScript）。");
                return logs;
            }
            RunPsSync(WhisperCtl, 20, "-Action pause");
            logs.Add("已请求暂停任务：每个分片把手头当前文件写完就停，不丢当前文件。");
            return logs;
        }

        public List<string> StopWhisperImmediate()
        {
            List<string> logs = new List<string>();
            if (!string.IsNullOrEmpty(WhisperCtl) && File.Exists(WhisperCtl))
                RunPsSync(WhisperCtl, 40, "-Action stop");
            Dictionary<int, ProcInfo> byPid;
            List<ProcInfo> all = GetAllProcesses(out byPid);
            HashSet<int> targets = new HashSet<int>();
            foreach (ProcInfo p in all)
            {
                if (IsWhisperHelper(p))
                {
                    try { Process.GetProcessById(p.Pid).Kill(); } catch { }
                }
                if (IsWhisperProc(p)) targets.Add(p.Pid);
            }
            ExpandSafeParents(targets, byPid);
            HashSet<int> killed = new HashSet<int>();
            foreach (int pid in targets) KillPidTree(pid, killed);

            string modeAfter = ReadWhisperMode();
            if (modeAfter != "paused" && modeAfter != "completed")
            {
                UpdateWhisperStoppedState("paused by user via GpuGuardian", false);
            }
            CleanWhisperTmp();
            Thread.Sleep(400);
            logs.Add("已暂停任务并释放显存（断点已保存，之后点“继续任务”接着跑，网关不会自动拉起）。");
            return logs;
        }

        private List<string> StartEmbedding()
        {
            List<string> logs = new List<string>();
            StatusSnapshot s = GetStatus(false);
            if (!string.IsNullOrEmpty(s.Port8082OtherText))
            {
                logs.Add("无法启动 Embedding：" + s.Port8082OtherText);
                return logs;
            }
            if (string.IsNullOrEmpty(Config.EmbeddingStartScript) || !File.Exists(Config.EmbeddingStartScript))
            {
                logs.Add("未配置或找不到 Embedding 启动脚本（请在 state\\config.json 设置 embeddingStartScript）。");
                return logs;
            }
            RunPsHidden(Config.EmbeddingStartScript);
            logs.Add(string.Format("已在后台启动 Embedding 服务（{0}）。", Config.EmbeddingPort));
            return logs;
        }

        private string GetStandaloneScript(int port)
        {
            string p;
            if (Config.StandaloneScripts != null && Config.StandaloneScripts.TryGetValue(port.ToString(), out p))
                return p;
            return null;
        }

        private void RunPsHidden(string script, string extraArgs)
        {
            string args = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"";
            if (!string.IsNullOrEmpty(extraArgs)) args += " " + extraArgs;
            ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            Process.Start(psi);
        }

        private void RunPsHidden(string script) { RunPsHidden(script, ""); }

        private void RunPsSync(string script, int timeoutSec, string extraArgs)
        {
            string args = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"";
            if (!string.IsNullOrEmpty(extraArgs)) args += " " + extraArgs;
            ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = false;
            psi.RedirectStandardError = false;
            using (Process p = Process.Start(psi))
            {
                p.WaitForExit(timeoutSec * 1000);
                if (!p.HasExited) { try { p.Kill(); } catch { } }
            }
        }

        private void RunPsSync(string script, int timeoutSec)
        {
            RunPsSync(script, timeoutSec, "");
        }
    }

    internal class StatusBadgeControl : Control
    {
        public string BadgeText = "正在读取状态";
        public Color AccentColor = Theme.GreenBright;

        public StatusBadgeControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.BarBg;
        }

        public void SetBadge(string text, Color accent)
        {
            BadgeText = text;
            AccentColor = accent;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Theme.PrepareGraphics(g);
            g.Clear(Parent != null ? Parent.BackColor : Theme.BarBg);
            SizeF sz = g.MeasureString(BadgeText, Theme.SmallBoldFont);
            float pw = Math.Min(Width - 2f, sz.Width + Ui.SF(30f));
            float ph = Ui.SF(26f);
            RectangleF r = new RectangleF(Width - pw - 1f, (Height - ph) * 0.5f, pw, ph);
            Theme.DrawPill(g, r, Theme.WithAlpha(AccentColor, 32), Theme.WithAlpha(AccentColor, 120),
                BadgeText, Theme.SmallBoldFont, AccentColor, true, AccentColor);
        }
    }

    internal class MainForm : Form
    {
        private const int WM_HOTKEY = 0x0312;
        private const int HOTKEY_RELEASE = 9001;
        private const int HOTKEY_RESTORE = 9002;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_ALT = 0x0001;
        private const uint MOD_NOREPEAT = 0x4000;

        private readonly Service _svc;
        private AppSettings _settings;
        private System.Windows.Forms.Timer _timer;
        private NotifyIcon _tray;
        private Icon _icoIdle, _icoBusy, _icoFree, _icoEmbed;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _miAutoStart, _miHotkeys, _miCloseToTray;
        private bool _uiBusy = false;
        private bool _refreshing = false;
        private bool _reallyExit = false;
        private bool _trayTipShown = false;
        private bool _hotkeysOk = false;
        private bool _hotkeyWarned = false;

        private StatusBadgeControl _statusBadge;
        private GpuHeroCard _gpuHero;
        private ServiceRowControl[] _serviceRows;
        private OtherGpuListControl _otherGpuList;
        private Label _lblOtherCount;
        private Label _lblHotkeyPill;
        private DarkLogControl _logView;
        private Label _lblFooterLeft, _lblFooterRight;
        private ModernButton _btnRelease, _btnRestore, _btnUnloadKeepGw, _btnStartGw, _btnStartW, _btnPauseW, _btnStopW;
        private ModernButton _btnRefresh, _btnHideTray, _btnExit, _btnLogOpen, _btnLogCopy, _btnLogClear;
        private List<ModernButton> _actionButtons = new List<ModernButton>();

        public MainForm()
        {
            AutoScaleMode = AutoScaleMode.None;
            _svc = new Service();
            _settings = _svc.LoadSettings();
            _svc.BackgroundLog += delegate(string msg)
            {
                if (IsDisposed) return;
                try { BeginInvoke(new Action(delegate { AddLog(msg); })); } catch { }
            };
            BuildIcons();
            BuildTray();
            BuildUi();

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 3000;
            _timer.Tick += delegate(object s, EventArgs e) { if (!_uiBusy && !_refreshing) TriggerRefresh(false); };
            _timer.Start();

            UpdateSnapshotPreview();
            TriggerRefresh(true);
            AddLog("显存管家 v2.0 已就绪，日志已同步落盘至 state\\guardian.log。");
            AddLog("点窗口右上角 × 或「隐藏到托盘」会常驻右下角托盘，不影响运行中的模型或字幕。");
        }

        private void BuildIcons()
        {
            _icoFree = MakeTrayIcon(Theme.GreenBright);
            _icoIdle = MakeTrayIcon(Theme.Cyan);
            _icoEmbed = MakeTrayIcon(Theme.Blue);
            _icoBusy = MakeTrayIcon(Theme.AmberBright);
            try
            {
                string icoPath = Path.Combine(_svc.InstallDir, "icon.ico");
                if (File.Exists(icoPath))
                    Icon = new Icon(icoPath);
                else
                    Icon = _icoIdle;
            }
            catch { Icon = _icoIdle; }
        }

        private Icon MakeTrayIcon(Color dot)
        {
            int sz = 32;
            Bitmap bmp = new Bitmap(sz, sz, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                Theme.DrawChipLogo(g, new RectangleF(0, 0, sz, sz), true, dot);
            }
            IntPtr hIcon = bmp.GetHicon();
            Icon icon = (Icon)Icon.FromHandle(hIcon).Clone();
            NativeMethods.DestroyIcon(hIcon);
            bmp.Dispose();
            return icon;
        }

        private void BuildTray()
        {
            _tray = new NotifyIcon();
            _tray.Icon = _icoIdle;
            _tray.Text = "显存管家 v2.0";
            _tray.Visible = true;

            _trayMenu = new ContextMenuStrip();
            _trayMenu.Renderer = new DarkMenuRenderer();
            _trayMenu.BackColor = Color.FromArgb(20, 27, 40);
            _trayMenu.ForeColor = Theme.TextBody;
            _trayMenu.Font = Theme.BodyFont;

            _trayMenu.Items.Add("显示主界面", null, delegate { ShowMainWindow(); });
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add("一键释放显卡  (Ctrl+Alt+F9)", null, delegate { RunAction("一键释放显卡", delegate { return _svc.ReleaseAll(true); }, true); });
            _trayMenu.Items.Add("恢复上次状态  (Ctrl+Alt+F10)", null, delegate { RunAction("恢复上次状态", delegate { return _svc.RestoreLastState(); }, true); });
            if (_svc.Config.PowerRestoreEnabled && !string.IsNullOrEmpty(_svc.Config.PowerRestoreTaskName))
                _trayMenu.Items.Add(string.Format("恢复显卡 {0}W 功率上限", _svc.Config.PowerDefaultWatts), null, delegate { RunAction("恢复默认功率", delegate { return _svc.RestorePowerDefault(); }, false); });
            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add(string.Format("启动网关 {0}", _svc.Config.GatewayPort), null, delegate { RunAction("启动网关", delegate { return _svc.StartGateway(); }, false); });
            _trayMenu.Items.Add("继续字幕转写", null, delegate { RunAction("继续字幕", delegate { return _svc.StartWhisper(); }, false); });
            _trayMenu.Items.Add("暂停字幕（当前片跑完停）", null, delegate { RunAction("暂停字幕", delegate { return _svc.PauseWhisper(); }, false); });
            _trayMenu.Items.Add("暂停字幕（立即停，保存断点）", null, delegate { RunAction("暂停字幕(立即)", delegate { return _svc.StopWhisperImmediate(); }, false); });
            _trayMenu.Items.Add(new ToolStripSeparator());

            _miAutoStart = new ToolStripMenuItem("开机自动启动（托盘常驻）");
            _miAutoStart.Checked = _settings.AutoStart;
            _miAutoStart.Click += delegate
            {
                _settings.AutoStart = !_settings.AutoStart;
                _miAutoStart.Checked = _settings.AutoStart;
                _svc.SaveSettings(_settings);
                AddLog(_settings.AutoStart ? "已开启开机自启（登录后以托盘方式常驻）。" : "已关闭开机自启。");
            };
            _trayMenu.Items.Add(_miAutoStart);

            _miHotkeys = new ToolStripMenuItem("启用全局快捷键 (Ctrl+Alt+F9 / F10)");
            _miHotkeys.Checked = _settings.HotkeysEnabled;
            _miHotkeys.Click += delegate
            {
                _settings.HotkeysEnabled = !_settings.HotkeysEnabled;
                _miHotkeys.Checked = _settings.HotkeysEnabled;
                _svc.SaveSettings(_settings);
                if (_settings.HotkeysEnabled)
                {
                    bool ok = RegisterHotkeys();
                    AddLog(ok ? "全局快捷键已启用（Ctrl+Alt+F9 / F10）。" : "警告：部分或全部全局快捷键注册失败，可能被其他软件占用。");
                }
                else
                {
                    UnregisterHotkeys();
                    _hotkeysOk = false;
                    UpdateHotkeyPill();
                    AddLog("全局快捷键已关闭。");
                }
            };
            _trayMenu.Items.Add(_miHotkeys);

            _miCloseToTray = new ToolStripMenuItem("点窗口右上角 × 时最小化到托盘");
            _miCloseToTray.Checked = _settings.CloseToTray;
            _miCloseToTray.Click += delegate
            {
                _settings.CloseToTray = !_settings.CloseToTray;
                _miCloseToTray.Checked = _settings.CloseToTray;
                _svc.SaveSettings(_settings);
            };
            _trayMenu.Items.Add(_miCloseToTray);

            _trayMenu.Items.Add(new ToolStripSeparator());
            _trayMenu.Items.Add("退出显存管家（不影响已启动的模型/字幕）", null, delegate
            {
                _reallyExit = true;
                _tray.Visible = false;
                Application.Exit();
            });

            _tray.ContextMenuStrip = _trayMenu;
            _tray.DoubleClick += delegate(object s, EventArgs e) { ShowMainWindow(); };
        }

        private Label MakeLabel(string text, Font font, Color color, int x, int y, int w, int h)
        {
            Label l = new Label();
            l.Text = text;
            l.Font = font;
            l.ForeColor = color;
            l.Location = new Point(x, y);
            l.Size = new Size(w, h);
            l.BackColor = Color.Transparent;
            return l;
        }

        private ModernButton AddGhostBtn(Control parent, string text, int x, int y, int w, int h, Color accent, bool isAction)
        {
            ModernButton b = new ModernButton(text, Theme.WithAlpha(accent, 28), Theme.WithAlpha(accent, 22),
                Theme.WithAlpha(accent, 52), Theme.WithAlpha(accent, 42));
            b.BorderColor = Theme.WithAlpha(accent, 105);
            b.HoverBorderColor = Theme.WithAlpha(accent, 185);
            b.TextColor = accent;
            b.CornerRadius = 8;
            b.Font = Theme.MicroBoldFont;
            b.SetBounds(x, y, w, h);
            parent.Controls.Add(b);
            if (isAction) _actionButtons.Add(b);
            return b;
        }

        private void BuildUi()
        {
            Text = "显存管家 · 本地模型显卡控制台";
            StartPosition = FormStartPosition.CenterScreen;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int initW = Math.Min(Ui.S(1140), wa.Width - Ui.S(36));
            int initH = Math.Min(Ui.S(826), wa.Height - Ui.S(36));
            ClientSize = new Size(initW, initH);
            MinimumSize = new Size(Ui.S(1020), Math.Min(Ui.S(780), wa.Height - Ui.S(16)));
            BackColor = Theme.Bg;
            Font = Theme.BodyFont;
            ForeColor = Theme.TextMain;

            // Header bar
            DoubleBufPanel header = new DoubleBufPanel();
            header.Dock = DockStyle.Top;
            header.Height = Ui.S(68);
            header.Width = initW;
            header.BackColor = Theme.BarBg;
            header.Paint += delegate(object sender, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Theme.PrepareGraphics(g);
                g.Clear(Theme.BarBg);
                using (Pen dp = new Pen(Theme.BarBorder, 1f))
                    g.DrawLine(dp, 0, header.Height - 1, header.Width, header.Height - 1);
                Theme.DrawChipLogo(g, new RectangleF(Ui.S(20), Ui.S(12), Ui.S(44), Ui.S(44)), false, Color.Transparent);
                SizeF tSz = g.MeasureString("显存管家", Theme.TitleFont);
                RectangleF verR = new RectangleF(Ui.S(76) + tSz.Width + Ui.SF(6f), Ui.SF(15f), Ui.SF(40f), Ui.SF(18f));
                Theme.DrawPill(g, verR, Theme.WithAlpha(Theme.Cyan, 28), Theme.WithAlpha(Theme.Cyan, 95),
                    "v2.0", Theme.MicroBoldFont, Theme.Cyan, false, Color.Transparent);
            };
            Controls.Add(header);

            header.Controls.Add(MakeLabel("显存管家", Theme.TitleFont, Theme.TextMain, Ui.S(76), Ui.S(10), Ui.S(160), Ui.S(28)));
            header.Controls.Add(MakeLabel("本地大模型 / 统一网关 / 字幕转写 · 显卡显存智能调度", Theme.MicroFont, Theme.TextMuted, Ui.S(77), Ui.S(40), Ui.S(480), Ui.S(18)));

            _statusBadge = new StatusBadgeControl();
            header.Controls.Add(_statusBadge);

            _btnHideTray = AddGhostBtn(header, "隐藏到托盘", 0, Ui.S(18), Ui.S(96), Ui.S(32), Theme.TextBody, false);
            _btnHideTray.Font = Theme.SmallBoldFont;
            _btnHideTray.Click += delegate { HideToTray(); };

            _btnExit = AddGhostBtn(header, "退出", 0, Ui.S(18), Ui.S(62), Ui.S(32), Theme.RedBright, false);
            _btnExit.Font = Theme.SmallBoldFont;
            _btnExit.Click += delegate { _reallyExit = true; Application.Exit(); };

            Action layoutHeader = delegate
            {
                int hw = header.ClientSize.Width;
                _btnExit.SetBounds(hw - Ui.S(82), Ui.S(18), Ui.S(62), Ui.S(32));
                _btnHideTray.SetBounds(hw - Ui.S(188), Ui.S(18), Ui.S(96), Ui.S(32));
                _statusBadge.SetBounds(Math.Max(Ui.S(320), hw - Ui.S(458)), Ui.S(16), Ui.S(258), Ui.S(36));
            };
            layoutHeader();
            header.Resize += delegate { layoutHeader(); };

            // Footer bar
            DoubleBufPanel footer = new DoubleBufPanel();
            footer.Dock = DockStyle.Bottom;
            footer.Height = Ui.S(28);
            footer.Width = initW;
            footer.BackColor = Theme.BarBg;
            footer.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (Pen dp = new Pen(Theme.BarBorder, 1f))
                    e.Graphics.DrawLine(dp, 0, 0, footer.Width, 0);
            };
            Controls.Add(footer);

            _lblFooterLeft = MakeLabel("就绪", Theme.MicroFont, Theme.TextMuted, Ui.S(20), Ui.S(5), Ui.S(600), Ui.S(18));
            footer.Controls.Add(_lblFooterLeft);

            _lblFooterRight = MakeLabel(_svc.InstallDir + "  ·  日志已落盘", Theme.MicroFont, Theme.TextMuted, 0, Ui.S(5), Ui.S(340), Ui.S(18));
            _lblFooterRight.TextAlign = ContentAlignment.MiddleRight;
            footer.Controls.Add(_lblFooterRight);

            Action layoutFooter = delegate
            {
                int fw = footer.ClientSize.Width;
                int rw = Math.Min(Ui.S(360), fw / 3);
                _lblFooterRight.SetBounds(fw - rw - Ui.S(18), Ui.S(5), rw, Ui.S(18));
                _lblFooterLeft.SetBounds(Ui.S(20), Ui.S(5), Math.Max(Ui.S(200), fw - rw - Ui.S(48)), Ui.S(18));
            };
            layoutFooter();
            footer.Resize += delegate { layoutFooter(); };

            // Body container
            Panel body = new Panel();
            body.Dock = DockStyle.Fill;
            body.BackColor = Theme.Bg;
            body.Size = new Size(initW, Math.Max(Ui.S(460), initH - header.Height - footer.Height));
            Controls.Add(body);
            Controls.SetChildIndex(header, 2);
            Controls.SetChildIndex(footer, 1);
            Controls.SetChildIndex(body, 0);

            int pad = Ui.S(14);
            int gap = Ui.S(12);
            Panel leftCol = new Panel();
            leftCol.BackColor = Theme.Bg;
            body.Controls.Add(leftCol);

            Panel rightCol = new Panel();
            rightCol.BackColor = Theme.Bg;
            body.Controls.Add(rightCol);

            Action layoutBody = delegate
            {
                int cw = body.ClientSize.Width;
                int ch = body.ClientSize.Height;
                int rw = Math.Max(Ui.S(336), Math.Min(Ui.S(420), (int)Math.Round(cw * 0.34f)));
                int lw = Math.Max(Ui.S(480), cw - pad * 2 - gap - rw);
                leftCol.SetBounds(pad, pad, lw, Math.Max(Ui.S(400), ch - pad * 2));
                rightCol.SetBounds(pad + lw + gap, pad, rw, Math.Max(Ui.S(400), ch - pad * 2));
            };
            layoutBody();
            body.Resize += delegate { layoutBody(); };

            // === LEFT 1: GPU Hero Telemetry Card ===
            _gpuHero = new GpuHeroCard();
            _gpuHero.SetConfig(_svc.Config);
            _gpuHero.SetBounds(0, 0, leftCol.Width, Ui.S(196));
            _gpuHero.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _gpuHero.RestorePowerClicked += delegate
            {
                RunAction("恢复默认功率", delegate { return _svc.RestorePowerDefault(); }, false);
            };
            leftCol.Controls.Add(_gpuHero);

            // === LEFT 2: Quick Actions Card ===
            GlassCard actCard = new GlassCard();
            actCard.SetBounds(0, Ui.S(208), leftCol.Width, Ui.S(148));
            actCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            leftCol.Controls.Add(actCard);

            actCard.Controls.Add(MakeLabel("一键控制", Theme.H2Font, Theme.TextMain, Ui.S(18), Ui.S(10), Ui.S(180), Ui.S(22)));

            _lblHotkeyPill = MakeLabel("快捷键：Ctrl+Alt+F9 / F10", Theme.MicroBoldFont, Theme.GreenBright, 0, Ui.S(11), Ui.S(250), Ui.S(20));
            _lblHotkeyPill.TextAlign = ContentAlignment.MiddleRight;
            actCard.Controls.Add(_lblHotkeyPill);

            _btnRelease = new ModernButton("一键释放显卡",
                Color.FromArgb(225, 29, 72), Color.FromArgb(159, 18, 57),
                Color.FromArgb(244, 63, 94), Color.FromArgb(190, 18, 60));
            _btnRelease.BorderColor = Color.FromArgb(110, 251, 113, 133);
            _btnRelease.HoverBorderColor = Color.FromArgb(200, 253, 164, 175);
            _btnRelease.Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
            _btnRelease.SubText = "Ctrl+Alt+F9 · 停字幕 / 模型 / 网关 / Embedding";
            _btnRelease.IconKind = ButtonIconKind.Power;
            _btnRelease.CornerRadius = 11;
            _btnRelease.Click += delegate { RunAction("一键释放显卡", delegate { return _svc.ReleaseAll(true); }, true); };
            actCard.Controls.Add(_btnRelease);
            _actionButtons.Add(_btnRelease);

            _btnRestore = new ModernButton("恢复上次状态",
                Color.FromArgb(16, 185, 129), Color.FromArgb(4, 120, 87),
                Color.FromArgb(52, 211, 153), Color.FromArgb(5, 150, 105));
            _btnRestore.BorderColor = Color.FromArgb(110, 110, 231, 183);
            _btnRestore.HoverBorderColor = Color.FromArgb(200, 167, 243, 208);
            _btnRestore.Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
            _btnRestore.SubText = "Ctrl+Alt+F10 · 智能还原释放前服务";
            _btnRestore.IconKind = ButtonIconKind.Restore;
            _btnRestore.CornerRadius = 11;
            _btnRestore.Click += delegate { RunAction("恢复上次状态", delegate { return _svc.RestoreLastState(); }, true); };
            actCard.Controls.Add(_btnRestore);
            _actionButtons.Add(_btnRestore);

            _btnUnloadKeepGw = AddGhostBtn(actCard, "仅卸载模型 (留网关)", 0, 0, 100, Ui.S(32), Theme.AmberBright, true);
            _btnUnloadKeepGw.Click += delegate { RunAction("仅卸载模型", delegate { return _svc.UnloadModelsKeepGateway(); }, false); };

            _btnStartGw = AddGhostBtn(actCard, string.Format("启动网关 {0}", _svc.Config.GatewayPort), 0, 0, 100, Ui.S(32), Theme.Cyan, true);
            _btnStartGw.Click += delegate { OnStartGatewayClick(); };

            _btnStartW = AddGhostBtn(actCard, "继续字幕", 0, 0, 100, Ui.S(32), Theme.GreenBright, true);
            _btnStartW.Click += delegate { RunAction("继续字幕", delegate { return _svc.StartWhisper(); }, false); };

            _btnPauseW = AddGhostBtn(actCard, "暂停 (当前完)", 0, 0, 100, Ui.S(32), Theme.TextBody, true);
            _btnPauseW.Click += delegate { RunAction("暂停字幕", delegate { return _svc.PauseWhisper(); }, false); };

            _btnStopW = AddGhostBtn(actCard, "暂停 (立即存断点)", 0, 0, 100, Ui.S(32), Theme.AmberBright, true);
            _btnStopW.Click += delegate { RunAction("暂停字幕(立即)", delegate { return _svc.StopWhisperImmediate(); }, false); };

            ModernButton[] smallBtns = new ModernButton[] { _btnUnloadKeepGw, _btnStartGw, _btnStartW, _btnPauseW, _btnStopW };
            Action layoutActCard = delegate
            {
                int aw = actCard.ClientSize.Width;
                _lblHotkeyPill.SetBounds(Math.Max(Ui.S(120), aw - Ui.S(278)), Ui.S(11), Ui.S(260), Ui.S(20));

                int lx = Ui.S(18), rx = Ui.S(18), bgap = Ui.S(10);
                int innerW = Math.Max(Ui.S(320), aw - lx - rx);
                int heroW = (innerW - bgap) / 2;
                int heroY = Ui.S(38), heroH = Ui.S(56);
                _btnRelease.SetBounds(lx, heroY, heroW, heroH);
                _btnRestore.SetBounds(lx + heroW + bgap, heroY, innerW - heroW - bgap, heroH);

                int sgap = Ui.S(8);
                int[] weights = new int[] { 136, 108, 86, 108, 134 };
                int avail = Math.Max(Ui.S(300), innerW - sgap * (smallBtns.Length - 1));
                int wsum = 0;
                foreach (int ww in weights) wsum += ww;
                int cx = lx;
                int sy = Ui.S(104), sh = Ui.S(32);
                for (int i = 0; i < smallBtns.Length; i++)
                {
                    int bw = (i == smallBtns.Length - 1)
                        ? Math.Max(Ui.S(58), aw - rx - cx)
                        : Math.Max(Ui.S(58), (int)Math.Round((double)avail * weights[i] / wsum));
                    smallBtns[i].SetBounds(cx, sy, bw, sh);
                    cx += bw + sgap;
                }
            };
            layoutActCard();
            actCard.Resize += delegate { layoutActCard(); };

            // === LEFT 3: Managed Services Card ===
            GlassCard listCard = new GlassCard();
            int listTop = Ui.S(368);
            listCard.SetBounds(0, listTop, leftCol.Width, Math.Max(Ui.S(260), leftCol.Height - listTop));
            listCard.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            listCard.Paint += delegate(object sender, PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                Theme.PrepareGraphics(g);
                string mainTitle = "受管服务状态";
                string subTitle = "· 每 3 秒自动刷新";
                SizeF ts = g.MeasureString(mainTitle, Theme.H2Font);
                using (SolidBrush tb = new SolidBrush(Theme.TextMain))
                    g.DrawString(mainTitle, Theme.H2Font, tb, Ui.SF(18f), Ui.SF(11f));
                using (SolidBrush sb = new SolidBrush(Theme.TextMuted))
                    g.DrawString(subTitle, Theme.MicroFont, sb, Ui.SF(18f) + ts.Width + Ui.SF(6f), Ui.SF(13.5f));
            };
            leftCol.Controls.Add(listCard);

            _btnRefresh = AddGhostBtn(listCard, "立即刷新", 0, Ui.S(9), Ui.S(80), Ui.S(26), Theme.Cyan, false);
            _btnRefresh.Click += delegate { TriggerRefresh(true); };

            _serviceRows = new ServiceRowControl[5];
            string[] names = new string[] { string.Format("统一网关 ({0})", _svc.Config.GatewayPort), "模型推理后端", "本地直连模型", "Embedding 服务", _svc.Config.TaskName };
            for (int i = 0; i < 5; i++)
            {
                ServiceRowControl rc = new ServiceRowControl();
                rc.ServiceName = names[i];
                rc.DetailText = "正在采集…";
                listCard.Controls.Add(rc);
                _serviceRows[i] = rc;
            }
            Action layoutServiceRows = delegate
            {
                int lw2 = listCard.ClientSize.Width;
                _btnRefresh.SetBounds(lw2 - Ui.S(98), Ui.S(9), Ui.S(80), Ui.S(26));
                int sx = Ui.S(16), sr = Ui.S(16), topY = Ui.S(42), botPad = Ui.S(12), rgap = Ui.S(6);
                int availH = Math.Max(Ui.S(200), listCard.ClientSize.Height - topY - botPad - rgap * 4);
                int rowH = Math.Max(Ui.S(42), Math.Min(Ui.S(60), availH / 5));
                for (int i = 0; i < 5; i++)
                {
                    _serviceRows[i].SetBounds(sx, topY + i * (rowH + rgap), Math.Max(Ui.S(200), lw2 - sx - sr), rowH);
                }
            };
            layoutServiceRows();
            listCard.Resize += delegate { layoutServiceRows(); };

            // === RIGHT 1: Other GPU Programs (Custom Dark Scroll List) ===
            GlassCard otherCard = new GlassCard();
            otherCard.SetBounds(0, 0, rightCol.Width, Ui.S(276));
            otherCard.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            rightCol.Controls.Add(otherCard);

            otherCard.Controls.Add(MakeLabel("其他 GPU 程序", Theme.H2Font, Theme.TextMain, Ui.S(16), Ui.S(11), Ui.S(140), Ui.S(22)));
            _lblOtherCount = MakeLabel("只读保护", Theme.MicroBoldFont, Theme.GreenBright, 0, Ui.S(13), Ui.S(144), Ui.S(18));
            _lblOtherCount.TextAlign = ContentAlignment.MiddleRight;
            otherCard.Controls.Add(_lblOtherCount);
            otherCard.Controls.Add(MakeLabel("桌面、浏览器、聊天软件等，绝不会强杀", Theme.MicroFont, Theme.TextMuted, Ui.S(16), Ui.S(33), Ui.S(320), Ui.S(16)));

            _otherGpuList = new OtherGpuListControl();
            otherCard.Controls.Add(_otherGpuList);

            Action layoutOtherCard = delegate
            {
                int ow = otherCard.ClientSize.Width;
                _lblOtherCount.SetBounds(ow - Ui.S(160), Ui.S(13), Ui.S(144), Ui.S(18));
                _otherGpuList.SetBounds(Ui.S(14), Ui.S(54), Math.Max(Ui.S(120), ow - Ui.S(28)), Math.Max(Ui.S(80), otherCard.ClientSize.Height - Ui.S(66)));
            };
            layoutOtherCard();
            otherCard.Resize += delegate { layoutOtherCard(); };

            // === RIGHT 2: Activity Log (Custom Dark Scroll View + actions) ===
            GlassCard logCard = new GlassCard();
            int logTop = Ui.S(288);
            logCard.SetBounds(0, logTop, rightCol.Width, Math.Max(Ui.S(240), rightCol.Height - logTop));
            logCard.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            rightCol.Controls.Add(logCard);

            logCard.Controls.Add(MakeLabel("运行日志", Theme.H2Font, Theme.TextMain, Ui.S(16), Ui.S(12), Ui.S(110), Ui.S(22)));

            _btnLogOpen = AddGhostBtn(logCard, "打开", 0, Ui.S(10), Ui.S(46), Ui.S(24), Theme.TextDim, false);
            _btnLogOpen.Click += delegate
            {
                try
                {
                    if (!File.Exists(_svc.LogFile)) File.WriteAllText(_svc.LogFile, "", Encoding.UTF8);
                    Process.Start("notepad.exe", "\"" + _svc.LogFile + "\"");
                }
                catch { }
            };

            _btnLogCopy = AddGhostBtn(logCard, "复制", 0, Ui.S(10), Ui.S(46), Ui.S(24), Theme.Cyan, false);
            _btnLogCopy.Click += delegate
            {
                try
                {
                    string txt = _logView.GetAllText();
                    if (!string.IsNullOrEmpty(txt))
                    {
                        Clipboard.SetText(txt);
                        AddLog("已复制全部界面日志到剪贴板。");
                    }
                }
                catch { }
            };

            _btnLogClear = AddGhostBtn(logCard, "清空", 0, Ui.S(10), Ui.S(46), Ui.S(24), Theme.TextDim, false);
            _btnLogClear.Click += delegate
            {
                _logView.Clear();
                AddLog("已清空当前窗口显示（磁盘历史日志不受影响）。");
            };

            _logView = new DarkLogControl();
            logCard.Controls.Add(_logView);

            Action layoutLogCard = delegate
            {
                int lgw = logCard.ClientSize.Width;
                _btnLogClear.SetBounds(lgw - Ui.S(60), Ui.S(10), Ui.S(46), Ui.S(24));
                _btnLogCopy.SetBounds(lgw - Ui.S(112), Ui.S(10), Ui.S(46), Ui.S(24));
                _btnLogOpen.SetBounds(lgw - Ui.S(164), Ui.S(10), Ui.S(46), Ui.S(24));
                _logView.SetBounds(Ui.S(14), Ui.S(44), Math.Max(Ui.S(120), lgw - Ui.S(28)), Math.Max(Ui.S(100), logCard.ClientSize.Height - Ui.S(58)));
            };
            layoutLogCard();
            logCard.Resize += delegate { layoutLogCard(); };

            FormClosing += MainForm_FormClosing;
        }

        private void UpdateHotkeyPill()
        {
            if (_lblHotkeyPill == null) return;
            if (!_settings.HotkeysEnabled)
            {
                _lblHotkeyPill.Text = "全局快捷键已关闭";
                _lblHotkeyPill.ForeColor = Theme.TextMuted;
            }
            else if (_hotkeysOk)
            {
                _lblHotkeyPill.Text = "● 热键 Ctrl+Alt+F9 / F10 已就绪";
                _lblHotkeyPill.ForeColor = Theme.GreenBright;
            }
            else
            {
                _lblHotkeyPill.Text = "● 热键注册失败（可能被占用）";
                _lblHotkeyPill.ForeColor = Theme.AmberBright;
            }
        }

        private void UpdateSnapshotPreview()
        {
            if (_btnRestore == null) return;
            LastState snap = _svc.ReadSnapshotPreview();
            if (snap == null)
            {
                _btnRestore.SubText = string.Format("Ctrl+Alt+F10 · 无快照时默认启动网关 {0}", _svc.Config.GatewayPort);
                return;
            }
            if (snap.Gateway)
            {
                string extra = !string.IsNullOrEmpty(snap.ActiveBackend) ? (" + " + snap.ActiveBackend) : "";
                _btnRestore.SubText = "Ctrl+Alt+F10 · 还原网关" + extra;
            }
            else if (snap.Whisper)
            {
                _btnRestore.SubText = "Ctrl+Alt+F10 · 断点续跑字幕";
            }
            else if (snap.Embedding)
            {
                _btnRestore.SubText = "Ctrl+Alt+F10 · 还原 Embedding 服务";
            }
            else
            {
                _btnRestore.SubText = "Ctrl+Alt+F10 · 还原上次服务快照";
            }
        }

        private void OnStartGatewayClick()
        {
            if (_uiBusy) return;
            RunAction("启动网关", delegate
            {
                List<string> logs = new List<string>();
                StatusSnapshot cur = _svc.GetStatus(false);
                if (cur.WhisperWorkerCount > 0)
                {
                    logs.Add("字幕正在占用显存，为保证网关后端能加载，先停止字幕再启动网关。");
                    logs.AddRange(_svc.StopWhisperImmediate());
                }
                logs.AddRange(_svc.StartGateway());
                return logs;
            }, true);
        }

        private void TriggerRefresh(bool fullCoverage)
        {
            if (_refreshing) return;
            _refreshing = true;
            bool captureFull = fullCoverage;
            ThreadPool.QueueUserWorkItem(delegate(object obj)
            {
                StatusSnapshot snap = null;
                try { snap = _svc.GetStatus(captureFull); } catch { }
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        _refreshing = false;
                        if (snap != null) ApplyStatus(snap);
                    }));
                }
                catch { }
            });
        }

        private void ApplyStatus(StatusSnapshot s)
        {
            _gpuHero.UpdateSnapshot(s);

            string badgeText;
            Color badgeColor;
            Icon ic;
            if (s.AnyManagedGpuBusy)
            {
                badgeText = "本地 AI 正在占用显卡";
                badgeColor = Theme.AmberBright;
                ic = _icoBusy;
            }
            else if (s.EmbeddingRunning)
            {
                badgeText = "仅 Embedding 在线";
                badgeColor = Theme.Blue;
                ic = _icoEmbed;
            }
            else if (s.GatewayRunning)
            {
                badgeText = "网关在线（未加载模型）";
                badgeColor = Theme.Cyan;
                ic = _icoIdle;
            }
            else
            {
                badgeText = "显卡可用（无本地模型）";
                badgeColor = Theme.GreenBright;
                ic = _icoFree;
            }
            _statusBadge.SetBadge(badgeText, badgeColor);
            if (_tray.Icon != ic) _tray.Icon = ic;

            string tt = s.GpuValid
                ? string.Format("显存管家 · 空闲 {0:F1} GB · {1:F0}W", s.GpuFreeGb, s.GpuPowerLimitW)
                : "显存管家 v2.0";
            _tray.Text = tt.Length > 60 ? tt.Substring(0, 60) : tt;

            for (int i = 0; i < _serviceRows.Length && i < s.Rows.Count; i++)
            {
                _serviceRows[i].SetData(s.Rows[i]);
            }

            _otherGpuList.SetItems(s.OtherGpuItems);
            _lblOtherCount.Text = string.Format("只读保护 · {0} 类", s.OtherGpuItems.Count);
            UpdateSnapshotPreview();

            LastState snap = _svc.ReadSnapshotPreview();
            string snapTxt = snap != null && !string.IsNullOrEmpty(snap.SavedAt) ? ("快照：" + snap.SavedAt) : "暂无释放快照";
            _lblFooterLeft.Text = string.Format("最近刷新 {0:HH:mm:ss}   ·   {1}   ·   Ctrl+Alt+F9 释放 / F10 恢复", DateTime.Now, snapTxt);
        }

        private Color PickLogColor(string line)
        {
            if (line.Contains("出错") || line.Contains("失败") || line.Contains("异常")) return Theme.RedBright;
            if (line.Contains("警告") || line.Contains("被占用") || line.Contains("跳过") || line.Contains("还在执行")) return Theme.AmberBright;
            if (line.Contains(">>>")) return Theme.Cyan;
            if (line.Contains("已启动") || line.Contains("已完成") || line.Contains("预热完成") || line.Contains("已就绪") || line.Contains("已联动恢复") || line.Contains("全部停止")) return Theme.GreenBright;
            return Theme.TextBody;
        }

        private void AddLog(string msg)
        {
            if (_logView == null || _logView.IsDisposed) return;
            DateTime now = DateTime.Now;
            string ts = now.ToString("HH:mm:ss");
            string fileTs = now.ToString("yyyy-MM-dd HH:mm:ss");
            string[] lines = (msg ?? "").Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string l in lines)
            {
                string trimmed = l.TrimEnd();
                _logView.AppendEntry(ts, trimmed, PickLogColor(trimmed));
                _svc.AppendLogFile(string.Format("[{0}] {1}", fileTs, trimmed));
            }
        }

        private void UnlockUi()
        {
            _uiBusy = false;
            try
            {
                if (IsHandleCreated && !IsDisposed)
                {
                    BeginInvoke(new Action(delegate { try { SetButtonsEnabled(true); } catch { } }));
                }
            }
            catch { }
        }

        private void RunAction(string title, Func<List<string>> work, bool notifyBalloon)
        {
            if (_uiBusy)
            {
                AddLog("上一个操作还在执行中，请稍候（当前请求：" + title + "）。");
                return;
            }
            _uiBusy = true;
            SetButtonsEnabled(false);
            AddLog(">>> 开始执行：" + title);
            ThreadPool.QueueUserWorkItem(delegate(object obj)
            {
                List<string> res = new List<string>();
                try { res = work(); }
                catch (Exception ex) { res.Add("执行出错：" + ex.Message); }
                UnlockUi();
                if (IsDisposed || !IsHandleCreated) return;
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        _uiBusy = false;
                        try { SetButtonsEnabled(true); } catch { }
                        foreach (string r in res) if (!string.IsNullOrWhiteSpace(r)) AddLog("    " + r);
                        if (notifyBalloon && res.Count > 0)
                        {
                            string tip = string.Join(" ", res.Skip(Math.Max(0, res.Count - 2)).ToArray());
                            if (tip.Length > 220) tip = tip.Substring(0, 220);
                            ShowBalloon(title + " 完成", tip);
                        }
                        TriggerRefresh(true);
                    }));
                }
                catch { }
            });
        }

        private void SetButtonsEnabled(bool enabled)
        {
            foreach (ModernButton b in _actionButtons) b.Enabled = enabled;
            if (_btnRefresh != null) _btnRefresh.Enabled = enabled;
        }

        private void ShowBalloon(string title, string text)
        {
            try
            {
                _tray.BalloonTipTitle = title;
                _tray.BalloonTipText = text;
                _tray.BalloonTipIcon = ToolTipIcon.Info;
                _tray.ShowBalloonTip(4000);
            }
            catch { }
        }

        private void HideToTray()
        {
            Hide();
            ShowInTaskbar = false;
            if (!_trayTipShown)
            {
                _trayTipShown = true;
                ShowBalloon("显存管家已最小化到托盘", "仍在后台运行，全局快捷键 Ctrl+Alt+F9 可随时释放显卡。双击右下角托盘图标重新打开。");
            }
        }

        private void ShowMainWindow()
        {
            Show();
            ShowInTaskbar = true;
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            NativeMethods.ShowWindow(Handle, 9);
            Activate();
            NativeMethods.SetForegroundWindow(Handle);
            TriggerRefresh(false);
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_reallyExit && e.CloseReason == CloseReason.UserClosing && _settings.CloseToTray)
            {
                e.Cancel = true;
                HideToTray();
            }
        }

        // 缺陷 5 修复：只在 OnHandleCreated 注册一次并检查返回值
        private bool RegisterHotkeys()
        {
            bool ok1 = false, ok2 = false;
            try
            {
                if (!_settings.HotkeysEnabled)
                {
                    _hotkeysOk = false;
                    UpdateHotkeyPill();
                    return false;
                }
                UnregisterHotkeys();
                uint mod = MOD_CONTROL | MOD_ALT | MOD_NOREPEAT;
                ok1 = NativeMethods.RegisterHotKey(Handle, HOTKEY_RELEASE, mod, 0x78); // F9
                ok2 = NativeMethods.RegisterHotKey(Handle, HOTKEY_RESTORE, mod, 0x79); // F10
                _hotkeysOk = ok1 && ok2;
                UpdateHotkeyPill();
                if (!_hotkeysOk && !_hotkeyWarned)
                {
                    _hotkeyWarned = true;
                    string failed = (!ok1 && !ok2) ? "Ctrl+Alt+F9 和 F10" : (!ok1 ? "Ctrl+Alt+F9" : "Ctrl+Alt+F10");
                    AddLog("警告：全局快捷键 " + failed + " 注册失败，可能被其他软件占用；仍可直接点击界面按钮使用。");
                }
            }
            catch { _hotkeysOk = false; UpdateHotkeyPill(); }
            return _hotkeysOk;
        }

        private void UnregisterHotkeys()
        {
            try
            {
                NativeMethods.UnregisterHotKey(Handle, HOTKEY_RELEASE);
                NativeMethods.UnregisterHotKey(Handle, HOTKEY_RESTORE);
            }
            catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.ApplyDarkTitleBar(Handle);
            RegisterHotkeys();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HOTKEY_RELEASE)
                    RunAction("快捷键释放显卡", delegate { return _svc.ReleaseAll(true); }, true);
                else if (id == HOTKEY_RESTORE)
                    RunAction("快捷键恢复上次状态", delegate { return _svc.RestoreLastState(); }, true);
            }
            else if (Program.WM_SHOW_EXISTING != 0 && (uint)m.Msg == Program.WM_SHOW_EXISTING)
            {
                ShowMainWindow();
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                UnregisterHotkeys();
                if (_timer != null) { _timer.Stop(); _timer.Dispose(); }
                if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }
}

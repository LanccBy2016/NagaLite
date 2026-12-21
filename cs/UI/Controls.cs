using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using GattService = Windows.Devices.Bluetooth.GenericAttributeProfile.GattDeviceService;
using GattCharacteristic = Windows.Devices.Bluetooth.GenericAttributeProfile.GattCharacteristic;
using GattValueChangedEventArgs = Windows.Devices.Bluetooth.GenericAttributeProfile.GattValueChangedEventArgs;
using GattCommunicationStatus = Windows.Devices.Bluetooth.GenericAttributeProfile.GattCommunicationStatus;
using GattWriteOption = Windows.Devices.Bluetooth.GenericAttributeProfile.GattWriteOption;
using GattCharacteristicProperties = Windows.Devices.Bluetooth.GenericAttributeProfile.GattCharacteristicProperties;
using GattCccdValue = Windows.Devices.Bluetooth.GenericAttributeProfile.GattClientCharacteristicConfigurationDescriptorValue;
using DeviceInformation = Windows.Devices.Enumeration.DeviceInformation;
using BluetoothLEDevice = Windows.Devices.Bluetooth.BluetoothLEDevice;
using CryptographicBuffer = Windows.Security.Cryptography.CryptographicBuffer;

namespace NagaLite
{
    // ======================= 自绘控件 =======================
    class FocusFreeButton : Button
    {
        protected override bool ShowFocusCues { get { return false; } }
    }

    // 自绘圆角按钮：完全接管绘制，避免 Windows 在窗体失活/弹层打开时给按钮画白色焦点框
    class TileButton : FocusFreeButton
    {
        public int Radius = 8;
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath gp = new GraphicsPath())
            {
                int d = Radius * 2;
                gp.AddArc(r.X, r.Y, d, d, 180, 90);
                gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                gp.CloseFigure();
                using (SolidBrush b = new SolidBrush(BackColor)) g.FillPath(b, gp);
            }
            Color fg = Enabled ? ForeColor : Color.FromArgb(0x60, 0x69, 0x73);
            TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            Rectangle tr;
            if (TextAlign == ContentAlignment.MiddleLeft || TextAlign == ContentAlignment.TopLeft || TextAlign == ContentAlignment.BottomLeft)
            {
                flags |= TextFormatFlags.Left;
                tr = new Rectangle(Padding.Left, 0, Width - Padding.Left - 4, Height);
            }
            else
            {
                flags |= TextFormatFlags.HorizontalCenter;
                tr = new Rectangle(0, 0, Width, Height);
            }
            TextRenderer.DrawText(g, Text, Font, tr, fg, flags);
        }
    }

    class DropShadowForm : Form
    {
        [DllImport("user32.dll")] protected static extern bool ReleaseCapture();
        [DllImport("user32.dll")] protected static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }
        }
        protected static Region RoundRegion(Rectangle r, int rad)
        {
            using (GraphicsPath gp = new GraphicsPath())
            {
                int d = rad * 2;
                gp.AddArc(r.X, r.Y, d, d, 180, 90);
                gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                gp.CloseFigure();
                return new Region(gp);
            }
        }
    }


    // ======================= 亮度滑条（自绘） =======================
    class MiniSlider : Control
    {
        int _v = 33;
        public int Max = 100;
        public event EventHandler ValueChanged;
        public MiniSlider()
        {
            DoubleBuffered = true; Height = 22; Cursor = Cursors.Hand; BackColor = C.CARD;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
        public int Value
        {
            get { return _v; }
            set
            {
                int nv = Math.Max(0, Math.Min(Max, value));
                if (nv != _v) { _v = nv; Invalidate(); if (ValueChanged != null) ValueChanged(this, EventArgs.Empty); }
            }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int pad = 8; int y = Height / 2;
            using (Pen track = new Pen(Enabled ? Color.FromArgb(0x46, 0x51, 0x5E) : Color.FromArgb(0x33, 0x3A, 0x44), 4f)) e.Graphics.DrawLine(track, pad, y, Width - pad, y);
            int kx = pad + (int)Math.Round((Width - 2 * pad) * _v / (double)Max);
            Color fillCol = Enabled ? C.ACCENT : Color.FromArgb(0x45, 0x4D, 0x57);
            Color knobCol = Enabled ? C.FG : Color.FromArgb(0x63, 0x6C, 0x77);
            using (Pen fill = new Pen(fillCol, 4f)) e.Graphics.DrawLine(fill, pad, y, kx, y);
            using (Brush b = new SolidBrush(knobCol)) e.Graphics.FillEllipse(b, kx - 6, y - 6, 12, 12);
        }
        protected override void OnMouseDown(MouseEventArgs e) { setFrom(e.X); }
        protected override void OnMouseMove(MouseEventArgs e) { if (e.Button == MouseButtons.Left) setFrom(e.X); }
        void setFrom(int x)
        {
            int pad = 8; int w = Width - 2 * pad;
            if (w <= 0) return;
            Value = (int)Math.Round((x - pad) * (double)Max / w);
        }
    }

    class SwatchBar : Control
    {
        public Color[] Colors = new Color[0];
        public event Action<int> Pick;
        public SwatchBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = C.BG; Cursor = Cursors.Hand; Size = new Size(60, 24);
        }
        static GraphicsPath RRect(RectangleF r, float rad)
        {
            float d = rad * 2; GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(BackColor)) g.FillRectangle(bg, ClientRectangle);
            for (int i = 0; i < Colors.Length; i++)
            {
                RectangleF r = new RectangleF(i * 30 + 0.5f, 0.5f, 22f, 22f);
                using (GraphicsPath p = RRect(r, 7f))
                {
                    Color col = Colors[i];
                    if (!Enabled) col = Color.FromArgb(128, (int)((col.R + 70) / 2), (int)((col.G + 70) / 2), (int)((col.B + 70) / 2));
                    using (SolidBrush b = new SolidBrush(col)) g.FillPath(b, p);
                    using (Pen pen = new Pen(Enabled ? Color.FromArgb(110, 255, 255, 255) : Color.FromArgb(60, 255, 255, 255), 1f)) g.DrawPath(pen, p);
                }
            }
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (!Enabled) return;
            int idx = e.X < 30 ? 0 : 1;
            if (idx < Colors.Length && Pick != null) Pick(idx);
            base.OnMouseDown(e);
        }
    }

    class ToggleSwitch : Control
    {
        bool _on = true;
        float _t = 1f;
        public event EventHandler CheckedChanged;
        public ToggleSwitch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            Size = new Size(38, 20); Cursor = Cursors.Hand; BackColor = C.BG;
        }
        public bool Checked
        {
            get { return _on; }
            set
            {
                if (_on != value)
                {
                    _on = value; Invalidate();
                    if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
                }
            }
        }
        static GraphicsPath Round(RectangleF r, float rad)
        {
            float d = rad * 2;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float target = _on ? 1f : 0f;
            _t += (target - _t) * 0.35f;
            if (Math.Abs(target - _t) < 0.01f) _t = target; else Invalidate();
            RectangleF tr = new RectangleF(0.5f, (Height - 18f) / 2f, Width - 1f, 18f);
            Color offCol = Color.FromArgb(190, 197, 207);
            Color onCol = C.ACCENT;
            int ar = (int)(offCol.R + (onCol.R - offCol.R) * _t);
            int ag = (int)(offCol.G + (onCol.G - offCol.G) * _t);
            int ab = (int)(offCol.B + (onCol.B - offCol.B) * _t);
            using (GraphicsPath p = Round(tr, 9f))
            using (SolidBrush b = new SolidBrush(Color.FromArgb(ar, ag, ab)))
                g.FillPath(b, p);
            float kx = 2f + _t * (Width - 4f - 14f);
            float ky = (Height - 14f) / 2f;
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(40, 0, 0, 0))) g.FillEllipse(sh, kx, ky + 1f, 14f, 14f);
            using (SolidBrush kb = new SolidBrush(Color.White)) g.FillEllipse(kb, kx, ky, 14f, 14f);
        }
        protected override void OnMouseEnter(EventArgs e) { Invalidate(); base.OnMouseEnter(e); }
        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }
    }
}

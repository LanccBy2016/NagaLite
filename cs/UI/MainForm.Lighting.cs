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
    partial class MainForm : Form
    {
        void RestartLightTimer()
        {
            if (lightDebounce == null)
            {
                lightDebounce = new System.Windows.Forms.Timer();
                lightDebounce.Interval = 800;
                lightDebounce.Tick += delegate { lightDebounce.Stop(); ApplyCustomLight(); };
            }
            lightDebounce.Stop(); lightDebounce.Start();
        }

        void ApplyCustomLight()
        {
            string[] effKeys = new string[] { "static", "reactive", "breath", "spectrum", "wave" };
            string eff = effKeys[Math.Max(0, Math.Min(effKeys.Length - 1, selEffect))];
            int needColors = (eff == "static" || eff == "reactive") ? 1 : (eff == "breath" ? 2 : 0);
            int[] col = null;
            if (needColors == 1) col = new int[] { palette[0].R, palette[0].G, palette[0].B };
            else if (needColors == 2) { Color c2 = palette.Count > 1 ? palette[1] : palette[0]; col = new int[] { palette[0].R, palette[0].G, palette[0].B, c2.R, c2.G, c2.B }; }
            int[] first3 = new int[] { palette[0].R, palette[0].G, palette[0].B };
            int bright = sldBright.Value;
            int slot = activeSlot;
            for (int k = 0; k < presets.Count; k++)
            {
                if (presets[k].Slot == slot)
                {
                    presets[k].Effect = eff;
                    presets[k].Color = new int[] { palette[0].R, palette[0].G, palette[0].B };
                    presets[k].Brightness = bright;
                    SavePresets();
                    dropProfile.Invalidate();
                    break;
                }
            }
            AsWorker(delegate {
            try
            {
                string rb = "";
                using (INagaDevice d = OpenDev())
                {
                    d.WriteLightingToSlot(slot, eff, col, bright, sldSpeed.Value);
                    Color rc; if (d.TryGetSlotLightColor(slot, out rc)) rb = " · 读回 " + HexOf(new int[] { rc.R, rc.G, rc.B });
                }
                SetStatus("灯光已写入槽 " + slot + "：" + eff + " " + HexOf(first3) + (palette.Count > 1 ? " ×" + palette.Count : "") + " " + bright + "%" + rb, C.ACCENT);
            }
            catch (Exception ex) { SetStatus("写入灯光失败：" + ex.Message, C.DANGER); }
            });
        }

        void DoOff()
        {
            AsWorker(delegate { try { using (INagaDevice d = OpenDev()) { d.ApplyLighting("off", new int[] { 255, 255, 255 }, 0); } SetStatus("灯光已关", C.ACCENT); }
            catch (Exception ex) { SetStatus("失败：" + ex.Message, C.DANGER); } });
        }

        void DoOn()
        {
            AsWorker(delegate { try { using (INagaDevice d = OpenDev()) { d.ApplyLighting("static", new int[] { 255, 255, 255 }, 33); } SetStatus("灯光已开（白 33%）", C.ACCENT); }
            catch (Exception ex) { SetStatus("失败：" + ex.Message, C.DANGER); } });
        }

        static Color FromHsv(double h, double s, double v)
        {
            h = ((h % 360) + 360) % 360;
            double c = v * s, x = c * (1 - Math.Abs((h / 60.0) % 2 - 1)), m = v - c;
            double r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; }
            else if (h < 120) { r = x; g = c; }
            else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; }
            else if (h < 300) { r = x; b = c; }
            else { r = c; b = x; }
            return Color.FromArgb((int)Math.Round((r + m) * 255), (int)Math.Round((g + m) * 255), (int)Math.Round((b + m) * 255));
        }

        Color PickColor(Color init)
        {
            int[] rgb = new int[] { init.R, init.G, init.B };
            Form dlg = new Form();
            dlg.FormBorderStyle = FormBorderStyle.None;
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.BackColor = C.ACCENT;
            dlg.ShowInTaskbar = false;
            dlg.ClientSize = new Size(304, 330);
            Panel body = new Panel(); body.BackColor = C.CARD; body.Dock = DockStyle.Fill;
            dlg.Padding = new Padding(1);
            dlg.Controls.Add(body);
            Panel prev = new Panel(); prev.Location = new Point(16, 20); prev.Size = new Size(20, 20); prev.BackColor = init;
            body.Controls.Add(prev);
            Label hex = new Label(); hex.AutoSize = true; hex.Font = new Font("Consolas", 11f); hex.ForeColor = C.FG; hex.BackColor = C.CARD;
            hex.Location = new Point(46, 21); body.Controls.Add(hex);
            MiniSlider[] sl = new MiniSlider[3];
            string[] nm = new string[] { "R", "G", "B" };
            Action sync = delegate
            {
                prev.BackColor = Color.FromArgb(rgb[0], rgb[1], rgb[2]);
                hex.Text = "#" + rgb[0].ToString("x2") + rgb[1].ToString("x2") + rgb[2].ToString("x2");
                for (int i = 0; i < 3; i++) if (sl[i] != null && sl[i].Value != rgb[i]) sl[i].Value = rgb[i];
            };
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                Label ln = new Label(); ln.Text = nm[i]; ln.AutoSize = false; ln.Size = new Size(20, 22);
                ln.TextAlign = ContentAlignment.MiddleCenter; ln.ForeColor = C.MUTED; ln.BackColor = C.CARD;
                ln.Font = new Font("Microsoft YaHei UI", 9f); ln.Location = new Point(16, 66 + i * 30);
                body.Controls.Add(ln);
                MiniSlider ms = new MiniSlider();
                ms.Max = 255; ms.Value = rgb[i];
                ms.Location = new Point(40, 66 + i * 30); ms.Size = new Size(240, 22);
                ms.ValueChanged += delegate { rgb[idx] = ms.Value; sync(); };
                body.Controls.Add(ms);
                sl[i] = ms;
            }
            List<Color> pre = new List<Color>();
            for (int i = 0; i < 12; i++) { int g = (int)Math.Round(i * 255.0 / 11.0); pre.Add(Color.FromArgb(g, g, g)); }
            double[] sats = new double[] { 1.0, 0.45, 1.0, 0.85 };
            double[] vals = new double[] { 1.0, 1.0, 0.55, 0.35 };
            for (int r = 0; r < 4; r++)
                for (int i = 0; i < 12; i++)
                    pre.Add(FromHsv(i * 30, sats[r], vals[r]));
            for (int i = 0; i < pre.Count; i++)
            {
                Color pc = pre[i];
                Panel sw = new Panel(); sw.Size = new Size(20, 20); sw.BackColor = pc; sw.Cursor = Cursors.Hand;
                sw.Location = new Point(16 + (i % 12) * 24, 164 + (i / 12) * 24);
                sw.Click += delegate { rgb[0] = pc.R; rgb[1] = pc.G; rgb[2] = pc.B; sync(); };
                body.Controls.Add(sw);
            }
            sync();
            Button ok = new FocusFreeButton(); ok.Text = "确定"; ok.Location = new Point(168, 292); ok.Size = new Size(60, 26);
            ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0;
            ok.BackColor = C.ACCENT; ok.ForeColor = Color.FromArgb(0x10, 0x14, 0x18); ok.Cursor = Cursors.Hand;
            Button cancel = new FocusFreeButton(); cancel.Text = "取消"; cancel.Location = new Point(236, 292); cancel.Size = new Size(52, 26);
            StyleFlat(cancel); cancel.ForeColor = C.FG;
            Color result = Color.Empty;
            ok.Click += delegate { result = Color.FromArgb(rgb[0], rgb[1], rgb[2]); dlg.Close(); };
            cancel.Click += delegate { dlg.Close(); };
            body.Controls.Add(ok); body.Controls.Add(cancel);
            dlg.ShowDialog(this);
            return result;
        }

        void SetByCode(int code)
        {
            lampOff = false; selEffect = (code == 0) ? 0 : EffectIdxFromCode(code);
            for (int i = 0; i < effBtns.Length; i++)
            {
                bool on = (i == selEffect);
                effBtns[i].BackColor = on ? Color.FromArgb(0x1F, 0x40, 0x2D) : Color.FromArgb(0x1A, 0x20, 0x27);
                effBtns[i].ForeColor = on ? C.ACCENT : C.MUTED;
                effBtns[i].Font = new Font("Microsoft YaHei UI", 8.8f, on ? FontStyle.Bold : FontStyle.Regular);
            }
            UpdateColorRow();
        }


        static int EffectIdxFromCode(int code)
        {
            switch (code) { case 1: return 0; case 5: return 1; case 2: return 2; case 3: return 3; case 4: return 4; case 0: return 5; default: return 0; }
        }

        static int EffectIndex(string e)
        {
            switch (e) { case "reactive": return 1; case "breath": return 2; case "spectrum": return 3; case "wave": return 4; case "off": return 5; default: return 0; }
        }

        void UpdateColorRow()
        {
            if (swatchBar == null) return;
            if (sldBright != null) sldBright.Enabled = !lampOff;
            for (int i = 0; i < effBtns.Length; i++) effBtns[i].Enabled = !lampOff;
            if (sldSpeed != null) sldSpeed.Enabled = !lampOff;
            bool show2 = !lampOff && selEffect == 2;
            bool any = !lampOff && (selEffect == 0 || selEffect == 1 || selEffect == 2);
            List<Color> cs = new List<Color>();
            cs.Add(palette[0]);
            if (show2) cs.Add(palette.Count > 1 ? palette[1] : palette[0]);
            swatchBar.Colors = cs.ToArray();
            swatchBar.Enabled = any;
            swatchBar.Visible = true;
            swatchBar.Location = any ? new Point(56, 84) : new Point(-400, -400);
            swatchBar.Invalidate();
            bool hasSpeed = (selEffect == 1 || selEffect == 4);
            lblColorHint.Visible = true;
            lblColorHint.Text = "无需配置";
            lblColorHint.Location = any ? new Point(-400, -400) : new Point(56, 86);
            if (!any) lblColorHint.Text = lampOff ? "关灯（效果码 0，亮度写 0）" : "该灯效由固件自带，不需要配色";
            if (lblSpeedTxt != null)
            {
                lblSpeedTxt.Visible = true; lblSpeedVal.Visible = true;
                lblSpeedTxt.Location = new Point(18, 152);
                sldSpeed.Location = new Point(56, 152);
                lblSpeedVal.Location = new Point(402, 152);
                sldSpeed.Visible = true;
                sldSpeed.Enabled = hasSpeed;
                lblSpeedVal.Text = hasSpeed ? sldSpeed.Value.ToString() : "-";
                lblSpeedTxt.ForeColor = hasSpeed ? C.FG : C.MUTED;
                lblSpeedVal.ForeColor = hasSpeed ? C.ACCENT : C.MUTED;
            }
        }


        void EditColor(int idx)
        {
            while (palette.Count <= idx) palette.Add(palette[0]);
            Color nc = PickColor(palette[idx]);
            if (nc.IsEmpty) return;
            palette[idx] = nc;
            customColor = palette[0];
            UpdateColorRow();
            ApplyCustomLight();
        }

        void DoSwitchSlot()
        {
            AsWorker(delegate
            {
                try
                {
                    using (INagaDevice d = OpenDev()) { d.SetActiveProfile(viewSlot); }
                    RefreshState();
                    SetStatus("已切到板载槽位 " + viewSlot, C.ACCENT);
                }
                catch (Exception ex) { SetStatus("失败：" + ex.Message, C.DANGER); }
            });
        }
    }
}

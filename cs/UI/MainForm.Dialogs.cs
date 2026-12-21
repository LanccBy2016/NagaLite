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
        string PromptInput(string title, string label, string initial) { return PromptInput(this, title, label, initial); }

        string PromptInput(Form owner, string title, string label, string initial)
        {
            string result = null;
            Color fieldBg = Color.FromArgb(0x35, 0x3E, 0x4A);
            Form dlg = new Form();
            dlg.FormBorderStyle = FormBorderStyle.None;
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.BackColor = C.ACCENT;
            dlg.ClientSize = new Size(320, 120);
            dlg.ShowInTaskbar = false;
            Panel body = new Panel(); body.BackColor = C.CARD; body.Dock = DockStyle.Fill;
            dlg.Padding = new Padding(1);
            dlg.Controls.Add(body);
            Label lb = new Label(); lb.Text = label; lb.ForeColor = C.MUTED; lb.BackColor = C.CARD;
            lb.Font = new Font("Microsoft YaHei UI", 9f); lb.Location = new Point(18, 12); lb.AutoSize = true;
            body.Controls.Add(lb);
            TextBox tb = new TextBox(); tb.Text = initial ?? ""; tb.Location = new Point(18, 38); tb.Width = 284;
            tb.BackColor = fieldBg; tb.ForeColor = Color.White; tb.BorderStyle = BorderStyle.None;
            tb.Font = new Font("Microsoft YaHei UI", 11f);
            body.Controls.Add(tb);
            Button ok = new FocusFreeButton(); ok.Text = "确定"; ok.Location = new Point(166, 80); ok.Size = new Size(66, 28);
            ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0;
            ok.BackColor = C.ACCENT; ok.ForeColor = Color.FromArgb(0x10, 0x14, 0x18);
            ok.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold); ok.Cursor = Cursors.Hand;
            Button cancel = new FocusFreeButton(); cancel.Text = "取消"; cancel.Location = new Point(238, 80); cancel.Size = new Size(66, 28);
            StyleFlat(cancel); cancel.ForeColor = C.FG;
            ok.Click += delegate { result = tb.Text.Trim(); dlg.Close(); };
            cancel.Click += delegate { result = null; dlg.Close(); };
            tb.KeyDown += delegate(object s2, KeyEventArgs ke) { if (ke.KeyCode == Keys.Enter) ok.PerformClick(); if (ke.KeyCode == Keys.Escape) dlg.Close(); };
            body.Controls.Add(ok); body.Controls.Add(cancel);
            dlg.Shown += delegate { tb.Focus(); tb.SelectAll(); };
            dlg.ShowDialog(owner);
            return result;
        }

        bool DarkNotice(Form owner, string heading, List<string> items, string hint, string okText, string cancelText, bool danger)
        {
            Color boxBg = Color.FromArgb(0x1D, 0x24, 0x2C);
            Color boxHover = Color.FromArgb(0x25, 0x2E, 0x38);
            Color fieldBg = Color.FromArgb(0x13, 0x17, 0x1C);
            Font fTtl = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold);
            Font fItem = new Font("Microsoft YaHei UI", 9.5f);
            Font fSmall = new Font("Microsoft YaHei UI", 8.5f);
            Font fBtn = new Font("Microsoft YaHei UI", 9f);
            int n = items != null ? items.Count : 0;
            int itemsH = n > 0 ? n * 30 : 0;
            bool hasHint = !string.IsNullOrEmpty(hint);
            int h = 62 + itemsH + (itemsH > 0 && hasHint ? 8 : 0) + (hasHint ? 26 : 0) + 56;
            bool result = false;
            using (Form dlg = new DropShadowForm())
            {
                dlg.FormBorderStyle = FormBorderStyle.None;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.ShowInTaskbar = false;
                dlg.BackColor = C.BORDER;
                dlg.ClientSize = new Size(420, h);
                dlg.Region = RoundRegion(new Rectangle(0, 0, 420, h), 14);
                Panel body = new Panel(); body.BackColor = C.CARD;
                body.Location = new Point(1, 1); body.Size = new Size(418, h - 2);
                body.Region = RoundRegion(new Rectangle(0, 0, 418, h - 2), 13);
                dlg.Controls.Add(body);

                Label ttl = new Label(); ttl.Text = heading; ttl.AutoSize = false; ttl.Size = new Size(346, 28);
                ttl.Font = fTtl; ttl.ForeColor = C.FG; ttl.BackColor = C.CARD; ttl.Location = new Point(22, 18);
                ttl.TextAlign = ContentAlignment.MiddleLeft; ttl.AutoEllipsis = true;
                body.Controls.Add(ttl);

                Button closeX = new FocusFreeButton(); closeX.FlatStyle = FlatStyle.Flat; closeX.FlatAppearance.BorderSize = 0;
                closeX.BackColor = C.CARD; closeX.ForeColor = C.MUTED;
                closeX.Font = new Font("Segoe MDL2 Assets", 9f); closeX.Text = "\uE8BB";
                closeX.Location = new Point(380, 14); closeX.Size = new Size(28, 28);
                closeX.Cursor = Cursors.Hand; closeX.TabStop = false;
                closeX.Region = RoundRegion(new Rectangle(0, 0, 28, 28), 8);
                closeX.MouseEnter += delegate { closeX.BackColor = Color.FromArgb(0x2E, 0x20, 0x22); closeX.ForeColor = C.DANGER; };
                closeX.MouseLeave += delegate { closeX.BackColor = C.CARD; closeX.ForeColor = C.MUTED; };
                closeX.Click += delegate { result = false; dlg.Close(); };
                body.Controls.Add(closeX);

                MouseEventHandler drag = delegate { ReleaseCapture(); SendMessage(dlg.Handle, 0xA1, 2, 0); };
                body.MouseDown += drag; ttl.MouseDown += drag;

                int y = 56;
                for (int i = 0; i < n; i++)
                {
                    Panel row = new Panel(); row.BackColor = fieldBg;
                    row.Location = new Point(22, y + i * 30); row.Size = new Size(376, 26);
                    row.Region = RoundRegion(new Rectangle(0, 0, 376, 26), 8);
                    Label lt = new Label(); lt.Text = items[i]; lt.AutoSize = false; lt.Size = new Size(358, 26);
                    lt.TextAlign = ContentAlignment.MiddleLeft; lt.Font = fItem;
                    lt.ForeColor = Color.FromArgb(0xD5, 0xDF, 0xE8); lt.BackColor = fieldBg; lt.Location = new Point(10, 0);
                    row.Controls.Add(lt); body.Controls.Add(row);
                }
                if (n > 0) y += n * 30;
                if (hasHint)
                {
                    if (n > 0) y += 8;
                    Label lh = new Label(); lh.Text = hint; lh.AutoSize = false; lh.Size = new Size(382, 22);
                    lh.Font = fSmall; lh.ForeColor = C.MUTED; lh.BackColor = C.CARD; lh.Location = new Point(23, y);
                    body.Controls.Add(lh);
                    y += 26;
                }
                int by = h - 48;
                Button ok = new FocusFreeButton(); ok.Text = okText ?? "确定"; ok.Size = new Size(84, 32);
                ok.Location = new Point(418 - 22 - 84, by);
                ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0;
                Color okBg = danger ? C.DANGER : C.ACCENT;
                Color okHover = danger ? Color.FromArgb(0xF2, 0x74, 0x78) : Color.FromArgb(0x5F, 0xE6, 0x48);
                ok.BackColor = okBg; ok.ForeColor = danger ? Color.White : Color.FromArgb(0x0C, 0x14, 0x0D);
                ok.Font = fBtn; ok.Cursor = Cursors.Hand;
                ok.Region = RoundRegion(new Rectangle(0, 0, 84, 32), 9);
                ok.MouseEnter += delegate { ok.BackColor = okHover; };
                ok.MouseLeave += delegate { ok.BackColor = okBg; };
                ok.Click += delegate { result = true; dlg.Close(); };
                body.Controls.Add(ok);
                if (cancelText != null)
                {
                    Button cancel = new FocusFreeButton(); cancel.Text = cancelText; cancel.Size = new Size(84, 32);
                    cancel.Location = new Point(ok.Left - 10 - 84, by);
                    cancel.FlatStyle = FlatStyle.Flat; cancel.FlatAppearance.BorderSize = 0;
                    cancel.BackColor = boxBg; cancel.ForeColor = C.FG; cancel.Font = fBtn; cancel.Cursor = Cursors.Hand;
                    cancel.Region = RoundRegion(new Rectangle(0, 0, 84, 32), 9);
                    cancel.MouseEnter += delegate { cancel.BackColor = boxHover; cancel.ForeColor = C.FG; };
                    cancel.MouseLeave += delegate { cancel.BackColor = boxBg; cancel.ForeColor = C.FG; };
                    cancel.Click += delegate { result = false; dlg.Close(); };
                    body.Controls.Add(cancel);
                }
                dlg.ShowDialog(owner);
            }
            return result;
        }
    }
}

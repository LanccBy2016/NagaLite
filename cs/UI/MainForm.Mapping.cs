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
        bool CaptureKeyPrompt(Form owner, out int modsOut, out int usageOut)
        {
            modsOut = 0; usageOut = 0;
            int mods = 0; int usage = 0;
            Form dlg = new Form();
            dlg.Text = "插入按键";
            dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
            dlg.MaximizeBox = false; dlg.MinimizeBox = false;
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.BackColor = C.BG; dlg.ForeColor = C.FG;
            dlg.ClientSize = new Size(360, 190);
            dlg.Font = new Font("Microsoft YaHei UI", 9f);
            Label ttl = new Label(); ttl.Text = "插入按键"; ttl.AutoSize = true;
            ttl.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold); ttl.BackColor = C.BG; ttl.ForeColor = C.FG;
            ttl.Location = new Point(20, 14); dlg.Controls.Add(ttl);
            Label sub = new Label(); sub.Text = "点下面的框，然后按下要插入的按键（可带 Ctrl / Shift / Alt）";
            sub.AutoSize = false; sub.Size = new Size(324, 20); sub.Font = new Font("Microsoft YaHei UI", 8.5f);
            sub.BackColor = C.BG; sub.ForeColor = C.MUTED; sub.Location = new Point(20, 44); dlg.Controls.Add(sub);
            TextBox tb = new TextBox(); tb.Location = new Point(20, 74); tb.Width = 320; tb.ReadOnly = true;
            tb.BackColor = C.CARD; tb.ForeColor = C.FG; tb.Text = "点这里，然后按下按键…";
            tb.KeyDown += delegate(object s2, KeyEventArgs e)
            {
                e.SuppressKeyPress = true;
                Keys k = e.KeyCode;
                if (k == Keys.ControlKey || k == Keys.ShiftKey || k == Keys.Menu || k == Keys.LControlKey || k == Keys.RControlKey || k == Keys.LShiftKey || k == Keys.RShiftKey || k == Keys.LMenu || k == Keys.RMenu)
                    return;
                int u = KeyUtil.UsageFromKey(k);
                if (u == 0) { tb.Text = "不支持这个键：" + k; usage = 0; return; }
                int m = 0;
                if ((e.Modifiers & Keys.Control) != 0) m |= 1;
                if ((e.Modifiers & Keys.Shift) != 0) m |= 2;
                if ((e.Modifiers & Keys.Alt) != 0) m |= 4;
                mods = m; usage = u;
                tb.Text = KeyUtil.ModText(m) + KeyUtil.NameOf(u);
            };
            dlg.Controls.Add(tb);
            Button ok = new FocusFreeButton(); ok.Text = "插入"; ok.Location = new Point(196, 140); ok.Size = new Size(70, 30);
            ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0;
            ok.BackColor = C.ACCENT; ok.ForeColor = Color.FromArgb(0x10, 0x14, 0x18);
            ok.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold); ok.Cursor = Cursors.Hand;
            Button cancel = new FocusFreeButton(); cancel.Text = "取消"; cancel.Location = new Point(274, 140); cancel.Size = new Size(66, 30);
            StyleFlat(cancel);
            int resMods = 0, resUsage = 0;
            ok.Click += delegate
            {
                if (usage == 0) { MessageBox.Show(dlg, "请先在输入框里按下要插入的按键"); return; }
                resMods = mods; resUsage = usage; dlg.DialogResult = DialogResult.OK; dlg.Close();
            };
            cancel.Click += delegate { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };
            dlg.Controls.Add(ok); dlg.Controls.Add(cancel);
            dlg.Shown += delegate { tb.Focus(); };
            if (owner != null) dlg.ShowDialog(owner); else dlg.ShowDialog();
            modsOut = resMods; usageOut = resUsage;
            return dlg.DialogResult == DialogResult.OK;
        }

        bool PromptMove(Form owner, string title, int initX, int initY, out int dxOut, out int dyOut)
        {
            dxOut = 0; dyOut = 0;
            int rx = 0, ry = 0;
            Form dlg = new Form();
            dlg.Text = title;
            dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
            dlg.MaximizeBox = false; dlg.MinimizeBox = false;
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.BackColor = C.BG; dlg.ForeColor = C.FG;
            dlg.ClientSize = new Size(360, 200);
            dlg.Font = new Font("Microsoft YaHei UI", 9f);
            Label ttl = new Label(); ttl.Text = title; ttl.AutoSize = true;
            ttl.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold); ttl.BackColor = C.BG; ttl.ForeColor = C.FG;
            ttl.Location = new Point(20, 14); dlg.Controls.Add(ttl);
            Label sub = new Label(); sub.Text = "相对当前光标位置移动，单位像素（可为负数，-32768…32767）";
            sub.AutoSize = false; sub.Size = new Size(324, 20); sub.Font = new Font("Microsoft YaHei UI", 8.5f);
            sub.BackColor = C.BG; sub.ForeColor = C.MUTED; sub.Location = new Point(20, 44); dlg.Controls.Add(sub);
            Label lx = new Label(); lx.Text = "X"; lx.AutoSize = false; lx.Size = new Size(18, 22); lx.TextAlign = ContentAlignment.MiddleLeft;
            lx.BackColor = C.BG; lx.ForeColor = C.MUTED; lx.Location = new Point(20, 78); dlg.Controls.Add(lx);
            TextBox tx = new TextBox(); tx.Text = initX.ToString(); tx.Location = new Point(44, 76); tx.Width = 110;
            tx.BackColor = Color.FromArgb(0x35, 0x3E, 0x4A); tx.ForeColor = Color.White; tx.BorderStyle = BorderStyle.None;
            tx.Font = new Font("Microsoft YaHei UI", 10.5f); dlg.Controls.Add(tx);
            Label ly = new Label(); ly.Text = "Y"; ly.AutoSize = false; ly.Size = new Size(18, 22); ly.TextAlign = ContentAlignment.MiddleLeft;
            ly.BackColor = C.BG; ly.ForeColor = C.MUTED; ly.Location = new Point(180, 78); dlg.Controls.Add(ly);
            TextBox ty = new TextBox(); ty.Text = initY.ToString(); ty.Location = new Point(204, 76); ty.Width = 110;
            ty.BackColor = Color.FromArgb(0x35, 0x3E, 0x4A); ty.ForeColor = Color.White; ty.BorderStyle = BorderStyle.None;
            ty.Font = new Font("Microsoft YaHei UI", 10.5f); dlg.Controls.Add(ty);
            Button ok = new FocusFreeButton(); ok.Text = "确定"; ok.Location = new Point(196, 150); ok.Size = new Size(70, 30);
            ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0;
            ok.BackColor = C.ACCENT; ok.ForeColor = Color.FromArgb(0x10, 0x14, 0x18);
            ok.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold); ok.Cursor = Cursors.Hand;
            Button cancel = new FocusFreeButton(); cancel.Text = "取消"; cancel.Location = new Point(274, 150); cancel.Size = new Size(66, 30);
            StyleFlat(cancel);
            ok.Click += delegate
            {
                int vx, vy;
                if (!Int32.TryParse(tx.Text.Trim(), out vx) || vx < -32768 || vx > 32767 || !Int32.TryParse(ty.Text.Trim(), out vy) || vy < -32768 || vy > 32767)
                { MessageBox.Show(dlg, "位移需为 -32768…32767 的整数像素"); return; }
                rx = vx; ry = vy; dlg.DialogResult = DialogResult.OK; dlg.Close();
            };
            cancel.Click += delegate { dlg.DialogResult = DialogResult.Cancel; dlg.Close(); };
            dlg.Controls.Add(ok); dlg.Controls.Add(cancel);
            if (owner != null) dlg.ShowDialog(owner); else dlg.ShowDialog();
            dxOut = rx; dyOut = ry;
            return dlg.DialogResult == DialogResult.OK;
        }

        void EditMapping(int idx)
        {
            byte btn = (byte)(0x40 + idx);
            byte[] cur = null;
            bool readFailed = false;
            int[] macroIds = null; int[] macroSizes = null;
            AsWorker(delegate
            {
                try
                {
                    using (INagaDevice d = OpenDev())
                    {
                        cur = d.GetButton(viewSlot, btn);
                        try
                        {
                            if (d.MacroSupported)
                            {
                                int[] raw = d.MacroIds();
                                List<int> vis = new List<int>();
                                for (int i = 0; i < raw.Length; i++) if (!IsNamesMacroId(d, raw[i])) vis.Add(raw[i]);
                                int[] mi = vis.ToArray();
                                int[] ms = new int[mi.Length];
                                for (int i = 0; i < mi.Length; i++) ms[i] = d.MacroDataSize(mi[i]);
                                macroIds = mi; macroSizes = ms;
                            }
                        }
                        catch (Exception) { }
                    }
                }
                catch (Exception ex) { SetStatus("读取失败：" + ex.Message, C.DANGER); readFailed = true; }
            });
            if (readFailed) return;

            using (MapEditDialog dlg = new MapEditDialog("侧键 " + (idx + 1) + "（槽位 " + viewSlot + "）", cur, macroIds, macroSizes))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.Result != null)
                {
                    byte[] newFn = dlg.Result;
                    AsWorker(delegate
                    {
                        try
                        {
                            using (INagaDevice d = OpenDev())
                            {
                                d.SetButton(viewSlot, btn, newFn);
                                byte[] back = d.GetButton(viewSlot, btn);
                                HashSet<int> know2 = null;
                                try { know2 = KnownMacroIds(d); } catch (Exception) { know2 = null; }
                                mapBtns[idx].Text = "  " + (idx + 1) + "    " + KeyUtil.Decode(back, know2);
                            }
                            SetStatus("侧键 " + (idx + 1) + " 已写入槽位 " + viewSlot + "：" + KeyUtil.Decode(newFn), C.ACCENT);
                        }
                        catch (Exception ex) { SetStatus("写入失败：" + ex.Message, C.DANGER); }
                    });
                }
            }
        }
    }
}

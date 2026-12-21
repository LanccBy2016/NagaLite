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
        void DrawDropProfile(object sender, PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle r = dropProfile.ClientRectangle;
            using (SolidBrush b = new SolidBrush(C.CARD))
            using (GraphicsPath gp = RoundPath(new Rectangle(0, 0, r.Width, r.Height), 10))
                g.FillPath(b, gp);
            using (Pen pen = new Pen(Color.FromArgb(0x2A, 0x33, 0x3C), 1f))
            using (GraphicsPath gp = RoundPath(new Rectangle(0, 0, r.Width - 1, r.Height - 1), 10))
                g.DrawPath(pen, gp);
            if (selIndex < 0 || selIndex >= presets.Count) return;
            Preset p = presets[selIndex];
            Color sw = SwatchColor(p);
            using (SolidBrush b = new SolidBrush(sw)) g.FillEllipse(b, 12, (r.Height - 12) / 2, 12, 12);
            string text = (selIndex + 1) + "   " + p.Name;
            using (SolidBrush tb = new SolidBrush(C.FG))
                g.DrawString(text, dropProfile.Font, tb, 30, (r.Height - dropProfile.Font.GetHeight()) / 2f);
            using (Pen pen = new Pen(C.MUTED, 2f))
            {
                int cx = r.Width - 20, cy = r.Height / 2;
                g.DrawLines(pen, new Point[] { new Point(cx - 5, cy - 2), new Point(cx, cy + 3), new Point(cx + 5, cy - 2) });
            }
        }

        void ShowProfilePopup()
        {
            Form pop = new Form();
            pop.FormBorderStyle = FormBorderStyle.None;
            pop.StartPosition = FormStartPosition.Manual;
            pop.ShowInTaskbar = false;
            pop.BackColor = C.BORDER;
            pop.ClientSize = new Size(dropProfile.Width, presets.Count * 30 + 2);
            pop.Region = RoundRegion(new Rectangle(0, 0, dropProfile.Width, presets.Count * 30 + 2), 10);
            pop.Location = dropProfile.PointToScreen(new Point(0, dropProfile.Height + 4));
            ListBox lb = new ListBox();
            lb.BorderStyle = BorderStyle.None;
            lb.BackColor = C.CARD; lb.ForeColor = C.FG;
            lb.DrawMode = DrawMode.OwnerDrawFixed;
            lb.ItemHeight = 30;
            lb.Font = dropProfile.Font;
            lb.Cursor = Cursors.Hand;
            lb.Location = new Point(1, 1);
            lb.Size = new Size(pop.ClientSize.Width - 2, presets.Count * 30);
            for (int i = 0; i < presets.Count; i++) lb.Items.Add(presets[i].Name);
            int lbHover = -1;
            bool overPencil = false;
            Color rowHover = Color.FromArgb(0x22, 0x2A, 0x33);
            Color pencilIdle = Color.FromArgb(0x8C, 0x98, 0xA5);
            Font fIcon = new Font("Segoe MDL2 Assets", 10.5f);
            lb.DrawItem += delegate(object sender, DrawItemEventArgs e)
            {
                if (e.Index < 0) return;
                Preset pr = presets[e.Index];
                bool sel = (e.State & DrawItemState.Selected) != 0;
                bool hov = e.Index == lbHover;
                using (SolidBrush b = new SolidBrush(sel ? C.HOVER : (hov ? rowHover : C.CARD))) e.Graphics.FillRectangle(b, e.Bounds);
                Color sw = SwatchColor(pr);
                using (SolidBrush b = new SolidBrush(sw))
                    e.Graphics.FillEllipse(b, e.Bounds.Left + 10, e.Bounds.Top + (e.Bounds.Height - 12) / 2, 12, 12);
                string text = (e.Index + 1) + "   " + pr.Name;
                StringFormat sf = new StringFormat(); sf.FormatFlags = StringFormatFlags.NoWrap;
                sf.Trimming = StringTrimming.EllipsisCharacter; sf.LineAlignment = StringAlignment.Center;
                using (SolidBrush tb = new SolidBrush(C.FG))
                    e.Graphics.DrawString(text, e.Font, tb, new RectangleF(e.Bounds.Left + 30, e.Bounds.Top, e.Bounds.Width - 76, e.Bounds.Height), sf);
                if (hov)
                {
                    using (SolidBrush pb = new SolidBrush(overPencil ? C.ACCENT : pencilIdle))
                    {
                        sf.Alignment = StringAlignment.Center;
                        e.Graphics.DrawString("\uE70F", fIcon, pb, new RectangleF(e.Bounds.Right - 40, e.Bounds.Top, 34, e.Bounds.Height), sf);
                    }
                }
                sf.Dispose();
            };
            lb.MouseMove += delegate(object s2, MouseEventArgs me)
            {
                int i = lb.IndexFromPoint(me.Location);
                bool p = i >= 0 && me.X >= lb.ClientSize.Width - 40 && me.X <= lb.ClientSize.Width - 4;
                if (i != lbHover || p != overPencil) { lbHover = i; overPencil = p; lb.Invalidate(); }
            };
            lb.MouseLeave += delegate { if (lbHover != -1 || overPencil) { lbHover = -1; overPencil = false; lb.Invalidate(); } };
            lb.MouseClick += delegate(object s2, MouseEventArgs me)
            {
                if (me.Button != MouseButtons.Left) return;
                int i = lb.IndexFromPoint(me.Location);
                if (i < 0 || i >= presets.Count) return;
                if (me.X >= lb.ClientSize.Width - 40 && me.X <= lb.ClientSize.Width - 4)
                {
                    pop.Close();
                    RenameProfileAt(i);
                    return;
                }
                pop.Close();
                UsePreset(presets[i]);
            };
            lb.KeyDown += delegate(object s2, KeyEventArgs ke) { if (ke.KeyCode == Keys.Escape) pop.Close(); };
            pop.Controls.Add(lb);
            pop.Deactivate += delegate { pop.Close(); };
            pop.FormClosed += delegate { ActiveControl = null; fIcon.Dispose(); };
            pop.Show(this);
            lb.Focus();
            lb.SelectedIndex = selIndex;
        }


        void LoadNames()
        {
            // 名称改为从鼠标板载读取（PullNamesFromDevice），不读写本地 names.ini
        }

        void SavePresets()
        {
            // 不写本地 names.ini
        }

        Dictionary<int, string> CollectProfileNames()
        {
            Dictionary<int, string> d = new Dictionary<int, string>();
            for (int i = 0; i < presets.Count; i++)
            {
                string nm = OnboardNames.CleanName(presets[i].Name);
                if (nm.Length > 0) d[presets[i].Slot] = nm;
            }
            return d;
        }

        static bool IsNamesMacroId(INagaDevice d, int id)
        {
            try { return OnboardNames.LooksLikeHead(d.MacroPeek(id, 16)); }
            catch (Exception) { return false; }
        }

        void PullNamesFromDevice()
        {
            Dictionary<int, string> dp = null, dm = null;
            bool found = false; bool devOk = false; string err = null;
            AsWorker(delegate
            {
                try
                {
                    using (INagaDevice d = OpenDev())
                    {
                        if (!d.MacroSupported) return;
                        devOk = true;
                        int[] ids = d.MacroIds();
                        for (int i = 0; i < ids.Length; i++)
                        {
                            if (!IsNamesMacroId(d, ids[i])) continue;
                            byte[] ev = d.MacroRead(ids[i]);
                            byte[] pl = OnboardNames.PayloadFromEvents(ev);
                            Dictionary<int, string> pp, mm;
                            if (OnboardNames.ParsePayload(pl, out pp, out mm)) { dp = pp; dm = mm; found = true; break; }
                        }
                    }
                }
                catch (Exception ex) { err = ex.Message; }
            });
            if (err != null || !devOk) return;
            if (found)
            {
                bool changed = false;
                for (int i = 0; i < presets.Count; i++)
                {
                    string nm;
                    if (dp.TryGetValue(presets[i].Slot, out nm) && nm.Length > 0 && presets[i].Name != nm) { presets[i].Name = nm; changed = true; }
                }
                if (changed) { SavePresets(); dropProfile.Invalidate(); }
                MacroNames.ReplaceAll(dm);
                ReloadMapping();
                SetStatus("读取板载信息完毕", C.ACCENT);
            }
            else
            {
                PushNamesToDevice(true);
            }
        }

        bool PushNamesToDevice(bool silent)
        {
            Dictionary<int, string> profs = CollectProfileNames();
            Dictionary<int, string> macs = MacroNames.Dump();
            bool hasAny = profs.Count > 0 || macs.Count > 0;
            byte[] payload = OnboardNames.BuildPayload(profs, macs);
            byte[] events = OnboardNames.EncodeEvents(payload);
            string err = null;
            AsWorker(delegate
            {
                try
                {
                    using (INagaDevice d = OpenDev())
                    {
                        if (!d.MacroSupported) return;
                        int[] ids = d.MacroIds();
                        int hid = 0;
                        for (int i = 0; i < ids.Length; i++) if (IsNamesMacroId(d, ids[i])) { hid = ids[i]; break; }
                        if (!hasAny)
                        {
                            if (hid > 0) d.MacroDelete(hid);
                            return;
                        }
                        if (hid > 0)
                        {
                            d.MacroWriteTo(hid, events);
                            byte[] back = d.MacroRead(hid);
                            if (back.Length != events.Length) throw new Exception("名称宏回读长度不一致");
                            for (int i = 0; i < events.Length; i++) if (back[i] != events[i]) throw new Exception("名称宏回读内容不一致");
                        }
                        else
                        {
                            int nid = d.MacroWrite(events);
                            byte[] back = d.MacroRead(nid);
                            if (back.Length != events.Length) throw new Exception("名称宏回读长度不一致");
                            for (int i = 0; i < events.Length; i++) if (back[i] != events[i]) throw new Exception("名称宏回读内容不一致");
                        }
                    }
                }
                catch (Exception ex) { err = ex.Message; }
            });
            if (err != null && !silent) SetStatus("名称写入鼠标失败：" + err, C.DANGER);
            return err == null;
        }

        void RenameProfileAt(int idx)
        {
            if (idx < 0 || idx >= presets.Count) return;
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
            Label lb = new Label(); lb.Text = "配置名称"; lb.ForeColor = C.MUTED; lb.BackColor = C.CARD;
            lb.Font = new Font("Microsoft YaHei UI", 9f); lb.Location = new Point(18, 12); lb.AutoSize = true;
            body.Controls.Add(lb);
            TextBox tb = new TextBox(); tb.Text = presets[idx].Name; tb.Location = new Point(18, 38); tb.Width = 284;
            tb.BackColor = fieldBg; tb.ForeColor = Color.White; tb.BorderStyle = BorderStyle.None;
            tb.Font = new Font("Microsoft YaHei UI", 11f);
            body.Controls.Add(tb);
            Button ok = new FocusFreeButton(); ok.Text = "确定"; ok.Location = new Point(166, 80); ok.Size = new Size(66, 28);
            ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0;
            ok.BackColor = C.ACCENT; ok.ForeColor = Color.FromArgb(0x10, 0x14, 0x18);
            ok.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold); ok.Cursor = Cursors.Hand;
            Button cancel = new FocusFreeButton(); cancel.Text = "取消"; cancel.Location = new Point(238, 80); cancel.Size = new Size(66, 28);
            StyleFlat(cancel); cancel.ForeColor = C.FG;
            ok.Click += delegate
            {
                string nm = tb.Text.Trim();
                if (nm.Length > 0)
                {
                    presets[idx].Name = nm;
                    SavePresets();
                    dropProfile.Invalidate();
                    UpdateBadges();
                    PushNamesToDevice(false);
                }
                dlg.Close();
            };
            cancel.Click += delegate { dlg.Close(); };
            tb.KeyDown += delegate(object s2, KeyEventArgs ke) { if (ke.KeyCode == Keys.Enter) ok.PerformClick(); if (ke.KeyCode == Keys.Escape) dlg.Close(); };
            body.Controls.Add(ok); body.Controls.Add(cancel);
            dlg.Shown += delegate { tb.Focus(); tb.SelectAll(); };
            dlg.ShowDialog(this);
        }

        static Region RoundRegion(Rectangle r, int rad)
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

        static Color cellsBg(Panel row, bool on) { return on ? Color.FromArgb(0x23, 0x2C, 0x35) : Color.FromArgb(0x14, 0x18, 0x1D); }

        void ShowDpiStagesDialog()
        {
            int[] cur = curStages != null && curStages.Length > 0 ? curStages : new int[] { 400, 800, 1600, 3200, 6400 };
            int active = Math.Max(1, Math.Min(5, curStageActive));
            Color fieldBg = Color.FromArgb(0x14, 0x18, 0x1D);
            Form dlg = new Form();
            dlg.FormBorderStyle = FormBorderStyle.None;
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.BackColor = C.BORDER;
            dlg.ClientSize = new Size(340, 330);
            dlg.ShowInTaskbar = false;
            dlg.Padding = new Padding(1);
            Panel body = new Panel(); body.BackColor = C.CARD; body.Dock = DockStyle.Fill;
            dlg.Controls.Add(body);
            Label ttl = new Label(); ttl.Text = "DPI 档位"; ttl.AutoSize = true;
            ttl.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold); ttl.ForeColor = C.FG; ttl.BackColor = C.CARD;
            ttl.Location = new Point(20, 16); body.Controls.Add(ttl);
            Label sub = new Label(); sub.Text = "点一行把它设为当前档；DPI 按键在 5 档之间循环"; sub.AutoSize = true;
            sub.Font = new Font("Microsoft YaHei UI", 8.5f); sub.ForeColor = C.MUTED; sub.BackColor = C.CARD;
            sub.Location = new Point(21, 46); body.Controls.Add(sub);

            TextBox[] tbs = new TextBox[5];
            Panel[] rows = new Panel[5];
            Label[] nums = new Label[5];
            int[] act = new int[] { active };
            for (int i = 0; i < 5; i++)
            {
                Panel row = new Panel(); row.Size = new Size(300, 38); row.Location = new Point(20, 72 + i * 44); rows[i] = row;
                row.BackColor = fieldBg; row.Region = RoundRegion(new Rectangle(0, 0, 300, 38), 10);
                body.Controls.Add(row);
                Label ln = new Label(); ln.Text = "第 " + (i + 1) + " 档"; ln.AutoSize = false; ln.Size = new Size(54, 38);
                ln.TextAlign = ContentAlignment.MiddleLeft; ln.ForeColor = C.MUTED; ln.BackColor = fieldBg;
                ln.Font = new Font("Microsoft YaHei UI", 9.5f); ln.Location = new Point(14, 0);
                row.Controls.Add(ln); nums[i] = ln;
                TextBox tb = new TextBox(); tb.Text = i < cur.Length ? cur[i].ToString() : "";
                tb.BorderStyle = BorderStyle.None; tb.BackColor = fieldBg; tb.ForeColor = Color.White;
                tb.Font = new Font("Microsoft YaHei UI", 11f); tb.Location = new Point(76, 9); tb.Width = 150;
                row.Controls.Add(tb);
                tbs[i] = tb;
            }
            EventHandler paintRows = null;
            paintRows = delegate
            {
                for (int i = 0; i < 5; i++)
                {
                    bool on = (act[0] == i + 1);
                    Color bg = on ? Color.FromArgb(0x1E, 0x38, 0x2B) : fieldBg;
                    rows[i].BackColor = bg; nums[i].BackColor = bg; tbs[i].BackColor = bg;
                    nums[i].ForeColor = on ? C.ACCENT : C.MUTED;
                }
            };
            for (int i = 0; i < 5; i++)
            {
                int idx = i;
                EventHandler pick = delegate { act[0] = idx + 1; paintRows(null, EventArgs.Empty); };
                rows[i].Cursor = Cursors.Hand; nums[i].Cursor = Cursors.Hand;
                rows[i].Click += pick; nums[i].Click += pick;
            }
            paintRows(null, EventArgs.Empty);

            Button cancel = new FocusFreeButton(); cancel.Text = "取消"; cancel.Location = new Point(160, 292); cancel.Size = new Size(68, 28);
            StyleFlat(cancel); cancel.ForeColor = C.FG; cancel.Region = RoundRegion(new Rectangle(0, 0, 68, 28), 8);
            Button ok = new FocusFreeButton(); ok.Text = "写入"; ok.Location = new Point(236, 292); ok.Size = new Size(84, 28);
            ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0;
            ok.BackColor = C.ACCENT; ok.ForeColor = Color.FromArgb(0x10, 0x14, 0x18);
            ok.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold); ok.Cursor = Cursors.Hand;
            ok.Region = RoundRegion(new Rectangle(0, 0, 84, 28), 8);
            ok.Click += delegate
            {
                int[] xs = new int[5];
                for (int i = 0; i < 5; i++)
                {
                    int v;
                    if (!Int32.TryParse(tbs[i].Text.Trim(), out v) || v < 100 || v > 20000)
                    { SetStatus("第 " + (i + 1) + " 档数值不对（100-20000）", C.DANGER); return; }
                    xs[i] = v;
                }
                int actv = act[0];
                dlg.Close();
                string err = null;
                AsWorker(delegate
                {
                    try
                    {
                        using (INagaDevice d = OpenDev())
                        {
                            d.SetDpiStages(actv, xs);
                            d.SetDpi(xs[actv - 1], xs[actv - 1]);
                        }
                    }
                    catch (Exception ex) { err = ex.Message; }
                });
                if (err != null) { SetStatus("写入档位失败：" + err, C.DANGER); return; }
                RefreshState();
                SetStatus("已写入 DPI 档位（当前第 " + actv + " 档）", C.ACCENT);
            };
            cancel.Click += delegate { dlg.Close(); };
            body.Controls.Add(ok); body.Controls.Add(cancel);
            dlg.ShowDialog(this);
        }
    }
}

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
    // ======================= 映射编辑对话框 =======================
    class MapEditDialog : DropShadowForm
    {
        public byte[] Result;
        int mode = 1;          // 0 鼠标按键 1 键盘按键 2 宏
        int mouseSel = 0;
        int macroSel = 0;
        int playSel = 0;
        TextBox tbCap;
        Label lblCap;
        Panel capWrap;
        Panel dropMacro;
        int capUsage = 0; int capMods = 0;
        int[] macroIds = new int[0];
        int[] macroSizes = new int[0];

        public MapEditDialog(string title, byte[] cur, int[] macroIds, int[] macroSizes)
        {
            if (macroIds != null) this.macroIds = macroIds;
            if (macroSizes != null) this.macroSizes = macroSizes;

            Color boxBg = Color.FromArgb(0x1D, 0x24, 0x2C);
            Color boxHover = Color.FromArgb(0x25, 0x2E, 0x38);
            Color fieldBg = Color.FromArgb(0x13, 0x17, 0x1C);
            Color accentSoft = Color.FromArgb(0x17, 0x31, 0x23);
            Color accentSoftHover = Color.FromArgb(0x1F, 0x40, 0x2D);
            Font fTtl = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
            Font fSub = new Font("Microsoft YaHei UI", 8.5f);
            Font fSmall = new Font("Microsoft YaHei UI", 8.2f);
            Font fBtn = new Font("Microsoft YaHei UI", 9f);
            Font fBody = new Font("Microsoft YaHei UI", 9.5f);

            Text = "编辑映射";
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = C.BORDER; ForeColor = C.FG;
            ClientSize = new Size(460, 396);
            ShowInTaskbar = false;
            Font = fBtn;
            Region = RoundRegion(new Rectangle(0, 0, 460, 396), 16);

            Panel body = new Panel();
            body.BackColor = C.CARD;
            body.Location = new Point(1, 1); body.Size = new Size(458, 394);
            body.Region = RoundRegion(new Rectangle(0, 0, 458, 394), 15);
            Controls.Add(body);

            Label ttl = new Label(); ttl.Text = "编辑映射"; ttl.AutoSize = true;
            ttl.Font = fTtl; ttl.ForeColor = C.FG; ttl.BackColor = C.CARD;
            ttl.Location = new Point(26, 18); body.Controls.Add(ttl);
            Label subt = new Label(); subt.Text = title; subt.AutoSize = true;
            subt.Font = fSub; subt.ForeColor = C.MUTED; subt.BackColor = C.CARD;
            subt.Location = new Point(27, 50); body.Controls.Add(subt);

            Button btnCloseX = new FocusFreeButton();
            btnCloseX.FlatStyle = FlatStyle.Flat; btnCloseX.FlatAppearance.BorderSize = 0;
            btnCloseX.BackColor = C.CARD; btnCloseX.ForeColor = C.MUTED;
            btnCloseX.Font = new Font("Segoe MDL2 Assets", 9.5f); btnCloseX.Text = "\uE8BB";
            btnCloseX.Location = new Point(412, 16); btnCloseX.Size = new Size(30, 30);
            btnCloseX.Cursor = Cursors.Hand; btnCloseX.TabStop = false;
            btnCloseX.Region = RoundRegion(new Rectangle(0, 0, 30, 30), 8);
            btnCloseX.MouseEnter += delegate { btnCloseX.BackColor = Color.FromArgb(0x2E, 0x20, 0x22); btnCloseX.ForeColor = C.DANGER; };
            btnCloseX.MouseLeave += delegate { btnCloseX.BackColor = C.CARD; btnCloseX.ForeColor = C.MUTED; };
            btnCloseX.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            body.Controls.Add(btnCloseX);

            // 拖动
            MouseEventHandler drag = delegate { ReleaseCapture(); SendMessage(Handle, 0xA1, 2, 0); };
            body.MouseDown += drag; ttl.MouseDown += drag; subt.MouseDown += drag;

            // ---------- 动作类型：分段按钮 ----------
            Panel segBar = new Panel();
            segBar.BackColor = boxBg; segBar.Location = new Point(26, 86); segBar.Size = new Size(406, 40);
            segBar.Region = RoundRegion(new Rectangle(0, 0, 406, 40), 10);
            body.Controls.Add(segBar);

            Button[] modeBtns = new Button[3];
            string[] modeNames = new string[] { "鼠标按键", "键盘按键", "宏" };
            for (int i = 0; i < 3; i++)
            {
                Button b = new FocusFreeButton();
                b.Text = modeNames[i]; b.Location = new Point(3 + i * 134, 3); b.Size = new Size(132, 34);
                b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
                b.BackColor = boxBg; b.ForeColor = C.MUTED; b.Font = fBtn; b.Cursor = Cursors.Hand;
                b.Region = RoundRegion(new Rectangle(0, 0, 132, 34), 8);
                segBar.Controls.Add(b);
                modeBtns[i] = b;
            }

            // ---------- 内容卡片 ----------
            Panel card = new Panel();
            card.BackColor = fieldBg;
            card.Location = new Point(26, 140); card.Size = new Size(406, 176);
            card.Region = RoundRegion(new Rectangle(0, 0, 406, 176), 12);
            body.Controls.Add(card);
            card.Paint += delegate(object s2, PaintEventArgs pe)
            {
                using (Pen pen = new Pen(C.BORDER, 1f))
                using (GraphicsPath gp = new GraphicsPath())
                {
                    int d = 24; Rectangle r = new Rectangle(0, 0, 405, 175);
                    gp.AddArc(r.X, r.Y, d, d, 180, 90);
                    gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                    gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                    gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                    gp.CloseFigure();
                    pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    pe.Graphics.DrawPath(pen, gp);
                }
            };

            // ===== 鼠标按键面板 =====
            Panel pnlMouse = new Panel();
            pnlMouse.BackColor = fieldBg; pnlMouse.Location = new Point(0, 0); pnlMouse.Size = new Size(406, 176);
            card.Controls.Add(pnlMouse);
            Label lm = new Label(); lm.Text = "鼠标动作"; lm.AutoSize = true;
            lm.Font = fSub; lm.ForeColor = C.MUTED; lm.BackColor = fieldBg; lm.Location = new Point(20, 16);
            pnlMouse.Controls.Add(lm);
            string[] mouseNames = new string[] { "左键", "右键", "中键", "后退", "前进" };
            Button[] mouseBtns = new Button[5];
            for (int i = 0; i < 5; i++)
            {
                Button b = new FocusFreeButton();
                b.Text = mouseNames[i]; b.Location = new Point(20 + i * 74, 46); b.Size = new Size(66, 42);
                b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
                b.BackColor = boxBg; b.ForeColor = C.FG; b.Font = fBody; b.Cursor = Cursors.Hand;
                b.Region = RoundRegion(new Rectangle(0, 0, 66, 42), 8);
                int idx = i;
                b.Click += delegate { mouseSel = idx; RefreshAll(); };
                pnlMouse.Controls.Add(b);
                mouseBtns[i] = b;
            }
            Label lmh = new Label(); lmh.Text = "与鼠标原有按键功能一致";
            lmh.AutoSize = true; lmh.Font = fSmall; lmh.ForeColor = Color.FromArgb(0x6B, 0x76, 0x82); lmh.BackColor = fieldBg;
            lmh.Location = new Point(21, 112); pnlMouse.Controls.Add(lmh);

            // ===== 键盘按键面板 =====
            Panel pnlKey = new Panel();
            pnlKey.BackColor = fieldBg; pnlKey.Location = new Point(0, 0); pnlKey.Size = new Size(406, 176);
            card.Controls.Add(pnlKey);
            Label lk = new Label(); lk.Text = "按键"; lk.AutoSize = true;
            lk.Font = fSub; lk.ForeColor = C.MUTED; lk.BackColor = fieldBg; lk.Location = new Point(20, 16);
            pnlKey.Controls.Add(lk);

            capWrap = new Panel();
            capWrap.BackColor = boxBg; capWrap.Location = new Point(20, 42); capWrap.Size = new Size(366, 56);
            capWrap.Region = RoundRegion(new Rectangle(0, 0, 366, 56), 10);
            pnlKey.Controls.Add(capWrap);
            capWrap.Paint += delegate(object s2, PaintEventArgs pe)
            {
                bool foc = tbCap.Focused;
                using (Pen pen = new Pen(foc ? C.ACCENT : C.BORDER, foc ? 1.5f : 1f))
                using (GraphicsPath gp = new GraphicsPath())
                {
                    int d = 20; Rectangle r = new Rectangle(0, 0, 365, 55);
                    gp.AddArc(r.X, r.Y, d, d, 180, 90);
                    gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                    gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                    gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                    gp.CloseFigure();
                    pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    pe.Graphics.DrawPath(pen, gp);
                }
            };
            tbCap = new TextBox();
            tbCap.Location = new Point(16, 16); tbCap.Width = 334; tbCap.BorderStyle = BorderStyle.None;
            tbCap.BackColor = boxBg; tbCap.ForeColor = C.MUTED; tbCap.ReadOnly = true;
            tbCap.Font = new Font("Microsoft YaHei UI", 12f);
            tbCap.Text = "点这里，然后按下要绑定的按键…";
            tbCap.KeyDown += new KeyEventHandler(tbCap_KeyDown);
            tbCap.Enter += delegate { capWrap.Invalidate(); };
            tbCap.Leave += delegate { capWrap.Invalidate(); };
            capWrap.Controls.Add(tbCap);

            lblCap = new Label(); lblCap.AutoSize = true; lblCap.ForeColor = C.MUTED; lblCap.BackColor = fieldBg;
            lblCap.Font = fSmall; lblCap.Location = new Point(20, 108);
            pnlKey.Controls.Add(lblCap);
            Label lkh = new Label(); lkh.Text = "可带 Ctrl / Shift / Alt 组合键";
            lkh.AutoSize = true; lkh.Font = fSmall; lkh.ForeColor = Color.FromArgb(0x6B, 0x76, 0x82); lkh.BackColor = fieldBg;
            lkh.Location = new Point(20, 132); pnlKey.Controls.Add(lkh);

            // ===== 宏面板 =====
            Panel pnlMacro = new Panel();
            pnlMacro.BackColor = fieldBg; pnlMacro.Location = new Point(0, 0); pnlMacro.Size = new Size(406, 176);
            card.Controls.Add(pnlMacro);
            if (this.macroIds.Length == 0)
            {
                Label lme = new Label(); lme.Text = "还没有板载宏"; lme.AutoSize = true;
                lme.Font = new Font("Microsoft YaHei UI", 10f); lme.ForeColor = C.MUTED; lme.BackColor = fieldBg;
                lme.Location = new Point(20, 48); pnlMacro.Controls.Add(lme);
                Label lme2 = new Label(); lme2.Text = "请先到主界面「宏管理」新建或录制"; lme2.AutoSize = true;
                lme2.Font = fSmall; lme2.ForeColor = Color.FromArgb(0x6B, 0x76, 0x82); lme2.BackColor = fieldBg;
                lme2.Location = new Point(20, 76); pnlMacro.Controls.Add(lme2);
            }
            else
            {
                Label lm2 = new Label(); lm2.Text = "宏"; lm2.AutoSize = true;
                lm2.Font = fSub; lm2.ForeColor = C.MUTED; lm2.BackColor = fieldBg; lm2.Location = new Point(20, 16);
                pnlMacro.Controls.Add(lm2);

                dropMacro = new Panel();
                dropMacro.BackColor = boxBg; dropMacro.Location = new Point(20, 40); dropMacro.Size = new Size(366, 40);
                dropMacro.Cursor = Cursors.Hand;
                dropMacro.Region = RoundRegion(new Rectangle(0, 0, 366, 40), 10);
                pnlMacro.Controls.Add(dropMacro);
                dropMacro.Paint += delegate(object s2, PaintEventArgs pe)
                {
                    string txt = MacroDisplay(macroSel);
                    using (SolidBrush tb = new SolidBrush(C.FG))
                        pe.Graphics.DrawString(txt, fBody, tb, new RectangleF(14, 11, 314, 20),
                            new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter });
                    using (Font af = new Font("Segoe MDL2 Assets", 8.5f))
                    using (SolidBrush ab = new SolidBrush(C.MUTED))
                        pe.Graphics.DrawString("\uE70D", af, ab, 340, 14);
                };
                dropMacro.MouseEnter += delegate { dropMacro.BackColor = boxHover; };
                dropMacro.MouseLeave += delegate { dropMacro.BackColor = boxBg; };
                dropMacro.Click += delegate { ShowMacroPopup(dropMacro, fBody, fSmall); };

                Label lp = new Label(); lp.Text = "播放方式"; lp.AutoSize = true;
                lp.Font = fSub; lp.ForeColor = C.MUTED; lp.BackColor = fieldBg; lp.Location = new Point(20, 94);
                pnlMacro.Controls.Add(lp);

                Panel segPlay = new Panel();
                segPlay.BackColor = boxBg; segPlay.Location = new Point(20, 118); segPlay.Size = new Size(366, 38);
                segPlay.Region = RoundRegion(new Rectangle(0, 0, 366, 38), 10);
                pnlMacro.Controls.Add(segPlay);
                string[] playNames = new string[] { "播放一次", "按住期间", "切换开/关" };
                for (int i = 0; i < 3; i++)
                {
                    Button b = new FocusFreeButton();
                    b.Text = playNames[i]; b.Location = new Point(2 + i * 121, 2); b.Size = new Size(119, 34);
                    b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
                    b.BackColor = boxBg; b.ForeColor = C.MUTED; b.Font = fBtn; b.Cursor = Cursors.Hand;
                    b.Region = RoundRegion(new Rectangle(0, 0, 119, 34), 8);
                    int idx = i;
                    b.Click += delegate { playSel = idx; RefreshAll(); };
                    segPlay.Controls.Add(b);
                    playBtns[i] = b;
                }
            }

            // ---------- 底部按钮 ----------
            Button cancel = new FocusFreeButton();
            cancel.Text = "取消"; cancel.Location = new Point(268, 336); cancel.Size = new Size(76, 34);
            cancel.FlatStyle = FlatStyle.Flat; cancel.FlatAppearance.BorderSize = 0;
            cancel.BackColor = boxBg; cancel.ForeColor = C.MUTED; cancel.Font = fBtn; cancel.Cursor = Cursors.Hand;
            cancel.Region = RoundRegion(new Rectangle(0, 0, 76, 34), 10);
            cancel.MouseEnter += delegate { cancel.BackColor = boxHover; cancel.ForeColor = C.FG; };
            cancel.MouseLeave += delegate { cancel.BackColor = boxBg; cancel.ForeColor = C.MUTED; };
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            body.Controls.Add(cancel);

            Button ok = new FocusFreeButton();
            ok.Text = "确定"; ok.Location = new Point(354, 336); ok.Size = new Size(78, 34);
            ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0;
            ok.BackColor = C.ACCENT; ok.ForeColor = Color.FromArgb(0x0C, 0x14, 0x0D);
            ok.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold); ok.Cursor = Cursors.Hand;
            ok.Region = RoundRegion(new Rectangle(0, 0, 78, 34), 10);
            ok.MouseEnter += delegate { ok.BackColor = Color.FromArgb(0x5F, 0xE6, 0x48); };
            ok.MouseLeave += delegate { ok.BackColor = C.ACCENT; };
            ok.Click += new EventHandler(ok_Click);
            body.Controls.Add(ok);

            // 切换逻辑
            string missingHint = null;
            Action refresh = null;
            refresh = delegate
            {
                for (int i = 0; i < 3; i++)
                {
                    bool sel = mode == i;
                    bool en = i != 2 || this.macroIds.Length > 0;
                    modeBtns[i].Enabled = en;
                    modeBtns[i].BackColor = sel ? accentSoftHover : boxBg;
                    modeBtns[i].ForeColor = !en ? Color.FromArgb(0x4C, 0x57, 0x62) : (sel ? C.ACCENT : C.MUTED);
                    modeBtns[i].Font = new Font("Microsoft YaHei UI", 9f, sel ? FontStyle.Bold : FontStyle.Regular);
                }
                for (int i = 0; i < 5; i++)
                {
                    bool sel = mouseSel == i;
                    mouseBtns[i].BackColor = sel ? accentSoftHover : boxBg;
                    mouseBtns[i].ForeColor = sel ? C.ACCENT : C.FG;
                    mouseBtns[i].Font = new Font("Microsoft YaHei UI", 9.5f, sel ? FontStyle.Bold : FontStyle.Regular);
                }
                if (playBtns != null)
                {
                    for (int i = 0; i < 3; i++)
                    {
                        if (playBtns[i] == null) continue;
                        bool sel = playSel == i;
                        playBtns[i].BackColor = sel ? accentSoftHover : boxBg;
                        playBtns[i].ForeColor = sel ? C.ACCENT : C.MUTED;
                        playBtns[i].Font = new Font("Microsoft YaHei UI", 9f, sel ? FontStyle.Bold : FontStyle.Regular);
                    }
                }
                pnlMouse.Visible = mode == 0;
                pnlKey.Visible = mode == 1;
                pnlMacro.Visible = mode == 2;
                if (mode == 1)
                {
                    if (missingHint != null) lblCap.Text = missingHint;
                    else if (capUsage == 0) lblCap.Text = "还没有捕获到按键";
                    else lblCap.Text = "当前绑定：" + KeyUtil.ModText(capMods) + KeyUtil.NameOf(capUsage);
                }
                if (dropMacro != null) dropMacro.Invalidate();
            };
            RefreshAll = refresh;
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                modeBtns[i].Click += delegate { if (idx == 2 && this.macroIds.Length == 0) return; mode = idx; RefreshAll(); };
            }

            // 预填
            if (KeyUtil.IsMouse(cur))
            {
                mode = 0;
                int idx = KeyUtil.MouseIndex(cur); if (idx < 1 || idx > 5) idx = 1;
                mouseSel = idx - 1;
            }
            else if (cur != null && cur.Length >= 7 && cur[0] == 0x02)
            {
                mode = 1;
                capMods = cur[2]; capUsage = cur[3];
                tbCap.ForeColor = C.FG;
                tbCap.Text = KeyUtil.ModText(capMods) + KeyUtil.NameOf(capUsage);
            }
            else if (cur != null && cur.Length >= 7 && (cur[0] == 0x03 || cur[0] == 0x04 || cur[0] == 0x05 || cur[0] == 0x0F))
            {
                int mid = (cur[2] << 8) | cur[3];
                int found = -1;
                for (int i = 0; i < this.macroIds.Length; i++) if (this.macroIds[i] == mid) { found = i; break; }
                if (found >= 0)
                {
                    mode = 2;
                    macroSel = found;
                    playSel = cur[0] == 0x04 ? 1 : (cur[0] == 0x05 ? 2 : 0);
                }
                else
                {
                    mode = 1;
                    missingHint = "原绑定的宏已删除（#" + mid + "），请重新设置按键或选择其它宏";
                }
            }
            else { mode = 1; }
            RefreshAll();
        }

        Button[] playBtns = new Button[3];
        Action RefreshAll = null;

        string MacroDisplay(int idx)
        {
            if (idx < 0 || idx >= macroIds.Length) return "";
            MacroNames.EnsureLoaded();
            string nm = MacroNames.Get(macroIds[idx]);
            string baseTxt = nm.Length > 0 ? nm + "（#" + macroIds[idx] + "）" : "宏 #" + macroIds[idx];
            return baseTxt + " · " + (idx < macroSizes.Length ? macroSizes[idx] + " 字节" : "?");
        }

        void ShowMacroPopup(Panel anchor, Font fBody, Font fSmall)
        {
            int n = macroIds.Length;
            if (n == 0) return;
            Form pop = new DropShadowForm();
            pop.FormBorderStyle = FormBorderStyle.None; pop.ShowInTaskbar = false;
                        pop.StartPosition = FormStartPosition.Manual;
            pop.BackColor = C.BORDER;
            int itemH = 34;
            int h = Math.Min(n, 7) * itemH + 2;
            pop.ClientSize = new Size(366, h);
            pop.Region = RoundRegion(new Rectangle(0, 0, 366, h), 10);
            ListBox lbp = new ListBox();
            lbp.BorderStyle = BorderStyle.None; lbp.DrawMode = DrawMode.OwnerDrawFixed; lbp.ItemHeight = itemH;
            lbp.BackColor = Color.FromArgb(0x17, 0x1B, 0x20); lbp.ForeColor = C.FG; lbp.Font = fBody;
            lbp.Location = new Point(1, 1); lbp.Size = new Size(364, h - 2);
            for (int k = 0; k < n; k++) lbp.Items.Add(k.ToString());
            lbp.SelectedIndex = macroSel;
            ListBox owner = lbp;
            int ms = macroSel;
            lbp.DrawItem += delegate(object s3, DrawItemEventArgs e3)
            {
                if (e3.Index < 0) return;
                bool sel = (e3.State & DrawItemState.Selected) != 0;
                using (SolidBrush b = new SolidBrush(sel ? Color.FromArgb(0x22, 0x2A, 0x33) : Color.FromArgb(0x17, 0x1B, 0x20))) e3.Graphics.FillRectangle(b, e3.Bounds);
                using (SolidBrush tb = new SolidBrush(sel ? C.ACCENT : C.FG))
                    e3.Graphics.DrawString(MacroDisplay(e3.Index), fBody, tb, new RectangleF(e3.Bounds.Left + 14, e3.Bounds.Top + 7, e3.Bounds.Width - 24, 20),
                        new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter });
            };
            lbp.Click += delegate { macroSel = lbp.SelectedIndex; pop.Close(); dropMacro.Invalidate(); };
            Point sp = anchor.PointToScreen(new Point(0, anchor.Height + 4));
            pop.Location = sp;
            pop.Controls.Add(lbp);
            pop.Deactivate += delegate { pop.Close(); };
            pop.Closed += delegate { dropMacro.Invalidate(); };
            pop.Show(this);
        }

        void tbCap_KeyDown(object s, KeyEventArgs e)
        {
            e.SuppressKeyPress = true;
            Keys k = e.KeyCode;
            if (k == Keys.ControlKey || k == Keys.ShiftKey || k == Keys.Menu || k == Keys.LControlKey || k == Keys.RControlKey || k == Keys.LShiftKey || k == Keys.RShiftKey || k == Keys.LMenu || k == Keys.RMenu)
                return;
            int usage = KeyUtil.UsageFromKey(k);
            if (usage == 0) { lblCap.Text = "这个键不支持：" + k; return; }
            int mods = 0;
            if ((e.Modifiers & Keys.Control) != 0) mods |= 1;
            if ((e.Modifiers & Keys.Shift) != 0) mods |= 2;
            if ((e.Modifiers & Keys.Alt) != 0) mods |= 4;
            capUsage = usage; capMods = mods;
            tbCap.ForeColor = C.FG;
            tbCap.Text = KeyUtil.ModText(mods) + KeyUtil.NameOf(usage);
            lblCap.Text = "已捕获：" + tbCap.Text;
        }

        void ok_Click(object s, EventArgs e)
        {
            if (mode == 0)
            {
                Result = KeyUtil.MakeMouse(mouseSel + 1);
            }
            else if (mode == 2)
            {
                if (macroIds.Length == 0) { MessageBox.Show(this, "还没有板载宏，请先到主界面「宏管理」录制"); return; }
                if (macroSel < 0 || macroSel >= macroIds.Length) macroSel = 0;
                int id = macroIds[macroSel];
                byte hi = (byte)(id >> 8), lo = (byte)id;
                if (playSel == 1) Result = new byte[] { 0x04, 0x02, hi, lo, 0, 0, 0 };
                else if (playSel == 2) Result = new byte[] { 0x05, 0x02, hi, lo, 0, 0, 0 };
                else Result = new byte[] { 0x03, 0x03, hi, lo, 0x01, 0, 0 };
            }
            else
            {
                if (capUsage == 0) { MessageBox.Show(this, "请先在输入框里按下要绑定的按键"); return; }
                Result = KeyUtil.MakeKey(capMods, capUsage);
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}

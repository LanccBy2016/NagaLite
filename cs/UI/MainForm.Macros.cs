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
        void ShowMacroManager()
        {
            int slot = activeSlot;
            bool supported = true; string err0 = null;
            AsWorker(delegate
            {
                try { using (INagaDevice d = OpenDev()) { supported = d.MacroSupported; } }
                catch (Exception ex) { err0 = ex.Message; }
            });
            if (err0 != null) { SetStatus("读取宏失败：" + err0, C.DANGER); return; }
            if (!supported)
            {
                DarkNotice(this, "蓝牙模式不支持板载宏",
                    new List<string> { "Naga Pro 蓝牙通道不提供宏存储命令（固件限制）", "已实测蓝牙协议无宏读写接口，Synapse 在蓝牙下也需常驻才能播放宏" },
                    "请切换到有线或 2.4G 连接后管理板载宏与配置信息。", "知道了", null, false);
                SetStatus("蓝牙模式不支持板载宏，请用有线 / 2.4G 连接", C.DANGER);
                return;
            }

            int[] macroIds = new int[0];
            int[] macroSizes = new int[0];
            int[] macroSteps = new int[0];
            int[] storage = new int[] { 0, 0, 0, 0 };
            int namesId = 0;
            int namesSize = 0;
            List<MacroCodec.Step> steps = new List<MacroCodec.Step>();
            int curId = 0;
            bool curIsNew = true;
            bool curIsReadOnly = false;
            bool dirty = false;
            bool loading = false;
            int selIdx = -1;
            int editingIdx = -1;
            int macroHover = -1;
            int stepHover = -1;
            TextBox tbName = null;

            Color fieldBg = Color.FromArgb(0x13, 0x17, 0x1C);
            Color boxBg = Color.FromArgb(0x1D, 0x24, 0x2C);
            Color boxHover = Color.FromArgb(0x25, 0x2E, 0x38);
            Color chipBg = Color.FromArgb(0x22, 0x2A, 0x33);
            Color selBg = Color.FromArgb(0x1A, 0x2C, 0x23);
            Color accentSoft = Color.FromArgb(0x17, 0x31, 0x23);
            Color accentSoftHover = Color.FromArgb(0x1F, 0x40, 0x2D);
            Font fTtl = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
            Font fSub = new Font("Microsoft YaHei UI", 8.5f);
            Font fSmall = new Font("Microsoft YaHei UI", 8.2f);
            Font fCap = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            Font fItem = new Font("Microsoft YaHei UI", 10f);
            Font fRow = new Font("Microsoft YaHei UI", 9.5f);
            Font fNum = new Font("Microsoft YaHei UI", 8.3f);
            Font fBtn = new Font("Microsoft YaHei UI", 9f);

            Form dlg = new DropShadowForm();
            dlg.Text = "宏管理";
            dlg.FormBorderStyle = FormBorderStyle.None;
            dlg.StartPosition = FormStartPosition.CenterParent;
            dlg.BackColor = C.BORDER;
            dlg.ClientSize = new Size(800, 648);
            dlg.ShowInTaskbar = false;
            dlg.Region = RoundRegion(new Rectangle(0, 0, 800, 648), 16);

            Panel body = new Panel();
            body.BackColor = C.CARD;
            body.Location = new Point(1, 1); body.Size = new Size(798, 646);
            body.Region = RoundRegion(new Rectangle(0, 0, 798, 646), 15);
            dlg.Controls.Add(body);

            Label ttl = new Label(); ttl.Text = "宏管理"; ttl.AutoSize = true;
            ttl.Font = fTtl; ttl.ForeColor = C.FG; ttl.BackColor = C.CARD;
            ttl.Location = new Point(28, 18); body.Controls.Add(ttl);
            Label subt = new Label(); subt.Text = "板载宏存在鼠标里，整只鼠标共用一份；侧键绑定按配置槽保存";
            subt.AutoSize = true; subt.Font = fSub; subt.ForeColor = C.MUTED; subt.BackColor = C.CARD;
            subt.Location = new Point(29, 50); body.Controls.Add(subt);

            Label lblStorage = new Label(); lblStorage.AutoSize = false; lblStorage.Size = new Size(330, 20);
            lblStorage.TextAlign = ContentAlignment.MiddleRight; lblStorage.ForeColor = C.MUTED; lblStorage.BackColor = C.CARD;
            lblStorage.Font = fSub; lblStorage.Location = new Point(410, 24);
            body.Controls.Add(lblStorage);

            Button btnCloseX = new FocusFreeButton();
            btnCloseX.FlatStyle = FlatStyle.Flat; btnCloseX.FlatAppearance.BorderSize = 0;
            btnCloseX.BackColor = C.CARD; btnCloseX.ForeColor = C.MUTED;
            btnCloseX.Font = new Font("Segoe MDL2 Assets", 9.5f); btnCloseX.Text = "\uE8BB";
            btnCloseX.Location = new Point(752, 16); btnCloseX.Size = new Size(30, 30);
            btnCloseX.Cursor = Cursors.Hand; btnCloseX.TabStop = false;
            btnCloseX.Region = RoundRegion(new Rectangle(0, 0, 30, 30), 8);
            btnCloseX.MouseEnter += delegate { btnCloseX.BackColor = Color.FromArgb(0x2E, 0x20, 0x22); btnCloseX.ForeColor = C.DANGER; };
            btnCloseX.MouseLeave += delegate { btnCloseX.BackColor = C.CARD; btnCloseX.ForeColor = C.MUTED; };
            body.Controls.Add(btnCloseX);

            MouseEventHandler drag = delegate { ReleaseCapture(); SendMessage(dlg.Handle, 0xA1, 2, 0); };
            body.MouseDown += drag; ttl.MouseDown += drag; subt.MouseDown += drag;

            // ---------- 左侧宏列表 ----------
            Label capList = new Label(); capList.Text = "宏列表"; capList.AutoSize = true;
            capList.Font = fCap; capList.ForeColor = C.FG; capList.BackColor = C.CARD;
            capList.Location = new Point(28, 86); body.Controls.Add(capList);

            Panel listWrap = new Panel();
            listWrap.BackColor = fieldBg;
            listWrap.Location = new Point(28, 110); listWrap.Size = new Size(210, 464);
            listWrap.Region = RoundRegion(new Rectangle(0, 0, 210, 464), 12);
            body.Controls.Add(listWrap);

            ListBox mlb = new ListBox();
            mlb.BorderStyle = BorderStyle.None;
            mlb.BackColor = fieldBg; mlb.ForeColor = C.FG;
            mlb.DrawMode = DrawMode.OwnerDrawFixed; mlb.ItemHeight = 58;
            mlb.Font = fItem;
            mlb.Location = new Point(0, 4); mlb.Size = new Size(210, 456);
            listWrap.Controls.Add(mlb);
            mlb.MouseMove += delegate(object s2, MouseEventArgs me)
            {
                int h = mlb.IndexFromPoint(me.Location);
                if (h != macroHover) { macroHover = h; mlb.Invalidate(); }
            };
            mlb.MouseLeave += delegate { if (macroHover != -1) { macroHover = -1; mlb.Invalidate(); } };
            bool memHover = false;
            Panel memRow = new Panel();
            memRow.BackColor = fieldBg; memRow.Location = new Point(0, 402); memRow.Size = new Size(210, 60);
            memRow.Visible = false; memRow.Cursor = Cursors.Hand;
            listWrap.Controls.Add(memRow);
            memRow.Paint += delegate(object s2, PaintEventArgs pe)
            {
                if (namesId <= 0) return;
                Graphics g = pe.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
                Rectangle b0 = memRow.ClientRectangle;
                bool selm = curIsReadOnly && selIdx == macroIds.Length;
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0x15, 0x1C, 0x24))) g.FillRectangle(b, b0);
                using (Pen sep = new Pen(Color.FromArgb(0x25, 0x2F, 0x3A), 1f)) g.DrawLine(sep, 12, 0, b0.Width - 12, 0);
                if (selm || memHover)
                {
                    using (SolidBrush b = new SolidBrush(selm ? Color.FromArgb(0x29, 0x38, 0x46) : Color.FromArgb(0x1F, 0x28, 0x32)))
                    using (GraphicsPath gp = RoundPath(new Rectangle(4, 4, b0.Width - 8, b0.Height - 8), 8))
                        g.FillPath(b, gp);
                }
                if (selm)
                {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(0x7D, 0x9D, 0xBC)))
                    using (GraphicsPath gp = RoundPath(new Rectangle(11, 16, 4, b0.Height - 32), 2))
                        g.FillPath(b, gp);
                }
                Rectangle badge = new Rectangle(18, 11, 20, 20);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0x2A, 0x37, 0x45)))
                using (GraphicsPath gp = RoundPath(badge, 6))
                    g.FillPath(b, gp);
                StringFormat sfb = new StringFormat(); sfb.Alignment = StringAlignment.Center; sfb.LineAlignment = StringAlignment.Center;
                using (Font fb = new Font("Microsoft YaHei UI", 8f, FontStyle.Bold))
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0xB9, 0xCC, 0xDE)))
                    g.DrawString("M", fb, b, badge, sfb);
                StringFormat sf0 = new StringFormat(); sf0.FormatFlags = StringFormatFlags.NoWrap; sf0.Trimming = StringTrimming.EllipsisCharacter;
                using (SolidBrush tb = new SolidBrush(selm ? Color.FromArgb(0xDC, 0xE6, 0xF0) : Color.FromArgb(0xA9, 0xB8, 0xC7)))
                    g.DrawString("配置信息", mlb.Font, tb, new RectangleF(46, 9, b0.Width - 112, 20), sf0);
                Rectangle pill = new Rectangle(b0.Width - 62, 11, 46, 18);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0x24, 0x30, 0x3D)))
                using (GraphicsPath gp = RoundPath(pill, 9))
                    g.FillPath(b, gp);
                TextRenderer.DrawText(g, "只读", fNum, new Point(pill.X + 11, pill.Y + 1), Color.FromArgb(0xB4, 0xC3, 0xD2));
                string l2s = "占用 " + namesSize + " 字节";
                using (SolidBrush tb = new SolidBrush(Color.FromArgb(0x7C, 0x8B, 0x99)))
                    g.DrawString(l2s, fNum, tb, new RectangleF(46, 32, b0.Width - 58, 18), sf0);
                sf0.Dispose(); sfb.Dispose();
            };
            memRow.MouseEnter += delegate { memHover = true; memRow.Invalidate(); };
            memRow.MouseLeave += delegate { memHover = false; memRow.Invalidate(); };
            mlb.Paint += delegate(object s2, PaintEventArgs pe)
            {
                if (mlb.Items.Count > 0) return;
                StringFormat sf = new StringFormat(); sf.Alignment = StringAlignment.Center;
                using (SolidBrush b = new SolidBrush(C.MUTED))
                    pe.Graphics.DrawString("还没有宏", fItem, b, new RectangleF(0, 180, 210, 24), sf);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0x6B, 0x76, 0x82)))
                    pe.Graphics.DrawString("点下方「＋ 新建」或\r\n编辑页右上角「● 录制」", fSmall, b, new RectangleF(0, 208, 210, 44), sf);
                sf.Dispose();
            };
            mlb.DrawItem += delegate(object s2, DrawItemEventArgs e)
            {
                if (e.Index < 0) return;
                bool sel = (e.State & DrawItemState.Selected) != 0;
                bool hov = e.Index == macroHover && !sel;
                if (sel || hov)
                {
                    using (SolidBrush b = new SolidBrush(sel ? selBg : boxBg))
                    using (GraphicsPath gp = RoundPath(new Rectangle(e.Bounds.Left + 4, e.Bounds.Top + 3, e.Bounds.Width - 8, e.Bounds.Height - 6), 8))
                        e.Graphics.FillPath(b, gp);
                }
                if (sel)
                {
                    using (SolidBrush b = new SolidBrush(C.ACCENT))
                    using (GraphicsPath gp = RoundPath(new Rectangle(e.Bounds.Left + 11, e.Bounds.Top + 15, 4, e.Bounds.Height - 30), 2))
                        e.Graphics.FillPath(b, gp);
                }
                int mid = e.Index < macroIds.Length ? macroIds[e.Index] : 0;
                string nm = MacroNames.Get(mid);
                if (sel && !curIsNew && !curIsReadOnly) nm = (tbName.Text ?? "").Trim();
                string l1 = nm.Length > 0 ? nm : "未命名宏";
                string l2 = "#" + mid + " · " + (e.Index < macroSteps.Length ? macroSteps[e.Index] : 0) + " 步 · " + (e.Index < macroSizes.Length ? macroSizes[e.Index] : 0) + " 字节";
                StringFormat sf = new StringFormat(); sf.FormatFlags = StringFormatFlags.NoWrap; sf.Trimming = StringTrimming.EllipsisCharacter;
                using (SolidBrush tb = new SolidBrush(nm.Length > 0 ? (sel ? C.ACCENT : C.FG) : C.MUTED))
                    e.Graphics.DrawString(l1, mlb.Font, tb, new RectangleF(e.Bounds.Left + 24, e.Bounds.Top + 10, e.Bounds.Width - 36, 20), sf);
                using (SolidBrush tb = new SolidBrush(sel ? Color.FromArgb(0xBC, 0xCD, 0xD9) : C.MUTED))
                    e.Graphics.DrawString(l2, fNum, tb, new RectangleF(e.Bounds.Left + 24, e.Bounds.Top + 33, e.Bounds.Width - 36, 18), sf);
                sf.Dispose();
            };

            Button btnNew = new FocusFreeButton();
            btnNew.Text = "＋ 新建宏"; btnNew.Location = new Point(28, 598); btnNew.Size = new Size(210, 34);
            btnNew.FlatStyle = FlatStyle.Flat; btnNew.FlatAppearance.BorderSize = 0;
            btnNew.BackColor = accentSoft; btnNew.ForeColor = C.ACCENT;
            btnNew.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold); btnNew.Cursor = Cursors.Hand;
            btnNew.Region = RoundRegion(new Rectangle(0, 0, 210, 34), 10);
            btnNew.MouseEnter += delegate { btnNew.BackColor = accentSoftHover; };
            btnNew.MouseLeave += delegate { btnNew.BackColor = accentSoft; };
            body.Controls.Add(btnNew);

            // ---------- 右侧编辑器卡片 ----------
            Panel card = new Panel();
            card.BackColor = fieldBg;
            card.Location = new Point(258, 86); card.Size = new Size(514, 500);
            card.Region = RoundRegion(new Rectangle(0, 0, 514, 500), 12);
            body.Controls.Add(card);
            card.Paint += delegate(object s2, PaintEventArgs pe)
            {
                using (Pen pen = new Pen(C.BORDER, 1f))
                using (GraphicsPath gp = new GraphicsPath())
                {
                    int d = 24; Rectangle r = new Rectangle(0, 0, 513, 499);
                    gp.AddArc(r.X, r.Y, d, d, 180, 90);
                    gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                    gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                    gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                    gp.CloseFigure();
                    pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    pe.Graphics.DrawPath(pen, gp);
                }
            };

            Panel nameWrap = new Panel();
            nameWrap.BackColor = boxBg; nameWrap.Location = new Point(16, 16); nameWrap.Size = new Size(396, 38);
            nameWrap.Region = RoundRegion(new Rectangle(0, 0, 396, 38), 8);
            card.Controls.Add(nameWrap);
            tbName = new TextBox();
            tbName.Location = new Point(12, 10); tbName.Width = 372; tbName.BorderStyle = BorderStyle.None;
            tbName.BackColor = boxBg; tbName.ForeColor = C.FG; tbName.Font = new Font("Microsoft YaHei UI", 11f);
            nameWrap.Controls.Add(tbName);
            nameWrap.Paint += delegate(object s2, PaintEventArgs pe)
            {
                if (tbName.Text.Length == 0 && !tbName.Focused)
                {
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(0x6B, 0x76, 0x82)))
                        pe.Graphics.DrawString("宏名称（可留空）", new Font("Microsoft YaHei UI", 10f), b, 12, 9);
                }
            };
            tbName.TextChanged += delegate { nameWrap.Invalidate(); };
            tbName.Enter += delegate { if (curIsReadOnly) return; nameWrap.BackColor = boxHover; tbName.BackColor = boxHover; nameWrap.Invalidate(); };
            tbName.Leave += delegate { if (curIsReadOnly) return; nameWrap.BackColor = boxBg; tbName.BackColor = boxBg; nameWrap.Invalidate(); };

            Button btnDel = new FocusFreeButton();
            btnDel.Text = "删除"; btnDel.Location = new Point(422, 18); btnDel.Size = new Size(72, 32);
            btnDel.FlatStyle = FlatStyle.Flat; btnDel.FlatAppearance.BorderSize = 0;
            btnDel.BackColor = boxBg; btnDel.ForeColor = C.DANGER; btnDel.Font = fBtn; btnDel.Cursor = Cursors.Hand;
            btnDel.Region = RoundRegion(new Rectangle(0, 0, 72, 32), 8);
            btnDel.MouseEnter += delegate { if (btnDel.Enabled) btnDel.BackColor = Color.FromArgb(0x31, 0x22, 0x26); };
            btnDel.MouseLeave += delegate { btnDel.BackColor = boxBg; };
            card.Controls.Add(btnDel);

            Panel infoPanel = new Panel();
            infoPanel.BackColor = fieldBg; infoPanel.Location = new Point(16, 64); infoPanel.Size = new Size(482, 24);
            card.Controls.Add(infoPanel);

            Label lblSteps = new Label(); lblSteps.Text = "步骤"; lblSteps.AutoSize = true;
            lblSteps.ForeColor = C.FG; lblSteps.BackColor = fieldBg; lblSteps.Font = fCap;
            lblSteps.Location = new Point(16, 102); card.Controls.Add(lblSteps);

            Button btnRec = new FocusFreeButton();
            btnRec.Text = "● 录制"; btnRec.Location = new Point(422, 98); btnRec.Size = new Size(76, 28);
            btnRec.FlatStyle = FlatStyle.Flat; btnRec.FlatAppearance.BorderSize = 0;
            btnRec.BackColor = accentSoft; btnRec.ForeColor = C.ACCENT;
            btnRec.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold); btnRec.Cursor = Cursors.Hand;
            btnRec.Region = RoundRegion(new Rectangle(0, 0, 76, 28), 14);
            btnRec.MouseEnter += delegate { if (btnRec.Enabled) btnRec.BackColor = accentSoftHover; };
            btnRec.MouseLeave += delegate { if (btnRec.Enabled) btnRec.BackColor = accentSoft; };
            card.Controls.Add(btnRec);

            Panel stepsWrap = new Panel();
            stepsWrap.BackColor = Color.FromArgb(0x0E, 0x12, 0x16);
            stepsWrap.Location = new Point(16, 136); stepsWrap.Size = new Size(482, 292);
            stepsWrap.Region = RoundRegion(new Rectangle(0, 0, 482, 292), 10);
            card.Controls.Add(stepsWrap);
            stepsWrap.Paint += delegate(object s2, PaintEventArgs pe)
            {
                using (Pen pen = new Pen(C.BORDER, 1f))
                using (GraphicsPath gp = new GraphicsPath())
                {
                    int d = 20; Rectangle r = new Rectangle(0, 0, 481, 291);
                    gp.AddArc(r.X, r.Y, d, d, 180, 90);
                    gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                    gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                    gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                    gp.CloseFigure();
                    pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    pe.Graphics.DrawPath(pen, gp);
                }
            };

            ListBox slb = new ListBox();
            slb.BorderStyle = BorderStyle.None;
            slb.BackColor = Color.FromArgb(0x0E, 0x12, 0x16); slb.ForeColor = C.FG;
            slb.DrawMode = DrawMode.OwnerDrawFixed; slb.ItemHeight = 32;
            slb.Font = fRow;
            slb.Location = new Point(1, 4); slb.Size = new Size(480, 284);
            stepsWrap.Controls.Add(slb);
            slb.MouseMove += delegate(object s2, MouseEventArgs me)
            {
                int h = slb.IndexFromPoint(me.Location);
                if (h != stepHover) { stepHover = h; slb.Invalidate(); }
            };
            slb.MouseLeave += delegate { if (stepHover != -1) { stepHover = -1; slb.Invalidate(); } };
            slb.Paint += delegate(object s2, PaintEventArgs pe)
            {
                if (slb.Items.Count > 0) return;
                StringFormat sf = new StringFormat(); sf.Alignment = StringAlignment.Center;
                using (SolidBrush b = new SolidBrush(C.MUTED))
                    pe.Graphics.DrawString("还没有步骤", fRow, b, new RectangleF(0, 108, 480, 24), sf);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(0x60, 0x6B, 0x77)))
                    pe.Graphics.DrawString("用下方 ＋按键 / ＋延时 / ＋鼠标 添加，或点右上「● 录制」", fSmall, b, new RectangleF(0, 136, 480, 20), sf);
                sf.Dispose();
            };

            TextBox tbDelay = new TextBox();
            tbDelay.Visible = false; tbDelay.BorderStyle = BorderStyle.None;
            tbDelay.BackColor = Color.FromArgb(0x2C, 0x38, 0x44); tbDelay.ForeColor = Color.White;
            tbDelay.Font = new Font("Microsoft YaHei UI", 9.5f);
            card.Controls.Add(tbDelay);

            Button btnIK = new FocusFreeButton(); btnIK.Text = "＋ 按键";
            Button btnIDelay = new FocusFreeButton(); btnIDelay.Text = "＋ 延时";
            Button btnMouse = new FocusFreeButton(); btnMouse.Text = "＋ 鼠标 ▾";
            Button[] addBtns = new Button[] { btnIK, btnIDelay, btnMouse };
            int[] addX = new int[] { 16, 108, 200 };
            int[] addW = new int[] { 86, 86, 98 };
            for (int i = 0; i < addBtns.Length; i++)
            {
                Button b = addBtns[i];
                b.Location = new Point(addX[i], 440); b.Size = new Size(addW[i], 32);
                b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
                b.BackColor = boxBg; b.ForeColor = C.FG; b.Font = fBtn; b.Cursor = Cursors.Hand;
                b.Region = RoundRegion(new Rectangle(0, 0, addW[i], 32), 8);
                b.MouseEnter += delegate { if (b.Enabled) { b.BackColor = boxHover; b.ForeColor = C.ACCENT; } };
                b.MouseLeave += delegate { if (b.Enabled) { b.BackColor = boxBg; b.ForeColor = C.FG; } };
                card.Controls.Add(b);
            }
            Label lblHint = new Label(); lblHint.Text = "点步骤修改 · 右键更多 · Del 删除";
            lblHint.AutoSize = false; lblHint.Size = new Size(194, 22); lblHint.TextAlign = ContentAlignment.MiddleRight;
            lblHint.ForeColor = Color.FromArgb(0x6B, 0x76, 0x82); lblHint.BackColor = fieldBg; lblHint.Font = fSmall;
            lblHint.Location = new Point(300, 445); card.Controls.Add(lblHint);

            Button btnCancel = new FocusFreeButton();
            btnCancel.Text = "取消"; btnCancel.Location = new Point(630, 598); btnCancel.Size = new Size(64, 34);
            btnCancel.FlatStyle = FlatStyle.Flat; btnCancel.FlatAppearance.BorderSize = 0;
            btnCancel.BackColor = boxBg; btnCancel.ForeColor = C.MUTED; btnCancel.Font = fBtn; btnCancel.Cursor = Cursors.Hand;
            btnCancel.Region = RoundRegion(new Rectangle(0, 0, 64, 34), 10);
            btnCancel.MouseEnter += delegate { btnCancel.BackColor = boxHover; btnCancel.ForeColor = C.FG; };
            btnCancel.MouseLeave += delegate { btnCancel.BackColor = boxBg; btnCancel.ForeColor = C.MUTED; };
            body.Controls.Add(btnCancel);

            Button btnSave = new FocusFreeButton();
            btnSave.Text = "保存"; btnSave.Location = new Point(702, 598); btnSave.Size = new Size(70, 34);
            btnSave.FlatStyle = FlatStyle.Flat; btnSave.FlatAppearance.BorderSize = 0;
            btnSave.BackColor = C.ACCENT; btnSave.ForeColor = Color.FromArgb(0x0C, 0x14, 0x0D);
            btnSave.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold); btnSave.Cursor = Cursors.Hand;
            btnSave.Region = RoundRegion(new Rectangle(0, 0, 70, 34), 10);
            btnSave.MouseEnter += delegate { if (btnSave.Enabled) btnSave.BackColor = Color.FromArgb(0x5F, 0xE6, 0x48); };
            btnSave.MouseLeave += delegate { if (btnSave.Enabled) btnSave.BackColor = C.ACCENT; };
            body.Controls.Add(btnSave);

            // ---------- 状态/绘制辅助 ----------
            Action refreshInfo = null;
            Action<bool> setDirty = null;
            Action refreshSteps = null;

            refreshInfo = delegate
            {
                infoPanel.Invalidate();
                bool editable = !curIsReadOnly;
                btnDel.Enabled = editable && !curIsNew && curId > 0;
                btnDel.BackColor = boxBg;
                btnDel.ForeColor = btnDel.Enabled ? C.DANGER : Color.FromArgb(0x55, 0x5F, 0x69);
                btnRec.Enabled = editable;
                btnRec.BackColor = editable ? accentSoft : boxBg;
                btnRec.ForeColor = editable ? C.ACCENT : Color.FromArgb(0x55, 0x5F, 0x69);
                btnSave.Enabled = editable;
                btnSave.BackColor = editable ? C.ACCENT : boxBg;
                btnSave.ForeColor = editable ? Color.FromArgb(0x0C, 0x14, 0x0D) : Color.FromArgb(0x55, 0x5F, 0x69);
                for (int i = 0; i < addBtns.Length; i++)
                {
                    addBtns[i].Enabled = editable;
                    addBtns[i].BackColor = editable ? boxBg : Color.FromArgb(0x18, 0x1D, 0x23);
                    addBtns[i].ForeColor = editable ? C.FG : Color.FromArgb(0x55, 0x5F, 0x69);
                }
                tbName.ReadOnly = curIsReadOnly;
                tbName.BackColor = curIsReadOnly ? fieldBg : (tbName.Focused ? boxHover : boxBg);
                lblHint.Text = curIsReadOnly ? "只读 · 用于保存配置名与宏名" : "点步骤修改 · 右键更多 · Del 删除";
                lblHint.ForeColor = curIsReadOnly ? C.MUTED : Color.FromArgb(0x6B, 0x76, 0x82);
            };

            setDirty = delegate(bool d)
            {
                dirty = d;
                if (refreshInfo != null) refreshInfo();
                mlb.Invalidate();
            };

            tbName.TextChanged += delegate { if (loading) return; setDirty(true); };

            infoPanel.Paint += delegate(object s2, PaintEventArgs pe)
            {
                byte[] enc = MacroCodec.Encode(steps);
                int x = 0, y = 2, h = 20;
                Action<string, Color, Color> chip = delegate(string text, Color fg, Color bg)
                {
                    Size sz = TextRenderer.MeasureText(text, fNum);
                    int w = sz.Width + 16;
                    using (SolidBrush b = new SolidBrush(bg))
                    using (GraphicsPath gp = new GraphicsPath())
                    {
                        int d = 10; Rectangle r = new Rectangle(x, y, w, h);
                        gp.AddArc(r.X, r.Y, d, d, 180, 90); gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                        gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                        gp.CloseFigure();
                        pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        pe.Graphics.FillPath(b, gp);
                    }
                    TextRenderer.DrawText(pe.Graphics, text, fNum, new Point(x + 8, y + 3), fg);
                    x += w + 8;
                };
                chip(curIsNew ? "新建" : ("#" + curId), C.FG, chipBg);
                chip(steps.Count + " 步", Color.FromArgb(0xC3, 0xCE, 0xD9), chipBg);
                chip(enc.Length + " 字节", Color.FromArgb(0xC3, 0xCE, 0xD9), chipBg);
                if (curIsReadOnly) chip("只读", Color.FromArgb(0xA8, 0xB4, 0xC0), chipBg);
                if (dirty) chip("● 未保存", Color.FromArgb(0xF5, 0xB5, 0x4C), Color.FromArgb(0x33, 0x2A, 0x1B));
            };

            refreshSteps = delegate
            {
                int keep = slb.SelectedIndex;
                slb.BeginUpdate(); slb.Items.Clear();
                for (int i = 0; i < steps.Count; i++) slb.Items.Add(i.ToString());
                slb.EndUpdate();
                if (keep >= 0 && keep < slb.Items.Count) slb.SelectedIndex = keep;
                slb.Invalidate();
                if (refreshInfo != null) refreshInfo();
            };

            slb.DrawItem += delegate(object s2, DrawItemEventArgs e)
            {
                if (e.Index < 0) return;
                bool sel = (e.State & DrawItemState.Selected) != 0;
                bool hov = e.Index == stepHover && !sel;
                using (SolidBrush b = new SolidBrush(slb.BackColor)) e.Graphics.FillRectangle(b, e.Bounds);
                if (e.Index >= steps.Count) return;
                MacroCodec.Step st = steps[e.Index];
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                if (sel || hov)
                {
                    using (SolidBrush b = new SolidBrush(sel ? selBg : Color.FromArgb(0x16, 0x1C, 0x23)))
                    using (GraphicsPath gp = RoundPath(new Rectangle(e.Bounds.Left + 4, e.Bounds.Top + 2, e.Bounds.Width - 8, e.Bounds.Height - 4), 7))
                        e.Graphics.FillPath(b, gp);
                }
                if (sel)
                {
                    using (SolidBrush b = new SolidBrush(C.ACCENT))
                    using (GraphicsPath gp = RoundPath(new Rectangle(e.Bounds.Left + 11, e.Bounds.Top + 8, 4, e.Bounds.Height - 16), 2))
                        e.Graphics.FillPath(b, gp);
                }
                using (SolidBrush nb = new SolidBrush(Color.FromArgb(0x66, 0x72, 0x7E)))
                    e.Graphics.DrawString((e.Index + 1).ToString(), fNum, nb, e.Bounds.Left + 14, e.Bounds.Top + 8);

                int cx = e.Bounds.Left + 42, cy = e.Bounds.Top;
                if (st.Kind == "delay")
                {
                    using (SolidBrush b = new SolidBrush(chipBg))
                    using (GraphicsPath gp = new GraphicsPath())
                    {
                        int d = 10; Rectangle r = new Rectangle(cx, cy + 6, 36, 20);
                        gp.AddArc(r.X, r.Y, d, d, 180, 90); gp.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                        gp.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); gp.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                        gp.CloseFigure();
                        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        e.Graphics.FillPath(b, gp);
                    }
                    TextRenderer.DrawText(e.Graphics, "延时", fNum, new Point(cx + 8, cy + 9), Color.FromArgb(0xB8, 0xC4, 0xD0));
                    if (e.Index != editingIdx)
                        TextRenderer.DrawText(e.Graphics, st.A + " ms", fRow, new Point(cx + 46, cy + 7), sel ? Color.White : Color.FromArgb(0xC9, 0xD4, 0xDE));
                }
                else if (st.Kind == "keydown" || st.Kind == "keyup")
                {
                    string verb = st.Text.StartsWith("按下 ") ? "按下" : "抬起";
                    string key = st.Text.Length > 3 ? st.Text.Substring(3) : st.Text;
                    TextRenderer.DrawText(e.Graphics, verb, fRow, new Point(cx, cy + 7), C.MUTED);
                    int vw = TextRenderer.MeasureText(verb, fRow).Width;
                    int kw = TextRenderer.MeasureText(key, fRow).Width;
                    Rectangle kr = new Rectangle(cx + vw + 8, cy + 5, kw + 16, 22);
                    using (SolidBrush b = new SolidBrush(sel ? Color.FromArgb(0x24, 0x3A, 0x2E) : chipBg))
                    using (GraphicsPath gp = new GraphicsPath())
                    {
                        int d = 10;
                        gp.AddArc(kr.X, kr.Y, d, d, 180, 90); gp.AddArc(kr.Right - d, kr.Y, d, d, 270, 90);
                        gp.AddArc(kr.Right - d, kr.Bottom - d, d, d, 0, 90); gp.AddArc(kr.X, kr.Bottom - d, d, d, 90, 90);
                        gp.CloseFigure();
                        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                        e.Graphics.FillPath(b, gp);
                    }
                    TextRenderer.DrawText(e.Graphics, key, fRow, new Point(kr.X + 8, kr.Y + 4), sel ? C.ACCENT : C.FG);
                }
                else
                {
                    TextRenderer.DrawText(e.Graphics, st.Text, fRow, new Point(cx, cy + 7), C.FG);
                }
            };

            // ---- 延时行内编辑 ----
            Action<bool> EndDelayEdit = null;
            EndDelayEdit = delegate(bool commit)
            {
                if (editingIdx < 0) return;
                int idx = editingIdx; editingIdx = -1;
                tbDelay.Visible = false;
                if (commit && idx >= 0 && idx < steps.Count && steps[idx].Kind == "delay")
                {
                    int ms;
                    if (Int32.TryParse(tbDelay.Text.Trim(), out ms) && ms >= 0 && ms <= 600000)
                    {
                        steps[idx].A = ms; steps[idx].Text = "延时 " + ms + " ms";
                        setDirty(true);
                    }
                }
                slb.Invalidate(); refreshInfo(); slb.Focus();
            };
            tbDelay.KeyDown += delegate(object s2, KeyEventArgs ke)
            {
                if (ke.KeyCode == Keys.Enter) { ke.SuppressKeyPress = true; EndDelayEdit(true); }
                else if (ke.KeyCode == Keys.Escape) { ke.SuppressKeyPress = true; EndDelayEdit(false); }
            };
            tbDelay.Leave += delegate { EndDelayEdit(true); };

            Action<int> BeginDelayEdit = delegate(int idx)
            {
                if (curIsReadOnly) return;
                if (idx < 0 || idx >= steps.Count || steps[idx].Kind != "delay") return;
                editingIdx = idx;
                Rectangle rr = slb.GetItemRectangle(idx);
                tbDelay.Location = new Point(stepsWrap.Left + 1 + 42 + 46, stepsWrap.Top + 1 + rr.Top + 7);
                tbDelay.Width = 56;
                tbDelay.Text = steps[idx].A.ToString();
                tbDelay.Visible = true; tbDelay.BringToFront();
                tbDelay.Focus(); tbDelay.SelectAll();
                slb.Invalidate();
            };

            // ---- 步骤单击修改 ----
            Action<int> EditStep = delegate(int i)
            {
                if (curIsReadOnly) return;
                if (i < 0 || i >= steps.Count) return;
                MacroCodec.Step st = steps[i];
                if (st.Kind == "delay")
                {
                    BeginDelayEdit(i);
                }
                else if (st.Kind == "keydown" || st.Kind == "keyup")
                {
                    int mods; int usage;
                    if (!CaptureKeyPrompt(dlg, out mods, out usage)) return;
                    int[] modUsages = new int[] { 0xE0, 0xE1, 0xE2 };
                    string[] modNames = new string[] { "左Ctrl", "左Shift", "左Alt" };
                    if (mods == 0)
                    {
                        st.A = usage;
                        st.Text = (st.Kind == "keydown" ? "按下 " : "抬起 ") + KeyUtil.NameOf(usage);
                    }
                    else
                    {
                        List<MacroCodec.Step> add = new List<MacroCodec.Step>();
                        if (st.Kind == "keydown")
                        {
                            for (int k = 0; k < 3; k++) if ((mods & (1 << k)) != 0)
                                add.Add(new MacroCodec.Step { Kind = "keydown", A = modUsages[k], Text = "按下 " + modNames[k] });
                            add.Add(new MacroCodec.Step { Kind = "keydown", A = usage, Text = "按下 " + KeyUtil.NameOf(usage) });
                        }
                        else
                        {
                            add.Add(new MacroCodec.Step { Kind = "keyup", A = usage, Text = "抬起 " + KeyUtil.NameOf(usage) });
                            for (int k = 2; k >= 0; k--) if ((mods & (1 << k)) != 0)
                                add.Add(new MacroCodec.Step { Kind = "keyup", A = modUsages[k], Text = "抬起 " + modNames[k] });
                        }
                        steps.RemoveAt(i);
                        steps.InsertRange(i, add);
                    }
                    setDirty(true);
                    refreshSteps();
                }
                else if (st.Kind == "move")
                {
                    int dx, dy;
                    if (!PromptMove(dlg, "鼠标移动", st.A, st.B, out dx, out dy)) return;
                    st.A = dx; st.B = dy; st.Text = "移动光标 " + dx + ", " + dy;
                    setDirty(true);
                    refreshSteps();
                }
            };

            slb.MouseClick += delegate(object s2, MouseEventArgs me)
            {
                if (curIsReadOnly) return;
                if (me.Clicks != 1 || me.Button != MouseButtons.Left) return;
                EditStep(slb.SelectedIndex);
            };

            slb.KeyDown += delegate(object s2, KeyEventArgs ke)
            {
                if (curIsReadOnly) return;
                if (ke.KeyCode == Keys.Delete)
                {
                    int s1 = slb.SelectedIndex;
                    if (s1 < 0 || s1 >= steps.Count) return;
                    steps.RemoveAt(s1); setDirty(true); refreshSteps();
                    if (steps.Count > 0) slb.SelectedIndex = Math.Min(s1, steps.Count - 1);
                    ke.SuppressKeyPress = true;
                }
            };

            Func<int> At = delegate
            {
                int s1 = slb.SelectedIndex;
                return (s1 >= 0 && s1 < steps.Count) ? s1 + 1 : steps.Count;
            };

            // ---- 步骤右键菜单 ----
            slb.MouseUp += delegate(object s2, MouseEventArgs me)
            {
                if (curIsReadOnly) return;
                if (me.Button != MouseButtons.Right) return;
                int idx = slb.IndexFromPoint(me.Location);
                if (idx < 0 || idx >= steps.Count) return;
                slb.SelectedIndex = idx; slb.Focus();
                Form pop = new DropShadowForm();
                pop.FormBorderStyle = FormBorderStyle.None; pop.ShowInTaskbar = false;
                                pop.StartPosition = FormStartPosition.Manual;
                pop.BackColor = C.BORDER;
                string[] opts = new string[] { "修改", "复制", "上移", "下移", "删除" };
                pop.ClientSize = new Size(124, opts.Length * 30 + 2);
                pop.Region = RoundRegion(new Rectangle(0, 0, 124, opts.Length * 30 + 2), 8);
                ListBox lbp = new ListBox();
                lbp.BorderStyle = BorderStyle.None; lbp.DrawMode = DrawMode.OwnerDrawFixed; lbp.ItemHeight = 30;
                lbp.BackColor = Color.FromArgb(0x17, 0x1B, 0x20); lbp.ForeColor = C.FG; lbp.Font = fBtn;
                lbp.Location = new Point(1, 1); lbp.Size = new Size(122, opts.Length * 30);
                for (int k = 0; k < opts.Length; k++) lbp.Items.Add(opts[k]);
                lbp.DrawItem += delegate(object s3, DrawItemEventArgs e3)
                {
                    if (e3.Index < 0) return;
                    bool sel = (e3.State & DrawItemState.Selected) != 0;
                    using (SolidBrush b = new SolidBrush(sel ? boxBg : Color.FromArgb(0x17, 0x1B, 0x20))) e3.Graphics.FillRectangle(b, e3.Bounds);
                    bool del = e3.Index == opts.Length - 1;
                    using (SolidBrush tb = new SolidBrush(del ? C.DANGER : (sel ? C.ACCENT : C.FG)))
                        e3.Graphics.DrawString(lbp.Items[e3.Index].ToString(), lbp.Font, tb, e3.Bounds.Left + 14, e3.Bounds.Top + 6);
                };
                lbp.Click += delegate
                {
                    int k = lbp.SelectedIndex; pop.Close();
                    if (k == 0) EditStep(idx);
                    else if (k == 1)
                    {
                        MacroCodec.Step src = steps[idx];
                        steps.Insert(idx + 1, new MacroCodec.Step { Kind = src.Kind, A = src.A, B = src.B, Text = src.Text });
                        setDirty(true); refreshSteps(); slb.SelectedIndex = idx + 1;
                    }
                    else if (k == 2 && idx > 0)
                    {
                        MacroCodec.Step t = steps[idx]; steps[idx] = steps[idx - 1]; steps[idx - 1] = t;
                        setDirty(true); refreshSteps(); slb.SelectedIndex = idx - 1;
                    }
                    else if (k == 3 && idx < steps.Count - 1)
                    {
                        MacroCodec.Step t = steps[idx]; steps[idx] = steps[idx + 1]; steps[idx + 1] = t;
                        setDirty(true); refreshSteps(); slb.SelectedIndex = idx + 1;
                    }
                    else if (k == 4)
                    {
                        steps.RemoveAt(idx); setDirty(true); refreshSteps();
                        if (steps.Count > 0) slb.SelectedIndex = Math.Min(idx, steps.Count - 1);
                    }
                };
                Point sp = slb.PointToScreen(new Point(me.X, me.Y));
                pop.Location = sp;
                pop.Controls.Add(lbp);
                pop.Deactivate += delegate { pop.Close(); };
                pop.Show(dlg);
            };

            btnIK.Click += delegate
            {
                if (curIsReadOnly) return;
                int mods; int usage;
                if (!CaptureKeyPrompt(dlg, out mods, out usage)) return;
                List<MacroCodec.Step> add = new List<MacroCodec.Step>();
                int[] modUsages = new int[] { 0xE0, 0xE1, 0xE2 };
                string[] modNames = new string[] { "左Ctrl", "左Shift", "左Alt" };
                for (int k = 0; k < 3; k++) if ((mods & (1 << k)) != 0)
                    add.Add(new MacroCodec.Step { Kind = "keydown", A = modUsages[k], Text = "按下 " + modNames[k] });
                add.Add(new MacroCodec.Step { Kind = "keydown", A = usage, Text = "按下 " + KeyUtil.NameOf(usage) });
                add.Add(new MacroCodec.Step { Kind = "delay", A = 20, Text = "延时 20 ms" });
                add.Add(new MacroCodec.Step { Kind = "keyup", A = usage, Text = "抬起 " + KeyUtil.NameOf(usage) });
                for (int k = 2; k >= 0; k--) if ((mods & (1 << k)) != 0)
                    add.Add(new MacroCodec.Step { Kind = "keyup", A = modUsages[k], Text = "抬起 " + modNames[k] });
                steps.InsertRange(At(), add);
                setDirty(true); refreshSteps();
            };

            btnIDelay.Click += delegate
            {
                if (curIsReadOnly) return;
                steps.Insert(At(), new MacroCodec.Step { Kind = "delay", A = 100, Text = "延时 100 ms" });
                setDirty(true); refreshSteps();
            };

            Action<int> doClickBit = delegate(int bit)
            {
                int at = At();
                int mask = 0;
                for (int i = 0; i < at; i++) if (steps[i].Kind == "buttons") mask = steps[i].A;
                List<MacroCodec.Step> add = new List<MacroCodec.Step>();
                add.Add(new MacroCodec.Step { Kind = "buttons", A = mask | bit, Text = MacroCodec.ButtonText(mask, mask | bit) });
                add.Add(new MacroCodec.Step { Kind = "delay", A = 20, Text = "延时 20 ms" });
                add.Add(new MacroCodec.Step { Kind = "buttons", A = mask, Text = MacroCodec.ButtonText(mask | bit, mask) });
                steps.InsertRange(at, add);
                setDirty(true); refreshSteps();
            };

            btnMouse.Click += delegate
            {
                if (curIsReadOnly) return;
                Form pop = new DropShadowForm();
                pop.FormBorderStyle = FormBorderStyle.None; pop.ShowInTaskbar = false;
                                pop.StartPosition = FormStartPosition.Manual;
                pop.BackColor = C.BORDER;
                string[] opts = new string[] { "左键点击", "右键点击", "滚轮向上", "滚轮向下", "鼠标移动…" };
                pop.ClientSize = new Size(146, opts.Length * 30 + 2);
                pop.Region = RoundRegion(new Rectangle(0, 0, 146, opts.Length * 30 + 2), 8);
                ListBox lbp = new ListBox();
                lbp.BorderStyle = BorderStyle.None; lbp.DrawMode = DrawMode.OwnerDrawFixed; lbp.ItemHeight = 30;
                lbp.BackColor = Color.FromArgb(0x17, 0x1B, 0x20); lbp.ForeColor = C.FG; lbp.Font = fBtn;
                lbp.Location = new Point(1, 1); lbp.Size = new Size(144, opts.Length * 30);
                for (int k = 0; k < opts.Length; k++) lbp.Items.Add(opts[k]);
                lbp.DrawItem += delegate(object s3, DrawItemEventArgs e3)
                {
                    if (e3.Index < 0) return;
                    bool sel = (e3.State & DrawItemState.Selected) != 0;
                    using (SolidBrush b = new SolidBrush(sel ? boxBg : Color.FromArgb(0x17, 0x1B, 0x20))) e3.Graphics.FillRectangle(b, e3.Bounds);
                    using (SolidBrush tb = new SolidBrush(sel ? C.ACCENT : C.FG))
                        e3.Graphics.DrawString(lbp.Items[e3.Index].ToString(), lbp.Font, tb, e3.Bounds.Left + 14, e3.Bounds.Top + 6);
                };
                lbp.Click += delegate
                {
                    int k = lbp.SelectedIndex; pop.Close();
                    if (k == 0) doClickBit(1);
                    else if (k == 1) doClickBit(2);
                    else if (k == 2) { steps.Insert(At(), new MacroCodec.Step { Kind = "wheel", A = 1, Text = "滚轮向上" }); setDirty(true); refreshSteps(); }
                    else if (k == 3) { steps.Insert(At(), new MacroCodec.Step { Kind = "wheel", A = -1, Text = "滚轮向下" }); setDirty(true); refreshSteps(); }
                    else if (k == 4)
                    {
                        int dx, dy;
                        if (!PromptMove(dlg, "鼠标移动", 0, 0, out dx, out dy)) return;
                        steps.Insert(At(), new MacroCodec.Step { Kind = "move", A = dx, B = dy, Text = "移动光标 " + dx + ", " + dy });
                        setDirty(true); refreshSteps();
                    }
                };
                Point sp = btnMouse.PointToScreen(new Point(0, btnMouse.Height + 4));
                pop.Location = sp;
                pop.Controls.Add(lbp);
                pop.Deactivate += delegate { pop.Close(); };
                pop.Show(dlg);
            };

            // ---- 左侧：加载/刷新/切换 ----
            Action<int> loadMacro = null;
            loadMacro = delegate(int idx)
            {
                int totalCount = macroIds.Length + (namesId > 0 ? 1 : 0);
                if (idx < 0 || idx >= totalCount)
                {
                    curIsNew = true; curIsReadOnly = false; curId = 0; selIdx = -1; steps.Clear();
                    loading = true; tbName.Text = ""; mlb.ClearSelected(); loading = false;
                    dirty = false; refreshSteps(); mlb.Invalidate(); memRow.Invalidate();
                    return;
                }
                if (idx >= macroIds.Length && namesId > 0)
                {
                    // 名称存储保留宏：只读查看
                    int hid = namesId;
                    byte[] hd = null; string herr = null;
                    AsWorker(delegate
                    {
                        try { using (INagaDevice d = OpenDev()) { hd = d.MacroRead(hid); } }
                        catch (Exception ex) { herr = ex.Message; }
                    });
                    if (herr != null) { SetStatus("读取配置信息宏失败：" + herr, C.DANGER); return; }
                    curIsNew = false; curIsReadOnly = true; curId = hid; selIdx = idx; steps = MacroCodec.Decode(hd);
                    loading = true; tbName.Text = "配置信息"; loading = false;
                    dirty = false;
                    refreshSteps(); mlb.Invalidate(); memRow.Invalidate();
                    return;
                }
                int mid = macroIds[idx];
                byte[] md = null; string err = null;
                AsWorker(delegate
                {
                    try { using (INagaDevice d = OpenDev()) { md = d.MacroRead(mid); } }
                    catch (Exception ex) { err = ex.Message; }
                });
                if (err != null) { SetStatus("读取宏失败：" + err, C.DANGER); return; }
                curIsNew = false; curIsReadOnly = false; curId = mid; selIdx = idx; steps = MacroCodec.Decode(md);
                loading = true; tbName.Text = MacroNames.Get(mid); loading = false;
                dirty = false;
                refreshSteps(); mlb.Invalidate(); memRow.Invalidate();
            };

            memRow.Click += delegate
            {
                if (namesId <= 0) return;
                if (curIsReadOnly && selIdx == macroIds.Length) return;
                if (dirty && steps.Count > 0)
                {
                    if (MessageBox.Show(dlg, "当前宏有未保存的改动，放弃并切换？", "宏管理", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                }
                loading = true; mlb.ClearSelected(); loading = false;
                loadMacro(macroIds.Length);
            };

            Action<int> reload = null;
            reload = delegate(int keepId)
            {
                string err = null;
                AsWorker(delegate
                {
                    try
                    {
                        using (INagaDevice d = OpenDev())
                        {
                            int[] raw = d.MacroIds();
                            List<int> vis = new List<int>();
                            int hid = 0, hidSize = 0;
                            for (int i = 0; i < raw.Length; i++)
                            {
                                int id0 = raw[i];
                                if (IsNamesMacroId(d, id0))
                                {
                                    if (hid == 0)
                                    {
                                        hid = id0;
                                        try { hidSize = d.MacroDataSize(id0); } catch (Exception) { }
                                    }
                                    continue;
                                }
                                vis.Add(id0);
                            }
                            int[] a = vis.ToArray();
                            int[] b = new int[a.Length];
                            int[] c = new int[a.Length];
                            for (int i = 0; i < a.Length; i++)
                            {
                                b[i] = d.MacroDataSize(a[i]);
                                try { c[i] = MacroCodec.Decode(d.MacroRead(a[i])).Count; } catch (Exception) { c[i] = 0; }
                            }
                            int[] st2 = d.MacroStorage();
                            macroIds = a; macroSizes = b; macroSteps = c; storage = st2;
                            namesId = hid; namesSize = hidSize;
                        }
                    }
                    catch (Exception ex) { err = ex.Message; }
                });
                if (err != null) { SetStatus("读取宏失败：" + err, C.DANGER); return; }
                loading = true;
                mlb.BeginUpdate(); mlb.Items.Clear();
                for (int i = 0; i < macroIds.Length; i++) mlb.Items.Add(i.ToString());
                mlb.EndUpdate();
                loading = false;
                memRow.Visible = namesId > 0;
                mlb.Height = namesId > 0 ? 398 : 456;
                memRow.Invalidate(); memRow.BringToFront();
                int totalCnt = macroIds.Length + (namesId > 0 ? 1 : 0);
                lblStorage.Text = "已存 " + totalCnt + " 条" + (namesId > 0 ? "（含配置信息）" : "") + " · 可用 " + (storage[2] / 1024) + " KB / 总 " + (storage[1] / 1024) + " KB";
                int want = -1;
                if (namesId > 0 && keepId == namesId) want = macroIds.Length;
                for (int i = 0; i < macroIds.Length && want < 0; i++) if (macroIds[i] == keepId) { want = i; break; }
                if (want < 0 && totalCnt > 0) want = (macroIds.Length > 0 ? 0 : macroIds.Length);
                if (want >= 0)
                {
                    if (want < macroIds.Length) { loading = true; mlb.SelectedIndex = want; loading = false; }
                    else { loading = true; mlb.ClearSelected(); loading = false; }
                    loadMacro(want);
                }
                else
                {
                    loadMacro(-1);
                }
                mlb.Invalidate(); memRow.Invalidate();
            };

            mlb.SelectedIndexChanged += delegate
            {
                if (loading) return;
                int ni = mlb.SelectedIndex;
                if (ni == selIdx) return;
                if (dirty && steps.Count > 0)
                {
                    if (MessageBox.Show(dlg, "当前宏有未保存的改动，放弃并切换？", "宏管理", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    {
                        loading = true; mlb.SelectedIndex = selIdx; loading = false;
                        return;
                    }
                }
                loadMacro(ni);
            };

            btnNew.Click += delegate
            {
                if (dirty && steps.Count > 0)
                {
                    if (MessageBox.Show(dlg, "当前宏有未保存的改动，放弃并新建？", "宏管理", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                }
                loadMacro(-1);
                tbName.Focus();
            };

            btnRec.Click += delegate
            {
                if (curIsReadOnly) return;
                byte[] recBytes = null;
                using (RecordMacroDialog rd = new RecordMacroDialog())
                {
                    if (rd.ShowDialog(dlg) != DialogResult.OK || rd.Result == null) return;
                    recBytes = rd.Result;
                }
                List<MacroCodec.Step> add = MacroCodec.Decode(recBytes);
                if (add.Count == 0) return;
                steps.AddRange(add);
                setDirty(true); refreshSteps();
                SetStatus("已录制 " + add.Count + " 步，点「保存」写入鼠标", C.ACCENT);
            };

            btnDel.Click += delegate
            {
                if (curIsReadOnly) return;
                if (curIsNew || curId <= 0) return;
                string oldName = MacroNames.Get(curId);
                string tagName = oldName.Length > 0 ? oldName : "#" + curId;
                // 先扫全部 5 个配置槽的 12 个侧键，确认没有按键正在绑定这个宏
                int chkId = curId;
                List<string> uses = new List<string>();
                string scanErr = null;
                AsWorker(delegate
                {
                    try
                    {
                        using (INagaDevice d0 = OpenDev())
                        {
                            for (int ps = 1; ps <= 5; ps++)
                            {
                                for (int bi = 0; bi < 12; bi++)
                                {
                                    byte[] fn = null;
                                    try { fn = d0.GetButton(ps, (byte)(0x40 + bi)); }
                                    catch (Exception) { continue; }
                                    if (KeyUtil.IsMacroFn(fn) && KeyUtil.MacroIdOf(fn) == chkId)
                                    {
                                        string cfgName = null;
                                        for (int pi = 0; pi < presets.Count; pi++) if (presets[pi].Slot == ps) { cfgName = presets[pi].Name; break; }
                                        if (string.IsNullOrEmpty(cfgName)) cfgName = "配置 " + ps;
                                        uses.Add(cfgName + " · 侧键 " + (bi + 1));
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex) { scanErr = ex.Message; }
                });
                if (scanErr != null) { DarkNotice(dlg, "检查宏占用失败", null, scanErr, "知道了", null, false); return; }
                if (uses.Count > 0)
                {
                    List<string> showUses = uses;
                    if (uses.Count > 8)
                    {
                        showUses = uses.GetRange(0, 8);
                        showUses.Add("… 共 " + uses.Count + " 处");
                    }
                    DarkNotice(dlg, "宏「" + tagName + "」正在使用中", showUses, "请先到对应配置的侧键重新绑定（解绑）后再删除。", "知道了", null, false);
                    SetStatus("宏「" + tagName + "」正在使用中，请先解绑", C.DANGER);
                    return;
                }
                if (!DarkNotice(dlg, "删除板载宏「" + tagName + "」？", null, "此操作不可恢复。", "删除", "取消", true)) return;
                int did = curId; string err = null;
                AsWorker(delegate
                {
                    try { using (INagaDevice d = OpenDev()) { d.MacroDelete(did); } }
                    catch (Exception ex) { err = ex.Message; }
                });
                if (err != null) { SetStatus("删除宏失败：" + err, C.DANGER); return; }
                MacroNames.Remove(did);
                PushNamesToDevice(true);
                dirty = false;
                SetStatus("已删除宏 " + (oldName.Length > 0 ? oldName + "（#" + did + "）" : "#" + did), C.ACCENT);
                reload(-1);
            };

            btnSave.Click += delegate
            {
                if (curIsReadOnly) return;
                for (int i = 0; i < steps.Count; i++)
                    if (steps[i].Kind == "raw") { MessageBox.Show(dlg, "宏里有无法识别的步骤，暂不支持保存"); return; }
                byte[] outData = MacroCodec.Encode(steps);
                if (outData.Length == 0) { MessageBox.Show(dlg, "还没有步骤，无法保存"); return; }
                string nm = (tbName.Text ?? "").Trim();
                string err = null; int savedId = curId;
                bool isNew = curIsNew;
                AsWorker(delegate
                {
                    try
                    {
                        using (INagaDevice d = OpenDev())
                        {
                            if (isNew) savedId = d.MacroWrite(outData);
                            else d.MacroWriteTo(savedId, outData);
                            byte[] back = d.MacroRead(savedId);
                            if (back.Length != outData.Length) throw new Exception("回读长度与写入不一致");
                            for (int i = 0; i < outData.Length; i++) if (back[i] != outData[i]) throw new Exception("回读内容与写入不一致");
                        }
                    }
                    catch (Exception ex) { err = ex.Message; }
                });
                if (err != null)
                {
                    SetStatus("保存宏失败：" + err, C.DANGER);
                    MessageBox.Show(dlg, "保存宏失败：" + err, "板载宏", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                MacroNames.Set(savedId, nm);
                bool synced = PushNamesToDevice(true);
                dirty = false;
                if (!synced) SetStatus("已保存宏 #" + savedId + "，但名称写入鼠标失败（仅存本地）", C.DANGER);
                else SetStatus("已保存宏 " + (nm.Length > 0 ? nm + "（#" + savedId + "）" : "#" + savedId) + "，" + outData.Length + " 字节" + (nm.Length > 0 ? "（名称已存板载）" : ""), C.ACCENT);
                reload(savedId);
            };

            btnCancel.Click += delegate { dlg.Close(); };
            btnCloseX.Click += delegate { dlg.Close(); };

            dlg.FormClosing += delegate(object s2, FormClosingEventArgs fe)
            {
                if (fe.CloseReason == CloseReason.UserClosing && dirty && steps.Count > 0)
                {
                    if (MessageBox.Show(dlg, "有未保存的改动，确定关闭？", "宏管理", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        fe.Cancel = true;
                }
            };

            dlg.Shown += delegate
            {
                try
                {
                    SetWindowTheme(mlb.Handle, "DarkMode_Explorer", null);
                    SetWindowTheme(slb.Handle, "DarkMode_Explorer", null);
                }
                catch (Exception) { }
            };
            reload(-1);
            dlg.ShowDialog(this);
            ReloadMapping();
        }
    }
}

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
        List<Preset> presets = new List<Preset>();
        Label lblBatt, lblSub, lblStatus;
        Label[] statVal = new Label[3];
        Panel[] statBox = new Panel[3];
        int[] curStages = new int[0];
        int curStageActive = 1;
        Color[] slotSwatch = new Color[6];
        bool[] slotSwatchSet = new bool[6];
        Panel[] presetCards;
        Label lblMapSlot;
        Panel dropProfile;
        int selIndex = 0;
        Button[] effBtns;
        MiniSlider sldBright;
        Label lblBrightVal;
        int selEffect = 0;
        SwatchBar swatchBar;
        bool lampOff = false;
        MiniSlider sldSpeed;
        Label lblSpeedTxt, lblSpeedVal;
        Label lblColorHint;
        System.Windows.Forms.Timer pollTimer;
        int lastPollAct = -1, actStable = 0;
        DateTime nextBtPoll = DateTime.MinValue;
        Color customColor = Color.White;
        List<Color> palette = new List<Color>(new Color[] { Color.White, Color.Red });
        System.Windows.Forms.Timer lightDebounce;
        bool suppressLightApply = false;
        Button[] mapBtns = new Button[12];
        Label[] cardBadge;
        int activeSlot = 0;
        int viewSlot = 1;

        public MainForm()
        {
            Text = "NagaLite";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }
            ClientSize = new Size(620, 726);
            BackColor = C.BG;
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            DoubleBuffered = true;
            ResizeRedraw = true;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9f);
            LoadPresets();
            BuildUI();
            pollTimer = new System.Windows.Forms.Timer();
            pollTimer.Interval = 1000;
            pollTimer.Tick += delegate { PollDevice(); };
            pollTimer.Start();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            RefreshState();
            PullNamesFromDevice();
            ActiveControl = null;
        }

        // ---------- 无系统边框：圆角 + 自绘边框 + 拖动 ----------
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        void DragWindow()
        {
            ReleaseCapture();
            SendMessage(Handle, 0xA1, 2, 0);
        }

        static GraphicsPath RoundPath(Rectangle r, int rad)
        {
            int d = rad * 2;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            using (GraphicsPath p = RoundPath(ClientRectangle, 12)) Region = new Region(p);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath p = RoundPath(new Rectangle(0, 0, Width - 1, Height - 1), 12))
            using (Pen pen = new Pen(C.BORDER, 1f))
                e.Graphics.DrawPath(pen, p);
        }

        void LoadPresets()
        {
            presets.Add(new Preset { Name = "白", Slot = 1, Effect = "static", Color = new int[] { 255, 255, 255 }, Led = new int[] { 255, 255, 255 }, Brightness = 10 });
            presets.Add(new Preset { Name = "红", Slot = 2, Effect = "static", Color = new int[] { 255, 0, 0 }, Led = new int[] { 255, 0, 0 }, Brightness = 20 });
            presets.Add(new Preset { Name = "绿", Slot = 3, Effect = "static", Color = new int[] { 128, 255, 0 }, Led = new int[] { 0, 255, 0 }, Brightness = 30 });
            presets.Add(new Preset { Name = "蓝", Slot = 4, Effect = "static", Color = new int[] { 0, 0, 255 }, Led = new int[] { 0, 0, 255 }, Brightness = 40 });
            presets.Add(new Preset { Name = "青", Slot = 5, Effect = "static", Color = new int[] { 1, 255, 255 }, Led = new int[] { 0, 255, 255 }, Brightness = 50 });
            presets.Sort(delegate(Preset a, Preset b) { return a.Slot.CompareTo(b.Slot); });
            LoadNames();
        }


        Label MkLbl(string text, float size, Color color, bool bold, int x, int y)
        {
            Label l = new Label();
            l.Text = text; l.AutoSize = true;
            l.ForeColor = color; l.BackColor = C.BG;
            l.Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
            l.Location = new Point(x, y);
            Controls.Add(l);
            return l;
        }

        void BuildUI()
        {
            Color cardFill = Color.FromArgb(0x12, 0x16, 0x1B);
            Color cardLine = Color.FromArgb(0x1F, 0x26, 0x2D);
            Color segBg = Color.FromArgb(0x1A, 0x20, 0x27);
            Color tileBg = Color.FromArgb(0x19, 0x1F, 0x26);
            Color tileHover = Color.FromArgb(0x22, 0x2B, 0x34);
            Color accentSoft = Color.FromArgb(0x1F, 0x40, 0x2D);

            // 顶栏
            Label title = MkLbl("NagaLite", 20f, C.FG, true, 24, 14);
            lblBatt = new Label(); lblBatt.AutoSize = false; lblBatt.Size = new Size(140, 26);
            lblBatt.Location = new Point(386, 22); lblBatt.TextAlign = ContentAlignment.MiddleRight;
            lblBatt.ForeColor = C.ACCENT; lblBatt.BackColor = C.BG; lblBatt.Font = new Font("Microsoft YaHei UI", 11f);
            lblBatt.Text = "—"; Controls.Add(lblBatt);
            lblSub = MkLbl("正在读取设备…", 9f, C.MUTED, false, 26, 56);
            Panel headerLine = new Panel(); headerLine.BackColor = cardLine;
            headerLine.Location = new Point(24, 84); headerLine.Size = new Size(572, 1); Controls.Add(headerLine);

            // 配置文件
            MkLbl("配置文件", 8.5f, C.MUTED, false, 24, 93);
            dropProfile = new Panel();
            dropProfile.Location = new Point(24, 112); dropProfile.Size = new Size(220, 32);
            dropProfile.BackColor = C.CARD; dropProfile.Cursor = Cursors.Hand;
            dropProfile.Font = new Font("Microsoft YaHei UI", 10f);
            dropProfile.Region = RoundRegion(new Rectangle(0, 0, 220, 32), 10);
            dropProfile.Paint += new PaintEventHandler(DrawDropProfile);
            dropProfile.MouseClick += delegate(object s1, MouseEventArgs me) { ShowProfilePopup(); };
            Controls.Add(dropProfile);

            Button btnMacroMgr = new TileButton(); btnMacroMgr.Text = "宏管理";
            btnMacroMgr.Location = new Point(508, 112); btnMacroMgr.Size = new Size(88, 32);
            btnMacroMgr.FlatStyle = FlatStyle.Flat; btnMacroMgr.FlatAppearance.BorderSize = 0;
            btnMacroMgr.BackColor = C.CARD; btnMacroMgr.ForeColor = C.FG; btnMacroMgr.Font = new Font("Microsoft YaHei UI", 9f);
            btnMacroMgr.Cursor = Cursors.Hand;
            btnMacroMgr.Region = RoundRegion(new Rectangle(0, 0, 88, 32), 10);
            btnMacroMgr.MouseEnter += delegate { btnMacroMgr.BackColor = C.HOVER; btnMacroMgr.ForeColor = C.ACCENT; };
            btnMacroMgr.MouseLeave += delegate { btnMacroMgr.BackColor = C.CARD; btnMacroMgr.ForeColor = C.FG; };
            btnMacroMgr.Click += delegate { ShowMacroManager(); };
            Controls.Add(btnMacroMgr);
            presetCards = new Panel[0]; cardBadge = new Label[0];

            // 状态卡片（可点击切换）：DPI / 回报率 / 休眠时长
            string[] names = new string[] { "DPI", "回报率", "休眠时长" };
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                Panel box = new Panel(); box.BackColor = cardFill;
                box.Location = new Point(24 + i * 190, 160); box.Size = new Size(182, 68);
                box.Region = RoundRegion(new Rectangle(0, 0, 182, 68), 12);
                box.Paint += StatPaint;
                box.Cursor = Cursors.Hand;
                box.Click += delegate { ShowStatPopup(idx); };
                Controls.Add(box);
                Label n = new Label(); n.Text = names[i]; n.AutoSize = true; n.ForeColor = C.MUTED; n.BackColor = cardFill;
                n.Font = new Font("Microsoft YaHei UI", 8.2f); n.Location = new Point(14, 10); n.Cursor = Cursors.Hand;
                n.Click += delegate { ShowStatPopup(idx); };
                box.Controls.Add(n);
                Label v = new Label(); v.AutoSize = false; v.Size = new Size(152, 28); v.Location = new Point(14, 30);
                v.ForeColor = C.FG; v.BackColor = cardFill; v.Font = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold);
                v.Text = "—"; v.Cursor = Cursors.Hand;
                v.Click += delegate { ShowStatPopup(idx); };
                box.Controls.Add(v);
                statVal[idx] = v;
                statBox[idx] = box;
            }

            // ---------- 灯光卡片 ----------
            Panel lightCard = new Panel();
            lightCard.BackColor = cardFill; lightCard.Location = new Point(24, 242); lightCard.Size = new Size(572, 186);
            lightCard.Region = RoundRegion(new Rectangle(0, 0, 572, 186), 14);
            lightCard.Paint += delegate(object s2, PaintEventArgs pe)
            {
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen pen = new Pen(cardLine, 1f))
                using (GraphicsPath gp = RoundPath(new Rectangle(0, 0, 571, 185), 14))
                    pe.Graphics.DrawPath(pen, gp);
            };
            Controls.Add(lightCard);

            Label lblLight = new Label(); lblLight.Text = "灯光"; lblLight.AutoSize = true;
            lblLight.ForeColor = C.FG; lblLight.BackColor = cardFill; lblLight.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            lblLight.Location = new Point(18, 13); lightCard.Controls.Add(lblLight);

            Panel effSeg = new Panel();
            effSeg.BackColor = segBg; effSeg.Location = new Point(18, 40); effSeg.Size = new Size(300, 32);
            effSeg.Region = RoundRegion(new Rectangle(0, 0, 300, 32), 10);
            lightCard.Controls.Add(effSeg);

            string[] effNames = new string[] { "静态", "响应", "呼吸", "光谱", "波浪" };
            effBtns = new Button[5];
            for (int i = 0; i < 5; i++)
            {
                int idx = i;
                Button eb = new TileButton();
                eb.Text = effNames[i]; eb.TextAlign = ContentAlignment.MiddleCenter;
                eb.Location = new Point(3 + i * 59, 2); eb.Size = new Size(56, 28);
                eb.FlatStyle = FlatStyle.Flat; eb.FlatAppearance.BorderSize = 0;
                eb.ForeColor = C.MUTED; eb.BackColor = segBg;
                eb.Font = new Font("Microsoft YaHei UI", 8.8f); eb.Cursor = Cursors.Hand;
                eb.Region = RoundRegion(new Rectangle(0, 0, 56, 28), 8);
                eb.Click += delegate { SetEffect(idx); };
                effSeg.Controls.Add(eb);
                effBtns[i] = eb;
            }
            suppressLightApply = true; SetEffect(0); suppressLightApply = false;

            Label lblColorTxt = new Label(); lblColorTxt.Text = "颜色"; lblColorTxt.AutoSize = false; lblColorTxt.Size = new Size(34, 24);
            lblColorTxt.TextAlign = ContentAlignment.MiddleLeft; lblColorTxt.Location = new Point(18, 86);
            lblColorTxt.ForeColor = C.MUTED; lblColorTxt.BackColor = cardFill; lblColorTxt.Font = new Font("Microsoft YaHei UI", 9f);
            lightCard.Controls.Add(lblColorTxt);

            swatchBar = new SwatchBar();
            swatchBar.BackColor = cardFill;
            swatchBar.Location = new Point(56, 84); swatchBar.Size = new Size(60, 26);
            swatchBar.Pick += delegate(int ic) { EditColor(ic); };
            lightCard.Controls.Add(swatchBar);

            lblColorHint = new Label(); lblColorHint.AutoSize = false; lblColorHint.Size = new Size(400, 22);
            lblColorHint.TextAlign = ContentAlignment.MiddleLeft; lblColorHint.Location = new Point(56, 86);
            lblColorHint.ForeColor = C.MUTED; lblColorHint.BackColor = cardFill; lblColorHint.Font = new Font("Microsoft YaHei UI", 9f);
            lightCard.Controls.Add(lblColorHint);

            Label lblBright = new Label();
            lblBright.Text = "亮度"; lblBright.AutoSize = false; lblBright.Size = new Size(34, 22);
            lblBright.TextAlign = ContentAlignment.MiddleLeft;
            lblBright.Location = new Point(18, 120);
            lblBright.ForeColor = C.MUTED; lblBright.BackColor = cardFill;
            lblBright.Font = new Font("Microsoft YaHei UI", 9f);
            lightCard.Controls.Add(lblBright);

            sldBright = new MiniSlider();
            sldBright.BackColor = cardFill;
            sldBright.Location = new Point(56, 120); sldBright.Size = new Size(340, 22);
            sldBright.Value = 33;
            sldBright.ValueChanged += delegate { lblBrightVal.Text = sldBright.Value + "%"; if (!suppressLightApply) RestartLightTimer(); };
            lightCard.Controls.Add(sldBright);

            lblBrightVal = new Label();
            lblBrightVal.Text = "33%"; lblBrightVal.AutoSize = false; lblBrightVal.Size = new Size(44, 22);
            lblBrightVal.TextAlign = ContentAlignment.MiddleRight;
            lblBrightVal.Location = new Point(402, 120);
            lblBrightVal.ForeColor = C.FG; lblBrightVal.BackColor = cardFill;
            lblBrightVal.Font = new Font("Microsoft YaHei UI", 9f);
            lightCard.Controls.Add(lblBrightVal);

            lblSpeedTxt = new Label(); lblSpeedTxt.Text = "速度"; lblSpeedTxt.AutoSize = false; lblSpeedTxt.Size = new Size(34, 22);
            lblSpeedTxt.TextAlign = ContentAlignment.MiddleLeft; lblSpeedTxt.Location = new Point(18, 152);
            lblSpeedTxt.ForeColor = C.FG; lblSpeedTxt.BackColor = cardFill; lblSpeedTxt.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            lightCard.Controls.Add(lblSpeedTxt);
            sldSpeed = new MiniSlider();
            sldSpeed.Max = 9; sldSpeed.Value = 0;
            sldSpeed.BackColor = cardFill;
            sldSpeed.Location = new Point(56, 152); sldSpeed.Size = new Size(340, 22);
            sldSpeed.ValueChanged += delegate { if (lblSpeedVal != null) lblSpeedVal.Text = (selEffect == 1 || selEffect == 4) ? sldSpeed.Value.ToString() : "-"; if (!suppressLightApply) RestartLightTimer(); };
            lightCard.Controls.Add(sldSpeed);
            lblSpeedVal = new Label(); lblSpeedVal.Text = "0"; lblSpeedVal.AutoSize = false; lblSpeedVal.Size = new Size(44, 22);
            lblSpeedVal.TextAlign = ContentAlignment.MiddleRight; lblSpeedVal.Location = new Point(402, 152);
            lblSpeedVal.ForeColor = C.ACCENT; lblSpeedVal.BackColor = cardFill; lblSpeedVal.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            lightCard.Controls.Add(lblSpeedVal);
            UpdateColorRow();

            // ---------- 按键映射卡片 ----------
            Panel mapCard = new Panel();
            mapCard.BackColor = cardFill; mapCard.Location = new Point(24, 442); mapCard.Size = new Size(572, 232);
            mapCard.Region = RoundRegion(new Rectangle(0, 0, 572, 232), 14);
            mapCard.Paint += delegate(object s2, PaintEventArgs pe)
            {
                pe.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (Pen pen = new Pen(cardLine, 1f))
                using (GraphicsPath gp = RoundPath(new Rectangle(0, 0, 571, 231), 14))
                    pe.Graphics.DrawPath(pen, gp);
            };
            Controls.Add(mapCard);

            Label lblMap = new Label(); lblMap.Text = "按键映射（板载配置）"; lblMap.AutoSize = true;
            lblMap.ForeColor = C.FG; lblMap.BackColor = cardFill; lblMap.Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            lblMap.Location = new Point(18, 14); mapCard.Controls.Add(lblMap);

            lblMapSlot = new Label();
            lblMapSlot.Text = "槽位 —"; lblMapSlot.AutoSize = false; lblMapSlot.Size = new Size(160, 22);
            lblMapSlot.TextAlign = ContentAlignment.MiddleRight;
            lblMapSlot.Location = new Point(394, 14);
            lblMapSlot.ForeColor = C.MUTED; lblMapSlot.BackColor = cardFill;
            lblMapSlot.Font = new Font("Microsoft YaHei UI", 8.5f);
            mapCard.Controls.Add(lblMapSlot);

            for (int i = 0; i < 12; i++)
            {
                int idx = i;
                Button b = new TileButton(); b.Text = (i + 1).ToString(); b.Tag = i;
                int col = i % 3, row = i / 3;
                b.Location = new Point(18 + col * 180, 46 + row * 44); b.Size = new Size(172, 40);
                b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 0;
                b.BackColor = tileBg; b.ForeColor = C.FG; b.Font = new Font("Microsoft YaHei UI", 9.2f);
                b.TextAlign = ContentAlignment.MiddleLeft; b.Padding = new Padding(10, 0, 0, 0);
                b.Cursor = Cursors.Hand;
                b.Region = RoundRegion(new Rectangle(0, 0, 172, 40), 8);
                b.MouseEnter += delegate { b.BackColor = tileHover; };
                b.MouseLeave += delegate { b.BackColor = tileBg; };
                b.Click += delegate { EditMapping(idx); };
                mapCard.Controls.Add(b);
                mapBtns[i] = b;
            }

            // 状态 + 刷新
            lblStatus = new Label(); lblStatus.AutoSize = false; lblStatus.Size = new Size(450, 22);
            lblStatus.Location = new Point(24, 692); lblStatus.ForeColor = C.MUTED; lblStatus.BackColor = C.BG;
            lblStatus.Font = new Font("Microsoft YaHei UI", 9f); lblStatus.Text = "";
            Controls.Add(lblStatus);

            Button btnRefresh = new TileButton(); btnRefresh.Text = "刷新状态";
            btnRefresh.Location = new Point(508, 688); btnRefresh.Size = new Size(88, 30);
            btnRefresh.FlatStyle = FlatStyle.Flat; btnRefresh.FlatAppearance.BorderSize = 0;
            btnRefresh.BackColor = C.CARD; btnRefresh.ForeColor = C.FG; btnRefresh.Font = new Font("Microsoft YaHei UI", 9f);
            btnRefresh.Cursor = Cursors.Hand;
            btnRefresh.Region = RoundRegion(new Rectangle(0, 0, 88, 30), 10);
            btnRefresh.MouseEnter += delegate { btnRefresh.BackColor = C.HOVER; btnRefresh.ForeColor = C.ACCENT; };
            btnRefresh.MouseLeave += delegate { btnRefresh.BackColor = C.CARD; btnRefresh.ForeColor = C.FG; };
            btnRefresh.Click += delegate { RefreshState(); };
            Controls.Add(btnRefresh);

            // ---------- 自绘标题栏：最小化/关闭 + 拖动 ----------
            Label btnAbout = new Label(); btnAbout.Text = "关于"; btnAbout.AutoSize = false; btnAbout.Size = new Size(40, 26);
            btnAbout.TextAlign = ContentAlignment.MiddleCenter;
            btnAbout.ForeColor = C.MUTED; btnAbout.BackColor = C.BG; btnAbout.Cursor = Cursors.Hand;
            btnAbout.Font = new Font("Microsoft YaHei UI", 8.5f);
            btnAbout.Location = new Point(498, 8);
            btnAbout.Click += delegate {
                string msg = "NagaLite v1.2\n\n雷蛇 Naga Pro 板载配置工具（非官方）\n\n作者：Lancc\nGitHub：https://github.com/LanccBy2016/NagaLite\n\n源码以 MIT 协议开源\n\n配置信息宏说明：\n配置名与宏名保存在鼠标板载的一条隐藏保留宏里，宏管理里显示为\n「配置信息」（只读），内容为逐字节编码的延时事件，程序不写任何本地文件。\n用 Synapse 等官方工具查看时可能看到一条全是\"延时\"的宏，\n请勿删除；删掉后名称会丢失（恢复默认名）。\n\n蓝牙模式说明：\n蓝牙通道固件不提供宏存储命令（实测 class 0x06 / 0x04 均返回不支持），\n仅支持按键映射（鼠标按键 / 键盘按键）、DPI、灯光、休眠、回报率、电量。\n蓝牙下无法管理板载宏、无法绑定宏，也读不到配置名称与宏名；\n已绑定宏的侧键在蓝牙模式下不会执行（绑定仍在，切回 2.4G / 有线恢复）。\n编辑宏、配置名称或绑定宏请使用有线 / 2.4G 连接。";
                MessageBox.Show(this, msg, "关于 NagaLite", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            btnAbout.MouseEnter += delegate { btnAbout.ForeColor = C.FG; };
            btnAbout.MouseLeave += delegate { btnAbout.ForeColor = C.MUTED; };
            Controls.Add(btnAbout);

            Label btnMin = new Label();
            btnMin.Text = "—"; btnMin.AutoSize = false; btnMin.Size = new Size(30, 26);
            btnMin.TextAlign = ContentAlignment.MiddleCenter;
            btnMin.ForeColor = C.MUTED; btnMin.BackColor = C.BG; btnMin.Cursor = Cursors.Hand;
            btnMin.Font = new Font("Microsoft YaHei UI", 9f);
            btnMin.Location = new Point(542, 8);
            btnMin.Click += delegate { WindowState = FormWindowState.Minimized; };
            btnMin.MouseEnter += delegate { btnMin.BackColor = C.CARD; btnMin.ForeColor = C.FG; };
            btnMin.MouseLeave += delegate { btnMin.BackColor = C.BG; btnMin.ForeColor = C.MUTED; };
            Controls.Add(btnMin);

            Label btnClose = new Label();
            btnClose.Text = "✕"; btnClose.AutoSize = false; btnClose.Size = new Size(30, 26);
            btnClose.TextAlign = ContentAlignment.MiddleCenter;
            btnClose.ForeColor = C.MUTED; btnClose.BackColor = C.BG; btnClose.Cursor = Cursors.Hand;
            btnClose.Font = new Font("Microsoft YaHei UI", 9f);
            btnClose.Location = new Point(574, 8);
            btnClose.Click += delegate { Close(); };
            btnClose.MouseEnter += delegate { btnClose.BackColor = Color.FromArgb(0xE8, 0x11, 0x23); btnClose.ForeColor = Color.White; };
            btnClose.MouseLeave += delegate { btnClose.BackColor = C.BG; btnClose.ForeColor = C.MUTED; };
            Controls.Add(btnClose);

            MouseEventHandler drag = delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left) DragWindow();
            };
            MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && e.Y < 84) DragWindow();
            };
            title.MouseDown += drag; lblSub.MouseDown += drag; lblBatt.MouseDown += drag;
        }

        void StatPaint(object s, PaintEventArgs e)
        {
            Panel p = (Panel)s;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen pen = new Pen(Color.FromArgb(0x1F, 0x26, 0x2D), 1f))
            using (GraphicsPath gp = RoundPath(new Rectangle(0, 0, p.Width - 1, p.Height - 1), 12))
                e.Graphics.DrawPath(pen, gp);
            // 右侧小箭头提示可点开
            using (Pen pen = new Pen(Color.FromArgb(0x49, 0x55, 0x62), 1.6f))
            {
                int cx = p.Width - 20, cy = p.Height / 2;
                e.Graphics.DrawLines(pen, new Point[] { new Point(cx - 3, cy - 5), new Point(cx + 2, cy), new Point(cx - 3, cy + 5) });
            }
        }

        void PresetPaint(object s, PaintEventArgs e)
        {
            Panel p = (Panel)s;
            Preset pr = (Preset)p.Tag;
            bool on = (pr.Slot == activeSlot);
            using (Pen pen = new Pen(on ? C.ACCENT : C.BORDER, on ? 2f : 1f))
                e.Graphics.DrawRectangle(pen, on ? 1 : 0, on ? 1 : 0, p.Width - (on ? 3 : 1), p.Height - (on ? 3 : 1));
        }

        void StyleFlat(Button b)
        {
            b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = C.BORDER; b.BackColor = C.CARD; b.ForeColor = C.FG;
            b.Cursor = Cursors.Hand;
        }

        void SetEffect(int idx)
        {
            selEffect = idx;
            for (int i = 0; i < effBtns.Length; i++)
            {
                bool on = (i == idx);
                effBtns[i].BackColor = on ? Color.FromArgb(0x1F, 0x40, 0x2D) : Color.FromArgb(0x1A, 0x20, 0x27);
                effBtns[i].ForeColor = on ? C.ACCENT : C.MUTED;
                effBtns[i].Font = new Font("Microsoft YaHei UI", 8.8f, on ? FontStyle.Bold : FontStyle.Regular);
            }
            UpdateColorRow();
            int[] defSpeeds = new int[] { 0, 1, 0, 0, 2, 0 };
            if (sldSpeed != null && idx >= 0 && idx < defSpeeds.Length)
            {
                bool sv = suppressLightApply; suppressLightApply = true; sldSpeed.Value = defSpeeds[idx]; suppressLightApply = sv;
            }
            if (!suppressLightApply) ApplyCustomLight();
        }

        void SetCardBg(Panel card, Color c)
        {
            card.BackColor = c;
            foreach (Control x in card.Controls) x.BackColor = c;
        }

        // ---------- 文案 ----------
        static string HexOf(int[] c) { return string.Format("#{0:x2}{1:x2}{2:x2}", c[0], c[1], c[2]); }
        Color SwatchColor(Preset p)
        {
            if (p.Led != null && p.Led.Length >= 3) return Color.FromArgb(p.Led[0], p.Led[1], p.Led[2]);
            if (p.Color != null && p.Color.Length >= 3) return Color.FromArgb(p.Color[0], p.Color[1], p.Color[2]);
            if (p.Effect == "spectrum") return C.ACCENT;
            return Color.FromArgb(0x6B, 0x77, 0x82);
        }
        static string Describe(Preset p)
        {
            if (p.Effect == "off") return "关灯";
            if (p.Effect == "spectrum") return "彩虹循环 · " + p.Brightness + "%";
            if (p.Effect == "static") return "静态 " + HexOf(p.Color) + " · " + p.Brightness + "%";
            if (p.Effect == "breath") return "呼吸 " + HexOf(p.Color) + " · " + p.Brightness + "%";
            return p.Effect + " · " + p.Brightness + "%";
        }

        // ---------- 设备操作（每次都新开，免状态残留） ----------
        void RestoreMappings()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string flag = Path.Combine(baseDir, "restore_map.flag");
            if (!File.Exists(flag)) return;
            string log = "";
            try
            {
                using (INagaDevice d = OpenDev())
                {
                    byte[][] fns = new byte[12][];
                    for (int i = 0; i < 12; i++) fns[i] = d.GetButton(3, (byte)(0x40 + i));
                    for (int s2 = 1; s2 <= 5; s2++)
                    {
                        for (int i = 0; i < 12; i++)
                        {
                            if (fns[i] != null && fns[i].Length > 0)
                                d.SetButton(s2, (byte)(0x40 + i), fns[i]);
                        }
                        log += "slot" + s2 + " ok; ";
                    }
                }
            }
            catch (Exception ex) { log += "ERR " + ex.Message; }
            try { File.Delete(flag); } catch (Exception) { }
        }

        void ApplyReset2()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string flag = Path.Combine(baseDir, "reset2.flag");
            if (!File.Exists(flag)) return;
            string log = "";
            int[] xs = new int[] { 1200, 1400, 1600, 1800, 2000 };
            try
            {
                using (INagaDevice d = OpenDev())
                {
                    int orig = d.ActiveProfile();
                    for (int s2 = 1; s2 <= 5; s2++)
                    {
                        try { d.SetActiveProfile(s2); } catch (Exception) { }
                        try { d.SetDpiStages(1, xs); log += "s" + s2 + " dpi ok; "; } catch (Exception ex) { log += "s" + s2 + " dpi ERR " + ex.Message + "; "; }
                        try { d.SetPollRate(500); log += "poll500 ok; "; } catch (Exception ex) { log += "poll ERR " + ex.Message + "; "; }
                        try { d.WriteLightingToSlot(s2, "off", new int[] { 255, 255, 255 }, 0, 0); log += "s" + s2 + " light ok; "; } catch (Exception ex) { log += "s" + s2 + " light ERR " + ex.Message + "; "; }
                    }
                    try { d.SetActiveProfile(orig); } catch (Exception) { }
                }
            }
            catch (Exception ex) { log += "ERR " + ex.Message; }
            try { File.Delete(flag); } catch (Exception) { }
        }

        void DiagRun()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string flag = Path.Combine(baseDir, "diag.flag");
            if (!File.Exists(flag)) return;
            string NL = System.Environment.NewLine;
            string log = "";
            try
            {
                using (INagaDevice d = OpenDev())
                {
                    log += "conn=" + d.ConnName + NL;
                    log += "active0=" + d.ActiveProfile() + NL;
                    if (File.Exists(Path.Combine(baseDir, "vs2.flag")))
                    {
                        int[][] cols = new int[][] { new int[] { 255, 0, 0 }, new int[] { 0, 255, 0 }, new int[] { 0, 0, 255 }, new int[] { 255, 255, 0 }, new int[] { 0, 255, 255 } };
                        HidDevice hd = d as HidDevice;
                        if (hd != null)
                        {
                            for (int s3 = 1; s3 <= 5; s3++)
                            {
                                d.SetActiveProfile(s3);
                                hd.SetStaticVs(2, 5, cols[s3 - 1][0], cols[s3 - 1][1], cols[s3 - 1][2]);
                                hd.SetStaticVs(2, 4, cols[s3 - 1][0], cols[s3 - 1][1], cols[s3 - 1][2]);
                                hd.SetStaticVs(2, 1, cols[s3 - 1][0], cols[s3 - 1][1], cols[s3 - 1][2]);
                            }
                            log += "vs2 written" + NL;
                        }
                    }
                    for (int s2 = 1; s2 <= 5; s2++)
                    {
                        d.SetActiveProfile(s2);
                        int a = d.ActiveProfile();
                        byte[] fn = d.GetButton(s2, 0x40);
                        int sa; int[] st = d.DpiStages(out sa);
                        int[] dpi = d.Dpi(); int poll = d.PollRate();
                        int le, lr, lb; int[] lc;
                        bool lok = d.ReadSlotLight(s2, out le, out lr, out lc, out lb);
                        log += " light=" + (lok ? ("eff" + le + " col[" + string.Join(",", Array.ConvertAll(lc, x => x.ToString())) + "] b" + lb + " r" + lr) : "FAIL") + NL;
                        log += "set" + s2 + "->active=" + a + " fn40=" + (fn == null ? "null" : BitConverter.ToString(fn)) + " stages=[" + string.Join(",", Array.ConvertAll(st, x => x.ToString())) + "] act=" + sa + " dpi=" + dpi[0] + " poll=" + poll + NL;
                    }
                }
            }
            catch (Exception ex) { log += "ERR " + ex.Message + NL; }
            try { File.Delete(flag); } catch (Exception) { }
        }

        void FixSlot5()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string flag = Path.Combine(baseDir, "fix5.flag");
            if (!File.Exists(flag)) return;
            string log = "";
            try
            {
                using (INagaDevice d = OpenDev())
                {
                    d.WriteLightingToSlot(5, "static", new int[] { 0, 255, 255 }, 50, 0);
                    log += "slot5 written; ";
                }
            }
            catch (Exception ex) { log += "ERR " + ex.Message; }
            try { File.Delete(flag); } catch (Exception) { }
        }

        INagaDevice OpenDev()
        {
            HidDevice d = HidDevice.Find();
            if (d != null) return d;
            string err;
            BleNagaDevice b = BleNagaDevice.TryOpen(out err);
            if (b != null) return b;
            throw new Exception("未找到 Naga Pro（有线 0x008F / 2.4G 0x0090 / 蓝牙 0x0092）" + (string.IsNullOrEmpty(err) ? "" : "：" + err));
        }

        void SetStatus(string s, Color c) { lblStatus.Text = s; lblStatus.ForeColor = c; }

        // WinForms 的 UI 线程是 STA 且带同步上下文，WinRT 的 BLE 通知回调会被排回该线程；
        // 这里又是同步等待响应，所以在 UI 线程直接等会死等。设备操作一律放到后台线程做。
        static void AsWorker(Action work)
        {
            Exception err = null;
            Thread t = new Thread(delegate()
            {
                try { work(); } catch (Exception ex) { err = ex; }
            });
            t.IsBackground = true;
            t.Start();
            t.Join();
            if (err != null) throw err;
        }

        static bool _sync5done = false;
        void SyncMap5()
        {
            if (_sync5done) return; _sync5done = true;
            string flag = Path.Combine(Path.GetTempPath(), "naga_sync5.flag");
            if (!File.Exists(flag)) return;
            try
            {
                using (INagaDevice d = OpenDev())
                {
                    for (int i = 0; i < 12; i++)
                    {
                        byte[] f = d.GetButton(1, (byte)(0x40 + i));
                        d.SetButton(5, (byte)(0x40 + i), f);
                    }
                }
            }
            catch (Exception) { }
            try { File.Delete(flag); } catch (Exception) { }
        }

        void RefreshState()
        {
            SyncMap5();
            AsWorker(delegate { RefreshStateCore(); });
        }

        void RefreshStateCore()
        {
            try
            {
                using (INagaDevice d = OpenDev())
                {
                    int act = d.ActiveProfile();
                    int[] ids = d.ProfileIds();
                    int[] dpi = d.Dpi();
                    int sa; int[] stages = d.DpiStages(out sa);
                    int poll = d.PollRate();
                    int idle = d.IdleSeconds();
                    bool chg; int batt = d.Battery(out chg);

                    activeSlot = act;
                    lblSub.Text = "Razer Naga Pro · " + d.ConnName + " · 电量 " + batt + "%" + (chg ? " ⚡" : "");
                    lblBatt.Visible = false;
                    curStages = stages ?? new int[0];
                    curStageActive = sa < 1 ? 1 : sa;
                    statVal[0].Text = dpi[0] + " · 第" + sa + "档";
                    statVal[1].Text = poll + " Hz";
                    statVal[2].Text = idle + " 秒";

                    viewSlot = act;
                    lblMapSlot.Text = "槽位 " + act + " / " + ids.Length;

                    ReloadMapping(d);
                    UpdateBadges();
                    int efe, rt; int[] cols; int br;
                    if (d.ReadSlotLight(act, out efe, out rt, out cols, out br))
                    {
                        suppressLightApply = true;
                        SetByCode(efe);
                        if (cols.Length >= 3) palette[0] = Color.FromArgb(cols[0], cols[1], cols[2]);
                        if (cols.Length >= 6) { while (palette.Count < 2) palette.Add(palette[0]); palette[1] = Color.FromArgb(cols[3], cols[4], cols[5]); }
                        while (palette.Count < 2) palette.Add(palette[0]);
                        sldBright.Value = br; lblBrightVal.Text = br + "%";
                        sldSpeed.Value = Math.Max(0, Math.Min(9, rt)); lblSpeedVal.Text = sldSpeed.Value.ToString();
                        UpdateColorRow();
                        suppressLightApply = false;
                    }
                    else
                    {
                        int rb;
                        if (d.TryReadBrightness(act, out rb)) { sldBright.Value = rb; lblBrightVal.Text = rb + "%"; }
                    }
                    SetStatus("状态已刷新", C.MUTED);
                }
            }
            catch (Exception ex) { SetStatus("读取失败：" + ex.Message, C.DANGER); }
        }
    }
}

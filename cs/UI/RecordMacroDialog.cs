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
    // ======================= 录制宏对话框（低级键鼠钩子，不写任何文件） =======================
    class RecordMacroDialog : Form
    {
        public byte[] Result;
        List<MacroCodec.Step> steps = new List<MacroCodec.Step>();
        bool recording = false;
        int lastMask = 0;
        int lastTick = 0;
        int accumDx = 0, accumDy = 0;
        int lastMoveX = -1, lastMoveY = -1;
        int lastMoveFlush = 0;
        CheckBox cbMove;
        IntPtr hKeyHook = IntPtr.Zero, hMouseHook = IntPtr.Zero;

        delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string lpModuleName);

        [StructLayout(LayoutKind.Sequential)] struct KBDLLHOOKSTRUCT { public uint vkCode; public uint scanCode; public uint flags; public uint time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public int x; public int y; public uint mouseData; public uint flags; public uint time; public IntPtr dwExtraInfo; }

        HookProc keyProc, mouseProc;
        ListBox lb;
        Label lblState;
        Button btnRec, btnClear, btnOk, btnCancel;

        public RecordMacroDialog()
        {
            Text = "录制宏";
            ClientSize = new Size(420, 392);
            BackColor = C.BG; ForeColor = C.FG;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Microsoft YaHei UI", 9f);

            Label ttl = new Label(); ttl.Text = "录制宏"; ttl.AutoSize = true;
            ttl.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold); ttl.ForeColor = C.FG; ttl.BackColor = C.BG;
            ttl.Location = new Point(20, 16); Controls.Add(ttl);
            Label sub = new Label(); sub.Text = "录键盘/鼠标按键和滚轮，按 Esc 结束录制；宏存鼠标板载，不写文件";
            sub.AutoSize = false; sub.Size = new Size(384, 20);
            sub.Font = new Font("Microsoft YaHei UI", 8.5f); sub.ForeColor = C.MUTED; sub.BackColor = C.BG;
            sub.Location = new Point(21, 46); Controls.Add(sub);

            lblState = new Label(); lblState.AutoSize = false; lblState.Size = new Size(380, 22);
            lblState.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            lblState.ForeColor = C.MUTED; lblState.BackColor = C.BG;
            lblState.Location = new Point(20, 72); Controls.Add(lblState);
            cbMove = new CheckBox(); cbMove.Text = "录制鼠标移动"; cbMove.AutoSize = false; cbMove.Size = new Size(110, 22);
            cbMove.ForeColor = C.MUTED; cbMove.BackColor = C.BG; cbMove.Font = new Font("Microsoft YaHei UI", 8.5f);
            cbMove.Location = new Point(290, 68); Controls.Add(cbMove);

            lb = new ListBox();
            lb.BorderStyle = BorderStyle.None;
            lb.BackColor = Color.FromArgb(0x14, 0x18, 0x1D); lb.ForeColor = C.FG;
            lb.DrawMode = DrawMode.OwnerDrawFixed; lb.ItemHeight = 24;
            lb.Font = new Font("Microsoft YaHei UI", 9.5f);
            lb.Location = new Point(20, 102); lb.Size = new Size(378, 224);
            lb.DrawItem += new DrawItemEventHandler(DrawStep);
            Controls.Add(lb);

            btnRec = new FocusFreeButton(); btnRec.Text = "开始录制"; btnRec.Location = new Point(20, 344); btnRec.Size = new Size(104, 30);
            btnRec.FlatStyle = FlatStyle.Flat; btnRec.FlatAppearance.BorderSize = 0;
            btnRec.BackColor = C.ACCENT; btnRec.ForeColor = Color.FromArgb(0x10, 0x14, 0x18);
            btnRec.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold); btnRec.Cursor = Cursors.Hand;
            btnRec.Click += delegate { if (recording) StopRecording(); else StartRecording(); };
            btnClear = new FocusFreeButton(); btnClear.Text = "清空"; btnClear.Location = new Point(132, 344); btnClear.Size = new Size(66, 30);
            StyleFlat(btnClear); btnClear.Click += delegate { steps.Clear(); lb.Items.Clear(); btnOk.Enabled = false; UpdateState(); };
            btnOk = new FocusFreeButton(); btnOk.Text = "保存"; btnOk.Location = new Point(248, 344); btnOk.Size = new Size(70, 30);
            btnOk.FlatStyle = FlatStyle.Flat; btnOk.FlatAppearance.BorderSize = 0;
            btnOk.BackColor = C.ACCENT; btnOk.ForeColor = Color.FromArgb(0x10, 0x14, 0x18);
            btnOk.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold); btnOk.Cursor = Cursors.Hand;
            btnOk.Enabled = false;
            btnOk.Click += delegate
            {
                if (recording) StopRecording();
                if (steps.Count == 0) return;
                byte[] d = MacroCodec.Encode(steps);
                if (d.Length == 0) { MessageBox.Show("没有可保存的内容"); return; }
                Result = d; DialogResult = DialogResult.OK; Close();
            };
            btnCancel = new FocusFreeButton(); btnCancel.Text = "取消"; btnCancel.Location = new Point(326, 344); btnCancel.Size = new Size(72, 30);
            StyleFlat(btnCancel); btnCancel.Click += delegate { if (recording) StopRecording(); DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(btnRec); Controls.Add(btnClear); Controls.Add(btnOk); Controls.Add(btnCancel);

            UpdateState();
        }

        static void StyleFlat(Button b)
        {
            b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = C.BORDER; b.BackColor = C.CARD; b.ForeColor = C.FG; b.Cursor = Cursors.Hand;
        }

        void DrawStep(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (SolidBrush b = new SolidBrush(sel ? C.HOVER : lb.BackColor)) e.Graphics.FillRectangle(b, e.Bounds);
            using (SolidBrush tb = new SolidBrush(C.FG))
                e.Graphics.DrawString(lb.Items[e.Index].ToString(), e.Font, tb, e.Bounds.Left + 8, e.Bounds.Top + 3);
        }

        void UpdateState()
        {
            if (recording) { lblState.Text = "● 录制中… 按 Esc 结束"; lblState.ForeColor = C.DANGER; }
            else if (steps.Count > 0)
            {
                byte[] d = MacroCodec.Encode(steps);
                lblState.Text = "已录 " + steps.Count + " 步 · " + d.Length + " 字节";
                lblState.ForeColor = C.ACCENT;
            }
            else { lblState.Text = "点「开始录制」，按 Esc 结束"; lblState.ForeColor = C.MUTED; }
        }

        void Unhook()
        {
            if (hKeyHook != IntPtr.Zero) { UnhookWindowsHookEx(hKeyHook); hKeyHook = IntPtr.Zero; }
            if (hMouseHook != IntPtr.Zero) { UnhookWindowsHookEx(hMouseHook); hMouseHook = IntPtr.Zero; }
        }

        void StartRecording()
        {
            Unhook();
            steps.Clear(); lb.Items.Clear(); lastMask = 0;
            accumDx = 0; accumDy = 0; lastMoveX = -1; lastMoveY = -1; lastMoveFlush = Environment.TickCount;
            recording = true; lastTick = Environment.TickCount;
            keyProc = KeyHook; mouseProc = MouseHook;
            IntPtr mod = GetModuleHandle(null);
            hKeyHook = SetWindowsHookEx(13, keyProc, mod, 0);
            hMouseHook = SetWindowsHookEx(14, mouseProc, mod, 0);
            if (hKeyHook == IntPtr.Zero)
            {
                recording = false; Unhook();
                MessageBox.Show("键盘钩子安装失败，无法录制");
                UpdateState(); return;
            }
            btnRec.Text = "停止录制";
            btnClear.Enabled = false; btnOk.Enabled = false;
            UpdateState();
        }

        void StopRecording()
        {
            recording = false; Unhook();
            btnRec.Text = "开始录制";
            btnClear.Enabled = true; btnOk.Enabled = steps.Count > 0;
            UpdateState();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            recording = false; Unhook();
            base.OnFormClosing(e);
        }

        void AddEvent(string kind, int a, int b, string text)
        {
            int now = Environment.TickCount;
            if (steps.Count > 0)
            {
                int dt = unchecked(now - lastTick);
                if (dt >= 2)
                {
                    if (dt > 60000) dt = 60000;
                    steps.Add(new MacroCodec.Step { Kind = "delay", A = dt, Text = "延时 " + dt + " ms" });
                }
            }
            lastTick = now;
            steps.Add(new MacroCodec.Step { Kind = kind, A = a, B = b, Text = text });
            lb.Items.Add(steps.Count + "   " + text);
            lb.TopIndex = Math.Max(0, lb.Items.Count - 1);
            UpdateState();
        }

        IntPtr KeyHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && recording)
            {
                KBDLLHOOKSTRUCT k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                int msg = wParam.ToInt32();
                bool down = (msg == 0x100 || msg == 0x104), up = (msg == 0x101 || msg == 0x105);
                if ((k.flags & 0x10) == 0 && (down || up))
                {
                    if (k.vkCode == 0x1B && down) { StopRecording(); return (IntPtr)1; }
                    int usage = KeyUtil.UsageFromVk((int)k.vkCode);
                    if (usage > 0)
                    {
                        if (down) AddEvent("keydown", usage, 0, "按下 " + KeyUtil.NameOf(usage));
                        else AddEvent("keyup", usage, 0, "抬起 " + KeyUtil.NameOf(usage));
                        return (IntPtr)1;
                    }
                }
            }
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }

        IntPtr MouseHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && recording)
            {
                MSLLHOOKSTRUCT m = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                int msg0 = wParam.ToInt32();
                if (msg0 == 0x200)
                {
                    if (cbMove.Checked)
                    {
                        if (lastMoveX >= 0) { accumDx += m.x - lastMoveX; accumDy += m.y - lastMoveY; }
                        lastMoveX = m.x; lastMoveY = m.y;
                        int nowT = Environment.TickCount;
                        if (Math.Abs(accumDx) + Math.Abs(accumDy) >= 12 || (nowT - lastMoveFlush) >= 120)
                        {
                            if (accumDx != 0 || accumDy != 0)
                            {
                                AddEvent("move", accumDx, accumDy, "移动光标 " + accumDx + ", " + accumDy);
                                accumDx = 0; accumDy = 0;
                            }
                            lastMoveFlush = nowT;
                        }
                    }
                    return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
                }
                if ((m.flags & 0x01) == 0)
                {
                    int msg = wParam.ToInt32();
                    int bit = 0; bool isDown = false;
                    if (msg == 0x201) { bit = 1; isDown = true; } else if (msg == 0x202) { bit = 1; }
                    else if (msg == 0x204) { bit = 2; isDown = true; } else if (msg == 0x205) { bit = 2; }
                    else if (msg == 0x207) { bit = 3; isDown = true; } else if (msg == 0x208) { bit = 3; }
                    else if (msg == 0x20B || msg == 0x20C)
                    {
                        int xb = (int)((m.mouseData >> 16) & 0xFFFF);
                        bit = (xb == 2) ? 5 : 4; isDown = (msg == 0x20B);
                    }
                    if (bit > 0)
                    {
                        int nm = lastMask;
                        if (isDown) nm |= 1 << (bit - 1); else nm &= ~(1 << (bit - 1));
                        if (nm != lastMask)
                        {
                            string txt = MacroCodec.ButtonText(lastMask, nm);
                            lastMask = nm;
                            AddEvent("buttons", nm, 0, txt);
                        }
                        return (IntPtr)1;
                    }
                    if (msg == 0x20A)
                    {
                        int delta = (short)((m.mouseData >> 16) & 0xFFFF);
                        if (delta != 0) AddEvent("wheel", delta > 0 ? 1 : -1, 0, "滚轮" + (delta > 0 ? "向上" : "向下"));
                        return (IntPtr)1;
                    }
                }
            }
            return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
        }
    }
}

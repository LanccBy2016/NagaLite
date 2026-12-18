using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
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
    // ======================= 预设 =======================
    class Preset
    {
        public string Name = "";
        public int Slot = 1;
        public string Effect = "static";
        public int[] Color = new int[] { 255, 255, 255 };
        public int[] Led = null;
        public int Brightness = 100;
    }

    // ======================= 设备统一接口 =======================
    interface INagaDevice : IDisposable
    {
        string ConnName { get; }
        int ActiveProfile();
        int[] ProfileIds();
        void SetActiveProfile(int id);
        int[] Dpi();
        int[] DpiStages(out int active);
        int PollRate();
        int IdleSeconds();
        int Battery(out bool charging);
        byte[] GetButton(int profile, byte btn);
        void SetButton(int profile, byte btn, byte[] fn);
        void ApplyLighting(string effect, int[] color, int brightness);
        void SetDpi(int x, int y);
        void SetPollRate(int hz);
        void SetSleepSeconds(int sec);
        void WriteLightingToSlot(int slot, string effect, int[] color, int brightness, int rate);
        bool ReadSlotLight(int slot, out int effectCode, out int rate, out int[] colors, out int brightness);
        bool TryReadBrightness(int slot, out int percent);
        bool TryGetSlotLightColor(int slot, out Color col);
        void SetDpiStages(int active, int[] xs);
        bool MacroSupported { get; }
        int[] MacroStorage();
        int[] MacroIds();
        int MacroDataSize(int id);
        byte[] MacroRead(int id);
        int MacroWrite(byte[] data);
        void MacroWriteTo(int id, byte[] data);
        void MacroDelete(int id);
    }

    // ======================= HID 枚举/收发 =======================
    class HidDevice : INagaDevice
    {
        const uint GENERIC_READ = 0x80000000;
        const uint GENERIC_WRITE = 0x40000000;
        const uint FILE_SHARE_READ = 1;
        const uint FILE_SHARE_WRITE = 2;
        const uint OPEN_EXISTING = 3;
        const int DIGCF_PRESENT = 0x02;
        const int DIGCF_DEVICEINTERFACE = 0x10;
        static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetAttributes(IntPtr h, out HIDD_ATTRIBUTES a);
        [DllImport("hid.dll")] static extern bool HidD_SetFeature(IntPtr h, byte[] buf, int len);
        [DllImport("hid.dll")] static extern bool HidD_GetFeature(IntPtr h, byte[] buf, int len);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr h, int flags);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr info, ref Guid g, int idx, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int detailSize, out int needed, IntPtr info);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFileW(string p, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        IntPtr _h = INVALID_HANDLE_VALUE;
        public int Pid;

        static IntPtr TryOpen(string path)
        {
            IntPtr h = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (h == INVALID_HANDLE_VALUE) h = CreateFileW(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            return h;
        }

        public static HidDevice Find()
        {
            Guid guid; HidD_GetHidGuid(out guid);
            IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == INVALID_HANDLE_VALUE) return null;
            try
            {
                for (int i = 0; ; i++)
                {
                    SP_DEVICE_INTERFACE_DATA did = new SP_DEVICE_INTERFACE_DATA();
                    did.cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA));
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref did)) break;
                    int need = 0;
                    SetupDiGetDeviceInterfaceDetail(set, ref did, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need <= 0) continue;
                    IntPtr buf = Marshal.AllocHGlobal(need);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        int got;
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref did, buf, need, out got, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4));
                        if (string.IsNullOrEmpty(path)) continue;
                        IntPtr h = TryOpen(path);
                        if (h == INVALID_HANDLE_VALUE) continue;
                        HIDD_ATTRIBUTES at = new HIDD_ATTRIBUTES();
                        at.Size = Marshal.SizeOf(typeof(HIDD_ATTRIBUTES));
                        bool ok = HidD_GetAttributes(h, out at);
                        if (!ok || at.VendorID != 0x1532 || (at.ProductID != 0x008F && at.ProductID != 0x0090))
                        {
                            CloseHandle(h); continue;
                        }
                        HidDevice d = new HidDevice(); d._h = h; d.Pid = at.ProductID;
                        // 试一下是不是控制口
                        try { d.ActiveProfile(); return d; }
                        catch { d.Dispose(); }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return null;
        }

        public bool SetFeature(byte[] buf) { return HidD_SetFeature(_h, buf, buf.Length); }
        public bool GetFeature(byte[] buf) { return HidD_GetFeature(_h, buf, buf.Length); }

        // ---------- Razer 90 字节协议 ----------
        public byte[] Cmd(byte cls, byte id, int size, byte[] args, bool wantReply)
        {
            byte[] rep = new byte[90];
            rep[1] = 0x1F;                 // transaction id
            rep[5] = (byte)size;
            rep[6] = cls; rep[7] = id;
            if (args != null) Array.Copy(args, 0, rep, 8, Math.Min(args.Length, 80));
            byte crc = 0; for (int i = 2; i < 88; i++) crc ^= rep[i];
            rep[88] = crc;
            byte[] buf = new byte[91];
            Array.Copy(rep, 0, buf, 1, 90);
            if (!SetFeature(buf)) throw new Exception("HidD_SetFeature 失败");
            Thread.Sleep(4);
            if (!wantReply) return null;
            byte[] inb = new byte[91];
            if (!GetFeature(inb)) throw new Exception("HidD_GetFeature 失败");
            if (inb[7] != cls || inb[8] != id)
            {
                Thread.Sleep(6);
                if (!GetFeature(inb)) throw new Exception("HidD_GetFeature 失败");
            }
            byte status = inb[1];
            if (status != 0x02 && status != 0x01)
                throw new Exception("设备返回状态 0x" + status.ToString("x2") + "（class " + cls.ToString("x2") + " id " + id.ToString("x2") + "）");
            byte[] a = new byte[80];
            Array.Copy(inb, 9, a, 0, 80);
            return a;
        }

        // ---------- 板载配置 ----------
        public int ActiveProfile() { return Cmd(0x05, 0x84, 1, null, true)[0]; }
        public int[] ProfileIds()
        {
            int cnt = Cmd(0x05, 0x80, 1, null, true)[0];
            byte[] l = Cmd(0x05, 0x81, 0x50, null, true);
            int n = Math.Min(cnt, 10);
            int[] ids = new int[n];
            for (int i = 0; i < n; i++) ids[i] = l[1 + i];
            return ids;
        }
        public void SetActiveProfile(int id) { Cmd(0x05, 0x04, 1, new byte[] { (byte)id }, false); }

        public int[] Dpi() { byte[] a = Cmd(0x04, 0x85, 7, new byte[] { (byte)ActiveProfile() }, true); return new int[] { a[1] * 256 + a[2], a[3] * 256 + a[4] }; }
        public int[] DpiStages(out int active)
        {
            byte[] a = Cmd(0x04, 0x86, 0x26, new byte[] { (byte)ActiveProfile() }, true);
            active = a[1];
            int n = Math.Min((int)a[2], 8);
            int[] st = new int[n];
            for (int i = 0; i < n; i++) st[i] = a[3 + i * 7 + 1] * 256 + a[3 + i * 7 + 2];
            return st;
        }
        public int PollRate()
        {
            byte c = Cmd(0x00, 0x85, 1, null, true)[0];
            if (c == 1) return 1000; if (c == 2) return 500; if (c == 4) return 250; if (c == 8) return 125;
            return c;
        }
        public int IdleSeconds() { byte[] a = Cmd(0x07, 0x83, 2, null, true); return a[0] * 256 + a[1]; }
        public int Battery(out bool charging)
        {
            byte[] a = Cmd(0x07, 0x80, 2, null, true);
            byte[] c = Cmd(0x07, 0x84, 2, null, true);
            charging = c[1] != 0;
            return (int)Math.Round(a[1] / 255.0 * 100.0);
        }

        public byte[] GetButton(int profile, byte btn)
        {
            byte[] a = Cmd(0x02, 0x8C, 0x0A, new byte[] { (byte)profile, btn, 0 }, true);
            byte[] f = new byte[7];
            Array.Copy(a, 3, f, 0, 7);
            return f;
        }
        public void SetButton(int profile, byte btn, byte[] fn)
        {
            byte[] args = new byte[10];
            args[0] = (byte)profile; args[1] = btn; args[2] = 0;
            Array.Copy(fn, 0, args, 3, 7);
            Cmd(0x02, 0x0C, 0x0A, args, true);
        }

        // ---------- 板载宏（class 0x06，实测 Naga Pro 2.4G / 有线可用；Naga Pro 不保存宏名） ----------
        static int BE32(byte[] a, int off) { return (a[off] << 24) | (a[off + 1] << 16) | (a[off + 2] << 8) | a[off + 3]; }

        byte[] SendRaw(byte cls, byte id, int size, byte[] args, out byte status)
        {
            byte[] rep = new byte[90];
            rep[1] = 0x1F; rep[5] = (byte)size; rep[6] = cls; rep[7] = id;
            if (args != null) Array.Copy(args, 0, rep, 8, Math.Min(args.Length, 80));
            byte crc = 0; for (int i = 2; i < 88; i++) crc ^= rep[i];
            rep[88] = crc;
            byte[] buf = new byte[91];
            Array.Copy(rep, 0, buf, 1, 90);
            byte[] inb = new byte[91];
            // 应答必须命令号匹配才算本次结果；否则可能是上一条/轮询命令的残留应答（会导致偶发读空、读到旧值）
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!SetFeature(buf)) throw new Exception("HidD_SetFeature 失败");
                int t0 = Environment.TickCount;
                while (Environment.TickCount - t0 < 180)
                {
                    Thread.Sleep(4);
                    if (!GetFeature(inb)) throw new Exception("HidD_GetFeature 失败");
                    if (inb[7] == cls && inb[8] == id)
                    {
                        status = inb[1];
                        byte[] a = new byte[80];
                        Array.Copy(inb, 9, a, 0, 80);
                        return a;
                    }
                }
                Thread.Sleep(15);
            }
            throw new Exception("设备应答超时（命令 " + cls.ToString("x2") + ":" + id.ToString("x2") + "）");
        }

        byte[] MacroCmd(byte cmd, int size, byte[] args)
        {
            // 设备偶尔回 0x01（忙），重试；
            // 实测 06:09（写数据块）固定回 0x01 但数据已写入（靠随后回读逐字节校验），直接当成功
            for (int t = 0; t < 15; t++)
            {
                byte st; byte[] a = SendRaw(0x06, cmd, size, args, out st);
                if (st == 0x02) return a;
                if (cmd == 0x09 && st == 0x01) return a;
                if (st == 0x01) { Thread.Sleep(60); continue; }
                throw new Exception("宏命令失败（设备返回 0x" + st.ToString("x2") + "）");
            }
            throw new Exception("宏命令超时：设备一直忙");
        }

        public bool MacroSupported { get { return true; } }

        public int[] MacroStorage()
        {
            byte[] a = MacroCmd(0x8E, 0x0E, null);
            return new int[] { (a[0] << 8) | a[1], BE32(a, 2), BE32(a, 6), BE32(a, 10) };
        }

        public int[] MacroIds()
        {
            byte[] a = MacroCmd(0x80, 0x02, null);
            int n = (a[0] << 8) | a[1];
            if (n <= 0) return new int[0];
            int[] ids = new int[n];
            byte[] l = MacroCmd(0x8B, 0x50, null);
            for (int i = 0; i < n; i++) ids[i] = (l[4 + i * 2] << 8) | l[5 + i * 2];
            return ids;
        }

        public int MacroDataSize(int id)
        {
            byte[] a = MacroCmd(0x88, 0x06, new byte[] { (byte)(id >> 8), (byte)id });
            return BE32(a, 2);
        }

        public byte[] MacroRead(int id)
        {
            int size = MacroDataSize(id);
            MemoryStream ms = new MemoryStream();
            while (ms.Length < size)
            {
                int want = Math.Min(72, size - (int)ms.Length);
                uint off = (uint)ms.Length;
                byte[] a = MacroCmd(0x89, 0x50, new byte[] { (byte)(id >> 8), (byte)id, (byte)(off >> 24), (byte)(off >> 16), (byte)(off >> 8), (byte)off, (byte)want });
                int got = a[6];
                if (got <= 0) break;
                int take = Math.Min(got, want);
                for (int i = 0; i < take; i++) ms.WriteByte(a[7 + i]);
                Thread.Sleep(8);
            }
            return ms.ToArray();
        }

        public int MacroWrite(byte[] data)
        {
            if (data == null || data.Length == 0) throw new Exception("宏内容为空");
            int[] ids = MacroIds();
            int id = 0;
            for (int cand = 1; cand < 65535 && id == 0; cand++)
            {
                bool used = false;
                for (int i = 0; i < ids.Length; i++) if (ids[i] == cand) { used = true; break; }
                if (!used) id = cand;
            }
            if (id == 0) throw new Exception("没有空闲的宏编号");
            WriteMacroData(id, data);
            return id;
        }

        public void MacroWriteTo(int id, byte[] data)
        {
            if (data == null || data.Length == 0) throw new Exception("宏内容为空");
            if (id <= 0 || id > 65535) throw new Exception("宏编号无效");
            int[] ids = MacroIds();
            bool exists = false;
            for (int i = 0; i < ids.Length; i++) if (ids[i] == id) { exists = true; break; }
            if (exists)
            {
                MacroCmd(0x03, 0x02, new byte[] { (byte)(id >> 8), (byte)id });
                Thread.Sleep(60);
            }
            WriteMacroData(id, data);
        }

        void WriteMacroData(int id, byte[] data)
        {
            int required = ((data.Length + 256 + 255) / 256) * 256;
            int[] st = MacroStorage();
            if (required > st[2]) throw new Exception("宏内存不足：需要 " + required + " 字节，可用 " + st[2] + " 字节");
            MacroCmd(0x08, 0x06, new byte[] { (byte)(id >> 8), (byte)id, (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length });
            Thread.Sleep(25);
            for (int off = 0; off < data.Length; off += 72)
            {
                int n = Math.Min(72, data.Length - off);
                byte[] a = new byte[7 + n];
                a[0] = (byte)(id >> 8); a[1] = (byte)id;
                a[2] = (byte)(off >> 24); a[3] = (byte)(off >> 16); a[4] = (byte)(off >> 8); a[5] = (byte)off; a[6] = (byte)n;
                Array.Copy(data, off, a, 7, n);
                MacroCmd(0x09, 7 + n, a);
                Thread.Sleep(25);
            }
        }

        public void MacroDelete(int id)
        {
            MacroCmd(0x03, 0x02, new byte[] { (byte)(id >> 8), (byte)id });
        }

        // ---------- 灯光（Naga Pro: backlight=0, scroll=1, logo=4） ----------
        public void SetBrightness(int zone, int percent)
        {
            int v = (int)Math.Round(percent * 255.0 / 100.0);
            if (v < 0) v = 0; if (v > 255) v = 255;
            Cmd(0x0F, 0x04, 3, new byte[] { hidSlot, (byte)zone, (byte)v }, true);
        }
        public void SetZoneEffect(int zone, string effect, int r, int g, int b)
        {
            SetZoneEffect2(zone, effect, r, g, b, r, g, b, 0);
        }
        public void SetStaticVs(byte vs, int zone, int r, int g, int b)
        {
            Cmd(0x03, 0x0D, 6, new byte[] { vs, (byte)zone, 6, (byte)r, (byte)g, (byte)b }, true);
        }
        public void SetZoneEffect2(int zone, string effect, int r, int g, int b, int r2, int g2, int b2, int rate)
        {
            switch (effect)
            {
                case "off": Cmd(0x0F, 0x02, 6, new byte[] { hidSlot, 0, 0, 0, 0, 0 }, true); return;
                case "spectrum": Cmd(0x0F, 0x02, 6, new byte[] { hidSlot, 0, 3 }, true); return;
                case "wave": Cmd(0x0F, 0x02, 5, new byte[] { hidSlot, 0, 4, 1, (byte)(5 + Math.Max(0, Math.Min(9, rate)) * 5) }, true); return;
                case "reactive": Cmd(0x0F, 0x02, 9, new byte[] { hidSlot, (byte)zone, 5, 0, (byte)Math.Max(1, Math.Min(4, rate <= 0 ? 1 : rate)), 1, (byte)r, (byte)g, (byte)b }, true); return;
                case "breath":
                    if (r2 != r || g2 != g || b2 != b)
                        Cmd(0x0F, 0x02, 12, new byte[] { hidSlot, 0, 2, 2, (byte)(5 + Math.Max(0, Math.Min(9, rate)) * 25), 2, (byte)r, (byte)g, (byte)b, (byte)r2, (byte)g2, (byte)b2 }, true);
                    else
                        Cmd(0x0F, 0x02, 9, new byte[] { hidSlot, 0, 2, 1, (byte)(5 + Math.Max(0, Math.Min(9, rate)) * 25), 1, (byte)r, (byte)g, (byte)b }, true);
                    return;
                default:
                    Cmd(0x0F, 0x02, 9, new byte[] { hidSlot, (byte)zone, 1, 0, 0, 1, (byte)r, (byte)g, (byte)b }, true);
                    return;
            }
        }
        public void SetBacklightStatic(int r, int g, int b)
        {
            Cmd(0x0F, 0x02, 6, new byte[] { hidSlot, 0, 8, 0, 0, 0 }, true);
            Cmd(0x0F, 0x03, 14, new byte[] { hidSlot, 0, 0, 0, 2, (byte)r, (byte)g, (byte)b, (byte)r, (byte)g, (byte)b, (byte)r, (byte)g, (byte)b, 0 }, true);
        }

        static string HexArr(int[] a) { byte[] b = new byte[a.Length]; for (int i = 0; i < a.Length; i++) b[i] = (byte)a[i]; return BitConverter.ToString(b); }
        static void DBG(string s) { try { File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hid_debug.txt"), s + Environment.NewLine); } catch (Exception) { } }
        public bool TryGetSlotLightColor(int slot, out Color col)
        {
            col = Color.Gray;
            int eff, rt, br; int[] cs;
            if (!ReadSlotLight(slot, out eff, out rt, out cs, out br)) return false;
            if (cs.Length >= 3) { col = Color.FromArgb(cs[0], cs[1], cs[2]); return true; }
            return false;
        }
        public bool TryReadBrightness(int slot, out int percent)
        {
            percent = 100;
            try
            {
                byte[] b = Cmd(0x0F, 0x84, 0x03, new byte[] { hidSlot, 4, 0 }, true);
                if (b == null || b.Length < 3) return false;
                percent = (int)Math.Round(b[2] / 255.0 * 100.0);
                return true;
            }
            catch (Exception) { return false; }
        }
        public bool ReadSlotLight(int slot, out int effectCode, out int rate, out int[] colors, out int brightness)
        {
            effectCode = 1; rate = 0; colors = new int[0]; brightness = 100;
            int origProf = -1;
            try
            {
                try { origProf = ActiveProfile(); if (slot > 0 && origProf != slot) SetActiveProfile(slot); } catch (Exception) { origProf = -1; }
                hidSlot = (byte)slot;
                byte[] p = Cmd(0x0F, 0x82, 0x04, new byte[] { hidSlot, 5, 0, 0 }, true);
                if (p == null || p.Length < 9) return false;
                effectCode = p[2];
                rate = p[3];
                int cnt = p[5];
                List<int> cs = new List<int>();
                for (int k = 0; k < cnt && k < 2 && 6 + k * 3 + 2 < p.Length; k++) { cs.Add(p[6 + k * 3]); cs.Add(p[7 + k * 3]); cs.Add(p[8 + k * 3]); }
                colors = cs.ToArray();
                int brt;
                if (TryReadBrightness(slot, out brt)) brightness = brt;
                return true;
            }
            catch (Exception) { return false; }
            finally { try { if (origProf > 0 && origProf != slot) SetActiveProfile(origProf); } catch (Exception) { } }
        }
        public void SetDpi(int x, int y)
        {
            Cmd(0x04, 0x05, 0x07, new byte[] { (byte)ActiveProfile(), (byte)((x >> 8) & 0xFF), (byte)(x & 0xFF), (byte)((y >> 8) & 0xFF), (byte)(y & 0xFF), 0, 0 }, true);
        }
        public void SetDpiStages(int active, int[] xs)
        {
            byte[] cur = null;
            try { cur = Cmd(0x04, 0x86, 0x26, new byte[] { (byte)ActiveProfile() }, true); } catch (Exception) { cur = null; }
            int n = Math.Min(xs.Length, 5);
            if (n < 1) throw new Exception("至少要有 1 档");
            int act = Math.Max(1, Math.Min(n, active));
            byte[] args = new byte[0x26];
            args[0] = (byte)ActiveProfile(); args[1] = (byte)act; args[2] = (byte)n;
            for (int i = 0; i < n; i++)
            {
                int o = 3 + i * 7;
                args[o] = (byte)i;
                int x = xs[i], y = x;
                if (cur != null && cur.Length >= 3 + (i + 1) * 7 && cur[2] >= i + 1)
                {
                    int ro = 3 + i * 7;
                    y = cur[ro + 3] * 256 + cur[ro + 4];
                }
                args[o + 1] = (byte)((x >> 8) & 0xFF); args[o + 2] = (byte)(x & 0xFF);
                args[o + 3] = (byte)((y >> 8) & 0xFF); args[o + 4] = (byte)(y & 0xFF);
                args[o + 5] = 0; args[o + 6] = 0;
            }
            Cmd(0x04, 0x06, 0x26, args, true);
            SetDpi(xs[act - 1], xs[act - 1]);
        }
        public void SetPollRate(int hz)
        {
            byte code;
            if (hz == 1000) code = 1; else if (hz == 500) code = 2; else if (hz == 250) code = 4; else if (hz == 125) code = 8;
            else throw new Exception("不支持的回报率：" + hz);
            Cmd(0x00, 0x05, 0x01, new byte[] { code }, true);
        }
        public void SetSleepSeconds(int sec)
        {
            int v = Math.Max(60, Math.Min(900, sec));
            Cmd(0x07, 0x03, 0x02, new byte[] { (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF) }, true);
        }
        public void WriteLightingToSlot(int slot, string effect, int[] color, int brightness, int rate)
        {
            int origProf = -1;
            hidSlot = (byte)slot;
            try {

            int r = color != null && color.Length >= 3 ? color[0] : 255;
            int g = color != null && color.Length >= 3 ? color[1] : 255;
            int b = color != null && color.Length >= 3 ? color[2] : 255;
            int r2 = color != null && color.Length >= 6 ? color[3] : r;
            int g2 = color != null && color.Length >= 6 ? color[4] : g;
            int b2 = color != null && color.Length >= 6 ? color[5] : b;
            foreach (int z in new int[] { 5, 4, 1 })
            {
                try { SetZoneEffect2(z, effect, r, g, b, r2, g2, b2, rate); } catch (Exception) { }
            }
            int bright = brightness;
            foreach (int z in new int[] { 5, 4, 1 })
            {
                try { SetBrightness(z, bright); } catch (Exception) { }
            }
                    } finally { try { if (origProf > 0 && origProf != slot) SetActiveProfile(origProf); } catch (Exception) { } }
        }

        byte hidSlot = 1;

        public string ConnName { get { return Pid == 0x008F ? "有线" : "2.4G 无线"; } }

        public void ApplyLighting(string effect, int[] color, int brightness)
        {
            int r = color != null && color.Length >= 3 ? color[0] : 255;
            int g = color != null && color.Length >= 3 ? color[1] : 255;
            int b = color != null && color.Length >= 3 ? color[2] : 255;
            // logo=4, scroll=1 支持 静态/彩虹/呼吸/关；backlight=0 只支持静态
            foreach (int z in new int[] { 5, 4, 1 })
            {
                try { SetZoneEffect2(z, effect, r, g, b, r, g, b, 0); } catch (Exception) { }
            }
            int bright = brightness;
            foreach (int z in new int[] { 5, 4, 1 })
            {
                try { SetBrightness(z, bright); } catch (Exception) { }
            }
        }

        public void Dispose()
        {
            if (_h != INVALID_HANDLE_VALUE) { CloseHandle(_h); _h = INVALID_HANDLE_VALUE; }
        }
    }

    // ======================= 蓝牙（Razer BLE protocol 30） =======================
    class BleNagaDevice : INagaDevice
    {
        static readonly Guid SVC = new Guid("52401523-f97c-7f90-0e7f-6c6f4e36db1c");
        static readonly Guid WRC = new Guid("52401524-f97c-7f90-0e7f-6c6f4e36db1c");
        static readonly Guid NTC = new Guid("52401525-f97c-7f90-0e7f-6c6f4e36db1c");

        GattService _svc;
        GattCharacteristic _wc;
        GattCharacteristic _nc;
        ConcurrentQueue<byte[]> _inbox = new ConcurrentQueue<byte[]>();
        byte _tid = 0;

        public string ConnName { get { return "蓝牙"; } }

        static ulong ParseAddr(string id)
        {
            try
            {
                int i = id.IndexOf("_REV&", StringComparison.OrdinalIgnoreCase);
                if (i < 0) return 0;
                int j = id.IndexOf('_', i + 5);
                if (j < 0 || j + 13 > id.Length) return 0;
                return Convert.ToUInt64(id.Substring(j + 1, 12), 16);
            }
            catch (Exception) { return 0; }
        }

        public static BleNagaDevice TryOpen(out string error)
        {
            error = null;
            GattService svc = null;
            try
            {
                string sel = GattService.GetDeviceSelectorFromUuid(SVC);
                var t = DeviceInformation.FindAllAsync(sel).AsTask();
                if (!t.Wait(6000)) { error = "枚举蓝牙设备超时"; return null; }
                DeviceInformation target = null;
                foreach (DeviceInformation di in t.Result)
                {
                    string id = di.Id ?? "";
                    if (id.IndexOf("0092", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (di.Name != null && di.Name.IndexOf("Naga", StringComparison.OrdinalIgnoreCase) >= 0))
                    { target = di; break; }
                    if (target == null) target = di;
                }
                if (target == null) { error = "没有找到 Naga Pro 的蓝牙服务（先在系统里配对连接一次）"; return null; }

                var from = GattService.FromIdAsync(target.Id).AsTask();
                if (!from.Wait(6000) || from.Result == null) { error = "打开蓝牙服务失败"; return null; }
                svc = from.Result;
                svc.Session.MaintainConnection = true;

                ulong addr = ParseAddr(target.Id);
                if (addr != 0)
                {
                    try
                    {
                        var bt = BluetoothLEDevice.FromBluetoothAddressAsync(addr).AsTask();
                        bt.Wait(4000);
                    }
                    catch (Exception) { }
                }

                for (int attempt = 0; attempt < 4; attempt++)
                {
                    if (attempt > 0) Thread.Sleep(500);
                    try
                    {
                        var cr = svc.GetCharacteristicsAsync().AsTask().Result;
                        if (cr.Status != GattCommunicationStatus.Success) continue;
                        GattCharacteristic wc = null, nc = null;
                        foreach (GattCharacteristic c in cr.Characteristics)
                        {
                            if (c.Uuid == WRC) wc = c;
                            if (c.Uuid == NTC) nc = c;
                        }
                        if (wc == null || nc == null) continue;

                        BleNagaDevice dev = new BleNagaDevice();
                        dev._svc = svc; dev._wc = wc; dev._nc = nc;
                        Windows.Foundation.TypedEventHandler<GattCharacteristic, GattValueChangedEventArgs> h = dev.OnChanged;
                        typeof(GattCharacteristic).GetMethod("add_ValueChanged").Invoke(nc, new object[] { h });
                        var subTask = nc.WriteClientCharacteristicConfigurationDescriptorAsync(GattCccdValue.Notify).AsTask();
                        GattCommunicationStatus sub = GattCommunicationStatus.Unreachable;
                        if (subTask.Wait(1500)) sub = subTask.Result;
                        if (sub == GattCommunicationStatus.Success)
                        {
                            Thread.Sleep(60);
                            byte[] junk; while (dev._inbox.TryDequeue(out junk)) { }
                            return dev;
                        }
                    }
                    catch (Exception) { }
                }
                error = "蓝牙未连接（鼠标休眠时动一下鼠标再试）";
                try { if (svc != null) svc.Dispose(); } catch (Exception) { }
                return null;
            }
            catch (Exception ex)
            {
                try { if (svc != null) svc.Dispose(); } catch (Exception) { }
                error = ex.Message;
                return null;
            }
        }

        void OnChanged(GattCharacteristic s, GattValueChangedEventArgs a)
        {
            byte[] b;
            CryptographicBuffer.CopyToByteArray(a.CharacteristicValue, out b);
            _inbox.Enqueue(b);
        }

        byte[] Exchange(byte cls, byte id, byte p6, byte p7, byte[] payload)
        {
            payload = payload ?? new byte[0];
            byte t0 = _tid; _tid = (byte)((_tid + 1) & 31);
            byte[] frame = new byte[8 + payload.Length];
            frame[0] = t0; frame[1] = (byte)payload.Length; frame[2] = 0; frame[3] = 0;
            frame[4] = cls; frame[5] = id; frame[6] = p6; frame[7] = p7;
            Array.Copy(payload, 0, frame, 8, payload.Length);

            byte[] junk;
            while (_inbox.TryDequeue(out junk)) { }

            GattWriteOption opt = ((_wc.CharacteristicProperties & GattCharacteristicProperties.WriteWithoutResponse) != 0)
                ? GattWriteOption.WriteWithoutResponse : GattWriteOption.WriteWithResponse;
            WriteChunk(opt, frame, 0, 8);
            for (int off = 8; off < frame.Length; off += 20)
                WriteChunk(opt, frame, off, Math.Min(20, frame.Length - off));

            List<byte> buf = new List<byte>();
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(1000);
            while (DateTime.UtcNow < deadline)
            {
                byte[] frag;
                while (_inbox.TryDequeue(out frag))
                {
                    if (buf.Count >= 8 && buf[0] != t0 && frag.Length > 0 && frag[0] == t0) buf.Clear();
                    buf.AddRange(frag);
                }
                if (buf.Count >= 8)
                {
                    int declared = buf[1] | (buf[2] << 8) | (buf[3] << 16);
                    int total = 20 + declared;
                    if (buf.Count >= total)
                    {
                        byte[] fr = buf.GetRange(0, total).ToArray();
                        buf.RemoveRange(0, total);
                        if (fr[0] == t0)
                        {
                            byte status = fr[7];
                            if (status != 0x02)
                                throw new Exception("蓝牙命令失败，状态 0x" + status.ToString("x2"));
                            byte[] pl = new byte[declared];
                            Array.Copy(fr, 20, pl, 0, declared);
                            return pl;
                        }
                        continue;
                    }
                }
                Thread.Sleep(4);
            }
            throw new Exception("蓝牙命令超时");
        }

        void WriteChunk(GattWriteOption opt, byte[] frame, int off, int len)
        {
            byte[] part = new byte[len];
            Array.Copy(frame, off, part, 0, len);
            var ib = CryptographicBuffer.CreateFromByteArray(part);
            var r = _wc.WriteValueWithResultAsync(ib, opt).AsTask().Result;
            if (r.Status != GattCommunicationStatus.Success)
                throw new Exception("蓝牙写入失败：" + r.Status);
        }

        public int ActiveProfile() { return Exchange(0x03, 0x82, 0, 0, null)[0]; }

        public int[] ProfileIds()
        {
            byte[] p = Exchange(0x03, 0x80, 0, 0, null);
            List<int> ids = new List<int>();
            foreach (byte b in p) { if (b != 0 && !ids.Contains(b)) ids.Add(b); }
            return ids.ToArray();
        }

        public void SetActiveProfile(int id) { Exchange(0x03, 0x02, 0, 0, new byte[] { (byte)id }); }

        public int[] Dpi()
        {
            byte[] p = Exchange(0x0B, 0x81, (byte)ActiveProfile(), 0, null);
            return new int[] { p[0] | (p[1] << 8), p[2] | (p[3] << 8) };
        }

        public int[] DpiStages(out int active)
        {
            byte[] p = Exchange(0x0B, 0x84, (byte)ActiveProfile(), 0, null);
            active = 0;
            if (p.Length < 2) return new int[0];
            active = p[0];
            int count = p[1];
            List<int> st = new List<int>();
            for (int i = 0; i < count && 2 + i * 7 + 3 <= p.Length; i++)
                st.Add(p[2 + i * 7 + 1] | (p[2 + i * 7 + 2] << 8));
            return st.ToArray();
        }

        public int PollRate()
        {
            byte c = Exchange(0x01, 0x84, 0, 0, null)[0];
            switch (c)
            {
                case 1: return 1000; case 2: return 500; case 3: return 333; case 4: return 250;
                case 5: return 200; case 8: return 125; case 10: return 100;
            }
            return c;
        }

        public int IdleSeconds()
        {
            byte[] p = Exchange(0x05, 0x84, (byte)ActiveProfile(), 0, null);
            if (p.Length < 2) return 0;
            return p[0] | (p[1] << 8);
        }

        public int Battery(out bool charging)
        {
            byte[] p = Exchange(0x05, 0x81, 0, 0, null);
            byte[] c = Exchange(0x05, 0x85, 0, 0, null);
            charging = c.Length > 0 && c[0] != 0;
            return (int)Math.Floor(p[0] * 100.0 / 255.0);
        }

        public byte[] GetButton(int profile, byte btn)
        {
            byte[] p = Exchange(0x08, 0x84, 0, btn, null);
            if (p.Length < 6) throw new Exception("蓝牙按键数据不完整");
            byte fid = p[2];
            int size = p[4];
            if (size > 5) size = 5;
            byte[] vals = new byte[size];
            for (int i = 0; i < size; i++)
                vals[i] = (6 + i * 2 < p.Length) ? p[6 + i * 2] : (byte)0;
            byte[] fn = new byte[7];
            fn[0] = fid;
            if (fid == 0x01)
            {
                fn[1] = 0x01;
                fn[2] = size > 0 ? vals[0] : (byte)0;
            }
            else if (fid == 0x02)
            {
                fn[1] = 0x02;
                fn[2] = size > 0 ? vals[0] : (byte)0;
                fn[3] = size > 1 ? vals[1] : (byte)0;
            }
            else
            {
                for (int i = 0; i < size; i++) fn[2 + i] = vals[i];
            }
            return fn;
        }

        public void SetButton(int profile, byte btn, byte[] fn)
        {
            byte fid = fn[0];
            byte[] data;
            if (fid == 0x01) data = new byte[] { fn[2] };
            else if (fid == 0x02) data = new byte[] { fn[2], fn[3] };
            else throw new Exception("蓝牙模式下只能写入鼠标按键或键盘按键");
            byte[] pl = new byte[5 + data.Length];
            pl[0] = 0; pl[1] = btn; pl[2] = 0; pl[3] = fid; pl[4] = (byte)data.Length;
            Array.Copy(data, 0, pl, 5, data.Length);
            Exchange(0x08, 0x04, (byte)profile, btn, pl);
        }

        public void ApplyLighting(string effect, int[] color, int brightness)
        {
            int r = color != null && color.Length >= 3 ? color[0] : 255;
            int g = color != null && color.Length >= 3 ? color[1] : 255;
            int b = color != null && color.Length >= 3 ? color[2] : 255;
            byte[] pl = BuildEffectPayload(effect, color, -1);
            int pct = Math.Max(0, Math.Min(100, brightness));
            byte raw = (byte)Math.Floor(pct / 100.0 * 255.0);
            byte[] regions = new byte[] { 0, 1, 4, 5 };
            foreach (byte rg in regions)
            {
                try
                {
                    Exchange(0x10, 0x03, 0, rg, pl);
                    Exchange(0x10, 0x05, 0, rg, new byte[] { raw });
                }
                catch (Exception) { }
            }
        }

        static byte[] BuildEffectPayload(string effect, int[] color, int rateArg)
        {
            byte effectId; byte flags = 0; byte rate = 0;
            switch (effect)
            {
                case "off": effectId = 0; break;
                case "spectrum": effectId = 3; break;
                case "breath": effectId = 2; flags = 1; break;
                case "wave": effectId = 4; flags = 1; break;
                case "wheel": effectId = 12; break;
                case "reactive": effectId = 5; break;
                default: effectId = 1; break;
            }
            int n = color != null ? Math.Min(color.Length / 3, 8) : 0;
            if (effect == "breath") n = Math.Min(n, 2);
            if (effect == "breath" || effect == "wave" || effect == "reactive")
                rate = rateArg >= 0 ? (byte)Math.Min(9, rateArg) : (effect == "wave" ? (byte)2 : (effect == "reactive" ? (byte)1 : (byte)0));
            if (n <= 0) return new byte[] { effectId, flags, rate, 0 };
            byte[] pl = new byte[4 + n * 3];
            pl[0] = effectId; pl[1] = flags; pl[2] = rate; pl[3] = (byte)n;
            for (int i = 0; i < n; i++)
            {
                pl[4 + i * 3] = (byte)color[i * 3];
                pl[5 + i * 3] = (byte)color[i * 3 + 1];
                pl[6 + i * 3] = (byte)color[i * 3 + 2];
            }
            return pl;
        }

        public void SetDpi(int x, int y)
        {
            int prof = ActiveProfile();
            byte[] pl = new byte[6];
            pl[0] = (byte)(x & 0xFF); pl[1] = (byte)((x >> 8) & 0xFF);
            pl[2] = (byte)(y & 0xFF); pl[3] = (byte)((y >> 8) & 0xFF);
            Exchange(0x0B, 0x01, (byte)prof, 0, pl);
        }
        public void SetPollRate(int hz)
        {
            byte code;
            if (hz == 1000) code = 1; else if (hz == 500) code = 2; else if (hz == 125) code = 8;
            else throw new Exception("不支持的回报率：" + hz);
            Exchange(0x01, 0x04, 0, 0, new byte[] { code });
        }
        public void SetSleepSeconds(int sec)
        {
            if (sec < 1 || sec > 65535) throw new Exception("休眠时间超出范围");
            Exchange(0x05, 0x04, 0, 0, new byte[] { (byte)(sec & 0xFF), (byte)((sec >> 8) & 0xFF) });
        }
        public void WriteLightingToSlot(int slot, string effect, int[] color, int brightness, int rateArg)
        {
            int r = color != null && color.Length >= 3 ? color[0] : 255;
            int g = color != null && color.Length >= 3 ? color[1] : 255;
            int b = color != null && color.Length >= 3 ? color[2] : 255;
            byte[] pl = BuildEffectPayload(effect, color, rateArg);
            int pct = Math.Max(0, Math.Min(100, brightness));
            byte raw = (byte)Math.Floor(pct / 100.0 * 255.0);
            foreach (byte rg in new byte[] { 0, 1, 4, 5 })
            {
                try
                {
                    if (raw == 0) { Exchange(0x10, 0x05, (byte)slot, rg, new byte[] { raw }); Exchange(0x10, 0x03, (byte)slot, rg, pl); }
                    else { Exchange(0x10, 0x03, (byte)slot, rg, pl); Exchange(0x10, 0x05, (byte)slot, rg, new byte[] { raw }); }
                }
                catch (Exception) { }
            }
            string bad = "";
            foreach (byte rg in new byte[] { 1, 4, 5 })
            {
                try
                {
                    byte[] pb = Exchange(0x10, 0x83, (byte)slot, rg, null);
                    if (pb.Length >= 4 && pb[0] != pl[0]) bad += (bad.Length > 0 ? "," : "") + rg.ToString("x2");
                }
                catch (Exception) { }
            }
            if (bad.Length > 0) throw new Exception("灯区 " + bad + " 回读效果与写入不一致");
        }

        public void SetDpiStages(int active, int[] xs)
        {
            int prof = ActiveProfile();
            byte[] p = null;
            try { p = Exchange(0x0B, 0x84, (byte)prof, 0, null); } catch (Exception) { p = null; }
            int n = Math.Min(xs.Length, 5);
            if (n < 1) throw new Exception("至少要有 1 档");
            int act = Math.Max(1, Math.Min(n, active));
            byte[] pl = new byte[2 + n * 7 + 1];
            pl[0] = (byte)act; pl[1] = (byte)n;
            for (int i = 0; i < n; i++)
            {
                int o = 2 + i * 7;
                pl[o] = (byte)i;
                int x = xs[i], y = x, z = 0;
                if (p != null && p.Length >= 2 + (i + 1) * 7 && p[1] >= i + 1)
                {
                    int ro = 2 + i * 7;
                    y = p[ro + 3] | (p[ro + 4] << 8);
                    z = p[ro + 5] | (p[ro + 6] << 8);
                }
                pl[o + 1] = (byte)(x & 0xFF); pl[o + 2] = (byte)((x >> 8) & 0xFF);
                pl[o + 3] = (byte)(y & 0xFF); pl[o + 4] = (byte)((y >> 8) & 0xFF);
                pl[o + 5] = (byte)(z & 0xFF); pl[o + 6] = (byte)((z >> 8) & 0xFF);
            }
            Exchange(0x0B, 0x04, (byte)prof, 0, pl);
        }

        public bool TryReadBrightness(int slot, out int percent)
        {
            percent = 100;
            try
            {
                byte[] bp = Exchange(0x10, 0x85, (byte)slot, 1, null);
                if (bp.Length < 1) return false;
                percent = (int)Math.Round(bp[0] / 255.0 * 100.0);
                return true;
            }
            catch (Exception) { return false; }
        }
        public bool ReadSlotLight(int slot, out int effectCode, out int rate, out int[] colors, out int brightness)
        {
            effectCode = 1; rate = 0; colors = new int[0]; brightness = 100;
            try
            {
                byte[] p = Exchange(0x10, 0x83, (byte)slot, 1, null);
                if (p.Length < 4) return false;
                effectCode = p[0]; rate = p[2];
                int n = p[3];
                List<int> cs = new List<int>();
                for (int i = 0; i < n && 4 + i * 3 + 2 < p.Length; i++) { cs.Add(p[4 + i * 3]); cs.Add(p[5 + i * 3]); cs.Add(p[6 + i * 3]); }
                colors = cs.ToArray();
                byte[] bp = Exchange(0x10, 0x85, (byte)slot, 1, null);
                if (bp.Length >= 1) brightness = (int)Math.Round(bp[0] / 255.0 * 100.0);
                return true;
            }
            catch (Exception) { return false; }
        }

        public bool TryGetSlotLightColor(int slot, out Color col)
        {
            col = Color.FromArgb(0x6B, 0x77, 0x82);
            byte[] p = Exchange(0x10, 0x83, (byte)slot, 1, null);
            if (p.Length < 4) return false;
            int eff = p[0];
            if (eff == 0) { col = Color.FromArgb(0x6B, 0x77, 0x82); return true; }
            if (eff == 3) { col = Color.FromArgb(0x44, 0xD6, 0x2C); return true; }
            if (p.Length >= 7 && p[3] >= 1) { col = Color.FromArgb(p[4], p[5], p[6]); return true; }
            return false;
        }

        // 蓝牙 protocol 30 没有宏存储命令，板载宏只在有线 / 2.4G（HID）下可用
        public bool MacroSupported { get { return false; } }
        public int[] MacroStorage() { throw new NotSupportedException("蓝牙通道不支持板载宏（需有线 / 2.4G 连接）"); }
        public int[] MacroIds() { throw new NotSupportedException("蓝牙通道不支持板载宏（需有线 / 2.4G 连接）"); }
        public int MacroDataSize(int id) { throw new NotSupportedException("蓝牙通道不支持板载宏（需有线 / 2.4G 连接）"); }
        public byte[] MacroRead(int id) { throw new NotSupportedException("蓝牙通道不支持板载宏（需有线 / 2.4G 连接）"); }
        public int MacroWrite(byte[] data) { throw new NotSupportedException("蓝牙通道不支持板载宏（需有线 / 2.4G 连接）"); }
        public void MacroWriteTo(int id, byte[] data) { throw new NotSupportedException("蓝牙通道不支持板载宏（需有线 / 2.4G 连接）"); }
        public void MacroDelete(int id) { throw new NotSupportedException("蓝牙通道不支持板载宏（需有线 / 2.4G 连接）"); }

        public void Dispose()
        {
            try { if (_svc != null) _svc.Dispose(); } catch (Exception) { }
        }
    }

    // ======================= 颜色/字体常量 =======================
    static class C
    {
        public static readonly Color BG = Color.FromArgb(0x0E, 0x11, 0x14);
        public static readonly Color CARD = Color.FromArgb(0x17, 0x1B, 0x20);
        public static readonly Color HOVER = Color.FromArgb(0x20, 0x26, 0x2D);
        public static readonly Color BORDER = Color.FromArgb(0x26, 0x2C, 0x33);
        public static readonly Color FG = Color.FromArgb(0xE9, 0xEE, 0xF2);
        public static readonly Color MUTED = Color.FromArgb(0x95, 0xA1, 0xAD);
        public static readonly Color ACCENT = Color.FromArgb(0x44, 0xD6, 0x2C);
        public static readonly Color DANGER = Color.FromArgb(0xFF, 0x6B, 0x6B);
    }

    // ======================= 宏名称（本地 macros.ini；宏存储是整只鼠标一份，名称只按 宏id 存） =======================
    static class MacroNames
    {
        static Dictionary<string, string> _map = null;
        static string Key(int id) { return id.ToString(); }
        public static string FilePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "macros.ini"); } }
        public static void EnsureLoaded()
        {
            if (_map != null) return;
            _map = new Dictionary<string, string>();
            try
            {
                string f = FilePath;
                if (!File.Exists(f)) return;
                foreach (string ln in File.ReadAllLines(f))
                {
                    int eq = ln.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = ln.Substring(0, eq).Trim(); string nm = ln.Substring(eq + 1).Trim();
                    if (k.Length == 0 || nm.Length == 0) continue;
                    int colon = k.LastIndexOf(':');
                    if (colon >= 0) k = k.Substring(colon + 1); // 兼容旧格式 槽位:宏id
                    _map[k] = nm;
                }
            }
            catch (Exception) { }
        }
        public static string Get(int id)
        {
            EnsureLoaded();
            string n;
            return _map.TryGetValue(Key(id), out n) ? n : "";
        }
        public static string Get(int slot, int id) { return Get(id); }
        public static string Tag(int id)
        {
            string n = Get(id);
            return n.Length > 0 ? n : ("#" + id);
        }
        public static void Set(int id, string name)
        {
            EnsureLoaded();
            name = (name ?? "").Trim();
            if (name.Length == 0) _map.Remove(Key(id)); else _map[Key(id)] = name;
            Save();
        }
        public static void Set(int slot, int id, string name) { Set(id, name); }
        public static void Remove(int id)
        {
            EnsureLoaded();
            if (_map.Remove(Key(id))) Save();
        }
        public static void Remove(int slot, int id) { Remove(id); }
        static void Save()
        {
            try
            {
                string outText = "";
                List<string> ks = new List<string>(_map.Keys);
                ks.Sort();
                for (int i = 0; i < ks.Count; i++) outText += ks[i] + "=" + _map[ks[i]] + Environment.NewLine;
                File.WriteAllText(FilePath, outText);
            }
            catch (Exception) { }
        }
    }

    // ======================= 按键映射工具 =======================
    static class KeyUtil
    {
        static readonly Dictionary<int, string> Names = BuildNames();
        static Dictionary<int, string> BuildNames()
        {
            Dictionary<int, string> d = new Dictionary<int, string>();
            for (int i = 0; i < 26; i++) d[0x04 + i] = ((char)('A' + i)).ToString();
            d[0x1E] = "1"; d[0x1F] = "2"; d[0x20] = "3"; d[0x21] = "4"; d[0x22] = "5";
            d[0x23] = "6"; d[0x24] = "7"; d[0x25] = "8"; d[0x26] = "9"; d[0x27] = "0";
            d[0x28] = "Enter"; d[0x29] = "Esc"; d[0x2A] = "Backspace"; d[0x2B] = "Tab"; d[0x2C] = "Space";
            d[0x2D] = "-"; d[0x2E] = "="; d[0x2F] = "["; d[0x30] = "]"; d[0x31] = "\\";
            d[0x33] = ";"; d[0x34] = "'"; d[0x35] = "`"; d[0x36] = ","; d[0x37] = "."; d[0x38] = "/";
            for (int i = 0; i < 12; i++) d[0x3A + i] = "F" + (i + 1);
            d[0x49] = "Insert"; d[0x4A] = "Home"; d[0x4B] = "PageUp"; d[0x4C] = "Delete"; d[0x4D] = "End";
            d[0x4E] = "PageDown"; d[0x4F] = "Right"; d[0x50] = "Left"; d[0x51] = "Down"; d[0x52] = "Up";
            d[0x39] = "CapsLock"; d[0x46] = "PrintScreen"; d[0x47] = "ScrollLock"; d[0x48] = "Pause"; d[0x53] = "NumLock";
            d[0x54] = "小键盘/"; d[0x55] = "小键盘*"; d[0x56] = "小键盘-"; d[0x57] = "小键盘+"; d[0x58] = "小键盘Enter";
            d[0x59] = "小键盘1"; d[0x5A] = "小键盘2"; d[0x5B] = "小键盘3"; d[0x5C] = "小键盘4"; d[0x5D] = "小键盘5";
            d[0x5E] = "小键盘6"; d[0x5F] = "小键盘7"; d[0x60] = "小键盘8"; d[0x61] = "小键盘9"; d[0x62] = "小键盘0"; d[0x63] = "小键盘.";
            d[0xE0] = "左Ctrl"; d[0xE1] = "左Shift"; d[0xE2] = "左Alt"; d[0xE3] = "左Win";
            d[0xE4] = "右Ctrl"; d[0xE5] = "右Shift"; d[0xE6] = "右Alt"; d[0xE7] = "右Win";
            for (int i = 0; i < 12; i++) d[0x68 + i] = "F" + (i + 13);
            return d;
        }
        public static string NameOf(int usage)
        {
            string s;
            return Names.TryGetValue(usage, out s) ? s : ("0x" + usage.ToString("x2"));
        }
        // WinForms Keys -> HID usage，不支持的返回 0
        public static int UsageFromKey(Keys k)
        {
            int code = (int)k;
            if (code >= (int)Keys.A && code <= (int)Keys.Z) return 0x04 + (code - (int)Keys.A);
            if (code >= (int)Keys.F1 && code <= (int)Keys.F12) return 0x3A + (code - (int)Keys.F1);
            switch (k)
            {
                case Keys.D1: return 0x1E; case Keys.D2: return 0x1F; case Keys.D3: return 0x20; case Keys.D4: return 0x21;
                case Keys.D5: return 0x22; case Keys.D6: return 0x23; case Keys.D7: return 0x24; case Keys.D8: return 0x25;
                case Keys.D9: return 0x26; case Keys.D0: return 0x27;
                case Keys.Enter: return 0x28; case Keys.Escape: return 0x29; case Keys.Back: return 0x2A; case Keys.Tab: return 0x2B;
                case Keys.Space: return 0x2C; case Keys.OemMinus: return 0x2D; case Keys.Oemplus: return 0x2E;
                case Keys.OemOpenBrackets: return 0x2F; case Keys.OemCloseBrackets: return 0x30; case Keys.OemPipe: return 0x31;
                case Keys.OemSemicolon: return 0x33; case Keys.OemQuotes: return 0x34; case Keys.Oemtilde: return 0x35;
                case Keys.Oemcomma: return 0x36; case Keys.OemPeriod: return 0x37; case Keys.OemQuestion: return 0x38;
                case Keys.Insert: return 0x49; case Keys.Home: return 0x4A; case Keys.PageUp: return 0x4B;
                case Keys.Delete: return 0x4C; case Keys.End: return 0x4D; case Keys.PageDown: return 0x4E;
                case Keys.Right: return 0x4F; case Keys.Left: return 0x50; case Keys.Down: return 0x51; case Keys.Up: return 0x52;
            }
            return 0;
        }
        // Windows 虚拟键码（低级键盘钩子）-> HID usage，不支持的返回 0
        public static int UsageFromVk(int vk)
        {
            if (vk >= 0x41 && vk <= 0x5A) return 0x04 + (vk - 0x41);
            if (vk >= 0x31 && vk <= 0x39) return 0x1E + (vk - 0x31);
            if (vk == 0x30) return 0x27;
            if (vk >= 0x70 && vk <= 0x7B) return 0x3A + (vk - 0x70);
            if (vk >= 0x60 && vk <= 0x69) return vk == 0x60 ? 0x62 : 0x58 + (vk - 0x60);
            switch (vk)
            {
                case 0xA0: return 0xE1; case 0xA1: return 0xE5; case 0xA2: return 0xE0; case 0xA3: return 0xE4;
                case 0xA4: return 0xE2; case 0xA5: return 0xE6; case 0x5B: return 0xE3; case 0x5C: return 0xE7;
                case 0x20: return 0x2C; case 0x0D: return 0x28; case 0x1B: return 0x29; case 0x08: return 0x2A; case 0x09: return 0x2B;
                case 0x14: return 0x39; case 0xBD: return 0x2D; case 0xBB: return 0x2E; case 0xDB: return 0x2F; case 0xDD: return 0x30;
                case 0xDC: return 0x31; case 0xBA: return 0x33; case 0xDE: return 0x34; case 0xC0: return 0x35; case 0xBC: return 0x36;
                case 0xBE: return 0x37; case 0xBF: return 0x38; case 0x2D: return 0x49; case 0x24: return 0x4A; case 0x21: return 0x4B;
                case 0x2E: return 0x4C; case 0x23: return 0x4D; case 0x22: return 0x4E; case 0x27: return 0x4F; case 0x25: return 0x50;
                case 0x28: return 0x51; case 0x26: return 0x52; case 0x90: return 0x53; case 0x6A: return 0x55; case 0x6B: return 0x57;
                case 0x6D: return 0x56; case 0x6E: return 0x63; case 0x6F: return 0x54; case 0x2C: return 0x46;
            }
            return 0;
        }
        public static string ModText(int mods)
        {
            string s = "";
            if ((mods & 1) != 0) s += "Ctrl+";
            if ((mods & 2) != 0) s += "Shift+";
            if ((mods & 4) != 0) s += "Alt+";
            return s;
        }
        public static string Decode(byte[] f)
        {
            if (f == null || f.Length < 7) return "?";
            if (f[0] == 0x01) { return MouseName(f[2]); }
            if (f[0] == 0x02) { return ModText(f[2]) + NameOf(f[3]); }
            if (f[0] == 0x06) return f[2] == 1 ? "DPI+" : (f[2] == 2 ? "DPI-" : "DPI操作");
            if (f[0] == 0x07) { if (f[2] == 04) return "下一配置"; if (f[2] == 1) return "上一配置"; return "配置操作"; }
            if (f[0] == 0x0E) return "Turbo";
            if (f[0] == 0x03) { int mid = (f[2] << 8) | f[3]; int n = f[4] < 1 ? 1 : f[4]; return "宏 " + MacroNames.Tag(mid) + (n > 1 ? " ×" + n : ""); }
            if (f[0] == 0x04) return "宏 " + MacroNames.Tag((f[2] << 8) | f[3]) + "（按住）";
            if (f[0] == 0x05) return "宏 " + MacroNames.Tag((f[2] << 8) | f[3]) + "（切换）";
            if (f[0] == 0x0F) return "宏序列 " + MacroNames.Tag((f[2] << 8) | f[3]);
            return "raw " + BitConverter.ToString(f).Replace("-", " ");
        }
        public static string MouseName(int idx)
        {
            switch (idx) { case 1: return "左键"; case 2: return "右键"; case 3: return "中键"; case 4: return "后退"; case 5: return "前进"; }
            return "鼠标键" + idx;
        }
        public static bool IsMouse(byte[] f) { return f != null && f.Length >= 3 && f[0] == 0x01; }
        public static int MouseIndex(byte[] f) { return f[2]; }

        public static byte[] MakeMouse(int idx)
        {
            return new byte[] { 0x01, 0x01, (byte)idx, 0, 0, 0, 0 };
        }
        public static byte[] MakeKey(int mods, int usage)
        {
            return new byte[] { 0x02, 0x02, (byte)mods, (byte)usage, 0, 0, 0 };
        }
    }

    // ======================= 板载宏（事件字节编解码） =======================
    // Synapse 的板载宏字节格式：01 usage 按下 / 02 usage 抬起 / 08 mask 鼠标键状态
    // （bit0 左 / bit1 右 / bit2 中 / bit3 后退 / bit4 前进）/ 0a 01|ff 滚轮上|下 /
    // 11 ms / 12 ms16 / 13 ms24 / 14 ms32 延时 / 15 dx i16 dy i16 光标移动
    static class MacroCodec
    {
        public class Step
        {
            public string Kind = "";
            public int A;
            public int B;
            public string Text = "";
        }

        static readonly string[] BtnNames = new string[] { "左键", "右键", "中键", "后退", "前进" };

        public static string ButtonText(int prevMask, int newMask)
        {
            string s = "";
            for (int i = 0; i < 5; i++)
            {
                bool was = (prevMask & (1 << i)) != 0, now = (newMask & (1 << i)) != 0;
                if (was != now)
                {
                    if (s.Length > 0) s += "、";
                    s += BtnNames[i] + (now ? "按下" : "抬起");
                }
            }
            return s.Length == 0 ? ("鼠标键状态 " + newMask) : s;
        }

        public static List<Step> Decode(byte[] d)
        {
            List<Step> list = new List<Step>();
            if (d == null) return list;
            int i = 0; int mask = 0;
            while (i < d.Length)
            {
                byte op = d[i];
                if (op == 0x01 && i + 1 < d.Length)
                {
                    list.Add(new Step { Kind = "keydown", A = d[i + 1], Text = "按下 " + KeyUtil.NameOf(d[i + 1]) }); i += 2;
                }
                else if (op == 0x02 && i + 1 < d.Length)
                {
                    list.Add(new Step { Kind = "keyup", A = d[i + 1], Text = "抬起 " + KeyUtil.NameOf(d[i + 1]) }); i += 2;
                }
                else if (op == 0x08 && i + 1 < d.Length)
                {
                    int nm = d[i + 1];
                    list.Add(new Step { Kind = "buttons", A = nm, Text = ButtonText(mask, nm) });
                    mask = nm; i += 2;
                }
                else if (op == 0x0a && i + 1 < d.Length)
                {
                    int dir = d[i + 1] == 0 ? 0 : (d[i + 1] >= 0x80 ? -1 : 1);
                    list.Add(new Step { Kind = "wheel", A = dir, Text = "滚轮" + (dir < 0 ? "向下" : "向上") }); i += 2;
                }
                else if (op == 0x11 && i + 1 < d.Length)
                {
                    int ms = d[i + 1];
                    list.Add(new Step { Kind = "delay", A = ms, Text = "延时 " + ms + " ms" }); i += 2;
                }
                else if (op == 0x12 && i + 2 < d.Length)
                {
                    int ms = (d[i + 1] << 8) | d[i + 2];
                    list.Add(new Step { Kind = "delay", A = ms, Text = "延时 " + ms + " ms" }); i += 3;
                }
                else if (op == 0x13 && i + 3 < d.Length)
                {
                    int ms = (d[i + 1] << 16) | (d[i + 2] << 8) | d[i + 3];
                    list.Add(new Step { Kind = "delay", A = ms, Text = "延时 " + ms + " ms" }); i += 4;
                }
                else if (op == 0x14 && i + 4 < d.Length)
                {
                    int ms = (d[i + 1] << 24) | (d[i + 2] << 16) | (d[i + 3] << 8) | d[i + 4];
                    list.Add(new Step { Kind = "delay", A = ms, Text = "延时 " + ms + " ms" }); i += 5;
                }
                else if (op == 0x15 && i + 4 < d.Length)
                {
                    int dx = (short)((d[i + 1] << 8) | d[i + 2]);
                    int dy = (short)((d[i + 3] << 8) | d[i + 4]);
                    list.Add(new Step { Kind = "move", A = dx, B = dy, Text = "移动光标 " + dx + ", " + dy }); i += 5;
                }
                else
                {
                    string hx = "";
                    for (int k = i; k < d.Length && k < i + 8; k++) hx += d[k].ToString("x2") + " ";
                    list.Add(new Step { Kind = "raw", Text = "未知数据 " + hx.Trim() + (d.Length - i > 8 ? " …" : "") });
                    break;
                }
            }
            return list;
        }

        public static byte[] Encode(List<Step> steps)
        {
            List<byte> o = new List<byte>();
            if (steps != null)
            {
                for (int k = 0; k < steps.Count; k++)
                {
                    Step s = steps[k];
                    if (s.Kind == "keydown") { o.Add(0x01); o.Add((byte)s.A); }
                    else if (s.Kind == "keyup") { o.Add(0x02); o.Add((byte)s.A); }
                    else if (s.Kind == "buttons") { o.Add(0x08); o.Add((byte)s.A); }
                    else if (s.Kind == "wheel") { o.Add(0x0a); o.Add((byte)(s.A < 0 ? 0xff : 0x01)); }
                    else if (s.Kind == "delay")
                    {
                        int ms = s.A < 0 ? 0 : s.A;
                        if (ms < 256) { o.Add(0x11); o.Add((byte)ms); }
                        else if (ms < 65536) { o.Add(0x12); o.Add((byte)(ms >> 8)); o.Add((byte)ms); }
                        else if (ms < (1 << 24)) { o.Add(0x13); o.Add((byte)(ms >> 16)); o.Add((byte)(ms >> 8)); o.Add((byte)ms); }
                        else { o.Add(0x14); o.Add((byte)(ms >> 24)); o.Add((byte)(ms >> 16)); o.Add((byte)(ms >> 8)); o.Add((byte)ms); }
                    }
                    else if (s.Kind == "move")
                    {
                        o.Add(0x15); o.Add((byte)((s.A >> 8) & 0xff)); o.Add((byte)s.A); o.Add((byte)((s.B >> 8) & 0xff)); o.Add((byte)s.B);
                    }
                }
            }
            return o.ToArray();
        }
    }

    // ======================= 映射编辑对话框 =======================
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
                    if (capUsage == 0) lblCap.Text = "还没有捕获到按键";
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
            else if (cur != null && cur.Length >= 7 && (cur[0] == 0x03 || cur[0] == 0x04 || cur[0] == 0x05 || cur[0] == 0x0F) && this.macroIds.Length > 0)
            {
                mode = 2;
                int mid = (cur[2] << 8) | cur[3];
                for (int i = 0; i < this.macroIds.Length; i++) if (this.macroIds[i] == mid) { macroSel = i; break; }
                playSel = cur[0] == 0x04 ? 1 : (cur[0] == 0x05 ? 2 : 0);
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

    // ======================= 主窗体 =======================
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
        System.Windows.Forms.Timer _tm;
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

    class MainForm : Form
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
        bool dropPencilHot = false;
        int selIndex = 0;
        Button[] effBtns;
        MiniSlider sldBright;
        Label lblBrightVal;
        int selEffect = 0;
        SwatchBar swatchBar;
        ToggleSwitch lampSw;
        bool lampOff = false;
        bool suppressLampEvent = false;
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
            ActiveControl = null;
        }

        // ---------- 无系统边框：圆角 + 自绘边框 + 拖动 ----------
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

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
            dropProfile.MouseClick += delegate(object s1, MouseEventArgs me)
            {
                if (me.X >= dropProfile.Width - 68 && me.X <= dropProfile.Width - 32) { RenameProfile(); return; }
                ShowProfilePopup();
            };
            dropProfile.MouseMove += delegate(object s1, MouseEventArgs me)
            {
                bool hot = (me.X >= dropProfile.Width - 68 && me.X <= dropProfile.Width - 32);
                if (hot != dropPencilHot) { dropPencilHot = hot; dropProfile.Invalidate(); }
            };
            dropProfile.MouseLeave += delegate { if (dropPencilHot) { dropPencilHot = false; dropProfile.Invalidate(); } };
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
                string msg = "NagaLite v1.0.0\n\n雷蛇 Naga Pro 板载配置工具（非官方）\n\n作者：Lancc\nGitHub：https://github.com/LanccBy2016/NagaLite\n\n源码以 MIT 协议开源";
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
            using (Font pf = new Font("Segoe MDL2 Assets", 10f))
            using (SolidBrush pb = new SolidBrush(dropPencilHot ? C.ACCENT : C.MUTED))
                g.DrawString("\uE70F", pf, pb, r.Width - 58, (r.Height - pf.GetHeight()) / 2f);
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
            lb.Location = new Point(1, 1);
            lb.Size = new Size(pop.ClientSize.Width - 2, presets.Count * 30);
            for (int i = 0; i < presets.Count; i++) lb.Items.Add(presets[i].Name);
            lb.DrawItem += new DrawItemEventHandler(DrawProfileItem);
            lb.Click += delegate { int i = lb.SelectedIndex; pop.Close(); if (i >= 0 && i < presets.Count) UsePreset(presets[i]); };
            lb.KeyDown += delegate(object s2, KeyEventArgs ke) { if (ke.KeyCode == Keys.Escape) pop.Close(); };
            pop.Controls.Add(lb);
            pop.Deactivate += delegate { pop.Close(); };
            pop.FormClosed += delegate { ActiveControl = null; };
            pop.Show(this);
            lb.Focus();
            lb.SelectedIndex = selIndex;
        }

        void DrawProfileItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            Preset p = presets[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (SolidBrush b = new SolidBrush(sel ? C.HOVER : C.CARD)) e.Graphics.FillRectangle(b, e.Bounds);
            Color sw = SwatchColor(p);
            using (SolidBrush b = new SolidBrush(sw))
                e.Graphics.FillEllipse(b, e.Bounds.Left + 10, e.Bounds.Top + (e.Bounds.Height - 12) / 2, 12, 12);
            string text = (e.Index + 1) + "   " + p.Name;
            using (SolidBrush tb = new SolidBrush(C.FG))
                e.Graphics.DrawString(text, e.Font, tb, e.Bounds.Left + 30, e.Bounds.Top + (e.Bounds.Height - e.Font.GetHeight()) / 2f);
        }

        static string NamesPath() { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "names.ini"); }
        void LoadNames()
        {
            try
            {
                string f = NamesPath();
                if (!File.Exists(f)) return;
                foreach (string ln in File.ReadAllLines(f))
                {
                    int eq = ln.IndexOf('=');
                    if (eq <= 0) continue;
                    int slot; string nm = ln.Substring(eq + 1).Trim();
                    if (!Int32.TryParse(ln.Substring(0, eq).Trim(), out slot) || nm.Length == 0) continue;
                    for (int k = 0; k < presets.Count; k++) if (presets[k].Slot == slot) presets[k].Name = nm;
                }
            }
            catch (Exception) { }
        }
        void SavePresets()
        {
            try
            {
                string outText = "";
                for (int k = 0; k < presets.Count; k++) outText += presets[k].Slot + "=" + presets[k].Name + Environment.NewLine;
                File.WriteAllText(NamesPath(), outText);
            }
            catch (Exception) { }
        }


        void RenameProfile()
        {
            if (selIndex < 0 || selIndex >= presets.Count) return;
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
            TextBox tb = new TextBox(); tb.Text = presets[selIndex].Name; tb.Location = new Point(18, 38); tb.Width = 284;
            tb.BackColor = fieldBg; tb.ForeColor = Color.White; tb.BorderStyle = BorderStyle.None;
            tb.Font = new Font("Microsoft YaHei UI", 11f);
            body.Controls.Add(tb);
            Button ok = new FocusFreeButton(); ok.Text = "确定"; ok.Location = new Point(166, 80); ok.Size = new Size(66, 28);
            ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0;
            ok.BackColor = C.ACCENT; ok.ForeColor = Color.FromArgb(0x10, 0x14, 0x18);
            ok.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold); ok.Cursor = Cursors.Hand;
            Button cancel = new FocusFreeButton(); cancel.Text = "取消"; cancel.Location = new Point(238, 80); cancel.Size = new Size(66, 28);
            StyleFlat(cancel); cancel.ForeColor = C.FG;
            ok.Click += delegate { string nm = tb.Text.Trim(); if (nm.Length > 0) { presets[selIndex].Name = nm; SavePresets(); dropProfile.Invalidate(); } dlg.Close(); };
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

        void StatItemDraw(object sender, DrawItemEventArgs e)
        {
            string[] items = (string[])((ListBox)sender).Tag;
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (SolidBrush b = new SolidBrush(sel ? C.HOVER : C.CARD)) e.Graphics.FillRectangle(b, e.Bounds);
            using (SolidBrush tb = new SolidBrush(sel ? C.ACCENT : C.FG))
                e.Graphics.DrawString(items[e.Index], e.Font, tb, e.Bounds.Left + 12, e.Bounds.Top + 3);
        }

        void ShowPicker(Panel owner, string[] items, int curIndex, Action<int> onPick)
        {
            Form pop = new Form();
            pop.FormBorderStyle = FormBorderStyle.None;
            pop.StartPosition = FormStartPosition.Manual;
            pop.ShowInTaskbar = false;
            pop.BackColor = C.BORDER;
            int w = Math.Max(owner.Width, 150);
            pop.ClientSize = new Size(w, items.Length * 24 + 2);
            pop.Location = owner.PointToScreen(new Point(0, owner.Height));
            ListBox lb = new ListBox();
            lb.BorderStyle = BorderStyle.None;
            lb.BackColor = C.CARD; lb.ForeColor = C.FG;
            lb.DrawMode = DrawMode.OwnerDrawFixed;
            lb.ItemHeight = 24;
            lb.Font = new Font("Microsoft YaHei UI", 9.5f);
            lb.Location = new Point(1, 1);
            lb.Size = new Size(w - 2, items.Length * 24);
            lb.Tag = items;
            for (int i = 0; i < items.Length; i++) lb.Items.Add(items[i]);
            lb.DrawItem += StatItemDraw;
            lb.Click += delegate { int i = lb.SelectedIndex; pop.Close(); if (i >= 0) onPick(i); };
            lb.KeyDown += delegate(object s2, KeyEventArgs ke) { if (ke.KeyCode == Keys.Escape) pop.Close(); };
            pop.Controls.Add(lb);
            pop.Deactivate += delegate { pop.Close(); };
            pop.Show(this);
            lb.Focus();
            if (curIndex >= 0 && curIndex < items.Length) lb.SelectedIndex = curIndex;
        }

        void ShowStatPopup(int kind)
        {
            if (kind == 0) { ShowDpiStagesDialog(); return; }
            string[] items;
            if (kind == 0) items = new string[] { "400", "800", "1200", "1600", "1800", "2400", "3200", "4800", "6400" };
            else if (kind == 1) items = new string[] { "125", "500", "1000" };
            else items = new string[] { "60", "120", "180", "300", "600", "900" };
            string first = statVal[kind].Text.Split(' ')[0];
            int cur = -1;
            for (int i = 0; i < items.Length; i++) if (items[i] == first) cur = i;
            ShowPicker(statBox[kind], items, cur, delegate(int i) { ApplyStat(kind, items[i]); });
        }

        void ApplyStat(int kind, string val)
        {
            string msg = kind == 0 ? "已切换 DPI：" + val : (kind == 1 ? "已切换回报率：" + val + " Hz" : "已设置休眠：" + val + " 秒");
            string err = null;
            AsWorker(delegate
            {
                try
                {
                    using (INagaDevice d = OpenDev())
                    {
                        if (kind == 0) { int v = Int32.Parse(val); d.SetDpi(v, v); }
                        else if (kind == 1) d.SetPollRate(Int32.Parse(val));
                        else d.SetSleepSeconds(Int32.Parse(val));
                    }
                }
                catch (Exception ex) { err = ex.Message; }
            });
            if (err != null) { SetStatus("设置失败：" + err, C.DANGER); return; }
            RefreshState();
            SetStatus(msg, C.ACCENT);
        }

        bool pollingBusy = false;
        void PollDevice()
        {
            if (pollingBusy) return;
            pollingBusy = true;
            try
            {
                int act = -1; int[] dpi = null; int sa = 0;
                AsWorker(delegate
                {
                    try
                    {
                        using (INagaDevice d = OpenDev())
                        {
                            if (d.ConnName == "蓝牙")
                            {
                                if (!this.ContainsFocus || DateTime.Now < nextBtPoll) { act = -1; return; }
                                nextBtPoll = DateTime.Now.AddSeconds(2);
                                act = d.ActiveProfile();
                                dpi = d.Dpi();
                                try { d.DpiStages(out sa); } catch (Exception) { }
                                return;
                            }
                            act = d.ActiveProfile();
                            dpi = d.Dpi();
                            d.DpiStages(out sa);
                        }
                    }
                    catch (Exception) { }
                });
                if (act < 0) return;
                if (act != lastPollAct) { lastPollAct = act; actStable = 0; }
                else actStable++;
                if (act != activeSlot && actStable >= 2)
                {
                    activeSlot = act; viewSlot = act;
                    lblMapSlot.Text = "槽位 " + act + " / " + presets.Count;
                    UpdateBadges();
                    RefreshState();
                    return;
                }
                if (dpi != null)
                {
                    string t = dpi[0] + " · 第" + sa + "档";
                    if (statVal[0].Text != t) statVal[0].Text = t;
                }
            }
            finally { pollingBusy = false; }
        }

        void UpdateBadges()
        {
            for (int i = 0; i < presets.Count; i++)
            {
                if (presets[i].Slot == activeSlot) { selIndex = i; break; }
            }
            dropProfile.Invalidate();
        }

        void ReloadMapping() { AsWorker(delegate { try { using (INagaDevice d = OpenDev()) { ReloadMapping(d); } } catch (Exception ex) { SetStatus("读取映射失败：" + ex.Message, C.DANGER); } }); }

        void ReloadMapping(INagaDevice d)
        {
            for (int i = 0; i < 12; i++)
            {
                try
                {
                    byte[] f = d.GetButton(viewSlot, (byte)(0x40 + i));
                    mapBtns[i].Text = "  " + (i + 1) + "    " + KeyUtil.Decode(f);
                }
                catch (Exception) { mapBtns[i].Text = "  " + (i + 1) + "    ?"; }
            }
        }

        void UsePreset(Preset p)
        {
            AsWorker(delegate {
            try
            {
                using (INagaDevice d = OpenDev())
                {
                    if (p.Slot > 0) d.SetActiveProfile(p.Slot);
                    if (d.ConnName == "蓝牙") System.Threading.Thread.Sleep(250);
                    selIndex = presets.IndexOf(p);
                    activeSlot = p.Slot; viewSlot = p.Slot;
                    int efek, rtk, brk; int[] colk;
                    if (d.ReadSlotLight(p.Slot, out efek, out rtk, out colk, out brk))
                    {
                        suppressLightApply = true;
                        SetByCode(efek);
                        if (colk.Length >= 3) palette[0] = Color.FromArgb(colk[0], colk[1], colk[2]);
                        if (colk.Length >= 6) { while (palette.Count < 2) palette.Add(palette[0]); palette[1] = Color.FromArgb(colk[3], colk[4], colk[5]); }
                        while (palette.Count < 2) palette.Add(palette[0]);
                        sldBright.Value = brk; lblBrightVal.Text = brk + "%";
                        sldSpeed.Value = Math.Max(0, Math.Min(9, rtk)); lblSpeedVal.Text = sldSpeed.Value.ToString();
                        UpdateColorRow();
                        suppressLightApply = false;
                    }
                    activeSlot = p.Slot;
                    viewSlot = p.Slot;
                    lblMapSlot.Text = "槽位 " + activeSlot + " / " + presets.Count;
                    ReloadMapping(d);
                    UpdateBadges();
                    SetStatus("已切换到：" + p.Name + (colk != null ? " 读回 eff=" + efek + " col[" + string.Join(",", Array.ConvertAll(colk, x => x.ToString())) + "] b=" + brk + " r=" + rtk : ""), C.ACCENT);
                }
            }
            catch (Exception ex) { SetStatus("失败：" + ex.Message, C.DANGER); }
            });
        }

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
            if (!supported) { SetStatus("蓝牙通道不支持板载宏（请用有线 / 2.4G 连接）", C.DANGER); return; }

            int[] macroIds = new int[0];
            int[] macroSizes = new int[0];
            int[] macroSteps = new int[0];
            int[] storage = new int[] { 0, 0, 0, 0 };
            List<MacroCodec.Step> steps = new List<MacroCodec.Step>();
            int curId = 0;
            bool curIsNew = true;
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
                using (SolidBrush b = new SolidBrush(fieldBg)) e.Graphics.FillRectangle(b, e.Bounds);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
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
                if (sel && !curIsNew) nm = (tbName.Text ?? "").Trim();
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
            tbName.Enter += delegate { nameWrap.BackColor = boxHover; tbName.BackColor = boxHover; nameWrap.Invalidate(); };
            tbName.Leave += delegate { nameWrap.BackColor = boxBg; tbName.BackColor = boxBg; nameWrap.Invalidate(); };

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
            btnRec.MouseEnter += delegate { btnRec.BackColor = accentSoftHover; };
            btnRec.MouseLeave += delegate { btnRec.BackColor = accentSoft; };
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
                b.MouseEnter += delegate { b.BackColor = boxHover; b.ForeColor = C.ACCENT; };
                b.MouseLeave += delegate { b.BackColor = boxBg; b.ForeColor = C.FG; };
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
            btnSave.MouseEnter += delegate { btnSave.BackColor = Color.FromArgb(0x5F, 0xE6, 0x48); };
            btnSave.MouseLeave += delegate { btnSave.BackColor = C.ACCENT; };
            body.Controls.Add(btnSave);

            // ---------- 状态/绘制辅助 ----------
            Action refreshInfo = null;
            Action<bool> setDirty = null;
            Action refreshSteps = null;

            refreshInfo = delegate
            {
                infoPanel.Invalidate();
                btnDel.Enabled = !curIsNew && curId > 0;
                btnDel.BackColor = boxBg;
                btnDel.ForeColor = btnDel.Enabled ? C.DANGER : Color.FromArgb(0x55, 0x5F, 0x69);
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
                if (me.Clicks != 1 || me.Button != MouseButtons.Left) return;
                EditStep(slb.SelectedIndex);
            };

            slb.KeyDown += delegate(object s2, KeyEventArgs ke)
            {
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
                if (me.Button != MouseButtons.Right) return;
                int idx = slb.IndexFromPoint(me.Location);
                if (idx < 0 || idx >= steps.Count) return;
                slb.SelectedIndex = idx; slb.Focus();
                Form pop = new DropShadowForm();
                pop.FormBorderStyle = FormBorderStyle.None; pop.ShowInTaskbar = false;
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
                Form pop = new DropShadowForm();
                pop.FormBorderStyle = FormBorderStyle.None; pop.ShowInTaskbar = false;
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
                if (idx < 0 || idx >= macroIds.Length)
                {
                    curIsNew = true; curId = 0; selIdx = -1; steps.Clear();
                    loading = true; tbName.Text = ""; loading = false;
                    dirty = false; refreshSteps(); mlb.Invalidate();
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
                curIsNew = false; curId = mid; selIdx = idx; steps = MacroCodec.Decode(md);
                loading = true; tbName.Text = MacroNames.Get(mid); loading = false;
                dirty = false;
                refreshSteps(); mlb.Invalidate();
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
                            int[] a = d.MacroIds();
                            int[] b = new int[a.Length];
                            int[] c = new int[a.Length];
                            for (int i = 0; i < a.Length; i++)
                            {
                                b[i] = d.MacroDataSize(a[i]);
                                try { c[i] = MacroCodec.Decode(d.MacroRead(a[i])).Count; } catch (Exception) { c[i] = 0; }
                            }
                            int[] st2 = d.MacroStorage();
                            macroIds = a; macroSizes = b; macroSteps = c; storage = st2;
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
                lblStorage.Text = "已存 " + macroIds.Length + " 条 · 可用 " + (storage[2] / 1024) + " KB / 总 " + (storage[1] / 1024) + " KB";
                int want = -1;
                for (int i = 0; i < macroIds.Length; i++) if (macroIds[i] == keepId) { want = i; break; }
                if (want < 0 && macroIds.Length > 0) want = 0;
                if (want >= 0)
                {
                    loading = true; mlb.SelectedIndex = want; loading = false;
                    loadMacro(want);
                }
                else
                {
                    loadMacro(-1);
                }
                mlb.Invalidate();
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
                if (curIsNew || curId <= 0) return;
                string oldName = MacroNames.Get(curId);
                if (MessageBox.Show(dlg, "删除板载宏 " + (oldName.Length > 0 ? oldName : "#" + curId) + "？绑定了它的侧键会失效。", "宏管理", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                int did = curId; string err = null;
                AsWorker(delegate
                {
                    try { using (INagaDevice d = OpenDev()) { d.MacroDelete(did); } }
                    catch (Exception ex) { err = ex.Message; }
                });
                if (err != null) { SetStatus("删除宏失败：" + err, C.DANGER); return; }
                MacroNames.Remove(did);
                dirty = false;
                SetStatus("已删除宏 " + (oldName.Length > 0 ? oldName + "（#" + did + "）" : "#" + did), C.ACCENT);
                reload(-1);
            };

            btnSave.Click += delegate
            {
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
                dirty = false;
                SetStatus("已保存宏 " + (nm.Length > 0 ? nm + "（#" + savedId + "）" : "#" + savedId) + "，" + outData.Length + " 字节", C.ACCENT);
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

            reload(-1);
            dlg.ShowDialog(this);
            ReloadMapping();
        }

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
                                int[] mi = d.MacroIds();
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
                                mapBtns[idx].Text = "  " + (idx + 1) + "    " + KeyUtil.Decode(back);
                            }
                            SetStatus("侧键 " + (idx + 1) + " 已写入槽位 " + viewSlot + "：" + KeyUtil.Decode(newFn), C.ACCENT);
                        }
                        catch (Exception ex) { SetStatus("写入失败：" + ex.Message, C.DANGER); }
                    });
                }
            }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Control.CheckForIllegalCrossThreadCalls = false;
            Application.Run(new MainForm());
        }
    }
}

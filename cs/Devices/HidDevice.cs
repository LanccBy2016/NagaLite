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

        public byte[] MacroPeek(int id, int count)
        {
            count = Math.Max(1, Math.Min(72, count));
            byte[] a = MacroCmd(0x89, 0x50, new byte[] { (byte)(id >> 8), (byte)id, 0, 0, 0, 0, (byte)count });
            int got = Math.Min((int)a[6], count);
            byte[] r = new byte[got];
            for (int i = 0; i < got; i++) r[i] = a[7 + i];
            return r;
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
                if (used) continue;
                // 再按数据大小确认该 id 确实不存在（列表偶发读空时避免覆盖已有宏）
                bool exists = true;
                try { MacroDataSize(cand); } catch (Exception) { exists = false; }
                if (!exists) id = cand;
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
}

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

    // ======================= 映射编辑对话框 =======================
    class MapEditDialog : Form
    {
        public byte[] Result;
        RadioButton rbMouse, rbKey;
        ComboBox cbMouse;
        TextBox tbCap;
        Label lblCap;
        int capUsage = 0; int capMods = 0;

        public MapEditDialog(string title, byte[] cur)
        {
            Text = "编辑映射 - " + title;
            ClientSize = new Size(380, 300);
            BackColor = C.BG; ForeColor = C.FG;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Microsoft YaHei UI", 9f);

            Label h = new Label(); h.Text = title; h.AutoSize = true;
            h.Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold);
            h.ForeColor = C.FG; h.BackColor = C.BG; h.Location = new Point(20, 16);
            Controls.Add(h);

            rbMouse = new RadioButton(); rbMouse.Text = "鼠标按键"; rbMouse.AutoSize = true;
            rbMouse.ForeColor = C.FG; rbMouse.BackColor = C.BG; rbMouse.Location = new Point(20, 60);
            rbKey = new RadioButton(); rbKey.Text = "键盘按键"; rbKey.AutoSize = true;
            rbKey.ForeColor = C.FG; rbKey.BackColor = C.BG; rbKey.Location = new Point(140, 60);
            Controls.Add(rbMouse); Controls.Add(rbKey);

            cbMouse = new ComboBox(); cbMouse.DropDownStyle = ComboBoxStyle.DropDownList;
            cbMouse.Items.AddRange(new object[] { "左键", "右键", "中键", "后退", "前进" });
            cbMouse.Location = new Point(20, 92); cbMouse.Width = 150;
            cbMouse.BackColor = C.CARD; cbMouse.ForeColor = C.FG; cbMouse.FlatStyle = FlatStyle.Flat;
            Controls.Add(cbMouse);

            tbCap = new TextBox(); tbCap.Location = new Point(20, 92); tbCap.Width = 340;
            tbCap.BackColor = C.CARD; tbCap.ForeColor = C.FG; tbCap.ReadOnly = true;
            tbCap.Text = "点这里，然后按下要绑定的按键…";
            tbCap.KeyDown += new KeyEventHandler(tbCap_KeyDown);
            Controls.Add(tbCap);

            lblCap = new Label(); lblCap.AutoSize = true; lblCap.ForeColor = C.MUTED; lblCap.BackColor = C.BG;
            lblCap.Location = new Point(20, 128);
            Controls.Add(lblCap);

            Button ok = new Button(); ok.Text = "确定"; ok.Location = new Point(180, 250); ok.Size = new Size(80, 30);
            StyleBtn(ok); ok.Click += new EventHandler(ok_Click);
            Button cancel = new Button(); cancel.Text = "取消"; cancel.Location = new Point(276, 250); cancel.Size = new Size(80, 30);
            StyleBtn(cancel); cancel.Click += new EventHandler(cancel_Click);
            Controls.Add(ok); Controls.Add(cancel);

            rbMouse.CheckedChanged += new EventHandler(toggleMode);
            rbKey.CheckedChanged += new EventHandler(toggleMode);

            // 预填
            if (KeyUtil.IsMouse(cur))
            {
                rbMouse.Checked = true;
                int idx = KeyUtil.MouseIndex(cur); if (idx < 1 || idx > 5) idx = 1;
                cbMouse.SelectedIndex = idx - 1;
            }
            else if (cur != null && cur.Length >= 7 && cur[0] == 0x02)
            {
                rbKey.Checked = true;
                capMods = cur[2]; capUsage = cur[3];
                lblCap.Text = "当前按键：" + KeyUtil.ModText(capMods) + KeyUtil.NameOf(capUsage);
                tbCap.Text = KeyUtil.ModText(capMods) + KeyUtil.NameOf(capUsage);
            }
            else { rbKey.Checked = true; }

            toggleMode(null, null);
        }

        static void StyleBtn(Button b)
        {
            b.FlatStyle = FlatStyle.Flat; b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = C.BORDER; b.BackColor = C.CARD; b.ForeColor = C.FG;
        }

        void toggleMode(object s, EventArgs e)
        {
            cbMouse.Visible = rbMouse.Checked;
            tbCap.Visible = rbKey.Checked;
            lblCap.Visible = rbKey.Checked;
            if (rbKey.Checked && capUsage == 0) lblCap.Text = "还没有捕获到按键";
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
            tbCap.Text = KeyUtil.ModText(mods) + KeyUtil.NameOf(usage);
            lblCap.Text = "已捕获：" + tbCap.Text;
        }

        void ok_Click(object s, EventArgs e)
        {
            if (rbMouse.Checked)
            {
                Result = KeyUtil.MakeMouse(cbMouse.SelectedIndex + 1);
            }
            else
            {
                if (capUsage == 0) { MessageBox.Show("请先在输入框里按下要绑定的按键"); return; }
                Result = KeyUtil.MakeKey(capMods, capUsage);
            }
            DialogResult = DialogResult.OK;
            Close();
        }
        void cancel_Click(object s, EventArgs e) { DialogResult = DialogResult.Cancel; Close(); }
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
        int selIndex = 0;
        Label[] effBtns;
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
            ClientSize = new Size(620, 598);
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
            // 顶栏
            Label title = MkLbl("NagaLite", 20f, C.FG, true, 24, 14);
            lblBatt = new Label(); lblBatt.AutoSize = false; lblBatt.Size = new Size(140, 26);
            lblBatt.Location = new Point(386, 22); lblBatt.TextAlign = ContentAlignment.MiddleRight;
            lblBatt.ForeColor = C.ACCENT; lblBatt.BackColor = C.BG; lblBatt.Font = new Font("Microsoft YaHei UI", 11f);
            lblBatt.Text = "—"; Controls.Add(lblBatt);
            lblSub = MkLbl("正在读取设备…", 9f, C.MUTED, false, 26, 56);

            // 状态卡片（可点击切换）：DPI / 回报率 / 休眠时长
            string[] names = new string[] { "DPI", "回报率", "休眠时长" };
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                Panel box = new Panel(); box.BackColor = C.CARD; box.Location = new Point(24 + i * 190, 140); box.Size = new Size(182, 54);
                box.Paint += StatPaint;
                box.Cursor = Cursors.Hand;
                box.Click += delegate { ShowStatPopup(idx); };
                Controls.Add(box);
                Label n = new Label(); n.Text = names[i]; n.AutoSize = true; n.ForeColor = C.MUTED; n.BackColor = C.CARD;
                n.Font = new Font("Microsoft YaHei UI", 8f); n.Location = new Point(10, 7); n.Cursor = Cursors.Hand;
                n.Click += delegate { ShowStatPopup(idx); };
                box.Controls.Add(n);
                Label v = new Label(); v.AutoSize = false; v.Size = new Size(150, 24); v.Location = new Point(10, 24);
                v.ForeColor = C.FG; v.BackColor = C.CARD; v.Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold);
                v.Text = "—"; v.Cursor = Cursors.Hand;
                v.Click += delegate { ShowStatPopup(idx); };
                box.Controls.Add(v);
                statVal[idx] = v;
                statBox[idx] = box;
            }

            // 灯光配置
            MkLbl("配置文件", 9f, C.MUTED, false, 24, 76);
            dropProfile = new Panel();
            dropProfile.Location = new Point(24, 98); dropProfile.Size = new Size(468, 30);
            dropProfile.BackColor = C.CARD; dropProfile.Cursor = Cursors.Hand;
            dropProfile.Font = new Font("Microsoft YaHei UI", 10f);
            dropProfile.Paint += new PaintEventHandler(DrawDropProfile);
            dropProfile.Click += delegate { ShowProfilePopup(); };
            Controls.Add(dropProfile);
            Button btnRename = new Button(); btnRename.Text = "重命名"; btnRename.Location = new Point(498, 98); btnRename.Size = new Size(98, 30);
            StyleFlat(btnRename); btnRename.Click += delegate { RenameProfile(); };
            Controls.Add(btnRename);
            presetCards = new Panel[0]; cardBadge = new Label[0];

            MkLbl("灯光", 9f, C.MUTED, false, 24, 204);
            // 自定义灯光行
            // 自定义灯光行：效果平铺选项 + 颜色 + 亮度滑条 + 应用/关/开
            string[] effNames = new string[] { "静态", "响应", "呼吸", "光谱", "波浪" };
            effBtns = new Label[5];
            for (int i = 0; i < 5; i++)
            {
                int idx = i;
                Label eb = new Label();
                eb.Text = effNames[i]; eb.AutoSize = false; eb.Size = new Size(44, 24);
                eb.TextAlign = ContentAlignment.MiddleCenter; eb.Cursor = Cursors.Hand;
                eb.Location = new Point(24 + i * 48, 228);
                eb.Font = new Font("Microsoft YaHei UI", 9f);
                eb.ForeColor = C.MUTED; eb.BackColor = C.CARD;
                eb.Click += delegate { SetEffect(idx); };
                Controls.Add(eb);
                effBtns[i] = eb;
            }
            suppressLightApply = true; SetEffect(0); suppressLightApply = false;

            swatchBar = new SwatchBar();
            Label lblColorTxt = new Label(); lblColorTxt.Text = "颜色"; lblColorTxt.AutoSize = false; lblColorTxt.Size = new Size(34, 24);
            lblColorTxt.TextAlign = ContentAlignment.MiddleLeft; lblColorTxt.Location = new Point(24, 257);
            lblColorTxt.ForeColor = C.MUTED; lblColorTxt.BackColor = C.BG; lblColorTxt.Font = new Font("Microsoft YaHei UI", 9f);
            Controls.Add(lblColorTxt);
            swatchBar.Location = new Point(60, 257); swatchBar.Size = new Size(60, 24);
            swatchBar.Pick += delegate(int ic) { EditColor(ic); };
            Controls.Add(swatchBar);
            lblColorHint = new Label(); lblColorHint.AutoSize = false; lblColorHint.Size = new Size(400, 24);
            lblColorHint.TextAlign = ContentAlignment.MiddleLeft; lblColorHint.Location = new Point(38, 260);
            lblColorHint.ForeColor = C.MUTED; lblColorHint.BackColor = C.BG; lblColorHint.Font = new Font("Microsoft YaHei UI", 9f);
            Controls.Add(lblColorHint);
            lblSpeedTxt = new Label(); lblSpeedTxt.Text = "速度"; lblSpeedTxt.AutoSize = false; lblSpeedTxt.Size = new Size(34, 22);
            lblSpeedTxt.TextAlign = ContentAlignment.MiddleLeft; lblSpeedTxt.Location = new Point(24, 315);
            lblSpeedTxt.ForeColor = C.FG; lblSpeedTxt.BackColor = C.BG; lblSpeedTxt.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            Controls.Add(lblSpeedTxt);
            sldSpeed = new MiniSlider();
            sldSpeed.Max = 9; sldSpeed.Value = 0;
            sldSpeed.Location = new Point(60, 315); sldSpeed.Size = new Size(300, 22);
            sldSpeed.ValueChanged += delegate { if (lblSpeedVal != null) lblSpeedVal.Text = (selEffect == 1 || selEffect == 4) ? sldSpeed.Value.ToString() : "-"; if (!suppressLightApply) RestartLightTimer(); };
            Controls.Add(sldSpeed);
            lblSpeedVal = new Label(); lblSpeedVal.Text = "0"; lblSpeedVal.AutoSize = false; lblSpeedVal.Size = new Size(26, 22);
            lblSpeedVal.TextAlign = ContentAlignment.MiddleRight; lblSpeedVal.Location = new Point(368, 315);
            lblSpeedVal.ForeColor = C.ACCENT; lblSpeedVal.BackColor = C.BG; lblSpeedVal.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            Controls.Add(lblSpeedVal);
            UpdateColorRow();

            Label lblBright = new Label();
            lblBright.Text = "亮度"; lblBright.AutoSize = false; lblBright.Size = new Size(34, 22);
            lblBright.TextAlign = ContentAlignment.MiddleLeft;
            lblBright.Location = new Point(24, 289);
            lblBright.ForeColor = C.MUTED; lblBright.BackColor = C.BG;
            lblBright.Font = new Font("Microsoft YaHei UI", 9f);
            Controls.Add(lblBright);

            sldBright = new MiniSlider();
            sldBright.Location = new Point(60, 289); sldBright.Size = new Size(300, 22);
            sldBright.Value = 33;
            sldBright.ValueChanged += delegate { lblBrightVal.Text = sldBright.Value + "%"; if (!suppressLightApply) RestartLightTimer(); };
            Controls.Add(sldBright);

            lblBrightVal = new Label();
            lblBrightVal.Text = "33%"; lblBrightVal.AutoSize = false; lblBrightVal.Size = new Size(36, 22);
            lblBrightVal.TextAlign = ContentAlignment.MiddleRight;
            lblBrightVal.Location = new Point(368, 289);
            lblBrightVal.ForeColor = C.FG; lblBrightVal.BackColor = C.BG;
            lblBrightVal.Font = new Font("Microsoft YaHei UI", 9f);
            Controls.Add(lblBrightVal);



            MkLbl("按键映射（板载配置）", 9f, C.MUTED, false, 24, 342);

            lblMapSlot = new Label();
            lblMapSlot.Text = "槽位 —"; lblMapSlot.AutoSize = false; lblMapSlot.Size = new Size(150, 22);
            lblMapSlot.TextAlign = ContentAlignment.MiddleRight;
            lblMapSlot.Location = new Point(438, 339);
            lblMapSlot.ForeColor = C.MUTED; lblMapSlot.BackColor = C.BG;
            lblMapSlot.Font = new Font("Microsoft YaHei UI", 9f);
            Controls.Add(lblMapSlot);

            for (int i = 0; i < 12; i++)
            {
                int idx = i;
                Button b = new Button(); b.Text = (i + 1).ToString(); b.Tag = i;
                int col = i % 3, row = i / 3;
                b.Location = new Point(24 + col * 194, 372 + row * 43); b.Size = new Size(188, 35);
                StyleFlat(b);
                b.TextAlign = ContentAlignment.MiddleLeft;
                b.Font = new Font("Microsoft YaHei UI", 9.5f);
                b.Click += delegate { EditMapping(idx); };
                Controls.Add(b);
                mapBtns[i] = b;
            }

            // 状态 + 刷新
            lblStatus = new Label(); lblStatus.AutoSize = false; lblStatus.Size = new Size(440, 22);
            lblStatus.Location = new Point(24, 550); lblStatus.ForeColor = C.MUTED; lblStatus.BackColor = C.BG;
            lblStatus.Font = new Font("Microsoft YaHei UI", 9f); lblStatus.Text = "";
            Controls.Add(lblStatus);

            Button btnRefresh = new Button(); btnRefresh.Text = "刷新状态"; btnRefresh.Location = new Point(508, 546); btnRefresh.Size = new Size(88, 28);
            StyleFlat(btnRefresh); btnRefresh.Click += delegate { RefreshState(); };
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
                if (e.Button == MouseButtons.Left && e.Y < 76) DragWindow();
            };
            title.MouseDown += drag; lblSub.MouseDown += drag; lblBatt.MouseDown += drag;
        }

        void StatPaint(object s, PaintEventArgs e)
        {
            Panel p = (Panel)s;
            using (Pen pen = new Pen(C.BORDER)) e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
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
                effBtns[i].BackColor = on ? C.HOVER : C.CARD;
                effBtns[i].ForeColor = on ? C.ACCENT : C.MUTED;
                effBtns[i].Font = new Font("Microsoft YaHei UI", 9f, on ? FontStyle.Bold : FontStyle.Regular);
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
            using (SolidBrush b = new SolidBrush(C.CARD)) g.FillRectangle(b, r);
            using (Pen pen = new Pen(C.BORDER)) g.DrawRectangle(pen, 0, 0, r.Width - 1, r.Height - 1);
            if (selIndex < 0 || selIndex >= presets.Count) return;
            Preset p = presets[selIndex];
            Color sw = SwatchColor(p);
            using (SolidBrush b = new SolidBrush(sw)) g.FillEllipse(b, 12, (r.Height - 12) / 2, 12, 12);
            string text = (selIndex + 1) + "   " + p.Name;
            using (SolidBrush tb = new SolidBrush(C.FG))
                g.DrawString(text, dropProfile.Font, tb, 30, (r.Height - dropProfile.Font.GetHeight()) / 2f);
            using (SolidBrush tb = new SolidBrush(C.ACCENT))
                g.DrawString("当前", dropProfile.Font, tb, r.Width - 96, (r.Height - dropProfile.Font.GetHeight()) / 2f);
            using (Pen pen = new Pen(C.MUTED, 2f))
            {
                int cx = r.Width - 22, cy = r.Height / 2;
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
            pop.ClientSize = new Size(dropProfile.Width, presets.Count * 26 + 2);
            pop.Location = dropProfile.PointToScreen(new Point(0, dropProfile.Height));
            ListBox lb = new ListBox();
            lb.BorderStyle = BorderStyle.None;
            lb.BackColor = C.CARD; lb.ForeColor = C.FG;
            lb.DrawMode = DrawMode.OwnerDrawFixed;
            lb.ItemHeight = 26;
            lb.Font = dropProfile.Font;
            lb.Location = new Point(1, 1);
            lb.Size = new Size(pop.ClientSize.Width - 2, presets.Count * 26);
            for (int i = 0; i < presets.Count; i++) lb.Items.Add(presets[i].Name);
            lb.DrawItem += new DrawItemEventHandler(DrawProfileItem);
            lb.Click += delegate { int i = lb.SelectedIndex; pop.Close(); if (i >= 0 && i < presets.Count) UsePreset(presets[i]); };
            lb.KeyDown += delegate(object s2, KeyEventArgs ke) { if (ke.KeyCode == Keys.Escape) pop.Close(); };
            pop.Controls.Add(lb);
            pop.Deactivate += delegate { pop.Close(); };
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
            if (p.Slot == activeSlot)
                using (SolidBrush tb = new SolidBrush(C.ACCENT))
                    e.Graphics.DrawString("当前", e.Font, tb, e.Bounds.Right - 44, e.Bounds.Top + (e.Bounds.Height - e.Font.GetHeight()) / 2f);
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
            Button ok = new Button(); ok.Text = "确定"; ok.Location = new Point(166, 80); ok.Size = new Size(66, 28);
            ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0;
            ok.BackColor = C.ACCENT; ok.ForeColor = Color.FromArgb(0x10, 0x14, 0x18);
            ok.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold); ok.Cursor = Cursors.Hand;
            Button cancel = new Button(); cancel.Text = "取消"; cancel.Location = new Point(238, 80); cancel.Size = new Size(66, 28);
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

            Button cancel = new Button(); cancel.Text = "取消"; cancel.Location = new Point(160, 292); cancel.Size = new Size(68, 28);
            StyleFlat(cancel); cancel.ForeColor = C.FG; cancel.Region = RoundRegion(new Rectangle(0, 0, 68, 28), 8);
            Button ok = new Button(); ok.Text = "写入"; ok.Location = new Point(236, 292); ok.Size = new Size(84, 28);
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
            Button ok = new Button(); ok.Text = "确定"; ok.Location = new Point(168, 292); ok.Size = new Size(60, 26);
            ok.FlatStyle = FlatStyle.Flat; ok.FlatAppearance.BorderSize = 0;
            ok.BackColor = C.ACCENT; ok.ForeColor = Color.FromArgb(0x10, 0x14, 0x18); ok.Cursor = Cursors.Hand;
            Button cancel = new Button(); cancel.Text = "取消"; cancel.Location = new Point(236, 292); cancel.Size = new Size(52, 26);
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
                effBtns[i].BackColor = on ? C.HOVER : C.CARD;
                effBtns[i].ForeColor = on ? C.ACCENT : C.MUTED;
                effBtns[i].Font = new Font("Microsoft YaHei UI", 9f, on ? FontStyle.Bold : FontStyle.Regular);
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
            swatchBar.Location = any ? new Point(60, 257) : new Point(-400, -400);
            swatchBar.Invalidate();
            bool hasSpeed = (selEffect == 1 || selEffect == 4);
            lblColorHint.Visible = true;
            lblColorHint.Text = "无需配置";
            lblColorHint.Location = any ? new Point(-400, -400) : new Point(60, 257);
            if (!any) lblColorHint.Text = lampOff ? "关灯（效果码 0，亮度写 0）" : "该灯效由固件自带，不需要配色";
            if (lblSpeedTxt != null)
            {
                lblSpeedTxt.Visible = true; lblSpeedVal.Visible = true;
                lblSpeedTxt.Location = new Point(24, 315);
                sldSpeed.Location = new Point(60, 315);
                lblSpeedVal.Location = new Point(368, 315);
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

        void EditMapping(int idx)
        {
            byte btn = (byte)(0x40 + idx);
            byte[] cur = null;
            bool readFailed = false;
            AsWorker(delegate
            {
                try { using (INagaDevice d = OpenDev()) { cur = d.GetButton(viewSlot, btn); } }
                catch (Exception ex) { SetStatus("读取失败：" + ex.Message, C.DANGER); readFailed = true; }
            });
            if (readFailed) return;

            using (MapEditDialog dlg = new MapEditDialog("侧键 " + (idx + 1) + "（槽位 " + viewSlot + "）", cur))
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

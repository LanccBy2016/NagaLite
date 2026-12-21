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
            byte st;
            byte[] pl = ExchangeRaw(cls, id, p6, p7, payload, out st);
            if (st != 0x02)
                throw new Exception("蓝牙命令失败，状态 0x" + st.ToString("x2"));
            return pl;
        }

        byte[] ExchangeRaw(byte cls, byte id, byte p6, byte p7, byte[] payload, out byte status)
        {
            status = 0;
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
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(1500);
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
                            status = fr[7];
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
            else throw new Exception("蓝牙模式不能绑定宏或这种按键动作（固件只支持鼠标按键/键盘按键，请用有线 / 2.4G 设置）");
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

        // 实测（Naga Pro 蓝牙 PID 0x0092）：协议 30 没有宏存储命令（class 0x06 / 0x04 全返回 0x05 不支持，扫描 0x00~0x40 无宏类），板载宏与名称只能在有线 / 2.4G 下读写
        public bool MacroSupported { get { return false; } }
        public int[] MacroStorage() { throw new NotSupportedException("蓝牙模式不支持板载宏（固件不提供宏存储命令，请用有线 / 2.4G 连接）"); }
        public int[] MacroIds() { throw new NotSupportedException("蓝牙模式不支持板载宏（固件不提供宏存储命令，请用有线 / 2.4G 连接）"); }
        public int MacroDataSize(int id) { throw new NotSupportedException("蓝牙模式不支持板载宏（固件不提供宏存储命令，请用有线 / 2.4G 连接）"); }
        public byte[] MacroRead(int id) { throw new NotSupportedException("蓝牙模式不支持板载宏（固件不提供宏存储命令，请用有线 / 2.4G 连接）"); }
        public byte[] MacroPeek(int id, int count) { throw new NotSupportedException("蓝牙模式不支持板载宏（固件不提供宏存储命令，请用有线 / 2.4G 连接）"); }
        public int MacroWrite(byte[] data) { throw new NotSupportedException("蓝牙模式不支持板载宏（固件不提供宏存储命令，请用有线 / 2.4G 连接）"); }
        public void MacroWriteTo(int id, byte[] data) { throw new NotSupportedException("蓝牙模式不支持板载宏（固件不提供宏存储命令，请用有线 / 2.4G 连接）"); }
        public void MacroDelete(int id) { throw new NotSupportedException("蓝牙模式不支持板载宏（固件不提供宏存储命令，请用有线 / 2.4G 连接）"); }

        public void Dispose()
        {
            try { if (_svc != null) _svc.Dispose(); } catch (Exception) { }
        }
    }
}

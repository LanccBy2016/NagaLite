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
}

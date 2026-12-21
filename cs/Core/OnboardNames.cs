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
    // ======================= 板载名称容器（隐藏宏 + 延时事件编码） =======================
    // 把配置名与宏名打包成文本，逐字节编码为合法延时事件（11 xx），写进一条不出现在界面、不允许绑定的保留宏
    static class OnboardNames
    {
        public const string Magic = "NLN1";

        public static string CleanName(string name)
        {
            if (name == null) return "";
            return name.Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        public static byte[] BuildPayload(Dictionary<int, string> profiles, Dictionary<int, string> macros)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append(Magic).Append("\n");
            if (profiles != null)
            {
                List<int> ks = new List<int>(profiles.Keys); ks.Sort();
                for (int i = 0; i < ks.Count; i++)
                {
                    string nm = CleanName(profiles[ks[i]]);
                    if (nm.Length > 0) sb.Append("P").Append(ks[i]).Append("=").Append(nm).Append("\n");
                }
            }
            if (macros != null)
            {
                List<int> ks = new List<int>(macros.Keys); ks.Sort();
                for (int i = 0; i < ks.Count; i++)
                {
                    string nm = CleanName(macros[ks[i]]);
                    if (nm.Length > 0) sb.Append("M").Append(ks[i]).Append("=").Append(nm).Append("\n");
                }
            }
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        public static bool ParsePayload(byte[] payload, out Dictionary<int, string> profiles, out Dictionary<int, string> macros)
        {
            profiles = new Dictionary<int, string>();
            macros = new Dictionary<int, string>();
            if (payload == null || payload.Length == 0) return false;
            string[] lines = Encoding.UTF8.GetString(payload).Split('\n');
            if (lines.Length == 0 || lines[0].Trim() != Magic) return false;
            bool any = false;
            for (int i = 1; i < lines.Length; i++)
            {
                string ln = lines[i].Trim('\r', ' ', '\t');
                if (ln.Length == 0) continue;
                if (ln.Length < 3) return false;
                int eq = ln.IndexOf('=');
                if (eq <= 1) return false;
                char t = ln[0];
                int id;
                if (!Int32.TryParse(ln.Substring(1, eq - 1), out id)) return false;
                string nm = CleanName(ln.Substring(eq + 1));
                if (nm.Length == 0) continue;
                if (t == 'P' && id >= 1 && id <= 5) { profiles[id] = nm; any = true; }
                else if (t == 'M' && id >= 1 && id <= 65535) { macros[id] = nm; any = true; }
                else return false;
            }
            return any;
        }

        public static byte[] EncodeEvents(byte[] payload)
        {
            byte[] e = new byte[payload.Length * 2];
            for (int i = 0; i < payload.Length; i++) { e[i * 2] = 0x11; e[i * 2 + 1] = payload[i]; }
            return e;
        }

        public static bool LooksLikeHead(byte[] head)
        {
            if (head == null || head.Length < 8) return false;
            if (head[0] != 0x11 || head[2] != 0x11 || head[4] != 0x11 || head[6] != 0x11) return false;
            return head[1] == (byte)'N' && head[3] == (byte)'L' && head[5] == (byte)'N' && head[7] == (byte)'1';
        }

        public static byte[] PayloadFromEvents(byte[] events)
        {
            if (events == null || events.Length < 8 || events.Length % 2 != 0) return null;
            byte[] p = new byte[events.Length / 2];
            for (int i = 0; i < p.Length; i++)
            {
                if (events[i * 2] != 0x11) return null;
                p[i] = events[i * 2 + 1];
            }
            return p;
        }
    }
}

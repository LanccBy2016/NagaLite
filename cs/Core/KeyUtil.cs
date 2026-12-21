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
        public static bool IsMacroFn(byte[] f)
        {
            return f != null && f.Length >= 7 && (f[0] == 0x03 || f[0] == 0x04 || f[0] == 0x05 || f[0] == 0x0F);
        }
        public static int MacroIdOf(byte[] f) { return (f[2] << 8) | f[3]; }
        static bool MacroMissing(byte[] f, HashSet<int> knownMacros)
        {
            return knownMacros != null && !knownMacros.Contains(MacroIdOf(f));
        }
        public static string Decode(byte[] f) { return Decode(f, null); }
        public static string Decode(byte[] f, HashSet<int> knownMacros)
        {
            if (f == null || f.Length < 7) return "?";
            if (f[0] == 0x01) { return MouseName(f[2]); }
            if (f[0] == 0x02) { return ModText(f[2]) + NameOf(f[3]); }
            if (f[0] == 0x06) return f[2] == 1 ? "DPI+" : (f[2] == 2 ? "DPI-" : "DPI操作");
            if (f[0] == 0x07) { if (f[2] == 04) return "下一配置"; if (f[2] == 1) return "上一配置"; return "配置操作"; }
            if (f[0] == 0x0E) return "Turbo";
            if (f[0] == 0x03) { int mid = (f[2] << 8) | f[3]; int n = f[4] < 1 ? 1 : f[4]; if (MacroMissing(f, knownMacros)) return "宏（已删除）"; return "宏 " + MacroNames.Tag(mid) + (n > 1 ? " ×" + n : ""); }
            if (f[0] == 0x04) { if (MacroMissing(f, knownMacros)) return "宏（已删除）"; return "宏 " + MacroNames.Tag((f[2] << 8) | f[3]) + "（按住）"; }
            if (f[0] == 0x05) { if (MacroMissing(f, knownMacros)) return "宏（已删除）"; return "宏 " + MacroNames.Tag((f[2] << 8) | f[3]) + "（切换）"; }
            if (f[0] == 0x0F) { if (MacroMissing(f, knownMacros)) return "宏（已删除）"; return "宏序列 " + MacroNames.Tag((f[2] << 8) | f[3]); }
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
}

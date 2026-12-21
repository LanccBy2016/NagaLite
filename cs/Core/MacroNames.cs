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
    // ======================= 宏名称（内存缓存；名称持久化在鼠标板载隐藏宏，不写本地文件） =======================
    static class MacroNames
    {
        // 宏名只存内存；持久化在鼠标板载的隐藏名称宏里（OnboardNames），不写任何本地文件
        static Dictionary<string, string> _map = new Dictionary<string, string>();
        static string Key(int id) { return id.ToString(); }
        public static void EnsureLoaded() { if (_map == null) _map = new Dictionary<string, string>(); }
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
        }
        public static void Set(int slot, int id, string name) { Set(id, name); }
        public static void Remove(int id)
        {
            EnsureLoaded();
            _map.Remove(Key(id));
        }
        public static void Remove(int slot, int id) { Remove(id); }
        public static Dictionary<int, string> Dump()
        {
            EnsureLoaded();
            Dictionary<int, string> d = new Dictionary<int, string>();
            foreach (KeyValuePair<string, string> kv in _map)
            {
                int id;
                if (Int32.TryParse(kv.Key, out id) && kv.Value.Length > 0) d[id] = kv.Value;
            }
            return d;
        }
        public static void ReplaceAll(Dictionary<int, string> names)
        {
            _map = new Dictionary<string, string>();
            if (names != null)
                foreach (KeyValuePair<int, string> kv in names)
                {
                    string nm = OnboardNames.CleanName(kv.Value);
                    if (nm.Length > 0) _map[Key(kv.Key)] = nm;
                }
        }
    }
}

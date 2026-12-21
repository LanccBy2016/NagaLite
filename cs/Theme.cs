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
}

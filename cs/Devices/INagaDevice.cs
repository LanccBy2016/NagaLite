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
        byte[] MacroPeek(int id, int count);
        int MacroWrite(byte[] data);
        void MacroWriteTo(int id, byte[] data);
        void MacroDelete(int id);
    }
}

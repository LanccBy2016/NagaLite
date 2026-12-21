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
    partial class MainForm : Form
    {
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

        HashSet<int> KnownMacroIds(INagaDevice d)
        {
            HashSet<int> known = new HashSet<int>();
            if (!d.MacroSupported) return null;
            int[] raw = d.MacroIds();
            for (int i = 0; i < raw.Length; i++) if (!IsNamesMacroId(d, raw[i])) known.Add(raw[i]);
            return known;
        }

        void ReloadMapping(INagaDevice d)
        {
            HashSet<int> known = null;
            try { known = KnownMacroIds(d); } catch (Exception) { known = null; }
            for (int i = 0; i < 12; i++)
            {
                try
                {
                    byte[] f = d.GetButton(viewSlot, (byte)(0x40 + i));
                    mapBtns[i].Text = "  " + (i + 1) + "    " + KeyUtil.Decode(f, known);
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
    }
}

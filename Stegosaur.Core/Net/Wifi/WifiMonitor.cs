using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Stegosaur.Core.Diagnostics;

namespace Stegosaur.Core.Net.Wifi;

public class WifiMonitor : IDisposable
{
    private IntPtr _handle = IntPtr.Zero;
    private WlanApi.WLAN_NOTIFICATION_CALLBACK? _callback; // Keep ref to prevent GC
    private bool _isListening;

    public event Action<WifiEvent>? OnWifiEvent;

    public WifiMonitor()
    {
        try
        {
            uint negotiatedVersion;
            var result = WlanApi.WlanOpenHandle(WlanApi.WLAN_CLIENT_VERSION_VISTA, IntPtr.Zero, out negotiatedVersion, out _handle);
            if (result != 0)
            {
                _handle = IntPtr.Zero;
            }
        }
        catch
        {
            // Wlanapi.dll might not be present (e.g. Server Core without Wireless feature)
            _handle = IntPtr.Zero;
        }
    }

    public WifiInfo? GetStatus()
    {
        if (_handle == IntPtr.Zero) return null;

        IntPtr pInterfaceList = IntPtr.Zero;
        try
        {
            var result = WlanApi.WlanEnumInterfaces(_handle, IntPtr.Zero, out pInterfaceList);
            if (result != 0) return null;

            var list = Marshal.PtrToStructure<WlanApi.WLAN_INTERFACE_INFO_LIST>(pInterfaceList);
            var currentPtr = new IntPtr(pInterfaceList.ToInt64() + Marshal.OffsetOf(typeof(WlanApi.WLAN_INTERFACE_INFO_LIST), "InterfaceInfo").ToInt64());

            for (int i = 0; i < list.dwNumberOfItems; i++)
            {
                var info = Marshal.PtrToStructure<WlanApi.WLAN_INTERFACE_INFO>(currentPtr);
                
                // Only look for connected interfaces
                if (info.isState == WlanApi.WLAN_INTERFACE_STATE.wlan_interface_state_connected)
                {
                    return GetInterfaceStatus(info.InterfaceGuid, info.strInterfaceDescription);
                }

                currentPtr = new IntPtr(currentPtr.ToInt64() + Marshal.SizeOf(typeof(WlanApi.WLAN_INTERFACE_INFO)));
            }
        }
        finally
        {
            if (pInterfaceList != IntPtr.Zero)
                WlanApi.WlanFreeMemory(pInterfaceList);
        }

        return null;
    }

    private WifiInfo? GetInterfaceStatus(Guid interfaceGuid, string description)
    {
        IntPtr pData = IntPtr.Zero;
        IntPtr pChannelData = IntPtr.Zero;
        try
        {
            // Get Connection Attributes
            uint dataSize;
            WlanApi.WLAN_OPCODE_VALUE_TYPE opcodeType;
            var result = WlanApi.WlanQueryInterface(_handle, ref interfaceGuid, WlanApi.WLAN_INTF_OPCODE.wlan_intf_opcode_current_connection, IntPtr.Zero, out dataSize, out pData, out opcodeType);
            
            if (result != 0) return null;

            var attr = Marshal.PtrToStructure<WlanApi.WLAN_CONNECTION_ATTRIBUTES>(pData);

            // Get Channel
            int channel = 0;
            var resultChannel = WlanApi.WlanQueryInterface(_handle, ref interfaceGuid, WlanApi.WLAN_INTF_OPCODE.wlan_intf_opcode_channel_number, IntPtr.Zero, out dataSize, out pChannelData, out opcodeType);
            if (resultChannel == 0 && dataSize == 4)
            {
                channel = Marshal.ReadInt32(pChannelData);
            }

            // Parse BSSID
            var bssid = BitConverter.ToString(attr.wlanAssociationAttributes.dot11Bssid).Replace("-", ":");

            // Parse SSID
            var ssidLen = (int)attr.wlanAssociationAttributes.dot11Ssid.uSSIDLength;
            var ssid = Encoding.ASCII.GetString(attr.wlanAssociationAttributes.dot11Ssid.ucSSID, 0, ssidLen);

            // Parse PHY Type
            var phyType = GetPhyTypeName(attr.wlanAssociationAttributes.dot11PhyType);

            // Parse Band
            var band = GetBandFromChannel(channel);

            // Parse Security
            var security = $"{attr.wlanSecurityAttributes.dot11AuthAlgorithm}/{attr.wlanSecurityAttributes.dot11CipherAlgorithm}";

            return new WifiInfo(
                InterfaceDescription: description,
                Ssid: ssid,
                Bssid: bssid,
                PhyType: phyType,
                SignalQuality: (int)attr.wlanAssociationAttributes.wlanSignalQuality,
                RxRateMbps: (int)(attr.wlanAssociationAttributes.ulRxRate / 1000), // kbps -> Mbps
                TxRateMbps: (int)(attr.wlanAssociationAttributes.ulTxRate / 1000),
                Channel: channel,
                Band: band,
                Security: security,
                State: attr.isState.ToString().Replace("wlan_interface_state_", "")
            );
        }
        catch
        {
            return null;
        }
        finally
        {
            if (pData != IntPtr.Zero) WlanApi.WlanFreeMemory(pData);
            if (pChannelData != IntPtr.Zero) WlanApi.WlanFreeMemory(pChannelData);
        }
    }

    public void StartMonitoring()
    {
        if (_handle == IntPtr.Zero || _isListening) return;

        _callback = new WlanApi.WLAN_NOTIFICATION_CALLBACK(OnNotification);
        WlanApi.WLAN_NOTIFICATION_SOURCE prevSource;
        
        var result = WlanApi.WlanRegisterNotification(
            _handle,
            WlanApi.WLAN_NOTIFICATION_SOURCE.ACM,
            false,
            _callback,
            IntPtr.Zero,
            IntPtr.Zero,
            out prevSource);

        if (result == 0)
        {
            _isListening = true;
        }
    }

    private void OnNotification(ref WlanApi.WLAN_NOTIFICATION_DATA data, IntPtr context)
    {
        if (data.NotificationSource != WlanApi.WLAN_NOTIFICATION_SOURCE.ACM) return;

        string eventType = "";
        string details = "";
        string? reason = null;

        switch (data.NotificationCode)
        {
            case WlanApi.wlan_notification_acm_connection_complete:
                eventType = "Connected";
                details = ParseConnectionNotification(data.pData, out reason);
                break;
            case WlanApi.wlan_notification_acm_disconnected:
                eventType = "Disconnected";
                details = ParseConnectionNotification(data.pData, out reason);
                break;
            case WlanApi.wlan_notification_acm_roaming_start:
                eventType = "Roaming Start";
                details = ParseConnectionNotification(data.pData, out reason);
                break;
            case WlanApi.wlan_notification_acm_roaming_end:
                eventType = "Roaming End";
                details = ParseConnectionNotification(data.pData, out reason);
                break;
            default:
                return;
        }

        OnWifiEvent?.Invoke(new WifiEvent(DateTimeOffset.UtcNow, eventType, details, reason));
    }

    private string ParseConnectionNotification(IntPtr pData, out string? reasonCode)
    {
        reasonCode = null;
        if (pData == IntPtr.Zero) return "";

        try
        {
            var data = Marshal.PtrToStructure<WlanApi.WLAN_CONNECTION_NOTIFICATION_DATA>(pData);
            
            var ssidLen = (int)data.dot11Ssid.uSSIDLength;
            var ssid = Encoding.ASCII.GetString(data.dot11Ssid.ucSSID, 0, ssidLen);
            
            reasonCode = data.wlanReasonCode.ToString();
            
            return $"SSID: {ssid}, Profile: {data.strProfileName}";
        }
        catch
        {
            return "Error parsing notification data";
        }
    }

    private string GetPhyTypeName(WlanApi.DOT11_PHY_TYPE phyType)
    {
        return phyType switch
        {
            WlanApi.DOT11_PHY_TYPE.dot11_phy_type_he => "Wi-Fi 6 (802.11ax)",
            WlanApi.DOT11_PHY_TYPE.dot11_phy_type_vht => "Wi-Fi 5 (802.11ac)",
            WlanApi.DOT11_PHY_TYPE.dot11_phy_type_ht => "Wi-Fi 4 (802.11n)",
            WlanApi.DOT11_PHY_TYPE.dot11_phy_type_ofdm => "802.11a/g",
            WlanApi.DOT11_PHY_TYPE.dot11_phy_type_hrdsss => "802.11b",
            WlanApi.DOT11_PHY_TYPE.dot11_phy_type_eht => "Wi-Fi 7 (802.11be)",
            _ => phyType.ToString().Replace("dot11_phy_type_", "")
        };
    }

    private string GetBandFromChannel(int channel)
    {
        if (channel >= 1 && channel <= 14) return "2.4 GHz";
        if (channel >= 36 && channel <= 177) return "5 GHz";
        if (channel >= 180) return "6 GHz";
        return "Unknown";
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
        {
            WlanApi.WlanCloseHandle(_handle, IntPtr.Zero);
            _handle = IntPtr.Zero;
        }
    }
}

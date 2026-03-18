using System;

namespace Stegosaur.Core.Diagnostics;

public sealed record WifiInfo(
    string InterfaceDescription,
    string Ssid,
    string Bssid,
    string PhyType,
    int SignalQuality, // 0-100
    int RxRateMbps,
    int TxRateMbps,
    int Channel,
    string Band, // 2.4GHz, 5GHz, 6GHz
    string Security,
    string State
);

public sealed record WifiEvent(
    DateTimeOffset Timestamp,
    string EventType, // Connected, Disconnected, Roaming Start, Roaming End
    string Details,
    string? Reason = null
);

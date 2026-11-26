using System.Text.Json;
using System.Text.Json.Serialization;
using Gurux.DLMS;
using Gurux.DLMS.Enums;
using Gurux.DLMS.Secure;

internal sealed class MeterConfiguration
{
    [JsonRequired] public string Name { get; set; } = "";
    [JsonRequired] public string Manufacturer { get; set; } = "";
    public long? SerialNumber { get; set; }
    public string? SerialNumberFormula { get; set; }
    [JsonRequired] public string Host { get; set; } = "";
    [JsonRequired] public int Port { get; set; }
    [JsonRequired] public string InterfaceType { get; set; } = "";
    [JsonRequired] public bool? UseLogicalNameReferencing { get; set; }
    [JsonRequired] public string Authentication { get; set; } = "";
    public string PasswordEnvironmentVariable { get; set; } = "";
    public string? TimeZoneId { get; set; }
    [JsonRequired] public int ClientAddress { get; set; }
    [JsonRequired] public int LogicalServerAddress { get; set; }
    public int? PhysicalAddress { get; set; }
    public int? ServerAddress { get; set; }
    public int InactivityTimeout { get; set; }
    public ushort? MaxPduSize { get; set; }
    public ushort? HdlcMaxInfoTransmit { get; set; }
    public ushort? HdlcMaxInfoReceive { get; set; }
    public byte? HdlcWindowTransmit { get; set; }
    public byte? HdlcWindowReceive { get; set; }
    public byte? GbtWindowSize { get; set; }
    public int FrameDelay { get; set; }
    public int ObjectDelay { get; set; }

    public static MeterConfiguration Load(string? name)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "meters.json");
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        var file = JsonSerializer.Deserialize<MeterFile>(File.ReadAllText(path), options)
            ?? throw new InvalidDataException("meters.json is empty.");
        if (file.Meters is null || file.Meters.Count == 0 || file.Meters.Any(m => m is null))
            throw new InvalidDataException("meters.json must contain at least one meter.");
        if (file.Meters.Any(m => string.IsNullOrWhiteSpace(m.Name)) ||
            file.Meters.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != file.Meters.Count)
            throw new InvalidDataException("Meter names must be nonempty and unique (case-insensitive).");
        MeterConfiguration meter = name is null ? file.Meters[0] :
            file.Meters.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException($"Meter '{name}' was not found in meters.json.");
        meter.Validate();
        return meter;
    }

    private void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host) || Port is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(Manufacturer) || UseLogicalNameReferencing is null ||
            ClientAddress is < 1 or > 16383 || LogicalServerAddress is < 0 or > 16383)
            throw new InvalidDataException($"Meter '{Name}' has missing or invalid endpoint, manufacturer, referencing or address settings.");
        if (!string.Equals(InterfaceType, "HDLC", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(InterfaceType, "WRAPPER", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Meter '{Name}': InterfaceType must be HDLC or WRAPPER for TCP.");
        if (!string.Equals(Authentication, "None", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(Authentication, "Low", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Meter '{Name}': Authentication must be None or Low; other modes require additional security configuration.");
        if (Authentication.Equals("Low", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(PasswordEnvironmentVariable))
            throw new InvalidDataException($"Meter '{Name}': PasswordEnvironmentVariable is required for Low authentication.");
        if (ServerAddress is <= 0 or > 0x0FFFFFFF || PhysicalAddress is < 0 or >= 0x4000 ||
            (ServerAddress is null && PhysicalAddress is null &&
             (SerialNumber is null or <= 0 || !string.Equals(SerialNumberFormula, "GuruxDefault", StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException($"Meter '{Name}': configure a valid ServerAddress, PhysicalAddress, or SerialNumber with SerialNumberFormula 'GuruxDefault'.");
        if (MaxPduSize is < 64 || HdlcMaxInfoTransmit is < 32 or > 2030 ||
            HdlcMaxInfoReceive is < 32 or > 2030 || HdlcWindowTransmit is < 1 or > 7 ||
            HdlcWindowReceive is < 1 or > 7 || GbtWindowSize is < 1 or > 63 ||
            FrameDelay < 0 || ObjectDelay < 0 || InactivityTimeout < 0)
            throw new InvalidDataException($"Meter '{Name}' has an invalid PDU, HDLC, GBT or delay setting.");
    }

    public int GetServerAddress()
    {
        if (ServerAddress is int server) return server;
        if (PhysicalAddress is int physical) return GXDLMSClient.GetServerAddress(LogicalServerAddress, physical);
        return GXDLMSClient.GetServerAddressFromSerialNumber(SerialNumber!.Value, LogicalServerAddress);
    }

    public GXDLMSSecureClient CreateClient(string? password)
    {
        var client = new GXDLMSSecureClient(UseLogicalNameReferencing!.Value, ClientAddress, GetServerAddress(),
            Enum.Parse<Gurux.DLMS.Enums.Authentication>(Authentication, true), password,
            Enum.Parse<Gurux.DLMS.Enums.InterfaceType>(InterfaceType, true));
        if (MaxPduSize is ushort pdu) client.MaxReceivePDUSize = pdu;
        if (HdlcMaxInfoTransmit is ushort tx) client.HdlcSettings.MaxInfoTX = tx;
        if (HdlcMaxInfoReceive is ushort rx) client.HdlcSettings.MaxInfoRX = rx;
        if (HdlcWindowTransmit is byte txWindow) client.HdlcSettings.WindowSizeTX = txWindow;
        if (HdlcWindowReceive is byte rxWindow) client.HdlcSettings.WindowSizeRX = rxWindow;
        if (GbtWindowSize is byte gbt) client.GbtWindowSize = gbt;
        return client;
    }

    private sealed class MeterFile
    {
        public List<MeterConfiguration> Meters { get; set; } = [];
    }
}

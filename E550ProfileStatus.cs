using System.Globalization;

// Landis+Gyr E550 Series 2 Functional Description D000029785 en k, pp. 221-224.
internal static class E550ProfileStatus
{
    private const uint RegularInternalEoi = 0x00800000;
    private const uint RegularExternalEoi = 0x00400000;
    private const uint RateSwitchEoi = 0x00100000;
    private const uint Soi = 0x00080000;
    private const uint EventMask = 0x0010E0F7;

    private static readonly (int Bit, uint Mask, string Name)[] Flags =
    [
        (0, 0x00000001, "Fatal error"),
        (1, 0x00000002, "Clock power reserve exhausted"),
        (2, 0x00000004, "Invalid measured value"),
        (3, 0x00000008, "Summer time state or time-change event (meter parameterisation)"),
        (4, 0x00000010, "Operation notification"),
        (5, 0x00000020, "Clock adjusted"),
        (6, 0x00000040, "Power up"),
        (7, 0x00000080, "Power down"),
        (13, 0x00002000, "Event log cleared"),
        (14, 0x00004000, "Load profile cleared"),
        (15, 0x00008000, "Before clock adjustment"),
        (19, Soi, "SOI - start of interval"),
        (20, RateSwitchEoi, "EOI - rate switching or reset"),
        (22, RegularExternalEoi, "EOI - regular external"),
        (23, RegularInternalEoi, "EOI - regular internal")
    ];

    private static readonly uint KnownMask = Flags.Aggregate(0u, (mask, flag) => mask | flag.Mask);

    internal static bool IsStatusColumn(string manufacturer, string profileObis, string objectObis,
        int attribute, int dataIndex) =>
        manufacturer.Equals("LGZ", StringComparison.OrdinalIgnoreCase) &&
        profileObis == "1.0.99.1.0.255" && objectObis == "0.0.96.240.12.255" &&
        attribute == 18 && dataIndex == 0;

    internal static bool TryDecode(object? value, out Decoded? decoded)
    {
        uint raw;
        switch (value)
        {
            case byte v: raw = v; break;
            case sbyte v when v >= 0: raw = (uint)v; break;
            case ushort v: raw = v; break;
            case short v when v >= 0: raw = (uint)v; break;
            case uint v: raw = v; break;
            case int v when v >= 0: raw = (uint)v; break;
            case ulong v when v <= uint.MaxValue: raw = (uint)v; break;
            case long v when v >= 0 && v <= uint.MaxValue: raw = (uint)v; break;
            default:
                decoded = null;
                return false;
        }
        decoded = new Decoded(raw);
        return true;
    }

    internal sealed record Decoded(uint Raw)
    {
        internal bool Eoi => (Raw & (RegularInternalEoi | RegularExternalEoi | RateSwitchEoi)) != 0;
        internal bool Soi => (Raw & E550ProfileStatus.Soi) != 0;
        internal uint UnknownMask => Raw & ~KnownMask;
        internal int[] SetBits => Enumerable.Range(0, 32).Where(bit => (Raw & (1u << bit)) != 0).ToArray();
        internal string[] NamedFlags => Flags.Where(flag => (Raw & flag.Mask) != 0).Select(flag => flag.Name).ToArray();

        internal string Classification
        {
            get
            {
                string interval = (Eoi, Soi) switch
                {
                    (true, true) => "End and start of interval",
                    (true, false) when (Raw & RateSwitchEoi) != 0 => "End of interval (rate switch or reset indicated)",
                    (true, false) => "End of interval (regular)",
                    (false, true) => "Start of interval",
                    _ => "No interval boundary indicated"
                };
                if ((Raw & EventMask) != 0)
                    interval += "; event or exceptional condition indicated";
                if ((Raw & 0x00000008) != 0)
                    interval += "; summer-time bit may indicate a state or event";
                if (UnknownMask != 0)
                    interval += "; unknown/reserved bits present";
                return interval;
            }
        }

        public override string ToString() =>
            $"{Raw.ToString(CultureInfo.InvariantCulture)} (0x{Raw:X8}); set bits: " +
            $"{(SetBits.Length == 0 ? "none" : string.Join(", ", SetBits))}; flags: " +
            $"{(NamedFlags.Length == 0 ? "none" : string.Join(", ", NamedFlags))}; " +
            $"EOI: {Eoi.ToString().ToLowerInvariant()}; SOI: {Soi.ToString().ToLowerInvariant()}; " +
            $"unknown/reserved: 0x{UnknownMask:X8}; classification: {Classification}";
    }
}

using Gurux.DLMS;
using Gurux.DLMS.Objects;
using Gurux.DLMS.Secure;
using Xunit;

public class E550ProfileStatusTests
{
    [Theory]
    [InlineData(0x00800000u, true, false)]
    [InlineData(0x00080000u, false, true)]
    [InlineData(0x00880000u, true, true)]
    [InlineData(0u, false, false)]
    [InlineData(0x00400000u, true, false)]
    [InlineData(0x00100000u, true, false)]
    public void DecodesIntervalBoundaries(uint raw, bool eoi, bool soi)
    {
        Assert.True(E550ProfileStatus.TryDecode(raw, out var status));
        Assert.Equal(eoi, status!.Eoi);
        Assert.Equal(soi, status.Soi);
        if (raw == 0)
        {
            Assert.Empty(status.SetBits);
            Assert.Empty(status.NamedFlags);
        }
    }

    [Theory]
    [InlineData(0, "Fatal error")]
    [InlineData(1, "Clock power reserve exhausted")]
    [InlineData(2, "Invalid measured value")]
    [InlineData(3, "Summer time state or time-change event (meter parameterisation)")]
    [InlineData(4, "Operation notification")]
    [InlineData(5, "Clock adjusted")]
    [InlineData(6, "Power up")]
    [InlineData(7, "Power down")]
    [InlineData(13, "Event log cleared")]
    [InlineData(14, "Load profile cleared")]
    [InlineData(15, "Before clock adjustment")]
    [InlineData(19, "SOI - start of interval")]
    [InlineData(20, "EOI - rate switching or reset")]
    [InlineData(22, "EOI - regular external")]
    [InlineData(23, "EOI - regular internal")]
    public void MapsEveryDocumentedNamedBit(int bit, string name)
    {
        Assert.True(E550ProfileStatus.TryDecode(1u << bit, out var status));
        Assert.Equal(new[] { bit }, status!.SetBits);
        Assert.Equal(new[] { name }, status.NamedFlags);
        Assert.Equal(0u, status.UnknownMask);
    }

    [Fact]
    public void PreservesFullWordAndUnusedBits()
    {
        Assert.True(E550ProfileStatus.TryDecode(uint.MaxValue, out var status));
        Assert.Equal(uint.MaxValue, status!.Raw);
        Assert.Equal(Enumerable.Range(0, 32), status.SetBits);
        Assert.Equal(0xFF271F00u, status.UnknownMask);
        Assert.Contains("4294967295 (0xFFFFFFFF)", status.ToString());
        Assert.Contains("31", status.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(4294967296L)]
    [InlineData("8388608")]
    [InlineData(1.5)]
    public void RejectsInvalidValuesWithoutCoercion(object? value)
    {
        Assert.False(E550ProfileStatus.TryDecode(value, out var status));
        Assert.Null(status);
    }

    [Fact]
    public void SummerBitIsNotUnconditionallyClassifiedAsAnEvent()
    {
        Assert.True(E550ProfileStatus.TryDecode(8u, out var status));
        Assert.DoesNotContain("event or exceptional condition indicated", status!.Classification);
        Assert.Contains("state or event", status.Classification);
    }

    [Fact]
    public void RateSwitchBitDoesNotAssumeAnImmediateInterruption()
    {
        Assert.True(E550ProfileStatus.TryDecode(0x00900000u, out var status));
        Assert.Contains("rate switch or reset indicated", status!.Classification);
        Assert.Contains("event or exceptional condition indicated", status.Classification);
        Assert.DoesNotContain("unsynchronised", status.ToString());
    }

    [Fact]
    public void SupportsAllIntegralRepresentationsWithinRange()
    {
        object[] values = [(byte)1, (sbyte)1, (short)1, (ushort)1, 1, 1u, 1L, 1UL, (long)uint.MaxValue, (ulong)uint.MaxValue];
        foreach (object value in values)
        {
            Assert.True(E550ProfileStatus.TryDecode(value, out _));
        }
    }

    [Theory]
    [InlineData("LGZ", "1.0.99.1.0.255", "0.0.96.240.12.255", 18, 0, true)]
    [InlineData("OTHER", "1.0.99.1.0.255", "0.0.96.240.12.255", 18, 0, false)]
    [InlineData("LGZ", "1.0.99.2.0.255", "0.0.96.240.12.255", 18, 0, false)]
    [InlineData("LGZ", "1.0.99.1.0.255", "0.0.96.240.13.255", 18, 0, false)]
    [InlineData("LGZ", "1.0.99.1.0.255", "0.0.96.240.12.255", 2, 0, false)]
    [InlineData("LGZ", "1.0.99.1.0.255", "0.0.96.240.12.255", 18, 1, false)]
    public void OnlyDecodesTheSpecifiedCaptureColumn(string manufacturer, string profile, string obis,
        int attribute, int dataIndex, bool expected) =>
        Assert.Equal(expected, E550ProfileStatus.IsStatusColumn(manufacturer, profile, obis, attribute, dataIndex));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisplayRowsPreservesDuplicateMidnightEntriesInOrder(bool table)
    {
        var profile = new GXDLMSProfileGeneric { LogicalName = "1.0.99.1.0.255" };
        profile.CaptureObjects.Add(new GXKeyValuePair<GXDLMSObject, GXDLMSCaptureObject>(
            new GXDLMSData { LogicalName = "0.0.96.240.12.255" }, new GXDLMSCaptureObject(18, 0)));
        profile.CaptureObjects.Add(new GXKeyValuePair<GXDLMSObject, GXDLMSCaptureObject>(
            new GXDLMSClock { LogicalName = "0.0.1.0.0.255" }, new GXDLMSCaptureObject(2, 0)));
        var commands = new MeterCommands(new GXDLMSSecureClient(), null!, "", CancellationToken.None, null, "LGZ");
        var midnight = new GXDateTime(new DateTimeOffset(2026, 11, 26, 0, 0, 0, TimeSpan.Zero));
        object[] rows = [new object[] { 8388608u, midnight }, new object[] { 524288u, midnight }];
        var original = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            Assert.True(commands.DisplayRows(profile, rows, table));
        }
        finally
        {
            Console.SetOut(original);
        }
        string text = output.ToString();
        int first = text.IndexOf("8388608 (0x00800000)", StringComparison.Ordinal);
        int second = text.IndexOf("524288 (0x00080000)", StringComparison.Ordinal);
        Assert.True(first >= 0 && second > first);
        Assert.Equal(2, text.Split("2026-11-26 00:00:00").Length - 1);
        Assert.Contains("Rows returned: 2", text);
        Assert.Contains("EOI: true; SOI: false", text);
        Assert.Contains("EOI: false; SOI: true", text);
    }

    [Fact]
    public void DisplayRowsReportsInvalidStatusAndPreservesRawValue()
    {
        var profile = new GXDLMSProfileGeneric { LogicalName = "1.0.99.1.0.255" };
        profile.CaptureObjects.Add(new GXKeyValuePair<GXDLMSObject, GXDLMSCaptureObject>(
            new GXDLMSData { LogicalName = "0.0.96.240.12.255" }, new GXDLMSCaptureObject(18, 0)));
        var commands = new MeterCommands(new GXDLMSSecureClient(), null!, "", CancellationToken.None, null, "LGZ");
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            Assert.False(commands.DisplayRows(profile, new object[] { new object?[] { -1 } }));
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
        Assert.Contains("-1 [invalid E550 status word]", output.ToString());
        Assert.Contains("row 1", error.ToString());
        Assert.Contains("attribute 18", error.ToString());
    }
}

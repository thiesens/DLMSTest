using Gurux.DLMS;
using Gurux.DLMS.Enums;

internal static class MeterClock
{
    private const DateTimeSkips RequiredFields = DateTimeSkips.Year | DateTimeSkips.Month |
        DateTimeSkips.Day | DateTimeSkips.Hour | DateTimeSkips.Minute | DateTimeSkips.Second;
    private const ClockStatus BadStatus = ClockStatus.InvalidValue | ClockStatus.DoubtfulValue | ClockStatus.InvalidClockStatus;

    internal sealed record Range(GXDateTime Original, DateTimeOffset Start, DateTimeOffset End,
        string TimeZoneDescription, ClockStatus Status, string Source, TimeSpan Difference, bool UsesFixedOffset);

    internal static GXDateTime DecodeTime(object? value, bool useUtc2NormalTime)
    {
        if (value is byte[] bytes)
        {
            if (bytes.Length != 12)
                throw new FormatException($"Clock time must contain 12 bytes; received {bytes.Length}.");
            value = GXDLMSClient.ChangeType(bytes, DataType.DateTime, useUtc2NormalTime);
        }
        return value as GXDateTime ?? throw new FormatException("Clock attribute 2 is not a DLMS date/time.");
    }

    internal static Range CreateRange(object? rawTime, object? rawTimeZone, object? rawStatus,
        bool useUtc2NormalTime, string? timeZoneId, DateTimeOffset pcNow)
    {
        GXDateTime time = DecodeTime(rawTime, useUtc2NormalTime);
        if ((time.Skip & RequiredFields) != 0 || time.Extra != DateTimeExtraInfo.None)
            throw new InvalidOperationException("Meter clock has unspecified or special date/time fields; a 24-hour range cannot be calculated.");
        if (rawTimeZone is not (short or int))
            throw new FormatException("Clock attribute 3 is not a signed time-zone value.");
        int zone = Convert.ToInt32(rawTimeZone);
        if (zone != short.MinValue && (zone < -720 || zone > 720))
            throw new FormatException($"Clock attribute 3 has an invalid time-zone value: {zone}.");
        byte statusCode = rawStatus switch
        {
            GXEnum item => item.Value,
            byte item => item,
            _ => throw new FormatException("Clock attribute 4 is not a clock status byte.")
        };
        ClockStatus status = (ClockStatus)statusCode;
        if (statusCode == 0xFF || (status & BadStatus) != 0)
            throw new InvalidOperationException($"Meter clock status is unreliable or unspecified: 0x{statusCode:X2}.");
        if (time.Status != ClockStatus.Skip && (time.Skip & DateTimeSkips.Status) == 0 &&
            (time.Status & BadStatus) != 0)
            throw new InvalidOperationException($"Meter date/time status is unreliable: {time.Status}.");

        string zoneDescription = zone == short.MinValue ? "unspecified (0x8000)" : $"{zone} minutes (local-to-UTC standard time)";
        DateTimeOffset end;
        TimeZoneInfo? configuredZone = null;
        string source;
        if ((time.Skip & DateTimeSkips.Deviation) == 0)
        {
            end = time.Value;
            source = "meter date/time deviation";
        }
        else if (!string.IsNullOrWhiteSpace(timeZoneId))
        {
            configuredZone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            DateTime wallTime = DateTime.SpecifyKind(time.Value.DateTime, DateTimeKind.Unspecified);
            if (configuredZone.IsInvalidTime(wallTime) || configuredZone.IsAmbiguousTime(wallTime))
                throw new InvalidOperationException($"Meter wall time is invalid or ambiguous in configured TimeZoneId '{timeZoneId}'.");
            end = new DateTimeOffset(wallTime, configuredZone.GetUtcOffset(wallTime));
            source = $"configured TimeZoneId {configuredZone.Id}; meter deviation unspecified";
        }
        else if (zone != short.MinValue && (status & ClockStatus.DaylightSavingActive) == 0)
        {
            int offsetMinutes = useUtc2NormalTime ? zone : -zone;
            end = new DateTimeOffset(time.Value.DateTime, TimeSpan.FromMinutes(offsetMinutes));
            source = "meter standard time-zone attribute; date/time deviation unspecified";
        }
        else
        {
            throw new InvalidOperationException("Meter date/time deviation is unspecified and its time-zone attribute cannot establish the current offset; configure TimeZoneId explicitly.");
        }

        DateTimeOffset start = end.AddHours(-24);
        if (configuredZone is not null)
            start = TimeZoneInfo.ConvertTime(start, configuredZone);
        return new Range(time, start, end, zoneDescription, status, source, end - pcNow, configuredZone is null);
    }

    internal static GXDateTime Boundary(DateTimeOffset value) => new(value)
    {
        Skip = DateTimeSkips.DayOfWeek | DateTimeSkips.Status
    };
}

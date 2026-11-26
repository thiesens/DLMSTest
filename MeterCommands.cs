using System.Collections;
using System.Globalization;
using Gurux.DLMS;
using Gurux.DLMS.DeviceAccess;
using Gurux.DLMS.Enums;
using Gurux.DLMS.Objects;
using Gurux.DLMS.Objects.Enums;
using Gurux.DLMS.Secure;

internal sealed class MeterCommands(
    GXDLMSSecureClient client,
    GXDLMSReader reader,
    string password,
    CancellationToken cancellationToken,
    string? timeZoneId,
    string manufacturer)
{
    private const string BillingObis = "0.0.98.1.0.126";
    private static readonly string[] ExampleRegisters =
    [
        "1.1.1.8.0.255", "1.1.2.8.0.255", "1.1.3.8.0.255",
        "1.1.32.7.0.255", "1.1.52.7.0.255", "1.1.72.7.0.255",
        "1.1.31.7.0.255", "1.1.51.7.0.255", "1.1.71.7.0.255",
        "1.1.14.7.0.255"
    ];

    internal sealed record Command(string Name, string? Obis = null, uint? Latest = null, string[]? ObisCodes = null);

    internal static bool TryParse(string[] args, out Command? command, out string? error)
    {
        command = null;
        error = null;
        if (args.Length == 0)
        {
            command = new("list");
            return true;
        }

        string name = args[0].ToLowerInvariant();
        if (args.Length == 1 && name is "list" or "read-all" or "billing" or "shell" or "help")
        {
            command = new(name);
            return true;
        }

        if (name is "read" or "profile" or "profile-test" && args.Length >= 2)
        {
            IEnumerable<string> codes = name == "read" ? args.Skip(1) : args.Skip(1).Take(1);
            foreach (string code in codes)
            {
                string[] groups = code.Split('.');
                if (groups.Length != 6 || groups.Any(part =>
                    !byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
                {
                    error = $"Invalid OBIS code: {code}";
                    return false;
                }
            }
            if (name == "read")
            {
                command = new(name, ObisCodes: args[1..]);
                return true;
            }

            if (args.Length == 2)
            {
                command = new(name, args[1]);
                return true;
            }

            if (name == "profile" && args.Length == 4 && args[2] == "--latest" &&
                uint.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out uint count) && count > 0)
            {
                command = new(name, args[1], count);
                return true;
            }
        }

        error = "Invalid command or arguments.";
        return false;
    }

    internal static void PrintUsage()
    {
        Console.WriteLine("""
            Commands:
              list
              read <obis> [<obis> ...]
              read-all
              profile <obis> [--latest <count>]
              profile-test <obis>
              billing
              shell
              help
            Run without arguments to list the association view. In shell, use exit to disconnect.
            """);
    }

    internal async Task<bool> RunAsync(string[] args)
    {
        if (!TryParse(args, out Command? command, out string? error))
        {
            Console.Error.WriteLine(error);
            return false;
        }
        if (command!.Name != "shell")
        {
            return await ExecuteAsync(command);
        }

        PrintUsage();
        bool success = true;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Console.Write("dlms> ");
            string? line = await Console.In.ReadLineAsync(cancellationToken);
            if (line is null || line.Trim().Equals("exit", StringComparison.OrdinalIgnoreCase))
            {
                return success;
            }
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            string[] parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (!TryParse(parts, out command, out error) || command!.Name == "shell")
            {
                Console.Error.WriteLine(error ?? "Already in shell.");
                success = false;
                continue;
            }
            success &= await ExecuteAsync(command);
        }
    }

    private async Task<bool> ExecuteAsync(Command command)
    {
        switch (command.Name)
        {
            case "help":
                PrintUsage();
                return true;
            case "list":
                ListObjects();
                return true;
            case "read":
                bool readsOk = true;
                foreach (string obis in command.ObisCodes!)
                {
                    readsOk &= await ReadRegisterAsync(obis);
                }
                return readsOk;
            case "read-all":
                bool success = true;
                foreach (string obis in ExampleRegisters)
                {
                    success &= await ReadRegisterAsync(obis);
                }
                return success;
            case "profile":
                return await ReadProfileAsync(command.Obis!, command.Latest, false);
            case "profile-test":
                return await ReadProfileAsync(command.Obis!, null, false, rangeTest: true);
            case "billing":
                return await ReadProfileAsync(BillingObis, null, true);
            default:
                throw new InvalidOperationException("Unsupported command.");
        }
    }

    private void ListObjects()
    {
        Console.WriteLine("\nAssociation View:");
        Console.WriteLine($"{"Type",-24} {"Logical Name",-18} {"Short Name",-12} Description");
        foreach (GXDLMSObject item in client.Objects)
        {
            string shortName = item.ShortName == 0 ? "-" : $"0x{item.ShortName:X4}";
            Console.WriteLine($"{item.ObjectType,-24} {item.LogicalName,-18} {shortName,-12} {item.Description}");
        }
        Console.WriteLine($"Objects found: {client.Objects.Count}");
    }

    private GXDLMSObject? FindObject(string obis, bool profile)
    {
        var matches = client.Objects.Where(o => o.LogicalName == obis).ToArray();
        if (matches.Length == 0)
        {
            Console.Error.WriteLine($"Object lookup error: {obis} is not in the association view.");
            return null;
        }
        var supported = matches.Where(o => profile
            ? o is GXDLMSProfileGeneric
            : o is GXDLMSRegister or GXDLMSDemandRegister).ToArray();
        if (supported.Length != 1)
        {
            Console.Error.WriteLine($"Object lookup error: {obis} has {supported.Length} matching supported objects (types: {string.Join(", ", matches.Select(o => o.ObjectType))}).");
            return null;
        }
        return supported[0];
    }

    private async Task<bool> ReadRegisterAsync(string obis)
    {
        GXDLMSObject? target = FindObject(obis, false);
        if (target is null)
        {
            return false;
        }
        Console.WriteLine($"\n{target.ObjectType} {obis} {target.Description}");

        var value = await ReadRawAsync(target, 2, "Attribute");
        int scalerAttribute = target is GXDLMSDemandRegister ? 4 : 3;
        var scaler = await ReadRawAsync(target, scalerAttribute, "Attribute");
        if (value.Success)
        {
            Console.WriteLine($"  Raw value: {FormatValue(value.Value)}");
        }
        if (!scaler.Success)
        {
            Console.WriteLine("  Scaler/unit and scaled value: unavailable");
            return false;
        }

        if (!TryDecodeScaler(target, scalerAttribute, scaler.Value, out double factor, out string unitText))
        {
            return false;
        }
        if (value.Success && TryScale(value.Value, factor, out double scaled))
        {
            Console.WriteLine($"  Scaled value: {scaled.ToString("G17", CultureInfo.InvariantCulture)} {unitText}");
        }
        else
        {
            Console.WriteLine("  Scaled value: unavailable (value is null, non-numeric, or out of range)");
        }
        return value.Success;
    }

    private bool TryDecodeScaler(GXDLMSObject target, int scalerAttribute, object? value, out double factor, out string unitText)
    {
        factor = 0;
        unitText = "";
        string obis = target.LogicalName;
        if (value is not IEnumerable fields || value is string or byte[])
        {
            Console.Error.WriteLine($"Data decoding error: {obis} attribute {scalerAttribute} did not contain a scaler/unit structure.");
            return false;
        }
        object?[] items = fields.Cast<object?>().ToArray();
        if (items.Length != 2 || items[0] is not sbyte exponent || items[1] is null)
        {
            Console.Error.WriteLine($"Data decoding error: {obis} attribute {scalerAttribute} has an invalid scaler/unit structure.");
            return false;
        }

        try
        {
            client.UpdateValue(target, scalerAttribute, value);
            Unit unit;
            (factor, unit) = target switch
            {
                GXDLMSRegister register => (register.Scaler, register.Unit),
                GXDLMSDemandRegister demand => (demand.Scaler, demand.Unit),
                _ => throw new InvalidOperationException("Unsupported register type.")
            };
            unitText = GXDLMSConverter.GetUnit(unit);
            if (string.IsNullOrEmpty(unitText))
            {
                unitText = unit.ToString();
            }
            Console.WriteLine($"  Scaler: 10^{exponent} (factor {factor.ToString("G17", CultureInfo.InvariantCulture)})");
            Console.WriteLine($"  Unit: {unitText} ({unit}, {(int)unit})");
            return true;
        }
        catch (Exception ex) when (IsDecodingException(ex))
        {
            ReportError("Data decoding", target, scalerAttribute, ex);
            return false;
        }
    }

    private static bool TryScale(object? value, double factor, out double scaled)
    {
        scaled = 0;
        if (value is not (sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal))
        {
            return false;
        }
        scaled = Convert.ToDouble(value, CultureInfo.InvariantCulture) * factor;
        return double.IsFinite(scaled);
    }

    private async Task<(bool Success, object? Value)> ReadRawAsync(GXDLMSObject target, int attribute, string operation)
    {
        Console.WriteLine($"  Reading {target.LogicalName} attribute {attribute}...");
        try
        {
            var reply = await reader.ExchangeAsync(c => c.Read(target, attribute), cancellationToken);
            return (true, reply.Value);
        }
        catch (Exception ex) when (ex is GXDLMSException or UnauthorizedAccessException)
        {
            ReportError($"{operation} access", target, attribute, ex);
            return (false, null);
        }
        catch (Exception ex) when (IsDecodingException(ex))
        {
            ReportError("Data decoding", target, attribute, ex);
            return (false, null);
        }
    }

    private async Task<bool> ReadProfileAsync(string obis, uint? latest, bool billing, bool rangeTest = false)
    {
        if (FindObject(obis, true) is not GXDLMSProfileGeneric profile)
        {
            return false;
        }
        Console.WriteLine($"\nProfile Generic {obis} {profile.Description}");
        bool columnsOk = await ReadProfileAttributeAsync(profile, 3);
        if (columnsOk)
        {
            Console.WriteLine($"  Capture objects: {profile.CaptureObjects.Count}");
            for (int i = 0; i < profile.CaptureObjects.Count; i++)
            {
                var column = profile.CaptureObjects[i];
                Console.WriteLine($"    {i + 1}: {ColumnName(column.Key, column.Value)}");
            }
        }
        bool periodOk = await ReadProfileAttributeAsync(profile, 4);
        if (periodOk) Console.WriteLine($"  Capture period: {profile.CapturePeriod} seconds");
        bool sortOk = await ReadProfileAttributeAsync(profile, 5);
        if (sortOk) Console.WriteLine($"  Sort method: {profile.SortMethod}");
        bool sortObjectOk = await ReadProfileAttributeAsync(profile, 6);
        if (sortObjectOk)
        {
            Console.WriteLine(profile.SortObject is null
                ? "  Sort object: none"
                : $"  Sort object: {profile.SortObject.ObjectType} {profile.SortObject.LogicalName}, attribute {profile.SortAttributeIndex}, data index {profile.SortDataIndex}");
        }
        bool entriesOk = await ReadProfileAttributeAsync(profile, 7);
        if (entriesOk) Console.WriteLine($"  Entries in use: {profile.EntriesInUse}");
        bool maximumOk = await ReadProfileAttributeAsync(profile, 8);
        if (maximumOk) Console.WriteLine($"  Maximum entries: {profile.ProfileEntries}");
        bool metadataOk = columnsOk && periodOk && sortOk && sortObjectOk && entriesOk && maximumOk;

        if (rangeTest)
        {
            if (!columnsOk)
            {
                Console.Error.WriteLine("Profile test requires capture-object definitions.");
                return false;
            }
            bool scalersOk = await ReadCaptureScalersAsync(profile);
            if (!periodOk || !sortObjectOk || !entriesOk)
            {
                Console.Error.WriteLine("Selective access error: capture period, sort object and entries in use must be readable.");
                return false;
            }
            bool rangeOk = await ReadLastDayAsync(profile);
            return metadataOk && scalersOk && rangeOk;
        }

        if (!billing && latest is null)
        {
            Console.WriteLine("  Use --latest <count> to read buffer entries.");
            return metadataOk;
        }
        if (entriesOk && profile.EntriesInUse == 0)
        {
            Console.WriteLine("  Buffer is empty.");
            return metadataOk;
        }
        if (!columnsOk || profile.CaptureObjects.Count == 0)
        {
            Console.Error.WriteLine("Data decoding error: capture-object definitions are required to read the buffer.");
            return false;
        }
        if (latest is not null && (!entriesOk || !sortOk))
        {
            Console.Error.WriteLine("Selective access error: entries in use and sort method are required for --latest.");
            return false;
        }
        if (latest is not null && profile.SortMethod is not (SortMethod.FiFo or SortMethod.LiFo))
        {
            Console.Error.WriteLine($"Selective access error: latest entries cannot be determined from sort method {profile.SortMethod}.");
            return false;
        }

        async Task<bool> ReadCaptureScalersAsync(GXDLMSProfileGeneric profile)
        {
            Console.WriteLine("\n  Current scaler/unit (not applied to historical values):");
            bool success = true;
            var seen = new HashSet<(ObjectType, string)>();
            foreach (var column in profile.CaptureObjects)
            {
                GXDLMSObject captured = column.Key;
                if (!seen.Add((captured.ObjectType, captured.LogicalName))) continue;
                var matches = client.Objects.Where(o => o.ObjectType == captured.ObjectType && o.LogicalName == captured.LogicalName).ToArray();
                if (matches.Length != 1)
                {
                    Console.Error.WriteLine($"Object lookup error: captured {captured.ObjectType} {captured.LogicalName} has {matches.Length} matches in the association view.");
                    success = false;
                    continue;
                }
                GXDLMSObject target = matches[0];
                if (target is not (GXDLMSRegister or GXDLMSDemandRegister)) continue;
                int attribute = target is GXDLMSDemandRegister ? 4 : 3;
                Console.WriteLine($"  {target.ObjectType} {target.LogicalName} {target.Description}");
                var result = await ReadRawAsync(target, attribute, "Attribute");
                if (!result.Success || !TryDecodeScaler(target, attribute, result.Value, out _, out _))
                    success = false;
            }
            return success;
        }

        async Task<bool> ReadLastDayAsync(GXDLMSProfileGeneric profile)
        {
            var candidates = profile.CaptureObjects
                .Select((column, index) => (column, index))
                .Where(x => x.column.Key.ObjectType == ObjectType.Clock &&
                    x.column.Key.LogicalName == "0.0.1.0.0.255" &&
                    x.column.Value.AttributeIndex == 2 && x.column.Value.DataIndex == 0).ToArray();
            bool usesAlternateSelector = profile.SortObject is GXDLMSData &&
                profile.SortObject.LogicalName is "0.0.1.1.0.255" or "0.0.1.2.0.255";
            if (candidates.Length != 1 || usesAlternateSelector)
            {
                Console.Error.WriteLine("Selective access error: Gurux's range builder must select the captured standard clock 0.0.1.0.0.255 attribute 2/data index 0; this profile has no unique matching column or uses an alternate time selector.");
                return false;
            }
            Console.WriteLine($"  Timestamp capture column: {candidates[0].index + 1}");
            var clock = client.Objects.Where(o => o.ObjectType == ObjectType.Clock &&
                o.LogicalName == "0.0.1.0.0.255").ToArray();
            if (clock.Length != 1)
            {
                Console.Error.WriteLine($"Clock lookup error: found {clock.Length} standard Clock objects in the association view.");
                return false;
            }
            var time = await ReadRawAsync(clock[0], 2, "Clock attribute");
            DateTimeOffset pcNow = DateTimeOffset.UtcNow;
            var zone = await ReadRawAsync(clock[0], 3, "Clock attribute");
            var status = await ReadRawAsync(clock[0], 4, "Clock attribute");
            Console.WriteLine("\nMeter clock diagnostics:");
            Console.WriteLine($"  PC local time: {pcNow.ToLocalTime():O}");
            Console.WriteLine($"  PC UTC time: {pcNow:O}");
            if (!time.Success || !zone.Success || !status.Success)
            {
                Console.Error.WriteLine("Clock error: all three clock attributes must be readable for the range request.");
                return false;
            }
            try
            {
                Console.WriteLine($"  Meter time: {FormatDateTime(MeterClock.DecodeTime(time.Value, client.UseUtc2NormalTime))}");
            }
            catch (Exception ex) when (IsDecodingException(ex))
            {
                Console.Error.WriteLine($"Clock time decoding error: {ex.Message}");
                return false;
            }
            Console.WriteLine($"  Meter time zone attribute (raw): {FormatValue(zone.Value)}");
            Console.WriteLine($"  Meter clock status attribute (raw): {FormatValue(status.Value)}");
            MeterClock.Range range;
            try
            {
                range = MeterClock.CreateRange(time.Value, zone.Value, status.Value,
                    client.UseUtc2NormalTime, timeZoneId, pcNow);
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException or TimeZoneNotFoundException or InvalidTimeZoneException or OverflowException)
            {
                Console.Error.WriteLine($"Clock error: {ex.Message}");
                return false;
            }
            Console.WriteLine($"  Meter time zone attribute: {range.TimeZoneDescription}");
            Console.WriteLine($"  Meter clock status attribute: {range.Status} (0x{(byte)range.Status:X2})");
            Console.WriteLine($"  Effective meter time: {range.End:O} ({range.Source})");
            Console.WriteLine($"  Meter time minus PC UTC: {range.Difference}");
            Console.WriteLine("\nProfile Generic range:");
            Console.WriteLine($"  Start: {range.Start:O}");
            Console.WriteLine($"  End: {range.End:O}");
            Console.WriteLine("  Reference: Meter clock");
            Console.WriteLine("  Duration: 24 hours");
            if (range.UsesFixedOffset)
                Console.WriteLine("  Warning: using a fixed meter offset; an intervening daylight-saving transition cannot be determined.");
            if (profile.EntriesInUse == 0)
            {
                Console.WriteLine("  Buffer is empty.");
                Console.WriteLine("  First/last returned timestamps: none.");
                Console.WriteLine("  Rows returned: 0");
                return true;
            }
            Console.WriteLine($"  Reading {profile.LogicalName} attribute 2 by range. Returned rows may be partial.");
            try
            {
                var reply = await reader.ExchangeAsync(
                    c => c.ReadRowsByRange(profile, MeterClock.Boundary(range.Start), MeterClock.Boundary(range.End)), cancellationToken);
                Console.WriteLine("  Profile readings (raw historical values):");
                return DisplayRows(profile, reply.Value, asTable: true,
                    timestampColumn: candidates[0].index, rangeStart: range.Start, rangeEnd: range.End);
            }
            catch (Exception ex) when (ex is GXDLMSException or UnauthorizedAccessException)
            {
                ReportError("Selective access (range unsupported or rejected)", profile, 2, ex);
                return false;
            }
            catch (Exception ex) when (IsDecodingException(ex))
            {
                ReportError("Data decoding", profile, 2, ex);
                return false;
            }
        }

        try
        {
            Console.WriteLine($"  Reading {obis} attribute 2 (buffer){(latest is null ? "" : " using selective access")}...");
            GXReplyData reply;
            if (latest is uint requested)
            {
                uint count = Math.Min(requested, profile.EntriesInUse);
                uint start = profile.SortMethod == SortMethod.FiFo ? profile.EntriesInUse - count + 1 : 1;
                Console.WriteLine($"  Requesting entries {start} through {start - 1 + count}.");
                reply = await reader.ExchangeAsync(c => c.ReadRowsByEntry(profile, start, count), cancellationToken);
            }
            else
            {
                reply = await reader.ExchangeAsync(c => c.Read(profile, 2), cancellationToken);
            }
            return DisplayRows(profile, reply.Value) && metadataOk;
        }
        catch (Exception ex) when (ex is GXDLMSException or UnauthorizedAccessException)
        {
            ReportError(latest is null ? "Attribute access" : "Selective access", profile, 2, ex);
            return false;
        }
        catch (Exception ex) when (IsDecodingException(ex))
        {
            ReportError("Data decoding", profile, 2, ex);
            return false;
        }
    }

    private async Task<bool> ReadProfileAttributeAsync(GXDLMSProfileGeneric profile, int attribute)
    {
        var result = await ReadRawAsync(profile, attribute, "Attribute");
        if (!result.Success)
        {
            return false;
        }
        if (result.Value is null)
        {
            Console.Error.WriteLine($"Data decoding error: {profile.LogicalName} attribute {attribute} is null.");
            return false;
        }
        try
        {
            client.UpdateValue(profile, attribute, result.Value);
            if (attribute == 3)
            {
                if (result.Value is not IEnumerable definitions || result.Value is string or byte[])
                {
                    throw new FormatException("Capture-object definitions are not an array.");
                }
                int definitionCount = definitions.Cast<object?>().Count();
                if (profile.CaptureObjects.Count != definitionCount)
                {
                    throw new FormatException($"Gurux decoded {profile.CaptureObjects.Count} of {definitionCount} capture objects.");
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            ReportError("Data decoding", profile, attribute, ex);
            return false;
        }
    }

    internal bool DisplayRows(GXDLMSProfileGeneric profile, object? value, bool asTable = false,
        int? timestampColumn = null, DateTimeOffset? rangeStart = null, DateTimeOffset? rangeEnd = null)
    {
        if (value is not IEnumerable rows || value is string or byte[])
        {
            Console.Error.WriteLine($"Data decoding error: {profile.LogicalName} attribute 2 is not a profile buffer.");
            return false;
        }
        int rowNumber = 0;
        bool success = true;
        string? firstTimestamp = null;
        string? lastTimestamp = null;
        if (asTable)
        {
            Console.WriteLine("  Row | " + string.Join(" | ", profile.CaptureObjects.Select(
                c => ColumnName(c.Key, c.Value))));
        }
        foreach (object? rawRow in rows)
        {
            rowNumber++;
            if (rawRow is not IEnumerable row || rawRow is string or byte[])
            {
                Console.Error.WriteLine($"Data decoding error: row {rowNumber} is not a structure.");
                if (timestampColumn is not null)
                {
                    firstTimestamp ??= "<invalid row>";
                    lastTimestamp = "<invalid row>";
                }
                success = false;
                continue;
            }
            object?[] values = row.Cast<object?>().ToArray();
            if (timestampColumn is int timestampIndex && timestampIndex >= values.Length)
            {
                firstTimestamp ??= "<missing>";
                lastTimestamp = "<missing>";
            }
            if (!asTable) Console.WriteLine($"  Row {rowNumber}:");
            var tableValues = new List<string>();
            if (values.Length != profile.CaptureObjects.Count)
            {
                Console.Error.WriteLine($"Data decoding error: row {rowNumber} has {values.Length} values for {profile.CaptureObjects.Count} capture objects.");
                success = false;
            }
            for (int i = 0; i < values.Length; i++)
            {
                if (i >= profile.CaptureObjects.Count)
                {
                    if (asTable) tableValues.Add($"unmapped: {FormatValue(values[i])}");
                    else Console.WriteLine($"    Unmapped column {i + 1}: {FormatValue(values[i])}");
                    continue;
                }
                var column = profile.CaptureObjects[i];
                object? cell = values[i];
                DataType dateType = DataType.None;
                if (cell is byte[])
                {
                    try
                    {
                        dateType = GetDateType(column.Key, column.Value);
                    }
                    catch (Exception ex) when (IsDecodingException(ex))
                    {
                        ReportError("Data decoding", profile, 2, ex);
                        success = false;
                    }
                }
                bool isTimestamp = dateType is DataType.DateTime or DataType.Date or DataType.Time || cell is GXDateTime;
                if (dateType != DataType.None && cell is byte[] bytes)
                {
                    try
                    {
                        int expectedLength = dateType == DataType.DateTime ? 12 : dateType == DataType.Date ? 5 : 4;
                        if (bytes.Length != expectedLength)
                        {
                            throw new FormatException($"Row {rowNumber}, column {i + 1}: expected {expectedLength} date/time bytes, got {bytes.Length}.");
                        }
                        cell = GXDLMSClient.ChangeType(bytes, dateType, client.UseUtc2NormalTime);
                    }
                    catch (Exception ex) when (IsDecodingException(ex))
                    {
                        ReportError("Data decoding", profile, 2, ex);
                        success = false;
                    }
                }
                if (timestampColumn == i)
                {
                    string displayedTimestamp = FormatValue(cell);
                    firstTimestamp ??= displayedTimestamp;
                    lastTimestamp = displayedTimestamp;
                    const DateTimeSkips required = DateTimeSkips.Year | DateTimeSkips.Month | DateTimeSkips.Day |
                        DateTimeSkips.Hour | DateTimeSkips.Minute | DateTimeSkips.Second | DateTimeSkips.Deviation;
                    if (cell is not GXDateTime timestamp || (timestamp.Skip & required) != 0 ||
                        (timestamp.Status & (ClockStatus.InvalidValue | ClockStatus.DoubtfulValue | ClockStatus.InvalidClockStatus)) != 0 ||
                        timestamp.Extra != DateTimeExtraInfo.None)
                    {
                        Console.Error.WriteLine($"Data decoding warning: row {rowNumber} has an invalid or incomplete timestamp; range membership cannot be verified.");
                        success = false;
                    }
                    else if (timestamp.Value < rangeStart || timestamp.Value > rangeEnd)
                    {
                        Console.Error.WriteLine($"Selective access warning: row {rowNumber} is outside the requested range.");
                        success = false;
                    }
                }
                string displayedValue = FormatValue(cell);
                if (E550ProfileStatus.IsStatusColumn(manufacturer, profile.LogicalName, column.Key.LogicalName,
                    column.Value.AttributeIndex, column.Value.DataIndex))
                {
                    if (E550ProfileStatus.TryDecode(cell, out var status))
                        displayedValue = status!.ToString();
                    else
                    {
                        Console.Error.WriteLine($"Data decoding error: row {rowNumber}, {column.Key.LogicalName} attribute 18 is not a valid unsigned 32-bit status word: {displayedValue}.");
                        displayedValue += " [invalid E550 status word]";
                        success = false;
                    }
                }
                if (asTable)
                    tableValues.Add(displayedValue.Replace("\r", " ").Replace("\n", " ").Replace("|", "\\|"));
                else
                    Console.WriteLine($"    {ColumnName(column.Key, column.Value)}{(isTimestamp ? " [date/time]" : "")}: {displayedValue}");
            }
            if (asTable) Console.WriteLine($"  {rowNumber} | {string.Join(" | ", tableValues)}");
        }
        if (rowNumber == 0) Console.WriteLine("  Buffer is empty.");
        else Console.WriteLine($"  Rows returned: {rowNumber}");
        if (timestampColumn is not null)
        {
            if (rowNumber == 0) Console.WriteLine("  Rows returned: 0");
            Console.WriteLine($"  First returned timestamp: {firstTimestamp ?? "<none>"}");
            Console.WriteLine($"  Last returned timestamp: {lastTimestamp ?? "<none>"}");
        }
        return success;
    }

    private static string ColumnName(GXDLMSObject target, GXDLMSCaptureObject capture) =>
        $"{target.ObjectType} {target.LogicalName} attribute {capture.AttributeIndex}, data index {capture.DataIndex}" +
        (string.IsNullOrWhiteSpace(target.Description) ? "" : $" ({target.Description})");

    private static DataType GetDateType(GXDLMSObject target, GXDLMSCaptureObject capture)
    {
        if (capture.DataIndex != 0 || capture.AttributeIndex <= 0)
        {
            return DataType.None;
        }
        if (target.ObjectType == ObjectType.Clock && capture.AttributeIndex == 2)
        {
            return DataType.DateTime;
        }
        DataType type = target.GetUIDataType(capture.AttributeIndex);
        if (type is not (DataType.DateTime or DataType.Date or DataType.Time))
        {
            type = target.GetDataType(capture.AttributeIndex);
        }
        return type is DataType.DateTime or DataType.Date or DataType.Time ? type : DataType.None;
    }

    private static string FormatValue(object? value)
    {
        return value switch
        {
            null => "<null>",
            GXDateTime date => FormatDateTime(date),
            byte[] bytes => $"0x{Convert.ToHexString(bytes)}",
            string text => text,
            IEnumerable items => $"[{string.Join(", ", items.Cast<object?>().Select(FormatValue))}]",
            IFormattable formatted => formatted.ToString(null, CultureInfo.InvariantCulture) ?? "<null>",
            _ => value.ToString() ?? "<null>"
        };
    }

    private static string FormatDateTime(GXDateTime date)
    {
        DateTimeSkips skip = date.Skip;
        DateTimeOffset value = date.Value;
        string Part(DateTimeSkips flag, int number, string format) =>
            (skip & flag) != 0 ? new string('?', format.Length) : number.ToString(format, CultureInfo.InvariantCulture);
        string month = (date.Extra & DateTimeExtraInfo.DstBegin) != 0 ? "DST-BEGIN" :
            (date.Extra & DateTimeExtraInfo.DstEnd) != 0 ? "DST-END" : Part(DateTimeSkips.Month, value.Month, "00");
        string day = (date.Extra & DateTimeExtraInfo.LastDay) != 0 ? "LAST-DAY" :
            (date.Extra & DateTimeExtraInfo.LastDay2) != 0 ? "SECOND-LAST-DAY" : Part(DateTimeSkips.Day, value.Day, "00");
        string timestamp = $"{Part(DateTimeSkips.Year, value.Year, "0000")}-{month}-{day} " +
            $"{Part(DateTimeSkips.Hour, value.Hour, "00")}:{Part(DateTimeSkips.Minute, value.Minute, "00")}:{Part(DateTimeSkips.Second, value.Second, "00")}.{Part(DateTimeSkips.Ms, value.Millisecond, "000")}";
        string offset = (skip & DateTimeSkips.Deviation) != 0 ? "offset unspecified" : $"offset {value:zzz}";
        string status = (skip & DateTimeSkips.Status) != 0 ? "status unspecified" : $"status {date.Status}";
        return $"{timestamp} ({offset}; {status}; skipped {skip}; extra {date.Extra})";
    }

    private static bool IsDecodingException(Exception ex) =>
        ex is FormatException or InvalidCastException or OverflowException or ArgumentException or IndexOutOfRangeException;

    private void ReportError(string category, GXDLMSObject target, int attribute, Exception ex) =>
        Console.Error.WriteLine($"{category} error: {target.LogicalName} attribute {attribute}: {(password.Length == 0 ? ex.Message : ex.Message.Replace(password, "[redacted]"))}");
}

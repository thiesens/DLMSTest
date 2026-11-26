# DLMS meter test

Edit `meters.json` to configure the meters. The supplied entry is the working
LGZ configuration. This environment-specific file is ignored by Git and
contains no passwords. The build copies it to the application output directory;
when deploying, place `meters.json` alongside the executable. If it is absent,
copy `meters.example.json` to `meters.json` and fill in the meter settings.

Set the environment variable named by `PasswordEnvironmentVariable` to the
plaintext Low Authentication password, for example:

```powershell
$env:DLMS_PASSWORD = "YOUR_PASSWORD"
```

Do not use Base64 text from the original XML unless it is itself the plaintext
password. Gurux encodes passwords as ASCII; non-ASCII passwords are rejected.
Press Ctrl+C to cancel. Network access to the selected meter is required.

## Configuration

`meters.json` has a `Meters` array. Add another object with a unique `Name`,
manufacturer, `Host`, `Port`, `InterfaceType` (`HDLC` or `WRAPPER` over TCP),
`UseLogicalNameReferencing`, `Authentication` (`Low` or `None`),
`ClientAddress`, and `LogicalServerAddress`. For Low authentication set
`PasswordEnvironmentVariable` to the name of the environment variable, not
its value. Numeric communication settings can be omitted to retain Gurux
defaults; see the existing entry for their names.

Address selection is `ServerAddress` first, then `PhysicalAddress` combined
with `LogicalServerAddress`, then `SerialNumber`. Serial-number addressing
requires explicit `"SerialNumberFormula": "GuruxDefault"`; this uses Gurux's
`serial number % 10000 + 1000` formula. It is not necessarily correct for
other meters. Use an explicit physical or combined server address if needed.
The supplied LGZ serial number and logical address calculate to 22319.

The client applies `MaxPduSize` as `MaxReceivePDUSize`, the four HDLC
information/window settings through `HdlcSettings`, `GbtWindowSize` separately,
and `FrameDelay` through `GXDLMSReaderOptions` (milliseconds). These are
proposed client settings and may be negotiated with the meter. `ObjectDelay`
has no corresponding reader option and is not applied; nonzero values emit a
warning. `InactivityTimeout` is meter-side metadata, not a socket timeout or
keepalive, and is not applied. The program does not write meter settings.

## Commands

```powershell
dotnet run -- list
dotnet run -- read 1.1.1.8.0.255
dotnet run -- read 1.1.1.8.0.255 1.1.2.8.0.255
dotnet run -- read-all
dotnet run -- profile 1.0.99.1.0.255
dotnet run -- profile 1.0.99.1.0.255 --latest 10
dotnet run -- --meter LGZ-61294935 profile-test 1.0.99.1.0.255
dotnet run -- billing
dotnet run -- shell
```

Use `--meter <name>` before the command to select a meter; otherwise the first
configured meter is selected and displayed. In shell the same meter stays
selected. Without arguments, the application lists the Association View. `read-all`
tries the ten example register OBIS codes; each is looked up and checked for
its actual object type. Demand registers use attribute 4 for scaler/unit;
registers and extended registers use attribute 3. Scaled numeric values are
calculated using double precision and the factor and unit returned by the meter.
Raw values are displayed separately.

`profile` inspects attributes 3 through 8 without reading the buffer. With
`--latest`, it requests at most the selected number of rows by entry using
Gurux selective access. It expects FIFO entries to be oldest-first and LIFO
entries newest-first; other sort methods cannot establish recency and are
rejected. The meter must support selective access and its actual row ordering
should be verified. No full-buffer fallback is made on selective access errors.

`profile-test` reads the profile metadata and each unique captured register's
current scaler/unit, then requests the last 24 hours using Gurux's range
selector. Gurux's installed range builder uses the standard clock
`0.0.1.0.0.255`, attribute 2/data index 0 as its restricting object except
when an alternate Unix/high-resolution time sort object is present. The test
requires exactly one matching clock capture column and rejects alternate
selectors rather than issue an incorrect request.
No full-buffer fallback is performed. Before the range read, the standard
Clock object's time, time-zone and status attributes must all be readable.
The application displays those values and the PC clock, then requests the
24 hours ending at the meter's clock time. An explicit date/time deviation is
preferred. If it is unspecified, an explicitly configured time zone is used;
otherwise the clock's standard time-zone attribute is used only when daylight
saving is not active. A meter-provided deviation or standard time zone uses
a fixed offset, so a daylight-saving transition within the interval cannot
be inferred.

If neither value establishes a usable offset, optionally set `"TimeZoneId"`
in that meter's configuration to a Windows or IANA time-zone identifier
supported by the host. This explicit fallback handles offset changes over
the 24-hour interval; ambiguous or invalid meter wall times are rejected.
Without a reliable time zone, or with an invalid/doubtful clock status or
incomplete clock time, the range read stops. Returned timestamps with missing
deviations cannot be reliably checked against the interval and are reported,
not silently assigned a time zone. The application displays first and last
returned timestamps, but successful selective access does not prove that
all expected rows were returned.

Rows are displayed raw alongside separately reported *current* scalers, which
may not apply historically. Date/time skips and clock status remain visible.
Capture period is informational, not an assumed interval.

For manufacturer `LGZ`, Load Profile 1 (`1.0.99.1.0.255`) capture object
`0.0.96.240.12.255`, attribute 18/data index 0, is displayed as an E550 Series 2
32-bit status word. The raw decimal and hexadecimal values, set bit numbers,
documented flags, interval classification and unknown/reserved mask are shown.
The mapping follows Landis+Gyr E550 Series 2 Functional Description
D000029785 en k, status-code tables on pages 221-224 and examples in section
18.3. Bits 0-7, 13-15, 19, 20, 22 and 23 have documented meanings; bits 8-12,
16-18, 21 and 24-31 are documented as unused and remain visible if set.
Bit 3 can mean a summer-time state or a change event depending on meter
parameterisation, so it is not automatically classified as an event.
The reference's examples also show bit 20 for rate switching or reset that
may be delayed until a regular boundary, so it is not assumed to indicate an
immediate interruption.
Status values are never scaled. Two midnight rows with identical timestamps
can represent the end of one day and the start of the next; both are retained
in meter order. A 15-minute profile can therefore contain 97 daily entries.

`billing` inspects `0.0.98.1.0.126` and reads its **entire** available
buffer, which may be large. Each row is labeled from the meter's capture
objects; values are raw, without applying current register scalers to historic
data. Clock values and date/time-typed capture attributes are decoded by
Gurux; unspecified fields, status and special date markers are shown.
Other octet strings are printed as hex rather than guessed. `shell` keeps one
association open for multiple commands; enter `help` or `exit` in the shell.
An inactivity timeout or transport failure can end the session.

Raw-value and buffer reads use `GXDLMSReader.ExchangeAsync` with Gurux request
builders, rather than Gurux's automatic object-value transformations.
`ExchangeAsync` does not enforce cached access rights locally; the meter still
enforces its own rights and access errors are reported. No write requests are
sent. Nonzero exit status indicates an invalid command or a failed operation;
in shell, it also indicates any earlier command failure.

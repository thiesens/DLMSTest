using Gurux.DLMS;
using Gurux.DLMS.DeviceAccess;
using Gurux.DLMS.Enums;
using Gurux.DLMS.Secure;
using Gurux.Net;
using Gurux.Net.Enums;

string? meterName = null;
if (args.Length > 0 && args[0] == "--meter")
{
    if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
    {
        Console.Error.WriteLine("Specify a meter name after --meter.");
        return 1;
    }
    meterName = args[1];
    args = args[2..];
}

if (!MeterCommands.TryParse(args, out _, out string? usageError))
{
    Console.Error.WriteLine(usageError);
    MeterCommands.PrintUsage();
    return 1;
}
if (args.Length != 0 && args[0].Equals("help", StringComparison.OrdinalIgnoreCase))
{
    MeterCommands.PrintUsage();
    return 0;
}

MeterConfiguration meter;
try
{
    meter = MeterConfiguration.Load(meterName);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException)
{
    Console.Error.WriteLine($"Meter configuration error: {ex.Message}");
    return 1;
}

string? password = string.IsNullOrWhiteSpace(meter.PasswordEnvironmentVariable)
    ? null : Environment.GetEnvironmentVariable(meter.PasswordEnvironmentVariable);
if (meter.Authentication.Equals("Low", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(password))
{
    Console.Error.WriteLine($"Set {meter.PasswordEnvironmentVariable} to the meter's plaintext password.");
    return 1;
}

if (password is not null && password.Any(c => c > 127))
{
    Console.Error.WriteLine("The Gurux client constructor requires an ASCII password.");
    return 1;
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};

var client = meter.CreateClient(password);
await using var media = new GXNet(NetworkType.Tcp, meter.Host, meter.Port);
await using var reader = new GXDLMSReader(client, media, new GXDLMSReaderOptions { FrameDelay = meter.FrameDelay });

Console.WriteLine("DLMS Meter Test");
Console.WriteLine("==============");
Console.WriteLine();
Console.WriteLine($"Meter: {meter.Name} ({meter.Manufacturer})");
Console.WriteLine($"Endpoint: {meter.Host}:{meter.Port}");
Console.WriteLine($"Interface: {meter.InterfaceType}");
Console.WriteLine($"Referencing: {(meter.UseLogicalNameReferencing == true ? "Logical Name" : "Short Name")}");
Console.WriteLine($"Authentication: {meter.Authentication}");
if (meter.ObjectDelay != 0)
    Console.WriteLine("Warning: ObjectDelay is not applied; the installed reader exposes only FrameDelay.");
Console.WriteLine();

int exitCode = 0;
string phase = "Connection";
try
{
    Console.WriteLine("Connecting...");
    await reader.ConnectAsync(
        new GXDLMSConnectOptions { ReadAssociationView = false },
        cancellation.Token);
    Console.WriteLine("Association established.");

    phase = "Association view";
    bool retrieved = await reader.GetAssociationViewAsync(
        outputFile: null, forceRefresh: false, cancellationToken: cancellation.Token);
    if (!retrieved)
    {
        throw new InvalidOperationException("The association view was not retrieved from the meter.");
    }

    phase = "Meter operation";
    var commands = new MeterCommands(client, reader, password ?? "", cancellation.Token, meter.TimeZoneId, meter.Manufacturer);
    exitCode = await commands.RunAsync(args) ? 0 : 1;
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.Error.WriteLine("Operation canceled.");
    exitCode = 1;
}
catch (GXDLMSException ex) when (phase == "Connection")
{
    Console.Error.WriteLine($"Association or HDLC negotiation failed: {Redact(ex.Message)}");
    exitCode = 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"{phase} failed: {Redact(ex.Message)}");
    exitCode = 1;
}
finally
{
    try
    {
        await reader.CloseAsync(CancellationToken.None);
        Console.WriteLine("Disconnected.");
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Disconnect failed: {Redact(ex.Message)}");
        exitCode = 1;
    }
}

return exitCode;

string Redact(string message) => string.IsNullOrEmpty(password) ? message : message.Replace(password, "[redacted]");

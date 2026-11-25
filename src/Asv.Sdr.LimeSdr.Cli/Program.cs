using Asv.Sdr.LimeSdr;

if (args is [] or ["help" or "-h" or "--help"])
{
    PrintUsage(Console.Out);
    return 0;
}

using var cancellation = new CancellationTokenSource();
var progress = new ConsoleProgrammingProgress();
ConsoleCancelEventHandler onCancel = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    if (!cancellation.IsCancellationRequested)
    {
        progress.ReportCancellation();
        cancellation.Cancel();
    }
};

Console.CancelKeyPress += onCancel;
try
{
    switch (args)
    {
        case ["list"]:
            return ListDevices();
        case ["info", var selector]:
            return await ShowInfoAsync(selector, cancellation.Token);
        case ["flash", var selector, var imagePath]:
            return await FlashAsync(selector, imagePath, progress, cancellation.Token);
        default:
            PrintUsage(Console.Error);
            return 2;
    }
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.Error.WriteLine("Operation cancelled.");
    return 130;
}
catch (Exception error) when (error is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
{
    Console.Error.WriteLine("A compatible LimeSuite library and its native dependencies must be available to the process.");
    Console.Error.WriteLine(error.Message);
    return 1;
}
catch (Exception error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
finally
{
    Console.CancelKeyPress -= onCancel;
}

static void PrintUsage(TextWriter output)
{
    output.WriteLine("""
        ASV LimeSDR FPGA flash utility

        Usage
          asv-limeflash list
          asv-limeflash info <device>
          asv-limeflash flash <device> <image>
          asv-limeflash --help

        Use the serial number or full connection string from list for <device>.
        For LimeSDR Mini v2, use the .bit image for USB programming.
        After a successful write, power-cycle the board and run info to check the loaded gateware.
        """);
}

static int ListDevices()
{
    var devices = LimeSdrDevice.GetAvailableDevices();
    if (devices.Count == 0)
    {
        Console.WriteLine("No LimeSDR devices found.");
    }
    foreach (var device in devices)
    {
        Console.WriteLine(device);
    }
    return 0;
}

static async Task<int> ShowInfoAsync(string selector, CancellationToken cancel)
{
    var deviceId = SelectDevice(selector);
    cancel.ThrowIfCancellationRequested();
    using var device = LimeSdrDevice.OpenForProgramming(deviceId);
    var info = await device.GetDeviceInfo(cancel);
    var modes = await device.GetProgramModes(cancel);
    Console.WriteLine($"Device: {info.DeviceName}");
    Console.WriteLine($"Connection: {deviceId}");
    Console.WriteLine($"Board serial: 0x{info.BoardSerialNumber:X}");
    Console.WriteLine($"Hardware version: {info.HardwareVersion}");
    Console.WriteLine($"Firmware version: {info.FirmwareVersion}");
    Console.WriteLine($"Gateware version: {info.GatewareVersion}");
    Console.WriteLine($"Gateware target: {info.GatewareTargetBoard}");
    Console.WriteLine($"LimeSuite version: {LimeSdrDevice.GetApiVersion()}");
    Console.WriteLine($"Programming modes: {string.Join(", ", modes)}");
    return 0;
}

static async Task<int> FlashAsync(
    string selector,
    string imagePath,
    ConsoleProgrammingProgress progress,
    CancellationToken cancel
)
{
    var extension = Path.GetExtension(imagePath);
    if (extension.Equals(".mcs", StringComparison.OrdinalIgnoreCase)
        || extension.Equals(".hex", StringComparison.OrdinalIgnoreCase))
    {
        Console.Error.WriteLine("Use a binary image for USB programming. For LimeSDR Mini v2, supply the .bit image.");
        return 2;
    }

    var image = await File.ReadAllBytesAsync(imagePath, cancel);
    if (image.Length == 0)
    {
        Console.Error.WriteLine("The gateware image is empty.");
        return 2;
    }

    var deviceId = SelectDevice(selector);
    cancel.ThrowIfCancellationRequested();
    Console.WriteLine($"Programming {deviceId}");
    Console.WriteLine($"Image: {Path.GetFullPath(imagePath)} ({image.Length} bytes)");

    LimeSdrProgrammingResult result;
    try
    {
        using var device = LimeSdrDevice.OpenForProgramming(deviceId);
        result = await device.ProgramFpgaFlash(image, progress, cancel);
    }
    finally
    {
        progress.Complete();
    }

    if (!result.IsSuccess)
    {
        Console.Error.WriteLine($"FPGA flash write failed with LimeSuite code {result.NativeResultCode}.");
        if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
        {
            Console.Error.WriteLine(result.ErrorMessage);
        }
        return 1;
    }

    Console.WriteLine("LimeSuite reported a successful FPGA flash write.");
    Console.WriteLine("Fully disconnect power, then reconnect the board and run info to check the loaded gateware.");
    return 0;
}

static string SelectDevice(string selector)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(selector);
    var matches = LimeSdrDevice.GetAvailableDevices()
        .Where(device => MatchesDevice(device, selector))
        .Take(2)
        .ToArray();
    return matches.Length switch
    {
        0 => throw new InvalidOperationException($"No device matches '{selector}'. Run list to see available devices."),
        1 => matches[0],
        _ => throw new InvalidOperationException($"More than one device matches '{selector}'. Use the full connection string from list."),
    };
}

static bool MatchesDevice(string deviceId, string selector)
{
    if (deviceId.Equals(selector, StringComparison.Ordinal))
    {
        return true;
    }

    const string serialPrefix = "serial=";
    return deviceId.Split(',', StringSplitOptions.TrimEntries).Any(field =>
        field.StartsWith(serialPrefix, StringComparison.OrdinalIgnoreCase)
        && field.AsSpan(serialPrefix.Length).Equals(selector.AsSpan(), StringComparison.OrdinalIgnoreCase));
}

sealed class ConsoleProgrammingProgress : IProgress<LimeSdrProgrammingProgress>
{
    private const int BarWidth = 28;
    private readonly object _sync = new();
    private readonly bool _interactive = !Console.IsErrorRedirected;
    private LimeSdrProgrammingProgress? _latest;
    private int _lastPercent = -1;
    private string? _renderedLine;
    private bool _cancellationRequested;

    public void Report(LimeSdrProgrammingProgress value)
    {
        var percent = value.TotalBytes > 0
            ? (int)Math.Clamp(100L * value.BytesSent / value.TotalBytes, 0, 100)
            : 0;
        lock (_sync)
        {
            var changed = percent != _lastPercent || value.Message != _latest?.Message;
            _latest = value;
            _lastPercent = percent;
            if (_interactive && changed)
            {
                WriteProgress(value, _cancellationRequested ? "finishing write" : value.Message);
            }
        }
    }

    public void ReportCancellation()
    {
        lock (_sync)
        {
            _cancellationRequested = true;
            if (_interactive && _latest is { } value)
            {
                WriteProgress(value, "finishing write");
            }
            else
            {
                Console.Error.WriteLine("Cancellation requested. Wait for any active flash write to finish.");
            }
        }
    }

    public void Complete()
    {
        lock (_sync)
        {
            if (_latest is not { } value)
            {
                return;
            }

            WriteProgress(value, value.Message);
            if (_interactive)
            {
                Console.Error.WriteLine();
            }
            _latest = null;
        }
    }

    private void WriteProgress(LimeSdrProgrammingProgress value, string message)
    {
        var width = _interactive ? GetLineWidth() : int.MaxValue;
        var line = $"{_lastPercent,3}%  {value.BytesSent}/{value.TotalBytes} bytes";
        var barWidth = Math.Clamp(width - line.Length - 4, 0, BarWidth);
        if (barWidth > 0)
        {
            var filled = barWidth * _lastPercent / 100;
            line = $"[{new string('#', filled)}{new string('-', barWidth - filled)}]  {line}";
        }

        if (!string.IsNullOrWhiteSpace(message))
        {
            line += $"  {message.Replace('\r', ' ').Replace('\n', ' ')}";
        }
        if (line.Length > width)
        {
            line = line[..width];
        }

        if (!_interactive)
        {
            Console.Error.WriteLine(line);
        }
        else if (_renderedLine != line)
        {
            var previousWidth = Math.Min(width, _renderedLine?.Length ?? 0);
            Console.Error.Write($"\r{line.PadRight(previousWidth)}");
            _renderedLine = line;
        }
    }

    private static int GetLineWidth()
    {
        try
        {
            var windowWidth = Console.WindowWidth;
            if (windowWidth > 0)
            {
                return Math.Max(1, windowWidth - 1);
            }
        }
        catch (IOException)
        {
        }
        return 79;
    }
}

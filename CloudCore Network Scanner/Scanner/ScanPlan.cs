using System.Globalization;
using System.Net;

namespace CloudCoreNetworkScanner.Scanner;

public enum ScanMode
{
    Ping,
    Tcp,
    PingAndTcp
}

public sealed class ScanPlan
{
    private const int MaxTargets = 4096;
    private const int MaxTcpAttempts = 262144;

    private ScanPlan(uint firstAddress, int targetCount, IReadOnlyList<int> ports, ScanMode mode, int timeoutMilliseconds)
    {
        FirstAddress = firstAddress;
        TargetCount = targetCount;
        Ports = ports;
        Mode = mode;
        Timeout = TimeSpan.FromMilliseconds(timeoutMilliseconds);
    }

    public int TargetCount { get; }
    public ScanMode Mode { get; }
    internal uint FirstAddress { get; }
    internal IReadOnlyList<int> Ports { get; }
    internal TimeSpan Timeout { get; }

    public static ScanPlan Create(string targets, string ports, ScanMode mode, int timeoutMilliseconds)
    {
        if (!Enum.IsDefined(mode))
            throw new ArgumentOutOfRangeException(nameof(mode), "Select a scan mode.");

        if (timeoutMilliseconds is < 50 or > 5000)
            throw new ArgumentOutOfRangeException(nameof(timeoutMilliseconds), "Enter a timeout between 50 and 5000 milliseconds.");

        var (first, last) = ParseTargets(targets.Trim());
        var targetCount = (ulong)last - first + 1;
        if (targetCount > MaxTargets)
            throw new ArgumentException($"A scan can cover up to {MaxTargets:N0} IP addresses. Enter a smaller block or range.");

        var scanPorts = mode == ScanMode.Ping ? [] : ParsePorts(ports);
        if (targetCount * (ulong)scanPorts.Count > MaxTcpAttempts)
            throw new ArgumentException($"A scan can make up to {MaxTcpAttempts:N0} TCP checks. Enter fewer addresses or ports.");

        return new ScanPlan(first, (int)targetCount, scanPorts, mode, timeoutMilliseconds);
    }

    internal IPAddress GetAddress(int index)
    {
        var address = FirstAddress + (uint)index;
        return new IPAddress([(byte)(address >> 24), (byte)(address >> 16), (byte)(address >> 8), (byte)address]);
    }

    private static (uint First, uint Last) ParseTargets(string targets)
    {
        uint first;
        uint last;
        if (targets.Contains('/'))
        {
            var parts = targets.Split('/', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var prefix)
                || prefix is < 0 or > 32)
                throw new ArgumentException("Enter an IPv4 block with a CIDR prefix from /0 through /32.");

            var address = ParseAddress(parts[0]);
            var mask = prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);
            first = address & mask;
            last = first | ~mask;
        }
        else if (targets.Contains('-'))
        {
            var parts = targets.Split('-', StringSplitOptions.TrimEntries);
            if (parts.Length != 2)
                throw new ArgumentException("Enter a starting and ending IPv4 address separated by a hyphen.");

            first = ParseAddress(parts[0]);
            last = ParseAddress(parts[1]);
            if (first > last)
                throw new ArgumentException("The ending address must be greater than or equal to the starting address.");
        }
        else
        {
            first = last = ParseAddress(targets);
        }

        const uint firstUnicast = 0x01000000; // 1.0.0.0
        const uint lastUnicast = 0xdfffffff; // 223.255.255.255
        if (first < firstUnicast || last > lastUnicast)
            throw new ArgumentException("Enter a public or private IPv4 unicast address, block, or range.");

        return (first, last);
    }

    private static uint ParseAddress(string text)
    {
        var parts = text.Split('.');
        if (parts.Length == 4)
        {
            uint address = 0;
            foreach (var part in parts)
            {
                if (part.Length is < 1 or > 3 || (part.Length > 1 && part[0] == '0')
                    || part.Any(character => !char.IsAsciiDigit(character))
                    || !byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var octet))
                    throw new ArgumentException("Enter a dotted-decimal IPv4 address, such as 192.168.1.10.");

                address = (address << 8) | octet;
            }

            return address;
        }

        throw new ArgumentException("Enter a dotted-decimal IPv4 address, such as 192.168.1.10.");
    }

    private static IReadOnlyList<int> ParsePorts(string text)
    {
        var ranges = new List<(int First, int Last)>();
        foreach (var entry in text.Split(',', StringSplitOptions.TrimEntries))
        {
            var parts = entry.Split('-', StringSplitOptions.TrimEntries);
            if (parts.Length > 2)
                throw new ArgumentException("Enter TCP ports or ranges separated by commas, such as 22,80,443,8000-8010.");

            var first = ParsePort(parts[0]);
            var last = parts.Length == 2 ? ParsePort(parts[1]) : first;
            if (first > last)
                throw new ArgumentException("The ending TCP port must be greater than or equal to the starting port.");

            ranges.Add((first, last));
        }

        ranges.Sort((left, right) => left.First.CompareTo(right.First));
        var ports = new List<int>();
        var previousLast = 0;
        foreach (var (first, last) in ranges)
        {
            for (var port = Math.Max(first, previousLast + 1); port <= last; port++)
                ports.Add(port);

            previousLast = Math.Max(previousLast, last);
        }

        return ports;
    }

    private static int ParsePort(string text)
    {
        if (text.Length is < 1 or > 5 || text.Any(character => !char.IsAsciiDigit(character))
            || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
            throw new ArgumentException("Enter TCP ports from 1 to 65535, separated by commas. Use a hyphen for a range.");

        return port;
    }
}

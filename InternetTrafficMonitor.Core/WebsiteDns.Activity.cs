using System.Buffers.Binary;

namespace InternetTrafficMonitor.Core;

public static partial class WebsiteDns
{
    public static bool IsWebsiteRequest(ReadOnlySpan<byte> query, int questionLength) =>
        questionLength >= 4 && questionLength <= query.Length &&
        BinaryPrimitives.ReadUInt16BigEndian(query[(questionLength - 2)..]) == 1 &&
        BinaryPrimitives.ReadUInt16BigEndian(query[(questionLength - 4)..]) is 1 or 28 or 64 or 65;

    public static WebsiteActivityResult ClassifyActivity(ReadOnlySpan<byte> answer, bool fromFamilyResolver)
    {
        if (answer.Length < 12)
            return WebsiteActivityResult.DnsError;

        int answerCount = BinaryPrimitives.ReadUInt16BigEndian(answer[6..]);
        int responseCode = answer[3] & 15;
        if (fromFamilyResolver && HasFamilyBlockSignal(answer, answerCount))
            return WebsiteActivityResult.BlockedByCloudflare;

        return responseCode switch
        {
            0 when answerCount > 0 => WebsiteActivityResult.Resolved,
            0 or 3 => WebsiteActivityResult.NoAnswer,
            _ => WebsiteActivityResult.DnsError
        };
    }

    private static bool HasFamilyBlockSignal(ReadOnlySpan<byte> packet, int answerCount)
    {
        if (BinaryPrimitives.ReadUInt16BigEndian(packet[4..]) != 1)
            return false;
        int offset = 12;
        if (!SkipDnsName(packet, ref offset) || offset + 4 > packet.Length)
            return false;
        offset += 4;

        int authorityCount = BinaryPrimitives.ReadUInt16BigEndian(packet[8..]);
        int additionalCount = BinaryPrimitives.ReadUInt16BigEndian(packet[10..]);
        bool hasSinkhole = false;
        bool hasOtherAddress = false;
        for (int index = 0; index < answerCount + authorityCount + additionalCount; index++)
        {
            if (!SkipDnsName(packet, ref offset) || offset + 10 > packet.Length)
                return false;
            int type = BinaryPrimitives.ReadUInt16BigEndian(packet[offset..]);
            int recordClass = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 2)..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(packet[(offset + 8)..]);
            offset += 10;
            if (offset + length > packet.Length)
                return false;

            var data = packet.Slice(offset, length);
            if (index < answerCount && recordClass == 1 && ((type == 1 && length == 4) || (type == 28 && length == 16)))
            {
                if (data.IndexOfAnyExcept((byte)0) < 0)
                    hasSinkhole = true;
                else
                    hasOtherAddress = true;
            }
            else if (index >= answerCount + authorityCount && type == 41 && HasFilteredDnsError(data))
                return true;
            offset += length;
        }
        return hasSinkhole && !hasOtherAddress;
    }

    private static bool HasFilteredDnsError(ReadOnlySpan<byte> options)
    {
        while (options.Length >= 4)
        {
            int code = BinaryPrimitives.ReadUInt16BigEndian(options);
            int length = BinaryPrimitives.ReadUInt16BigEndian(options[2..]);
            options = options[4..];
            if (length > options.Length)
                return false;
            if (code == 15 && length >= 2 && BinaryPrimitives.ReadUInt16BigEndian(options) is >= 15 and <= 18)
                return true;
            options = options[length..];
        }
        return false;
    }

    private static bool SkipDnsName(ReadOnlySpan<byte> packet, ref int offset)
    {
        while (offset < packet.Length)
        {
            int length = packet[offset++];
            if (length == 0)
                return true;
            if ((length & 0xc0) == 0xc0)
                return offset < packet.Length && ((length & 0x3f) << 8 | packet[offset++]) < packet.Length;
            if (length > 63 || offset + length >= packet.Length)
                return false;
            offset += length;
        }
        return false;
    }
}

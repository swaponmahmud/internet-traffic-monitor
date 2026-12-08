using System.Globalization;
using System.IO;

namespace CloudCoreArchiveManager.Engine;

public sealed partial class ArchiveService
{
    private static ArchiveContents ParseListing(string output)
    {
        var properties = new Dictionary<string, string>(StringComparer.Ordinal);
        var member = new Dictionary<string, string>(StringComparer.Ordinal);
        var entries = new List<ArchiveEntry>();
        var inHeader = false;
        var inMembers = false;
        var readingComment = false;
        using var lines = new StringReader(output);
        while (lines.ReadLine() is { } line)
        {
            if (!inMembers && line is "--" or "----")
            {
                inHeader = true;
                readingComment = false;
                continue;
            }
            if (!inMembers && line == "----------")
            {
                inMembers = true;
                readingComment = false;
                continue;
            }
            if (!inHeader)
                continue;

            if (inMembers && line.Length == 0)
            {
                AppendMember(entries, member);
                member.Clear();
                continue;
            }

            var divider = line.IndexOf(" = ", StringComparison.Ordinal);
            if (divider <= 0)
            {
                if (readingComment && line.Length != 0)
                    properties["Comment"] += Environment.NewLine + line;
                continue;
            }

            var key = line[..divider];
            var value = line[(divider + 3)..];
            if (inMembers)
            {
                if (key == "Path" && member.ContainsKey("Path"))
                {
                    AppendMember(entries, member);
                    member.Clear();
                }
                member[key] = value;
            }
            else
            {
                properties[key] = value;
                readingComment = key == "Comment";
            }
        }
        AppendMember(entries, member);

        var format = Value(properties, "Type");
        if (format.Length == 0)
            throw new ArchiveException("The archive engine did not recognize the archive format.");
        var physicalSize = ParseSize(Value(properties, "Total Physical Size")) ?? ParseSize(Value(properties, "Physical Size"));
        var volumeCount = ParseSize(Value(properties, "Volumes")) ??
            (Value(properties, "Multivolume") == "+" || format.Equals("Split", StringComparison.OrdinalIgnoreCase) ? 2 : 1);
        return new ArchiveContents(entries.AsReadOnly(), format, physicalSize, Value(properties, "Comment"),
            Value(properties, "Solid") == "+", (int)Math.Clamp(volumeCount, 1, int.MaxValue));
    }

    private static void AppendMember(ICollection<ArchiveEntry> entries, IReadOnlyDictionary<string, string> fields)
    {
        if (!fields.TryGetValue("Path", out var path))
            return;
        var attributes = Value(fields, "Attributes");
        var attributeParts = attributes.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var isDirectory = Value(fields, "Folder") == "+" || (attributeParts.FirstOrDefault()?.Contains('D') ?? false) ||
            attributeParts.Any(part => part.StartsWith('d') && part.Length >= 10);
        if (isDirectory && path is "." or "./" or ".\\")
            return;

        var modifiedText = Value(fields, "Modified");
        DateTime? modified = DateTime.TryParse(modifiedText, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)
            ? date
            : null;
        var entry = new ArchiveEntry(path,
            ParseSize(Value(fields, "Size")) ?? 0,
            ParseSize(Value(fields, "Packed Size")),
            modified, isDirectory, Value(fields, "Encrypted") == "+",
            Value(fields, "CRC"), Value(fields, "Method"), attributes)
        {
            IsLink = Value(fields, "Symbolic Link").Length != 0 || Value(fields, "Hard Link").Length != 0 ||
                attributeParts.Any(part => part.StartsWith('l') && part.Length >= 10)
        };
        entries.Add(entry);
    }

    private static string Value(IReadOnlyDictionary<string, string> fields, string key) =>
        fields.TryGetValue(key, out var value) ? value : string.Empty;

    private static long? ParseSize(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var size) ? size : null;
}

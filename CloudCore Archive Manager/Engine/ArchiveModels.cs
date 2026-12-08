using System.IO;

namespace CloudCoreArchiveManager.Engine;

public sealed record ArchiveEntry(
    string Path,
    long Size,
    long? PackedSize,
    DateTime? Modified,
    bool IsDirectory,
    bool IsEncrypted,
    string Crc,
    string Method,
    string Attributes)
{
    internal bool IsLink { get; init; }
}

public sealed record ArchiveContents(
    IReadOnlyList<ArchiveEntry> Entries,
    string Format,
    long? PhysicalSize,
    string Comment,
    bool IsSolid,
    int VolumeCount);

public sealed class ArchiveCreationOptions
{
    public string Format { get; init; } = "7z";
    public int CompressionLevel { get; init; } = 5;
    public string? Password { get; init; }
    public bool EncryptHeaders { get; init; }
    public bool Solid { get; init; } = true;
    public long? VolumeSizeBytes { get; init; }
    public bool SelfExtracting { get; init; }
}

public enum ArchiveOverwrite
{
    Skip,
    Replace,
    Rename
}

public sealed class ArchiveExtractOptions
{
    public string? Password { get; init; }
    public IReadOnlyList<string>? Entries { get; init; }
    public ArchiveOverwrite Overwrite { get; init; } = ArchiveOverwrite.Skip;
    public bool PreservePaths { get; init; } = true;
}

public sealed record ArchiveProgress(int Percent, string Message);

public sealed class ArchiveException(
    string message,
    bool passwordRequired = false,
    int? exitCode = null,
    Exception? innerException = null) : IOException(message, innerException)
{
    public bool PasswordRequired { get; } = passwordRequired;
    public int? ExitCode { get; } = exitCode;
}

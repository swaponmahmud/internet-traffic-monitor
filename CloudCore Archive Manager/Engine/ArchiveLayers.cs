using System.IO;

namespace CloudCoreArchiveManager.Engine;

public sealed partial class ArchiveService
{
    private static async Task<ArchiveLayer> OpenLayerAsync(string fullPath, string? password, CancellationToken cancellationToken)
    {
        var outer = await ReadListingAsync(fullPath, password, cancellationToken).ConfigureAwait(false);
        var name = Path.GetFileName(fullPath).ToLowerInvariant();
        var format = outer.Format.ToLowerInvariant() switch
        {
            "gzip" when name.EndsWith(".tar.gz") || name.EndsWith(".tgz") => "tar.gz",
            "bzip2" when name.EndsWith(".tar.bz2") || name.EndsWith(".tbz2") || name.EndsWith(".tbz") => "tar.bz2",
            "xz" when name.EndsWith(".tar.xz") || name.EndsWith(".txz") => "tar.xz",
            _ => null
        };
        if (format is null)
            return new ArchiveLayer(fullPath, outer);

        ValidateExtractableEntries(outer.Entries);
        var workspace = new TemporaryDirectory();
        try
        {
            await ArchiveProcess.RunAsync("e", fullPath, ["-y", "-aou", "-snz", $"-o{workspace.Path}"], password, null,
                "Reading compressed TAR archive", cancellationToken).ConfigureAwait(false);
            var files = EnumerateTree(workspace.Path, cancellationToken).Skip(1).ToArray();
            if (files.Length != 1 || files[0].IsDirectory)
                throw new ArchiveException("The compressed TAR archive does not contain a single TAR stream.");

            var innerPath = files[0].Path;
            var inner = await ReadListingAsync(innerPath, password, cancellationToken).ConfigureAwait(false);
            if (!inner.Format.Equals("tar", StringComparison.OrdinalIgnoreCase))
                throw new ArchiveException($"The file inside the {format} archive is not a TAR archive.");
            return new ArchiveLayer(innerPath, inner with { Format = format, PhysicalSize = outer.PhysicalSize }, workspace);
        }
        catch
        {
            workspace.Dispose();
            throw;
        }
    }

    private static async Task<ArchiveContents> ReadListingAsync(string fullPath, string? password, CancellationToken cancellationToken)
    {
        var output = await ArchiveProcess.RunAsync("l", fullPath, ["-slt"], password, null, "Reading archive", cancellationToken)
            .ConfigureAwait(false);
        return ParseListing(output);
    }

    private sealed class ArchiveLayer(string path, ArchiveContents contents, TemporaryDirectory? workspace = null) : IDisposable
    {
        public string Path { get; } = path;
        public ArchiveContents Contents { get; } = contents;
        public void Dispose() => workspace?.Dispose();
    }
}

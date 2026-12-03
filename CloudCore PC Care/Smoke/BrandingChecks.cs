using System.Buffers.Binary;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class BrandingChecks
{
    private const int IconResource = 3;
    private const int GroupIconResource = 14;
    private static readonly int[] RequiredSizes = [16, 32, 48, 256];
    private static string SourcePath => Path.Combine(AppContext.BaseDirectory, "CloudCorePcCare.Brand.ico");

    public static void ValidateExecutable(string executable)
    {
        var actualPath = Path.GetFullPath(executable);
        var expectedFrames = ReadSourceFrames();
        const uint loadWithoutExecuting = 0x00000002 | 0x00000020;
        var module = LoadLibraryExW(actualPath, IntPtr.Zero, loadWithoutExecuting);
        if (module == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not read icon resources in {actualPath}.");
        try
        {
            var matched = false;
            EnumResourceNamesW(module, GroupIconResource, (handle, _, groupName, _) =>
            {
                var group = ReadResource(handle, groupName, GroupIconResource);
                var candidates = ReadGroup(directory: group, module: handle);
                matched = RequiredSizes.All(size => candidates.Any(frame =>
                    frame.Width == size && frame.Height == size && expectedFrames.Any(expected =>
                        expected.Width == size && expected.Height == size && expected.Data.AsSpan().SequenceEqual(frame.Data))));
                return !matched;
            }, IntPtr.Zero);

            if (!matched)
                throw new InvalidOperationException($"Canonical 16, 32, 48 and 256 px icons were not embedded in {actualPath}.");
        }
        finally
        {
            FreeLibrary(module);
        }
        Console.WriteLine($"PASS: canonical 16, 32, 48 and 256 px native icons in {Path.GetFileName(actualPath)}.");
    }

    public static void ValidateWindowIcons(params Window[] windows)
    {
        using var file = File.OpenRead(SourcePath);
        var frames = new IconBitmapDecoder(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames;
        foreach (var window in windows)
        {
            if (window.Icon is not BitmapSource bitmap || !frames.Any(frame =>
                    frame.PixelWidth == bitmap.PixelWidth && frame.PixelHeight == bitmap.PixelHeight &&
                    Pixels(frame).AsSpan().SequenceEqual(Pixels(bitmap))))
                throw new InvalidOperationException($"The window '{window.Title}' does not display the canonical icon.");
        }
        Console.WriteLine("PASS: main and About windows use the canonical icon.");
    }

    private static byte[] Pixels(BitmapSource source)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var stride = checked(converted.PixelWidth * 4);
        var pixels = new byte[checked(stride * converted.PixelHeight)];
        converted.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private static IconFrame[] ReadSourceFrames()
    {
        var ico = File.ReadAllBytes(SourcePath);
        var count = ReadDirectoryCount(ico, 16);
        var frames = new IconFrame[count];
        for (var index = 0; index < count; index++)
        {
            var entry = ico.AsSpan(6 + 16 * index, 16);
            var length = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]));
            var offset = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]));
            frames[index] = new IconFrame(Dimension(entry[0]), Dimension(entry[1]), ico.AsSpan(offset, length).ToArray());
        }
        if (RequiredSizes.Any(size => !frames.Any(frame => frame.Width == size && frame.Height == size)))
            throw new InvalidDataException("The canonical icon requires 16, 32, 48 and 256 px frames.");
        return frames;
    }

    private static IconFrame[] ReadGroup(byte[] directory, nint module)
    {
        if (directory.Length == 0)
            return [];
        var count = ReadDirectoryCount(directory, 14);
        var frames = new IconFrame[count];
        for (var index = 0; index < count; index++)
        {
            var entry = directory.AsSpan(6 + 14 * index, 14);
            var id = BinaryPrimitives.ReadUInt16LittleEndian(entry[12..]);
            frames[index] = new IconFrame(Dimension(entry[0]), Dimension(entry[1]), ReadResource(module, id, IconResource));
        }
        return frames;
    }

    private static ushort ReadDirectoryCount(ReadOnlySpan<byte> directory, int entryLength)
    {
        if (directory.Length < 6 || BinaryPrimitives.ReadUInt16LittleEndian(directory) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(directory[2..]) != 1)
            throw new InvalidDataException("Invalid icon directory header.");
        var count = BinaryPrimitives.ReadUInt16LittleEndian(directory[4..]);
        if (count == 0 || directory.Length < 6 + count * entryLength)
            throw new InvalidDataException("Empty or truncated icon directory.");
        return count;
    }

    private static byte[] ReadResource(nint module, nint name, nint type)
    {
        var resource = FindResourceW(module, name, type);
        if (resource == IntPtr.Zero)
            return [];
        var length = checked((int)SizeofResource(module, resource));
        var loaded = LoadResource(module, resource);
        if (length == 0 || loaded == IntPtr.Zero)
            return [];
        var address = LockResource(loaded);
        if (address == IntPtr.Zero)
            return [];
        var bytes = new byte[length];
        Marshal.Copy(address, bytes, 0, length);
        return bytes;
    }

    private static int Dimension(byte dimension) => dimension == 0 ? 256 : dimension;

    private sealed record IconFrame(int Width, int Height, byte[] Data);

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumResourceNameCallback(nint module, nint type, nint name, nint parameter);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadLibraryExW(string file, nint reserved, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(nint module);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumResourceNamesW(nint module, nint type, EnumResourceNameCallback callback, nint parameter);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint FindResourceW(nint module, nint name, nint type);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint SizeofResource(nint module, nint resource);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LoadResource(nint module, nint resource);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LockResource(nint resource);
}

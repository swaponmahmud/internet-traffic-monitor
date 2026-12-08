using System.Reflection;

namespace CloudCoreNetworkScanner;

internal static class ProductInfo
{
    private static readonly Assembly ProductAssembly = typeof(ProductInfo).Assembly;

    public static string Name { get; } = ProductAssembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
    public static Version Version { get; } = ProductAssembly.GetName().Version!;
}

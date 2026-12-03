using System.Reflection;

namespace CloudCorePcCare;

internal static class ProductInfo
{
    private static readonly Assembly AppAssembly = typeof(ProductInfo).Assembly;

    public static string Name => AppAssembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
    public static string Publisher => AppAssembly.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company;
    public static string PublisherLabel => $"Publisher: {Publisher}";
    public static string Version => AppAssembly.GetName().Version!.ToString(3);
    public static Uri Website => new(AppAssembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "Website").Value!);
}

using System.Diagnostics;

namespace CloudCorePcCare;

internal static class PublisherChecks
{
    public static void Validate(AboutWindow about, string executable)
    {
        const string publisher = "CloudCoreSoft";
        if (!about.PublisherText.IsVisible || about.PublisherText.ActualWidth <= 0 ||
            about.PublisherText.ActualHeight <= 0 || about.PublisherText.Text != "Publisher: CloudCoreSoft")
            throw new InvalidOperationException("The About publisher was not visible.");

        if (about.WebsiteLink.NavigateUri.AbsoluteUri != "https://cloudcoresoft.com/")
            throw new InvalidOperationException("The About publisher website was incorrect.");

        var assemblyMetadata = FileVersionInfo.GetVersionInfo(typeof(ProductInfo).Assembly.Location);
        var exeMetadata = FileVersionInfo.GetVersionInfo(executable);
        if (assemblyMetadata.CompanyName != publisher || exeMetadata.CompanyName != publisher)
            throw new InvalidOperationException("App publisher metadata was incorrect.");
    }
}

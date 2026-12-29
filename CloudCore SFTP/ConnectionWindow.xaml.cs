using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace CloudCoreSftp;

public partial class ConnectionWindow : GlassWindow
{
    private List<SavedSite> saved = [];
    private bool probing;
    private bool refreshingSites;

    public ConnectionWindow()
    {
        InitializeComponent();
        ProtocolSelector.ItemsSource = ProtocolCatalog.Choices;
        ProtocolSelector.SelectedIndex = 0;
        Closing += (_, args) => args.Cancel = probing;
        Loaded += (_, _) =>
        {
            try
            {
                saved = SavedSites.Read();
                UpdateSites();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                SaveButton.IsEnabled = false;
                ErrorText.Text = $"Saved sites are unavailable. {ex.Message}";
            }
            Host.Focus();
        };
    }

    public string HostName => Host.Text.Trim();
    public int PortNumber { get; private set; }
    public string UserName => Username.Text.Trim();
    public string PrivateKeyPath => KeyPath.Text.Trim();
    public string HostFingerprint => Fingerprint.Text.Trim();
    private ProtocolChoice Choice => (ProtocolChoice)ProtocolSelector.SelectedItem;
    internal SavedSite LoginProfile { get; private set; } = null!;
    internal string TakeSessionToken()
    {
        string token = SessionToken.Password;
        SessionToken.Clear();
        return token;
    }
    internal SavedSite? SiteToRemember { get; private set; }

    public string TakeSecret()
    {
        string password = Secret.Password;
        Secret.Clear();
        return password;
    }

    private void KeyChanged(object sender, TextChangedEventArgs e)
    {
        Secret.Clear();
        if (ProtocolSelector.SelectedItem is ProtocolChoice choice && ProtocolCatalog.UsesSsh(choice.Protocol))
            SecretLabel.Content = PrivateKeyPath.Length == 0 ? "Pass_word" : "Key pass_word (if encrypted)";
    }

    private void ProtocolChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProtocolSelector.SelectedItem is not ProtocolChoice choice)
            return;
        bool ssh = ProtocolCatalog.UsesSsh(choice.Protocol);
        bool s3 = choice.Protocol == ConnectionProtocol.AmazonS3;
        bool webDav = choice.Protocol == ConnectionProtocol.WebDav;
        ProtocolBadge.Text = choice.Label;
        Port.Text = choice.Port.ToString(CultureInfo.InvariantCulture);
        PortFields.Visibility = s3 || webDav ? Visibility.Collapsed : Visibility.Visible;
        RegionFields.Visibility = S3Options.Visibility = s3 ? Visibility.Visible : Visibility.Collapsed;
        SshOptions.Visibility = ssh ? Visibility.Visible : Visibility.Collapsed;
        AdvancedOptions.Visibility = ssh || s3 ? Visibility.Visible : Visibility.Collapsed;
        AdvancedOptions.IsExpanded = false;
        HostLabel.Content = s3 ? "_Bucket" : webDav ? "Server _URL" : "_Host";
        UserLabel.Content = s3 ? "_Access key ID" : "_Username";
        KeyPath.Clear();
        Fingerprint.Clear();
        Secret.Clear();
        SessionToken.Clear();
        SecretLabel.Content = s3 ? "Secret access _key" : "Pass_word";
        ProtocolHint.Text = choice.Protocol switch
        {
            ConnectionProtocol.Ftp => "FTP sends credentials and files in plain text. Select FTPS for TLS.",
            ConnectionProtocol.WebDav => "Use the full WebDAV URL. HTTPS protects credentials and file transfers.",
            ConnectionProtocol.AmazonS3 => "Enter the bucket and AWS region. Temporary credentials need a session token.",
            _ => "Enter the password or passphrase when you log in."
        };
    }

    private void BrowseKey(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choose SSH private key", CheckFileExists = true };
        if (dialog.ShowDialog(this) == true)
            KeyPath.Text = dialog.FileName;
    }

    private void UpdateSites(SavedSite? selection = null)
    {
        refreshingSites = true;
        try
        {
            Sites.ItemsSource = saved.OrderBy(site => site.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            Sites.SelectedItem = selection;
        }
        finally { refreshingSites = false; }
        RemoveButton.IsEnabled = selection is not null;
        SiteHeading.Text = selection?.Name ?? "New site";
    }

    private void SelectSite(object sender, SelectionChangedEventArgs e)
    {
        if (refreshingSites)
            return;

        var site = Sites.SelectedItem as SavedSite;
        RemoveButton.IsEnabled = site is not null;
        PopulateEditor(site);
    }

    private void NewSite(object sender, RoutedEventArgs e)
    {
        if (Sites.SelectedIndex >= 0)
            Sites.SelectedIndex = -1;
        else
            PopulateEditor(null);
        Host.Focus();
    }

    private void PopulateEditor(SavedSite? site)
    {
        SiteHeading.Text = site?.Name ?? "New site";
        ProtocolSelector.SelectedItem = ProtocolCatalog.Choices.First(choice =>
            choice.Protocol == (site?.Protocol ?? ConnectionProtocol.Sftp));
        Region.Text = site?.Region ?? "us-east-1";
        Host.Text = site?.Host ?? "";
        Port.Text = (site?.Port ?? 22).ToString(CultureInfo.InvariantCulture);
        Username.Text = site?.User ?? "";
        KeyPath.Text = site?.KeyPath ?? "";
        Fingerprint.Text = site?.Fingerprint ?? "";
        SiteName.Text = site?.Name ?? "";
        Secret.Clear();
        SessionToken.Clear();
        ErrorText.Text = "";
    }

    private void SaveSite(object sender, RoutedEventArgs e)
    {
        string name = SiteName.Text.Trim();
        if (name.Length == 0)
        {
            ErrorText.Text = "Enter a name for the saved site.";
            SiteName.Focus();
            return;
        }
        if (!TryReadSite(out var profile))
            return;

        var existing = saved.Find(site => string.Equals(site.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && existing != (Sites.SelectedItem as SavedSite) &&
            MessageBox.Show(this, $"Replace the saved settings for “{existing.Name}”?", "Replace saved site",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        if (!PersistSite(name, profile, existing))
            return;
        UpdateSites(profile);
        ErrorText.Text = $"Saved “{name}”.";
    }

    private void RemoveSite(object sender, RoutedEventArgs e)
    {
        if (Sites.SelectedItem is not SavedSite site)
            return;

        if (MessageBox.Show(this, $"Remove “{site.Name}” from saved sites?", "Remove saved site",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes ||
            !PersistSite(site.Name, null, site))
            return;

        UpdateSites();
        PopulateEditor(null);
        ErrorText.Text = $"Removed “{site.Name}”.";
    }

    private bool PersistSite(string name, SavedSite? replacement, SavedSite? expected)
    {
        try
        {
            saved = SavedSites.Update(name, replacement, expected);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ErrorText.Text = $"Could not save sites. {ex.Message}";
            return false;
        }
    }

    private async void Submit(object sender, RoutedEventArgs e)
    {
        if (!TryReadSite(out var profile, requireUser: true))
            return;

        PortNumber = profile.Port;
        if (ProtocolCatalog.UsesSsh(profile.Protocol) && HostFingerprint.Length == 0 && !await VerifyFirstConnection())
            return;

        SiteToRemember = ProtocolCatalog.UsesSsh(profile.Protocol) &&
            Sites.SelectedItem is SavedSite selected && selected.Fingerprint.Length == 0 && selected.Protocol == profile.Protocol &&
            selected.Port == profile.Port &&
            string.Equals(selected.Host, profile.Host, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(selected.Name, profile.Name, StringComparison.OrdinalIgnoreCase) ? selected : null;
        LoginProfile = profile with { Fingerprint = ProtocolCatalog.UsesSsh(profile.Protocol) ? HostFingerprint : "" };
        DialogResult = true;
    }

    private bool TryReadSite(out SavedSite profile, bool requireUser = false)
    {
        profile = null!;
        var protocol = Choice.Protocol;
        bool ssh = ProtocolCatalog.UsesSsh(protocol);
        bool s3 = protocol == ConnectionProtocol.AmazonS3;
        bool webDav = protocol == ConnectionProtocol.WebDav;
        string region = s3 ? Region.Text.Trim().ToLowerInvariant() : "us-east-1";
        if (webDav)
        {
            if (!Uri.TryCreate(HostName, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
                uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            {
                ErrorText.Text = "Enter a full WebDAV URL, such as https://server.example/dav/.";
                return false;
            }
            profile = new SavedSite(SiteName.Text.Trim(), uri.AbsoluteUri, uri.Port, UserName, "", "", protocol, region);
            return true;
        }

        if (s3)
        {
            if (!Regex.IsMatch(HostName, @"\A[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]\z") ||
                !Regex.IsMatch(region, @"\A[a-z]{2}(?:-[a-z0-9]+)+-[0-9]+\z"))
            {
                ErrorText.Text = "Enter a valid S3 bucket name and AWS region.";
                return false;
            }
            if (requireUser && (UserName.Length == 0 || Secret.SecurePassword.Length == 0))
            {
                ErrorText.Text = "Enter an AWS access key ID and secret access key.";
                return false;
            }
            profile = new SavedSite(SiteName.Text.Trim(), HostName, Choice.Port, UserName, "", "", protocol, region);
            return true;
        }

        if (Uri.CheckHostName(HostName) == UriHostNameType.Unknown)
            ErrorText.Text = "Enter a server hostname or IP address.";
        else if (requireUser && UserName.Length == 0)
            ErrorText.Text = "Enter your username to log in.";
        else if (!int.TryParse(Port.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ||
                 port is < 1 or > 65535)
            ErrorText.Text = "Enter a port from 1 to 65535.";
        else if (ssh && HostFingerprint.Length > 0 && !SftpSession.IsFingerprint(HostFingerprint))
        {
            AdvancedOptions.IsExpanded = true;
            ErrorText.Text = "Enter the server’s OpenSSH SHA256: fingerprint.";
            Fingerprint.Focus();
        }
        else
        {
            profile = new SavedSite(SiteName.Text.Trim(), HostName, port, UserName,
                ssh ? PrivateKeyPath : "", ssh ? HostFingerprint : "", protocol, region);
            return true;
        }
        return false;
    }

    private async Task<bool> VerifyFirstConnection()
    {
        string host = HostName;
        int port = PortNumber;
        var known = saved
            .Where(site => ProtocolCatalog.UsesSsh(site.Protocol) && site.Port == port && string.Equals(site.Host.TrimEnd('.'), host.TrimEnd('.'),
                StringComparison.OrdinalIgnoreCase) && SftpSession.IsFingerprint(site.Fingerprint))
            .Select(site => site.Fingerprint).Distinct(StringComparer.Ordinal).ToArray();
        if (known.Length == 1)
        {
            Fingerprint.Text = known[0];
            return true;
        }
        if (known.Length > 1)
        {
            AdvancedOptions.IsExpanded = true;
            ErrorText.Text = "Saved sites have different keys for this server. Select a saved site or enter the verified fingerprint.";
            return false;
        }

        string offered;
        try
        {
            probing = true;
            ErrorText.Text = "Reading the server key…";
            IsEnabled = false;
            offered = await Task.Run(() => SftpSession.ProbeHostFingerprint(host, port));
        }
        catch (Exception ex)
        {
            ErrorText.Text = $"Could not read the server key. {ex.Message}";
            return false;
        }
        finally
        {
            probing = false;
            IsEnabled = true;
        }

        ErrorText.Text = "";
        var review = new HostKeyWindow(host, port, offered) { Owner = this };
        if (review.ShowDialog() != true)
        {
            ErrorText.Text = "Server key approval was cancelled.";
            return false;
        }
        Fingerprint.Text = offered;
        return true;
    }
}

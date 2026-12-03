using CloudCorePcCare;

internal static class UpdateAuditChecks
{
    public static void Run()
    {
        const string source = """
            {"Arg":"https://cdn.winget.microsoft.com/cache","Name":"winget",
            "Type":"Microsoft.PreIndexed.Package","Identifier":"Microsoft.Winget.Source_8wekyb3d8bbwe"}
            """;
        Require(UpdateAudit.IsMicrosoftSource(source), "The Microsoft community catalog should be accepted.");
        Require(!UpdateAudit.IsMicrosoftSource(source.Replace("cdn.winget.microsoft.com", "example.com")),
            "An alternate catalog using the same name should be rejected.");
        Require(!UpdateAudit.IsMicrosoftSource(source.Replace("/cache", "/cache?changed=1")),
            "A catalog with additional URL parameters should be rejected.");
        Require(!UpdateAudit.IsMicrosoftSource("WinGet error"), "Unstructured catalog output should be rejected.");

        var table =
            "\u001b[2K\r-\r" +
            """
            Nom                             Identifiant                     Version  Disponible
            ------------------------------------------------------------------------------------
            Application Exemple             Example.App                      1.0      2.0
            Outil  de test                   Publisher.Sample.Tool            < 3.0    3.1-beta    winget
            2 upgrades available.
            """;
        var parsed = UpdateAudit.ReadWingetTable(table);
        Require(parsed.Items.Count == 2 && !parsed.Partial, "Two rows in a localized table should be parsed.");
        Require(parsed.Items[0].Detail.Contains("1.0 → 2.0") && parsed.Items[1].Detail.Contains("< 3.0 → 3.1-beta"),
            "Each row should preserve the installed and offered versions.");
        var offer = new SoftwareOffer("Example.App", "1.0", "2.0");
        Require(parsed.Items[0].Software == offer && parsed.Items[1].Software is null,
            "Only verified offers with concrete versions should have an update action.");
        Require(UpdateAudit.IsSameOffer([parsed.Items[0]], offer) &&
            !UpdateAudit.IsSameOffer(parsed.Items, offer) &&
            !UpdateAudit.IsSameOffer([parsed.Items[0]], offer with { InstalledVersion = "1.1" }) &&
            !UpdateAudit.IsSameOffer([parsed.Items[0]], offer with { AvailableVersion = "2.1" }),
            "Upgrade verification must match one row and the exact installed and available versions from the user's selection.");
        Require(UpdateAudit.UpgradeArguments(offer)?.SequenceEqual(
            ["upgrade", "--id", "Example.App", "--exact", "--source", "winget", "--version", "2.0",
                "--interactive", "--disable-interactivity"]) == true,
            "An upgrade should target only the reviewed package and version, allow installer UI, and avoid automatic consent flags.");
        Require(UpdateAudit.UpgradeArguments(offer with { Id = "--all" }) is null &&
            UpdateAudit.UpgradeArguments(offer with { Id = "Example.App…" }) is null &&
            UpdateAudit.UpgradeArguments(offer with { AvailableVersion = "--force" }) is null &&
            UpdateAudit.UpgradeArguments(offer with { AvailableVersion = "2.0..." }) is null &&
            UpdateAudit.UpgradeArguments(offer with { AvailableVersion = "2.0\n" }) is null,
            "Truncated or unsafe IDs and versions must never become shell arguments.");

        var duplicate = UpdateAudit.ReadWingetTable(table.Replace("Publisher.Sample.Tool", "example.app"));
        Require(duplicate.Items.Count == 2 && duplicate.Items.All(row => row.Software is null),
            "Multiple scoped entries for the same WinGet identifier must remain report-only.");
        Require(UpdateAudit.DescribeUpgradeExit(0).Succeeded &&
            UpdateAudit.DescribeUpgradeExit(3010) is { Succeeded: true, Message: var restart } &&
            restart.Contains("Restart Windows") &&
            UpdateAudit.DescribeUpgradeExit(0, restartNotice: true).Message.Contains("Restart Windows") &&
            !UpdateAudit.DescribeUpgradeExit(unchecked((int)0x8A150041)).Succeeded &&
            UpdateAudit.DescribeUpgradeExit(unchecked((int)0x8A150011)).Message.Contains("verification failed"),
            "Upgrade outcomes must distinguish success, a required restart, declined agreements, and installer verification failure.");
        Require(UpdateAudit.ReadWingetTable("No available upgrade found.").ConfirmedEmpty,
            "Recognized WinGet empty output should be reported.");
        Require(!UpdateAudit.ReadWingetTable("Could not open the catalog").ConfirmedEmpty,
            "Provider failures must not be reported as an empty result.");
        Require(!UpdateAudit.ReadWingetTable("Catalog warning\nNo available upgrade found.").ConfirmedEmpty,
            "An empty result accompanied by a provider warning should not be treated as definitive.");
        Require(UpdateAudit.ReadWingetTable(table + "\nUnreadable output").Partial,
            "An unreadable result should mark a table as partial.");
        var targeted = UpdateAudit.ReadWingetTable(
            "\u001b[2K\r██████▒▒  2.13 MB / 3.47 MB\n100%\nName Id Version Available Source\n" +
            "---------------------------------------\nApplication Exemple Example.App 1.0 2.0 winget");
        Require(!targeted.Partial && UpdateAudit.IsSameOffer(targeted.Items, offer),
            "Expected redirected WinGet source progress must not invalidate an otherwise exact package check.");
        CheckDownloadProgress();
        Console.WriteLine("PASS: verified WinGet offer parsing, exact update arguments, and installer outcome handling.");
    }

    private static void CheckDownloadProgress()
    {
        Require(WinGetProgressReader.ReadConsoleProgress("Downloading https://example.invalid/installer.exe",
                SoftwareUpdateStage.Starting) is { Stage: SoftwareUpdateStage.Downloading, Percent: null },
            "A real download should be announced before WinGet reports its size.");
        Require(WinGetProgressReader.ReadConsoleProgress("\u001b[2K████▒▒  2.50 MB / 10.0 MB",
                SoftwareUpdateStage.Downloading) is { Stage: SoftwareUpdateStage.Downloading, Percent: 25, Detail: "2.50 MB / 10.0 MB" },
            "The progress display should use the byte counts WinGet reports.");
        Require(WinGetProgressReader.ReadConsoleProgress("████  37%", SoftwareUpdateStage.Downloading)?.Percent == 37 &&
            WinGetProgressReader.ReadConsoleProgress("████  37%", SoftwareUpdateStage.Installing) is null,
            "Installer output must not be interpreted as installer-download progress.");
        Require(WinGetProgressReader.ReadConsoleProgress("Successfully verified installer hash", SoftwareUpdateStage.Downloading)?.Stage ==
            SoftwareUpdateStage.Verifying &&
            WinGetProgressReader.ReadConsoleProgress("Starting package install...", SoftwareUpdateStage.Verifying)?.Stage ==
            SoftwareUpdateStage.Installing, "Verification and installation require distinct phase evidence.");

        const string matching = "2026-12-03 17:58:43.493 <I> [CORE] Process: winget.exe[13000], Level[0]";
        Require(WinGetProgressReader.MatchesDiagnosticProcess(matching, 13000) &&
            !WinGetProgressReader.MatchesDiagnosticProcess(matching, 1300), "Do not read an unrelated WinGet operation's progress.");
        Require(WinGetProgressReader.ReadDiagnosticStage("<I> [CORE] WinINet downloading from url: https://example.invalid") is null &&
            WinGetProgressReader.ReadDiagnosticStage("<I> [CORE] Downloading to path: C:\\Fixture\\installer.exe") == SoftwareUpdateStage.Downloading &&
            WinGetProgressReader.ReadDiagnosticStage("<I> [CLI ] Installer hash verified") == SoftwareUpdateStage.Verifying &&
            WinGetProgressReader.ReadDiagnosticStage("<I> [CLI ] Starting: 'installer.exe'") == SoftwareUpdateStage.Installing,
            "The diagnostic fallback should distinguish installer phases from catalog downloads.");

        var lines = new List<string>();
        var frames = new WinGetOutputFrames(lines.Add);
        frames.Append("Downloa");
        frames.Append("ding\r37%\r\nInstalling");
        frames.CompleteLine();
        Require(lines.SequenceEqual(["Downloading", "37%", "Installing"]),
            "Progress frames must survive carriage returns and split pipe reads.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}

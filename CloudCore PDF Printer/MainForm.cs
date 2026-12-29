using System.ComponentModel;
using System.Drawing.Printing;

namespace CloudCorePdfPrinter;

internal sealed class MainForm : Form
{
    private readonly Label status = new() { AutoSize = true, AccessibleName = "Printer status" };
    private readonly Button preferences = MakeButton("Print preferences…");
    private readonly Button testPage = MakeButton("Save test PDF…");
    private readonly ComboBox paper = MakeOptions("Page size", "A4", "Letter");
    private readonly ComboBox orientation = MakeOptions("Orientation", "Portrait", "Landscape");
    private readonly CheckBox openAfterSaving = new() { AutoSize = true, Checked = true, Text = "Open after saving" };
    private bool saving;

    internal MainForm()
    {
        Text = Program.Product;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        ClientSize = new Size(570, 416);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(247, 249, 252);
        ForeColor = Color.FromArgb(25, 42, 61);

        var menu = new MenuStrip { Dock = DockStyle.Top };
        var about = new ToolStripMenuItem("&About");
        about.Click += (_, _) =>
        {
            using var dialog = new AboutForm();
            dialog.ShowDialog(this);
        };
        menu.Items.Add(about);
        MainMenuStrip = menu;

        var content = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new Padding(26, 20, 20, 12)
        };

        var title = MakeText(Program.Product, 22, FontStyle.Bold);
        title.Margin = new Padding(0, 0, 0, 9);
        content.Controls.Add(title);

        status.Margin = new Padding(0, 0, 0, 11);
        content.Controls.Add(status);
        var instructions = MakeText(
            $"Open a document or webpage and press Ctrl+P. Select {Program.Product}, choose Print, and pick where to save your PDF.");
        instructions.MaximumSize = new Size(485, 0);
        instructions.Margin = new Padding(0, 0, 0, 13);
        content.Controls.Add(instructions);

        var refresh = MakeButton("Refresh status");
        var open = MakeButton("Open PDF…");
        refresh.Click += (_, _) => UpdateStatus();
        preferences.Click += (_, _) => OpenPreferences();
        open.Click += (_, _) => ChoosePdf();
        content.Controls.Add(MakeRow(preferences, refresh, open));

        var sampleHeading = MakeText("Test page", 13, FontStyle.Bold);
        sampleHeading.Margin = new Padding(0, 18, 0, 5);
        content.Controls.Add(sampleHeading);
        content.Controls.Add(MakeRow(MakeField("Page size", paper), MakeField("Orientation", orientation)));

        testPage.Click += async (_, _) => await SaveTestPageAsync();
        openAfterSaving.Margin = new Padding(2, 9, 0, 0);
        content.Controls.Add(MakeRow(testPage, openAfterSaving));
        Controls.Add(content);
        Controls.Add(menu);
        Shown += (_, _) => UpdateStatus();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (saving && e.CloseReason == CloseReason.UserClosing)
            e.Cancel = true;
        base.OnFormClosing(e);
    }

    private void UpdateStatus()
    {
        bool ready = PdfPrinter.IsReady();
        status.Text = ready ? "Ready to print" : "Printer unavailable. Run the installer, then refresh.";
        status.ForeColor = ready ? Color.FromArgb(29, 105, 76) : Color.FromArgb(152, 65, 43);
        testPage.Enabled = ready && !saving;
        preferences.Enabled = ready && !saving;
    }

    private void OpenPreferences()
    {
        if (!PdfPrinter.IsReady())
        {
            UpdateStatus();
            return;
        }

        try { PdfPrinter.ShowPreferences(); }
        catch (Win32Exception exception) { ReportError(exception); }
    }

    private void ChoosePdf()
    {
        using var dialog = new OpenFileDialog { Filter = "PDF files (*.pdf)|*.pdf", CheckFileExists = true };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            Program.OpenWithWindows(dialog.FileName, this);
    }

    private async Task SaveTestPageAsync()
    {
        using var dialog = new SaveFileDialog
        {
            Filter = "PDF files (*.pdf)|*.pdf",
            FileName = "CloudCore PDF Printer Test.pdf",
            DefaultExt = "pdf",
            AddExtension = true,
            OverwritePrompt = true,
            CheckPathExists = true,
            RestoreDirectory = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        string destination = dialog.FileName;
        bool replaceExisting = File.Exists(destination);
        var kind = paper.SelectedIndex == 0 ? PaperKind.A4 : PaperKind.Letter;
        bool landscape = orientation.SelectedIndex == 1;
        bool open = openAfterSaving.Checked;
        saving = true;
        UpdateStatus();
        status.Text = "Creating test PDF…";
        try
        {
            await Task.Run(() => PdfPrinter.SaveTestPage(destination, kind, landscape, replaceExisting));
            if (open)
                Program.OpenWithWindows(destination, this);
            else
                MessageBox.Show(this, "Test PDF saved.", Program.Product, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                   or Win32Exception or InvalidOperationException or InvalidPrinterException)
        {
            ReportError(exception);
        }
        finally
        {
            saving = false;
            UpdateStatus();
        }
    }

    private void ReportError(Exception exception) => MessageBox.Show(this, exception.Message, Program.Product,
        MessageBoxButtons.OK, MessageBoxIcon.Error);

    private Label MakeText(string text, float size = 10, FontStyle style = FontStyle.Regular) =>
        new() { AutoSize = true, Text = text, Font = new Font(Font.FontFamily, size, style) };

    private static Button MakeButton(string text) =>
        new() { Text = text, AutoSize = true, MinimumSize = new Size(0, 32), Padding = new Padding(9, 0, 9, 0) };

    private static ComboBox MakeOptions(string label, params string[] items)
    {
        var control = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = label, Width = 128 };
        control.Items.AddRange(items);
        control.SelectedIndex = 0;
        return control;
    }

    private static FlowLayoutPanel MakeField(string label, Control control)
    {
        var field = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        field.Controls.Add(new Label { AutoSize = true, Text = label });
        field.Controls.Add(control);
        return field;
    }

    private static FlowLayoutPanel MakeRow(params Control[] children)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        row.Controls.AddRange(children);
        return row;
    }
}

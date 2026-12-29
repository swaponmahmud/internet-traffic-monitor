namespace CloudCorePdfPrinter;

internal sealed class AboutForm : Form
{
    private readonly FlowLayoutPanel content = new()
    {
        Dock = DockStyle.Fill,
        FlowDirection = FlowDirection.TopDown,
        WrapContents = false,
        Padding = new Padding(24, 19, 24, 12)
    };

    internal AboutForm()
    {
        Text = $"About {Program.Product}";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(370, 221);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.White;

        var website = new LinkLabel
        {
            AutoSize = true,
            Text = Program.PublisherUrl,
            AccessibleName = $"{Program.Publisher} website",
            Margin = new Padding(0, 6, 0, 13)
        };
        website.LinkClicked += (_, _) => Program.OpenWithWindows(Program.PublisherUrl, this);
        var close = new Button
        {
            Text = "Close",
            Size = new Size(92, 32),
            Margin = new Padding(0),
            DialogResult = DialogResult.OK
        };
        close.Click += (_, _) => Close();
        AcceptButton = close;
        CancelButton = close;

        content.Controls.Add(new Label
        {
            AutoSize = true, Text = Program.Product, Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 5)
        });
        content.Controls.Add(new Label { AutoSize = true, Text = $"Version {Program.Version}", Margin = new Padding(0, 0, 0, 9) });
        content.Controls.Add(new Label { AutoSize = true, Text = $"Publisher: {Program.Publisher}", Margin = new Padding(0) });
        content.Controls.Add(website);
        content.Controls.Add(close);
        Controls.Add(content);
    }

    internal bool HasBranding(string publisher, string url) =>
        content.Controls.OfType<Label>().Any(label => label.Text == $"Publisher: {publisher}") &&
        content.Controls.OfType<LinkLabel>().Any(link => link.Text == url && link.Links.Count > 0);
}

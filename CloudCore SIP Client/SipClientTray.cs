using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace CloudCoreSipClient;

internal sealed class SipClientTray : IDisposable
{
    private readonly Icon icon;
    private readonly Forms.ContextMenuStrip menu = new();
    private readonly Forms.ToolStripMenuItem answerItem;
    private readonly Forms.ToolStripMenuItem declineItem;
    private readonly Forms.NotifyIcon notifyIcon;

    internal SipClientTray(Action open, Action answer, Action decline, Action exit)
    {
        using var iconStream = Application.GetResourceStream(new Uri("Assets/CloudCoreSipClient.ico", UriKind.Relative))!.Stream;
        using var loadedIcon = new Icon(iconStream, System.Drawing.SystemIcons.Application.Size);
        icon = (Icon)loadedIcon.Clone();

        menu.Items.Add("Open CloudCore SIP Client", null, (_, _) => open());
        answerItem = (Forms.ToolStripMenuItem)menu.Items.Add("Answer", null, (_, _) => answer());
        declineItem = (Forms.ToolStripMenuItem)menu.Items.Add("Decline", null, (_, _) => decline());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());

        notifyIcon = new Forms.NotifyIcon { Icon = icon, ContextMenuStrip = menu, Text = "CloudCore SIP Client", Visible = true };
        notifyIcon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
    }

    internal void Update(string registration, bool incoming, bool canAct)
    {
        notifyIcon.Text = $"CloudCore SIP Client · {registration}";
        answerItem.Visible = incoming;
        declineItem.Visible = incoming;
        answerItem.Enabled = canAct;
        declineItem.Enabled = canAct;
    }

    public void Dispose()
    {
        notifyIcon.Visible = false;
        notifyIcon.Dispose();
        menu.Dispose();
        icon.Dispose();
    }
}

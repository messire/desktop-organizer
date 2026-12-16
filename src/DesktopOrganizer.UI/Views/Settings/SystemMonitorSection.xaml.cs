using System.Windows.Controls;
using System.Windows.Input;

namespace DesktopOrganizer.UI.Views.Settings;

/// <summary>"System monitor" settings section: add/remove the monitor of the active page and customize its blocks, ping host and WAN lookup.</summary>
public partial class SystemMonitorSection : UserControl
{
    /// <summary>Initializes a new instance of the <see cref="SystemMonitorSection"/> class.</summary>
    public SystemMonitorSection() => InitializeComponent();

    private void PingHost_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Enter commits the host without waiting for the field to lose focus.
        if (e.Key == Key.Enter && sender is TextBox box)
        {
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            e.Handled = true;
        }
    }
}

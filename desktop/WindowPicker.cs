using System.Drawing;
using System.Windows.Forms;

namespace LookHere;

/// <summary>Small modal list of visible top-level windows for the standalone share area picker.</summary>
static class WindowPicker
{
    sealed record Entry(string Label, DesktopWindow Window)
    {
        public override string ToString() => Label;
    }

    public static DesktopWindow? Pick()
    {
        using var form = new Form
        {
            Text = "Choose A Window To Share",
            Width = 540,
            Height = 430,
            StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            TopMost = true
        };
        var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            FlowDirection = FlowDirection.RightToLeft,
            Height = 46,
            Padding = new Padding(8)
        };
        var ok = new Button { Text = "Share This Window", DialogResult = DialogResult.OK, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var refresh = new Button { Text = "Refresh", AutoSize = true };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        buttons.Controls.Add(refresh);
        form.Controls.Add(list);
        form.Controls.Add(buttons);
        form.AcceptButton = ok;
        form.CancelButton = cancel;

        void Fill()
        {
            list.Items.Clear();
            foreach (var window in Windows.List())
            {
                string title = window.Title.Replace('\r', ' ').Replace('\n', ' ').Trim();
                string label = title + "   —   " + window.Process + "   (" + window.Frame.Width + " × " + window.Frame.Height + ")";
                if (label.Length > 110) label = label[..110] + "…";
                list.Items.Add(new Entry(label, window));
            }
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        refresh.Click += (_, _) => Fill();
        list.DoubleClick += (_, _) =>
        {
            if (list.SelectedItem == null) return;
            form.DialogResult = DialogResult.OK;
            form.Close();
        };
        Fill();
        return form.ShowDialog() == DialogResult.OK && list.SelectedItem is Entry entry ? entry.Window : null;
    }
}

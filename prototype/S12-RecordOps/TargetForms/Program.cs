// S-12 target (WinForms). Same controls (Name = AutomationId) as the WPF target.
using System;
using System.Drawing;
using System.Windows.Forms;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.Run(new MainForm(args.Length > 0 ? args[0] : "S12 WinForms"));
    }
}

sealed class MainForm : Form
{
    protected override bool ShowWithoutActivation => true;

    public MainForm(string title)
    {
        Text = title; StartPosition = FormStartPosition.Manual; Location = new Point(370, 0); ClientSize = new Size(340, 400);
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8) };
        var status = new Label { Name = "status", Text = "idle", AutoSize = true };
        var name = new TextBox { Name = "txtName", Width = 300 };
        var agree = new CheckBox { Name = "chkAgree", Text = "Agree" };
        var kind = new ComboBox { Name = "cmbKind", DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
        kind.Items.AddRange(new object[] { "A", "B", "C" }); kind.SelectedIndex = 0;
        var items = new ListBox { Name = "lstItems", Width = 300, Height = 60 };
        items.Items.AddRange(new object[] { "One", "Two", "Three" });
        var r1 = new RadioButton { Name = "rbOne", Text = "One", Checked = true };
        var r2 = new RadioButton { Name = "rbTwo", Text = "Two" };
        var save = new Button { Name = "btnSave", Text = "Save" };
        save.Click += (_, _) => status.Text = $"saved: {name.Text} agree={agree.Checked} kind={kind.SelectedItem} item={items.SelectedItem} radio={(r2.Checked ? "Two" : "One")}";
        var dialog = new Button { Name = "btnDialog", Text = "Dialog" };
        dialog.Click += (_, _) => status.Text = "dialog: " + MessageBox.Show(this, "Continue?", "Confirm", MessageBoxButtons.OKCancel);
        panel.Controls.AddRange(new Control[] { new Label { Text = "Name", AutoSize = true }, name, agree, kind, items, r1, r2, save, dialog, status });
        Controls.Add(panel);
    }
}

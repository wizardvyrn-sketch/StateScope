// S-12 target (WPF). Same controls (AutomationId) as the WinForms target:
//   txtName (TextBox), chkAgree (CheckBox), cmbKind (ComboBox A/B/C), lstItems (ListBox One/Two/Three),
//   rbOne / rbTwo (RadioButton), btnSave (status "saved: <name> agree=<b> kind=<k> item=<i> radio=<r>"),
//   btnDialog (MessageBox "Confirm" with OK / Cancel -> status "dialog: OK|Cancel"), status (TextBlock).
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

static class Program
{
    [STAThread]
    static void Main(string[] args) => new Application().Run(new MainWin(args.Length > 0 ? args[0] : "S12 WPF"));
}

sealed class MainWin : Window
{
    public MainWin(string title)
    {
        Title = title; Width = 360; Height = 440; Left = 0; Top = 0; WindowStartupLocation = WindowStartupLocation.Manual; ShowActivated = false;
        var status = Id(new TextBlock { Text = "idle" }, "status");
        var name = Id(new TextBox(), "txtName");
        var agree = Id(new CheckBox { Content = "Agree" }, "chkAgree");
        var kind = Id(new ComboBox { ItemsSource = new[] { "A", "B", "C" }, SelectedIndex = 0 }, "cmbKind");
        var items = Id(new ListBox { ItemsSource = new[] { "One", "Two", "Three" }, Height = 70 }, "lstItems");
        var r1 = Id(new RadioButton { Content = "One", GroupName = "g", IsChecked = true }, "rbOne");
        var r2 = Id(new RadioButton { Content = "Two", GroupName = "g" }, "rbTwo");
        var save = Id(new Button { Content = "Save" }, "btnSave");
        save.Click += (_, _) => status.Text = $"saved: {name.Text} agree={agree.IsChecked} kind={kind.SelectedItem} item={items.SelectedItem} radio={(r2.IsChecked == true ? "Two" : "One")}";
        var dialog = Id(new Button { Content = "Dialog" }, "btnDialog");
        dialog.Click += (_, _) => status.Text = "dialog: " + MessageBox.Show(this, "Continue?", "Confirm", MessageBoxButton.OKCancel);
        var panel = new StackPanel { Margin = new Thickness(8) };
        foreach (UIElement e in new UIElement[] { new Label { Content = "Name" }, name, agree, kind, items, r1, r2, save, dialog, status }) panel.Children.Add(e);
        Content = panel;
    }

    static T Id<T>(T e, string id) where T : FrameworkElement { AutomationProperties.SetAutomationId(e, id); e.Margin = new Thickness(0, 2, 0, 2); return e; }
}

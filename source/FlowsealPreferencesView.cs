using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

internal static class FlowsealPreferencesView {
    static readonly string[] Modes = { "disabled", "tcp", "udp", "all" };
    static readonly string[] ModeLabels = { "Выключен", "TCP", "UDP", "TCP и UDP" };

    internal static void Open(Window owner, DeskCore core) {
        Create(owner, core).ShowDialog();
    }

    static Window Create(Window owner, DeskCore core) {
        string folder = core.Settings.Folder;
        var saved = FlowsealPreferences.Open(core.Home, folder);
        var dialog = new Window {
            Title = "Параметры Flowseal", Width = 780, Height = 632,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = owner.FontFamily, FontSize = 14
        };
        if (owner.IsLoaded) dialog.Owner = owner;
        dialog.Resources.MergedDictionaries.Add(owner.Resources);
        dialog.SetResourceReference(Window.BackgroundProperty, "Base");
        dialog.SetResourceReference(Window.ForegroundProperty, "Ink");

        var shell = new DockPanel();
        var frame = new Border { Child = shell, Padding = new Thickness(22) };
        frame.SetResourceReference(Border.BackgroundProperty, "Base");
        dialog.Content = frame;

        var footer = new StackPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        shell.Children.Add(footer);
        var outcome = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        outcome.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        AutomationProperties.SetLiveSetting(outcome, AutomationLiveSetting.Polite);
        footer.Children.Add(outcome);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        footer.Children.Add(buttons);
        var save = new Button { Content = "Сохранить", IsDefault = true, MinWidth = 112, Padding = new Thickness(14, 8, 14, 8) };
        save.Background=new SolidColorBrush(Color.FromRgb(191,231,133));
        save.Foreground=new SolidColorBrush(Color.FromRgb(24,32,21));
        var close = new Button { Content = "Отмена", IsCancel = true, MinWidth = 100, Padding = new Thickness(14, 8, 14, 8),
            Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(save);
        buttons.Children.Add(close);

        var fields = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
        shell.Children.Add(new ScrollViewer {
            Content = fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        Heading(fields, "Параметры Flowseal", 25);
        Text(fields, "Сохраняются для следующих запусков и переносятся при обновлении Flowseal.", 0);

        var game = Card(fields, dialog, "Игровой фильтр");
        var modeButtons = new WrapPanel { Margin = new Thickness(0, 5, 0, 9) };
        game.Children.Add(modeButtons);
        string mode = saved.GameMode;
        for (int i = 0; i < Modes.Length; i++) {
            string value = Modes[i];
            var button = new RadioButton {
                Content = ModeLabels[i], GroupName = "FlowsealGameMode", IsChecked = value == mode,
                Margin = new Thickness(0, 2, 20, 2), VerticalContentAlignment = VerticalAlignment.Center
            };
            button.SetResourceReference(RadioButton.ForegroundProperty, "Ink");
            button.Checked += (sender, args) => mode = value;
            modeButtons.Children.Add(button);
        }
        StackPanel left, right;
        Split(game, out left, out right);
        var tcp = Field(left, "Порты TCP", saved.Tcp, false);
        var udp = Field(right, "Порты UDP", saved.Udp, false);
        Text(game, "Например, 5000-5100,27015. Пустое поле использует диапазон Flowseal 1024-65535.", 7);

        var lists = Card(fields, dialog, "Пользовательские списки");
        Text(lists, "Одна запись на строку. Знак ^ в начале домена задаёт точное совпадение.", 3);
        var editors = new Grid();
        var groups = new StackPanel[3];
        for (int i = 0; i < groups.Length; i++) {
            editors.ColumnDefinitions.Add(new ColumnDefinition());
            groups[i] = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 7, 0, i == 2 ? 0 : 7, 0) };
            Grid.SetColumn(groups[i], i);
            editors.Children.Add(groups[i]);
        }
        lists.Children.Add(editors);
        var domains = Field(groups[0], "Домены для обхода", saved.Domains, true);
        var excluded = Field(groups[1], "Домены-исключения", saved.ExcludedDomains, true);
        var addresses = Field(groups[2], "Исключения IP и CIDR", saved.ExcludedAddresses, true);

        save.Click += (sender, args) => {
            var profile = new FlowsealPreferences {
                Domains = domains.Text, ExcludedDomains = excluded.Text, ExcludedAddresses = addresses.Text,
                GameMode = mode, Tcp = tcp.Text, Udp = udp.Text
            };
            try {
                profile.Save(core.Home, folder);
                core.Log("Сохранены пользовательские списки и игровой фильтр Flowseal.");
                dialog.DialogResult = true;
            } catch (Exception error) {
                outcome.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
                outcome.Text = error.GetBaseException().Message;
            }
        };
        return dialog;
    }

    static void Split(Panel parent, out StackPanel left, out StackPanel right) {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition());
        left = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        right = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(right, 1);
        row.Children.Add(left);
        row.Children.Add(right);
        parent.Children.Add(row);
    }

    static StackPanel Card(Panel parent, Window dialog, string title) {
        var fields = new StackPanel();
        var card = new Border {
            Style = (Style)dialog.FindResource("Card"), Child = fields, Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(14)
        };
        parent.Children.Add(card);
        Heading(fields, title, 17);
        return fields;
    }

    static TextBlock Heading(Panel parent, string title, double size) {
        var label = new TextBlock {
            Text = title, FontSize = size, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4)
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        parent.Children.Add(label);
        return label;
    }

    static void Text(Panel parent, string value, double top) {
        var label = new TextBlock { Text = value, FontSize = 13, Margin = new Thickness(0, top, 0, 7), TextWrapping = TextWrapping.Wrap };
        label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        parent.Children.Add(label);
    }

    static TextBox Field(Panel parent, string title, string value, bool multiline) {
        var titleElement = Heading(parent, title, 13);
        var field = new TextBox {
            Text = value, AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            Height = multiline ? 90 : 36,
            Margin = new Thickness(0, 0, 0, 8),
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center
        };
        if (multiline) {
            // The compact TextBox template centers its content, which is not appropriate for lists.
            field.Style = null;
            field.Padding = new Thickness(7);
        }
        field.SetResourceReference(TextBox.ForegroundProperty, "Ink");
        field.SetResourceReference(TextBox.BackgroundProperty, "Inset");
        field.SetResourceReference(TextBox.BorderBrushProperty, "Edge");
        field.SetResourceReference(TextBox.CaretBrushProperty, "Ink");
        AutomationProperties.SetLabeledBy(field, titleElement);
        parent.Children.Add(field);
        return field;
    }
}


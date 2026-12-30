using System.Windows;
using System.Windows.Controls;
using BloxCode.Core;

namespace BloxCode.UI;

/// <summary>Pieces the pages build in code.</summary>
public static class Ui
{
    public static string AppName => AppInfo.Name;

    /// <summary>How heavy words that stand out are: the level's letters have nothing past medium.</summary>
    public static FontWeight Strong => ThemeManager.Style == AppStyle.Fase ? FontWeights.Medium : FontWeights.Bold;

    /// <summary>Gives an element a style of the current look.</summary>
    public static T Styled<T>(this T element, string key) where T : FrameworkElement
    {
        element.SetResourceReference(FrameworkElement.StyleProperty, key);
        return element;
    }

    /// <summary>One line of a list: what it is, a detail under it, and what can be done, at the right.</summary>
    public static DockPanel Line(string title, string? details, params UIElement[] right)
    {
        var line = new DockPanel { Margin = new Thickness(0, 6, 0, 6), LastChildFill = true, Tag = title };   // How Motion knows it when the list is made again.
        var side = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var piece in right)
        {
            if (piece is FrameworkElement { Margin.Left: 0 } plain)
                plain.Margin = new Thickness(12, 0, plain.Margin.Right, 0);
            side.Children.Add(piece);
        }
        DockPanel.SetDock(side, Dock.Right);
        line.Children.Add(side);
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = title }.Styled("Text.H2"));
        if (!string.IsNullOrEmpty(details))
            texts.Children.Add(new TextBlock { Text = details, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = details }.Styled("Text.Muted"));
        line.Children.Add(texts);
        return line;
    }

    public static Button Button(string text, string style, Action click, string? name = null)
    {
        var button = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center }.Styled(style);
        if (style == "Button.Ghost")   // It has nothing around its words: they, not its edge, go to the margin.
            button.Margin = new Thickness(0, 0, -16, 0);
        if (name is not null)
            System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>A switch. When the change is refused it goes back by itself.</summary>
    public static CheckBox Toggle(bool on, string name, Func<bool, bool> turn, string style = "Toggle")
    {
        var box = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center }.Styled(style);
        System.Windows.Automation.AutomationProperties.SetName(box, name);
        bool back = false;
        void Changed(bool now)
        {
            if (back)
                return;
            bool done = false;
            try { done = turn(now); }
            finally
            {
                if (!done)
                    (back, box.IsChecked, back) = (true, !now, false);
            }
        }
        box.Checked += (_, _) => Changed(true);
        box.Unchecked += (_, _) => Changed(false);
        return box;
    }

    public static TextBlock Note(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) }.Styled("Text.Muted");

    /// <summary>"1.4 GB", as people say it.</summary>
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / 1073741824.0:0.0} GB",
        >= 1L << 20 => $"{bytes / 1048576.0:0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };
}

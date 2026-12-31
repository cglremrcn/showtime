// The switch at the top: before, both or after for a file that has changed; one, the other or side by side for
// pictures that came together. Those that Claude offered as a choice can be picked.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

partial class Viewer
{
    const int MostSideBySide = 4;

    Border switcher;
    Grid choices;
    bool sideBySide;

    /// The pictures that can stand next to this one, itself included; empty when there are none.
    List<Item> Together
    {
        get { return items.Count == 0 || string.IsNullOrEmpty(Current.Group) ? new List<Item>() : items.Where(i => i.Group == Current.Group).Take(MostSideBySide).ToList(); }
    }

    bool CanPick { get { return Together.Count > 1 && Current.Group.StartsWith("pick"); } }

    void BuildSwitcher()
    {
        switcher = new Border
        {
            Child = new StackPanel { Orientation = Orientation.Horizontal }, Background = Paint("#1E1E21"), CornerRadius = new CornerRadius(9),
            Padding = new Thickness(3), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        body.Children.Add(switcher);
    }

    void DrawSwitcher()
    {
        var parts = (StackPanel)switcher.Child;
        parts.Children.Clear();
        if (CanCompare)
        {
            AddSwitch(Strings.Before, comparing && fixedSplit == 1, delegate { SetComparing(true); HoldLine(1); });
            AddSwitch(Strings.Compare, comparing && fixedSplit < 0, delegate { SetComparing(true); HoldLine(-1); });
            AddSwitch(Strings.After, !comparing, delegate { SetComparing(false); });
        }
        else
        {
            var all = Together;
            if (all.Count > 1)
            {
                foreach (var item in all)
                {
                    var one = item;
                    AddSwitch(one.Name, !sideBySide && one == Current, delegate { ShowAlternative(one); });
                }
                AddSwitch(Strings.SideBySide, sideBySide, delegate { ShowSideBySide(true); });
            }
        }
        switcher.Visibility = When(parts.Children.Count > 0);
    }

    void AddSwitch(string text, bool on, Action press)
    {
        var label = Label(text, 13.5, on ? Brushes.White : Dim, FontWeights.SemiBold);
        label.MaxWidth = 170;
        var part = Button(label, null, false, delegate { press(); DrawSwitcher(); });
        part.Height = 30;
        part.Padding = new Thickness(14, 0, 14, 1);
        if (on)
        {
            part.Background = Accent;
            part.MouseEnter += delegate { part.Background = Accent; };
            part.MouseLeave += delegate { part.Background = Accent; };
        }
        ((StackPanel)switcher.Child).Children.Add(part);
    }

    void ShowAlternative(Item item)
    {
        ShowSideBySide(false);
        if (item == Current) return;
        index = items.IndexOf(item);
        ShowItem();
    }

    /// All of them next to each other, each with its own button.
    void ShowSideBySide(bool on)
    {
        if (on == sideBySide || (on && Together.Count < 2)) return;
        sideBySide = on;
        after.Visibility = bottomBar.Visibility = When(!on);
        pickButton.Visibility = When(!on && CanPick);
        if (!on)
        {
            stageArea.Children.Remove(choices);
            choices = null;
            DrawSwitcher();
            return;
        }
        ResetZoom();
        CancelNote();
        var all = Together;
        choices = new Grid { Margin = new Thickness(70, 4, 70, 4) };
        for (int i = 0; i < all.Count; i++)
        {
            var item = all[i];
            var shown = new Image { Source = LoadImage(item.File), Stretch = Stretch.Uniform, Cursor = Cursors.Hand };
            RenderOptions.SetBitmapScalingMode(shown, BitmapScalingMode.HighQuality);
            shown.SizeChanged += delegate { shown.Clip = new RectangleGeometry(new Rect(0, 0, shown.ActualWidth, shown.ActualHeight), 8, 8); };
            shown.MouseLeftButtonUp += (sender, e) => { e.Handled = true; ShowAlternative(item); };
            FrameworkElement pick = CanPick ? (FrameworkElement)PickButton(item.Name, delegate { Pick(item); }) : Label(item.Name, 14, Text, FontWeights.SemiBold);
            pick.HorizontalAlignment = HorizontalAlignment.Center;
            pick.Margin = new Thickness(0, 10, 0, 0);
            var column = new Grid { Margin = new Thickness(12, 0, 12, 0) };
            column.RowDefinitions.Add(new RowDefinition());
            column.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(pick, 1);
            column.Children.Add(shown);
            column.Children.Add(pick);
            Grid.SetColumn(column, i);
            choices.ColumnDefinitions.Add(new ColumnDefinition());
            choices.Children.Add(column);
        }
        stageArea.Children.Add(choices);
        DrawSwitcher();
    }

    // --- picking

    static Border PickButton(string text, Action press)
    {
        var button = Button(Icons.Check, text, Strings.PickTip, press);
        button.Background = Accent;
        button.MouseEnter += delegate { button.Background = Paint("#FF7A33"); };
        button.MouseLeave += delegate { button.Background = Accent; };
        return button;
    }

    void Pick(Item item)
    {
        if (item == null) return;
        fullScreen = false;
        Close();
        if (Picked != null) Picked(item.Name + "\t" + item.File);
    }
}

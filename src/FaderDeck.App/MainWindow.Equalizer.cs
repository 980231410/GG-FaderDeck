using System.Windows;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FaderDeck.Application;
using FaderDeck.Domain;
using FaderDeck.Sonar;
using MediaColor = System.Windows.Media.Color;
using MediaBrush = System.Windows.Media.Brush;
using WpfPoint = System.Windows.Point;

namespace FaderDeck.App;

public partial class MainWindow
{
    private async void EqComboBox_DropDownOpened(object sender, EventArgs e)
    {
        _isDeviceDropDownOpen = true;
        if (sender is not DevicePicker { Tag: FavoriteEqMenu menu } picker || _sonarClient is not { } client)
            return;

        var request = ++menu.LoadRevision;
        try
        {
            var presets = await client.GetEqPresetsAsync(menu.Channel);
            if (request != menu.LoadRevision || client != _sonarClient) return;
            menu.SetOptions(presets);
            if (picker.IsDropDownOpen)
                _ = Dispatcher.BeginInvoke(() => ScrollEqListToTop(picker), DispatcherPriority.Loaded);
        }
        catch (Exception ex)
        {
            if (request == menu.LoadRevision)
                ActionStatusText.Text = $"EQ 加载失败：{ex.Message}";
        }
    }

    private void Combo_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        // Opening a dropdown makes the ComboBox ask its parent ScrollViewer to reveal it, which
        // scrolls the whole page by a row or two.  The control is already visible when the user
        // clicks it, so the request is not needed.
        e.Handled = true;
    }

    private static void ScrollEqListToTop(System.Windows.Controls.ComboBox comboBox)
    {
        if (comboBox.Template.FindName("PART_Popup", comboBox) is not Popup { Child: DependencyObject popupChild } popup)
        {
            return;
        }

        // WPF nudges the popup so the selected preset lines up with the closed box, which makes
        // the list look like it started halfway down.  Undo the nudge and show the top instead.
        popup.VerticalOffset = 0;
        FindItemsScrollViewer(popupChild)?.ScrollToTop();
    }

    /// <summary>
    /// Returns the ScrollViewer that actually scrolls the item list.  A plain depth-first search
    /// is not enough: the search TextBox inside the same popup owns a ScrollViewer of its own.
    /// </summary>
    private static ScrollViewer? FindItemsScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer { Content: VirtualizingStackPanel or ItemsPresenter } scrollViewer)
        {
            return scrollViewer;
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            if (FindItemsScrollViewer(VisualTreeHelper.GetChild(root, index)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static T? FindVisualDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T found)
        {
            return found;
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var descendant = FindVisualDescendant<T>(VisualTreeHelper.GetChild(root, index));
            if (descendant is not null)
            {
                return descendant;
            }
        }

        return null;
    }

    private async void EqChoiceCommitted(object? sender, EventArgs e)
    {
        if (sender is not DevicePicker { Tag: FavoriteEqMenu menu, SelectedItem: EqPreset preset } ||
            _sonarClient is not { } client || !menu.Options.Contains(preset) || menu.Applied?.Id == preset.Id)
            return;

        await ExecuteWriteAsync(async () =>
        {
            await client.SelectEqPresetAsync(preset.Id);
            menu.SetApplied(new SelectedEqPreset(preset.Id, preset.Name, menu.Channel));
        }, $"已切换到 {preset.Name}");
    }

    private sealed class FavoriteEqMenu(string channel) : INotifyPropertyChanged
    {
        public string Channel { get; } = channel;
        public int LoadRevision { get; set; }
        public IReadOnlyList<EqPreset> Options { get; private set; } = [];
        public SelectedEqPreset? Applied { get; private set; }
        public EqPreset? Selected => Options.FirstOrDefault(option => option.Id == Applied?.Id);
        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetOptions(IEnumerable<EqPreset> catalog)
        {
            static bool IsCustom(EqPreset preset) =>
                string.Equals(preset.Name.Trim(), "Custom", StringComparison.OrdinalIgnoreCase);
            var options = catalog.Where(preset => preset.Channel == Channel && (IsCustom(preset) || preset.IsFavorite))
                .OrderByDescending(IsCustom).ThenBy(preset => preset.FavoritePosition).ThenBy(preset => preset.Name)
                .DistinctBy(preset => preset.Id).ToArray();
            if (Options.SequenceEqual(options)) return;
            Options = options;
            PropertyChanged?.Invoke(this, new(nameof(Options)));
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
        }

        public void SetApplied(SelectedEqPreset? preset)
        {
            if (Applied == preset) return;
            Applied = preset;
            PropertyChanged?.Invoke(this, new(nameof(Applied)));
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
        }
    }
}

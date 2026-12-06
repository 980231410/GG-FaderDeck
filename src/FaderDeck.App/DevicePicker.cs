using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FaderDeck.App;

// SelectionChanged also fires when WPF replaces ItemsSource or updates a binding.
// Only a user's choice may change the actual Sonar redirection.
public sealed class DevicePicker : System.Windows.Controls.ComboBox
{
    public event EventHandler? ChoiceCommitted;

    protected override DependencyObject GetContainerForItemOverride() => new DeviceItem(this);

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        var before = SelectedItem;
        var open = IsDropDownOpen;
        base.OnKeyDown(e);
        if (!IsDropDownOpen && (open ? e.Key == Key.Enter : !Equals(before, SelectedItem)))
            Commit();
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        var before = SelectedItem;
        base.OnTextInput(e);
        if (!IsDropDownOpen && !Equals(before, SelectedItem))
            Commit();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var before = SelectedItem;
        base.OnMouseWheel(e);
        if (!IsDropDownOpen && !Equals(before, SelectedItem))
            Commit();
    }

    private void Commit()
    {
        if (IsEnabled && SelectedItem is not null)
            ChoiceCommitted?.Invoke(this, EventArgs.Empty);
    }

    private sealed class DeviceItem(DevicePicker owner) : ComboBoxItem
    {
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            var clicked = owner.ItemContainerGenerator.ItemFromContainer(this);
            base.OnMouseLeftButtonUp(e);
            if (!owner.IsDropDownOpen && Equals(clicked, owner.SelectedItem))
                owner.Commit();
        }
    }
}

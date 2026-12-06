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
    private void RoutedApplication_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = e.GetPosition(this);
    }

    private void RoutedApplication_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            sender is not FrameworkElement { DataContext: RoutedApplication application } element)
        {
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _isDragging = true;
        _draggedElement = element;
        ShowDragFeedback(application, element);
        try
        {
            var data = new System.Windows.DataObject(typeof(RoutedApplication), application);
            System.Windows.DragDrop.DoDragDrop(element, data, System.Windows.DragDropEffects.Move);
        }
        finally
        {
            HideDragFeedback();
            _isDragging = false;
        }
    }

    private void ShowDragFeedback(RoutedApplication application, FrameworkElement source)
    {
        DragGhostName.Text = application.DisplayName;
        DragGhostRoute.Text = $"来自 {ChannelNames.GetValueOrDefault(application.SourceRole, application.SourceRole)}";
        DragGhost.Visibility = Visibility.Visible;
        DragGhost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.96, TimeSpan.FromMilliseconds(130)));
        DragGhostScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(130)));
        DragGhostScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(130)));
        source.BeginAnimation(OpacityProperty, new DoubleAnimation(source.Opacity, 0.3, TimeSpan.FromMilliseconds(100)));
        UpdateDragGhostPosition(Mouse.GetPosition(LayoutRoot));
    }

    private void HideDragFeedback()
    {
        ResetDropTarget();
        if (_draggedElement is not null)
        {
            _draggedElement.BeginAnimation(OpacityProperty, null);
            _draggedElement.Opacity = 1;
            _draggedElement = null;
        }

        DragGhost.BeginAnimation(OpacityProperty, null);
        DragGhost.Visibility = Visibility.Collapsed;
    }

    private void Window_PreviewDragOver(object sender, System.Windows.DragEventArgs e) =>
        UpdateDragGhostPosition(e.GetPosition(LayoutRoot));

    private void UpdateDragGhostPosition(WpfPoint position)
    {
        Canvas.SetLeft(DragGhost, Math.Min(position.X + 15, Math.Max(0, LayoutRoot.ActualWidth - DragGhost.ActualWidth)));
        Canvas.SetTop(DragGhost, Math.Min(position.Y + 15, Math.Max(0, LayoutRoot.ActualHeight - DragGhost.ActualHeight)));
    }

    private void RoutingLane_DragEnter(object sender, System.Windows.DragEventArgs e) =>
        UpdateDropTarget(sender, e);

    private void RoutingLane_DragOver(object sender, System.Windows.DragEventArgs e) =>
        UpdateDropTarget(sender, e);

    private void RoutingLane_DragLeave(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is Border border && ReferenceEquals(border, _dropTargetBorder))
        {
            var position = e.GetPosition(border);
            if (position.X < 0 || position.Y < 0 || position.X > border.ActualWidth || position.Y > border.ActualHeight)
            {
                ResetDropTarget();
            }
        }
    }

    private void UpdateDropTarget(object sender, System.Windows.DragEventArgs e)
    {
        var application = e.Data.GetData(typeof(RoutedApplication)) as RoutedApplication;
        var lane = (sender as FrameworkElement)?.DataContext as RoutingLane;
        var canDrop = application is not null && lane is not null && application.SourceRole != lane.Role;
        e.Effects = canDrop ? System.Windows.DragDropEffects.Move : System.Windows.DragDropEffects.None;
        e.Handled = true;
        if (sender is Border border && lane is not null)
        {
            if (canDrop)
            {
                SetDropTarget(border, lane);
                DragGhostRoute.Text = $"移动至 {lane.Name}";
            }
            else
            {
                ResetDropTarget();
                DragGhostRoute.Text = $"已在 {lane.Name}";
            }
        }
    }

    private void SetDropTarget(Border border, RoutingLane lane)
    {
        if (ReferenceEquals(_dropTargetBorder, border))
        {
            return;
        }

        ResetDropTarget();
        _dropTargetBorder = border;
        _dropTargetLane = lane;
        lane.ShowDropHint();
        border.BorderBrush = lane.AccentBrush;
        border.BeginAnimation(Border.OpacityProperty,
            new DoubleAnimation(0.78, 1, TimeSpan.FromMilliseconds(180)) { AutoReverse = true });
    }

    private void ResetDropTarget()
    {
        if (_dropTargetBorder is not null)
        {
            _dropTargetBorder.BeginAnimation(Border.OpacityProperty, null);
            _dropTargetBorder.Opacity = 1;
            _dropTargetBorder.BorderBrush = new SolidColorBrush(MediaColor.FromRgb(51, 65, 137));
        }

        _dropTargetLane?.HideDropHint();
        _dropTargetBorder = null;
        _dropTargetLane = null;
    }

    private void ApplyRouting(SonarSnapshot snapshot)
    {
        var routeDevices = snapshot.Devices
            .Where(device => device.State == "active" && device.IsVirtual && device.DataFlow == "render" &&
                             device.Role is "game" or "chatRender" or "media" or "aux")
            .GroupBy(device => device.Role)
            .Select(group => group.First())
            .ToDictionary(device => device.Role, device => device);
        var lanes = routeDevices.Values
            .OrderBy(device => RouteSortOrder(device.Role))
            .Select(device =>
            {
                var applications = snapshot.DeviceSessions
                    .Where(route => route.DataFlow == "render" && route.Role == device.Role)
                    .SelectMany(route => route.Sessions)
                    .Where(session => session.State == "active" && !session.IsSystemSound && session.ProcessId > 0)
                    .GroupBy(session => session.ProcessId)
                    .Select(group => new RoutedApplication(
                        group.First().DisplayName,
                        group.Key,
                        group.Count(),
                        device.Role))
                    .OrderBy(application => application.DisplayName)
                    .ToArray();
                return new RoutingLane(
                    ChannelNames.GetValueOrDefault(device.Role, device.Role),
                    device.Role,
                    device.Id,
                    applications,
                    CreateRoleBrush(device.Role));
            })
            .ToArray();
        if (RoutingLaneList.ItemsSource is not IReadOnlyList<RoutingLane> previous ||
            previous.Count != lanes.Length || !previous.Zip(lanes).All(pair =>
                pair.First.DeviceId == pair.Second.DeviceId && pair.First.Role == pair.Second.Role &&
                pair.First.Applications.SequenceEqual(pair.Second.Applications)))
            RoutingLaneList.ItemsSource = lanes;
        ApplyUnroutedApplications(snapshot.DeviceSessions);
    }

    private void ApplyUnroutedApplications(IReadOnlyList<DeviceSessions> sessions)
    {
        var unrouted = RoutingComposer.CollectUnrouted(sessions)
            .Select(application => new RoutedApplication(
                application.DisplayName,
                application.ProcessId,
                application.SessionCount,
                "unrouted"))
            .ToArray();

        if (UnroutedAppList.ItemsSource is IReadOnlyList<RoutedApplication> previous && previous.SequenceEqual(unrouted)) return;
        UnroutedAppList.ItemsSource = unrouted;
        UnroutedCountText.Text = $"{unrouted.Length} 个";
        UnroutedEmptyText.Visibility = unrouted.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, MainTabs) || _isLoading)
        {
            return;
        }

        // Routing data is the expensive part of a refresh, so it is skipped by the polling
        // timer; pull it again whenever the user actually looks at the routing page.
        if (MainTabs.SelectedIndex == 1 && _sonarClient is not null)
        {
            LoadSonarStateAsync(showConnecting: false, includeRoutingData: true);
        }
    }

    private async void RoutingLane_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (sender is not Border { DataContext: RoutingLane lane } border ||
            e.Data.GetData(typeof(RoutedApplication)) is not RoutedApplication application ||
            application.SourceRole == lane.Role || _sonarClient is null)
        {
            return;
        }

        ResetDropTarget();
        await ExecuteWriteAsync(async () =>
        {
            await _sonarClient.RouteApplicationAsync("render", lane.DeviceId, application.ProcessId);
            await Task.Delay(250);
        }, $"{application.DisplayName}的默认输出已设为 {lane.Name}");
        // Route cards are sourced from /AudioDeviceRouting, which is intentionally omitted
        // from normal lightweight refreshes. Refresh it immediately after a successful drop
        // instead of waiting for the five-second background polling interval.
        LoadSonarStateAsync(showConnecting: false, includeRoutingData: true);
    }

    private sealed record RoutedApplication(
        string DisplayName,
        int ProcessId,
        int SessionCount,
        string SourceRole)
    {
        public string SessionCountLabel => SessionCount > 1 ? $"×{SessionCount}" : string.Empty;
    }

    private sealed class RoutingLane : INotifyPropertyChanged
    {
        private bool _isDropTarget;
        private string _dropHint = string.Empty;

        public RoutingLane(
            string name,
            string role,
            string deviceId,
            IReadOnlyList<RoutedApplication> applications,
            MediaBrush accentBrush)
        {
            Name = name;
            Role = role;
            DeviceId = deviceId;
            Applications = applications;
            AccentBrush = accentBrush;
            var tinted = ((SolidColorBrush)accentBrush).Color;
            BorderBrush = new SolidColorBrush(MediaColor.FromArgb(96, tinted.R, tinted.G, tinted.B));
        }

        public string Name { get; }

        public string Role { get; }

        public string DeviceId { get; }

        public IReadOnlyList<RoutedApplication> Applications { get; }

        public MediaBrush AccentBrush { get; }

        public MediaBrush BorderBrush { get; }

        public string AppCountLabel => $"{Applications.Count} 个";

        public Visibility EmptyVisibility =>
            Applications.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        public string DropHint => _dropHint;

        public Visibility DropHintVisibility => _isDropTarget ? Visibility.Visible : Visibility.Collapsed;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void ShowDropHint()
        {
            _dropHint = $"释放以移动到 {Name}";
            _isDropTarget = true;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DropHint)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DropHintVisibility)));
        }

        public void HideDropHint()
        {
            if (!_isDropTarget)
            {
                return;
            }

            _isDropTarget = false;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DropHintVisibility)));
        }
    }
}

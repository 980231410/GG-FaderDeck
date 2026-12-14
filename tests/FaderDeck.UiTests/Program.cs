using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using FaderDeck.Domain;
using FaderDeck.App;

static class UiCheck
{
    [STAThread]
    static void Main()
    {
        var temp = Directory.CreateTempSubdirectory("FD-Log-");
        try
        {
            var log = new StartupLog(temp.FullName);
            var current = Path.Combine(temp.FullName, "startup.log");
            log.Write("检测 #1 Ready");
            if (!File.ReadAllText(current).Contains("检测 #1 Ready")) throw new Exception("Missing startup log");
            File.WriteAllText(current, new string('x', 512 * 1024));
            log.Write("连续四次离线");
            if (!File.Exists(Path.Combine(temp.FullName, "startup.previous.log")) ||
                !File.ReadAllText(current).Contains("连续四次离线")) throw new Exception("Log rotation failed");
            new StartupLog(current).Write("Cannot create a folder over a file");
        }
        finally { temp.Delete(recursive: true); }
        Console.WriteLine("PASS local startup diagnostics, rotation and unwritable directory");
        var dialog = new AudioOptions();
        var login = (CheckBox)dialog.FindName("EnabledAtLogin");
        var delay = (CheckBox)dialog.FindName("DelayGg");
        var outputs = (ComboBox)dialog.FindName("Outputs");
        login.IsChecked = true;
        delay.IsChecked = false;
        if (!delay.IsEnabled || outputs.IsEnabled) throw new Exception("FD-only should not need a device");
        delay.IsChecked = true;
        if (!outputs.IsEnabled) throw new Exception("Waiting requires a device picker");
        login.IsChecked = false;
        if (delay.IsChecked != false || delay.IsEnabled || outputs.IsEnabled)
            throw new Exception("Delayed launch survived disabled FD login");
        dialog.Close();
        Console.WriteLine("PASS WPF login dependencies without registry writes");
        var pipe = $"FaderDeck.Test.{Guid.NewGuid():N}";
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var relay = StartupRelay.ListenAsync(pipe, id => received.TrySetResult(id), stop.Token);
        if (!StartupRelay.Send(pipe, "{output}") || received.Task.WaitAsync(stop.Token).GetAwaiter().GetResult() != "{output}")
            throw new Exception("The first instance missed the delayed request");
        stop.Cancel();
        relay.GetAwaiter().GetResult();
        Console.WriteLine("PASS ordinary instance receives delayed endpoint over a current-user pipe");
        var window = new MainWindow();
        var eqPicker = new DevicePicker { Style = (Style)window.FindResource("EqComboBoxStyle") };
        var host = new Window { Content = eqPicker, Width = 450, Height = 100, ShowInTaskbar = false,
            ShowActivated = false, Left = -2000, Top = -2000 };
        host.Show();
        host.UpdateLayout();
        var popupBorder = (Border)eqPicker.Template.FindName("EqMenuBorder", eqPicker);
        if (popupBorder.Visibility != Visibility.Collapsed) throw new Exception("Empty EQ popup visible");
        eqPicker.Items.Add(new EqPreset("default", "Custom", "game", false, 0));
        foreach (var width in new[] { 127d, 254d, 315d })
        {
            eqPicker.Width = width;
            eqPicker.IsDropDownOpen = true;
            host.UpdateLayout();
            host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (popupBorder.Visibility != Visibility.Visible || popupBorder.ActualWidth != eqPicker.ActualWidth || eqPicker.ActualWidth != width)
                throw new Exception($"EQ popup width {popupBorder.ActualWidth} at {width}");
            eqPicker.IsDropDownOpen = false;
        }
        host.Close();
        Console.WriteLine("PASS EQ popup visibility and width at three control sizes");
        var type = window.GetType();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        type.GetField("_currentMode", flags)!.SetValue(window, "stream");
        type.GetMethod("ApplyStreamerState", flags)!.Invoke(window, [null, null]);
        var classic = (StackPanel)window.FindName("ClassicPanel");
        var stream = (StackPanel)window.FindName("StreamerPanel");
        if (classic.Visibility != Visibility.Collapsed || stream.Visibility != Visibility.Visible ||
            stream.IsEnabled || ((RadioButton)window.FindName("StreamModeButton")).IsChecked != true)
            throw new Exception("Streamer outage exposed the wrong controls.");
        var picker = (DevicePicker)window.FindName("MonitoringDeviceCombo");
        var commits = 0;
        picker.ChoiceCommitted += (_, _) => commits++;
        picker.ItemsSource = new[] { "monitor", "headset" };
        picker.SelectedIndex = 1;
        picker.ItemsSource = new[] { "monitor" };
        picker.SelectedIndex = 0;
        picker.ItemsSource = new[] { "monitor", "headset" };
        picker.SelectedIndex = 1;
        if (commits != 0)
            throw new Exception("Rebinding the device picker committed a route.");
        Console.WriteLine("PASS WPF streamer outage layout and passive picker changes");
        type.GetField("_currentMode", flags)!.SetValue(window, "classic");
        var rows = (System.Collections.IDictionary)type.GetField("_channelRows", flags)!.GetValue(window)!;
        var ctor = type.GetNestedType("ChannelRow", BindingFlags.NonPublic)!.GetConstructors().Single();
        var parameters = ctor.GetParameters();
        object Add(string name, int percent)
        {
            var row = ctor.Invoke([name, null, name, percent, false,
                Array.CreateInstance(parameters[5].ParameterType.GenericTypeArguments.Single(), 0), null,
                Array.CreateInstance(parameters[7].ParameterType.GenericTypeArguments.Single(), 0), null, Brushes.Blue]);
            rows.Add(name, row);
            return row;
        }
        Add("master", 100);
        var game = Add("game", 80);
        var menu = game.GetType().GetProperty("EqMenu")!.GetValue(game)!;
        var menuType = menu.GetType();
        menuType.GetMethod("SetApplied")!.Invoke(menu, [new SelectedEqPreset("current", "Current", "game")]);
        EqPreset[] catalog = [new("late", "B", "game", true, 3), new("current", "Current", "game", false, 0),
            new("other", "Other", "media", true, 0), new("first", "A", "game", true, 1)];
        foreach (var favorite in new[] { false, true })
        {
            EqPreset custom = new("default", "Custom", "game", favorite, 10);
            menuType.GetMethod("SetOptions")!.Invoke(menu, [catalog.Append(custom).Append(custom)]);
            var options = (IReadOnlyList<EqPreset>)menuType.GetProperty("Options")!.GetValue(menu)!;
            if (!options.Select(p => p.Id).SequenceEqual(["default", "first", "late"]) ||
                menuType.GetProperty("Selected")!.GetValue(menu) != null)
                throw new Exception("Expected Custom once, then only this channel's favorites in GG order");
        }
        menuType.GetMethod("SetOptions")!.Invoke(menu, [Array.Empty<EqPreset>()]);
        if (((IReadOnlyList<EqPreset>)menuType.GetProperty("Options")!.GetValue(menu)!).Count != 0 ||
            ((SelectedEqPreset)menuType.GetProperty("Applied")!.GetValue(menu)!).Id != "current")
            throw new Exception("Empty favorites changed the active preset");
        Console.WriteLine("PASS EQ favorites, GG order, nonfavorite current preset and empty catalog");
        var media = Add("media", 60);
        int Level(object row) => (int)row.GetType().GetProperty("Percent")!.GetValue(row)!;
        void Scale(double start, double end)
        {
            type.GetMethod("CaptureClassicMasterBaseline", flags)!.Invoke(window, [start]);
            type.GetMethod("ScaleClassicSiblings", flags)!.Invoke(window, [end]);
        }
        Scale(100, 50);
        if (Level(game) != 40 || Level(media) != 30) throw new Exception("Wrong proportional display");
        Scale(50, 0);
        Scale(0, 65);
        if (Level(game) != 65 || Level(media) != 65) throw new Exception("Wrong zero reset display");
        foreach (var mute in new[] { true, false })
        {
            type.GetMethod("ApplyVolumeUpdates", flags)!.Invoke(window,
                [new ChannelVolumeUpdate[] { new("game", null, mute) }]);
            if (Level(game) != 65 || (bool)game.GetType().GetProperty("Muted")!.GetValue(game)! != mute)
                throw new Exception("Partial mute event corrupted display");
        }
        var slider = new Slider { Maximum = 100 };
        var binding = slider.SetBinding(Slider.ValueProperty, new Binding("Percent") { Source = game, Mode = BindingMode.TwoWay });
        var track = new Track();
        track.Measure(new Size(100, 20));
        track.Arrange(new Rect(0, 0, 100, 20));
        type.GetMethod("SetSliderValueFromPointer", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(
            null, [slider, track, new MouseEventArgs(Mouse.PrimaryDevice, 0)]);
        if (binding != slider.GetBindingExpression(Slider.ValueProperty))
            throw new Exception("Track click removed the live volume binding");
        game.GetType().GetProperty("Percent")!.SetValue(game, 37);
        if (slider.Value != 37) throw new Exception("Slider stopped following the row");
        Console.WriteLine("PASS WPF proportional levels, zero reset, partial mute events and slider binding");
    }
}

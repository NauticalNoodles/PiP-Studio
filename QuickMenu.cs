using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PipStudio
{
    /// <summary>
    /// The quick menu: a panel that slides in from the right edge of the screen over whatever you're doing (like Steam's
    /// quick access menu), with your running PiPs and their main controls, quick actions, a few quick settings and the way
    /// into the full app. Opens with its shortcut (Ctrl+Alt+Q), the tray menu or a controller button you set; works with
    /// mouse, keyboard and controller; closes with the same shortcut, Esc, B, or by clicking anywhere else.
    /// </summary>
    static class QuickMenu
    {
        const double PanelWidth = 400;
        static Window win;
        static StackPanel body;
        static TranslateTransform slide;
        static IntPtr before;                                        // the window that was in front, to go back to
        static bool closing;

        public static bool IsOpen { get { return win != null && win.IsVisible && !closing; } }

        public static void Toggle() { if (IsOpen) Close(); else Open(); }

        public static void Open()
        {
            if (IsOpen) return;
            closing = false;
            before = Native.GetForegroundWindow();
            if (win == null) Build();
            // full height on the display the pointer is on, against its right edge
            var pt = System.Windows.Forms.Cursor.Position;
            var sc = System.Windows.Forms.Screen.FromPoint(pt);
            double k = U.ScaleAt(pt);
            var b = sc.Bounds;
            win.Width = PanelWidth;
            win.Height = b.Height / k;
            win.Left = b.Right / k - PanelWidth;
            win.Top = b.Top / k;
            Fill();
            win.Show();
            try
            {
                var h = new WindowInteropHelper(win).Handle;
                Native.SetWindowPos(h, Native.HWND_TOPMOST, b.Right - (int)Math.Round(PanelWidth * k), b.Top, (int)Math.Round(PanelWidth * k), b.Height, Native.SWP_NOACTIVATE);
                U.ExcludeFromCapture(h, App.S.HideFromCapture);
                U.ForceForeground(h);
            }
            catch { }
            win.Activate();
            if (U.Animations)
            {
                slide.X = PanelWidth;
                slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(PanelWidth, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            else slide.X = 0;
            win.Dispatcher.BeginInvoke(new Action(FocusFirst), DispatcherPriority.Loaded);
        }

        public static void Close()
        {
            if (win == null || !win.IsVisible || closing) return;
            closing = true;
            Action done = () =>
            {
                win.Hide();
                closing = false;
                if (before != IntPtr.Zero && Native.IsWindow(before)) try { U.ForceForeground(before); } catch { }
            };
            if (!U.Animations) { done(); return; }
            var a = new DoubleAnimation(slide.X, PanelWidth, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            a.Completed += (o, e) => done();
            slide.BeginAnimation(TranslateTransform.XProperty, a);
        }

        static void Build()
        {
            win = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true,
                ShowActivated = true, Title = "PiP Studio quick menu", AllowsTransparency = true, Background = Brushes.Transparent,
                FontFamily = Fluent.TextFont
            };
            slide = new TranslateTransform();
            var panel = new Border { RenderTransform = slide, BorderThickness = new Thickness(1, 0, 0, 0) };
            panel.SetResourceReference(Border.BackgroundProperty, "Floating");
            panel.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            var root = new DockPanel();
            panel.Child = root;

            // header: name, and close (for the mouse: B, Esc and clicking away close it too, so it's left out of the D-pad's way)
            var head = new DockPanel { Margin = new Thickness(24, 20, 14, 6) };
            var close = new Wpf.Ui.Controls.Button
            {
                Content = Fluent.Glyph("\uE711", 14), Width = 40, Height = 36, Padding = new Thickness(0), Focusable = false,
                Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent, ToolTip = L.T("Close"), VerticalAlignment = VerticalAlignment.Center
            };
            AutomationName(close, "Close");
            close.Click += (o, e) => Close();
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            var title = Fluent.Label("PiP Studio", 22, "Text", false);
            title.FontWeight = FontWeights.SemiBold;
            head.Children.Add(title);
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);

            // footer: the controller's buttons (when one's connected)
            hints = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 4, 20, 18), HorizontalAlignment = HorizontalAlignment.Left };
            DockPanel.SetDock(hints, Dock.Bottom);
            root.Children.Add(hints);

            body = new StackPanel { Margin = new Thickness(20, 0, 20, 12) };
            sv = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly, Focusable = false };
            root.Children.Add(sv);

            win.Content = panel;
            L.Watch(win);
            win.PreviewKeyDown += (o, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
            win.Deactivated += (o, e) => { if (!closing) win.Dispatcher.BeginInvoke(new Action(() => { if (!win.IsActive) Close(); }), DispatcherPriority.Background); };   // clicked somewhere else
            App.I.StateChanged += () => { if (IsOpen) win.Dispatcher.BeginInvoke(new Action(Refill), DispatcherPriority.Background); };
            var watch = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            watch.Tick += (o, e) => { if (IsOpen) Refill(); };
            win.IsVisibleChanged += (o, e) => { if (win.IsVisible) watch.Start(); else watch.Stop(); };
        }

        static StackPanel hints;
        static ScrollViewer sv;
        static DateTime lastFill;
        static string shownSig = "";

        /// <summary>What the menu lists: it's rebuilt only when this changes (a PiP opened or closed, Hide all, a layout
        /// saved, a controller connected), never while you use a slider or button in it.</summary>
        static string Signature()
        {
            var app = App.I;
            var sb = new System.Text.StringBuilder();
            foreach (var p in app.Pips.Where(x => !x.IsClosing)) sb.Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p)).Append(p.DisplayName).Append(p.St.Kind).Append(HasSound(p.St.ProcessName)).Append('|');
            if (App.S.ControlOtherPips) foreach (var h in ExternalPip.FindAll()) sb.Append(h.ToInt64()).Append(HasSound(U.ProcessName(h))).Append('|');
            sb.Append(Audio.GetSystemVolume() != null);
            sb.Append(app.HiddenAll).Append(app.PadOn).Append(app.PadConnected).Append(app.PadKind).Append(Layouts.All.Count);
            return sb.ToString();
        }

        static bool HasSound(string proc) { return !string.IsNullOrEmpty(proc) && Audio.GetVolume(proc) != null; }

        static void Refill()
        {
            if (!IsOpen || (DateTime.Now - lastFill).TotalMilliseconds < 250) return;
            if (Mouse.Captured != null) return;                      // dragging a slider
            if (Signature() == shownSig) return;
            // keep the keyboard / controller place
            var focused = Keyboard.FocusedElement as FrameworkElement;
            string tag = focused != null ? focused.Tag as string : null;
            Fill();
            if (tag != null)
            {
                var again = Find(body, x => (x.Tag as string) == tag);
                if (again != null) again.Focus();
            }
        }

        // ------------------------------------------------------------ what's in it
        static void Fill()
        {
            lastFill = DateTime.Now;
            shownSig = Signature();
            body.Children.Clear();
            var app = App.I;

            Section("PiPs");
            var own = app.Pips.Where(p => !p.IsClosing).ToList();
            var ext = App.S.ControlOtherPips ? ExternalPip.FindAll() : new List<IntPtr>();
            if (own.Count == 0 && ext.Count == 0)
            {
                var none = Fluent.Label("No PiPs are open.", 14, "Sub", true);
                none.Margin = new Thickness(4, 0, 0, 6);
                body.Children.Add(none);
            }
            foreach (var p in own) PipCard(p);
            foreach (var h in ext) ExtCard(h);

            Section("Quick actions");
            body.Children.Add(Row("\uE8A7", "New PiP", "act:new", () => { Close(); app.ShowPicker(null); }));
            body.Children.Add(Row("\uE895", "Auto PiP", "act:auto", () => app.RunAction("startpip")));
            body.Children.Add(Row("\uF407", "Screen region", "act:region", () => { Close(); app.PipScreenRegion(null); }));
            body.Children.Add(Row(app.HiddenAll ? "\uE7B3" : "\uED1A", app.HiddenAll ? "Show all" : "Hide all", "act:hide", () => { app.ToggleHideAll(); Refill(); }));
            if (Layouts.All.Count > 0)
            {
                Section("Layouts");
                foreach (var l in Layouts.All)
                {
                    var lay = l;
                    body.Children.Add(Row("\uF0E2", lay.Name, "lay:" + lay.Name, () => Layouts.Open(lay, true)));
                }
            }

            Section("Quick settings");
            var sys = Audio.GetSystemVolume();
            if (sys != null)
            {
                var sv2 = SliderRow("\uE767", "System volume", 0, 100, sys.Value * 100, v => Audio.SetSystemVolume((float)(v / 100.0)), "set:sysvol");
                sv2.SetResourceReference(Border.BackgroundProperty, "Tile");
                sv2.Tag = "tile";
                sv2.Margin = new Thickness(0, 0, 0, 6);
                body.Children.Add(sv2);
            }
            body.Children.Add(Toggle("\uE7FC", "Controller controls", "set:pad", () => app.PadOn, v => app.SetPadOn(v)));
            body.Children.Add(Toggle("\uE8B3", "Snap after moving", "set:snap", () => App.S.SnapToCorners, v => { App.S.SnapToCorners = v; app.SettingsChanged(); }));
            body.Children.Add(Toggle("\uE769", "Hide while paused", "set:paused", () => App.S.HideWhenPaused, v => { App.S.HideWhenPaused = v; app.SettingsChanged(); }));
            body.Children.Add(Toggle("\uE740", "Hide over full-screen apps", "set:fs", () => App.S.HideInFullscreen, v => { App.S.HideInFullscreen = v; app.SettingsChanged(); }));

            Section("");
            body.Children.Add(Row("\uE713", "Open PiP Studio", "act:open", () => { Close(); App.I.ShowMain(null); }, true));

            FillHints();
        }

        static void FillHints()
        {
            hints.Children.Clear();
            hints.Visibility = App.I.PadConnected ? Visibility.Visible : Visibility.Collapsed;
            if (!App.I.PadConnected) return;
            string kind = App.I.PadKind;
            Action<List<Pad.Glyph>, string> add = (g, label) =>
            {
                var r = MainUI.GlyphRow(g, 24);
                r.Margin = new Thickness(hints.Children.Count == 0 ? 0 : 18, 0, 6, 0);
                hints.Children.Add(r);
                hints.Children.Add(Fluent.Label(label, 13, "Sub", false));
            };
            add(new List<Pad.Glyph> { Pad.Group("D-pad") }, "Move");
            add(Pad.Glyphs(BtnA, kind), "Select");
            add(Pad.Glyphs(BtnB, kind), "Close");
        }

        static void Section(string text)
        {
            if (text == "") { body.Children.Add(new Border { Height = 16 }); return; }
            var t = Fluent.Label(L.T(text).ToUpper(), 12, "Sub", false);
            t.FontWeight = FontWeights.SemiBold;
            t.Margin = new Thickness(4, 20, 0, 8);
            body.Children.Add(t);
        }

        static Border Card()
        {
            var c = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(12, 12, 12, 8), Margin = new Thickness(0, 0, 0, 10) };
            c.SetResourceReference(Border.BackgroundProperty, "Card");
            c.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            body.Children.Add(c);
            return c;
        }

        static void PipCard(PipWindow p)
        {
            string id = "pip:" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p).ToString("x");
            bool window = p.St.Kind == SourceKind.Window;
            var sp = new StackPanel();
            Card().Child = sp;
            sp.Children.Add(CardTitle(window ? "\uE8A7" : "\uE7F4", U.Trunc(p.DisplayName, 46)));
            var grid = new UniformGrid { Columns = 3, Margin = new Thickness(-3, 8, -3, 2) };
            grid.Children.Add(PipButton("\uE738", "Smaller", () => p.StepSize(-1), id + ":shrink"));
            grid.Children.Add(PipButton("\uE710", "Bigger", () => p.StepSize(1), id + ":grow"));
            grid.Children.Add(PipButton("\uE8AB", "Corner", () => p.CycleCorner(), id + ":corner"));
            grid.Children.Add(PipButton("\uE740", "Theater", () => p.ToggleTheater(), id + ":theater"));
            if (window) grid.Children.Add(PipButton("\uE74F", "Mute", () => p.ToggleMute(), id + ":mute"));
            grid.Children.Add(PipButton("\uE711", "Close", () => { p.CloseAnimated(); }, id + ":close"));
            sp.Children.Add(grid);
            sp.Children.Add(SliderRow("\uE793", "Opacity", 20, 100, p.St.Opacity * 100, v => p.SetOpacity(v / 100.0), id + ":op"));
            if (window) sp.Children.Add(VolumeRow(p.St.ProcessName, v => p.SetVolume(v), id + ":vol"));
        }

        static void ExtCard(IntPtr h)
        {
            string id = "ext:" + h.ToInt64().ToString("x");
            var sp = new StackPanel();
            Card().Child = sp;
            sp.Children.Add(CardTitle("\uE8A7", L.T("{0}'s own PiP").Replace("{0}", ExternalPip.AppName(h))));
            var grid = new UniformGrid { Columns = 3, Margin = new Thickness(-3, 8, -3, 2) };
            grid.Children.Add(PipButton("\uE738", "Smaller", () => ExternalPip.Handle("shrink", h), id + ":shrink"));
            grid.Children.Add(PipButton("\uE710", "Bigger", () => ExternalPip.Handle("grow", h), id + ":grow"));
            grid.Children.Add(PipButton("\uE8AB", "Corner", () => ExternalPip.Handle("corner", h), id + ":corner"));
            grid.Children.Add(PipButton("\uE740", "Theater", () => ExternalPip.Handle("theater", h), id + ":theater"));
            grid.Children.Add(PipButton("\uE74F", "Mute", () => ExternalPip.Handle("mute", h), id + ":mute"));
            grid.Children.Add(PipButton("\uE711", "Close", () => ExternalPip.Handle("close", h), id + ":close"));
            sp.Children.Add(grid);
            sp.Children.Add(SliderRow("\uE793", "Opacity", 20, 100, ExternalPip.OpacityOf(h) * 100, v => ExternalPip.SetOpacityPercent(h, (int)Math.Round(v)), id + ":op"));
            string proc = U.ProcessName(h);
            sp.Children.Add(VolumeRow(proc, v => Audio.SetVolume(proc, v), id + ":vol"));
        }

        static FrameworkElement CardTitle(string glyph, string text)
        {
            var d = new DockPanel { Margin = new Thickness(2, 0, 0, 0) };
            var g = Fluent.Glyph(glyph, 16, "Sub");
            g.Margin = new Thickness(0, 0, 10, 0);
            d.Children.Add(g);
            var name = new TextBlock { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            name.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            d.Children.Add(name);
            return d;
        }

        // ------------------------------------------------------------ controls
        // Every control is a big, plain block; the one the controller (or keyboard) is on gets an accent outline and a lighter
        // fill, so you can see where you are from across the room.
        static ControlTemplate blockTpl;
        static ControlTemplate BlockTemplate()
        {
            if (blockTpl != null) return blockTpl;
            blockTpl = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ButtonBase'>
  <Grid>
    <Border x:Name='bg' CornerRadius='8' Background='{TemplateBinding Background}'/>
    <Border x:Name='hi' CornerRadius='8' Background='{DynamicResource Hover}' Opacity='0'/>
    <Border x:Name='ring' CornerRadius='8' BorderBrush='{DynamicResource Accent}' BorderThickness='2' Opacity='0'/>
    <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center'/>
  </Grid>
  <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='hi' Property='Opacity' Value='1'/></Trigger>
    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='hi' Property='Opacity' Value='1'/><Setter TargetName='ring' Property='Opacity' Value='1'/></Trigger>
    <Trigger Property='IsPressed' Value='True'><Setter TargetName='hi' Property='Opacity' Value='0.4'/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>");
            return blockTpl;
        }

        static Button Block(object content, string tag, Action click, string name)
        {
            var b = new Button { Style = new Style(typeof(Button)), Content = content, Template = BlockTemplate(), FocusVisualStyle = null, Tag = tag, Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0) };   // a style of its own: not the app-wide button look
            b.SetResourceReference(Control.BackgroundProperty, "Tile");
            AutomationName(b, name);
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { App.ReportError(ex); } };
            return b;
        }

        /// <summary>A PiP's button: its icon over a one-word label.</summary>
        static Button PipButton(string glyph, string text, Action click, string tag)
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var g = Fluent.Glyph(glyph, 18);
            g.HorizontalAlignment = HorizontalAlignment.Center;
            sp.Children.Add(g);
            var l = Fluent.Label(text, 12, "Sub", false);
            l.HorizontalAlignment = HorizontalAlignment.Center;
            l.Margin = new Thickness(0, 5, 0, 0);
            sp.Children.Add(l);
            var b = Block(sp, tag, click, text);
            b.Height = 62; b.Margin = new Thickness(3); b.HorizontalContentAlignment = HorizontalAlignment.Center;
            return b;
        }

        /// <summary>A full-width row: icon and label (the accent-coloured one for the main action).</summary>
        static Button Row(string glyph, string text, string tag, Action click, bool primary = false)
        {
            var d = new DockPanel();
            var g = Fluent.Glyph(glyph, 18, primary ? "OnAccent" : "Text");
            g.Margin = new Thickness(0, 0, 16, 0);
            d.Children.Add(g);
            d.Children.Add(Fluent.Label(text, 15, primary ? "OnAccent" : "Text", false));
            var b = Block(d, tag, click, text);
            b.Height = 52; b.Margin = new Thickness(0, 0, 0, 6); b.Padding = new Thickness(18, 0, 14, 0);
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            if (primary) b.SetResourceReference(Control.BackgroundProperty, "Accent");
            return b;
        }

        /// <summary>A full-width row with a switch: pressing anywhere on it flips the switch.</summary>
        static Button Toggle(string glyph, string text, string tag, Func<bool> get, Action<bool> set)
        {
            var sw = new Wpf.Ui.Controls.ToggleSwitch { IsChecked = get(), Focusable = false, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
            sw.Checked += (o, e) => set(true);
            sw.Unchecked += (o, e) => set(false);
            var d = new DockPanel();
            DockPanel.SetDock(sw, Dock.Right);
            d.Children.Add(sw);
            var g = Fluent.Glyph(glyph, 18);
            g.Margin = new Thickness(0, 0, 16, 0);
            d.Children.Add(g);
            d.Children.Add(Fluent.Label(text, 15, "Text", false));
            var b = Block(d, tag, () => sw.IsChecked = !(sw.IsChecked == true), text);
            b.Height = 52; b.Margin = new Thickness(0, 0, 0, 6); b.Padding = new Thickness(18, 0, 6, 0);
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            return b;
        }

        /// <summary>The quick menu's own slider: a thick bar filled with the accent colour up to a round knob that stays
        /// inside the bar's ends (Windows 11's look, drawn bigger).</summary>
        static ControlTemplate sliderTpl;
        static ControlTemplate SliderTemplate()
        {
            if (sliderTpl != null) return sliderTpl;
            sliderTpl = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='Slider'>
  <Grid Height='28' Background='Transparent'>
    <Border Height='6' CornerRadius='3' VerticalAlignment='Center' Background='{DynamicResource TrackBrush}' Opacity='0.45'/>
    <Track x:Name='PART_Track'>
      <Track.DecreaseRepeatButton>
        <RepeatButton Focusable='False' IsTabStop='False' Command='{x:Static Slider.DecreaseLarge}'>
          <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Grid Background='Transparent'><Border Height='6' CornerRadius='3,0,0,3' VerticalAlignment='Center' Background='{DynamicResource Accent}'/></Grid></ControlTemplate></RepeatButton.Template>
        </RepeatButton>
      </Track.DecreaseRepeatButton>
      <Track.IncreaseRepeatButton>
        <RepeatButton Focusable='False' IsTabStop='False' Command='{x:Static Slider.IncreaseLarge}'>
          <RepeatButton.Template><ControlTemplate TargetType='RepeatButton'><Grid Background='Transparent'/></ControlTemplate></RepeatButton.Template>
        </RepeatButton>
      </Track.IncreaseRepeatButton>
      <Track.Thumb>
        <Thumb Focusable='False'>
          <Thumb.Template>
            <ControlTemplate TargetType='Thumb'>
              <Grid Width='22' Height='22'>
                <Ellipse Fill='{DynamicResource PaneOverlay}' Stroke='{DynamicResource CardBorder}' StrokeThickness='1'/>
                <Ellipse x:Name='dot' Width='12' Height='12' Fill='{DynamicResource Accent}'/>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='dot' Property='Width' Value='14'/><Setter TargetName='dot' Property='Height' Value='14'/></Trigger>
                <Trigger Property='IsDragging' Value='True'><Setter TargetName='dot' Property='Width' Value='10'/><Setter TargetName='dot' Property='Height' Value='10'/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Thumb.Template>
        </Thumb>
      </Track.Thumb>
    </Track>
  </Grid>
</ControlTemplate>");
            return sliderTpl;
        }

        /// <summary>The app's volume in Windows' mixer. Until the app has made a sound Windows has no volume for it yet, so the
        /// slider waits, greyed out, and wakes up by itself once it does.</summary>
        static FrameworkElement VolumeRow(string proc, Action<float> set, string tag)
        {
            var vol = string.IsNullOrEmpty(proc) ? null : Audio.GetVolume(proc);
            var row = SliderRow("\uE767", "Volume", 0, 100, (vol ?? 1f) * 100, v => set((float)(v / 100.0)), tag, vol == null ? "No sound yet" : null);
            return row;
        }

        /// <summary>A slider with its name and value above it; the whole block lights up while the slider has focus
        /// (left / right on the D-pad then change it).</summary>
        static Border SliderRow(string glyph, string label, double min, double max, double value, Action<double> set, string tag, string disabledNote = null)
        {
            var s = new Slider { Style = new Style(typeof(Slider)), Template = SliderTemplate(), Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)), SmallChange = 5, LargeChange = 10, IsMoveToPointEnabled = true, FocusVisualStyle = null, Tag = tag, Margin = new Thickness(0, 4, 0, 0), Cursor = Cursors.Hand };
            AutomationName(s, label);
            var top = new DockPanel();
            var v = Fluent.Label(disabledNote ?? (int)Math.Round(s.Value) + "%", 13, "Sub", false);
            if (disabledNote != null) { s.IsEnabled = false; s.Opacity = 0.4; }
            DockPanel.SetDock(v, Dock.Right);
            top.Children.Add(v);
            var g = Fluent.Glyph(glyph, 14, "Sub");
            g.Margin = new Thickness(0, 0, 10, 0);
            top.Children.Add(g);
            top.Children.Add(Fluent.Label(label, 13, "Sub", false));
            s.ValueChanged += (o, e) => { v.Text = (int)Math.Round(e.NewValue) + "%"; try { set(e.NewValue); } catch { } };
            var sp = new StackPanel();
            sp.Children.Add(top);
            sp.Children.Add(s);
            var ring = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), Padding = new Thickness(12, 8, 12, 6), Margin = new Thickness(0, 4, 0, 2), Child = sp, BorderBrush = Brushes.Transparent, Background = Brushes.Transparent };
            s.GotKeyboardFocus += (o, e) => { ring.SetResourceReference(Border.BorderBrushProperty, "Accent"); ring.SetResourceReference(Border.BackgroundProperty, "Hover"); };
            s.LostKeyboardFocus += (o, e) =>
            {
                ring.BorderBrush = Brushes.Transparent;
                if (ring.Tag as string == "tile") ring.SetResourceReference(Border.BackgroundProperty, "Tile"); else ring.Background = Brushes.Transparent;
            };
            return ring;
        }

        static void AutomationName(DependencyObject d, string name) { System.Windows.Automation.AutomationProperties.SetName(d, L.T(name)); }

        /// <summary>For the screenshots: the bottom of the menu.</summary>
        public static void ScrollToEnd() { if (sv != null) sv.ScrollToEnd(); }

        /// <summary>For the screenshots: the open menu as a picture.</summary>
        public static void SaveShot(string path)
        {
            if (win == null || !win.IsVisible) return;
            var root = win.Content as FrameworkElement;
            root.UpdateLayout();
            double k = 2;
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(root.ActualWidth * k), (int)(root.ActualHeight * k), 96 * k, 96 * k, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (var f = System.IO.File.Create(path)) enc.Save(f);
        }

        // ------------------------------------------------------------ controller
        const int DirUp = 1, DirDown = 2, DirLeft = 4, DirRight = 8, BtnA = 0x1000, BtnB = 0x2000, BtnMenu = 0x10;

        /// <summary>While it's open, the controller drives it: the D-pad moves between controls (left / right changes a
        /// slider), A presses, B or Menu closes. True when the press was the quick menu's.</summary>
        public static bool HandlePad(int b, int pressed)
        {
            if (!IsOpen) return false;
            if (pressed == 0) return true;
            var f = Keyboard.FocusedElement as FrameworkElement;
            if (f == null || !win.IsAncestorOf(f)) { FocusFirst(); f = Keyboard.FocusedElement as FrameworkElement; }
            var slider = f as Slider;
            if ((pressed & (DirLeft | DirRight)) != 0 && slider != null) slider.Value += (pressed & DirRight) != 0 ? slider.SmallChange : -slider.SmallChange;
            else if ((pressed & DirUp) != 0) Move(FocusNavigationDirection.Up);
            else if ((pressed & DirDown) != 0) Move(FocusNavigationDirection.Down);
            else if ((pressed & DirLeft) != 0) Move(FocusNavigationDirection.Left);
            else if ((pressed & DirRight) != 0) Move(FocusNavigationDirection.Right);
            if ((pressed & BtnA) != 0 && f != null)
            {
                var tb = f as ToggleButton;
                if (tb != null) tb.IsChecked = !(tb.IsChecked == true);
                else if (f is ButtonBase) f.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            if ((pressed & (BtnB | BtnMenu)) != 0) Close();
            return true;
        }

        static void Move(FocusNavigationDirection d)
        {
            var f = Keyboard.FocusedElement as UIElement;
            if (f != null) f.MoveFocus(new TraversalRequest(d));
            var now = Keyboard.FocusedElement as FrameworkElement;
            if (now != null) now.BringIntoView();
        }

        static void FocusFirst()
        {
            var first = Find(body, x => x is Control && ((Control)x).Focusable && x.IsEnabled && x.IsVisible);
            if (first != null) first.Focus();
        }

        static FrameworkElement Find(DependencyObject d, Func<FrameworkElement, bool> test)
        {
            if (d == null) return null;
            var fe = d as FrameworkElement;
            if (fe != null && test(fe)) return fe;
            int n = VisualTreeHelper.GetChildrenCount(d);
            for (int i = 0; i < n; i++) { var r = Find(VisualTreeHelper.GetChild(d, i), test); if (r != null) return r; }
            return null;
        }
    }
}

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
        const double PanelWidth = 380;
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

            // header: name, and close
            var head = new DockPanel { Margin = new Thickness(20, 18, 12, 8) };
            var close = IconButton("\uE711", "Close", Close);
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
            var title = Fluent.Label("PiP Studio", 20, "Text", false);
            title.FontWeight = FontWeights.SemiBold;
            title.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(title);
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);

            // footer: the full app
            var open = new Wpf.Ui.Controls.Button { Content = L.T("Open PiP Studio"), Appearance = Wpf.Ui.Controls.ControlAppearance.Primary, HorizontalAlignment = HorizontalAlignment.Stretch, Height = 40, Margin = new Thickness(20, 8, 20, 20) };
            open.Click += (o, e) => { Close(); App.I.ShowMain(null); };
            DockPanel.SetDock(open, Dock.Bottom);
            root.Children.Add(open);

            body = new StackPanel { Margin = new Thickness(20, 0, 20, 8) };
            var sv = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, PanningMode = PanningMode.VerticalOnly };
            root.Children.Add(sv);

            win.Content = panel;
            win.PreviewKeyDown += (o, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
            win.Deactivated += (o, e) => { if (!closing) win.Dispatcher.BeginInvoke(new Action(() => { if (!win.IsActive) Close(); }), DispatcherPriority.Background); };   // clicked somewhere else
            App.I.StateChanged += () => { if (IsOpen) win.Dispatcher.BeginInvoke(new Action(Refill), DispatcherPriority.Background); };
        }

        static DateTime lastFill;
        static string shownSig = "";

        /// <summary>What the menu lists: it's rebuilt only when this changes (a PiP opened or closed, Hide all, a layout
        /// saved), never while you use a slider or button in it.</summary>
        static string Signature()
        {
            var app = App.I;
            var sb = new System.Text.StringBuilder();
            foreach (var p in app.Pips.Where(x => !x.IsClosing)) sb.Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p)).Append(p.DisplayName).Append(p.St.Kind).Append('|');
            if (App.S.ControlOtherPips) foreach (var h in ExternalPip.FindAll()) sb.Append(h.ToInt64()).Append('|');
            sb.Append(app.HiddenAll).Append(app.PadOn).Append(Layouts.All.Count);
            return sb.ToString();
        }

        static void Refill()
        {
            if (!IsOpen || (DateTime.Now - lastFill).TotalMilliseconds < 250) return;
            if (Mouse.Captured != null) return;                      // dragging a slider
            if (Signature() == shownSig) return;
            // keep the keyboard / controller place: rebuild only what's below the focused control's section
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
                var none = Fluent.Label("No PiPs are open.", 13, "Sub", true);
                none.Margin = new Thickness(2, 0, 0, 8);
                body.Children.Add(none);
            }
            foreach (var p in own) PipCard(p);
            foreach (var h in ext) ExtCard(h);

            Section("Quick actions");
            var grid = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 4) };
            grid.Children.Add(Tile("\uE8A7", "New PiP", "act:new", () => { Close(); app.ShowPicker(null); }));
            grid.Children.Add(Tile("\uE895", "Auto PiP", "act:auto", () => app.RunAction("startpip")));
            grid.Children.Add(Tile("\uF407", "Screen region", "act:region", () => { Close(); app.PipScreenRegion(null); }));
            grid.Children.Add(Tile(app.HiddenAll ? "\uE7B3" : "\uED1A", app.HiddenAll ? "Show all" : "Hide all", "act:hide", () => { app.ToggleHideAll(); Refill(); }));
            body.Children.Add(grid);
            if (Layouts.All.Count > 0)
            {
                var lg = new UniformGrid { Columns = 2, Margin = new Thickness(-3, 0, -3, 4) };
                foreach (var l in Layouts.All)
                {
                    var lay = l;
                    lg.Children.Add(Tile("\uF0E2", lay.Name, "lay:" + lay.Name, () => Layouts.Open(lay, true), false));
                }
                body.Children.Add(lg);
            }

            Section("Quick settings");
            Toggle("Controller controls", "set:pad", () => app.PadOn, v => app.SetPadOn(v));
            Toggle("Snap after moving", "set:snap", () => App.S.SnapToCorners, v => { App.S.SnapToCorners = v; app.SettingsChanged(); });
            Toggle("Hide over full-screen apps", "set:fs", () => App.S.HideInFullscreen, v => { App.S.HideInFullscreen = v; app.SettingsChanged(); });
        }

        static void Section(string text)
        {
            var t = Fluent.Label(text, 14, "Text", false);
            t.FontWeight = FontWeights.SemiBold;
            t.Margin = new Thickness(2, 14, 0, 8);
            body.Children.Add(t);
        }

        static Border Card()
        {
            var c = new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 6) };
            c.SetResourceReference(Border.BackgroundProperty, "Card");
            c.SetResourceReference(Border.BorderBrushProperty, "CardBorder");
            body.Children.Add(c);
            return c;
        }

        static void PipCard(PipWindow p)
        {
            string id = "pip:" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(p).ToString("x");
            var sp = new StackPanel();
            Card().Child = sp;
            var name = Fluent.Label(U.Trunc(p.DisplayName, 46), 13, "Text", false);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            sp.Children.Add(name);
            var row = new WrapPanel { Margin = new Thickness(-2, 6, 0, 2) };
            row.Children.Add(IconButton("\uE738", "Smaller", () => p.StepSize(-1), id + ":shrink"));
            row.Children.Add(IconButton("\uE710", "Bigger", () => p.StepSize(1), id + ":grow"));
            row.Children.Add(IconButton("\uE8AB", "Next corner", () => p.CycleCorner(), id + ":corner"));
            row.Children.Add(IconButton("\uE740", "Theater mode", () => p.ToggleTheater(), id + ":theater"));
            if (p.St.Kind == SourceKind.Window) row.Children.Add(IconButton("\uE74F", "Mute", () => p.ToggleMute(), id + ":mute"));
            row.Children.Add(IconButton("\uE711", "Close the PiP", () => { p.CloseAnimated(); }, id + ":close"));
            sp.Children.Add(row);
            sp.Children.Add(SliderRow("Opacity", 20, 100, p.St.Opacity * 100, v => p.SetOpacity(v / 100.0), id + ":op"));
            if (p.St.Kind == SourceKind.Window && !string.IsNullOrEmpty(p.St.ProcessName))
            {
                var vol = Audio.GetVolume(p.St.ProcessName);
                if (vol != null) sp.Children.Add(SliderRow("Volume", 0, 100, vol.Value * 100, v => p.SetVolume((float)(v / 100.0)), id + ":vol"));
            }
        }

        static void ExtCard(IntPtr h)
        {
            string id = "ext:" + h.ToInt64().ToString("x");
            var sp = new StackPanel();
            Card().Child = sp;
            var name = Fluent.Label(L.T("{0}'s own PiP").Replace("{0}", ExternalPip.AppName(h)), 13, "Text", false);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            sp.Children.Add(name);
            var row = new WrapPanel { Margin = new Thickness(-2, 6, 0, 2) };
            row.Children.Add(IconButton("\uE738", "Smaller", () => ExternalPip.Handle("shrink", h), id + ":shrink"));
            row.Children.Add(IconButton("\uE710", "Bigger", () => ExternalPip.Handle("grow", h), id + ":grow"));
            row.Children.Add(IconButton("\uE8AB", "Next corner", () => ExternalPip.Handle("corner", h), id + ":corner"));
            row.Children.Add(IconButton("\uE740", "Theater mode", () => ExternalPip.Handle("theater", h), id + ":theater"));
            row.Children.Add(IconButton("\uE74F", "Mute", () => ExternalPip.Handle("mute", h), id + ":mute"));
            row.Children.Add(IconButton("\uE711", "Close the PiP", () => ExternalPip.Handle("close", h), id + ":close"));
            sp.Children.Add(row);
            sp.Children.Add(SliderRow("Opacity", 20, 100, ExternalPip.OpacityOf(h) * 100, v => ExternalPip.SetOpacityPercent(h, (int)Math.Round(v)), id + ":op"));
        }

        // ------------------------------------------------------------ controls
        static Wpf.Ui.Controls.Button IconButton(string glyph, string tip, Action click, string tag = null)
        {
            var b = new Wpf.Ui.Controls.Button
            {
                Content = new TextBlock { Text = glyph, FontFamily = Fluent.IconFont, FontSize = 16 },
                Width = 40, Height = 36, Padding = new Thickness(0), Margin = new Thickness(2, 0, 2, 0),
                Appearance = Wpf.Ui.Controls.ControlAppearance.Transparent, ToolTip = L.T(tip), Tag = tag
            };
            AutomationName(b, tip);
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { App.ReportError(ex); } };
            return b;
        }

        static Wpf.Ui.Controls.Button Tile(string glyph, string text, string tag, Action click, bool translate = true)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = Fluent.IconFont, FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            sp.Children.Add(new TextBlock { Text = translate ? L.T(text) : text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var b = new Wpf.Ui.Controls.Button
            {
                Content = sp, Height = 44, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 0, 8, 0), Margin = new Thickness(3), Tag = tag
            };
            AutomationName(b, translate ? L.T(text) : text);
            b.Click += (o, e) => { try { click(); } catch (Exception ex) { App.ReportError(ex); } };
            return b;
        }

        static FrameworkElement SliderRow(string label, double min, double max, double value, Action<double> set, string tag)
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            var l = Fluent.Label(label, 12, "Sub", false); l.VerticalAlignment = VerticalAlignment.Center;
            var s = new Slider { Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)), SmallChange = 5, LargeChange = 10, IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center, Tag = tag };
            AutomationName(s, label);
            var v = Fluent.Label((int)Math.Round(s.Value) + "%", 12, "Sub", false); v.VerticalAlignment = VerticalAlignment.Center; v.HorizontalAlignment = HorizontalAlignment.Right;
            s.ValueChanged += (o, e) => { v.Text = (int)Math.Round(e.NewValue) + "%"; try { set(e.NewValue); } catch { } };
            Grid.SetColumn(s, 1); Grid.SetColumn(v, 2);
            g.Children.Add(l); g.Children.Add(s); g.Children.Add(v);
            return g;
        }

        static void Toggle(string text, string tag, Func<bool> get, Action<bool> set)
        {
            var sw = new Wpf.Ui.Controls.ToggleSwitch { IsChecked = get(), Tag = tag, VerticalAlignment = VerticalAlignment.Center };
            AutomationName(sw, L.T(text));
            sw.Checked += (o, e) => set(true);
            sw.Unchecked += (o, e) => set(false);
            var g = new DockPanel { Margin = new Thickness(2, 2, 0, 6) };
            DockPanel.SetDock(sw, Dock.Right);
            g.Children.Add(sw);
            var l = Fluent.Label(text, 13, "Text", false); l.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(l);
            body.Children.Add(g);
        }

        static void AutomationName(DependencyObject d, string name) { System.Windows.Automation.AutomationProperties.SetName(d, L.T(name)); }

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

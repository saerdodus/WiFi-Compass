using static Compass.Tr;
using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Markup;
using System.Windows.Input;
using System.Windows.Threading;
using System.Globalization;
using System.Diagnostics;
using Microsoft.Win32;
using WPath = System.Windows.Shapes.Path;
using IOPath = System.IO.Path;

[assembly: AssemblyTitle("Wi-Fi 选点助手")]
[assembly: AssemblyVersion("1.1.0.0")]
namespace Compass
{
    public class Desktop
    {
        [STAThread]
        public static void Main()
        {
            var app = new Application();
            app.DispatcherUnhandledException += (s, e) =>
            {
                MessageBox.Show(e.Exception.Message, L("Wi-Fi 选点助手"), MessageBoxButton.OK, MessageBoxImage.Warning);
                e.Handled = true;
            };
            try
            {
                var ui = new View();
                app.Run(ui.Win);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.GetBaseException().Message, L("Wi-Fi 选点助手"));
            }
        }
    }

    public partial class View
    {
        public Window Win;
        Snapshot snap;
        Data data = new Data();
        Result plotted;
        bool history = false, favorites = false, busy = false, quiet = false, preview;
        string band = "";
        int sort = 5;
        Preferences prefs;
        bool reversed = false;
        int count = 20;
        CancellationTokenSource cts;
        readonly DispatcherTimer timer = new DispatcherTimer();
        readonly HashSet<string> chosen = new HashSet<string>();
        readonly List<Button> filters = new List<Button>();
        public T Find<T>(string id)
            where T : FrameworkElement => (T)Win.FindName(id);
        Button B(string name) => Find<Button>(name);
        TextBlock T(string name) => Find<TextBlock>(name);
        Style Style(string key) => (Style)Win.FindResource(key);
        static readonly Dictionary<string, Brush> brushCache = new Dictionary<string, Brush>();
        static Brush C(string hex)
        {
            Brush result;
            if (!brushCache.TryGetValue(hex, out result))
            {
                result = (Brush)new BrushConverter().ConvertFromString(hex);
                result.Freeze();
                brushCache[hex] = result;
            }

            return result;
        }

        static Visibility Vis(bool ok) => ok ? Visibility.Visible : Visibility.Collapsed;
        // Preview mode keeps the real WPF layout but skips user preferences, passive
        // polling and the initial WLAN read. Checks supply their own in-memory snapshot.
        public View(bool rendering = false, Preferences settings = null)
        {
            preview = rendering;
            prefs = settings ?? (preview ? new Preferences() : Preferences.Load());
            Tr.Language = prefs.Language;
            count = prefs.Samples;
            if (prefs.RememberFilters)
            {
                band = prefs.Band;
                favorites = prefs.FavoritesOnly;
            }

            var a = Assembly.GetExecutingAssembly();
            using (var f = a.GetManifestResourceStream("Main.xaml"))
                Win = (Window)XamlReader.Load(f);
            CaptureLanguage(Win);
            using (var f = a.GetManifestResourceStream("app.ico"))
            {
                var ico = new IconBitmapDecoder(f, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Win.Icon = ico.Frames.OrderByDescending(i => i.PixelWidth).First();
                Find<Image>("Logo").Source = Win.Icon;
            }

            if (!preview)
            {
                var area = SystemParameters.WorkArea;
                Win.MinWidth = Math.Min(Win.MinWidth, area.Width);
                Win.MinHeight = Math.Min(Win.MinHeight, area.Height);
                Win.Width = Math.Min(Win.Width, area.Width);
                Win.Height = Math.Min(Win.Height, area.Height);
            }

            foreach (var f in new[]
            {
                "",
                "2.4 GHz",
                "5 GHz",
                "6 GHz"
            }
            )
            {
                var btn = Btn(f == "" ? L("全部") : f, "Ghost", () =>
                {
                    band = f;
                    SaveFilters();
                    DrawList();
                });
                btn.Tag = f;
                btn.Height = 30;
                btn.Margin = new Thickness(0, 0, 3, 0);
                filters.Add(btn);
                Find<StackPanel>("Filters").Children.Add(btn);
            }

            B("Scan").Click += (o, e) => Refresh(true);
            B("Retry").Click += (o, e) => Refresh(false);
            B("NearbyTab").Click += (o, e) => Tab(false);
            B("HistoryTab").Click += (o, e) => Tab(true);
            B("FavoriteOnly").Click += (o, e) =>
            {
                favorites = !favorites;
                SaveFilters();
                DrawList();
            };
            B("Test").Click += (o, e) => Measure();
            B("Count").Click += (o, e) => CountMenu();
            B("Stop").Click += (o, e) =>
            {
                cts?.Cancel();
                B("Stop").IsEnabled = false;
                SetStatus(L("正在停止，请等待当前探测或恢复连接完成…"));
            };
            B("Automatic").Click += (o, e) => SwitchTo(null);
            B("Optimize").Click += (o, e) => Optimize();
            B("Copy").Click += (o, e) =>
            {
                if (snap != null)
                    Copy(Texts.Summary(snap, data), L("诊断摘要已复制，可粘贴给 Agent。包含 Wi-Fi 名称和 BSSID。"));
            };
            B("CopyMac").Click += (o, e) =>
            {
                if (snap != null)
                    Copy(snap.Current.Bssid, L("已复制当前 BSSID。"));
            };
            B("Export").Click += (o, e) => Export();
            B("Settings").Click += (o, e) => OpenSettings();
            Win.PreviewKeyDown += (o, e) =>
            {
                if (e.Key == System.Windows.Input.Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control && !busy)
                {
                    e.Handled = true;
                    OpenSettings();
                }
            };
            B("Help").Click += (o, e) => Help();
            B("Clear").Click += (o, e) => Clear();
            Find<Canvas>("Chart").SizeChanged += (o, e) => Chart();
            Win.Closing += (o, e) =>
            {
                if (busy && cts != null)
                {
                    e.Cancel = true;
                    cts.Cancel();
                    SetStatus(L("请等待操作停止并恢复连接后再关闭窗口。"));
                }
                else
                    timer.Stop();
            };
            if (!preview)
            {
                Win.Loaded += (o, e) => Refresh(false);
                timer.Tick += (o, e) => Passive();
            }

            ApplyLanguage();
            UpdateTabs();
            Enabled();
        }

        void Copy(string text, string msg)
        {
            try
            {
                Clipboard.SetText(text);
                SetStatus(msg);
            }
            catch
            {
                SetStatus(L("剪贴板暂时不可用，请重试。"), true);
            }
        }

        void SetStatus(string s, bool error = false)
        {
            T("Status").Text = s;
            T("Status").ToolTip = s;
            T("Status").Foreground = C(error ? "#AD5124" : "#556983");
            Find<Ellipse>("StatusDot").Fill = C(error ? "#DD8437" : busy ? "#3067DA" : "#16A584");
        }

        void UpdateTabs()
        {
            foreach (var btn in new[]
            {
                B("NearbyTab"),
                B("HistoryTab")
            }
            )
                Active(btn, (btn == B("HistoryTab")) == history);
        }

        void Active(Button b, bool on)
        {
            b.Background = C(on ? "#EAF0FF" : "Transparent");
            b.Foreground = C(on ? "#1D51CA" : "#586981");
        }

        void Tab(bool isHistory)
        {
            history = isHistory;
            UpdateTabs();
            DrawList();
            if (!busy && snap != null)
                SetStatus(history ? L("只显示当前 Wi-Fi 的记录。橙色标出超过或达到 250 ms 的样本，红色代表失败。") : L("勾选接入点可与当前连接对比。星标和备注会保存在本机。"));
        }

        Button Btn(string caption, string style, Action click, string tip = null)
        {
            var b = new Button
            {
                Content = caption,
                Style = Style(style),
                ToolTip = tip
            };
            b.Click += (o, e) => click();
            return b;
        }

        TextBlock Label(string s, int size = 13, string color = "#24354B", bool bold = false, bool mono = false)
        {
            var t = new TextBlock
            {
                Text = s ?? "",
                FontSize = size,
                Foreground = C(color),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
            };
            if (mono)
                t.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            return t;
        }

        void Enabled()
        {
            foreach (string name in new[]
            {
                "Test",
                "Automatic",
                "Copy",
                "Export",
                "Optimize",
                "Clear",
                "CopyMac"
            }
            )
                B(name).IsEnabled = !busy && snap != null;
            B("Settings").IsEnabled = B("Scan").IsEnabled = B("Retry").IsEnabled = B("Count").IsEnabled = !busy;
            Find<StackPanel>("Rows").IsEnabled = !busy;
            B("Stop").Visibility = Vis(busy && cts != null);
            B("Stop").IsEnabled = true;
            T("Updated").Visibility = Vis(!busy);
            if (busy && cts != null)
                B("Test").Content = L("操作中…");
            else
                B("Test").Content = L("测当前延迟");
        }

        Snapshot Read(bool scan)
        {
            using (var w = new Wifi())
            {
                var s = new Engine(w).Read(scan);
                Store.Annotate(s, Store.Load());
                return s;
            }
        }

        // The visible selection belongs to one association. Drop stale choices when the
        // current link moves, and look up charts by SSID, BSSID and channel together.
        public void ShowSnapshot(Snapshot s, Data d, bool redraw = true)
        {
            var old = snap;
            data = d;
            snap = s;
            var l = s.Current;
            bool moved = old != null && !old.Current.Same(l);
            if (moved)
            {
                chosen.Clear();
                if (!prefs.RememberFilters)
                {
                    band = "";
                    favorites = false;
                }

                Find<ScrollViewer>("Scroller").ScrollToTop();
            }

            T("Ssid").Text = l.Ssid;
            T("Ssid").ToolTip = l.Adapter + "  ·  " + l.Radio;
            T("Mac").Text = l.Bssid;
            T("Mac").ToolTip = l.Bssid;
            T("Live").Text = L("当前连接");
            Find<Ellipse>("LiveDot").Fill = C("#58DEBE");
            T("Band").Text = l.Band;
            T("Channel").Text = l.Channel.ToString();
            T("Rssi").Text = l.Rssi + " dBm";
            T("Rate").Text = Math.Round(l.RxMbps) + " Mbps";
            T("Updated").Text = L("更新于  ") + DateTime.Now.ToString("HH:mm:ss");
            chosen.RemoveWhere(x => !s.AccessPoints.Any(a => a.Bssid == x && !a.Connected));
            var result = Latest(l.Bssid, l.Channel);
            if (redraw || moved || result?.Time != plotted?.Time)
                Plot(result);
            if (redraw || moved)
                DrawList();
            if (moved && !busy)
                SetStatus(L("检测到连接变化，已更新实际接入点。"), true);
            Enabled();
        }

        Result Latest(string mac, int ch)
        {
            return snap == null ? null : data.History.FirstOrDefault(r => r.Ssid == snap.Current.Ssid && r.Bssid == mac && r.Channel == ch);
        }

        void Offline(string message)
        {
            snap = null;
            chosen.Clear();
            T("Ssid").Text = L("未读取到 Wi-Fi");
            T("Live").Text = L("等待连接");
            Find<Ellipse>("LiveDot").Fill = C("#F4C682");
            foreach (var k in new[]
            {
                "Mac",
                "Band",
                "Channel",
                "Rssi",
                "Rate"
            }
            )
                T(k).Text = "—";
            T("Updated").Text = "";
            Plot(null);
            DrawList();
            Empty(L("暂时无法读取接入点"), message, true);
            SetStatus(message, true);
            Enabled();
        }

        async void Refresh(bool scan)
        {
            if (busy)
                return;
            busy = true;
            Enabled();
            SetStatus(scan ? L("正在扫描同一 Wi-Fi 的接入点…") : L("正在读取本机连接…"));
            try
            {
                Snapshot s = await Task.Run(() =>
                {
                    if (scan)
                        using (new Exclusive())
                        {
                            return Read(true);
                        }

                    return Read(false);
                });
                ShowSnapshot(s, Store.Load());
                if (Preferences.LoadWarning)
                    SetStatus(L("设置文件读取失败，已临时使用默认值。"), true);
                else
                    SetStatus(L("勾选接入点可与当前连接对比。星标和备注会保存在本机。"));
            }
            catch (Exception ex)
            {
                if (scan && snap != null)
                    SetStatus(ex.Message, true);
                else
                    Offline(ex.Message);
            }
            finally
            {
                busy = false;
                Enabled();
            }
        }

        // Avoid overlapping timer ticks. Discard a slow read if an explicit operation
        // or a newer snapshot took ownership of the view while the worker was running.
        async void Passive()
        {
            if (quiet || busy || Win.WindowState == WindowState.Minimized || Win.OwnedWindows.Count > 0)
                return;
            quiet = true;
            var old = snap;
            try
            {
                var s = await Task.Run(() => Read(false));
                if (busy || old != snap || Win.OwnedWindows.Count > 0)
                    return;
                var d = Store.Load();
                bool refresh = old == null || old.Captured == null || d.History.FirstOrDefault()?.Time != data.History.FirstOrDefault()?.Time || !old.AccessPoints.Select(x => x.Bssid).OrderBy(x => x).SequenceEqual(s.AccessPoints.Select(x => x.Bssid).OrderBy(x => x));
                if (!history && !Find<ScrollViewer>("Scroller").IsMouseOver && !Find<ScrollViewer>("Scroller").IsKeyboardFocusWithin)
                    refresh = true;
                ShowSnapshot(s, d, refresh);
                if (old == null)
                    SetStatus(L("Wi-Fi 已连接。"));
            }
            catch (Exception ex)
            {
                if (!busy && old == snap && snap != null)
                    Offline(ex.Message);
            }
            finally
            {
                quiet = false;
            }
        }

        // Keep WLAN calls and socket waits off the dispatcher. Progress is marshalled
        // synchronously so WPF never enumerates a sample list while it is being changed.
        async void Run(Func<Engine, Link, CancellationToken, string> work, string starting, Action finished = null)
        {
            if (busy || snap == null)
                return;
            var original = snap.Current;
            busy = true;
            cts = new CancellationTokenSource();
            var token = cts.Token;
            Enabled();
            SetStatus(starting);
            string text = "";
            bool err = false;
            try
            {
                text = await Task.Run(() =>
                {
                    using (var op = new Exclusive())
                    using (var w = new Wifi())
                    {
                        var engine = new Engine(w, prefs);
                        engine.Note = note => Win.Dispatcher.Invoke(() => SetStatus(note));
                        engine.Progress = (result, total) => Win.Dispatcher.Invoke(() =>
                        {
                            Plot(result, total);
                            SetStatus(F("测量  {0}    ·    {1} / {2} 次", result.Bssid, result.Samples.Count, total));
                        });
                        return work(engine, original, token);
                    }
                });
            }
            catch (Exception ex)
            {
                text = ex is OperationCanceledException ? L("已停止。未完成的测试不会计入记录。") : ex.Message;
                err = true;
            }

            try
            {
                var fresh = await Task.Run(() => Read(false));
                ShowSnapshot(fresh, Store.Load());
            }
            catch (Exception ex)
            {
                Offline(ex.Message);
                text += "  " + ex.Message;
                err = true;
            }
            finally
            {
                busy = false;
                cts.Dispose();
                cts = null;
                Enabled();
                SetStatus(text, err);
            }

            if (!err && finished != null)
                finished();
        }

        void Measure()
        {
            int n = count;
            Run((e, c, tk) =>
            {
                var r = e.Test(c, n, tk);
                return F("已完成 {0} 次测量。公网失败 {1} 次，峰值 {2}。", n, r.Tcp.Failed, Texts.Ms(r.Tcp.MaxMs)) + (r.ScoreMs == null ? "  " + Tr.Reason(r) : "");
            }, L("准备测量当前 AP，不会切换网络。"));
        }

        void CountMenu()
        {
            var menu = new ContextMenu
            {
                PlacementTarget = B("Count"),
                Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom
            };
            foreach (var item in new[]
            {
                10,
                20,
                40,
                60,
                120,
                180,
                count
            }.Distinct().OrderBy(x => x))
            {
                int n = item;
                var mi = new MenuItem
                {
                    Header = F("{0} 次    约 {0} 秒", n),
                    IsChecked = count == n,
                    Padding = new Thickness(8, 6, 10, 6)
                };
                mi.Click += (s, e) =>
                {
                    var next = prefs.Copy();
                    next.Samples = n;
                    if (Persist(next))
                    {
                        prefs = next;
                        count = n;
                        UpdateCount();
                    }
                };
                menu.Items.Add(mi);
            }

            menu.IsOpen = true;
        }

        public void Plot(Result r, int total = 0)
        {
            plotted = r;
            var t = r?.Tcp;
            T("Median").Text = Texts.Ms(t?.MedianMs);
            T("P95").Text = Texts.Ms(t?.P95Ms);
            T("Fail").Text = Texts.Percent(t);
            T("Dns").Text = Texts.Ms(r?.Dns?.MedianMs);
            T("Fail").Foreground = C(t != null && t.Failed > 0 ? "#BD571B" : "#18283F");
            T("P95").Foreground = C(t != null && t.P95Ms > 150 ? "#BD571B" : "#18283F");
            T("ChartTime").ToolTip = r?.DnsScope == "imported-campus" ? L("导入的课堂实测，使用当时的校园 DNS。") : L("测量时间和样本量");
            T("ChartTime").Text = r == null ? L("测量不会切换网络") : total > 0 ? L("正在测量  ·  ") + t.Sent + " / " + total + L(" 次") : Texts.When(r.Time) + "   ·   " + t.Sent + L(" 次");
            T("ChartPeak").Text = r == null ? L("公网探测，非 Parsec 延迟") : L("公网峰值  ") + Texts.Ms(t.MaxMs) + L("    ·    失败 ") + t.Failed + L(" 次");
            T("Dns").ToolTip = r == null ? L("无线网卡 DNS 中位数") : r.DnsScope == "unavailable" ? L("无可用的 IPv4 DNS 服务器") : L("DNS 失败 ") + r.Dns.Failed + " / " + r.Dns.Sent + L(" 次");
            Chart();
        }

        // Leave gaps at failed samples. Connecting the dots across a timeout would
        // visually imply a successful measurement during that interval.
        void Chart()
        {
            var canvas = Find<Canvas>("Chart");
            canvas.Children.Clear();
            double w = canvas.ActualWidth, h = canvas.ActualHeight;
            if (w < 5 || h < 5)
                return;
            var r = plotted;
            T("EmptyChart").Visibility = Vis(r == null);
            if (r == null)
                return;
            for (int k = 0; k < 3; k++)
                canvas.Children.Add(new Line { X1 = 0, X2 = w, Y1 = 3 + k * (h - 5) / 2, Y2 = 3 + k * (h - 5) / 2, Stroke = C("#E6ECF5"), StrokeDashArray = new DoubleCollection { 3, 4 } });
            double max = Math.Max(40, r.Tcp.MaxMs ?? 10);
            double gap = (w - 6) / Math.Max(1, r.Samples.Count - 1);
            Point? prev = null;
            for (int i = 0; i < r.Samples.Count; i++)
            {
                var v = r.Samples[i].TcpMs;
                double x = 3 + gap * i, y = v == null ? 3 : h - 3 - v.Value / max * (h - 8);
                var pt = new Point(x, y);
                if (prev.HasValue && v.HasValue)
                {
                    var p = prev.Value;
                    canvas.Children.Add(new Polygon { Points = new PointCollection { new Point(p.X, h), p, pt, new Point(x, h) }, Fill = new LinearGradientBrush(Color.FromArgb(54, 52, 102, 238), Color.FromArgb(4, 52, 102, 238), 90) });
                    canvas.Children.Add(new Line { X1 = p.X, Y1 = p.Y, X2 = x, Y2 = y, Stroke = C("#3265DE"), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                }

                if (!v.HasValue)
                    canvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = 4, Y2 = h - 1, Stroke = C("#F4A48B"), StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 2, 2 } });
                int rad = !v.HasValue || v == max || i == r.Samples.Count - 1 ? 3 : 2;
                var dot = new Ellipse
                {
                    Width = 2 * rad,
                    Height = 2 * rad,
                    Fill = C(!v.HasValue ? "#D9543E" : v >= 250 ? "#EC8328" : "#3265DE"),
                    ToolTip = F("样本 {0}  ·  {1}", i + 1, v.HasValue ? Texts.Ms(v) : L("失败"))
                };
                Canvas.SetLeft(dot, x - rad);
                Canvas.SetTop(dot, y - rad);
                canvas.Children.Add(dot);
                prev = v.HasValue ? pt : (Point?)null;
            }
        }

        void Empty(string title, string hint, bool retry)
        {
            Find<StackPanel>("Empty").Visibility = Visibility.Visible;
            T("EmptyTitle").Text = title;
            T("EmptyHint").Text = hint;
            B("Retry").Visibility = Vis(retry);
        }

        static void Put(Grid g, FrameworkElement element, int col, int left = 0)
        {
            Grid.SetColumn(element, col);
            if (left != 0)
                element.Margin = new Thickness(left, 0, 0, 0);
            g.Children.Add(element);
        }

        void Layout(Grid g)
        {
            g.ColumnDefinitions.Clear();
            foreach (double val in history ? new[]
            {
                132.0,
                182,
                96,
                94,
                93,
                87,
                92,
                -1
            }
            : new[]
            {
                39.0,
                33,
                -1,
                87,
                66,
                127,
                106,
                87,
                95
            }
            )
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = val < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(val) });
        }

        void Header()
        {
            var h = Find<Grid>("Columns");
            h.Children.Clear();
            Layout(h);
            var names = history ? new[]
            {
                L("测试时间"),
                L("接入点 BSSID"),
                L("频段 / 信道"),
                L("中位数"),
                "P95",
                L("失败"),
                "DNS",
                L("公网走势")
            }
            : new[]
            {
                "",
                "",
                L("接入点 BSSID"),
                L("频段"),
                L("信道"),
                L("信号"),
                L("公网 P95"),
                L("失败率"),
                L("操作")
            };
            for (int i = 0; i < names.Length; i++)
            {
                int column = i;
                var n = names[i];
                if (n == "")
                    continue;
                var label = Label(n, 12, "#62748B", true);
                if (!history && (i >= 3 && i <= 7))
                {
                    label.Cursor = Cursors.Hand;
                    label.ToolTip = F("按{0}排序", n);
                    label.MouseLeftButtonUp += (x, e) =>
                    {
                        reversed = sort == column ? !reversed : false;
                        sort = column;
                        DrawList();
                    };
                    if (sort == column)
                        label.Text = n + ((column == 5) != reversed ? " ↓" : " ↑");
                }

                Put(h, label, i, i == 0 ? 18 : i == 2 && !history ? 5 : i == 8 ? 18 : 0);
            }
        }

        void Selection()
        {
            int n = chosen.Count;
            B("Optimize").Content = n > 0 ? L("对比所选 (") + (n + 1) + ")" : L("自动优选");
            B("Optimize").ToolTip = n > 0 ? L("包含当前连接。对比完成后可保留优选 AP，或恢复原连接。") : L("提前查看候选并确认，系统不会在后台自行切换。");
        }

        public void DrawList()
        {
            var stack = Find<StackPanel>("Rows");
            double offset = Find<ScrollViewer>("Scroller").VerticalOffset;
            stack.Children.Clear();
            Find<StackPanel>("Empty").Visibility = Visibility.Collapsed;
            Header();
            Selection();
            foreach (string b in new[]
            {
                "Scan",
                "Optimize",
                "FavoriteOnly"
            }
            )
                B(b).Visibility = Vis(!history);
            B("Clear").Visibility = Vis(history);
            Find<StackPanel>("Filters").Visibility = Vis(!history);
            T("ListTitle").Text = history ? L("测试记录") : L("接入点");
            T("Total").Text = "0";
            if (snap == null)
            {
                Empty(L("尚未读取到连接"), Wifi.Need, true);
                return;
            }

            if (history)
            {
                var h = data.History.Where(x => x.Ssid == snap.Current.Ssid).ToList();
                T("Total").Text = h.Count.ToString();
                foreach (var r in h)
                    stack.Children.Add(HistoryRow(r));
                if (h.Count == 0)
                    Empty(L("还没有测试记录"), L("点上方的“测当前延迟”，或对比附近的接入点。"), false);
            }
            else
            {
                foreach (var btn in filters)
                {
                    var f = (string)btn.Tag;
                    Active(btn, f == band);
                    btn.Visibility = Vis(f != "6 GHz" || snap.AccessPoints.Any(a => a.Band == f) || band == f);
                }

                Active(B("FavoriteOnly"), favorites);
                B("FavoriteOnly").Content = favorites ? "\uE735" : "\uE734";
                var aps = snap.AccessPoints.Where(a => (!favorites || a.Favorite) && (band == "" || band == a.Band));
                var order = aps.OrderByDescending(a => a.Connected).ThenByDescending(a => a.Favorite).ThenBy(a => Key(a));
                int n = 0;
                foreach (var a in order)
                {
                    stack.Children.Add(ApRow(a));
                    n++;
                }

                T("Total").Text = n.ToString();
                if (n == 0)
                    Empty(favorites ? L("这个频段还没有收藏") : L("没有符合条件的接入点"), L("切换到全部频段，或点右上方的“重新扫描”。"), false);
            }

            Find<ScrollViewer>("Scroller").ScrollToVerticalOffset(offset);
        }

        double Key(Ap a)
        {
            var r = Latest(a.Bssid, a.Channel);
            double v = -a.Rssi;
            if (sort == 3)
                v = a.CenterMHz;
            else if (sort == 4)
                v = a.Channel;
            else if (sort == 6)
            {
                if (r?.Tcp?.P95Ms == null)
                    return double.MaxValue;
                v = r.Tcp.P95Ms.Value;
            }
            else if (sort == 7)
            {
                if (r == null)
                    return double.MaxValue;
                v = (double)r.Tcp.Failed / r.Tcp.Sent;
            }

            return reversed ? -v : v;
        }

        Border Wrap(Grid g, bool current = false)
        {
            var b = new Border
            {
                BorderBrush = C("#E9EEF5"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Background = C(current ? "#F0F6FF" : "White"),
                Child = g
            };
            b.MouseEnter += (s, e) =>
            {
                if (!current)
                    b.Background = C("#F7F9FC");
            };
            b.MouseLeave += (s, e) => b.Background = C(current ? "#F0F6FF" : "White");
            return b;
        }

        FrameworkElement Signal(Ap a)
        {
            var p = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var bars = new StackPanel
            {
                Height = 16,
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            int countBars = a.Rssi >= -60 ? 4 : a.Rssi >= -68 ? 3 : a.Rssi >= -76 ? 2 : 1;
            for (int i = 0; i < 4; i++)
                bars.Children.Add(new Border { Width = 4, Height = 4 + 4 * i, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 0, 2, 0), Background = C(i >= countBars ? "#DDE4EE" : countBars >= 3 ? "#1AA689" : countBars == 2 ? "#DD9428" : "#CC604A"), VerticalAlignment = VerticalAlignment.Bottom });
            p.Children.Add(bars);
            var txt = Label(a.Rssi + " dBm", 13);
            txt.Margin = new Thickness(7, 0, 0, 0);
            p.Children.Add(txt);
            p.ToolTip = L("越接近 0 信号越强，不能单凭信号判断延迟。");
            return p;
        }

        FrameworkElement ApRow(Ap a)
        {
            var g = new Grid
            {
                Height = 54
            };
            Layout(g);
            var check = new CheckBox
            {
                IsChecked = a.Connected || chosen.Contains(a.Bssid),
                IsEnabled = !a.Connected,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Cursor = Cursors.Hand,
                ToolTip = a.Connected ? L("当前连接始终作为基准") : L("加入对比")
            };
            check.Click += (o, e) =>
            {
                if (check.IsChecked == true)
                {
                    if (chosen.Count >= Preferences.MaxAps - 1)
                    {
                        check.IsChecked = false;
                        SetStatus(L("每轮最多对比 20 个 AP，已包含当前连接。"), true);
                        return;
                    }

                    chosen.Add(a.Bssid);
                }
                else
                    chosen.Remove(a.Bssid);
                Selection();
            };
            Put(g, check, 0, 6);
            var star = Btn(a.Favorite ? "\uE735" : "\uE734", "Ghost", () =>
            {
                Store.MarkAp(snap.Current.Ssid, a, a.Alias, !a.Favorite);
                a.Favorite = !a.Favorite;
                data = Store.Load();
                DrawList();
            }, a.Favorite ? L("取消收藏") : L("收藏此 AP"));
            star.FontFamily = new FontFamily("Segoe MDL2 Assets");
            star.FontSize = 15;
            star.Foreground = C(a.Favorite ? "#D99114" : "#8798B0");
            star.Padding = new Thickness(4, 0, 4, 0);
            Put(g, star, 1);
            var details = new DockPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 12, 0)
            };
            var edit = Btn("\uE70F", "Ghost", () => Rename(a), L("添加教室或位置备注"));
            edit.FontFamily = star.FontFamily;
            edit.FontSize = 12;
            edit.Foreground = C("#8294AB");
            edit.Padding = new Thickness(6, 0, 6, 0);
            edit.Height = 28;
            DockPanel.SetDock(edit, Dock.Right);
            details.Children.Add(edit);
            if (a.Connected)
            {
                var badge = new Border
                {
                    CornerRadius = new CornerRadius(5),
                    Height = 22,
                    Background = C("#DCEBEF"),
                    Child = Label(L("已连接"), 11, "#0A766D", true),
                    Padding = new Thickness(7, 0, 7, 0),
                    Margin = new Thickness(5, 0, 2, 0)
                };
                DockPanel.SetDock(badge, Dock.Right);
                details.Children.Add(badge);
            }

            var entry = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!string.IsNullOrEmpty(a.Alias))
                entry.Children.Add(Label(a.Alias, 13, "#213950", true));
            var mac = Label(a.Bssid, string.IsNullOrEmpty(a.Alias) ? 13 : 12, a.Connected ? "#1E50BE" : "#2B405B", false, true);
            mac.ToolTip = L("点击复制  ") + a.Bssid + "\n" + a.Radio + "  ·  " + a.CenterMHz + " MHz" + (a.UtilizationPercent.HasValue ? L("\n广播利用率 ") + a.UtilizationPercent + L("%   已关联 ") + a.Stations + L(" 台") : "");
            mac.Cursor = Cursors.Hand;
            mac.MouseLeftButtonUp += (o, e) => Copy(a.Bssid, L("已复制 ") + a.Bssid);
            entry.Children.Add(mac);
            details.Children.Add(entry);
            Put(g, details, 2);
            Put(g, Label(a.Band), 3);
            Put(g, Label(a.Channel.ToString()), 4);
            Put(g, Signal(a), 5);
            var r = Latest(a.Bssid, a.Channel);
            var p95 = Label(r == null ? L("未测试") : Texts.Ms(r.Tcp.P95Ms), 13, r == null ? "#8595AB" : r.Tcp.P95Ms > 150 ? "#AE5B20" : "#183456");
            var fail = Label(r == null ? "—" : Texts.Percent(r.Tcp), 13, r == null ? "#96A6BB" : r.Tcp.Failed > 0 ? "#AF581C" : "#197B66");
            if (r != null)
                fail.ToolTip = p95.ToolTip = (r.DnsScope == "imported-campus" ? L("课堂实测  ·  ") : "") + Texts.When(r.Time) + "  ·  " + r.Tcp.Sent + L(" 次  ·  中位数 ") + Texts.Ms(r.Tcp.MedianMs);
            if (r?.ExcludedBy?.Count > 0)
            {
                var reason = F("未入选 · {0}", Tr.Reason(r));
                fail.ToolTip = p95.ToolTip = p95.ToolTip + "\n" + reason;
                p95.Text += "  !";
                p95.Foreground = C("#AE5B20");
            }

            Put(g, p95, 6);
            Put(g, fail, 7);
            var go = Btn(a.Connected ? L("测延迟") : L("连接"), "Base", () =>
            {
                if (a.Connected)
                    Measure();
                else
                    SwitchTo(a);
            }, a.Connected ? L("不会切换网络") : L("切换前会请求确认"));
            go.Width = 68;
            go.Height = 29;
            go.Padding = new Thickness(5, 0, 5, 0);
            go.Foreground = C("#2358CE");
            go.BorderBrush = C(a.Connected ? "#BCD1FC" : "#D6E0EE");
            go.HorizontalAlignment = HorizontalAlignment.Left;
            Put(g, go, 8);
            return Wrap(g, a.Connected);
        }

        FrameworkElement HistoryRow(Result r)
        {
            var g = new Grid
            {
                Height = 55
            };
            Layout(g);
            g.ToolTip = (r.DnsScope == "imported-campus" ? L("课堂实测导入  ·  ") : L("本机测量  ·  ")) + r.Time + L("   ·   失败 ") + r.Tcp.Failed + " / " + r.Tcp.Sent + L(" 次");
            if (r.ExcludedBy?.Count > 0)
                g.ToolTip += "\n" + F("未入选 · {0}", Tr.Reason(r));
            Put(g, Label(Texts.When(r.Time) + (r.ExcludedBy?.Count > 0 ? "  !" : "")), 0, 18);
            Put(g, Label(r.Bssid, 13, "#294464", false, true), 1);
            Put(g, Label(r.Band.Replace(" GHz", "G") + " / " + r.Channel), 2);
            Put(g, Label(Texts.Ms(r.Tcp.MedianMs)), 3);
            Put(g, Label(Texts.Ms(r.Tcp.P95Ms)), 4);
            Put(g, Label(r.Tcp.Failed + "/" + r.Tcp.Sent, 13, r.Tcp.Failed > 0 ? "#AB571E" : "#187F66"), 5);
            Put(g, Label(Texts.Ms(r.Dns.MedianMs)), 6);
            var c = new Canvas
            {
                Height = 28,
                Width = 108,
                HorizontalAlignment = HorizontalAlignment.Left,
                ClipToBounds = true,
                ToolTip = L("公网峰值  ") + Texts.Ms(r.Tcp.MaxMs)
            };
            double max = Math.Max(250, r.Tcp.MaxMs ?? 1);
            for (int i = 0; i < r.Samples.Count; i++)
            {
                double? x = r.Samples[i].TcpMs;
                double x0 = i * 106.0 / r.Samples.Count;
                c.Children.Add(new Line { X1 = x0 + 1, X2 = x0 + 1, Y1 = 27, Y2 = x == null ? 1 : Math.Max(1, 26 - 24 * x.Value / max), Stroke = C(!x.HasValue ? "#DD5C46" : x >= 250 ? "#E39835" : "#638EE8"), StrokeThickness = Math.Max(1, Math.Min(4, 90.0 / r.Samples.Count)) });
            }

            Put(g, c, 7);
            return Wrap(g);
        }

        class Dialog
        {
            public Window W;
            public StackPanel Body;
            public Button Accept, Cancel;
            public Dialog(View host, string title, string ok, string cancel = null, double width = 490)
            {
                W = new Window
                {
                    Title = L("Wi-Fi 选点助手"),
                    Icon = host.Win.Icon,
                    Owner = host.Win,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Width = width,
                    SizeToContent = SizeToContent.Height,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    Background = Brushes.White,
                    FontFamily = host.Win.FontFamily,
                    FontSize = 13,
                    MaxHeight = Math.Min(730, SystemParameters.WorkArea.Height - 25)
                };
                var root = new DockPanel
                {
                    Margin = new Thickness(24, 20, 24, 20)
                };
                W.Content = root;
                var head = host.Label(title, 19, "#142B47", true);
                head.Margin = new Thickness(0, 0, 0, 12);
                DockPanel.SetDock(head, Dock.Top);
                root.Children.Add(head);
                var buttons = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 20, 0, 0)
                };
                DockPanel.SetDock(buttons, Dock.Bottom);
                root.Children.Add(buttons);
                cancel = cancel ?? L("取消");
                Cancel = host.Btn(cancel, "Base", () => W.DialogResult = false);
                Cancel.IsCancel = true;
                Cancel.Margin = new Thickness(0, 0, 9, 0);
                if (!string.IsNullOrEmpty(cancel))
                    buttons.Children.Add(Cancel);
                Accept = host.Btn(ok, "Blue", () => W.DialogResult = true);
                buttons.Children.Add(Accept);
                Body = new StackPanel();
                root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = Body });
            }

            public void Line(string text, bool strong = false, bool warning = false)
            {
                Body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = C(warning ? "#A6531C" : strong ? "#203959" : "#49617C"), FontSize = 13, LineHeight = 21, Margin = new Thickness(0, strong ? 9 : 4, 3, 1), FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal });
            }

            public bool Go()
            {
                return W.ShowDialog() == true;
            }
        }

        void Rename(Ap a)
        {
            var ssid = snap.Current.Ssid;
            var d = new Dialog(this, L("为 AP 添加备注"), L("保存"));
            d.Line(a.Bssid + "    ·    " + a.Band + L("    ·    信道 ") + a.Channel);
            var input = new TextBox
            {
                Text = a.Alias ?? "",
                Height = 39,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(9, 2, 9, 2),
                MaxLength = 32,
                FontSize = 14,
                Margin = new Thickness(0, 12, 0, 4),
                BorderBrush = C("#A9C2E9")
            };
            d.Body.Children.Add(input);
            d.Line(L("可写教室、楼层或座位。留空保存即可删除备注。"));
            d.W.Loaded += (s, e) =>
            {
                input.Focus();
                input.SelectAll();
            };
            d.Accept.IsDefault = true;
            if (d.Go())
            {
                a.Alias = input.Text.Trim();
                Store.MarkAp(ssid, a, a.Alias, a.Favorite);
                data = Store.Load();
                DrawList();
                SetStatus(L("备注已保存在此电脑。"));
            }
        }

        void SwitchTo(Ap a)
        {
            if (busy || snap == null)
                return;
            var old = snap.Current;
            var d = new Dialog(this, a == null ? L("交给 Windows 自动选择？") : L("连接指定接入点？"), a == null ? L("恢复自动选择") : L("确认连接"));
            d.Line("Wi-Fi   " + old.Ssid, true);
            d.Line(L("当前   ") + old.Bssid + L("    ·    信道 ") + old.Channel);
            if (a != null)
            {
                d.Line(L("目标   ") + a.Bssid + "    ·    " + a.Band + L("    ·    信道 ") + a.Channel, true);
                d.Line(L("目标信号   ") + a.Rssi + " dBm" + (a.Rssi < -75 ? L("，较弱，可能无法完成认证。") : ""), false, a.Rssi < -75);
            }

            d.Line(L("会短暂断网，Parsec 或通话可能中断。请等到完成提示后再关闭窗口。"), true, true);
            d.Line(a == null ? L("使用现有 Wi-Fi 配置重新连接，由 Windows 决定接入点。") : L("程序会核对实际 BSSID，连接失败时尝试恢复。Windows 之后仍可能漫游。"));
            if (d.Go())
            {
                if (!old.Same(snap?.Current))
                {
                    SetStatus(L("网络已变化，请重新选择。"), true);
                    return;
                }

                Run((e, c, tk) =>
                {
                    var got = e.Switch(c, a?.Bssid, tk);
                    return L("已核对连接  ·  ") + got.Bssid + L("   只影响本次连接，Windows 仍可漫游。");
                }, L("正在切换接入点…"));
            }
        }

        // Manual picks can include weaker APs. Only automatic selection applies the
        // signal cutoff and diversity weights. Both plans include the baseline.
        void Optimize()
        {
            if (busy || snap == null)
                return;
            var old = snap.Current;
            var automatic = chosen.Count == 0;
            var targets = automatic ? Engine.Candidates(snap.AccessPoints.Where(a => a.Connected || ((band == "" || band == a.Band) && (!favorites || a.Favorite))).ToList(), prefs.ApLimit, prefs.MinRssi) : snap.AccessPoints.Where(x => x.Connected || chosen.Contains(x.Bssid)).ToList();
            if (targets.Count < 2)
            {
                SetStatus(L("当前筛选中没有合适的其他 AP。可切换到全部频段、重新扫描或手动勾选。"), true);
                return;
            }

            int n = count;
            var d = new Dialog(this, automatic ? L("自动优选接入点") : L("对比所选接入点"), L("开始对比"), L("取消"), 540);
            d.Line(F("共 {0} 台，每台 {1} 次。预计约 {2} 秒，另加认证和超时等待。", targets.Count, n, Estimate(targets.Count, n, prefs.SettleMs)), true);
            d.Line(RuleSummary(prefs));
            if (automatic)
                d.Line(F("自动优选上限 {0} 台，候选信号至少 {1} dBm。当前 AP 始终先测。", prefs.ApLimit, prefs.MinRssi));
            foreach (var a in targets)
                d.Line((a.Connected ? L("当前    ") : L("候选    ")) + a.Bssid + "     " + a.Band + L("    信道 ") + a.Channel + "    " + a.Rssi + " dBm", true);
            d.Line(L("测试期间会多次断网，可能中断 Parsec。请在空闲时使用。"), true, true);
            var best = new CheckBox
            {
                Content = L("完成后连接本轮表现最好的 AP"),
                IsChecked = automatic ? prefs.KeepBestAuto : prefs.KeepBestManual,
                FontSize = 14,
                Margin = new Thickness(0, 15, 0, 5),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            d.Body.Children.Add(best);
            d.Line(L("不勾选或中途停止时，程序会尝试恢复原接入点。公网样本不足时不自动优选。"));
            if (!d.Go())
                return;
            if (!old.Same(snap?.Current))
            {
                SetStatus(L("网络已变化，请重新选择。"), true);
                return;
            }

            bool keep = best.IsChecked == true;
            Comparison report = null;
            Run((e, c, tk) =>
            {
                report = e.Compare(c, targets.Select(a => a.Bssid), n, keep, tk);
                return report.Outcome;
            }, L("准备对比…"), () =>
            {
                chosen.Clear();
                Selection();
                if (report == null)
                    return;
                var result = new Dialog(this, L("本轮对比结果"), L("完成"), "", 550);
                result.Line(report.Outcome, true);
                foreach (var r in report.Results.OrderBy(x => x.ScoreMs ?? double.MaxValue))
                {
                    result.Line((r.Bssid == report.Suggested ? L("优选   ") : "") + r.Bssid + "   P95 " + Texts.Ms(r.Tcp.P95Ms) + L("   失败 ") + r.Tcp.Failed + " / " + r.Tcp.Sent, r.Bssid == report.Suggested);
                    if (!r.ScoreMs.HasValue)
                        result.Line(F("未入选 · {0}", Tr.Reason(r)), false, true);
                }

                foreach (var err in report.Issues)
                    result.Line(err, false, true);
                result.Line(L("结果只反映本轮测试时段。各 AP 详细数据可在“测试记录”中查看。"));
                result.Go();
            });
        }

        void Clear()
        {
            if (snap == null)
                return;
            var s = snap.Current.Ssid;
            var dialog = new Dialog(this, L("清除此网络的测试记录？"), L("清除记录"));
            dialog.Line(F("只清除 {0} 的本机测试数据。收藏和备注会保留。清除后无法撤销。", s));
            if (dialog.Go())
            {
                Store.Update(d => d.History.RemoveAll(r => r.Ssid == s));
                data = Store.Load();
                Plot(null);
                DrawList();
                SetStatus(L("本机测试记录已清除。"));
            }
        }

        void Export()
        {
            if (snap == null)
                return;
            var dlg = new SaveFileDialog
            {
                Title = L("导出当前网络诊断（包含 Wi-Fi 名称、AP 地址及备注）"),
                FileName = "WiFi-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".json",
                Filter = L("JSON 文件|*.json"),
                AddExtension = true,
                OverwritePrompt = true
            };
            if (dlg.ShowDialog(Win) == true)
            {
                File.WriteAllText(dlg.FileName, Store.Json(Store.Report(snap, data)), new UTF8Encoding(false));
                SetStatus(L("已保存当前 Wi-Fi 的诊断报告。分享前请确认网络名称、AP 地址和备注可公开。"));
            }
        }

        void Help()
        {
            var d = new Dialog(this, L("使用帮助"), L("知道了"), "", 560);
            d.Line(L("01    换教室时"), true);
            d.Line(L("先用 Windows 连上校园 Wi-Fi，再点“重新扫描”。同名 Wi-Fi 下每行代表一个 BSSID。点星标收藏，点铅笔写教室或座位。点击地址可复制。"));
            d.Line(L("02    确定哪台 AP 更稳定"), true);
            d.Line(L("“测当前延迟”不会换网。公网测试使用 1.1.1.1 的 TCP 443 端口，DNS 测试通过网卡的 IPv4 DNS 查询 example.com。每项超时约 1.5 秒。结果只用于对比网络，不等于 Parsec 的实际延迟。"));
            d.Line(L("优先看失败率，再看 P95 和峰值。中位数和 P95 只统计成功响应。没有可用 DNS 时，DNS 显示空值。学校限制探测也可能导致失败。"));
            d.Line(L("03    选点与恢复"), true);
            d.Line(L("点“连接”可指定 AP。自动优选和手动对比均最多 20 台，含当前 AP。齿轮菜单可调整数量、剔除阈值和测完后的操作。切换会短暂断网，Windows 之后仍可能漫游。"));
            d.Line(L("04    分享给 Agent"), true);
            d.Line(L("“复制诊断”生成文本摘要。“导出 JSON”含当前网络、AP 地址、备注和最近 50 次测量。软件不读取 Wi-Fi 密码，不上传报告。配套命令行可运行 WiFi-CLI.exe help。"));
            d.Go();
        }
    }
}

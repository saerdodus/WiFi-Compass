using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Markup;
using System.Globalization;
using static Compass.Tr;

namespace Compass
{
    public partial class View
    {
        // Capture only static labels, before any SSIDs, user notes or measurements are populated.
        readonly List<Action> translations = new List<Action>();
        void CaptureLanguage(DependencyObject element)
        {
            if (element is FrameworkElement fe && fe.ToolTip is string tip)
                translations.Add(() => fe.ToolTip = L(tip));
            if (element is TextBlock t && t.Text.Any(c => c >= 0x4e00 && c <= 0x9fff))
            {
                string original = t.Text;
                translations.Add(() => t.Text = L(original));
            }

            if (element is Button b && b.Content is string caption && caption.Any(c => c >= 0x4e00 && c <= 0x9fff))
                translations.Add(() => b.Content = L(caption));
            foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
                CaptureLanguage(child);
        }

        // Reapply the original resource keys on every language change. Dynamic rows are
        // rebuilt separately from the current snapshot after applying the new culture.
        void ApplyLanguage()
        {
            Tr.Language = prefs.Language;
            Win.Title = L("Wi-Fi 选点助手");
            Win.Language = XmlLanguage.GetLanguage(prefs.Language);
            Win.FontFamily = new FontFamily(prefs.Language == "ja" ? "Segoe UI, Yu Gothic UI, Meiryo UI" : "Segoe UI, Microsoft YaHei UI");
            foreach (var change in translations)
                change();
            AutomationProperties.SetName(B("Settings"), L("设置"));
            filters[0].Content = L("全部");
            UpdateCount();
            timer.Stop();
            if (!preview && prefs.RefreshSeconds > 0)
            {
                timer.Interval = TimeSpan.FromSeconds(prefs.RefreshSeconds);
                timer.Start();
            }
        }

        void UpdateCount() => B("Count").Content = F("{0} 次  ▾", count);
        bool Persist(Preferences p)
        {
            try
            {
                if (!preview)
                    p.Save();
                return true;
            }
            catch (Exception e)
            {
                SetStatus(F("未能保存设置 · {0}", e.Message), true);
                return false;
            }
        }

        void SaveFilters()
        {
            if (!prefs.RememberFilters)
                return;
            var next = prefs.Copy();
            next.Band = band;
            next.FavoritesOnly = favorites;
            if (Persist(next))
                prefs = next;
        }

        static int Estimate(int aps, int n, int wait) => aps * n + (int)Math.Ceiling((aps - 1) * wait / 1000.0);
        static string RuleSummary(Preferences p)
        {
            var rules = new List<string>
            {
                F("失败率 ≥ {0}%", p.RejectFailurePercent)
            };
            if (p.MaxP95Ms > 0)
                rules.Add("P95 > " + p.MaxP95Ms + " ms");
            if (p.MaxPeakMs > 0)
                rules.Add(F("峰值 > {0} ms", p.MaxPeakMs));
            return F("任一条件满足即剔除 · {0}", string.Join("  /  ", rules)) + (p.EarlyExit ? L("  ·  允许提前结束") : "");
        }

        internal void CommitSettings(Preferences next, bool reset)
        {
            if (reset)
            {
                band = "";
                favorites = false;
            }

            prefs = next;
            count = prefs.Samples;
            ApplyLanguage();
            if (snap != null)
                ShowSnapshot(snap, data);
            else if (!preview)
            {
                Refresh(false);
                return;
            }
            else
                DrawList();
            Enabled();
            SetStatus(L("设置已保存。当前连接保持不变。"));
        }

        void OpenSettings()
        {
            if (busy || Win.OwnedWindows.Count > 0)
                return;
            var pane = new OptionsPanel(this);
            if (pane.Win.ShowDialog() == true)
                CommitSettings(pane.Result, pane.ResetRequested);
        }

        // Use a draft until the user saves. Resetting or editing values in this dialog
        // must not start a scan, switch networks or mutate the running view.
        internal class OptionsPanel
        {
            public readonly Window Win;
            public readonly Grid Root = new Grid
            {
                Background = Brushes.White
            };
            public Preferences Result;
            public bool ResetRequested;
            readonly View host;
            readonly StackPanel[] pages =
            {
                new StackPanel(),
                new StackPanel(),
                new StackPanel()
            };
            readonly Button[] tabs = new Button[3];
            readonly ScrollViewer scroll = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Margin = new Thickness(25, 8, 20, 8)
            };
            readonly TextBlock error, estimate;
            readonly Dictionary<string, Field> inputs = new Dictionary<string, Field>();
            internal readonly ComboBox lang, auto, manual, refresh;
            internal readonly CheckBox early, remember;
            readonly int[] refreshIntervals;
            internal readonly Button save, reset;
            readonly string[] codes =
            {
                "zh-CN",
                "en",
                "ja"
            };
            class Field
            {
                public TextBox Entry;
                public string Title;
                public int Page, Min, Max;
            }

            internal TextBox Input(string key) => inputs[key].Entry;
            internal void Page(int index)
            {
                for (int i = 0; i < pages.Length; i++)
                    host.Active(tabs[i], i == index);
                scroll.Content = pages[index];
                scroll.ScrollToTop();
            }

            void Add(UIElement item, int row)
            {
                Grid.SetRow(item, row);
                Root.Children.Add(item);
            }

            static ComboBox Combo(IEnumerable<string> labels, double width, string title)
            {
                var box = new ComboBox
                {
                    Width = width,
                    Height = 33,
                    ItemsSource = labels.ToArray(),
                    Padding = new Thickness(9, 3, 5, 3),
                    VerticalContentAlignment = VerticalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 13,
                    Foreground = C("#1C3555"),
                    Background = Brushes.White,
                    BorderBrush = C("#CCDAEC")
                };
                AutomationProperties.SetName(box, title);
                return box;
            }

            TextBlock Note(string text)
            {
                var t = host.Label(text, 12, "#62758F");
                t.TextWrapping = TextWrapping.Wrap;
                t.TextTrimming = TextTrimming.None;
                t.LineHeight = 18;
                return t;
            }

            void Row(int page, string label, string detail, FrameworkElement control)
            {
                var row = new DockPanel
                {
                    LastChildFill = true
                };
                control.Margin = new Thickness(18, 0, 0, 0);
                DockPanel.SetDock(control, Dock.Right);
                row.Children.Add(control);
                var info = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center
                };
                var title = host.Label(label, 14, "#243750", true);
                title.TextWrapping = TextWrapping.Wrap;
                info.Children.Add(title);
                var help = Note(detail);
                help.Margin = new Thickness(0, 3, 0, 0);
                info.Children.Add(help);
                row.Children.Add(info);
                pages[page].Children.Add(new Border { Child = row, Padding = new Thickness(0, 11, 0, 11), BorderBrush = C("#E7EDF5"), BorderThickness = new Thickness(0, 0, 0, 1) });
            }

            void Number(int page, string key, string label, string detail, int min, int max, int step, string unit)
            {
                var line = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var box = new TextBox
                {
                    Width = 67,
                    Height = 32,
                    TextAlignment = TextAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(1, 0, 1, 0),
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = C("#183456"),
                    BorderThickness = new Thickness(0),
                    Background = Brushes.White,
                    MaxLength = 6,
                    ToolTip = min + " … " + max
                };
                AutomationProperties.SetName(box, label);
                inputs.Add(key, new Field { Entry = box, Title = label, Min = min, Max = max, Page = page });
                Action<int> adjust = direction =>
                {
                    int n;
                    if (!int.TryParse(box.Text, out n))
                        n = min;
                    box.Text = Math.Min(max, Math.Max(min, n + direction * step)).ToString();
                };
                var minus = host.Btn("−", "Ghost", () => adjust(-1));
                var plus = host.Btn("+", "Ghost", () => adjust(1));
                foreach (var b in new[]
                {
                    minus,
                    plus
                }
                )
                {
                    b.Width = 33;
                    b.Height = 32;
                    b.FontSize = 16;
                    b.Padding = new Thickness(0);
                    b.Foreground = C("#285BC2");
                    AutomationProperties.SetName(b, (string)b.Content + " " + label);
                }

                box.PreviewKeyDown += (o, e) =>
                {
                    if (e.Key == System.Windows.Input.Key.Up || e.Key == System.Windows.Input.Key.Down)
                    {
                        adjust(e.Key == System.Windows.Input.Key.Up ? 1 : -1);
                        e.Handled = true;
                    }
                };
                box.GotKeyboardFocus += (o, e) => box.SelectAll();
                box.TextChanged += (o, e) =>
                {
                    error.Text = "";
                    UpdateEstimate();
                };
                var group = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Background = Brushes.Transparent
                };
                group.Children.Add(minus);
                group.Children.Add(box);
                group.Children.Add(plus);
                line.Children.Add(new Border { Child = group, Background = C("#F4F7FC"), CornerRadius = new CornerRadius(7), BorderBrush = C("#CCD9EB"), BorderThickness = new Thickness(1) });
                var u = host.Label(unit, 12, "#5A6C83");
                u.Width = 48;
                u.Margin = new Thickness(8, 0, 0, 0);
                line.Children.Add(u);
                Row(page, label, detail, line);
            }

            CheckBox Toggle(int page, string title, string detail)
            {
                var box = new CheckBox
                {
                    VerticalContentAlignment = VerticalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(7, 4, 4, 4),
                    Content = L("启用"),
                    Width = 100,
                    Cursor = Cursors.Hand
                };
                AutomationProperties.SetName(box, title);
                Row(page, title, detail, box);
                return box;
            }

            void UpdateEstimate()
            {
                int a, n, w;
                if (inputs.ContainsKey("wait") && int.TryParse(Input("aps").Text, out a) && int.TryParse(Input("samples").Text, out n) && int.TryParse(Input("wait").Text, out w) && a >= 2 && a <= 20 && n >= 3 && n <= 180 && w >= 0 && w <= 15000)
                {
                    int seconds = Estimate(a, n, w);
                    estimate.Text = F("按 {0} 台估算，约 {1} 分 {2} 秒，另加认证和超时等待。", a, seconds / 60, seconds % 60);
                }
                else
                    estimate.Text = "—";
            }

            internal void Load(Preferences p)
            {
                lang.SelectedIndex = Array.IndexOf(codes, p.Language);
                Input("aps").Text = p.ApLimit.ToString();
                Input("samples").Text = p.Samples.ToString();
                Input("wait").Text = p.SettleMs.ToString();
                Input("signal").Text = p.MinRssi.ToString();
                Input("failure").Text = p.RejectFailurePercent.ToString();
                Input("p95").Text = p.MaxP95Ms.ToString();
                Input("peak").Text = p.MaxPeakMs.ToString();
                Input("margin").Text = p.StayMargin.ToString();
                auto.SelectedIndex = p.KeepBestAuto ? 0 : 1;
                manual.SelectedIndex = p.KeepBestManual ? 0 : 1;
                early.IsChecked = p.EarlyExit;
                remember.IsChecked = p.RememberFilters;
                refresh.SelectedIndex = Array.IndexOf(refreshIntervals, p.RefreshSeconds);
                UpdateEstimate();
                error.Text = "";
            }

            // Read every page before committing. Navigate to the first invalid input so a
            // hidden field cannot leave the user with an unexplained validation error.
            internal Preferences Read()
            {
                var values = new Dictionary<string, int>();
                foreach (var pair in inputs)
                {
                    int n;
                    var f = pair.Value;
                    if (!int.TryParse(f.Entry.Text.Trim().Replace('−', '-'), out n) || n < f.Min || n > f.Max)
                    {
                        Page(f.Page);
                        f.Entry.Focus();
                        f.Entry.SelectAll();
                        f.Entry.BringIntoView();
                        error.Text = F("{0} 请输入 {1} 至 {2} 的整数。", f.Title, f.Min, f.Max);
                        return null;
                    }

                    values.Add(pair.Key, n);
                }

                var p = new Preferences
                {
                    Language = codes[lang.SelectedIndex],
                    ApLimit = values["aps"],
                    Samples = values["samples"],
                    SettleMs = values["wait"],
                    MinRssi = values["signal"],
                    RejectFailurePercent = values["failure"],
                    MaxP95Ms = values["p95"],
                    MaxPeakMs = values["peak"],
                    StayMargin = values["margin"],
                    KeepBestAuto = auto.SelectedIndex == 0,
                    KeepBestManual = manual.SelectedIndex == 0,
                    EarlyExit = early.IsChecked == true,
                    RefreshSeconds = refreshIntervals[refresh.SelectedIndex],
                    RememberFilters = remember.IsChecked == true
                };
                if (p.RememberFilters && !ResetRequested)
                {
                    p.Band = host.band;
                    p.FavoritesOnly = host.favorites;
                }

                p.Validate();
                return p;
            }

            internal OptionsPanel(View owner)
            {
                host = owner;
                var area = SystemParameters.WorkArea;
                Win = new Window
                {
                    Title = L("设置"),
                    Width = Math.Min(720, area.Width),
                    Height = Math.Min(655, area.Height),
                    MinWidth = Math.Min(570, area.Width),
                    MinHeight = Math.Min(415, area.Height),
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Icon = owner.Win.Icon,
                    ShowInTaskbar = false,
                    FontSize = 13,
                    FontFamily = owner.Win.FontFamily,
                    Language = owner.Win.Language,
                    UseLayoutRounding = true,
                    Content = Root
                };
                if (!host.preview)
                    Win.Owner = host.Win;
                TextOptions.SetTextFormattingMode(Win, TextFormattingMode.Display);
                foreach (int h in new[]
                {
                    69,
                    49,
                    -1,
                    32,
                    65
                }
                )
                    Root.RowDefinitions.Add(new RowDefinition { Height = h < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(h) });
                var header = new DockPanel
                {
                    Margin = new Thickness(25, 3, 25, 0)
                };
                lang = Combo(new[] { "简体中文", "English", "日本語" }, 136, L("界面语言"));
                DockPanel.SetDock(lang, Dock.Right);
                header.Children.Add(lang);
                var langText = host.Label(L("界面语言"), 13, "#526781");
                langText.Margin = new Thickness(0, 0, 12, 0);
                DockPanel.SetDock(langText, Dock.Right);
                header.Children.Add(langText);
                header.Children.Add(host.Label(L("设置"), 22, "#132D4B", true));
                Add(header, 0);
                var nav = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(23, 0, 23, 0)
                };
                var titles = new[]
                {
                    L("测试方案"),
                    L("剔除阈值"),
                    L("连接与界面")
                };
                for (int i = 0; i < 3; i++)
                {
                    int index = i;
                    tabs[i] = host.Btn(titles[i], "Tab", () => Page(index));
                    tabs[i].Margin = new Thickness(0, 0, 8, 0);
                    nav.Children.Add(tabs[i]);
                }

                Add(new Border { BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = C("#E1E8F2"), Child = nav }, 1);
                Add(scroll, 2);
                error = host.Label("", 12, "#AE481E", true);
                error.Margin = new Thickness(25, 0, 20, 0);
                error.TextWrapping = TextWrapping.Wrap;
                Add(error, 3);
                estimate = Note("");
                estimate.Foreground = C("#254F99");
                estimate.FontWeight = FontWeights.SemiBold;
                var presets = new StackPanel
                {
                    Margin = new Thickness(0, 9, 0, 2)
                };
                var shortcuts = new StackPanel
                {
                    Orientation = Orientation.Horizontal
                };
                Action<string, int, int> preset = (name, a, n) =>
                {
                    var b = host.Btn(name + "  ·  " + a + " × " + n, "Base", () =>
                    {
                        Input("aps").Text = a.ToString();
                        Input("samples").Text = n.ToString();
                    });
                    b.Margin = new Thickness(0, 0, 8, 0);
                    b.Padding = new Thickness(10, 0, 10, 0);
                    b.Height = 32;
                    shortcuts.Children.Add(b);
                };
                preset(L("快速初筛"), 5, 10);
                preset(L("日常对比"), 3, 20);
                preset(L("长时排查"), 3, 60);
                presets.Children.Add(shortcuts);
                var hint = Note(L("快捷方案只改测试台数和每台采样次数。"));
                hint.Margin = new Thickness(0, 7, 0, 4);
                presets.Children.Add(hint);
                pages[0].Children.Add(presets);
                Number(0, "aps", L("自动优选台数"), L("2–20 台，含当前 AP。可用候选较少时按实际数量测。"), 2, Preferences.MaxAps, 1, "AP");
                Number(0, "samples", L("每台采样次数"), L("3–180 次，约每秒一次。测当前连接也使用这个值。"), 3, 180, 1, L("次"));
                Number(0, "wait", L("切换后的等待时间"), L("确认连上候选 AP 后，额外等待 0–15000 ms 再采样。"), 0, 15000, 200, "ms");
                pages[0].Children.Add(new Border { Background = C("#EFF5FF"), CornerRadius = new CornerRadius(9), Padding = new Thickness(15, 12, 15, 12), Margin = new Thickness(0, 15, 0, 0), Child = estimate });
                Number(1, "signal", L("最低信号强度"), L("仅自动选点时跳过低于此值的候选。可手动勾选弱信号 AP。"), -100, -30, 1, "dBm");
                Number(1, "failure", L("公网失败率"), L("达到或超过此比例就剔除。范围 1–100%，包括超时。"), 1, 100, 1, "%");
                Number(1, "p95", L("公网 P95 上限"), L("超过上限即剔除。0 表示关闭，最高 1500 ms。"), 0, 1500, 25, "ms");
                Number(1, "peak", L("单次峰值上限"), L("任一成功样本超限就剔除。0 表示关闭，最高 1500 ms。"), 0, 1500, 50, "ms");
                early = Toggle(1, L("提前结束不合格的候选"), L("失败次数或峰值已确定超限时跳到下一台。当前 AP 始终测完。"));
                var retain = Note(L("剔除只影响优选排名，已测样本和尖峰都会保留。全部被剔除时尝试恢复原连接。"));
                retain.Margin = new Thickness(0, 12, 0, 0);
                pages[1].Children.Add(retain);
                var choices = new[]
                {
                    L("连接优选 AP"),
                    L("恢复原连接")
                };
                auto = Combo(choices, 190, L("自动优选完成后"));
                manual = Combo(choices, 190, L("手动对比完成后"));
                Row(2, L("自动优选完成后"), L("开始前仍可更改本轮选择。"), auto);
                Row(2, L("手动对比完成后"), L("只对手动勾选的对比生效。"), manual);
                Number(2, "margin", L("优先保留当前 AP"), L("当前 AP 达标且与最佳评分相差不超过此值时保留。范围 0–500。"), 0, 500, 1, L("分"));
                remember = Toggle(2, L("记住频段与收藏筛选"), L("下次打开或切换 AP 时沿用筛选。不会限制网卡频段。"));
                refreshIntervals = new[]
                {
                    0,
                    7,
                    15,
                    30,
                    60,
                    host.prefs.RefreshSeconds
                }.Distinct().OrderBy(x => x).ToArray();
                refresh = Combo(refreshIntervals.Select(n => n == 0 ? L("关闭") : F("每 {0} 秒", n)), 190, L("自动刷新列表"));
                Row(2, L("自动刷新列表"), L("只读取系统缓存。最小化或打开对话框时暂停。"), refresh);
                var footer = new DockPanel
                {
                    Margin = new Thickness(23, 0, 25, 0)
                };
                save = host.Btn(L("保存设置"), "Blue", () =>
                {
                    var next = Read();
                    if (next == null)
                        return;
                    try
                    {
                        if (!host.preview)
                            next.Save();
                    }
                    catch (Exception e)
                    {
                        error.Text = F("未能保存设置 · {0}", e.Message);
                        return;
                    }

                    Result = next;
                    if (Win.IsVisible)
                        Win.DialogResult = true;
                });
                save.IsDefault = true;
                var cancel = host.Btn(L("取消"), "Base", () =>
                {
                    if (Win.IsVisible)
                        Win.DialogResult = false;
                });
                cancel.IsCancel = true;
                cancel.Margin = new Thickness(0, 0, 10, 0);
                reset = host.Btn(L("恢复默认"), "Ghost", () =>
                {
                    Load(new Preferences());
                    ResetRequested = true;
                    error.Text = L("保存后恢复默认设置，测试记录和收藏会保留。");
                });
                reset.HorizontalAlignment = HorizontalAlignment.Left;
                foreach (var b in new[]
                {
                    save,
                    cancel
                }
                )
                {
                    DockPanel.SetDock(b, Dock.Right);
                    footer.Children.Add(b);
                }

                footer.Children.Add(reset);
                Add(new Border { Background = C("#F8FAFD"), BorderBrush = C("#E0E8F0"), BorderThickness = new Thickness(0, 1, 0, 0), Child = footer }, 4);
                Load(host.prefs);
                Page(0);
            }
        }
    }
}

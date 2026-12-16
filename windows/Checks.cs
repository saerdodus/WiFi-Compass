using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Collections.Generic;
using System.IO;

namespace Compass
{
    // Script switch failures and incorrect associations without opening a real adapter.
    class Sandbox : IRadio
    {
        public string CurrentId = "10:00:00:00:00:01", Alt = "10:00:00:00:00:02", Bad = "10:00:00:00:00:03";
        public int Changes = 0;
        public string Mismatch;
        public string Raw = "dGVzdA==";
        public Link Current()
        {
            return CurrentId == null ? null : new Link
            {
                Bssid = CurrentId,
                Ssid = "test",
                Profile = "test",
                Raw = Raw,
                Channel = CurrentId == Alt ? 40 : 6,
                Band = CurrentId == Alt ? "5 GHz" : "2.4 GHz",
                Rssi = -57
            };
        }

        public List<Ap> Nearby(Link l, bool scan)
        {
            return new[]
            {
                l.Bssid,
                Alt,
                Bad
            }.Distinct().Select(x => new Ap { Bssid = x, Band = x == Alt ? "5 GHz" : "2.4 GHz", Channel = x == Alt ? 40 : 6, Rssi = -56, Connected = x == l.Bssid }).ToList();
        }

        public Link Request(Link orig, string t, CancellationToken token, Action<string> note)
        {
            Changes++;
            if (t == Bad)
            {
                CurrentId = null;
                throw new Exception("test timeout");
            }

            CurrentId = t != null && t == Mismatch ? Bad : t ?? Alt;
            return Current();
        }

        public void Dispose()
        {
        }
    }

    class Checks
    {
        static void Assert(bool yes, string name)
        {
            if (!yes)
                throw new Exception("Assertion failed  " + name);
            Console.WriteLine("PASS   " + name);
        }

        static bool Fails(Action a)
        {
            try
            {
                a();
                return false;
            }
            catch
            {
                return true;
            }
        }

        static Result Samples(Link l, int n, CancellationToken tk)
        {
            var res = new Result
            {
                Ssid = l.Ssid,
                Bssid = l.Bssid,
                Time = Store.Stamp(),
                Band = l.Band,
                Channel = l.Channel,
                Samples = Enumerable.Range(1, n).Select(i => new Sample { Rssi = -61, TcpMs = l.Channel == 40 ? 15 : 150, DnsMs = 22 }).ToList()
            };
            res.Finish();
            return res;
        }

        // Replace both the network probe and persistence layer. These checks are safe
        // on a machine with no Wi-Fi adapter and never modify live measurement history.
        static void Sim()
        {
            var stats = Stats.Summarize(new double?[] { 10, 30, 20, null, 40 });
            Assert(stats.Failed == 1 && stats.P95Ms == 40 && stats.MedianMs == 25, "failed probes are excluded from percentiles");
            Assert(Result.Quality(Stats.Summarize(new double?[] { null, null, 1 })) == null, "insufficient successful samples are ineligible");
            Assert(Wifi.Channel(5935) == 2 && Wifi.Channel(5955) == 1 && Wifi.Channel(2412) == 1 && Wifi.Channel(2484) == 14 && Wifi.Channel(5200) == 40, "2.4 / 5 / 6 GHz channel conversion");
            Assert(BitConverter.ToString(Wifi.Desired("00-11-22-33-44-55")) == "80-01-14-00-01-00-00-00-01-00-00-00-00-11-22-33-44-55-00-00", "NDIS BSSID structure bytes");
            var f = new Sandbox();
            var e = new Engine(f, new Preferences { SettleMs = 0 })
            {
                MockProbe = Samples,
                Save = r =>
                {
                }
            };
            var s = e.Read();
            var l = s.Current;
            var ct = CancellationToken.None;
            Assert(Fails(() => e.Switch(l, "12:00:00:00:00:00", ct)) && f.Changes == 0, "unseen AP rejected before disconnect");
            Assert(e.Switch(l, l.Bssid, ct).Same(l) && f.Changes == 0, "current target no-op");
            f.Raw = "changed";
            Assert(Fails(() => e.Switch(l, f.Alt, ct)) && f.Changes == 0, "different network rejected");
            f.Raw = l.Raw;
            Assert(Fails(() => e.Switch(l, f.Bad, ct)) && l.Same(f.Current()), "failed target restores previous AP");
            f.Mismatch = f.Alt;
            Assert(Fails(() => e.Switch(l, f.Alt, ct)) && l.Same(f.Current()), "wrong BSSID caught and rolled back");
            f.Mismatch = null;
            var result = e.Compare(l, new[] { f.Alt, f.Bad }, 10, false, ct);
            Assert(result.Issues.Count == 1 && result.Suggested == f.Alt && l.Same(f.Current()), "partial group test and return");
            result = e.Compare(l, new[] { f.Alt }, 10, true, ct);
            Assert(result.Actual.Bssid == f.Alt && f.CurrentId == f.Alt, "select measured winner");
            f.CurrentId = l.Bssid;
            e.MockProbe = (x, n, t) =>
            {
                if (x.Bssid == f.Alt)
                    throw new OperationCanceledException();
                return Samples(x, n, t);
            };
            Assert(Fails(() => e.Compare(l, new[] { f.Alt }, 10, true, ct)) && f.CurrentId == l.Bssid, "cancel comparison and roll back");
            Assert(e.Switch(l, null, ct).Bssid == f.Alt, "automatic connection without target");
        }

        // Synthetic data for README screenshots. Use locally administered addresses and
        // a fixed clock so the preview cannot expose the host network or its history.
        static Snapshot Demo(out Data data)
        {
            const string ssid = "Studio Wi-Fi";
            var clock = new DateTimeOffset(new DateTime(2026, 5, 18, 14, 32, 0, DateTimeKind.Local));
            var aps = new List<Ap>();
            data = new Data();
            int[] channels =
            {
                36,
                149,
                6,
                44,
                5,
                11
            };
            int[] signal =
            {
                -48,
                -59,
                -55,
                -64,
                -67,
                -73
            };
            int[] typical =
            {
                28,
                18,
                65,
                35,
                21,
                79
            };
            int[] trace =
            {
                0,
                8,
                4,
                11,
                7,
                3,
                30,
                13,
                6,
                4,
                9,
                15,
                5,
                2,
                14,
                7,
                4,
                18,
                9,
                3
            };
            for (int i = 0; i < channels.Length; i++)
            {
                var ap = new Ap
                {
                    Bssid = "02:43:50:00:01:" + (i + 10),
                    Connected = i == 0,
                    Band = i == 4 ? "6 GHz" : channels[i] < 14 ? "2.4 GHz" : "5 GHz",
                    Channel = channels[i],
                    Rssi = signal[i],
                    Radio = "802.11ax"
                };
                aps.Add(ap);
                if (i == 1)
                    data.Marks[Store.Key(ssid, ap.Bssid)] = new Mark
                    {
                        Favorite = true
                    };
                var result = new Result
                {
                    Ssid = ssid,
                    Bssid = ap.Bssid,
                    Band = ap.Band,
                    Channel = ap.Channel,
                    Time = clock.AddMinutes(-2 * i).ToString("o"),
                    DnsScope = "adapter",
                    PlannedSamples = trace.Length,
                    Samples = trace.Select((delta, j) => new Sample { ElapsedMs = 1000 * j, Rssi = ap.Rssi, DnsMs = 4 + j % 5, TcpMs = i == 0 && j == 11 ? 286 : i == 0 && j == 6 ? 98 : i == 2 && j == 8 ? (double? )null : typical[i] + delta }).ToList()
                };
                result.Finish();
                data.History.Add(result);
            }

            var first = aps[0];
            return new Snapshot
            {
                Captured = clock.ToString("o"),
                AccessPoints = aps,
                Current = new Link
                {
                    Ssid = ssid,
                    Bssid = first.Bssid,
                    Band = first.Band,
                    Channel = first.Channel,
                    Rssi = first.Rssi,
                    Radio = first.Radio,
                    Adapter = "Demo adapter",
                    RxMbps = 866
                }
            };
        }

        static void Save(View v, string name, int width, int height)
        {
            SaveRoot(v.Find<Grid>("Root"), name, width, height);
        }

        static void SaveRoot(Grid root, string name, int width, int height)
        {
            var size = new Size(width, height);
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name + ".png")))
                png.Save(fs);
        }

        [STAThread]
        public static int Main()
        {
            try
            {
                Sim();
                var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings-test.json");
                var p = new Preferences
                {
                    Language = "ja",
                    Samples = 45,
                    ApLimit = 11,
                    MaxPeakMs = 600,
                    MaxP95Ms = 150,
                    RejectFailurePercent = 10,
                    SettleMs = 0,
                    StayMargin = 150
                };
                p.Save(path);
                p.Save(path);
                Assert(Store.Json(p) == Store.Json(Preferences.Load(path)), "settings saved and reloaded with atomic replacement");
                Assert(Fails(() => new Preferences { ApLimit = 21 }.Validate()), "reject invalid AP count");
                var baseline = new Sandbox();
                var link = baseline.Current();
                var fake = new Engine(baseline, p)
                {
                    MockProbe = Samples,
                    Save = r =>
                    {
                    }
                };
                var c = fake.Compare(link, new[] { baseline.Alt }, 20, true, CancellationToken.None);
                Assert(c.Suggested == link.Bssid && c.Actual.Same(link), "adjustable keep margin");
                fake.Options.MaxP95Ms = 10;
                c = fake.Compare(link, new[] { baseline.Alt }, 20, true, CancellationToken.None);
                Assert(c.Suggested == null && c.Actual.Same(link) && c.Results.All(r => r.ExcludedBy.Contains("p95")), "all candidates excluded and original restored");
                var sample = Samples(link, 20, CancellationToken.None);
                sample.PlannedSamples = 20;
                sample.Samples[0].TcpMs = 900;
                sample.Finish(p);
                Assert(sample.Tcp.P95Ms == 150 && sample.Tcp.MaxMs == 900 && sample.ExcludedBy.SequenceEqual(new[] { "peak" }) && sample.CannotQualify(p), "single peak retained when P95 equals limit");
                sample.Samples[0].TcpMs = null;
                sample.Finish(p);
                Assert(sample.ScoreMs.HasValue && !sample.CannotQualify(p), "below failure threshold");
                sample.Samples[1].TcpMs = null;
                sample.Finish(p);
                Assert(!sample.ScoreMs.HasValue && sample.CannotQualify(p), "failure threshold inclusive");
                var pool = Enumerable.Range(0, 23).Select(i => new Ap { Bssid = i.ToString(), Connected = i == 0, Rssi = i == 0 ? -90 : -50 - i, Band = "5 GHz", Channel = 40 }).ToList();
                Assert(Engine.Candidates(pool, 20, -76).Count == 20 && Engine.Candidates(pool, 20, -52).Count == 3, "20 APs and weak original always included");
                var app = new Application();
                var v = new View(true);
                {
                    Data d;
                    var s = Demo(out d);
                    Store.Annotate(s, d);
                    v.ShowSnapshot(s, d);
                    Save(v, "main", 1136, 772);
                    var list = v.Find<StackPanel>("Rows");
                    Assert(list.Children.Count == s.AccessPoints.Count, "all visible APs rendered");
                    if (list.Children.Count > 1)
                    {
                        var second = (Grid)((Border)list.Children[1]).Child;
                        var choice = (CheckBox)second.Children[0];
                        choice.IsChecked = true;
                        choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert(v.Find<Button>("Optimize").Content.ToString().Contains("(2)"), "select candidate with current baseline");
                        choice.IsChecked = false;
                        choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }

                    var firstFilter = (Button)v.Find<StackPanel>("Filters").Children[1];
                    firstFilter.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert(list.Children.Count == s.AccessPoints.Count(x => x.Band == "2.4 GHz"), "band filter");
                    ((Button)v.Find<StackPanel>("Filters").Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Save(v, "compact", 940, 598);
                    v.Find<Button>("HistoryTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Save(v, "history", 1136, 772);
                    Assert(v.Find<StackPanel>("Rows").Children.Count == d.History.Count(r => r.Ssid == s.Current.Ssid), "history only for this SSID");
                    v.Find<Button>("NearbyTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    foreach (var code in new[]
                    {
                        "zh-CN",
                        "en",
                        "ja"
                    }
                    )
                    {
                        var panel = new View.OptionsPanel(v);
                        panel.Input("aps").Text = "42";
                        Assert(panel.Read() == null, "invalid settings prevented");
                        panel.Input("aps").Text = "9";
                        panel.lang.SelectedIndex = Array.IndexOf(new[] { "zh-CN", "en", "ja" }, code);
                        panel.save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        v.CommitSettings(panel.Result, false);
                        Assert(v.Find<Button>("HistoryTab").Content.ToString() == (code == "en" ? "History" : code == "ja" ? "測定履歴" : "测试记录") && panel.Result.ApLimit == 9, "live language and settings update " + code);
                        v.Find<TextBlock>("Updated").Text = Tr.L("更新于  ") + "14:32:00";
                        v.Find<Button>("NearbyTab").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Save(v, "windows-" + code, 1136, 808);
                        var menu = new View.OptionsPanel(v);
                        for (int j = 0; j < 3; j++)
                        {
                            menu.Page(j);
                            SaveRoot(menu.Root, "options-" + code + "-" + j, 704, 615);
                        }

                        menu.reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert(Store.Json(menu.Read()) == Store.Json(new Preferences()), "reset to Chinese defaults");
                    }

                    Assert(d.History.Count == 6 && s.Current.Bssid == "02:43:50:00:01:10", "preview uses only the offline fixture");
                }

                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
        }
    }
}

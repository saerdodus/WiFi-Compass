using System;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Text;
using System.Web.Script.Serialization;
using System.Collections.Generic;
using System.Globalization;

namespace Compass
{
    // One schema is shared by the GUI, CLI and saved JSON. All fields are scalars
    // or immutable strings, so a shallow copy is sufficient for a per-run snapshot.
    public sealed class Preferences
    {
        public const int MaxAps = 20;
        public string Language { get; set; } = "zh-CN";
        public int ApLimit { get; set; } = 3;
        public int Samples { get; set; } = 20;
        public int MinRssi { get; set; } = -76;
        public int RejectFailurePercent { get; set; } = 50;
        public int MaxP95Ms { get; set; }
        public int MaxPeakMs { get; set; }
        public int SettleMs { get; set; } = 1200;
        public int StayMargin { get; set; } = 5;
        public int RefreshSeconds { get; set; } = 7;
        public bool KeepBestAuto { get; set; } = true;
        public bool KeepBestManual { get; set; }
        public bool EarlyExit { get; set; }
        public bool RememberFilters { get; set; }
        public string Band { get; set; } = "";
        public bool FavoritesOnly { get; set; }

        public Preferences Copy() => (Preferences)MemberwiseClone();
        public void Validate()
        {
            if (!new[]
            {
                "zh-CN",
                "en",
                "ja"
            }.Contains(Language) || !new[]
            {
                "",
                "2.4 GHz",
                "5 GHz",
                "6 GHz"
            }.Contains(Band))
                throw new ArgumentException(Tr.L("语言或频段选项无效。"));
            Check(ApLimit, 2, MaxAps, "ApLimit");
            Check(Samples, 3, 180, "Samples");
            Check(MinRssi, -100, -30, "MinRssi");
            Check(RejectFailurePercent, 1, 100, "RejectFailurePercent");
            Check(MaxP95Ms, 0, 1500, "MaxP95Ms");
            Check(MaxPeakMs, 0, 1500, "MaxPeakMs");
            Check(SettleMs, 0, 15000, "SettleMs");
            Check(StayMargin, 0, 500, "StayMargin");
            if (RefreshSeconds != 0)
                Check(RefreshSeconds, 5, 300, "RefreshSeconds");
        }

        static void Check(int n, int lo, int hi, string name)
        {
            if (n < lo || n > hi)
                throw new ArgumentOutOfRangeException(name, name + "   " + lo + " … " + hi);
        }

        public static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WiFiCompass", "settings.json");
        internal static bool LoadWarning;
        // Keep malformed settings on disk for inspection. The UI can surface LoadWarning
        // while the current run falls back to validated defaults.
        public static Preferences Load(string path = null)
        {
            path = path ?? FilePath;
            LoadWarning = false;
            if (!File.Exists(path))
                return new Preferences();
            try
            {
                var p = new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(path, Encoding.UTF8));
                p.Validate();
                return p;
            }
            catch (Exception)
            {
                LoadWarning = true;
                return new Preferences();
            }
        }

        // Write next to the destination and replace it only after serialization finishes.
        // The mutex also protects the temporary file name from concurrent writers.
        public void Save(string path = null)
        {
            Validate();
            path = path ?? FilePath;
            using (var m = new Mutex(false, "Local\\WiFiCompass.Settings.1"))
            {
                try
                {
                    if (!m.WaitOne(2500))
                        throw new IOException(Tr.L("设置正忙，请稍后再试。"));
                }
                catch (AbandonedMutexException)
                {
                }

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var temp = path + ".new";
                    File.WriteAllText(temp, Store.Json(this), new UTF8Encoding(false));
                    if (File.Exists(path))
                        File.Replace(temp, path, null);
                    else
                        File.Move(temp, path);
                    LoadWarning = false;
                }
                finally
                {
                    m.ReleaseMutex();
                }
            }
        }
    }

    public static class Tr
    {
        public static string Language = "zh-CN";
        static readonly Dictionary<string, string[]> Table = ReadTable();
        // The first TSV column is both the Chinese text and the exact lookup key.
        // Preserve spaces and escaped line breaks used when composing status messages.
        static Dictionary<string, string[]> ReadTable()
        {
            var table = new Dictionary<string, string[]>(StringComparer.Ordinal);
            using (var f = Assembly.GetExecutingAssembly().GetManifestResourceStream("i18n.tsv"))
            using (var r = new StreamReader(f, Encoding.UTF8))
            {
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    var row = line.Replace("\\n", "\n").Split('\t');
                    if (row.Length == 3)
                        table.Add(row[0], row);
                }
            }

            return table;
        }

        public static string L(string text)
        {
            string[] row;
            if (text == null || Language == "zh-CN" || !Table.TryGetValue(text, out row))
                return text;
            return row[Language == "ja" ? 2 : 1];
        }

        public static string F(string text, params object[] args) => string.Format(CultureInfo.InvariantCulture, L(text), args);
        public static string Reason(Result r)
        {
            var parts = new List<string>();
            if (r.ExcludedBy == null)
                return "";
            foreach (var key in r.ExcludedBy)
                switch (key)
                {
                    case "failure":
                        parts.Add(L("失败率达到阈值"));
                        break;
                    case "p95":
                        parts.Add(L("P95 超限"));
                        break;
                    case "peak":
                        parts.Add(L("峰值超限"));
                        break;
                }

            if (r.StoppedEarly)
                parts.Add(F("已提前结束（{0}/{1}）", r.Tcp.Sent, r.PlannedSamples));
            return string.Join(" · ", parts);
        }
    }
}

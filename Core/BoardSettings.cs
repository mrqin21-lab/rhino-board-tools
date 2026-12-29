using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace BoardTools.Core
{
    /// <summary>
    /// 板材工具箱持久化设置（保存在 %APPDATA%\BoardTools\settings.json，macOS 为 ~/.config/BoardTools/settings.json）
    /// </summary>
    public sealed class BoardSettings
    {
        public bool CopyOriginal { get; set; }
        public bool IsolateDuringPick { get; set; }
        public bool AutoTopMark { get; set; }
        public double Gap { get; set; }
        public int PerRow { get; set; }
        public bool AutoDirectMode { get; set; }
        public bool ClearOldDimSize { get; set; }

        public BoardSettings()
        {
            CopyOriginal = true;
            IsolateDuringPick = true;
            AutoTopMark = true;
            Gap = 100.0;
            PerRow = 0;
            AutoDirectMode = true;
            ClearOldDimSize = false;
        }

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static string GetSettingsPath()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(Path.Combine(appData, "BoardTools"), "settings.json");
        }

        public static BoardSettings Load()
        {
            string path = GetSettingsPath();
            if (!File.Exists(path))
            {
                return new BoardSettings();
            }
            try
            {
                string json = File.ReadAllText(path, Utf8NoBom);
                return Deserialize(json);
            }
            catch
            {
                return new BoardSettings();
            }
        }

        public static void Save(BoardSettings settings)
        {
            if (settings == null) settings = new BoardSettings();
            string path = GetSettingsPath();
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tmp = path + ".tmp";
            File.WriteAllText(tmp, Serialize(settings), Utf8NoBom);
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(tmp, path, null, true);
                }
                catch
                {
                    File.Copy(tmp, path, true);
                    File.Delete(tmp);
                }
            }
            else
            {
                File.Move(tmp, path);
            }
        }

        public static string Serialize(BoardSettings s)
        {
            if (s == null) s = new BoardSettings();
            StringBuilder sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append("  \"copyOriginal\": ").Append(s.CopyOriginal ? "true" : "false").Append(",\n");
            sb.Append("  \"isolateDuringPick\": ").Append(s.IsolateDuringPick ? "true" : "false").Append(",\n");
            sb.Append("  \"autoTopMark\": ").Append(s.AutoTopMark ? "true" : "false").Append(",\n");
            sb.Append("  \"gap\": ").Append(s.Gap.ToString("0.###", CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("  \"perRow\": ").Append(s.PerRow.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("  \"autoDirectMode\": ").Append(s.AutoDirectMode ? "true" : "false").Append(",\n");
            sb.Append("  \"clearOldDimSize\": ").Append(s.ClearOldDimSize ? "true" : "false").Append("\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        public static BoardSettings Deserialize(string json)
        {
            BoardSettings s = new BoardSettings();
            if (string.IsNullOrWhiteSpace(json))
            {
                return s;
            }

            s.CopyOriginal = ReadBool(json, "copyOriginal", s.CopyOriginal);
            s.IsolateDuringPick = ReadBool(json, "isolateDuringPick", s.IsolateDuringPick);
            s.AutoTopMark = ReadBool(json, "autoTopMark", s.AutoTopMark);
            s.Gap = Math.Max(0.0, ReadDouble(json, "gap", s.Gap));
            s.PerRow = Math.Max(0, ReadInt(json, "perRow", s.PerRow));
            s.AutoDirectMode = ReadBool(json, "autoDirectMode", s.AutoDirectMode);
            s.ClearOldDimSize = ReadBool(json, "clearOldDimSize", s.ClearOldDimSize);
            return s;
        }

        private static string ExtractRawValue(string json, string key)
        {
            string pattern = "\"" + key + "\"";
            int idx = json.IndexOf(pattern, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            int colon = json.IndexOf(':', idx + pattern.Length);
            if (colon < 0) return null;
            int start = colon + 1;
            while (start < json.Length && char.IsWhiteSpace(json[start])) start++;
            int end = start;
            while (end < json.Length && json[end] != ',' && json[end] != '}' && json[end] != '\r' && json[end] != '\n')
            {
                end++;
            }
            if (end <= start) return null;
            return json.Substring(start, end - start).Trim().Trim('"');
        }

        private static bool ReadBool(string json, string key, bool fallback)
        {
            string raw = ExtractRawValue(json, key);
            if (string.IsNullOrEmpty(raw)) return fallback;
            bool val;
            if (bool.TryParse(raw, out val)) return val;
            return fallback;
        }

        private static double ReadDouble(string json, string key, double fallback)
        {
            string raw = ExtractRawValue(json, key);
            if (string.IsNullOrEmpty(raw)) return fallback;
            double val;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out val)) return val;
            return fallback;
        }

        private static int ReadInt(string json, string key, int fallback)
        {
            string raw = ExtractRawValue(json, key);
            if (string.IsNullOrEmpty(raw)) return fallback;
            int val;
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out val)) return val;
            return fallback;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace BoardTools.Core
{
    /// <summary>
    /// 单个面板工具按钮的个性化配置（自定义显示名、快捷键别名、隐藏状态）
    /// </summary>
    public sealed class ToolPref
    {
        public string CommandName { get; set; }
        public string CustomName { get; set; }
        public string Alias { get; set; }
        public bool Hidden { get; set; }

        public ToolPref()
        {
            CommandName = "";
            CustomName = "";
            Alias = "";
            Hidden = false;
        }
    }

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
        public bool FlattenAlignToSourceZ { get; set; }
        /// <summary>
        /// 放平排版行内对齐方式：0=底边齐平（默认），1=居中对齐，2=顶边齐平
        /// </summary>
        public int FlattenRowAlignMode { get; set; }
        public List<string> ToolOrder { get; set; }
        public List<ToolPref> ToolPrefs { get; set; }

        public BoardSettings()
        {
            CopyOriginal = true;
            IsolateDuringPick = true;
            AutoTopMark = true;
            Gap = 100.0;
            PerRow = 0;
            AutoDirectMode = true;
            ClearOldDimSize = false;
            FlattenAlignToSourceZ = true;
            FlattenRowAlignMode = 0;
            ToolOrder = new List<string>();
            ToolPrefs = new List<ToolPref>();
        }

        public ToolPref GetPref(string commandName)
        {
            if (string.IsNullOrEmpty(commandName) || ToolPrefs == null)
            {
                return null;
            }
            for (int i = 0; i < ToolPrefs.Count; i++)
            {
                ToolPref p = ToolPrefs[i];
                if (p != null && string.Equals(p.CommandName, commandName, StringComparison.OrdinalIgnoreCase))
                {
                    return p;
                }
            }
            return null;
        }

        public ToolPref EnsurePref(string commandName)
        {
            if (ToolPrefs == null)
            {
                ToolPrefs = new List<ToolPref>();
            }
            ToolPref existing = GetPref(commandName);
            if (existing != null)
            {
                return existing;
            }
            ToolPref created = new ToolPref();
            created.CommandName = commandName;
            ToolPrefs.Add(created);
            return created;
        }

        public void SetPref(ToolPref pref)
        {
            if (pref == null || string.IsNullOrEmpty(pref.CommandName))
            {
                return;
            }
            if (ToolPrefs == null)
            {
                ToolPrefs = new List<ToolPref>();
            }
            for (int i = 0; i < ToolPrefs.Count; i++)
            {
                if (ToolPrefs[i] != null && string.Equals(ToolPrefs[i].CommandName, pref.CommandName, StringComparison.OrdinalIgnoreCase))
                {
                    ToolPrefs[i] = pref;
                    return;
                }
            }
            ToolPrefs.Add(pref);
        }

        public string GetDisplayName(ToolButtonDef def)
        {
            if (def == null) return "";
            ToolPref p = GetPref(def.CommandName);
            if (p != null && !string.IsNullOrWhiteSpace(p.CustomName))
            {
                return p.CustomName.Trim();
            }
            return def.Name;
        }

        public List<ToolButtonDef> GetOrderedTools(bool includeHidden)
        {
            Dictionary<string, ToolButtonDef> byCmd = new Dictionary<string, ToolButtonDef>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < QuickCmdSyncHelper.AllTools.Length; i++)
            {
                ToolButtonDef t = QuickCmdSyncHelper.AllTools[i];
                byCmd[t.CommandName] = t;
            }

            List<ToolButtonDef> ordered = new List<ToolButtonDef>();
            HashSet<string> added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (ToolOrder != null)
            {
                for (int i = 0; i < ToolOrder.Count; i++)
                {
                    string cmd = ToolOrder[i];
                    if (string.IsNullOrWhiteSpace(cmd)) continue;
                    ToolButtonDef def;
                    if (byCmd.TryGetValue(cmd.Trim(), out def) && added.Add(def.CommandName))
                    {
                        ordered.Add(def);
                    }
                }
            }

            for (int i = 0; i < QuickCmdSyncHelper.AllTools.Length; i++)
            {
                ToolButtonDef def = QuickCmdSyncHelper.AllTools[i];
                if (added.Add(def.CommandName))
                {
                    ordered.Add(def);
                }
            }

            if (includeHidden)
            {
                return ordered;
            }

            List<ToolButtonDef> visible = new List<ToolButtonDef>();
            for (int i = 0; i < ordered.Count; i++)
            {
                ToolPref p = GetPref(ordered[i].CommandName);
                if (p == null || !p.Hidden)
                {
                    visible.Add(ordered[i]);
                }
            }
            return visible;
        }

        public void ResetLayoutAndVisibility()
        {
            if (ToolOrder == null)
            {
                ToolOrder = new List<string>();
            }
            else
            {
                ToolOrder.Clear();
            }
            if (ToolPrefs != null)
            {
                for (int i = 0; i < ToolPrefs.Count; i++)
                {
                    if (ToolPrefs[i] != null)
                    {
                        ToolPrefs[i].Hidden = false;
                    }
                }
            }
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
            sb.Append("  \"clearOldDimSize\": ").Append(s.ClearOldDimSize ? "true" : "false").Append(",\n");
            sb.Append("  \"flattenAlignToSourceZ\": ").Append(s.FlattenAlignToSourceZ ? "true" : "false").Append(",\n");
            sb.Append("  \"flattenRowAlignMode\": ").Append(ClampRowAlignMode(s.FlattenRowAlignMode).ToString(CultureInfo.InvariantCulture)).Append(",\n");

            sb.Append("  \"toolOrder\": [");
            if (s.ToolOrder != null && s.ToolOrder.Count > 0)
            {
                for (int i = 0; i < s.ToolOrder.Count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    sb.Append(EscapeString(s.ToolOrder[i]));
                }
            }
            sb.Append("],\n");

            sb.Append("  \"toolPrefs\": [");
            if (s.ToolPrefs != null && s.ToolPrefs.Count > 0)
            {
                sb.Append("\n");
                for (int i = 0; i < s.ToolPrefs.Count; i++)
                {
                    ToolPref p = s.ToolPrefs[i];
                    if (p == null) continue;
                    sb.Append("    {\n");
                    sb.Append("      \"commandName\": ").Append(EscapeString(p.CommandName)).Append(",\n");
                    sb.Append("      \"customName\": ").Append(EscapeString(p.CustomName)).Append(",\n");
                    sb.Append("      \"alias\": ").Append(EscapeString(p.Alias)).Append(",\n");
                    sb.Append("      \"hidden\": ").Append(p.Hidden ? "true" : "false").Append("\n");
                    sb.Append("    }");
                    if (i < s.ToolPrefs.Count - 1) sb.Append(",");
                    sb.Append("\n");
                }
                sb.Append("  ]");
            }
            else
            {
                sb.Append("]");
            }

            sb.Append("\n}\n");
            return sb.ToString();
        }

        public static BoardSettings Deserialize(string json)
        {
            BoardSettings s = new BoardSettings();
            if (string.IsNullOrWhiteSpace(json))
            {
                return s;
            }
            if (json.Length > 0 && json[0] == '\uFEFF')
            {
                json = json.Substring(1);
            }

            Dictionary<string, object> root;
            try
            {
                JsonParser parser = new JsonParser(json);
                root = parser.ParseValue() as Dictionary<string, object>;
            }
            catch
            {
                return s;
            }
            if (root == null)
            {
                return s;
            }

            s.CopyOriginal = GetBool(root, "copyOriginal", s.CopyOriginal);
            s.IsolateDuringPick = GetBool(root, "isolateDuringPick", s.IsolateDuringPick);
            s.AutoTopMark = GetBool(root, "autoTopMark", s.AutoTopMark);
            s.Gap = Math.Max(0.0, GetDouble(root, "gap", s.Gap));
            s.PerRow = Math.Max(0, GetInt(root, "perRow", s.PerRow));
            s.AutoDirectMode = GetBool(root, "autoDirectMode", s.AutoDirectMode);
            s.ClearOldDimSize = GetBool(root, "clearOldDimSize", s.ClearOldDimSize);
            s.FlattenAlignToSourceZ = GetBool(root, "flattenAlignToSourceZ", s.FlattenAlignToSourceZ);
            s.FlattenRowAlignMode = ClampRowAlignMode(GetInt(root, "flattenRowAlignMode", s.FlattenRowAlignMode));

            s.ToolOrder = new List<string>();
            object orderObj;
            if (root.TryGetValue("toolOrder", out orderObj) && orderObj is List<object>)
            {
                List<object> arr = (List<object>)orderObj;
                for (int i = 0; i < arr.Count; i++)
                {
                    string cmd = arr[i] as string;
                    if (!string.IsNullOrWhiteSpace(cmd))
                    {
                        s.ToolOrder.Add(cmd.Trim());
                    }
                }
            }

            s.ToolPrefs = new List<ToolPref>();
            object prefsObj;
            if (root.TryGetValue("toolPrefs", out prefsObj) && prefsObj is List<object>)
            {
                List<object> arr = (List<object>)prefsObj;
                for (int i = 0; i < arr.Count; i++)
                {
                    Dictionary<string, object> map = arr[i] as Dictionary<string, object>;
                    if (map == null) continue;
                    string cmdName = GetString(map, "commandName", "");
                    if (string.IsNullOrWhiteSpace(cmdName)) continue;

                    ToolPref pref = new ToolPref();
                    pref.CommandName = cmdName.Trim();
                    pref.CustomName = GetString(map, "customName", "");
                    pref.Alias = GetString(map, "alias", "");
                    pref.Hidden = GetBool(map, "hidden", false);
                    s.ToolPrefs.Add(pref);
                }
            }

            return s;
        }

        private static int ClampRowAlignMode(int mode)
        {
            if (mode < 0) return 0;
            if (mode > 2) return 2;
            return mode;
        }

        private static string EscapeString(string value)
        {
            if (value == null) return "\"\"";
            StringBuilder sb = new StringBuilder(value.Length + 2);
            sb.Append('"');
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }

        private static string GetString(Dictionary<string, object> d, string k, string def)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return def;
            string s = v as string;
            return s != null ? s : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        private static bool GetBool(Dictionary<string, object> d, string k, bool def)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return def;
            if (v is bool) return (bool)v;
            string s = v as string;
            bool b;
            if (s != null && bool.TryParse(s, out b)) return b;
            return def;
        }

        private static double GetDouble(Dictionary<string, object> d, string k, double def)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return def;
            if (v is double) return (double)v;
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            string s = v as string;
            double parsed;
            if (s != null && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) return parsed;
            return def;
        }

        private static int GetInt(Dictionary<string, object> d, string k, int def)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return def;
            if (v is double) return (int)Math.Round((double)v);
            if (v is int) return (int)v;
            if (v is long) return (int)(long)v;
            string s = v as string;
            int parsed;
            if (s != null && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) return parsed;
            return def;
        }

        private sealed class JsonParser
        {
            private readonly string _text;
            private int _pos;

            public JsonParser(string text)
            {
                _text = text;
                _pos = 0;
            }

            private void SkipWs()
            {
                while (_pos < _text.Length)
                {
                    char c = _text[_pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') _pos++;
                    else break;
                }
            }

            public object ParseValue()
            {
                SkipWs();
                if (_pos >= _text.Length) throw new FormatException("Unexpected end");
                char c = _text[_pos];
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (c == 't') return ParseLiteral("true", true);
                if (c == 'f') return ParseLiteral("false", false);
                if (c == 'n') return ParseLiteral("null", null);
                return ParseNumber();
            }

            private Dictionary<string, object> ParseObject()
            {
                Dictionary<string, object> obj = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                _pos++;
                SkipWs();
                if (_pos < _text.Length && _text[_pos] == '}') { _pos++; return obj; }

                while (true)
                {
                    SkipWs();
                    string key = ParseString();
                    SkipWs();
                    if (_pos >= _text.Length || _text[_pos] != ':') throw new FormatException("Expected ':'");
                    _pos++;
                    obj[key] = ParseValue();
                    SkipWs();
                    if (_pos < _text.Length && _text[_pos] == ',') { _pos++; continue; }
                    if (_pos < _text.Length && _text[_pos] == '}') { _pos++; return obj; }
                    throw new FormatException("Expected ',' or '}'");
                }
            }

            private List<object> ParseArray()
            {
                List<object> list = new List<object>();
                _pos++;
                SkipWs();
                if (_pos < _text.Length && _text[_pos] == ']') { _pos++; return list; }

                while (true)
                {
                    list.Add(ParseValue());
                    SkipWs();
                    if (_pos < _text.Length && _text[_pos] == ',') { _pos++; continue; }
                    if (_pos < _text.Length && _text[_pos] == ']') { _pos++; return list; }
                    throw new FormatException("Expected ',' or ']'");
                }
            }

            private string ParseString()
            {
                if (_pos >= _text.Length || _text[_pos] != '"') throw new FormatException("Expected '\"'");
                _pos++;
                StringBuilder sb = new StringBuilder();
                while (_pos < _text.Length)
                {
                    char c = _text[_pos++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\')
                    {
                        if (_pos >= _text.Length) throw new FormatException("Bad escape");
                        char e = _text[_pos++];
                        switch (e)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                string hex = _text.Substring(_pos, 4);
                                sb.Append((char)int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                                _pos += 4;
                                break;
                            default:
                                sb.Append(e);
                                break;
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                throw new FormatException("Unterminated string");
            }

            private object ParseLiteral(string lit, object val)
            {
                if (string.CompareOrdinal(_text, _pos, lit, 0, lit.Length) != 0) throw new FormatException("Bad literal");
                _pos += lit.Length;
                return val;
            }

            private double ParseNumber()
            {
                int start = _pos;
                while (_pos < _text.Length)
                {
                    char c = _text[_pos];
                    if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E') _pos++;
                    else break;
                }
                string s = _text.Substring(start, _pos - start);
                return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
        }
    }
}

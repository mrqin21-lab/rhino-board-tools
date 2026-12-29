using System;
using System.Collections.Generic;
using Rhino.ApplicationSettings;

namespace BoardTools.Core
{
    /// <summary>
    /// Rhino 命令别名双向同步辅助（所有底层调用均包在 try/catch 内以便在 Rhino 进程外运行单元测试）
    /// </summary>
    public static class BoardAliasHelper
    {
        public static Dictionary<string, string> GetAllAliases()
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                Dictionary<string, string> raw = CommandAliasList.ToDictionary();
                if (raw != null)
                {
                    foreach (KeyValuePair<string, string> kv in raw)
                    {
                        if (!string.IsNullOrWhiteSpace(kv.Key))
                        {
                            result[kv.Key.Trim()] = kv.Value == null ? "" : kv.Value;
                        }
                    }
                }
            }
            catch
            {
            }
            return result;
        }

        public static bool TryGetMacro(string alias, out string macro)
        {
            macro = "";
            if (string.IsNullOrWhiteSpace(alias))
            {
                return false;
            }
            try
            {
                string key = alias.Trim();
                if (!CommandAliasList.IsAlias(key))
                {
                    return false;
                }
                string m = CommandAliasList.GetMacro(key);
                macro = m == null ? "" : m;
                return true;
            }
            catch
            {
                return false;
            }
        }

        public static bool SetAlias(string alias, string macro)
        {
            if (string.IsNullOrWhiteSpace(alias))
            {
                return false;
            }
            try
            {
                string key = alias.Trim();
                string val = macro == null ? "" : macro.Trim();
                if (CommandAliasList.IsAlias(key))
                {
                    return CommandAliasList.SetMacro(key, val);
                }
                return CommandAliasList.Add(key, val);
            }
            catch
            {
                return false;
            }
        }

        public static bool DeleteAlias(string alias)
        {
            if (string.IsNullOrWhiteSpace(alias))
            {
                return false;
            }
            try
            {
                string key = alias.Trim();
                if (!CommandAliasList.IsAlias(key))
                {
                    return false;
                }
                return CommandAliasList.Delete(key);
            }
            catch
            {
                return false;
            }
        }

        public static string NormalizeCommandToken(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return "";
            }
            string s = raw.Trim();
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c) || c == '!' || c == '\'' || c == '-' || c == '_')
                {
                    i++;
                }
                else
                {
                    break;
                }
            }
            s = s.Substring(i).Trim();
            return s.ToLowerInvariant();
        }

        public static string FindAliasForCommand(string commandName)
        {
            string target = NormalizeCommandToken(commandName);
            if (string.IsNullOrEmpty(target))
            {
                return "";
            }

            Dictionary<string, string> all = GetAllAliases();
            string best = "";
            foreach (KeyValuePair<string, string> kv in all)
            {
                string norm = NormalizeCommandToken(kv.Value);
                if (string.Equals(norm, target, StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(best) || kv.Key.Length < best.Length)
                    {
                        best = kv.Key;
                    }
                }
            }
            return best;
        }
    }
}

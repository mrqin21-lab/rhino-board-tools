using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BoardTools.Core
{
    public sealed class ToolButtonDef
    {
        public string Name;
        public string CommandName;
        public string ColorKey;
        public string Description;

        public ToolButtonDef(string name, string commandName, string colorKey, string description)
        {
            Name = name;
            CommandName = commandName;
            ColorKey = colorKey;
            Description = description;
        }
    }

    /// <summary>
    /// 一键将板材工具箱的 11 个原生命令同步到「常用命令」插件（RhinoQuickCmd）配置中
    /// </summary>
    public static class QuickCmdSyncHelper
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        public static readonly ToolButtonDef[] AllTools = new ToolButtonDef[]
        {
            new ToolButtonDef("拆块留板缝", "BT_SplitGap", "Orange", "按高度拆块并留板缝（游标累加、弧面精准包围盒、U/C形不丢块）"),
            new ToolButtonDef("一键分割", "BT_SmartSplit", "Orange", "沿路径线相对垂直零缝切割（固定块数/定尺寸、实时预览、自动防穿切）"),
            new ToolButtonDef("模型修复", "BT_ModelRepair", "Red", "草图/脏网格一键洗白修复、合并共面、破口标红体检与 Rhino 8 重包救场"),
            new ToolButtonDef("强力封口", "BT_ForceCap", "Red", "实体/网格高精度平面三角化封洞，支持单层浮雕选背板或输厚度一键封底成实体"),
            new ToolButtonDef("编号管理", "BT_NameManager", "Blue", "点选编号/批量排序编号/显示编号/开关标注/精准清除"),
            new ToolButtonDef("自动放平", "BT_FlattenAuto", "Green", "一键全自动或逐块点面放平（临时孤立、平度体检、单块微调）"),
            new ToolButtonDef("手动放平", "BT_FlattenManual", "Green", "防误捕捉三点放平（临时孤立、表面锁死、实时蓝面预览、歪斜报警）"),
            new ToolButtonDef("一键旋转", "BT_Rotate180", "Teal", "绕各自板材中心翻转 180°，自动带走关联编号和“顶”标记"),
            new ToolButtonDef("厚度编号", "BT_SolidNumber", "Blue", "根据名称批量生成立体厚度编号（独立图层、高速无闪烁）"),
            new ToolButtonDef("编号查询", "BT_NameQuery", "Blue", "轻量实时搜索窗，优先按 Name 查，支持图面点选反查"),
            new ToolButtonDef("三围标注", "BT_DimSize", "Purple", "批量在物体下方标注 X/Y/Z 三围尺寸（尺寸标注图层）"),
            new ToolButtonDef("下料单截面", "BT_CutListSection", "Purple", "批量提取左右垂直端面轮廓并按编号排版标注宽高"),
            new ToolButtonDef("单面截面", "BT_SingleSection", "Purple", "免 Ctrl+Shift 直选单个平面端面提取放平轮廓与炸开文字")
        };

        public static string SyncToQuickCmd(out string message)
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string cfgPath = Path.Combine(Path.Combine(appData, "RhinoQuickCmd"), "commands.json");

            if (!File.Exists(cfgPath))
            {
                message = "未检测到「常用命令」配置文件（请先在 Rhino 里打开一次「常用命令」面板生成配置）。";
                return cfgPath;
            }

            try
            {
                string raw = File.ReadAllText(cfgPath, Utf8NoBom);
                // 自动备份
                string backup = cfgPath + ".bak." + DateTime.Now.ToString("yyyyMMddHHmmss");
                File.Copy(cfgPath, backup, true);

                // 先把旧桌面脚本路径升级成新的原生命令（防止重复）
                int upgraded = 0;
                if (raw.IndexOf("放平脚本.py", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    raw = ReplaceMacroByKeyword(raw, "放平脚本.py", "! _BT_FlattenManual", out upgraded);
                }
                int up2 = 0;
                if (raw.IndexOf("自动编号.py", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    raw = ReplaceMacroByKeyword(raw, "自动编号.py", "! _BT_SolidNumber", out up2);
                    upgraded += up2;
                }

                // 收集尚未存在于 commands.json 的 BT_* 命令
                List<ToolButtonDef> toAppend = new List<ToolButtonDef>();
                for (int i = 0; i < AllTools.Length; i++)
                {
                    if (raw.IndexOf(AllTools[i].CommandName, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        toAppend.Add(AllTools[i]);
                    }
                }

                if (toAppend.Count > 0)
                {
                    int closeArrayIdx = raw.LastIndexOf(']');
                    if (closeArrayIdx < 0)
                    {
                        message = "commands.json 格式异常，未修改（已保留原文件）。";
                        return cfgPath;
                    }

                    StringBuilder insertSb = new StringBuilder();
                    // 判断数组是否已有元素
                    string before = raw.Substring(0, closeArrayIdx).TrimEnd();
                    bool hasExisting = !before.EndsWith("[");
                    if (hasExisting)
                    {
                        insertSb.Append(",\n");
                    }
                    else
                    {
                        insertSb.Append("\n");
                    }

                    // 插入一条分隔线方便视觉区分
                    insertSb.Append(BuildSeparatorJson()).Append(",\n");

                    for (int i = 0; i < toAppend.Count; i++)
                    {
                        ToolButtonDef t = toAppend[i];
                        insertSb.Append(BuildCommandJson(t.Name, "! _" + t.CommandName, t.ColorKey));
                        if (i < toAppend.Count - 1)
                        {
                            insertSb.Append(",");
                        }
                        insertSb.Append("\n");
                    }
                    insertSb.Append("  ");

                    raw = raw.Substring(0, closeArrayIdx).TrimEnd() + insertSb.ToString() + raw.Substring(closeArrayIdx);
                }

                string tmp = cfgPath + ".tmp";
                File.WriteAllText(tmp, raw, Utf8NoBom);
                File.Replace(tmp, cfgPath, null, true);

                message = "同步成功！新增 " + toAppend.Count + " 个板材工具命令，升级 " + upgraded + " 条旧桌面脚本。\n\n请重新打开「常用命令」面板（或重启 Rhino）查看最新列表。";
                return cfgPath;
            }
            catch (Exception ex)
            {
                message = "同步失败：" + ex.Message;
                return cfgPath;
            }
        }

        private static string ReplaceMacroByKeyword(string json, string keyword, string newMacro, out int replacedCount)
        {
            replacedCount = 0;
            int searchPos = 0;
            while (true)
            {
                int keyIdx = json.IndexOf(keyword, searchPos, StringComparison.OrdinalIgnoreCase);
                if (keyIdx < 0) break;

                int colonIdx = json.LastIndexOf("\"macro\":", keyIdx, StringComparison.OrdinalIgnoreCase);
                if (colonIdx < 0 || keyIdx - colonIdx > 300)
                {
                    searchPos = keyIdx + keyword.Length;
                    continue;
                }

                int openQuote = json.IndexOf('"', colonIdx + 8);
                if (openQuote < 0) break;
                int closeQuote = openQuote + 1;
                while (closeQuote < json.Length)
                {
                    if (json[closeQuote] == '"' && json[closeQuote - 1] != '\\')
                    {
                        break;
                    }
                    closeQuote++;
                }
                if (closeQuote >= json.Length) break;

                string replacement = "\"" + newMacro + "\"";
                json = json.Substring(0, openQuote) + replacement + json.Substring(closeQuote + 1);
                replacedCount++;
                searchPos = openQuote + replacement.Length;
            }
            return json;
        }

        private static string BuildSeparatorJson()
        {
            return "    {\n" +
                   "      \"id\": \"" + Guid.NewGuid().ToString("N") + "\",\n" +
                   "      \"isSeparator\": true,\n" +
                   "      \"name\": \"\",\n" +
                   "      \"macro\": \"\",\n" +
                   "      \"alias\": \"\",\n" +
                   "      \"accentColor\": \"None\",\n" +
                   "      \"cancelPrevious\": false\n" +
                   "    }";
        }

        private static string BuildCommandJson(string name, string macro, string colorKey)
        {
            return "    {\n" +
                   "      \"id\": \"" + Guid.NewGuid().ToString("N") + "\",\n" +
                   "      \"isSeparator\": false,\n" +
                   "      \"name\": \"" + name + "\",\n" +
                   "      \"macro\": \"" + macro + "\",\n" +
                   "      \"alias\": \"\",\n" +
                   "      \"accentColor\": \"" + colorKey + "\",\n" +
                   "      \"cancelPrevious\": true\n" +
                   "    }";
        }
    }
}

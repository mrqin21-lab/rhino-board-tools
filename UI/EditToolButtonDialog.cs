using System;
using System.Collections.Generic;
using BoardTools.Core;
using Eto.Drawing;
using Eto.Forms;

namespace BoardTools.UI
{
    /// <summary>
    /// 右键设置工具按钮快捷键（命令别名）与自定义显示名称的弹窗
    /// </summary>
    public class EditToolButtonDialog : Dialog<bool>
    {
        private readonly ToolButtonDef _tool;
        private readonly BoardSettings _settings;
        private readonly Dictionary<string, string> _rhinoAliases;

        private TextBox _nameBox;
        private TextBox _aliasBox;
        private CheckBox _syncAliasCb;
        private Panel _warnBanner;
        private Label _warnLabel;

        public string ResultCustomName { get; private set; }
        public string ResultAlias { get; private set; }
        public bool ShouldSyncAlias { get; private set; }

        public EditToolButtonDialog(ToolButtonDef tool, BoardSettings settings, string currentDisplayAlias)
        {
            _tool = tool;
            _settings = settings;
            _rhinoAliases = BoardAliasHelper.GetAllAliases();

            Title = "设置快捷键与名称";
            ClientSize = new Size(440, 290);
            MinimumSize = new Size(380, 260);
            Padding = new Padding(14);
            Resizable = false;

            BuildUI(currentDisplayAlias);
            CheckAliasConflict();
        }

        private void BuildUI(string currentDisplayAlias)
        {
            ToolPref pref = _settings.GetPref(_tool.CommandName);
            string initialName = (pref != null && !string.IsNullOrWhiteSpace(pref.CustomName)) ? pref.CustomName : _tool.Name;

            Label cmdInfo = new Label();
            cmdInfo.Text = "命令：" + _tool.CommandName + "  —  " + _tool.Description;
            cmdInfo.Wrap = WrapMode.Word;
            cmdInfo.TextColor = Color.FromArgb(110, 115, 122);

            _nameBox = new TextBox();
            _nameBox.Text = initialName;

            Button resetNameBtn = new Button();
            resetNameBtn.Text = "恢复默认名";
            resetNameBtn.Click += delegate
            {
                _nameBox.Text = _tool.Name;
            };

            _aliasBox = new TextBox();
            _aliasBox.PlaceholderText = "可选，例如：ck、fp、bh（留空则不设）";
            _aliasBox.Text = currentDisplayAlias == null ? "" : currentDisplayAlias;
            _aliasBox.TextChanged += delegate
            {
                CheckAliasConflict();
            };

            _syncAliasCb = new CheckBox();
            _syncAliasCb.Text = "保存时同步写入 Rhino 命令别名表";
            _syncAliasCb.Checked = true;

            _warnLabel = new Label();
            _warnLabel.Wrap = WrapMode.Word;
            _warnLabel.TextColor = Color.FromArgb(135, 86, 10);

            _warnBanner = new Panel();
            _warnBanner.BackgroundColor = Color.FromArgb(255, 243, 205);
            _warnBanner.Padding = new Padding(8, 5);
            _warnBanner.Visible = false;
            _warnBanner.Content = _warnLabel;

            Button saveBtn = new Button();
            saveBtn.Text = "保存";
            saveBtn.Click += delegate
            {
                OnSave();
            };

            Button cancelBtn = new Button();
            cancelBtn.Text = "取消";
            cancelBtn.Click += delegate
            {
                Close(false);
            };

            DefaultButton = saveBtn;
            AbortButton = cancelBtn;

            DynamicLayout layout = new DynamicLayout();
            layout.Spacing = new Size(6, 8);
            layout.AddRow(cmdInfo);

            layout.AddRow(new Label { Text = "显示名称" });
            layout.AddRow(new TableLayout
            {
                Spacing = new Size(6, 0),
                Rows =
                {
                    new TableRow(
                        new TableCell(_nameBox, true),
                        new TableCell(resetNameBtn, false)
                    )
                }
            });

            layout.AddRow(new Label { Text = "命令别名 / 快捷键（可选）" });
            layout.AddRow(_aliasBox);
            layout.AddRow(_syncAliasCb);
            layout.AddRow(_warnBanner);

            layout.Add(null, false, true);
            layout.AddRow(new TableLayout
            {
                Spacing = new Size(8, 0),
                Rows =
                {
                    new TableRow(
                        new TableCell(null, true),
                        new TableCell(cancelBtn, false),
                        new TableCell(saveBtn, false)
                    )
                }
            });

            Content = layout;
        }

        private void CheckAliasConflict()
        {
            string alias = _aliasBox.Text == null ? "" : _aliasBox.Text.Trim();
            if (string.IsNullOrEmpty(alias))
            {
                _warnBanner.Visible = false;
                return;
            }

            List<string> warnings = new List<string>();
            string targetNorm = BoardAliasHelper.NormalizeCommandToken(_tool.CommandName);

            // 检查板材工具箱内部其他按钮冲突
            for (int i = 0; i < QuickCmdSyncHelper.AllTools.Length; i++)
            {
                ToolButtonDef other = QuickCmdSyncHelper.AllTools[i];
                if (string.Equals(other.CommandName, _tool.CommandName, StringComparison.OrdinalIgnoreCase)) continue;
                ToolPref op = _settings.GetPref(other.CommandName);
                if (op != null && !string.IsNullOrWhiteSpace(op.Alias) && string.Equals(op.Alias.Trim(), alias, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add("工具箱内【" + _settings.GetDisplayName(other) + "】已使用别名 " + alias);
                    break;
                }
            }

            // 检查 Rhino 已有别名是否指向其他命令
            string existingMacro;
            if (_rhinoAliases.TryGetValue(alias, out existingMacro))
            {
                string existingNorm = BoardAliasHelper.NormalizeCommandToken(existingMacro);
                if (!string.Equals(existingNorm, targetNorm, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add("Rhino 现有别名 " + alias + " 指向：" + existingMacro + "（同步保存将覆盖它）");
                }
            }

            if (warnings.Count > 0)
            {
                _warnLabel.Text = "⚠ " + string.Join("；", warnings.ToArray());
                _warnBanner.Visible = true;
            }
            else
            {
                _warnBanner.Visible = false;
            }
        }

        private void OnSave()
        {
            string name = _nameBox.Text == null ? "" : _nameBox.Text.Trim();
            string alias = _aliasBox.Text == null ? "" : _aliasBox.Text.Trim();

            if (string.IsNullOrEmpty(name))
            {
                MessageBox.Show(this, "显示名称不能为空。", "提示", MessageBoxType.Warning);
                _nameBox.Focus();
                return;
            }

            bool syncAliasChecked = (_syncAliasCb.Checked == true);
            if (syncAliasChecked && !string.IsNullOrEmpty(alias))
            {
                string existingMacro;
                if (_rhinoAliases.TryGetValue(alias, out existingMacro))
                {
                    string existingNorm = BoardAliasHelper.NormalizeCommandToken(existingMacro);
                    string targetNorm = BoardAliasHelper.NormalizeCommandToken(_tool.CommandName);
                    if (!string.Equals(existingNorm, targetNorm, StringComparison.OrdinalIgnoreCase))
                    {
                        DialogResult dr = MessageBox.Show(
                            this,
                            "Rhino 中已有别名「" + alias + "」，当前指向：\n" + existingMacro + "\n\n确定将其覆盖为：! _" + _tool.CommandName + " ？",
                            "别名冲突确认",
                            MessageBoxButtons.YesNo,
                            MessageBoxType.Question);
                        if (dr != DialogResult.Yes)
                        {
                            return;
                        }
                    }
                }
            }

            ResultCustomName = string.Equals(name, _tool.Name, StringComparison.Ordinal) ? "" : name;
            ResultAlias = alias;
            ShouldSyncAlias = syncAliasChecked;
            Close(true);
        }
    }
}

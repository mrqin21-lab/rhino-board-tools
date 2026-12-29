using System;
using System.Collections.Generic;
using System.Globalization;
using BoardTools.Core;
using Eto.Drawing;
using Eto.Forms;

namespace BoardTools.UI
{
    /// <summary>
    /// 板材工具箱设置弹窗（低频参数 + 按钮显示/隐藏管理 + 恢复默认排序，永久保存）
    /// </summary>
    public class BoardSettingsDialog : Dialog<bool>
    {
        private readonly BoardSettings _sourceSettings;
        private readonly Dictionary<string, CheckBox> _visChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);

        private CheckBox _copyCb;
        private CheckBox _isolateCb;
        private CheckBox _topMarkCb;
        private CheckBox _alignSourceZCb;
        private CheckBox _clearDimCb;
        private DropDown _autoModeDrop;
        private DropDown _rowAlignDrop;
        private TextBox _gapBox;
        private TextBox _perRowBox;
        private bool _resetOrderRequested = false;

        public BoardSettings ResultSettings { get; private set; }

        public BoardSettingsDialog(BoardSettings current)
        {
            _sourceSettings = current == null ? new BoardSettings() : current;

            Title = "板材工具箱 · 设置";
            ClientSize = new Size(410, 565);
            MinimumSize = new Size(370, 480);
            Padding = new Padding(14);
            Resizable = true;

            BuildUI(_sourceSettings);
        }

        private void BuildUI(BoardSettings current)
        {
            _copyCb = new CheckBox();
            _copyCb.Text = "保留原模型（复制放平，不移动原物）";
            _copyCb.Checked = current.CopyOriginal;

            _isolateCb = new CheckBox();
            _isolateCb.Text = "手动放平时临时孤立当前块（防误捕捉）";
            _isolateCb.Checked = current.IsolateDuringPick;

            _topMarkCb = new CheckBox();
            _topMarkCb.Text = "放平后自动标记「顶」字（放平标记图层）";
            _topMarkCb.Checked = current.AutoTopMark;

            _alignSourceZCb = new CheckBox();
            _alignSourceZCb.Text = "放平底面与原模型底面齐平（防止悬空；取消则贴世界 Z=0）";
            _alignSourceZCb.Checked = current.FlattenAlignToSourceZ;

            _clearDimCb = new CheckBox();
            _clearDimCb.Text = "三围标注前自动清除旧标注";
            _clearDimCb.Checked = current.ClearOldDimSize;

            _autoModeDrop = new DropDown();
            _autoModeDrop.Items.Add("一键全自动（按最大面拟合，推荐）");
            _autoModeDrop.Items.Add("逐块点面（手动挑贴地面）");
            _autoModeDrop.SelectedIndex = current.AutoDirectMode ? 0 : 1;

            _rowAlignDrop = new DropDown();
            _rowAlignDrop.Items.Add("底边齐平（推荐，对齐水平线）");
            _rowAlignDrop.Items.Add("居中对齐");
            _rowAlignDrop.Items.Add("顶边齐平");
            int alignIdx = current.FlattenRowAlignMode;
            if (alignIdx < 0 || alignIdx > 2) alignIdx = 0;
            _rowAlignDrop.SelectedIndex = alignIdx;

            _gapBox = new TextBox();
            _gapBox.Text = current.Gap.ToString("0.###", CultureInfo.InvariantCulture);

            _perRowBox = new TextBox();
            _perRowBox.Text = current.PerRow.ToString(CultureInfo.InvariantCulture);

            // 显示的面板按钮（2 列复选框）
            TableLayout visGrid = new TableLayout();
            visGrid.Spacing = new Size(10, 4);
            List<ToolButtonDef> ordered = current.GetOrderedTools(true);
            for (int i = 0; i < ordered.Count; i += 2)
            {
                ToolButtonDef t1 = ordered[i];
                CheckBox cb1 = MakeVisCheck(current, t1);

                Control rightCtrl = null;
                if (i + 1 < ordered.Count)
                {
                    ToolButtonDef t2 = ordered[i + 1];
                    rightCtrl = MakeVisCheck(current, t2);
                }

                visGrid.Rows.Add(new TableRow(
                    new TableCell(cb1, true),
                    new TableCell(rightCtrl, true)
                ));
            }

            GroupBox visGroup = new GroupBox();
            visGroup.Text = "显示的面板按钮（勾选即可显示）";
            visGroup.Padding = new Padding(8, 6);
            visGroup.Content = visGrid;

            Button resetOrderBtn = new Button();
            resetOrderBtn.Text = "恢复默认排序与全部显示";
            resetOrderBtn.Click += delegate
            {
                _resetOrderRequested = true;
                foreach (KeyValuePair<string, CheckBox> kv in _visChecks)
                {
                    kv.Value.Checked = true;
                }
            };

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
            layout.Spacing = new Size(6, 7);
            layout.AddRow(_copyCb);
            layout.AddRow(_isolateCb);
            layout.AddRow(_topMarkCb);
            layout.AddRow(_alignSourceZCb);
            layout.AddRow(_clearDimCb);

            layout.AddRow(new Label { Text = "自动放平方式" });
            layout.AddRow(_autoModeDrop);
            layout.AddRow(new Label { Text = "放平排版行内对齐" });
            layout.AddRow(_rowAlignDrop);

            layout.AddRow(new TableLayout
            {
                Spacing = new Size(10, 0),
                Rows =
                {
                    new TableRow(
                        new TableCell(new Label { Text = "排版间距(mm)" }, false),
                        new TableCell(_gapBox, true),
                        new TableCell(new Label { Text = "每行(0=单排)" }, false),
                        new TableCell(_perRowBox, true)
                    )
                }
            });

            layout.AddRow(visGroup);

            layout.Add(null, false, true);
            layout.AddRow(new TableLayout
            {
                Spacing = new Size(8, 0),
                Rows =
                {
                    new TableRow(
                        new TableCell(resetOrderBtn, false),
                        new TableCell(null, true),
                        new TableCell(cancelBtn, false),
                        new TableCell(saveBtn, false)
                    )
                }
            });

            Content = layout;
        }

        private CheckBox MakeVisCheck(BoardSettings current, ToolButtonDef tool)
        {
            ToolPref pref = current.GetPref(tool.CommandName);
            CheckBox cb = new CheckBox();
            cb.Text = current.GetDisplayName(tool);
            cb.Checked = (pref == null || !pref.Hidden);
            _visChecks[tool.CommandName] = cb;
            return cb;
        }

        private void OnSave()
        {
            double gap;
            if (!double.TryParse(_gapBox.Text == null ? "" : _gapBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out gap) || gap < 0.0)
            {
                MessageBox.Show(this, "排版间距请输入大于或等于 0 的数字。", "提示", MessageBoxType.Warning);
                _gapBox.Focus();
                return;
            }

            int perRow;
            if (!int.TryParse(_perRowBox.Text == null ? "" : _perRowBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out perRow) || perRow < 0)
            {
                MessageBox.Show(this, "每行数量请输入大于或等于 0 的整数。", "提示", MessageBoxType.Warning);
                _perRowBox.Focus();
                return;
            }

            _sourceSettings.CopyOriginal = (_copyCb.Checked == true);
            _sourceSettings.IsolateDuringPick = (_isolateCb.Checked == true);
            _sourceSettings.AutoTopMark = (_topMarkCb.Checked == true);
            _sourceSettings.FlattenAlignToSourceZ = (_alignSourceZCb.Checked == true);
            _sourceSettings.ClearOldDimSize = (_clearDimCb.Checked == true);
            _sourceSettings.AutoDirectMode = (_autoModeDrop.SelectedIndex == 0);
            int selAlign = _rowAlignDrop.SelectedIndex;
            if (selAlign < 0 || selAlign > 2) selAlign = 0;
            _sourceSettings.FlattenRowAlignMode = selAlign;
            _sourceSettings.Gap = gap;
            _sourceSettings.PerRow = perRow;

            if (_resetOrderRequested)
            {
                _sourceSettings.ResetLayoutAndVisibility();
            }

            foreach (KeyValuePair<string, CheckBox> kv in _visChecks)
            {
                ToolPref p = _sourceSettings.EnsurePref(kv.Key);
                p.Hidden = (kv.Value.Checked != true);
            }

            BoardSettings.Save(_sourceSettings);
            ResultSettings = _sourceSettings;
            Close(true);
        }
    }
}

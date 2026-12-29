using System;
using System.Globalization;
using BoardTools.Core;
using Eto.Drawing;
using Eto.Forms;

namespace BoardTools.UI
{
    /// <summary>
    /// 板材工具箱设置弹窗（将所有低频参数收纳于此，永久保存，平时干活零弹窗打扰）
    /// </summary>
    public class BoardSettingsDialog : Dialog<bool>
    {
        private CheckBox _copyCb;
        private CheckBox _isolateCb;
        private CheckBox _topMarkCb;
        private CheckBox _clearDimCb;
        private DropDown _autoModeDrop;
        private TextBox _gapBox;
        private TextBox _perRowBox;

        public BoardSettings ResultSettings { get; private set; }

        public BoardSettingsDialog(BoardSettings current)
        {
            if (current == null) current = new BoardSettings();

            Title = "板材工具箱 · 设置";
            ClientSize = new Size(370, 315);
            MinimumSize = new Size(340, 290);
            Padding = new Padding(14);
            Resizable = false;

            BuildUI(current);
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

            _clearDimCb = new CheckBox();
            _clearDimCb.Text = "三围标注前自动清除旧标注";
            _clearDimCb.Checked = current.ClearOldDimSize;

            _autoModeDrop = new DropDown();
            _autoModeDrop.Items.Add("一键全自动（按最大面拟合，推荐）");
            _autoModeDrop.Items.Add("逐块点面（手动挑贴地面）");
            _autoModeDrop.SelectedIndex = current.AutoDirectMode ? 0 : 1;

            _gapBox = new TextBox();
            _gapBox.Text = current.Gap.ToString("0.###", CultureInfo.InvariantCulture);

            _perRowBox = new TextBox();
            _perRowBox.Text = current.PerRow.ToString(CultureInfo.InvariantCulture);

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
            layout.AddRow(_copyCb);
            layout.AddRow(_isolateCb);
            layout.AddRow(_topMarkCb);
            layout.AddRow(_clearDimCb);

            layout.AddRow(new Label { Text = "自动放平方式" });
            layout.AddRow(_autoModeDrop);

            layout.AddRow(new TableLayout
            {
                Spacing = new Size(10, 0),
                Rows =
                {
                    new TableRow(
                        new TableCell(new Label { Text = "排版间距 (mm)" }, false),
                        new TableCell(_gapBox, true),
                        new TableCell(new Label { Text = "每行数量 (0=单排)" }, false),
                        new TableCell(_perRowBox, true)
                    )
                }
            });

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

            BoardSettings s = new BoardSettings();
            s.CopyOriginal = (_copyCb.Checked == true);
            s.IsolateDuringPick = (_isolateCb.Checked == true);
            s.AutoTopMark = (_topMarkCb.Checked == true);
            s.ClearOldDimSize = (_clearDimCb.Checked == true);
            s.AutoDirectMode = (_autoModeDrop.SelectedIndex == 0);
            s.Gap = gap;
            s.PerRow = perRow;

            BoardSettings.Save(s);
            ResultSettings = s;
            Close(true);
        }
    }
}

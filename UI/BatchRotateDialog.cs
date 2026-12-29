using System;
using System.Collections.Generic;
using System.Globalization;
using BoardTools.Core;
using Eto.Drawing;
using Eto.Forms;
using Rhino.UI;

namespace BoardTools.UI
{
    /// <summary>
    /// 弹窗暂隐并转入视口拾取的请求动作
    /// </summary>
    public enum RotateDialogAction
    {
        None = 0,
        PickTwoPointsBatch = 1,
        PickTwoPointsPerPart = 2,
        PickReferenceY = 3
    }

    /// <summary>
    /// 一键旋转实时操控浮动窗状态（在弹窗与视口选点之间无缝往返保存）
    /// </summary>
    public sealed class BatchRotateDialogState
    {
        public List<RotateStep> Steps { get; set; }
        public RowAlignMode AlignMode { get; set; }
        public double? CustomAnchorY { get; set; }
        public bool KeepOriginalGaps { get; set; }
        public bool AlignOriginalZ { get; set; }
        public bool PreviewFirstOnly { get; set; }
        public bool HasUserAction { get; set; }
        public bool AlignModeExplicitlySet { get; set; }
        public Point? SavedLocation { get; set; }

        public BatchRotateDialogState()
        {
            Steps = new List<RotateStep>();
            AlignMode = RowAlignMode.Bottom;
            CustomAnchorY = null;
            KeepOriginalGaps = true;
            AlignOriginalZ = true;
            PreviewFirstOnly = false;
            HasUserAction = false;
            AlignModeExplicitlySet = false;
            SavedLocation = null;
        }
    }

    /// <summary>
    /// 一键旋转实时操控浮动窗（支持自定义旋转步骤 + 整批/逐块两点摆正 + 行内对齐与吸参考线）
    /// </summary>
    public class BatchRotateDialog : Dialog<bool>
    {
        private readonly Action<List<RotateStep>, bool, bool, bool, RowAlignMode, double?, bool> _onPreviewChanged;
        private readonly BatchRotateDialogState _state;

        private Label _historyLabel;
        private Label _refYLabel;
        private Button _clearRefYBtn;
        private DropDown _axisDrop;
        private TextBox _angleBox;
        private RadioButton _rbBottom;
        private RadioButton _rbCenter;
        private RadioButton _rbTop;
        private CheckBox _keepGapsCb;
        private CheckBox _alignZCb;
        private CheckBox _previewFirstOnlyCb;
        private bool _suppressEvents = true;

        public RotateDialogAction PendingAction { get; private set; }
        public BatchRotateDialogState CurrentState { get { return _state; } }

        public BatchRotateDialog(
            int itemCount,
            BatchRotateDialogState state,
            Action<List<RotateStep>, bool, bool, bool, RowAlignMode, double?, bool> onPreviewChanged)
        {
            _state = state == null ? new BatchRotateDialogState() : state;
            _onPreviewChanged = onPreviewChanged;
            PendingAction = RotateDialogAction.None;

            Title = "一键旋转（已选 " + itemCount + " 块）";
            ClientSize = new Size(360, 445);
            MinimumSize = new Size(340, 420);
            Padding = new Padding(12);
            Resizable = false;

            try
            {
                if (_state.SavedLocation.HasValue)
                {
                    Location = _state.SavedLocation.Value;
                }
                else if (RhinoEtoApp.MainWindow != null)
                {
                    Point mainLoc = RhinoEtoApp.MainWindow.Location;
                    Location = new Point(mainLoc.X + 90, mainLoc.Y + 110);
                }
            }
            catch
            {
            }

            BuildUI();
            _suppressEvents = false;
            UpdateHistoryText();
            UpdateRefYDisplay();
        }

        private void BuildUI()
        {
            Button btnLeft90 = MakeRotBtn("↺ 左转 90°", 2, 90.0, "左转90°");
            Button btnRight90 = MakeRotBtn("↻ 右转 90°", 2, -90.0, "右转90°");
            Button btnPlan180 = MakeRotBtn("⇄ 平面 180°", 2, 180.0, "平面180°");

            Button btnFlipLR = MakeRotBtn("↔ 左右翻面 180°", 1, 180.0, "左右翻180°");
            Button btnFlipUD = MakeRotBtn("↕ 上下翻面 180°", 0, 180.0, "上下翻180°");

            Button btnTiltFront = MakeRotBtn("前倾 90°", 0, 90.0, "前倾90°");
            Button btnTiltBack = MakeRotBtn("后仰 90°", 0, -90.0, "后仰90°");
            Button btnTiltLeft = MakeRotBtn("左倾 90°", 1, -90.0, "左倾90°");
            Button btnTiltRight = MakeRotBtn("右倾 90°", 1, 90.0, "右倾90°");

            _axisDrop = new DropDown();
            _axisDrop.Items.Add("Z 轴（平面）");
            _axisDrop.Items.Add("Y 轴（左右）");
            _axisDrop.Items.Add("X 轴（上下）");
            _axisDrop.SelectedIndex = 0;

            _angleBox = new TextBox();
            _angleBox.Text = "45";
            _angleBox.Width = 56;

            Button applyCustomBtn = new Button();
            applyCustomBtn.Text = "应用";
            applyCustomBtn.Click += delegate
            {
                double deg;
                if (!double.TryParse(_angleBox.Text == null ? "" : _angleBox.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out deg))
                {
                    MessageBox.Show(this, "请输入有效角度数字。", "提示", MessageBoxType.Warning);
                    return;
                }
                if (Math.Abs(deg) < 1e-6) return;
                int axis = _axisDrop.SelectedIndex == 1 ? 1 : (_axisDrop.SelectedIndex == 2 ? 0 : 2);
                string axisName = axis == 2 ? "Z" : (axis == 1 ? "Y" : "X");
                AddStep(axis, deg, axisName + (deg > 0 ? "+" : "") + deg.ToString("0.#", CultureInfo.InvariantCulture) + "°");
            };

            // 对点摆正与吸参考线
            Button btnPickBatch = new Button();
            btnPickBatch.Text = "整批两点摆正";
            btnPickBatch.Click += delegate
            {
                RequestAction(RotateDialogAction.PickTwoPointsBatch);
            };

            Button btnPickPerPart = new Button();
            btnPickPerPart.Text = "逐块点两角拉平";
            btnPickPerPart.Click += delegate
            {
                RequestAction(RotateDialogAction.PickTwoPointsPerPart);
            };

            Button btnPickRefY = new Button();
            btnPickRefY.Text = "吸到参考线";
            btnPickRefY.Click += delegate
            {
                RequestAction(RotateDialogAction.PickReferenceY);
            };

            // 行内对齐单选组
            _rbBottom = new RadioButton();
            _rbBottom.Text = "底边对齐";
            _rbBottom.Checked = (_state.AlignMode == RowAlignMode.Bottom);
            _rbBottom.CheckedChanged += delegate
            {
                if (_suppressEvents || _rbBottom.Checked != true) return;
                _state.AlignMode = RowAlignMode.Bottom;
                _state.AlignModeExplicitlySet = true;
                _state.HasUserAction = true;
                TriggerPreview();
            };

            _rbCenter = new RadioButton(_rbBottom);
            _rbCenter.Text = "居中";
            _rbCenter.Checked = (_state.AlignMode == RowAlignMode.Center);
            _rbCenter.CheckedChanged += delegate
            {
                if (_suppressEvents || _rbCenter.Checked != true) return;
                _state.AlignMode = RowAlignMode.Center;
                _state.AlignModeExplicitlySet = true;
                _state.HasUserAction = true;
                TriggerPreview();
            };

            _rbTop = new RadioButton(_rbBottom);
            _rbTop.Text = "顶边对齐";
            _rbTop.Checked = (_state.AlignMode == RowAlignMode.Top);
            _rbTop.CheckedChanged += delegate
            {
                if (_suppressEvents || _rbTop.Checked != true) return;
                _state.AlignMode = RowAlignMode.Top;
                _state.AlignModeExplicitlySet = true;
                _state.HasUserAction = true;
                TriggerPreview();
            };

            _refYLabel = new Label();
            _refYLabel.TextColor = Color.FromArgb(30, 120, 190);
            _clearRefYBtn = new Button();
            _clearRefYBtn.Text = "清除参考线";
            _clearRefYBtn.Click += delegate
            {
                _state.CustomAnchorY = null;
                if (_state.Steps.Count == 0 && !_state.AlignModeExplicitlySet)
                {
                    _state.HasUserAction = false;
                }
                UpdateRefYDisplay();
                TriggerPreview();
            };

            _historyLabel = new Label();
            _historyLabel.Wrap = WrapMode.Word;
            _historyLabel.TextColor = Color.FromArgb(70, 105, 160);

            _keepGapsCb = new CheckBox();
            _keepGapsCb.Text = "保持原净间距自动重排（推荐）";
            _keepGapsCb.Checked = _state.KeepOriginalGaps;
            _keepGapsCb.CheckedChanged += delegate
            {
                if (_suppressEvents) return;
                _state.KeepOriginalGaps = (_keepGapsCb.Checked == true);
                TriggerPreview();
            };

            _alignZCb = new CheckBox();
            _alignZCb.Text = "底面贴齐原 Z 高度（防止悬空）";
            _alignZCb.Checked = _state.AlignOriginalZ;
            _alignZCb.CheckedChanged += delegate
            {
                if (_suppressEvents) return;
                _state.AlignOriginalZ = (_alignZCb.Checked == true);
                TriggerPreview();
            };

            _previewFirstOnlyCb = new CheckBox();
            _previewFirstOnlyCb.Text = "仅预览第 1 块（大批量防卡，确定时同步全部）";
            _previewFirstOnlyCb.Checked = _state.PreviewFirstOnly;
            _previewFirstOnlyCb.CheckedChanged += delegate
            {
                if (_suppressEvents) return;
                _state.PreviewFirstOnly = (_previewFirstOnlyCb.Checked == true);
                TriggerPreview();
            };

            Button undoBtn = new Button();
            undoBtn.Text = "撤销";
            undoBtn.Click += delegate
            {
                if (_state.Steps.Count > 0)
                {
                    _state.Steps.RemoveAt(_state.Steps.Count - 1);
                    if (_state.Steps.Count == 0 && !_state.CustomAnchorY.HasValue && !_state.AlignModeExplicitlySet)
                    {
                        _state.HasUserAction = false;
                    }
                    UpdateHistoryText();
                    TriggerPreview();
                }
            };

            Button resetBtn = new Button();
            resetBtn.Text = "重置";
            resetBtn.Click += delegate
            {
                _state.Steps.Clear();
                _state.CustomAnchorY = null;
                _state.AlignModeExplicitlySet = false;
                _state.HasUserAction = false;
                UpdateRefYDisplay();
                UpdateHistoryText();
                TriggerPreview();
            };

            Button cancelBtn = new Button();
            cancelBtn.Text = "取消";
            cancelBtn.Click += delegate
            {
                SaveWindowLocation();
                PendingAction = RotateDialogAction.None;
                Close(false);
            };

            Button okBtn = new Button();
            okBtn.Text = "确定";
            okBtn.Click += delegate
            {
                SaveWindowLocation();
                PendingAction = RotateDialogAction.None;
                Close(true);
            };

            DefaultButton = okBtn;
            AbortButton = cancelBtn;

            DynamicLayout layout = new DynamicLayout();
            layout.Spacing = new Size(6, 5);

            layout.AddRow(new Label { Text = "平面旋转" });
            layout.AddRow(new TableLayout
            {
                Spacing = new Size(5, 0),
                Rows = { new TableRow(new TableCell(btnLeft90, true), new TableCell(btnRight90, true), new TableCell(btnPlan180, true)) }
            });

            layout.AddRow(new Label { Text = "立体翻面" });
            layout.AddRow(new TableLayout
            {
                Spacing = new Size(5, 0),
                Rows = { new TableRow(new TableCell(btnFlipLR, true), new TableCell(btnFlipUD, true)) }
            });

            layout.AddRow(new Label { Text = "立起 / 放倒（90°）" });
            layout.AddRow(new TableLayout
            {
                Spacing = new Size(4, 0),
                Rows = { new TableRow(new TableCell(btnTiltFront, true), new TableCell(btnTiltBack, true), new TableCell(btnTiltLeft, true), new TableCell(btnTiltRight, true)) }
            });

            layout.AddRow(new Label { Text = "自定义角度" });
            layout.AddRow(new TableLayout
            {
                Spacing = new Size(5, 0),
                Rows = { new TableRow(new TableCell(_axisDrop, true), new TableCell(_angleBox, false), new TableCell(applyCustomBtn, false)) }
            });

            layout.AddRow(new Label { Text = "对点摆正与吸线" });
            layout.AddRow(new TableLayout
            {
                Spacing = new Size(5, 0),
                Rows = { new TableRow(new TableCell(btnPickBatch, true), new TableCell(btnPickPerPart, true), new TableCell(btnPickRefY, true)) }
            });

            layout.AddRow(new TableLayout
            {
                Spacing = new Size(10, 0),
                Rows =
                {
                    new TableRow(
                        new TableCell(new Label { Text = "行内对齐：" }, false),
                        new TableCell(_rbBottom, false),
                        new TableCell(_rbCenter, false),
                        new TableCell(_rbTop, false),
                        new TableCell(null, true)
                    )
                }
            });

            layout.AddRow(new TableLayout
            {
                Spacing = new Size(6, 0),
                Rows =
                {
                    new TableRow(
                        new TableCell(_refYLabel, true),
                        new TableCell(_clearRefYBtn, false)
                    )
                }
            });

            layout.AddRow(_historyLabel);
            layout.AddRow(_keepGapsCb);
            layout.AddRow(_alignZCb);
            layout.AddRow(_previewFirstOnlyCb);

            layout.Add(null, false, true);
            layout.AddRow(new TableLayout
            {
                Spacing = new Size(5, 0),
                Rows =
                {
                    new TableRow(
                        new TableCell(undoBtn, false),
                        new TableCell(resetBtn, false),
                        new TableCell(null, true),
                        new TableCell(cancelBtn, false),
                        new TableCell(okBtn, false)
                    )
                }
            });

            Content = layout;
        }

        private Button MakeRotBtn(string text, int axis, double angleDeg, string stepLabel)
        {
            Button btn = new Button();
            btn.Text = text;
            btn.Click += delegate
            {
                AddStep(axis, angleDeg, stepLabel);
            };
            return btn;
        }

        private void AddStep(int axis, double angleDeg, string label)
        {
            _state.Steps.Add(new RotateStep(axis, angleDeg, label, -1));
            _state.HasUserAction = true;
            UpdateHistoryText();
            TriggerPreview();
        }

        private void SaveWindowLocation()
        {
            try
            {
                _state.SavedLocation = Location;
            }
            catch
            {
            }
        }

        private void RequestAction(RotateDialogAction action)
        {
            SaveWindowLocation();
            _state.KeepOriginalGaps = (_keepGapsCb.Checked == true);
            _state.AlignOriginalZ = (_alignZCb.Checked == true);
            _state.PreviewFirstOnly = (_previewFirstOnlyCb.Checked == true);
            PendingAction = action;
            Close(false);
        }

        private void UpdateRefYDisplay()
        {
            if (_state.CustomAnchorY.HasValue)
            {
                _refYLabel.Text = "参考线 Y = " + _state.CustomAnchorY.Value.ToString("0.#", CultureInfo.InvariantCulture);
                _refYLabel.Visible = true;
                _clearRefYBtn.Visible = true;
            }
            else
            {
                _refYLabel.Text = "参考线：按每行首块自动对齐";
                _refYLabel.Visible = true;
                _clearRefYBtn.Visible = false;
            }
        }

        private void UpdateHistoryText()
        {
            if (_state.Steps.Count == 0)
            {
                _historyLabel.Text = "当前步骤：尚未旋转";
                return;
            }
            int total = _state.Steps.Count;
            int start = total > 4 ? (total - 4) : 0;
            List<string> labels = new List<string>();
            for (int i = start; i < total; i++)
            {
                labels.Add(_state.Steps[i].Label);
            }
            string prefix = start > 0 ? ("共" + total + "步 ... → ") : "";
            _historyLabel.Text = "当前步骤：" + prefix + string.Join(" → ", labels.ToArray());
        }

        private void TriggerPreview()
        {
            if (_onPreviewChanged != null)
            {
                _onPreviewChanged(
                    new List<RotateStep>(_state.Steps),
                    _keepGapsCb.Checked == true,
                    _alignZCb.Checked == true,
                    _previewFirstOnlyCb.Checked == true,
                    _state.AlignMode,
                    _state.CustomAnchorY,
                    _state.HasUserAction);
            }
        }
    }
}

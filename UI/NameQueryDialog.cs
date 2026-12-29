using System;
using System.Collections.Generic;
using BoardTools.Core;
using Eto.Drawing;
using Eto.Forms;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace BoardTools.UI
{
    /// <summary>
    /// 编号查询定位轻量弹窗（优先读取物件 Name，兼容旧 TextDot，零卡顿平滑定位）
    /// </summary>
    public class NameQueryDialog : Dialog<bool>
    {
        private sealed class PartRecord
        {
            public Guid ObjectId { get; set; }
            public string Number { get; set; }
            public string TypeLabel { get; set; }
            public string SizeLabel { get; set; }
            public string LayerName { get; set; }
            public string Source { get; set; }
            public string DisplayText { get; set; }
        }

        private readonly RhinoDoc _doc;
        private readonly List<PartRecord> _allRecords = new List<PartRecord>();
        private readonly List<PartRecord> _filtered = new List<PartRecord>();

        private TextBox _searchBox;
        private ListBox _listBox;
        private Label _statusLabel;

        public bool RequestPickFromViewport { get; private set; }

        public NameQueryDialog(RhinoDoc doc)
        {
            _doc = doc;
            Title = "编号查询与定位";
            ClientSize = new Size(520, 440);
            MinimumSize = new Size(420, 320);
            Padding = new Padding(12);
            Resizable = true;

            LoadRecords();
            BuildUI();
            ApplyFilter("");
        }

        private void LoadRecords()
        {
            _allRecords.Clear();
            HashSet<Guid> coveredIds = new HashSet<Guid>();

            ObjectEnumeratorSettings settings = new ObjectEnumeratorSettings();
            settings.NormalObjects = true;
            settings.LockedObjects = false;
            settings.HiddenObjects = true;
            settings.IncludeGrips = false;
            settings.IncludeLights = false;

            List<RhinoObject> dots = new List<RhinoObject>();

            foreach (RhinoObject obj in _doc.Objects.GetObjectList(settings))
            {
                if (obj == null || obj.Geometry == null) continue;
                if (obj.Geometry is TextDot)
                {
                    dots.Add(obj);
                    continue;
                }

                string name = obj.Attributes.Name == null ? "" : obj.Attributes.Name.Trim();
                if (string.IsNullOrEmpty(name)) continue;

                _allRecords.Add(CreateRecord(obj, name, "名称"));
                coveredIds.Add(obj.Id);
            }

            // 兼容仅靠 TextDot 命名、但主体物件尚未写入 Name 的旧模型
            for (int i = 0; i < dots.Count; i++)
            {
                RhinoObject dotObj = dots[i];
                TextDot td = dotObj.Geometry as TextDot;
                if (td == null || string.IsNullOrWhiteSpace(td.Text)) continue;
                string txt = td.Text.Trim();
                if (txt == "顶") continue;

                string ownerTag = dotObj.Attributes.GetUserString(DocHelper.KeyOwnerId);
                if (!string.IsNullOrEmpty(ownerTag))
                {
                    Guid ownerGuid;
                    if (Guid.TryParse(ownerTag, out ownerGuid) && coveredIds.Contains(ownerGuid))
                    {
                        continue;
                    }
                }

                // 寻找最近且未被 Name 覆盖的几何体
                RhinoObject best = null;
                double bestDist = double.MaxValue;
                foreach (RhinoObject obj in _doc.Objects.GetObjectList(settings))
                {
                    if (obj == null || obj.Geometry is TextDot || coveredIds.Contains(obj.Id)) continue;
                    BoundingBox bb = obj.Geometry.GetBoundingBox(true);
                    if (!bb.IsValid) continue;
                    double d = bb.ClosestPoint(td.Point).DistanceTo(td.Point);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        best = obj;
                    }
                }
                if (best != null && bestDist < 5000.0)
                {
                    _allRecords.Add(CreateRecord(best, txt, "标注"));
                    coveredIds.Add(best.Id);
                }
            }

            _allRecords.Sort(delegate(PartRecord a, PartRecord b)
            {
                return DocHelper.NaturalSortCompare(a.Number, b.Number);
            });
        }

        private PartRecord CreateRecord(RhinoObject obj, string number, string source)
        {
            PartRecord rec = new PartRecord();
            rec.ObjectId = obj.Id;
            rec.Number = number;
            rec.Source = source;
            rec.TypeLabel = DocHelper.GetObjectTypeLabel(obj);

            BoundingBox bb = obj.Geometry.GetBoundingBox(true);
            if (bb.IsValid)
            {
                double sx = bb.Max.X - bb.Min.X;
                double sy = bb.Max.Y - bb.Min.Y;
                double sz = bb.Max.Z - bb.Min.Z;
                rec.SizeLabel = sx.ToString("F0") + "×" + sy.ToString("F0") + "×" + sz.ToString("F0");
            }
            else
            {
                rec.SizeLabel = "-";
            }

            int layerIdx = obj.Attributes.LayerIndex;
            rec.LayerName = (layerIdx >= 0 && layerIdx < _doc.Layers.Count) ? _doc.Layers[layerIdx].Name : "-";
            rec.DisplayText = rec.Number + "  |  " + rec.TypeLabel + "  |  " + rec.SizeLabel + " mm  |  图层:" + rec.LayerName + "  [" + rec.Source + "]";
            return rec;
        }

        private void BuildUI()
        {
            _searchBox = new TextBox();
            _searchBox.PlaceholderText = "输入编号模糊搜索，或用逗号查多个（如 A-01,A-05）";
            _searchBox.TextChanged += delegate
            {
                ApplyFilter(_searchBox.Text);
            };
            _searchBox.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key == Keys.Enter)
                {
                    LocateSelected(false);
                    e.Handled = true;
                }
                else if (e.Key == Keys.Escape)
                {
                    Close(false);
                    e.Handled = true;
                }
            };

            _statusLabel = new Label();
            _statusLabel.TextColor = Color.FromArgb(115, 120, 128);

            _listBox = new ListBox();
            _listBox.MouseDoubleClick += delegate
            {
                LocateSelected(false);
            };

            Button locateBtn = new Button();
            locateBtn.Text = "选中并缩放定位";
            locateBtn.Click += delegate
            {
                LocateSelected(false);
            };

            Button locateAllBtn = new Button();
            locateAllBtn.Text = "全选匹配项并定位";
            locateAllBtn.Click += delegate
            {
                LocateSelected(true);
            };

            Button pickBtn = new Button();
            pickBtn.Text = "图面点选反查";
            pickBtn.Click += delegate
            {
                RequestPickFromViewport = true;
                Close(false);
            };

            Button closeBtn = new Button();
            closeBtn.Text = "关闭";
            closeBtn.Click += delegate
            {
                Close(false);
            };

            AbortButton = closeBtn;

            DynamicLayout layout = new DynamicLayout();
            layout.Spacing = new Size(6, 8);
            layout.AddRow(_searchBox);
            layout.AddRow(_statusLabel);
            layout.Add(_listBox, true, true);
            layout.AddRow(new TableLayout
            {
                Spacing = new Size(6, 0),
                Rows =
                {
                    new TableRow(
                        new TableCell(pickBtn, false),
                        new TableCell(null, true),
                        new TableCell(locateAllBtn, false),
                        new TableCell(locateBtn, false),
                        new TableCell(closeBtn, false)
                    )
                }
            });

            Content = layout;
        }

        private void ApplyFilter(string raw)
        {
            string kw = raw == null ? "" : raw.Trim();
            kw = kw.Replace("，", ",");

            string[] tokens = null;
            if (!string.IsNullOrEmpty(kw))
            {
                string[] parts = kw.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                List<string> cleaned = new List<string>();
                for (int i = 0; i < parts.Length; i++)
                {
                    string t = parts[i].Trim();
                    if (!string.IsNullOrEmpty(t)) cleaned.Add(t);
                }
                if (cleaned.Count > 0) tokens = cleaned.ToArray();
            }

            _filtered.Clear();
            _listBox.Items.Clear();

            for (int i = 0; i < _allRecords.Count; i++)
            {
                PartRecord r = _allRecords[i];
                bool matched = false;
                if (tokens == null)
                {
                    matched = true;
                }
                else
                {
                    for (int t = 0; t < tokens.Length; t++)
                    {
                        if (r.Number.IndexOf(tokens[t], StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            matched = true;
                            break;
                        }
                    }
                }

                if (matched)
                {
                    _filtered.Add(r);
                    _listBox.Items.Add(r.DisplayText);
                }
            }

            if (_filtered.Count > 0)
            {
                _listBox.SelectedIndex = 0;
            }
            _statusLabel.Text = "共 " + _allRecords.Count + " 个已编号构件，当前匹配 " + _filtered.Count + " 个";
        }

        private void LocateSelected(bool allMatched)
        {
            if (_filtered.Count == 0) return;

            List<Guid> ids = new List<Guid>();
            if (allMatched)
            {
                for (int i = 0; i < _filtered.Count; i++) ids.Add(_filtered[i].ObjectId);
            }
            else
            {
                int idx = _listBox.SelectedIndex;
                if (idx < 0 || idx >= _filtered.Count) return;
                ids.Add(_filtered[idx].ObjectId);
            }

            BoundingBox bb = BoundingBox.Empty;
            List<Guid> validIds = new List<Guid>();
            for (int i = 0; i < ids.Count; i++)
            {
                RhinoObject obj = _doc.Objects.FindId(ids[i]);
                if (obj == null) continue;
                if (obj.IsHidden) _doc.Objects.Show(obj.Id, true);
                validIds.Add(obj.Id);
                bb.Union(obj.Geometry.GetBoundingBox(true));
            }

            if (validIds.Count > 0)
            {
                _doc.Objects.UnselectAll();
                _doc.Objects.Select(validIds);
                if (bb.IsValid)
                {
                    DocHelper.ZoomToBoundingBoxWithMargin(_doc, bb, 1.35);
                }
                else
                {
                    _doc.Views.Redraw();
                }
            }
        }
    }
}

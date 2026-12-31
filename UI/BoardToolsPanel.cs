using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BoardTools.Core;
using Eto.Drawing;
using Eto.Forms;
using Rhino;
using Rhino.UI;

namespace BoardTools.UI
{
    /// <summary>
    /// 板材拆块工具箱自适应停靠面板：
    /// 1. 停靠顶部/底部自动横向流式排列，停靠侧边自动竖向单列排列，带 Scrollable 滚轮滚动防截断
    /// 2. 支持防误触自由拖拽排序（横/竖排均支持），永久保存顺序
    /// 3. 右键支持设置快捷键（命令别名，自动同步 Rhino）、改名、上下移、隐藏与恢复默认
    /// </summary>
    [Guid("5B92E7D1-48F3-4A6C-9D21-8E04C3B6F1A2")]
    public class BoardToolsPanel : Panel, IPanel
    {
        public static readonly Guid PanelId = typeof(BoardToolsPanel).GUID;

        private sealed class ButtonRect
        {
            public ToolButtonDef Tool;
            public int ToolIndex;      // 工具按钮在当前可见列表中的索引（固定按钮为 -1）
            public int SpecialKind;    // 0=工具, 1=导入常用命令, 2=设置
            public RectangleF Rect;
            public string Label;
            public string Alias;
            public string ToolTip;
            public Color Accent;
        }

        private sealed class BoardToolsDrawable : Drawable
        {
            private readonly Scrollable _hostScroll;
            private readonly List<ButtonRect> _buttons = new List<ButtonRect>();
            private BoardSettings _settings = new BoardSettings();
            private List<ToolButtonDef> _visibleTools = new List<ToolButtonDef>();
            private Dictionary<string, string> _displayAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            private Color _bgColor;
            private Color _textColor;
            private Color _hoverBg;
            private Color _pressBg;
            private Color _borderColor;
            private Color _syncTextColor;
            private Color _badgeBg;
            private Color _badgeText;
            private Color _insertLineColor;
            private Color _dragGhostBg;
            private Font _font;
            private Font _aliasFont;

            private bool _horizontalMode = false;
            private float _totalHeight = 200f;

            private int _hoverIdx = -1;
            private int _pressIdx = -1;
            private bool _leftDown = false;
            private PointF _downPos = PointF.Empty;
            private PointF _curPos = PointF.Empty;
            private bool _isDragging = false;
            private int _dragToolIdx = -1;
            private int _dragInsertToolIdx = -1;
            private bool _isDark = false;

            public event Action<ToolButtonDef> ToolClicked;
            public event Action SyncClicked;
            public event Action SettingsClicked;
            public event Action<ToolButtonDef, string> EditToolRequested;
            public event Action<ToolButtonDef, int> MoveRelativeRequested;
            public event Action<ToolButtonDef> HideToolRequested;
            public event Action ResetLayoutRequested;
            public event Action<int, int> ReorderRequested;

            public BoardToolsDrawable(Scrollable hostScroll)
            {
                _hostScroll = hostScroll;
                try
                {
                    string fontFamily = RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                        ? "PingFang SC"
                        : "Microsoft YaHei UI";
                    _font = new Font(fontFamily, 9.5f);
                    _aliasFont = new Font(fontFamily, 7.8f);
                }
                catch
                {
                    _font = SystemFonts.Default(9.5f);
                    _aliasFont = SystemFonts.Default(7.8f);
                }
                RefreshTheme();
            }

            public void ApplyData(BoardSettings settings, List<ToolButtonDef> visibleTools, Dictionary<string, string> displayAliases)
            {
                _settings = settings == null ? new BoardSettings() : settings;
                _visibleTools = visibleTools == null ? new List<ToolButtonDef>() : visibleTools;
                _displayAliases = displayAliases == null ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) : displayAliases;
                _hoverIdx = -1;
                _pressIdx = -1;
                _isDragging = false;
                _leftDown = false;
                RebuildLayout();
                Invalidate();
            }

            public void RefreshTheme()
            {
                _bgColor = SystemColors.ControlBackground;
                _textColor = SystemColors.ControlText;
                try
                {
                    if (ThemeSettings.Content != null)
                    {
                        _bgColor = ThemeSettings.Content.Background;
                        if (ThemeSettings.Content.Text != null)
                        {
                            _textColor = ThemeSettings.Content.Text.Enabled;
                        }
                    }
                }
                catch
                {
                }

                float lum = 0.299f * _bgColor.R + 0.587f * _bgColor.G + 0.114f * _bgColor.B;
                _isDark = lum < 0.5f;
                BackgroundColor = _bgColor;

                if (_isDark)
                {
                    _hoverBg = Color.FromArgb(255, 255, 255, 28);
                    _pressBg = Color.FromArgb(255, 255, 255, 48);
                    _borderColor = Color.FromArgb(255, 255, 255, 22);
                    _syncTextColor = Color.FromArgb(130, 185, 250);
                    _badgeBg = Color.FromArgb(255, 255, 255, 26);
                    _badgeText = Color.FromArgb(195, 200, 208);
                    _insertLineColor = Color.FromArgb(90, 165, 245);
                    _dragGhostBg = Color.FromArgb(90, 155, 235, 55);
                }
                else
                {
                    _hoverBg = Color.FromArgb(0, 0, 0, 15);
                    _pressBg = Color.FromArgb(0, 0, 0, 30);
                    _borderColor = Color.FromArgb(0, 0, 0, 18);
                    _syncTextColor = Color.FromArgb(36, 108, 196);
                    _badgeBg = Color.FromArgb(0, 0, 0, 14);
                    _badgeText = Color.FromArgb(110, 116, 124);
                    _insertLineColor = Color.FromArgb(46, 125, 220);
                    _dragGhostBg = Color.FromArgb(50, 125, 220, 38);
                }

                RebuildLayout();
                Invalidate();
            }

            private static Color GetAccent(string key)
            {
                if (key == "Orange") return Color.FromArgb(230, 154, 72);
                if (key == "Blue") return Color.FromArgb(84, 150, 226);
                if (key == "Green") return Color.FromArgb(82, 174, 118);
                if (key == "Teal") return Color.FromArgb(66, 172, 174);
                if (key == "Purple") return Color.FromArgb(152, 122, 212);
                if (key == "Red") return Color.FromArgb(220, 92, 86);
                return Color.FromArgb(120, 130, 145);
            }

            public void RebuildLayout()
            {
                float width = (_hostScroll != null && _hostScroll.ClientSize.Width > 0) ? _hostScroll.ClientSize.Width : (ClientSize.Width > 0 ? ClientSize.Width : 200f);
                float hostHeight = (_hostScroll != null && _hostScroll.ClientSize.Height > 0) ? _hostScroll.ClientSize.Height : 360f;
                if (width < 40f) width = 40f;

                _buttons.Clear();
                _horizontalMode = (width > hostHeight * 1.4f && width >= 260f);

                float padX = 5f;
                float padY = 4f;
                float gap = 4f;

                if (_horizontalMode)
                {
                    float x = padX;
                    float y = padY;
                    float btnH = 26f;

                    for (int i = 0; i < _visibleTools.Count; i++)
                    {
                        ToolButtonDef tool = _visibleTools[i];
                        string label = _settings.GetDisplayName(tool);
                        string alias = GetAlias(tool.CommandName);
                        float bw = EstimateButtonWidth(label, true, alias);
                        if (x + bw > width - padX && x > padX)
                        {
                            x = padX;
                            y += btnH + gap;
                        }

                        ButtonRect br = new ButtonRect();
                        br.Tool = tool;
                        br.ToolIndex = i;
                        br.SpecialKind = 0;
                        br.Label = label;
                        br.Alias = alias;
                        br.ToolTip = BuildToolTip(label, tool, alias);
                        br.Accent = GetAccent(tool.ColorKey);
                        br.Rect = new RectangleF(x, y, bw, btnH);
                        _buttons.Add(br);
                        x += bw + gap;
                    }

                    string setLabel = "⚙ 设置";
                    float setW = EstimateButtonWidth(setLabel, false, "") + 4f;
                    if (x + setW > width - padX && x > padX)
                    {
                        x = padX;
                        y += btnH + gap;
                    }
                    ButtonRect setBr = new ButtonRect();
                    setBr.ToolIndex = -1;
                    setBr.SpecialKind = 2;
                    setBr.Label = setLabel;
                    setBr.Alias = "";
                    setBr.ToolTip = "设置放平排版参数、管理显示按钮与恢复默认顺序";
                    setBr.Accent = _syncTextColor;
                    setBr.Rect = new RectangleF(x, y, setW, btnH);
                    _buttons.Add(setBr);
                    x += setW + gap;

                    string syncLabel = "导入常用命令";
                    float sw = EstimateButtonWidth(syncLabel, false, "") + 6f;
                    if (x + sw > width - padX && x > padX)
                    {
                        x = padX;
                        y += btnH + gap;
                    }
                    ButtonRect syncBr = new ButtonRect();
                    syncBr.ToolIndex = -1;
                    syncBr.SpecialKind = 1;
                    syncBr.Label = syncLabel;
                    syncBr.Alias = "";
                    syncBr.ToolTip = "一键将工具添加到左侧「常用命令」面板（自动备份）";
                    syncBr.Accent = _syncTextColor;
                    syncBr.Rect = new RectangleF(x, y, sw, btnH);
                    _buttons.Add(syncBr);

                    _totalHeight = y + btnH + 10f;
                }
                else
                {
                    float y = padY;
                    float rowH = 28f;
                    float bw = Math.Max(40f, width - padX * 2f);

                    for (int i = 0; i < _visibleTools.Count; i++)
                    {
                        ToolButtonDef tool = _visibleTools[i];
                        string label = _settings.GetDisplayName(tool);
                        string alias = GetAlias(tool.CommandName);

                        ButtonRect br = new ButtonRect();
                        br.Tool = tool;
                        br.ToolIndex = i;
                        br.SpecialKind = 0;
                        br.Label = label;
                        br.Alias = alias;
                        br.ToolTip = BuildToolTip(label, tool, alias);
                        br.Accent = GetAccent(tool.ColorKey);
                        br.Rect = new RectangleF(padX, y, bw, rowH);
                        _buttons.Add(br);
                        y += rowH + 2f;
                    }

                    y += 6f;
                    ButtonRect setBr = new ButtonRect();
                    setBr.ToolIndex = -1;
                    setBr.SpecialKind = 2;
                    setBr.Label = "⚙ 设置";
                    setBr.Alias = "";
                    setBr.ToolTip = "设置放平排版参数、管理显示按钮与恢复默认顺序";
                    setBr.Accent = _syncTextColor;
                    setBr.Rect = new RectangleF(padX, y, bw, 27f);
                    _buttons.Add(setBr);
                    y += 29f;

                    ButtonRect syncBr = new ButtonRect();
                    syncBr.ToolIndex = -1;
                    syncBr.SpecialKind = 1;
                    syncBr.Label = "↗ 导入到常用命令";
                    syncBr.Alias = "";
                    syncBr.ToolTip = "一键将工具添加到左侧「常用命令」面板（自动备份）";
                    syncBr.Accent = _syncTextColor;
                    syncBr.Rect = new RectangleF(padX, y, bw, 27f);
                    _buttons.Add(syncBr);

                    _totalHeight = y + 36f;
                }

                Height = (int)Math.Ceiling(Math.Max(_totalHeight, Math.Max(hostHeight - 2f, 100f)));
            }

            private string GetAlias(string cmdName)
            {
                string a;
                if (_displayAliases.TryGetValue(cmdName, out a) && !string.IsNullOrWhiteSpace(a))
                {
                    return a.Trim();
                }
                return "";
            }

            private static string BuildToolTip(string label, ToolButtonDef tool, string alias)
            {
                string tip = label + "\n" + tool.Description + "\n命令：" + tool.CommandName;
                if (!string.IsNullOrEmpty(alias))
                {
                    tip += "\n快捷键（别名）：" + alias;
                }
                tip += "\n（按住拖动可调整顺序，右键可设快捷键/改名）";
                return tip;
            }

            private static float EstimateButtonWidth(string text, bool hasAccent, string alias)
            {
                float w = 0f;
                for (int i = 0; i < text.Length; i++)
                {
                    w += text[i] > 127 ? 13.5f : 7.5f;
                }
                if (!string.IsNullOrEmpty(alias))
                {
                    w += 10f;
                    for (int i = 0; i < alias.Length; i++)
                    {
                        w += alias[i] > 127 ? 11.0f : 6.2f;
                    }
                }
                return w + (hasAccent ? 20f : 14f);
            }

            private int HitTest(PointF pt)
            {
                for (int i = 0; i < _buttons.Count; i++)
                {
                    if (_buttons[i].Rect.Contains(pt))
                    {
                        return i;
                    }
                }
                return -1;
            }

            private int HitTestInsertToolIndex(PointF pt)
            {
                List<ButtonRect> toolRects = new List<ButtonRect>();
                for (int i = 0; i < _buttons.Count; i++)
                {
                    if (_buttons[i].SpecialKind == 0)
                    {
                        toolRects.Add(_buttons[i]);
                    }
                }
                if (toolRects.Count == 0) return 0;

                if (!_horizontalMode)
                {
                    for (int i = 0; i < toolRects.Count; i++)
                    {
                        RectangleF r = toolRects[i].Rect;
                        if (pt.Y < r.Y + r.Height * 0.5f)
                        {
                            return toolRects[i].ToolIndex;
                        }
                    }
                    return toolRects.Count;
                }

                // 横排流式模式：先找鼠标所在行，再按按钮水平中线判断插在左/右
                for (int i = 0; i < toolRects.Count; i++)
                {
                    RectangleF r = toolRects[i].Rect;
                    if (pt.Y >= r.Y - 3f && pt.Y <= r.Y + r.Height + 3f)
                    {
                        if (pt.X < r.X + r.Width * 0.5f)
                        {
                            return toolRects[i].ToolIndex;
                        }
                        // 如果这是本行最后一个按钮，插在其后
                        bool isLastInRow = (i == toolRects.Count - 1) || (Math.Abs(toolRects[i + 1].Rect.Y - r.Y) > 4f);
                        if (isLastInRow)
                        {
                            return toolRects[i].ToolIndex + 1;
                        }
                    }
                    else if (pt.Y < r.Y)
                    {
                        return toolRects[i].ToolIndex;
                    }
                }
                return toolRects.Count;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                float w = Math.Max(ClientSize.Width, 60f);
                g.FillRectangle(_bgColor, 0, 0, w, Math.Max(ClientSize.Height, _totalHeight));

                SolidBrush textBrush = new SolidBrush(_textColor);
                SolidBrush syncBrush = new SolidBrush(_syncTextColor);
                SolidBrush hoverBrush = new SolidBrush(_hoverBg);
                SolidBrush pressBrush = new SolidBrush(_pressBg);
                SolidBrush badgeBgBrush = new SolidBrush(_badgeBg);
                SolidBrush badgeTextBrush = new SolidBrush(_badgeText);
                Pen borderPen = new Pen(_borderColor, 1f);

                try
                {
                    SizeF sample = g.MeasureString(_font, "中");

                    for (int i = 0; i < _buttons.Count; i++)
                    {
                        ButtonRect br = _buttons[i];
                        RectangleF r = br.Rect;

                        if (i == _pressIdx && !_isDragging)
                        {
                            g.FillRectangle(pressBrush, r);
                        }
                        else if (i == _hoverIdx && !_isDragging)
                        {
                            g.FillRectangle(hoverBrush, r);
                        }

                        g.DrawRectangle(borderPen, r);

                        if (br.SpecialKind == 0)
                        {
                            g.FillRectangle(br.Accent, r.X + 2f, r.Y + 4f, 3f, Math.Max(8f, r.Height - 8f));

                            float reservedRight = 4f;
                            bool showAlias = !string.IsNullOrEmpty(br.Alias) && (_horizontalMode || r.Width >= 105f);
                            if (showAlias)
                            {
                                SizeF aSize = g.MeasureString(_aliasFont, br.Alias);
                                float badgeW = Math.Max(18f, Math.Min(aSize.Width + 8f, r.Width * 0.38f));
                                float badgeH = Math.Min(r.Height - 8f, aSize.Height + 3f);
                                float badgeX = r.X + r.Width - badgeW - 4f;
                                float badgeY = r.Y + (r.Height - badgeH) * 0.5f;

                                g.FillRectangle(badgeBgBrush, badgeX, badgeY, badgeW, badgeH);
                                g.DrawText(
                                    _aliasFont,
                                    badgeTextBrush,
                                    new RectangleF(badgeX + 1f, badgeY + (badgeH - aSize.Height) * 0.5f - 0.5f, badgeW - 2f, aSize.Height + 2f),
                                    br.Alias,
                                    FormattedTextWrapMode.None,
                                    FormattedTextAlignment.Center,
                                    FormattedTextTrimming.CharacterEllipsis);

                                reservedRight = badgeW + 8f;
                            }

                            float ty = r.Y + (r.Height - sample.Height) * 0.5f - 0.5f;
                            g.DrawText(
                                _font,
                                textBrush,
                                new RectangleF(r.X + 9f, ty, Math.Max(10f, r.Width - 9f - reservedRight), sample.Height + 2f),
                                br.Label,
                                FormattedTextWrapMode.None,
                                FormattedTextAlignment.Left,
                                FormattedTextTrimming.CharacterEllipsis);

                            if (_isDragging && br.ToolIndex == _dragToolIdx)
                            {
                                g.FillRectangle(Color.FromArgb(_bgColor.Rb, _bgColor.Gb, _bgColor.Bb, 130), r);
                            }
                        }
                        else
                        {
                            float ty = r.Y + (r.Height - sample.Height) * 0.5f - 0.5f;
                            g.DrawText(
                                _font,
                                syncBrush,
                                new RectangleF(r.X + 4f, ty, Math.Max(10f, r.Width - 8f), sample.Height + 2f),
                                br.Label,
                                FormattedTextWrapMode.None,
                                FormattedTextAlignment.Center,
                                FormattedTextTrimming.CharacterEllipsis);
                        }
                    }

                    // 绘制拖拽插入指示线与跟随提示条
                    if (_isDragging && _dragToolIdx >= 0 && _dragToolIdx < _visibleTools.Count)
                    {
                        DrawDragIndicator(g, textBrush);
                    }
                }
                finally
                {
                    textBrush.Dispose();
                    syncBrush.Dispose();
                    hoverBrush.Dispose();
                    pressBrush.Dispose();
                    badgeBgBrush.Dispose();
                    badgeTextBrush.Dispose();
                    borderPen.Dispose();
                }
            }

            private void DrawDragIndicator(Graphics g, SolidBrush textBrush)
            {
                List<ButtonRect> toolRects = new List<ButtonRect>();
                for (int i = 0; i < _buttons.Count; i++)
                {
                    if (_buttons[i].SpecialKind == 0) toolRects.Add(_buttons[i]);
                }
                if (toolRects.Count == 0) return;

                using (Pen linePen = new Pen(_insertLineColor, 2.5f))
                {
                    if (!_horizontalMode)
                    {
                        float y = 4f;
                        if (_dragInsertToolIdx >= 0 && _dragInsertToolIdx < toolRects.Count)
                        {
                            y = toolRects[_dragInsertToolIdx].Rect.Y - 1f;
                        }
                        else
                        {
                            RectangleF last = toolRects[toolRects.Count - 1].Rect;
                            y = last.Y + last.Height + 1f;
                        }
                        float x0 = toolRects[0].Rect.X;
                        float x1 = x0 + toolRects[0].Rect.Width;
                        g.DrawLine(linePen, x0, y, x1, y);
                        g.FillRectangle(_insertLineColor, x0 - 2f, y - 3f, 6f, 6f);
                    }
                    else
                    {
                        RectangleF refR;
                        float lx;
                        if (_dragInsertToolIdx >= 0 && _dragInsertToolIdx < toolRects.Count)
                        {
                            refR = toolRects[_dragInsertToolIdx].Rect;
                            lx = refR.X - 2f;
                        }
                        else
                        {
                            refR = toolRects[toolRects.Count - 1].Rect;
                            lx = refR.X + refR.Width + 2f;
                        }
                        g.DrawLine(linePen, lx, refR.Y, lx, refR.Y + refR.Height);
                    }
                }

                string ghostText = _settings.GetDisplayName(_visibleTools[_dragToolIdx]);
                float gx = Math.Max(4f, Math.Min(ClientSize.Width - 90f, _curPos.X - 36f));
                float gy = Math.Max(2f, Math.Min(_totalHeight - 24f, _curPos.Y - 12f));
                g.FillRectangle(_dragGhostBg, gx, gy, 88f, 22f);
                g.DrawText(
                    _font,
                    textBrush,
                    new RectangleF(gx + 6f, gy + 3f, 76f, 16f),
                    ghostText,
                    FormattedTextWrapMode.None,
                    FormattedTextAlignment.Left,
                    FormattedTextTrimming.CharacterEllipsis);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                int idx = HitTest(e.Location);

                if (e.Buttons == MouseButtons.Alternate)
                {
                    ShowContextMenu(idx, e.Location);
                    e.Handled = true;
                    return;
                }

                if (e.Buttons == MouseButtons.Primary)
                {
                    _leftDown = true;
                    _downPos = e.Location;
                    _curPos = e.Location;
                    _pressIdx = idx;
                    _isDragging = false;
                    if (idx >= 0 && idx < _buttons.Count && _buttons[idx].SpecialKind == 0)
                    {
                        _dragToolIdx = _buttons[idx].ToolIndex;
                        _dragInsertToolIdx = _dragToolIdx;
                    }
                    else
                    {
                        _dragToolIdx = -1;
                        _dragInsertToolIdx = -1;
                    }
                    Invalidate();
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                _curPos = e.Location;

                if (_leftDown && _dragToolIdx >= 0)
                {
                    float dx = Math.Abs(e.Location.X - _downPos.X);
                    float dy = Math.Abs(e.Location.Y - _downPos.Y);
                    if (!_isDragging && (dx > 6f || dy > 6f))
                    {
                        _isDragging = true;
                        Cursor = Cursors.Move;
                    }

                    if (_isDragging)
                    {
                        _dragInsertToolIdx = HitTestInsertToolIndex(e.Location);
                        AutoScrollDuringDrag(e.Location.Y);
                        Invalidate();
                        return;
                    }
                }

                int idx = HitTest(e.Location);
                if (idx != _hoverIdx)
                {
                    _hoverIdx = idx;
                    ToolTip = (idx >= 0 && idx < _buttons.Count) ? _buttons[idx].ToolTip : "";
                    Invalidate();
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (e.Buttons != MouseButtons.Primary) return;

                bool wasDragging = _isDragging;
                int srcToolIdx = _dragToolIdx;
                int insToolIdx = _dragInsertToolIdx;
                int pressed = _pressIdx;
                int upIdx = HitTest(e.Location);

                _leftDown = false;
                _isDragging = false;
                _pressIdx = -1;
                _dragToolIdx = -1;
                _dragInsertToolIdx = -1;
                Cursor = Cursors.Default;
                Invalidate();

                if (wasDragging)
                {
                    if (srcToolIdx >= 0 && insToolIdx >= 0 && insToolIdx != srcToolIdx && insToolIdx != srcToolIdx + 1)
                    {
                        if (ReorderRequested != null) ReorderRequested(srcToolIdx, insToolIdx);
                    }
                    return;
                }

                if (pressed >= 0 && pressed == upIdx && pressed < _buttons.Count)
                {
                    ButtonRect br = _buttons[pressed];
                    if (br.SpecialKind == 1)
                    {
                        if (SyncClicked != null) SyncClicked();
                    }
                    else if (br.SpecialKind == 2)
                    {
                        if (SettingsClicked != null) SettingsClicked();
                    }
                    else if (br.Tool != null)
                    {
                        if (ToolClicked != null) ToolClicked(br.Tool);
                    }
                }
            }

            protected override void OnMouseLeave(MouseEventArgs e)
            {
                base.OnMouseLeave(e);
                if (!_isDragging)
                {
                    _hoverIdx = -1;
                    _pressIdx = -1;
                    Invalidate();
                }
            }

            private void AutoScrollDuringDrag(float yInControl)
            {
                if (_hostScroll == null) return;
                int scrollY = _hostScroll.ScrollPosition.Y;
                int viewH = _hostScroll.ClientSize.Height;
                if (viewH <= 0) return;

                float relY = yInControl - scrollY;
                if (relY < 24f && scrollY > 0)
                {
                    _hostScroll.ScrollPosition = new Point(0, Math.Max(0, scrollY - 12));
                }
                else if (relY > viewH - 24f && scrollY + viewH < _totalHeight)
                {
                    _hostScroll.ScrollPosition = new Point(0, Math.Min((int)_totalHeight, scrollY + 12));
                }
            }

            private void ShowContextMenu(int idx, PointF location)
            {
                ContextMenu menu = new ContextMenu();

                if (idx >= 0 && idx < _buttons.Count && _buttons[idx].SpecialKind == 0 && _buttons[idx].Tool != null)
                {
                    ButtonRect br = _buttons[idx];
                    ToolButtonDef tool = br.Tool;
                    string alias = br.Alias;

                    ButtonMenuItem editItem = new ButtonMenuItem();
                    editItem.Text = "设置快捷键 / 改名...";
                    editItem.Click += delegate
                    {
                        if (EditToolRequested != null) EditToolRequested(tool, alias);
                    };
                    menu.Items.Add(editItem);

                    menu.Items.Add(new SeparatorMenuItem());

                    ButtonMenuItem upItem = new ButtonMenuItem();
                    upItem.Text = "上移";
                    upItem.Enabled = br.ToolIndex > 0;
                    upItem.Click += delegate
                    {
                        if (MoveRelativeRequested != null) MoveRelativeRequested(tool, -1);
                    };
                    menu.Items.Add(upItem);

                    ButtonMenuItem downItem = new ButtonMenuItem();
                    downItem.Text = "下移";
                    downItem.Enabled = br.ToolIndex < _visibleTools.Count - 1;
                    downItem.Click += delegate
                    {
                        if (MoveRelativeRequested != null) MoveRelativeRequested(tool, 1);
                    };
                    menu.Items.Add(downItem);

                    ButtonMenuItem hideItem = new ButtonMenuItem();
                    hideItem.Text = "隐藏此按钮";
                    hideItem.Click += delegate
                    {
                        if (HideToolRequested != null) HideToolRequested(tool);
                    };
                    menu.Items.Add(hideItem);

                    menu.Items.Add(new SeparatorMenuItem());
                }

                ButtonMenuItem setItem = new ButtonMenuItem();
                setItem.Text = "⚙ 设置...";
                setItem.Click += delegate
                {
                    if (SettingsClicked != null) SettingsClicked();
                };
                menu.Items.Add(setItem);

                ButtonMenuItem resetItem = new ButtonMenuItem();
                resetItem.Text = "恢复默认顺序与全部显示";
                resetItem.Click += delegate
                {
                    if (ResetLayoutRequested != null) ResetLayoutRequested();
                };
                menu.Items.Add(resetItem);

                menu.Show(this, location);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    if (_font != null) { _font.Dispose(); _font = null; }
                    if (_aliasFont != null) { _aliasFont.Dispose(); _aliasFont = null; }
                }
                base.Dispose(disposing);
            }
        }

        private readonly Scrollable _scroll;
        private readonly BoardToolsDrawable _canvas;
        private BoardSettings _settings;
        private List<ToolButtonDef> _visibleTools = new List<ToolButtonDef>();

        public BoardToolsPanel()
        {
            Padding = new Padding(0);

            _scroll = new Scrollable();
            _scroll.Border = BorderType.None;
            _scroll.ExpandContentWidth = true;
            _scroll.ExpandContentHeight = false;

            _canvas = new BoardToolsDrawable(_scroll);
            _canvas.ToolClicked += OnToolClicked;
            _canvas.SyncClicked += OnSyncClicked;
            _canvas.SettingsClicked += OnSettingsClicked;
            _canvas.EditToolRequested += OnEditToolRequested;
            _canvas.MoveRelativeRequested += OnMoveRelativeRequested;
            _canvas.HideToolRequested += OnHideToolRequested;
            _canvas.ResetLayoutRequested += OnResetLayoutRequested;
            _canvas.ReorderRequested += OnReorderRequested;

            _scroll.Content = _canvas;
            _scroll.SizeChanged += delegate
            {
                _canvas.RebuildLayout();
                _canvas.Invalidate();
            };

            Content = _scroll;
            ReloadFromSettings();
        }

        private void ReloadFromSettings()
        {
            _settings = BoardSettings.Load();
            _visibleTools = _settings.GetOrderedTools(false);

            Dictionary<string, string> displayAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _visibleTools.Count; i++)
            {
                ToolButtonDef tool = _visibleTools[i];
                ToolPref p = _settings.GetPref(tool.CommandName);
                if (p != null && !string.IsNullOrWhiteSpace(p.Alias))
                {
                    displayAliases[tool.CommandName] = p.Alias.Trim();
                }
                else
                {
                    string found = BoardAliasHelper.FindAliasForCommand(tool.CommandName);
                    if (!string.IsNullOrEmpty(found))
                    {
                        displayAliases[tool.CommandName] = found;
                    }
                }
            }

            _canvas.ApplyData(_settings, _visibleTools, displayAliases);
        }

        private void PersistOrderFromVisible(List<ToolButtonDef> newVisibleOrder)
        {
            List<ToolButtonDef> fullOrder = new List<ToolButtonDef>();
            HashSet<string> added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < newVisibleOrder.Count; i++)
            {
                if (added.Add(newVisibleOrder[i].CommandName))
                {
                    fullOrder.Add(newVisibleOrder[i]);
                }
            }

            List<ToolButtonDef> all = _settings.GetOrderedTools(true);
            for (int i = 0; i < all.Count; i++)
            {
                if (added.Add(all[i].CommandName))
                {
                    fullOrder.Add(all[i]);
                }
            }

            _settings.ToolOrder = new List<string>();
            for (int i = 0; i < fullOrder.Count; i++)
            {
                _settings.ToolOrder.Add(fullOrder[i].CommandName);
            }
            BoardSettings.Save(_settings);
            ReloadFromSettings();
        }

        private void OnReorderRequested(int srcVisibleIdx, int insertVisibleIdx)
        {
            if (srcVisibleIdx < 0 || srcVisibleIdx >= _visibleTools.Count) return;
            List<ToolButtonDef> list = new List<ToolButtonDef>(_visibleTools);
            ToolButtonDef moving = list[srcVisibleIdx];
            list.RemoveAt(srcVisibleIdx);
            if (insertVisibleIdx > srcVisibleIdx) insertVisibleIdx--;
            if (insertVisibleIdx < 0) insertVisibleIdx = 0;
            if (insertVisibleIdx > list.Count) insertVisibleIdx = list.Count;
            list.Insert(insertVisibleIdx, moving);
            PersistOrderFromVisible(list);
        }

        private void OnMoveRelativeRequested(ToolButtonDef tool, int delta)
        {
            int idx = -1;
            for (int i = 0; i < _visibleTools.Count; i++)
            {
                if (string.Equals(_visibleTools[i].CommandName, tool.CommandName, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            if (idx < 0) return;
            int target = idx + delta;
            if (target < 0 || target >= _visibleTools.Count) return;

            List<ToolButtonDef> list = new List<ToolButtonDef>(_visibleTools);
            ToolButtonDef moving = list[idx];
            list.RemoveAt(idx);
            list.Insert(target, moving);
            PersistOrderFromVisible(list);
        }

        private void OnEditToolRequested(ToolButtonDef tool, string currentAlias)
        {
            EditToolButtonDialog dlg = new EditToolButtonDialog(tool, _settings, currentAlias);
            if (dlg.ShowModal(RhinoEtoApp.MainWindow))
            {
                ToolPref pref = _settings.EnsurePref(tool.CommandName);
                pref.CustomName = dlg.ResultCustomName;
                pref.Alias = dlg.ResultAlias;
                BoardSettings.Save(_settings);

                if (dlg.ShouldSyncAlias)
                {
                    string oldAlias = currentAlias == null ? "" : currentAlias.Trim();
                    string newAlias = dlg.ResultAlias == null ? "" : dlg.ResultAlias.Trim();
                    if (!string.IsNullOrEmpty(oldAlias) && !string.Equals(oldAlias, newAlias, StringComparison.OrdinalIgnoreCase))
                    {
                        string oldMacro;
                        if (BoardAliasHelper.TryGetMacro(oldAlias, out oldMacro))
                        {
                            string oldNorm = BoardAliasHelper.NormalizeCommandToken(oldMacro);
                            string targetNorm = BoardAliasHelper.NormalizeCommandToken(tool.CommandName);
                            if (string.Equals(oldNorm, targetNorm, StringComparison.OrdinalIgnoreCase))
                            {
                                BoardAliasHelper.DeleteAlias(oldAlias);
                            }
                        }
                    }

                    if (!string.IsNullOrEmpty(newAlias))
                    {
                        BoardAliasHelper.SetAlias(newAlias, "! _" + tool.CommandName);
                    }
                }
                ReloadFromSettings();
            }
        }

        private void OnHideToolRequested(ToolButtonDef tool)
        {
            ToolPref pref = _settings.EnsurePref(tool.CommandName);
            pref.Hidden = true;
            BoardSettings.Save(_settings);
            ReloadFromSettings();
        }

        private void OnResetLayoutRequested()
        {
            _settings.ResetLayoutAndVisibility();
            BoardSettings.Save(_settings);
            ReloadFromSettings();
        }

        private void OnSettingsClicked()
        {
            BoardSettingsDialog dlg = new BoardSettingsDialog(BoardSettings.Load());
            if (dlg.ShowModal(RhinoEtoApp.MainWindow))
            {
                ReloadFromSettings();
            }
        }

        private static void OnToolClicked(ToolButtonDef tool)
        {
            string script = "! _" + tool.CommandName;
            try
            {
                RhinoApp.InvokeOnUiThread((Action)delegate
                {
                    try
                    {
                        RhinoDoc doc = RhinoDoc.ActiveDoc;
                        if (doc != null)
                        {
                            RhinoApp.RunScript(doc.RuntimeSerialNumber, script, true);
                        }
                        else
                        {
                            RhinoApp.RunScript(script, true);
                        }
                    }
                    catch (Exception ex)
                    {
                        RhinoApp.WriteLine("[板材工具箱] 执行失败：" + ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine("[板材工具箱] 调度失败：" + ex.Message);
            }
        }

        private static void OnSyncClicked()
        {
            string msg;
            QuickCmdSyncHelper.SyncToQuickCmd(out msg);
            MessageBox.Show(RhinoEtoApp.MainWindow, msg, "同步到常用命令");
        }

        public void PanelShown(uint documentSerialNumber, ShowPanelReason reason)
        {
            _canvas.RefreshTheme();
            ReloadFromSettings();
        }

        public void PanelHidden(uint documentSerialNumber, ShowPanelReason reason)
        {
        }

        public void PanelClosing(uint documentSerialNumber, bool onCloseDocument)
        {
        }
    }
}

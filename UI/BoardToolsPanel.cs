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
    /// 停靠顶部/底部时自动横向流式排开，停靠左侧/右侧时自动竖向单列排列
    /// </summary>
    [Guid("5B92E7D1-48F3-4A6C-9D21-8E04C3B6F1A2")]
    public class BoardToolsPanel : Panel, IPanel
    {
        public static readonly Guid PanelId = typeof(BoardToolsPanel).GUID;

        private sealed class ButtonRect
        {
            public ToolButtonDef Tool;
            public int SpecialKind; // 0=工具, 1=导入常用命令, 2=设置
            public RectangleF Rect;
            public string Label;
            public string ToolTip;
            public Color Accent;
        }

        private sealed class BoardToolsDrawable : Drawable
        {
            private readonly List<ButtonRect> _buttons = new List<ButtonRect>();
            private Color _bgColor;
            private Color _textColor;
            private Color _hoverBg;
            private Color _pressBg;
            private Color _borderColor;
            private Color _syncTextColor;
            private Font _font;
            private int _hoverIdx = -1;
            private int _pressIdx = -1;
            private bool _isDark = false;

            public event Action<ToolButtonDef> ToolClicked;
            public event Action SyncClicked;
            public event Action SettingsClicked;

            public BoardToolsDrawable()
            {
                try
                {
                    string fontFamily = RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                        ? "PingFang SC"
                        : "Microsoft YaHei UI";
                    _font = new Font(fontFamily, 9.5f);
                }
                catch
                {
                    _font = SystemFonts.Default(9.5f);
                }
                RefreshTheme();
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
                }
                else
                {
                    _hoverBg = Color.FromArgb(0, 0, 0, 15);
                    _pressBg = Color.FromArgb(0, 0, 0, 30);
                    _borderColor = Color.FromArgb(0, 0, 0, 18);
                    _syncTextColor = Color.FromArgb(36, 108, 196);
                }

                RebuildLayout(ClientSize.Width > 0 ? ClientSize.Width : 220, ClientSize.Height > 0 ? ClientSize.Height : 360);
                Invalidate();
            }

            private static Color GetAccent(string key)
            {
                if (key == "Orange") return Color.FromArgb(230, 154, 72);
                if (key == "Blue") return Color.FromArgb(84, 150, 226);
                if (key == "Green") return Color.FromArgb(82, 174, 118);
                if (key == "Teal") return Color.FromArgb(66, 172, 174);
                if (key == "Purple") return Color.FromArgb(152, 122, 212);
                return Color.FromArgb(120, 130, 145);
            }

            protected override void OnSizeChanged(EventArgs e)
            {
                base.OnSizeChanged(e);
                RebuildLayout(ClientSize.Width, ClientSize.Height);
                Invalidate();
            }

            public void RebuildLayout(float width, float height)
            {
                _buttons.Clear();
                if (width < 40f) width = 40f;

                bool horizontalMode = (width > height * 1.4f && width >= 260f);

                float padX = 5f;
                float padY = 4f;
                float gap = 4f;

                if (horizontalMode)
                {
                    float x = padX;
                    float y = padY;
                    float btnH = 26f;

                    for (int i = 0; i < QuickCmdSyncHelper.AllTools.Length; i++)
                    {
                        ToolButtonDef tool = QuickCmdSyncHelper.AllTools[i];
                        float bw = EstimateButtonWidth(tool.Name, true);
                        if (x + bw > width - padX && x > padX)
                        {
                            x = padX;
                            y += btnH + gap;
                        }

                        ButtonRect br = new ButtonRect();
                        br.Tool = tool;
                        br.SpecialKind = 0;
                        br.Label = tool.Name;
                        br.ToolTip = tool.Name + "\n" + tool.Description + "\n命令：" + tool.CommandName;
                        br.Accent = GetAccent(tool.ColorKey);
                        br.Rect = new RectangleF(x, y, bw, btnH);
                        _buttons.Add(br);
                        x += bw + gap;
                    }

                    string setLabel = "⚙ 设置";
                    float setW = EstimateButtonWidth(setLabel, false) + 4f;
                    if (x + setW > width - padX && x > padX)
                    {
                        x = padX;
                        y += btnH + gap;
                    }
                    ButtonRect setBr = new ButtonRect();
                    setBr.SpecialKind = 2;
                    setBr.Label = setLabel;
                    setBr.ToolTip = "设置默认放平与排版参数（保留原模型、孤立当前块、间距、每行数量等）";
                    setBr.Accent = _syncTextColor;
                    setBr.Rect = new RectangleF(x, y, setW, btnH);
                    _buttons.Add(setBr);
                    x += setW + gap;

                    string syncLabel = "导入常用命令";
                    float sw = EstimateButtonWidth(syncLabel, false) + 6f;
                    if (x + sw > width - padX && x > padX)
                    {
                        x = padX;
                        y += btnH + gap;
                    }
                    ButtonRect syncBr = new ButtonRect();
                    syncBr.SpecialKind = 1;
                    syncBr.Label = syncLabel;
                    syncBr.ToolTip = "一键将以上 11 个工具添加到左侧「常用命令」面板（自动备份并升级旧脚本路径）";
                    syncBr.Accent = _syncTextColor;
                    syncBr.Rect = new RectangleF(x, y, sw, btnH);
                    _buttons.Add(syncBr);
                }
                else
                {
                    float y = padY;
                    float rowH = 28f;
                    float bw = Math.Max(40f, width - padX * 2f);

                    for (int i = 0; i < QuickCmdSyncHelper.AllTools.Length; i++)
                    {
                        ToolButtonDef tool = QuickCmdSyncHelper.AllTools[i];
                        ButtonRect br = new ButtonRect();
                        br.Tool = tool;
                        br.SpecialKind = 0;
                        br.Label = tool.Name;
                        br.ToolTip = tool.Name + "\n" + tool.Description + "\n命令：" + tool.CommandName;
                        br.Accent = GetAccent(tool.ColorKey);
                        br.Rect = new RectangleF(padX, y, bw, rowH);
                        _buttons.Add(br);
                        y += rowH + 2f;
                    }

                    y += 6f;
                    ButtonRect setBr = new ButtonRect();
                    setBr.SpecialKind = 2;
                    setBr.Label = "⚙ 设置";
                    setBr.ToolTip = "设置默认放平与排版参数（保留原模型、孤立当前块、间距、每行数量等）";
                    setBr.Accent = _syncTextColor;
                    setBr.Rect = new RectangleF(padX, y, bw, 27f);
                    _buttons.Add(setBr);
                    y += 29f;

                    ButtonRect syncBr = new ButtonRect();
                    syncBr.SpecialKind = 1;
                    syncBr.Label = "↗ 导入到常用命令";
                    syncBr.ToolTip = "一键将以上 11 个工具添加到左侧「常用命令」面板（自动备份并升级旧脚本路径）";
                    syncBr.Accent = _syncTextColor;
                    syncBr.Rect = new RectangleF(padX, y, bw, 27f);
                    _buttons.Add(syncBr);
                }
            }

            private static float EstimateButtonWidth(string text, bool hasAccent)
            {
                float w = 0f;
                for (int i = 0; i < text.Length; i++)
                {
                    w += text[i] > 127 ? 13.5f : 7.5f;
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

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.FillRectangle(_bgColor, 0, 0, ClientSize.Width, ClientSize.Height);

                using (SolidBrush textBrush = new SolidBrush(_textColor))
                using (SolidBrush syncBrush = new SolidBrush(_syncTextColor))
                using (SolidBrush hoverBrush = new SolidBrush(_hoverBg))
                using (SolidBrush pressBrush = new SolidBrush(_pressBg))
                using (Pen borderPen = new Pen(_borderColor, 1f))
                {
                    SizeF sample = g.MeasureString(_font, "中");

                    for (int i = 0; i < _buttons.Count; i++)
                    {
                        ButtonRect br = _buttons[i];
                        RectangleF r = br.Rect;

                        if (i == _pressIdx)
                        {
                            g.FillRectangle(pressBrush, r);
                        }
                        else if (i == _hoverIdx)
                        {
                            g.FillRectangle(hoverBrush, r);
                        }

                        g.DrawRectangle(borderPen, r);

                        if (br.SpecialKind == 0)
                        {
                            g.FillRectangle(br.Accent, r.X + 2f, r.Y + 4f, 3f, Math.Max(8f, r.Height - 8f));
                            float ty = r.Y + (r.Height - sample.Height) * 0.5f - 0.5f;
                            g.DrawText(
                                _font,
                                textBrush,
                                new RectangleF(r.X + 9f, ty, Math.Max(10f, r.Width - 13f), sample.Height + 2f),
                                br.Label,
                                FormattedTextWrapMode.None,
                                FormattedTextAlignment.Left,
                                FormattedTextTrimming.CharacterEllipsis);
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
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                int idx = HitTest(e.Location);
                if (idx != _hoverIdx)
                {
                    _hoverIdx = idx;
                    ToolTip = (idx >= 0 && idx < _buttons.Count) ? _buttons[idx].ToolTip : "";
                    Invalidate();
                }
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Buttons == MouseButtons.Primary)
                {
                    _pressIdx = HitTest(e.Location);
                    Invalidate();
                }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (e.Buttons != MouseButtons.Primary) return;

                int upIdx = HitTest(e.Location);
                int pressed = _pressIdx;
                _pressIdx = -1;
                Invalidate();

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
                _hoverIdx = -1;
                _pressIdx = -1;
                Invalidate();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _font != null)
                {
                    _font.Dispose();
                    _font = null;
                }
                base.Dispose(disposing);
            }
        }

        private readonly BoardToolsDrawable _canvas;

        public BoardToolsPanel()
        {
            Padding = new Padding(0);
            _canvas = new BoardToolsDrawable();
            _canvas.ToolClicked += OnToolClicked;
            _canvas.SyncClicked += OnSyncClicked;
            _canvas.SettingsClicked += OnSettingsClicked;
            Content = _canvas;
        }

        private static void OnSettingsClicked()
        {
            BoardSettingsDialog dlg = new BoardSettingsDialog(BoardSettings.Load());
            dlg.ShowModal(RhinoEtoApp.MainWindow);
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
        }

        public void PanelHidden(uint documentSerialNumber, ShowPanelReason reason)
        {
        }

        public void PanelClosing(uint documentSerialNumber, bool onCloseDocument)
        {
        }
    }
}

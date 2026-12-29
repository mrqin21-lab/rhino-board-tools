using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using BoardTools.UI;
using Rhino.PlugIns;
using Rhino.UI;

namespace BoardTools
{
    /// <summary>
    /// 板材拆块工具箱原生 Rhino 8 插件入口
    /// </summary>
    public class BoardToolsPlugIn : PlugIn
    {
        public static BoardToolsPlugIn Instance { get; private set; }

        public BoardToolsPlugIn()
        {
            Instance = this;
        }

        public override PlugInLoadTime LoadTime
        {
            get { return PlugInLoadTime.AtStartup; }
        }

        protected override LoadReturnCode OnLoad(ref string errorMessage)
        {
            try
            {
                System.Drawing.Icon panelIcon = CreatePanelIcon();
                Panels.RegisterPanel(this, typeof(BoardToolsPanel), "板材工具箱", panelIcon, PanelType.System);
                return LoadReturnCode.Success;
            }
            catch (Exception ex)
            {
                errorMessage = "加载「板材工具箱」插件失败：" + ex.Message;
                return LoadReturnCode.ErrorShowDialog;
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        private static System.Drawing.Icon CreatePanelIcon()
        {
            try
            {
                using (Bitmap bmp = new Bitmap(32, 32))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(System.Drawing.Color.Transparent);

                    // 橙蓝拼接方块图标，象征板材拆块与放平排版
                    using (SolidBrush bgBrush = new SolidBrush(System.Drawing.Color.FromArgb(48, 118, 206)))
                    using (GraphicsPath path = CreateRoundedRect(2, 2, 28, 28, 6))
                    {
                        g.FillPath(bgBrush, path);
                    }

                    using (SolidBrush orangeBrush = new SolidBrush(System.Drawing.Color.FromArgb(242, 162, 72)))
                    using (SolidBrush whiteBrush = new SolidBrush(System.Drawing.Color.White))
                    {
                        g.FillRectangle(whiteBrush, 7, 7, 9, 10);
                        g.FillRectangle(orangeBrush, 18, 7, 7, 10);
                        g.FillRectangle(whiteBrush, 7, 19, 18, 6);
                    }

                    IntPtr hIcon = bmp.GetHicon();
                    try
                    {
                        using (System.Drawing.Icon temp = System.Drawing.Icon.FromHandle(hIcon))
                        {
                            return (System.Drawing.Icon)temp.Clone();
                        }
                    }
                    finally
                    {
                        DestroyIcon(hIcon);
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        private static GraphicsPath CreateRoundedRect(int x, int y, int width, int height, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + width - d, y, d, d, 270, 90);
            path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
            path.AddArc(x, y + height - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}

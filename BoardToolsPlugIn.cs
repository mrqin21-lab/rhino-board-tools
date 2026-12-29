using System;
using BoardTools.UI;
using Rhino.PlugIns;
using Rhino.UI;

namespace BoardTools
{
    /// <summary>
    /// 板材拆块工具箱原生 Rhino 8 插件入口（Windows &amp; macOS 跨平台版）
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
                RegisterBoardToolsPanel();
                return LoadReturnCode.Success;
            }
            catch (Exception ex)
            {
                errorMessage = "加载「板材工具箱」插件失败：" + ex.Message;
                return LoadReturnCode.ErrorShowDialog;
            }
        }

        private void RegisterBoardToolsPanel()
        {
            try
            {
                Panels.RegisterPanel(
                    this,
                    typeof(BoardToolsPanel),
                    "板材工具箱",
                    typeof(BoardToolsPlugIn).Assembly,
                    "BoardTools.Resources.panel_icon.svg",
                    PanelType.System);
            }
            catch
            {
                Panels.RegisterPanel(this, typeof(BoardToolsPanel), "板材工具箱", (System.Drawing.Icon)null, PanelType.System);
            }
        }
    }
}

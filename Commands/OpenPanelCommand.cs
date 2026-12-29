using System;
using BoardTools.UI;
using Rhino;
using Rhino.Commands;
using Rhino.UI;

namespace BoardTools.Commands
{
    /// <summary>
    /// 英文命令入口：BoardTools（在中文版 Rhino 中直接输 BoardTools 或 _BoardTools 均可）
    /// </summary>
    public class BoardToolsCommand : Command
    {
        public static BoardToolsCommand Instance { get; private set; }

        public BoardToolsCommand()
        {
            Instance = this;
        }

        public override string EnglishName
        {
            get { return "BoardTools"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            return OpenBoardToolsPanel();
        }

        internal static Result OpenBoardToolsPanel()
        {
            Guid panelId = BoardToolsPanel.PanelId;
            Panels.OpenPanel(panelId, true);
            RhinoApp.WriteLine("已打开「板材工具箱」面板，可拖动停靠到顶部（横排）或侧边（竖排）。");
            return Result.Success;
        }
    }

    /// <summary>
    /// 中文命令入口：在中文版 Rhino 中直接输入「板材工具箱」呼出面板
    /// </summary>
    public class BoardToolsCnCommand : Command
    {
        public static BoardToolsCnCommand Instance { get; private set; }

        public BoardToolsCnCommand()
        {
            Instance = this;
        }

        public override string EnglishName
        {
            get { return "BoardToolsCN"; }
        }

        public override string LocalName
        {
            get { return "板材工具箱"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            return BoardToolsCommand.OpenBoardToolsPanel();
        }
    }
}

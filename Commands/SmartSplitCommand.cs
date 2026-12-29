using System;
using System.Collections.Generic;
using BoardTools.Core;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace BoardTools.Commands
{
    /// <summary>
    /// 智能等分分割命令（修复原脚本不继承原图层与缺少坏块 IsValid 校验保护的问题）
    /// </summary>
    public class SmartSplitCommand : Command
    {
        public override string EnglishName
        {
            get { return "BT_SmartSplit"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("选择要等分分割的实体或曲面（可多选）");
            go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion;
            go.SubObjectSelect = false;
            go.EnablePreSelect(true, true);
            go.GetMultiple(1, 0);
            if (go.CommandResult() != Result.Success)
            {
                return go.CommandResult();
            }

            List<ObjRef> refs = new List<ObjRef>();
            for (int i = 0; i < go.ObjectCount; i++)
            {
                refs.Add(go.Object(i));
            }

            string[] axes = new string[] { "X", "Y", "Z" };
            string[] modes = new string[] { "平行切割", "垂直切线" };

            int axisIdx = DocHelper.GetParam<int>("SmartSplit_AxisIdx", 0);
            int modeIdx = DocHelper.GetParam<int>("SmartSplit_ModeIdx", 0);
            int countVal = DocHelper.GetParam<int>("SmartSplit_Count", 4);

            OptionInteger optCount = new OptionInteger(countVal, 2, 200);
            GetOption opt = new GetOption();
            opt.SetCommandPrompt("设置等分参数后按回车执行");
            opt.AcceptNothing(true);
            int optAxis = opt.AddOptionList("方向", axes, axisIdx);
            opt.AddOptionInteger("数量", ref optCount, "等分块数");
            int optMode = opt.AddOptionList("切割方式", modes, modeIdx);

            while (true)
            {
                GetResult res = opt.Get();
                if (res == GetResult.Option)
                {
                    CommandLineOption clo = opt.Option();
                    if (clo.Index == optAxis) axisIdx = clo.CurrentListOptionIndex;
                    else if (clo.Index == optMode) modeIdx = clo.CurrentListOptionIndex;
                    continue;
                }
                if (res == GetResult.Nothing)
                {
                    break;
                }
                return Result.Cancel;
            }

            countVal = optCount.CurrentValue;
            DocHelper.SetParam<int>("SmartSplit_AxisIdx", axisIdx);
            DocHelper.SetParam<int>("SmartSplit_ModeIdx", modeIdx);
            DocHelper.SetParam<int>("SmartSplit_Count", countVal);

            bool tangentMode = (modeIdx == 1);
            double tol = doc.ModelAbsoluteTolerance;
            List<Guid> created = new List<Guid>();
            int failedCount = 0;

            doc.Views.RedrawEnabled = false;
            try
            {
                for (int i = 0; i < refs.Count; i++)
                {
                    RhinoObject origObj = refs[i].Object();
                    if (origObj == null) continue;
                    using (Brep brep = DocHelper.CoerceBrep(origObj))
                    {
                        if (brep == null) continue;

                        List<Brep> pieces;
                        string errMsg;
                        string infoMsg;
                        if (!SplitGeometryEngine.SplitBrepByCount(brep, axisIdx, countVal, tangentMode, tol, out pieces, out errMsg, out infoMsg))
                        {
                            failedCount++;
                            RhinoApp.WriteLine("跳过：" + errMsg);
                            continue;
                        }

                        if (!string.IsNullOrEmpty(infoMsg))
                        {
                            RhinoApp.WriteLine(infoMsg);
                        }

                        ObjectAttributes origAttr = origObj.Attributes.Duplicate();
                        List<Guid> addedForObj = new List<Guid>();
                        bool ok = true;
                        for (int p = 0; p < pieces.Count; p++)
                        {
                            Guid gid = doc.Objects.AddBrep(pieces[p], origAttr);
                            if (gid == Guid.Empty)
                            {
                                ok = false;
                                break;
                            }
                            addedForObj.Add(gid);
                        }
                        for (int p = 0; p < pieces.Count; p++)
                        {
                            if (pieces[p] != null) pieces[p].Dispose();
                        }

                        if (ok && addedForObj.Count > 0)
                        {
                            doc.Objects.Delete(origObj.Id, true);
                            created.AddRange(addedForObj);
                        }
                        else
                        {
                            for (int a = 0; a < addedForObj.Count; a++)
                            {
                                doc.Objects.Delete(addedForObj[a], true);
                            }
                            failedCount++;
                        }
                    }
                }
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }

            if (created.Count > 0)
            {
                doc.Objects.UnselectAll();
                doc.Objects.Select(created);
                doc.Views.Redraw();
            }

            RhinoApp.WriteLine("一键分割完成：共生成 " + created.Count + " 块（已保留原图层）" + (failedCount > 0 ? ("，跳过 " + failedCount + " 个物件") : "") + "。");
            return Result.Success;
        }
    }
}

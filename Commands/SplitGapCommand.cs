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
    /// 按高度拆块 + 留板缝（修复弧面高度算偏、修复 U/C 形零件丢块、命令行单行参数、坏块保护）
    /// </summary>
    public class SplitGapCommand : Command
    {
        public override string EnglishName
        {
            get { return "BT_SplitGap"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("选择要按高度拆块的实体或曲面（可多选）");
            go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion;
            go.SubObjectSelect = false;
            go.EnablePreSelect(true, true);
            go.GetMultiple(1, 0);
            if (go.CommandResult() != Result.Success)
            {
                return go.CommandResult();
            }

            List<ObjRef> selectedRefs = new List<ObjRef>();
            for (int i = 0; i < go.ObjectCount; i++)
            {
                selectedRefs.Add(go.Object(i));
            }

            // 选完取消高亮，避免遮挡后续点选高度线时的曲面细节
            doc.Objects.UnselectAll();
            doc.Views.Redraw();

            string[] splitModes = new string[] { "统一点选", "统一高度", "自定义高度" };
            string[] cutStyles = new string[] { "水平", "沿轨迹线弧度" };

            int splitModeIdx = DocHelper.GetParam<int>("SplitGap_ModeIdx", 0);
            int cutStyleIdx = DocHelper.GetParam<int>("SplitGap_StyleIdx", 0);
            double gapVal = DocHelper.GetParam<double>("SplitGap_Gap", 5.0);
            double blockHVal = DocHelper.GetParam<double>("SplitGap_BlockH", 900.0);

            OptionDouble optGap = new OptionDouble(gapVal, 0.0, 10000.0);
            OptionDouble optBlockH = new OptionDouble(blockHVal, 1.0, 100000.0);

            GetOption opt = new GetOption();
            opt.SetCommandPrompt("设置拆块参数后按回车继续");
            opt.AcceptNothing(true);
            int optModeList = opt.AddOptionList("分割方式", splitModes, splitModeIdx);
            int optStyleList = opt.AddOptionList("切割方式", cutStyles, cutStyleIdx);
            opt.AddOptionDouble("板缝宽度", ref optGap, "输入板缝宽度（0=不留缝纯等分）");
            opt.AddOptionDouble("每块高度", ref optBlockH, "统一高度模式下的单块设计厚度");

            while (true)
            {
                GetResult res = opt.Get();
                if (res == GetResult.Option)
                {
                    CommandLineOption clo = opt.Option();
                    if (clo.Index == optModeList)
                    {
                        splitModeIdx = clo.CurrentListOptionIndex;
                    }
                    else if (clo.Index == optStyleList)
                    {
                        cutStyleIdx = clo.CurrentListOptionIndex;
                    }
                    continue;
                }
                if (res == GetResult.Nothing)
                {
                    break;
                }
                return Result.Cancel;
            }

            gapVal = optGap.CurrentValue;
            blockHVal = optBlockH.CurrentValue;
            DocHelper.SetParam<int>("SplitGap_ModeIdx", splitModeIdx);
            DocHelper.SetParam<int>("SplitGap_StyleIdx", cutStyleIdx);
            DocHelper.SetParam<double>("SplitGap_Gap", gapVal);
            DocHelper.SetParam<double>("SplitGap_BlockH", blockHVal);

            Plane refPlane = Plane.WorldXY;
            Curve guideCurve = null;
            if (cutStyleIdx == 1)
            {
                GetObject gc = new GetObject();
                gc.SetCommandPrompt("选择代表弧度走向的轨迹曲线或边线（回车改用水平切）");
                gc.GeometryFilter = ObjectType.Curve;
                gc.SubObjectSelect = true;
                gc.AcceptNothing(true);
                GetResult gres = gc.Get();
                if (gres == GetResult.Object)
                {
                    Curve c = gc.Object(0).Curve();
                    if (c != null) guideCurve = c.DuplicateCurve();
                }
                else if (gres == GetResult.Cancel)
                {
                    return Result.Cancel;
                }
            }

            List<double> pickedHeights = null;
            List<double> customThicknesses = null;

            if (splitModeIdx == 0)
            {
                pickedHeights = new List<double>();
                RhinoApp.WriteLine("依次点选分割高度线（点在物体上即可），Enter/右键结束。");
                while (true)
                {
                    GetPoint gp = new GetPoint();
                    gp.SetCommandPrompt("点选分割高度（Enter 结束）");
                    gp.AcceptNothing(true);
                    GetResult pres = gp.Get();
                    if (pres == GetResult.Point)
                    {
                        double z = Math.Round(SplitGeometryEngine.ZOf(gp.Point(), refPlane), 6);
                        if (!pickedHeights.Contains(z))
                        {
                            pickedHeights.Add(z);
                        }
                    }
                    else if (pres == GetResult.Nothing)
                    {
                        break;
                    }
                    else
                    {
                        return Result.Cancel;
                    }
                }
                if (pickedHeights.Count == 0)
                {
                    RhinoApp.WriteLine("未点选任何分割高度，已取消。");
                    return Result.Cancel;
                }
            }
            else if (splitModeIdx == 2)
            {
                customThicknesses = new List<double>();
                RhinoApp.WriteLine("依次输入每段设计厚度（回车结束，剩余自动归并为最后一块）。");
                while (true)
                {
                    GetNumber gn = new GetNumber();
                    gn.SetCommandPrompt("第 " + (customThicknesses.Count + 1) + " 段厚度（直接回车结束）");
                    gn.AcceptNothing(true);
                    gn.SetLowerLimit(0.01, false);
                    GetResult nres = gn.Get();
                    if (nres == GetResult.Number)
                    {
                        customThicknesses.Add(gn.Number());
                    }
                    else if (nres == GetResult.Nothing)
                    {
                        break;
                    }
                    else
                    {
                        return Result.Cancel;
                    }
                }
                if (customThicknesses.Count == 0)
                {
                    RhinoApp.WriteLine("未输入任何厚度，已取消。");
                    return Result.Cancel;
                }
            }

            double tol = doc.ModelAbsoluteTolerance;
            List<Guid> allCreated = new List<Guid>();
            int skippedCount = 0;

            doc.Views.RedrawEnabled = false;
            try
            {
                for (int i = 0; i < selectedRefs.Count; i++)
                {
                    RhinoObject origObj = selectedRefs[i].Object();
                    if (origObj == null) continue;
                    using (Brep brep = DocHelper.CoerceBrep(origObj))
                    {
                        if (brep == null) continue;

                        double zMin;
                        double zMax;
                        if (!SplitGeometryEngine.GetAccurateZRange(brep, refPlane, out zMin, out zMax))
                        {
                            skippedCount++;
                            continue;
                        }
                        double totalH = zMax - zMin;

                        List<CutPair> pairs;
                        if (splitModeIdx == 0)
                        {
                            List<double> rel = new List<double>();
                            for (int h = 0; h < pickedHeights.Count; h++)
                            {
                                rel.Add(pickedHeights[h] - zMin);
                            }
                            pairs = SplitGeometryEngine.ComputeCutPairsFromPicks(totalH, rel, gapVal);
                        }
                        else if (splitModeIdx == 1)
                        {
                            pairs = SplitGeometryEngine.ComputeCutPairs(totalH, gapVal, null, blockHVal);
                        }
                        else
                        {
                            pairs = SplitGeometryEngine.ComputeCutPairs(totalH, gapVal, customThicknesses, 0.0);
                        }

                        if (pairs.Count == 0)
                        {
                            skippedCount++;
                            RhinoApp.WriteLine("跳过：物体高度范围内没有有效分割点（ID=" + origObj.Id + "）。");
                            continue;
                        }

                        List<Brep> pieces;
                        string errMsg;
                        if (!SplitGeometryEngine.SplitBrepWithGap(brep, refPlane, pairs, tol, guideCurve, out pieces, out errMsg))
                        {
                            skippedCount++;
                            RhinoApp.WriteLine("跳过：" + errMsg);
                            continue;
                        }

                        ObjectAttributes origAttr = origObj.Attributes.Duplicate();
                        List<Guid> addedForObj = new List<Guid>();
                        bool addOk = true;
                        for (int p = 0; p < pieces.Count; p++)
                        {
                            Guid gid = doc.Objects.AddBrep(pieces[p], origAttr);
                            if (gid == Guid.Empty)
                            {
                                addOk = false;
                                break;
                            }
                            addedForObj.Add(gid);
                        }
                        for (int p = 0; p < pieces.Count; p++)
                        {
                            if (pieces[p] != null) pieces[p].Dispose();
                        }

                        if (addOk && addedForObj.Count > 0)
                        {
                            doc.Objects.Delete(origObj.Id, true);
                            allCreated.AddRange(addedForObj);
                        }
                        else
                        {
                            for (int a = 0; a < addedForObj.Count; a++)
                            {
                                doc.Objects.Delete(addedForObj[a], true);
                            }
                            skippedCount++;
                            RhinoApp.WriteLine("添加碎块失败，已撤销本物体改动并保留原物体。");
                        }
                    }
                }
            }
            finally
            {
                if (guideCurve != null) guideCurve.Dispose();
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }

            if (allCreated.Count > 0)
            {
                doc.Objects.Select(allCreated);
                doc.Views.Redraw();
            }

            RhinoApp.WriteLine("拆块留板缝完成：共生成 " + allCreated.Count + " 块" + (skippedCount > 0 ? ("，跳过 " + skippedCount + " 个物件（原物体均已保留）") : "") + "。");
            return Result.Success;
        }
    }
}

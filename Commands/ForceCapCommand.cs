using System;
using System.Collections.Generic;
using System.Drawing;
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
    /// 强力封口命令：支持实体/网格高精度平面三角化封洞，以及单层浮雕选背板/输厚度一键封底成水密实体
    /// </summary>
    public class ForceCapCommand : Command
    {
        public override string EnglishName
        {
            get { return "BT_ForceCap"; }
        }

        private static bool TryExtractBackPlane(RhinoDoc doc, out Plane plane, out bool useAuto)
        {
            plane = Plane.Unset;
            useAuto = false;

            GetObject goPlane = new GetObject();
            goPlane.SetCommandPrompt("点选背面参考平面/曲面（直接回车改用自动拟合加厚）");
            goPlane.GeometryFilter = ObjectType.Surface | ObjectType.Brep;
            goPlane.SubObjectSelect = true;
            goPlane.EnablePreSelect(false, true);
            goPlane.AcceptNothing(true);

            GetResult res = goPlane.Get();
            if (res == GetResult.Nothing)
            {
                useAuto = true;
                return true;
            }
            if (res != GetResult.Object)
            {
                return false;
            }

            ObjRef r = goPlane.Object(0);
            BrepFace bf = r.Face();
            if (bf != null)
            {
                if (FlattenEngine.ExtractPlaneFromFace(bf, doc.ModelAbsoluteTolerance, out plane) && plane.IsValid)
                {
                    return true;
                }
            }

            Brep b = r.Brep();
            if (b != null && b.Faces.Count > 0)
            {
                if (FlattenEngine.ExtractPlaneFromFace(b.Faces[0], doc.ModelAbsoluteTolerance, out plane) && plane.IsValid)
                {
                    return true;
                }
            }

            RhinoApp.WriteLine("未能从参考对象提取平面，已自动切换为拟合加厚。");
            useAuto = true;
            return true;
        }

        private static Mesh ConvertBrepToQualityMesh(Brep brep)
        {
            Mesh[] ms = Mesh.CreateFromBrep(brep, MeshingParameters.QualityRenderMesh);
            if (ms == null || ms.Length == 0)
            {
                return null;
            }
            Mesh merged = new Mesh();
            for (int i = 0; i < ms.Length; i++)
            {
                if (ms[i] != null)
                {
                    merged.Append(ms[i]);
                    ms[i].Dispose();
                }
            }
            if (merged.Faces.Count == 0)
            {
                merged.Dispose();
                return null;
            }
            merged.Vertices.CombineIdentical(true, true);
            merged.UnifyNormals();
            merged.RebuildNormals();
            return merged;
        }

        private static int MarkRemainingEdges(RhinoDoc doc, Mesh m, int layerIdx)
        {
            Polyline[] edges = m.GetNakedEdges();
            if (edges == null || edges.Length == 0) return 0;
            ObjectAttributes attr = new ObjectAttributes();
            attr.LayerIndex = layerIdx;
            attr.ObjectColor = Color.Magenta;
            attr.ColorSource = ObjectColorSource.ColorFromObject;
            int added = 0;
            for (int i = 0; i < edges.Length; i++)
            {
                if (edges[i] != null && edges[i].Count >= 2)
                {
                    if (doc.Objects.AddPolyline(edges[i], attr) != Guid.Empty) added++;
                }
            }
            return added;
        }

        private static int MarkRemainingEdges(RhinoDoc doc, Brep b, int layerIdx)
        {
            ObjectAttributes attr = new ObjectAttributes();
            attr.LayerIndex = layerIdx;
            attr.ObjectColor = Color.Magenta;
            attr.ColorSource = ObjectColorSource.ColorFromObject;
            int added = 0;
            foreach (BrepEdge e in b.Edges)
            {
                if (e.Valence == EdgeAdjacency.Naked)
                {
                    Curve c = e.DuplicateCurve();
                    if (c != null)
                    {
                        if (doc.Objects.AddCurve(c, attr) != Guid.Empty) added++;
                        c.Dispose();
                    }
                }
            }
            return added;
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("选择需要强力封口或封底的实体/曲面/网格（可多选）");
            go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion | ObjectType.Mesh;
            go.SubObjectSelect = false;
            go.EnablePreSelect(true, true);
            go.GetMultiple(1, 0);
            if (go.CommandResult() != Result.Success)
            {
                return go.CommandResult();
            }

            List<RhinoObject> origObjs = new List<RhinoObject>();
            for (int i = 0; i < go.ObjectCount; i++)
            {
                RhinoObject obj = go.Object(i).Object();
                if (obj != null) origObjs.Add(obj);
            }
            if (origObjs.Count == 0)
            {
                return Result.Cancel;
            }

            int capMode = DocHelper.GetParam<int>("ForceCap_Mode", 0); // 0=自动封洞, 1=浮雕封底成实体
            bool allowNonPlanar = DocHelper.GetParam<bool>("ForceCap_AllowNonPlanar", true);
            bool markOpen = DocHelper.GetParam<bool>("ForceCap_MarkOpen", true);
            int backMode = DocHelper.GetParam<int>("ForceCap_BackMode", 0); // 0=点选背板面, 1=自动拟合加厚
            double backThickness = DocHelper.GetParam<double>("ForceCap_BackThickness", 30.0);
            bool keepOrig = DocHelper.GetParam<bool>("ForceCap_KeepOrig", false);

            string[] modeNames = new string[] { "自动封洞", "浮雕封底成实体" };
            string[] backModeNames = new string[] { "点选背板面", "自动拟合加厚" };

            while (true)
            {
                GetOption opt = new GetOption();
                opt.SetCommandPrompt("设置封口参数后按回车执行");
                opt.AcceptNothing(true);

                int idxMode = opt.AddOptionList("模式", modeNames, capMode);
                OptionToggle tNonPlanar = new OptionToggle(allowNonPlanar, "否", "是");
                OptionToggle tMark = new OptionToggle(markOpen, "否", "是");
                OptionDouble dThick = new OptionDouble(backThickness, 1.0, 10000.0);
                OptionToggle tKeep = new OptionToggle(keepOrig, "否", "是");

                int idxNonPlanar = -1, idxMark = -1;
                int idxBackMode = -1, idxThick = -1, idxKeep = -1;

                if (capMode == 0)
                {
                    idxNonPlanar = opt.AddOptionToggle("非平面补面兜底", ref tNonPlanar);
                    idxMark = opt.AddOptionToggle("标红未封破口", ref tMark);
                }
                else
                {
                    idxBackMode = opt.AddOptionList("背板方式", backModeNames, backMode);
                    idxThick = opt.AddOptionDouble("厚度", ref dThick, "最小背板厚度（mm）");
                    idxKeep = opt.AddOptionToggle("保留原模型", ref tKeep);
                }

                GetResult res = opt.Get();
                if (res == GetResult.Option)
                {
                    CommandLineOption clo = opt.Option();
                    if (clo == null) continue;
                    if (clo.Index == idxMode) capMode = clo.CurrentListOptionIndex;
                    else if (clo.Index == idxNonPlanar) allowNonPlanar = tNonPlanar.CurrentValue;
                    else if (clo.Index == idxMark) markOpen = tMark.CurrentValue;
                    else if (clo.Index == idxBackMode) backMode = clo.CurrentListOptionIndex;
                    else if (clo.Index == idxThick) backThickness = dThick.CurrentValue;
                    else if (clo.Index == idxKeep) keepOrig = tKeep.CurrentValue;
                    continue;
                }
                if (res == GetResult.Nothing)
                {
                    break;
                }
                return Result.Cancel;
            }

            DocHelper.SetParam<int>("ForceCap_Mode", capMode);
            DocHelper.SetParam<bool>("ForceCap_AllowNonPlanar", allowNonPlanar);
            DocHelper.SetParam<bool>("ForceCap_MarkOpen", markOpen);
            DocHelper.SetParam<int>("ForceCap_BackMode", backMode);
            DocHelper.SetParam<double>("ForceCap_BackThickness", backThickness);
            DocHelper.SetParam<bool>("ForceCap_KeepOrig", keepOrig);

            double tol = doc.ModelAbsoluteTolerance;
            Plane pickedBackPlane = Plane.Unset;
            bool useAutoBackPlane = (backMode == 1);

            if (capMode == 1 && !useAutoBackPlane)
            {
                doc.Objects.UnselectAll();
                doc.Views.Redraw();
                if (!TryExtractBackPlane(doc, out pickedBackPlane, out useAutoBackPlane))
                {
                    return Result.Cancel;
                }
            }

            List<Guid> createdIds = new List<Guid>();
            int closedOk = 0;
            int stillOpen = 0;
            int defectCurves = 0;
            int failed = 0;

            doc.Views.RedrawEnabled = false;
            try
            {
                int defectLayer = (capMode == 0 && markOpen)
                    ? DocHelper.EnsureLayer(doc, DocHelper.LayerDefectEdges, Color.Magenta)
                    : -1;

                for (int i = 0; i < origObjs.Count; i++)
                {
                    RhinoObject obj = origObjs[i];
                    ObjectAttributes attr = obj.Attributes.Duplicate();

                    if (capMode == 1)
                    {
                        // 浮雕封底成实体
                        Mesh srcMesh = null;
                        bool ownMesh = false;
                        Mesh asMesh = obj.Geometry as Mesh;
                        if (asMesh != null)
                        {
                            srcMesh = asMesh;
                        }
                        else
                        {
                            using (Brep b = DocHelper.CoerceBrep(obj))
                            {
                                if (b != null)
                                {
                                    srcMesh = ConvertBrepToQualityMesh(b);
                                    ownMesh = true;
                                }
                            }
                        }

                        if (srcMesh == null)
                        {
                            failed++;
                            continue;
                        }

                        Plane bp = useAutoBackPlane
                            ? ModelRepairEngine.ComputeBestBackPlane(srcMesh, backThickness)
                            : pickedBackPlane;
                        Mesh solid;
                        string errMsg;
                        bool ok = ModelRepairEngine.ExtrudeReliefToBackPlane(srcMesh, bp, useAutoBackPlane, backThickness, tol, out solid, out errMsg);
                        if (ownMesh) srcMesh.Dispose();

                        if (!ok || solid == null)
                        {
                            failed++;
                            RhinoApp.WriteLine("跳过：" + errMsg);
                            continue;
                        }

                        Guid gid = doc.Objects.AddMesh(solid, attr);
                        bool isClosed = solid.IsClosed;
                        solid.Dispose();
                        if (gid != Guid.Empty)
                        {
                            createdIds.Add(gid);
                            if (isClosed) closedOk++;
                            else stillOpen++;
                            if (!keepOrig) doc.Objects.Delete(obj.Id, true);
                        }
                        continue;
                    }

                    // 模式 0：自动封洞
                    Mesh origMesh = obj.Geometry as Mesh;
                    if (origMesh != null)
                    {
                        Mesh cappedMesh;
                        int loopCnt;
                        string info;
                        bool ok = ModelRepairEngine.ForceCapMesh(origMesh, tol, allowNonPlanar, out cappedMesh, out loopCnt, out info);
                        if (!ok || cappedMesh == null)
                        {
                            if (cappedMesh != null) cappedMesh.Dispose();
                            stillOpen++;
                            RhinoApp.WriteLine("网格未封闭：" + info);
                            if (defectLayer >= 0) defectCurves += MarkRemainingEdges(doc, origMesh, defectLayer);
                            continue;
                        }

                        Guid gid = doc.Objects.AddMesh(cappedMesh, attr);
                        bool isClosed = cappedMesh.IsClosed;
                        if (!isClosed && defectLayer >= 0)
                        {
                            defectCurves += MarkRemainingEdges(doc, cappedMesh, defectLayer);
                        }
                        cappedMesh.Dispose();
                        if (gid != Guid.Empty)
                        {
                            createdIds.Add(gid);
                            doc.Objects.Delete(obj.Id, true);
                            if (isClosed) closedOk++;
                            else stillOpen++;
                        }
                        RhinoApp.WriteLine("网格：" + info);
                    }
                    else
                    {
                        using (Brep origBrep = DocHelper.CoerceBrep(obj))
                        {
                            if (origBrep == null)
                            {
                                failed++;
                                continue;
                            }
                            Brep cappedBrep;
                            string info;
                            bool ok = ModelRepairEngine.ForceCapBrep(origBrep, tol, allowNonPlanar, out cappedBrep, out info);
                            if (!ok || cappedBrep == null)
                            {
                                if (cappedBrep != null) cappedBrep.Dispose();
                                stillOpen++;
                                RhinoApp.WriteLine("实体/曲面未封闭：" + info);
                                if (defectLayer >= 0) defectCurves += MarkRemainingEdges(doc, origBrep, defectLayer);
                                continue;
                            }

                            Guid gid = doc.Objects.AddBrep(cappedBrep, attr);
                            bool isSolid = cappedBrep.IsSolid;
                            if (!isSolid && defectLayer >= 0)
                            {
                                defectCurves += MarkRemainingEdges(doc, cappedBrep, defectLayer);
                            }
                            cappedBrep.Dispose();
                            if (gid != Guid.Empty)
                            {
                                createdIds.Add(gid);
                                doc.Objects.Delete(obj.Id, true);
                                if (isSolid) closedOk++;
                                else stillOpen++;
                            }
                            RhinoApp.WriteLine("实体/曲面：" + info);
                        }
                    }
                }
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }

            if (createdIds.Count > 0)
            {
                doc.Objects.UnselectAll();
                doc.Objects.Select(createdIds);
                doc.Views.Redraw();
            }

            string msg = "强力封口完成：成功封闭 " + closedOk + " 个";
            if (stillOpen > 0) msg += "，仍未全封闭 " + stillOpen + " 个";
            if (failed > 0) msg += "，跳过 " + failed + " 个";
            if (defectCurves > 0) msg += "（未封破口已标在「" + DocHelper.LayerDefectEdges + "」图层）";
            RhinoApp.WriteLine(msg + "。");
            return Result.Success;
        }
    }
}

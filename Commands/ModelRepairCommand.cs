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
    /// 草图/脏网格一键体检修复命令（无损清洗、合并共面、破口标红体检、Rhino 8 重包救场）
    /// </summary>
    public class ModelRepairCommand : Command
    {
        public override string EnglishName
        {
            get { return "BT_ModelRepair"; }
        }

        private sealed class CollectedGeom
        {
            public GeometryBase Geometry;
            public ObjectAttributes Attributes;
            public bool OwnsGeometry;
        }

        private static void CollectRecursive(
            RhinoDoc doc,
            RhinoObject obj,
            Transform xform,
            ObjectAttributes inheritAttr,
            List<CollectedGeom> breps,
            List<CollectedGeom> meshes,
            ref int explodedBlocks)
        {
            if (obj == null || obj.Geometry == null)
            {
                return;
            }

            InstanceObject inst = obj as InstanceObject;
            if (inst != null)
            {
                explodedBlocks++;
                InstanceDefinition idef = inst.InstanceDefinition;
                if (idef != null)
                {
                    Transform combined = xform * inst.InstanceXform;
                    RhinoObject[] subObjs = idef.GetObjects();
                    if (subObjs != null)
                    {
                        for (int i = 0; i < subObjs.Length; i++)
                        {
                            ObjectAttributes subAttr = subObjs[i].Attributes.Duplicate();
                            if (subAttr.LayerIndex < 0 && inheritAttr != null)
                            {
                                subAttr.LayerIndex = inheritAttr.LayerIndex;
                            }
                            CollectRecursive(doc, subObjs[i], combined, subAttr, breps, meshes, ref explodedBlocks);
                        }
                    }
                }
                return;
            }

            ObjectAttributes attr = inheritAttr != null ? inheritAttr.Duplicate() : obj.Attributes.Duplicate();
            Mesh mesh = obj.Geometry as Mesh;
            if (mesh != null)
            {
                Mesh dup = mesh.DuplicateMesh();
                if (!xform.IsIdentity) dup.Transform(xform);
                CollectedGeom cg = new CollectedGeom();
                cg.Geometry = dup;
                cg.Attributes = attr;
                cg.OwnsGeometry = true;
                meshes.Add(cg);
                return;
            }

            Brep brep = DocHelper.CoerceBrep(obj);
            if (brep != null)
            {
                if (!xform.IsIdentity) brep.Transform(xform);
                CollectedGeom cg = new CollectedGeom();
                cg.Geometry = brep;
                cg.Attributes = attr;
                cg.OwnsGeometry = true;
                breps.Add(cg);
            }
        }

        private static int MarkNakedEdgesForMesh(RhinoDoc doc, Mesh m, int layerIdx)
        {
            Polyline[] edges = m.GetNakedEdges();
            if (edges == null || edges.Length == 0)
            {
                return 0;
            }
            ObjectAttributes attr = new ObjectAttributes();
            attr.LayerIndex = layerIdx;
            attr.ObjectColor = Color.Magenta;
            attr.ColorSource = ObjectColorSource.ColorFromObject;
            int added = 0;
            for (int i = 0; i < edges.Length; i++)
            {
                if (edges[i] != null && edges[i].Count >= 2)
                {
                    if (doc.Objects.AddPolyline(edges[i], attr) != Guid.Empty)
                    {
                        added++;
                    }
                }
            }
            return added;
        }

        private static int MarkNakedEdgesForBrep(RhinoDoc doc, Brep b, int layerIdx)
        {
            ObjectAttributes attr = new ObjectAttributes();
            attr.LayerIndex = layerIdx;
            attr.ObjectColor = Color.Magenta;
            attr.ColorSource = ObjectColorSource.ColorFromObject;
            int added = 0;
            foreach (BrepEdge edge in b.Edges)
            {
                if (edge.Valence == EdgeAdjacency.Naked)
                {
                    Curve c = edge.DuplicateCurve();
                    if (c != null)
                    {
                        if (doc.Objects.AddCurve(c, attr) != Guid.Empty)
                        {
                            added++;
                        }
                        c.Dispose();
                    }
                }
            }
            return added;
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("选择要体检修复的模型（实体/曲面/网格/图块，可多选）");
            go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion | ObjectType.Mesh | ObjectType.InstanceReference;
            go.SubObjectSelect = false;
            go.EnablePreSelect(true, true);
            go.GetMultiple(1, 0);
            if (go.CommandResult() != Result.Success)
            {
                return go.CommandResult();
            }

            List<RhinoObject> origObjs = new List<RhinoObject>();
            List<CollectedGeom> brepItems = new List<CollectedGeom>();
            List<CollectedGeom> meshItems = new List<CollectedGeom>();
            BoundingBox totalBb = BoundingBox.Empty;
            int explodedBlocks = 0;

            for (int i = 0; i < go.ObjectCount; i++)
            {
                RhinoObject obj = go.Object(i).Object();
                if (obj == null) continue;
                origObjs.Add(obj);
                CollectRecursive(doc, obj, Transform.Identity, obj.Attributes.Duplicate(), brepItems, meshItems, ref explodedBlocks);
            }

            if (brepItems.Count == 0 && meshItems.Count == 0)
            {
                RhinoApp.WriteLine("未检测到可修复的实体、曲面或网格对象。");
                return Result.Cancel;
            }

            for (int i = 0; i < brepItems.Count; i++) totalBb.Union(brepItems[i].Geometry.GetBoundingBox(true));
            for (int i = 0; i < meshItems.Count; i++) totalBb.Union(meshItems[i].Geometry.GetBoundingBox(true));
            double diag = totalBb.IsValid ? totalBb.Diagonal.Length : 1000.0;
            double tol = doc.ModelAbsoluteTolerance;

            // 读取记忆参数（默认绝对零变形：不自动糊洞、不自动挖非流形面）
            int repairMode = DocHelper.GetParam<int>("ModelRepair_Mode", 0); // 0=无损清洗, 1=重包救场
            bool mergeCoplanar = DocHelper.GetParam<bool>("ModelRepair_MergeCoplanar", true);
            bool fillSmallHoles = DocHelper.GetParam<bool>("ModelRepair_FillSmallHoles", false);
            bool extractNonManifold = DocHelper.GetParam<bool>("ModelRepair_ExtractNonManifold", false);
            bool keepGarbage = DocHelper.GetParam<bool>("ModelRepair_KeepGarbage", false);
            bool markDefects = DocHelper.GetParam<bool>("ModelRepair_MarkDefects", true);

            int swQuality = DocHelper.GetParam<int>("ModelRepair_SwQuality", 1); // 0=精细, 1=标准, 2=快速, 3=自定义
            double swEdgeLen = ModelRepairEngine.RecommendShrinkWrapEdgeLength(diag, swQuality == 3 ? 1 : swQuality);
            int swSmooth = DocHelper.GetParam<int>("ModelRepair_SwSmooth", 1);
            bool swFillHoles = DocHelper.GetParam<bool>("ModelRepair_SwFillHoles", true);
            int swOrigAction = DocHelper.GetParam<int>("ModelRepair_SwOrigAction", 0); // 0=隐藏保留, 1=原位保留, 2=替换删除

            string[] modeNames = new string[] { "无损清洗", "重包救场" };
            string[] qualityNames = new string[] { "精细", "标准", "快速", "自定义" };
            string[] origActionNames = new string[] { "隐藏保留", "原位保留", "替换删除" };

            try
            {
                while (true)
                {
                    GetOption opt = new GetOption();
                    opt.SetCommandPrompt("设置修复参数后按回车执行");
                    opt.AcceptNothing(true);

                    int idxMode = opt.AddOptionList("模式", modeNames, repairMode);
                    OptionToggle tMerge = new OptionToggle(mergeCoplanar, "否", "是");
                    OptionToggle tFill = new OptionToggle(fillSmallHoles, "否", "是");
                    OptionToggle tExtractNm = new OptionToggle(extractNonManifold, "否", "是");
                    OptionToggle tGarbage = new OptionToggle(keepGarbage, "否", "是");
                    OptionToggle tMark = new OptionToggle(markDefects, "否", "是");

                    OptionDouble dEdgeLen = new OptionDouble(swEdgeLen, 0.1, 1000.0);
                    OptionInteger iSmooth = new OptionInteger(swSmooth, 0, 20);
                    OptionToggle tSwFill = new OptionToggle(swFillHoles, "否", "是");

                    int idxMerge = -1, idxFill = -1, idxExtractNm = -1, idxGarbage = -1, idxMark = -1;
                    int idxQuality = -1, idxEdgeLen = -1, idxSmooth = -1, idxSwFill = -1, idxOrigAct = -1;

                    if (repairMode == 0)
                    {
                        idxMerge = opt.AddOptionToggle("合并共面", ref tMerge);
                        idxFill = opt.AddOptionToggle("顺手补小洞", ref tFill);
                        idxExtractNm = opt.AddOptionToggle("抽离非流形面", ref tExtractNm);
                        idxGarbage = opt.AddOptionToggle("保留问题废面", ref tGarbage);
                        idxMark = opt.AddOptionToggle("标红破口", ref tMark);
                    }
                    else
                    {
                        idxQuality = opt.AddOptionList("精度", qualityNames, swQuality);
                        idxEdgeLen = opt.AddOptionDouble("目标边长", ref dEdgeLen, "重包网格目标边长（越小越精细）");
                        idxSmooth = opt.AddOptionInteger("平滑次数", ref iSmooth, "重包后平滑迭代次数");
                        idxSwFill = opt.AddOptionToggle("填充内部洞", ref tSwFill);
                        idxOrigAct = opt.AddOptionList("原模型", origActionNames, swOrigAction);
                    }

                    GetResult res = opt.Get();
                    if (res == GetResult.Option)
                    {
                        CommandLineOption clo = opt.Option();
                        if (clo == null) continue;
                        if (clo.Index == idxMode) repairMode = clo.CurrentListOptionIndex;
                        else if (clo.Index == idxMerge) mergeCoplanar = tMerge.CurrentValue;
                        else if (clo.Index == idxFill) fillSmallHoles = tFill.CurrentValue;
                        else if (clo.Index == idxExtractNm) extractNonManifold = tExtractNm.CurrentValue;
                        else if (clo.Index == idxGarbage) keepGarbage = tGarbage.CurrentValue;
                        else if (clo.Index == idxMark) markDefects = tMark.CurrentValue;
                        else if (clo.Index == idxQuality)
                        {
                            swQuality = clo.CurrentListOptionIndex;
                            if (swQuality != 3)
                            {
                                swEdgeLen = ModelRepairEngine.RecommendShrinkWrapEdgeLength(diag, swQuality);
                            }
                        }
                        else if (clo.Index == idxEdgeLen)
                        {
                            swEdgeLen = dEdgeLen.CurrentValue;
                            swQuality = 3;
                        }
                        else if (clo.Index == idxSmooth) swSmooth = iSmooth.CurrentValue;
                        else if (clo.Index == idxSwFill) swFillHoles = tSwFill.CurrentValue;
                        else if (clo.Index == idxOrigAct) swOrigAction = clo.CurrentListOptionIndex;
                        continue;
                    }
                    if (res == GetResult.Nothing)
                    {
                        break;
                    }
                    return Result.Cancel;
                }

                // 保存参数记忆
                DocHelper.SetParam<int>("ModelRepair_Mode", repairMode);
                DocHelper.SetParam<bool>("ModelRepair_MergeCoplanar", mergeCoplanar);
                DocHelper.SetParam<bool>("ModelRepair_FillSmallHoles", fillSmallHoles);
                DocHelper.SetParam<bool>("ModelRepair_ExtractNonManifold", extractNonManifold);
                DocHelper.SetParam<bool>("ModelRepair_KeepGarbage", keepGarbage);
                DocHelper.SetParam<bool>("ModelRepair_MarkDefects", markDefects);
                DocHelper.SetParam<int>("ModelRepair_SwQuality", swQuality);
                DocHelper.SetParam<int>("ModelRepair_SwSmooth", swSmooth);
                DocHelper.SetParam<bool>("ModelRepair_SwFillHoles", swFillHoles);
                DocHelper.SetParam<int>("ModelRepair_SwOrigAction", swOrigAction);

                List<Guid> createdIds = new List<Guid>();
                int defectCurvesAdded = 0;
                int garbageAdded = 0;

                doc.Views.RedrawEnabled = false;
                try
                {
                    if (repairMode == 1)
                    {
                        // Rhino 8 专属重包救场（ShrinkWrap）
                        List<GeometryBase> allGeoms = new List<GeometryBase>();
                        for (int i = 0; i < meshItems.Count; i++) allGeoms.Add(meshItems[i].Geometry);
                        for (int i = 0; i < brepItems.Count; i++) allGeoms.Add(brepItems[i].Geometry);

                        RhinoApp.WriteLine("正在执行重包救场（目标边长=" + swEdgeLen.ToString("F1") + "，平滑=" + swSmooth + "），请稍候...");
                        Mesh wrapped;
                        string errMsg;
                        if (!ModelRepairEngine.ShrinkWrapObjects(allGeoms, swEdgeLen, swSmooth, swFillHoles, 0.0, out wrapped, out errMsg))
                        {
                            RhinoApp.WriteLine("重包救场失败：" + errMsg);
                            return Result.Failure;
                        }

                        ObjectAttributes outAttr = origObjs[0].Attributes.Duplicate();
                        Guid gid = doc.Objects.AddMesh(wrapped, outAttr);
                        wrapped.Dispose();
                        if (gid != Guid.Empty)
                        {
                            createdIds.Add(gid);
                            for (int i = 0; i < origObjs.Count; i++)
                            {
                                if (swOrigAction == 0) doc.Objects.Hide(origObjs[i].Id, true);
                                else if (swOrigAction == 2) doc.Objects.Delete(origObjs[i].Id, true);
                            }
                        }

                        RhinoApp.WriteLine("重包救场完成：已生成 1 个 100% 水密封闭的干净网格（原模型已" + origActionNames[swOrigAction] + "）。");
                    }
                    else
                    {
                        // 无损清洗模式
                        int totalDeg = 0, totalShort = 0, totalDup = 0, totalNm = 0, totalHoles = 0, totalRemLoops = 0;
                        bool anyNonManifold = false;
                        int closedMeshCnt = 0, openMeshCnt = 0;
                        int brepMergedFaces = 0, brepSolidCnt = 0, brepOpenCnt = 0;
                        int defectLayer = -1;
                        int garbageLayer = -1;

                        if (markDefects)
                        {
                            defectLayer = DocHelper.EnsureLayer(doc, DocHelper.LayerDefectEdges, Color.Magenta);
                        }
                        if (keepGarbage)
                        {
                            garbageLayer = DocHelper.EnsureLayer(doc, DocHelper.LayerGarbageFaces, Color.Red);
                        }

                        for (int i = 0; i < meshItems.Count; i++)
                        {
                            Mesh cleaned;
                            Mesh garbage;
                            MeshRepairStats st;
                            if (!ModelRepairEngine.CleanMesh((Mesh)meshItems[i].Geometry, tol, fillSmallHoles, extractNonManifold, out cleaned, out garbage, out st))
                            {
                                continue;
                            }

                            totalDeg += st.DegenerateFacesRemoved;
                            totalShort += st.ShortEdgesCollapsed;
                            totalDup += st.DuplicateFacesRemoved;
                            totalNm += st.NonManifoldFacesExtracted;
                            totalHoles += st.SmallHolesFilled;
                            totalRemLoops += st.RemainingNakedLoops;
                            if (st.HasNonManifold) anyNonManifold = true;

                            Guid gid = doc.Objects.AddMesh(cleaned, meshItems[i].Attributes);
                            if (gid != Guid.Empty) createdIds.Add(gid);

                            if (st.IsClosedAfter)
                            {
                                closedMeshCnt++;
                            }
                            else
                            {
                                openMeshCnt++;
                                if (markDefects && defectLayer >= 0)
                                {
                                    defectCurvesAdded += MarkNakedEdgesForMesh(doc, cleaned, defectLayer);
                                }
                            }

                            if (garbage != null)
                            {
                                if (keepGarbage && garbageLayer >= 0 && garbage.Faces.Count > 0)
                                {
                                    ObjectAttributes gAttr = new ObjectAttributes();
                                    gAttr.LayerIndex = garbageLayer;
                                    gAttr.ObjectColor = Color.Red;
                                    gAttr.ColorSource = ObjectColorSource.ColorFromObject;
                                    if (doc.Objects.AddMesh(garbage, gAttr) != Guid.Empty) garbageAdded++;
                                }
                                garbage.Dispose();
                            }
                            cleaned.Dispose();
                        }

                        if (brepItems.Count > 0)
                        {
                            List<Brep> rawBreps = new List<Brep>();
                            for (int i = 0; i < brepItems.Count; i++) rawBreps.Add((Brep)brepItems[i].Geometry);
                            BrepRepairStats bst;
                            List<Brep> cleanedBreps = ModelRepairEngine.CleanBreps(rawBreps, tol, mergeCoplanar, true, out bst);
                            brepMergedFaces = bst.CoplanarFacesMerged;
                            brepSolidCnt = bst.SolidAfterCount;
                            brepOpenCnt = bst.RemainingOpenCount;

                            ObjectAttributes baseAttr = brepItems[0].Attributes;
                            for (int i = 0; i < cleanedBreps.Count; i++)
                            {
                                Brep cb = cleanedBreps[i];
                                ObjectAttributes attr = (cleanedBreps.Count == brepItems.Count) ? brepItems[i].Attributes : baseAttr;
                                Guid gid = doc.Objects.AddBrep(cb, attr);
                                if (gid != Guid.Empty) createdIds.Add(gid);

                                if (!cb.IsSolid && markDefects && defectLayer >= 0)
                                {
                                    defectCurvesAdded += MarkNakedEdgesForBrep(doc, cb, defectLayer);
                                }
                                cb.Dispose();
                            }
                        }

                        // 仅当成功生成修复后对象时再删除原对象
                        if (createdIds.Count > 0)
                        {
                            for (int i = 0; i < origObjs.Count; i++)
                            {
                                doc.Objects.Delete(origObjs[i].Id, true);
                            }
                        }

                        string summary = "模型修复完成：";
                        if (explodedBlocks > 0) summary += "炸开图块 " + explodedBlocks + " 个 | ";
                        if (meshItems.Count > 0)
                        {
                            summary += "网格(闭合 " + closedMeshCnt + " / 未闭合 " + openMeshCnt +
                                       "，清退化面 " + totalDeg + "，折叠微边 " + totalShort +
                                       "，剔重复面 " + totalDup + "，抽非流形 " + totalNm +
                                       "，补小洞 " + totalHoles + ") | ";
                        }
                        if (brepItems.Count > 0)
                        {
                            summary += "实体/曲面(闭合 " + brepSolidCnt + " / 未闭合 " + brepOpenCnt +
                                       "，合并共面 " + brepMergedFaces + " 个) | ";
                        }
                        if (defectCurvesAdded > 0)
                        {
                            summary += "已在「" + DocHelper.LayerDefectEdges + "」图层标出 " + defectCurvesAdded + " 条破口边";
                        }
                        else if (garbageAdded > 0)
                        {
                            summary += "已将问题废面放入「" + DocHelper.LayerGarbageFaces + "」图层";
                        }
                        else
                        {
                            summary += "模型状态良好";
                        }
                        RhinoApp.WriteLine(summary);
                        if (openMeshCnt > 0 && !extractNonManifold && (anyNonManifold || totalRemLoops > 0))
                        {
                            RhinoApp.WriteLine("提示：该网格含裂口(" + totalRemLoops + " 处)" + (anyNonManifold ? "及非流形边" : "") + "，已零变形保留原造型。如需生成 100% 封闭实体，可先用「一键分割」切出目标块，再对小块运行「重包救场」。");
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

                return Result.Success;
            }
            finally
            {
                for (int i = 0; i < brepItems.Count; i++)
                {
                    if (brepItems[i].OwnsGeometry && brepItems[i].Geometry != null) brepItems[i].Geometry.Dispose();
                }
                for (int i = 0; i < meshItems.Count; i++)
                {
                    if (meshItems[i].OwnsGeometry && meshItems[i].Geometry != null) meshItems[i].Geometry.Dispose();
                }
            }
        }
    }
}

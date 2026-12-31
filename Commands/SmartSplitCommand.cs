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
    /// 一键分割命令：沿路径线相对垂直切割（零刀缝、Brep/Mesh 通吃、支持固定块数/定尺寸、线框抠切、实时视口预览、自动防穿切）
    /// </summary>
    public class SmartSplitCommand : Command
    {
        public override string EnglishName
        {
            get { return "BT_SmartSplit"; }
        }

        private sealed class SplitTarget
        {
            public RhinoObject OrigObj;
            public Brep Brep;
            public Mesh Mesh;
        }

        private static Curve PickClosedLoopCurve(out bool cancelled)
        {
            cancelled = false;
            GetObject goLoop = new GetObject();
            goLoop.SetCommandPrompt("选择用于贯穿抠切的闭合曲线（如矩形/多边形）");
            goLoop.GeometryFilter = ObjectType.Curve;
            goLoop.SubObjectSelect = false;
            goLoop.EnablePreSelect(false, true);
            goLoop.Get();
            if (goLoop.CommandResult() != Result.Success)
            {
                cancelled = true;
                return null;
            }
            Curve c = goLoop.Object(0).Curve();
            if (c == null)
            {
                RhinoApp.WriteLine("未能获取有效曲线。");
                return null;
            }
            Curve dup = c.DuplicateCurve();
            if (!dup.IsClosed)
            {
                dup.MakeClosed(Math.Max(dup.GetLength() * 0.01, 1.0));
            }
            if (!dup.IsClosed)
            {
                dup.Dispose();
                RhinoApp.WriteLine("所选曲线不是闭合线框，请重新选择闭合曲线。");
                return null;
            }
            return dup;
        }

        private static Curve PickOrBuildPathCurve(
            BoundingBox totalBbox,
            double tol,
            out bool isLoopCutout,
            out bool cancelled)
        {
            isLoopCutout = false;
            cancelled = false;
            GetObject goPath = new GetObject();
            goPath.SetCommandPrompt("选择切割路径线（曲线或模型边缘，可多选相连边），或选择快捷方式");
            goPath.GeometryFilter = ObjectType.Curve | ObjectType.EdgeFilter;
            goPath.SubObjectSelect = true;
            goPath.EnablePreSelect(false, true);
            goPath.AcceptNothing(false);

            int optTwoPts = goPath.AddOption("两点定方向");
            int optByAxis = goPath.AddOption("按坐标轴");
            int optLoop = goPath.AddOption("线框抠切");

            while (true)
            {
                GetResult res = goPath.GetMultiple(1, 0);
                if (res == GetResult.Option)
                {
                    CommandLineOption clo = goPath.Option();
                    if (clo != null && clo.Index == optTwoPts)
                    {
                        return BuildTwoPointPath(out cancelled);
                    }
                    if (clo != null && clo.Index == optByAxis)
                    {
                        return BuildAxisPath(totalBbox, out cancelled);
                    }
                    if (clo != null && clo.Index == optLoop)
                    {
                        isLoopCutout = true;
                        return PickClosedLoopCurve(out cancelled);
                    }
                    continue;
                }
                if (res == GetResult.Object)
                {
                    break;
                }
                cancelled = true;
                return null;
            }

            List<Curve> pickedCurves = new List<Curve>();
            for (int i = 0; i < goPath.ObjectCount; i++)
            {
                ObjRef r = goPath.Object(i);
                if (r == null) continue;
                Curve c = r.Curve();
                if (c != null)
                {
                    Curve dup = c.DuplicateCurve();
                    if (dup != null && dup.IsValid && dup.GetLength() > tol)
                    {
                        pickedCurves.Add(dup);
                    }
                }
            }

            if (pickedCurves.Count == 0)
            {
                RhinoApp.WriteLine("未获取到有效的路径曲线。");
                return null;
            }

            if (pickedCurves.Count == 1)
            {
                return pickedCurves[0];
            }

            double joinTol = Math.Max(tol * 2.0, 0.01);
            Curve[] joined = Curve.JoinCurves(pickedCurves, joinTol);
            for (int i = 0; i < pickedCurves.Count; i++)
            {
                pickedCurves[i].Dispose();
            }

            if (joined == null || joined.Length == 0)
            {
                RhinoApp.WriteLine("路径拼接失败，请重新选择相连的边或单条曲线。");
                return null;
            }

            int bestIdx = 0;
            double bestLen = -1.0;
            for (int i = 0; i < joined.Length; i++)
            {
                double len = joined[i].GetLength();
                if (len > bestLen)
                {
                    bestLen = len;
                    bestIdx = i;
                }
            }

            Curve bestCurve = joined[bestIdx];
            for (int i = 0; i < joined.Length; i++)
            {
                if (i != bestIdx && joined[i] != null)
                {
                    joined[i].Dispose();
                }
            }

            if (joined.Length > 1)
            {
                RhinoApp.WriteLine("提示：所选路径不完全相连，已自动采用最长一段（长度 " + bestLen.ToString("F1") + "）。");
            }
            return bestCurve;
        }

        private static Curve BuildTwoPointPath(out bool cancelled)
        {
            cancelled = false;
            GetPoint gp1 = new GetPoint();
            gp1.SetCommandPrompt("指定切割方向起点");
            gp1.Get();
            if (gp1.CommandResult() != Result.Success)
            {
                cancelled = true;
                return null;
            }
            Point3d p1 = gp1.Point();

            GetPoint gp2 = new GetPoint();
            gp2.SetCommandPrompt("指定切割方向终点");
            gp2.SetBasePoint(p1, true);
            gp2.DrawLineFromPoint(p1, true);
            gp2.Get();
            if (gp2.CommandResult() != Result.Success)
            {
                cancelled = true;
                return null;
            }
            Point3d p2 = gp2.Point();

            if (p1.DistanceTo(p2) <= 1e-4)
            {
                RhinoApp.WriteLine("起点与终点距离过近，无法构造方向路径。");
                return null;
            }
            return new LineCurve(p1, p2);
        }

        private static Curve BuildAxisPath(BoundingBox totalBbox, out bool cancelled)
        {
            cancelled = false;
            string[] axes = new string[] { "X", "Y", "Z" };
            int axisIdx = DocHelper.GetParam<int>("SmartSplit_AxisIdx", 0);
            if (axisIdx < 0 || axisIdx > 2) axisIdx = 0;

            GetOption go = new GetOption();
            go.SetCommandPrompt("选择切割方向坐标轴后按回车");
            go.AcceptNothing(true);
            int optAxis = go.AddOptionList("方向", axes, axisIdx);

            while (true)
            {
                GetResult res = go.Get();
                if (res == GetResult.Option)
                {
                    CommandLineOption clo = go.Option();
                    if (clo != null && clo.Index == optAxis)
                    {
                        axisIdx = clo.CurrentListOptionIndex;
                    }
                    continue;
                }
                if (res == GetResult.Nothing)
                {
                    break;
                }
                cancelled = true;
                return null;
            }

            DocHelper.SetParam<int>("SmartSplit_AxisIdx", axisIdx);
            Point3d c = totalBbox.Center;
            if (axisIdx == 0)
            {
                return new LineCurve(new Point3d(totalBbox.Min.X, c.Y, c.Z), new Point3d(totalBbox.Max.X, c.Y, c.Z));
            }
            if (axisIdx == 1)
            {
                return new LineCurve(new Point3d(c.X, totalBbox.Min.Y, c.Z), new Point3d(c.X, totalBbox.Max.Y, c.Z));
            }
            return new LineCurve(new Point3d(c.X, c.Y, totalBbox.Min.Z), new Point3d(c.X, c.Y, totalBbox.Max.Z));
        }

        private static void UpdatePreview(
            SmartSplitPreviewConduit conduit,
            Curve pathCurve,
            List<SplitTarget> targets,
            List<PathCutStation> stations,
            int totalMeshFaces,
            int splitMode,
            int remainderMode,
            bool reverse,
            int scopeMode,
            double customRadius,
            double globalDiag,
            double tol,
            out bool usedLightMeshPreview)
        {
            usedLightMeshPreview = false;
            conduit.ClearData();
            conduit.PathCurve = pathCurve;

            double arrowLen = Math.Max(Math.Min(pathCurve.GetLength() * 0.12, globalDiag * 0.18), 25.0);
            conduit.ArrowLength = arrowLen;

            bool showFromEnd = (splitMode == (int)SmartSplitMode.ByLength) && (remainderMode != (int)SmartSplitRemainderMode.Symmetric) && reverse && !pathCurve.IsClosed;
            if (showFromEnd)
            {
                conduit.StartPoint = pathCurve.PointAtEnd;
                Vector3d endTan = pathCurve.TangentAt(pathCurve.Domain.T1);
                if (!endTan.IsValid || endTan.IsTiny()) endTan = Vector3d.XAxis;
                conduit.StartDirection = -endTan;
                conduit.StatusBadge = "起点(反转)";
            }
            else
            {
                conduit.StartPoint = pathCurve.PointAtStart;
                Vector3d startTan = pathCurve.TangentAt(pathCurve.Domain.T0);
                if (!startTan.IsValid || startTan.IsTiny()) startTan = Vector3d.XAxis;
                conduit.StartDirection = (reverse && splitMode == (int)SmartSplitMode.ByLength && pathCurve.IsClosed) ? -startTan : startTan;
                conduit.StatusBadge = "起点";
            }

            bool computeBrepIntersections = stations.Count <= 60;
            bool computeMeshIntersections = (totalMeshFaces <= 100000) && (stations.Count <= 25);
            if (totalMeshFaces > 0 && !computeMeshIntersections)
            {
                usedLightMeshPreview = true;
            }

            for (int i = 0; i < stations.Count; i++)
            {
                PathCutStation st = stations[i];
                conduit.CutPoints.Add(st.Point);
                bool anyQuad = false;

                for (int t = 0; t < targets.Count; t++)
                {
                    SplitTarget tgt = targets[t];
                    if (tgt.Brep != null && computeBrepIntersections)
                    {
                        Curve[] interCrvs;
                        Point3d[] quad;
                        Brep cutter = SplitGeometryEngine.BuildCutterForBrepAtStation(
                            tgt.Brep, st, scopeMode, customRadius, globalDiag, tol, out interCrvs, out quad);
                        if (cutter != null) cutter.Dispose();
                        if (interCrvs != null)
                        {
                            for (int k = 0; k < interCrvs.Length; k++)
                            {
                                if (interCrvs[k] != null) conduit.IntersectionCurves.Add(interCrvs[k]);
                            }
                        }
                        if (quad != null)
                        {
                            conduit.CutPlaneQuads.Add(quad);
                            anyQuad = true;
                        }
                    }
                    else if (tgt.Mesh != null && computeMeshIntersections)
                    {
                        Polyline[] hitPolys;
                        Point3d[] quad;
                        Mesh mCutter = ModelRepairEngine.BuildLocalMeshCutter(
                            tgt.Mesh, st, scopeMode, customRadius, globalDiag, tol, out hitPolys, out quad);
                        if (mCutter != null) mCutter.Dispose();
                        if (hitPolys != null)
                        {
                            for (int k = 0; k < hitPolys.Length; k++)
                            {
                                if (hitPolys[k] != null && hitPolys[k].Count >= 2)
                                {
                                    conduit.IntersectionCurves.Add(new PolylineCurve(hitPolys[k]));
                                }
                            }
                        }
                        if (quad != null)
                        {
                            conduit.CutPlaneQuads.Add(quad);
                            anyQuad = true;
                        }
                    }
                }

                if (!anyQuad)
                {
                    double previewR = (scopeMode == (int)SmartSplitScopeMode.CustomRadius)
                        ? Math.Max(customRadius, tol * 10.0)
                        : Math.Max(globalDiag * 0.16, 35.0);
                    Plane pl = st.CutPlane;
                    conduit.CutPlaneQuads.Add(new Point3d[]
                    {
                        pl.PointAt(-previewR, -previewR),
                        pl.PointAt(previewR, -previewR),
                        pl.PointAt(previewR, previewR),
                        pl.PointAt(-previewR, previewR)
                    });
                }
            }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            // 第一步：选择待分割实体、曲面或网格
            GetObject go = new GetObject();
            go.SetCommandPrompt("选择要分割的实体、曲面或网格（可多选）");
            go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion | ObjectType.Mesh;
            go.SubObjectSelect = false;
            go.EnablePreSelect(true, true);
            go.GetMultiple(1, 0);
            if (go.CommandResult() != Result.Success)
            {
                return go.CommandResult();
            }

            List<SplitTarget> targets = new List<SplitTarget>();
            BoundingBox totalBbox = BoundingBox.Empty;
            int totalMeshFaces = 0;

            for (int i = 0; i < go.ObjectCount; i++)
            {
                RhinoObject obj = go.Object(i).Object();
                if (obj == null) continue;

                Mesh asMesh = obj.Geometry as Mesh;
                if (asMesh != null)
                {
                    SplitTarget st = new SplitTarget();
                    st.OrigObj = obj;
                    st.Mesh = asMesh.DuplicateMesh();
                    targets.Add(st);
                    totalMeshFaces += asMesh.Faces.Count;
                    totalBbox.Union(asMesh.GetBoundingBox(true));
                    continue;
                }

                Brep b = DocHelper.CoerceBrep(obj);
                if (b != null)
                {
                    SplitTarget st = new SplitTarget();
                    st.OrigObj = obj;
                    st.Brep = b;
                    targets.Add(st);
                    totalBbox.Union(b.GetBoundingBox(true));
                }
            }

            if (targets.Count == 0 || !totalBbox.IsValid)
            {
                RhinoApp.WriteLine("未选中有效的实体、曲面或网格。");
                return Result.Cancel;
            }

            double tol = doc.ModelAbsoluteTolerance;
            double globalDiag = Math.Max(totalBbox.Diagonal.Length, 100.0);
            Plane activeCPlane = doc.Views.ActiveView != null ? doc.Views.ActiveView.ActiveViewport.ConstructionPlane() : Plane.WorldXY;
            Curve pathCurve = null;

            try
            {
                // 取消选中高亮，避免遮挡第二步点选模型边缘
                doc.Objects.UnselectAll();
                doc.Views.Redraw();

                // 第二步：选择路径线（曲线 / 边缘 / 两点 / 坐标轴 / 线框抠切）
                bool isLoopCutout;
                bool pathCancelled;
                pathCurve = PickOrBuildPathCurve(totalBbox, tol, out isLoopCutout, out pathCancelled);
                if (pathCurve == null)
                {
                    return pathCancelled ? Result.Cancel : Result.Failure;
                }

                // 闭合线框抠切模式：直接贯穿抠切并强力封口
                if (isLoopCutout)
                {
                    Plane loopPlane;
                    if (!pathCurve.TryGetPlane(out loopPlane, Math.Max(tol * 20.0, 0.5)))
                    {
                        loopPlane = activeCPlane;
                    }

                    List<Guid> loopCreated = new List<Guid>();
                    int loopFailed = 0;

                    doc.Views.RedrawEnabled = false;
                    try
                    {
                        for (int i = 0; i < targets.Count; i++)
                        {
                            SplitTarget tgt = targets[i];
                            ObjectAttributes origAttr = tgt.OrigObj.Attributes.Duplicate();
                            List<Guid> addedForObj = new List<Guid>();
                            bool ok = true;
                            string errMsg = "";

                            if (tgt.Brep != null)
                            {
                                List<Brep> pieces;
                                if (!ModelRepairEngine.SplitBrepByClosedLoop(tgt.Brep, pathCurve, loopPlane, globalDiag, tol, out pieces, out errMsg))
                                {
                                    loopFailed++;
                                    RhinoApp.WriteLine("跳过：" + errMsg);
                                    continue;
                                }
                                for (int p = 0; p < pieces.Count; p++)
                                {
                                    Guid gid = doc.Objects.AddBrep(pieces[p], origAttr);
                                    if (gid == Guid.Empty) ok = false;
                                    else addedForObj.Add(gid);
                                    pieces[p].Dispose();
                                }
                            }
                            else if (tgt.Mesh != null)
                            {
                                List<Mesh> pieces;
                                if (!ModelRepairEngine.SplitMeshByClosedLoop(tgt.Mesh, pathCurve, loopPlane, globalDiag, tol, out pieces, out errMsg))
                                {
                                    loopFailed++;
                                    RhinoApp.WriteLine("跳过：" + errMsg);
                                    continue;
                                }
                                for (int p = 0; p < pieces.Count; p++)
                                {
                                    Guid gid = doc.Objects.AddMesh(pieces[p], origAttr);
                                    if (gid == Guid.Empty) ok = false;
                                    else addedForObj.Add(gid);
                                    pieces[p].Dispose();
                                }
                            }

                            if (ok && addedForObj.Count > 0)
                            {
                                doc.Objects.Delete(tgt.OrigObj.Id, true);
                                loopCreated.AddRange(addedForObj);
                            }
                            else
                            {
                                for (int a = 0; a < addedForObj.Count; a++) doc.Objects.Delete(addedForObj[a], true);
                                loopFailed++;
                            }
                        }
                    }
                    finally
                    {
                        doc.Views.RedrawEnabled = true;
                        doc.Views.Redraw();
                    }

                    if (loopCreated.Count > 0)
                    {
                        doc.Objects.UnselectAll();
                        doc.Objects.Select(loopCreated);
                        doc.Views.Redraw();
                    }

                    RhinoApp.WriteLine(
                        "线框抠切完成：共生成 " + loopCreated.Count + " 块（已保留原图层与线框）" +
                        (loopFailed > 0 ? ("，跳过 " + loopFailed + " 个物件") : "") + "。");
                    return Result.Success;
                }

                // 第三步：检测是否选中闭合平面线框（支持自动预设「线框抠切」），并进入实时预览调参循环
                bool pathClosed = pathCurve.IsClosed;
                Plane detectedLoopPlane = activeCPlane;
                bool isPlanarClosedLoop = pathClosed && pathCurve.TryGetPlane(out detectedLoopPlane, Math.Max(tol * 20.0, 0.5));
                if (!isPlanarClosedLoop)
                {
                    detectedLoopPlane = activeCPlane;
                }

                int splitMode = DocHelper.GetParam<int>("SmartSplit_SplitMode", 0);
                if (splitMode > 1) splitMode = 0;
                if (isPlanarClosedLoop)
                {
                    // 选中闭合平面框（如红框/矩形）时自动设为「线框抠切」
                    splitMode = 2;
                }

                int countVal = DocHelper.GetParam<int>("SmartSplit_Count", 4);
                double stepLength = DocHelper.GetParam<double>("SmartSplit_StepLength", 600.0);
                int remainderMode = DocHelper.GetParam<int>("SmartSplit_RemainderMode", 0);
                bool reverse = DocHelper.GetParam<bool>("SmartSplit_Reverse", false);
                int orientMode = DocHelper.GetParam<int>("SmartSplit_OrientMode", 0);
                int scopeMode = DocHelper.GetParam<int>("SmartSplit_ScopeMode", 0);
                double savedRadius = DocHelper.GetParam<double>("SmartSplit_CustomRadius", 0.0);
                double customRadius = savedRadius > 1.0 ? savedRadius : Math.Max(Math.Round(globalDiag * 0.25, 0), 50.0);

                if (countVal < 2) countVal = 2;
                if (stepLength <= 0.1) stepLength = 600.0;

                string[] modeNames = isPlanarClosedLoop
                    ? new string[] { "等分数", "定尺寸", "线框抠切" }
                    : new string[] { "等分数", "定尺寸" };
                string[] remNames = new string[] { "留尾块", "并入末块", "两端对称" };
                string[] orientNames = new string[] { "3D垂直", "竖直切割", "平行切割" };
                string[] scopeNames = new string[] { "自动防穿切", "贯通全实体", "局部半径" };

                double totalPathLen = pathCurve.GetLength();

                SmartSplitPreviewConduit conduit = new SmartSplitPreviewConduit();
                conduit.Enabled = true;
                List<PathCutStation> stations = new List<PathCutStation>();

                try
                {
                    while (true)
                    {
                        if (splitMode == 2 && isPlanarClosedLoop)
                        {
                            conduit.ClearData();
                            conduit.PathCurve = pathCurve;
                            conduit.IntersectionCurves.Add(pathCurve.DuplicateCurve());
                            conduit.StartPoint = pathCurve.PointAtStart;
                            conduit.StartDirection = Vector3d.Unset;
                            conduit.StatusBadge = "线框抠切";
                            doc.Views.Redraw();
                            RhinoApp.WriteLine("检测到闭合平面线框，已自动设为「线框抠切」（可切换为等分数/定尺寸沿环切割），按回车极速抠切。");
                        }
                        else
                        {
                            string warnMsg;
                            stations = SplitGeometryEngine.BuildPathCutStations(
                                pathCurve,
                                splitMode,
                                countVal,
                                stepLength,
                                remainderMode,
                                reverse,
                                orientMode,
                                activeCPlane,
                                out warnMsg);

                            bool usedLightMeshPreview;
                            UpdatePreview(
                                conduit,
                                pathCurve,
                                targets,
                                stations,
                                totalMeshFaces,
                                splitMode,
                                remainderMode,
                                reverse,
                                scopeMode,
                                customRadius,
                                globalDiag,
                                tol,
                                out usedLightMeshPreview);
                            doc.Views.Redraw();

                            if (!string.IsNullOrEmpty(warnMsg))
                            {
                                RhinoApp.WriteLine("提示：" + warnMsg);
                            }
                            else
                            {
                                int expectedPieces = pathClosed ? stations.Count : (stations.Count + 1);
                                string extra = splitMode == (int)SmartSplitMode.ByCount
                                    ? ("均长约 " + (totalPathLen / countVal).ToString("F1"))
                                    : ("定距 " + stepLength.ToString("F1") + " / " + remNames[remainderMode]);
                                string perfTip = "";
                                if (usedLightMeshPreview) perfTip = "（超大网格已启用轻量刀框预览）";
                                else if (stations.Count > 60) perfTip = "（刀数>60，预览已简化为刀框）";

                                RhinoApp.WriteLine(
                                    "预览：路径总长 " + totalPathLen.ToString("F1") + (pathClosed ? "(闭合)" : "") +
                                    " | " + stations.Count + " 刀 → 约 " + expectedPieces + " 块 | " + extra + perfTip);
                            }
                        }

                        GetOption opt = new GetOption();
                        opt.SetCommandPrompt("确认预览无误后按回车执行切割");
                        opt.AcceptNothing(true);

                        int idxMode = opt.AddOptionList("模式", modeNames, splitMode);
                        OptionInteger optCount = new OptionInteger(countVal, 2, 200);
                        OptionDouble optLen = new OptionDouble(stepLength, 0.1, 1e7);
                        OptionDouble optRadius = new OptionDouble(customRadius, 1.0, 1e7);
                        int idxCount = -1;
                        int idxLen = -1;
                        int idxRem = -1;
                        int idxReverse = -1;
                        int idxOrient = -1;
                        int idxScope = -1;
                        int idxRadius = -1;

                        if (splitMode == (int)SmartSplitMode.ByCount)
                        {
                            idxCount = opt.AddOptionInteger("块数", ref optCount, "按路径真实弧长均分块数");
                        }
                        else if (splitMode == (int)SmartSplitMode.ByLength)
                        {
                            idxLen = opt.AddOptionDouble("尺寸", ref optLen, "按路径真实弧长定距尺寸");
                            idxRem = opt.AddOptionList("余料", remNames, remainderMode);
                            idxReverse = opt.AddOption("反转方向");
                        }

                        if (splitMode != 2)
                        {
                            idxOrient = opt.AddOptionList("垂直方式", orientNames, orientMode);
                            idxScope = opt.AddOptionList("范围", scopeNames, scopeMode);
                            if (scopeMode == (int)SmartSplitScopeMode.CustomRadius)
                            {
                                idxRadius = opt.AddOptionDouble("半径", ref optRadius, "局部刀片半径");
                            }
                        }

                        GetResult res = opt.Get();
                        if (res == GetResult.Option)
                        {
                            CommandLineOption clo = opt.Option();
                            if (clo == null) continue;
                            if (clo.Index == idxMode) splitMode = clo.CurrentListOptionIndex;
                            else if (clo.Index == idxCount) countVal = optCount.CurrentValue;
                            else if (clo.Index == idxLen) stepLength = optLen.CurrentValue;
                            else if (clo.Index == idxRem) remainderMode = clo.CurrentListOptionIndex;
                            else if (clo.Index == idxReverse) reverse = !reverse;
                            else if (clo.Index == idxOrient) orientMode = clo.CurrentListOptionIndex;
                            else if (clo.Index == idxScope) scopeMode = clo.CurrentListOptionIndex;
                            else if (clo.Index == idxRadius) customRadius = optRadius.CurrentValue;
                            continue;
                        }
                        if (res == GetResult.Nothing)
                        {
                            break;
                        }
                        return Result.Cancel;
                    }
                }
                finally
                {
                    conduit.Enabled = false;
                    conduit.ClearData();
                    doc.Views.Redraw();
                }

                // 若当前选择了「线框抠切」，直接执行极速闭合线框抠切
                if (splitMode == 2 && isPlanarClosedLoop)
                {
                    List<Guid> loopCreated = new List<Guid>();
                    int loopFailed = 0;

                    doc.Views.RedrawEnabled = false;
                    try
                    {
                        for (int i = 0; i < targets.Count; i++)
                        {
                            SplitTarget tgt = targets[i];
                            ObjectAttributes origAttr = tgt.OrigObj.Attributes.Duplicate();
                            List<Guid> addedForObj = new List<Guid>();
                            bool ok = true;
                            string errMsg = "";

                            if (tgt.Brep != null)
                            {
                                List<Brep> pieces;
                                if (!ModelRepairEngine.SplitBrepByClosedLoop(tgt.Brep, pathCurve, detectedLoopPlane, globalDiag, tol, out pieces, out errMsg))
                                {
                                    loopFailed++;
                                    RhinoApp.WriteLine("跳过：" + errMsg);
                                    continue;
                                }
                                for (int p = 0; p < pieces.Count; p++)
                                {
                                    Guid gid = doc.Objects.AddBrep(pieces[p], origAttr);
                                    if (gid == Guid.Empty) ok = false;
                                    else addedForObj.Add(gid);
                                    pieces[p].Dispose();
                                }
                            }
                            else if (tgt.Mesh != null)
                            {
                                List<Mesh> pieces;
                                if (!ModelRepairEngine.SplitMeshByClosedLoop(tgt.Mesh, pathCurve, detectedLoopPlane, globalDiag, tol, out pieces, out errMsg))
                                {
                                    loopFailed++;
                                    RhinoApp.WriteLine("跳过：" + errMsg);
                                    continue;
                                }
                                for (int p = 0; p < pieces.Count; p++)
                                {
                                    Guid gid = doc.Objects.AddMesh(pieces[p], origAttr);
                                    if (gid == Guid.Empty) ok = false;
                                    else addedForObj.Add(gid);
                                    pieces[p].Dispose();
                                }
                            }

                            if (ok && addedForObj.Count > 0)
                            {
                                doc.Objects.Delete(tgt.OrigObj.Id, true);
                                loopCreated.AddRange(addedForObj);
                            }
                            else
                            {
                                for (int a = 0; a < addedForObj.Count; a++) doc.Objects.Delete(addedForObj[a], true);
                                loopFailed++;
                            }
                        }
                    }
                    finally
                    {
                        doc.Views.RedrawEnabled = true;
                        doc.Views.Redraw();
                    }

                    if (loopCreated.Count > 0)
                    {
                        doc.Objects.UnselectAll();
                        doc.Objects.Select(loopCreated);
                        doc.Views.Redraw();
                    }

                    RhinoApp.WriteLine(
                        "线框抠切完成：共生成 " + loopCreated.Count + " 块（已保留原图层与线框）" +
                        (loopFailed > 0 ? ("，跳过 " + loopFailed + " 个物件") : "") + "。");
                    return Result.Success;
                }

                // 保存本次参数供下次记忆
                DocHelper.SetParam<int>("SmartSplit_SplitMode", splitMode);
                DocHelper.SetParam<int>("SmartSplit_Count", countVal);
                DocHelper.SetParam<double>("SmartSplit_StepLength", stepLength);
                DocHelper.SetParam<int>("SmartSplit_RemainderMode", remainderMode);
                DocHelper.SetParam<bool>("SmartSplit_Reverse", reverse);
                DocHelper.SetParam<int>("SmartSplit_OrientMode", orientMode);
                DocHelper.SetParam<int>("SmartSplit_ScopeMode", scopeMode);
                DocHelper.SetParam<double>("SmartSplit_CustomRadius", customRadius);

                if (stations.Count == 0)
                {
                    RhinoApp.WriteLine("当前参数下没有可执行的切位，已取消。");
                    return Result.Cancel;
                }

                // 第四步：执行切割并提交结果（保留原图层与属性，绝不删除参考路径线）
                List<Guid> created = new List<Guid>();
                int failedCount = 0;

                doc.Views.RedrawEnabled = false;
                try
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        SplitTarget tgt = targets[i];
                        ObjectAttributes origAttr = tgt.OrigObj.Attributes.Duplicate();
                        List<Guid> addedForObj = new List<Guid>();
                        bool ok = true;
                        string errMsg = "";

                        if (tgt.Brep != null)
                        {
                            List<Brep> pieces;
                            if (!SplitGeometryEngine.SplitBrepByPath(tgt.Brep, stations, scopeMode, customRadius, globalDiag, tol, out pieces, out errMsg))
                            {
                                failedCount++;
                                RhinoApp.WriteLine("跳过：" + errMsg);
                                continue;
                            }
                            for (int p = 0; p < pieces.Count; p++)
                            {
                                Guid gid = doc.Objects.AddBrep(pieces[p], origAttr);
                                if (gid == Guid.Empty) ok = false;
                                else addedForObj.Add(gid);
                                pieces[p].Dispose();
                            }
                        }
                        else if (tgt.Mesh != null)
                        {
                            List<Mesh> pieces;
                            if (!ModelRepairEngine.SplitMeshByPath(tgt.Mesh, stations, scopeMode, customRadius, globalDiag, tol, out pieces, out errMsg))
                            {
                                failedCount++;
                                RhinoApp.WriteLine("跳过：" + errMsg);
                                continue;
                            }
                            for (int p = 0; p < pieces.Count; p++)
                            {
                                Guid gid = doc.Objects.AddMesh(pieces[p], origAttr);
                                if (gid == Guid.Empty) ok = false;
                                else addedForObj.Add(gid);
                                pieces[p].Dispose();
                            }
                        }

                        if (ok && addedForObj.Count > 0)
                        {
                            doc.Objects.Delete(tgt.OrigObj.Id, true);
                            created.AddRange(addedForObj);
                        }
                        else
                        {
                            for (int a = 0; a < addedForObj.Count; a++) doc.Objects.Delete(addedForObj[a], true);
                            failedCount++;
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

                RhinoApp.WriteLine(
                    "一键分割完成：共生成 " + created.Count + " 块（已保留原图层与参考路径线）" +
                    (failedCount > 0 ? ("，跳过 " + failedCount + " 个物件") : "") + "。");
                return Result.Success;
            }
            finally
            {
                if (pathCurve != null) pathCurve.Dispose();
                for (int i = 0; i < targets.Count; i++)
                {
                    if (targets[i].Brep != null) targets[i].Brep.Dispose();
                    if (targets[i].Mesh != null) targets[i].Mesh.Dispose();
                }
            }
        }
    }
}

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
    /// 放平后的单块记录，支持收尾微调与重新排布
    /// </summary>
    internal sealed class FlattenedRecord
    {
        public Guid ObjectId;
        public string Name;
        public List<Guid> AttachedDotIds;
        public bool WasCopied;
        public Guid SourceOriginalId;

        public FlattenedRecord()
        {
            ObjectId = Guid.Empty;
            Name = "";
            AttachedDotIds = new List<Guid>();
            WasCopied = false;
            SourceOriginalId = Guid.Empty;
        }
    }

    internal sealed class FlattenOptions
    {
        public bool CopyOriginal;
        public bool IsolateDuringPick;
        public double Gap;
        public int PerRow;
        public bool AutoTopMark;
        public bool AutoModeDirect;
        public Point3d StartOrigin;
    }

    /// <summary>
    /// 放平排版共享工作流（防误捕捉五道防线：临时孤立、底层锁死、直接点面、实时预览、平度体检 + 单块微调）
    /// </summary>
    internal static class FlattenWorkflow
    {
        public static bool AskOptions(bool isAutoCommand, out FlattenOptions opts)
        {
            opts = new FlattenOptions();
            opts.CopyOriginal = DocHelper.GetParam<bool>("Flat_Copy", true);
            opts.IsolateDuringPick = DocHelper.GetParam<bool>("Flat_Isolate", true);
            opts.Gap = DocHelper.GetParam<double>("Flat_Gap", 100.0);
            opts.PerRow = DocHelper.GetParam<int>("Flat_PerRow", 0);
            opts.AutoTopMark = DocHelper.GetParam<bool>("Flat_TopMark", true);
            opts.AutoModeDirect = DocHelper.GetParam<bool>("Flat_AutoDirect", true);

            OptionToggle tgCopy = new OptionToggle(opts.CopyOriginal, "移动原物体", "复制留底");
            OptionToggle tgIsolate = new OptionToggle(opts.IsolateDuringPick, "关", "开");
            OptionDouble odGap = new OptionDouble(opts.Gap, 0.0, 100000.0);
            OptionInteger oiPerRow = new OptionInteger(opts.PerRow, 0, 200);
            OptionToggle tgTop = new OptionToggle(opts.AutoTopMark, "否", "是");
            OptionToggle tgAutoMode = new OptionToggle(opts.AutoModeDirect, "逐块点面", "一键全自动");

            GetOption go = new GetOption();
            go.SetCommandPrompt(isAutoCommand ? "自动放平参数（设置完按回车开始）" : "手动放平参数（设置完按回车开始）");
            go.AcceptNothing(true);
            if (isAutoCommand)
            {
                go.AddOptionToggle("模式", ref tgAutoMode);
            }
            go.AddOptionToggle("保留原模型", ref tgCopy);
            go.AddOptionToggle("孤立当前块", ref tgIsolate);
            go.AddOptionDouble("间距", ref odGap);
            go.AddOptionInteger("每行数量", ref oiPerRow, "0=全部排一行");
            go.AddOptionToggle("标记顶字", ref tgTop);

            while (true)
            {
                GetResult r = go.Get();
                if (r == GetResult.Option) continue;
                if (r == GetResult.Nothing) break;
                return false;
            }

            opts.CopyOriginal = tgCopy.CurrentValue;
            opts.IsolateDuringPick = tgIsolate.CurrentValue;
            opts.Gap = odGap.CurrentValue;
            opts.PerRow = oiPerRow.CurrentValue;
            opts.AutoTopMark = tgTop.CurrentValue;
            opts.AutoModeDirect = tgAutoMode.CurrentValue;

            DocHelper.SetParam<bool>("Flat_Copy", opts.CopyOriginal);
            DocHelper.SetParam<bool>("Flat_Isolate", opts.IsolateDuringPick);
            DocHelper.SetParam<double>("Flat_Gap", opts.Gap);
            DocHelper.SetParam<int>("Flat_PerRow", opts.PerRow);
            DocHelper.SetParam<bool>("Flat_TopMark", opts.AutoTopMark);
            DocHelper.SetParam<bool>("Flat_AutoDirect", opts.AutoModeDirect);

            GetPoint gp = new GetPoint();
            gp.SetCommandPrompt("点击排版起点（建议选在空地上，避免叠在原模型原点）");
            gp.AcceptNothing(true);
            GetResult pr = gp.Get();
            if (pr == GetResult.Point)
            {
                opts.StartOrigin = gp.Point();
                opts.StartOrigin.Z = 0.0;
            }
            else if (pr == GetResult.Nothing)
            {
                opts.StartOrigin = Point3d.Origin;
            }
            else
            {
                return false;
            }

            return true;
        }

        public static List<RhinoObject> SelectAndSortObjects(RhinoDoc doc)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("框选要放平排版的实体或曲面（回车确认）");
            go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion;
            go.SubObjectSelect = false;
            go.GroupSelect = false;
            go.EnablePreSelect(true, true);
            go.GetMultiple(1, 0);
            if (go.CommandResult() != Result.Success)
            {
                return null;
            }

            List<RhinoObject> list = new List<RhinoObject>();
            for (int i = 0; i < go.ObjectCount; i++)
            {
                RhinoObject o = go.Object(i).Object();
                if (o != null) list.Add(o);
            }

            // 有编号的按自然数字序排列，未命名的排在后面
            list.Sort(delegate(RhinoObject a, RhinoObject b)
            {
                string na = a.Attributes.Name == null ? "" : a.Attributes.Name.Trim();
                string nb = b.Attributes.Name == null ? "" : b.Attributes.Name.Trim();
                bool hasA = !string.IsNullOrEmpty(na);
                bool hasB = !string.IsNullOrEmpty(nb);
                if (hasA && hasB) return DocHelper.NaturalSortCompare(na, nb);
                if (hasA) return -1;
                if (hasB) return 1;
                return a.RuntimeSerialNumber.CompareTo(b.RuntimeSerialNumber);
            });

            doc.Objects.UnselectAll();
            doc.Views.Redraw();
            return list;
        }

        public static FlattenedRecord ApplyFlattenTransform(
            RhinoDoc doc,
            RhinoObject sourceObj,
            Plane sourceOrientedPlane,
            Point3d? topRefWorldPt,
            FlattenOptions opts)
        {
            Transform xform = Transform.PlaneToPlane(sourceOrientedPlane, Plane.WorldXY);

            FlattenedRecord rec = new FlattenedRecord();
            rec.Name = sourceObj.Attributes.Name == null ? "" : sourceObj.Attributes.Name.Trim();
            rec.WasCopied = opts.CopyOriginal;
            rec.SourceOriginalId = sourceObj.Id;

            if (opts.CopyOriginal)
            {
                Guid dupId = doc.Objects.Duplicate(sourceObj.Id);
                if (dupId == Guid.Empty) return null;
                Guid movedId = doc.Objects.Transform(dupId, xform, true);
                rec.ObjectId = movedId != Guid.Empty ? movedId : dupId;

                // 复制原本绑定的编号 TextDot 一并随行
                List<Guid> origDots = DocHelper.FindDotsForOwner(doc, sourceObj, DocHelper.DotKindName, true);
                for (int i = 0; i < origDots.Count; i++)
                {
                    Guid dupDot = doc.Objects.Duplicate(origDots[i]);
                    if (dupDot != Guid.Empty)
                    {
                        Guid mDot = doc.Objects.Transform(dupDot, xform, true);
                        Guid finalDot = mDot != Guid.Empty ? mDot : dupDot;
                        DocHelper.AttachDot(doc, finalDot, rec.ObjectId, DocHelper.DotKindName);
                        rec.AttachedDotIds.Add(finalDot);
                    }
                }
            }
            else
            {
                List<Guid> origDots = DocHelper.FindDotsForOwner(doc, sourceObj, null, true);
                Guid movedId = doc.Objects.Transform(sourceObj.Id, xform, true);
                rec.ObjectId = movedId != Guid.Empty ? movedId : sourceObj.Id;

                for (int i = 0; i < origDots.Count; i++)
                {
                    Guid mDot = doc.Objects.Transform(origDots[i], xform, true);
                    Guid finalDot = mDot != Guid.Empty ? mDot : origDots[i];
                    DocHelper.AttachDot(doc, finalDot, rec.ObjectId, DocHelper.DotKindName);
                    rec.AttachedDotIds.Add(finalDot);
                }
            }

            if (opts.AutoTopMark && topRefWorldPt.HasValue)
            {
                Point3d markPt = topRefWorldPt.Value;
                markPt.Transform(xform);
                int topLayerIdx = DocHelper.EnsureLayer(doc, DocHelper.LayerTopMarks, System.Drawing.Color.FromArgb(225, 115, 25));
                ObjectAttributes dotAttr = new ObjectAttributes();
                dotAttr.LayerIndex = topLayerIdx;
                dotAttr.SetUserString(DocHelper.KeyOwnerId, rec.ObjectId.ToString("N"));
                dotAttr.SetUserString(DocHelper.KeyDotKind, DocHelper.DotKindTop);
                Guid topDotId = doc.Objects.AddTextDot("顶", markPt, dotAttr);
                if (topDotId != Guid.Empty)
                {
                    rec.AttachedDotIds.Add(topDotId);
                }
            }

            return rec;
        }

        public static void ArrangeRecords(RhinoDoc doc, List<FlattenedRecord> records, FlattenOptions opts)
        {
            if (records == null || records.Count == 0) return;

            int perRow = opts.PerRow;
            double gap = Math.Max(0.0, opts.Gap);
            double cursorX = opts.StartOrigin.X;
            double rowBaseY = opts.StartOrigin.Y;
            double rowMaxDepth = 0.0;
            int colCount = 0;

            doc.Views.RedrawEnabled = false;
            try
            {
                for (int i = 0; i < records.Count; i++)
                {
                    FlattenedRecord rec = records[i];
                    RhinoObject obj = doc.Objects.FindId(rec.ObjectId);
                    if (obj == null) continue;
                    BoundingBox bb = obj.Geometry.GetBoundingBox(true);
                    if (!bb.IsValid) continue;

                    double width = bb.Max.X - bb.Min.X;
                    double depth = bb.Max.Y - bb.Min.Y;
                    double yCenter = (bb.Min.Y + bb.Max.Y) * 0.5;

                    if (perRow > 0 && colCount >= perRow)
                    {
                        cursorX = opts.StartOrigin.X;
                        rowBaseY -= (rowMaxDepth + gap);
                        rowMaxDepth = 0.0;
                        colCount = 0;
                    }

                    double moveX = cursorX - bb.Min.X;
                    double moveY = rowBaseY - yCenter;
                    double moveZ = -bb.Min.Z;
                    Transform mv = Transform.Translation(moveX, moveY, moveZ);

                    doc.Objects.Transform(obj.Id, mv, true);
                    for (int d = 0; d < rec.AttachedDotIds.Count; d++)
                    {
                        doc.Objects.Transform(rec.AttachedDotIds[d], mv, true);
                    }

                    cursorX += width + gap;
                    if (depth > rowMaxDepth) rowMaxDepth = depth;
                    colCount++;
                }
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }
        }

        public static List<int> RunFlatnessCheck(RhinoDoc doc, List<FlattenedRecord> records)
        {
            List<double> thicknesses = new List<double>();
            for (int i = 0; i < records.Count; i++)
            {
                RhinoObject obj = doc.Objects.FindId(records[i].ObjectId);
                if (obj == null)
                {
                    thicknesses.Add(0.0);
                    continue;
                }
                BoundingBox bb = obj.Geometry.GetBoundingBox(true);
                thicknesses.Add(bb.IsValid ? (bb.Max.Z - bb.Min.Z) : 0.0);
            }

            List<int> outliers = FlattenEngine.CheckFlatnessOutliers(thicknesses);
            if (outliers.Count > 0)
            {
                List<string> warnNames = new List<string>();
                List<Guid> warnIds = new List<Guid>();
                for (int i = 0; i < outliers.Count; i++)
                {
                    int idx = outliers[i];
                    string label = string.IsNullOrEmpty(records[idx].Name) ? ("第" + (idx + 1) + "块") : records[idx].Name;
                    warnNames.Add(label + "(" + thicknesses[idx].ToString("F1") + "mm)");
                    warnIds.Add(records[idx].ObjectId);
                }
                RhinoApp.WriteLine("【平度体检警告】以下板材放平后 Z 厚度明显偏高，疑似没放平：" + string.Join("、", warnNames.ToArray()));
                RhinoApp.WriteLine("提示：在下方微调环节输入 P 再点选该板材，即可原地重选贴地面！");
                doc.Objects.UnselectAll();
                doc.Objects.Select(warnIds);
                doc.Views.Redraw();
            }
            else
            {
                RhinoApp.WriteLine("【平度体检通过】所有板材放平高度一致，无明显翘起。");
            }
            return outliers;
        }

        public static void RunFineTuneLoop(RhinoDoc doc, List<FlattenedRecord> records, FlattenOptions opts)
        {
            if (records.Count == 0) return;

            Dictionary<Guid, FlattenedRecord> map = new Dictionary<Guid, FlattenedRecord>();
            for (int i = 0; i < records.Count; i++)
            {
                map[records[i].ObjectId] = records[i];
            }

            // 缩放预览所有放平结果
            BoundingBox allBb = BoundingBox.Empty;
            for (int i = 0; i < records.Count; i++)
            {
                RhinoObject o = doc.Objects.FindId(records[i].ObjectId);
                if (o != null) allBb.Union(o.Geometry.GetBoundingBox(true));
            }
            if (allBb.IsValid)
            {
                DocHelper.ZoomToBoundingBoxWithMargin(doc, allBb, 1.2);
            }

            while (true)
            {
                GetObject go = new GetObject();
                go.SetCommandPrompt("收尾微调：点选板材单独翻面180°（R=转90°  P=重选基准面  A=全部翻180°  回车=完成）");
                go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion;
                go.SubObjectSelect = false;
                go.EnablePreSelect(false, false);
                go.AcceptNothing(true);
                int optRot90 = go.AddOption("R_转90度");
                int optRepick = go.AddOption("P_重选基准面");
                int optFlipAll = go.AddOption("A_全部翻180度");

                go.SetCustomGeometryFilter(delegate(RhinoObject rhObj, GeometryBase geom, ComponentIndex ci)
                {
                    return rhObj != null && map.ContainsKey(rhObj.Id);
                });

                GetResult r = go.Get();
                if (r == GetResult.Nothing)
                {
                    break;
                }
                if (r == GetResult.Cancel)
                {
                    break;
                }

                if (r == GetResult.Option)
                {
                    int idx = go.Option().Index;
                    if (idx == optFlipAll)
                    {
                        FlipAll(doc, records);
                        ArrangeRecords(doc, records, opts);
                    }
                    else if (idx == optRot90)
                    {
                        RotateSingle90(doc, map);
                        ArrangeRecords(doc, records, opts);
                    }
                    else if (idx == optRepick)
                    {
                        RepickSingleFace(doc, map, opts);
                        ArrangeRecords(doc, records, opts);
                    }
                    continue;
                }

                if (r == GetResult.Object)
                {
                    Guid id = go.Object(0).ObjectId;
                    FlattenedRecord rec;
                    if (map.TryGetValue(id, out rec))
                    {
                        FlipSingle(doc, rec, Vector3d.YAxis, Math.PI);
                        ArrangeRecords(doc, records, opts);
                    }
                }
            }

            // 最终选中所有放平结果
            List<Guid> finalIds = new List<Guid>();
            for (int i = 0; i < records.Count; i++) finalIds.Add(records[i].ObjectId);
            doc.Objects.UnselectAll();
            doc.Objects.Select(finalIds);
            doc.Views.Redraw();
            RhinoApp.WriteLine("放平排版完成：共处理 " + records.Count + " 块板材（底面已贴齐 Z=0）。");
        }

        private static void FlipSingle(RhinoDoc doc, FlattenedRecord rec, Vector3d axis, double angleRad)
        {
            RhinoObject obj = doc.Objects.FindId(rec.ObjectId);
            if (obj == null) return;
            Point3d center = DocHelper.GetGeometryCenter(obj);
            Transform xf = Transform.Rotation(angleRad, axis, center);
            doc.Objects.Transform(obj.Id, xf, true);
            for (int i = 0; i < rec.AttachedDotIds.Count; i++)
            {
                doc.Objects.Transform(rec.AttachedDotIds[i], xf, true);
            }
            doc.Views.Redraw();
        }

        private static void FlipAll(RhinoDoc doc, List<FlattenedRecord> records)
        {
            doc.Views.RedrawEnabled = false;
            try
            {
                for (int i = 0; i < records.Count; i++)
                {
                    FlipSingle(doc, records[i], Vector3d.YAxis, Math.PI);
                }
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }
        }

        private static void RotateSingle90(RhinoDoc doc, Dictionary<Guid, FlattenedRecord> map)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("点选要逆时针旋转 90° 的板材");
            go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion;
            go.SubObjectSelect = false;
            go.EnablePreSelect(false, false);
            go.SetCustomGeometryFilter(delegate(RhinoObject rhObj, GeometryBase geom, ComponentIndex ci)
            {
                return rhObj != null && map.ContainsKey(rhObj.Id);
            });
            if (go.Get() == GetResult.Object)
            {
                FlattenedRecord rec;
                if (map.TryGetValue(go.Object(0).ObjectId, out rec))
                {
                    FlipSingle(doc, rec, Vector3d.ZAxis, Math.PI * 0.5);
                }
            }
        }

        private static void RepickSingleFace(RhinoDoc doc, Dictionary<Guid, FlattenedRecord> map, FlattenOptions opts)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("点选要重新放平的板材");
            go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion;
            go.SubObjectSelect = false;
            go.EnablePreSelect(false, false);
            go.SetCustomGeometryFilter(delegate(RhinoObject rhObj, GeometryBase geom, ComponentIndex ci)
            {
                return rhObj != null && map.ContainsKey(rhObj.Id);
            });
            if (go.Get() != GetResult.Object) return;

            FlattenedRecord rec;
            if (!map.TryGetValue(go.Object(0).ObjectId, out rec)) return;

            RhinoObject targetObj = doc.Objects.FindId(rec.ObjectId);
            if (targetObj == null) return;

            Plane chosenPlane;
            Point3d? topPt;
            int action = PickFaceForObject(doc, targetObj, "重选贴地面", null, out chosenPlane, out topPt);
            if (action == 1 && chosenPlane.IsValid)
            {
                Transform xf = Transform.PlaneToPlane(chosenPlane, Plane.WorldXY);
                doc.Objects.Transform(rec.ObjectId, xf, true);
                for (int i = 0; i < rec.AttachedDotIds.Count; i++)
                {
                    doc.Objects.Transform(rec.AttachedDotIds[i], xf, true);
                }
            }
        }

        /// <summary>
        /// 单块点面选取（免 Ctrl+Shift，底层锁死只认 targetObj）
        /// 返回：1=成功，0=跳过，-1=上一块，-2=切到三点，-3=结束
        /// </summary>
        public static int PickFaceForObject(
            RhinoDoc doc,
            RhinoObject targetObj,
            string label,
            DocHelper.IsolationScope iso,
            out Plane orientedPlane,
            out Point3d? topRefPt)
        {
            orientedPlane = Plane.Unset;
            topRefPt = null;
            double tol = doc.ModelAbsoluteTolerance;
            Guid targetId = targetObj.Id;

            while (true)
            {
                GetObject go = new GetObject();
                go.SetCommandPrompt(label + "：直接点选要【贴地】的面（免 Ctrl+Shift）");
                go.GeometryFilter = ObjectType.Surface;
                go.SubObjectSelect = true;
                go.EnablePreSelect(false, false);
                go.AcceptNothing(true);

                int opt3pt = go.AddOption("3_切三点模式");
                int optSkip = go.AddOption("S_跳过");
                int optBack = go.AddOption("B_上一块");
                int optIso = -1;
                if (iso != null)
                {
                    optIso = go.AddOption(iso.IsEnabled ? "I_关闭孤立" : "I_开启孤立");
                }

                // 底层锁死：只允许点选当前这一块零件的子面，杜绝手滑吸到隔壁物体
                go.SetCustomGeometryFilter(delegate(RhinoObject rhObj, GeometryBase geom, ComponentIndex ci)
                {
                    return rhObj != null && rhObj.Id == targetId;
                });

                GetResult r = go.Get();
                if (r == GetResult.Nothing || r == GetResult.Cancel) return -3;
                if (r == GetResult.Option)
                {
                    int idx = go.Option().Index;
                    if (idx == opt3pt) return -2;
                    if (idx == optSkip) return 0;
                    if (idx == optBack) return -1;
                    if (iso != null && idx == optIso)
                    {
                        iso.SetEnabled(!iso.IsEnabled, targetId, null);
                        continue;
                    }
                    continue;
                }

                if (r == GetResult.Object)
                {
                    ObjRef objRef = go.Object(0);
                    BrepFace face = objRef.Face();
                    if (face == null)
                    {
                        Brep singleB = DocHelper.CoerceBrep(targetObj);
                        if (singleB != null && singleB.Faces.Count == 1)
                        {
                            face = singleB.Faces[0];
                        }
                    }
                    if (face == null)
                    {
                        RhinoApp.WriteLine("未能读取所选子面，请重试或输入 3 切换到三点模式。");
                        continue;
                    }

                    Plane facePlane;
                    if (!FlattenEngine.ExtractPlaneFromFace(face, tol, out facePlane))
                    {
                        RhinoApp.WriteLine("该面起伏过大无法拟合基准平面，请换一张面或输入 3 切换到三点模式。");
                        continue;
                    }

                    orientedPlane = FlattenEngine.OrientFacePlaneForGround(facePlane, true);
                    BoundingBox bb = targetObj.Geometry.GetBoundingBox(true);
                    if (bb.IsValid)
                    {
                        Point3d topGuess = bb.Center + Vector3d.ZAxis * ((bb.Max.Z - bb.Min.Z) * 0.45);
                        topRefPt = topGuess;
                    }
                    return 1;
                }
            }
        }

        /// <summary>
        /// 语义三点选取（光标约束在当前零件表面 + 实时蓝面/箭头预览 + U撤回 + 歪斜报警）
        /// 返回：1=成功，0=跳过，-1=上一块，-2=切回点面，-3=结束
        /// </summary>
        public static int PickThreePointsForObject(
            RhinoDoc doc,
            RhinoObject targetObj,
            string label,
            DocHelper.IsolationScope iso,
            out Plane orientedPlane,
            out Point3d? topRefPt)
        {
            orientedPlane = Plane.Unset;
            topRefPt = null;
            double tol = doc.ModelAbsoluteTolerance;
            Brep targetBrep = DocHelper.CoerceBrep(targetObj);
            bool constrainSurface = DocHelper.GetParam<bool>("Flat_Constrain", true);

            ThreePointPreviewConduit conduit = new ThreePointPreviewConduit();
            conduit.Enabled = true;

            try
            {
                List<Point3d> pts = new List<Point3d>();
                while (pts.Count < 3)
                {
                    int step = pts.Count + 1;
                    conduit.HasP1 = pts.Count >= 1;
                    if (pts.Count >= 1) conduit.P1 = pts[0];
                    conduit.HasP2 = pts.Count >= 2;
                    if (pts.Count >= 2) conduit.P2 = pts[1];
                    conduit.HasCursor = false;

                    string prompt = step == 1
                        ? (label + " [1/3] 点选底边左侧点")
                        : (step == 2
                            ? (label + " [2/3] 点选底边右侧点（确定放平后的水平线）")
                            : (label + " [3/3] 点选板材上方/正面一点（确定朝上方向）"));

                    GetPoint gp = new GetPoint();
                    gp.SetCommandPrompt(prompt);
                    gp.AcceptNothing(true);

                    if (constrainSurface && targetBrep != null)
                    {
                        gp.Constrain(targetBrep, -1, -1, false);
                    }

                    int optUndo = pts.Count > 0 ? gp.AddOption("U_撤回上一点") : -1;
                    int optFace = gp.AddOption("F_直接点面");
                    int optConstrain = gp.AddOption(constrainSurface ? "C_解除表面锁定" : "C_开启表面锁定");
                    int optSkip = gp.AddOption("S_跳过");
                    int optBack = gp.AddOption("B_上一块");
                    int optIso = iso != null ? gp.AddOption(iso.IsEnabled ? "I_关闭孤立" : "I_开启孤立") : -1;

                    gp.DynamicDraw += delegate(object sender, GetPointDrawEventArgs e)
                    {
                        conduit.CursorPoint = e.CurrentPoint;
                        conduit.HasCursor = true;
                    };

                    GetResult r = gp.Get();
                    conduit.HasCursor = false;

                    if (r == GetResult.Nothing || r == GetResult.Cancel)
                    {
                        return -3;
                    }
                    if (r == GetResult.Option)
                    {
                        int idx = gp.Option().Index;
                        if (optUndo >= 0 && idx == optUndo)
                        {
                            pts.RemoveAt(pts.Count - 1);
                            continue;
                        }
                        if (idx == optFace) return -2;
                        if (idx == optConstrain)
                        {
                            constrainSurface = !constrainSurface;
                            DocHelper.SetParam<bool>("Flat_Constrain", constrainSurface);
                            continue;
                        }
                        if (idx == optSkip) return 0;
                        if (idx == optBack) return -1;
                        if (iso != null && idx == optIso)
                        {
                            iso.SetEnabled(!iso.IsEnabled, targetObj.Id, null);
                            continue;
                        }
                        continue;
                    }

                    if (r == GetResult.Point)
                    {
                        pts.Add(gp.Point());
                        if (pts.Count == 3)
                        {
                            Plane candidate;
                            string errMsg;
                            if (!FlattenEngine.BuildOrientedFlattenPlane(pts[0], pts[1], pts[2], out candidate, out errMsg))
                            {
                                RhinoApp.WriteLine("选点提示：" + errMsg);
                                pts.RemoveAt(2);
                                continue;
                            }

                            // 歪斜夹角报警（检测是否不小心吸到了厚度边/背面）
                            double angleDeg;
                            if (FlattenEngine.CheckTiltAnomaly(candidate, targetBrep, tol, out angleDeg))
                            {
                                GetOption warn = new GetOption();
                                warn.SetCommandPrompt("警告：三点平面与主面夹角约 " + angleDeg.ToString("F1") + "°，疑似误吸到背面！是否仍继续？");
                                int optRedo = warn.AddOption("重选第3点");
                                int optKeep = warn.AddOption("仍然使用");
                                if (warn.Get() == GetResult.Option && warn.Option().Index == optKeep)
                                {
                                    // 用户确认继续
                                }
                                else
                                {
                                    pts.RemoveAt(2);
                                    continue;
                                }
                            }

                            orientedPlane = candidate;
                            topRefPt = pts[2];
                            return 1;
                        }
                    }
                }
            }
            finally
            {
                conduit.Enabled = false;
                doc.Views.Redraw();
            }

            return 0;
        }
    }

    /// <summary>
    /// 自动放平排版命令（支持一键全自动 / 逐块点面 + 临时孤立 + 平度体检 + 单块微调）
    /// </summary>
    public class FlattenAutoCommand : Command
    {
        public override string EnglishName
        {
            get { return "BT_FlattenAuto"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            List<RhinoObject> objs = FlattenWorkflow.SelectAndSortObjects(doc);
            if (objs == null || objs.Count == 0) return Result.Cancel;

            FlattenOptions opts;
            if (!FlattenWorkflow.AskOptions(true, out opts)) return Result.Cancel;

            List<FlattenedRecord> records = new List<FlattenedRecord>();

            if (opts.AutoModeDirect)
            {
                double tol = doc.ModelAbsoluteTolerance;
                int skipped = 0;
                doc.Views.RedrawEnabled = false;
                try
                {
                    for (int i = 0; i < objs.Count; i++)
                    {
                        Brep b = DocHelper.CoerceBrep(objs[i]);
                        if (b == null) { skipped++; continue; }

                        Plane bestPlane;
                        if (!FlattenEngine.FindBestAutoFace(b, tol, out bestPlane))
                        {
                            skipped++;
                            continue;
                        }

                        BoundingBox bb = objs[i].Geometry.GetBoundingBox(true);
                        Point3d? topPt = null;
                        if (bb.IsValid)
                        {
                            topPt = bb.Center + Vector3d.ZAxis * ((bb.Max.Z - bb.Min.Z) * 0.45);
                        }

                        FlattenedRecord rec = FlattenWorkflow.ApplyFlattenTransform(doc, objs[i], bestPlane, topPt, opts);
                        if (rec != null) records.Add(rec);
                    }
                }
                finally
                {
                    doc.Views.RedrawEnabled = true;
                    doc.Views.Redraw();
                }

                if (skipped > 0)
                {
                    RhinoApp.WriteLine("自动放平提示：跳过 " + skipped + " 个无法提取平面的物件。");
                }
            }
            else
            {
                // 逐块点面模式（带临时孤立防误捕捉）
                RunInteractiveQueue(doc, objs, opts, false, records);
            }

            if (records.Count == 0)
            {
                RhinoApp.WriteLine("未成功放平任何板材。");
                return Result.Cancel;
            }

            FlattenWorkflow.ArrangeRecords(doc, records, opts);
            FlattenWorkflow.RunFlatnessCheck(doc, records);
            FlattenWorkflow.RunFineTuneLoop(doc, records, opts);
            return Result.Success;
        }

        internal static void RunInteractiveQueue(
            RhinoDoc doc,
            List<RhinoObject> objs,
            FlattenOptions opts,
            bool startInThreePoint,
            List<FlattenedRecord> records)
        {
            Dictionary<int, FlattenedRecord> doneByIndex = new Dictionary<int, FlattenedRecord>();
            bool useThreePoint = startInThreePoint;

            using (DocHelper.IsolationScope iso = new DocHelper.IsolationScope(doc))
            {
                if (!opts.IsolateDuringPick)
                {
                    iso.SetEnabled(false, Guid.Empty, null);
                }

                int i = 0;
                while (i < objs.Count)
                {
                    RhinoObject cur = objs[i];
                    if (cur == null || cur.IsDeleted)
                    {
                        i++;
                        continue;
                    }

                    string name = string.IsNullOrEmpty(cur.Attributes.Name) ? ("#" + (i + 1)) : cur.Attributes.Name.Trim();
                    string label = "[" + (i + 1) + "/" + objs.Count + "] " + name;

                    iso.FocusOnly(cur.Id, null);
                    DocHelper.ZoomToBoundingBoxWithMargin(doc, cur.Geometry.GetBoundingBox(true), 1.45);

                    Plane chosenPlane;
                    Point3d? topPt;
                    int action;
                    if (useThreePoint)
                    {
                        action = FlattenWorkflow.PickThreePointsForObject(doc, cur, label, iso, out chosenPlane, out topPt);
                    }
                    else
                    {
                        action = FlattenWorkflow.PickFaceForObject(doc, cur, label, iso, out chosenPlane, out topPt);
                    }

                    if (action == -3) break; // 提前结束并进入排版
                    if (action == -2)
                    {
                        useThreePoint = !useThreePoint;
                        continue;
                    }
                    if (action == -1)
                    {
                        if (i > 0) i--;
                        continue;
                    }
                    if (action == 0)
                    {
                        i++;
                        continue;
                    }

                    if (action == 1 && chosenPlane.IsValid)
                    {
                        // 如果回退重做该块且之前是复制模式，先删掉上次的副本
                        FlattenedRecord oldRec;
                        if (doneByIndex.TryGetValue(i, out oldRec) && oldRec.WasCopied)
                        {
                            doc.Objects.Delete(oldRec.ObjectId, true);
                            for (int d = 0; d < oldRec.AttachedDotIds.Count; d++)
                            {
                                doc.Objects.Delete(oldRec.AttachedDotIds[d], true);
                            }
                            records.Remove(oldRec);
                        }

                        FlattenedRecord rec = FlattenWorkflow.ApplyFlattenTransform(doc, cur, chosenPlane, topPt, opts);
                        if (rec != null)
                        {
                            doneByIndex[i] = rec;
                            records.Add(rec);
                        }
                        i++;
                    }
                }
            }
        }
    }

    /// <summary>
    /// 手动放平排版命令（防误捕捉终极版：临时孤立 + 表面光标锁死 + 语义三点预览 + 歪斜报警 + 单块微调）
    /// </summary>
    public class FlattenManualCommand : Command
    {
        public override string EnglishName
        {
            get { return "BT_FlattenManual"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            List<RhinoObject> objs = FlattenWorkflow.SelectAndSortObjects(doc);
            if (objs == null || objs.Count == 0) return Result.Cancel;

            FlattenOptions opts;
            if (!FlattenWorkflow.AskOptions(false, out opts)) return Result.Cancel;

            List<FlattenedRecord> records = new List<FlattenedRecord>();
            FlattenAutoCommand.RunInteractiveQueue(doc, objs, opts, true, records);

            if (records.Count == 0)
            {
                RhinoApp.WriteLine("未成功放平任何板材。");
                return Result.Cancel;
            }

            FlattenWorkflow.ArrangeRecords(doc, records, opts);
            FlattenWorkflow.RunFlatnessCheck(doc, records);
            FlattenWorkflow.RunFineTuneLoop(doc, records, opts);
            return Result.Success;
        }
    }
}

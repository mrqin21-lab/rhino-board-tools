using System;
using System.Collections.Generic;
using System.Globalization;
using BoardTools.Core;
using BoardTools.UI;
using Rhino;
using Rhino.Commands;
using Rhino.Display;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;
using Rhino.UI;

namespace BoardTools.Commands
{
    /// <summary>
    /// 两点摆正辅助预览通道（绘制绿点与水平基准连线）
    /// </summary>
    internal sealed class AlignLinePreviewConduit : DisplayConduit
    {
        public bool HasP1 { get; set; }
        public Point3d P1 { get; set; }
        public bool HasCursor { get; set; }
        public Point3d CursorPoint { get; set; }

        protected override void DrawOverlay(DrawEventArgs e)
        {
            if (!HasP1) return;
            DisplayPipeline dp = e.Display;
            dp.DrawDot(P1, "基准左", System.Drawing.Color.FromArgb(46, 175, 92), System.Drawing.Color.White);
            if (HasCursor)
            {
                dp.DrawLine(P1, CursorPoint, System.Drawing.Color.FromArgb(46, 195, 100), 3);
                dp.DrawArrow(new Line(P1, CursorPoint), System.Drawing.Color.FromArgb(46, 195, 100), 16, 0.0);
            }
        }
    }

    /// <summary>
    /// 一键旋转 2.0：支持自定义旋转方向与组合步骤、整批/逐块两点摆正、行内底/中/顶对齐、吸参考线及保持原净间距
    /// </summary>
    public class Rotate180Command : Command
    {
        private sealed class PartState
        {
            public Guid PartId;
            public string DisplayName;
            public Point3d OrigCenter;
            public BoxSpec OrigBox;
            public GeometryBase OrigGeomSnapshot;
            public Transform CurrentXform;
            public List<Guid> DotIds;
            public Dictionary<Guid, Transform> DotCurrentXforms;

            public PartState()
            {
                DisplayName = "";
                DotIds = new List<Guid>();
                DotCurrentXforms = new Dictionary<Guid, Transform>();
                CurrentXform = Transform.Identity;
            }
        }

        public override string EnglishName
        {
            get { return "BT_Rotate180"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("框选要旋转的板材（支持两点摆正、底边对齐与实时预览）");
            go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion | ObjectType.Mesh | ObjectType.TextDot;
            go.SubObjectSelect = false;
            go.EnablePreSelect(true, true);
            go.GetMultiple(1, 0);
            if (go.CommandResult() != Result.Success)
            {
                return go.CommandResult();
            }

            List<RhinoObject> parts = new List<RhinoObject>();
            List<RhinoObject> selectedDots = new List<RhinoObject>();
            HashSet<Guid> handledDotIds = new HashSet<Guid>();

            for (int i = 0; i < go.ObjectCount; i++)
            {
                RhinoObject obj = go.Object(i).Object();
                if (obj == null || obj.Geometry == null) continue;
                if (obj.Geometry is TextDot)
                {
                    selectedDots.Add(obj);
                }
                else
                {
                    parts.Add(obj);
                }
            }

            if (parts.Count == 0)
            {
                RhinoApp.WriteLine("未选中任何板材模型。");
                return Result.Cancel;
            }

            List<PartState> states = new List<PartState>();
            List<BoxSpec> origBoxes = new List<BoxSpec>();

            for (int i = 0; i < parts.Count; i++)
            {
                RhinoObject p = parts[i];
                BoundingBox bb = p.Geometry.GetBoundingBox(true);
                if (!bb.IsValid) continue;

                PartState st = new PartState();
                st.PartId = p.Id;
                string rawName = p.Attributes.Name == null ? "" : p.Attributes.Name.Trim();
                st.DisplayName = string.IsNullOrEmpty(rawName) ? ("第" + (states.Count + 1) + "块") : rawName;
                st.OrigCenter = DocHelper.GetGeometryCenter(p);
                st.OrigBox = BoxSpec.FromBoundingBox(states.Count, bb);
                st.OrigGeomSnapshot = p.Geometry.Duplicate();

                // 优先通过 UserString 精确归组绑定的编号/“顶”标注
                List<Guid> bound = DocHelper.FindDotsForOwner(doc, p, null, false);
                for (int b = 0; b < bound.Count; b++)
                {
                    if (handledDotIds.Add(bound[b]))
                    {
                        st.DotIds.Add(bound[b]);
                        st.DotCurrentXforms[bound[b]] = Transform.Identity;
                    }
                }

                states.Add(st);
                origBoxes.Add(st.OrigBox);
            }

            // 对用户额外框选进来、尚未绑定的旧 TextDot，按最近板材中心归组
            for (int i = 0; i < selectedDots.Count; i++)
            {
                RhinoObject dotObj = selectedDots[i];
                if (handledDotIds.Contains(dotObj.Id)) continue;
                TextDot td = dotObj.Geometry as TextDot;
                if (td == null) continue;

                int bestIdx = -1;
                double bestDist = double.MaxValue;
                for (int p = 0; p < states.Count; p++)
                {
                    double d = td.Point.DistanceTo(states[p].OrigCenter);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestIdx = p;
                    }
                }
                if (bestIdx >= 0)
                {
                    states[bestIdx].DotIds.Add(dotObj.Id);
                    states[bestIdx].DotCurrentXforms[dotObj.Id] = Transform.Identity;
                    handledDotIds.Add(dotObj.Id);
                }
            }

            MultiRowLayout layout = BatchRotateEngine.AnalyzeLayout(origBoxes);

            Action<List<RotateStep>, bool, bool, bool, RowAlignMode, double?, bool> applyPreview = delegate(
                List<RotateStep> steps,
                bool keepGaps,
                bool alignZ,
                bool previewFirstOnly,
                RowAlignMode alignMode,
                double? customAnchorY,
                bool forceApplyAlignment)
            {
                bool hasSteps = (steps != null && steps.Count > 0);
                bool shouldApply = hasSteps || customAnchorY.HasValue || forceApplyAlignment;

                List<BoxSpec> rotatedBoxes = new List<BoxSpec>(states.Count);
                Transform[] localRots = new Transform[states.Count];

                for (int i = 0; i < states.Count; i++)
                {
                    PartState st = states[i];
                    Transform localRot = Transform.Identity;
                    if (hasSteps)
                    {
                        Transform rotAtOrigin = BatchRotateEngine.BuildCombinedRotationForPart(steps, i);
                        if (!rotAtOrigin.IsIdentity)
                        {
                            localRot = Transform.Translation(st.OrigCenter - Point3d.Origin)
                                     * rotAtOrigin
                                     * Transform.Translation(Point3d.Origin - st.OrigCenter);
                        }
                    }
                    localRots[i] = localRot;

                    if (st.OrigGeomSnapshot != null)
                    {
                        BoundingBox newBb = st.OrigGeomSnapshot.GetBoundingBox(localRot);
                        rotatedBoxes.Add(newBb.IsValid ? BoxSpec.FromBoundingBox(i, newBb) : st.OrigBox);
                    }
                    else
                    {
                        rotatedBoxes.Add(st.OrigBox);
                    }
                }

                double[][] translations = shouldApply
                    ? BatchRotateEngine.ComputeRearrangedTranslations(
                        layout,
                        rotatedBoxes,
                        origBoxes,
                        keepGaps,
                        alignZ,
                        alignMode,
                        customAnchorY)
                    : null;

                doc.Views.RedrawEnabled = false;
                try
                {
                    for (int i = 0; i < states.Count; i++)
                    {
                        PartState st = states[i];
                        Transform targetXf = Transform.Identity;

                        bool hasPartStep = false;
                        if (steps != null)
                        {
                            for (int si = 0; si < steps.Count; si++)
                            {
                                if (steps[si] != null && steps[si].TargetPartIndex == i)
                                {
                                    hasPartStep = true;
                                    break;
                                }
                            }
                        }

                        if (shouldApply && (!previewFirstOnly || i == 0 || hasPartStep))
                        {
                            double[] t = translations[i];
                            targetXf = Transform.Translation(t[0], t[1], t[2]) * localRots[i];
                        }

                        Transform invPrev;
                        if (!st.CurrentXform.TryGetInverse(out invPrev))
                        {
                            invPrev = Transform.Identity;
                        }
                        Transform delta = targetXf * invPrev;

                        if (!delta.IsIdentity)
                        {
                            doc.Objects.Transform(st.PartId, delta, true);
                            st.CurrentXform = targetXf;

                            for (int d = 0; d < st.DotIds.Count; d++)
                            {
                                Guid dotId = st.DotIds[d];
                                doc.Objects.Transform(dotId, delta, true);
                                st.DotCurrentXforms[dotId] = targetXf;
                            }
                        }
                    }
                }
                finally
                {
                    doc.Views.RedrawEnabled = true;
                    doc.Views.Redraw();
                }
            };

            BatchRotateDialogState dlgState = new BatchRotateDialogState();
            bool accepted = false;

            while (true)
            {
                BatchRotateDialog dlg = new BatchRotateDialog(states.Count, dlgState, applyPreview);
                accepted = dlg.ShowModal(RhinoEtoApp.MainWindow);

                if (dlg.PendingAction == RotateDialogAction.None)
                {
                    break;
                }

                if (dlg.PendingAction == RotateDialogAction.PickTwoPointsBatch)
                {
                    RunPickTwoPointsBatch(doc, dlgState, applyPreview);
                }
                else if (dlg.PendingAction == RotateDialogAction.PickTwoPointsPerPart)
                {
                    RunPickTwoPointsPerPart(doc, states, dlgState, applyPreview);
                }
                else if (dlg.PendingAction == RotateDialogAction.PickReferenceY)
                {
                    RunPickReferenceY(doc, dlgState, applyPreview);
                }
            }

            if (accepted)
            {
                bool hasAny = dlgState.Steps.Count > 0 || dlgState.CustomAnchorY.HasValue || dlgState.HasUserAction;
                if (hasAny)
                {
                    applyPreview(
                        dlgState.Steps,
                        dlgState.KeepOriginalGaps,
                        dlgState.AlignOriginalZ,
                        false,
                        dlgState.AlignMode,
                        dlgState.CustomAnchorY,
                        true);
                    string alignText = dlgState.AlignMode == RowAlignMode.Bottom
                        ? "底边对齐"
                        : (dlgState.AlignMode == RowAlignMode.Top ? "顶边对齐" : "居中对齐");
                    string refText = dlgState.CustomAnchorY.HasValue
                        ? ("，已吸到参考线 Y=" + dlgState.CustomAnchorY.Value.ToString("0.#", CultureInfo.InvariantCulture))
                        : "";
                    RhinoApp.WriteLine("一键旋转完成：已处理 " + states.Count + " 块板材（" + alignText + (dlgState.KeepOriginalGaps ? "，已保持原净间距" : "") + refText + "）。");
                }
                else
                {
                    applyPreview(new List<RotateStep>(), false, false, false, dlgState.AlignMode, null, false);
                    RhinoApp.WriteLine("未进行旋转或对齐操作。");
                }
            }
            else
            {
                // 取消时 100% 无损还原全部板材与标注
                applyPreview(new List<RotateStep>(), false, false, false, dlgState.AlignMode, null, false);
                RhinoApp.WriteLine("已取消旋转，所有板材已还原。");
            }

            // 释放几何快照内存
            for (int i = 0; i < states.Count; i++)
            {
                if (states[i].OrigGeomSnapshot != null)
                {
                    states[i].OrigGeomSnapshot.Dispose();
                    states[i].OrigGeomSnapshot = null;
                }
            }

            return accepted ? Result.Success : Result.Cancel;
        }

        /// <summary>
        /// 整批两点摆正：在代表板材上点左右两点，所有板材同步旋转相同角度使其水平
        /// </summary>
        private static void RunPickTwoPointsBatch(
            RhinoDoc doc,
            BatchRotateDialogState dlgState,
            Action<List<RotateStep>, bool, bool, bool, RowAlignMode, double?, bool> applyPreview)
        {
            doc.Objects.UnselectAll();
            doc.Views.Redraw();

            AlignLinePreviewConduit conduit = new AlignLinePreviewConduit();
            conduit.Enabled = true;
            try
            {
                GetPoint gp1 = new GetPoint();
                gp1.SetCommandPrompt("【整批摆正】点选参考板材的「基准第 1 点」（回车返回面板）");
                gp1.AcceptNothing(true);
                if (gp1.Get() != GetResult.Point)
                {
                    return;
                }
                Point3d p1 = gp1.Point();

                conduit.HasP1 = true;
                conduit.P1 = p1;

                GetPoint gp2 = new GetPoint();
                gp2.SetCommandPrompt("【整批摆正】点选参考板材的「基准第 2 点」（连线将转成水平，回车返回）");
                gp2.AcceptNothing(true);
                gp2.SetBasePoint(p1, true);
                gp2.DynamicDraw += delegate(object sender, GetPointDrawEventArgs e)
                {
                    conduit.CursorPoint = e.CurrentPoint;
                    conduit.HasCursor = true;
                };
                if (gp2.Get() != GetResult.Point)
                {
                    return;
                }
                Point3d p2 = gp2.Point();

                double deg = BatchRotateEngine.ComputeLevelAngleDeg(p2.X - p1.X, p2.Y - p1.Y);
                if (Math.Abs(deg) >= 1e-4)
                {
                    string lbl = "整批摆正" + (deg > 0 ? "+" : "") + deg.ToString("0.#", CultureInfo.InvariantCulture) + "°";
                    dlgState.Steps.Add(new RotateStep(2, deg, lbl, -1));
                    dlgState.HasUserAction = true;
                    applyPreview(
                        dlgState.Steps,
                        dlgState.KeepOriginalGaps,
                        dlgState.AlignOriginalZ,
                        dlgState.PreviewFirstOnly,
                        dlgState.AlignMode,
                        dlgState.CustomAnchorY,
                        true);
                }
                else
                {
                    RhinoApp.WriteLine("所选两点已基本水平，无需旋转。");
                }
            }
            finally
            {
                conduit.Enabled = false;
                doc.Views.Redraw();
            }
        }

        /// <summary>
        /// 逐块点两角拉平：连续点任意歪斜板材的左右底角，点完立即将该块水平拉齐到同一条基准线
        /// </summary>
        private static void RunPickTwoPointsPerPart(
            RhinoDoc doc,
            List<PartState> states,
            BatchRotateDialogState dlgState,
            Action<List<RotateStep>, bool, bool, bool, RowAlignMode, double?, bool> applyPreview)
        {
            doc.Objects.UnselectAll();
            doc.Views.Redraw();

            if (dlgState.PreviewFirstOnly)
            {
                dlgState.PreviewFirstOnly = false;
                RhinoApp.WriteLine("提示：已自动切换为全排实时预览，方便逐块点两角拉平。");
            }

            AlignLinePreviewConduit conduit = new AlignLinePreviewConduit();
            conduit.Enabled = true;
            try
            {
                while (true)
                {
                    conduit.HasP1 = false;
                    conduit.HasCursor = false;

                    GetPoint gp1 = new GetPoint();
                    gp1.SetCommandPrompt("【逐块拉平】点歪斜板材的「左底角」（回车返回面板）");
                    gp1.AcceptNothing(true);
                    if (gp1.Get() != GetResult.Point)
                    {
                        break;
                    }
                    Point3d p1 = gp1.Point();

                    // 按当前几何包围盒最近点锁定板材
                    int bestIdx = -1;
                    double bestDist = double.MaxValue;
                    BoundingBox bestBb = BoundingBox.Empty;
                    for (int i = 0; i < states.Count; i++)
                    {
                        RhinoObject curObj = doc.Objects.FindId(states[i].PartId);
                        if (curObj == null || curObj.Geometry == null) continue;
                        BoundingBox bb = curObj.Geometry.GetBoundingBox(true);
                        if (!bb.IsValid) continue;
                        double d = bb.ClosestPoint(p1).DistanceTo(p1);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            bestIdx = i;
                            bestBb = bb;
                        }
                    }

                    if (bestIdx < 0 || !bestBb.IsValid)
                    {
                        RhinoApp.WriteLine("未能匹配到已选板材，请重试。");
                        continue;
                    }

                    double diag = Math.Max(bestBb.Diagonal.Length, 50.0);
                    double maxAllowed = Math.Max(diag * 0.5, 100.0);
                    if (bestDist > maxAllowed)
                    {
                        RhinoApp.WriteLine("点击位置距离已选板材过远，请点在板材底角上。");
                        continue;
                    }

                    doc.Objects.UnselectAll();
                    doc.Objects.Select(states[bestIdx].PartId);
                    doc.Views.Redraw();

                    string partName = states[bestIdx].DisplayName;
                    conduit.HasP1 = true;
                    conduit.P1 = p1;

                    GetPoint gp2 = new GetPoint();
                    gp2.SetCommandPrompt("【逐块拉平 · " + partName + "】点「右底角」（点完自动水平对齐，回车跳过）");
                    gp2.AcceptNothing(true);
                    gp2.SetBasePoint(p1, true);
                    gp2.DynamicDraw += delegate(object sender, GetPointDrawEventArgs e)
                    {
                        conduit.CursorPoint = e.CurrentPoint;
                        conduit.HasCursor = true;
                    };
                    GetResult r2 = gp2.Get();
                    conduit.HasCursor = false;
                    doc.Objects.UnselectAll();
                    if (r2 == GetResult.Cancel)
                    {
                        break;
                    }
                    if (r2 != GetResult.Point)
                    {
                        doc.Views.Redraw();
                        continue;
                    }
                    Point3d p2 = gp2.Point();

                    double deg = BatchRotateEngine.ComputeLevelAngleDeg(p2.X - p1.X, p2.Y - p1.Y);
                    if (Math.Abs(deg) >= 1e-4)
                    {
                        string lbl = partName + "拉平" + (deg > 0 ? "+" : "") + deg.ToString("0.#", CultureInfo.InvariantCulture) + "°";
                        dlgState.Steps.Add(new RotateStep(2, deg, lbl, bestIdx));
                        dlgState.HasUserAction = true;
                        applyPreview(
                            dlgState.Steps,
                            dlgState.KeepOriginalGaps,
                            dlgState.AlignOriginalZ,
                            dlgState.PreviewFirstOnly,
                            dlgState.AlignMode,
                            dlgState.CustomAnchorY,
                            true);
                    }
                    else
                    {
                        RhinoApp.WriteLine(partName + " 底边已基本水平。");
                    }
                }
            }
            finally
            {
                conduit.Enabled = false;
                doc.Objects.UnselectAll();
                doc.Views.Redraw();
            }
        }

        /// <summary>
        /// 拾取视口中的参考线或基准点 Y 高度，将整排对齐到该水平线
        /// </summary>
        private static void RunPickReferenceY(
            RhinoDoc doc,
            BatchRotateDialogState dlgState,
            Action<List<RotateStep>, bool, bool, bool, RowAlignMode, double?, bool> applyPreview)
        {
            doc.Objects.UnselectAll();
            doc.Views.Redraw();

            GetPoint gp = new GetPoint();
            gp.SetCommandPrompt("点选水平参考线或基准点（整排将对齐到此 Y 高度，回车取消）");
            gp.AcceptNothing(true);
            if (gp.Get() == GetResult.Point)
            {
                Point3d pt = gp.Point();
                dlgState.CustomAnchorY = pt.Y;
                dlgState.HasUserAction = true;
                applyPreview(
                    dlgState.Steps,
                    dlgState.KeepOriginalGaps,
                    dlgState.AlignOriginalZ,
                    dlgState.PreviewFirstOnly,
                    dlgState.AlignMode,
                    dlgState.CustomAnchorY,
                    true);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using Rhino.Display;
using Rhino.Geometry;

namespace BoardTools.Core
{
    /// <summary>
    /// 沿路径切割的实时视口预览通道（所有交线与刀片框均预计算缓存，绘制回调不做求交）
    /// </summary>
    public sealed class SmartSplitPreviewConduit : DisplayConduit
    {
        public Curve PathCurve { get; set; }
        public Point3d StartPoint { get; set; }
        public Vector3d StartDirection { get; set; }
        public double ArrowLength { get; set; }
        public string StatusBadge { get; set; }
        public List<Point3d[]> CutPlaneQuads { get; set; }
        public List<Point3d> CutPoints { get; set; }
        public List<Curve> IntersectionCurves { get; set; }

        public SmartSplitPreviewConduit()
        {
            CutPlaneQuads = new List<Point3d[]>();
            CutPoints = new List<Point3d>();
            IntersectionCurves = new List<Curve>();
            StartPoint = Point3d.Unset;
            StartDirection = Vector3d.Unset;
            ArrowLength = 50.0;
            StatusBadge = "起点";
        }

        /// <summary>
        /// 清理并释放缓存的预览几何（交线与路径线副本由本通道持有时安全释放）
        /// </summary>
        public void ClearData()
        {
            if (IntersectionCurves != null)
            {
                for (int i = 0; i < IntersectionCurves.Count; i++)
                {
                    if (IntersectionCurves[i] != null)
                    {
                        IntersectionCurves[i].Dispose();
                    }
                }
                IntersectionCurves.Clear();
            }
            if (CutPlaneQuads != null)
            {
                CutPlaneQuads.Clear();
            }
            if (CutPoints != null)
            {
                CutPoints.Clear();
            }
            StartPoint = Point3d.Unset;
            StartDirection = Vector3d.Unset;
        }

        protected override void CalculateBoundingBox(CalculateBoundingBoxEventArgs e)
        {
            BoundingBox bb = BoundingBox.Empty;

            if (PathCurve != null && PathCurve.IsValid)
            {
                bb.Union(PathCurve.GetBoundingBox(false));
            }
            if (StartPoint.IsValid)
            {
                bb.Union(StartPoint);
                if (StartDirection.IsValid && !StartDirection.IsTiny() && ArrowLength > 0.0)
                {
                    Vector3d dir = StartDirection;
                    if (dir.Unitize())
                    {
                        bb.Union(StartPoint + dir * ArrowLength);
                    }
                }
            }
            if (CutPlaneQuads != null)
            {
                for (int i = 0; i < CutPlaneQuads.Count; i++)
                {
                    Point3d[] q = CutPlaneQuads[i];
                    if (q == null) continue;
                    for (int k = 0; k < q.Length; k++)
                    {
                        if (q[k].IsValid)
                        {
                            bb.Union(q[k]);
                        }
                    }
                }
            }
            if (IntersectionCurves != null)
            {
                for (int i = 0; i < IntersectionCurves.Count; i++)
                {
                    Curve c = IntersectionCurves[i];
                    if (c != null && c.IsValid)
                    {
                        bb.Union(c.GetBoundingBox(false));
                    }
                }
            }

            if (bb.IsValid)
            {
                e.IncludeBoundingBox(bb);
            }
        }

        protected override void PostDrawObjects(DrawEventArgs e)
        {
            if (CutPlaneQuads == null || CutPlaneQuads.Count == 0)
            {
                return;
            }

            DisplayPipeline dp = e.Display;
            Color fillColor = Color.FromArgb(65, 52, 145, 240);
            Color edgeColor = Color.FromArgb(180, 35, 115, 220);

            for (int i = 0; i < CutPlaneQuads.Count; i++)
            {
                Point3d[] quad = CutPlaneQuads[i];
                if (quad == null || quad.Length < 4)
                {
                    continue;
                }
                dp.DrawPolygon(quad, fillColor, true);
                dp.DrawLine(quad[0], quad[1], edgeColor, 1);
                dp.DrawLine(quad[1], quad[2], edgeColor, 1);
                dp.DrawLine(quad[2], quad[3], edgeColor, 1);
                dp.DrawLine(quad[3], quad[0], edgeColor, 1);
            }
        }

        protected override void DrawOverlay(DrawEventArgs e)
        {
            DisplayPipeline dp = e.Display;

            // 绘制路径参考线
            if (PathCurve != null && PathCurve.IsValid)
            {
                dp.DrawCurve(PathCurve, Color.FromArgb(20, 185, 120), 3);
            }

            // 绘制起点方向箭头与标注
            if (StartPoint.IsValid)
            {
                if (StartDirection.IsValid && !StartDirection.IsTiny() && ArrowLength > 0.0)
                {
                    Vector3d dir = StartDirection;
                    if (dir.Unitize())
                    {
                        Point3d endPt = StartPoint + dir * ArrowLength;
                        dp.DrawArrow(new Line(StartPoint, endPt), Color.FromArgb(20, 185, 120), 18, 0.0);
                    }
                }
                string badge = string.IsNullOrEmpty(StatusBadge) ? "起点" : StatusBadge;
                dp.DrawDot(StartPoint, badge, Color.FromArgb(20, 165, 105), Color.White);
            }

            // 绘制路径上的切点
            if (CutPoints != null && CutPoints.Count > 0)
            {
                Color ptColor = Color.FromArgb(255, 145, 30);
                for (int i = 0; i < CutPoints.Count; i++)
                {
                    if (CutPoints[i].IsValid)
                    {
                        dp.DrawPoint(CutPoints[i], PointStyle.RoundSimple, 5, ptColor);
                    }
                }
            }

            // 绘制真实切割红线（刀面与模型交线）
            if (IntersectionCurves != null && IntersectionCurves.Count > 0)
            {
                Color cutColor = Color.FromArgb(235, 45, 45);
                for (int i = 0; i < IntersectionCurves.Count; i++)
                {
                    Curve c = IntersectionCurves[i];
                    if (c != null && c.IsValid)
                    {
                        dp.DrawCurve(c, cutColor, 3);
                    }
                }
            }
        }
    }
}

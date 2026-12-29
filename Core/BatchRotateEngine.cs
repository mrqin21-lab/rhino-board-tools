using System;
using System.Collections.Generic;
using Rhino.Geometry;

namespace BoardTools.Core
{
    /// <summary>
    /// 纯托管包围盒描述（脱离 Rhino 进程也可运行数学验证）
    /// </summary>
    public sealed class BoxSpec
    {
        public int Index { get; set; }
        public double MinX { get; set; }
        public double MaxX { get; set; }
        public double MinY { get; set; }
        public double MaxY { get; set; }
        public double MinZ { get; set; }
        public double MaxZ { get; set; }

        public BoxSpec()
        {
        }

        public BoxSpec(int index, double minX, double maxX, double minY, double maxY, double minZ, double maxZ)
        {
            Index = index;
            MinX = minX;
            MaxX = maxX;
            MinY = minY;
            MaxY = maxY;
            MinZ = minZ;
            MaxZ = maxZ;
        }

        public double Width { get { return MaxX - MinX; } }
        public double Depth { get { return MaxY - MinY; } }
        public double Height { get { return MaxZ - MinZ; } }
        public double CenterX { get { return (MinX + MaxX) * 0.5; } }
        public double CenterY { get { return (MinY + MaxY) * 0.5; } }
        public double CenterZ { get { return (MinZ + MaxZ) * 0.5; } }

        public static BoxSpec FromBoundingBox(int index, BoundingBox bb)
        {
            return new BoxSpec(index, bb.Min.X, bb.Max.X, bb.Min.Y, bb.Max.Y, bb.Min.Z, bb.Max.Z);
        }
    }

    /// <summary>
    /// 批量旋转排版行内 Y 对齐方式
    /// </summary>
    public enum RowAlignMode
    {
        Bottom = 0,
        Center = 1,
        Top = 2
    }

    public sealed class RowLayoutPlan
    {
        public List<int> ItemIndices { get; set; }
        public double AnchorLeftX { get; set; }
        public double AnchorBottomY { get; set; }
        public double AnchorTopY { get; set; }
        public double RowCenterY { get; set; }
        public double RowMinY { get; set; }
        public double RowMaxY { get; set; }
        public List<double> GapsX { get; set; }

        public RowLayoutPlan()
        {
            ItemIndices = new List<int>();
            GapsX = new List<double>();
        }
    }

    public sealed class MultiRowLayout
    {
        public List<RowLayoutPlan> Rows { get; set; }
        public List<double> RowGapsY { get; set; }

        public MultiRowLayout()
        {
            Rows = new List<RowLayoutPlan>();
            RowGapsY = new List<double>();
        }
    }

    /// <summary>
    /// 单次旋转操作步骤（Axis: 0=X, 1=Y, 2=Z；TargetPartIndex: -1=全部板材，>=0=仅指定索引板材）
    /// </summary>
    public sealed class RotateStep
    {
        public int Axis { get; set; }
        public double AngleDeg { get; set; }
        public string Label { get; set; }
        public int TargetPartIndex { get; set; }

        public RotateStep()
        {
            Label = "";
            TargetPartIndex = -1;
        }

        public RotateStep(int axis, double angleDeg, string label)
        {
            Axis = axis;
            AngleDeg = angleDeg;
            Label = label == null ? "" : label;
            TargetPartIndex = -1;
        }

        public RotateStep(int axis, double angleDeg, string label, int targetPartIndex)
        {
            Axis = axis;
            AngleDeg = angleDeg;
            Label = label == null ? "" : label;
            TargetPartIndex = targetPartIndex;
        }
    }

    /// <summary>
    /// 批量旋转保持原净间距引擎：支持单排与多行矩阵，自动记录每对相邻板材真实净距
    /// </summary>
    public static class BatchRotateEngine
    {
        /// <summary>
        /// 分析旋转前的原始排版结构（按行聚簇 + 行内左右排序 + 记录逐对真实净间距）
        /// </summary>
        public static MultiRowLayout AnalyzeLayout(List<BoxSpec> boxes)
        {
            MultiRowLayout layout = new MultiRowLayout();
            if (boxes == null || boxes.Count == 0)
            {
                return layout;
            }

            List<BoxSpec> sortedByY = new List<BoxSpec>(boxes);
            sortedByY.Sort(delegate(BoxSpec a, BoxSpec b)
            {
                return b.CenterY.CompareTo(a.CenterY); // 从上到下（Y 大到小）
            });

            List<List<BoxSpec>> rowClusters = new List<List<BoxSpec>>();
            List<double> rowAvgYs = new List<double>();
            List<double> rowAvgDepths = new List<double>();

            for (int i = 0; i < sortedByY.Count; i++)
            {
                BoxSpec box = sortedByY[i];
                int matchedRow = -1;
                double bestDiff = double.MaxValue;

                for (int r = 0; r < rowClusters.Count; r++)
                {
                    double diff = Math.Abs(box.CenterY - rowAvgYs[r]);
                    double threshold = Math.Max(Math.Max(rowAvgDepths[r], box.Depth) * 0.65, 1.0);
                    if (diff <= threshold && diff < bestDiff)
                    {
                        bestDiff = diff;
                        matchedRow = r;
                    }
                }

                if (matchedRow < 0)
                {
                    List<BoxSpec> newRow = new List<BoxSpec>();
                    newRow.Add(box);
                    rowClusters.Add(newRow);
                    rowAvgYs.Add(box.CenterY);
                    rowAvgDepths.Add(box.Depth);
                }
                else
                {
                    List<BoxSpec> grp = rowClusters[matchedRow];
                    grp.Add(box);
                    double sumY = 0.0;
                    double sumD = 0.0;
                    for (int k = 0; k < grp.Count; k++)
                    {
                        sumY += grp[k].CenterY;
                        sumD += grp[k].Depth;
                    }
                    rowAvgYs[matchedRow] = sumY / grp.Count;
                    rowAvgDepths[matchedRow] = sumD / grp.Count;
                }
            }

            // 按平均 Y 从大到小重新排序行
            List<int> rowOrder = new List<int>();
            for (int r = 0; r < rowClusters.Count; r++) rowOrder.Add(r);
            rowOrder.Sort(delegate(int a, int b) { return rowAvgYs[b].CompareTo(rowAvgYs[a]); });

            for (int oi = 0; oi < rowOrder.Count; oi++)
            {
                List<BoxSpec> grp = rowClusters[rowOrder[oi]];
                grp.Sort(delegate(BoxSpec a, BoxSpec b) { return a.MinX.CompareTo(b.MinX); });

                RowLayoutPlan plan = new RowLayoutPlan();
                plan.AnchorLeftX = grp[0].MinX;
                plan.AnchorBottomY = grp[0].MinY;
                plan.AnchorTopY = grp[0].MaxY;
                double sumCy = 0.0;
                double minY = double.MaxValue;
                double maxY = double.MinValue;

                for (int k = 0; k < grp.Count; k++)
                {
                    BoxSpec b = grp[k];
                    plan.ItemIndices.Add(b.Index);
                    sumCy += b.CenterY;
                    if (b.MinY < minY) minY = b.MinY;
                    if (b.MaxY > maxY) maxY = b.MaxY;
                    if (k > 0)
                    {
                        plan.GapsX.Add(b.MinX - grp[k - 1].MaxX);
                    }
                }
                plan.RowCenterY = sumCy / grp.Count;
                plan.RowMinY = minY;
                plan.RowMaxY = maxY;
                layout.Rows.Add(plan);
            }

            for (int r = 1; r < layout.Rows.Count; r++)
            {
                layout.RowGapsY.Add(layout.Rows[r - 1].RowMinY - layout.Rows[r].RowMaxY);
            }

            return layout;
        }

        /// <summary>
        /// 根据两点连线向量 (dx, dy) 计算绕 +Z 旋转到水平(0°)的最小角度（范围 (-90, 90]，防倒立）
        /// </summary>
        public static double ComputeLevelAngleDeg(double dx, double dy)
        {
            if (dx * dx + dy * dy < 1e-8)
            {
                return 0.0;
            }
            double theta = Math.Atan2(dy, dx) * (180.0 / Math.PI);
            if (theta > 90.0)
            {
                theta -= 180.0;
            }
            else if (theta <= -90.0)
            {
                theta += 180.0;
            }
            double rotDeg = -theta;
            if (Math.Abs(rotDeg) < 1e-9)
            {
                return 0.0;
            }
            return rotDeg;
        }

        /// <summary>
        /// 根据原始排版结构与旋转后的各块新包围盒，计算每块需要施加的平移量 (dx, dy, dz)（默认居中对齐）
        /// </summary>
        public static double[][] ComputeRearrangedTranslations(
            MultiRowLayout layout,
            List<BoxSpec> rotatedBoxes,
            List<BoxSpec> origBoxes,
            bool keepOriginalGaps,
            bool alignOriginalZ)
        {
            return ComputeRearrangedTranslations(
                layout,
                rotatedBoxes,
                origBoxes,
                keepOriginalGaps,
                alignOriginalZ,
                RowAlignMode.Center,
                null);
        }

        /// <summary>
        /// 根据原始排版结构与旋转后的各块新包围盒，计算每块平移量 (dx, dy, dz)，支持行内对齐与自定义参考 Y 线
        /// </summary>
        public static double[][] ComputeRearrangedTranslations(
            MultiRowLayout layout,
            List<BoxSpec> rotatedBoxes,
            List<BoxSpec> origBoxes,
            bool keepOriginalGaps,
            bool alignOriginalZ,
            RowAlignMode alignMode,
            double? customRow0AnchorY)
        {
            int count = origBoxes == null ? 0 : origBoxes.Count;
            double[][] offsets = new double[count][];
            for (int i = 0; i < count; i++)
            {
                offsets[i] = new double[] { 0.0, 0.0, 0.0 };
            }
            if (count == 0) return offsets;

            if (layout == null || layout.Rows.Count == 0)
            {
                if (alignOriginalZ)
                {
                    for (int i = 0; i < count; i++)
                    {
                        offsets[i][2] = origBoxes[i].MinZ - rotatedBoxes[i].MinZ;
                    }
                }
                return offsets;
            }

            double prevRowBottomY = 0.0;

            for (int r = 0; r < layout.Rows.Count; r++)
            {
                RowLayoutPlan row = layout.Rows[r];
                if (row.ItemIndices.Count == 0) continue;

                // 计算旋转后本行最大 Y 深度
                double maxNewDepth = 0.0;
                for (int k = 0; k < row.ItemIndices.Count; k++)
                {
                    int idx = row.ItemIndices[k];
                    double d = rotatedBoxes[idx].Depth;
                    if (d > maxNewDepth) maxNewDepth = d;
                }

                double gapY = (r > 0 && r - 1 < layout.RowGapsY.Count) ? layout.RowGapsY[r - 1] : 0.0;
                double targetRefY = 0.0;

                if (alignMode == RowAlignMode.Bottom)
                {
                    if (r == 0)
                    {
                        targetRefY = customRow0AnchorY.HasValue ? customRow0AnchorY.Value : row.AnchorBottomY;
                    }
                    else
                    {
                        targetRefY = prevRowBottomY - gapY - maxNewDepth;
                    }
                    prevRowBottomY = targetRefY;
                }
                else if (alignMode == RowAlignMode.Top)
                {
                    if (r == 0)
                    {
                        targetRefY = customRow0AnchorY.HasValue ? customRow0AnchorY.Value : row.AnchorTopY;
                    }
                    else
                    {
                        targetRefY = prevRowBottomY - gapY;
                    }
                    prevRowBottomY = targetRefY - maxNewDepth;
                }
                else
                {
                    if (r == 0)
                    {
                        targetRefY = customRow0AnchorY.HasValue ? customRow0AnchorY.Value : row.RowCenterY;
                    }
                    else
                    {
                        targetRefY = prevRowBottomY - gapY - maxNewDepth * 0.5;
                    }
                    prevRowBottomY = targetRefY - maxNewDepth * 0.5;
                }

                double cursorX = row.AnchorLeftX;
                for (int k = 0; k < row.ItemIndices.Count; k++)
                {
                    int idx = row.ItemIndices[k];
                    BoxSpec rotBox = rotatedBoxes[idx];
                    BoxSpec origBox = origBoxes[idx];

                    double dx = keepOriginalGaps ? (cursorX - rotBox.MinX) : 0.0;
                    double dy;
                    if (alignMode == RowAlignMode.Bottom)
                    {
                        dy = targetRefY - rotBox.MinY;
                    }
                    else if (alignMode == RowAlignMode.Top)
                    {
                        dy = targetRefY - rotBox.MaxY;
                    }
                    else
                    {
                        dy = targetRefY - rotBox.CenterY;
                    }
                    double dz = alignOriginalZ ? (origBox.MinZ - rotBox.MinZ) : 0.0;

                    offsets[idx][0] = dx;
                    offsets[idx][1] = dy;
                    offsets[idx][2] = dz;

                    double nextGap = (k < row.GapsX.Count) ? row.GapsX[k] : 0.0;
                    cursorX += rotBox.Width + nextGap;
                }
            }

            return offsets;
        }

        /// <summary>
        /// 按顺序累乘生成绕原点的复合旋转变换矩阵（仅全局步骤）
        /// </summary>
        public static Transform BuildCombinedRotation(List<RotateStep> steps)
        {
            return BuildCombinedRotationForPart(steps, -1);
        }

        /// <summary>
        /// 按顺序累乘生成指定板材索引绕原点的复合旋转变换矩阵（包含全局步骤 TargetPartIndex&lt;0 与该板专属步骤）
        /// </summary>
        public static Transform BuildCombinedRotationForPart(List<RotateStep> steps, int partIndex)
        {
            Transform result = Transform.Identity;
            if (steps == null || steps.Count == 0)
            {
                return result;
            }

            for (int i = 0; i < steps.Count; i++)
            {
                RotateStep st = steps[i];
                if (st == null || Math.Abs(st.AngleDeg) < 1e-9) continue;
                if (st.TargetPartIndex >= 0 && st.TargetPartIndex != partIndex) continue;

                Vector3d axis = st.Axis == 0
                    ? Vector3d.XAxis
                    : (st.Axis == 1 ? Vector3d.YAxis : Vector3d.ZAxis);
                double rad = st.AngleDeg * (Math.PI / 180.0);
                Transform stepXf = Transform.Rotation(rad, axis, Point3d.Origin);
                result = stepXf * result;
            }
            return result;
        }
    }
}

using System;
using System.Collections.Generic;
using Rhino.Geometry;

namespace BoardTools.Core
{
    /// <summary>
    /// 相对物体底部的板缝切割区间（Low == High 时表示不留缝、只切一刀）
    /// </summary>
    public sealed class CutPair
    {
        public double Low { get; set; }
        public double High { get; set; }

        public CutPair(double low, double high)
        {
            Low = low;
            High = high;
        }
    }

    /// <summary>
    /// 拆块与等分切割几何引擎（修复弧面高度算偏与 U/C 形零件丢块问题）
    /// </summary>
    public static class SplitGeometryEngine
    {
        public static double ZOf(Point3d pt, Plane plane)
        {
            return (pt - plane.Origin) * plane.ZAxis;
        }

        /// <summary>
        /// 使用精准包围盒计算几何体在参考平面 Z 轴上的真实极值（修复仅遍历顶点导致弧面算偏的 Bug）
        /// </summary>
        public static bool GetAccurateZRange(Brep brep, Plane plane, out double zMin, out double zMax)
        {
            zMin = 0.0;
            zMax = 0.0;
            if (brep == null)
            {
                return false;
            }
            BoundingBox bb = brep.GetBoundingBox(plane);
            if (!bb.IsValid)
            {
                return false;
            }
            zMin = bb.Min.Z;
            zMax = bb.Max.Z;
            return true;
        }

        /// <summary>
        /// 按游标累加生成板缝区间，保证每一块物理厚度严格等于设计厚度不被板缝侵占
        /// </summary>
        public static List<CutPair> ComputeCutPairs(double totalHeight, double gap, List<double> customThicknesses, double uniformBlockH)
        {
            List<CutPair> pairs = new List<CutPair>();
            if (totalHeight <= 1e-6)
            {
                return pairs;
            }
            if (gap < 0.0)
            {
                gap = 0.0;
            }

            double cursor = 0.0;
            int idx = 0;

            while (true)
            {
                double t;
                if (customThicknesses != null)
                {
                    if (idx >= customThicknesses.Count)
                    {
                        break;
                    }
                    t = customThicknesses[idx];
                    if (t <= 1e-6)
                    {
                        idx++;
                        continue;
                    }
                    double low = cursor + t;
                    double high = low + gap;
                    if (high >= totalHeight - 1e-6)
                    {
                        break;
                    }
                    pairs.Add(new CutPair(low, high));
                    cursor = high;
                    idx++;
                }
                else
                {
                    t = uniformBlockH;
                    if (t <= 1e-6)
                    {
                        break;
                    }
                    double low = cursor + t;
                    double high = low + gap;
                    // 保底一整块：剩余不足一整块时不切，直接归并进最后一块
                    if (totalHeight - high < t - 1e-6)
                    {
                        break;
                    }
                    pairs.Add(new CutPair(low, high));
                    cursor = high;
                    idx++;
                }
            }

            return pairs;
        }

        /// <summary>
        /// 统一点选模式：点选高度即每块上沿(low)，板缝向上长出 gap
        /// </summary>
        public static List<CutPair> ComputeCutPairsFromPicks(double totalHeight, List<double> relativeHeights, double gap)
        {
            List<CutPair> cleaned = new List<CutPair>();
            if (relativeHeights == null || relativeHeights.Count == 0 || totalHeight <= 1e-6)
            {
                return cleaned;
            }
            if (gap < 0.0)
            {
                gap = 0.0;
            }

            List<double> sorted = new List<double>(relativeHeights);
            sorted.Sort();

            double prevHigh = -1e18;
            for (int i = 0; i < sorted.Count; i++)
            {
                double low = sorted[i];
                double high = low + gap;
                if (low <= 1e-6 || high >= totalHeight - 1e-6)
                {
                    continue;
                }
                if (low <= prevHigh)
                {
                    continue;
                }
                cleaned.Add(new CutPair(low, high));
                prevHigh = high;
            }

            return cleaned;
        }

        public static bool FindPointOnCurveAtHeight(Curve curve, double targetZ, Plane plane, int samples, out Point3d pt, out double t)
        {
            pt = Point3d.Unset;
            t = 0.0;
            if (curve == null || samples < 2)
            {
                return false;
            }

            Interval dom = curve.Domain;
            double prevT = dom.T0;
            double prevZ = ZOf(curve.PointAt(prevT), plane);

            for (int i = 1; i <= samples; i++)
            {
                double curT = dom.T0 + (dom.T1 - dom.T0) * ((double)i / (double)samples);
                Point3d curPt = curve.PointAt(curT);
                double curZ = ZOf(curPt, plane);
                if ((prevZ - targetZ) * (curZ - targetZ) <= 0.0 && Math.Abs(curZ - prevZ) > 1e-12)
                {
                    double frac = (targetZ - prevZ) / (curZ - prevZ);
                    t = prevT + (curT - prevT) * frac;
                    pt = curve.PointAt(t);
                    return true;
                }
                prevT = curT;
                prevZ = curZ;
            }

            return false;
        }

        public static Plane MakePlaneAtZ(double z, Plane refPlane, Curve guideCurve, out bool usedGuide)
        {
            usedGuide = false;
            if (guideCurve != null)
            {
                Point3d pt;
                double t;
                if (FindPointOnCurveAtHeight(guideCurve, z, refPlane, 300, out pt, out t))
                {
                    Vector3d tangent = guideCurve.TangentAt(t);
                    if (tangent.IsValid && tangent.Length > 1e-9)
                    {
                        usedGuide = true;
                        return new Plane(pt, tangent);
                    }
                }
            }
            Point3d origin = refPlane.Origin + refPlane.ZAxis * z;
            return new Plane(origin, refPlane.ZAxis);
        }

        private static double LocalCenterZ(Brep b, Plane plane)
        {
            BoundingBox bb = b.GetBoundingBox(plane);
            return bb.Center.Z;
        }

        /// <summary>
        /// 完整保留 Trim 返回的多块分离体（修复 C/U 形零件切割时静默丢块问题）
        /// </summary>
        public static bool TrimBrepAtPlane(
            Brep piece,
            Plane cutPlane,
            Plane refPlane,
            double tol,
            out List<Brep> belowList,
            out List<Brep> aboveList)
        {
            belowList = new List<Brep>();
            aboveList = new List<Brep>();

            double[] factors = new double[] { 1.0, 5.0, 20.0, 50.0 };
            for (int f = 0; f < factors.Length; f++)
            {
                double curTol = tol * factors[f];
                Plane planeUp = new Plane(cutPlane.Origin, cutPlane.Normal);
                Plane planeDown = new Plane(cutPlane.Origin, -cutPlane.Normal);

                Brep[] resA = piece.Trim(planeDown, curTol);
                Brep[] resB = piece.Trim(planeUp, curTol);

                if (resA == null || resA.Length == 0 || resB == null || resB.Length == 0)
                {
                    continue;
                }

                // 通过各侧平均重心 Z 自动判断哪一组是下侧、哪一组是上侧
                double sumA = 0.0;
                for (int i = 0; i < resA.Length; i++) sumA += LocalCenterZ(resA[i], refPlane);
                double avgA = sumA / resA.Length;

                double sumB = 0.0;
                for (int i = 0; i < resB.Length; i++) sumB += LocalCenterZ(resB[i], refPlane);
                double avgB = sumB / resB.Length;

                if (avgA <= avgB)
                {
                    belowList.AddRange(resA);
                    aboveList.AddRange(resB);
                }
                else
                {
                    belowList.AddRange(resB);
                    aboveList.AddRange(resA);
                }
                return true;
            }

            return false;
        }

        private sealed class CutOp
        {
            public double AbsoluteZ;
            public bool DiscardBelow;
            public CutOp(double z, bool discardBelow)
            {
                AbsoluteZ = z;
                DiscardBelow = discardBelow;
            }
        }

        /// <summary>
        /// 按板缝区间列表执行多段切割，全量校验 IsValid（任一块无效则拒绝提交，保护原物体）
        /// </summary>
        public static bool SplitBrepWithGap(
            Brep brep,
            Plane refPlane,
            List<CutPair> pairsRelative,
            double tol,
            Curve guideCurve,
            out List<Brep> cappedPieces,
            out string errorMsg)
        {
            cappedPieces = new List<Brep>();
            errorMsg = "";

            if (brep == null)
            {
                errorMsg = "无效几何体";
                return false;
            }
            if (pairsRelative == null || pairsRelative.Count == 0)
            {
                errorMsg = "该物体高度范围内没有有效的分割位置";
                return false;
            }

            double zMin;
            double zMax;
            if (!GetAccurateZRange(brep, refPlane, out zMin, out zMax))
            {
                errorMsg = "无法计算物体高度范围";
                return false;
            }

            List<CutOp> ops = new List<CutOp>();
            for (int i = 0; i < pairsRelative.Count; i++)
            {
                CutPair p = pairsRelative[i];
                ops.Add(new CutOp(zMin + p.Low, false));
                if (p.High > p.Low + 1e-9)
                {
                    ops.Add(new CutOp(zMin + p.High, true));
                }
            }

            List<Brep> kept = new List<Brep>();
            List<Brep> remainingList = new List<Brep>();
            remainingList.Add(brep);

            for (int o = 0; o < ops.Count; o++)
            {
                CutOp op = ops[o];
                bool usedGuide;
                Plane cp = MakePlaneAtZ(op.AbsoluteZ, refPlane, guideCurve, out usedGuide);
                List<Brep> nextRemaining = new List<Brep>();

                for (int r = 0; r < remainingList.Count; r++)
                {
                    Brep rem = remainingList[r];
                    double rMin;
                    double rMax;
                    if (!GetAccurateZRange(rem, refPlane, out rMin, out rMax))
                    {
                        nextRemaining.Add(rem);
                        continue;
                    }

                    // 分离体若完全在切面下方或上方，直接按侧分流而不强行切割
                    if (rMax <= op.AbsoluteZ + tol)
                    {
                        if (!op.DiscardBelow)
                        {
                            kept.Add(rem);
                        }
                        continue;
                    }
                    if (rMin >= op.AbsoluteZ - tol)
                    {
                        nextRemaining.Add(rem);
                        continue;
                    }

                    List<Brep> belowList;
                    List<Brep> aboveList;
                    bool ok = TrimBrepAtPlane(rem, cp, refPlane, tol, out belowList, out aboveList);
                    if (!ok && usedGuide)
                    {
                        // 轨迹线切不过去时该处自动退回水平切
                        Plane flatPlane = new Plane(refPlane.Origin + refPlane.ZAxis * op.AbsoluteZ, refPlane.ZAxis);
                        ok = TrimBrepAtPlane(rem, flatPlane, refPlane, tol, out belowList, out aboveList);
                    }
                    if (!ok)
                    {
                        errorMsg = "在高度 " + (op.AbsoluteZ - zMin).ToString("F2") + " 处切割失败（原物体已安全保留）";
                        return false;
                    }

                    if (!op.DiscardBelow)
                    {
                        kept.AddRange(belowList);
                    }
                    nextRemaining.AddRange(aboveList);
                }

                remainingList = nextRemaining;
            }

            kept.AddRange(remainingList);

            List<int> invalidIndices = new List<int>();
            for (int i = 0; i < kept.Count; i++)
            {
                Brep capped = kept[i].CapPlanarHoles(tol);
                Brep finalPiece = capped != null ? capped : kept[i];
                if (!finalPiece.IsValid)
                {
                    invalidIndices.Add(i + 1);
                }
                cappedPieces.Add(finalPiece);
            }

            if (invalidIndices.Count > 0)
            {
                List<string> nums = new List<string>();
                for (int i = 0; i < invalidIndices.Count; i++) nums.Add(invalidIndices[i].ToString());
                errorMsg = "第 " + string.Join(", ", nums.ToArray()) + " 块几何无效（断面未封严或自相交），已跳过并保留原物体";
                cappedPieces.Clear();
                return false;
            }

            return true;
        }

        public static Curve FindDirectionCurve(Brep brep, int axisIndex)
        {
            if (brep == null)
            {
                return null;
            }
            Curve bestCurve = null;
            double bestLen = -1.0;

            foreach (BrepEdge edge in brep.Edges)
            {
                Curve c = edge.DuplicateCurve();
                if (c == null) continue;
                BoundingBox bb = c.GetBoundingBox(true);
                if (!bb.IsValid) continue;

                double ex = bb.Max.X - bb.Min.X;
                double ey = bb.Max.Y - bb.Min.Y;
                double ez = bb.Max.Z - bb.Min.Z;
                int dominant = 0;
                double maxE = ex;
                if (ey > maxE) { maxE = ey; dominant = 1; }
                if (ez > maxE) { maxE = ez; dominant = 2; }
                if (dominant != axisIndex) continue;

                double len = c.GetLength();
                if (len > bestLen)
                {
                    bestLen = len;
                    bestCurve = c;
                }
            }
            return bestCurve;
        }

        public static bool SplitBrepByCount(
            Brep brep,
            int axisIndex,
            int count,
            bool tangentMode,
            double tol,
            out List<Brep> cappedPieces,
            out string errorMsg,
            out string infoMsg)
        {
            cappedPieces = new List<Brep>();
            errorMsg = "";
            infoMsg = "";

            if (brep == null || count < 2)
            {
                errorMsg = "参数无效";
                return false;
            }

            BoundingBox bbox = brep.GetBoundingBox(true);
            double size = Math.Max(bbox.Diagonal.Length * 1.5, 10.0);
            Vector3d fixedNormal = axisIndex == 0 ? Vector3d.XAxis : (axisIndex == 1 ? Vector3d.YAxis : Vector3d.ZAxis);
            Curve pathCurve = FindDirectionCurve(brep, axisIndex);

            List<Brep> cutters = new List<Brep>();
            if (pathCurve != null)
            {
                string kind = pathCurve.IsLinear(tol) ? "直线" : "弧线/曲线";
                infoMsg = "参考边：" + kind + "，长度=" + pathCurve.GetLength().ToString("F2");
                double[] tParams = pathCurve.DivideByCount(count, true);
                if (tParams == null || tParams.Length < 3)
                {
                    errorMsg = "曲线等分失败";
                    return false;
                }
                for (int i = 1; i < tParams.Length - 1; i++)
                {
                    Point3d pt = pathCurve.PointAt(tParams[i]);
                    Vector3d normal = tangentMode ? pathCurve.TangentAt(tParams[i]) : fixedNormal;
                    if (normal.IsTiny()) continue;
                    Plane pl = new Plane(pt, normal);
                    PlaneSurface ps = new PlaneSurface(pl, new Interval(-size, size), new Interval(-size, size));
                    cutters.Add(ps.ToBrep());
                }
            }
            else
            {
                infoMsg = "未找到合适参考边，改用包围盒等分";
                double start = axisIndex == 0 ? bbox.Min.X : (axisIndex == 1 ? bbox.Min.Y : bbox.Min.Z);
                double end = axisIndex == 0 ? bbox.Max.X : (axisIndex == 1 ? bbox.Max.Y : bbox.Max.Z);
                double len = end - start;
                if (len <= tol)
                {
                    errorMsg = "所选方向尺寸过小，无法分割";
                    return false;
                }
                double step = len / count;
                for (int i = 1; i < count; i++)
                {
                    double pos = start + step * i;
                    Point3d origin = axisIndex == 0
                        ? new Point3d(pos, bbox.Min.Y, bbox.Min.Z)
                        : (axisIndex == 1 ? new Point3d(bbox.Min.X, pos, bbox.Min.Z) : new Point3d(bbox.Min.X, bbox.Min.Y, pos));
                    Plane pl = new Plane(origin, fixedNormal);
                    PlaneSurface ps = new PlaneSurface(pl, new Interval(-size, size), new Interval(-size, size));
                    cutters.Add(ps.ToBrep());
                }
            }

            if (cutters.Count == 0)
            {
                errorMsg = "未能生成有效切割面";
                return false;
            }

            List<Brep> pieces = new List<Brep>();
            pieces.Add(brep);
            for (int c = 0; c < cutters.Count; c++)
            {
                List<Brep> next = new List<Brep>();
                for (int p = 0; p < pieces.Count; p++)
                {
                    Brep[] splitRes = pieces[p].Split(cutters[c], tol);
                    if (splitRes != null && splitRes.Length > 0)
                    {
                        next.AddRange(splitRes);
                    }
                    else
                    {
                        next.Add(pieces[p]);
                    }
                }
                pieces = next;
            }

            int invalidCount = 0;
            for (int i = 0; i < pieces.Count; i++)
            {
                Brep capped = pieces[i].CapPlanarHoles(tol);
                Brep finalPiece = capped != null ? capped : pieces[i];
                if (!finalPiece.IsValid)
                {
                    invalidCount++;
                }
                cappedPieces.Add(finalPiece);
            }

            if (invalidCount > 0)
            {
                errorMsg = "有 " + invalidCount + " 块结果几何无效，已取消提交并保留原物体";
                cappedPieces.Clear();
                return false;
            }

            return true;
        }
    }
}

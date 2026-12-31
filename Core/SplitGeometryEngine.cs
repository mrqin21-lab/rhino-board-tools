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
    /// 沿路径切割模式
    /// </summary>
    public enum SmartSplitMode
    {
        ByCount = 0,
        ByLength = 1
    }

    /// <summary>
    /// 定尺寸切割余料处理方式
    /// </summary>
    public enum SmartSplitRemainderMode
    {
        KeepTail = 0,
        MergeLast = 1,
        Symmetric = 2
    }

    /// <summary>
    /// 相对路径的刀面垂直姿态
    /// </summary>
    public enum SmartSplitOrientMode
    {
        Perpendicular3D = 0,
        VerticalToCPlane = 1,
        ParallelToChord = 2
    }

    /// <summary>
    /// 刀面作用范围（防穿切控制）
    /// </summary>
    public enum SmartSplitScopeMode
    {
        LocalAuto = 0,
        FullThrough = 1,
        CustomRadius = 2
    }

    /// <summary>
    /// 路径上的单个切割站点
    /// </summary>
    public sealed class PathCutStation
    {
        public double Distance { get; set; }
        public double Parameter { get; set; }
        public Point3d Point { get; set; }
        public Plane CutPlane { get; set; }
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
                if (!finalPiece.IsSolid)
                {
                    Brep forceCapped;
                    string dummyInfo;
                    if (ModelRepairEngine.ForceCapBrep(finalPiece, tol, false, out forceCapped, out dummyInfo) && forceCapped != null)
                    {
                        if (forceCapped.IsSolid)
                        {
                            finalPiece = forceCapped;
                        }
                        else
                        {
                            forceCapped.Dispose();
                        }
                    }
                }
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

        // ==================== 沿路径相对垂直切割（零刀缝） ====================

        /// <summary>
        /// 纯数学计算沿路径弧长的切割位置列表（不调用 native Rhino API，支持离线单元测试）
        /// splitMode: 0=等分数, 1=定尺寸
        /// remainderMode: 0=留尾块, 1=并入末块, 2=两端对称
        /// </summary>
        public static List<double> ComputeArcLengthCutDistances(
            double totalLength,
            bool isClosed,
            int splitMode,
            int count,
            double stepLength,
            int remainderMode,
            bool reverse)
        {
            List<double> result = new List<double>();
            if (totalLength <= 1e-6)
            {
                return result;
            }

            double refLen = (splitMode == 1 && stepLength > 0.0) ? stepLength : totalLength;
            double eps = Math.Max(1e-3, refLen * 1e-4);

            if (splitMode == 0)
            {
                // 按固定块数等分
                if (count < 2)
                {
                    return result;
                }
                double step = totalLength / (double)count;
                if (isClosed)
                {
                    for (int i = 0; i < count; i++)
                    {
                        result.Add(i * step);
                    }
                }
                else
                {
                    for (int i = 1; i < count; i++)
                    {
                        result.Add(i * step);
                    }
                }
                return result;
            }

            // 按固定尺寸切分
            if (stepLength <= 1e-6 || totalLength <= stepLength + eps)
            {
                return result;
            }

            int fullCount = (int)Math.Floor((totalLength + eps) / stepLength);
            double rem = totalLength - fullCount * stepLength;
            if (rem < 0.0)
            {
                rem = 0.0;
            }

            if (!isClosed)
            {
                if (remainderMode == 0)
                {
                    // 留尾块
                    for (int k = 1; ; k++)
                    {
                        double d = k * stepLength;
                        if (d >= totalLength - eps)
                        {
                            break;
                        }
                        result.Add(d);
                    }
                }
                else if (remainderMode == 1)
                {
                    // 并入末块
                    if (totalLength < 2.0 * stepLength - eps)
                    {
                        return result;
                    }
                    for (int k = 1; ; k++)
                    {
                        double d = k * stepLength;
                        if (totalLength - d < stepLength - eps)
                        {
                            break;
                        }
                        result.Add(d);
                    }
                }
                else
                {
                    // 两端对称
                    if (rem <= eps)
                    {
                        for (int k = 1; k < fullCount; k++)
                        {
                            result.Add(k * stepLength);
                        }
                    }
                    else
                    {
                        double halfRem = rem * 0.5;
                        if (halfRem < stepLength * 0.25)
                        {
                            if (fullCount >= 2)
                            {
                                fullCount -= 1;
                                halfRem = (rem + stepLength) * 0.5;
                                for (int k = 0; k <= fullCount; k++)
                                {
                                    double d = halfRem + k * stepLength;
                                    if (d > eps && d < totalLength - eps)
                                    {
                                        result.Add(d);
                                    }
                                }
                            }
                            else
                            {
                                // 总长略大于 1 块，避免产生碎条，改为居中一刀
                                result.Add(totalLength * 0.5);
                            }
                        }
                        else
                        {
                            for (int k = 0; k <= fullCount; k++)
                            {
                                double d = halfRem + k * stepLength;
                                if (d > eps && d < totalLength - eps)
                                {
                                    result.Add(d);
                                }
                            }
                        }
                    }
                }

                if (reverse && remainderMode != 2 && result.Count > 0)
                {
                    for (int i = 0; i < result.Count; i++)
                    {
                        result[i] = totalLength - result[i];
                    }
                    result.Sort();
                }
            }
            else
            {
                // 闭合路径
                if (remainderMode == 0)
                {
                    result.Add(0.0);
                    for (int k = 1; ; k++)
                    {
                        double d = k * stepLength;
                        if (d >= totalLength - eps)
                        {
                            break;
                        }
                        result.Add(d);
                    }
                }
                else if (remainderMode == 1)
                {
                    if (totalLength < 2.0 * stepLength - eps)
                    {
                        return result;
                    }
                    result.Add(0.0);
                    for (int k = 1; ; k++)
                    {
                        double d = k * stepLength;
                        if (totalLength - d < stepLength - eps)
                        {
                            break;
                        }
                        result.Add(d);
                    }
                }
                else
                {
                    if (rem <= eps)
                    {
                        for (int k = 0; k < fullCount; k++)
                        {
                            result.Add(k * stepLength);
                        }
                    }
                    else
                    {
                        double halfRem = rem * 0.5;
                        if (halfRem < stepLength * 0.25)
                        {
                            if (fullCount >= 2)
                            {
                                fullCount -= 1;
                                halfRem = (rem + stepLength) * 0.5;
                                for (int k = 0; k <= fullCount; k++)
                                {
                                    double d = halfRem + k * stepLength;
                                    if (d < totalLength - eps)
                                    {
                                        result.Add(d);
                                    }
                                }
                            }
                            else
                            {
                                result.Add(0.0);
                                result.Add(totalLength * 0.5);
                            }
                        }
                        else
                        {
                            for (int k = 0; k <= fullCount; k++)
                            {
                                double d = halfRem + k * stepLength;
                                if (d < totalLength - eps)
                                {
                                    result.Add(d);
                                }
                            }
                        }
                    }
                }

                if (reverse && remainderMode != 2 && result.Count > 1)
                {
                    List<double> mapped = new List<double>();
                    for (int i = 0; i < result.Count; i++)
                    {
                        double d = result[i];
                        if (d <= eps)
                        {
                            mapped.Add(0.0);
                        }
                        else
                        {
                            mapped.Add(totalLength - d);
                        }
                    }
                    mapped.Sort();
                    result = mapped;
                }
            }

            return result;
        }

        /// <summary>
        /// 构造姿态稳定、贴合参考工作平面方向的切面坐标系
        /// </summary>
        public static Plane BuildStablePlane(Point3d origin, Vector3d normal, Plane activeCPlane)
        {
            Vector3d z = normal;
            if (!z.Unitize())
            {
                z = Vector3d.XAxis;
            }

            Vector3d upRef = activeCPlane.IsValid ? activeCPlane.ZAxis : Vector3d.ZAxis;
            if (!upRef.Unitize())
            {
                upRef = Vector3d.ZAxis;
            }

            Vector3d yAxis = upRef - z * (upRef * z);
            if (yAxis.Length < 0.05)
            {
                Vector3d xRef = activeCPlane.IsValid ? activeCPlane.XAxis : Vector3d.XAxis;
                yAxis = xRef - z * (xRef * z);
            }
            if (!yAxis.Unitize())
            {
                Plane fallback = new Plane(origin, z);
                return fallback;
            }

            Vector3d xAxis = Vector3d.CrossProduct(yAxis, z);
            if (!xAxis.Unitize())
            {
                Plane fallback = new Plane(origin, z);
                return fallback;
            }

            return new Plane(origin, xAxis, yAxis);
        }

        /// <summary>
        /// 获取曲线在某参数处的稳定切线方向（若该点导数过小则采用微偏差分兜底）
        /// </summary>
        private static Vector3d GetSafeTangent(Curve curve, double t)
        {
            Vector3d tan = curve.TangentAt(t);
            if (tan.IsValid && !tan.IsTiny())
            {
                tan.Unitize();
                return tan;
            }

            Interval dom = curve.Domain;
            double span = dom.Length;
            if (span <= 1e-12)
            {
                return Vector3d.XAxis;
            }
            double delta = span * 1e-4;
            double t0 = Math.Max(dom.T0, t - delta);
            double t1 = Math.Min(dom.T1, t + delta);
            Vector3d diff = curve.PointAt(t1) - curve.PointAt(t0);
            if (diff.IsValid && !diff.IsTiny())
            {
                diff.Unitize();
                return diff;
            }
            return Vector3d.XAxis;
        }

        /// <summary>
        /// 根据路径线和切割参数生成所有切割站点与稳定切面
        /// </summary>
        public static List<PathCutStation> BuildPathCutStations(
            Curve pathCurve,
            int splitMode,
            int count,
            double stepLength,
            int remainderMode,
            bool reverse,
            int orientMode,
            Plane activeCPlane,
            out string warnMsg)
        {
            List<PathCutStation> stations = new List<PathCutStation>();
            warnMsg = "";

            if (pathCurve == null || !pathCurve.IsValid)
            {
                warnMsg = "路径曲线无效";
                return stations;
            }

            double totalLength = pathCurve.GetLength();
            if (totalLength <= 1e-6)
            {
                warnMsg = "路径曲线长度过短";
                return stations;
            }

            bool isClosed = pathCurve.IsClosed;
            List<double> distances = ComputeArcLengthCutDistances(
                totalLength,
                isClosed,
                splitMode,
                count,
                stepLength,
                remainderMode,
                reverse);

            if (distances.Count == 0)
            {
                if (splitMode == 1)
                {
                    if (stepLength <= 1e-6)
                    {
                        warnMsg = "切割尺寸必须大于 0";
                    }
                    else if (remainderMode == 1 && totalLength < stepLength * 2.0)
                    {
                        warnMsg = "路径总长 " + totalLength.ToString("F1") + " 不足 2 块尺寸（" + (stepLength * 2.0).ToString("F1") + "），并入末块模式下无切位";
                    }
                    else
                    {
                        warnMsg = "路径总长 " + totalLength.ToString("F1") + " 小于或等于设定尺寸 " + stepLength.ToString("F1") + "，无需切割";
                    }
                }
                else
                {
                    warnMsg = "当前等分数量不足，未生成切位";
                }
                return stations;
            }

            Vector3d upAxis = activeCPlane.IsValid ? activeCPlane.ZAxis : Vector3d.ZAxis;
            if (!upAxis.Unitize())
            {
                upAxis = Vector3d.ZAxis;
            }

            // 预计算平行模式与竖直兜底所需的整体弦向
            Vector3d chordDir = pathCurve.PointAtEnd - pathCurve.PointAtStart;
            if (isClosed || chordDir.Length < 1e-4)
            {
                BoundingBox cbb = pathCurve.GetBoundingBox(true);
                if (cbb.IsValid)
                {
                    double ex = cbb.Max.X - cbb.Min.X;
                    double ey = cbb.Max.Y - cbb.Min.Y;
                    double ez = cbb.Max.Z - cbb.Min.Z;
                    if (ex >= ey && ex >= ez) chordDir = Vector3d.XAxis;
                    else if (ey >= ex && ey >= ez) chordDir = Vector3d.YAxis;
                    else chordDir = Vector3d.ZAxis;
                }
                else
                {
                    chordDir = GetSafeTangent(pathCurve, pathCurve.Domain.T0);
                }
            }
            chordDir.Unitize();

            Vector3d horizChord = chordDir - upAxis * (chordDir * upAxis);
            if (!horizChord.Unitize())
            {
                horizChord = Vector3d.Unset;
            }

            Interval dom = pathCurve.Domain;
            for (int i = 0; i < distances.Count; i++)
            {
                double dist = distances[i];
                double t;
                if (dist <= 1e-6)
                {
                    t = dom.T0;
                }
                else if (dist >= totalLength - 1e-6)
                {
                    t = dom.T1;
                }
                else if (!pathCurve.LengthParameter(dist, out t))
                {
                    continue;
                }

                Point3d pt = pathCurve.PointAt(t);
                Vector3d tan = GetSafeTangent(pathCurve, t);
                Plane cutPlane;

                if (orientMode == (int)SmartSplitOrientMode.VerticalToCPlane)
                {
                    Vector3d hTan = tan - upAxis * (tan * upAxis);
                    if (hTan.Length >= 0.05)
                    {
                        hTan.Unitize();
                        Vector3d xAxis = Vector3d.CrossProduct(upAxis, hTan);
                        xAxis.Unitize();
                        cutPlane = new Plane(pt, xAxis, upAxis);
                    }
                    else if (horizChord.IsValid)
                    {
                        Vector3d xAxis = Vector3d.CrossProduct(upAxis, horizChord);
                        xAxis.Unitize();
                        cutPlane = new Plane(pt, xAxis, upAxis);
                    }
                    else
                    {
                        cutPlane = BuildStablePlane(pt, tan, activeCPlane);
                    }
                }
                else if (orientMode == (int)SmartSplitOrientMode.ParallelToChord)
                {
                    cutPlane = BuildStablePlane(pt, chordDir, activeCPlane);
                }
                else
                {
                    cutPlane = BuildStablePlane(pt, tan, activeCPlane);
                }

                PathCutStation st = new PathCutStation();
                st.Distance = dist;
                st.Parameter = t;
                st.Point = pt;
                st.CutPlane = cutPlane;
                stations.Add(st);
            }

            return stations;
        }

        private sealed class CurveClusterItem
        {
            public Curve Curve;
            public double U0;
            public double U1;
            public double V0;
            public double V1;
            public double DistToPath;
        }

        private static double RectGap2D(double aU0, double aU1, double aV0, double aV1, double bU0, double bU1, double bV0, double bV1)
        {
            double dx = 0.0;
            if (aU0 > bU1) dx = aU0 - bU1;
            else if (bU0 > aU1) dx = bU0 - aU1;

            double dy = 0.0;
            if (aV0 > bV1) dy = aV0 - bV1;
            else if (bV0 > aV1) dy = bV0 - aV1;

            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static int UfFind(int[] parent, int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        private static void UfUnion(int[] parent, int a, int b)
        {
            int ra = UfFind(parent, a);
            int rb = UfFind(parent, b);
            if (ra != rb)
            {
                parent[rb] = ra;
            }
        }

        private static Point3d[] MakePlaneQuad(Plane pl, double u0, double u1, double v0, double v1)
        {
            return new Point3d[]
            {
                pl.PointAt(u0, v0),
                pl.PointAt(u1, v0),
                pl.PointAt(u1, v1),
                pl.PointAt(u0, v1)
            };
        }

        /// <summary>
        /// 为单个物体在指定切站构建刀片几何及预览数据（预览与实际切割共用，保证所见即所得）
        /// scopeMode: 0=自动防穿切, 1=贯通全实体, 2=局部半径
        /// </summary>
        public static Brep BuildCutterForBrepAtStation(
            Brep brep,
            PathCutStation station,
            int scopeMode,
            double customRadius,
            double globalDiag,
            double tol,
            out Curve[] previewCurves,
            out Point3d[] previewQuad)
        {
            previewCurves = null;
            previewQuad = null;

            if (brep == null || station == null || !station.CutPlane.IsValid)
            {
                return null;
            }

            Plane pl = station.CutPlane;
            double safeTol = Math.Max(tol, 1e-4);

            // 模式 2：自定义局部半径
            if (scopeMode == (int)SmartSplitScopeMode.CustomRadius)
            {
                double r = Math.Max(customRadius, safeTol * 10.0);
                PlaneSurface ps = new PlaneSurface(pl, new Interval(-r, r), new Interval(-r, r));
                Brep cutter = ps.ToBrep();
                previewQuad = MakePlaneQuad(pl, -r, r, -r, r);

                Curve[] interCrvs;
                Point3d[] interPts;
                if (Rhino.Geometry.Intersect.Intersection.BrepBrep(brep, cutter, safeTol, out interCrvs, out interPts) && interCrvs != null && interCrvs.Length > 0)
                {
                    previewCurves = interCrvs;
                }
                return cutter;
            }

            // 快速剔除完全在切面某一侧的物体
            BoundingBox localBb = brep.GetBoundingBox(pl);
            if (!localBb.IsValid || localBb.Max.Z < -safeTol || localBb.Min.Z > safeTol)
            {
                return null;
            }

            // 模式 1：贯通全实体
            if (scopeMode == (int)SmartSplitScopeMode.FullThrough)
            {
                double margin = Math.Max(globalDiag * 0.15, 20.0);
                double u0 = Math.Min(localBb.Min.X, 0.0) - margin;
                double u1 = Math.Max(localBb.Max.X, 0.0) + margin;
                double v0 = Math.Min(localBb.Min.Y, 0.0) - margin;
                double v1 = Math.Max(localBb.Max.Y, 0.0) + margin;

                Curve[] interCrvs;
                Point3d[] interPts;
                if (Rhino.Geometry.Intersect.Intersection.BrepPlane(brep, pl, safeTol, out interCrvs, out interPts) && interCrvs != null && interCrvs.Length > 0)
                {
                    previewCurves = interCrvs;
                }

                PlaneSurface ps = new PlaneSurface(pl, new Interval(u0, u1), new Interval(v0, v1));
                previewQuad = MakePlaneQuad(pl, u0, u1, v0, v1);
                return ps.ToBrep();
            }

            // 模式 0：自动防穿切（2D 连通域归组，只切离当前路径点最近的一侧截面）
            Curve[] rawCrvs;
            Point3d[] rawPts;
            bool hasHit = Rhino.Geometry.Intersect.Intersection.BrepPlane(brep, pl, safeTol, out rawCrvs, out rawPts);
            if (!hasHit || rawCrvs == null || rawCrvs.Length == 0)
            {
                return null;
            }

            double joinTol = Math.Max(safeTol * 2.0, 0.01);
            Curve[] joined = Curve.JoinCurves(rawCrvs, joinTol);
            for (int i = 0; i < rawCrvs.Length; i++)
            {
                if (rawCrvs[i] != null)
                {
                    rawCrvs[i].Dispose();
                }
            }

            if (joined == null || joined.Length == 0)
            {
                return null;
            }

            List<CurveClusterItem> items = new List<CurveClusterItem>();
            for (int i = 0; i < joined.Length; i++)
            {
                Curve c = joined[i];
                if (c == null || !c.IsValid)
                {
                    if (c != null) c.Dispose();
                    continue;
                }

                double uMin = double.MaxValue;
                double uMax = double.MinValue;
                double vMin = double.MaxValue;
                double vMax = double.MinValue;
                Interval dom = c.Domain;
                int samples = 24;
                for (int s = 0; s <= samples; s++)
                {
                    double t = dom.T0 + dom.Length * ((double)s / (double)samples);
                    Point3d p = c.PointAt(t);
                    double u;
                    double v;
                    if (pl.ClosestParameter(p, out u, out v))
                    {
                        if (u < uMin) uMin = u;
                        if (u > uMax) uMax = u;
                        if (v < vMin) vMin = v;
                        if (v > vMax) vMax = v;
                    }
                }
                if (uMin > uMax || vMin > vMax)
                {
                    c.Dispose();
                    continue;
                }

                double ct;
                double dist = double.MaxValue;
                if (c.ClosestPoint(station.Point, out ct))
                {
                    dist = c.PointAt(ct).DistanceTo(station.Point);
                }

                CurveClusterItem item = new CurveClusterItem();
                item.Curve = c;
                item.U0 = uMin;
                item.U1 = uMax;
                item.V0 = vMin;
                item.V1 = vMax;
                item.DistToPath = dist;
                items.Add(item);
            }

            if (items.Count == 0)
            {
                return null;
            }

            int n = items.Count;
            int[] parent = new int[n];
            for (int i = 0; i < n; i++) parent[i] = i;

            // 容差适当放宽以将同一侧空心壳体的内外轮廓环合并为一组
            double clusterTol = Math.Max(safeTol * 20.0, 2.0);
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    double gap = RectGap2D(
                        items[i].U0, items[i].U1, items[i].V0, items[i].V1,
                        items[j].U0, items[j].U1, items[j].V0, items[j].V1);
                    if (gap <= clusterTol)
                    {
                        UfUnion(parent, i, j);
                    }
                }
            }

            // 找到距离路径点最近的曲线所属连通域
            int bestIdx = 0;
            double bestDist = items[0].DistToPath;
            for (int i = 1; i < n; i++)
            {
                if (items[i].DistToPath < bestDist)
                {
                    bestDist = items[i].DistToPath;
                    bestIdx = i;
                }
            }
            int bestRoot = UfFind(parent, bestIdx);

            // 统计总组数及目标组包围盒
            Dictionary<int, bool> roots = new Dictionary<int, bool>();
            double bu0 = double.MaxValue;
            double bu1 = double.MinValue;
            double bv0 = double.MaxValue;
            double bv1 = double.MinValue;

            List<Curve> keptCurves = new List<Curve>();
            for (int i = 0; i < n; i++)
            {
                int r = UfFind(parent, i);
                roots[r] = true;
                if (r == bestRoot)
                {
                    if (items[i].U0 < bu0) bu0 = items[i].U0;
                    if (items[i].U1 > bu1) bu1 = items[i].U1;
                    if (items[i].V0 < bv0) bv0 = items[i].V0;
                    if (items[i].V1 > bv1) bv1 = items[i].V1;
                    keptCurves.Add(items[i].Curve);
                }
            }

            double bDiag = Math.Sqrt((bu1 - bu0) * (bu1 - bu0) + (bv1 - bv0) * (bv1 - bv0));
            double safeMargin;

            if (roots.Count <= 1)
            {
                safeMargin = Math.Max(bDiag * 0.2, 20.0);
            }
            else
            {
                // 计算目标组与其他所有组的最短 2D 间距，限制外扩不越界误伤对面
                double minOtherGap = double.MaxValue;
                for (int i = 0; i < n; i++)
                {
                    int r = UfFind(parent, i);
                    if (r == bestRoot) continue;
                    double gap = RectGap2D(bu0, bu1, bv0, bv1, items[i].U0, items[i].U1, items[i].V0, items[i].V1);
                    if (gap < minOtherGap)
                    {
                        minOtherGap = gap;
                    }
                    items[i].Curve.Dispose();
                }

                double desiredMargin = Math.Max(bDiag * 0.15, safeTol * 20.0);
                if (minOtherGap > safeTol * 4.0)
                {
                    safeMargin = Math.Min(desiredMargin, minOtherGap * 0.45);
                }
                else
                {
                    safeMargin = Math.Max(safeTol * 5.0, Math.Min(desiredMargin, 1.0));
                }
            }

            double fu0 = bu0 - safeMargin;
            double fu1 = bu1 + safeMargin;
            double fv0 = bv0 - safeMargin;
            double fv1 = bv1 + safeMargin;

            previewCurves = keptCurves.ToArray();
            previewQuad = MakePlaneQuad(pl, fu0, fu1, fv0, fv1);

            PlaneSurface localPs = new PlaneSurface(pl, new Interval(fu0, fu1), new Interval(fv0, fv1));
            return localPs.ToBrep();
        }

        private static bool BoundingBoxesOverlap(BoundingBox a, BoundingBox b, double pad)
        {
            if (!a.IsValid || !b.IsValid) return false;
            return (a.Max.X + pad >= b.Min.X) && (b.Max.X + pad >= a.Min.X) &&
                   (a.Max.Y + pad >= b.Min.Y) && (b.Max.Y + pad >= a.Min.Y) &&
                   (a.Max.Z + pad >= b.Min.Z) && (b.Max.Z + pad >= a.Min.Z);
        }

        /// <summary>
        /// 按路径站点集合执行零刀缝分割（原实体切完逐刀即时封口，开放曲面保持开放）
        /// </summary>
        public static bool SplitBrepByPath(
            Brep brep,
            List<PathCutStation> stations,
            int scopeMode,
            double customRadius,
            double globalDiag,
            double tol,
            out List<Brep> resultPieces,
            out string errorMsg)
        {
            resultPieces = new List<Brep>();
            errorMsg = "";

            if (brep == null || !brep.IsValid)
            {
                errorMsg = "无效几何体";
                return false;
            }
            if (stations == null || stations.Count == 0)
            {
                errorMsg = "没有有效的切割站点";
                return false;
            }

            double safeTol = Math.Max(tol, 1e-4);
            bool wasSolid = brep.IsSolid;

            List<Brep> cutters = new List<Brep>();
            for (int i = 0; i < stations.Count; i++)
            {
                Curve[] dummyCrvs;
                Point3d[] dummyQuad;
                Brep cutter = BuildCutterForBrepAtStation(
                    brep,
                    stations[i],
                    scopeMode,
                    customRadius,
                    globalDiag,
                    safeTol,
                    out dummyCrvs,
                    out dummyQuad);
                if (dummyCrvs != null)
                {
                    for (int k = 0; k < dummyCrvs.Length; k++)
                    {
                        if (dummyCrvs[k] != null) dummyCrvs[k].Dispose();
                    }
                }
                if (cutter != null)
                {
                    cutters.Add(cutter);
                }
            }

            if (cutters.Count == 0)
            {
                errorMsg = "路径切面未与该物体相交";
                return false;
            }

            List<Brep> pieces = new List<Brep>();
            pieces.Add(brep.DuplicateBrep());
            double[] tolFactors = new double[] { 1.0, 2.0, 5.0 };

            try
            {
                for (int c = 0; c < cutters.Count; c++)
                {
                    Brep cutter = cutters[c];
                    BoundingBox cutterBb = cutter.GetBoundingBox(true);
                    List<Brep> next = new List<Brep>();

                    for (int p = 0; p < pieces.Count; p++)
                    {
                        Brep piece = pieces[p];
                        BoundingBox pieceBb = piece.GetBoundingBox(true);
                        if (!BoundingBoxesOverlap(pieceBb, cutterBb, safeTol * 5.0))
                        {
                            next.Add(piece);
                            continue;
                        }

                        Brep[] splitRes = null;
                        for (int tf = 0; tf < tolFactors.Length; tf++)
                        {
                            double curTol = safeTol * tolFactors[tf];
                            Brep[] attempt = piece.Split(cutter, curTol);
                            if (attempt != null && attempt.Length > 1)
                            {
                                splitRes = attempt;
                                break;
                            }
                            if (attempt != null)
                            {
                                for (int k = 0; k < attempt.Length; k++)
                                {
                                    if (attempt[k] != null) attempt[k].Dispose();
                                }
                            }
                        }

                        if (splitRes != null && splitRes.Length > 1)
                        {
                            piece.Dispose();
                            for (int s = 0; s < splitRes.Length; s++)
                            {
                                Brep frag = splitRes[s];
                                if (frag == null) continue;
                                if (wasSolid)
                                {
                                    Brep capped = frag.CapPlanarHoles(safeTol);
                                    if (capped == null)
                                    {
                                        capped = frag.CapPlanarHoles(safeTol * 5.0);
                                    }
                                    if (capped != null)
                                    {
                                        frag.Dispose();
                                        frag = capped;
                                    }
                                    if (!frag.IsSolid)
                                    {
                                        Brep forceCapped;
                                        string dummyInfo;
                                        if (ModelRepairEngine.ForceCapBrep(frag, safeTol, false, out forceCapped, out dummyInfo) && forceCapped != null)
                                        {
                                            if (forceCapped.IsSolid)
                                            {
                                                frag.Dispose();
                                                frag = forceCapped;
                                            }
                                            else
                                            {
                                                forceCapped.Dispose();
                                            }
                                        }
                                    }
                                }
                                next.Add(frag);
                            }
                        }
                        else
                        {
                            next.Add(piece);
                        }
                    }

                    pieces = next;
                }
            }
            finally
            {
                for (int c = 0; c < cutters.Count; c++)
                {
                    if (cutters[c] != null) cutters[c].Dispose();
                }
            }

            if (pieces.Count <= 1)
            {
                for (int i = 0; i < pieces.Count; i++)
                {
                    if (pieces[i] != null) pieces[i].Dispose();
                }
                errorMsg = "未能将该物体分割为多块（可尝试切换为「贯通全实体」或调整路径位置）";
                return false;
            }

            int invalidCount = 0;
            for (int i = 0; i < pieces.Count; i++)
            {
                Brep finalPiece = pieces[i];
                if (finalPiece == null)
                {
                    invalidCount++;
                    continue;
                }
                if (!finalPiece.IsValid)
                {
                    finalPiece.Repair(safeTol);
                }
                if (!finalPiece.IsValid)
                {
                    invalidCount++;
                }
            }

            if (invalidCount > 0)
            {
                for (int i = 0; i < pieces.Count; i++)
                {
                    if (pieces[i] != null) pieces[i].Dispose();
                }
                errorMsg = "有 " + invalidCount + " 块结果几何无效，已取消提交并保留原物体";
                return false;
            }

            resultPieces = pieces;
            return true;
        }
    }
}

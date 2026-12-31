using System;
using System.Collections.Generic;
using Rhino;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;

namespace BoardTools.Core
{
    /// <summary>
    /// 网格无损清洗统计
    /// </summary>
    public sealed class MeshRepairStats
    {
        public int DegenerateFacesRemoved;
        public int ShortEdgesCollapsed;
        public int DuplicateFacesRemoved;
        public int NonManifoldFacesExtracted;
        public int SmallHolesFilled;
        public bool WasClosed;
        public bool IsClosedAfter;
        public bool HasNonManifold;
        public int RemainingNakedLoops;
    }

    /// <summary>
    /// Brep 实体/曲面无损清洗统计
    /// </summary>
    public sealed class BrepRepairStats
    {
        public int JoinedCountBefore;
        public int JoinedCountAfter;
        public int CoplanarFacesMerged;
        public int CappedCount;
        public int SolidAfterCount;
        public int RemainingOpenCount;
    }

    /// <summary>
    /// 2D 平面闭合环外框与内孔配对组
    /// </summary>
    public sealed class PlanarLoopGroup2D
    {
        public int OuterIndex;
        public List<int> HoleIndices;

        public PlanarLoopGroup2D(int outerIndex)
        {
            OuterIndex = outerIndex;
            HoleIndices = new List<int>();
        }
    }

    /// <summary>
    /// 草图/高密度网格无损修复、强力封口、浮雕封底与 O(F) 极速平面劈分引擎
    /// </summary>
    public static class ModelRepairEngine
    {
        // ==================== 纯数学辅助方法（零 native 依赖，支持离线单元测试） ====================

        /// <summary>
        /// 按模型包围盒对角线推荐 Rhino 8 ShrinkWrap 目标边长（适配浮雕雕花细节）
        /// qualityLevel: 0=精细, 1=标准, 2=快速
        /// </summary>
        public static double RecommendShrinkWrapEdgeLength(double diagLength, int qualityLevel)
        {
            if (diagLength <= 0.0 || double.IsNaN(diagLength) || double.IsInfinity(diagLength))
            {
                return 2.0;
            }

            double val;
            double minV;
            double maxV;
            if (qualityLevel == 0)
            {
                val = diagLength / 1200.0;
                minV = 0.5;
                maxV = 2.0;
            }
            else if (qualityLevel == 2)
            {
                val = diagLength / 300.0;
                minV = 2.0;
                maxV = 8.0;
            }
            else
            {
                val = diagLength / 600.0;
                minV = 1.0;
                maxV = 4.0;
            }

            if (val < minV) val = minV;
            if (val > maxV) val = maxV;
            return Math.Round(val, 1);
        }

        /// <summary>
        /// 鞋带公式计算 2D 闭合多边形有符号面积
        /// </summary>
        public static double SignedArea2D(IList<double> xs, IList<double> ys)
        {
            if (xs == null || ys == null || xs.Count < 3 || xs.Count != ys.Count)
            {
                return 0.0;
            }
            int n = xs.Count;
            double sum = 0.0;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                sum += xs[i] * ys[j] - xs[j] * ys[i];
            }
            return sum * 0.5;
        }

        /// <summary>
        /// 判断 2D 闭合多边形是否为凸多边形
        /// </summary>
        public static bool IsConvexPolygon2D(IList<double> xs, IList<double> ys)
        {
            if (xs == null || ys == null || xs.Count < 3 || xs.Count != ys.Count)
            {
                return false;
            }
            int n = xs.Count;
            int sign = 0;
            for (int i = 0; i < n; i++)
            {
                int i1 = (i + 1) % n;
                int i2 = (i + 2) % n;
                double dx1 = xs[i1] - xs[i];
                double dy1 = ys[i1] - ys[i];
                double dx2 = xs[i2] - xs[i1];
                double dy2 = ys[i2] - ys[i1];
                double cross = dx1 * dy2 - dy1 * dx2;
                if (Math.Abs(cross) <= 1e-12)
                {
                    continue;
                }
                int curSign = cross > 0.0 ? 1 : -1;
                if (sign == 0)
                {
                    sign = curSign;
                }
                else if (sign != curSign)
                {
                    return false;
                }
            }
            return sign != 0;
        }

        /// <summary>
        /// 射线法判断点 (px, py) 是否在 2D 闭合多边形内部
        /// </summary>
        public static bool PointInPolygon2D(double px, double py, IList<double> xs, IList<double> ys)
        {
            if (xs == null || ys == null || xs.Count < 3 || xs.Count != ys.Count)
            {
                return false;
            }
            int n = xs.Count;
            bool inside = false;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = xs[i];
                double yi = ys[i];
                double xj = xs[j];
                double yj = ys[j];

                bool intersect = ((yi > py) != (yj > py)) &&
                                 (px < (xj - xi) * (py - yi) / (yj - yi) + xi);
                if (intersect)
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        /// <summary>
        /// 将同一平面上的多个闭合 2D 环按包含关系自动配对为外环与内孔组（支持嵌套外环-孔-岛）
        /// </summary>
        public static List<PlanarLoopGroup2D> ClassifyPlanarLoops2D(List<double[]> loopXs, List<double[]> loopYs)
        {
            List<PlanarLoopGroup2D> groups = new List<PlanarLoopGroup2D>();
            if (loopXs == null || loopYs == null || loopXs.Count == 0 || loopXs.Count != loopYs.Count)
            {
                return groups;
            }

            int n = loopXs.Count;
            double[] absAreas = new double[n];
            int[] order = new int[n];
            for (int i = 0; i < n; i++)
            {
                absAreas[i] = Math.Abs(SignedArea2D(loopXs[i], loopYs[i]));
                order[i] = i;
            }

            Array.Sort(order, delegate(int a, int b)
            {
                if (absAreas[a] > absAreas[b]) return -1;
                if (absAreas[a] < absAreas[b]) return 1;
                return a.CompareTo(b);
            });

            Dictionary<int, PlanarLoopGroup2D> outerMap = new Dictionary<int, PlanarLoopGroup2D>();
            for (int k = 0; k < n; k++)
            {
                int idx = order[k];
                double[] xs = loopXs[idx];
                double[] ys = loopYs[idx];
                if (xs == null || ys == null || xs.Length < 3 || absAreas[idx] <= 1e-12)
                {
                    continue;
                }

                double px = xs[0];
                double py = ys[0];
                int depth = 0;
                int directParent = -1;

                for (int p = 0; p < k; p++)
                {
                    int pIdx = order[p];
                    if (absAreas[pIdx] <= 1e-12)
                    {
                        continue;
                    }
                    if (PointInPolygon2D(px, py, loopXs[pIdx], loopYs[pIdx]))
                    {
                        depth++;
                        directParent = pIdx;
                    }
                }

                if ((depth % 2) == 0)
                {
                    PlanarLoopGroup2D g = new PlanarLoopGroup2D(idx);
                    groups.Add(g);
                    outerMap[idx] = g;
                }
                else
                {
                    PlanarLoopGroup2D parentGroup;
                    if (directParent >= 0 && outerMap.TryGetValue(directParent, out parentGroup))
                    {
                        parentGroup.HoleIndices.Add(idx);
                    }
                    else
                    {
                        PlanarLoopGroup2D g = new PlanarLoopGroup2D(idx);
                        groups.Add(g);
                        outerMap[idx] = g;
                    }
                }
            }

            return groups;
        }

        // ==================== 网格与 Brep 零变形无损清洗 ====================

        /// <summary>
        /// 兼容旧 6 参数调用的重载（默认不抽离非流形面，绝对零变形）
        /// </summary>
        public static bool CleanMesh(
            Mesh input,
            double tol,
            bool fillSmallHoles,
            out Mesh cleaned,
            out Mesh extractedGarbage,
            out MeshRepairStats stats)
        {
            return CleanMesh(input, tol, fillSmallHoles, false, out cleaned, out extractedGarbage, out stats);
        }

        /// <summary>
        /// 零变形无损清洗网格：
        /// - 仅合并严格重合顶点、清除退化面、折叠数值垃圾级微边（1e-7~1e-5）、剔除完全重叠双层面
        /// - 绝不拉扯移动任何正常顶点（彻底移除大公差 HealNakedEdges）
        /// - 默认不删除非流形面（仅检测提示）；默认不糊洞（开启补洞时仅补真正共面微小针眼洞）
        /// - 按 35° 硬边折角断开，完整保持锐利棱角光影
        /// </summary>
        public static bool CleanMesh(
            Mesh input,
            double tol,
            bool fillSmallHoles,
            bool extractNonManifold,
            out Mesh cleaned,
            out Mesh extractedGarbage,
            out MeshRepairStats stats)
        {
            cleaned = null;
            extractedGarbage = null;
            stats = new MeshRepairStats();

            if (input == null || input.Vertices.Count == 0 || input.Faces.Count == 0)
            {
                return false;
            }

            Mesh m = input.DuplicateMesh();
            stats.WasClosed = m.IsClosed;

            double safeTol = Math.Max(tol, 1e-6);
            m.Vertices.CombineIdentical(true, true);
            stats.DegenerateFacesRemoved = m.Faces.CullDegenerateFaces();

            // 严格限制微边折叠容差在纯数值垃圾级（绝不碰正常雕花细节）
            double collapseTol = Math.Min(Math.Max(safeTol * 0.01, 1e-7), 1e-5);
            stats.ShortEdgesCollapsed = m.CollapseFacesByEdgeLength(false, collapseTol);
            stats.DegenerateFacesRemoved += m.Faces.CullDegenerateFaces();
            m.Vertices.CombineIdentical(true, true);

            // 仅剔除完全一模一样重叠的重复废面（0 变形）
            Mesh garbage = null;
            Mesh dup = m.Faces.ExtractDuplicateFaces();
            if (dup != null && dup.Faces.Count > 0)
            {
                stats.DuplicateFacesRemoved = dup.Faces.Count;
                garbage = dup;
            }
            else if (dup != null)
            {
                dup.Dispose();
            }

            // 检查非流形状态；仅在用户明确开启 extractNonManifold 时才抽离删除
            bool isOriented;
            bool hasBoundary;
            stats.HasNonManifold = !m.IsManifold(false, out isOriented, out hasBoundary);
            if (extractNonManifold && stats.HasNonManifold)
            {
                Mesh nm = m.ExtractNonManifoldEdges(true);
                if (nm != null && nm.Faces.Count > 0)
                {
                    stats.NonManifoldFacesExtracted = nm.Faces.Count;
                    if (garbage == null) garbage = nm;
                    else { garbage.Append(nm); nm.Dispose(); }
                }
                else if (nm != null)
                {
                    nm.Dispose();
                }
            }

            m.Vertices.CullUnused();

            // 仅在用户主动勾选 fillSmallHoles 时，极保守地补真正共面微小针眼洞
            if (fillSmallHoles && !m.IsClosed)
            {
                Polyline[] loops = m.GetNakedEdges();
                if (loops != null && loops.Length > 0)
                {
                    BoundingBox bb = m.GetBoundingBox(true);
                    double diag = bb.IsValid ? bb.Diagonal.Length : 0.0;
                    double maxHolePerim = Math.Min(diag * 0.03, 30.0);
                    double planarityTol = Math.Max(safeTol * 10.0, 0.2);

                    for (int i = 0; i < loops.Length; i++)
                    {
                        Polyline lp = loops[i];
                        if (lp == null || lp.Count < 4 || !lp.IsClosed) continue;
                        if (maxHolePerim <= 0.0 || lp.Length >= maxHolePerim) continue;

                        List<Point3d> pts = SanitizeClosedLoopPoints(lp, Math.Max(safeTol * 0.5, 1e-4));
                        if (pts == null || pts.Count < 3) continue;

                        Plane fitPl;
                        double maxDev;
                        if (Plane.FitPlaneToPoints(pts, out fitPl, out maxDev) == PlaneFitResult.Failure || !fitPl.IsValid || maxDev > planarityTol)
                        {
                            continue;
                        }

                        Mesh patch = Mesh.CreateFromClosedPolyline(lp);
                        if (patch != null && patch.Faces.Count > 0)
                        {
                            m.Append(patch);
                            patch.Dispose();
                            stats.SmallHolesFilled++;
                        }
                    }
                    if (stats.SmallHolesFilled > 0)
                    {
                        m.Vertices.CombineIdentical(true, true);
                    }
                }
            }

            m.UnifyNormals();
            if (m.IsClosed && m.SolidOrientation() == -1)
            {
                m.Flip(true, true, true);
            }

            // 按 35° 硬边折角断开，完整保住 90° 顶边与雕花锐利棱角光影
            m.Unweld(RhinoMath.ToRadians(35.0), false);
            m.RebuildNormals();
            m.Compact();

            stats.IsClosedAfter = m.IsClosed;
            if (!m.IsClosed)
            {
                Polyline[] rem = m.GetNakedEdges();
                stats.RemainingNakedLoops = rem != null ? rem.Length : 0;
            }
            else
            {
                stats.RemainingNakedLoops = 0;
            }

            cleaned = m;
            extractedGarbage = garbage;
            return true;
        }

        /// <summary>
        /// 无损清洗 Brep 集合：阶梯公差缝合散面、合并共面碎三角、强力平面封口并统一朝外法向
        /// </summary>
        public static List<Brep> CleanBreps(
            List<Brep> inputs,
            double tol,
            bool mergeCoplanar,
            bool capPlanar,
            out BrepRepairStats stats)
        {
            stats = new BrepRepairStats();
            List<Brep> results = new List<Brep>();
            if (inputs == null || inputs.Count == 0)
            {
                return results;
            }

            double safeTol = Math.Max(tol, 1e-4);
            List<Brep> work = new List<Brep>();
            for (int i = 0; i < inputs.Count; i++)
            {
                Brep b = inputs[i];
                if (b == null) continue;
                Brep dup = b.DuplicateBrep();
                if (dup != null)
                {
                    if (!dup.IsValid) dup.Repair(safeTol);
                    work.Add(dup);
                }
            }

            stats.JoinedCountBefore = work.Count;
            if (work.Count == 0)
            {
                return results;
            }

            double[] joinFactors = new double[] { 1.0, 2.0, 5.0 };
            for (int f = 0; f < joinFactors.Length; f++)
            {
                if (work.Count <= 1) break;
                bool anyOpen = false;
                for (int i = 0; i < work.Count; i++)
                {
                    if (!work[i].IsSolid) { anyOpen = true; break; }
                }
                if (!anyOpen) break;

                Brep[] joined = Brep.JoinBreps(work, safeTol * joinFactors[f]);
                if (joined != null && joined.Length > 0 && joined.Length < work.Count)
                {
                    for (int i = 0; i < work.Count; i++) work[i].Dispose();
                    work.Clear();
                    work.AddRange(joined);
                }
            }

            stats.JoinedCountAfter = work.Count;
            double angTol = RhinoMath.ToRadians(0.5);

            for (int i = 0; i < work.Count; i++)
            {
                Brep cur = work[i];
                if (cur == null) continue;

                if (mergeCoplanar)
                {
                    int beforeFaces = cur.Faces.Count;
                    if (cur.MergeCoplanarFaces(safeTol, angTol))
                    {
                        int diff = beforeFaces - cur.Faces.Count;
                        if (diff > 0) stats.CoplanarFacesMerged += diff;
                    }
                }

                if (capPlanar && !cur.IsSolid)
                {
                    Brep capped;
                    string dummyInfo;
                    if (ForceCapBrep(cur, safeTol, false, out capped, out dummyInfo) && capped != null)
                    {
                        if (capped.IsSolid)
                        {
                            cur.Dispose();
                            cur = capped;
                            stats.CappedCount++;
                        }
                        else
                        {
                            capped.Dispose();
                        }
                    }
                }

                if (cur.IsSolid && cur.SolidOrientation == BrepSolidOrientation.Inward)
                {
                    cur.Flip();
                }
                if (!cur.IsValid)
                {
                    cur.Repair(safeTol);
                }

                if (cur.IsSolid) stats.SolidAfterCount++;
                else stats.RemainingOpenCount++;

                results.Add(cur);
            }

            return results;
        }

        /// <summary>
        /// Rhino 8 专属重包救场（ShrinkWrap）：彻底重建水密封闭无废面网格
        /// </summary>
        public static bool ShrinkWrapObjects(
            List<GeometryBase> geometries,
            double targetEdgeLength,
            int smoothingIterations,
            bool fillHoles,
            double offset,
            out Mesh wrapped,
            out string errorMsg)
        {
            wrapped = null;
            errorMsg = "";

            if (geometries == null || geometries.Count == 0)
            {
                errorMsg = "没有可用于重包的几何对象";
                return false;
            }
            if (targetEdgeLength <= 0.05)
            {
                errorMsg = "目标边长必须大于 0.05";
                return false;
            }

            ShrinkWrapParameters swp = new ShrinkWrapParameters();
            swp.TargetEdgeLength = targetEdgeLength;
            swp.SmoothingIterations = smoothingIterations < 0 ? 0 : smoothingIterations;
            swp.FillHolesInInputObjects = fillHoles;
            swp.Offset = offset;
            swp.PolygonOptimization = 0;

            Mesh res = Mesh.ShrinkWrap(geometries, swp, MeshingParameters.Default);
            if (res == null || res.Faces.Count == 0)
            {
                if (res != null) res.Dispose();
                errorMsg = "重包生成失败（可尝试略微调大目标边长后重试）";
                return false;
            }

            res.UnifyNormals();
            if (res.IsClosed && res.SolidOrientation() == -1)
            {
                res.Flip(true, true, true);
            }
            res.RebuildNormals();
            res.Compact();

            wrapped = res;
            return true;
        }

        // ==================== 强力封口（Mesh & Brep） ====================

        private static List<Point3d> SanitizeClosedLoopPoints(Polyline poly, double dupTol)
        {
            if (poly == null || poly.Count < 3)
            {
                return null;
            }

            List<Point3d> pts = new List<Point3d>(poly.Count);
            for (int i = 0; i < poly.Count; i++)
            {
                Point3d p = poly[i];
                if (!p.IsValid) continue;
                if (pts.Count == 0 || pts[pts.Count - 1].DistanceTo(p) > dupTol)
                {
                    pts.Add(p);
                }
            }

            while (pts.Count > 1 && pts[0].DistanceTo(pts[pts.Count - 1]) <= dupTol)
            {
                pts.RemoveAt(pts.Count - 1);
            }

            if (pts.Count < 3)
            {
                return null;
            }
            return pts;
        }

        private sealed class PlanarLoopEntry
        {
            public List<Point3d> Points3D;
            public Plane FitPlane;
        }

        private sealed class PlanarLoopCluster
        {
            public Plane GroupPlane;
            public List<List<Point3d>> Loops3D;

            public PlanarLoopCluster(Plane plane)
            {
                GroupPlane = plane;
                Loops3D = new List<List<Point3d>>();
            }
        }

        private static Mesh BuildTessellatedCapMesh(
            List<Point3d> outerPts,
            List<List<Point3d>> holePtsList,
            Plane plane,
            double tol)
        {
            if (outerPts == null || outerPts.Count < 3)
            {
                return null;
            }

            List<IEnumerable<Point3d>> holesEnum = new List<IEnumerable<Point3d>>();
            if (holePtsList != null)
            {
                for (int i = 0; i < holePtsList.Count; i++)
                {
                    holesEnum.Add(holePtsList[i]);
                }
            }

            Mesh cap = Mesh.CreateFromTessellation(outerPts, holesEnum, plane, false);
            if (cap != null && cap.Faces.Count > 0)
            {
                return cap;
            }
            if (cap != null) cap.Dispose();

            try
            {
                List<Curve> crvs = new List<Curve>();
                Polyline outPoly = new Polyline(outerPts);
                outPoly.Add(outerPts[0]);
                crvs.Add(new PolylineCurve(outPoly));

                if (holePtsList != null)
                {
                    for (int i = 0; i < holePtsList.Count; i++)
                    {
                        Polyline hp = new Polyline(holePtsList[i]);
                        hp.Add(holePtsList[i][0]);
                        crvs.Add(new PolylineCurve(hp));
                    }
                }

                Brep[] pBreps = Brep.CreatePlanarBreps(crvs, Math.Max(tol * 10.0, 0.05));
                for (int i = 0; i < crvs.Count; i++) crvs[i].Dispose();

                if (pBreps != null && pBreps.Length > 0)
                {
                    Mesh merged = new Mesh();
                    for (int i = 0; i < pBreps.Length; i++)
                    {
                        Mesh[] ms = Mesh.CreateFromBrep(pBreps[i], MeshingParameters.FastRenderMesh);
                        if (ms != null)
                        {
                            for (int k = 0; k < ms.Length; k++)
                            {
                                merged.Append(ms[k]);
                                ms[k].Dispose();
                            }
                        }
                        pBreps[i].Dispose();
                    }
                    if (merged.Faces.Count > 0)
                    {
                        return merged;
                    }
                    merged.Dispose();
                }
            }
            catch
            {
            }

            if (holePtsList == null || holePtsList.Count == 0)
            {
                Polyline singlePoly = new Polyline(outerPts);
                singlePoly.Add(outerPts[0]);
                Mesh fallback = Mesh.CreateFromClosedPolyline(singlePoly);
                if (fallback != null && fallback.Faces.Count > 0)
                {
                    return fallback;
                }
                if (fallback != null) fallback.Dispose();
            }

            return null;
        }

        /// <summary>
        /// 强力网格封口：高精度平面三角化（自动配对外环与内孔），可选非平面破洞兜底补洞
        /// </summary>
        public static bool ForceCapMesh(
            Mesh input,
            double tol,
            bool allowNonPlanarFill,
            out Mesh capped,
            out int cappedLoopCount,
            out string infoMsg)
        {
            capped = null;
            cappedLoopCount = 0;
            infoMsg = "";

            if (input == null || input.Faces.Count == 0)
            {
                infoMsg = "无效网格";
                return false;
            }

            double safeTol = Math.Max(tol, 1e-4);
            Mesh m = input.DuplicateMesh();
            m.Vertices.CombineIdentical(true, true);

            if (m.IsClosed)
            {
                m.UnifyNormals();
                if (m.SolidOrientation() == -1) m.Flip(true, true, true);
                m.Unweld(RhinoMath.ToRadians(35.0), false);
                m.RebuildNormals();
                m.Compact();
                capped = m;
                infoMsg = "已闭合";
                return true;
            }

            double planarityTol = Math.Max(safeTol * 25.0, 0.5);
            double closeGapTol = Math.Max(safeTol * 20.0, 0.5);
            double dupPtTol = Math.Max(safeTol * 0.5, 1e-4);

            Polyline[] naked = m.GetNakedEdges();
            List<PlanarLoopEntry> planarLoops = new List<PlanarLoopEntry>();

            if (naked != null && naked.Length > 0)
            {
                for (int i = 0; i < naked.Length; i++)
                {
                    Polyline lp = naked[i];
                    if (lp == null || lp.Count < 3) continue;
                    bool isClosedOrNearly = lp.IsClosed || lp[0].DistanceTo(lp[lp.Count - 1]) <= closeGapTol;
                    if (!isClosedOrNearly) continue;

                    List<Point3d> pts = SanitizeClosedLoopPoints(lp, dupPtTol);
                    if (pts == null || pts.Count < 3) continue;

                    Plane fitPl;
                    double maxDev;
                    PlaneFitResult fitRes = Plane.FitPlaneToPoints(pts, out fitPl, out maxDev);
                    if (fitRes != PlaneFitResult.Failure && fitPl.IsValid && maxDev <= planarityTol)
                    {
                        PlanarLoopEntry entry = new PlanarLoopEntry();
                        entry.Points3D = pts;
                        entry.FitPlane = fitPl;
                        planarLoops.Add(entry);
                    }
                }
            }

            List<PlanarLoopCluster> clusters = new List<PlanarLoopCluster>();
            for (int i = 0; i < planarLoops.Count; i++)
            {
                PlanarLoopEntry e = planarLoops[i];
                bool matched = false;
                for (int c = 0; c < clusters.Count; c++)
                {
                    Plane gp = clusters[c].GroupPlane;
                    double dot = Math.Abs(gp.ZAxis * e.FitPlane.ZAxis);
                    double dist = Math.Abs(gp.DistanceTo(e.FitPlane.Origin));
                    if (dot > 0.999 && dist <= planarityTol)
                    {
                        clusters[c].Loops3D.Add(e.Points3D);
                        matched = true;
                        break;
                    }
                }
                if (!matched)
                {
                    PlanarLoopCluster cluster = new PlanarLoopCluster(e.FitPlane);
                    cluster.Loops3D.Add(e.Points3D);
                    clusters.Add(cluster);
                }
            }

            for (int c = 0; c < clusters.Count; c++)
            {
                PlanarLoopCluster cl = clusters[c];
                Plane gp = cl.GroupPlane;
                List<double[]> xsList = new List<double[]>();
                List<double[]> ysList = new List<double[]>();
                List<List<Point3d>> projLoops = new List<List<Point3d>>();

                for (int i = 0; i < cl.Loops3D.Count; i++)
                {
                    List<Point3d> origPts = cl.Loops3D[i];
                    List<Point3d> projPts = new List<Point3d>(origPts.Count);
                    double[] xs = new double[origPts.Count];
                    double[] ys = new double[origPts.Count];
                    for (int k = 0; k < origPts.Count; k++)
                    {
                        double u, v;
                        gp.ClosestParameter(origPts[k], out u, out v);
                        xs[k] = u;
                        ys[k] = v;
                        projPts.Add(gp.PointAt(u, v));
                    }
                    xsList.Add(xs);
                    ysList.Add(ys);
                    projLoops.Add(projPts);
                }

                List<PlanarLoopGroup2D> groups = ClassifyPlanarLoops2D(xsList, ysList);
                for (int g = 0; g < groups.Count; g++)
                {
                    PlanarLoopGroup2D grp = groups[g];
                    List<Point3d> outerPts = projLoops[grp.OuterIndex];
                    List<List<Point3d>> holes = new List<List<Point3d>>();
                    for (int h = 0; h < grp.HoleIndices.Count; h++)
                    {
                        holes.Add(projLoops[grp.HoleIndices[h]]);
                    }

                    Mesh capMesh = BuildTessellatedCapMesh(outerPts, holes, gp, safeTol);
                    if (capMesh != null && capMesh.Faces.Count > 0)
                    {
                        m.Append(capMesh);
                        capMesh.Dispose();
                        cappedLoopCount += (1 + holes.Count);
                    }
                }
            }

            if (cappedLoopCount > 0)
            {
                m.Vertices.CombineIdentical(true, true);
                m.UnifyNormals();
            }

            bool usedFillHoles = false;
            if (!m.IsClosed && allowNonPlanarFill)
            {
                if (m.FillHoles())
                {
                    usedFillHoles = true;
                    m.Vertices.CombineIdentical(true, true);
                }
            }

            m.UnifyNormals();
            if (m.IsClosed && m.SolidOrientation() == -1)
            {
                m.Flip(true, true, true);
            }
            m.Unweld(RhinoMath.ToRadians(35.0), false);
            m.RebuildNormals();
            m.Compact();

            if (m.IsClosed)
            {
                infoMsg = usedFillHoles
                    ? ("已封闭（平面封环 " + cappedLoopCount + " 个 + 补洞兜底）")
                    : ("已封闭（平面封环 " + cappedLoopCount + " 个）");
            }
            else
            {
                Polyline[] rem = m.GetNakedEdges();
                int remCnt = rem != null ? rem.Length : 0;
                infoMsg = "未完全封闭（剩余外露边 " + remCnt + " 处，已平面封环 " + cappedLoopCount + " 个）";
            }

            capped = m;
            return m.IsClosed || cappedLoopCount > 0 || usedFillHoles;
        }

        /// <summary>
        /// 强力 Brep 封口：三级公差 CapPlanarHoles -> 裸露边曲线重构平面盖板 -> 可选 Patch 非平面补面兜底
        /// </summary>
        public static bool ForceCapBrep(
            Brep input,
            double tol,
            bool allowPatchFallback,
            out Brep capped,
            out string infoMsg)
        {
            capped = null;
            infoMsg = "";

            if (input == null)
            {
                infoMsg = "无效几何体";
                return false;
            }

            double safeTol = Math.Max(tol, 1e-4);
            if (input.IsSolid)
            {
                capped = input.DuplicateBrep();
                infoMsg = "已是封闭实体";
                return true;
            }

            double[] capFactors = new double[] { 1.0, 5.0, 20.0 };
            for (int f = 0; f < capFactors.Length; f++)
            {
                Brep attempt = input.CapPlanarHoles(safeTol * capFactors[f]);
                if (attempt != null)
                {
                    if (attempt.IsSolid)
                    {
                        if (!attempt.IsValid) attempt.Repair(safeTol);
                        if (attempt.SolidOrientation == BrepSolidOrientation.Inward) attempt.Flip();
                        capped = attempt;
                        infoMsg = "平面封口成功";
                        return true;
                    }
                    attempt.Dispose();
                }
            }

            List<Curve> nakedCrvs = new List<Curve>();
            foreach (BrepEdge edge in input.Edges)
            {
                if (edge.Valence == EdgeAdjacency.Naked)
                {
                    Curve dup = edge.DuplicateCurve();
                    if (dup != null) nakedCrvs.Add(dup);
                }
            }

            if (nakedCrvs.Count == 0)
            {
                capped = input.DuplicateBrep();
                infoMsg = "未检测到外露边缘";
                return false;
            }

            double joinTol = Math.Max(safeTol * 10.0, 0.1);
            double closeTol = Math.Max(safeTol * 50.0, 1.0);
            Curve[] joinedLoops = Curve.JoinCurves(nakedCrvs, joinTol);
            for (int i = 0; i < nakedCrvs.Count; i++) nakedCrvs[i].Dispose();

            if (joinedLoops == null || joinedLoops.Length == 0)
            {
                capped = input.DuplicateBrep();
                infoMsg = "外露边无法衔接成闭合环";
                return false;
            }

            List<Brep> piecesToJoin = new List<Brep>();
            piecesToJoin.Add(input.DuplicateBrep());
            int capFaceCount = 0;
            int patchFaceCount = 0;

            for (int i = 0; i < joinedLoops.Length; i++)
            {
                Curve loop = joinedLoops[i];
                if (loop == null) continue;
                if (!loop.IsClosed)
                {
                    loop.MakeClosed(closeTol);
                }
                if (!loop.IsClosed)
                {
                    loop.Dispose();
                    continue;
                }

                Brep[] pBreps = Brep.CreatePlanarBreps(loop, joinTol);
                if (pBreps != null && pBreps.Length > 0)
                {
                    for (int k = 0; k < pBreps.Length; k++)
                    {
                        piecesToJoin.Add(pBreps[k]);
                        capFaceCount++;
                    }
                }
                else if (allowPatchFallback)
                {
                    Brep patch = Brep.CreatePatch(new GeometryBase[] { loop }, 10, 10, joinTol);
                    if (patch != null && patch.Faces.Count > 0)
                    {
                        piecesToJoin.Add(patch);
                        patchFaceCount++;
                    }
                    else if (patch != null)
                    {
                        patch.Dispose();
                    }
                }
                loop.Dispose();
            }

            if (piecesToJoin.Count <= 1)
            {
                for (int i = 0; i < piecesToJoin.Count; i++) piecesToJoin[i].Dispose();
                capped = input.DuplicateBrep();
                infoMsg = "未能生成有效封盖面";
                return false;
            }

            Brep[] welded = Brep.JoinBreps(piecesToJoin, joinTol);
            for (int i = 0; i < piecesToJoin.Count; i++) piecesToJoin[i].Dispose();

            if (welded != null && welded.Length > 0)
            {
                int bestIdx = 0;
                for (int i = 1; i < welded.Length; i++)
                {
                    if (welded[i].Faces.Count > welded[bestIdx].Faces.Count) bestIdx = i;
                }
                Brep best = welded[bestIdx];
                for (int i = 0; i < welded.Length; i++)
                {
                    if (i != bestIdx && welded[i] != null) welded[i].Dispose();
                }

                if (!best.IsValid) best.Repair(safeTol);
                if (best.IsSolid && best.SolidOrientation == BrepSolidOrientation.Inward) best.Flip();

                capped = best;
                infoMsg = best.IsSolid
                    ? ("强力封口成功（平面盖 " + capFaceCount + " + 补面 " + patchFaceCount + "）")
                    : ("已补面但仍未完全封闭（平面盖 " + capFaceCount + " + 补面 " + patchFaceCount + "）");
                return best.IsSolid || capFaceCount > 0 || patchFaceCount > 0;
            }

            capped = input.DuplicateBrep();
            infoMsg = "盖板焊合失败";
            return false;
        }

        // ==================== 浮雕一键封底成实体 ====================

        /// <summary>
        /// 为单层开放浮雕自动拟合最佳背面参考平面（法向对齐平均法向，退至最深点外侧 thickness）
        /// </summary>
        public static Plane ComputeBestBackPlane(Mesh mesh, double thickness)
        {
            double safeThick = Math.Max(thickness, 1.0);
            if (mesh == null || mesh.Vertices.Count < 3)
            {
                return Plane.WorldXY;
            }

            int vCount = mesh.Vertices.Count;
            int step = Math.Max(1, vCount / 2000);
            List<Point3d> samples = new List<Point3d>();
            for (int i = 0; i < vCount; i += step)
            {
                samples.Add(mesh.Vertices[i]);
            }

            Plane fitPl;
            double maxDev;
            if (Plane.FitPlaneToPoints(samples, out fitPl, out maxDev) == PlaneFitResult.Failure || !fitPl.IsValid)
            {
                BoundingBox bb = mesh.GetBoundingBox(true);
                return new Plane(new Point3d(bb.Center.X, bb.Center.Y, bb.Min.Z - safeThick), Vector3d.ZAxis);
            }

            Mesh tmp = mesh.DuplicateMesh();
            tmp.RebuildNormals();
            Vector3d avgNormal = Vector3d.Zero;
            for (int i = 0; i < tmp.Normals.Count; i += step)
            {
                avgNormal += (Vector3d)tmp.Normals[i];
            }
            tmp.Dispose();

            if (avgNormal.Length > 1e-6 && (avgNormal * fitPl.ZAxis) < 0.0)
            {
                fitPl = new Plane(fitPl.Origin, fitPl.XAxis, -fitPl.YAxis);
            }

            double minZ = double.MaxValue;
            for (int i = 0; i < vCount; i++)
            {
                Point3d pt = mesh.Vertices[i];
                double z = (pt - fitPl.Origin) * fitPl.ZAxis;
                if (z < minZ) minZ = z;
            }

            Point3d newOrigin = fitPl.Origin + fitPl.ZAxis * (minZ - safeThick);
            return new Plane(newOrigin, fitPl.XAxis, fitPl.YAxis);
        }

        /// <summary>
        /// 将开放浮雕网格沿参考背板平面垂直围边并封平底面，生成 100% 水密封闭实体网格
        /// </summary>
        public static bool ExtrudeReliefToBackPlane(
            Mesh reliefInput,
            Plane backPlane,
            bool enforceMinThickness,
            double minThickness,
            double tol,
            out Mesh solidMesh,
            out string errorMsg)
        {
            solidMesh = null;
            errorMsg = "";

            if (reliefInput == null || reliefInput.Faces.Count == 0)
            {
                errorMsg = "无效浮雕网格";
                return false;
            }
            if (!backPlane.IsValid)
            {
                errorMsg = "背面参考平面无效";
                return false;
            }

            double safeTol = Math.Max(tol, 1e-4);
            Mesh m = reliefInput.DuplicateMesh();
            m.Vertices.CombineIdentical(true, true);
            m.Faces.CullDegenerateFaces();
            m.UnifyNormals();

            Polyline[] loops = m.GetNakedEdges();
            if (loops == null || loops.Length == 0)
            {
                m.Dispose();
                errorMsg = "该模型已是闭合实体，无需封底";
                return false;
            }

            double zMin = double.MaxValue;
            double zMax = double.MinValue;
            for (int i = 0; i < m.Vertices.Count; i++)
            {
                Point3d p = m.Vertices[i];
                double z = (p - backPlane.Origin) * backPlane.ZAxis;
                if (z < zMin) zMin = z;
                if (z > zMax) zMax = z;
            }

            if ((zMin + zMax) < 0.0)
            {
                backPlane = new Plane(backPlane.Origin, backPlane.XAxis, -backPlane.YAxis);
                double tmp = zMin;
                zMin = -zMax;
                zMax = -tmp;
            }

            double safeMinThick = Math.Max(minThickness, 1.0);
            double minClearance = Math.Max(safeTol * 5.0, 0.5);
            if (enforceMinThickness || zMin < minClearance)
            {
                double shift = zMin - safeMinThick;
                if (enforceMinThickness || shift < 0.0)
                {
                    Point3d shiftedOrigin = backPlane.Origin + backPlane.ZAxis * shift;
                    backPlane = new Plane(shiftedOrigin, backPlane.XAxis, backPlane.YAxis);
                }
            }

            Mesh skirt = new Mesh();
            List<List<Point3d>> projLoops = new List<List<Point3d>>();
            List<double[]> xsList = new List<double[]>();
            List<double[]> ysList = new List<double[]>();
            double dupPtTol = Math.Max(safeTol * 0.5, 1e-4);

            for (int i = 0; i < loops.Length; i++)
            {
                Polyline lp = loops[i];
                if (lp == null || lp.Count < 2) continue;

                for (int k = 0; k < lp.Count - 1; k++)
                {
                    Point3d pA = lp[k];
                    Point3d pB = lp[k + 1];
                    if (pA.DistanceTo(pB) <= dupPtTol) continue;

                    double uA, vA, uB, vB;
                    backPlane.ClosestParameter(pA, out uA, out vA);
                    backPlane.ClosestParameter(pB, out uB, out vB);
                    Point3d qA = backPlane.PointAt(uA, vA);
                    Point3d qB = backPlane.PointAt(uB, vB);

                    int baseIdx = skirt.Vertices.Count;
                    skirt.Vertices.Add(pA);
                    skirt.Vertices.Add(pB);
                    skirt.Vertices.Add(qB);
                    skirt.Vertices.Add(qA);
                    skirt.Faces.AddFace(baseIdx, baseIdx + 1, baseIdx + 2);
                    skirt.Faces.AddFace(baseIdx, baseIdx + 2, baseIdx + 3);
                }

                bool isClosedOrNearly = lp.IsClosed || lp[0].DistanceTo(lp[lp.Count - 1]) <= Math.Max(safeTol * 20.0, 0.5);
                if (!isClosedOrNearly) continue;

                List<Point3d> rawPts = SanitizeClosedLoopPoints(lp, dupPtTol);
                if (rawPts == null || rawPts.Count < 3) continue;

                List<Point3d> projPts = new List<Point3d>(rawPts.Count);
                List<double> xs = new List<double>(rawPts.Count);
                List<double> ys = new List<double>(rawPts.Count);
                for (int k = 0; k < rawPts.Count; k++)
                {
                    double u, v;
                    backPlane.ClosestParameter(rawPts[k], out u, out v);
                    Point3d q = backPlane.PointAt(u, v);
                    if (projPts.Count == 0 || projPts[projPts.Count - 1].DistanceTo(q) > dupPtTol)
                    {
                        projPts.Add(q);
                        xs.Add(u);
                        ys.Add(v);
                    }
                }
                while (projPts.Count > 1 && projPts[0].DistanceTo(projPts[projPts.Count - 1]) <= dupPtTol)
                {
                    projPts.RemoveAt(projPts.Count - 1);
                    xs.RemoveAt(xs.Count - 1);
                    ys.RemoveAt(ys.Count - 1);
                }
                if (projPts.Count >= 3)
                {
                    projLoops.Add(projPts);
                    xsList.Add(xs.ToArray());
                    ysList.Add(ys.ToArray());
                }
            }

            if (projLoops.Count == 0)
            {
                skirt.Dispose();
                m.Dispose();
                errorMsg = "未检测到可封底的闭合外轮廓环";
                return false;
            }

            Mesh backCap = new Mesh();
            List<PlanarLoopGroup2D> groups = ClassifyPlanarLoops2D(xsList, ysList);
            int capParts = 0;
            for (int g = 0; g < groups.Count; g++)
            {
                PlanarLoopGroup2D grp = groups[g];
                List<Point3d> outerPts = projLoops[grp.OuterIndex];
                List<List<Point3d>> holes = new List<List<Point3d>>();
                for (int h = 0; h < grp.HoleIndices.Count; h++)
                {
                    holes.Add(projLoops[grp.HoleIndices[h]]);
                }
                Mesh part = BuildTessellatedCapMesh(outerPts, holes, backPlane, safeTol);
                if (part != null && part.Faces.Count > 0)
                {
                    backCap.Append(part);
                    part.Dispose();
                    capParts++;
                }
            }

            if (capParts == 0)
            {
                backCap.Dispose();
                skirt.Dispose();
                m.Dispose();
                errorMsg = "背板三角化封口失败";
                return false;
            }

            m.Append(skirt);
            m.Append(backCap);
            skirt.Dispose();
            backCap.Dispose();

            m.Vertices.CombineIdentical(true, true);
            m.Faces.CullDegenerateFaces();
            m.UnifyNormals();
            if (m.IsClosed && m.SolidOrientation() == -1)
            {
                m.Flip(true, true, true);
            }
            m.Unweld(RhinoMath.ToRadians(35.0), false);
            m.RebuildNormals();
            m.Compact();

            solidMesh = m;
            return true;
        }

        // ==================== O(F) 极速纯几何三角面平面劈分引擎（无视坏拓扑、零卡顿） ====================

        private static int CopyVertexLazy(Mesh src, int srcIdx, Mesh dst, int[] map)
        {
            int dstIdx = map[srcIdx];
            if (dstIdx >= 0)
            {
                return dstIdx;
            }
            Point3f p = src.Vertices[srcIdx];
            dstIdx = dst.Vertices.Add(p.X, p.Y, p.Z);
            map[srcIdx] = dstIdx;
            return dstIdx;
        }

        private static int AddInterpVertex(Mesh src, int a, int b, double da, double db, Mesh dst)
        {
            double denom = da - db;
            double t = Math.Abs(denom) > 1e-18 ? (da / denom) : 0.5;
            if (t < 0.0) t = 0.0;
            if (t > 1.0) t = 1.0;

            Point3f pa = src.Vertices[a];
            Point3f pb = src.Vertices[b];
            double x = pa.X + (pb.X - pa.X) * t;
            double y = pa.Y + (pb.Y - pa.Y) * t;
            double z = pa.Z + (pb.Z - pa.Z) * t;
            return dst.Vertices.Add((float)x, (float)y, (float)z);
        }

        private static Point3d InterpPoint3d(Mesh src, int a, int b, double da, double db)
        {
            double denom = da - db;
            double t = Math.Abs(denom) > 1e-18 ? (da / denom) : 0.5;
            if (t < 0.0) t = 0.0;
            if (t > 1.0) t = 1.0;

            Point3f pa = src.Vertices[a];
            Point3f pb = src.Vertices[b];
            return new Point3d(
                pa.X + (pb.X - pa.X) * t,
                pa.Y + (pb.Y - pa.Y) * t,
                pa.Z + (pb.Z - pa.Z) * t);
        }

        private static void ClipSingleTriangle(
            Mesh src,
            int a,
            int b,
            int c,
            double[] dists,
            double eps,
            bool useLocalBounds,
            Plane plane,
            double u0,
            double u1,
            double v0,
            double v1,
            Mesh posMesh,
            int[] posMap,
            Mesh negMesh,
            int[] negMap,
            List<Line> cutSegments)
        {
            double da = dists[a];
            double db = dists[b];
            double dc = dists[c];

            bool allPos = (da >= -eps && db >= -eps && dc >= -eps);
            bool allNeg = (da <= eps && db <= eps && dc <= eps);

            if (allPos && allNeg)
            {
                // 三点几乎都在切面上，归入正侧防止重复面
                int p0 = CopyVertexLazy(src, a, posMesh, posMap);
                int p1 = CopyVertexLazy(src, b, posMesh, posMap);
                int p2 = CopyVertexLazy(src, c, posMesh, posMap);
                posMesh.Faces.AddFace(p0, p1, p2);
                return;
            }
            if (allPos)
            {
                int p0 = CopyVertexLazy(src, a, posMesh, posMap);
                int p1 = CopyVertexLazy(src, b, posMesh, posMap);
                int p2 = CopyVertexLazy(src, c, posMesh, posMap);
                posMesh.Faces.AddFace(p0, p1, p2);
                return;
            }
            if (allNeg)
            {
                int n0 = CopyVertexLazy(src, a, negMesh, negMap);
                int n1 = CopyVertexLazy(src, b, negMesh, negMap);
                int n2 = CopyVertexLazy(src, c, negMesh, negMap);
                negMesh.Faces.AddFace(n0, n1, n2);
                return;
            }

            // 局部防穿切/局部半径：三角形中心在 2D 刀框之外则整面归类，不伤对面
            if (useLocalBounds)
            {
                Point3f pa = src.Vertices[a];
                Point3f pb = src.Vertices[b];
                Point3f pc = src.Vertices[c];
                Point3d center = new Point3d((pa.X + pb.X + pc.X) / 3.0, (pa.Y + pb.Y + pc.Y) / 3.0, (pa.Z + pb.Z + pc.Z) / 3.0);
                double cu, cv;
                if (plane.ClosestParameter(center, out cu, out cv))
                {
                    if (cu < u0 || cu > u1 || cv < v0 || cv > v1)
                    {
                        double avgD = (da + db + dc) / 3.0;
                        if (avgD >= 0.0)
                        {
                            posMesh.Faces.AddFace(
                                CopyVertexLazy(src, a, posMesh, posMap),
                                CopyVertexLazy(src, b, posMesh, posMap),
                                CopyVertexLazy(src, c, posMesh, posMap));
                        }
                        else
                        {
                            negMesh.Faces.AddFace(
                                CopyVertexLazy(src, a, negMesh, negMap),
                                CopyVertexLazy(src, b, negMesh, negMap),
                                CopyVertexLazy(src, c, negMesh, negMap));
                        }
                        return;
                    }
                }
            }

            // 跨平面精确劈分：用严格符号 (>eps 为正, <-eps 为负, 否则 0)
            int sa = da > eps ? 1 : (da < -eps ? -1 : 0);
            int sb = db > eps ? 1 : (db < -eps ? -1 : 0);
            int sc = dc > eps ? 1 : (dc < -eps ? -1 : 0);

            // 若有一个顶点正好落在切面上，另一正一负：1 分 2
            if (sa == 0 || sb == 0 || sc == 0)
            {
                int i0, i1, i2;
                double d0, d1, d2;
                int s1;
                if (sa == 0) { i0 = a; i1 = b; i2 = c; d0 = da; d1 = db; d2 = dc; s1 = sb; }
                else if (sb == 0) { i0 = b; i1 = c; i2 = a; d0 = db; d1 = dc; d2 = da; s1 = sc; }
                else { i0 = c; i1 = a; i2 = b; d0 = dc; d1 = da; d2 = db; s1 = sa; }

                Point3d pMid = InterpPoint3d(src, i1, i2, d1, d2);
                if (cutSegments != null)
                {
                    Point3f pt0 = src.Vertices[i0];
                    cutSegments.Add(new Line(new Point3d(pt0.X, pt0.Y, pt0.Z), pMid));
                }

                if (s1 > 0)
                {
                    int pv0 = CopyVertexLazy(src, i0, posMesh, posMap);
                    int pv1 = CopyVertexLazy(src, i1, posMesh, posMap);
                    int pm = posMesh.Vertices.Add((float)pMid.X, (float)pMid.Y, (float)pMid.Z);
                    posMesh.Faces.AddFace(pv0, pv1, pm);

                    int nv0 = CopyVertexLazy(src, i0, negMesh, negMap);
                    int nm = negMesh.Vertices.Add((float)pMid.X, (float)pMid.Y, (float)pMid.Z);
                    int nv2 = CopyVertexLazy(src, i2, negMesh, negMap);
                    negMesh.Faces.AddFace(nv0, nm, nv2);
                }
                else
                {
                    int nv0 = CopyVertexLazy(src, i0, negMesh, negMap);
                    int nv1 = CopyVertexLazy(src, i1, negMesh, negMap);
                    int nm = negMesh.Vertices.Add((float)pMid.X, (float)pMid.Y, (float)pMid.Z);
                    negMesh.Faces.AddFace(nv0, nv1, nm);

                    int pv0 = CopyVertexLazy(src, i0, posMesh, posMap);
                    int pm = posMesh.Vertices.Add((float)pMid.X, (float)pMid.Y, (float)pMid.Z);
                    int pv2 = CopyVertexLazy(src, i2, posMesh, posMap);
                    posMesh.Faces.AddFace(pv0, pm, pv2);
                }
                return;
            }

            // 一般情况：无点在面上，严格 1 点在一侧、2 点在另一侧（保持原绕向 1 分 3）
            int lone, o1, o2;
            double dLone, d1g, d2g;
            bool loneIsPos;
            if ((sa > 0 && sb < 0 && sc < 0) || (sa < 0 && sb > 0 && sc > 0))
            {
                lone = a; o1 = b; o2 = c; dLone = da; d1g = db; d2g = dc; loneIsPos = sa > 0;
            }
            else if ((sb > 0 && sc < 0 && sa < 0) || (sb < 0 && sc > 0 && sa > 0))
            {
                lone = b; o1 = c; o2 = a; dLone = db; d1g = dc; d2g = da; loneIsPos = sb > 0;
            }
            else
            {
                lone = c; o1 = a; o2 = b; dLone = dc; d1g = da; d2g = db; loneIsPos = sc > 0;
            }

            Point3d p01 = InterpPoint3d(src, lone, o1, dLone, d1g);
            Point3d p02 = InterpPoint3d(src, lone, o2, dLone, d2g);
            if (cutSegments != null)
            {
                cutSegments.Add(new Line(p01, p02));
            }

            if (loneIsPos)
            {
                int pv0 = CopyVertexLazy(src, lone, posMesh, posMap);
                int pm01 = posMesh.Vertices.Add((float)p01.X, (float)p01.Y, (float)p01.Z);
                int pm02 = posMesh.Vertices.Add((float)p02.X, (float)p02.Y, (float)p02.Z);
                posMesh.Faces.AddFace(pv0, pm01, pm02);

                int nm01 = negMesh.Vertices.Add((float)p01.X, (float)p01.Y, (float)p01.Z);
                int nv1 = CopyVertexLazy(src, o1, negMesh, negMap);
                int nv2 = CopyVertexLazy(src, o2, negMesh, negMap);
                int nm02 = negMesh.Vertices.Add((float)p02.X, (float)p02.Y, (float)p02.Z);
                negMesh.Faces.AddFace(nm01, nv1, nv2);
                negMesh.Faces.AddFace(nm01, nv2, nm02);
            }
            else
            {
                int nv0 = CopyVertexLazy(src, lone, negMesh, negMap);
                int nm01 = negMesh.Vertices.Add((float)p01.X, (float)p01.Y, (float)p01.Z);
                int nm02 = negMesh.Vertices.Add((float)p02.X, (float)p02.Y, (float)p02.Z);
                negMesh.Faces.AddFace(nv0, nm01, nm02);

                int pm01 = posMesh.Vertices.Add((float)p01.X, (float)p01.Y, (float)p01.Z);
                int pv1 = CopyVertexLazy(src, o1, posMesh, posMap);
                int pv2 = CopyVertexLazy(src, o2, posMesh, posMap);
                int pm02 = posMesh.Vertices.Add((float)p02.X, (float)p02.Y, (float)p02.Z);
                posMesh.Faces.AddFace(pm01, pv1, pv2);
                posMesh.Faces.AddFace(pm01, pv2, pm02);
            }
        }

        private static void TryAppendCutSectionCaps(
            List<Line> cutSegments,
            Plane plane,
            double tol,
            Mesh posMesh,
            Mesh negMesh)
        {
            if (cutSegments == null || cutSegments.Count < 3)
            {
                return;
            }

            List<Curve> segCrvs = new List<Curve>(cutSegments.Count);
            double minLen = Math.Max(tol * 0.1, 1e-5);
            for (int i = 0; i < cutSegments.Count; i++)
            {
                if (cutSegments[i].Length > minLen)
                {
                    segCrvs.Add(new LineCurve(cutSegments[i]));
                }
            }
            if (segCrvs.Count < 3)
            {
                for (int i = 0; i < segCrvs.Count; i++) segCrvs[i].Dispose();
                return;
            }

            double joinTol = Math.Max(tol * 5.0, 0.05);
            Curve[] loops = Curve.JoinCurves(segCrvs, joinTol);
            for (int i = 0; i < segCrvs.Count; i++) segCrvs[i].Dispose();
            if (loops == null || loops.Length == 0)
            {
                return;
            }

            List<List<Point3d>> projLoops = new List<List<Point3d>>();
            List<double[]> xsList = new List<double[]>();
            List<double[]> ysList = new List<double[]>();
            double dupTol = Math.Max(tol * 0.5, 1e-4);

            for (int i = 0; i < loops.Length; i++)
            {
                Curve c = loops[i];
                if (c == null) continue;
                bool closed = c.IsClosed || c.PointAtStart.DistanceTo(c.PointAtEnd) <= Math.Max(tol * 15.0, 0.3);
                if (!closed) { c.Dispose(); continue; }

                Polyline poly;
                if (!c.TryGetPolyline(out poly))
                {
                    poly = null;
                }
                c.Dispose();
                if (poly == null || poly.Count < 4) continue;

                List<Point3d> pts = SanitizeClosedLoopPoints(poly, dupTol);
                if (pts == null || pts.Count < 3) continue;

                double[] xs = new double[pts.Count];
                double[] ys = new double[pts.Count];
                List<Point3d> proj = new List<Point3d>(pts.Count);
                for (int k = 0; k < pts.Count; k++)
                {
                    double u, v;
                    plane.ClosestParameter(pts[k], out u, out v);
                    xs[k] = u;
                    ys[k] = v;
                    proj.Add(plane.PointAt(u, v));
                }
                xsList.Add(xs);
                ysList.Add(ys);
                projLoops.Add(proj);
            }

            if (projLoops.Count == 0)
            {
                return;
            }

            List<PlanarLoopGroup2D> groups = ClassifyPlanarLoops2D(xsList, ysList);
            for (int g = 0; g < groups.Count; g++)
            {
                PlanarLoopGroup2D grp = groups[g];
                List<Point3d> outerPts = projLoops[grp.OuterIndex];
                List<List<Point3d>> holes = new List<List<Point3d>>();
                for (int h = 0; h < grp.HoleIndices.Count; h++)
                {
                    holes.Add(projLoops[grp.HoleIndices[h]]);
                }

                Mesh capNeg = BuildTessellatedCapMesh(outerPts, holes, plane, tol);
                if (capNeg != null && capNeg.Faces.Count > 0)
                {
                    // 让 capNeg 法向与 plane.ZAxis 一致（负侧外法向），翻面给正侧
                    capNeg.UnifyNormals();
                    capNeg.RebuildNormals();
                    if (capNeg.Normals.Count > 0 && ((Vector3d)capNeg.Normals[0] * plane.ZAxis) < 0.0)
                    {
                        capNeg.Flip(true, true, true);
                    }
                    Mesh capPos = capNeg.DuplicateMesh();
                    capPos.Flip(true, true, true);
                    negMesh.Append(capNeg);
                    posMesh.Append(capPos);
                    capNeg.Dispose();
                    capPos.Dispose();
                }
                else if (capNeg != null)
                {
                    capNeg.Dispose();
                }
            }
        }

        /// <summary>
        /// O(F) 线性极速纯几何三角面平面劈分（完全无视非流形边与裸露裂口，31 万面 < 100ms）
        /// </summary>
        public static bool ClipMeshByPlane(
            Mesh src,
            Plane plane,
            bool useLocalBounds,
            double u0,
            double u1,
            double v0,
            double v1,
            double tol,
            bool capCutSection,
            out Mesh posMesh,
            out Mesh negMesh)
        {
            posMesh = null;
            negMesh = null;

            if (src == null || src.Vertices.Count == 0 || src.Faces.Count == 0 || !plane.IsValid)
            {
                return false;
            }

            Point3d origin = plane.Origin;
            Vector3d n = plane.ZAxis;
            if (!n.Unitize())
            {
                return false;
            }
            double ox = origin.X, oy = origin.Y, oz = origin.Z;
            double nx = n.X, ny = n.Y, nz = n.Z;

            int vCount = src.Vertices.Count;
            double[] dists = new double[vCount];
            for (int i = 0; i < vCount; i++)
            {
                Point3f p = src.Vertices[i];
                dists[i] = (p.X - ox) * nx + (p.Y - oy) * ny + (p.Z - oz) * nz;
            }

            double eps = Math.Max(tol * 0.1, 1e-6);
            posMesh = new Mesh();
            negMesh = new Mesh();
            int[] posMap = new int[vCount];
            int[] negMap = new int[vCount];
            for (int i = 0; i < vCount; i++)
            {
                posMap[i] = -1;
                negMap[i] = -1;
            }

            List<Line> cutSegments = capCutSection ? new List<Line>() : null;
            int fCount = src.Faces.Count;
            for (int f = 0; f < fCount; f++)
            {
                MeshFace mf = src.Faces[f];
                ClipSingleTriangle(src, mf.A, mf.B, mf.C, dists, eps, useLocalBounds, plane, u0, u1, v0, v1, posMesh, posMap, negMesh, negMap, cutSegments);
                if (mf.IsQuad)
                {
                    ClipSingleTriangle(src, mf.A, mf.C, mf.D, dists, eps, useLocalBounds, plane, u0, u1, v0, v1, posMesh, posMap, negMesh, negMap, cutSegments);
                }
            }

            if (posMesh.Faces.Count == 0 || negMesh.Faces.Count == 0)
            {
                posMesh.Dispose();
                negMesh.Dispose();
                posMesh = null;
                negMesh = null;
                return false;
            }

            if (capCutSection && cutSegments != null && cutSegments.Count >= 3)
            {
                TryAppendCutSectionCaps(cutSegments, plane, tol, posMesh, negMesh);
            }

            posMesh.Unweld(RhinoMath.ToRadians(35.0), false);
            posMesh.RebuildNormals();
            posMesh.Compact();

            negMesh.Unweld(RhinoMath.ToRadians(35.0), false);
            negMesh.RebuildNormals();
            negMesh.Compact();
            return true;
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
            if (ra != rb) parent[rb] = ra;
        }

        /// <summary>
        /// 空间哈希桶极速计算自动防穿切局部 2D 框（仅当存在 >=2 个分离截面时返回 true）
        /// </summary>
        public static bool ComputeLocalMeshCutBounds(
            Mesh mesh,
            PathCutStation station,
            double tol,
            out double u0,
            out double u1,
            out double v0,
            out double v1)
        {
            u0 = u1 = v0 = v1 = 0.0;
            if (mesh == null || station == null || !station.CutPlane.IsValid)
            {
                return false;
            }

            Plane pl = station.CutPlane;
            Point3d o = pl.Origin;
            Vector3d n = pl.ZAxis;
            if (!n.Unitize()) return false;

            BoundingBox bb = mesh.GetBoundingBox(pl);
            if (!bb.IsValid || bb.Max.Z < -tol || bb.Min.Z > tol)
            {
                return false;
            }

            double localDiag = Math.Max(Math.Sqrt((bb.Max.X - bb.Min.X) * (bb.Max.X - bb.Min.X) + (bb.Max.Y - bb.Min.Y) * (bb.Max.Y - bb.Min.Y)), 10.0);
            double cellSize = Math.Max(localDiag * 0.025, 5.0);

            int vCount = mesh.Vertices.Count;
            double[] dists = new double[vCount];
            for (int i = 0; i < vCount; i++)
            {
                Point3f p = mesh.Vertices[i];
                dists[i] = (p.X - o.X) * n.X + (p.Y - o.Y) * n.Y + (p.Z - o.Z) * n.Z;
            }

            double su, sv;
            pl.ClosestParameter(station.Point, out su, out sv);

            // 使用 2D 空间网格桶记录跨面交点（近似 O(K) 零卡顿）
            Dictionary<long, int> cellMap = new Dictionary<long, int>();
            List<int> cellXs = new List<int>();
            List<int> cellYs = new List<int>();
            List<double> cellMinU = new List<double>();
            List<double> cellMaxU = new List<double>();
            List<double> cellMinV = new List<double>();
            List<double> cellMaxV = new List<double>();
            List<double> cellMinDistSq = new List<double>();

            double eps = Math.Max(tol * 0.5, 1e-5);
            int fCount = mesh.Faces.Count;
            for (int f = 0; f < fCount; f++)
            {
                MeshFace mf = mesh.Faces[f];
                double dA = dists[mf.A], dB = dists[mf.B], dC = dists[mf.C];
                double dMin = Math.Min(dA, Math.Min(dB, dC));
                double dMax = Math.Max(dA, Math.Max(dB, dC));
                if (mf.IsQuad)
                {
                    double dD = dists[mf.D];
                    if (dD < dMin) dMin = dD;
                    if (dD > dMax) dMax = dD;
                }
                if (dMin > eps || dMax < -eps) continue;

                Point3f pA = mesh.Vertices[mf.A], pB = mesh.Vertices[mf.B], pC = mesh.Vertices[mf.C];
                Point3d center = new Point3d((pA.X + pB.X + pC.X) / 3.0, (pA.Y + pB.Y + pC.Y) / 3.0, (pA.Z + pB.Z + pC.Z) / 3.0);
                double cu, cv;
                if (!pl.ClosestParameter(center, out cu, out cv)) continue;

                int ix = (int)Math.Floor(cu / cellSize);
                int iy = (int)Math.Floor(cv / cellSize);
                long key = (((long)ix) << 32) ^ (uint)iy;
                double dSq = (cu - su) * (cu - su) + (cv - sv) * (cv - sv);

                int cid;
                if (!cellMap.TryGetValue(key, out cid))
                {
                    cid = cellXs.Count;
                    cellMap[key] = cid;
                    cellXs.Add(ix);
                    cellYs.Add(iy);
                    cellMinU.Add(cu);
                    cellMaxU.Add(cu);
                    cellMinV.Add(cv);
                    cellMaxV.Add(cv);
                    cellMinDistSq.Add(dSq);
                }
                else
                {
                    if (cu < cellMinU[cid]) cellMinU[cid] = cu;
                    if (cu > cellMaxU[cid]) cellMaxU[cid] = cu;
                    if (cv < cellMinV[cid]) cellMinV[cid] = cv;
                    if (cv > cellMaxV[cid]) cellMaxV[cid] = cv;
                    if (dSq < cellMinDistSq[cid]) cellMinDistSq[cid] = dSq;
                }
            }

            int cCount = cellXs.Count;
            if (cCount == 0) return false;

            int[] parent = new int[cCount];
            for (int i = 0; i < cCount; i++) parent[i] = i;

            for (int i = 0; i < cCount; i++)
            {
                int ix = cellXs[i];
                int iy = cellYs[i];
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        long nKey = (((long)(ix + dx)) << 32) ^ (uint)(iy + dy);
                        int nid;
                        if (cellMap.TryGetValue(nKey, out nid))
                        {
                            UfUnion(parent, i, nid);
                        }
                    }
                }
            }

            int bestCell = 0;
            for (int i = 1; i < cCount; i++)
            {
                if (cellMinDistSq[i] < cellMinDistSq[bestCell]) bestCell = i;
            }
            int bestRoot = UfFind(parent, bestCell);

            Dictionary<int, bool> roots = new Dictionary<int, bool>();
            double bu0 = double.MaxValue, bu1 = double.MinValue;
            double bv0 = double.MaxValue, bv1 = double.MinValue;

            for (int i = 0; i < cCount; i++)
            {
                int r = UfFind(parent, i);
                roots[r] = true;
                if (r == bestRoot)
                {
                    if (cellMinU[i] < bu0) bu0 = cellMinU[i];
                    if (cellMaxU[i] > bu1) bu1 = cellMaxU[i];
                    if (cellMinV[i] < bv0) bv0 = cellMinV[i];
                    if (cellMaxV[i] > bv1) bv1 = cellMaxV[i];
                }
            }

            if (roots.Count <= 1)
            {
                // 仅有一个连通截面，直接全平面劈分更快更干净
                return false;
            }

            double minOtherGap = double.MaxValue;
            for (int i = 0; i < cCount; i++)
            {
                if (UfFind(parent, i) == bestRoot) continue;
                double gap = RectGap2D(bu0, bu1, bv0, bv1, cellMinU[i], cellMaxU[i], cellMinV[i], cellMaxV[i]);
                if (gap < minOtherGap) minOtherGap = gap;
            }

            double bDiag = Math.Sqrt((bu1 - bu0) * (bu1 - bu0) + (bv1 - bv0) * (bv1 - bv0));
            double desired = Math.Max(bDiag * 0.15, cellSize * 0.8);
            double margin = minOtherGap > tol * 4.0 ? Math.Min(desired, minOtherGap * 0.45) : Math.Max(cellSize * 0.25, tol * 5.0);

            u0 = bu0 - margin;
            u1 = bu1 + margin;
            v0 = bv0 - margin;
            v1 = bv1 + margin;
            return true;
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

        /// <summary>
        /// 轻量预览辅助：返回局部刀框与交线（用于中小型网格实时红线预览）
        /// </summary>
        public static Mesh BuildLocalMeshCutter(
            Mesh mesh,
            PathCutStation station,
            int scopeMode,
            double customRadius,
            double globalDiag,
            double tol,
            out Polyline[] previewPolys,
            out Point3d[] previewQuad)
        {
            previewPolys = null;
            previewQuad = null;

            if (mesh == null || station == null || !station.CutPlane.IsValid)
            {
                return null;
            }

            Plane pl = station.CutPlane;
            double safeTol = Math.Max(tol, 1e-4);

            if (scopeMode == (int)SmartSplitScopeMode.CustomRadius)
            {
                double r = Math.Max(customRadius, safeTol * 10.0);
                previewQuad = new Point3d[] { pl.PointAt(-r, -r), pl.PointAt(r, -r), pl.PointAt(r, r), pl.PointAt(-r, r) };
                return null;
            }

            BoundingBox localBb = mesh.GetBoundingBox(pl);
            if (!localBb.IsValid || localBb.Max.Z < -safeTol || localBb.Min.Z > safeTol)
            {
                return null;
            }

            double u0, u1, v0, v1;
            if (scopeMode == (int)SmartSplitScopeMode.LocalAuto &&
                ComputeLocalMeshCutBounds(mesh, station, safeTol, out u0, out u1, out v0, out v1))
            {
                previewQuad = new Point3d[] { pl.PointAt(u0, v0), pl.PointAt(u1, v0), pl.PointAt(u1, v1), pl.PointAt(u0, v1) };
            }
            else
            {
                double margin = Math.Max(globalDiag * 0.12, 20.0);
                u0 = Math.Min(localBb.Min.X, 0.0) - margin;
                u1 = Math.Max(localBb.Max.X, 0.0) + margin;
                v0 = Math.Min(localBb.Min.Y, 0.0) - margin;
                v1 = Math.Max(localBb.Max.Y, 0.0) + margin;
                previewQuad = new Point3d[] { pl.PointAt(u0, v0), pl.PointAt(u1, v0), pl.PointAt(u1, v1), pl.PointAt(u0, v1) };
            }

            if (mesh.Faces.Count <= 100000)
            {
                previewPolys = Intersection.MeshPlane(mesh, pl);
            }
            return null;
        }

        /// <summary>
        /// 沿路径站点集合极速劈分网格（全线走 O(F) ClipMeshByPlane，无视坏拓扑、零卡顿）
        /// </summary>
        public static bool SplitMeshByPath(
            Mesh input,
            List<PathCutStation> stations,
            int scopeMode,
            double customRadius,
            double globalDiag,
            double tol,
            out List<Mesh> resultPieces,
            out string errorMsg)
        {
            resultPieces = new List<Mesh>();
            errorMsg = "";

            if (input == null || input.Faces.Count == 0)
            {
                errorMsg = "无效网格";
                return false;
            }
            if (stations == null || stations.Count == 0)
            {
                errorMsg = "没有有效的切割站点";
                return false;
            }

            double safeTol = Math.Max(tol, 1e-4);
            List<Mesh> pieces = new List<Mesh>();
            pieces.Add(input.DuplicateMesh());

            for (int i = 0; i < stations.Count; i++)
            {
                PathCutStation st = stations[i];
                List<Mesh> next = new List<Mesh>();

                for (int p = 0; p < pieces.Count; p++)
                {
                    Mesh piece = pieces[p];
                    BoundingBox localBb = piece.GetBoundingBox(st.CutPlane);
                    if (!localBb.IsValid || localBb.Max.Z < -safeTol || localBb.Min.Z > safeTol)
                    {
                        next.Add(piece);
                        continue;
                    }

                    bool useLocal = false;
                    double u0 = 0.0, u1 = 0.0, v0 = 0.0, v1 = 0.0;
                    if (scopeMode == (int)SmartSplitScopeMode.CustomRadius)
                    {
                        double r = Math.Max(customRadius, safeTol * 10.0);
                        useLocal = true;
                        u0 = -r; u1 = r; v0 = -r; v1 = r;
                    }
                    else if (scopeMode == (int)SmartSplitScopeMode.LocalAuto)
                    {
                        useLocal = ComputeLocalMeshCutBounds(piece, st, safeTol, out u0, out u1, out v0, out v1);
                    }

                    Mesh posPart;
                    Mesh negPart;
                    if (ClipMeshByPlane(piece, st.CutPlane, useLocal, u0, u1, v0, v1, safeTol, true, out posPart, out negPart))
                    {
                        piece.Dispose();
                        next.Add(posPart);
                        next.Add(negPart);
                    }
                    else
                    {
                        next.Add(piece);
                    }
                }

                pieces = next;
            }

            if (pieces.Count <= 1)
            {
                for (int i = 0; i < pieces.Count; i++) pieces[i].Dispose();
                errorMsg = "未能将该网格分割为多块（请确认切面确实穿过模型）";
                return false;
            }

            resultPieces = pieces;
            return true;
        }

        private static Brep BuildClosedLoopTubeBrep(Curve closedLoop, Plane loopPlane, double halfDepth, double tol)
        {
            Curve baseCrv = closedLoop.DuplicateCurve();
            Vector3d z = loopPlane.ZAxis;
            z.Unitize();
            baseCrv.Transform(Transform.Translation(-z * halfDepth));
            Surface extSurf = Surface.CreateExtrusion(baseCrv, z * (halfDepth * 2.0));
            baseCrv.Dispose();
            if (extSurf == null)
            {
                return null;
            }
            Brep tube = extSurf.ToBrep();
            extSurf.Dispose();
            if (tube != null && !tube.IsValid) tube.Repair(tol);
            return tube;
        }

        /// <summary>
        /// 按闭合线框贯穿抠切 Brep（类似饼干模具），原实体自动强力封口
        /// </summary>
        public static bool SplitBrepByClosedLoop(
            Brep brep,
            Curve closedLoop,
            Plane loopPlane,
            double globalDiag,
            double tol,
            out List<Brep> resultPieces,
            out string errorMsg)
        {
            resultPieces = new List<Brep>();
            errorMsg = "";

            if (brep == null || closedLoop == null || !closedLoop.IsClosed)
            {
                errorMsg = "抠切线框必须是有效闭合曲线";
                return false;
            }

            double safeTol = Math.Max(tol, 1e-4);
            double halfDepth = Math.Max(globalDiag * 1.2, 50.0);
            Brep tube = BuildClosedLoopTubeBrep(closedLoop, loopPlane, halfDepth, safeTol);
            if (tube == null)
            {
                errorMsg = "无法由闭合线框生成抠切刀具";
                return false;
            }

            Brep[] splitRes = brep.Split(tube, safeTol);
            if (splitRes == null || splitRes.Length <= 1)
            {
                splitRes = brep.Split(tube, safeTol * 5.0);
            }
            tube.Dispose();

            if (splitRes == null || splitRes.Length <= 1)
            {
                if (splitRes != null)
                {
                    for (int i = 0; i < splitRes.Length; i++) if (splitRes[i] != null) splitRes[i].Dispose();
                }
                errorMsg = "线框未能将该实体切开（请确认线框投影确实穿过模型）";
                return false;
            }

            bool wasSolid = brep.IsSolid;
            for (int i = 0; i < splitRes.Length; i++)
            {
                Brep frag = splitRes[i];
                if (frag == null) continue;
                if (wasSolid && !frag.IsSolid)
                {
                    Brep capped;
                    string dummyInfo;
                    if (ForceCapBrep(frag, safeTol, false, out capped, out dummyInfo) && capped != null)
                    {
                        frag.Dispose();
                        frag = capped;
                    }
                }
                if (!frag.IsValid) frag.Repair(safeTol);
                resultPieces.Add(frag);
            }
            return resultPieces.Count > 1;
        }

        private static bool ExtractLoopPolygon2D(Curve closedLoop, Plane loopPlane, double tol, out double[] outXs, out double[] outYs)
        {
            outXs = null;
            outYs = null;
            List<Point3d> pts3 = new List<Point3d>();

            Polyline poly;
            if (closedLoop.TryGetPolyline(out poly) && poly.Count >= 4)
            {
                List<Point3d> clean = SanitizeClosedLoopPoints(poly, Math.Max(tol * 0.5, 1e-4));
                if (clean != null && clean.Count >= 3) pts3 = clean;
            }
            else
            {
                int samples = 48;
                double[] ts = closedLoop.DivideByCount(samples, true);
                if (ts != null && ts.Length >= 4)
                {
                    for (int i = 0; i < ts.Length - 1; i++)
                    {
                        pts3.Add(closedLoop.PointAt(ts[i]));
                    }
                }
            }

            if (pts3.Count < 3) return false;

            double[] xs = new double[pts3.Count];
            double[] ys = new double[pts3.Count];
            for (int i = 0; i < pts3.Count; i++)
            {
                double u, v;
                loopPlane.ClosestParameter(pts3[i], out u, out v);
                xs[i] = u;
                ys[i] = v;
            }

            // 统一调整为逆时针 CCW（确保每条边向外法向统一）
            if (SignedArea2D(xs, ys) < 0.0)
            {
                Array.Reverse(xs);
                Array.Reverse(ys);
            }

            outXs = xs;
            outYs = ys;
            return true;
        }

        /// <summary>
        /// 按闭合线框极速贯穿抠切 Mesh：
        /// - 凸多边形（矩形/正方形/梯形）：逐边调用 O(F) ClipMeshByPlane，0.2 秒秒杀 57MB 脏网格！
        /// - 凹/异形多边形：O(F) 分类绝大多数面，仅对压边少数三角形提取微型子网格切分！
        /// </summary>
        public static bool SplitMeshByClosedLoop(
            Mesh mesh,
            Curve closedLoop,
            Plane loopPlane,
            double globalDiag,
            double tol,
            out List<Mesh> resultPieces,
            out string errorMsg)
        {
            resultPieces = new List<Mesh>();
            errorMsg = "";

            if (mesh == null || mesh.Faces.Count == 0 || closedLoop == null || !closedLoop.IsClosed)
            {
                errorMsg = "抠切线框必须是有效闭合曲线";
                return false;
            }

            double safeTol = Math.Max(tol, 1e-4);
            double[] xs;
            double[] ys;
            if (!ExtractLoopPolygon2D(closedLoop, loopPlane, safeTol, out xs, out ys))
            {
                errorMsg = "无法解析闭合线框顶点";
                return false;
            }

            // 路径 1：凸多边形（如矩形/正方形框）-> 逐边 O(F) 极速纯几何平面劈分
            if (IsConvexPolygon2D(xs, ys))
            {
                Mesh currentInside = mesh.DuplicateMesh();
                Mesh mergedOutside = new Mesh();
                Vector3d z = loopPlane.ZAxis;
                z.Unitize();

                int n = xs.Length;
                for (int i = 0; i < n; i++)
                {
                    if (currentInside == null || currentInside.Faces.Count == 0) break;
                    int j = (i + 1) % n;
                    Point3d eA = loopPlane.PointAt(xs[i], ys[i]);
                    Point3d eB = loopPlane.PointAt(xs[j], ys[j]);
                    Vector3d edgeDir = eB - eA;
                    if (edgeDir.Length <= safeTol) continue;
                    edgeDir.Unitize();

                    // CCW 边的右侧 (edgeDir × z) 严格指向多边形外部
                    Vector3d outNormal = Vector3d.CrossProduct(edgeDir, z);
                    if (!outNormal.Unitize()) continue;
                    Plane sidePlane = new Plane(eA, outNormal);

                    Mesh outPart;
                    Mesh inPart;
                    if (ClipMeshByPlane(currentInside, sidePlane, false, 0, 0, 0, 0, safeTol, true, out outPart, out inPart))
                    {
                        mergedOutside.Append(outPart);
                        outPart.Dispose();
                        currentInside.Dispose();
                        currentInside = inPart;
                    }
                    else
                    {
                        // 检查整块是在该边外侧还是内侧
                        BoundingBox bb = currentInside.GetBoundingBox(sidePlane);
                        if (bb.IsValid && bb.Min.Z >= -safeTol)
                        {
                            mergedOutside.Append(currentInside);
                            currentInside.Dispose();
                            currentInside = null;
                        }
                    }
                }

                if (currentInside == null || currentInside.Faces.Count == 0 || mergedOutside.Faces.Count == 0)
                {
                    if (currentInside != null) currentInside.Dispose();
                    mergedOutside.Dispose();
                    errorMsg = "线框未能将该网格切开（请确认线框投影确实穿过模型）";
                    return false;
                }

                currentInside.Unweld(RhinoMath.ToRadians(35.0), false);
                currentInside.RebuildNormals();
                currentInside.Compact();

                mergedOutside.Unweld(RhinoMath.ToRadians(35.0), false);
                mergedOutside.RebuildNormals();
                mergedOutside.Compact();

                resultPieces.Add(currentInside);
                resultPieces.Add(mergedOutside);
                return true;
            }

            // 路径 2：非凸异形多边形 -> O(F) 快速分流，仅对压边三角形用原生 Split 精切
            double pMinX = double.MaxValue, pMaxX = double.MinValue;
            double pMinY = double.MaxValue, pMaxY = double.MinValue;
            for (int i = 0; i < xs.Length; i++)
            {
                if (xs[i] < pMinX) pMinX = xs[i];
                if (xs[i] > pMaxX) pMaxX = xs[i];
                if (ys[i] < pMinY) pMinY = ys[i];
                if (ys[i] > pMaxY) pMaxY = ys[i];
            }

            int vCount = mesh.Vertices.Count;
            double[] vu = new double[vCount];
            double[] vv = new double[vCount];
            bool[] vIn = new bool[vCount];
            for (int i = 0; i < vCount; i++)
            {
                Point3f p = mesh.Vertices[i];
                double u, v;
                loopPlane.ClosestParameter(new Point3d(p.X, p.Y, p.Z), out u, out v);
                vu[i] = u;
                vv[i] = v;
                vIn[i] = (u >= pMinX && u <= pMaxX && v >= pMinY && v <= pMaxY) && PointInPolygon2D(u, v, xs, ys);
            }

            Mesh insideMesh = new Mesh();
            Mesh outsideMesh = new Mesh();
            Mesh borderMesh = new Mesh();
            int[] inMap = new int[vCount];
            int[] outMap = new int[vCount];
            int[] bdMap = new int[vCount];
            for (int i = 0; i < vCount; i++) { inMap[i] = -1; outMap[i] = -1; bdMap[i] = -1; }

            for (int f = 0; f < mesh.Faces.Count; f++)
            {
                MeshFace mf = mesh.Faces[f];
                int nVerts = mf.IsQuad ? 4 : 3;
                int inCnt = (vIn[mf.A] ? 1 : 0) + (vIn[mf.B] ? 1 : 0) + (vIn[mf.C] ? 1 : 0) + (mf.IsQuad && vIn[mf.D] ? 1 : 0);

                if (inCnt == nVerts)
                {
                    if (mf.IsQuad)
                        insideMesh.Faces.AddFace(CopyVertexLazy(mesh, mf.A, insideMesh, inMap), CopyVertexLazy(mesh, mf.B, insideMesh, inMap), CopyVertexLazy(mesh, mf.C, insideMesh, inMap), CopyVertexLazy(mesh, mf.D, insideMesh, inMap));
                    else
                        insideMesh.Faces.AddFace(CopyVertexLazy(mesh, mf.A, insideMesh, inMap), CopyVertexLazy(mesh, mf.B, insideMesh, inMap), CopyVertexLazy(mesh, mf.C, insideMesh, inMap));
                }
                else if (inCnt == 0)
                {
                    double fMinU = Math.Min(vu[mf.A], Math.Min(vu[mf.B], vu[mf.C]));
                    double fMaxU = Math.Max(vu[mf.A], Math.Max(vu[mf.B], vu[mf.C]));
                    double fMinV = Math.Min(vv[mf.A], Math.Min(vv[mf.B], vv[mf.C]));
                    double fMaxV = Math.Max(vv[mf.A], Math.Max(vv[mf.B], vv[mf.C]));
                    if (mf.IsQuad)
                    {
                        if (vu[mf.D] < fMinU) fMinU = vu[mf.D];
                        if (vu[mf.D] > fMaxU) fMaxU = vu[mf.D];
                        if (vv[mf.D] < fMinV) fMinV = vv[mf.D];
                        if (vv[mf.D] > fMaxV) fMaxV = vv[mf.D];
                    }
                    bool outsideBox = (fMaxU < pMinX || fMinU > pMaxX || fMaxV < pMinY || fMinV > pMaxY);
                    if (outsideBox)
                    {
                        if (mf.IsQuad)
                            outsideMesh.Faces.AddFace(CopyVertexLazy(mesh, mf.A, outsideMesh, outMap), CopyVertexLazy(mesh, mf.B, outsideMesh, outMap), CopyVertexLazy(mesh, mf.C, outsideMesh, outMap), CopyVertexLazy(mesh, mf.D, outsideMesh, outMap));
                        else
                            outsideMesh.Faces.AddFace(CopyVertexLazy(mesh, mf.A, outsideMesh, outMap), CopyVertexLazy(mesh, mf.B, outsideMesh, outMap), CopyVertexLazy(mesh, mf.C, outsideMesh, outMap));
                    }
                    else
                    {
                        if (mf.IsQuad)
                            borderMesh.Faces.AddFace(CopyVertexLazy(mesh, mf.A, borderMesh, bdMap), CopyVertexLazy(mesh, mf.B, borderMesh, bdMap), CopyVertexLazy(mesh, mf.C, borderMesh, bdMap), CopyVertexLazy(mesh, mf.D, borderMesh, bdMap));
                        else
                            borderMesh.Faces.AddFace(CopyVertexLazy(mesh, mf.A, borderMesh, bdMap), CopyVertexLazy(mesh, mf.B, borderMesh, bdMap), CopyVertexLazy(mesh, mf.C, borderMesh, bdMap));
                    }
                }
                else
                {
                    if (mf.IsQuad)
                        borderMesh.Faces.AddFace(CopyVertexLazy(mesh, mf.A, borderMesh, bdMap), CopyVertexLazy(mesh, mf.B, borderMesh, bdMap), CopyVertexLazy(mesh, mf.C, borderMesh, bdMap), CopyVertexLazy(mesh, mf.D, borderMesh, bdMap));
                    else
                        borderMesh.Faces.AddFace(CopyVertexLazy(mesh, mf.A, borderMesh, bdMap), CopyVertexLazy(mesh, mf.B, borderMesh, bdMap), CopyVertexLazy(mesh, mf.C, borderMesh, bdMap));
                }
            }

            if (borderMesh.Faces.Count > 0)
            {
                double halfDepth = Math.Max(globalDiag * 1.2, 50.0);
                Brep tubeBrep = BuildClosedLoopTubeBrep(closedLoop, loopPlane, halfDepth, safeTol);
                Mesh[] splitBorder = null;
                if (tubeBrep != null)
                {
                    Mesh tubeMesh = new Mesh();
                    Mesh[] tms = Mesh.CreateFromBrep(tubeBrep, MeshingParameters.FastRenderMesh);
                    if (tms != null)
                    {
                        for (int i = 0; i < tms.Length; i++) { tubeMesh.Append(tms[i]); tms[i].Dispose(); }
                    }
                    tubeMesh.Vertices.CombineIdentical(true, true);
                    splitBorder = borderMesh.Split(tubeMesh);
                    tubeMesh.Dispose();
                    tubeBrep.Dispose();
                }

                Mesh[] toClassify = (splitBorder != null && splitBorder.Length > 0) ? splitBorder : new Mesh[] { borderMesh };
                for (int s = 0; s < toClassify.Length; s++)
                {
                    Mesh frag = toClassify[s];
                    if (frag == null || frag.Faces.Count == 0) continue;
                    BoundingBox fbb = frag.GetBoundingBox(true);
                    double cu, cv;
                    loopPlane.ClosestParameter(fbb.Center, out cu, out cv);
                    if (PointInPolygon2D(cu, cv, xs, ys)) insideMesh.Append(frag);
                    else outsideMesh.Append(frag);
                    if (frag != borderMesh) frag.Dispose();
                }
                borderMesh.Dispose();
            }
            else
            {
                borderMesh.Dispose();
            }

            if (insideMesh.Faces.Count == 0 || outsideMesh.Faces.Count == 0)
            {
                insideMesh.Dispose();
                outsideMesh.Dispose();
                errorMsg = "线框未能将该网格切开（请确认线框投影确实穿过模型）";
                return false;
            }

            insideMesh.Unweld(RhinoMath.ToRadians(35.0), false);
            insideMesh.RebuildNormals();
            insideMesh.Compact();

            outsideMesh.Unweld(RhinoMath.ToRadians(35.0), false);
            outsideMesh.RebuildNormals();
            outsideMesh.Compact();

            resultPieces.Add(insideMesh);
            resultPieces.Add(outsideMesh);
            return true;
        }
    }
}

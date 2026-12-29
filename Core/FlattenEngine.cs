using System;
using System.Collections.Generic;
using System.Drawing;
using Rhino.Display;
using Rhino.Geometry;

namespace BoardTools.Core
{
    /// <summary>
    /// 放平核心引擎：精确面拟合、语义三点定面、歪斜异常报警、平度体检与实时预览通道
    /// </summary>
    public static class FlattenEngine
    {
        /// <summary>
        /// 从单张 BrepFace 提取精确平面或全表面拟合平衡平面（法线方向按 Brep 外法线校准）
        /// </summary>
        public static bool ExtractPlaneFromFace(BrepFace face, double tol, out Plane plane)
        {
            plane = Plane.Unset;
            if (face == null)
            {
                return false;
            }

            Plane exact;
            if (face.TryGetPlane(out exact, tol) && exact.IsValid)
            {
                if (face.OrientationIsReversed)
                {
                    exact.Flip();
                }
                plane = exact;
                return true;
            }

            // 非平面微曲面：融合 FastRenderMesh 顶点与 9x9 UV 采样点进行最佳平衡拟合
            List<Point3d> pts = new List<Point3d>();
            Brep singleFace = face.DuplicateFace(false);
            if (singleFace != null)
            {
                Mesh[] meshes = Mesh.CreateFromBrep(singleFace, MeshingParameters.FastRenderMesh);
                if (meshes != null && meshes.Length > 0 && meshes[0] != null)
                {
                    Mesh m = meshes[0];
                    for (int i = 0; i < m.Vertices.Count; i++)
                    {
                        pts.Add(new Point3d(m.Vertices[i]));
                    }
                }
            }

            Interval uDom = face.Domain(0);
            Interval vDom = face.Domain(1);
            for (int iu = 0; iu <= 8; iu++)
            {
                double u = uDom.ParameterAt((double)iu / 8.0);
                for (int iv = 0; iv <= 8; iv++)
                {
                    double v = vDom.ParameterAt((double)iv / 8.0);
                    Point3d p = face.PointAt(u, v);
                    if (p.IsValid)
                    {
                        pts.Add(p);
                    }
                }
            }

            if (pts.Count < 3)
            {
                return false;
            }

            Plane fitted;
            PlaneFitResult res = Plane.FitPlaneToPoints(pts, out fitted);
            if ((res != PlaneFitResult.Success && res != PlaneFitResult.Inconclusive) || !fitted.IsValid)
            {
                return false;
            }

            // 用曲面中点法向校准拟合平面的正反方向
            Vector3d midNormal = face.NormalAt(uDom.Mid, vDom.Mid);
            if (face.OrientationIsReversed)
            {
                midNormal.Reverse();
            }
            if (midNormal.IsValid && !midNormal.IsTiny() && (fitted.Normal * midNormal) < 0.0)
            {
                fitted.Flip();
            }

            plane = fitted;
            return true;
        }

        /// <summary>
        /// 纯托管共线性检测（便于脱离 Rhino 进程测试大尺寸板材三角形稳定性）
        /// 返回 true 表示三点构成稳定平面，false 表示过近或近似共线
        /// </summary>
        public static bool CheckTriangleNonCollinear(
            double dx12, double dy12, double dz12,
            double dx13, double dy13, double dz13)
        {
            double xLen = Math.Sqrt(dx12 * dx12 + dy12 * dy12 + dz12 * dz12);
            double upLen = Math.Sqrt(dx13 * dx13 + dy13 * dy13 + dz13 * dz13);
            if (xLen < 1e-4 || upLen < 1e-4)
            {
                return false;
            }

            // 先把底边方向单位化为 1，再求叉积长度 / upLen = sin(theta)（避免多除一次 xLen 导致 >1m 大板材误判共线！）
            double ux = dx12 / xLen;
            double uy = dy12 / xLen;
            double uz = dz12 / xLen;

            double cx = uy * dz13 - uz * dy13;
            double cy = uz * dx13 - ux * dz13;
            double cz = ux * dy13 - uy * dx13;
            double crossLen = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            double sinTheta = crossLen / upLen;

            return sinTheta >= 1e-3;
        }

        /// <summary>
        /// 语义三点定面：p1(底边左) -> p2(底边右，决定水平 +X) -> p3(上方/正面点，决定 +Y 朝上与 +Z 正面)
        /// </summary>
        public static bool BuildOrientedFlattenPlane(Point3d p1, Point3d p2, Point3d p3, out Plane plane, out string errorMsg)
        {
            plane = Plane.Unset;
            errorMsg = "";

            Vector3d xAxis = p2 - p1;
            double xLen = xAxis.Length;
            if (xLen < 1e-4)
            {
                errorMsg = "第 1 点和第 2 点距离过近，请重新选取。";
                return false;
            }
            xAxis.Unitize();

            Vector3d vUp = p3 - p1;
            if (vUp.Length < 1e-4)
            {
                errorMsg = "第 3 点与第 1 点重合，请重新选取。";
                return false;
            }

            Vector3d normal = Vector3d.CrossProduct(xAxis, vUp);
            double sinTheta = normal.Length / vUp.Length;
            if (sinTheta < 1e-3 || !normal.Unitize())
            {
                errorMsg = "三点几乎在同一条直线上，请重选。";
                return false;
            }

            Vector3d yAxis = Vector3d.CrossProduct(normal, xAxis);
            if (!yAxis.Unitize())
            {
                errorMsg = "平面坐标轴异常，请重新选点。";
                return false;
            }

            // 保证 p3 在 +Y 一侧（即板材“头朝上”）
            if ((vUp * yAxis) < 0.0)
            {
                yAxis.Reverse();
                normal = Vector3d.CrossProduct(xAxis, yAxis);
                normal.Unitize();
            }

            plane = new Plane(p1, xAxis, yAxis);
            return plane.IsValid;
        }

        /// <summary>
        /// 将提取到的面外法线平面整理为适合放平到 WorldXY 的标准基准平面（自动按世界 +Z 摆正上下）
        /// </summary>
        public static Plane OrientFacePlaneForGround(Plane faceOutwardPlane, bool faceIsBottom)
        {
            Vector3d upNormal = faceIsBottom ? -faceOutwardPlane.ZAxis : faceOutwardPlane.ZAxis;
            if (!upNormal.Unitize())
            {
                return Plane.WorldXY;
            }

            // 尝试将世界 +Z 投影到板材平面作为放平后的 +Y（头朝上）
            Vector3d worldZ = Vector3d.ZAxis;
            Vector3d yProj = worldZ - upNormal * (worldZ * upNormal);
            Vector3d xAxis;
            Vector3d yAxis;

            if (yProj.Length > 0.1)
            {
                yAxis = yProj;
                yAxis.Unitize();
                xAxis = Vector3d.CrossProduct(yAxis, upNormal);
                xAxis.Unitize();
            }
            else
            {
                // 如果板材本来就接近水平，则沿世界 +X 对齐
                Vector3d worldX = Vector3d.XAxis;
                xAxis = worldX - upNormal * (worldX * upNormal);
                if (!xAxis.Unitize())
                {
                    xAxis = faceOutwardPlane.XAxis;
                }
                yAxis = Vector3d.CrossProduct(upNormal, xAxis);
                yAxis.Unitize();
            }

            return new Plane(faceOutwardPlane.Origin, xAxis, yAxis);
        }

        /// <summary>
        /// 自动寻找最适合贴地的面：直接取面积最大的那张面（平面或弧面通吃，防止弯板误选窄侧边平面）
        /// </summary>
        public static bool FindBestAutoFace(Brep brep, double tol, out Plane orientedPlane)
        {
            orientedPlane = Plane.Unset;
            if (brep == null || brep.Faces.Count == 0)
            {
                return false;
            }

            double bestAnyArea = -1.0;
            BrepFace bestAnyFace = null;

            for (int i = 0; i < brep.Faces.Count; i++)
            {
                BrepFace f = brep.Faces[i];
                double area = 0.0;
                try
                {
                    Brep single = f.DuplicateFace(false);
                    if (single != null)
                    {
                        AreaMassProperties amp = AreaMassProperties.Compute(single);
                        if (amp != null) area = amp.Area;
                    }
                }
                catch
                {
                    area = 0.0;
                }

                if (area > bestAnyArea)
                {
                    bestAnyArea = area;
                    bestAnyFace = f;
                }
            }

            if (bestAnyFace != null)
            {
                Plane facePlane;
                if (ExtractPlaneFromFace(bestAnyFace, tol, out facePlane))
                {
                    orientedPlane = OrientFacePlaneForGround(facePlane, true);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 检查手动选出的平面是否与零件主平面存在异常歪斜夹角（5°~85°），疑似误捕捉到背面厚度边
        /// </summary>
        public static bool CheckTiltAnomaly(Plane chosenPlane, Brep brep, double tol, out double angleDeg)
        {
            angleDeg = 0.0;
            if (!chosenPlane.IsValid || brep == null || brep.Faces.Count == 0)
            {
                return false;
            }

            double totalArea = 0.0;
            double maxPlanarArea = 0.0;
            Plane mainPlane = Plane.Unset;

            for (int i = 0; i < brep.Faces.Count; i++)
            {
                BrepFace f = brep.Faces[i];
                double area = 0.0;
                try
                {
                    Brep single = f.DuplicateFace(false);
                    if (single != null)
                    {
                        AreaMassProperties amp = AreaMassProperties.Compute(single);
                        if (amp != null) area = amp.Area;
                    }
                }
                catch
                {
                    area = 0.0;
                }

                totalArea += area;
                Plane pl;
                if (f.TryGetPlane(out pl, tol) && pl.IsValid && area > maxPlanarArea)
                {
                    maxPlanarArea = area;
                    mainPlane = pl;
                }
            }

            if (!mainPlane.IsValid || totalArea <= 1e-6 || maxPlanarArea / totalArea < 0.25)
            {
                return false;
            }

            double dot = Math.Abs(chosenPlane.Normal * mainPlane.Normal);
            if (dot > 1.0) dot = 1.0;
            angleDeg = Math.Acos(dot) * (180.0 / Math.PI);
            return angleDeg >= 5.0 && angleDeg <= 85.0;
        }

        /// <summary>
        /// 放平后平度体检：基于中位数 Z 厚度识别疑似翘起/未放平的异常板材索引
        /// </summary>
        public static List<int> CheckFlatnessOutliers(List<double> zThicknesses)
        {
            List<int> outliers = new List<int>();
            if (zThicknesses == null || zThicknesses.Count < 3)
            {
                return outliers;
            }

            List<double> sorted = new List<double>(zThicknesses);
            sorted.Sort();
            double median;
            int n = sorted.Count;
            if (n % 2 == 1)
            {
                median = sorted[n / 2];
            }
            else
            {
                median = (sorted[n / 2 - 1] + sorted[n / 2]) * 0.5;
            }

            double threshold = Math.Max(median * 1.6, median + 15.0);
            for (int i = 0; i < zThicknesses.Count; i++)
            {
                if (zThicknesses[i] > threshold)
                {
                    outliers.Add(i);
                }
            }
            return outliers;
        }
    }

    /// <summary>
    /// 语义三点放平时的实时动态预览通道（绿色基准线、半透明蓝面、橙色朝上箭头与蓝色正面箭头）
    /// </summary>
    public sealed class ThreePointPreviewConduit : DisplayConduit
    {
        public bool HasP1 { get; set; }
        public Point3d P1 { get; set; }
        public bool HasP2 { get; set; }
        public Point3d P2 { get; set; }
        public Point3d CursorPoint { get; set; }
        public bool HasCursor { get; set; }

        protected override void DrawOverlay(DrawEventArgs e)
        {
            DisplayPipeline dp = e.Display;
            if (HasP1)
            {
                dp.DrawDot(P1, "1 底左", System.Drawing.Color.FromArgb(46, 175, 92), System.Drawing.Color.White);
            }

            if (HasP1 && !HasP2 && HasCursor)
            {
                dp.DrawLine(P1, CursorPoint, System.Drawing.Color.FromArgb(46, 195, 100), 3);
                dp.DrawArrow(new Line(P1, CursorPoint), System.Drawing.Color.FromArgb(46, 195, 100), 16, 0.0);
            }

            if (HasP1 && HasP2)
            {
                dp.DrawLine(P1, P2, System.Drawing.Color.FromArgb(46, 195, 100), 3);
                dp.DrawDot(P2, "2 底右", System.Drawing.Color.FromArgb(46, 175, 92), System.Drawing.Color.White);

                if (HasCursor)
                {
                    Plane previewPlane;
                    string err;
                    if (FlattenEngine.BuildOrientedFlattenPlane(P1, P2, CursorPoint, out previewPlane, out err))
                    {
                        double w = P1.DistanceTo(P2);
                        Vector3d vUp = CursorPoint - P1;
                        double h = Math.Max(Math.Abs(vUp * previewPlane.YAxis), w * 0.35);

                        Point3d c0 = P1;
                        Point3d c1 = P2;
                        Point3d c2 = P2 + previewPlane.YAxis * h;
                        Point3d c3 = P1 + previewPlane.YAxis * h;

                        dp.DrawPolygon(new Point3d[] { c0, c1, c2, c3 }, System.Drawing.Color.FromArgb(95, 52, 140, 235), true);
                        dp.DrawLine(c0, c1, System.Drawing.Color.FromArgb(30, 115, 220), 2);
                        dp.DrawLine(c1, c2, System.Drawing.Color.FromArgb(30, 115, 220), 2);
                        dp.DrawLine(c2, c3, System.Drawing.Color.FromArgb(30, 115, 220), 2);
                        dp.DrawLine(c3, c0, System.Drawing.Color.FromArgb(30, 115, 220), 2);

                        Point3d mid = (c0 + c2) * 0.5;
                        double arrowLen = Math.Max(Math.Min(w, h) * 0.45, 20.0);

                        // 橙色箭头：朝上 (+Y)
                        Point3d upEnd = mid + previewPlane.YAxis * arrowLen;
                        dp.DrawArrow(new Line(mid, upEnd), System.Drawing.Color.FromArgb(245, 140, 40), 18, 0.0);
                        dp.DrawDot(upEnd, "顶 +Y", System.Drawing.Color.FromArgb(235, 130, 30), System.Drawing.Color.White);

                        // 蓝色箭头：正面法向 (+Z)
                        Point3d nEnd = mid + previewPlane.ZAxis * arrowLen;
                        dp.DrawArrow(new Line(mid, nEnd), System.Drawing.Color.FromArgb(40, 130, 240), 18, 0.0);
                        dp.DrawDot(nEnd, "正面 +Z", System.Drawing.Color.FromArgb(35, 115, 225), System.Drawing.Color.White);
                    }
                    else
                    {
                        dp.DrawDottedLine(P1, CursorPoint, System.Drawing.Color.FromArgb(230, 80, 80));
                    }
                }
            }
        }
    }
}

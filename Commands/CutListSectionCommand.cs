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
    /// 批量端面下料单排版命令（整合自 下料单_截面.py，提取左右端面压平轮廓 + 自动编号排版 + 宽高标注）
    /// </summary>
    public class CutListSectionCommand : Command
    {
        private sealed class SectionPair
        {
            public string Name;
            public Curve Left;
            public Curve Right;
        }

        private sealed class LayoutEntry
        {
            public string Label;
            public Curve Outline;
        }

        public override string EnglishName
        {
            get { return "BT_CutListSection"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            if (doc.ModelUnitSystem != UnitSystem.Millimeters)
            {
                RhinoApp.WriteLine("警告：当前文件单位不是毫米，标注数值可能与预期不一致。");
            }

            GetObject go = new GetObject();
            go.SetCommandPrompt("选择要提取左右端面下料单的块（实体/多重曲面）");
            go.GeometryFilter = ObjectType.Brep | ObjectType.Surface | ObjectType.Extrusion;
            go.SubObjectSelect = false;
            go.EnablePreSelect(true, true);
            go.GetMultiple(1, 0);
            if (go.CommandResult() != Result.Success)
            {
                return go.CommandResult();
            }

            List<RhinoObject> objs = new List<RhinoObject>();
            for (int i = 0; i < go.ObjectCount; i++)
            {
                RhinoObject o = go.Object(i).Object();
                if (o != null) objs.Add(o);
            }

            int cols = DocHelper.GetParam<int>("CutList_Cols", 4);
            double textRatio = DocHelper.GetParam<double>("CutList_TextRatio", 0.06);

            OptionInteger oiCols = new OptionInteger(cols, 2, 40);
            OptionDouble odRatio = new OptionDouble(textRatio, 0.01, 0.3);
            GetOption opt = new GetOption();
            opt.SetCommandPrompt("设置下料单排版参数后按回车继续");
            opt.AcceptNothing(true);
            opt.AddOptionInteger("每行截面数", ref oiCols);
            opt.AddOptionDouble("字高比例", ref odRatio);
            while (true)
            {
                GetResult r = opt.Get();
                if (r == GetResult.Option) continue;
                if (r == GetResult.Nothing) break;
                return Result.Cancel;
            }
            cols = oiCols.CurrentValue;
            textRatio = odRatio.CurrentValue;
            DocHelper.SetParam<int>("CutList_Cols", cols);
            DocHelper.SetParam<double>("CutList_TextRatio", textRatio);

            GetPoint gp = new GetPoint();
            gp.SetCommandPrompt("点击排版起点（排版区左上角）");
            if (gp.Get() != GetResult.Point)
            {
                return Result.Cancel;
            }
            Point3d start = gp.Point();

            Dictionary<Guid, string> nameMap = BuildBlockNames(doc, objs);
            objs.Sort(delegate(RhinoObject a, RhinoObject b)
            {
                return DocHelper.NaturalSortCompare(nameMap[a.Id], nameMap[b.Id]);
            });

            double tol = doc.ModelAbsoluteTolerance;
            List<SectionPair> blocks = new List<SectionPair>();
            List<string> skipped = new List<string>();

            for (int i = 0; i < objs.Count; i++)
            {
                RhinoObject obj = objs[i];
                string nm = nameMap[obj.Id];
                using (Brep brep = DocHelper.CoerceBrep(obj))
                {
                    if (brep == null)
                    {
                        skipped.Add(nm + "（非实体）");
                        continue;
                    }

                    Curve leftCrv;
                    Curve rightCrv;
                    string err;
                    string note;
                    if (!ExtractEndSections(brep, tol, out leftCrv, out rightCrv, out err, out note))
                    {
                        skipped.Add(nm + "（" + err + "）");
                        continue;
                    }
                    if (!string.IsNullOrEmpty(note))
                    {
                        RhinoApp.WriteLine(nm + "：" + note);
                    }

                    SectionPair sp = new SectionPair();
                    sp.Name = nm;
                    sp.Left = leftCrv;
                    sp.Right = rightCrv;
                    blocks.Add(sp);
                }
            }

            if (blocks.Count == 0)
            {
                RhinoApp.WriteLine("没有可用的块。");
                for (int i = 0; i < skipped.Count; i++) RhinoApp.WriteLine("跳过：" + skipped[i]);
                return Result.Failure;
            }

            List<LayoutEntry> entries = new List<LayoutEntry>();
            double biggest = 0.0;
            double maxW = 0.0;
            double maxH = 0.0;

            for (int i = 0; i < blocks.Count; i++)
            {
                LayoutEntry leL = new LayoutEntry();
                leL.Label = blocks[i].Name + " 左";
                leL.Outline = blocks[i].Left;
                entries.Add(leL);

                LayoutEntry leR = new LayoutEntry();
                leR.Label = blocks[i].Name + " 右";
                leR.Outline = blocks[i].Right;
                entries.Add(leR);
            }

            for (int i = 0; i < entries.Count; i++)
            {
                BoundingBox bb = entries[i].Outline.GetBoundingBox(true);
                double w = bb.Max.X - bb.Min.X;
                double h = bb.Max.Y - bb.Min.Y;
                if (w > maxW) maxW = w;
                if (h > maxH) maxH = h;
                if (w > biggest) biggest = w;
                if (h > biggest) biggest = h;
            }

            double margin = Math.Max(biggest * textRatio, 0.5) * 5.0;
            double cellW = maxW + 2.0 * margin;
            double cellH = maxH + 2.0 * margin;

            int cutLayerIdx = DocHelper.EnsureLayer(doc, DocHelper.LayerCut, System.Drawing.Color.Red);
            int textLayerIdx = DocHelper.EnsureLayer(doc, DocHelper.LayerText, System.Drawing.Color.FromArgb(0, 150, 0));
            if (!doc.Layers[cutLayerIdx].IsVisible) doc.Layers[cutLayerIdx].IsVisible = true;
            if (!doc.Layers[textLayerIdx].IsVisible) doc.Layers[textLayerIdx].IsVisible = true;

            ObjectAttributes cutAttr = new ObjectAttributes();
            cutAttr.LayerIndex = cutLayerIdx;
            ObjectAttributes textAttr = new ObjectAttributes();
            textAttr.LayerIndex = textLayerIdx;

            string fontName = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX)
                ? "PingFang SC"
                : "Microsoft YaHei UI";
            List<Guid> outIds = new List<Guid>();

            doc.Views.RedrawEnabled = false;
            try
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    int r = i / cols;
                    int c = i % cols;
                    Curve crv = entries[i].Outline;
                    BoundingBox bb = crv.GetBoundingBox(true);
                    double tx = start.X + c * cellW + margin;
                    double ty = start.Y - (r + 1) * cellH + margin;
                    crv.Translate(new Vector3d(tx - bb.Min.X, ty - bb.Min.Y, 0.0));
                    bb = crv.GetBoundingBox(true);

                    Guid cid = doc.Objects.AddCurve(crv, cutAttr);
                    if (cid != Guid.Empty) outIds.Add(cid);

                    double w = bb.Max.X - bb.Min.X;
                    double h = bb.Max.Y - bb.Min.Y;
                    double cx = (bb.Min.X + bb.Max.X) * 0.5;
                    double textH = Math.Max(Math.Max(w, h) * textRatio, 0.5);

                    Guid t1 = AddScaledCenteredText(doc, entries[i].Label, new Point3d(cx, bb.Min.Y - textH * 1.6, 0.0), textH * 1.3, fontName, textAttr);
                    if (t1 != Guid.Empty) outIds.Add(t1);

                    string info = "宽 " + w.ToString("F1") + "  高 " + h.ToString("F1");
                    Guid t2 = AddScaledCenteredText(doc, info, new Point3d(cx, bb.Min.Y - textH * 3.4, 0.0), textH, fontName, textAttr);
                    if (t2 != Guid.Empty) outIds.Add(t2);
                }
            }
            finally
            {
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].Outline != null) entries[i].Outline.Dispose();
                }
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }

            if (outIds.Count > 0)
            {
                doc.Objects.UnselectAll();
                doc.Objects.Select(outIds);
                doc.Views.Redraw();
            }

            RhinoApp.WriteLine("下料单截面完成：" + blocks.Count + " 块，" + entries.Count + " 个截面（已选中，可直接导出 DWG/DXF）。");
            for (int i = 0; i < skipped.Count; i++) RhinoApp.WriteLine("跳过：" + skipped[i]);
            return Result.Success;
        }

        private static Guid AddScaledCenteredText(RhinoDoc doc, string text, Point3d pt, double height, string fontName, ObjectAttributes attr)
        {
            Plane pl = new Plane(pt, Vector3d.XAxis, Vector3d.YAxis);
            Guid tid = doc.Objects.AddText(text, pl, height, fontName, false, false, TextJustification.MiddleCenter, attr);
            if (tid == Guid.Empty) return Guid.Empty;

            RhinoObject textObj = doc.Objects.FindId(tid);
            if (textObj != null && textObj.Geometry != null)
            {
                BoundingBox bb = textObj.Geometry.GetBoundingBox(true);
                if (bb.IsValid)
                {
                    double actualH = bb.Max.Y - bb.Min.Y;
                    if (actualH > 1e-6)
                    {
                        double s = 0.8 * height / actualH;
                        if (s > 1e-4 && s < 1e4 && Math.Abs(s - 1.0) > 0.05)
                        {
                            doc.Objects.Transform(tid, Transform.Scale(pt, s), true);
                        }
                    }
                }
            }
            return tid;
        }

        private static Dictionary<Guid, string> BuildBlockNames(RhinoDoc doc, List<RhinoObject> objs)
        {
            List<RhinoObject> dots = new List<RhinoObject>();
            ObjectEnumeratorSettings es = new ObjectEnumeratorSettings();
            es.ObjectTypeFilter = ObjectType.TextDot;
            foreach (RhinoObject d in doc.Objects.GetObjectList(es))
            {
                TextDot td = d.Geometry as TextDot;
                if (td != null && !string.IsNullOrWhiteSpace(td.Text) && td.Text.Trim() != "顶")
                {
                    dots.Add(d);
                }
            }

            HashSet<int> usedDotIdx = new HashSet<int>();
            Dictionary<Guid, string> rawNames = new Dictionary<Guid, string>();

            for (int i = 0; i < objs.Count; i++)
            {
                RhinoObject obj = objs[i];
                string nm = obj.Attributes.Name == null ? "" : obj.Attributes.Name.Trim();
                if (!string.IsNullOrEmpty(nm))
                {
                    rawNames[obj.Id] = nm;
                    continue;
                }

                // 查找绑定标注
                List<Guid> bound = DocHelper.FindDotsForOwner(doc, obj, DocHelper.DotKindName, false);
                if (bound.Count > 0)
                {
                    RhinoObject bd = doc.Objects.FindId(bound[0]);
                    if (bd != null && bd.Geometry is TextDot)
                    {
                        rawNames[obj.Id] = ((TextDot)bd.Geometry).Text.Trim();
                        continue;
                    }
                }

                // 距离回退
                BoundingBox bb = obj.Geometry.GetBoundingBox(true);
                double diag = bb.IsValid ? Math.Sqrt(Math.Pow(bb.Max.X - bb.Min.X, 2) + Math.Pow(bb.Max.Y - bb.Min.Y, 2)) : 100.0;
                int bestIdx = -1;
                double bestDist = double.MaxValue;
                for (int j = 0; j < dots.Count; j++)
                {
                    if (usedDotIdx.Contains(j)) continue;
                    TextDot td = (TextDot)dots[j].Geometry;
                    double dx = Math.Max(Math.Max(bb.Min.X - td.Point.X, 0.0), td.Point.X - bb.Max.X);
                    double dy = Math.Max(Math.Max(bb.Min.Y - td.Point.Y, 0.0), td.Point.Y - bb.Max.Y);
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist < 0.3 * diag && dist < bestDist)
                    {
                        bestDist = dist;
                        bestIdx = j;
                    }
                }
                if (bestIdx >= 0)
                {
                    usedDotIdx.Add(bestIdx);
                    rawNames[obj.Id] = ((TextDot)dots[bestIdx].Geometry).Text.Trim();
                }
                else
                {
                    rawNames[obj.Id] = "B" + (i + 1).ToString("D2");
                }
            }

            Dictionary<string, int> seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            Dictionary<Guid, string> unique = new Dictionary<Guid, string>();
            for (int i = 0; i < objs.Count; i++)
            {
                Guid id = objs[i].Id;
                string n = rawNames[id];
                int cnt;
                if (seen.TryGetValue(n, out cnt))
                {
                    cnt++;
                    seen[n] = cnt;
                    unique[id] = n + "_" + cnt;
                }
                else
                {
                    seen[n] = 1;
                    unique[id] = n;
                }
            }
            return unique;
        }

        private sealed class VerticalFaceInfo
        {
            public double Area;
            public Point3d Centroid;
            public Plane Plane;
            public BrepFace Face;
        }

        private static bool ExtractEndSections(
            Brep brep,
            double tol,
            out Curve leftCrv,
            out Curve rightCrv,
            out string error,
            out string note)
        {
            leftCrv = null;
            rightCrv = null;
            error = "";
            note = "";

            Point3d brepCenter = brep.GetBoundingBox(true).Center;
            List<VerticalFaceInfo> vf = new List<VerticalFaceInfo>();

            for (int i = 0; i < brep.Faces.Count; i++)
            {
                BrepFace f = brep.Faces[i];
                Plane pl;
                if (!f.TryGetPlane(out pl, tol) || Math.Abs(pl.Normal.Z) > 0.05) continue;
                using (Brep single = f.DuplicateFace(false))
                {
                    if (single == null) continue;
                    AreaMassProperties amp = AreaMassProperties.Compute(single);
                    if (amp == null) continue;

                    VerticalFaceInfo info = new VerticalFaceInfo();
                    info.Area = amp.Area;
                    info.Centroid = amp.Centroid;
                    info.Plane = pl;
                    info.Face = f;
                    vf.Add(info);
                }
            }

            if (vf.Count < 2)
            {
                error = "未找到两个垂直平面端面";
                return false;
            }

            vf.Sort(delegate(VerticalFaceInfo a, VerticalFaceInfo b) { return a.Area.CompareTo(b.Area); });
            if (vf.Count > 2)
            {
                note = "垂直平面有 " + vf.Count + " 个，取面积最小的两个作为端面";
            }

            List<VerticalFaceInfo> pick = new List<VerticalFaceInfo>();
            pick.Add(vf[0]);
            pick.Add(vf[1]);

            Vector3d diff = pick[1].Centroid - pick[0].Centroid;
            if (Math.Abs(diff.X) >= Math.Abs(diff.Y))
            {
                pick.Sort(delegate(VerticalFaceInfo a, VerticalFaceInfo b) { return a.Centroid.X.CompareTo(b.Centroid.X); });
            }
            else
            {
                pick.Sort(delegate(VerticalFaceInfo a, VerticalFaceInfo b) { return a.Centroid.Y.CompareTo(b.Centroid.Y); });
            }

            Curve[] curves = new Curve[2];
            for (int i = 0; i < 2; i++)
            {
                VerticalFaceInfo p = pick[i];
                Vector3d n = new Vector3d(p.Plane.Normal.X, p.Plane.Normal.Y, 0.0);
                if (!n.Unitize())
                {
                    error = "端面法向异常";
                    return false;
                }
                if ((n * (p.Centroid - brepCenter)) < 0.0)
                {
                    n.Reverse();
                }
                Vector3d hAxis = Vector3d.CrossProduct(Vector3d.ZAxis, n);
                Plane src = new Plane(p.Plane.Origin, hAxis, Vector3d.ZAxis);
                Curve rawCrv = p.Face.OuterLoop.To3dCurve();
                if (rawCrv == null)
                {
                    error = "无法提取端面轮廓";
                    return false;
                }
                Curve dup = rawCrv.DuplicateCurve();
                rawCrv.Dispose();
                dup.Transform(Transform.PlaneToPlane(src, Plane.WorldXY));
                if (!dup.IsClosed) dup.MakeClosed(tol * 10.0);
                if (!dup.IsClosed)
                {
                    error = "端面轮廓不闭合";
                    return false;
                }
                if (dup.ClosedCurveOrientation(Vector3d.ZAxis) == CurveOrientation.Clockwise)
                {
                    dup.Reverse();
                }
                curves[i] = dup;
            }

            leftCrv = curves[0];
            rightCrv = curves[1];
            return true;
        }
    }
}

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
    /// 单面提取截面轮廓命令（整合自 物体截面.py，免 Ctrl+Shift 直选子面 + 炸开文字单独成组）
    /// </summary>
    public class SingleSectionCommand : Command
    {
        public override string EnglishName
        {
            get { return "BT_SingleSection"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("直接点选端面（免 Ctrl+Shift）");
            go.GeometryFilter = ObjectType.Surface;
            go.SubObjectSelect = true;
            go.EnablePreSelect(false, false);
            if (go.Get() != GetResult.Object)
            {
                return Result.Cancel;
            }

            ObjRef objRef = go.Object(0);
            BrepFace face = objRef.Face();
            if (face == null)
            {
                RhinoApp.WriteLine("未能选到平面子面，请重新点击端面。");
                return Result.Cancel;
            }

            Plane plane;
            if (!face.TryGetPlane(out plane, doc.ModelAbsoluteTolerance) || !plane.IsValid)
            {
                RhinoApp.WriteLine("所选面不是平面，无法精确提取截面。");
                return Result.Cancel;
            }
            if (face.OrientationIsReversed)
            {
                plane.Flip();
            }

            RhinoObject owner = objRef.Object();
            string name = (owner != null && owner.Attributes.Name != null) ? owner.Attributes.Name.Trim() : "";
            if (string.IsNullOrEmpty(name))
            {
                GetString gs = new GetString();
                gs.SetCommandPrompt("该实体没有名称，请输入编号");
                gs.SetDefaultString("C1-01");
                if (gs.Get() != GetResult.String) return Result.Cancel;
                name = gs.StringResult().Trim();
                if (string.IsNullOrEmpty(name)) return Result.Cancel;
            }

            string[] sides = new string[] { "左", "右" };
            int sideIdx = 0;
            GetOption opt = new GetOption();
            opt.SetCommandPrompt("选择端面方向（回车确认）");
            opt.AcceptNothing(true);
            int optSide = opt.AddOptionList("方向", sides, sideIdx);
            while (true)
            {
                GetResult r = opt.Get();
                if (r == GetResult.Option)
                {
                    if (opt.Option().Index == optSide) sideIdx = opt.Option().CurrentListOptionIndex;
                    continue;
                }
                if (r == GetResult.Nothing) break;
                return Result.Cancel;
            }
            string label = name + " " + sides[sideIdx];

            GetPoint gp = new GetPoint();
            gp.SetCommandPrompt("点击放平后的放置位置（轮廓左下角）");
            if (gp.Get() != GetResult.Point)
            {
                return Result.Cancel;
            }
            Point3d dest = gp.Point();

            Curve[] joined;
            using (Brep dupFace = face.DuplicateFace(false))
            {
                if (dupFace == null) return Result.Failure;
                Curve[] edges = dupFace.DuplicateNakedEdgeCurves(true, false);
                joined = Curve.JoinCurves(edges, doc.ModelAbsoluteTolerance);
                if (edges != null)
                {
                    for (int e = 0; e < edges.Length; e++)
                    {
                        if (edges[e] != null) edges[e].Dispose();
                    }
                }
            }
            if (joined == null || joined.Length == 0)
            {
                RhinoApp.WriteLine("提取端面轮廓失败。");
                return Result.Failure;
            }

            Transform xf = Transform.PlaneToPlane(plane, Plane.WorldXY);
            BoundingBox bb = BoundingBox.Empty;
            for (int i = 0; i < joined.Length; i++)
            {
                joined[i].Transform(xf);
                bb.Union(joined[i].GetBoundingBox(true));
            }
            Vector3d shift = dest - bb.Min;

            string fontName = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX)
                ? "PingFang SC"
                : "Microsoft YaHei UI";
            try
            {
                if (doc.DimStyles.Current != null && doc.DimStyles.Current.Font != null && !string.IsNullOrWhiteSpace(doc.DimStyles.Current.Font.FaceName))
                {
                    fontName = doc.DimStyles.Current.Font.FaceName;
                }
            }
            catch
            {
            }

            List<Guid> outlineIds = new List<Guid>();
            List<Guid> textIds = new List<Guid>();

            doc.Views.RedrawEnabled = false;
            try
            {
                bb = BoundingBox.Empty;
                for (int i = 0; i < joined.Length; i++)
                {
                    joined[i].Translate(shift);
                    bb.Union(joined[i].GetBoundingBox(true));
                    Guid cid = doc.Objects.AddCurve(joined[i]);
                    if (cid != Guid.Empty) outlineIds.Add(cid);
                    joined[i].Dispose();
                }

                double w = bb.Max.X - bb.Min.X;
                double h = bb.Max.Y - bb.Min.Y;
                double th = Math.Max(Math.Min(w, h) * 0.08, 1.0);
                double gap = th * 0.8;
                Point3d pos = new Point3d((bb.Min.X + bb.Max.X) * 0.5, bb.Min.Y - gap, 0.0);

                // 使用独立 DimensionStyle 并锁死 DimensionScale=1，再按实测包围盒校准字高，避免图纸注释比例导致异常缩放
                using (DimensionStyle st = new DimensionStyle())
                {
                    st.DimensionScale = 1.0;
                    st.TextHeight = th;
                    try
                    {
                        if (!string.IsNullOrWhiteSpace(fontName))
                        {
                            st.Font = new Rhino.DocObjects.Font(fontName);
                        }
                    }
                    catch
                    {
                    }

                    using (TextEntity te = TextEntity.Create(label, new Plane(pos, Vector3d.XAxis, Vector3d.YAxis), st, false, 0.0, 0.0))
                    {
                        if (te != null)
                        {
                            te.TextHeight = th;
                            te.Justification = TextJustification.TopCenter;
                            Curve[] textCurves = te.Explode();
                            if (textCurves != null && textCurves.Length > 0)
                            {
                                BoundingBox tbb = BoundingBox.Empty;
                                for (int t = 0; t < textCurves.Length; t++)
                                {
                                    if (textCurves[t] != null)
                                    {
                                        tbb.Union(textCurves[t].GetBoundingBox(true));
                                    }
                                }
                                double actualH = tbb.IsValid ? (tbb.Max.Y - tbb.Min.Y) : 0.0;
                                Transform scaleXf = Transform.Identity;
                                if (actualH > 1e-6)
                                {
                                    double s = th / actualH;
                                    if (s > 1e-4 && s < 1e4 && Math.Abs(s - 1.0) > 0.05)
                                    {
                                        Point3d anchor = new Point3d((tbb.Min.X + tbb.Max.X) * 0.5, tbb.Max.Y, 0.0);
                                        scaleXf = Transform.Scale(anchor, s);
                                    }
                                }
                                for (int t = 0; t < textCurves.Length; t++)
                                {
                                    if (textCurves[t] == null) continue;
                                    if (!scaleXf.IsIdentity)
                                    {
                                        textCurves[t].Transform(scaleXf);
                                    }
                                    Guid tid = doc.Objects.AddCurve(textCurves[t]);
                                    if (tid != Guid.Empty) textIds.Add(tid);
                                    textCurves[t].Dispose();
                                }
                            }
                        }
                    }
                }

                if (textIds.Count > 0)
                {
                    int grp = doc.Groups.Add(label, textIds);
                    if (grp < 0)
                    {
                        doc.Groups.Add(textIds);
                    }
                }
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }

            List<Guid> allIds = new List<Guid>(outlineIds);
            allIds.AddRange(textIds);
            if (allIds.Count > 0)
            {
                doc.Objects.UnselectAll();
                doc.Objects.Select(allIds);
                doc.Views.Redraw();
            }

            RhinoApp.WriteLine("单面截面完成：" + label);
            return Result.Success;
        }
    }
}

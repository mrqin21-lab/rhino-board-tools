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
    /// 立体厚度编号命令（关重绘极速版 + 命令行单行参数 + 独立「立体编号」图层 + 自动保持孔洞）
    /// </summary>
    public class SolidNumberCommand : Command
    {
        public override string EnglishName
        {
            get { return "BT_SolidNumber"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("选择需要生成立体编号的物件（请确保物件已有名称）");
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
                if (o != null && !(o.Geometry is TextDot))
                {
                    objs.Add(o);
                }
            }

            double hVal = DocHelper.GetParam<double>("SolidNum_Height", 25.0);
            double offVal = DocHelper.GetParam<double>("SolidNum_Offset", 100.0);
            double thickVal = DocHelper.GetParam<double>("SolidNum_Thickness", 1.0);

            OptionDouble optH = new OptionDouble(hVal, 0.1, 10000.0);
            OptionDouble optOff = new OptionDouble(offVal, -10000.0, 10000.0);
            OptionDouble optThick = new OptionDouble(thickVal, 0.05, 1000.0);

            GetOption opt = new GetOption();
            opt.SetCommandPrompt("设置立体编号参数后按回车执行");
            opt.AcceptNothing(true);
            opt.AddOptionDouble("文字高度", ref optH);
            opt.AddOptionDouble("上方间距", ref optOff);
            opt.AddOptionDouble("厚度", ref optThick);

            while (true)
            {
                GetResult r = opt.Get();
                if (r == GetResult.Option) continue;
                if (r == GetResult.Nothing) break;
                return Result.Cancel;
            }

            hVal = optH.CurrentValue;
            offVal = optOff.CurrentValue;
            thickVal = optThick.CurrentValue;
            DocHelper.SetParam<double>("SolidNum_Height", hVal);
            DocHelper.SetParam<double>("SolidNum_Offset", offVal);
            DocHelper.SetParam<double>("SolidNum_Thickness", thickVal);

            int layerIdx = DocHelper.EnsureLayer(doc, DocHelper.LayerSolidNumbers, System.Drawing.Color.FromArgb(0, 110, 210));
            double tol = doc.ModelAbsoluteTolerance;

            int createdCount = 0;
            int skippedCount = 0;

            doc.Views.RedrawEnabled = false;
            try
            {
                using (DimensionStyle baseStyle = doc.DimStyles.Current != null ? doc.DimStyles.Current.Duplicate() : new DimensionStyle())
                {
                    // 锁死注释比例为 1.0，避免图纸存在注释缩放比时生成异常大小立体字
                    baseStyle.DimensionScale = 1.0;
                    baseStyle.TextHeight = hVal;

                    for (int i = 0; i < objs.Count; i++)
                    {
                        RhinoObject obj = objs[i];
                        string name = obj.Attributes.Name == null ? "" : obj.Attributes.Name.Trim();
                        if (string.IsNullOrEmpty(name))
                        {
                            skippedCount++;
                            continue;
                        }

                        BoundingBox objBb = obj.Geometry.GetBoundingBox(true);
                        if (!objBb.IsValid) continue;

                        double targetX = (objBb.Min.X + objBb.Max.X) * 0.5;
                        double targetY = objBb.Max.Y + offVal;
                        double targetZ = (objBb.Min.Z + objBb.Max.Z) * 0.5;

                        Brep[] solids = null;
                        using (TextEntity te = TextEntity.Create(name, Plane.WorldXY, baseStyle, false, 0.0, 0.0))
                        {
                            if (te == null) continue;
                            te.TextHeight = hVal;

                            // 优先使用 RhinoCommon 原生 CreatePolySurfaces 一步生成带孔洞实体字
                            solids = te.CreatePolySurfaces(baseStyle, thickVal, 1.0, 0.0);
                            if (solids == null || solids.Length == 0)
                            {
                                // 回退路径：曲线 -> 平面 -> 沿 Z 挤出
                                Curve[] crvs = te.CreateCurves(baseStyle, false, 1.0, 0.0);
                                if (crvs == null || crvs.Length == 0) continue;
                                Brep[] planar = Brep.CreatePlanarBreps(crvs, tol);
                                for (int c = 0; c < crvs.Length; c++)
                                {
                                    if (crvs[c] != null) crvs[c].Dispose();
                                }
                                if (planar == null || planar.Length == 0) continue;
                                List<Brep> extList = new List<Brep>();
                                using (Curve path = new LineCurve(Point3d.Origin, new Point3d(0, 0, thickVal)))
                                {
                                    for (int p = 0; p < planar.Length; p++)
                                    {
                                        if (planar[p] != null && planar[p].Faces.Count > 0)
                                        {
                                            Brep ex = planar[p].Faces[0].CreateExtrusion(path, true);
                                            if (ex != null) extList.Add(ex);
                                        }
                                        if (planar[p] != null) planar[p].Dispose();
                                    }
                                }
                                solids = extList.ToArray();
                            }
                        }

                        if (solids == null || solids.Length == 0) continue;

                        BoundingBox textBb = BoundingBox.Empty;
                        for (int s = 0; s < solids.Length; s++)
                        {
                            if (solids[s] != null) textBb.Union(solids[s].GetBoundingBox(true));
                        }
                        if (!textBb.IsValid)
                        {
                            for (int s = 0; s < solids.Length; s++)
                            {
                                if (solids[s] != null) solids[s].Dispose();
                            }
                            continue;
                        }

                        // 若实测字高与目标 hVal 偏差超过 5%，仅在 X/Y 平面均匀缩放以保证厚度保持 thickVal
                        double actualH = textBb.Max.Y - textBb.Min.Y;
                        Transform xyScale = Transform.Identity;
                        if (actualH > 1e-6)
                        {
                            double sc = hVal / actualH;
                            if (sc > 1e-4 && sc < 1e4 && Math.Abs(sc - 1.0) > 0.05)
                            {
                                xyScale = Transform.Scale(new Plane(textBb.Center, Vector3d.XAxis, Vector3d.YAxis), sc, sc, 1.0);
                                textBb = BoundingBox.Empty;
                                for (int s = 0; s < solids.Length; s++)
                                {
                                    if (solids[s] != null)
                                    {
                                        solids[s].Transform(xyScale);
                                        textBb.Union(solids[s].GetBoundingBox(true));
                                    }
                                }
                            }
                        }

                        double textCx = (textBb.Min.X + textBb.Max.X) * 0.5;
                        double textMinY = textBb.Min.Y;
                        double textMinZ = textBb.Min.Z;
                        Transform move = Transform.Translation(targetX - textCx, targetY - textMinY, targetZ - textMinZ);

                        ObjectAttributes attr = new ObjectAttributes();
                        attr.LayerIndex = layerIdx;
                        attr.Name = "NUM_" + name;

                        List<Guid> solidIds = new List<Guid>();
                        for (int s = 0; s < solids.Length; s++)
                        {
                            if (solids[s] == null) continue;
                            solids[s].Transform(move);
                            Guid gid = doc.Objects.AddBrep(solids[s], attr);
                            if (gid != Guid.Empty)
                            {
                                solidIds.Add(gid);
                            }
                            solids[s].Dispose();
                        }

                        if (solidIds.Count > 0)
                        {
                            int grpIdx = doc.Groups.Add(solidIds);
                            if (grpIdx < 0)
                            {
                                // 忽略成组失败
                            }
                            createdCount++;
                        }
                    }
                }
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }

            RhinoApp.WriteLine("立体编号完成：共生成 " + createdCount + " 个（位于「立体编号」图层）" + (skippedCount > 0 ? ("，跳过 " + skippedCount + " 个未命名物件") : "") + "。");
            return Result.Success;
        }
    }
}

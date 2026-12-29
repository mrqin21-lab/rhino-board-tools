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
    /// 批量三围尺寸标注命令（整合自 标注尺寸.py，输出到独立「尺寸标注」图层）
    /// </summary>
    public class DimSizeCommand : Command
    {
        private const double WidthRatio = 0.8;
        private const double HeightRatio = 0.35;
        private const double GapRatio = 0.06;

        public override string EnglishName
        {
            get { return "BT_DimSize"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("选择要标注 X/Y/Z 三围尺寸的物体");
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
                if (o != null && !(o.Geometry is TextDot)) objs.Add(o);
            }
            if (objs.Count == 0) return Result.Cancel;

            bool clearOld = BoardSettings.Load().ClearOldDimSize;

            int layerIdx = DocHelper.EnsureLayer(doc, DocHelper.LayerDimSize, System.Drawing.Color.Red);
            Layer dimLayer = doc.Layers[layerIdx];
            if (!dimLayer.IsVisible)
            {
                dimLayer.IsVisible = true;
            }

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

            int created = 0;
            doc.Views.RedrawEnabled = false;
            try
            {
                if (clearOld)
                {
                    RhinoObject[] oldObjs = doc.Objects.FindByLayer(doc.Layers[layerIdx]);
                    if (oldObjs != null)
                    {
                        for (int i = 0; i < oldObjs.Length; i++)
                        {
                            doc.Objects.Delete(oldObjs[i].Id, true);
                        }
                    }
                }

                ObjectAttributes attr = new ObjectAttributes();
                attr.LayerIndex = layerIdx;
                attr.ColorSource = ObjectColorSource.ColorFromObject;
                attr.ObjectColor = System.Drawing.Color.Red;

                for (int i = 0; i < objs.Count; i++)
                {
                    BoundingBox bb = objs[i].Geometry.GetBoundingBox(true);
                    if (!bb.IsValid) continue;
                    double dx = bb.Max.X - bb.Min.X;
                    double dy = bb.Max.Y - bb.Min.Y;
                    double dz = bb.Max.Z - bb.Min.Z;
                    if (dx <= 1e-6 || dy <= 1e-6) continue;

                    double cx = (bb.Min.X + bb.Max.X) * 0.5;
                    Point3d anchor = new Point3d(cx, bb.Min.Y - dy * GapRatio, bb.Min.Z);
                    Plane pl = new Plane(anchor, Vector3d.XAxis, Vector3d.YAxis);

                    string text = "X: " + dx.ToString("F1") + "\nY: " + dy.ToString("F1") + "\nZ: " + dz.ToString("F1");
                    double initH = Math.Max(Math.Min(dx, dy) * 0.12, 1.0);
                    Guid tid = doc.Objects.AddText(text, pl, initH, fontName, false, false, TextJustification.TopCenter, attr);
                    if (tid == Guid.Empty) continue;

                    // 加入文档后再实测文字包围盒，按目标比例精准缩放，避免游离 DimensionStyle 导致文字极小或不可见
                    RhinoObject textObj = doc.Objects.FindId(tid);
                    if (textObj != null && textObj.Geometry != null)
                    {
                        BoundingBox tb = textObj.Geometry.GetBoundingBox(true);
                        if (tb.IsValid)
                        {
                            double tw = tb.Max.X - tb.Min.X;
                            double th = tb.Max.Y - tb.Min.Y;
                            if (tw > 1e-6 && th > 1e-6)
                            {
                                double scale = Math.Min(dx * WidthRatio / tw, dy * HeightRatio / th);
                                if (scale > 1e-4 && scale < 1e4 && Math.Abs(scale - 1.0) > 0.02)
                                {
                                    doc.Objects.Transform(tid, Transform.Scale(anchor, scale), true);
                                }
                            }
                        }
                    }

                    created++;
                }
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }

            RhinoApp.WriteLine("三围尺寸标注完成：共生成 " + created + " 组标注（图层：「尺寸标注」）。");
            return Result.Success;
        }
    }
}

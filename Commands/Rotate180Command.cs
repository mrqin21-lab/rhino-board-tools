using System;
using System.Collections.Generic;
using BoardTools.Core;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input.Custom;

namespace BoardTools.Commands
{
    /// <summary>
    /// 一键绕 Y 轴旋转 180°（修复旋转中心被文字点拉偏的 Bug，并自动关联绑定文字点一起转）
    /// </summary>
    public class Rotate180Command : Command
    {
        public override string EnglishName
        {
            get { return "BT_Rotate180"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("选择要原地翻转 180° 的板材（会自动带动关联编号与“顶”标记）");
            go.SubObjectSelect = false;
            go.EnablePreSelect(true, true);
            go.GetMultiple(1, 0);
            if (go.CommandResult() != Result.Success)
            {
                return go.CommandResult();
            }

            List<RhinoObject> parts = new List<RhinoObject>();
            List<RhinoObject> selectedDots = new List<RhinoObject>();
            HashSet<Guid> handledDotIds = new HashSet<Guid>();

            for (int i = 0; i < go.ObjectCount; i++)
            {
                RhinoObject obj = go.Object(i).Object();
                if (obj == null) continue;
                if (obj.Geometry is TextDot)
                {
                    selectedDots.Add(obj);
                }
                else
                {
                    parts.Add(obj);
                }
            }

            // 预计算各板材自身的几何中心（绝不被偏在边缘的文字点拉偏！）
            Dictionary<Guid, Point3d> partCenters = new Dictionary<Guid, Point3d>();
            Dictionary<Guid, List<Guid>> partToDots = new Dictionary<Guid, List<Guid>>();

            for (int i = 0; i < parts.Count; i++)
            {
                RhinoObject part = parts[i];
                partCenters[part.Id] = DocHelper.GetGeometryCenter(part);
                List<Guid> dots = new List<Guid>();

                // 优先通过 UserString 精确找到绑定标注
                List<Guid> bound = DocHelper.FindDotsForOwner(doc, part, null, false);
                for (int b = 0; b < bound.Count; b++)
                {
                    if (handledDotIds.Add(bound[b]))
                    {
                        dots.Add(bound[b]);
                    }
                }
                partToDots[part.Id] = dots;
            }

            // 对用户额外框选进来、尚未绑定的旧 TextDot，按最近板材中心归组
            for (int i = 0; i < selectedDots.Count; i++)
            {
                RhinoObject dotObj = selectedDots[i];
                if (handledDotIds.Contains(dotObj.Id)) continue;
                TextDot td = dotObj.Geometry as TextDot;
                if (td == null) continue;

                Guid bestPartId = Guid.Empty;
                double bestDist = double.MaxValue;
                for (int p = 0; p < parts.Count; p++)
                {
                    Point3d pc = partCenters[parts[p].Id];
                    double d = td.Point.DistanceTo(pc);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestPartId = parts[p].Id;
                    }
                }

                if (bestPartId != Guid.Empty)
                {
                    partToDots[bestPartId].Add(dotObj.Id);
                    handledDotIds.Add(dotObj.Id);
                }
            }

            int rotatedCount = 0;
            doc.Views.RedrawEnabled = false;
            try
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    RhinoObject part = parts[i];
                    Point3d center = partCenters[part.Id];
                    Transform xf = Transform.Rotation(Math.PI, Vector3d.YAxis, center);

                    doc.Objects.Transform(part.Id, xf, true);
                    List<Guid> dots = partToDots[part.Id];
                    for (int d = 0; d < dots.Count; d++)
                    {
                        doc.Objects.Transform(dots[d], xf, true);
                    }
                    rotatedCount++;
                }

                // 若用户只选了落单的文字点，也原地旋转
                for (int i = 0; i < selectedDots.Count; i++)
                {
                    RhinoObject dotObj = selectedDots[i];
                    if (handledDotIds.Contains(dotObj.Id)) continue;
                    Point3d c = DocHelper.GetGeometryCenter(dotObj);
                    Transform xf = Transform.Rotation(Math.PI, Vector3d.YAxis, c);
                    doc.Objects.Transform(dotObj.Id, xf, true);
                }
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }

            RhinoApp.WriteLine("一键旋转完成：已绕各自板材中心翻转 " + rotatedCount + " 块。");
            return Result.Success;
        }
    }
}

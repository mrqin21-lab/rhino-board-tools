using System;
using System.Collections.Generic;
using BoardTools.Core;
using BoardTools.UI;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;
using Rhino.UI;

namespace BoardTools.Commands
{
    /// <summary>
    /// 编号查询与定位命令（弹出轻量实时搜索窗，支持图面点选反查）
    /// </summary>
    public class NameQueryCommand : Command
    {
        public override string EnglishName
        {
            get { return "BT_NameQuery"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            while (true)
            {
                NameQueryDialog dlg = new NameQueryDialog(doc);
                dlg.ShowModal(RhinoEtoApp.MainWindow);
                if (!dlg.RequestPickFromViewport)
                {
                    break;
                }

                // 图面点选反查
                GetObject go = new GetObject();
                go.SetCommandPrompt("点击要查询编号的构件或文字注解点（Esc 返回）");
                go.SubObjectSelect = false;
                go.EnablePreSelect(false, false);
                GetResult r = go.Get();
                if (r != GetResult.Object)
                {
                    continue;
                }

                RhinoObject picked = go.Object(0).Object();
                if (picked == null) continue;

                string info = QuerySingleObject(doc, picked);
                Eto.Forms.MessageBox.Show(RhinoEtoApp.MainWindow, info, "编号查询结果");
            }
            return Result.Success;
        }

        private static string QuerySingleObject(RhinoDoc doc, RhinoObject obj)
        {
            if (obj.Geometry is TextDot)
            {
                TextDot td = (TextDot)obj.Geometry;
                return "文字注解点编号：" + td.Text;
            }

            string name = obj.Attributes.Name == null ? "" : obj.Attributes.Name.Trim();
            BoundingBox bb = obj.Geometry.GetBoundingBox(true);
            string sizeStr = bb.IsValid
                ? ((bb.Max.X - bb.Min.X).ToString("F1") + " × " + (bb.Max.Y - bb.Min.Y).ToString("F1") + " × " + (bb.Max.Z - bb.Min.Z).ToString("F1") + " mm")
                : "-";
            string layerName = (obj.Attributes.LayerIndex >= 0 && obj.Attributes.LayerIndex < doc.Layers.Count)
                ? doc.Layers[obj.Attributes.LayerIndex].Name
                : "-";

            if (!string.IsNullOrEmpty(name))
            {
                return "编号（Name）：" + name + "\n类型：" + DocHelper.GetObjectTypeLabel(obj) + "\n尺寸：" + sizeStr + "\n图层：" + layerName;
            }

            // 未写入 Name 时尝试查找绑定或最近的 TextDot
            List<Guid> bound = DocHelper.FindDotsForOwner(doc, obj, DocHelper.DotKindName, false);
            if (bound.Count > 0)
            {
                RhinoObject d = doc.Objects.FindId(bound[0]);
                if (d != null && d.Geometry is TextDot)
                {
                    return "编号（绑定标注）：" + ((TextDot)d.Geometry).Text + "\n类型：" + DocHelper.GetObjectTypeLabel(obj) + "\n尺寸：" + sizeStr + "\n图层：" + layerName;
                }
            }

            Point3d center = DocHelper.GetGeometryCenter(obj);
            ObjectEnumeratorSettings settings = new ObjectEnumeratorSettings();
            settings.ObjectTypeFilter = ObjectType.TextDot;
            settings.HiddenObjects = false;
            string bestText = "";
            double bestDist = double.MaxValue;
            foreach (RhinoObject dObj in doc.Objects.GetObjectList(settings))
            {
                TextDot td = dObj.Geometry as TextDot;
                if (td == null || td.Text == "顶") continue;
                double dist = center.DistanceTo(td.Point);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestText = td.Text;
                }
            }

            if (!string.IsNullOrEmpty(bestText))
            {
                return "最近编号标注：" + bestText + "（距离 " + bestDist.ToString("F1") + " mm）\n类型：" + DocHelper.GetObjectTypeLabel(obj) + "\n尺寸：" + sizeStr + "\n图层：" + layerName;
            }
            return "该物件尚未编号。\n类型：" + DocHelper.GetObjectTypeLabel(obj) + "\n尺寸：" + sizeStr + "\n图层：" + layerName;
        }
    }
}

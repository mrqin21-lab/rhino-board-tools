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
    /// 编号管理工具（修复清除编号误删整层标注、防止重复叠加双层 TextDot，通过 UserString 精确绑定物件与标注）
    /// </summary>
    public class NameManagerCommand : Command
    {
        public override string EnglishName
        {
            get { return "BT_NameManager"; }
        }

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            GetOption opt = new GetOption();
            opt.SetCommandPrompt("选择编号管理操作");
            int optPick = opt.AddOption("点选编号");
            int optBatch = opt.AddOption("批量排序编号");
            int optShow = opt.AddOption("显示编号");
            int optToggle = opt.AddOption("开关标注显示");
            int optClear = opt.AddOption("清除编号");

            GetResult res = opt.Get();
            if (res != GetResult.Option)
            {
                return Result.Cancel;
            }

            int idx = opt.Option().Index;
            if (idx == optPick) return RunPickNaming(doc);
            if (idx == optBatch) return RunBatchNaming(doc);
            if (idx == optShow) return RunShowDots(doc);
            if (idx == optToggle) return RunToggleDots(doc);
            if (idx == optClear) return RunClearNames(doc);
            return Result.Cancel;
        }

        private static bool AskNamingParams(out string prefix, out int startNum, out int digits)
        {
            prefix = DocHelper.GetParam<string>("Name_Prefix", "A");
            startNum = DocHelper.GetParam<int>("Name_Start", 1);
            digits = DocHelper.GetParam<int>("Name_Digits", 2);

            GetString gs = new GetString();
            gs.SetCommandPrompt("编号前缀");
            gs.SetDefaultString(prefix);
            gs.AcceptNothing(true);
            if (gs.Get() == GetResult.String)
            {
                prefix = gs.StringResult().Trim();
            }
            else if (gs.CommandResult() != Result.Success)
            {
                return false;
            }

            OptionInteger optStart = new OptionInteger(startNum, 0, 999999);
            OptionInteger optDigits = new OptionInteger(digits, 1, 8);
            GetOption gp = new GetOption();
            gp.SetCommandPrompt("设置起始编号与位数后按回车继续");
            gp.AcceptNothing(true);
            gp.AddOptionInteger("起始号", ref optStart);
            gp.AddOptionInteger("位数", ref optDigits);

            while (true)
            {
                GetResult r = gp.Get();
                if (r == GetResult.Option) continue;
                if (r == GetResult.Nothing) break;
                return false;
            }

            startNum = optStart.CurrentValue;
            digits = optDigits.CurrentValue;

            DocHelper.SetParam<string>("Name_Prefix", prefix);
            DocHelper.SetParam<int>("Name_Start", startNum);
            DocHelper.SetParam<int>("Name_Digits", digits);
            return true;
        }

        private static string FormatName(string prefix, int num, int digits)
        {
            string numStr = num.ToString().PadLeft(digits, '0');
            if (string.IsNullOrEmpty(prefix))
            {
                return numStr;
            }
            return prefix + "-" + numStr;
        }

        private static Result RunPickNaming(RhinoDoc doc)
        {
            string prefix;
            int startNum;
            int digits;
            if (!AskNamingParams(out prefix, out startNum, out digits))
            {
                return Result.Cancel;
            }

            int current = startNum;
            while (true)
            {
                GetObject go = new GetObject();
                go.SetCommandPrompt("依次点选物件写入编号 [" + FormatName(prefix, current, digits) + "]（Enter/右键结束）");
                go.SubObjectSelect = false;
                go.EnablePreSelect(false, false);
                go.AcceptNothing(true);
                GetResult r = go.Get();
                if (r == GetResult.Nothing) break;
                if (r != GetResult.Object) break;

                RhinoObject obj = go.Object(0).Object();
                if (obj == null) continue;

                string name = FormatName(prefix, current, digits);
                ObjectAttributes attr = obj.Attributes.Duplicate();
                attr.Name = name;
                doc.Objects.ModifyAttributes(obj, attr, true);

                // 如果该物件已有绑定 TextDot，同步更新其文字
                UpdateBoundNameDots(doc, obj, name);

                doc.Objects.UnselectAll();
                doc.Objects.Select(obj.Id);
                doc.Views.Redraw();
                RhinoApp.WriteLine("已命名：" + name);
                current++;
            }

            RhinoApp.WriteLine("点选编号完成，共命名 " + (current - startNum) + " 个物件。");
            return Result.Success;
        }

        private static Result RunBatchNaming(RhinoDoc doc)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("框选要批量编号的物件");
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
            if (objs.Count == 0)
            {
                return Result.Cancel;
            }

            string[] sortNames = new string[]
            {
                "X从左到右",
                "X从右到左",
                "Y从下到上",
                "Y从上到下",
                "Z从下到上",
                "Z从上到下",
                "不排序"
            };
            int sortIdx = DocHelper.GetParam<int>("Name_SortIdx", 0);
            GetOption opt = new GetOption();
            opt.SetCommandPrompt("选择排序方式后按回车");
            opt.AcceptNothing(true);
            int optList = opt.AddOptionList("排序", sortNames, sortIdx);
            while (true)
            {
                GetResult r = opt.Get();
                if (r == GetResult.Option)
                {
                    if (opt.Option().Index == optList) sortIdx = opt.Option().CurrentListOptionIndex;
                    continue;
                }
                if (r == GetResult.Nothing) break;
                return Result.Cancel;
            }
            DocHelper.SetParam<int>("Name_SortIdx", sortIdx);

            string prefix;
            int startNum;
            int digits;
            if (!AskNamingParams(out prefix, out startNum, out digits))
            {
                return Result.Cancel;
            }

            if (sortIdx != 6)
            {
                Dictionary<Guid, Point3d> centers = new Dictionary<Guid, Point3d>();
                for (int i = 0; i < objs.Count; i++)
                {
                    centers[objs[i].Id] = DocHelper.GetGeometryCenter(objs[i]);
                }

                objs.Sort(delegate(RhinoObject a, RhinoObject b)
                {
                    Point3d ca = centers[a.Id];
                    Point3d cb = centers[b.Id];
                    if (sortIdx == 0) return ca.X.CompareTo(cb.X);
                    if (sortIdx == 1) return cb.X.CompareTo(ca.X);
                    if (sortIdx == 2) return ca.Y.CompareTo(cb.Y);
                    if (sortIdx == 3) return cb.Y.CompareTo(ca.Y);
                    if (sortIdx == 4) return ca.Z.CompareTo(cb.Z);
                    return cb.Z.CompareTo(ca.Z);
                });
            }

            doc.Views.RedrawEnabled = false;
            try
            {
                int current = startNum;
                for (int i = 0; i < objs.Count; i++)
                {
                    string name = FormatName(prefix, current, digits);
                    ObjectAttributes attr = objs[i].Attributes.Duplicate();
                    attr.Name = name;
                    doc.Objects.ModifyAttributes(objs[i], attr, true);
                    UpdateBoundNameDots(doc, objs[i], name);
                    current++;
                }
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }

            RhinoApp.WriteLine("批量编号完成，共命名 " + objs.Count + " 个物件（排序：" + sortNames[sortIdx] + "）。");
            return Result.Success;
        }

        private static void UpdateBoundNameDots(RhinoDoc doc, RhinoObject owner, string newName)
        {
            List<Guid> dots = DocHelper.FindDotsForOwner(doc, owner, DocHelper.DotKindName, false);
            for (int i = 0; i < dots.Count; i++)
            {
                RhinoObject d = doc.Objects.FindId(dots[i]);
                if (d == null) continue;
                TextDot td = d.Geometry as TextDot;
                if (td == null) continue;
                TextDot copy = (TextDot)td.Duplicate();
                copy.Text = newName;
                doc.Objects.Replace(d.Id, copy);
            }
        }

        private static Result RunShowDots(RhinoDoc doc)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("选择要显示编号标注的物件");
            go.SubObjectSelect = false;
            go.EnablePreSelect(true, true);
            go.GetMultiple(1, 0);
            if (go.CommandResult() != Result.Success)
            {
                return go.CommandResult();
            }

            int layerIdx = DocHelper.EnsureLayer(doc, DocHelper.LayerNameDots, System.Drawing.Color.Black);
            int created = 0;
            int skipped = 0;

            doc.Views.RedrawEnabled = false;
            try
            {
                for (int i = 0; i < go.ObjectCount; i++)
                {
                    RhinoObject obj = go.Object(i).Object();
                    if (obj == null || obj.Geometry is TextDot) continue;

                    string name = obj.Attributes.Name == null ? "" : obj.Attributes.Name.Trim();
                    if (string.IsNullOrEmpty(name))
                    {
                        skipped++;
                        continue;
                    }

                    // 先删除该物件原有的编号标注，彻底避免重复点「显示编号」叠加双层 TextDot
                    DocHelper.DeleteDotsForOwner(doc, obj, DocHelper.DotKindName, true);

                    Point3d center = DocHelper.GetGeometryCenter(obj);
                    ObjectAttributes attr = new ObjectAttributes();
                    attr.LayerIndex = layerIdx;
                    attr.SetUserString(DocHelper.KeyOwnerId, obj.Id.ToString("N"));
                    attr.SetUserString(DocHelper.KeyDotKind, DocHelper.DotKindName);

                    Guid dotId = doc.Objects.AddTextDot(name, center, attr);
                    if (dotId != Guid.Empty)
                    {
                        created++;
                    }
                }
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }

            RhinoApp.WriteLine("已生成/更新 " + created + " 个编号标注" + (skipped > 0 ? ("（跳过 " + skipped + " 个未命名物件）") : "") + "。");
            return Result.Success;
        }

        private static Result RunToggleDots(RhinoDoc doc)
        {
            int layerIdx = DocHelper.EnsureLayer(doc, DocHelper.LayerNameDots, System.Drawing.Color.Black);
            Layer layer = doc.Layers[layerIdx];
            layer.IsVisible = !layer.IsVisible;
            doc.Views.Redraw();
            RhinoApp.WriteLine(layer.IsVisible ? "编号标注图层已显示。" : "编号标注图层已隐藏（数据保留）。");
            return Result.Success;
        }

        private static Result RunClearNames(RhinoDoc doc)
        {
            GetObject go = new GetObject();
            go.SetCommandPrompt("选择要清除编号的物件（仅清除所选物件及其标注）");
            go.SubObjectSelect = false;
            go.EnablePreSelect(true, true);
            go.GetMultiple(1, 0);
            if (go.CommandResult() != Result.Success)
            {
                return go.CommandResult();
            }

            int clearedObjs = 0;
            int clearedDots = 0;

            doc.Views.RedrawEnabled = false;
            try
            {
                for (int i = 0; i < go.ObjectCount; i++)
                {
                    RhinoObject obj = go.Object(i).Object();
                    if (obj == null) continue;

                    if (obj.Geometry is TextDot)
                    {
                        doc.Objects.Delete(obj.Id, true);
                        clearedDots++;
                        continue;
                    }

                    // 精准清理该物件自己的标注，绝不误伤未选中物件的标注！
                    clearedDots += DocHelper.DeleteDotsForOwner(doc, obj, DocHelper.DotKindName, true);

                    ObjectAttributes attr = obj.Attributes.Duplicate();
                    attr.Name = "";
                    doc.Objects.ModifyAttributes(obj, attr, true);
                    clearedObjs++;
                }
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }

            RhinoApp.WriteLine("已清除 " + clearedObjs + " 个物件的编号，并移除其对应的 " + clearedDots + " 个标注。");
            return Result.Success;
        }
    }
}

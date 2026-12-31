using System;
using System.Collections.Generic;
using System.Drawing;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace BoardTools.Core
{
    /// <summary>
    /// 文档通用工具：图层、参数记忆、自然排序、关联 TextDot 绑定管理与临时孤立作用域
    /// </summary>
    public static class DocHelper
    {
        public const string KeyOwnerId = "BoardTools_OwnerId";
        public const string KeyDotKind = "BoardTools_Kind";
        public const string DotKindName = "NameDot";
        public const string DotKindTop = "TopMark";

        public const string LayerNameDots = "编号标注";
        public const string LayerTopMarks = "放平标记";
        public const string LayerSolidNumbers = "立体编号";
        public const string LayerDimSize = "尺寸标注";
        public const string LayerCut = "CUT";
        public const string LayerText = "TEXT";
        public const string LayerDefectEdges = "模型破口检查";
        public const string LayerGarbageFaces = "问题废面";

        private static readonly Dictionary<string, object> _params = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        public static T GetParam<T>(string key, T defaultValue)
        {
            object val;
            if (_params.TryGetValue(key, out val) && val is T)
            {
                return (T)val;
            }
            return defaultValue;
        }

        public static void SetParam<T>(string key, T value)
        {
            _params[key] = value;
        }

        public static int EnsureLayer(RhinoDoc doc, string name, System.Drawing.Color color)
        {
            int idx = doc.Layers.FindByFullPath(name, -1);
            if (idx >= 0)
            {
                return idx;
            }
            Layer layer = doc.Layers.FindName(name);
            if (layer != null)
            {
                return layer.Index;
            }
            Layer newLayer = new Layer();
            newLayer.Name = name;
            newLayer.Color = color;
            return doc.Layers.Add(newLayer);
        }

        public static Point3d GetGeometryCenter(RhinoObject obj)
        {
            if (obj == null || obj.Geometry == null)
            {
                return Point3d.Origin;
            }
            return GetGeometryCenter(obj.Geometry);
        }

        public static Point3d GetGeometryCenter(GeometryBase geom)
        {
            if (geom == null)
            {
                return Point3d.Origin;
            }
            try
            {
                Brep brep = geom as Brep;
                if (brep != null)
                {
                    AreaMassProperties amp = AreaMassProperties.Compute(brep);
                    if (amp != null && amp.Centroid.IsValid)
                    {
                        return amp.Centroid;
                    }
                }
                else
                {
                    Extrusion ext = geom as Extrusion;
                    if (ext != null)
                    {
                        Brep eb = ext.ToBrep();
                        if (eb != null)
                        {
                            AreaMassProperties amp = AreaMassProperties.Compute(eb);
                            if (amp != null && amp.Centroid.IsValid)
                            {
                                return amp.Centroid;
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            BoundingBox bb = geom.GetBoundingBox(true);
            if (bb.IsValid)
            {
                return bb.Center;
            }
            return Point3d.Origin;
        }

        public static Brep CoerceBrep(RhinoObject obj)
        {
            if (obj == null || obj.Geometry == null)
            {
                return null;
            }
            Brep b = obj.Geometry as Brep;
            if (b != null)
            {
                return b.DuplicateBrep();
            }
            Extrusion ext = obj.Geometry as Extrusion;
            if (ext != null)
            {
                return ext.ToBrep();
            }
            Surface srf = obj.Geometry as Surface;
            if (srf != null)
            {
                return srf.ToBrep();
            }
            return null;
        }

        public static void ZoomToBoundingBoxWithMargin(RhinoDoc doc, BoundingBox bbox, double scaleFactor)
        {
            if (doc == null || !bbox.IsValid || doc.Views.ActiveView == null)
            {
                return;
            }
            Point3d center = bbox.Center;
            Vector3d half = (bbox.Max - bbox.Min) * 0.5;
            double minExtent = Math.Max(half.Length * 0.25, 10.0);
            double hx = Math.Max(half.X, minExtent) * scaleFactor;
            double hy = Math.Max(half.Y, minExtent) * scaleFactor;
            double hz = Math.Max(half.Z, minExtent) * scaleFactor;
            BoundingBox expanded = new BoundingBox(
                new Point3d(center.X - hx, center.Y - hy, center.Z - hz),
                new Point3d(center.X + hx, center.Y + hy, center.Z + hz));
            doc.Views.ActiveView.ActiveViewport.ZoomBoundingBox(expanded);
            doc.Views.Redraw();
        }

        /// <summary>
        /// 自然数字序比较（例如 A-2 排在 A-10 前面）
        /// </summary>
        public static int NaturalSortCompare(string a, string b)
        {
            if (a == null) a = "";
            if (b == null) b = "";

            int ia = 0;
            int ib = 0;
            int la = a.Length;
            int lb = b.Length;

            while (ia < la && ib < lb)
            {
                char ca = a[ia];
                char cb = b[ib];

                if (char.IsDigit(ca) && char.IsDigit(cb))
                {
                    int sa = ia;
                    while (ia < la && char.IsDigit(a[ia])) ia++;
                    int sb = ib;
                    while (ib < lb && char.IsDigit(b[ib])) ib++;

                    string na = a.Substring(sa, ia - sa).TrimStart('0');
                    string nb = b.Substring(sb, ib - sb).TrimStart('0');
                    if (na.Length != nb.Length)
                    {
                        return na.Length.CompareTo(nb.Length);
                    }
                    int cmpNum = string.CompareOrdinal(na, nb);
                    if (cmpNum != 0)
                    {
                        return cmpNum;
                    }
                    // 数值相等时比较前导零长度保证稳定
                    int rawLenCmp = (ia - sa).CompareTo(ib - sb);
                    if (rawLenCmp != 0)
                    {
                        return rawLenCmp;
                    }
                }
                else
                {
                    char ua = char.ToUpperInvariant(ca);
                    char ub = char.ToUpperInvariant(cb);
                    if (ua != ub)
                    {
                        return ua.CompareTo(ub);
                    }
                    ia++;
                    ib++;
                }
            }

            return la.CompareTo(lb);
        }

        public static void AttachDot(RhinoDoc doc, Guid dotId, Guid ownerId, string kind)
        {
            if (doc == null || dotId == Guid.Empty || ownerId == Guid.Empty)
            {
                return;
            }
            RhinoObject dotObj = doc.Objects.FindId(dotId);
            if (dotObj == null)
            {
                return;
            }
            ObjectAttributes attr = dotObj.Attributes.Duplicate();
            attr.SetUserString(KeyOwnerId, ownerId.ToString("N"));
            if (!string.IsNullOrEmpty(kind))
            {
                attr.SetUserString(KeyDotKind, kind);
            }
            doc.Objects.ModifyAttributes(dotObj, attr, true);
        }

        public static void RebindDots(RhinoDoc doc, Guid oldOwnerId, Guid newOwnerId)
        {
            if (doc == null || oldOwnerId == Guid.Empty || newOwnerId == Guid.Empty || oldOwnerId == newOwnerId)
            {
                return;
            }
            string oldKey = oldOwnerId.ToString("N");
            string newKey = newOwnerId.ToString("N");
            ObjectEnumeratorSettings settings = new ObjectEnumeratorSettings();
            settings.ObjectTypeFilter = ObjectType.TextDot;
            settings.IncludeLights = false;
            settings.IncludeGrips = false;
            settings.HiddenObjects = true;
            settings.LockedObjects = true;

            foreach (RhinoObject obj in doc.Objects.GetObjectList(settings))
            {
                string val = obj.Attributes.GetUserString(KeyOwnerId);
                if (string.Equals(val, oldKey, StringComparison.OrdinalIgnoreCase))
                {
                    ObjectAttributes attr = obj.Attributes.Duplicate();
                    attr.SetUserString(KeyOwnerId, newKey);
                    doc.Objects.ModifyAttributes(obj, attr, true);
                }
            }
        }

        public static List<Guid> FindDotsForOwner(RhinoDoc doc, RhinoObject owner, string kindFilter, bool fallbackByProximity)
        {
            List<Guid> found = new List<Guid>();
            if (doc == null || owner == null)
            {
                return found;
            }

            string ownerKey = owner.Id.ToString("N");
            string ownerName = owner.Attributes.Name == null ? "" : owner.Attributes.Name.Trim();

            ObjectEnumeratorSettings settings = new ObjectEnumeratorSettings();
            settings.ObjectTypeFilter = ObjectType.TextDot;
            settings.HiddenObjects = true;
            settings.LockedObjects = true;

            List<RhinoObject> allDots = new List<RhinoObject>();
            foreach (RhinoObject dotObj in doc.Objects.GetObjectList(settings))
            {
                allDots.Add(dotObj);
                string tagOwner = dotObj.Attributes.GetUserString(KeyOwnerId);
                string tagKind = dotObj.Attributes.GetUserString(KeyDotKind);
                if (!string.Equals(tagOwner, ownerKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(kindFilter) && !string.Equals(tagKind, kindFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                found.Add(dotObj.Id);
            }

            // 兼容旧脚本生成的无绑定 TextDot（仅在按 OwnerId 未找到时启用）
            if (found.Count == 0 && fallbackByProximity && !string.IsNullOrEmpty(ownerName))
            {
                BoundingBox bb = owner.Geometry.GetBoundingBox(true);
                if (bb.IsValid)
                {
                    double diag = Math.Max(bb.Diagonal.Length, 10.0);
                    double maxDist = diag * 0.65;
                    for (int i = 0; i < allDots.Count; i++)
                    {
                        RhinoObject d = allDots[i];
                        TextDot td = d.Geometry as TextDot;
                        if (td == null) continue;
                        string tagOwner = d.Attributes.GetUserString(KeyOwnerId);
                        if (!string.IsNullOrEmpty(tagOwner)) continue;
                        if (string.Equals(td.Text, ownerName, StringComparison.OrdinalIgnoreCase))
                        {
                            double dist = bb.ClosestPoint(td.Point).DistanceTo(td.Point);
                            if (dist <= maxDist)
                            {
                                found.Add(d.Id);
                            }
                        }
                    }
                }
            }

            return found;
        }

        public static int DeleteDotsForOwner(RhinoDoc doc, RhinoObject owner, string kindFilter, bool fallbackByProximity)
        {
            List<Guid> dots = FindDotsForOwner(doc, owner, kindFilter, fallbackByProximity);
            int deleted = 0;
            for (int i = 0; i < dots.Count; i++)
            {
                if (doc.Objects.Delete(dots[i], true))
                {
                    deleted++;
                }
            }
            return deleted;
        }

        public static string GetObjectTypeLabel(RhinoObject obj)
        {
            if (obj == null || obj.Geometry == null)
            {
                return "未知";
            }
            Brep b = obj.Geometry as Brep;
            if (b != null)
            {
                return b.IsSolid ? "实体" : (b.Faces.Count == 1 ? "曲面" : "多重曲面");
            }
            if (obj.Geometry is Extrusion) return "挤出实体";
            if (obj.Geometry is Surface) return "曲面";
            if (obj.Geometry is Mesh) return "网格";
            if (obj.Geometry is Curve) return "曲线";
            if (obj.Geometry is TextDot) return "注解点";
            return obj.ObjectType.ToString();
        }

        /// <summary>
        /// 临时孤立作用域：保证退出或异常时 100% 恢复之前隐藏的所有物体，绝不藏丢模型
        /// </summary>
        public sealed class IsolationScope : IDisposable
        {
            private readonly RhinoDoc _doc;
            private readonly HashSet<Guid> _hiddenByUs = new HashSet<Guid>();
            private bool _enabled = true;
            private bool _disposed = false;

            public bool IsEnabled
            {
                get { return _enabled; }
            }

            public IsolationScope(RhinoDoc doc)
            {
                _doc = doc;
            }

            public void FocusOnly(Guid targetId, ICollection<Guid> extraKeepIds)
            {
                if (_doc == null || !_enabled)
                {
                    return;
                }

                HashSet<Guid> keep = new HashSet<Guid>();
                if (targetId != Guid.Empty)
                {
                    keep.Add(targetId);
                }
                if (extraKeepIds != null)
                {
                    foreach (Guid id in extraKeepIds)
                    {
                        if (id != Guid.Empty) keep.Add(id);
                    }
                }

                // 先显示需要保留的对象（如果它们之前是被我们隐藏的）
                List<Guid> toShow = new List<Guid>();
                foreach (Guid id in _hiddenByUs)
                {
                    if (keep.Contains(id))
                    {
                        toShow.Add(id);
                    }
                }
                for (int i = 0; i < toShow.Count; i++)
                {
                    _doc.Objects.Show(toShow[i], true);
                    _hiddenByUs.Remove(toShow[i]);
                }

                // 隐藏其他当前可见对象
                ObjectEnumeratorSettings settings = new ObjectEnumeratorSettings();
                settings.VisibleFilter = true;
                settings.HiddenObjects = false;
                settings.IncludeGrips = false;
                settings.IncludeLights = false;
                settings.NormalObjects = true;
                settings.LockedObjects = false;

                List<Guid> toHide = new List<Guid>();
                foreach (RhinoObject obj in _doc.Objects.GetObjectList(settings))
                {
                    if (!keep.Contains(obj.Id) && !obj.IsHidden)
                    {
                        toHide.Add(obj.Id);
                    }
                }
                for (int i = 0; i < toHide.Count; i++)
                {
                    if (_doc.Objects.Hide(toHide[i], true))
                    {
                        _hiddenByUs.Add(toHide[i]);
                    }
                }
                _doc.Views.Redraw();
            }

            public void SetEnabled(bool enabled, Guid currentTargetId, ICollection<Guid> extraKeepIds)
            {
                if (_enabled == enabled)
                {
                    return;
                }
                _enabled = enabled;
                if (!enabled)
                {
                    RestoreAll();
                }
                else
                {
                    FocusOnly(currentTargetId, extraKeepIds);
                }
            }

            public void RestoreAll()
            {
                if (_doc == null || _hiddenByUs.Count == 0)
                {
                    return;
                }
                foreach (Guid id in _hiddenByUs)
                {
                    try
                    {
                        _doc.Objects.Show(id, true);
                    }
                    catch
                    {
                    }
                }
                _hiddenByUs.Clear();
                _doc.Views.Redraw();
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                RestoreAll();
            }
        }
    }
}

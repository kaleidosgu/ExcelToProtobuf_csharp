using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DragonBones;
using EnemyAssembly.Core;
using EnemyAssembly.Runtime;
using WMatrix = System.Windows.Media.Matrix;
using Point = System.Windows.Point;
using Transform = System.Windows.Media.Transform;

namespace EnemyAssembly.Editor;

/// <summary>绘制龙骨角色、骨骼、槽位及拖放预览，保存世界坐标下的命中信息。</summary>
public sealed class AssemblyCanvas : FrameworkElement {
    public AssetCatalog Catalog { get; set; } = null!;
    public SceneNode? Scene { get; set; }
    public Guid SelectedId { get; set; }
    public string SelectedJoint { get; set; } = "";
    public bool ShowBones { get; set; } = true;
    public bool ShowSlots { get; set; } = true;
    public event Action<Guid>? SelectionChanged;
    public event Action<Guid, string, AssetReference>? Attached;
    private readonly List<(Guid Node, string Name, Point Position)> hits = [];
    private readonly List<(Guid Node, Rect Bounds)> units = [];
    private readonly Dictionary<string, BitmapSource> crops = [];
    private Point? panStart;
    private Point? dragPoint;
    private AssetReference? dragAsset;
    private SceneNode? dragScene;
    private double zoom = 0.5;
    private Vector pan;
    private (Guid Node, string Name, Point Position)? hovered;
    /// <summary>注册画布缩放、平移、选择和拖放事件。</summary>
    public AssemblyCanvas() {
        Focusable = true;
        MouseWheel += (_, e) => { Point p = e.GetPosition(this); double old = zoom; zoom = Math.Clamp(zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15), .02, 8); pan = (Vector)p - ((Vector)p - pan) * (zoom / old); InvalidateVisual(); };
        MouseDown += (_, e) => {
            Focus(); Point p = e.GetPosition(this);
            if (e.MiddleButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed) { panStart = p; CaptureMouse(); }
            else { foreach (var unit in units.AsEnumerable().Reverse()) { if (unit.Bounds.Contains(p)) { SelectionChanged?.Invoke(unit.Node); break; } } }
        };
        MouseMove += (_, e) => { if (panStart is Point p) { Point next = e.GetPosition(this); pan += next - p; panStart = next; InvalidateVisual(); } };
        MouseUp += (_, _) => { panStart = null; ReleaseMouseCapture(); };
        DragOver += OnDragOver; DragLeave += (_, _) => ClearDrag(); Drop += OnDrop;
    }
    /// <summary>计算主体包围盒及当前装配范围，使组合居中显示。</summary>
    public void Fit() {
        if (Scene == null) { return; }
        Rect bounds = new(); bool found = false;
        CollectBounds(Scene, WMatrix.Identity);
        if (!found || bounds.Width < 1 || bounds.Height < 1) { bounds = new(-200, -200, 400, 400); }
        zoom = Math.Clamp(Math.Min(Math.Max(ActualWidth - 100, 100) / bounds.Width, Math.Max(ActualHeight - 100, 100) / bounds.Height), .02, 3);
        pan = new(ActualWidth / 2 - (bounds.X + bounds.Width / 2) * zoom, ActualHeight / 2 - (bounds.Y + bounds.Height / 2) * zoom);
        InvalidateVisual();
        void CollectBounds(SceneNode node, WMatrix transform) {
            DragonBones.Rectangle box = node.Armature.armatureData.aabb;
            Rect rect = new MatrixTransform(transform).TransformBounds(new Rect(box.x, box.y, Math.Max(1, box.width), Math.Max(1, box.height)));
            if (!found) { bounds = rect; found = true; } else { bounds.Union(rect); }
            foreach (SceneNode child in node.Children) { CollectBounds(child, ChildTransform(node, child.Model, transform)); }
        }
    }
    /// <summary>将原生矩阵转换为 WPF 矩阵。</summary>
    private static WMatrix ConvertMatrix(DragonBones.Matrix m) { return new(m.a, m.b, m.c, m.d, m.tx, m.ty); }
    /// <summary>按照槽位位置和配置初始朝向构造静态挂接矩阵，不继承父级缩放。</summary>
    private static WMatrix ChildTransform(SceneNode owner, AssemblyNode child, WMatrix parent) {
        Slot? slot = owner.Armature.GetSlot(child.SlotName);
        WMatrix local = slot == null ? WMatrix.Identity : ConvertMatrix(slot.globalTransformMatrix);
        Point position = parent.Transform(new Point(local.OffsetX, local.OffsetY));
        double angle = Math.Atan2(local.M12, local.M11) * 180 / Math.PI + Math.Atan2(parent.M12, parent.M11) * 180 / Math.PI + child.InitialAngle;
        if (child.Rotation == RotationKind.FollowParent) { angle = Math.Atan2(parent.M12, parent.M11) * 180 / Math.PI + child.InitialAngle; }
        WMatrix result = WMatrix.Identity; result.Rotate(angle); result.Translate(position.X, position.Y); return result;
    }
    /// <summary>绘制画布背景、角色和可交互节点。</summary>
    protected override void OnRender(DrawingContext dc) {
        base.OnRender(dc); hits.Clear(); units.Clear();
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 26, 41)), null, new Rect(RenderSize));
        Pen grid = new(new SolidColorBrush(Color.FromRgb(28, 43, 61)), 1);
        for (double x = pan.X % (100 * zoom); x < ActualWidth; x += 100 * zoom) { dc.DrawLine(grid, new(x, 0), new(x, ActualHeight)); }
        for (double y = pan.Y % (100 * zoom); y < ActualHeight; y += 100 * zoom) { dc.DrawLine(grid, new(0, y), new(ActualWidth, y)); }
        WMatrix view = new(zoom, 0, 0, zoom, pan.X, pan.Y);
        if (Scene != null) { DrawNode(dc, Scene, WMatrix.Identity, view); }
        if (dragPoint is Point cursor && dragScene != null) {
            WMatrix ghost = WMatrix.Identity;
            ghost.Translate((cursor.X - pan.X) / zoom, (cursor.Y - pan.Y) / zoom);
            dc.PushOpacity(.45); DrawNode(dc, dragScene, ghost, view, false); dc.Pop();
            if (hovered is { } target) { dc.DrawEllipse(null, new Pen(Brushes.LimeGreen, 3), target.Position, 14, 14); Label(dc, target.Name, target.Position + new Vector(16, -18), Brushes.LimeGreen); }
        }
    }
    /// <summary>绘制一个装配节点和它的递归子节点。</summary>
    private void DrawNode(DrawingContext dc, SceneNode node, WMatrix world, WMatrix view, bool interactive = true) {
        WMatrix total = world * view;
        dc.PushTransform(new MatrixTransform(total));
        BitmapSource? image = Catalog.Image(node.Model.Asset.Image);
        DrawArmature(dc, node.Armature, image);
        dc.Pop();
        DragonBones.Rectangle box = node.Armature.armatureData.aabb;
        Rect bounds = new MatrixTransform(total).TransformBounds(new Rect(box.x, box.y, Math.Max(10, box.width), Math.Max(10, box.height)));
        if (interactive) { units.Add((node.Model.Id, bounds)); }
        if (interactive && node.Model.Id == SelectedId) { dc.DrawRectangle(null, new Pen(Brushes.DeepSkyBlue, 1), bounds); }
        if (interactive && ShowBones) {
            foreach (Bone bone in node.Armature.GetBones()) {
                Point p = total.Transform(new Point(bone.globalTransformMatrix.tx, bone.globalTransformMatrix.ty));
                Brush color = SelectedJoint == "骨骼: " + bone.name && node.Model.Id == SelectedId ? Brushes.White : Brushes.CornflowerBlue;
                if (bone.parent != null) { dc.DrawLine(new Pen(color, 1.5), p, total.Transform(new Point(bone.parent.globalTransformMatrix.tx, bone.parent.globalTransformMatrix.ty))); }
                dc.DrawEllipse(color, null, p, 3, 3);
            }
        }
        if (interactive) {
            foreach (Slot slot in node.Armature.GetSlots()) {
                Point p = total.Transform(new Point(slot.globalTransformMatrix.tx, slot.globalTransformMatrix.ty));
                hits.Add((node.Model.Id, slot.name, p));
                if (ShowSlots) {
                    bool selected = node.Model.Id == SelectedId && SelectedJoint == "插槽: " + slot.name;
                    dc.DrawEllipse(selected ? Brushes.White : Brushes.Orange, new Pen(Brushes.Black, 1), p, selected ? 7 : 4, selected ? 7 : 4);
                    if (selected || node.Model.Id == SelectedId) { Label(dc, slot.name, p + new Vector(7, -15), Brushes.Orange); }
                }
            }
        }
        foreach (SceneNode child in node.Children) { DrawNode(dc, child, ChildTransform(node, child.Model, world), view, interactive); }
    }
    /// <summary>绘制原生图集切片、网格和嵌套骨架。</summary>
    private void DrawArmature(DrawingContext dc, Armature armature, BitmapSource? image) {
        foreach (PreviewSlot slot in armature.GetSlots().Cast<PreviewSlot>()) {
            if (!slot.IsVisible) { continue; }
            if (slot.childArmature != null) {
                dc.PushTransform(new MatrixTransform(ConvertMatrix(slot.globalTransformMatrix)));
                DrawArmature(dc, slot.childArmature, image); dc.Pop(); continue;
            }
            TextureData? texture = slot.Texture;
            if (texture == null || image == null) { continue; }
            BitmapSource crop = Crop(image, texture);
            dc.PushOpacity(Math.Clamp(slot.Tint.alphaMultiplier + slot.Tint.alphaOffset / 255.0, 0, 1));
            if (slot.IsMesh) {
                var geometry = slot.MeshGeometry();
                for (int i = 0; i < geometry.Triangles.Length; i += 3) {
                    Point[] src = new Point[3], dest = new Point[3];
                    for (int j = 0; j < 3; j++) { int index = geometry.Triangles[i + j] * 2; src[j] = new(geometry.Uvs[index] * crop.PixelWidth, geometry.Uvs[index + 1] * crop.PixelHeight); dest[j] = new(geometry.Points[index], geometry.Points[index + 1]); }
                    WMatrix source = new(src[1].X - src[0].X, src[1].Y - src[0].Y, src[2].X - src[0].X, src[2].Y - src[0].Y, src[0].X, src[0].Y);
                    if (!source.HasInverse) { continue; }
                    source.Invert();
                    WMatrix target = new(dest[1].X - dest[0].X, dest[1].Y - dest[0].Y, dest[2].X - dest[0].X, dest[2].Y - dest[0].Y, dest[0].X, dest[0].Y);
                    StreamGeometry clip = new(); using (StreamGeometryContext ctx = clip.Open()) { ctx.BeginFigure(dest[0], true, true); ctx.LineTo(dest[1], true, false); ctx.LineTo(dest[2], true, false); }
                    dc.PushClip(clip); dc.PushTransform(new MatrixTransform(source * target));
                    dc.DrawImage(crop, new Rect(0, 0, crop.PixelWidth, crop.PixelHeight)); dc.Pop(); dc.Pop();
                }
            } else {
                dc.PushTransform(new MatrixTransform(ConvertMatrix(slot.globalTransformMatrix)));
                dc.DrawImage(crop, new Rect(-slot.PivotX, -slot.PivotY, crop.PixelWidth, crop.PixelHeight)); dc.Pop();
            }
            dc.Pop();
        }
    }
    /// <summary>缓存图集切片，恢复旋转打包的纹理朝向。</summary>
    private BitmapSource Crop(BitmapSource image, TextureData texture) {
        DragonBones.Rectangle r = texture.region;
        string key = image.GetHashCode() + ":" + r.x + ":" + r.y + ":" + r.width + ":" + r.height + ":" + texture.rotated;
        if (crops.TryGetValue(key, out BitmapSource? result)) { return result; }
        result = new CroppedBitmap(image, new Int32Rect((int)r.x, (int)r.y, (int)r.width, (int)r.height));
        if (texture.rotated) { result = new TransformedBitmap(result, new RotateTransform(-90)); }
        result.Freeze(); crops[key] = result; return result;
    }
    /// <summary>绘制不随缩放变化的节点文字。</summary>
    private void Label(DrawingContext dc, string text, Point point, Brush color) { dc.DrawText(new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, color, VisualTreeHelper.GetDpi(this).PixelsPerDip), point); }
    /// <summary>查找距离光标最近且未占用的槽位，显示半透明拖放预览。</summary>
    private void OnDragOver(object sender, DragEventArgs e) {
        if (e.Data.GetData(typeof(AssetReference)) is not AssetReference asset) { e.Effects = DragDropEffects.None; return; }
        if (dragAsset != asset) { ClearDrag(); dragAsset = asset; dragScene = new(new AssemblyNode { Asset = asset }, Catalog); }
        dragPoint = e.GetPosition(this); hovered = null; double nearest = 24;
        foreach (var hit in hits) {
            SceneNode? owner = Scene?.Find(hit.Node);
            if (owner == null || owner.Model.Children.Any(n => n.SlotName == hit.Name)) { continue; }
            double distance = (hit.Position - dragPoint.Value).Length;
            if (distance < nearest) { nearest = distance; hovered = hit; }
        }
        e.Effects = hovered.HasValue ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; InvalidateVisual();
    }
    /// <summary>仅在有效槽位上建立挂接。</summary>
    private void OnDrop(object sender, DragEventArgs e) {
        if (hovered is { } hit && dragAsset != null) { Attached?.Invoke(hit.Node, hit.Name, dragAsset); }
        ClearDrag(); e.Handled = true;
    }
    /// <summary>释放临时预览实例。</summary>
    private void ClearDrag() { dragScene?.Dispose(); dragScene = null; dragAsset = null; dragPoint = null; hovered = null; InvalidateVisual(); }
}

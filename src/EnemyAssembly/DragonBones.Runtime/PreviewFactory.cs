using System.Text.Json;
using DragonBones;

namespace EnemyAssembly.Runtime;

/// <summary>将项目龙骨运行库连接到与显示框架无关的预览实例。</summary>
public sealed class PreviewFactory : BaseFactory {
    /// <summary>使用龙骨原生向下坐标系创建独立预览时钟。</summary>
    public PreviewFactory() { DragonBones.DragonBones.yDown = true; _dragonBones = new DragonBones.DragonBones(new PreviewProxy()); }
    /// <summary>读取原始 JSON 并转换为项目解析器所需的字典和列表。</summary>
    public static object ReadJson(string path) { using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path)); return ConvertJson(doc.RootElement); }
    /// <summary>递归转换 JSON 值，保留数字精度。</summary>
    private static object ConvertJson(JsonElement value) {
        return value.ValueKind switch {
            JsonValueKind.Object => value.EnumerateObject().ToDictionary(p => p.Name, p => ConvertJson(p.Value)),
            JsonValueKind.Array => value.EnumerateArray().Select(ConvertJson).ToList(),
            JsonValueKind.String => value.GetString(), JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.True => true, JsonValueKind.False => false, _ => null
        };
    }
    /// <summary>从骨架与可选图集构建指定名称的骨架。</summary>
    public Armature Load(string skeleton, string atlas, string armatureName = null) {
        string key = Path.GetFullPath(skeleton);
        DragonBonesData data = GetDragonBonesData(key);
        if (data == null) {
            if (Path.GetExtension(skeleton).Equals(".dbbin", StringComparison.OrdinalIgnoreCase)) {
                BinaryDataParser.jsonParseDelegate = json => { using JsonDocument doc = JsonDocument.Parse(json); return ConvertJson(doc.RootElement); };
                data = ParseDragonBonesData(File.ReadAllBytes(skeleton), key, 1);
            } else { data = ParseDragonBonesData(ReadJson(skeleton), key, 1); }
            if (data == null) { throw new InvalidDataException("不支持的龙骨资源：" + skeleton); }
            if (File.Exists(atlas)) { ParseTextureAtlasData((Dictionary<string, object>)ReadJson(atlas), null, key, 1); }
        }
        Armature result = BuildArmature(armatureName ?? data.armatureNames[0], key, null, key);
        if (result == null) { throw new InvalidDataException("无法构建骨架：" + armatureName); }
        result.AdvanceTime(0);
        return result;
    }
    /// <summary>创建不持有引擎纹理对象的图集。</summary>
    protected override TextureAtlasData _BuildTextureAtlasData(TextureAtlasData value, object texture) { return value ?? BaseObject.BorrowObject<PreviewAtlas>(); }
    /// <summary>创建骨架及其独立事件代理。</summary>
    protected override Armature _BuildArmature(BuildArmaturePackage package) {
        Armature result = BaseObject.BorrowObject<Armature>();
        PreviewProxy proxy = new(); result.Init(package.armature, proxy, proxy, _dragonBones); return result;
    }
    /// <summary>创建只提供计算结果的插槽。</summary>
    protected override Slot _BuildSlot(BuildArmaturePackage package, SlotData data, Armature armature) {
        PreviewSlot slot = BaseObject.BorrowObject<PreviewSlot>(); slot.Init(data, armature, new object(), new object()); return slot;
    }
}

public sealed class PreviewAtlas : TextureAtlasData {
    /// <summary>创建通用图集区域。</summary>
    public override TextureData CreateTexture() { return BaseObject.BorrowObject<PreviewTexture>(); }
}
public sealed class PreviewTexture : TextureData { }

public sealed class PreviewProxy : IArmatureProxy {
    public Armature armature { get; private set; }
    public Animation animation => armature?.animation;
    /// <summary>记录所属骨架。</summary>
    public void DBInit(Armature value) { armature = value; }
    /// <summary>清理所属骨架引用。</summary>
    public void DBClear() { armature = null; }
    /// <summary>由预览画布主动读取计算结果。</summary>
    public void DBUpdate() { }
    /// <summary>释放骨架实例。</summary>
    public void Dispose(bool disposeProxy) { armature?.Dispose(); }
    /// <summary>预览不订阅游戏事件。</summary>
    public bool HasDBEventListener(string type) { return false; }
    /// <summary>预览不执行游戏事件。</summary>
    public void DispatchDBEvent(string type, EventObject value) { }
    /// <summary>预览不注册游戏事件。</summary>
    public void AddDBEventListener(string type, ListenerDelegate<EventObject> listener) { }
    /// <summary>预览不注册游戏事件。</summary>
    public void RemoveDBEventListener(string type, ListenerDelegate<EventObject> listener) { }
}

/// <summary>保留原生插槽变换、可见性和纹理信息，交由 WPF 绘制。</summary>
public sealed class PreviewSlot : Slot {
    public TextureData Texture => _textureData;
    public float PivotX => _pivotX;
    public float PivotY => _pivotY;
    public bool IsVisible => _visible && parent.visible && displayIndex >= 0;
    public ColorTransform Tint => _colorTransform;
    public bool IsMesh => _deformVertices?.verticesData != null;
    /// <summary>导出蒙皮或普通网格的世界坐标和原始 UV。</summary>
    public (float[] Points, float[] Uvs, int[] Triangles) MeshGeometry() {
        VerticesData vertices = _deformVertices.verticesData;
        short[] ints = vertices.data.intArray; float[] floats = vertices.data.floatArray;
        int count = ints[vertices.offset], triangleCount = ints[vertices.offset + 1];
        int offset = ints[vertices.offset + 2]; if (offset < 0) { offset += 65536; }
        float[] points = new float[count * 2]; float[] uvs = new float[count * 2];
        Array.Copy(floats, offset + count * 2, uvs, 0, uvs.Length);
        int[] triangles = new int[triangleCount * 3];
        for (int i = 0; i < triangles.Length; i++) { triangles[i] = (ushort)ints[vertices.offset + 4 + i]; }
        WeightData weight = vertices.weight;
        if (weight == null) {
            for (int i = 0; i < points.Length; i += 2) {
                float x = floats[offset + i], y = floats[offset + i + 1];
                if (_deformVertices.vertices.Count > i + 1) { x += _deformVertices.vertices[i]; y += _deformVertices.vertices[i + 1]; }
                Matrix m = globalTransformMatrix;
                points[i] = m.a * x + m.c * y + m.tx; points[i + 1] = m.b * x + m.d * y + m.ty;
            }
        } else {
            int f = ints[weight.offset + 1]; if (f < 0) { f += 65536; }
            int b = weight.offset + 2 + weight.bones.Count, deform = 0;
            for (int i = 0; i < count; i++) {
                int influences = ints[b++];
                for (int j = 0; j < influences; j++) {
                    Bone bone = _deformVertices.bones[ints[b++]];
                    float w = floats[f++], x = floats[f++], y = floats[f++];
                    if (_deformVertices.vertices.Count > deform + 1) { x += _deformVertices.vertices[deform]; y += _deformVertices.vertices[deform + 1]; }
                    deform += 2;
                    if (bone == null) { continue; }
                    Matrix m = bone.globalTransformMatrix;
                    points[i * 2] += (m.a * x + m.c * y + m.tx) * w;
                    points[i * 2 + 1] += (m.b * x + m.d * y + m.ty) * w;
                }
            }
        }
        return (points, uvs, triangles);
    }
    /// <summary>显示对象由 WPF 管理。</summary>
    protected override void _InitDisplay(object value, bool retain) { }
    /// <summary>显示对象由 WPF 管理。</summary>
    protected override void _DisposeDisplay(object value, bool release) { }
    /// <summary>显示对象由 WPF 管理。</summary>
    protected override void _OnUpdateDisplay() { }
    /// <summary>显示顺序由画布读取。</summary>
    protected override void _AddDisplay() { }
    /// <summary>显示切换由画布读取。</summary>
    protected override void _ReplaceDisplay(object value) { }
    /// <summary>显示对象由 WPF 管理。</summary>
    protected override void _RemoveDisplay() { }
    /// <summary>显示顺序由画布读取。</summary>
    protected override void _UpdateZOrder() { }
    /// <summary>可见性由画布读取。</summary>
    internal override void _UpdateVisible() { }
    /// <summary>混合模式由画布读取。</summary>
    internal override void _UpdateBlendMode() { }
    /// <summary>颜色由画布读取。</summary>
    protected override void _UpdateColor() { }
    /// <summary>纹理由画布读取。</summary>
    protected override void _UpdateFrame() { }
    /// <summary>网格由画布主动求值。</summary>
    protected override void _UpdateMesh() { }
    /// <summary>变换由画布读取。</summary>
    protected override void _UpdateTransform() { }
    /// <summary>变换由画布读取。</summary>
    protected override void _IdentityTransform() { }
}

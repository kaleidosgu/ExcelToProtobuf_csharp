/****************************************************************************
 * Description: 敌人装配方案与独立校验。
 ****************************************************************************/
using System.Text.Json;

namespace EnemyAssembly.Core;

public enum ConnectionKind { TransformFollow, SpringJoint2D, PathFollow }
public enum RotationKind { Default, FollowParent, Independent, PathTangent }

public sealed class AssetReference {
    public string Skeleton { get; set; } = "";
    public string Atlas { get; set; } = "";
    public string Image { get; set; } = "";
    public string Armature { get; set; } = "";
    public string Name => Path.GetFileNameWithoutExtension(Skeleton).Replace("_ske", "");
    /// <summary>返回素材显示名称。</summary>
    public override string ToString() { return Name; }
}

public sealed class AssemblyNode {
    public Guid Id { get; set; } = Guid.NewGuid();
    public AssetReference Asset { get; set; } = new();
    public string SlotName { get; set; } = "";
    public uint UnitId { get; set; }
    public uint Level { get; set; } = 1;
    public ConnectionKind Connection { get; set; }
    public RotationKind Rotation { get; set; }
    public float InitialAngle { get; set; }
    public float AngleLimit { get; set; }
    public float SpringFrequency { get; set; } = 4;
    public float DampingRatio { get; set; } = 0.5f;
    public float SpringDistance { get; set; }
    public float FollowDistance { get; set; } = 1;
    public bool SelfAwareness { get; set; }
    public List<AssemblyNode> Children { get; set; } = [];
    /// <summary>返回层级中可读的素材和所属槽位。</summary>
    public override string ToString() { return string.IsNullOrEmpty(SlotName) ? Asset.Name : $"{SlotName} → {Asset.Name}"; }
}

public sealed class AssemblyDocument {
    public int Version { get; set; } = 1;
    public AssemblyNode? Root { get; set; }
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    /// <summary>生成可用于撤销和保存的方案文本。</summary>
    public string Serialize() { return JsonSerializer.Serialize(this, Options); }
    /// <summary>读取方案，拒绝未知版本及空结构。</summary>
    public static AssemblyDocument Parse(string json) {
        AssemblyDocument result = JsonSerializer.Deserialize<AssemblyDocument>(json, Options)
            ?? throw new InvalidDataException("方案为空。");
        if (result.Version != 1) { throw new InvalidDataException($"不支持方案版本 {result.Version}。"); }
        if (result.Root == null) { throw new InvalidDataException("方案缺少主体。"); }
        return result;
    }
    /// <summary>完整遍历装配节点，保护异常外部文件。</summary>
    public IEnumerable<AssemblyNode> Nodes() {
        if (Root == null) { yield break; }
        Stack<AssemblyNode> pending = new(); pending.Push(Root);
        HashSet<Guid> visited = [];
        while (pending.Count > 0) {
            AssemblyNode node = pending.Pop();
            if (!visited.Add(node.Id)) { throw new InvalidDataException("节点 ID 重复或存在循环引用。"); }
            if (visited.Count > 512) { throw new InvalidDataException("装配超过 512 个单位。"); }
            yield return node;
            foreach (AssemblyNode child in node.Children) { pending.Push(child); }
        }
    }
    /// <summary>按游戏现有预算和参数边界校验方案；素材槽位由调用方提供。</summary>
    public List<string> Validate(Func<AssetReference, IReadOnlySet<string>> slots) {
        List<string> errors = [];
        if (Root == null) { errors.Add("请选择主体敌人。"); return errors; }
        HashSet<Guid> visited = []; int count = 0;
        Visit(Root, 0);
        return errors;
        void Visit(AssemblyNode node, int depth) {
            if (!visited.Add(node.Id)) { errors.Add("节点 ID 重复或存在循环引用。"); return; }
            if (++count > 512) { if (count == 513) { errors.Add("装配超过 512 个单位。"); } return; }
            if (depth > 32) { errors.Add("装配超过 32 层子级。"); return; }
            if (!File.Exists(node.Asset.Skeleton)) { errors.Add($"缺少骨架：{node.Asset.Skeleton}"); return; }
            if (!Enum.IsDefined(node.Connection) || !Enum.IsDefined(node.Rotation)) { errors.Add($"{node}：连接或旋转模式无效。"); }
            if (!float.IsFinite(node.InitialAngle) || !float.IsFinite(node.AngleLimit)) { errors.Add($"{node}：角度必须为有限数值。"); }
            if (node.Rotation == RotationKind.PathTangent && node.Connection != ConnectionKind.PathFollow) { errors.Add($"{node}：沿轨迹转向必须使用轨迹连接。"); }
            if (node.Connection == ConnectionKind.SpringJoint2D &&
                (!float.IsFinite(node.SpringFrequency) || node.SpringFrequency < 0 || node.SpringFrequency > 1000000 ||
                !float.IsFinite(node.DampingRatio) || node.DampingRatio < 0 || node.DampingRatio > 1 ||
                !float.IsFinite(node.SpringDistance) || node.SpringDistance < 0)) { errors.Add($"{node}：弹簧参数无效。"); }
            if (node.Connection == ConnectionKind.PathFollow && (!float.IsFinite(node.FollowDistance) || node.FollowDistance <= 0)) { errors.Add($"{node}：路径间距必须大于 0。"); }
            IReadOnlySet<string> available;
            try { available = slots(node.Asset); } catch (Exception ex) { errors.Add($"{node}：{ex.Message}"); return; }
            HashSet<string> occupied = [];
            foreach (AssemblyNode child in node.Children) {
                if (!available.Contains(child.SlotName)) { errors.Add($"{node}：不存在槽位 {child.SlotName}。"); }
                if (!occupied.Add(child.SlotName)) { errors.Add($"{node}：槽位 {child.SlotName} 重复占用。"); }
                Visit(child, depth + 1);
            }
        }
    }
}

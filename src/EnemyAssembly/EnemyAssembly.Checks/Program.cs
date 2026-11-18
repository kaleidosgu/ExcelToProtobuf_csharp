using System.Text.Json;
using DragonBones;
using EnemyAssembly.Core;
using EnemyAssembly.Runtime;

string root = args.Length > 0 ? args[0] : throw new ArgumentException("传入包含骨架和图集的素材目录。");
int checks = 0, failures = 0, meshes = 0, slots = 0;
string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
Dictionary<string, string[]> names = files.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
    .ToDictionary(g => g.Key!, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
PreviewFactory factory = new();
AssetReference? sample = null;
foreach (string skeleton in files.Where(p => p.EndsWith("_ske.json", StringComparison.OrdinalIgnoreCase))) {
    try {
        string stem = Path.GetFileNameWithoutExtension(skeleton)[..^4];
        string atlas = names.TryGetValue(stem + "_tex.json", out string[]? paths) && paths.Length == 1 ? paths[0] : "";
        using JsonDocument source = JsonDocument.Parse(File.ReadAllText(skeleton));
        foreach (JsonElement raw in source.RootElement.GetProperty("armature").EnumerateArray()) {
            string armatureName = raw.GetProperty("name").GetString()!;
            Armature armature = factory.Load(skeleton, atlas, armatureName);
            try {
                Assert(armature.GetBones().Count == raw.GetProperty("bone").GetArrayLength(), "骨骼数量与源文件一致");
                Assert(armature.GetSlots().Count == raw.GetProperty("slot").GetArrayLength(), "槽位数量与源文件一致");
                Assert(raw.GetProperty("slot").EnumerateArray().All(s => armature.GetSlot(s.GetProperty("name").GetString()) != null), "保留全部源槽位名称");
                slots += armature.GetSlots().Count;
                foreach (string animation in armature.animation.animationNames.ToList()) {
                    armature.animation.Play(animation);
                    for (int frame = 0; frame < 12; frame++) {
                        armature.AdvanceTime(1f / 24);
                        foreach (PreviewSlot slot in armature.GetSlots().Cast<PreviewSlot>()) {
                            Assert(float.IsFinite(slot.globalTransformMatrix.tx) && float.IsFinite(slot.globalTransformMatrix.ty), "槽位坐标有限");
                            if (slot.IsMesh && slot.Texture != null) {
                                var mesh = slot.MeshGeometry(); meshes++;
                                Assert(mesh.Points.All(float.IsFinite) && mesh.Uvs.All(float.IsFinite), "网格坐标有限");
                                Assert(mesh.Triangles.All(i => i >= 0 && i * 2 < mesh.Points.Length), "三角形索引有效");
                            }
                        }
                    }
                }
                sample ??= new() { Skeleton = skeleton, Atlas = atlas, Armature = armatureName };
                Console.WriteLine($"PASS {stem}/{armatureName}: {armature.GetBones().Count} bones, {armature.GetSlots().Count} slots");
            } finally { armature.Dispose(); }
        }
    } catch (Exception ex) { failures++; Console.WriteLine($"FAIL {skeleton}: {ex}"); }
}
if (sample != null) {
    AssemblyDocument document = new() { Root = new() { Asset = sample, UnitId = 1 } };
    IReadOnlySet<string> available = SlotNames(sample);
    Assert(document.Validate(SlotNames).Count == 0, "有效方案通过");
    if (available.Count > 0) {
        string slotName = available.First();
        document.Root.Children.Add(new() { Asset = sample, SlotName = slotName, UnitId = 2 });
        Assert(document.Validate(SlotNames).Count == 0, "同型号重复挂载合法");
        string serialized = document.Serialize();
        AssemblyDocument restored = AssemblyDocument.Parse(serialized);
        Assert(restored.Serialize() == serialized, "方案完整往返保存");
        document.Root.Children.Add(new() { Asset = sample, SlotName = slotName });
        Assert(document.Validate(SlotNames).Any(e => e.Contains("重复占用")), "拒绝重复槽位");
        document.Root.Children.RemoveAt(1);
        AssemblyNode child = document.Root.Children[0];
        child.Rotation = RotationKind.PathTangent;
        Assert(document.Validate(SlotNames).Any(e => e.Contains("沿轨迹")), "拒绝非法旋转连接组合");
        child.Connection = ConnectionKind.PathFollow; child.FollowDistance = 0;
        Assert(document.Validate(SlotNames).Any(e => e.Contains("路径间距")), "拒绝零路径间距");
        child.FollowDistance = 1; child.Rotation = RotationKind.Default; child.Connection = ConnectionKind.SpringJoint2D;
        child.SpringFrequency = 0;
        Assert(document.Validate(SlotNames).Count == 0, "弹簧频率 0 保留为合法值");
        child.DampingRatio = float.NaN;
        Assert(document.Validate(SlotNames).Any(e => e.Contains("弹簧参数")), "拒绝非有限参数");
        child.DampingRatio = .5f; child.SlotName = "__missing_slot__";
        Assert(document.Validate(SlotNames).Any(e => e.Contains("不存在槽位")), "拒绝不存在的槽位");
        child.SlotName = slotName; child.Id = document.Root.Id;
        Assert(document.Validate(SlotNames).Any(e => e.Contains("循环")), "拒绝重复 ID");
    }
} else { failures++; Console.WriteLine("FAIL 未加载任何素材"); }
Console.WriteLine($"Checks={checks}; Failures={failures}; Slots={slots}; MeshSamples={meshes}");
Environment.ExitCode = failures == 0 ? 0 : 1;

/// <summary>记录断言，失败时抛出可定位异常。</summary>
void Assert(bool condition, string message) { checks++; if (!condition) { throw new InvalidOperationException(message); } }
/// <summary>通过原生运行库获取槽位名称。</summary>
IReadOnlySet<string> SlotNames(AssetReference asset) { Armature armature = factory.Load(asset.Skeleton, asset.Atlas, asset.Armature); try { return armature.GetSlots().Select(s => s.name).ToHashSet(); } finally { armature.Dispose(); } }

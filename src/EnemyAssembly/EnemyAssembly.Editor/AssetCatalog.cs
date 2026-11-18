using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;
using DragonBones;
using EnemyAssembly.Core;
using EnemyAssembly.Runtime;

namespace EnemyAssembly.Editor;

public sealed class AssetCatalog {
    public PreviewFactory Factory { get; } = new();
    private readonly Dictionary<string, BitmapSource> images = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>扫描指定目录并按同名骨架、图集、纹理建立素材引用。</summary>
    public static List<AssetReference> Scan(string root) {
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories);
        Dictionary<string, List<string>> byName = files.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key!, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        List<AssetReference> result = [];
        foreach (string skeleton in files.Where(p => p.EndsWith("_ske.json", StringComparison.OrdinalIgnoreCase) || p.EndsWith("_ske.dbbin", StringComparison.OrdinalIgnoreCase))) {
            string stem = Path.GetFileNameWithoutExtension(skeleton)[..^4];
            string Find(string name) {
                string beside = Path.Combine(Path.GetDirectoryName(skeleton)!, name);
                if (File.Exists(beside)) { return beside; }
                if (!byName.TryGetValue(name, out List<string>? matches)) { return ""; }
                if (matches.Count != 1) { return ""; }
                return matches[0];
            }
            string atlas = Find(stem + "_tex.json");
            string image = Find(stem + "_tex.png");
            if (File.Exists(atlas)) {
                using JsonDocument json = JsonDocument.Parse(File.ReadAllText(atlas));
                if (json.RootElement.TryGetProperty("imagePath", out JsonElement imagePath)) {
                    string named = Find(Path.GetFileName(imagePath.GetString() ?? ""));
                    if (!string.IsNullOrEmpty(named)) { image = named; }
                }
            }
            result.Add(new() { Skeleton = skeleton, Atlas = atlas, Image = image });
        }
        return result.OrderBy(a => a.Name).ToList();
    }
    /// <summary>创建独立骨架实例供装配节点使用。</summary>
    public Armature Build(AssetReference asset) { return Factory.Load(asset.Skeleton, asset.Atlas, string.IsNullOrEmpty(asset.Armature) ? null : asset.Armature); }
    /// <summary>读取位图且关闭文件流，避免编辑器锁定素材文件。</summary>
    public BitmapSource? Image(string path) {
        if (!File.Exists(path)) { return null; }
        if (images.TryGetValue(path, out BitmapSource? value)) { return value; }
        BitmapImage bitmap = new(); bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(path); bitmap.EndInit(); bitmap.Freeze(); images[path] = bitmap; return bitmap;
    }
    /// <summary>查询真实运行库解析出的槽位名称，释放临时实例。</summary>
    public IReadOnlySet<string> Slots(AssetReference asset) {
        Armature armature = Build(asset);
        try { return armature.GetSlots().Select(s => s.name).ToHashSet(); }
        finally { armature.Dispose(); }
    }
}

public sealed class SceneNode : IDisposable {
    public AssemblyNode Model { get; }
    public Armature Armature { get; }
    public List<SceneNode> Children { get; } = [];
    /// <summary>根据已验证的方案构建预览树。</summary>
    public SceneNode(AssemblyNode model, AssetCatalog catalog) {
        Model = model; Armature = catalog.Build(model.Asset);
        try { foreach (AssemblyNode child in model.Children) { Children.Add(new(child, catalog)); } }
        catch { Dispose(); throw; }
    }
    /// <summary>释放分支的所有龙骨实例。</summary>
    public void Dispose() { foreach (SceneNode child in Children) { child.Dispose(); } Armature.Dispose(); }
    /// <summary>在装配树中查找目标实例。</summary>
    public SceneNode? Find(Guid id) { return Model.Id == id ? this : Children.Select(n => n.Find(id)).FirstOrDefault(n => n != null); }
    /// <summary>推进主体、内嵌骨架和装配分支的动画。</summary>
    public void Advance(float delta) { Armature.AdvanceTime(delta); foreach (SceneNode child in Children) { child.Advance(delta); } }
}

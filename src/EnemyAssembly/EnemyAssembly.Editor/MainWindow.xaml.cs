using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DragonBones;
using EnemyAssembly.Core;
using Microsoft.Win32;

namespace EnemyAssembly.Editor;

public partial class MainWindow : Window {
    private readonly AssetCatalog catalog = new();
    private AssemblyDocument document = new();
    private List<AssetReference> library = [];
    private readonly Stack<string> undo = new();
    private readonly Stack<string> redo = new();
    private AssemblyNode? selected;
    private string? documentPath;
    private string savedState = "";
    private bool playing;
    private readonly DispatcherTimer timer;
    private DateTime lastTick;
    /// <summary>初始化工作区和动画更新，注册只操作当前方案的交互。</summary>
    public MainWindow() {
        InitializeComponent();
        Connection.ItemsSource = new[] { "固定跟随", "弹簧连接", "轨迹跟随" };
        Rotation.ItemsSource = new[] { "原有逻辑", "跟随父级", "独立旋转", "沿轨迹转向" };
        Viewport.Catalog = catalog;
        Viewport.SelectionChanged += Select;
        Viewport.Attached += Attach;
        savedState = document.Serialize();
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000.0 / 30) };
        timer.Tick += (_, _) => {
            DateTime now = DateTime.UtcNow;
            if (playing && Viewport.Scene != null) { Viewport.Scene.Advance((float)Math.Min(.1, (now - lastTick).TotalSeconds)); Viewport.InvalidateVisual(); }
            lastTick = now;
        };
        lastTick = DateTime.UtcNow; timer.Start();
        Closing += OnClosing;
        Closed += (_, _) => { timer.Stop(); Viewport.Scene?.Dispose(); catalog.Factory.Clear(); };
        Loaded += async (_, _) => {
            string[] args = Environment.GetCommandLineArgs();
            string? folder = args.Skip(1).FirstOrDefault(Directory.Exists);
            if (folder != null) { await LoadLibrary(folder); }
        };
    }
    /// <summary>集中显示异常，保留异常详情供定位。</summary>
    private void Report(Exception ex) { Messages.ItemsSource = new[] { ex.ToString() }; Status.Text = ex.Message; }
    /// <summary>选择目录并导入资源。</summary>
    private async void ImportFolder(object sender, RoutedEventArgs e) {
        OpenFolderDialog dialog = new() { Title = "选择包含骨架、图集和 PNG 的公共素材目录" };
        if (dialog.ShowDialog() == true) { await LoadLibrary(dialog.FolderName); }
    }
    /// <summary>后台扫描资源，保留当前装配方案。</summary>
    private async Task LoadLibrary(string root) {
        try {
            Status.Text = "正在扫描 " + root;
            library = await Task.Run(() => AssetCatalog.Scan(root)); Filter();
            Messages.ItemsSource = library.Where(a => !File.Exists(a.Atlas) || !File.Exists(a.Image))
                .Select(a => $"{a.Name}：缺少或存在同名图集/PNG，请将资源放在同目录。").ToList();
            Status.Text = $"已发现 {library.Count} 个素材。选择素材后设为主体，再拖入其他素材到橙色插槽。";
        } catch (Exception ex) { Report(ex); }
    }
    /// <summary>根据搜索文本刷新素材列表。</summary>
    private void Filter() { Assets.ItemsSource = library.Where(a => a.Name.Contains(Search.Text, StringComparison.OrdinalIgnoreCase)).ToList(); }
    /// <summary>响应素材搜索。</summary>
    private void SearchChanged(object sender, TextChangedEventArgs e) { if (Assets != null) { Filter(); } }
    /// <summary>检查未保存改动，避免替换和关闭造成方案丢失。</summary>
    private bool ConfirmDiscard() {
        if (document.Serialize() == savedState) { return true; }
        MessageBoxResult result = MessageBox.Show(this, "当前方案有未保存修改。是否保存？", "敌人组合", MessageBoxButton.YesNoCancel);
        if (result == MessageBoxResult.Cancel) { return false; }
        return result == MessageBoxResult.No || Save();
    }
    /// <summary>设定素材为新方案主体。</summary>
    private void SetRoot(object sender, RoutedEventArgs e) {
        if (Assets.SelectedItem is not AssetReference asset || !ConfirmDiscard()) { return; }
        try {
            AssemblyDocument next = new() { Root = new() { Asset = asset } };
            Commit(next); documentPath = null; Select(document.Root!.Id); Viewport.Fit();
        } catch (Exception ex) { Report(ex); }
    }
    /// <summary>先构建候选预览，成功后提交方案并记录撤销状态。</summary>
    private void Commit(AssemblyDocument next) {
        List<string> errors = next.Validate(catalog.Slots);
        if (errors.Count > 0) { throw new InvalidDataException(string.Join(Environment.NewLine, errors)); }
        SceneNode scene = new(next.Root!, catalog);
        undo.Push(document.Serialize()); redo.Clear(); document = next;
        Viewport.Scene?.Dispose(); Viewport.Scene = scene;
        Refresh();
    }
    /// <summary>克隆当前方案以进行事务式修改。</summary>
    private AssemblyDocument Clone() { return AssemblyDocument.Parse(document.Serialize()); }
    /// <summary>将素材挂到选定的有效槽位。</summary>
    private void Attach(Guid parentId, string slot, AssetReference asset) {
        try {
            AssemblyDocument next = Clone(); AssemblyNode parent = next.Nodes().Single(n => n.Id == parentId);
            if (parent.Children.Any(n => n.SlotName == slot)) { throw new InvalidDataException("该插槽已占用。"); }
            AssemblyNode child = new() { Asset = asset, SlotName = slot }; parent.Children.Add(child);
            Commit(next); Select(child.Id);
        } catch (Exception ex) { Report(ex); }
    }
    /// <summary>拖出当前素材；画布负责命中槽位。</summary>
    private void AssetDrag(object sender, MouseEventArgs e) {
        if (e.LeftButton != MouseButtonState.Pressed || Assets.SelectedItem is not AssetReference asset) { return; }
        try { DragDrop.DoDragDrop(Assets, new DataObject(typeof(AssetReference), asset), DragDropEffects.Copy); }
        catch (Exception ex) { Report(ex); }
    }
    /// <summary>重建层级树和属性内容。</summary>
    private void Refresh() {
        Hierarchy.Items.Clear();
        if (document.Root != null) { Hierarchy.Items.Add(Tree(document.Root)); }
        Select(selected != null && document.Nodes().Any(n => n.Id == selected.Id) ? selected.Id : document.Root?.Id ?? Guid.Empty);
        Status.Text = $"{document.Root?.Asset.Name ?? "未选择主体"} · {document.Nodes().Count()} 个单位 · 静态装配预览";
        Messages.ItemsSource = Validate(); Viewport.InvalidateVisual();
    }
    /// <summary>递归创建带稳定节点标识的装配树。</summary>
    private TreeViewItem Tree(AssemblyNode node) {
        TreeViewItem item = new() { Header = node.ToString(), Tag = node.Id, IsExpanded = true };
        System.Windows.Automation.AutomationProperties.SetAutomationId(item, "Node_" + node.Id);
        foreach (AssemblyNode child in node.Children) { item.Items.Add(Tree(child)); }
        return item;
    }
    /// <summary>从装配树选择节点。</summary>
    private void NodeSelected(object sender, RoutedPropertyChangedEventArgs<object> e) { if (e.NewValue is TreeViewItem { Tag: Guid id }) { Select(id); } }
    /// <summary>显示选中节点的连接参数和真实骨架节点。</summary>
    private void Select(Guid id) {
        selected = document.Nodes().FirstOrDefault(n => n.Id == id); Viewport.SelectedId = id;
        SelectedName.Text = selected?.ToString() ?? "未选择单位";
        SceneNode? scene = Viewport.Scene?.Find(id);
        Joints.ItemsSource = scene?.Armature.GetBones().Select(b => "骨骼: " + b.name)
            .Concat(scene.Armature.GetSlots().Select(s => "插槽: " + s.name)).ToList();
        if (selected != null) {
            UnitId.Text = selected.UnitId.ToString(); Level.Text = selected.Level.ToString();
            Connection.SelectedIndex = (int)selected.Connection; Rotation.SelectedIndex = (int)selected.Rotation;
            InitialAngle.Text = Number(selected.InitialAngle); AngleLimit.Text = Number(selected.AngleLimit);
            Frequency.Text = Number(selected.SpringFrequency); Damping.Text = Number(selected.DampingRatio);
            Distance.Text = Number(selected.SpringDistance); FollowDistance.Text = Number(selected.FollowDistance);
            SelfAware.IsChecked = selected.SelfAwareness;
        }
        Animations.ItemsSource = scene?.Armature.animation.animationNames;
        Viewport.InvalidateVisual();
    }
    /// <summary>使用固定文化格式显示浮点参数。</summary>
    private static string Number(float value) { return value.ToString(CultureInfo.InvariantCulture); }
    /// <summary>解析用户输入并拒绝无穷值。</summary>
    private static float Read(TextBox box) { if (!float.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) || !float.IsFinite(value)) { throw new InvalidDataException("参数必须为有限数字：" + box.Text); } return value; }
    /// <summary>事务式应用属性，验证失败时保留原方案。</summary>
    private void ApplyProperties(object sender, RoutedEventArgs e) {
        if (selected == null) { return; }
        try {
            Guid id = selected.Id; AssemblyDocument next = Clone(); AssemblyNode node = next.Nodes().Single(n => n.Id == id);
            node.UnitId = uint.Parse(UnitId.Text); node.Level = uint.Parse(Level.Text);
            node.Connection = (ConnectionKind)Connection.SelectedIndex; node.Rotation = (RotationKind)Rotation.SelectedIndex;
            node.InitialAngle = Read(InitialAngle); node.AngleLimit = Read(AngleLimit); node.SpringFrequency = Read(Frequency);
            node.DampingRatio = Read(Damping); node.SpringDistance = Read(Distance); node.FollowDistance = Read(FollowDistance);
            node.SelfAwareness = SelfAware.IsChecked == true; Commit(next); Select(id);
        } catch (Exception ex) { Report(ex); }
    }
    /// <summary>删除选中子分支；主体通过设为主体操作替换。</summary>
    private void DeleteNode(object sender, RoutedEventArgs e) {
        if (selected == null || selected == document.Root) { return; }
        try { AssemblyDocument next = Clone(); foreach (AssemblyNode node in next.Nodes().ToList()) { node.Children.RemoveAll(n => n.Id == selected.Id); } Commit(next); }
        catch (Exception ex) { Report(ex); }
    }
    /// <summary>高亮骨骼或槽位。</summary>
    private void JointSelected(object sender, SelectionChangedEventArgs e) { Viewport.SelectedJoint = Joints.SelectedItem as string ?? ""; Viewport.InvalidateVisual(); }
    /// <summary>更新骨骼和槽位覆盖层。</summary>
    private void OverlayChanged(object sender, RoutedEventArgs e) { if (Viewport == null) { return; } Viewport.ShowBones = ShowBones.IsChecked == true; Viewport.ShowSlots = ShowSlots?.IsChecked == true; Viewport.InvalidateVisual(); }
    /// <summary>使整个装配适应画布。</summary>
    private void FitView(object sender, RoutedEventArgs e) { Viewport.Fit(); }
    /// <summary>开始或暂停动画，物理行为不参与预览。</summary>
    private void TogglePlayback(object sender, RoutedEventArgs e) {
        playing = !playing;
        if (playing && selected != null) { SceneNode? scene = Viewport.Scene?.Find(selected.Id); if (scene?.Armature.animation.isPlaying == false) { scene.Armature.animation.Play(Animations.SelectedItem as string); } }
    }
    /// <summary>逐帧推进当前装配动画。</summary>
    private void StepFrame(object sender, RoutedEventArgs e) { playing = false; Viewport.Scene?.Advance(1f / 24); Viewport.InvalidateVisual(); }
    /// <summary>选择动画并回到起始帧。</summary>
    private void AnimationChanged(object sender, SelectionChangedEventArgs e) {
        if (selected != null && Animations.SelectedItem is string name) { Viewport.Scene?.Find(selected.Id)?.Armature.animation.Play(name); Viewport.Scene?.Advance(0); Viewport.InvalidateVisual(); }
    }
    /// <summary>返回校验结果以及静态预览的明确限制。</summary>
    private List<string> Validate() {
        List<string> messages = document.Validate(catalog.Slots);
        if (messages.Count == 0) { messages.Add("装配结构校验通过。"); }
        foreach (AssemblyNode node in document.Nodes()) {
            if (!File.Exists(node.Asset.Image)) { messages.Add(node + "：缺少纹理，仅显示节点。"); }
            if (node.UnitId == 0) { messages.Add(node + "：尚未关联游戏单位 ID，当前仅可保存编辑方案。"); }
        }
        messages.Add("预览支持骨架/图集/蒙皮；颜色偏移和特殊混合效果尚未与 Unity 对齐。");
        messages.Add("弹簧、轨迹、AI 转向及死亡脱离需要 Unity 实机验证；当前不导出游戏配置。");
        return messages;
    }
    /// <summary>显示当前方案的校验信息。</summary>
    private void ValidateDocument(object sender, RoutedEventArgs e) { try { Messages.ItemsSource = Validate(); } catch (Exception ex) { Report(ex); } }
    /// <summary>在方案保存和读取时转换资源相对路径。</summary>
    private static void MapPaths(AssemblyDocument doc, string folder, bool absolute) {
        foreach (AssemblyNode node in doc.Nodes()) {
            node.Asset = new AssetReference { Skeleton = Map(node.Asset.Skeleton), Atlas = Map(node.Asset.Atlas), Image = Map(node.Asset.Image), Armature = node.Asset.Armature };
        }
        string Map(string path) { return string.IsNullOrEmpty(path) ? "" : absolute ? Path.GetFullPath(path, folder) : Path.GetRelativePath(folder, path); }
    }
    /// <summary>保存方案到临时文件并原子替换目标，失败时保留旧文件。</summary>
    private bool Save() {
        if (document.Root == null) { return false; }
        SaveFileDialog dialog = new() { Filter = "敌人组合方案|*.enemyassembly.json", FileName = documentPath ?? "新敌人.enemyassembly.json" };
        if (dialog.ShowDialog() != true) { return false; }
        try {
            AssemblyDocument copy = Clone(); MapPaths(copy, Path.GetDirectoryName(dialog.FileName)!, false);
            string temporary = dialog.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllText(temporary, copy.Serialize()); File.Move(temporary, dialog.FileName, true); }
            finally { if (File.Exists(temporary)) { File.Delete(temporary); } }
            documentPath = dialog.FileName; savedState = document.Serialize(); Status.Text = "已保存：" + documentPath; return true;
        } catch (Exception ex) { Report(ex); return false; }
    }
    /// <summary>保存当前方案。</summary>
    private void SaveDocument(object sender, RoutedEventArgs e) { Save(); }
    /// <summary>读取并验证方案，成功后才替换当前编辑状态。</summary>
    private void OpenDocument(object sender, RoutedEventArgs e) {
        if (!ConfirmDiscard()) { return; }
        OpenFileDialog dialog = new() { Filter = "敌人组合方案|*.enemyassembly.json|JSON|*.json" };
        if (dialog.ShowDialog() != true) { return; }
        try {
            AssemblyDocument next = AssemblyDocument.Parse(File.ReadAllText(dialog.FileName)); MapPaths(next, Path.GetDirectoryName(dialog.FileName)!, true);
            Commit(next); documentPath = dialog.FileName; savedState = document.Serialize(); undo.Clear(); redo.Clear(); Viewport.Fit();
        } catch (Exception ex) { Report(ex); }
    }
    /// <summary>恢复撤销或重做状态，包括空工作区。</summary>
    private void Restore(Stack<string> from, Stack<string> to) {
        if (from.Count == 0) { return; }
        try {
            string state = from.Peek();
            AssemblyDocument next = System.Text.Json.JsonSerializer.Deserialize<AssemblyDocument>(state)!;
            SceneNode? scene = next.Root == null ? null : new(next.Root, catalog);
            to.Push(document.Serialize()); from.Pop(); document = next;
            Viewport.Scene?.Dispose(); Viewport.Scene = scene; Refresh();
        } catch (Exception ex) { Report(ex); }
    }
    /// <summary>撤销上一次装配操作。</summary>
    private void Undo(object sender, RoutedEventArgs e) { Restore(undo, redo); }
    /// <summary>重做已撤销的操作。</summary>
    private void Redo(object sender, RoutedEventArgs e) { Restore(redo, undo); }
    /// <summary>关闭前处理未保存修改。</summary>
    private void OnClosing(object? sender, CancelEventArgs e) { e.Cancel = !ConfirmDiscard(); }
}

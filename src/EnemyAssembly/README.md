# GunCross 敌人插槽组合编辑器

独立 WPF 原型，.NET 9 SDK / Windows。此阶段不修改 Unity 项目或正式 Excel 配置。

## 启动

```powershell
dotnet run --project EnemyAssembly.Editor -- "D:\GameProjects\dark-side\ProjectGunCross\Assets\AARes"
```

也可启动后点击“导入素材目录”。选择包含骨架、图集 JSON 和 PNG 的公共目录；同名冲突时请把配套文件放在骨架旁边。

选择素材 → 设为主体 → 从素材列表拖到画布橙色插槽（绿色高亮表示有效）→ 松开挂接。
滚轮缩放，鼠标中键/右键平移；右侧可选骨骼与插槽进行高亮。
属性修改后点击“应用属性”。支持删除分支、撤销、重做、校验、保存和重新打开。
方案使用 `.enemyassembly.json`，资源路径相对于方案文件保存；发布给其他人时也需提供对应素材。

## 当前支持

- 复用游戏 DragonBones 5.6.300 的非 Unity C# 运行库（包含旧版 JSON 解析）。
- 骨骼/插槽树、图集透明图片、普通网格、蒙皮网格、嵌套骨架及动画计算。
- 插槽递归装配，连接与旋转参数编辑；重复槽位、缺失槽位、数量及深度保护。
- 相对路径方案保存/恢复，未保存提示及撤销重做。
- 稳定的常规控件 AutomationId，供 WpfBuddy 检查；画布节点另在节点列表中呈现。

## 边界与后续

- 第一阶段为静态装配编辑原型，不是完整游戏运行环境。
- 弹簧和轨迹连接静态摆在锚点上；AI、实际物理、死亡脱离由 Unity 验证。
- 源资源像素坐标直接显示，尚未读取 Prefab 缩放、翻转、材质和单位配置绑定。
- 颜色偏移、RGB 变色和特殊混合模式尚未与 Unity 对齐；图集旋转、裁剪和复杂素材需要继续视觉对照。
- 目前每个素材默认使用第一个骨架。模型保留 Armature 字段，多骨架选择 UI 待补。
- 单位 ID/等级可手动填写，尚未读取正式单位表；不生成五张游戏配置表，不接入玩家方案加载。
- 自定义骨骼挂点、连接配置复用 ID 和插槽组 ID 分配需在游戏配置接入阶段实现。

## 验证

```powershell
dotnet build EnemyAssembly.Editor -c Release
dotnet run --project EnemyAssembly.Checks -c Release -- "D:\GameProjects\dark-side\ProjectGunCross\Assets\AARes\DragonBoneRes"
```

检查程序验证实际资源的骨骼/槽位数量与名称、动画推进、网格坐标和索引，以及装配保存往返和非法组合。
WpfBuddy 可连接进程 `EnemyAssembly.Editor`，检查 `EnemyAssemblyWindow`、`AssetLibrary`、`AssemblyHierarchy`、`JointList` 等控件。

## 第三方来源

`DragonBones.Runtime/Vendor` 来自 GunCross 的 `Assets/Scripts/DragonBones/src/DragonBones` 非 Unity 部分，保留 MIT 文件头。
适配仅移除 BaseFactory 未使用的 Unity Material 字典、Unity using、Unity 对象诊断，并将项目日志转为 .NET Trace。
MiniJSON 来自游戏 `Assets/Scripts/3rdParty/MiniJSON.cs`，保留原许可证。
游戏源码与资源均未修改。更新运行库时需审查并重放上述适配，不应直接覆盖游戏原文件。

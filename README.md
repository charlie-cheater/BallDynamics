# BallDynamics

打砖块式弹球与接触形变的 Unity 演示项目。

一颗逐顶点形变的球在封闭场地里按打砖块（Brick Breaker）的规律运动：无重力、恒速直线飞行、撞墙镜面反射。每次撞墙都有一套完整的接触动画——压缩压扁、蓄力拉长、以最快速度离墙——对地面、天花板和左右墙通用。

| 项目 | |
|---|---|
| 引擎 | Unity 6000.7.0f1，渲染管线 URP 17.7 |
| 运行场景 | `Assets/Scenes/SphereTest.unity` |
| 核心代码 | `Assets/Scripts/Bounce/` 下的两个脚本 |
| 现状 | 编辑器内可运行；没有配置构建，也没有挡板、砖块、计分等玩法元素 |

开发方式：由 AI 编码会话实现（ZCode，通过 Unity MCP 包 `com.unity.pipeline` 操作编辑器），项目所有者逐帧审览动画并给出反馈。给 AI 会话的上手指南在 `AGENTS.md`。

## 运行

1. 用 Unity 6000.7.0f1 打开项目根目录，等待编译完成。
2. 打开场景 `Assets/Scenes/SphereTest.unity`，点击 Play。

球从 (1.2, 0.5) 以 62° 朝右上方发出，在 20 × 12 的封闭场地内往复运动，路径约 13 秒一个循环。`Assets/Scenes/SampleScene.unity` 是 URP 模板自带的场景，项目没有使用。

## 目录结构

| 路径 | 内容 |
|---|---|
| `Assets/Scripts/Bounce/SteeredBounceController.cs` | 物理与状态机：飞行、撞墙判定、镜面反射、贴墙滑行，并输出每个阶段的形变状态 |
| `Assets/Scripts/Bounce/ContactSquashDeformer.cs` | 逐顶点形变：读取控制器的形变状态，每帧重建球体网格和法线 |
| `Assets/Scenes/SphereTest.unity` | 运行场景：地面、球、相机、灯光，以及 `Arena` 下的三面墙、背板和底部装饰条 |
| `Assets/Materials/` | `SphereMat`、`GroundMat`、`WallMat`、`ArenaBackMat`，以及物理材质 `Bouncy`（运行时会被替换成零弹性副本） |
| `Assets/Settings/`、`Assets/TutorialInfo/` | URP 模板自带内容，未改动 |
| `docs/` | 设计说明、开发进展、Unity MCP 操作笔记 |
| `AGENTS.md` | 给 AI 会话的项目指南，ZCode 在每个会话开始时自动加载 |

## 机制速览

### 运动

- 无重力，速率恒为 6.5 m/s。撞到任何一面墙只改变方向（镜面反射），出射角始终保持 62°。
- 运动限制在 xy 平面内：刚体冻结旋转和 z 位置。

### 接触形变

| 阶段 | 时长 | 内容 |
|---|---|---|
| 飞行 | — | 球是沿速度方向拉长的椭球 |
| 等待贴墙 | 0.02–0.045 s | 物理已经触墙，但要等刚体真正贴到墙面、渲染位置也追平之后才开始形变；期间球保持飞行形状沿墙滑行 |
| 压缩 Compress | 0.05 s | 蓄力过程的倒放：拉长量消退，折叠成贴墙的压扁形状；球顶顺着运动方向前冲，底座滑行并减速 |
| 蓄力 Charge | 0.05 s | 压扁形状沿反射后的出射方向重新拉长 |
| 离墙 Push | 0.06 s | 蓄力结束的瞬间球就以完整的出射速度飞出，形状在这段时间内追上刚体 |

形变规则不依赖墙的朝向：压扁量按法向撞击速度缩放，球顶前冲量按切向速度计算（有上限），球心离墙的距离按压扁形状的厚度确定。细节见 [docs/DESIGN.md](docs/DESIGN.md)。

## 参数速查

以下是在场景 `SphereTest` 的 Sphere 对象上实际生效的取值（与脚本默认值一致，除了 `rimSoftness`）。

| 参数 | 取值 | 含义 |
|---|---|---|
| `launchPitch` | 62° | 出射角（相对 +x 轴），始终不变 |
| `launchSpeed` | 6.5 m/s | 恒定速率 |
| `compressionTime` / `chargeTime` / `pushTime` | 0.05 / 0.05 / 0.06 s | 压缩、蓄力、离墙三段的时长 |
| `slideTime` | 0.05 s | 撞墙后底座沿墙滑行的减速时间 |
| `maxSquashAngle` | 80° | 最大压扁角度（80° 约等于厚度压缩 46%） |
| `squashRefSpeed` | 5.5 m/s | 法向撞击速度达到该值时压扁到上限；62° 路径下撞地面、天花板压到 80°，撞侧墙约 44° |
| `contactCenterHeight` | 0.55 | 满压扁时接触阶段球心离墙面的距离（相对半径）；压得浅时按压扁形状的厚度同比放大 |
| `chargeStretch` | 0.4 | 蓄力末端沿出射方向的伸长量（相对半径） |
| `stretchPerSpeed` | 0.06 | 飞行伸长量 = 该值 × 速度，6.5 m/s 时为 0.39 |
| `topLeadTime` | 0.025 s | 球顶前冲量 = min(切向速度, 一半飞行速度) × 该值 |
| `deformFrequency` / `deformDamping` | 10 Hz / 0.32 | 飞行阶段形变弹簧的频率和阻尼比 |
| `topFlatten` | 0.8 | 压扁时顶面的压平比例（宽度按体积补偿） |
| `bulgeRatio` | 0.45 | 拉长时侧向收缩、压扁时侧向鼓起的比例 |
| `rimSoftness` | 0.04 | 压扁底面边缘的圆滑宽度（相对半径；脚本默认 0.08，场景里改成了 0.04） |
| `groundSoftness` | 0.04 | 墙面软钳位的圆滑宽度（相对半径） |

## 文档

| 文档 | 内容 |
|---|---|
| [docs/DESIGN.md](docs/DESIGN.md) | 设计与实现：运动规则、触墙时序、形变模型的公式、场景搭建、已知残留 |
| [docs/PROGRESS.md](docs/PROGRESS.md) | 开发进展：里程碑、已定的设计决策及其由来、待确认事项 |
| [docs/UNITY-MCP.md](docs/UNITY-MCP.md) | 用 Unity MCP 操作编辑器的要点、常见坑和验证方法 |
| [AGENTS.md](AGENTS.md) | 给 AI 会话的项目指南 |

## 版本控制

- 远端：`git@github.com:charlie-cheater/BallDynamics.git`（公开），分支 `main`。
- 本地工作分支是 `bouncing-ball`，提交都做在这个分支上；本地 `main` 与远端 `main` 对应，只在推送前快进到 `bouncing-ball`。
- `Library/`、`Temp/`、`Logs/`、`UserSettings/`、`Screenshots/` 等不纳入版本控制；Unity 文本资源统一用 LF 换行（见 `.gitattributes`）。

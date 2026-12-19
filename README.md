# BallDynamics

打砖块式弹球与接触形变的 Unity 演示项目。

一颗逐顶点形变的球在封闭场地里按打砖块（Brick Breaker）的规律运动：无重力、恒速直线飞行，撞到墙和障碍物时按镜面反射再加一个小幅的随机偏转，离墙后有一小段先快后慢的爆发。每次撞墙都有一套完整的接触动画——压缩压扁、蓄力拉长、以最快速度离墙——对地面、天花板和左右墙通用。

| 项目 | |
|---|---|
| 引擎 | Unity 6000.7.1f1，渲染管线 URP 17.7 |
| 运行场景 | `Assets/Scenes/SphereTest.unity` |
| 核心代码 | `Assets/Scripts/Bounce/` 下的两个脚本，另有参数面板、对照球和相机取景三个辅助脚本 |
| 现状 | 编辑器内可运行；没有配置构建，也没有挡板、砖块、计分等玩法元素 |

开发方式：由 AI 编码会话实现（ZCode，通过 Unity MCP 包 `com.unity.pipeline` 操作编辑器），项目所有者逐帧审览动画并给出反馈。给 AI 会话的上手指南在 `AGENTS.md`。

## 运行

1. 用 Unity 6000.7.1f1 打开项目根目录，等待编译完成。
2. 打开场景 `Assets/Scenes/SphereTest.unity`，点击 Play。
3. 播放时画面左上角有参数面板（`Ball tuning`），第一行是飞行速度，往下是各项形变参数，拖动即可实时生效；滑条多到超出面板高度时用滚轮滚动。在检视面板里改这些字段，滑条也会同步。

球从 (1.2, 0.5) 以 62° 朝右上方发出，在 20 × 12 的封闭场地内往复运动；30 m/s 时约每 0.4 秒撞一次地面或天花板、每 1.3 秒撞一次侧墙。`Assets/Scenes/SampleScene.unity` 是 URP 模板自带的场景，项目没有使用。

画面里有两个场地。下面是原来的 `Arena`，里面的形变球是主角；上面是它的副本 `Arena B`，里面是一颗不带接触动画的普通球：运动规则相同（无重力、恒速、镜面反射加同样的随机偏转），但球一碰到墙或障碍物就地反弹，不压缩、不蓄力、没有离墙爆发，速度和偏转幅度都跟着面板上形变球的滑条一起变。两个场地同时运行，用来对比接触动画有没有让运动更好看。所有者的结论：有接触动画的球在复杂场景里明显更有趣、更耐看。禁用 `Arena B` 对象，画面就回到只看一个场地、球恢复原来的大小；两个场地同屏时，球大约是单人画面的一半大小。两个场地里各有一组同样的正方形障碍物（`Arena/Obstacles` 和 `Arena B/Obstacles`，五个，边长 2.5），球撞上去和撞墙一样反弹。

## 目录结构

| 路径 | 内容 |
|---|---|
| `Assets/Scripts/Bounce/SteeredBounceController.cs` | 物理与状态机：飞行、撞墙判定、镜面反射、贴墙滑行，并输出每个阶段的形变状态 |
| `Assets/Scripts/Bounce/ContactSquashDeformer.cs` | 逐顶点形变：读取控制器的形变状态，每帧重建球体网格和法线 |
| `Assets/Scripts/Bounce/BallTuningPanel.cs` | 运行时参数面板：播放时在画面左上角搭一列滑条，实时改写控制器和形变器上的数值字段 |
| `Assets/Scripts/Bounce/PlainBounceBall.cs` | 对照球：遵守同一套运动规则，但没有接触动画，碰到墙和障碍物就地反弹（每段运动用球形投射找碰撞体）；位置由脚本按帧推进，不用刚体 |
| `Assets/Scripts/Bounce/OrthoFitCamera.cs` | 相机取景：编辑模式下把要显示的场地装进画面；对照时在左侧给参数面板留出位置 |
| `Assets/Scenes/SphereTest.unity` | 运行场景：地面、球、相机、灯光，`Arena` 下的三面墙、背板和底部装饰条，挂着参数面板的 `Ball Tuning UI`，对照场地 `Arena B`（原场地的副本，里面是普通球），以及两个场地里各一组正方形障碍物 `Obstacles` |
| `Assets/Materials/` | `SphereMat`、`GroundMat`、`WallMat`、`ArenaBackMat`，以及物理材质 `Bouncy`（运行时会被替换成零弹性副本） |
| `Assets/Settings/`、`Assets/TutorialInfo/` | URP 模板自带内容，未改动 |
| `docs/` | 设计说明、开发进展、Unity MCP 操作笔记 |
| `AGENTS.md` | 给 AI 会话的项目指南，ZCode 在每个会话开始时自动加载 |

## 机制速览

### 运动

- 无重力，飞行速率为 `launchSpeed`（默认 30 m/s）。撞到墙面或障碍物时先按镜面反射，再随机偏转 −`bounceAngleJitter` 到 +`bounceAngleJitter`（默认 ±15°），免得球在障碍物之间走进一条闭合的路线。离墙后先以 `launchSpeed × (1 + burstRatio)` 弹出（默认 84 m/s），多出来的速度按 `burstDecay` 衰减，默认 0.087 s 后只剩 5%。
- 撞到方块的棱、或者落点贴近面的边缘时压得浅：正好在边缘上时的压扁量是正常值的 `edgeSquash` 倍（默认 0.4）。擦过棱（入射速度里朝向棱的分量不到一半）时，滑行的减速和离墙爆发也按比例减弱。四面墙不受影响。
- `launchSpeed` 可以在运行时修改（左上角面板或检视面板），立即生效：当前速度按新速率缩放，方向不变。压扁量和飞行伸长量随速度变化，速度越低压得越浅。
- 面板里还有反弹偏转幅度和各项形变参数（压扁、前冲、拉伸、各阶段时长），同样可以拖动调整，范围见 `BallTuningPanel.BuildRows`。拖到满意的值之后记下数值，再写回脚本默认值和场景。
- 运动限制在 xy 平面内：刚体冻结旋转和 z 位置。

### 接触形变

| 阶段 | 时长 | 内容 |
|---|---|---|
| 飞行 | — | 球接近圆形，沿速度方向略微拉长 |
| 等待贴墙 | 0.02–0.05 s | 物理已经触墙，但要等刚体真正贴到墙面才开始形变；期间球沿法向靠近墙面，同时保留一部分切向滑行（`preSlideRatio`） |
| 压缩 Compress | 0.026 s | 蓄力过程的倒放：拉长量消退，折叠成贴墙的压扁形状；球顶顺着运动方向前冲，底座滑行并减速 |
| 蓄力 Charge | 0.036 s | 压扁形状沿反射后的出射方向重新拉长 |
| 离墙 Push | 0.064 s | 蓄力结束的瞬间球以弹出速度（默认是匀速的 2.8 倍）飞出，多出来的速度很快衰减回匀速；压扁、球心偏移、拉伸量在这段时间内线性回收到飞行形状 |

形变规则不依赖墙的朝向：压扁量按法向撞击速度缩放，球顶前冲量按切向速度计算（有上限），球心离墙的距离按压扁形状的厚度确定。撞到方块时，压扁的底面不伸出面的边缘：落点离边缘越近压得越浅，撞到棱上压到 `edgeSquash` 倍。细节见 [docs/DESIGN.md](docs/DESIGN.md)。

## 参数速查

以下是在场景 `SphereTest` 的 Sphere 对象上实际生效的取值（与脚本默认值一致，除了 `rimSoftness`）。

| 参数 | 取值 | 含义 |
|---|---|---|
| `launchPitch` | 62° | 初始出射角（相对 +x 轴）。每次反弹都有随机偏转，之后的角度由它和各次偏转决定 |
| `launchSpeed` | 30 m/s | 恒定速率；运行时可改（面板范围 1–60 m/s），立即生效 |
| `bounceAngleJitter` | 15° | 每次反弹的出射方向相对镜面反射的随机偏转幅度（−15° 到 +15°，均匀分布；面板范围 0–45°）；0 = 严格的镜面反射。对照球跟随这个值 |
| `compressionTime` / `chargeTime` / `pushTime` | 0.026 / 0.036 / 0.064 s | 压缩、蓄力、离墙三段的时长 |
| `slideTime` / `preSlideRatio` | 0.06 s / 0.3 | 底座沿墙滑行的减速时间；贴墙之后、压缩开始之前保留的切向滑行比例（0 = 那一段只沿法向靠近） |
| `maxSquashAngle` | 80° | 最大压扁角度（顶面不压平时 80° 约等于厚度压缩 32%） |
| `squashRefSpeed` | 5.34 m/s | 法向撞击速度达到该值时压扁到上限；约 6 m/s 起撞地面、天花板压满，约 11.4 m/s 起撞侧墙也压满 |
| `contactCenterHeight` | 0.59 | 满压扁时接触阶段球心离墙面的距离（相对半径）；压得浅时按压扁形状的厚度同比放大 |
| `edgeSquash` | 0.4 | 接触点落在方块面的边缘上（撞到棱）时的压扁量比例（面板范围 0–1）。压扁的底面不伸出面的边缘：接触点离边缘越近压得越浅，到边缘时收到这个比例 |
| `chargeStretch` | 0.8 | 蓄力末端沿出射方向的伸长量（相对半径），沿轴长度约为直径的 1.4 倍 |
| `stretchPerSpeed` / `maxStretch` | 0.0188 / 0.112 | 飞行伸长量 = 该值 × 速度，不超过 `maxStretch`；约 6 m/s 以上封顶 0.112（沿运动方向约为直径的 1.06 倍） |
| `topLeadTime` / `maxTopLead` | 0.025 s / 0.1 | 球顶前冲量 = min(切向速度, 一半飞行速度) × 该值，不超过 `maxTopLead` × 半径（0.05 m）；约 2.3 m/s 以上封顶 |
| `impactLead` | 0.15 | 撞击前冲：压缩开始推进的那一帧球顶沿墙往前带 0.075 m，随压缩消退 |
| `deformFrequency` / `deformDamping` | 10 Hz / 0.32 | 飞行阶段形变弹簧的频率和阻尼比 |
| `burstRatio` / `burstDecay` / `burstStretch` | 1.8 / 0.087 s / 0.6 | 弹出爆发：离墙速度 = 匀速 × (1 + 比例)（30 → 84 m/s），多出来的部分在衰减时间内所剩无几，衰减期间飞行拉伸额外多一份 |
| `topFlatten` | 1 | 压扁时顶面的压平比例（宽度按体积补偿）；1 = 顶面保持球面、不压平 |
| `bulgeRatio` | 0.1 | 拉长时侧向收缩、压扁时侧向鼓起的比例 |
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

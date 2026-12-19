# Unity MCP 操作笔记

在本项目里通过 Unity MCP（包 `com.unity.pipeline` 1.1.0，已在 `Packages/manifest.json` 中）操作编辑器时需要知道的事。每一条都是实际踩过的坑。验证用的两段脚本骨架在最后。

命令名说明：本文写的是 MCP 工具名（`editor status`、`script_eval`）。经 Unity CLI 调用时写成 `unity command <组> <名>`，例如 `unity command editor status`、`unity command script eval`；参数用 `--名字 值` 传，用法看 `unity command <组> <名> --help`。ZCode 不在 `unity mcp configure` 支持的客户端列表里，服务器条目要手动写进 ZCode 的 MCP 配置（`unity.exe mcp --tool-groups --project-path <项目路径>`，stdio）。

## 1. 动手之前

- **先查 `editor status`**。所有者可能正在用编辑器：开着播放模式、停在暂停、正盯着 Game 视图。这种时候只做只读查询（状态、层级、字段），不要停止播放、不要触发编译。
- 播放模式下 `scene save` 会失败。运行时对组件、材质、相机做的改动在退出播放模式后都会还原。
- 仓库根目录和 `docs/` 在 `Assets/` 之外，往那里写文件不会触发 Unity 导入。
- **编辑器开着场景时从外部改场景文件**（文件工具、git），刷新后会弹出模态对话框 "The open scene(s) have been modified externally… [Reload / Ignore]"，所有 MCP 命令都被阻塞。场景没有未保存改动时选 Reload。CLI 没有关对话框的命令：对话框是 Unity 进程里类名为 `#32770` 的顶层窗口，用 Win32 `EnumWindows` 按 PID 找到它，再对标题为 Reload 的子按钮发 `BM_CLICK`（PowerShell 脚本即可）。
- **在播放模式中改了场景文件，退出播放后不会弹上面那个对话框**，内存里的场景还是旧值，编译也是正常的，只有读字段才看得出来。固化参数前先确认编辑器已停止；改完场景文件后一律用 `unity command scene open --path Assets/Scenes/<场景>.unity` 显式从磁盘重载，再逐项读字段核对。
- **滑条范围放宽之后拖不准确**：速度滑条放到 60 之后，所有者想拖回 30 会落在 29.93 这类值上。读运行时参数时，离整数只差一点点的值要先问所有者是不是有意的。

## 2. 改了脚本之后

1. 用文件工具编辑 `.cs`。
2. `asset refresh`。编辑器在后台时编译要 20–40 秒，轮询 `script recompile_status` 直到 `completed`，不要靠固定等待。
3. 进入播放模式验证。

注意：

- Unity 6 的 API 更新器会对过时接口弹出模态对话框（例如 `Rigidbody.velocity`）。对话框开着时所有 MCP 命令都返回 503。它是 Unity 进程的独立顶层窗口，用 PostMessage 发 `WM_CLOSE` 关掉（效果等同选"否"），然后**再调一次 `asset refresh`**，因为排队中的那次编译用的是旧源码。新代码直接写 Unity 6 的名字：`linearVelocity`、`RigidbodyConstraints`、`PhysicsMaterial`。
- 在 `script_eval` 里，过时接口的警告会让编译失败：`Physics.autoSyncTransforms`、`UnityEditor.EditorSceneManager` 都不可用。
- **改了脚本里字段的默认值，场景里已有的对象不会跟着变**（它们是按旧默认值反序列化的，保存场景还会把旧值写回磁盘）。改完默认值用 `component get_fields` 核对，必要时用 `set_field` 显式设置。

## 3. 播放模式与采样

- `editor_playmode start` 要等进入播放模式的域重载结束才返回，此时 `Time.time` 已经走过十几秒。想看开头就重置对象，不要指望从零开始录。
- 经 Unity CLI 1.4.0 调用 `unity command editor.playmode start` 是立即返回的，不等域重载，要自己轮询 `Application.isPlaying`。长脚本用 `unity command script eval --file <路径>`，文件放在仓库外，省去 shell 转义。
- 编辑器在后台时不会推进播放循环。**`start` 之后立刻**调 `editor set_auto_tick`（`enabled: true`，`interval-ms: 4`），再去挂记录器；否则循环几秒内就停，`editor status` 显示 `playMode: "paused"`。结束前恢复 `enabled: false`——这个开关会持久化，所有者默认关着。
- 播放模式有时会停在暂停状态（所有者按了暂停，或者编辑器自己停了），`isPaused` 为真而 `autoTick` 仍开着。跨越暂停的记录器还在，但时间戳会被拉长。`editor_playmode pause` 是开关，看它返回的 `paused` 值再决定要不要再切一次。
- 项目设置里 Run In Background 是所有者自己开的，不要动。

## 4. `script_eval` 的限制

- 调用之间不保留任何状态。要跨调用保存数据，在闭包里累积，结束时写进 `SessionState.SetString(key, text)`；读取时 `SessionState.GetString(key, default)` **必须带两个参数**。
- 采样靠 `EditorApplication.update` 回调。回调里读到的 `Time.time` 和 Transform 是上一个播放循环的值，比实时晚一个 tick。
- `Camera.main` 在本项目里是空的（相机没有打 MainCamera 标签），用 `GameObject.Find("Main Camera")`。查找对象用 `FindAnyObjectByType`，`FindFirstObjectByType` 已过时。
- 通过反射读 `ContactSquashDeformer` 的私有字段 `_verts` 可以拿到当前网格顶点（局部坐标，用 `transform.localToWorldMatrix` 转到世界坐标）。

## 5. 网格与渲染

- **不要读 `MeshFilter.mesh`**。这个属性的读操作会隐式生成一个副本，之后渲染的是那个冻结的副本而不是脚本写入的网格，整个验证过程的图像都会一模一样。读 `sharedMesh`。另外 `Mesh.SetVertices` 写入的内容在同一次调用里通过 `vertices` 属性是读不到的。
- `capture game_view` 在编辑器处于后台时返回纯色帧，先开自动步进。要传 `camera: "Main Camera"`，否则画面会被压扁成 Game 面板的宽高比，球看起来像鸡蛋。
- 经 CLI 调用时，`capture game_view` 默认 `--source screen`，截的是 Game 窗口自己的画面，包含 Screen Space - Overlay 的界面，不会压扁；`--output-path Screenshots/x.png` 直接存文件。
- 用 `Camera.Render()` 渲染到 RenderTexture 再 `ReadPixels` 到 `Texture2D`，得到的图像方向是正的，`EncodeToPNG` 直接可用，不要再上下翻转。往图集里写第 r 行时，目标纵坐标用 `(总行数 − 1 − r) × 格子边长`，第一行才会在图片顶部。每条条带用一张独立的图集，共用的话只剩最后一条。

## 6. 组件与场景操作

- 字段名用序列化的内部名字，不是 C# 属性名：灯光类型是 `m_Type`（1 = Directional），强度是 `m_Intensity`，材质槽是 `MeshRenderer` 的 `m_Materials.Array.data[0]`，相机的正交尺寸是 `orthographic size`。
- `component set_field` 的目标是 GameObject 时必须带 `component` 参数。布尔值要写 JSON 的 `true` / `false`，写 `0` 会抛 FormatException。对象引用可以传资源路径字符串。
- `gameobject create` 没有 `position` 参数，位置用 `set_transform` 另设；`create_many` 生成的子对象叫 `<名字>1..N`，之后要改名。用 MCP 添加的 Camera 没有 `UniversalAdditionalCameraData`，要补上。
- 编辑模式下 `Collider.bounds` 可能是旧的，先调 `Physics.SyncTransforms()`。
- `scene create` 建出来的是空场景，相机、灯光都要自己加。

## 7. 形变与物理相关的坑

- **插值刚体不要瞬移**。设置 `rb.position` 会让渲染位置在传送前的姿态上停最多一个物理步，然后跳过去。
- **碰撞事件比画面上的接触早**，球会提前停在离墙 0.01–0.15 m 的位置（30 m/s 时，见 [DESIGN.md](DESIGN.md) 3.2）。要判断"球贴到墙没有"，用 `Dot(rb.position − GroundPoint, GroundNormal) − Radius`，注意相减的方向。触发条件要放宽（比如间隙 ≤ 0.1 m），不要按"墙面 − 半径"的极限值算。
- 压扁形状的底面锚在射线求出的墙面点上，不要锚在"球心沿法线退一个半径"的位置。
- 碰撞回调里读到的接触点在球上，不在墙面上。
- **测触墙时序要锁渲染帧率**：`Time.captureFramerate = 60`。后台编辑器的帧间隔不均匀，不锁的话结果随机。按物理步采样要挂 `MonoBehaviour` 在 `FixedUpdate` 里做。详见 [PROGRESS.md](PROGRESS.md) 的"验证方式"。
- **运行时程序集里不能用 `UnityEditor.SessionState`**。挂在球上的临时记录器要把结果写进自己的静态字段，再用 `script eval` 去读。
- **编译状态显示 `completed` 不等于新代码已加载**，域重载还要一点时间。验证前轮询"新加的私有字段是否已出现在已加载的类型上"（反射），出现之后再跑。
- **条带图的相机位置按预测撞墙点算**，30 m/s 时一步 0.3 m，预测误差会让取景框偏到场内。高速下先确认 `Screenshots/` 里那一张确实拍到了墙和球，再用它当证据。
- **用代码搭 uGUI 时，一个 RectTransform 的锚点只由一个辅助函数设**。先调"顶边对齐"再调"四向拉伸"，后者会把前者的纵向锚点覆盖掉，所有行叠在同一位置。功能测试（行数、字段读写）全过也发现不了，要截图看。
- **验证界面布局要截图**。`GetComponentsInChildren` 能确认对象都在，但看不出它们画在哪。
- **编译状态里的 `generation` 不一定递增**：编辑器有时复用同一代号重新编译。判断"新代码已加载"看 `failed: false` 加上反射确认新成员存在，不要只比代号。

## 8. 验证方法

所有者会逐帧审阅，所以交付前要自己先量。两类手段：

- **数值记录**：下面第 9 节的骨架。一次记 8 次撞墙，覆盖四种墙各两次。值得记的量：球面离墙的间隙（物理位置和渲染位置各一个）、网格沿法线的最大厚度（压扁 → 蓄力应该单调变厚）、`TopLead` 的大小、从物理触墙到开始压缩的时间。
- **固定机位条带图**：下面第 10 节的骨架。相机临时架在预测的撞墙点旁，每 2 个 tick 渲染一帧，18 帧拼成 9 × 2 的图，大约覆盖 0.25 秒。

另外还有静态姿态表的办法，不需要自动步进：把刚体设成 kinematic，用 `SteeredBounceController.DebugSetPose` 直接指定形变状态，通过反射调用 `ContactSquashDeformer.Deform`，再把相机挪近渲染。这条在 2026-12-18 之后没有重新验证过，用之前先试一帧。

## 9. 骨架：数值记录

在播放模式下执行，之后隔十几秒用 `return SessionState.GetString("trace", "none");` 取结果。

```csharp
var ball = GameObject.Find("Sphere");
var ctrl = ball.GetComponent<SteeredBounceController>();
var rb = ball.GetComponent<Rigidbody>();
var sb = new System.Text.StringBuilder();
string prev = ctrl.PhaseName; int bounces = 0;
UnityEditor.EditorApplication.CallbackFunction rec = null;
rec = () =>
{
    string ph = ctrl.PhaseName;
    if (ph == "Compress" && prev == "Flight")
    {
        Vector3 n = ctrl.GroundNormal;
        string wall = n.y > 0.5f ? "floor" : n.y < -0.5f ? "ceiling" : (n.x > 0f ? "left" : "right");
        // 球面（物理位置）离墙面的间隙
        float gap = Vector3.Dot(rb.position - ctrl.GroundPoint, n) - ctrl.Radius;
        sb.AppendLine(string.Format("#{0} {1} gap={2:F3}", bounces++, wall, gap));
    }
    if (ph != "Flight" && ph != prev)
        sb.AppendLine(string.Format("  {0} sq={1:F0} blend={2:F2} strain={3:F2} lead={4:F3}",
            ph, ctrl.SquashAngle * Mathf.Rad2Deg, ctrl.AnchorBlend, ctrl.Strain, ctrl.TopLead.magnitude));
    prev = ph;
    if (bounces >= 8) { UnityEditor.EditorApplication.update -= rec; SessionState.SetString("trace", sb.ToString()); }
};
UnityEditor.EditorApplication.update += rec;
SessionState.SetString("trace", "armed");
return "armed";
```

## 10. 骨架：固定机位条带图

按 2026-12-18 验证过的流程整理，使用前按需调整（改 `wall`、帧数、输出文件名）。输出在项目根目录的 `Screenshots/` 下（不纳入版本控制）。

```csharp
string wall = "left";   // left / right / floor / ceiling
var cam = GameObject.Find("Main Camera").GetComponent<Camera>();
var ball = GameObject.Find("Sphere");
var ctrl = ball.GetComponent<SteeredBounceController>();
var rb = ball.GetComponent<Rigidbody>();
Vector3 pos0 = cam.transform.position; Quaternion rot0 = cam.transform.rotation;
float size0 = cam.orthographicSize; float aspect0 = cam.aspect; var rt0 = cam.targetTexture;

int T = 260, cols = 9, frames = 18;
var rt = new RenderTexture(T, T, 24); rt.Create();
Texture2D atlas = null;
var active = RenderTexture.active;
bool capturing = false, finished = false; int tick = 0, shot = 0;

System.Action restore = () => { cam.transform.position = pos0; cam.transform.rotation = rot0;
    cam.orthographicSize = size0; cam.aspect = aspect0; cam.targetTexture = rt0; RenderTexture.active = active; };
UnityEditor.EditorApplication.CallbackFunction rec = null;
rec = () =>
{
    if (finished) return;
    if (!capturing)
    {
        if (ctrl.PhaseName != "Flight") return;
        Vector3 p = rb.position, v = rb.linearVelocity;
        // 预测下一次撞墙：哪面墙、还有多少秒
        string hit = ""; float best = 1e9f;
        if (v.y < -0.01f) { float t = (p.y - 0.5f) / -v.y; if (t < best) { best = t; hit = "floor"; } }
        if (v.y > 0.01f) { float t = (11.5f - p.y) / v.y; if (t < best) { best = t; hit = "ceiling"; } }
        if (v.x > 0.01f) { float t = (9.5f - p.x) / v.x; if (t < best) { best = t; hit = "right"; } }
        if (v.x < -0.01f) { float t = (-9.5f - p.x) / v.x; if (t < best) { best = t; hit = "left"; } }
        if (hit != wall || best > 0.07f) return;
        // 固定机位：每格 1.5 m × 1.5 m，墙面在格子边缘
        Vector3 c = hit == "left" ? new Vector3(-9.6f, p.y + v.y * best, -7.5f)
                : hit == "right" ? new Vector3(9.6f, p.y + v.y * best, -7.5f)
                : hit == "floor" ? new Vector3(p.x + v.x * best, 0.45f, -7.5f)
                : new Vector3(p.x + v.x * best, 11.55f, -7.5f);
        cam.transform.position = c; cam.transform.rotation = Quaternion.identity; cam.orthographicSize = 0.75f;
        atlas = new Texture2D(T * cols, T * 2, TextureFormat.RGB24, false);
        capturing = true; tick = 0; shot = 0;
        return;
    }
    tick++;
    if (tick % 2 != 0) return;                       // 每 2 个 tick 拍一帧
    cam.targetTexture = rt; cam.aspect = 1f; cam.Render();
    RenderTexture.active = rt;
    atlas.ReadPixels(new Rect(0, 0, T, T), (shot % cols) * T, (1 - shot / cols) * T);
    RenderTexture.active = active; cam.targetTexture = rt0;
    if (++shot >= frames)
    {
        atlas.Apply();
        System.IO.File.WriteAllBytes("Screenshots/strip_" + wall + ".png", atlas.EncodeToPNG());
        capturing = false; finished = true; restore();
        UnityEditor.EditorApplication.update -= rec;
        SessionState.SetString("strip", "done");
    }
};
UnityEditor.EditorApplication.update += rec;
SessionState.SetString("strip", "armed");
return "armed";
```

拍完后用文件工具查看 `Screenshots/strip_<wall>.png`。侧墙的相机中心放在 ±9.6，画面里能看到 0.35 m 宽的墙面；放在 ±9.25 的话墙正好在画面边缘之外，看不到球和墙的关系。

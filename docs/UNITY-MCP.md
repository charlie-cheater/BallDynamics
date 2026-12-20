# Unity MCP 操作笔记

在本项目里通过 Unity MCP（包 `com.unity.pipeline` 1.1.0，已在 `Packages/manifest.json` 中）操作编辑器时需要知道的事。每一条都是实际踩过的坑。验证用的两段脚本骨架在最后。

命令名说明：本文写的是 MCP 工具名（`editor status`、`script_eval`）。经 Unity CLI 调用时写成 `unity command <组> <名>`，例如 `unity command editor status`、`unity command script eval`；参数用 `--名字 值` 传，用法看 `unity command <组> <名> --help`。ZCode 不在 `unity mcp configure` 支持的客户端列表里，服务器条目要手动写进 ZCode 的 MCP 配置（`unity.exe mcp --tool-groups --project-path <项目路径>`，stdio）。

## 1. 动手之前

- **先查 `editor status`**。所有者可能正在用编辑器：开着播放模式、停在暂停、正盯着 Game 视图。播放模式可以直接停掉——所有者 2026-12-20 授权："不用管我是不是在看，你可以任意停止启动。不然太浪费时间了。"（在此之前规则是所有者在播放时只读，等他们退出；那天下午为了等编辑器空出来反复等了几轮，所有者才改的规矩。）停之前看一眼 `sceneDirty`，停了之后在汇报里带一句。编译和域重载仍然要等：`compiling: true` 或 `domainReloadInProgress: true` 时不发 `script eval`。
- **状态检查要写进脚本，不能只打印。** 2026-12-20 出过一次事故：一条串起来的命令里，状态检查只把 `playMode: playing` 打印了出来，后面的挂回调、`playmode stop` 照常执行，测试跑进了所有者正在看的会话（三颗球被定住），随后播放被停掉。检查要写进脚本：正在播放就先 `editor.playmode stop`、轮询到 `playMode: stopped` 再继续；编译中就等。停播放本身现在是被允许的，事故的性质是"在别人的会话里改了东西又没说"，所以流程是：先停，再在自己的会话里做。
- **回调里要等真正进入播放模式再动手。** `playmode start` 返回、`editor status` 报 `playing` 之后，`EditorApplication.isPlaying` 还可能有几十拍是 false（进入播放的过渡期）。2026-12-20 一段采样回调的第一拍落在这个过渡期，判成"播放已结束"、自己摘掉了，检查脚本跟着把播放停了，什么都没测到。另一个版本反过来：过渡期里判成"在播放"，抓了场景对象带进去，场景重载之后每次用都抛 MissingReferenceException。最后稳定的写法：回调开头 `if (!EditorApplication.isPlaying) { if (EditorApplication.isPlayingOrWillChangePlaymode) return; … }`，过渡期直接返回；"不在播放模式"要用 `Time.realtimeSinceStartup` 连续持续 1.5 秒以上才算播放结束。不要数拍数（先前写的是 40 拍）：编辑器在前台时一拍只有几毫秒，40 拍不到 0.2 秒，停播放的过渡期还没走完就误判了。只读采样可以再加一道"会话是 AI 自己启动的"（放行标记、`Time.time`），会挪东西的测试一律先停掉别人的会话。
- 播放模式下 `scene save` 会失败。运行时对组件、材质、相机做的改动在退出播放模式后都会还原。
- 仓库根目录和 `docs/` 在 `Assets/` 之外，往那里写文件不会触发 Unity 导入。
- **编辑器开着场景时从外部改场景文件**（文件工具、git），刷新后会弹出模态对话框 "The open scene(s) have been modified externally… [Reload / Ignore]"，所有 MCP 命令都被阻塞。场景没有未保存改动时选 Reload。CLI 没有关对话框的命令：对话框是 Unity 进程里类名为 `#32770` 的顶层窗口，用 Win32 `EnumWindows` 按 PID 找到它，再对标题为 Reload 的子按钮发 `BM_CLICK`（PowerShell 脚本即可）。
- **在播放模式中改了场景文件，退出播放后不会弹上面那个对话框**，内存里的场景还是旧值，编译也是正常的，只有读字段才看得出来。固化参数前先确认编辑器已停止；改完场景文件后一律用 `unity command scene open --path Assets/Scenes/<场景>.unity` 显式从磁盘重载，再逐项读字段核对。
- **编辑模式和播放模式下 Game 视图的宽高比可能不同**（本机实测：编辑模式 2.106，播放模式 1.533）。涉及取景和面板占位的判断，要在播放模式下读 `Camera.aspect` 和 `Screen.width`、`Screen.height`。
- **所有者会在你工作的中途进入或退出播放模式**。每一次触发编译（改了 `Assets/` 下的文件之后 `asset refresh`）、进出播放模式、保存场景之前，都重新查一次 `editor status`，不要用几分钟前的结果。开着自动刷新时，只要改过 `Assets/` 下的文件，所有者一切回编辑器就会编译：临时探针用完立刻删，别让它的改动留在那里等所有者回来。
- **所有者在播放模式时也能做只读验证**，前提是不改场景对象：读控制器自己的 `SteeredBounceController.BounceLog`（每次离墙一行：时间、法线、入射方向、出射方向、贴墙毫秒数、压扁角；压扁被边缘收缩时括号里注明没收缩的值、起始值和离墙时的值，擦棱时带 `graze=` 比例）；用 `EditorApplication.update` 回调按帧读位置和方向，结果写进 `SessionState`。要给对象 `AddComponent`、挪相机、拍条带图，就先停掉播放再开自己的会话（所有者允许）。只读采样仍然是打扰最小的办法。
- 回调里用的场景对象引用最好在初始化那一步（已经在播放模式里）现取，不要在编辑模式下挂回调时就取好带进去。2026-12-20 实测带进去的引用没有出错（编辑模式下取的 77 个 `BoxCollider`，进入播放后 `ClosestPoint` 的结果正常），但同一个脚本里拿错了场地（用 `Arena 2` 的碰撞体去量 `Arena 2 B` 的球）却看不出来，差一点把一个错的数字当成结论：对照球"离实体最小 2.1 m"。每个场地用各自的一份碰撞体。
- **滑条范围放宽之后拖不准确**：速度滑条放到 60 之后，所有者想拖回 30 会落在 29.93 这类值上。读运行时参数时，离整数只差一点点的值要先问所有者是不是有意的。

## 2. 改了脚本之后

1. 用文件工具编辑 `.cs`。
2. `asset refresh`。编辑器在后台时编译要 20–40 秒，轮询 `script recompile_status` 直到 `completed`，不要靠固定等待。
3. 进入播放模式验证。

注意：

- Unity 6 的 API 更新器会对过时接口弹出模态对话框（例如 `Rigidbody.velocity`）。对话框开着时所有 MCP 命令都返回 503。它是 Unity 进程的独立顶层窗口，用 PostMessage 发 `WM_CLOSE` 关掉（效果等同选"否"），然后**再调一次 `asset refresh`**，因为排队中的那次编译用的是旧源码。新代码直接写 Unity 6 的名字：`linearVelocity`、`RigidbodyConstraints`、`PhysicsMaterial`、`Rigidbody.linearDamping`、`Rigidbody.angularDamping`（`drag`、`angularDrag` 已过时，`script_eval` 里用到会直接编译失败）。
- 在 `script_eval` 里，过时接口的警告会让编译失败：`Physics.autoSyncTransforms`、`UnityEditor.EditorSceneManager`（旧的全名）都不可用。场景管理要用 `UnityEditor.SceneManagement.EditorSceneManager` 和 `UnityEngine.SceneManagement.SceneManager`（没有 `UnityEditor.SceneManagement.SceneManager`，写错了是 CS0234）。
- **改了脚本里字段的默认值，场景里已有的对象不会跟着变**（它们是按旧默认值反序列化的，保存场景还会把旧值写回磁盘）。改完默认值用 `component get_fields` 核对，必要时用 `set_field` 显式设置。

## 3. 播放模式与采样

- `editor_playmode start` 要等进入播放模式的域重载结束才返回，此时 `Time.time` 已经走过十几秒。想看开头就重置对象，不要指望从零开始录。
- 经 CLI 启动时也一样：返回之后播放循环可能已经在推进（Game 视图有焦点时尤其如此），回调的第一拍往往在启动一两秒后才到，这时球已经弹过几次，可能正处于接触中途。受控测试要先等要摆的球处于 `Flight` 再挪，否则贴墙逻辑会继续按旧的墙面改写它的速度，结果看起来像"球撞球"。`Time.frameCount` 判断不了 `Start` 有没有跑过；读控制器的私有字段 `_lastBounceTime`，`Start` 会把它从 −10 设成当前时间。
- **所有者在播放时也能做只读验证**：挂 `EditorApplication.update` 回调，每拍读刚体位置、速度、阶段和 `GroundPoint`，按"阶段从 Flight 变成 Compress"的时刻统计接触（配合 `Collider.ClosestPoint` 看球心和锚点离静止表面多远），球两两算球心距，统计重叠和穿过前后的方向。`capture game_view --output-path`（默认 `--source screen`）只读画面，也能用。
- 经 Unity CLI 1.4.0 调用 `unity command editor.playmode start` 是立即返回的，不等域重载，要自己轮询 `Application.isPlaying`。长脚本用 `unity command script eval --file <路径>`，省去 shell 转义。文件放工程的 `Temp/zcode-probes/`：Unity 的临时目录，不导入资源、已被 git 忽略、编辑器关闭时清空；`--file` 的相对路径按工程根目录（`Assets/` 的上一级）解析，所以写 `Temp/zcode-probes/x.cs` 就行。2026-12-20 下午起往系统临时目录写文件被权限拒绝过（之前一直放在那里），所以换了位置；旧的脚本留在原处只读使用。短代码用 `--code '<C#>'` 直接传。查参数用 `unity command <组> <名> --help` 或 `unity commands --grep <词>`（`unity script eval --help` 不是有效命令）。
- 编辑器在后台时不会推进播放循环。**`start` 之后立刻**调 `editor set_auto_tick`（`enabled: true`，`interval-ms: 4`），再去挂记录器；否则循环几秒内就停，`editor status` 显示 `playMode: "paused"`。结束前恢复 `enabled: false`——这个开关会持久化，所有者默认关着。
- 播放模式有时会停在暂停状态（所有者按了暂停，或者编辑器自己停了），`isPaused` 为真而 `autoTick` 仍开着。跨越暂停的记录器还在，但时间戳会被拉长。`editor_playmode pause` 是开关，看它返回的 `paused` 值再决定要不要再切一次。
- 项目设置里 Run In Background 是所有者自己开的，不要动。
- 探针在 `FixedUpdate` 里读到的刚体速度，已经是控制器衰减过一步之后的值：爆发比例 1.8 时离墙瞬间是 84 m/s，下一个物理步读到 68.3。要看离墙瞬间的值，读 `TakeOff` 那一帧，或者按一步衰减反推。
- 探针按"阶段名变成 Compress"统计接触时，压缩或蓄力途中撞到拐角不会改变阶段名。要读某次接触的入射方向、法线、出射方向，就在进入 `Push` 的那一刻读，那时这三个量都属于刚结束的这次接触。
- 要知道一次接触撞的是哪个碰撞体、是不是撞在棱上，读控制器的私有字段 `_faceBox`（`BoxCollider`，墙或方块；地面是网格碰撞体时为空）和 `_faceEdge`（布尔），在"阶段变成 Compress"的那一拍读。
- `Transform.InversePoint` 在 `script eval` 里编译不过（CS1061，说 `Transform` 没有这个定义）。场地没有旋转和缩放时，用世界坐标减去根对象的 `transform.position` 换算局部坐标。

## 4. `script_eval` 的限制

- 调用之间不保留任何状态。要跨调用保存数据，在闭包里累积，结束时写进 `SessionState.SetString(key, text)`；读取时 `SessionState.GetString(key, default)` **必须带两个参数**。
- 结果字符串太长、或者编辑器正忙的时候，`script eval` 可能只返回一个 `}`（一段出错的 JSON 的最后一行）。轮询的脚本不要把它当成"结束了"，继续轮询，停了播放之后再读一次 `SessionState`。
- `EditorApplication.update` 是**公开的**静态委托字段。要摘掉 `script eval` 留下的回调（比如在编辑模式下试编译时挂上、没有跑的），反射枚举 `EditorApplication` 的静态委托字段时要带 `BindingFlags.Public`，只带 `NonPublic` 找不到它。判断方法是看每个调用的 `Method.DeclaringType` 所在的程序集名不以 `Unity`、`System` 开头。挂在编辑模式下的回调如果有"不在播放模式就结束"的判断，会在几十拍后自己摘掉，不一定需要手动清。
- 采样靠 `EditorApplication.update` 回调。回调里读到的 `Time.time` 和 Transform 是上一个播放循环的值，比实时晚一个 tick。
- `Camera.main` 在本项目里是空的（相机没有打 MainCamera 标签），用 `GameObject.Find("Main Camera")`。查找对象用 `FindAnyObjectByType`，`FindFirstObjectByType` 已过时。
- 通过反射读 `ContactSquashDeformer` 的私有字段 `_verts` 可以拿到当前网格顶点（局部坐标，用 `transform.localToWorldMatrix` 转到世界坐标）。
- 控制器的阶段枚举 `Phase` 是私有的，`script eval` 里直接写 `SteeredBounceController.Phase.Compress` 是 CS0122。用公开的字符串属性 `PhaseName`（`"Flight"`、`"Compress"`、`"Charge"`、`"Push"`）；要存历史就存字符串。
- 用 shell 里的 Python heredoc 给 `.cs` 打补丁时，补丁字符串里的 `\n` 会被多剥一层，写进文件成了真换行，C# 报 CS1010 Newline in constant。要输出反斜杠加 n 时用 `chr(92) + 'n'` 拼，或者在 C# 里改用 `Environment.NewLine`。写完先用 `script eval` 不带 `--result-only` 编译一次看报错，比在运行脚本里看到 `arm: }` 再回头查省事。

## 5. 网格与渲染

- **不要读 `MeshFilter.mesh`**。这个属性的读操作会隐式生成一个副本，之后渲染的是那个冻结的副本而不是脚本写入的网格，整个验证过程的图像都会一模一样。读 `sharedMesh`。另外 `Mesh.SetVertices` 写入的内容在同一次调用里通过 `vertices` 属性是读不到的。
- `capture game_view` 在编辑器处于后台时返回纯色帧，先开自动步进。要传 `camera: "Main Camera"`，否则画面会被压扁成 Game 面板的宽高比，球看起来像鸡蛋。
- 经 CLI 调用时，`capture game_view` 默认 `--source screen`，截的是 Game 窗口自己的画面，包含 Screen Space - Overlay 的界面，不会压扁；`--output-path Screenshots/x.png` 直接存文件。
- `capture game_view --output-path` 默认输出 1280 × 720。Game 视图的宽高比不是 16 : 9 时，截出来的图会被拉伸（场地看起来变宽，面板的位置也不对）。按播放模式下读到的 `Screen.width`、`Screen.height` 传 `--width`、`--height`。同一个文件名被文件工具读过一次之后再截，读到的可能还是上一张（缓存），每次换文件名。
- 用 `Camera.Render()` 渲染到 RenderTexture 再 `ReadPixels` 到 `Texture2D`，得到的图像方向是正的，`EncodeToPNG` 直接可用，不要再上下翻转。往图集里写第 r 行时，目标纵坐标用 `(总行数 − 1 − r) × 格子边长`，第一行才会在图片顶部。每条条带用一张独立的图集，共用的话只剩最后一条。
- **RenderTexture 要在进入播放模式之后创建。** 2026-12-20 把条带图的脚本改成在编辑模式下挂回调（armed）再启动播放，渲染目标是在挂回调时建的；进入播放后它已经失效，32 帧读回来全是同一种颜色加格子缝，看起来像"机位不对"。把 `new RenderTexture` 挪到回调的初始化那一步（已经在播放模式里）就正常了。先用一个已知位置（比如某个方块的 `renderer.bounds.center`）试渲染一帧，确认相机和读回没问题，再去拍接触。

## 6. 组件与场景操作

- 字段名用序列化的内部名字，不是 C# 属性名：灯光类型是 `m_Type`（1 = Directional），强度是 `m_Intensity`，材质槽是 `MeshRenderer` 的 `m_Materials.Array.data[0]`，相机的正交尺寸是 `orthographic size`。
- `component set_field` 的目标是 GameObject 时必须带 `component` 参数。布尔值要写 JSON 的 `true` / `false`，写 `0` 会抛 FormatException。对象引用可以传资源路径字符串。
- `gameobject create` 没有 `position` 参数，位置用 `set_transform` 另设；`create_many` 生成的子对象叫 `<名字>1..N`，之后要改名。用 MCP 添加的 Camera 没有 `UniversalAdditionalCameraData`，要补上。
- 编辑模式下 `Collider.bounds` 可能是旧的，先调 `Physics.SyncTransforms()`。
- **在编辑模式下用 `script eval` 直接搭场景是可行的**：`Object.Instantiate` 复制对象和子层级，`DestroyImmediate` 去掉不要的组件，`AddComponent` 加新脚本，字段用反射赋值，最后 `scene save`。比手改场景文件稳，不会弹重载对话框。两个要点（2026-12-20 搭测试场地时确认）：
  - 用脚本建完对象之后 `sceneDirty` 可能仍是 `false`（`Scene.isDirty` 也是）。保存前显式调 `UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(UnityEngine.SceneManagement.SceneManager.GetActiveScene())`，再 `scene save`，然后读磁盘上的场景文件核对（对象数、启用状态、引用）。
  - 整套部件从现有对象复制最省事：`Instantiate(源对象, 新父对象)` 会带上网格、材质、渲染体和碰撞体的设置，之后只改 `localPosition`、`localScale`（`localRotation` 设回 identity）和碰撞体的 `size`、`center`。父对象有旋转或缩放时注意 `Instantiate` 默认保留的是本地的变换值。
- 相机上挂的 `OrthoFitCamera` 是 `[ExecuteAlways]`，靠 `Update` 取景；编辑器在后台时 `Update` 不跑，脚本改完启用状态之后读到的相机还是旧取景。验证取景要显式触发一次（反射调它的私有方法 `Fit`），或者等编辑器获得焦点。
- 脚本新建的对象不会自动选中、也不会进 Undo 记录；要反复重建的话，脚本开头按名字把上一次建的根对象 `DestroyImmediate` 掉（遍历 `SceneManager.GetActiveScene().GetRootGameObjects()`，不要用 `GameObject.Find`，它找不到停用的）。**先把要销毁的收集进列表，遍历完再销毁**：一边枚举 `Resources.FindObjectsOfTypeAll<Transform>()` 一边 `DestroyImmediate`，会抛 MissingReferenceException，编辑器里当前场景会缺掉一块（2026-12-20 重建测试场地时 `Arena 2` 短暂消失；磁盘上的文件没受影响，重建之后恢复）。
- `AddComponent` 触发的 `OnEnable` 早于字段赋值。`[ExecuteAlways]` 的脚本如果在 `OnEnable` 里按字段干活（比如取景），字段填好之后要再触发一次，或者等编辑器重绘时的 `Update`。
- `scene create` 建出来的是空场景，相机、灯光都要自己加。
- **加层、改层碰撞矩阵**。层名在 `ProjectSettings/TagManager.asset`（`layers` 数组，第 8 个起是用户层，空字符串表示没用）；3D 物理的碰撞矩阵在 `ProjectSettings/DynamicsManager.asset`（没有 `PhysicsManager.asset` 这个文件），属性 `m_LayerCollisionMatrix` 是 32 个无符号整数，每行是一位掩码。两个都用 `SerializedObject` 改，再 `AssetDatabase.SaveAssets()`；运行时用 `Physics.GetIgnoreLayerCollision(a, b)` 核对。保存时 Unity 会把这两个文件升级成新的序列化格式（版本号变化、去掉尾部的空层、多一行默认值），是正常现象。
- **用代码搭的界面要测指针命中**：`EventSystem.RaycastAll(new PointerEventData(EventSystem.current) { position = 屏幕坐标 }, results)`，看 `results[0]` 是哪个物体，不需要动鼠标。叠放时只有最上面那个目标收到事件，盖在上面的层（滑条的轨道、把手）各自都要挂组件。`TopAnchored` 建出来的矩形轴心在顶边中点，局部 y 的范围是 [−高度, 0]，取点时别写成正的。
- `BallTuningPanel` 组件挂在场景对象 `Ball Tuning UI` 上，运行时搭出来的界面在另一个根对象 `Runtime UI` 下：对组件用 `GetComponentInChildren` 找不到滑条和画布，要从某一行的 `Slider` 往上 `GetComponentInParent<ScrollRect>()`、`<Canvas>()`。
- 嵌套的私有 MonoBehaviour 可以直接 `AddComponent<T>()`。
- **中文显示**：内置的 `LegacyRuntime.ttf` 画不了中文，`Font.HasCharacter('球')` 对它也返回 true，不能用这个判断。用 `Font.GetOSInstalledFontNames()` 查有没有装中文字体（本机有微软雅黑、黑体等），再 `Font.CreateDynamicFontFromOSFont("Microsoft YaHei", 字号)`。带候选数组的重载对不存在的字体名也会返回对象，不要拿返回值判断找没找到。
- Game 视图大小变化的那一拍，`Screen.width`、`Screen.height` 已经是新值，画布还没重新缩放；换算坐标时乘 `canvas.scaleFactor`。

## 7. 形变与物理相关的坑

- **插值刚体不要瞬移**。设置 `rb.position` 会让渲染位置在传送前的姿态上停最多一个物理步，然后跳过去。
- **碰撞事件比画面上的接触早**，球会提前停在离墙 0.01–0.3 m 的位置（30 m/s 时，见 [DESIGN.md](DESIGN.md) 3.2；2026-12-19 量到最长 0.30 m）。要判断"球贴到墙没有"，用 `Dot(rb.position − GroundPoint, GroundNormal) − Radius`，注意相减的方向。触发条件要放宽（比如间隙 ≤ 0.1 m），不要按"墙面 − 半径"的极限值算。
- **用"离墙那一刻离实体多远"找异常接触时，要分清提前停车和真的离谱**。连续碰撞检测让球提前停下，接触开始时球心离实体 0.5–1.0 m 是正常的（爆发后 84 m/s 时更远）；离墙时球心离所有实体超过 0.75 m、甚至 3 m 以上，才是接触过程中球离开了实体（`Arena 2` 里滑出 1 m 宽的方块，见 [DESIGN.md](DESIGN.md) 第 6 节）。排查的顺序：先看每次接触开始时撞的是哪个碰撞体（`_faceBox`），再看离墙时的位置。
- 压扁形状的底面锚在射线求出的墙面点上，不要锚在"球心沿法线退一个半径"的位置。射线最长要半径加 1 m（一步的路程），打不中时取方块上离球心最近的点。射线太短的后果见 [PROGRESS.md](PROGRESS.md) 决策 18。
- 碰撞回调里读到的接触点在球上，不在墙面上。
- **测触墙时序要锁渲染帧率**：`Time.captureFramerate = 60`。后台编辑器的帧间隔不均匀，不锁的话结果随机。按物理步采样要挂 `MonoBehaviour` 在 `FixedUpdate` 里做。详见 [PROGRESS.md](PROGRESS.md) 的"验证方式"。
- **运行时程序集里不能用 `UnityEditor.SessionState`**。挂在球上的临时记录器要把结果写进自己的静态字段，再用 `script eval` 去读。
- **编译状态显示 `completed` 不等于新代码已加载**，域重载还要一点时间。验证前轮询"新加的私有字段是否已出现在已加载的类型上"（反射），出现之后再跑。
- **条带图的相机位置按预测撞墙点算**，30 m/s 时一步 0.3 m，预测误差会让取景框偏到场内。高速下先确认 `Screenshots/` 里那一张确实拍到了墙和球，再用它当证据。
- **用代码搭 uGUI 时，一个 RectTransform 的锚点只由一个辅助函数设**。先调"顶边对齐"再调"四向拉伸"，后者会把前者的纵向锚点覆盖掉，所有行叠在同一位置。功能测试（行数、字段读写）全过也发现不了，要截图看。
- **验证界面布局要截图**。`GetComponentsInChildren` 能确认对象都在，但看不出它们画在哪。
- **编译状态里的 `generation` 不一定递增**：编辑器有时复用同一代号重新编译。判断"新代码已加载"看 `failed: false` 加上反射确认新成员存在，不要只比代号。

- **棱的法线取早了**。连续碰撞检测在一步开始时就登记接触，引擎给的棱法线是"棱指向这一步开始时球心"的方向。受控测试：球沿 (0.8, 0.6) 方向擦过左下方方块的左上角，路径离棱 0.49 m（几何上法向占比约 0.2），报告的法线是 (−0.99, 0.17)，几乎沿着左侧面的方向，占比 0.71。控制器的 `_faceEdge`、`_graze` 和反弹方向用的都是这条法线。做受控的擦棱测试时，要让路径对步长不敏感（横向偏移要精确，不要靠斜着接近时的落点），否则一步 0.3 m 的离散采样会让实际擦过的角度和设计的差很多。
- **域重载会打断正在播放的球**。播放中触发脚本编译（偏好设置用的是默认的"继续播放并重载"）之后，控制器的私有字段（`_rb` 等）被清空，球停下并每步报空引用。只读查询时先确认 `_rb` 不为空。
- **齐平相接的方块，接缝处的"角法线"是假的**（决策 23）。引擎在每一步开始时取"离球心最近的点"来定法线；球心还在缝的另一侧时，对被撞的那块方块来说最近的点是它的角，一个面接触就被报成了棱（法线是斜的）。方块贴着摆放时看到"撞棱"，先按 `_faceBox` 的局部坐标和法线的符号找出被报的是哪个角，再查这个角外侧有没有齐平的邻居：两条边里恰好一条接着往下走，就是假角。核对用的数据：`_groundAtContact`（接触开始时的锚点）、`_transformAtContact`、`_impactDir`（入射方向）、`_prevVelocity`。
- **修正时不能只看"离球心最近的方块"**。球斜着飞离一排方块时，离球心最近的可以是刚离开的另一块方块的真角，或者 1.4 m 内根本没有别的方块；按"最近的方块"判断会把被报的假角放过去。先看引擎报的那一块。要复现这类少见情形（300 秒里 2 次），别靠运气：给每颗球挂一个按拍的环形缓冲（时间、阶段、位置、速度），命中条件时把接触前后的轨迹连同控制器记下的入射方向、法线、锚点一起倒出来，一次就能看清是谁、从哪来、为什么漏。
- **引擎登记接触的范围是一步的路程**（84 m/s 时 0.84 m），球只是路过、并不碰到一个方块时也会产生碰撞回调。要知道"球到底会不会碰到"，沿入射方向做 `Physics.SphereCast`（半径取 R − 0.03，免得起点已经贴着时算重叠）。量的起点要用**接触前最后一个 `Flight` 时刻的位置**：用接触之后的位置，球已经按控制器给的新速度在动，斜着撞上的真实接触会被误判成"碰不到"（第一次量出 29%，改对之后是 24%）。先 `CheckSphere` 再投射，分"现在挨着 / 前方会碰到 / 碰不到"三类。
- 用 Python 算方块坐标当字典键时注意 2 × 2 的实心块中心在半整数上（x.5），`RoundToInt(x)` 会把两列并成一列；键用 `RoundToInt(2x)`、`RoundToInt(2y)`。

## 8. 验证方法

所有者会逐帧审阅，所以交付前要自己先量。场地里有了固定障碍物之后，再加一个指标：**连续多少次接触没碰到地面、没碰到天花板**。严格的镜面反射下这个数可以无限增长（实测 98 以上，球卡在上排障碍物和天花板之间）；出射方向有随机偏转时应在十几以内。两类手段：

- **数值记录**：下面第 9 节的骨架。一次记 8 次撞墙，覆盖四种墙各两次。值得记的量：球面离墙的间隙（物理位置和渲染位置各一个）、网格沿法线的最大厚度（压扁 → 蓄力应该单调变厚）、`TopLead` 的大小、从物理触墙到开始压缩的时间。
- **固定机位条带图**：下面第 10 节的骨架。相机临时架在预测的撞墙点旁，每 2 个 tick 渲染一帧，18 帧拼成 9 × 2 的图，大约覆盖 0.25 秒。

另外还有静态姿态表的办法，不需要自动步进：把刚体设成 kinematic，用 `SteeredBounceController.DebugSetPose` 直接指定形变状态，通过反射调用 `ContactSquashDeformer.Deform`，再把相机挪近渲染。这条在 2026-12-18 之后没有重新验证过，用之前先试一帧。

**确定性回归**（2026-12-19 起可用），用来确认一次改动没有碰到撞墙行为：

1. 留基线之前先让设置在第一帧之前就位。在编辑模式下 `script eval`：`UnityEngine.Random.InitState(种子)`、`Time.captureFramerate = 60`，停用 `Arena/Obstacles`、`Arena B/Obstacles` 和多出来的 8 颗球（`Sphere 2`–`Sphere 5`、`Plain Ball 2`–`Plain Ball 5`，它们每次反弹也取随机数，不停用的话第一颗球的随机序列就变了）；再挂一个 `EditorApplication.playModeStateChanged` 回调（委托类型是 `System.Action<UnityEditor.PlayModeStateChange>`，没有 `PlayModeStateChangeHandler` 这个名字），在 `EnteredPlayMode` 时再播一次种子、锁一次帧率，然后把自己摘掉。工程设置里进入播放时不重载域（`ProjectSettings/EditorSettings.asset` 里 `m_EnterPlayModeOptionsEnabled: 1`、`m_EnterPlayModeOptions: 1`），编辑模式下播的种子和挂的回调都会带进播放。

   2026-12-20 加了测试场地之后默认的启用状态反过来了（`Arena 2`、`Arena 2 B` 启用，`Arena`、`Arena B` 停用）：准备脚本要先停用新的一对（它们的 10 颗球同样取随机数）、启用旧的一对，跑完由恢复脚本切回默认。找这四个根对象用 `SceneManager.GetActiveScene().GetRootGameObjects()` 遍历，`GameObject.Find` 找不到停用的。

   早先的做法是挂 `EditorApplication.update`、在"进入播放后的第一拍"设置。2026-12-20 起 `playmode start` 之后播放循环立刻自己推进，回调的第一拍到时 `Time.time` 已经是好几秒，来不及了。

2. 开自动步进、进入播放，跑够基线的时长（锁了帧率之后模拟时间比真实时间快，63 秒真实时间跑了 85 秒），`script eval` 读 `BounceLog`，输出重定向存成文件。它是 JSON 字符串，用 Python 的 `json.loads` 还原。

3. 改完代码后用同一个种子、同样的步骤再跑一遍，逐行比对。帧率锁定后同样的输入得到同样的轨迹：2026-12-20 改了球所在的层、射线的掩码、面板、说明框和颜色之后，`48ac492` 时留下的 129 行基线逐行一致，连时间戳都一样。

4. `BounceLog` 只留最近 200 行，跑久了开头会被挤掉：比较时取两边长度的较小值，或者别跑太久。基线本身就有 200 行时一次跑不完重叠段，就换几个运行时长多跑几次，把窗口错开（2026-12-20 带障碍物的基线覆盖 50.8–86.8 秒，跑了 34、38、50 秒墙钟三次），按时间戳对齐之后合起来要盖住基线的整个窗口。窗口按日志里的 `Time.time` 看，不按 `sleep` 的秒数：后台编辑器跑得比实时快，而且快慢会变（同样是 38 秒墙钟，一次到 88.9 秒，一次到 90.4 秒）。

5. 跑完在编辑模式下把停用的对象重新启用、启用状态切回默认，`Time.captureFramerate` 设回 0，不要保存场景。停用之后 `GameObject.Find` 找不到这些对象（它只找激活的），要用 `parent.Find(名字)`；准备脚本里如果用 `GameObject.Find` 读它们的最后一句出错，前面的停用已经生效，而调用方只看到"失败"，对象就一直停用着。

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

`Main Camera` 上挂着 `OrthoFitCamera`。它只在编辑模式下取景，播放模式下进入时取一次之后就不再动相机，所以播放模式下临时挪相机拍条带图不受影响；编辑模式下挪会被它改回来。

要拍撞障碍物的接触，不用预测撞墙点。2026-12-19 用的办法：挂一个 `EditorApplication.update` 回调，等控制器的 `PhaseName` 从 `Flight` 变成 `Compress`、并且 `GroundPoint` 不在四面外墙上（|x| < 9.4、0.6 < y < 11.4）时触发；按法线是否沿坐标轴（|n.x| > 0.99 或 |n.y| > 0.99）区分撞面和撞棱，一张图只拍其中一种。机位：相机放在 `GroundPoint` 上，正交尺寸 1.2，每帧用 `cam.Render()` 渲染到 160 × 160 的 RenderTexture（渲染时把 `aspect` 设成 1，画面就是 2.4 m × 2.4 m），每个编辑器 tick 一帧，24 帧拼成 8 × 3 的图集；拍完把相机的位置、旋转、尺寸、`aspect`、`targetTexture` 和 `RenderTexture.active` 全部还原。模板文件在仓库外，需要时按这些要点重写。

读条带图别只靠眼睛。一格只有 160 像素；触发的时候球可能已经沿着面滑出去一段（锚点跟着滑行走），方块的边要从图上的灰色区域量，不能按几何去推。可靠的做法是写个小脚本按格子统计像素（红 = 球，亮灰 = 障碍物，暗 = 背板），给出每帧两类像素的包围盒：格子中心是触发时的 `GroundPoint`，每像素 1.5 cm。这次肉眼把一张图里并不存在的灰条看了出来，像素统计才纠正过来。

拍多条时给文件名加序号：`HHmmss` 精度到秒，同一秒里的第二张会覆盖第一张（2026-12-19 丢过一张）。

回调里凡是提前 `return` 的分支，都会跳过写在回调末尾的结果汇总。把 `SessionState.SetString` 放在回调开头，否则读回来的一直是 armed。

擦棱很少：一段 200 次反弹的记录里 41 次撞棱只有 6 次法向占比不到一半。想拍擦棱的条带图，触发条件要按 `_graze`（私有字段，反射读）来筛，并把等待时间放长。这是原场地（方块 2.5 m 宽）的情形；测试场地 `Arena 2` 里方块只有 1 m，密集摆法下 30 秒就有 80 次左右撞在棱上，不用筛。

在 `Arena 2` 里拍球撞 1 × 1 方块的条带图（2026-12-20）：回调等任意一颗形变球的 `PhaseName` 变成 `Compress`，用 `_faceBox` 确认撞的是 `Arena 2/Obstacles` 下的方块、`_faceEdge` 区分撞面和撞棱；机位两种——固定在 `GroundPoint` 上（看球和方块的相对位置），或者每帧跟着刚体走（看形状本身）；正交尺寸 1.6，每格 128 像素即 3.2 m，每帧一拍，32 帧拼成 8 × 4，约 0.53 秒。`Time.captureFramerate = 60` 放在回调的初始化那一步。`Screenshots/arena2_strip_face_fixed.png`、`arena2_strip_edge_fixed.png`、`arena2_strip_edge_follow.png`（不纳入版本控制）。

密集摆法（七组结构）下按 `_faceBox` 的局部位置和法线挑要拍的结构：长条是中心 y = 31 的方块，再按接触点（用 `_groundAtContact`，接触后 `GroundPoint` 已经开始滑行）离最近一条缝（半整数坐标）的距离分"面的中部"（≥ 0.25）和"正撞在缝上"（≤ 0.10）；五级楼梯是 x 在 ±12..±16、y 在 35..39 的方块，按法线分踏面（朝上）和立面（朝左右）；金字塔暴露的踏面是中心 y = 43、44、45 三行里、x 在上一行范围之外的方块。楼梯用跟着球走的机位、每格 4 m（正交尺寸 2），能同时看到几级台阶。读图时每一列是一帧、各在自己的格子里，球在格内的位移才是它每帧的移动（长条上滑行每帧十来厘米），不要拿相邻两列的像素差当位移。格子边界上的细竖线是上一层方块立面的侧影，不是接缝。结果在 `Screenshots/arena2d_strip_bar_face.png`、`arena2d_strip_bar_seam.png`、`arena2d_strip_stair_tread.png`、`arena2d_strip_stair_riser.png`、`arena2d_strip_pyramid_tread.png`。

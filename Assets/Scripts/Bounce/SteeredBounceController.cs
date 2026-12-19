using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 打砖块式的弹球：无重力、恒速直线飞行，撞到场地任何一面墙（地面、天花板、左右墙）都按镜面反射——
/// 只改变方向，速率不变，在封闭场地里不断往复。
/// 反弹形变分四个阶段，对任意朝向的墙面通用：
/// 撞墙后沿速度方向拉长的形状折叠成贴墙的压扁形状（蓄力的倒放），
/// 蓄力时从压扁形状沿反射方向逐渐拉长；蓄力一结束就以反射后的速度离墙（离墙初期是整个反弹最快的阶段），
/// 离墙阶段只是让形状追上刚体——球心抬回、底面松开。
/// 撞墙压缩时底座带着切向动量沿墙滑行、刹住，球顶靠惯性相对底座前冲。
/// 形变只有一族：沿一条轴伸缩的形状（飞行中沿速度方向，蓄力时沿出射方向），
/// 再由 ContactSquashDeformer 和贴墙的截球体压扁形状按 AnchorBlend 插值。
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class SteeredBounceController : MonoBehaviour
{
    enum Phase { Flight, Compress, Charge, Push }

    [Header("运动（打砖块）")]
    [Tooltip("初始出射角度（度，相对 +x 轴，在 xy 平面内）。墙面是镜面反射，这个角度会一直保持；限制在 10°–80°，免得来回走同一条直线")]
    [Range(10f, 80f)] public float launchPitch = 62f;
    [Tooltip("飞行速度（m/s），恒定不变：无重力、直线飞行、撞墙只改变方向。运行时修改（检视面板或 BallTuningPanel）立即生效：当前速度按新速率缩放，方向不变")]
    public float launchSpeed = 30f;
    [Tooltip("初始朝右（+x）出射；关闭则朝左")]
    public bool launchRight = true;

    [Header("撞墙节奏")]
    [Tooltip("撞墙压缩时长（秒）")]
    public float compressionTime = 0.026f;
    [Tooltip("蓄力时长（秒），压扁在这段时间转向出射方向并拉长")]
    public float chargeTime = 0.036f;
    [Tooltip("离墙后形状追上刚体的时长（秒）：球心抬回刚体位置、底面松开。离墙那一瞬间球就已经是出射速度")]
    public float pushTime = 0.064f;
    [Tooltip("撞墙后底座保留入射速度的切向分量沿墙滑行，压缩开始后在这段时间内减速到零（秒）：0 = 不滑行")]
    public float slideTime = 0.06f;
    [Tooltip("贴墙之后、压缩开始推进之前，切向滑行保留的比例：0 = 这一段只沿法向靠近（看起来是垂直压向墙面），1 = 全速滑行")]
    [Range(0f, 1f)] public float preSlideRatio = 0.3f;

    [Header("接触形变")]
    [Tooltip("最大压扁角度（度）：60 ≈ 厚度压缩 20%，75 ≈ 29%，80 ≈ 32%，85 ≈ 36%，越大越扁")]
    [Range(0f, 85f)] public float maxSquashAngle = 80f;
    [Tooltip("法向撞击速度达到该值时压扁量到上限（m/s）：斜着擦墙比正面撞墙压得浅")]
    public float squashRefSpeed = 5.34f;
    [Tooltip("满压扁时接触阶段球心离墙面的距离（相对半径），越低底面越大。撞得浅、压得薄时，按压扁形状的厚度同比放大")]
    public float contactCenterHeight = 0.59f;
    [Tooltip("蓄力末端沿出射方向的伸长量（相对半径）；离墙后保持这个伸长量")]
    public float chargeStretch = 0.8f;
    [Tooltip("顶面前冲：压缩期间球顶比底座多走的沿墙距离 = min(入射切向速度, 一半飞行速度) × 此值（秒）。底座刹住时球顶靠惯性继续向前，0 = 关闭")]
    public float topLeadTime = 0.025f;
    [Tooltip("顶面前冲量的上限（相对半径）：速度高了以后前冲量不再随速度增长，球顶最多比底座多走这么远")]
    public float maxTopLead = 0.1f;
    [Tooltip("撞击前冲：压缩刚开始那一帧球顶沿墙往前带的位移（相对半径），随压缩消退。0 = 关闭")]
    public float impactLead = 0.15f;

    [Header("飞行形变")]
    [Tooltip("离墙后形变弹簧频率（Hz），决定压扁转拉伸的速度")]
    public float deformFrequency = 10f;
    [Tooltip("形变弹簧阻尼比")]
    public float deformDamping = 0.32f;
    [Tooltip("飞行拉伸量 = stretchPerSpeed × 速度。飞行中只略微拉长；压扁、蓄力、离墙的形变不随它变")]
    public float stretchPerSpeed = 0.0188f;
    [Tooltip("飞行拉伸量的上限（相对半径），速度再高也不超过它")]
    public float maxStretch = 0.112f;
    [Tooltip("离墙瞬间形变弹簧的初速度（/s）；0 = 保持蓄力末端的伸长量直接回弹")]
    public float releaseKick = 0f;

    [Header("弹出爆发")]
    [Tooltip("离墙瞬间的速度超出匀速的比例：0.5 = 以 1.5 倍匀速弹出，再衰减回匀速。0 = 不加速")]
    public float burstRatio = 1f;
    [Tooltip("多出来的速度衰减到所剩无几所用的时间（秒）")]
    public float burstDecay = 0.087f;
    [Tooltip("爆发期间额外的拉伸量（相对半径），随多出来的速度一起衰减。离墙时球被弹出速度拉得更长")]
    public float burstStretch = 0.6f;

    [Header("安全")]
    [Tooltip("低于此高度时重置到起始位置重新发出")]
    public float respawnY = -5f;

    // 形变状态（世界坐标），供 ContactSquashDeformer 读取
    /// <summary>伸缩轴，是一条线（不分正负）</summary>
    public Vector3 DeformAxis { get; private set; } = Vector3.up;
    /// <summary>墙面接触点：压扁形状以它为锚贴在墙面上</summary>
    public Vector3 GroundPoint { get; private set; }
    /// <summary>墙面的法线（指向场地内）</summary>
    public Vector3 GroundNormal { get; private set; } = Vector3.up;
    /// <summary>沿轴的应变：负 = 沿轴压缩，正 = 沿轴拉伸（相对球半径）</summary>
    public float Strain { get; private set; }
    /// <summary>截球体压扁形状的压扁角度（弧度）</summary>
    public float SquashAngle { get; private set; }
    /// <summary>1 = 沿轴伸缩的形状，0 = 截球体压扁形状</summary>
    public float AnchorBlend { get; private set; } = 1f;
    /// <summary>
    /// 沿轴形状的球心相对刚体位置的偏移（世界坐标）：接触阶段把球心压向墙面形成底面，飞行中为零
    /// </summary>
    public Vector3 AxialOffset { get; private set; }
    /// <summary>球顶相对底座的前冲位移（世界坐标，平行于墙面）：离墙越远的点偏移越大，底面不动</summary>
    public Vector3 TopLead { get; private set; }
    public float Radius { get; private set; } = 0.5f;
    public string PhaseName => _phase.ToString();

    /// <summary>每次反弹的记录，便于调试验证</summary>
    public readonly List<string> BounceLog = new List<string>();

    Rigidbody _rb;
    Vector3 _prevVelocity;      // 本物理步之前的速度 = 撞击速度
    Phase _phase = Phase.Flight;
    float _phaseStart;
    float _contactTime;
    float _squashTarget;
    float _speedApplied;      // 当前速度对应的 launchSpeed；不相等说明运行时改了速度（见 SyncSpeed）
    const float MinLaunchSpeed = 0.5f; // 再慢兜底重置就失效了：它靠"速度低于 launchSpeed 的 20%"判断球卡住
    Vector3 _impactDir;         // 入射速度方向
    Vector3 _launchDir;         // 反射后的出射方向
    float _strainVel;
    float _lastBounceTime = -10f;
    bool _debugHold;
    Vector3 _spawnPoint;
    Vector3 _impactAxis;        // 撞墙时的伸缩轴 = 入射速度方向
    float _impactStrain;        // 撞墙时的飞行应变，压缩从这里消退
    // 蓄力末端沿轴形状的占比，剩下的压扁成分留到离墙阶段消掉
    const float ChargeBlendEnd = 0.8f;
    float _chargeFrom;         // 蓄力进度 e 的起点：普通反弹从 0 开始；蓄力中遇到拐角时从拐角那一刻的进度续上
    float _burst;              // 爆发剩余的额外速度（m/s）：离墙时设为 launchSpeed × burstRatio，之后按指数衰减到零
    float _burst0;             // 这次爆发的初始额外速度，用来算额外拉伸量的比例
    Vector3 _slideVelocity;     // 撞墙后保留的切向速度
    Vector3 _leadMax;           // 压缩末端球顶相对底座的前冲位移
    Vector3 _impactLeadVec;    // 压缩开始那一瞬间的撞击前冲位移（沿切向），随压缩消退到零
    Vector3 _takeOffOffset;     // 离墙瞬间球心相对刚体的偏移，离墙阶段衰减到零
    Vector3 _groundAtContact;   // 撞墙时的墙面点和渲染位置，压扁形状的锚点由此跟着滑行走
    Vector3 _transformAtContact;
    ContactSquashDeformer _deformer;   // 用来按压扁量算出压扁形状的厚度
    float _contactCenterHeight;        // 本次接触球心离墙面的距离（相对半径）
    float _normalSpeed;                // 入射速度的法向分量
    bool _contactVisible;              // 刚体是否已经贴到墙面（FixedUpdate 里按物理位置判定）
    bool _compressStarted;             // Update 是否已经推进过压缩（用来在第一帧记 _phaseStart 和清 _slideClock）
    float _slideClock;                 // 滑行减速的时钟（秒）：随压缩推进在 Update 里累加，压缩不推进它就不走
    const float ContactGap = 0.03f;    // 球面离墙多近算贴到墙面（米）：撞地面/天花板时连续碰撞检测本来就停在这个距离内，不用补
    const float ContactTimeout = 1f;   // 等贴墙的安全兜底（秒），只在球被卡住时起作用；正常的等待由位置决定（见 Update）

    void Awake()
    {
        _rb = GetComponent<Rigidbody>();
        _deformer = GetComponent<ContactSquashDeformer>();
        // 打砖块的球不受重力：恒速直线飞行。运动限制在 xy 平面内：接触法线里混进的极小 z 分量没有任何东西
        // 把它拉回来，不锁住的话球会慢慢漂出场地的进深范围
        _rb.useGravity = false;
        _rb.constraints = RigidbodyConstraints.FreezeRotation | RigidbodyConstraints.FreezePositionZ;

        var col = GetComponent<SphereCollider>();
        if (col != null)
        {
            Radius = col.radius;
            // 反弹速度和贴墙后的滑行都由本组件决定：碰撞体不能带弹性——否则撞墙那一步求解器会先把球弹开
            // （位置已按反弹速度积分），OnCollisionEnter 再处理已经晚了，球会先跳一下；
            // 也不能带摩擦——否则滑行速度会被墙面吃掉。
            // 用运行时副本，不改动项目里的材质资源
            if (col.sharedMaterial != null)
            {
                var mat = new PhysicsMaterial(col.sharedMaterial.name + " (no bounce)")
                {
                    bounciness = 0f,
                    bounceCombine = PhysicsMaterialCombine.Minimum,
                    dynamicFriction = 0f,
                    staticFriction = 0f,
                    frictionCombine = PhysicsMaterialCombine.Minimum,
                };
                col.sharedMaterial = mat;
            }
        }
        _spawnPoint = transform.position;

        launchSpeed = Mathf.Max(launchSpeed, MinLaunchSpeed);
        _speedApplied = launchSpeed;
    }

    void Start()
    {
        Launch(InitialDirection());
    }

    /// <summary>
    /// 运行时改了 launchSpeed（检视面板或 BallTuningPanel）：立即按新速率缩放当前速度，方向不变。
    /// 放在记录 _prevVelocity 之前，本步的碰撞回调看到的才是新速度
    /// </summary>
    void SyncSpeed()
    {
        if (Mathf.Approximately(launchSpeed, _speedApplied)) return;

        if (float.IsNaN(launchSpeed) || float.IsInfinity(launchSpeed)) launchSpeed = _speedApplied;
        launchSpeed = Mathf.Max(launchSpeed, MinLaunchSpeed);
        float k = launchSpeed / _speedApplied;
        _speedApplied = launchSpeed;
        if (_debugHold) return;

        if (_phase == Phase.Flight || _phase == Phase.Push)
        {
            _rb.linearVelocity *= k;
            _burst *= k; // 爆发的额外速度按同样比例缩放，弹出速度相对匀速的比例不变
        }
        else if (_phase == Phase.Compress || _phase == Phase.Charge)
        {
            // 贴墙期间的速度由 FixedUpdate 按 _slideVelocity 和 _normalSpeed 逐步给定，两者同比缩放；
            // 压扁量和前冲量是按撞击那一刻的速度定的，保持不变。出射速度在 TakeOff 里取 launchSpeed
            _slideVelocity *= k;
            _normalSpeed *= k;
        }
    }

    /// <summary>
    /// 弹出爆发的衰减：离墙时球以 launchSpeed × (1 + burstRatio) 飞出，多出来的速度在每个物理步里按指数衰减，
    /// 速率回到 launchSpeed 为止。方向沿当前速度——离墙和飞行阶段的速度都是自由的，没有别的逻辑改写它的方向
    /// </summary>
    void DecayBurst()
    {
        if (_burst <= 0f || _debugHold) return;

        Vector3 v = _rb.linearVelocity;
        if (v.sqrMagnitude < 1e-6f) { _burst = 0f; return; }

        // 衰减到初始额外速度的 5% 所用的时间就是 burstDecay
        float tau = Mathf.Max(burstDecay, 1e-3f) / Mathf.Log(20f);
        _burst *= Mathf.Exp(-Time.fixedDeltaTime / tau);
        if (_burst < 0.01f * launchSpeed * burstRatio) _burst = 0f;
        _rb.linearVelocity = v.normalized * (launchSpeed + _burst);
    }

    void FixedUpdate()
    {
        SyncSpeed();
        DecayBurst();
        _prevVelocity = _rb.linearVelocity;

        if ((_phase == Phase.Compress || _phase == Phase.Charge) && !_debugHold)
        {
            // 贴墙期间沿墙面的速度：入射速度的切向分量带进压扁过程，在压缩开始推进之后、在 slideTime 内平滑减速到零。
            // 开关直接用形变本身（SquashAngle > 0 说明 Update 已经推进过压缩），滑行和形变严格同时开始：
            // 用"贴墙"或"Update 跑过了"当开关的话，置位之后到形变真正推进之间总有物理步，这些步里球贴着墙滑行却不形变。
            // 但压缩推进之前那几帧球只沿法向靠近，看起来是垂直压向墙面；速度高、压缩短的时候很明显。
            // 所以这一段保留一部分切向速度（preSlideRatio），压缩一开始就升到全速。比例不大，即使空滑一两帧位移也有限
            // 减速的时钟 _slideClock 由 Update 随压缩推进累加，不用墙钟：滑行速度是每个物理步给的，压缩进度只在渲染帧推进，
            // 帧率低时两个渲染帧之间有很多物理步，用墙钟的话滑行会跑在形变前面。
            // 离墙阶段不接管速度——球已经是自由的出射运动
            bool sliding = _phase == Phase.Charge || SquashAngle > 0f;
            float slideScale = sliding
                ? 1f - Mathf.SmoothStep(0f, 1f, _slideClock / Mathf.Max(slideTime, 1e-3f))
                : preSlideRatio;
            Vector3 tangent = _slideVelocity * slideScale;
            Vector3 along = Vector3.Dot(_rb.linearVelocity, GroundNormal) * GroundNormal;

            // 连续碰撞检测会让球提前停下，停下时离墙多远取决于那一步走了多远：法向速度越大停得越远
            // （步长 0.01 s 时，6.5 m/s 停在 0–0.05 m）。贴墙期间按原来的法向速度靠近，直到真正贴到墙面——
            // 否则球是悬着形变的，看起来还没碰到墙就开始收缩。最后一步减速，一步走完剩余间隙，不越过墙面
            float gap = Vector3.Dot(_rb.position - GroundPoint, GroundNormal) - Radius;
            if (gap > 0f)
                along = -GroundNormal * Mathf.Min(_normalSpeed, gap / Time.fixedDeltaTime);
            _rb.linearVelocity = along + tangent;

            // 刚体贴到墙面就开始压缩。判定放在物理步里按物理位置做，不看渲染位置：插值让渲染位置落后于刚体，
            // 等它追上来才开始的话，渲染位置会先把之前欠的切向位移补完——球保持不形变的飞行形状沿墙平移一两帧。
            // 这里的 rb.position 是上一步模拟之后的位置。兜底：刚体 1 秒内还没贴到墙（被卡住），不再等
            if (!_contactVisible)
            {
                bool stuck = _rb.linearVelocity.sqrMagnitude < 1e-6f;
                if (gap <= ContactGap || (stuck && Time.time - _contactTime >= ContactTimeout))
                {
                    _contactVisible = true;
                    _phaseStart = Time.time;
                }
            }
        }

        // 兜底：飞行中速度掉了（例如被挤进拐角停住），回到起始位置重新发出
        bool flying = _phase == Phase.Flight && !_debugHold;
        if (flying && Time.time - _lastBounceTime > 0.5f &&
            _prevVelocity.sqrMagnitude < 0.04f * launchSpeed * launchSpeed)
            Respawn();

        if (transform.position.y < respawnY || Mathf.Abs(transform.position.x) > 100f) Respawn();
    }

    void Update()
    {
        if (_debugHold) return;

        // 压扁形状的锚点跟着滑行走：每帧用插值后的渲染位置更新（放在 FixedUpdate 里一帧才更新一次，
        // 滑行时形状会一步一停）。离墙之后锚点留在离墙点，不再跟着球走
        if (_phase == Phase.Compress || _phase == Phase.Charge)
            GroundPoint = _groundAtContact
                + Vector3.ProjectOnPlane(transform.position - _transformAtContact, GroundNormal);

        if (_phase == Phase.Compress)
        {
            // 开始压缩的判定在 FixedUpdate 里按物理位置做（_contactVisible）。渲染帧可以先于那个物理步到达，
            // 这时保持飞行形状、不推进压缩
            if (!_contactVisible)
            {
                AnchorBlend = 1f;
                SquashAngle = 0f;
                AxialOffset = Vector3.zero;
                TopLead = Vector3.zero;
                return;
            }

            // 压缩从这一帧开始推进，滑行也从这一帧起算（见 FixedUpdate）：贴墙之后、这一帧之前球静止贴着墙
            if (!_compressStarted)
            {
                _compressStarted = true;
                _phaseStart = Time.time;
                _slideClock = 0f;
            }
            else
            {
                _slideClock += Time.deltaTime;
            }

            float raw = (Time.time - _phaseStart) / Mathf.Max(compressionTime, 1e-4f);

            // 压缩 = 蓄力的倒放：撞墙时沿速度方向拉长的形状保持轴向不变，拉长量消退，同时球心压向墙面
            // 长出底面、折叠成压扁形状。伸缩、压扁量、球心下沉共用同一条先快后慢的曲线（像被惯性压扁），
            // 不会先单独收圆再突然变形
            float s = Mathf.Sin(Mathf.Clamp01(raw) * Mathf.PI * 0.5f);
            Strain = _impactStrain * (1f - s);
            AnchorBlend = 1f - s;
            SquashAngle = _squashTarget * s;
            AxialOffset = Vector3.Lerp(Vector3.zero, ContactCenterOffset(), s);
            // 球顶跟着惯性继续向前冲，底座已经在减速：越压越向前倾。
            // 再叠一个撞击前冲：压缩刚开始那一帧球顶就先往前带一下，随压缩消退——贴墙的前几帧球只沿法向靠近，
            // 压缩一开始却是原地压扁，看起来顿一下；这一点位移把惯性接上
            TopLead = _leadMax * s + _impactLeadVec * (1f - s);
            if (raw >= 1f)
            {
                _phase = Phase.Charge;
                _phaseStart = Time.time;
            }
        }
        else if (_phase == Phase.Charge)
        {
            // 蓄力：从前倾的压扁形状出发，前冲量松开、轴转向出射方向，沿出射方向逐渐拉长。
            // 拐角时从拐角那一刻的进度续上（_chargeFrom），形状不跳变
            float v = Mathf.Clamp01((Time.time - _phaseStart) / Mathf.Max(chargeTime, 1e-4f));
            float e = Mathf.Lerp(_chargeFrom, 1f, v * v * (3f - 2f * v));
            Strain = chargeStretch * e;
            DeformAxis = Vector3.Slerp(_impactAxis, _launchDir, e).normalized;
            AnchorBlend = ChargeBlendEnd * e;
            SquashAngle = _squashTarget;
            AxialOffset = ContactCenterOffset();
            TopLead = _leadMax * (1f - e);
            if (v >= 1f) TakeOff();
        }
        else if (_phase == Phase.Push)
        {
            // 离墙：球在 TakeOff 时以弹出速度飞出（法向和切向一起启动，没有贴着墙面单方向滑移的一段），
            // 这里让形状追上刚体。压扁角、球心偏移、拉伸量都按线性回收（匀速），pushTime 到了正好是飞行形状：
            // 原先压扁和球心偏移用先快后慢的缓出曲线，拉伸量在整个离墙阶段保持蓄力末端的值、留给飞行弹簧慢慢收，
            // 尾巴拖得长。现在拉伸量也在这里一起收，离墙阶段结束时弹簧不用再收尾。
            // 球心偏移作用在离墙瞬间冻结的偏移上，而不是每帧重新计算"到墙面锚点的向量"——后者会让起步变慢
            float w = Mathf.Clamp01((Time.time - _phaseStart) / Mathf.Max(pushTime, 1e-4f));
            Strain = Mathf.Lerp(chargeStretch, FlightStrainTarget(), w);
            AnchorBlend = Mathf.Lerp(ChargeBlendEnd, 1f, w);
            SquashAngle = _squashTarget * (1f - w);
            AxialOffset = _takeOffOffset * (1f - w);
            TopLead = Vector3.zero;
            if (w >= 1f)
            {
                _strainVel = releaseKick;
                _phase = Phase.Flight;
            }
        }
        else
        {
            // 飞行：沿速度方向略微拉伸，速度越快拉得越长，不超过 maxStretch；弹出爆发期间额外多拉一些
            Vector3 vel = _rb.linearVelocity;
            float speed = vel.magnitude;
            StepSpring(FlightStrainTarget(), Time.deltaTime);

            // 形变轴是一条线（不分正负），朝最近的一侧转
            Vector3 want = speed > 0.5f ? vel / speed : DeformAxis;
            if (Vector3.Dot(want, DeformAxis) < 0f) want = -want;
            DeformAxis = Vector3.Slerp(DeformAxis, want, 1f - Mathf.Exp(-25f * Time.deltaTime)).normalized;

            AnchorBlend = 1f;
            SquashAngle = 0f;
            AxialOffset = Vector3.zero;
            TopLead = Vector3.zero;
        }
    }

    /// <summary>接触阶段的球心相对刚体位置的偏移：球心移到墙面点外 _contactCenterHeight 处，更低则底面更大</summary>
    Vector3 ContactCenterOffset()
    {
        return GroundPoint + GroundNormal * (_contactCenterHeight * Radius) - transform.position;
    }

    /// <summary>
    /// 飞行时拉伸量的目标值：stretchPerSpeed × 速度（不超过 maxStretch），加上弹出爆发期间的额外拉伸。
    /// 额外拉伸随多出来的速度一起衰减，速度回到匀速时它也归零
    /// </summary>
    float FlightStrainTarget()
    {
        float baseStretch = Mathf.Clamp(stretchPerSpeed * _rb.linearVelocity.magnitude, 0f, maxStretch);
        float burstPart = _burst > 0f && _burst0 > 0f ? burstStretch * (_burst / _burst0) : 0f;
        return baseStretch + burstPart;
    }

    void OnCollisionEnter(Collision collision) => HandleContact(collision);

    // 球已经贴着一面墙时再撞上另一面墙（拐角）不会产生新的碰撞事件，只有 Stay
    void OnCollisionStay(Collision collision) => HandleContact(collision);

    void HandleContact(Collision collision)
    {
        if (_debugHold || collision.contactCount == 0) return;
        Vector3 n = collision.GetContact(0).normal;

        if (_phase == Phase.Flight)
        {
            // 碰撞体是零弹性的，求解器在同步里已经把法向速度吃掉了，所以用本步之前的速度判断：< 0 = 朝墙面运动
            float approach = Vector3.Dot(_prevVelocity, n);
            if (approach > -0.05f) return; // 正在离开墙面，或者只是擦过
            BeginContact(n, -approach, _prevVelocity);
            return;
        }

        // 贴墙期间（压缩、蓄力、离墙）又朝另一面墙运动：拐角，或者离墙瞬间还压着墙。
        // 当作一次新的撞墙：压扁形状换到这面墙上，出射方向按这面墙反射（见 BeginContact）。
        // 原先只把反射叠加进出射方向、形变仍然贴着第一面墙，球被第二次反射带走之后形状和位置就脱节了
        //
        // 入射速度不能用 _prevVelocity：贴墙期间的速度是 FixedUpdate 给的（只沿法向靠近、没有切向分量），
        // 按它反射出射方向会丢掉一半。真正的入射方向是球被第一面墙反射后的出射方向 _launchDir
        Vector3 incoming = _phase == Phase.Push ? _prevVelocity : _launchDir * launchSpeed;
        float approachCorner = Vector3.Dot(incoming, n);
        if (approachCorner >= -0.1f) return;
        // 朝的还是当前这面墙：不是又一次撞墙——出射方向本来就让球离开它，朝墙的运动只可能是
        // FixedUpdate 在补齐停球间隙。反射它的话球刚贴到墙就被弹开，来回震荡
        if (Vector3.Dot(n, GroundNormal) > 0.99f) return;
        // 蓄力中撞上另一面墙：球已经压扁并开始拉长，不再重新压缩，蓄力从当前进度续上
        BeginContact(n, -approachCorner, incoming, _phase == Phase.Charge);
    }

    /// <summary>
    /// normalSpeed = 入射速度沿墙面法线的分量，决定压扁量；incoming = 入射速度（世界坐标）。
    /// 拐角时（贴着另一面墙撞上这面墙）也走这里：压扁形状换到新的墙面上。
    /// 压缩中拐角：压缩从头来一遍，形状从当前的拉伸量过渡到新墙面上的压扁形状（这时拉伸量已经消退得差不多）。
    /// 蓄力中拐角（fromCharge）：球已经压扁，不再压缩，直接在新墙面上续上蓄力
    /// </summary>
    void BeginContact(Vector3 normal, float normalSpeed, Vector3 incoming, bool fromCharge = false)
    {
        _rb.angularVelocity = Vector3.zero;

        // 不在这里把球挪到墙面上：对开着插值的刚体直接改 rb.position 会打断插值，渲染位置会先停一拍
        // 再跳过去。连续碰撞检测会让球停在离墙还有一段距离的位置，这段距离由 FixedUpdate 贴墙期间走完；
        // 压扁形状以真实的墙面点为锚贴在墙上（见 ContactSquashDeformer）
        //
        // 连续碰撞检测报出的接触点在球上而不在墙面上，改用从球心沿法线反方向的射线求墙面上的点
        Vector3 point = _rb.position - normal * Radius;
        if (Physics.Raycast(_rb.position, -normal, out RaycastHit hit, Radius + 0.2f, ~0,
                QueryTriggerInteraction.Ignore) && hit.collider.attachedRigidbody != _rb)
            point = hit.point;

        // 入射速度的切向分量带进压扁过程（法向分量被墙面吸收），贴墙后在 slideTime 内减速到零（见 FixedUpdate）
        _slideVelocity = Vector3.ProjectOnPlane(incoming, normal);
        _normalSpeed = normalSpeed;
        // 顶面前冲量按切向速度算，但封顶在一半飞行速度：斜着撞侧墙时切向速度很大（撞地面时是法向速度大），
        // 不封顶的话侧墙上的前冲量会比地面上大近一倍。再加一道按半径定的绝对上限（maxTopLead）：
        // 前面那道封顶随速度增长，30 m/s 时前冲量到 0.375 m，球被剪切成很斜的形状
        float lead = Mathf.Min(Mathf.Min(_slideVelocity.magnitude, 0.5f * launchSpeed) * topLeadTime, maxTopLead * Radius);
        _leadMax = _slideVelocity.normalized * lead;
        // 撞击前冲：沿同一个切向，大小按半径定，不随速度增长（速度高时它会被压缩前冲盖过去）
        _impactLeadVec = _slideVelocity.sqrMagnitude > 1e-6f
            ? _slideVelocity.normalized * (impactLead * Radius)
            : Vector3.zero;
        // 碰撞这一步沿法向继续靠近墙面，同时带一部分切向速度（见 FixedUpdate 的 preSlideRatio）；
        // 这里的速度只管到下一个物理步，之后由 FixedUpdate 每步重设
        _rb.linearVelocity = -normal * Mathf.Max(0f, normalSpeed) + _slideVelocity * preSlideRatio;

        // 打砖块的墙面反弹：镜面反射，速率不变
        _impactDir = incoming.normalized;
        _launchDir = Vector3.Reflect(incoming, normal).normalized;

        // 撞墙前的伸缩轴就是入射速度方向（一条线，不分正负）；取与出射方向同侧的表示，蓄力时由此转向出射方向。
        // 拐角时球已经在压扁、拉伸量所剩无几：压缩曲线从这里续上，而不是从撞第一面墙时的拉伸量重新消退
        _impactAxis = DeformAxis;
        if (Vector3.Dot(_impactAxis, _launchDir) < 0f) _impactAxis = -_impactAxis;
        _impactStrain = Strain;
        _squashTarget = maxSquashAngle * Mathf.Deg2Rad * Mathf.Clamp01(normalSpeed / Mathf.Max(squashRefSpeed, 0.01f));

        // 压得越浅，压扁形状越厚，球心离墙的距离也同比放大（满压扁时就是 contactCenterHeight）。
        // 球心还按满压扁的高度放的话，蓄力时拉长的形状会伸进墙里被切掉，可见厚度反而比压扁形状还薄
        _contactCenterHeight = contactCenterHeight;
        if (_deformer != null)
        {
            float full = _deformer.SquashThickness(maxSquashAngle * Mathf.Deg2Rad);
            if (full > 1e-3f)
                _contactCenterHeight *= _deformer.SquashThickness(_squashTarget) / full;
        }
        _contactTime = Time.time;

        GroundPoint = point;
        GroundNormal = normal;
        _groundAtContact = point;
        _transformAtContact = transform.position;
        // 从当前的拉伸量开始过渡到新墙面上的压扁形状；DeformAxis 和 Strain 保持撞墙前的值，避免形状跳变
        SquashAngle = 0f;
        AnchorBlend = 1f;
        AxialOffset = Vector3.zero;
        TopLead = Vector3.zero;
        _chargeFrom = 0f;

        _phase = Phase.Compress;
        _contactVisible = false;
        _compressStarted = false;
        _slideClock = 0f;
        _phaseStart = Time.time;
        _burst = 0f; // 撞墙之后速度由贴墙逻辑接管，上一次弹出的爆发到此为止

        if (fromCharge)
        {
            // 球已经压扁并沿旧出射方向拉长了：直接在新墙面上续上蓄力。拉伸量和压扁角保持当前的值，
            // 蓄力进度从当前拉伸量对应的进度开始；轴从入射侧转向新的出射方向
            float e0 = chargeStretch > 1e-4f ? Mathf.Clamp01(Strain / chargeStretch) : 0f;
            _chargeFrom = e0;
            _impactAxis = DeformAxis;
            SquashAngle = _squashTarget;
            AnchorBlend = ChargeBlendEnd * e0;
            AxialOffset = ContactCenterOffset();
            TopLead = _leadMax * (1f - e0);
            // 这条路径不重走压缩，撞击前冲没有机会消退，不要它
            _impactLeadVec = Vector3.zero;
            _phase = Phase.Charge;
            _contactVisible = true;
            _compressStarted = true;
        }
    }

    /// <summary>
    /// 离墙：蓄力一结束就以出射速度射出，法向和切向同时启动。此时伸缩形状的球心还压在墙面点上方
    /// contactCenterHeight 处，由离墙阶段抬回刚体（见 Update），之后形变交给弹簧回弹
    /// </summary>
    void TakeOff()
    {
        // 弹出爆发：以 launchSpeed × (1 + burstRatio) 飞出，多出来的速度由 DecayBurst 衰减掉
        _burst = launchSpeed * Mathf.Max(0f, burstRatio);
        _burst0 = Mathf.Max(_burst, 1e-6f);
        _rb.linearVelocity = _launchDir * (launchSpeed + _burst);
        _rb.angularVelocity = Vector3.zero;
        DeformAxis = _launchDir;
        Strain = chargeStretch;
        _takeOffOffset = ContactCenterOffset(); // 离墙瞬间球心相对刚体的偏移（压在墙面上），离墙阶段把它衰减到零
        _lastBounceTime = Time.time;
        _phase = Phase.Push;
        _phaseStart = Time.time;

        if (BounceLog.Count > 200) BounceLog.RemoveAt(0);
        BounceLog.Add(string.Format(
            "{0:F2}s n=({1:F2},{2:F2}) in=({3:F2},{4:F2}) out=({5:F2},{6:F2}) contact={7:F0}ms squash={8:F0}deg",
            Time.time, GroundNormal.x, GroundNormal.y, _impactDir.x, _impactDir.y, _launchDir.x, _launchDir.y,
            (Time.time - _contactTime) * 1000f, _squashTarget * Mathf.Rad2Deg));
    }

    /// <summary>带阻尼弹簧的精确步进，任意帧长下都稳定</summary>
    void StepSpring(float target, float dt)
    {
        float w = 2f * Mathf.PI * Mathf.Max(deformFrequency, 0.5f);
        float z = Mathf.Clamp(deformDamping, 0.05f, 1f);
        float wd = w * Mathf.Sqrt(1f - z * z);
        float x0 = Strain - target, v0 = _strainVel;
        float e = Mathf.Exp(-z * w * dt);
        float c = Mathf.Cos(wd * dt), s = Mathf.Sin(wd * dt);
        float b = (v0 + z * w * x0) / wd;
        float x1 = e * (x0 * c + b * s);
        float v1 = e * (-z * w * (x0 * c + b * s) + wd * (b * c - x0 * s));
        Strain = target + x1;
        _strainVel = v1;
    }

    Vector3 InitialDirection()
    {
        float pitch = launchPitch * Mathf.Deg2Rad;
        return new Vector3(Mathf.Cos(pitch) * (launchRight ? 1f : -1f), Mathf.Sin(pitch), 0f);
    }

    /// <summary>沿给定方向发出（起始和重置时用）；球从原形开始，由弹簧拉到飞行拉伸量</summary>
    void Launch(Vector3 dir)
    {
        _rb.linearVelocity = dir * launchSpeed;
        _rb.angularVelocity = Vector3.zero;
        DeformAxis = dir;
        _lastBounceTime = Time.time;
        _phase = Phase.Flight;
        _burst = 0f;
    }

    void Respawn()
    {
        _rb.position = _spawnPoint;
        BounceLog.Add(string.Format("{0:F2}s respawn", Time.time));
        Launch(InitialDirection());
    }

    // 调试：固定一个形变姿态用于截图检查。centerHeight >= 0 时按接触阶段处理（球心在墙面点上方该高度处）
    public void DebugSetPose(Vector3 axis, float strain, Vector3 contact, float blend,
        float squashDeg = 0f, float centerHeight = -1f, Vector3 lead = default, Vector3 normal = default)
    {
        _debugHold = true;
        DeformAxis = axis.normalized;
        Strain = strain;
        AnchorBlend = blend;
        GroundPoint = contact;
        GroundNormal = normal.sqrMagnitude > 1e-6f ? normal.normalized : Vector3.up;
        TopLead = lead;
        SquashAngle = squashDeg * Mathf.Deg2Rad;
        AxialOffset = centerHeight < 0f
            ? Vector3.zero
            : contact + GroundNormal * centerHeight - transform.position;
    }

    public void DebugClearPose()
    {
        _debugHold = false;
    }
}

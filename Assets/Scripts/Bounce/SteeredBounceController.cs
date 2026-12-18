using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 可控反弹，分四个阶段：触地后沿速度方向拉长的形状折叠成贴地的压扁形状（蓄力的倒放），
/// 蓄力时从压扁形状沿出射方向逐渐拉长，然后蹬地——球心抬回、接触面积逐渐收缩后离地。
/// 触地压缩时底座带着入射的水平动量滑行、刹住，球顶靠惯性相对底座前冲；蹬地时水平速度沿出射方向重新加速。
/// 形变只有一族：沿一条轴伸缩的形状（飞行中沿速度方向，蓄力时沿出射方向），
/// 再由 ContactSquashDeformer 和贴地的截球体压扁形状按 AnchorBlend 插值。
/// </summary>
[RequireComponent(typeof(Rigidbody))]
public class SteeredBounceController : MonoBehaviour
{
    public enum DirectionMode { RandomCone, TowardTarget, Fixed, PlaneX }
    enum Phase { Flight, Compress, Charge, Push }

    [Header("出射")]
    [Tooltip("出射仰角（度，相对地面）")]
    public float launchPitch = 62f;
    [Tooltip("出射速度（m/s）；useImpactSpeed 开启时表示撞击速度的倍率")]
    public float launchSpeed = 6.5f;
    [Tooltip("开启后出射速度 = 撞击速度 × launchSpeed")]
    public bool useImpactSpeed;
    [Tooltip("重力倍率，越大弹跳节奏越快")]
    public float gravityScale = 4f;

    [Header("方向决策")]
    [Tooltip("RandomCone：水平方位角随机；TowardTarget：朝向目标；Fixed：固定方向；PlaneX：只在 x 轴上左右弹（速度在 xy 平面内）")]
    public DirectionMode directionMode = DirectionMode.RandomCone;
    [Tooltip("RandomCone：方位角在 ±spread/2 内随机（度）")]
    public float azimuthSpread = 360f;
    [Tooltip("落点离原点超过此半径时，基准方位角改为朝向原点")]
    public float roamRadius = 1.8f;
    [Tooltip("TowardTarget：朝向该目标")]
    public Transform target;
    [Tooltip("Fixed：固定的水平出射方向")]
    public Vector3 fixedDirection = new Vector3(1f, 0f, 0f);
    [Tooltip("落地前多久预先决定方向（只决策，不显示），0 = 触地才决定")]
    public float aimLeadTime = 0.1f;

    [Header("触地节奏")]
    [Tooltip("落地压缩时长（秒），60fps 下 0.05 ≈ 3 帧")]
    public float compressionTime = 0.05f;
    [Tooltip("蓄力时长（秒），压扁在这段时间转向出射方向并拉长")]
    public float chargeTime = 0.05f;
    [Tooltip("蹬地时长（秒）：球心抬回刚体位置，接触面积逐渐收缩后球才离地")]
    public float pushTime = 0.06f;
    [Tooltip("触地后底座保留入射速度的水平分量，并在贴地后这段时间内减速到零（秒）：动量带进压扁过程，0 = 触地即停。默认等于压缩时间：先滑行再刹住")]
    public float slideTime = 0.05f;

    [Header("接触形变")]
    [Tooltip("最大压扁角度（度）：60 ≈ 高度压缩 20%，75 ≈ 29%，80 ≈ 32%，85 ≈ 36%，越大越扁")]
    [Range(0f, 85f)] public float maxSquashAngle = 80f;
    [Tooltip("撞击速度达到该值时压扁量到上限（m/s）")]
    public float squashRefSpeed = 5.5f;
    [Tooltip("接触阶段球心离地高度（相对半径），越低底面越大")]
    public float contactCenterHeight = 0.55f;
    [Tooltip("蓄力末端沿出射方向的伸长量（相对半径）；离地后保持这个伸长量")]
    public float chargeStretch = 0.4f;
    [Tooltip("顶面前冲：压缩期间球顶比底座多走的水平距离 = 入射水平速度 × 此值（秒）。底座刹住时球顶靠惯性继续向前，0 = 关闭")]
    public float topLeadTime = 0.025f;

    [Header("飞行形变")]
    [Tooltip("射出后形变弹簧频率（Hz），决定压扁转拉伸的速度")]
    public float deformFrequency = 10f;
    [Tooltip("形变弹簧阻尼比")]
    public float deformDamping = 0.32f;
    [Tooltip("出射速度下的飞行拉伸量 = stretchPerSpeed × launchSpeed。取 chargeStretch / launchSpeed 时，触地瞬间的形状正好是蓄力末端形状的倒放")]
    public float stretchPerSpeed = 0.06f;
    [Tooltip("飞行拉伸量随速度变化的幂次：1 = 与速度成正比；2 = 与速度平方成正比，最高点附近更接近原形")]
    public float stretchPower = 2f;
    [Tooltip("射出瞬间形变弹簧的初速度（/s）；0 = 保持蓄力末端的伸长量直接回弹")]
    public float releaseKick = 0f;

    [Header("安全")]
    [Tooltip("低于此高度时重置到起始位置")]
    public float respawnY = -5f;

    // 形变状态（世界坐标），供 ContactSquashDeformer 读取
    /// <summary>伸缩轴，是一条线（不分正负）</summary>
    public Vector3 DeformAxis { get; private set; } = Vector3.up;
    public Vector3 GroundPoint { get; private set; }
    public Vector3 GroundNormal { get; private set; } = Vector3.up;
    /// <summary>沿轴的应变：负 = 沿轴压缩，正 = 沿轴拉伸（相对球半径）</summary>
    public float Strain { get; private set; }
    /// <summary>截球体压扁形状的压扁角度（弧度）</summary>
    public float SquashAngle { get; private set; }
    /// <summary>1 = 沿轴伸缩的形状，0 = 截球体压扁形状</summary>
    public float AnchorBlend { get; private set; } = 1f;
    /// <summary>
    /// 沿轴形状的球心相对刚体位置的偏移（世界坐标）：接触阶段把球心压向地面形成底面，飞行中为零
    /// </summary>
    public Vector3 AxialOffset { get; private set; }
    /// <summary>球顶相对底座的前冲位移（世界坐标，平行于地面）：越高的点偏移越大，底面不动</summary>
    public Vector3 TopLead { get; private set; }
    public float Radius { get; private set; } = 0.5f;
    public string PhaseName => _phase.ToString();

    /// <summary>每次反弹的记录，便于调试验证</summary>
    public readonly List<string> BounceLog = new List<string>();

    Rigidbody _rb;
    Vector3 _prevVelocity;
    Phase _phase = Phase.Flight;
    float _phaseStart;
    float _contactTime;
    string _contactReason = "";
    float _squashTarget;
    float _outSpeed;
    Vector3 _launchDir;
    Vector3 _contactNormal;
    float _strainVel;
    float _lastBounceTime = -10f;
    Vector3 _plannedDir;
    bool _hasPlanned;
    bool _debugHold;
    Vector3 _spawnPoint;
    Vector3 _impactAxis;   // 触地时的伸缩轴 = 撞击速度方向
    float _impactStrain;   // 触地时的飞行应变，压缩从这里消退
    // 蓄力末端沿轴形状的占比，剩下的压扁成分留到蹬地消掉
    const float ChargeBlendEnd = 0.8f;
    Vector3 _slideVelocity;       // 触地后保留的水平速度
    float _slideStart;            // 开始减速的时刻 = 渲染位置贴地的时刻（_phaseStart 进蓄力时会被重置，不能复用）
    Vector3 _leadMax;             // 压缩末端球顶相对底座的前冲位移
    Vector3 _groundAtContact;     // 触地时的地面点和渲染位置，压扁形状的锚点由此跟着滑行走
    Vector3 _transformAtContact;
    readonly RaycastHit[] _hits = new RaycastHit[4];

    void Awake()
    {
        _rb = GetComponent<Rigidbody>();
        var col = GetComponent<SphereCollider>();
        if (col != null)
        {
            Radius = col.radius;
            // 反弹速度和触地后的滑行都由本组件决定：碰撞体不能带弹性——否则触地那一步求解器会先把球弹起
            // （位置已按反弹速度积分），OnCollisionEnter 再清零速度已经晚了，球会先向上跳一下，
            // 落地瞬间的位置抖动就来自这里；也不能带摩擦——否则滑行速度会被地面吃掉。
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
    }

    void FixedUpdate()
    {
        _prevVelocity = _rb.linearVelocity; // 本步之前的速度 = 撞击速度

        if (!Mathf.Approximately(gravityScale, 1f))
            _rb.AddForce(Physics.gravity * (gravityScale - 1f), ForceMode.Acceleration);

        if (_phase != Phase.Flight && !_debugHold)
        {
            // 触地后的水平速度：底座带着入射的水平分量滑行，贴地后在 slideTime 内平滑减速到零；
            // 蹬地阶段沿出射方向重新加速，离地时水平分量正好等于出射速度的水平分量，不会突然横窜
            float sinceSlide = Time.time - _slideStart;
            Vector3 tangent = _slideVelocity * (1f - Mathf.SmoothStep(0f, 1f, sinceSlide / Mathf.Max(slideTime, 1e-3f)));
            if (_phase == Phase.Push)
            {
                // 蹬地：剩下的滑行速度平滑过渡到出射速度的水平分量（滑行已停时就是从零加速）
                float k = Mathf.SmoothStep(0f, 1f, (Time.time - _phaseStart) / Mathf.Max(pushTime, 1e-3f));
                tangent = Vector3.Lerp(tangent, Vector3.ProjectOnPlane(_launchDir * _outSpeed, GroundNormal), k);
            }
            Vector3 v = _rb.linearVelocity;
            _rb.linearVelocity = Vector3.Dot(v, GroundNormal) * GroundNormal + tangent;
        }

        bool flying = _phase == Phase.Flight && !_debugHold;

        // 落地前预先决定方向：只决策，不显示
        if (flying && !_hasPlanned && aimLeadTime > 0f && _rb.linearVelocity.y < 0f)
        {
            Vector3 land, normal;
            if (TryPredictLanding(out land, out normal) && TimeToLand(land) <= aimLeadTime)
            {
                _plannedDir = ChooseDirection(land, normal);
                _hasPlanned = true;
            }
        }

        // 兜底：飞行中速度很小且贴地时，按一次零速度的触地处理
        if (flying && Time.time - _lastBounceTime > 0.25f && _prevVelocity.sqrMagnitude < 0.04f)
        {
            Vector3 land, normal;
            if (TryPredictLanding(out land, out normal) &&
                (_rb.position - land).magnitude <= Radius + 0.05f)
                BeginContact(land, normal, 0f, "stuck");
        }

        if (transform.position.y < respawnY) Respawn();
    }

    void Update()
    {
        if (_debugHold) return;

        // 压扁形状的锚点跟着滑行走：每帧用插值后的渲染位置更新（放在 FixedUpdate 里一帧才更新一次，
        // 滑行时形状会一步一停）
        if (_phase != Phase.Flight)
            GroundPoint = _groundAtContact
                + Vector3.ProjectOnPlane(transform.position - _transformAtContact, GroundNormal);

        if (_phase == Phase.Compress)
        {
            // 物理触地比渲染位置早一个物理步（刚体插值让渲染位置落后最多一步）：等渲染位置落到地面
            // 再开始形变，否则球看着还悬在空中就变了
            float raw = (Time.time - _phaseStart) / Mathf.Max(compressionTime, 1e-4f);
            if (raw <= 0f)
            {
                AnchorBlend = 1f;
                SquashAngle = 0f;
                AxialOffset = Vector3.zero;
                TopLead = Vector3.zero;
                return;
            }

            // 压缩 = 蓄力的倒放：触地时沿速度方向拉长的形状保持轴向不变，拉长量消退，同时球心压向地面
            // 长出底面、折叠成压扁形状（球顶沿入射速度线向前下方倒下）。伸缩、压扁量、球心下沉共用
            // 同一条先快后慢的曲线（像被惯性压扁），不会先单独收圆再突然变形
            float s = Mathf.Sin(Mathf.Clamp01(raw) * Mathf.PI * 0.5f);
            Strain = _impactStrain * (1f - s);
            AnchorBlend = 1f - s;
            SquashAngle = _squashTarget * s;
            AxialOffset = Vector3.Lerp(Vector3.zero, GroundedCenterOffset(), s);
            // 球顶跟着惯性继续向前冲，底座已经在减速：越压越向前倾
            TopLead = _leadMax * s;
            if (raw >= 1f)
            {
                _phase = Phase.Charge;
                _phaseStart = Time.time;
            }
        }
        else if (_phase == Phase.Charge)
        {
            // 蓄力：从前倾的压扁形状出发，前冲量松开、轴转向出射方向，沿出射方向逐渐拉长
            float v = Mathf.Clamp01((Time.time - _phaseStart) / Mathf.Max(chargeTime, 1e-4f));
            float e = v * v * (3f - 2f * v);
            Strain = chargeStretch * e;
            DeformAxis = Vector3.Slerp(_impactAxis, _launchDir, e).normalized;
            AnchorBlend = ChargeBlendEnd * e;
            SquashAngle = _squashTarget;
            AxialOffset = GroundedCenterOffset();
            TopLead = _leadMax * (1f - e);
            if (v >= 1f)
            {
                _phase = Phase.Push;
                _phaseStart = Time.time;
            }
        }
        else if (_phase == Phase.Push)
        {
            // 蹬地：保持沿出射方向的伸长，球心抬回刚体位置，接触面积逐渐收缩；
            // 水平速度在 FixedUpdate 里沿出射方向重新加速
            float w = Mathf.Clamp01((Time.time - _phaseStart) / Mathf.Max(pushTime, 1e-4f));
            float e = w * w * (3f - 2f * w);
            Strain = chargeStretch;
            AnchorBlend = Mathf.Lerp(ChargeBlendEnd, 1f, e);
            SquashAngle = _squashTarget * Mathf.Cos(w * Mathf.PI * 0.5f);
            AxialOffset = Vector3.Lerp(GroundedCenterOffset(), Vector3.zero, e);
            TopLead = Vector3.zero;
            if (w >= 1f) Launch();
        }
        else
        {
            // 飞行：沿速度方向拉伸，速度越快拉得越长；最高点附近速度慢，球接近原形（标准弹跳球的画法）。
            // 目标按“提前一小段时间后的速度”算，抵消弹簧的跟随延迟，下落时拉伸量才跟得上速度的增长
            Vector3 vel = _rb.linearVelocity;
            float lead = 1f / (Mathf.Clamp(deformDamping, 0.05f, 1f) * 2f * Mathf.PI * Mathf.Max(deformFrequency, 0.5f));
            float ratio = Mathf.Clamp01((vel + Physics.gravity * gravityScale * lead).magnitude / Mathf.Max(launchSpeed, 0.1f));
            float target = Mathf.Clamp(stretchPerSpeed * launchSpeed, 0f, 0.5f)
                * Mathf.Pow(ratio, Mathf.Max(stretchPower, 0.1f));
            StepSpring(target, Time.deltaTime);

            // 形变轴是一条线（不分正负），朝最近的一侧转
            float speed = vel.magnitude;
            Vector3 want = speed > 0.5f ? vel / speed : DeformAxis;
            if (Vector3.Dot(want, DeformAxis) < 0f) want = -want;
            DeformAxis = Vector3.Slerp(DeformAxis, want, 1f - Mathf.Exp(-25f * Time.deltaTime)).normalized;

            AnchorBlend = 1f;
            SquashAngle = 0f;
            AxialOffset = Vector3.zero;
            TopLead = Vector3.zero;
        }
    }

    /// <summary>接触阶段的球心相对刚体位置的偏移：球心移到地面点上方 contactCenterHeight 处，更低则底面更大</summary>
    Vector3 GroundedCenterOffset()
    {
        return GroundPoint + GroundNormal * (contactCenterHeight * Radius) - transform.position;
    }

    void OnCollisionEnter(Collision collision)
    {
        if (_debugHold || _phase != Phase.Flight) return; // 停在地面期间的重复接触不处理
        if (collision.contactCount == 0) return;
        var cp = collision.GetContact(0);
        if (cp.normal.y < 0.5f) return; // 只处理地面类接触
        // 射出瞬间球还贴着地面，接触状态会抖动一次；正在离地（速度沿法线向上）时不算触地
        if (Vector3.Dot(_prevVelocity, cp.normal) > 0.1f) return;
        BeginContact(cp.point, cp.normal, _prevVelocity.magnitude, "hit");
    }

    /// <summary>触地：吸收速度停在地面上，进入压缩阶段。方向此时定下，但不立即显示</summary>
    void BeginContact(Vector3 contact, Vector3 normal, float impactSpeed, string reason)
    {
        _rb.angularVelocity = Vector3.zero;

        // 不在这里把球挪到地面上：对开着插值的刚体直接改 rb.position 会打断插值，渲染位置会先停一拍
        // 再跳过去。连续碰撞检测会让球停在离地约一个接触偏移（~1 厘米）的高度，这个间隙不影响观感：
        // 压扁形状以真实接触点为锚贴在地面上（见 ContactSquashDeformer）
        //
        // 连续碰撞检测报出的接触点在球上而不在地面上（触地那一步开始时的球底位置），
        // 改用向下射线求真正的地面点
        Vector3 ground, groundNormal;
        if (reason == "hit" && TryPredictLanding(out ground, out groundNormal) &&
            (_rb.position - ground).magnitude < Radius + 0.2f)
        {
            contact = ground;
            normal = groundNormal;
        }

        // 入射速度的水平分量带进压扁过程（竖直分量被地面吸收）：否则球一触地横向就定住，
        // 球顶之后只在形变和重力下运动，看起来像垂直掉落。贴地后在 slideTime 内减速到零（见 FixedUpdate）
        _slideVelocity = Vector3.ProjectOnPlane(_prevVelocity, normal);
        _rb.linearVelocity = _slideVelocity;
        _leadMax = _slideVelocity * topLeadTime;

        _launchDir = _hasPlanned ? _plannedDir : ChooseDirection(contact, normal);
        _hasPlanned = false;

        // 触地前的伸缩轴就是撞击速度方向（一条线，不分正负）；取与出射方向同侧的表示，蓄力时由此转向出射方向
        _impactAxis = DeformAxis;
        if (Vector3.Dot(_impactAxis, _launchDir) < 0f) _impactAxis = -_impactAxis;
        _impactStrain = Strain;
        _contactNormal = normal;
        _outSpeed = useImpactSpeed ? impactSpeed * launchSpeed : launchSpeed;
        _squashTarget = maxSquashAngle * Mathf.Deg2Rad * Mathf.Clamp01(impactSpeed / squashRefSpeed);
        _contactReason = reason;
        _contactTime = Time.time;

        GroundPoint = contact;
        GroundNormal = normal;
        _groundAtContact = contact;
        _transformAtContact = transform.position;
        SquashAngle = 0f;
        AnchorBlend = 1f; // 从当前的飞行形状开始过渡；DeformAxis 和 Strain 保持触地前的值，避免形状跳变
        AxialOffset = Vector3.zero;
        TopLead = Vector3.zero;

        _phase = Phase.Compress;
        // 从渲染位置落到地面的那一刻开始计时（见 Update 的压缩阶段）；滑行减速也从这一刻开始
        _phaseStart = Mathf.Max(Time.time, Time.fixedTime + Time.fixedDeltaTime);
        _slideStart = _phaseStart;
    }

    /// <summary>离地：蹬地结束时伸缩形状的球心已回到刚体上，保持伸长量射出，形变交给弹簧回弹</summary>
    void Launch()
    {
        _rb.linearVelocity = _launchDir * _outSpeed;
        _rb.angularVelocity = Vector3.zero;
        DeformAxis = _launchDir;
        Strain = chargeStretch;
        _strainVel = releaseKick;
        AnchorBlend = 1f;
        SquashAngle = 0f;
        AxialOffset = Vector3.zero;
        _lastBounceTime = Time.time;
        _phase = Phase.Flight;

        if (BounceLog.Count > 200) BounceLog.RemoveAt(0);
        BounceLog.Add(string.Format(
            "{0:F2}s {1} dir=({2:F2},{3:F2},{4:F2}) ground={5:F0}ms squash={6:F0}deg y={7:F2}",
            Time.time, _contactReason, _launchDir.x, _launchDir.y, _launchDir.z,
            (Time.time - _contactTime) * 1000f, _squashTarget * Mathf.Rad2Deg, transform.position.y));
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

    Vector3 ChooseDirection(Vector3 land, Vector3 normal)
    {
        Vector3 flat;
        // 落点离原点超过漫游半径时朝向原点，保证球弹回视野内
        bool outside = new Vector3(land.x, 0f, land.z).magnitude > roamRadius;
        switch (directionMode)
        {
            case DirectionMode.Fixed:
                flat = fixedDirection;
                flat.y = 0f;
                break;
            case DirectionMode.TowardTarget:
                flat = target != null ? target.position - land : Vector3.forward;
                flat.y = 0f;
                break;
            case DirectionMode.PlaneX:
                // 沿 x 轴左右随机弹：速度始终落在 xy 平面内，从侧面（z 轴方向）正对着看就能看清形变
                flat = outside ? new Vector3(-Mathf.Sign(land.x), 0f, 0f)
                    : new Vector3(Random.value < 0.5f ? -1f : 1f, 0f, 0f);
                break;
            default:
                float baseAz = outside ? Mathf.Atan2(-land.x, -land.z) : 0f;
                float spread = outside ? Mathf.Min(azimuthSpread, 120f) : azimuthSpread;
                float az = baseAz + Random.Range(-0.5f, 0.5f) * spread * Mathf.Deg2Rad;
                flat = new Vector3(Mathf.Sin(az), 0f, Mathf.Cos(az));
                break;
        }
        if (flat.sqrMagnitude < 1e-6f) flat = Vector3.forward;
        flat = Vector3.ProjectOnPlane(flat, normal).normalized;

        float pitch = Mathf.Clamp(launchPitch, 5f, 89f) * Mathf.Deg2Rad;
        return (flat * Mathf.Cos(pitch) + normal * Mathf.Sin(pitch)).normalized;
    }

    bool TryPredictLanding(out Vector3 point, out Vector3 normal)
    {
        point = default;
        normal = Vector3.up;
        // 从刚体位置而不是 transform 发射：transform 是插值后的渲染位置，比物理位置落后最多一个物理步
        int count = Physics.RaycastNonAlloc(_rb.position, Vector3.down, _hits, 100f, ~0,
            QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            if (_hits[i].collider.attachedRigidbody == _rb) continue;
            point = _hits[i].point;
            normal = _hits[i].normal;
            return true;
        }
        return false;
    }

    float TimeToLand(Vector3 land)
    {
        float g = Mathf.Abs(Physics.gravity.y) * gravityScale;
        float h = _rb.position.y - land.y - Radius; // 球底离地高度
        float vy = _rb.linearVelocity.y;
        if (h <= 0f) return 0f;
        float disc = vy * vy + 2f * g * h;
        return (vy + Mathf.Sqrt(Mathf.Max(disc, 0f))) / g;
    }

    void Respawn()
    {
        transform.position = _spawnPoint;
        _rb.linearVelocity = Vector3.zero;
        _rb.angularVelocity = Vector3.zero;
        _hasPlanned = false;
        _phase = Phase.Flight;
        BounceLog.Add(string.Format("{0:F2}s respawn", Time.time));
    }

    // 调试：固定一个形变姿态用于截图检查。centerHeight >= 0 时按接触阶段处理（球心在地面点上方该高度处）
    public void DebugSetPose(Vector3 axis, float strain, Vector3 contact, float blend,
        float squashDeg = 0f, float centerHeight = -1f, Vector3 lead = default)
    {
        _debugHold = true;
        DeformAxis = axis.normalized;
        Strain = strain;
        AnchorBlend = blend;
        GroundPoint = contact;
        GroundNormal = Vector3.up;
        TopLead = lead;
        SquashAngle = squashDeg * Mathf.Deg2Rad;
        AxialOffset = centerHeight < 0f
            ? Vector3.zero
            : contact + Vector3.up * centerHeight - transform.position;
    }

    public void DebugClearPose()
    {
        _debugHold = false;
    }
}

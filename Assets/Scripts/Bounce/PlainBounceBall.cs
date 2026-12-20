using UnityEngine;

/// <summary>
/// 对照用的普通球：和形变球遵守同一套运动规则——无重力、速率恒定、撞到任何一面墙和障碍物都按镜面反射再加随机偏转、
/// 限制在 xy 平面内——但没有接触动画：不压缩、不蓄力、没有离墙爆发，球面一碰到就反弹，形状始终是球。
/// 位置由这里按渲染帧直接推进，不用刚体：反弹点和反弹前后的速度都是精确的，
/// 不受物理步长和连续碰撞检测"提前停车"的影响。
/// 每一段运动用球形投射（Physics.SphereCast）找最先碰到的碰撞体：墙面和障碍物的面得到面法线，
/// 方块的棱得到"棱点指向球心"的法线，两者都做镜面反射。所以把球放进任何一块有碰撞体的场地都能用。
/// 所有球在 Ball 层上，球与球之间不碰撞：投射不查这一层，别的球不会被当成墙。
/// </summary>
public class PlainBounceBall : MonoBehaviour
{
    [Tooltip("飞行速度（m/s），恒定不变。填了 followSpeedOf 时以那个控制器的 launchSpeed 为准")]
    public float launchSpeed = 30f;
    [Tooltip("初始出射角度（度，相对 +x 轴，在 xy 平面内）。撞墙是镜面反射再加随机偏转（bounceAngleJitter）；偏转为 0 时，撞墙和撞方块的面都不改变这个角度，撞到方块的棱才会")]
    [Range(10f, 80f)] public float launchPitch = 62f;
    [Tooltip("初始朝右（+x）出射；关闭则朝左")]
    public bool launchRight = true;
    [Tooltip("反弹方向的随机偏移（度）：每次反弹，出射方向在镜面反射的基础上随机转 −该值 到 +该值。填了 followSpeedOf 时以那个控制器的设置为准")]
    [Range(0f, 45f)] public float bounceAngleJitter = 15f;
    [Tooltip("球半径（米）：球面碰到碰撞体才算撞上")]
    public float radius = 0.5f;
    [Tooltip("跟着哪个控制器改速度：运行时拖速度滑条时两个球一起变快变慢。留空时自动查找场景里的 SteeredBounceController")]
    public SteeredBounceController followSpeedOf;
    [Tooltip("一帧之内最多处理几次反弹（拐角，或者帧很长）")]
    public int maxBouncesPerFrame = 8;

    // 反弹后离开表面的余量：球正好贴着碰撞体时，每一步投射都会报同一个接触
    const float Skin = 1e-3f;
    const float MinLeaveNormal = 0.05f;   // 出射方向在接触法线上的最小分量：随机偏转不能把球转回碰撞体里

    Vector3 _dir;          // 飞行方向（单位向量），反弹时按接触法线做镜面反射
    int _castMask = ~0;    // 球形投射的层掩码：除球所在的层以外的所有层

    void Start()
    {
        if (followSpeedOf == null) followSpeedOf = FindAnyObjectByType<SteeredBounceController>();

        int ballLayer = LayerMask.NameToLayer("Ball");
        _castMask = ballLayer >= 0 ? ~(1 << ballLayer) : ~0;

        float pitch = launchPitch * Mathf.Deg2Rad;
        _dir = new Vector3(Mathf.Cos(pitch) * (launchRight ? 1f : -1f), Mathf.Sin(pitch), 0f);
    }

    /// <summary>和形变球同一条规则：镜面反射后的出射方向随机偏转；偏转后必须仍然离开所撞的面，否则改往另一边转</summary>
    Vector3 JitterDirection(Vector3 dir, Vector3 normal)
    {
        float jitter = Mathf.Max(bounceAngleJitter, 0f);
        if (jitter <= 0f) return dir;

        float angle = Random.Range(-jitter, jitter);
        Vector3 turned = Quaternion.AngleAxis(angle, Vector3.forward) * dir;
        if (Vector3.Dot(turned, normal) < MinLeaveNormal)
            turned = Quaternion.AngleAxis(-angle, Vector3.forward) * dir;
        if (Vector3.Dot(turned, normal) < MinLeaveNormal) turned = dir;
        return turned.normalized;
    }

    void Update()
    {
        if (followSpeedOf != null)
        {
            launchSpeed = followSpeedOf.launchSpeed;
            bounceAngleJitter = followSpeedOf.bounceAngleJitter;
        }
        float speed = Mathf.Max(launchSpeed, 0f);
        if (float.IsNaN(speed) || float.IsInfinity(speed)) speed = 0f;

        float remain = speed * Time.deltaTime;   // 本帧还剩多少路程没走
        Vector3 p = transform.position;
        bool clear = false;                      // 这一段投射没有碰到任何东西
        for (int i = 0; i < maxBouncesPerFrame && remain > 0f; i++)
        {
            if (!Physics.SphereCast(p, radius, _dir, out RaycastHit hit, remain, _castMask, QueryTriggerInteraction.Ignore))
            {
                clear = true;
                break;
            }

            // 接触那一刻球心的位置。法线取"碰撞体上离球心最近的点 → 球心"：面和棱都适用
            Vector3 contact = p + _dir * hit.distance;
            Vector3 n = contact - hit.collider.ClosestPoint(contact);
            n.z = 0f;
            if (n.sqrMagnitude < 1e-10f) n = hit.normal;   // 球心正好落在碰撞体表面上（不该发生）：用投射报的法线
            n.Normalize();

            if (Vector3.Dot(_dir, n) > -1e-5f)
            {
                // 贴着这个面滑行，或者刚反弹完正要离开它：先离远一点，下一步投射就不再报它
                p = contact + n * Skin;
                continue;
            }

            remain -= hit.distance;
            _dir = JitterDirection(Vector3.Reflect(_dir, n), n);
            p = contact + n * Skin;
        }

        // 只有"投射没有碰到东西"才把剩下的路走完。一帧之内反弹到上限还没走完的情况在这个场地里不会出现，
        // 真遇到了就停在这一帧的位置（下一帧继续），宁可慢一帧也不穿过碰撞体
        if (clear) p += _dir * remain;
        transform.position = p;
    }
}

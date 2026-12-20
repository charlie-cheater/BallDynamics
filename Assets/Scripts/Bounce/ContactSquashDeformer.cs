using UnityEngine;

/// <summary>
/// 逐顶点形变。两种形状按 AnchorBlend 插值：
/// - 沿轴伸缩的形状：沿一条轴拉伸或压缩的椭球（飞行中沿速度方向，触地压缩和蓄力拉长），
///   球心可以偏离刚体位置（接触阶段压向地面，形成底面）。
/// - 截球体压扁形状：把球面沿子午线展开成一个截球体——底部摊平成接触圆面，上部仍是完整圆顶，
///   轮廓外凸、体积近似守恒；压得越深，整体再额外压平一些（顶面跟着变平），宽度按体积补偿。
/// - 顶面前冲：触地压缩时球顶相对底座沿运动方向多走一段，按离地高度线性分配。
/// 法线用有限差分重算，地面做软钳位（低于地面的顶点被压平成底面）。
/// </summary>
[RequireComponent(typeof(MeshFilter))]
[RequireComponent(typeof(SteeredBounceController))]
public class ContactSquashDeformer : MonoBehaviour
{
    [Tooltip("经向分段")]
    public int segments = 64;
    [Tooltip("纬向分段")]
    public int rings = 32;
    [Tooltip("沿轴伸缩时的侧向补偿比例：拉伸时变细、压扁时变宽。0 = 粗细不变；越大，拉得越长时越细、压扁时越宽。")]
    public float bulgeRatio = 0.1f;
    [Tooltip("接触圆面边缘的圆滑宽度（相对半径）")]
    public float rimSoftness = 0.08f;
    [Tooltip("压扁时顶面额外压平的程度：1 = 顶面保持球面；越小顶面越平、整颗球越扁，宽度按体积补偿（底面也跟着变大）。")]
    [Range(0.5f, 1f)] public float topFlatten = 1f;
    [Tooltip("地面软钳位的圆滑宽度（相对半径）")]
    public float groundSoftness = 0.04f;

    struct Profile
    {
        public float Rho;      // 截球体的球半径
        public float AlphaC;   // 底部被切掉的角度
        public float CosC;
        public float RimArc;   // 接触圆面半径 = 展开后的子午线弧长
        public float Fillet;
    }

    SteeredBounceController _ctrl;
    MeshFilter _filter;
    Mesh _mesh;
    Vector3[] _base, _tan1, _tan2, _verts, _normals;
    Profile _prof;

    // 每帧的形变上下文
    Vector3 _center, _axis, _normal, _ground, _axialOffset, _lead;
    float _R, _strain, _bulge, _blend, _eps, _flatV, _flatT, _leadHeight;

    void Awake()
    {
        _ctrl = GetComponent<SteeredBounceController>();
        _filter = GetComponent<MeshFilter>();
        BuildSphere();

        _mesh = new Mesh { name = "DeformedBall" };
        _mesh.MarkDynamic();
        _mesh.SetVertices(_verts);
        _mesh.SetTriangles(BuildTriangles(), 0);
        _mesh.SetNormals(_normals);
        // 只用 sharedMesh：读取 MeshFilter.mesh 会隐式生成副本，之后渲染的就是副本而不是这里写入的网格
        _filter.sharedMesh = _mesh;
    }

    void LateUpdate()
    {
        if (_mesh == null) return;
        Deform();
    }

    void Deform()
    {
        if (_filter.sharedMesh != _mesh) _filter.sharedMesh = _mesh;

        Matrix4x4 l2w = transform.localToWorldMatrix;
        Matrix4x4 w2l = transform.worldToLocalMatrix;
        _R = _ctrl.Radius;
        _center = l2w.MultiplyPoint3x4(Vector3.zero);
        _axis = _ctrl.DeformAxis;
        _normal = _ctrl.GroundNormal;
        _ground = _ctrl.GroundPoint;
        _axialOffset = _ctrl.AxialOffset;
        _strain = _ctrl.Strain;
        _blend = _ctrl.AnchorBlend;
        _bulge = -_strain * bulgeRatio * _R; // 压缩时向外鼓起，拉伸时向内收
        _eps = Mathf.Max(groundSoftness, 0.005f) * _R;
        BuildProfile(_ctrl.SquashAngle);
        // 压得越深，上半部被冲量压得越平（顶面也要形变，不能只有底面摊平）；宽度按体积补偿
        float w = SmoothStep(0f, 1.4f, _ctrl.SquashAngle);
        _flatV = Mathf.Lerp(1f, topFlatten, w);
        _flatT = 1f / Mathf.Sqrt(_flatV);
        float fd = 0.02f * _R;

        // 顶面前冲按离地高度线性分配：用未前冲形状的最高点归一化，TopLead 正好是球顶的位移
        _lead = _ctrl.TopLead;
        _leadHeight = Mathf.Max(1e-3f, Vector3.Dot(Shape(_center + _normal * _R) - _ground, _normal));

        for (int i = 0; i < _base.Length; i++)
        {
            Vector3 p0 = l2w.MultiplyPoint3x4(_base[i] * _R);
            Vector3 p1 = Eval(p0);
            _verts[i] = w2l.MultiplyPoint3x4(p1);

            // 有限差分法线：沿未形变球面的两个切向各取样一次
            Vector3 t1 = l2w.MultiplyVector(_tan1[i]);
            Vector3 t2 = l2w.MultiplyVector(_tan2[i]);
            Vector3 d1 = Eval(p0 + t1 * fd) - p1;
            Vector3 d2 = Eval(p0 + t2 * fd) - p1;
            _normals[i] = w2l.MultiplyVector(Vector3.Cross(d1, d2).normalized);
        }

        _mesh.SetVertices(_verts);
        _mesh.SetNormals(_normals);
        _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (4f * _R));
    }

    /// <summary>由压扁角度算出截球体：子午线弧长守恒，体积近似守恒</summary>
    void BuildProfile(float alpha)
    {
        alpha = Mathf.Clamp(alpha, 0f, 1.5f);
        _prof.Rho = Mathf.PI * _R / (Mathf.PI - alpha + Mathf.Sin(alpha));
        _prof.AlphaC = alpha;
        _prof.CosC = Mathf.Cos(alpha);
        _prof.RimArc = _prof.Rho * Mathf.Sin(alpha);
        _prof.Fillet = Mathf.Min(rimSoftness * _R, 0.5f * _prof.RimArc);
    }

    /// <summary>
    /// 压扁角度 alpha 对应的压扁形状厚度（沿法线，相对半径），含顶面压平。
    /// 控制器用它决定接触阶段球心离墙多远：压得越浅形状越厚，球心也要离墙越远
    /// </summary>
    public float SquashThickness(float alpha)
    {
        alpha = Mathf.Clamp(alpha, 0f, 1.5f);
        float rho = Mathf.PI / (Mathf.PI - alpha + Mathf.Sin(alpha));
        float flat = Mathf.Lerp(1f, topFlatten, SmoothStep(0f, 1.4f, alpha));
        return rho * (1f + Mathf.Cos(alpha)) * flat;
    }

    /// <summary>压扁角度 alpha 对应的接触圆面半径（相对球半径），即 BuildProfile 里的 RimArc</summary>
    public float SquashBaseRadius(float alpha)
    {
        alpha = Mathf.Clamp(alpha, 0f, 1.5f);
        return Mathf.PI * Mathf.Sin(alpha) / (Mathf.PI - alpha + Mathf.Sin(alpha));
    }

    /// <summary>
    /// 接触圆面半径（相对球半径）对应的压扁角度，SquashBaseRadius 的反函数，控制器用它收缩压扁量（见 FitSquash）。
    /// 没有闭式解，用二分法求解：圆面半径随压扁角度单调增大
    /// </summary>
    public float SquashAngleForBaseRadius(float radius)
    {
        float lo = 0f, hi = 1.5f;
        for (int k = 0; k < 24; k++)
        {
            float mid = 0.5f * (lo + hi);
            if (SquashBaseRadius(mid) < radius) lo = mid;
            else hi = mid;
        }
        return 0.5f * (lo + hi);
    }

    /// <summary>世界坐标下的形变函数：p 为未形变的球面点</summary>
    Vector3 Eval(Vector3 p)
    {
        Vector3 result = Shape(p);

        // 顶面前冲：底座刹住时球顶靠惯性继续向前，越高的点被带得越远（线性剪切），底面不动
        if (_lead.sqrMagnitude > 1e-10f)
            result += _lead * Mathf.Clamp01(Vector3.Dot(result - _ground, _normal) / _leadHeight);
        return result;
    }

    /// <summary>两种形状按 AnchorBlend 插值，再做地面软钳位</summary>
    Vector3 Shape(Vector3 p)
    {
        Vector3 result;
        if (_blend >= 1f) result = AxialShape(p);
        else
        {
            Vector3 contact = ContactShape(p);
            result = _blend <= 0f ? contact : Vector3.Lerp(contact, AxialShape(p), _blend);
        }

        // 地面软钳位：低于地面的顶点被压到地面上，边缘按 eps 圆滑
        float d = Vector3.Dot(result - _ground, _normal);
        if (d < 6f * _eps) result += _normal * (_eps * SoftPlus(d / _eps) - d);
        return result;
    }

    /// <summary>
    /// 沿轴伸缩的形状：以球心为锚，沿轴按应变线性伸缩，得到两端收尖的标准椭球，侧向均匀补偿；
    /// 整体再平移 AxialOffset（接触阶段把球心压向地面）
    /// </summary>
    Vector3 AxialShape(Vector3 p)
    {
        Vector3 q = p - _center;
        float h = Vector3.Dot(q, _axis);
        return p + _axis * (0.5f * _strain * h) + (q - _axis * h) * (_bulge / _R) + _axialOffset;
    }

    /// <summary>
    /// 截球体压扁形状：底部一段子午线展开成贴地圆面，其余部分落在半径 Rho 的球面上，子午线弧长不变。
    /// 底面锚在真实接触点上，而不是球心沿法线回退一个半径：连续碰撞检测会让刚体停在离地一小段
    /// 距离处，形变仍然要从地面长出来
    /// </summary>
    Vector3 ContactShape(Vector3 p)
    {
        Vector3 v = p - _center;
        float cosT = Mathf.Clamp(-Vector3.Dot(v, _normal) / _R, -1f, 1f);
        float s = _R * Mathf.Acos(cosT); // 从底极点算起的子午线弧长

        Vector3 u = v - _normal * Vector3.Dot(v, _normal);
        float um = u.magnitude;
        Vector3 dir = um > 1e-6f ? u / um : Vector3.right;

        // 球面部分：从圆面边缘沿弧长继续走
        float ang = _prof.AlphaC + (s - _prof.RimArc) / _prof.Rho;
        float rSph = _prof.Rho * Mathf.Sin(ang);
        float ySph = _prof.Rho * (_prof.CosC - Mathf.Cos(ang));
        // 圆面部分：弧长直接展开为半径；圆角窗口宽度为 0 时（压扁角度为 0）不做混合，避免除零
        float w = _prof.Fillet > 1e-5f
            ? 1f - SmoothStep(_prof.RimArc - _prof.Fillet, _prof.RimArc + _prof.Fillet, s)
            : 0f;
        float r = Mathf.Lerp(rSph, s, w);
        float y = Mathf.Lerp(ySph, 0f, w);

        // 整体再按 _flatV / _flatT 做竖直压缩和侧向补偿
        return _ground + dir * (r * _flatT) + _normal * (y * _flatV);
    }

    static float SmoothStep(float e0, float e1, float x)
    {
        float t = Mathf.Clamp01((x - e0) / (e1 - e0));
        return t * t * (3f - 2f * t);
    }

    static float SoftPlus(float z)
    {
        return z > 20f ? z : Mathf.Log(1f + Mathf.Exp(z));
    }

    void BuildSphere()
    {
        int count = (rings + 1) * (segments + 1);
        _base = new Vector3[count];
        _tan1 = new Vector3[count];
        _tan2 = new Vector3[count];
        _verts = new Vector3[count];
        _normals = new Vector3[count];

        int idx = 0;
        for (int i = 0; i <= rings; i++)
        {
            float theta = Mathf.PI * i / rings; // 0 = 顶极
            float y = Mathf.Cos(theta), r = Mathf.Sin(theta);
            for (int j = 0; j <= segments; j++)
            {
                float phi = 2f * Mathf.PI * j / segments;
                Vector3 p = new Vector3(r * Mathf.Cos(phi), y, r * Mathf.Sin(phi));
                _base[idx] = p;
                _normals[idx] = p;

                // 切向基，叉积方向朝外
                Vector3 up = Mathf.Abs(p.y) > 0.99f ? Vector3.right : Vector3.up;
                Vector3 t1 = Vector3.Cross(p, up).normalized;
                _tan1[idx] = t1;
                _tan2[idx] = Vector3.Cross(p, t1).normalized;
                idx++;
            }
        }
    }

    int[] BuildTriangles()
    {
        int[] tris = new int[rings * segments * 6];
        int t = 0;
        for (int i = 0; i < rings; i++)
        {
            for (int j = 0; j < segments; j++)
            {
                int a = i * (segments + 1) + j;
                int b = a + segments + 1;
                tris[t++] = a; tris[t++] = a + 1; tris[t++] = b;
                tris[t++] = a + 1; tris[t++] = b + 1; tris[t++] = b;
            }
        }
        return tris;
    }
}

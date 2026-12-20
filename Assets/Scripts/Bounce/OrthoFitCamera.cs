using UnityEngine;

/// <summary>
/// 正交相机的取景：把一组对象的包围盒完整放进画面，宽度或高度放不下就拉远。
/// 用来在"只看一个场地"和"几个场地同屏对照"之间切换：optionalRoots 里有激活的对象时把它们也算进画面，
/// 并在画面左侧留出一条给参数面板（optionalLeftReserve），内容在它右侧的空间里居中；
/// 一个都没激活，画面就回到只显示 alwaysVisible，居中、不留边条。
/// 只在编辑模式下工作（对象增减、Game 视图的宽高比变化时重新取景）；进入播放模式时取一次之后就不再动相机——
/// 验证用的条带图要临时挪相机，不能被它改回去。
/// 只改正交尺寸和 xy 位置，不改 z 和朝向。
/// </summary>
[ExecuteAlways]
[RequireComponent(typeof(Camera))]
public class OrthoFitCamera : MonoBehaviour
{
    [Tooltip("始终显示的对象：取它们（含子对象）身上所有渲染体的包围盒")]
    public GameObject[] alwaysVisible = System.Array.Empty<GameObject>();
    [Tooltip("激活时才显示的对象，可以有多个（例如对照场地和别的测试场地）：哪个激活就把哪个算进画面；一个都没激活时，画面回到只显示 alwaysVisible")]
    public GameObject[] optionalRoots = System.Array.Empty<GameObject>();
    [Tooltip("optionalRoots 里有对象激活时，画面左侧额外留出的一条：宽度占画面高度的比例，内容在它右侧的空间里居中。给左上角的参数面板用，面板连边距约是画面高度的 0.42 倍")]
    [Range(0f, 0.6f)] public float optionalLeftReserve = 0.45f;
    [Tooltip("画面四周留的边（世界坐标）")]
    public float padding = 0.7f;

    Camera _cam;

    void OnEnable() => Fit();
    void OnValidate() => Fit();

    void Update()
    {
        if (!Application.isPlaying) Fit();
    }

    void Fit()
    {
        if (!_cam) _cam = GetComponent<Camera>();

        Bounds bounds = default;
        bool has = false;
        bool withOptional = AnyActive(optionalRoots);
        Encapsulate(alwaysVisible, ref bounds, ref has);
        if (withOptional) Encapsulate(optionalRoots, ref bounds, ref has);
        if (!has) return;

        // 左侧预留的宽度 = 比例 × 画面高度；画面宽度要同时装下它和内容
        float reserve = withOptional ? optionalLeftReserve : 0f;
        float aspect = _cam.aspect > 0.01f ? _cam.aspect : 16f / 9f;
        _cam.orthographicSize = Mathf.Max(bounds.extents.y + padding,
            (bounds.extents.x + padding) / Mathf.Max(aspect - reserve, 0.2f));

        Vector3 p = transform.position;
        // 相机向左挪预留条的一半，内容在画面里就向右让出那么多，落在预留条右侧空间的中间
        p.x = bounds.center.x - reserve * _cam.orthographicSize;
        p.y = bounds.center.y;
        transform.position = p;
    }

    /// <summary>roots 里有没有激活的对象（数组里可能有空的或已销毁的项）</summary>
    static bool AnyActive(GameObject[] roots)
    {
        foreach (GameObject root in roots)
            if (root != null && root.activeInHierarchy) return true;
        return false;
    }

    /// <summary>把 roots（含子对象）身上所有渲染体的包围盒并进 bounds；has 表示 bounds 里已经有东西</summary>
    static void Encapsulate(GameObject[] roots, ref Bounds bounds, ref bool has)
    {
        foreach (GameObject root in roots)
        {
            if (root == null || !root.activeInHierarchy) continue;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled) continue;
                if (has) bounds.Encapsulate(r.bounds);
                else
                {
                    bounds = r.bounds;
                    has = true;
                }
            }
        }
    }
}

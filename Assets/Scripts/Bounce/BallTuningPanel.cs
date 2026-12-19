using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

/// <summary>
/// 运行时参数面板：播放时在画面左上角用代码搭一列滑条，实时改写控制器和形变器上的数值字段，
/// 让所有者在参数值和视觉效果之间建立对应。滑条通过反射按字段名读写（见 Row），要加参数在 BuildRows 里加一行。
/// 在检视面板里改这些字段时，滑条和数值跟着同步。
/// 标签用内置的 LegacyRuntime 字体，没有中文字形，所以文字用英文。
/// </summary>
public class BallTuningPanel : MonoBehaviour
{
    [Tooltip("要调节的球；留空时自动查找场景里的 SteeredBounceController")]
    public SteeredBounceController target;
    [Tooltip("面板左上角相对画面左上角的位置（参考分辨率 1280×720 下的像素，y 向下为负）")]
    public Vector2 position = new Vector2(16f, -16f);
    [Tooltip("面板的宽度和高度（参考分辨率 1280×720 下的像素）。滑条多到超出高度时可以滚动")]
    public Vector2 size = new Vector2(288f, 500f);

    const float ReferenceWidth = 1280f;
    const float ReferenceHeight = 720f;
    const float RowHeight = 30f;    // 一行 = 标签在上、滑条在下
    const float RowGap = 4f;
    const float HeaderHeight = 22f;
    const float HandleWidth = 12f;
    const float Pad = 8f;

    class Row
    {
        public string Label;
        public Component Owner;     // 字段所在的对象
        public FieldInfo Info;
        public float Min, Max;      // 滑条范围
        public int Decimals;        // 数值显示的小数位
        public Slider Slider;
        public Text Value;
        public float Shown = float.NegativeInfinity;   // 上次显示的值，用来发现检视面板里的改动
    }

    readonly List<Row> _rows = new List<Row>();

    void Start()
    {
        if (target == null) target = FindAnyObjectByType<SteeredBounceController>();
        if (target == null)
        {
            enabled = false;
            return;
        }

        // 滑条的拖动需要事件系统，场景里没有就建一个；项目只用新的 Input System，所以配 InputSystemUIInputModule
        if (EventSystem.current == null)
            new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));

        BuildRows(target, target.GetComponent<ContactSquashDeformer>());
        Build();
    }

    void LateUpdate()
    {
        // 字段在别处被改了（检视面板、其他脚本）：滑条和数值跟着走
        for (int i = 0; i < _rows.Count; i++)
        {
            float v = (float)_rows[i].Info.GetValue(_rows[i].Owner);
            if (Mathf.Abs(v - _rows[i].Shown) > 1e-5f) Show(i, v);
        }
    }

    void Changed(float value, int index)
    {
        Row r = _rows[index];
        r.Info.SetValue(r.Owner, value);
        Show(index, value);
    }

    void Show(int index, float value)
    {
        Row r = _rows[index];
        r.Shown = value;
        r.Slider.SetValueWithoutNotify(Mathf.Clamp(value, r.Min, r.Max));
        r.Value.text = value.ToString("F" + r.Decimals, CultureInfo.InvariantCulture);
    }

    void BuildRows(Component ctrl, Component deform)
    {
        Add(ctrl,   "launchSpeed",         "Speed (m/s)",           1f,    60f,   1);
        Add(ctrl,   "bounceAngleJitter",   "Bounce jitter (deg)",   0f,    45f,   0);
        Add(ctrl,   "stretchPerSpeed",     "Flight stretch/speed",  0f,    0.06f, 3);
        Add(ctrl,   "maxStretch",          "Flight stretch max",    0f,    0.5f,  2);
        Add(ctrl,   "maxSquashAngle",      "Squash angle max",      0f,    85f,   0);
        Add(ctrl,   "squashRefSpeed",      "Squash ref speed",      0.5f,  15f,   1);
        Add(ctrl,   "contactCenterHeight", "Contact center height", 0.3f,  1f,    2);
        Add(ctrl,   "edgeSquash",          "Edge squash (ratio)",   0f,    1f,    2);
        Add(deform, "topFlatten",          "Top flatten",           0.5f,  1f,    2);
        Add(deform, "bulgeRatio",          "Bulge ratio",           0f,    1f,    2);
        Add(ctrl,   "topLeadTime",         "Top lead time",         0f,    0.05f, 3);
        Add(ctrl,   "maxTopLead",          "Top lead max",          0f,    0.5f,  2);
        Add(ctrl,   "impactLead",          "Impact lead",           0f,    0.5f,  2);
        Add(ctrl,   "chargeStretch",       "Charge stretch",        0f,    0.8f,  2);
        Add(ctrl,   "burstRatio",         "Burst speed ratio",     0f,    2f,    2);
        Add(ctrl,   "burstDecay",         "Burst decay time",      0.02f, 0.5f,  2);
        Add(ctrl,   "burstStretch",       "Burst stretch",         0f,    1f,    2);
        Add(ctrl,   "compressionTime",     "Compression time",      0.01f, 0.15f, 3);
        Add(ctrl,   "chargeTime",          "Charge time",           0.01f, 0.15f, 3);
        Add(ctrl,   "pushTime",            "Push time",             0.01f, 0.15f, 3);
        Add(ctrl,   "slideTime",           "Slide time",            0.005f,0.15f, 3);
        Add(ctrl,   "preSlideRatio",       "Pre-slide ratio",       0f,    1f,    2);
    }

    void Add(Component owner, string field, string label, float min, float max, int decimals)
    {
        FieldInfo info = owner.GetType().GetField(field, BindingFlags.Public | BindingFlags.Instance);
        if (info == null || info.FieldType != typeof(float))
        {
            Debug.LogWarning("BallTuningPanel: " + owner.GetType().Name + " 没有 float 字段 " + field);
            return;
        }
        _rows.Add(new Row { Owner = owner, Info = info, Min = min, Max = max, Decimals = decimals, Label = label });
    }

    void Build()
    {
        // 画面按参考分辨率的高度缩放：面板占据的画面高度比例固定
        var canvas = new GameObject("Runtime UI", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster)).GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvas.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(ReferenceWidth, ReferenceHeight);
        scaler.matchWidthOrHeight = 1f;

        var panel = Corner(CreateRect("Tuning Panel", canvas.transform), position, size);
        panel.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.55f);

        // 滚动容器：视口比面板矮一个标题的高度
        var viewport = CreateRect("Viewport", panel);
        Stretch(viewport, new Vector2(Pad, Pad), new Vector2(-Pad, -HeaderHeight));
        viewport.gameObject.AddComponent<RectMask2D>();
        var content = TopAnchored(CreateRect("Content", viewport), 0f, _rows.Count * (RowHeight + RowGap), 0f);
        var scroll = panel.gameObject.AddComponent<ScrollRect>();
        scroll.viewport = viewport;
        scroll.content = content;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 24f;

        var header = TopAnchored(CreateRect("Header", panel), 0f, HeaderHeight, Pad);
        var headerText = header.gameObject.AddComponent<Text>();
        StyleText(headerText, 13, TextAnchor.MiddleLeft, new Color(1f, 0.62f, 0.15f));
        headerText.text = "Ball tuning";

        float trackWidth = size.x - 2f * Pad - 56f;   // 右边留给数值
        for (int i = 0; i < _rows.Count; i++)
        {
            Row r = _rows[i];
            var row = TopAnchored(CreateRect(r.Info.Name, content), -i * (RowHeight + RowGap), RowHeight, 0f);

            var label = TopAnchored(CreateRect("Label", row), -1f, 13f, Pad);
            var labelText = label.gameObject.AddComponent<Text>();
            StyleText(labelText, 12, TextAnchor.MiddleLeft, new Color(0.92f, 0.92f, 0.92f));
            labelText.text = r.Label;

            var track = CreateRect("Track", row);
            track.anchorMin = track.anchorMax = track.pivot = new Vector2(0f, 0f);
            track.anchoredPosition = new Vector2(Pad, 2f);
            track.sizeDelta = new Vector2(trackWidth, 10f);
            var slider = BuildSlider(track, i);
            r.Slider = slider;

            var value = CreateRect("Value", row);
            value.anchorMin = new Vector2(1f, 0f);
            value.anchorMax = new Vector2(1f, 1f);
            value.pivot = new Vector2(1f, 0.5f);
            value.anchoredPosition = new Vector2(-Pad, 0f);
            value.sizeDelta = new Vector2(48f, 13f);
            var valueText = value.gameObject.AddComponent<Text>();
            StyleText(valueText, 12, TextAnchor.LowerRight, new Color(1f, 0.62f, 0.15f));
            r.Value = valueText;

            Show(i, (float)r.Info.GetValue(r.Owner));
        }
    }

    Slider BuildSlider(RectTransform track, int index)
    {
        var slider = track.gameObject.AddComponent<Slider>();
        slider.transition = Selectable.Transition.None;
        slider.navigation = new Navigation { mode = Navigation.Mode.None };

        var background = CreateRect("Background", track);
        Stretch(background, Vector2.zero, Vector2.zero);
        background.gameObject.AddComponent<Image>().color = new Color(0.25f, 0.25f, 0.28f);

        // 填充条的两端都贴在左边缘上；Slider 每帧把右端改到当前值对应的位置
        var fill = CreateRect("Fill", track);
        fill.anchorMin = fill.anchorMax = new Vector2(0f, 0.5f);
        fill.pivot = new Vector2(0f, 0.5f);
        fill.anchoredPosition = Vector2.zero;
        fill.sizeDelta = new Vector2(0f, 10f);
        var fillImage = fill.gameObject.AddComponent<Image>();
        fillImage.color = new Color(1f, 0.62f, 0.15f);
        fillImage.raycastTarget = false;
        slider.fillRect = fill;

        // 把手的两端都贴在同一个位置上，Slider 每帧把它挪到当前值对应的位置；两边各留半个把手的宽度，把手不会伸出滑条
        var handleArea = CreateRect("Handle Slide Area", track);
        Stretch(handleArea, new Vector2(0.5f * HandleWidth, 0f), new Vector2(-0.5f * HandleWidth, 0f));
        var handle = CreateRect("Handle", handleArea);
        handle.anchorMin = handle.anchorMax = new Vector2(0f, 0.5f);
        handle.pivot = new Vector2(0.5f, 0.5f);
        handle.sizeDelta = new Vector2(HandleWidth, 14f);
        var handleImage = handle.gameObject.AddComponent<Image>();
        handleImage.color = new Color(0.96f, 0.96f, 0.96f);
        slider.handleRect = handle;
        slider.targetGraphic = handleImage;

        slider.minValue = _rows[index].Min;
        slider.maxValue = _rows[index].Max;
        slider.onValueChanged.AddListener(v => Changed(v, index));
        return slider;
    }

    static void StyleText(Text text, int size, TextAnchor anchor, Color color)
    {
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = size;
        text.color = color;
        text.alignment = anchor;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.raycastTarget = false;
    }

    static RectTransform CreateRect(string name, Transform parent)
    {
        var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        return rect;
    }

    /// <summary>把 rect 放到画面左上角的 anchoredPosition 处，锚点和轴心都在它自己的左上角</summary>
    static RectTransform Corner(RectTransform rect, Vector2 anchoredPosition, Vector2 size)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = size;
        return rect;
    }

    /// <summary>顶边贴在父节点顶边下方 offset 处、左右拉伸并各缩进 inset 的矩形，高 height。一次把锚点设完，不要再对它调 Stretch</summary>
    static RectTransform TopAnchored(RectTransform rect, float offset, float height, float inset)
    {
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(1f, 1f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.anchoredPosition = new Vector2(0f, offset);
        rect.sizeDelta = new Vector2(-2f * inset, height);
        return rect;
    }

    /// <summary>拉伸到铺满父节点，再按 min（左下）/ max（右上）缩进</summary>
    static void Stretch(RectTransform rect, Vector2 min, Vector2 max)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = min;
        rect.offsetMax = max;
    }
}

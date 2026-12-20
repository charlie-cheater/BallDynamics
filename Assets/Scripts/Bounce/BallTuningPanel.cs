using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

/// <summary>
/// 运行时参数面板：播放时在画面左上角用代码搭一列滑条，实时改写场景里所有形变球的控制器和形变器上的同名字段，
/// 让所有者在参数值和视觉效果之间建立对应。滑条通过反射按字段名读写（见 Row），要加参数在 BuildRows 里加一行。
/// 滑条显示和同步以 target 上的值为准；在检视面板里改它的字段时，滑条和数值跟着同步。
/// 标签用内置的 LegacyRuntime 字体，没有中文字形，所以文字用英文。
/// 指针停在哪一行，面板下方的说明框就显示那一项的作用，显示之后保留到指针停在别的行上。
/// 说明文字取自那个字段上的 Tooltip，和检视面板里的提示是同一段；说明是中文，用系统里装的中文字体（见 HelpFont）。
/// </summary>
public class BallTuningPanel : MonoBehaviour
{
    [Tooltip("滑条显示哪个球的值；留空时自动查找场景里的 SteeredBounceController。拖动滑条会同时改写场景里所有形变球上的同一个字段")]
    public SteeredBounceController target;
    [Tooltip("面板左上角相对画面左上角的位置（参考分辨率 1280×720 下的像素，y 向下为负）")]
    public Vector2 position = new Vector2(16f, -16f);
    [Tooltip("面板的宽度和高度（参考分辨率 1280×720 下的像素）。滑条多到超出高度时可以滚动")]
    public Vector2 size = new Vector2(288f, 500f);
    [Tooltip("面板下方说明框的宽度（参考分辨率下的像素）。高度随说明文字的长短自动变化")]
    public float helpWidth = 288f;

    const float ReferenceWidth = 1280f;
    const float ReferenceHeight = 720f;
    const float RowHeight = 30f;    // 一行 = 标签在上、滑条在下
    const float RowGap = 4f;
    const float HeaderHeight = 22f;
    const float HandleWidth = 12f;
    const float Pad = 8f;
    const float HelpGap = 6f;       // 说明框和面板之间的空隙
    const float HelpTitleHeight = 14f;
    const int HelpFontSize = 12;
    const string HelpIdle = "把指针停在面板的任意一项上，这里显示它的作用。";
    // 说明框的底色：几乎透明的黑，只是为了让这一行成为指针事件的目标
    static readonly Color HoverOff = new Color(0f, 0f, 0f, 0.004f);
    static readonly Color HoverOn = new Color(1f, 1f, 1f, 0.07f);   // 指针停着的那一行略微提亮
    // 说明文字依次找这些系统字体，前几个是常见的中文字体
    static readonly string[] HelpFonts =
        { "Microsoft YaHei", "Microsoft YaHei UI", "PingFang SC", "Hiragino Sans GB", "Noto Sans CJK SC", "Source Han Sans SC", "SimHei", "Droid Sans Fallback" };

    class Row
    {
        public string Label;
        public string Help;         // 这一项的作用：字段上的 Tooltip
        public Component[] Owners;   // 字段所在的对象，每个形变球一个（没有形变器的球在形变器的行上是空）
        public Component Lead;       // Owners 里第一个非空的：滑条显示和同步用它的值
        public FieldInfo Info;
        public float Min, Max;      // 滑条范围
        public int Decimals;        // 数值显示的小数位
        public Slider Slider;
        public Text Value;
        public Image Hover;         // 整行的底色，指针停在这一行时提亮
        public float Shown = float.NegativeInfinity;   // 上次显示的值，用来发现检视面板里的改动
    }

    /// <summary>
    /// 指针进入它挂在的物体时，让面板显示某一项的说明。
    /// 每一项挂三处：整行的底色、滑条的轨道、滑条的把手，它们是这一行里各自独立的指针目标
    /// </summary>
    class HoverTarget : MonoBehaviour, IPointerEnterHandler
    {
        BallTuningPanel _panel;
        int _index;

        public void Init(BallTuningPanel panel, int index)
        {
            _panel = panel;
            _index = index;
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (_panel != null) _panel.ShowHelp(_index);
        }
    }

    readonly List<Row> _rows = new List<Row>();
    SteeredBounceController[] _balls = System.Array.Empty<SteeredBounceController>();   // 场景里所有的形变球，target 排在第一个
    RectTransform _help;
    Text _helpTitle, _helpBody;
    int _helpShown = -1;            // 说明框现在显示的是哪一项
    static Font _helpFont;

    void Start()
    {
        // 包括没激活的球：它们重新激活时参数也和别的球一致
        _balls = FindObjectsByType<SteeredBounceController>(FindObjectsInactive.Include, FindObjectsSortMode.InstanceID);
        for (int i = 0; i < _balls.Length; i++)
        {
            if (_balls[i] != target) continue;
            SteeredBounceController first = _balls[0];
            _balls[0] = _balls[i];
            _balls[i] = first;
            break;
        }
        if (target == null) target = _balls.Length > 0 ? _balls[0] : null;
        if (target == null)
        {
            enabled = false;
            return;
        }

        // 滑条的拖动需要事件系统，场景里没有就建一个；项目只用新的 Input System，所以配 InputSystemUIInputModule
        if (EventSystem.current == null)
            new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));

        BuildRows();
        Build();
    }

    void LateUpdate()
    {
        // 字段在别处被改了（检视面板、其他脚本）：滑条和数值跟着走
        for (int i = 0; i < _rows.Count; i++)
        {
            float v = (float)_rows[i].Info.GetValue(_rows[i].Lead);
            if (Mathf.Abs(v - _rows[i].Shown) > 1e-5f) Show(i, v);
        }
    }

    void Changed(float value, int index)
    {
        Row r = _rows[index];
        foreach (Component owner in r.Owners)
            if (owner != null) r.Info.SetValue(owner, value);
        Show(index, value);
    }

    void Show(int index, float value)
    {
        Row r = _rows[index];
        r.Shown = value;
        r.Slider.SetValueWithoutNotify(Mathf.Clamp(value, r.Min, r.Max));
        r.Value.text = value.ToString("F" + r.Decimals, CultureInfo.InvariantCulture);
    }

    void BuildRows()
    {
        Add("launchSpeed",         "Speed (m/s)",           1f,    60f,   1);
        Add("bounceAngleJitter",   "Bounce jitter (deg)",   0f,    45f,   0);
        Add("stretchPerSpeed",     "Flight stretch/speed",  0f,    0.06f, 3);
        Add("maxStretch",          "Flight stretch max",    0f,    0.5f,  2);
        Add("maxSquashAngle",      "Squash angle max",      0f,    85f,   0);
        Add("squashRefSpeed",      "Squash ref speed",      0.5f,  15f,   1);
        Add("contactCenterHeight", "Contact center height", 0.3f,  1f,    2);
        Add("edgeSquash",          "Edge squash (ratio)",   0f,    1f,    2);
        Add("topFlatten",          "Top flatten",           0.5f,  1f,    2, onDeformer: true);
        Add("bulgeRatio",          "Bulge ratio",           0f,    1f,    2, onDeformer: true);
        Add("topLeadTime",         "Top lead time",         0f,    0.05f, 3);
        Add("maxTopLead",          "Top lead max",          0f,    0.5f,  2);
        Add("impactLead",          "Impact lead",           0f,    0.5f,  2);
        Add("chargeStretch",       "Charge stretch",        0f,    0.8f,  2);
        Add("burstRatio",          "Burst speed ratio",     0f,    2f,    2);
        Add("burstDecay",          "Burst decay time",      0.02f, 0.5f,  2);
        Add("burstStretch",        "Burst stretch",         0f,    1f,    2);
        Add("compressionTime",     "Compression time",      0.01f, 0.15f, 3);
        Add("chargeTime",          "Charge time",           0.01f, 0.15f, 3);
        Add("pushTime",            "Push time",             0.01f, 0.15f, 3);
        Add("slideTime",           "Slide time",            0.005f,0.15f, 3);
        Add("preSlideRatio",       "Pre-slide ratio",       0f,    1f,    2);
    }

    /// <summary>onDeformer：字段在每个球自己的形变器上；否则在控制器上。说明取自字段上的 Tooltip</summary>
    void Add(string field, string label, float min, float max, int decimals, bool onDeformer = false)
    {
        Component[] owners = new Component[_balls.Length];
        Component lead = null;
        for (int i = 0; i < _balls.Length; i++)
        {
            Component c = onDeformer ? _balls[i].GetComponent<ContactSquashDeformer>() : _balls[i];
            owners[i] = c;
            if (lead == null) lead = c;
        }

        FieldInfo info = lead != null
            ? lead.GetType().GetField(field, BindingFlags.Public | BindingFlags.Instance)
            : null;
        if (info == null || info.FieldType != typeof(float))
        {
            Debug.LogWarning("BallTuningPanel: " + (onDeformer ? "ContactSquashDeformer" : "SteeredBounceController")
                + " 没有 float 字段 " + field);
            return;
        }
        TooltipAttribute tip = info.GetCustomAttribute<TooltipAttribute>();
        _rows.Add(new Row
        {
            Owners = owners, Lead = lead, Info = info, Min = min, Max = max, Decimals = decimals, Label = label,
            Help = tip != null ? tip.tooltip : "（这一项还没有写说明）",
        });
    }

    /// <summary>
    /// 说明文字用的字体：系统里装的中文字体，按 HelpFonts 的顺序找第一个装了的。
    /// 一个都没有时退回内置字体，中文多半显示成方框，这时在控制台提醒一次
    /// </summary>
    static Font HelpFont
    {
        get
        {
            if (_helpFont != null) return _helpFont;

            string[] installed = Font.GetOSInstalledFontNames();
            foreach (string name in HelpFonts)
            {
                if (System.Array.IndexOf(installed, name) < 0) continue;
                _helpFont = Font.CreateDynamicFontFromOSFont(name, HelpFontSize);
                break;
            }
            if (_helpFont == null)
            {
                _helpFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                Debug.LogWarning("BallTuningPanel: 系统里没有找到中文字体（" + string.Join(", ", HelpFonts) + "），面板下方的说明可能显示成方框");
            }
            return _helpFont;
        }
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

            // 整行的底色，最先创建、画在这一行的最底下：轨道和把手之外的地方靠它接收指针，
            // 从这里按下拖动也是在滚动面板
            var hover = CreateRect("Hover", row);
            Stretch(hover, Vector2.zero, Vector2.zero);
            r.Hover = hover.gameObject.AddComponent<Image>();
            r.Hover.color = HoverOff;
            hover.gameObject.AddComponent<HoverTarget>().Init(this, i);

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

            Show(i, (float)r.Info.GetValue(r.Lead));
        }

        BuildHelp(canvas.transform);
    }

    Slider BuildSlider(RectTransform track, int index)
    {
        var slider = track.gameObject.AddComponent<Slider>();
        slider.transition = Selectable.Transition.None;
        slider.navigation = new Navigation { mode = Navigation.Mode.None };

        var background = CreateRect("Background", track);
        Stretch(background, Vector2.zero, Vector2.zero);
        background.gameObject.AddComponent<Image>().color = new Color(0.25f, 0.25f, 0.28f);
        // 轨道盖在整行的底色上面，指针停在轨道上时事件落在它这里：点轨道也能把把手跳过去，这个行为要保持
        background.gameObject.AddComponent<HoverTarget>().Init(this, index);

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
        handle.gameObject.AddComponent<HoverTarget>().Init(this, index);
        slider.handleRect = handle;
        slider.targetGraphic = handleImage;

        slider.minValue = _rows[index].Min;
        slider.maxValue = _rows[index].Max;
        slider.onValueChanged.AddListener(v => Changed(v, index));
        return slider;
    }

    /// <summary>面板正下方的说明框：标题是指针停着的那一项的标签，正文是它的作用</summary>
    void BuildHelp(Transform canvas)
    {
        _help = Corner(CreateRect("Help", canvas), position + new Vector2(0f, -size.y - HelpGap), new Vector2(helpWidth, 0f));
        _help.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.55f);

        var title = TopAnchored(CreateRect("Help Title", _help), -Pad, HelpTitleHeight, Pad);
        _helpTitle = title.gameObject.AddComponent<Text>();
        StyleText(_helpTitle, HelpFontSize, TextAnchor.MiddleLeft, new Color(1f, 0.62f, 0.15f));

        var body = TopAnchored(CreateRect("Help Body", _help), -Pad - HelpTitleHeight - 2f, 0f, Pad);
        _helpBody = body.gameObject.AddComponent<Text>();
        StyleText(_helpBody, HelpFontSize, TextAnchor.UpperLeft, new Color(0.92f, 0.92f, 0.92f));
        _helpBody.horizontalOverflow = HorizontalWrapMode.Wrap;
        _helpBody.verticalOverflow = VerticalWrapMode.Overflow;
        _helpBody.lineSpacing = 1.15f;
        _helpBody.supportRichText = false;   // 说明文字按原样显示

        Font font = HelpFont;
        _helpTitle.font = font;
        _helpBody.font = font;
        _helpTitle.text = "说明";
        _helpBody.text = HelpIdle;
        FitHelp();
    }

    void ShowHelp(int index)
    {
        if (index == _helpShown || index < 0 || index >= _rows.Count) return;

        if (_helpShown >= 0 && _rows[_helpShown].Hover != null) _rows[_helpShown].Hover.color = HoverOff;
        _helpShown = index;
        Row r = _rows[index];
        if (r.Hover != null) r.Hover.color = HoverOn;
        _helpTitle.text = r.Label;
        _helpBody.text = r.Help;
        FitHelp();
    }

    /// <summary>说明框的高度跟着正文走，再长的说明也不会被截掉</summary>
    void FitHelp()
    {
        float body = Mathf.Max(_helpBody.preferredHeight, HelpFontSize * 1.5f);
        _helpBody.rectTransform.sizeDelta = new Vector2(-2f * Pad, body);
        _help.sizeDelta = new Vector2(helpWidth, 2f * Pad + HelpTitleHeight + 2f + body);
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

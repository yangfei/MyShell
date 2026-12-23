using System.Globalization;
using System.Threading;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text;
using AwAUI.Threading;
using AwAUI.UI;
using MyShell.TermCore;
using Color = AwAUI.Color;
using XtermSharp.Net;

namespace MyShell.App.TerminalUi;

/// <summary>
/// 承载终端画面的组件：一块自绘表面，加上会话、绘制器，以及键盘、鼠标、输入法的接入。
/// 公共属性都是父组件传入的参数（Props），组件内部只读不改；焦点、光标闪烁、预编辑文本、鼠标选区是组件自己的运行状态。
/// <para>按键分两条路送到远端：</para>
/// <list type="bullet">
/// <item>不产生文字的键（方向键、功能键、回车、退格、跳格、退出键）和控制键、替换键组合：
/// 在按键事件里按终端协议换算后发送，并阻止界面框架的默认行为（移动焦点、滚动）。</item>
/// <item>可打印字符：不在按键事件里处理，系统随后产生的字符消息经输入法客户端的提交方法送达，这条路中文输入法也走。</item>
/// </list>
/// <para>鼠标与 Xshell 一致：拖动选文字，双击选词，三击选整行，按住换挡键点击延伸选区；
/// 选中就复制、中键粘贴、右键粘贴都是可以由父组件打开的行为。</para>
/// </summary>
public sealed partial class TerminalCanvas : Component
{
    const int MinCols = 2, MinRows = 1;
    /// <summary>光标闪烁半周期，与系统插入点的默认值相同。</summary>
    const int CursorBlinkMilliseconds = 530;

    readonly Ref<Element> _surfaceRef = new();
    readonly Action<DrawingSurfacePaintContext> _draw;
    readonly Action<KeyEvent> _keyDown;
    readonly Action<PointerEvent> _pointerDown;
    readonly Action<PointerEvent> _pointerMove;
    readonly Action<PointerEvent> _pointerUp;
    readonly Action<PointerEvent> _click;
    readonly Action<FocusEvent> _focus;
    readonly Action<FocusEvent> _blur;
    readonly Action<WheelEvent> _wheel;
    readonly TerminalTextClient _client;

    TerminalRenderer _renderer = null!;

    // 已经算进网格度量里的设置；与当前 Props 不一致时在绘制前重算
    string _appliedFamily = "";
    string? _appliedWideFamily;
    float _appliedFontSize, _appliedLineSpacing, _appliedScale;
    bool _appliedBoldStyle;

    // 运行状态
    int _paintVersion;
    Rect _contentBox;                 // 最近一次绘制时的文字区域（画布坐标）
    (int Cols, int Rows, int Width, int Height)? _sized;   // 已经报告给父组件的网格大小
    string _composition = "";         // 输入法的预编辑文本
    int _compositionCaret;            // 预编辑文本内的光标
    bool _focused;
    bool _cursorOn = true;
    bool _selecting;                  // 鼠标左键按着
    bool _dragged;                    // 按下之后拖出过原来那一格（或者是在延伸已有的选区）
    bool _middleDown;
    (int Row, int Column) _pressed;   // 鼠标按下的那一格
    Timer? _blinkTimer;
    IDispatcher? _dispatcher;

    public TerminalCanvas()
    {
        _draw = OnDraw;
        _keyDown = OnKeyDown;
        _pointerDown = OnPointerDown;
        _pointerMove = OnPointerMove;
        _pointerUp = OnPointerUp;
        _click = OnClick;
        _focus = OnFocusGained;
        _blur = OnFocusLost;
        _wheel = OnWheel;
        _client = new TerminalTextClient(this);
    }

    /// <summary>终端会话。列数与行数由本组件按画布大小维护。</summary>
    public TerminalSession Session { get; set; } = null!;

    /// <summary>等宽字体族名，例如 Consolas、Cascadia Mono。</summary>
    public string Family { get; set; } = "Consolas";

    /// <summary>双字体：宽字符（中日韩文字等）用的字体族名；为空时用主字体加系统回退。</summary>
    public string? WideFamily { get; set; }

    /// <summary>字号（逻辑像素）。</summary>
    public float FontSize { get; set; } = 14f;

    /// <summary>行距倍数，1 表示紧贴字体的行高。</summary>
    public float LineSpacing { get; set; } = 1.0f;

    /// <summary>文字四周留白（逻辑像素）。留白区域也是终端的背景色。</summary>
    public float Padding { get; set; } = 4f;

    /// <summary>配色方案的默认前景色。</summary>
    public Color DefaultForeground { get; set; } = Color.FromRgb(0xbb, 0xbb, 0xbb);

    /// <summary>配色方案的默认背景色。</summary>
    public Color DefaultBackground { get; set; } = Color.FromRgb(0, 0, 0);

    /// <summary>光标颜色。配色方案的「光标颜色」。</summary>
    public Color CursorColor { get; set; } = Color.FromRgb(0xbb, 0xbb, 0xbb);

    /// <summary>整块终端都用粗体字形（字体下拉里的样式 Normal / Bold）。</summary>
    public bool BoldStyle { get; set; }

    /// <summary>加粗的默认色文字的颜色；为空时与普通文字一样。</summary>
    public Color? BoldColor { get; set; }

    /// <summary>选中的格子的背景色；为空时不画选区。</summary>
    public Color? SelectionColor { get; set; }

    /// <summary>查找命中的格子的背景色（不是当前匹配的那些）；为空时不画查找高亮。</summary>
    public Color? SearchColor { get; set; }

    /// <summary>当前匹配的格子的背景色；为空时用 <see cref="SearchColor"/>。</summary>
    public Color? CurrentSearchColor { get; set; }

    /// <summary>关键字高亮（高亮集）的规则；为空时不做关键字高亮。</summary>
    public IReadOnlyList<HighlightRule>? Highlights { get; set; }

    /// <summary>输入法预编辑文本的底色。</summary>
    public Color CompositionBackground { get; set; } = Color.FromRgb(0x26, 0x4c, 0x78);

    /// <summary>选区里有文字时自动复制（通过 <see cref="OnCopy"/>）。</summary>
    public bool CopyOnSelect { get; set; }

    /// <summary>按右键就粘贴（通过 <see cref="OnPasteRequested"/>）；关着的时候右键交给 <see cref="OnContextMenu"/>。</summary>
    public bool RightClickPastes { get; set; }

    /// <summary>按中键就粘贴（通过 <see cref="OnPasteRequested"/>）。</summary>
    public bool MiddleClickPastes { get; set; } = true;

    /// <summary>画布大小折算成的网格（列数、行数，以及像素尺寸）变了：第一次排出来、窗口变化之后。</summary>
    public Action<int, int, int, int>? OnSized { get; set; }

    /// <summary>要复制一段文字（选区变了、用户按了复制的快捷键）。</summary>
    public Action<string>? OnCopy { get; set; }

    /// <summary>用户要求粘贴。</summary>
    public Action? OnPasteRequested { get; set; }

    /// <summary>用户在终端上按了右键（位置是窗口客户区坐标），而右键粘贴是关着的。</summary>
    public Action<double, double>? OnContextMenu { get; set; }

    /// <summary>请求把键盘焦点放进终端；每次加一。</summary>
    public int FocusRequest { get; set; }

    /// <summary>
    /// 最近一次画出来的终端网格：单元格的宽高（逻辑像素），网格原点就是画布的左上角。界面自己不用它；
    /// 自动化探针按它把「第几行第几列」换算成画面上的位置。
    /// </summary>
    public static (float CellWidth, float CellHeight) GridMetrics { get; private set; }

    protected override Node Build()
    {
        // 组件重建（字体或其它设置变了）就让绘制版本号变化：画布因此重画。
        // 字体变了重画前会按新设置重算网格；颜色、高亮这些 Props 是绘制时才读的，重建时也要重画一次才显出新颜色
        _paintVersion++;
        var session = Session;
        int focusRequest = FocusRequest;
        UseEffect(() =>
        {
            if (focusRequest > 0) _surfaceRef.Current?.Focus();
            return null;
        }, focusRequest);
        UseEffect(() =>
        {
            session.Changed += OnSessionChanged;
            // 选区变了：哪些格子要画成选中得重新算
            session.Selection.SelectionChanged += OnSelectionChanged;
            // 查找的匹配或当前匹配变了：同样得重算哪些格子高亮
            session.SearchChanged += OnSearchChanged;
            return () =>
            {
                session.Changed -= OnSessionChanged;
                session.Selection.SelectionChanged -= OnSelectionChanged;
                session.SearchChanged -= OnSearchChanged;
            };
        }, session);
        return new Div
        {
            Style = "width: 100%; height: 100%; box-sizing: border-box; display: flex;" +
                    $"padding: {Px(Padding)}; background: {CssHex(DefaultBackground)};",
            Children =
            {
                new DrawingSurface
                {
                    Ref = _surfaceRef,
                    TabIndex = 0,
                    Style = "flex: 1 1 auto; min-width: 0; min-height: 0;",
                    Draw = _draw,
                    PaintVersion = _paintVersion,
                    OnContentBoxChanged = OnSurfaceResized,
                    OnKeyDown = _keyDown,
                    OnPointerDown = _pointerDown,
                    OnPointerMove = _pointerMove,
                    OnPointerUp = _pointerUp,
                    OnClick = _click,
                    OnFocus = _focus,
                    OnBlur = _blur,
                    OnWheel = _wheel,
                    TextInputClient = _client,
                },
            },
        };
    }

    protected override void OnUnmount()
    {
        base.OnUnmount();
        StopBlinking();
    }

    static string Px(float value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "px";

    static string CssHex(Color color) =>
        $"#{(byte)MathF.Round(color.R * 255f):X2}{(byte)MathF.Round(color.G * 255f):X2}{(byte)MathF.Round(color.B * 255f):X2}";

    // ------------------------------------------------------------ 绘制

    void OnDraw(DrawingSurfacePaintContext ctx)
    {
        float scale = float.IsNaN(ctx.Scale) || ctx.Scale <= 0 ? 1f : ctx.Scale;
        if (_renderer is null || Family != _appliedFamily || WideFamily != _appliedWideFamily || FontSize != _appliedFontSize ||
            LineSpacing != _appliedLineSpacing || scale != _appliedScale || BoldStyle != _appliedBoldStyle)
        {
            _appliedFamily = Family;
            _appliedWideFamily = WideFamily;
            _appliedFontSize = FontSize;
            _appliedLineSpacing = LineSpacing;
            _appliedScale = scale;
            _appliedBoldStyle = BoldStyle;
            var metrics = TerminalMetrics.Create(ctx.TextEngine.Fonts, Family, FontSize, LineSpacing, scale, WideFamily, BoldStyle);
            if (_renderer is null) _renderer = new TerminalRenderer(metrics, ctx.TextEngine.Fonts, "zh-CN");
            else _renderer.RebuildMetrics(metrics);
            FitTerminal(ctx.ContentBox);
        }
        _contentBox = ctx.ContentBox;
        _dispatcher ??= Root?.Host?.Dispatcher;
        _renderer.DefaultForeground = DefaultForeground;
        _renderer.DefaultBackground = DefaultBackground;
        _renderer.BoldColor = BoldColor;
        _renderer.SelectionColor = SelectionColor;
        _renderer.SelectionAt = SelectedRange;
        _renderer.SearchColor = SearchColor;
        _renderer.CurrentSearchColor = CurrentSearchColor;
        _renderer.SearchAt = SearchRanges;
        _renderer.Highlights = Highlights;
        GridMetrics = (_renderer.Metrics.CellWidth, _renderer.Metrics.CellHeight);
        lock (Session.Sync)
        {
            var terminal = Session.Terminal;
            // 引擎记着哪些行变了：先让这些行的缓存失效，再画
            TerminalScreen.TakeDirtyRows(terminal, out int firstDirty, out int lastDirty);
            if (lastDirty >= firstDirty) _renderer.MarkRowsDirty(firstDirty, lastDirty);
            _renderer.DrawRows(ctx.DrawingContext, terminal, 0, terminal.Rows - 1, ctx.ContentBox);
            if (_composition.Length > 0)
                _renderer.DrawComposition(ctx.DrawingContext, terminal, ctx.ContentBox, _composition, _compositionCaret, CompositionBackground);
            else
                _renderer.DrawCursor(ctx.DrawingContext, terminal, ctx.ContentBox, _focused, _cursorOn, CursorColor);
        }
    }

    /// <summary>视口里第 <paramref name="row"/> 行的哪些列在选区里（从含到不含）；不在选区里时终点为 -1。</summary>
    (int Start, int End) SelectedRange(int row)
    {
        lock (Session.Sync)
        {
            return Session.SelectedRange(row + Session.Terminal.Buffer.ViewportY);
        }
    }

    /// <summary>缓冲区第 <paramref name="bufferRow"/> 行上被查找命中的列区间（渲染高亮用）。</summary>
    IReadOnlyList<SearchRange> SearchRanges(int bufferRow)
    {
        lock (Session.Sync) return Session.SearchRanges(bufferRow);
    }

    void OnSurfaceResized(Rect box, float scale)
    {
        if (_renderer is null) return;
        FitTerminal(box);
        Repaint();
    }

    /// <summary>按可用区域算出能放下的列数和行数，调整终端与远端。</summary>
    void FitTerminal(Rect box)
    {
        var metrics = _renderer.Metrics;
        int cols = Math.Max(MinCols, (int)MathF.Floor(box.Width / metrics.CellWidth));
        int rows = Math.Max(MinRows, (int)MathF.Floor(box.Height / metrics.CellHeight));
        int width = (int)MathF.Floor(box.Width), height = (int)MathF.Floor(box.Height);
        _renderer.ResizeRows(rows);
        _renderer.MarkAllDirty();
        Session.Resize(cols, rows, width, height);
        var sized = (cols, rows, width, height);
        if (_sized != sized)
        {
            _sized = sized;
            OnSized?.Invoke(cols, rows, width, height);
        }
    }

    /// <summary>会话说画面可能变了。可能来自网络的读循环，所以要回到界面线程再重画。</summary>
    void OnSessionChanged(TerminalSession session)
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) Repaint();
        else dispatcher.Post(Repaint);
    }

    void OnSelectionChanged()
    {
        // 引擎在后台线程上缩放或清屏时也会清掉选区：回到界面线程再动行缓存
        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) MarkSelectionDirty();
        else dispatcher.Post(MarkSelectionDirty);
    }

    void OnSearchChanged(TerminalSession session)
    {
        // 匹配可能来自后台线程（新输出送进来时），同样回到界面线程再做
        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) MarkSelectionDirty();
        else dispatcher.Post(MarkSelectionDirty);
    }

    void MarkSelectionDirty()
    {
        // 哪些格子画成选中是在切分每一行时决定的：选区一变，所有行的缓存都要重做
        if (_renderer is not null) _renderer.MarkAllDirty();
        Repaint();
    }

    /// <summary>请求重画终端画面（只重画内容变了的行；不影响布局，也不重建组件）。</summary>
    public void Repaint() => (_surfaceRef.Current as DrawingSurfaceElement)?.InvalidatePaint();

    /// <summary>把键盘焦点放进终端。</summary>
    public void Focus() => _surfaceRef.Current?.Focus();

    // ------------------------------------------------------------ 焦点与光标闪烁

    void OnFocusGained(FocusEvent e)
    {
        _focused = true;
        _cursorOn = true;
        StartBlinking();
        Session.FocusGained();
        Repaint();
    }

    void OnFocusLost(FocusEvent e)
    {
        _focused = false;
        StopBlinking();
        // 焦点离开时结束预编辑：已经打出来的预编辑文本原样送出，免得丢掉
        if (_composition.Length > 0)
        {
            _client.Commit(_composition);
            _surfaceRef.Current?.ResetTextInputComposition();
        }
        Session.FocusLost();
        Repaint();
    }

    void StartBlinking()
    {
        StopBlinking();
        // 远端设成不闪烁的光标样式时不需要定时器
        lock (Session.Sync)
        {
            if (Session.Terminal.CursorStyle is not (CursorStyle.BlinkBlock or CursorStyle.BlinkUnderline or CursorStyle.BlinkingBar)) return;
        }
        var dispatcher = _dispatcher;
        _blinkTimer = new Timer(_ =>
        {
            if (dispatcher is null || dispatcher.CheckAccess()) Blink();
            else dispatcher.Post(Blink);
        }, null, CursorBlinkMilliseconds, CursorBlinkMilliseconds);
    }

    void StopBlinking()
    {
        _blinkTimer?.Dispose();
        _blinkTimer = null;
    }

    void Blink()
    {
        if (!_focused) return;
        _cursorOn = !_cursorOn;
        Repaint();
    }

    // ------------------------------------------------------------ 键盘

    void OnKeyDown(KeyEvent e)
    {
        var mods = e.Modifiers;
        bool ctrl = (mods & KeyModifiers.Control) != 0;
        bool alt = (mods & KeyModifiers.Alt) != 0;
        bool meta = (mods & KeyModifiers.Meta) != 0;
        bool altGraph = (mods & KeyModifiers.AltGraph) != 0;

        // 单独按下的修饰键、替换键（欧洲布局的第三层字符）与可打印字符都交给字符消息 → 提交文本那条路
        if (PhysicalKeys.IsModifier(e.PhysicalKey) || altGraph || (KeyValues.IsCharacter(e.Key) && !ctrl && !alt && !meta)) return;

        var stroke = AwKeyMap.ToStroke(e);
        KeyResult result;
        bool applicationCursor;
        lock (Session.Sync)
        {
            applicationCursor = Session.Terminal.ApplicationCursor;
            result = TerminalKeyboard.Evaluate(stroke, applicationCursor, isMac: false);
        }
        switch (result.Outcome)
        {
            case KeyOutcome.Send when result.Sequence is not null:
                Session.Send(result.Sequence);
                break;
            case KeyOutcome.PageUp:
                Session.ScrollLines(-Session.Terminal.Rows);
                break;
            case KeyOutcome.PageDown:
                Session.ScrollLines(Session.Terminal.Rows);
                break;
        }
        // 死键要留给系统组合出字符；其余按键都不让界面框架再做默认动作（移动焦点、滚动）
        if (e.Key != KeyValues.Dead) e.PreventDefault();
    }

    // ------------------------------------------------------------ 鼠标

    /// <summary>窗口客户区的某个位置落在终端的哪一格（行、列都夹在视口范围内）。</summary>
    (int Row, int Column) CellAt(Point position)
    {
        var surface = _surfaceRef.Current;
        var metrics = _renderer.Metrics;
        double left = (surface?.BoundingRect.Left ?? 0) + _contentBox.Left;
        double top = (surface?.BoundingRect.Top ?? 0) + _contentBox.Top;
        int cols, rows;
        lock (Session.Sync)
        {
            cols = Session.Terminal.Cols;
            rows = Session.Terminal.Rows;
        }
        return (
            Math.Clamp((int)MathF.Floor((float)((position.Y - top) / metrics.CellHeight)), 0, rows - 1),
            Math.Clamp((int)MathF.Floor((float)((position.X - left) / metrics.CellWidth)), 0, cols - 1));
    }

    void OnPointerDown(PointerEvent e)
    {
        switch (e.Button)
        {
            case PointerButtons.Left:
                _selecting = true;
                _dragged = false;
                _pressed = CellAt(e.Position);
                _surfaceRef.Current?.SetPointerCapture(e.PointerId);
                lock (Session.Sync)
                {
                    // 按住换挡键点击：把已有的选区延伸到这里
                    if ((e.Modifiers & KeyModifiers.Shift) != 0 && Session.HasSelection)
                    {
                        Session.ShiftExtendSelection(_pressed.Row, _pressed.Column);
                        _dragged = true;
                    }
                    else
                    {
                        // 只记下起点：按下去不拖就不应该有选区
                        Session.ArmSelection(_pressed.Row, _pressed.Column);
                    }
                }
                break;
            case PointerButtons.Middle:
                // 不然系统会进入自动滚动，焦点也会跑掉
                e.PreventDefault();
                _middleDown = true;
                break;
        }
    }

    void OnPointerMove(PointerEvent e)
    {
        if (!_selecting) return;
        var cell = CellAt(e.Position);
        lock (Session.Sync)
        {
            // 没拖出按下时那一格不算拖选
            if (!_dragged && cell == _pressed) return;
            _dragged = true;
            Session.ExtendSelection(cell.Row, cell.Column);
        }
    }

    void OnPointerUp(PointerEvent e)
    {
        switch (e.Button)
        {
            case PointerButtons.Left when _selecting:
                _selecting = false;
                if (_surfaceRef.Current is { } surface && surface.HasPointerCapture(e.PointerId)) surface.ReleasePointerCapture(e.PointerId);
                // 按住换挡键延伸的：这里不动选区，等单击事件来了再复制
                if (!_dragged) Session.ClearSelection();
                else if ((e.Modifiers & KeyModifiers.Shift) == 0) CopySelection();
                break;
            case PointerButtons.Middle when _middleDown:
                _middleDown = false;
                if (MiddleClickPastes) OnPasteRequested?.Invoke();
                break;
            case PointerButtons.Right:
                // Xshell 的右键粘贴：贴剪贴板里的内容，已有的选区不动
                if (RightClickPastes) OnPasteRequested?.Invoke();
                else OnContextMenu?.Invoke(e.Position.X, e.Position.Y);
                break;
        }
    }

    /// <summary>左键抬起之后框架补发的单击事件：<see cref="PointerEvent.ClickCount"/> 说明这是第几次连击。</summary>
    void OnClick(PointerEvent e)
    {
        if (e.Button != PointerButtons.Left) return;
        lock (Session.Sync)
        {
            if (e.ClickCount >= 3) Session.SelectRow(_pressed.Row);
            else if (e.ClickCount == 2) Session.SelectWord(_pressed.Row, _pressed.Column);
            else return;
        }
        CopySelection();
    }

    /// <summary>选区里有文字就交给父组件复制（开了「选中就复制」的话）。</summary>
    void CopySelection()
    {
        if (CopyOnSelect) Copy();
    }

    /// <summary>不管有没有开「选中就复制」，都把选区里的文字交出去复制。</summary>
    public void Copy()
    {
        if (Session.SelectedText is { Length: > 0 } text) OnCopy?.Invoke(text);
    }

    void OnWheel(WheelEvent e)
    {
        // 约定：向下滚动为正；一格滚轮按三行算
        int lines = (int)MathF.Round(e.DeltaY / 120f * 3f);
        if (lines == 0) lines = e.DeltaY > 0 ? 3 : -3;
        Session.ScrollLines(lines);
        e.PreventDefault();
    }

    // ------------------------------------------------------------ 输入法

    /// <summary>
    /// 终端的文本输入客户端。终端没有「文档」可给输入法编辑，所以文档就是正在组合的预编辑文本：
    /// 预编辑文本由终端画在光标处，上屏（提交）时才发给远端。
    /// </summary>
    sealed class TerminalTextClient : ITextInputClient
    {
        readonly TerminalCanvas _owner;

        public TerminalTextClient(TerminalCanvas owner) => _owner = owner;

        public TextInputOptions Options { get; } = new(TextInputContentType.Text, multiline: true, autoCorrect: false);

        public int Length => _owner._composition.Length;

        public TextInputRange Selection
        {
            get => TextInputRange.Caret(_owner._compositionCaret);
            set => _owner._compositionCaret = new TextInputRange(0, _owner._composition.Length).Clamp(value.Start).Start;
        }

        public TextInputRange? Composition => _owner._composition.Length > 0 ? new TextInputRange(0, _owner._composition.Length) : null;

        public string GetText(TextInputRange range)
        {
            var composition = _owner._composition;
            var r = range.Clamp(composition.Length);
            return r.IsEmpty ? "" : composition.Substring(r.Start, r.Length);
        }

        /// <summary>预编辑文本内光标所在的格子（窗口客户区坐标），输入法据此摆放候选窗。</summary>
        public Rect GetCaretRect()
        {
            var owner = _owner;
            var surface = owner._surfaceRef.Current;
            if (surface is null || owner._renderer is null) return default;
            var metrics = owner._renderer.Metrics;
            int column, line, cols;
            lock (owner.Session.Sync)
            {
                var buffer = owner.Session.Terminal.Buffer;
                column = buffer.CursorX;
                line = buffer.CursorY;
                cols = owner.Session.Terminal.Cols;
            }
            // 从终端光标起数出预编辑光标前面的字符占多少列
            string composition = owner._composition;
            for (int i = 0; i < owner._compositionCaret && i < composition.Length;)
            {
                int codePoint = char.IsHighSurrogate(composition[i]) && i + 1 < composition.Length ? char.ConvertToUtf32(composition, i) : composition[i];
                i += codePoint > 0xFFFF ? 2 : 1;
                int width = TerminalScreen.CellWidth(codePoint);
                if (column + width > cols) { column = 0; line++; }
                column += width;
            }
            var box = owner._contentBox;
            var outer = surface.BoundingRect;
            return new Rect(outer.Left + box.Left + column * metrics.CellWidth, outer.Top + box.Top + line * metrics.CellHeight,
                metrics.CellWidth, metrics.CellHeight);
        }

        public Rect GetTextBounds(TextInputRange range) => GetCaretRect();

        public void SetComposition(string text, TextInputRange selection)
        {
            var owner = _owner;
            if (text.Length == 0)
            {
                // 空文本表示取消组合
                if (owner._composition.Length == 0) return;
                owner._composition = "";
                owner._compositionCaret = 0;
            }
            else
            {
                owner._composition = text;
                owner._compositionCaret = new TextInputRange(0, text.Length).Clamp(selection.Start).Start;
            }
            owner._cursorOn = true;
            owner.Repaint();
            owner._surfaceRef.Current?.NotifyTextInputStateChanged();
        }

        public void Commit(string text)
        {
            var owner = _owner;
            bool hadComposition = owner._composition.Length > 0;
            owner._composition = "";
            owner._compositionCaret = 0;
            if (hadComposition) owner._surfaceRef.Current?.ResetTextInputComposition();
            owner.SendText(text);
            owner.Repaint();
            owner._surfaceRef.Current?.NotifyTextInputStateChanged();
        }

        public void ReplaceRange(TextInputRange range, string text)
        {
            // 终端不能删改已经发出去的文字：只把新文本送出
            _owner.SendText(text);
            _owner.Repaint();
        }
    }

    /// <summary>
    /// 送出一段提交的文本。控制字符（回车、退格、跳格、退出键、控制键组合）在按键按下时已经按终端协议发过，
    /// 这里只接受可打印字符，免得同一个按键发两遍。
    /// </summary>
    void SendText(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c >= 0x20 && c != 0x7f) sb.Append(c);
            else if (c == '\n') sb.Append('\r');   // 输入法直接提交的换行
        }
        if (sb.Length > 0) Session.Send(sb.ToString());
    }
}

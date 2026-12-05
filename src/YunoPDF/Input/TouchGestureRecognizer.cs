using System.Numerics;

namespace YunoPDF.Input;

/// <summary>触控接触点（手指/笔）。坐标单位为 DIP（与 Avalonia 设备无关像素一致）。</summary>
public struct TouchContact
{
    public int Id;
    public float X;
    public float Y;

    /// <summary>按下时的原点，用于判断"滑动位移"而非"绝对位置"。</summary>
    public float StartX;
    public float StartY;

    /// <summary>按下时刻（毫秒，单调时钟）。</summary>
    public double DownTimeMs;

    /// <summary>最近一次移动时刻（毫秒）。</summary>
    public double LastTimeMs;

    /// <summary>最近一次移动速度（DIP/ms），用于惯性估算。</summary>
    public Vector2 Velocity;

    public bool IsPen;

    public readonly Vector2 Position => new(X, Y);
    public readonly Vector2 Start => new(StartX, StartY);
    public readonly Vector2 Delta => new(X - StartX, Y - StartY);
}

/// <summary>识别结果。</summary>
public enum GestureKind
{
    None,
    /// <summary>单指落笔（批注模式）。</summary>
    InkStart,
    InkMove,
    InkEnd,
    /// <summary>单指/双指拖动画布（跟手平移）。</summary>
    PanStart,
    PanDelta,
    PanEnd,
    /// <summary>双指捏合缩放。</summary>
    Zoom,
    /// <summary>多指横向快速滑动 → 翻页。</summary>
    PageSwipe,
    Tap,
    /// <summary>单指长按（自由态拖动工具栏的入口）。</summary>
    LongPress,
}

public enum SwipeDirection
{
    None,
    Next,
    Previous,
}

/// <summary>手势参数。所有阈值都以 DIP 为单位，可按屏幕尺寸/DPI 调整。</summary>
public sealed class GestureOptions
{
    /// <summary>点击判定：位移小于该值即视为点击而非拖动。</summary>
    public float TapSlopPx { get; set; } = 12f;

    /// <summary>点击最长持续时间；超过即不触发 Tap。</summary>
    public double TapMaxMs { get; set; } = 350;

    /// <summary>单指开始绘制的最小位移；小于此值视为"点"，仍会画一个点。</summary>
    public float InkStartSlopPx { get; set; } = 1.5f;

    /// <summary>第二指落下后，允许"撤回"当前笔画的时间窗（防误触：手掌侧边先落点）。</summary>
    public double SecondFingerCancelMs { get; set; } = 180;

    /// <summary>双指距离变化超过该值才判定为"缩放"而不是"滑动"。</summary>
    public float PinchDeadZonePx { get; set; } = 14f;

    /// <summary>翻页滑动的最小横向位移（约占 1366 宽平板的 8%）。</summary>
    public float SwipeThresholdPx { get; set; } = 110f;

    /// <summary>翻页滑动的最小横向速度（DIP/ms，约 700 DIP/s），避免慢速拖动误翻页。</summary>
    public float SwipeVelocityPxPerMs { get; set; } = 0.7f;

    /// <summary>翻页滑动的最长时间；超时说明用户是在慢慢拖画布，不是翻页。</summary>
    public double SwipeMaxMs { get; set; } = 420;

    /// <summary>长按判定时长（自由态拖动工具入口）。</summary>
    public double LongPressMs { get; set; } = 480;

    /// <summary>长按期间容许的抖动。</summary>
    public float LongPressSlopPx { get; set; } = 8f;

    /// <summary>惯性平移的阻尼系数（每秒衰减到 e^-k）。数值越大停得越快。</summary>
    public float InertiaDamping { get; set; } = 6.5f;

    /// <summary>翻页惯性动画时长（毫秒）。</summary>
    public double PageFlipAnimationMs { get; set; } = 260;
}

/// <summary>
/// 多点触控手势识别器（纯逻辑，不依赖 Avalonia 控件，可直接单元测试）。
///
/// 状态机：
/// <code>
///   Idle ──down──▶ SingleTouch ──移动──▶ Ink / Pan
///     │                 │
///     │           第二指落下
///     │                 ▼
///     └──────────▶ Pinch(双指平移缩放) ──快速横滑──▶ PageSwipe
/// </code>
///
/// 冲突仲裁（防误触）核心规则：
///  1) 批注模式下"落笔即成线"，但如果第二根手指在 <see cref="GestureOptions.SecondFingerCancelMs"/> 内落下，
///     则撤回该笔画并切换为双指平移 —— 这正是"掌侧先触屏 + 手指捏合"时最常见的误触场景。
///  2) 一旦进入 Pinch，本次触摸序列就不再产生墨迹，直到全部手指抬起。
///  3) 三指及以上固定视为"导航手势"，永不绘制。
///  4) 触控笔(Pen)落笔时跳过位移阈值，避免笔尖划出"延迟起笔"。
/// </summary>
public sealed class TouchGestureRecognizer
{
    private enum State
    {
        Idle,
        SingleTouch,
        Ink,
        Pan,
        Pinch,
        LongPress,
    }

    private readonly Dictionary<int, TouchContact> _contacts = new();
    private readonly GestureOptions _options;
    private State _state = State.Idle;
    private int _maxFingerCount;

    // Pinch 基准
    private float _pinchStartDistance;
    private float _pinchAccumulatedScale = 1f;
    private Vector2 _lastCentroid;

    // 翻页判定
    private double _multiTouchStartMs;
    private float _swipeStartCentroidX;

    public TouchGestureRecognizer(GestureOptions? options = null)
        => _options = options ?? new GestureOptions();

    public GestureOptions Options => _options;

    /// <summary>是否处于批注模式。切换模式会立即结束当前手势。</summary>
    public bool AnnotationMode { get; set; }

    public bool IsInkActive => _state == State.Ink;

    public int ActiveFingerCount => _contacts.Count;

    // ───────────────────────────── 事件 ─────────────────────────────

    /// <summary>落笔（页面坐标由调用方在事件里换算）。</summary>
    /// <summary>
    /// 本次手势里最多同时按下过几根手指（0 表示没有手势在进行）。
    /// 视图层用它在"双指拖动抬手"时抑制甩动惯性 —— 双指平移是精确对位操作，
    /// 松手后再自动滑一段会让人觉得"页面自己往上跑"。
    /// </summary>
    public int MaxFingerCount => _maxFingerCount;

    public event Action<Vector2>? InkStart;

    public event Action<Vector2>? InkMove;

    /// <summary>抬笔；参数为结束点。</summary>
    public event Action<Vector2>? InkEnd;

    /// <summary>撤回当前笔画（第二指介入/取消）。</summary>
    public event Action? InkCancelled;

    public event Action? PanStart;

    /// <summary>平移增量（DIP）。</summary>
    public event Action<Vector2>? PanDelta;

    public event Action? PanEnd;

    /// <summary>缩放：参数为 (相对上一帧的缩放比例, 焦点 DIP)。</summary>
    public event Action<float, Vector2>? Zoom;

    /// <summary>翻页请求，附带速度（DIP/ms）供惯性动画使用。</summary>
    public event Action<SwipeDirection, float>? PageSwipe;

    public event Action<Vector2>? Tap;

    public event Action<Vector2, double>? LongPress;

    // ───────────────────────────── 输入 ─────────────────────────────

    public void PointerDown(int id, float x, float y, bool isPen, double timeMs)
    {
        _contacts[id] = new TouchContact
        {
            Id = id,
            X = x,
            Y = y,
            StartX = x,
            StartY = y,
            DownTimeMs = timeMs,
            LastTimeMs = timeMs,
            IsPen = isPen,
        };
        _maxFingerCount = Math.Max(_maxFingerCount, _contacts.Count);

        if (_contacts.Count == 1)
        {
            _pinchAccumulatedScale = 1f;

            if (!AnnotationMode)
            {
                // 非批注模式：单指立刻进入平移，手感"跟手"
                _state = State.Pan;
                PanStart?.Invoke();
            }
            else if (isPen)
            {
                // 触控笔优先：直接落笔，不等位移
                _state = State.Ink;
                InkStart?.Invoke(new Vector2(x, y));
            }
            else
            {
                _state = State.SingleTouch;
            }

            return;
        }

        // 第二指及以上：进入双指导航手势，且永久撤销本次墨迹
        if (_state == State.Ink)
        {
            var first = _contacts.Values.OrderBy(c => c.DownTimeMs).First();
            _ = timeMs - first.DownTimeMs <= _options.SecondFingerCancelMs;   // 统计用：是否在防误触窗口内
            InkCancelled?.Invoke();                                          // 先撤回刚才误画的笔迹
        }
        else if (_state == State.Pan)
        {
            PanEnd?.Invoke();
        }

        _state = State.Pinch;
        BeginPinch(timeMs);
    }

    public void PointerMove(int id, float x, float y, double timeMs)
    {
        if (!_contacts.TryGetValue(id, out var c)) return;

        float dt = (float)Math.Max(timeMs - c.LastTimeMs, 1);
        var prev = new Vector2(c.X, c.Y);
        var now = new Vector2(x, y);
        c.Velocity = (now - prev) / dt;      // DIP/ms
        c.X = x;
        c.Y = y;
        c.LastTimeMs = timeMs;
        _contacts[id] = c;

        switch (_state)
        {
            case State.SingleTouch:
                HandleSingleTouch(c, now);
                break;

            case State.Ink:
                InkMove?.Invoke(now);
                break;

            case State.Pan:
                // 单指跟手平移：使用"本次移动增量"，配合指针捕获后坐标不会跳变
                PanDelta?.Invoke(now - prev);
                break;

            case State.Pinch:
                HandlePinch();
                break;

            case State.LongPress:
                if (Vector2.Distance(now, c.Start) > _options.LongPressSlopPx)
                    _state = AnnotationMode ? State.SingleTouch : State.Pan;
                break;
        }
    }

    public void PointerUp(int id, double timeMs)
    {
        if (!_contacts.TryGetValue(id, out var c)) return;
        _contacts.Remove(id);

        switch (_state)
        {
            case State.Ink:
                if (_contacts.Count == 0)
                {
                    InkEnd?.Invoke(new Vector2(c.X, c.Y));
                    _state = State.Idle;
                    _maxFingerCount = 0;
                }
                else
                {
                    // 还有手指按着（例如三指同时抬起），结束本笔但保持双指状态
                    InkEnd?.Invoke(new Vector2(c.X, c.Y));
                    _state = State.Pinch;
                }
                break;

            case State.Pan:
                if (_contacts.Count == 0)
                {
                    PanEnd?.Invoke();
                    _state = State.Idle;
                    _maxFingerCount = 0;
                }
                break;

            case State.Pinch:
                if (_contacts.Count <= 1)
                {
                    TryEmitSwipe(c, timeMs);     // 收尾时判断是否构成"多指快速滑动翻页"
                    PanEnd?.Invoke();
                    if (_contacts.Count == 0)
                    {
                        _state = State.Idle;
                        _maxFingerCount = 0;
                    }
                    else
                    {
                        // 剩一根手指：继续平移（不再产生墨迹）
                        _state = State.Pan;
                        PanStart?.Invoke();
                    }
                }
                break;

            case State.SingleTouch:
            case State.LongPress:
                if (_contacts.Count == 0)
                {
                    bool isTap = (timeMs - c.DownTimeMs) <= _options.TapMaxMs
                                 && Vector2.Distance(new Vector2(c.X, c.Y), c.Start) <= _options.TapSlopPx;
                    if (isTap) Tap?.Invoke(new Vector2(c.X, c.Y));
                    _state = State.Idle;
                    _maxFingerCount = 0;
                }
                break;

            default:
                if (_contacts.Count == 0) _state = State.Idle;
                break;
        }
    }

    /// <summary>系统级取消（窗口失焦、设备拔出）：不产生任何提交，仅回滚进行中的笔画。</summary>
    public void Cancel()
    {
        if (_state == State.Ink) InkCancelled?.Invoke();
        if (_state is State.Pan or State.Pinch) PanEnd?.Invoke();
        _contacts.Clear();
        _state = State.Idle;
        _maxFingerCount = 0;
    }

    /// <summary>每帧轮询长按（由渲染帧驱动，避免额外定时器线程）。</summary>
    public void Tick(double timeMs)
    {
        if (_state != State.SingleTouch || _contacts.Count != 1) return;

        var c = _contacts.Values.First();
        if (timeMs - c.DownTimeMs >= _options.LongPressMs
            && Vector2.Distance(new Vector2(c.X, c.Y), c.Start) <= _options.LongPressSlopPx)
        {
            _state = State.LongPress;
            LongPress?.Invoke(new Vector2(c.X, c.Y), timeMs);
        }
    }

    // ───────────────────────────── 内部 ─────────────────────────────

    private void HandleSingleTouch(TouchContact c, Vector2 now)
    {
        if (!AnnotationMode) return;

        if (_maxFingerCount == 1 && Vector2.Distance(now, c.Start) >= _options.InkStartSlopPx)
        {
            _state = State.Ink;
            InkStart?.Invoke(c.Start);   // 从"按下点"开始，补全起笔那一小段
            InkMove?.Invoke(now);
        }
    }

    private void BeginPinch(double timeMs)
    {
        var list = _contacts.Values.Take(2).ToArray();
        if (list.Length < 2) return;

        _pinchStartDistance = Math.Max(Vector2.Distance(list[0].Position, list[1].Position), 1f);
        var centroid = (list[0].Position + list[1].Position) * 0.5f;
        _lastCentroid = centroid;
        _multiTouchStartMs = timeMs;
        _swipeStartCentroidX = centroid.X;
    }

    private void HandlePinch()
    {
        var list = _contacts.Values.Take(2).ToArray();
        if (list.Length < 2) return;

        var centroid = (list[0].Position + list[1].Position) * 0.5f;
        float distance = Math.Max(Vector2.Distance(list[0].Position, list[1].Position), 1f);

        // 1) 缩放：距离变化超过死区才生效，避免双指平移时画面抖动
        float rawScale = distance / _pinchStartDistance;
        float scaleDelta = rawScale / _pinchAccumulatedScale;
        if (MathF.Abs(distance - _pinchStartDistance) > _options.PinchDeadZonePx
            && MathF.Abs(scaleDelta - 1f) > 0.002f)
        {
            _pinchAccumulatedScale = rawScale;
            Zoom?.Invoke(scaleDelta, centroid);
        }

        // 2) 平移：质心位移，跟手
        var pan = centroid - _lastCentroid;
        _lastCentroid = centroid;
        if (pan.LengthSquared() > 0.01f)
            PanDelta?.Invoke(pan);
    }

    private void TryEmitSwipe(TouchContact last, double timeMs)
    {
        if (_maxFingerCount < 2) return;

        double duration = timeMs - _multiTouchStartMs;
        if (duration > _options.SwipeMaxMs) return;

        float dx = last.X - _swipeStartCentroidX;
        float vx = last.Velocity.X;

        // 横向为主：纵向位移不超过横向的 45%，否则用户是在上下拖画布
        float dy = MathF.Abs(last.Y - last.StartY);
        if (dy > MathF.Abs(dx) * 0.45f && MathF.Abs(dx) < _options.SwipeThresholdPx * 1.5f) return;

        bool fast = MathF.Abs(vx) >= _options.SwipeVelocityPxPerMs;
        bool far = MathF.Abs(dx) >= _options.SwipeThresholdPx;
        if (!fast || !far) return;

        PageSwipe?.Invoke(dx < 0 ? SwipeDirection.Next : SwipeDirection.Previous, MathF.Abs(vx));
    }
}

/// <summary>
/// 惯性滚动/翻页动画：基于"临界阻尼指数衰减"，无需物理引擎。
/// x(t) = x0 + v0 * (1 - e^(-k·t)) / k    —— 一阶惯性，位移收敛、速度单调衰减，
/// 触屏滚动的手感比匀减速更自然，且能保证在有限时间内收敛到可预测的终点。
/// </summary>
public sealed class InertiaAnimator
{
    private float _velocity;
    private float _remaining;
    private float _total;
    private float _damping = 6.5f;

    /// <summary>
    /// 甩动方向（+1 / -1）。
    /// 关键：早期版本用 <c>MathF.Abs(_velocity)</c> 算总位移，导致 <see cref="Step"/> 返回的增量
    /// 永远是正数 —— 无论手指往上还是往下甩，内容都只会朝一个方向继续滑，
    /// 表现就是"向上拖动松手后自己滑回第一页"。方向必须在这里单独保留。
    /// </summary>
    private float _sign = 1f;

    public bool IsActive => MathF.Abs(_velocity) > 0.01f && _remaining > 0.01f;

    /// <summary>剩余位移比例（1→0），用于驱动翻页动画的透明度/位移。</summary>
    public float RemainingRatio => _total <= 0 ? 0 : Math.Clamp(_remaining / _total, 0f, 1f);

    public void Start(float velocityDipPerMs, float damping = 6.5f)
    {
        _velocity = velocityDipPerMs;
        _damping = Math.Max(damping, 0.5f);
        _sign = velocityDipPerMs < 0 ? -1f : 1f;
        // 总位移 = v / k（一阶惯性的解析解），_remaining 用于逐帧扣减
        _total = MathF.Abs(_velocity) / _damping * 1000f;
        _remaining = _total;
    }

    /// <summary>推进一帧，返回本帧的位移增量（带符号，方向与甩动一致）。</summary>
    public float Step(double deltaSeconds)
    {
        if (!IsActive) return 0;

        float before = _remaining;
        _remaining *= MathF.Exp(-_damping * (float)deltaSeconds);
        _velocity *= MathF.Exp(-_damping * (float)deltaSeconds);

        // 位移增量 = 剩余量的减少，乘回甩动方向
        return _sign * (before - _remaining);
    }

    /// <summary>翻页动画：返回 0..1 的缓动进度（ease-out cubic）。</summary>
    public static float EaseOutCubic(float t) => 1f - MathF.Pow(1f - Math.Clamp(t, 0f, 1f), 3f);

    public void Stop()
    {
        _velocity = 0;
        _remaining = 0;
        _total = 0;
    }
}
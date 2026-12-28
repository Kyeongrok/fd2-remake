using Android.Views;

namespace Fd2;

/// <summary>
/// 틀 박자 — 화면 주기(Choreographer)에 맞춰 초당 60번쯤만 그리게 한다. 고주사율 폰에서 멈춰 있는 화면도 120번씩 CPU 로 그려
/// 배터리와 발열이 컸다(버그 리포트 #39).
/// </summary>
/// <remarks>
/// 60분의 1초를 잠으로 재면 화면 주기와 어긋나 지도가 밀릴 때 뚝뚝 끊긴다(예전에 겪은 것) — 늘 화면 주기의 정수배에 깨운다:
/// 60Hz 는 그대로, 120Hz 는 두 번에 한 번, 144Hz 는 두 번에 한 번(72). 나눠떨어지지 않는 90Hz 는 매번 그린다
/// (화면에 60 을 부탁해 두므로 — <see cref="GameView.SurfaceChanged"/> — 들어주는 기기는 60 으로 내려간다).
/// </remarks>
internal sealed class FramePace : Java.Lang.Object, Choreographer.IFrameCallback
{
    /// <summary>틀 사이 — 60분의 1초보다 조금 짧게(주기의 흔들림을 봐준다).</summary>
    private const long Gap = 16_000_000;

    private readonly AutoResetEvent _tick = new(false);
    private long _prev, _drawn;
    private bool _on;

    /// <summary>켜고 끄기 — UI 스레드에서만.</summary>
    public void Run(bool on)
    {
        if (on == _on) return;
        _on = on;
        if (on) Choreographer.Instance!.PostFrameCallback(this);
        else Choreographer.Instance!.RemoveFrameCallback(this);
    }

    public void DoFrame(long frameTimeNanos)
    {
        if (!_on) return;
        long period = frameTimeNanos - _prev;
        _prev = frameTimeNanos;
        if (frameTimeNanos - _drawn + period / 2 >= Gap)
        {
            _drawn = frameTimeNanos;
            _tick.Set();
        }
        Choreographer.Instance!.PostFrameCallback(this);
    }

    /// <summary>다음 그릴 때까지 기다린다(게임 스레드) — 박자가 안 와도 0.05초면 간다.</summary>
    public void WaitFrame() => _tick.WaitOne(50);
}

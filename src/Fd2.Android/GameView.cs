using System.Collections.Concurrent;

using Android.Content;
using Android.Graphics;
using Android.Views;
using Fd2.Native;

namespace Fd2;

/// <summary>
/// 게임 화면 — 뒤 스레드에서 틀마다 <see cref="GameWindow.Step"/> 한 뒤 그 화면(긴 쪽 960 점, 짧은 쪽은 화면 비율대로)을 SurfaceView 에 찍는다.
/// 표면 크기를 그 판 크기로 고정해(SetFixedSize) 화면 크기로 늘리는 일은 GPU 합성기가 하고, 점은 직접 버퍼로 한 번만 옮긴다(폰이 느리던 까닭).
/// </summary>
/// <remarks>
/// 손가락: 누르고 떼면 그 자리를 누른 것(마우스 왼쪽), 0.5초 넘게 누르고 있으면 물리기(오른쪽 단추).
/// 키: 방향 · 확인(Enter) · 뒤로(Esc), 게임 패드 A 결정 · B 취소 · X 공격 · Y 대기 · Start 시스템 메뉴 · R1 다음 아군 · L1 체력바 · Select 단축키 목록.
/// 입력은 UI 스레드에서 받아 줄에 넣고, 게임 스레드가 틀마다 꺼내 쓴다.
/// </remarks>
public sealed unsafe class GameView : SurfaceView, ISurfaceHolderCallback
{
    private const int FrameW = 960;   // 긴 쪽 — 지도는 2배로(Layout — 터치판) 그려 가로 20칸쯤 · 캐릭터 둘레가 크게 보인다
    private const double LongPress = 0.5;

    private readonly Activity _activity;
    private readonly string _dir;
    private readonly ConcurrentQueue<Action<GameWindow>> _input = new();
    private readonly FramePace _pace = new();
    private Thread? _thread;
    private volatile bool _alive;
    private volatile int _surfaceW, _surfaceH;

    // 손가락 — 누른 때 · 자리(화면 점), 길게 누르기로 이미 물렸나
    private long _downAt = -1;
    private float _downX, _downY;
    private bool _longDone;
    private Rect _dst = new();
    private int _fbW = FrameW, _fbH = 312;

    public GameView(Activity activity, string dir) : base(activity)
    {
        _activity = activity;
        _dir = dir;
        Holder!.AddCallback(this);
        Focusable = true;
        FocusableInTouchMode = true;
    }

    public void SurfaceCreated(ISurfaceHolder holder)
    {
        _alive = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "FD2 game" };
        _thread.Start();
        _pace.Run(true);
    }

    public void SurfaceChanged(ISurfaceHolder holder, Format format, int width, int height)
    {
        _surfaceW = width;
        _surfaceH = height;
        // 화면도 60Hz 로 부탁한다 — 들어줄지는 기기 마음
        if (OperatingSystem.IsAndroidVersionAtLeast(30) && holder.Surface is { IsValid: true } surface)
            surface.SetFrameRate(60f, (int)SurfaceFrameRateCompatibility.Default);
    }

    public void SurfaceDestroyed(ISurfaceHolder holder)
    {
        _alive = false;
        _pace.Run(false);
        _thread?.Join(1000);
    }

    /// <summary>앱이 뒤로 가거나 돌아올 때 — 배경음악을 멈추고 잇는다.</summary>
    public void Background(bool away) => _game?.Background(away);

    /// <summary>게임 — 화면(Surface)이 다시 만들어져도(앱이 잠깐 뒤로 갔다 와도) 이어서 쓴다.</summary>
    private GameWindow? _game;

    private void Loop()
    {
        if (_game == null)
        {
            try { _game = new GameWindow(_dir); }
            catch (Exception e) { Fail(e); return; }
            _game.Start();
        }
        var game = _game;
        Bitmap? bitmap = null;
        Java.Nio.ByteBuffer? buffer = null;
        IntPtr bufferAt = IntPtr.Zero;
        using var paint = new Paint { FilterBitmap = false };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double last = 0;
        int sizedW = 0, sizedH = 0;
        try
        {
            while (_alive && game.Running)
            {
                // 그릴 판 크기 — 긴 쪽 960 점, 짧은 쪽은 화면 비율대로(240 보다 작지 않게). 가로 · 세로를 돌리면 다시 잰다.
                // 표면을 그 크기로 고정하면 화면에 맞춰 늘리는 일은 합성기(GPU)가 한다 — 예전에는 CPU 캔버스가 화면 점 전부를 매번 칠했다
                int viewW = Width, viewH = Height;
                if (viewW > 0 && viewH > 0 && (viewW != sizedW || viewH != sizedH))
                {
                    (sizedW, sizedH) = (viewW, viewH);
                    int shortSide = Math.Max(240, (int)Math.Round(FrameW * (double)Math.Min(viewW, viewH) / Math.Max(viewW, viewH)));
                    (_fbW, _fbH) = viewW >= viewH ? (FrameW, shortSide) : (shortSide, FrameW);
                    game.SetClientSize(_fbW, _fbH);
                    int fw0 = _fbW, fh0 = _fbH;
                    Post(() => Holder!.SetFixedSize(fw0, fh0));
                    _dst = new Rect(0, 0, viewW, viewH);
                }

                double now = clock.Elapsed.TotalSeconds;
                double dt = Math.Min(now - last, 0.1);
                last = now;
                long downAt = _downAt;
                if (downAt >= 0 && !_longDone && !game.HudHolding && Clock.ElapsedMilliseconds - downAt > LongPress * 1000)   // 단추를 누르고 있으면 물리기가 아니라 단추 옮기기(3초)
                {
                    _longDone = true;
                    _input.Enqueue(g => g.PointerCancel());
                }
                while (_input.TryDequeue(out var act)) act(game);
                game.Step(dt);

                int fw = game.FrameWidth, fh = game.FrameHeight;
                if (fw <= 0 || fh <= 0) continue;
                if (_surfaceW != fw || _surfaceH != fh) { Thread.Sleep(5); continue; }   // 표면이 새 크기로 바뀌기를 기다린다
                if (bitmap == null || bitmap.Width != fw || bitmap.Height != fh)
                {
                    bitmap?.Dispose();
                    buffer?.Dispose();
                    bitmap = Bitmap.CreateBitmap(fw, fh, Bitmap.Config.Argb8888!)!;
                    buffer = Java.Nio.ByteBuffer.AllocateDirect(fw * fh * 4)!;
                    bufferAt = buffer.GetDirectBufferAddress();
                }
                // 게임 점(0xAARRGGBB) → 비트맵 점(바이트 R G B A) — 자바 배열을 거치지 않고 직접 버퍼에 한 번만
                var src = game.FrameBuffer;
                int n = Math.Min(fw * fh, src.Length);
                fixed (uint* s = src)
                {
                    uint* d = (uint*)bufferAt;
                    for (int i = 0; i < n; i++)
                    {
                        uint c = s[i];
                        d[i] = 0xFF000000u | (c & 0x0000FF00u) | (c >> 16 & 0xFFu) | (c & 0xFFu) << 16;
                    }
                }
                buffer!.Rewind();
                bitmap.CopyPixelsFromBuffer(buffer);
                var canvas = Holder!.LockCanvas();
                if (canvas == null) continue;
                try { canvas.DrawBitmap(bitmap, 0, 0, paint); }
                finally { Holder.UnlockCanvasAndPost(canvas); }

                _pace.WaitFrame();   // 화면 주기에 맞춰 초당 60번쯤만
            }
        }
        catch (Exception e) { Fail(e); return; }
        finally { bitmap?.Dispose(); buffer?.Dispose(); }
        if (!game.Running) _activity.RunOnUiThread(_activity.Finish);
    }

    private void Fail(Exception e)
    {
        try
        {
            string log = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "crash.txt");
            File.WriteAllText(log, e.ToString());
        }
        catch (IOException) { }
        _activity.RunOnUiThread(() => _activity.SetContentView(new TextView(_activity) { Text = $"오류로 멈췄습니다.\n{e.GetType().Name}: {e.Message}", TextSize = 16 }));
    }

    /// <summary>화면 점 → 그릴 판 점.</summary>
    private (int X, int Y) ToFrame(float x, float y) =>
        ((int)((x - _dst.Left) * _fbW / Math.Max(1, _dst.Width())), (int)((y - _dst.Top) * _fbH / Math.Max(1, _dst.Height())));

    private bool _pinched, _zoomed;
    private float _pinchFrom, _pinchStart;
    /// <summary>두 손가락이 닿은 때(-1 이면 이미 봄) — 짧게 댔다 떼면 ESC.</summary>
    private long _twoAt = -1;
    private const int TwoTapMs = 350;

    /// <summary>두 손가락 사이 거리(화면 점).</summary>
    private static float Spread(MotionEvent e) =>
        e.PointerCount < 2 ? 0 : MathF.Sqrt(MathF.Pow(e.GetX(0) - e.GetX(1), 2) + MathF.Pow(e.GetY(0) - e.GetY(1), 2));

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e == null) return false;
        var (x, y) = ToFrame(e.GetX(), e.GetY());
        switch (e.ActionMasked)
        {
            case MotionEventActions.Down:
                _downAt = Clock.ElapsedMilliseconds;
                (_downX, _downY) = (e.GetX(), e.GetY());
                _longDone = false;
                _pinched = false;
                _input.Enqueue(g => { g.PointerMove(x, y); g.PointerPress(x, y, defer: true); });   // 끌면 지도가 움직인다
                return true;
            case MotionEventActions.PointerDown when e.PointerCount == 2:
                // 두 손가락 — 벌리면 지도를 키우고 오므리면 줄인다(누르기 · 끌기 · 길게 누르기는 버린다)
                _pinchFrom = Spread(e);
                _pinchStart = _pinchFrom;
                _pinched = true;
                _zoomed = false;
                _twoAt = Clock.ElapsedMilliseconds;
                _downAt = -1;
                _input.Enqueue(g => g.PointerAbort());
                return true;
            case MotionEventActions.Move when e.PointerCount >= 2 && _pinched:
            {
                float d = Spread(e);
                if (_pinchFrom > 0 && (d > _pinchFrom * 1.25f || d < _pinchFrom * 0.8f))
                {
                    int step = d > _pinchFrom ? 1 : -1;
                    _input.Enqueue(g => g.PinchZoom(step));
                    _pinchFrom = d;
                    _zoomed = true;
                }
                return true;
            }
            case MotionEventActions.Move when _pinched:
                return true;
            case MotionEventActions.Move:
                if (Math.Abs(e.GetX() - _downX) > 24 || Math.Abs(e.GetY() - _downY) > 24) _downAt = -1;   // 움직이면 길게 누르기가 아니다
                _input.Enqueue(g => g.PointerMove(x, y));
                return true;
            case MotionEventActions.PointerUp when _pinched && e.PointerCount == 2:
                // 두 손가락을 짧게 댔다 뗐다(벌리거나 오므리지 않고) — ESC(사용자 요청). 한 손가락이 먼저 떨어질 때 본다
                if (!_zoomed && _twoAt >= 0 && Clock.ElapsedMilliseconds - _twoAt < TwoTapMs && Math.Abs(Spread(e) - _pinchStart) < 60)
                {
                    _input.Enqueue(g => { g.KeyDown(Win32.VK_ESCAPE); g.KeyUp(Win32.VK_ESCAPE); });
                    _zoomed = true;   // 남은 손가락이 떨어질 때 다시 보지 않게
                }
                _twoAt = -1;
                return true;
            case MotionEventActions.Up:
                bool tap = !_longDone && !_pinched;
                _downAt = -1;
                if (tap) _input.Enqueue(g => g.PointerRelease(x, y));
                else _input.Enqueue(g => g.PointerAbort());
                return true;
            case MotionEventActions.Cancel:
                // 시스템이 손가락을 가져갔다(가장자리 쓸기 · 알림 창 등) — 뗌이 오지 않으니 누르기를 버린다.
                // 예전에는 받지 않아 누른 때가 남아 0.5초 뒤 길게 누르기(물리기)가 저절로 걸렸다
                _downAt = -1;
                _pinched = false;
                _input.Enqueue(g => g.PointerAbort());
                return true;
        }
        return base.OnTouchEvent(e);
    }

    /// <summary>손가락 누른 때를 재는 시계 — UI 스레드와 게임 스레드가 함께 본다.</summary>
    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>안드로이드 키 → 게임 키(Win32 가상 키 번호). 받았으면 참.</summary>
    public bool Key(Keycode code, bool down)
    {
        int vk = code switch
        {
            Keycode.DpadUp => Win32.VK_UP,
            Keycode.DpadDown => Win32.VK_DOWN,
            Keycode.DpadLeft => Win32.VK_LEFT,
            Keycode.DpadRight => Win32.VK_RIGHT,
            Keycode.Enter or Keycode.DpadCenter or Keycode.ButtonA or Keycode.NumpadEnter => Win32.VK_RETURN,
            Keycode.Back or Keycode.Escape or Keycode.ButtonB => Win32.VK_ESCAPE,
            Keycode.Space => Win32.VK_SPACE,
            Keycode.Tab or Keycode.ButtonR1 => Win32.VK_TAB,
            Keycode.ButtonX => 'E',
            Keycode.ButtonY => 'Q',
            Keycode.ButtonStart => 'X',
            Keycode.ButtonL1 => 'H',
            Keycode.ButtonSelect => 'J',
            >= Keycode.A and <= Keycode.Z => 'A' + (code - Keycode.A),
            >= Keycode.F1 and <= Keycode.F10 => Win32.VK_F1 + (code - Keycode.F1),   // 마을 비밀상점 열쇠(키보드)
            Keycode.ShiftLeft or Keycode.ShiftRight => Win32.VK_SHIFT,
            Keycode.CtrlLeft or Keycode.CtrlRight => Win32.VK_CONTROL,
            Keycode.AltLeft or Keycode.AltRight => Win32.VK_MENU,
            _ => 0,
        };
        if (vk == 0) return false;
        if (down) _input.Enqueue(g => g.KeyDown(vk));
        else _input.Enqueue(g => g.KeyUp(vk));
        return true;
    }
}

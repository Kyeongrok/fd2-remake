using Fd2.Data;

namespace Fd2;

/// <summary>
/// 전송 연출(sub_22253) — 전송술 · 전송법장(sub_2218A)은 떠나는 칸과 갈 칸에서 한 번씩, 사건 전송(sub_33F78)은 갈 칸에서만. 한 번은 차례로:
/// <list type="number">
/// <item>발밑에 FDOTHER 6 의 114~124 장을 한 틱씩(사람은 그 위에, sub_22470). 마지막 장은 끝까지 바닥에 남는다.</item>
/// <item>소리(FDOTHER 81 의 0 떠남 · 1 나타남)와 함께 빛기둥이 화면 위에서 발밑까지 — 원작은 기둥 위 끝이 발밑에서 화면 위로 여섯 단계 10ms 씩 자란다(sub_22547), 두 틱 쉼.</item>
/// <item>사람이 머리부터 한 줄씩(24줄, 10ms) 사라지거나 나타난다.</item>
/// <item>기둥이 색 바꿈 표(FDOTHER 3) 0 → 9 로 한 틱씩 옅어진다(sub_22656).</item>
/// </list>
/// 기둥(sub_22046)은 그림이 아니라 바탕 색을 표로 밝힌 것 — 발밑 타원(반지름 11, 가로 1.6배)은 사람 밑에, 앞 반쪽과 몸통은 사람 위에.
/// 원작은 사람을 칸보다 6점 위에 그리지만 여기서는 칸에 맞춰 그리므로 모두 6점 내렸다.
/// </summary>
internal sealed partial class GameWindow
{
    private const int TeleFirst = 114, TeleFrames = 11, TeleRadius = 11, TeleFoot = 21, TeleFrameY = 7;
    private const double TeleTick = 1 / 18.2, TeleMs10 = 0.01, TelePan = 0.25;
    private const double TeleDrop = TeleFrames * TeleTick, TeleFull = TeleDrop + 6 * TeleMs10,
                         TeleSwap = TeleFull + 2 * TeleTick, TeleFade = TeleSwap + T * TeleMs10, TeleEnd = TeleFade + 10 * TeleTick;

    /// <summary>한 번의 연출 — At 칸에서, To 가 있으면 거기 나타나고 없으면 사라진다.</summary>
    private sealed record TeleLeg((int X, int Y) At, bool Appear);

    private Unit? _teleUnit;
    private readonly Queue<TeleLeg> _teleLegs = new();
    private TeleLeg? _teleLeg;
    private double _teleT;
    private bool _teleSounded, _teleGone;
    private Action? _teleAfter;
    private BattleState _teleResume;
    private (int X, int Y)? _teleLook;
    private EffectFrames? _teleArt;
    private byte[][]? _teleTables;
    private double[] _teleAlpha = [];
    private Dictionary<uint, byte>? _palIndex;
    private uint[] _teleSave = [];

    /// <summary>사라진 동안 — 지도 · 체력 막대에 그리지 않는다.</summary>
    private bool TeleHidden(Unit u) => _teleGone && u == _teleUnit;

    /// <summary>who 를 to 로 — both 면 떠나는 연출부터, 아니면 나타나는 연출만. 그림이 없으면 바로 옮긴다.</summary>
    private void PlayTeleport(Unit who, (int X, int Y) to, bool both, Action after)
    {
        if (!LoadTeleArt())
        {
            (who.X, who.Y, who.FromX, who.FromY) = (to.X, to.Y, to.X, to.Y);
            after();
            return;
        }
        _teleLegs.Clear();
        if (both) _teleLegs.Enqueue(new TeleLeg((who.X, who.Y), false));
        _teleLegs.Enqueue(new TeleLeg(to, true));
        (_teleUnit, _teleAfter, _teleResume, _teleGone) = (who, after, _bs, false);
        _teleLook = _lookAt;
        _bs = BattleState.Fx;
        NextTeleLeg();
    }

    private bool LoadTeleArt()
    {
        if (_teleTables != null) return _teleArt != null;
        _teleTables = [];
        _teleArt = FxBank(6);
        try
        {
            var d = Dat.Load(Path.Combine(_dir, "FDOTHER.DAT"), 3);
            _teleTables = Enumerable.Range(0, 10).Select(k => d.AsSpan(BitConverter.ToInt32(d, 6 + 4 * k), 256).ToArray()).ToArray();
        }
        catch (Exception e) when (e is IOException or ArgumentOutOfRangeException) { _teleArt = null; }
        if (_teleArt == null || _teleArt.Count < TeleFirst + TeleFrames) { _teleArt = null; return false; }
        _palIndex = new();
        for (int i = 0; i < 256; i++) _palIndex.TryAdd(_pal[i] & 0xFFFFFF, (byte)i);
        // 표마다 평균으로 얼마나 흰빛에 가까워지나 — 팔레트 색이 아닌 점(고해상도 지도 등)은 그만큼 흰빛을 겹친다
        double Mean(Func<int, uint> c) => Enumerable.Range(0, 256).Average(i => { uint v = c(i); return ((v >> 16 & 255) + (v >> 8 & 255) + (v & 255)) / 3.0; });
        double from = Mean(i => _pal[i]);
        _teleAlpha = _teleTables.Select(t => Math.Clamp((Mean(i => _pal[t[i]]) - from) / (255 - from), 0, 1)).ToArray();
        return true;
    }

    private void NextTeleLeg()
    {
        _teleLeg = _teleLegs.Dequeue();
        (_teleT, _teleSounded) = (-TelePan, false);   // 화면이 그 칸으로 옮겨 간 뒤 조금 쉬고
        _cursor = _teleLeg.At;
        _centerCursor = true;
        _lookAt = _teleLeg.At;   // 적 차례의 사건 전송은 이것으로 따라간다
    }

    /// <returns>전송 연출 중이면 true.</returns>
    private bool TeleTickFx(double dt)
    {
        if (_teleLeg is not { } leg || _teleUnit is not { } who) return false;
        _teleT += dt * SpellRate;
        if (!_teleSounded && _teleT >= TeleDrop) { _teleSounded = true; PlaySfx(81, leg.Appear ? 1 : 0); }
        if (leg.Appear && _teleT >= TeleSwap && (_teleGone || (who.X, who.Y) != leg.At))
        {
            (who.X, who.Y, who.FromX, who.FromY) = (leg.At.X, leg.At.Y, leg.At.X, leg.At.Y);
            _teleGone = false;
        }
        if (!leg.Appear && _teleT >= TeleFade) _teleGone = true;
        if (_teleT < TeleEnd) return true;
        if (_teleLegs.Count > 0) { NextTeleLeg(); return true; }
        (_teleLeg, _teleUnit, _teleGone, _lookAt) = (null, null, false, _teleLook);
        _bs = _teleResume;
        var a = _teleAfter;
        _teleAfter = null;
        a?.Invoke();
        return true;
    }

    private (int X, int Y) TeleScreen(TeleLeg leg) => (_offX + Z(leg.At.X * T - _camX), _offY + Z(leg.At.Y * T - _camY));

    /// <summary>지금 기둥의 표 번호(없으면 -1)와 위 끝(발밑까지의 1/5 단위 — 0 이면 화면 위까지).</summary>
    private (int Table, int Top) TelePillar() =>
        _teleT < TeleDrop ? (-1, 0)
        : _teleT < TeleFull && 5 - (int)((_teleT - TeleDrop) / TeleMs10) is var k and > 0 ? (k, k)
        : (_teleT < TeleFade ? 0 : Math.Min(9, (int)((_teleT - TeleFade) / TeleTick)), 0);

    /// <summary>사람 밑 — 바닥 그림과 기둥 밑 타원. 사람 칸은 한 줄씩 지우려고 떠 둔다.</summary>
    private void DrawTeleUnder()
    {
        if (_teleLeg is not { } leg || _teleArt == null || _teleT < 0) return;
        var (sx, sy) = TeleScreen(leg);
        var (px, w, h) = _teleArt[TeleFirst + Math.Min(TeleFrames - 1, (int)(_teleT / TeleTick))];
        BlitScaled(px, w, h, sx, sy + Z(TeleFrameY), _zoom, 0, 0, _fbW, _fbH);
        if (TelePillar() is (>= 0 and var table, var top)) TeleEllipse(sx, sy, table, top, -TeleRadius);
        int cell = Cell;
        if (_teleSave.Length != cell * cell) _teleSave = new uint[cell * cell];
        for (int y = Math.Max(0, sy); y < Math.Min(_fbH, sy + cell); y++)
            for (int x = Math.Max(0, sx); x < Math.Min(_fbW, sx + cell); x++) _teleSave[(y - sy) * cell + x - sx] = _fb[y * _fbW + x];
    }

    /// <summary>사람 위 — 아직(이미) 없는 줄을 지우고 기둥 앞쪽을 얹는다.</summary>
    private void DrawTeleOver()
    {
        if (_teleLeg is not { } leg || _teleArt == null || _teleT < 0) return;
        var (sx, sy) = TeleScreen(leg);
        if (_teleT >= TeleSwap && _teleT < TeleFade)
        {
            int cell = Cell, cut = Z(Math.Clamp((int)((_teleT - TeleSwap) / TeleMs10), 0, T));
            var (r0, r1) = leg.Appear ? (cut, cell) : (0, cut);
            for (int y = Math.Max(0, sy + r0); y < Math.Min(_fbH, sy + r1); y++)
                for (int x = Math.Max(0, sx); x < Math.Min(_fbW, sx + cell); x++) _fb[y * _fbW + x] = _teleSave[(y - sy) * cell + x - sx];
        }
        if (TelePillar() is not (>= 0 and var table, var top)) return;
        TeleEllipse(sx, sy, table, top, 0);
        int foot = sy + Z(TeleFoot), half = Z((int)(TeleRadius * 1.6)), cx = sx + Cell / 2;
        TeleLight(cx - half, top > 0 ? foot * top / 5 : 0, cx + half, foot, table);
    }

    /// <summary>발밑 타원(sub_219AD) — 가운데에서 dy = from 줄부터 아래 끝까지.</summary>
    private void TeleEllipse(int sx, int sy, int table, int top, int from)
    {
        int cx = sx + Cell / 2, foot = sy + Z(TeleFoot), clip = top > 0 ? foot * top / 5 : 0;
        for (int dy = Math.Max(from, 1 - TeleRadius); dy < TeleRadius; dy++)
        {
            int half = Z((int)(Math.Sqrt(TeleRadius * TeleRadius - dy * dy) * 1.6)), y = foot + Z(dy);
            TeleLight(cx - half, Math.Max(clip, y), cx + half, foot + Z(dy + 1), table);
        }
    }

    /// <summary>네모 안의 색을 표로 바꾼다 — 고해상도 지도면(팔레트 색이 아니다) 평균만큼 흰빛을 겹친다.</summary>
    private void TeleLight(int x0, int y0, int x1, int y1, int table)
    {
        var t = _teleTables![table];
        uint white = (uint)(_teleAlpha[table] * 255) << 24 | 0xFFFFFF;
        (x0, y0, x1, y1) = (Math.Max(0, x0), Math.Max(0, y0), Math.Min(_fbW, x1), Math.Min(_fbH, y1));
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                ref uint c = ref _fb[y * _fbW + x];
                if (!_mapHi && _palIndex!.TryGetValue(c & 0xFFFFFF, out byte i)) c = _pal[t[i]] | 0xFF000000;
                else Over(ref c, white);
            }
    }
}

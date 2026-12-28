using Fd2.Data;

namespace Fd2;

/// <summary>
/// 소환 연출(sub_2D80D, 마법 32 치천사 · 33 풍요정 · 34 파괴신 · 35 사악귀) — 전투 화면에서 쓰는 사람의 몸짓과 소환수를 <b>한 번만</b> 보이고,
/// 빛이 걷히며 지도로 돌아와 대상 모두에게 한꺼번에 효과 그림 · 번쩍임 · 숫자. 전에는 대상마다 전투 화면을 따로 띄웠다.
/// 화면은 전투 컷인 자리(<see cref="DrawCutIn"/>)를 빌리고 그동안 상태도 CutIn 이다. 누르면 다른 마법처럼 빨리 감는다.
/// </summary>
internal sealed partial class GameWindow
{
    /// <summary>한 소환 — 소환수 그림 · 소리 묶음(FDOTHER), 바탕을 물들이는 표(FDOTHER 3 의 몇 번째), 번쩍임 색, 지도로 돌아올 때의 색.</summary>
    private sealed record SummonSpec(int Art, int Sounds, int Shade, uint Flash, uint Veil);

    private static readonly SummonSpec[] SummonSpecs =
    [
        new(65, 91, 19, Vga(43, 50, 60), Vga(63, 63, 63)),
        new(66, 92, 19, Vga(63, 63, 63), Vga(51, 57, 63)),
        new(67, 93, 15, Vga(63, 0, 0), Vga(53, 0, 0)),
        new(68, 94, 15, Vga(43, 50, 60), Vga(53, 58, 9)),
    ];

    /// <summary>파괴신 · 사악귀가 차례로 거는 세 마법의 지도 그림 — 공격 · 방어 · 속도 올리기, 독 · 봉쇄 · 마비.</summary>
    private static readonly int[][] SummonRounds = [[17, 18, 19], [26, 22, 27]];

    private static uint Vga(int r, int g, int b) => 0xFF000000u | (uint)(r * 255 / 63) << 16 | (uint)(g * 255 / 63) << 8 | (uint)(b * 255 / 63);

    private const int SummonSlide = 9, SummonHold = 6, SummonLeave = 8, SummonFlicker = 11, SummonVeil = 41;
    private const double SummonVeilStep = 0.006, SummonFlashStep = 0.03;

    private static bool IsSummon(int spell) => spell is >= 32 and <= 35;

    /// <summary>돌고 있는 소환 — 그림 · 바탕(물들기 앞/뒤) · 구간이 끝나는 때(초)들.</summary>
    private sealed class SummonShow
    {
        public required SummonSpec Spec;
        public required Unit Caster;
        public required Motion Art;
        public Motion? Stand, Gesture;
        public (uint[] Px, int W, int H)? Back, BackShaded, Floor, FloorShaded;
        public bool BakeFirst;   // 33 · 34 는 첫 장을 바탕에 남기고 그 위에 다음 장들을
        public int GestureFrames;
        public double T, HitAt, SlideEnd, GestureEnd, HoldEnd, LeaveEnd, EnterEnd, ArtEnd, FlickerEnd, End;
        public readonly Queue<(double At, Action Do)> Cues = new();
        public required Action After;
        public BattleState Resume;
    }

    private SummonShow? _summon;

    /// <summary>소환 마법을 건다 — 전투 화면 연출 다음 지도에서 대상 모두에게.</summary>
    private void CastSummon(Unit caster, int spell, List<Unit> targets)
    {
        _strikeOnMap = true;
        void OnMap()
        {
            if (spell >= 34) { SummonRound(caster, spell, targets, 0, []); return; }
            foreach (var t in targets) _strikes.Enqueue(new Hit(caster, t, spell));
            // 풍요정은 회복술의 그림(sub_1C4CC(…, 13, …))
            PlaySpellFx(spell == 33 ? 13 : spell, targets.Select(t => (t.X, t.Y)), () => PlayTargetFlash(targets, NextStrike), originalArt: true);
        }
        if (_settings.SkipEnemyFights && _enemyPhase || !StartSummon(caster, spell, OnMap)) OnMap();
    }

    /// <summary>파괴신 · 사악귀의 한 바퀴 — 그림 → 번쩍임 → 사람마다 숫자 · MISS, 세 바퀴를 돌면 대상마다 결과를 하나로 모은다(경험 · 쓰러짐).</summary>
    private void SummonRound(Unit caster, int spell, List<Unit> targets, int round, List<SpellResult> parts)
    {
        var standing = targets.Where(t => t.Hp > 0).ToList();
        if (round == 3 || standing.Count == 0)
        {
            foreach (var t in targets)
            {
                _spellResults.Add(Battle.JoinSummon(spell, t, parts.Where(p => p.Target == t).ToList()));
                if (t.Hp <= 0) _fallen.Add((t, caster));
            }
            NextStrike();   // 남은 치기가 없으니 곧바로 마무리(경험 · 떨굼 · 죽음 연출)
            return;
        }
        PlaySpellFx(SummonRounds[spell - 34][round], standing.Select(t => (t.X, t.Y)), () => PlayTargetFlash(standing, () =>
        {
            foreach (var t in standing)
            {
                var r = _battle.SummonPart(spell, round, t);
                parts.Add(r);
                if (!r.Hit) AddMiss(t);
                else if (r.Amount > 0) AddPop(t, r.Amount, damage: !r.Heal);
            }
            var resume = _bs;
            ShowPops(() => { _bs = resume; SummonRound(caster, spell, targets, round + 1, parts); });
        }), originalArt: true);
    }

    private bool StartSummon(Unit caster, int spell, Action after)
    {
        var spec = SummonSpecs[spell - 32];
        if (Motion.LoadOther(_dir, spec.Art, _pal) is not { Frames.Count: >= 3 } art) return false;
        var (gesture, stand, terrain) = (MotionOf(caster.Icon, 1), StandOf(caster.Icon), _scene.Terrain(caster.X, caster.Y));
        var shade = SummonPalette(spec.Shade);
        var s = new SummonShow
        {
            Spec = spec, Caster = caster, Art = art, Stand = stand, Gesture = gesture, After = after, Resume = _bs, BakeFirst = spell is 33 or 34,
            Back = SummonPicture("BG.DAT", terrain, _pal), BackShaded = SummonPicture("BG.DAT", terrain, shade),
            Floor = SummonPicture("TAI.DAT", terrain, _pal), FloorShaded = SummonPicture("TAI.DAT", terrain, shade),
            // 나눔 컷 앞까지가 몸짓(sub_30E9D)
            GestureFrames = gesture == null ? 0 : gesture.Split > 0 && gesture.Split < gesture.Frames.Count ? gesture.Split : gesture.Frames.Count,
        };
        int n = art.Frames.Count;
        s.SlideEnd = SummonSlide * SlideStep;
        // 맞음 컷에서 주문이 듦 — 바탕이 물들고 번쩍인다. 몸짓에 맞음 컷이 없으면 몸짓 끝에
        int ticks = 0, hit = -1;
        for (int i = 0; i < s.GestureFrames; i++)
        {
            if (hit < 0 && gesture!.Frames[i].Hit != 0) hit = ticks;
            ticks += gesture!.Frames[i].Hold;
        }
        s.HitAt = s.SlideEnd + (hit < 0 ? ticks : hit) * FigTick;
        s.GestureEnd = s.SlideEnd + ticks * FigTick;
        s.HoldEnd = s.GestureEnd + SummonHold * FigTick;
        s.LeaveEnd = s.HoldEnd + SummonLeave * FigTick;
        s.EnterEnd = s.LeaveEnd + SummonSlide * FigTick;
        s.ArtEnd = s.EnterEnd + (n - 1) * 2 * FigTick;
        s.FlickerEnd = s.ArtEnd + (s.BakeFirst ? 0 : SummonFlicker * 2 * FigTick);
        s.End = s.FlickerEnd + SummonVeil * SummonVeilStep;

        double ArtFrame(int f) => s.EnterEnd + (f - 1) * 2 * FigTick;
        s.Cues.Enqueue((s.HitAt, () => PlaySfx(spec.Sounds, 0)));
        if (s.BakeFirst) s.Cues.Enqueue((ArtFrame(spell == 34 ? 2 : 6), () => PlaySfx(spec.Sounds, 1)));
        else
        {
            s.Cues.Enqueue((ArtFrame(1), () => PlaySfx2(spec.Sounds, 2)));
            for (int i = 0; i < SummonFlicker; i += 2) s.Cues.Enqueue((s.ArtEnd + i * 2 * FigTick, () => PlaySfx(spec.Sounds, 1)));
        }
        _strike = new Hit(caster, caster, spell);   // 컷인 위 글 「쓰는 사람 [마법]」
        _summon = s;
        _bs = BattleState.CutIn;
        return true;
    }

    /// <summary>바탕을 어둡게 물들이는 팔레트 — FDOTHER 3 의 n 번째 표(색 256 → 색).</summary>
    private uint[] SummonPalette(int n)
    {
        try
        {
            var e = Dat.Load(Path.Combine(_dir, "FDOTHER.DAT"), 3);
            int at = Dat.U32(e, 6 + 4 * n);
            return [.. Enumerable.Range(0, 256).Select(i => _pal[e[at + i]])];
        }
        catch (Exception e) when (e is IOException or IndexOutOfRangeException or ArgumentOutOfRangeException) { return _pal; }
    }

    private (uint[], int, int)? SummonPicture(string file, int i, uint[] pal)
    {
        try
        {
            var e = Dat.Load(Path.Combine(_dir, file), i);
            if (e.Length <= 8) return null;
            int w = Dat.U16(e, 0), h = Dat.U16(e, 2);
            return w is > 0 and <= Motion.ScreenWidth && h is > 0 and <= Motion.ScreenHeight ? (Rle.Decode(e, 4, w, h, pal), w, h) : null;
        }
        catch (Exception e) when (e is IOException or IndexOutOfRangeException or ArgumentOutOfRangeException) { return null; }
    }

    /// <returns>소환 연출 중이면 true.</returns>
    private bool SummonTick(double dt)
    {
        if (_summon is not { } s) return false;
        s.T += dt * SpellRate;
        while (s.Cues.TryPeek(out var cue) && cue.At <= s.T) s.Cues.Dequeue().Do();
        if (s.T < s.End) return true;
        _summon = null;
        _bs = s.Resume;
        s.After();
        return true;
    }

    /// <summary>빛이 걷히며 지도가 나타나는 끝 구간이면 화면 전체에 그 빛만 — 참이면 전투 화면은 그리지 않는다.</summary>
    private bool DrawSummonVeil()
    {
        if (_summon is not { } s || s.T < s.FlickerEnd) return false;
        double left = 1 - Math.Clamp((int)((s.T - s.FlickerEnd) / SummonVeilStep) / (double)(SummonVeil - 1), 0, 1);
        FillRect(0, 0, _clientW, _clientH, Veil(s.Spec.Veil, left));
        return true;
    }

    private static uint Veil(uint color, double amount) => color & 0xFFFFFF | (uint)(Math.Clamp(amount, 0, 1) * 255) << 24;

    /// <summary>소환 한 장면을 (bx, by) 에 s 배로. 쓰는 사람은 늘 오른쪽 — 왼쪽에 그려진 모션이면 뒤집는다.</summary>
    private void DrawSummonAt(SummonShow m, int s, int bx, int by)
    {
        int bw = Motion.ScreenWidth * s, bh = Motion.ScreenHeight * s;
        var clip = (bx, by, bx + bw, by + bh);
        double t = m.T;
        bool struck = t >= m.HitAt;
        // 색 0 번쩍임 — 바탕 그림 밖(위아래 띠)이 6 틱 동안 켜졌다 꺼졌다
        bool flash = struck && t < m.HitAt + SummonHold * FigTick && (int)((t - m.HitAt) / SummonFlashStep) % 2 == 0;
        FillRect(bx, by, bw, bh, flash ? m.Spec.Flash : 0xFF000000);
        void Picture((uint[] Px, int W, int H)? p, int x, int y)
        {
            if (p is var (px, w, h)) BlitFrame(px, w, h, bx + x * s, by + y * s, s, false, 0, 0, clip);
        }
        void Figure(Motion? motion, int frame, int dx, bool mirror)
        {
            if (motion == null) return;
            var f = motion.Frames[Math.Clamp(frame, 0, motion.Frames.Count - 1)];
            int x = mirror ? Motion.ScreenWidth - f.X - f.Width : f.X;
            BlitFrame(f.Pixels, f.Width, f.Height, bx + (x + dx) * s, by + f.Y * s, s, mirror, 0, 0, clip);
        }
        int slide = Math.Max(0, SummonSlide - 1 - (int)(t / SlideStep));
        Picture(struck ? m.BackShaded : m.Back, 0, 50);
        DrawStrikePanel(m.Caster, 1, bx, by, s);
        Picture(struck ? m.FloorShaded : m.Floor, 164 + slide * 10, 157);

        bool standMirror = m.Stand != null && SideOf(m.Stand) != 1;
        if (t < m.SlideEnd)
        {
            Figure(m.Stand, 0, slide * 10, standMirror);
            FillRect(bx, by, bw, bh, Veil(0, 6 * slide / 63.0));
        }
        else if (t < m.GestureEnd)
        {
            int ticks = (int)((t - m.SlideEnd) / FigTick), f = 0;
            while (f < m.GestureFrames - 1 && ticks >= m.Gesture!.Frames[f].Hold) ticks -= m.Gesture.Frames[f++].Hold;
            Figure(m.Gesture, f, 0, StrikeSide(m.Gesture!, m.Caster.Icon) != 1);
        }
        else if (t < m.LeaveEnd)
            Figure(m.Stand, 0, t < m.HoldEnd ? 0 : 20 * (1 + (int)((t - m.HoldEnd) / FigTick)), standMirror);
        else if (t < m.EnterEnd)
            Figure(m.Art, 0, 30 * Math.Max(0, SummonSlide - 1 - (int)((t - m.LeaveEnd) / FigTick)), false);
        else
        {
            if (m.BakeFirst) Figure(m.Art, 0, 0, false);
            if (t < m.ArtEnd) { Figure(m.Art, 1 + (int)((t - m.EnterEnd) / (2 * FigTick)), 0, false); return; }
            // 마지막 두 장을 번갈아 보이며 빛에 잠긴다(치천사 · 사악귀)
            int i = Math.Min(SummonFlicker - 1, (int)((t - m.ArtEnd) / (2 * FigTick)));
            Figure(m.Art, m.Art.Frames.Count - 2 + (i & 1), 0, false);
            FillRect(bx, by, bw, bh, Veil(m.Spec.Veil, 4 * i / 40.0));
        }
    }
}

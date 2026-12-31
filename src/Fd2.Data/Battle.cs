namespace Fd2.Data;

/// <summary>원작 난수(sub_4EBE3) — 16비트 <c>seed = rol3(seed + 0x9014)</c>. 원작은 기다리는 동안에도 난수를 뽑아 사실상 시간에 따라 바뀌므로 시계로 씨를 준다.</summary>
public sealed class Fd2Random(int seed)
{
    private ushort _seed = (ushort)seed;

    /// <summary>0 ~ 65535.</summary>
    public int Next()
    {
        int v = (ushort)(_seed + 0x9014);
        _seed = (ushort)(v << 3 | v >> 13);
        return _seed;
    }

    /// <summary><c>난수 % n</c> — 원작처럼 나머지로(n 이 0 이하면 0).</summary>
    public int Next(int n) => n <= 0 ? 0 : Next() % n;
}

/// <summary>한 번 치기의 결과 — 맞았나, 필살(방어 반)인가, 피해, 독이 걸렸나(명중 판정 앞에 굴린다).</summary>
public sealed record StrikeResult(bool Hit, bool Critical, int Damage, bool Poisoned);

/// <summary>
/// 알림 한 줄 — Name 은 이름 표(FDTXT 0) 줄 번호(-1 없음)로, 원본 글꼴로 Text 앞에 그린다. Talk 는 보일 대사 묶음(-1 없음).
/// </summary>
public sealed record Notice(string Text, int Name = -1, int Talk = -1, int Event = -1, IReadOnlyList<string>? Say = null, int Face = -1, int SayItem = -1);

/// <summary>
/// 전투 규칙 — 분석-전투(FD2.EXE sub_1A30B · sub_1ECC7 · sub_2F7B6 · sub_1E292 · sub_1A866 · sub_205BE …)를 옮긴 것.
/// 표는 <see cref="GameTables"/>(FD2.EXE), 사람은 <see cref="Unit"/>, 지도는 <see cref="Scene"/>.
/// 화면 · 연출은 게임(GameWindow.Battle.cs)이 맡고, 여기는 수만 셈한다.
/// </summary>
public sealed partial class Battle
{
    public Scene Scene { get; }

    /// <summary>원작 표 — FD2.EXE 가 없으면 null(그때는 <see cref="SetupFallback"/> 의 기본값으로 돈다).</summary>
    public GameTables? Tables { get; }

    public Fd2Random Rng { get; }

    /// <summary>차례 수(`[0x53BEF]`, 전투 시작 때 1).</summary>
    public int Turn;

    /// <summary>돈(`dword_53BF3`) — 이 리메이크는 아직 저장이 없어 전투마다 0 부터.</summary>
    public int Gold;

    /// <summary>
    /// 난이도 — 적(편 0)의 최대 HP · MP · 역량 · 내력을 이 % 로 키운다(모드, 100 이 원작, 사용자 요청). 속도는 명중 · 회피를 바로 움직여
    /// 빗나감만 잦아지므로 그대로 둔다. 컴퓨터 아군 · 우리 편은 안 건드린다. 저장에서 되살린 사람은 저장된 값을 덮으므로 두 번 커지지 않는다.
    /// </summary>
    public int EnemyStatPct { get; set; } = 100;

    /// <summary>연 상자 번호(`dword_53AD5`) — 29장 승리 조건 · 도둑 AI 가 본다.</summary>
    public readonly HashSet<int> OpenedChests = new();

    public Battle(Scene scene, GameTables? tables, int? seed = null)
    {
        Scene = scene;
        Tables = tables;
        Rng = new Fd2Random(seed ?? Environment.TickCount);
    }

    // ── 사람 채우기 ──────────────────────────────────────────────────────────

    /// <summary>
    /// 사람의 전투 칸을 원작 표로 채운다(sub_10C50 · sub_112A5). 동료 꼴(0~67)은 동료 표 + 레벨 × 성장표 최솟값,
    /// 몬스터(68~)는 레벨당 값 × 레벨. 장면 유닛 표에서 나왔으면 장비 · 물건 · 마법 · AI · 떨굼은 그 줄에서,
    /// 우리 편 출전자(줄 없음)는 동료 표의 합류 레벨 · 장비 · 가방 · 처음 마법.
    /// </summary>
    public void Setup(Unit u)
    {
        var t = Tables;
        if (t == null) { SetupFallback(u); return; }
        int f = u.FormId;
        var e = u.Entry;
        u.Bag.Clear();
        Array.Clear(u.Status);
        u.Acted = false;
        if (f < GameTables.Forms)
        {
            var h = t.Heroes[f];
            if (e == null) u.Level = Math.Max(1, h.Level);
            var st = t.HeroStats(f, u.Level);
            (u.MaxHp, u.MaxMp, u.BaseAtk, u.BaseDef, u.Speed) = st;
            (u.Race, u.Class, u.Move) = (h.Race, h.Class, h.Move);
            if (e == null)
            {
                if (h.Weapon != 255) u.Bag.Add((h.Weapon, true));
                if (h.Armor != 255) u.Bag.Add((h.Armor, true));
                foreach (int b in h.Bag.Where(b => b != 255)) u.Bag.Add((b, false));
                u.Spells = h.Spells;
            }
        }
        else if (f - GameTables.MonsterBase < t.Monsters.Count)
        {
            var m = t.Monsters[f - GameTables.MonsterBase];
            if (e != null && t.Rules.EnemyLevel is { } rule) u.Level = Math.Max(1, e.Level + rule.Bonus(e.Level, Scene.Index, PartySlots()));
            int l = u.Level;
            (u.MaxHp, u.MaxMp, u.BaseAtk, u.BaseDef, u.Speed) = (m.Hp * l, m.Mp * l, m.Str * l, m.Def * l, m.Spd * l);
            (u.Race, u.Class, u.Move) = (m.Race, m.Class, m.Move);
        }
        if (e != null)
        {
            if (e.Weapon != 255) u.Bag.Add((e.Weapon, true));
            if (e.Armor != 255) u.Bag.Add((e.Armor, true));
            foreach (int i in e.Items) if (u.Bag.Count < 8) u.Bag.Add((i, false));
            u.Spells = e.Spells;
            (u.AiByte, u.AiX, u.AiY, u.Chest) = (e.AiByte, e.AiX, e.AiY, e.Chest);
            (u.DropKind, u.DropValue) = (e.DropKind, e.DropValue);
        }
        u.Bag.RemoveAll(b => b.Item >= t.Items.Count);
        if (u.Team == 0 && EnemyStatPct != 100)
        {
            int Up(int v) => (int)Math.Min(30000, (long)v * EnemyStatPct / 100);
            (u.MaxHp, u.MaxMp, u.BaseAtk, u.BaseDef) = (Up(u.MaxHp), Up(u.MaxMp), Up(u.BaseAtk), Up(u.BaseDef));
        }
        u.Exp = u.Team == 2 ? 0 : 255;
        u.Hp = u.MaxHp;
        u.Mp = u.MaxMp;
        Recompute(u);
    }

    /// <summary>
    /// 우리 편 자리(배열 0 ~ P−1, P = 장면 정보 [1])의 (역량, 내력, 속도, 최대 HP) — 적 레벨 올리기(<see cref="EnemyLevelRule"/>)가 본다.
    /// 원작은 쓰러진 사람의 칸도 그대로 읽는다. 빈 자리는 0.
    /// </summary>
    private List<(int Str, int Def, int Spd, int MaxHp)> PartySlots()
    {
        int p = Scene.Info.Length > 1 ? Scene.Info[1] : 0;
        var list = new List<(int, int, int, int)>(p);
        for (int i = 0; i < p; i++)
        {
            var u = Scene.Units.Find(x => x.Slot == i) ?? Scene.Hidden.Find(x => x.Slot == i);
            list.Add(u == null ? (0, 0, 0, 0) : (u.BaseAtk, u.BaseDef, u.Speed, u.MaxHp));
        }
        return list;
    }

    /// <summary>
    /// FD2.EXE 가 없을 때(안드로이드에서 예전에 가져온 폴더 같은)만 쓰는 기본값 — 원작 규칙이 아니다.
    /// 몬스터 · 동료 모두 레벨에 비례한 흔한 값, 단검 하나.
    /// </summary>
    private static void SetupFallback(Unit u)
    {
        int l = Math.Max(1, u.Level);
        u.Bag.Clear();
        Array.Clear(u.Status);
        (u.MaxHp, u.MaxMp, u.BaseAtk, u.BaseDef, u.Speed, u.Move) = (30 + 8 * l, 0, 8 + 6 * l, 3 + 4 * l, 2 * l, 4);
        u.Hp = u.MaxHp;
        u.Atk = u.BaseAtk + 10;
        u.Def = u.BaseDef;
        u.Hit = u.Speed + 95;
        u.Evade = u.Speed;
        u.RangeMin = u.RangeMax = 1;
        u.Class = 1;
        u.Exp = u.Team == 2 ? 0 : 255;
        u.Acted = false;
    }

    /// <summary>
    /// 셈한 능력(sub_1B750) — 공격 = 역량 + 장비 공격(공격↑ 이면 ×1.15), 방어 = 내력 + 장비 방어(방어↑ 면 ×1.15),
    /// 명중 = 속도 + 장비 명중, 회피 = 속도 + 장비 회피(속도↑ 면 둘 다 +15). 사거리는 무기에서.
    /// </summary>
    public void Recompute(Unit u)
    {
        if (Tables == null) return;
        int atk = u.BaseAtk, def = u.BaseDef, hit = u.Speed, eva = u.Speed;
        foreach (var (id, on) in u.Bag)
        {
            if (!on) continue;
            var it = Tables.Items[id];
            atk += it.Atk;
            def += it.Def;
            hit += it.Hit;
            eva += it.Evade;
        }
        if (u.Status[0] > 0) atk = BuffValue(u, atk, defense: false);   // dbl_5018D × 1.15 — 고친 EXE 는 그 코드로(Battle.Code.cs)
        if (u.Status[1] > 0) def = BuffValue(u, def, defense: true);
        if (u.Status[2] > 0) { int s = SpeedBuff(u); hit += s; eva += s; }
        (u.Atk, u.Def, u.Hit, u.Evade) = (atk, def, hit, eva);
        var w = Weapon(u);
        (u.RangeMin, u.RangeMax) = w == null ? (0, 0) : (w.RangeMin, w.RangeMax);
    }

    /// <summary>무기 — 가방에서 장비 중인 첫 번호 &lt; 128(sub_1B83D(u, 0)). 없으면 null(공격 · 반격을 못 한다).</summary>
    public ItemInfo? Weapon(Unit u)
    {
        if (Tables == null) return u.RangeMax > 0 ? FallbackDagger : null;
        foreach (var (id, on) in u.Bag) if (on && id < 128) return Tables.Items[id];
        return null;
    }

    private static readonly ItemInfo FallbackDagger = new(1, 10, 95, 0, 0, 0, 0, 1, 1, 0, 0, 0, 0, 0, 50);

    public ClassInfo? ClassOf(Unit u) => Tables != null && u.Class >= 0 && u.Class < Tables.Classes.Count ? Tables.Classes[u.Class] : null;

    /// <summary>
    /// 나는 유닛(sub_1F183) — 꼴 28(다커스)이 아니고, 직업 19(용기사)이거나 종족 4 · 5. 이동비 표 19 를 쓰고, 지형 공 · 방 보정을 안 받고,
    /// 땅 마법(10~12)이 안 든다. 종족 4 · 5 의 이름(용인 · 마족)은 글 표에서 읽은 것.
    /// </summary>
    public static bool IsFlyer(Unit u) => u.FormId != 28 && (u.Class == 19 || u.Race is 4 or 5);

    /// <summary>이동비 줄 — 나는 유닛은 19, 꼴 28(다커스)은 16, 그 밖은 직업 줄(sub_18890 · sub_14B78).</summary>
    public int[] MoveCosts(Unit u)
    {
        if (Tables == null) return Scene.DefaultMoveCost;
        int row = IsFlyer(u) ? 19 : u.FormId == 28 ? 16 : u.Class;
        return row >= 0 && row < Tables.Classes.Count ? Tables.Classes[row].MoveCost : Scene.DefaultMoveCost;
    }

    /// <summary>
    /// 전송으로 갈 수 있는 칸인가(sub_115B6 갈래 6) — 아무도 없고, 옮겨지는 사람의 이동비 줄에서 그 땅이 20(못 감)이 아니면 된다.
    /// 나는 유닛은 비행 줄(19)이라 물 · 막힌 땅에도 내린다. 꼴 28(다커스)은 걸을 때(16)와 달리 1 줄을 본다(w-226).
    /// </summary>
    public bool CanWarpTo(Unit who, int x, int y)
    {
        var costs = who.FormId == 28 && Tables is { Classes.Count: > 1 } t ? t.Classes[1].MoveCost : MoveCosts(who);
        int cost = Scene.MoveCost(x, y, costs);
        return cost >= 0 && cost != 20 && Scene.UnitAt(x, y) == null;
    }

    /// <summary>이동 범위 — 직업 이동비 · 상대 편 곁 멈춤(ZOC) · 같은 편 지나가기(분석-전투 3절).</summary>
    public Dictionary<(int X, int Y), (int X, int Y)> Reach(Unit u) => Scene.Reach(u, MoveCosts(u), zoc: true);

    public static int Dist(Unit a, Unit b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);

    /// <summary>
    /// 사거리 꼴(sub_14818) — 최대 &lt; 16 이면 걸음 수(마름모) 최소 ~ 최대, 16 이상이면 같은 줄 · 같은 칸줄의 (최대 − 16) 칸 십자.
    /// </summary>
    public static bool InArea(int dx, int dy, int max, int min)
    {
        int d = Math.Abs(dx) + Math.Abs(dy);
        if (max < 16) return d >= min && d <= max;
        return (dx == 0 || dy == 0) && d >= min && d <= max - 16;
    }

    /// <summary>a 가 from 칸에서 d 를 무기로 칠 수 있나.</summary>
    public bool CanStrike(Unit a, (int X, int Y) from, Unit d) =>
        Weapon(a) != null && InArea(d.X - from.X, d.Y - from.Y, a.RangeMax, a.RangeMin);

    /// <summary>
    /// 되받아치기(sub_1F0DC) — 맞은 쪽 d 가 살았고, 마비가 아니고, 바로 옆(거리 1)이고, 무기의 최소 사거리가 1 이면 한 번(그 안에서 두 번 치기 판정).
    /// </summary>
    public bool CanCounter(Unit d, Unit a) =>
        d.Hp > 0 && a.Hp > 0 && !d.Paralyzed && Dist(d, a) == 1 && Weapon(d) is { RangeMin: 1 };

    /// <summary>
    /// 칠 횟수 — 1, 난수 % 100 &lt; 3 이면 2, 무기 특수 3 이면 하나 더(전투 화면 sub_2F7B6 식 — 겹치면 3번). 상대가 쓰러지면 그 자리에서 멈춘다.
    /// </summary>
    public int StrikeCount(Unit a)
    {
        int n = Rng.Next(100) < 3 ? 2 : 1;
        if (Weapon(a) is { } w && w.Special < Rules.ExtraStrikes.Count) n += Rules.ExtraStrikes[w.Special];   // 원본 특수 3 → 1(곡우 · 파워 특수 5 → 2)
        return n;
    }

    /// <summary>지형 종류(0~5) 의 공격 · 방어 %. 표 밖이면 0.</summary>
    private (int Atk, int Def) TerrainPercent(Unit u) => TerrainPercent(u.X, u.Y);

    /// <summary>칸 (x, y) 지형의 공격 · 방어 % — 왼쪽 아래 칸 정보 창도 쓴다.</summary>
    public (int Atk, int Def) TerrainPercent(int x, int y)
    {
        if (Tables == null) return (0, 0);
        int g = Scene.Ground(x, y);
        return g >= 0 && g < 6 ? (Tables.TerrainAttack[g], Tables.TerrainDefense[g]) : (0, 0);
    }

    /// <summary>
    /// 한 번 치기(sub_1ECC7 · sub_2F7B6) — d 의 HP 를 깎는다.
    /// <code>
    /// 공 = a 공격(+72) + 공 × a 칸 지형 공격 % / 100 (나는 유닛 빼고), 방 = d 방어(+74) + 방 × d 칸 지형 방어 %
    /// 무기 특수 2: 난수 % 100 &lt; 확률 이면 d 독 = 난수 % 4 + 2   ← 명중 판정 앞(빗나가도 걸림)
    /// 난수 % 100 &lt; a 명중 − d 회피 이면 맞음:
    ///     난수 % 100 &lt; 직업 필살(+ 무기 특수 4 값) 이면 방 /= 2
    ///     피해 = 9 × (공 − 방) / 10 (0 아래면 0), 피해 += 난수 % (피해 / 9)
    /// </code>
    /// 최소 피해 같은 것은 없다 — 방어가 높으면 0.
    /// </summary>
    public StrikeResult Strike(Unit a, Unit d)
    {
        int atk = a.Atk, def = d.Def;
        if (!IsFlyer(a)) atk += atk * TerrainPercent(a).Atk / 100;
        if (!IsFlyer(d)) def += def * TerrainPercent(d).Def / 100;
        var w = Weapon(a);
        if (StrikeByCode(a, d, atk, def, w) is { } coded) return coded;   // 치기 코드를 고친 EXE(곡우 · 파워 …) — Battle.Code.cs
        int crit = ClassOf(a)?.Crit ?? 0;
        if (w is { Special: 4 }) crit += w.SpecialValue;
        bool poisoned = false;
        if (w is { Special: 2 } && Rng.Next(100) < w.SpecialValue)
        {
            d.Status[3] = Rng.Next(4) + 2;
            poisoned = true;
        }
        if (Rng.Next(100) >= a.Hit - d.Evade) return new StrikeResult(false, false, 0, poisoned);
        bool critical = Rng.Next(100) < crit;
        if (critical) def /= 2;
        int dmg = 9 * (atk - def) / 10;
        if (dmg < 0) dmg = 0;
        if (dmg / 9 > 0) dmg += Rng.Next(dmg / 9);
        d.Hp = Math.Max(0, d.Hp - dmg);
        return new StrikeResult(true, critical, dmg, poisoned);
    }

    // ── 경험치 · 레벨업 ──────────────────────────────────────────────────────

    /// <summary>나눔 레벨 — 내 레벨 + (전직 직업 9~24 이거나 이름 28(다커스)이면 EXE 의 덧값 — 원본 30, 곡우 · 파워 50). 원작은 바이트 덧셈이다.</summary>
    public int ExpLevel(Unit u) => u.Level + (u.Class is >= 9 and <= 24 || u.NameId == 28 ? Rules.AttackExpPromoted : 0) & 0xFF;

    /// <summary>EXE 의 코드 숫자 규칙 — EXE 가 없으면 원본 값.</summary>
    public ExeRules Rules => Tables?.Rules ?? ExeRules.Original;

    /// <summary>레벨업에 드는 경험 — EXE 의 값(원본 100, 곡우 60).</summary>
    public int LevelUpExp => Rules.LevelUpExp;

    /// <summary>
    /// 한 번 쳐서 얻는 경험(sub_1ECC7 끝) — 우리 편(편 2)이 몬스터 표 캐릭터(68~)를 칠 때만.
    /// <c>E = 대상 Lv × 몬스터 경험 / 나눔 레벨</c>, 대상이 살았으면 <c>E × 피해 / 대상 최대 HP</c>. 원작은 대입이라 마지막 한 대 몫만 남는다.
    /// </summary>
    public int AttackExp(Unit a, Unit d, int damage)
    {
        if (Tables == null || a.Team != 2 || d.FormId < GameTables.MonsterBase || d.FormId - GameTables.MonsterBase >= Tables.Monsters.Count) return 0;
        int e = d.Level * Tables.Monsters[d.FormId - GameTables.MonsterBase].Exp / Math.Max(1, ExpLevel(a));
        if (d.Hp > 0) e = damage * e / Math.Max(1, d.MaxHp);
        return e;
    }

    /// <summary>고를 수 있는 레벨 제한(모드, 버그 리포트 #32).</summary>
    public static readonly int[] LevelCaps = [40, 45, 50, 999, OriginalCap];

    /// <summary>레벨 제한 「원래대로」 — 그 버전 EXE 의 값(<see cref="ExeRules.MaxLevelGainKyle"/> 들)을 쓴다.</summary>
    public const int OriginalCap = 0;

    /// <summary>
    /// 최대 레벨 — 게임이 설정 「레벨 제한」(기본 원래대로)을 넣고 모두 같은 값이다. 안 넣으면 999(w-123).
    /// 「원래대로」면 EXE 값 — 원본은 40(카일 · 워터 99), 곡우는 제한 없음.
    /// 이미 넘은 사람은 깎지 않고 경험만 안 받는다. 256 이상은 세이브 +40 · +41 에(<see cref="HeroRecord.Level"/>).
    /// </summary>
    public static int LevelCap { get; set; } = 999;
    public int MaxLevel(Unit u) => LevelCap != OriginalCap ? LevelCap : Endless(IsKyle(u) ? Rules.MaxLevelGainKyle : Rules.MaxLevelGainOther);

    /// <summary>이 레벨이 되면 남은 경험을 버린다 — 원작은 제한과 따로 둔다(원본 30, 카일 · 워터 99 · 곡우는 카일 · 워터만 110).</summary>
    private int ResetLevel(Unit u) => LevelCap != OriginalCap ? LevelCap : Endless(IsKyle(u) ? Rules.MaxLevelResetKyle : Rules.MaxLevelResetOther);

    private static bool IsKyle(Unit u) => u.FormId is 30 or 31;
    private static int Endless(int level) => level < 0 ? int.MaxValue : level;

    /// <summary>
    /// 최대 HP · MP 상한 — 리메이크는 99999(사용자 요청, 버그 리포트 #13. 원작 칸은 +64~+71 의 16비트라 65535 가 끝이다).
    /// 65536 이상은 세이브 칸의 원작이 안 쓰는 +42~+45 에 윗자리를 두고 +46 에 표식(<see cref="HeroRecord"/>).
    /// </summary>
    public const int StatCap = 99999;

    /// <summary>최대 HP 를 올리고 HP 도 그만큼(<paramref name="alsoNow"/> false 면 HP 는 그대로 — 쓰러진 사람) — 상한 <see cref="StatCap"/>.</summary>
    public static void RaiseMaxHp(Unit u, int v, bool alsoNow = true)
    {
        int before = u.MaxHp;
        u.MaxHp = Math.Clamp(u.MaxHp + v, 0, Math.Max(StatCap, before));
        if (alsoNow) u.Hp = Math.Min(u.MaxHp, u.Hp + (u.MaxHp - before));
    }

    /// <summary>최대 MP 를 올리고 MP 도 그만큼 — 상한 <see cref="StatCap"/>.</summary>
    public static void RaiseMaxMp(Unit u, int v)
    {
        int before = u.MaxMp;
        u.MaxMp = Math.Clamp(u.MaxMp + v, 0, Math.Max(StatCap, before));
        u.Mp = Math.Min(u.MaxMp, u.Mp + (u.MaxMp - before));
    }

    /// <summary>
    /// 경험 e 를 받는다(sub_1E292) — 합이 <see cref="LevelUpExp"/>(원본 100) 넘는 동안 레벨 +1 · 성장 · 그만큼 빼기(최대 레벨에 닿으면 합 0).
    /// 쓰러졌거나 이미 최대 레벨이거나 e 가 0 이면 받지 않는다. 오른 것을 알림으로.
    /// </summary>
    public List<Notice> GainExp(Unit u, int e)
    {
        var notes = new List<Notice>();
        if (Tables == null || e <= 0 || u.Hp <= 0 || u.Team != 2 || u.Level >= MaxLevel(u)) return notes;
        int sum = u.Exp + e, need = Math.Max(1, LevelUpExp);
        while (sum >= need)
        {
            u.Level++;
            notes.Add(new Notice($" 등급상승! Lv {u.Level}", NameLine(u)));
            notes.AddRange(LevelUp(u));
            sum -= need;
            if (u.Level >= MaxLevel(u) || u.Level == ResetLevel(u)) { sum = 0; break; }
        }
        u.Exp = sum;
        return notes;
    }

    /// <summary>
    /// 레벨이 하나 오를 때(sub_1E529) — 역량 · 내력 · 속도 · 최대 HP · 최대 MP 에 각각 <c>최소 + 난수 % (최대 − 최소)</c>
    /// (최대 = 최소면 그 값). 지금 HP · MP 는 안 오른다. 성장표 [10] 의 배움 표에 새 레벨이 있으면 그 마법을 배운다.
    /// </summary>
    private List<Notice> LevelUp(Unit u)
    {
        var notes = new List<Notice>();
        if (Tables == null || u.FormId >= GameTables.Forms) return notes;
        var g = Tables.Growths[u.FormId];
        var (a, d, s, hp, mp) = Grow(u);
        // 원작처럼 얼굴 있는 대화 창에 한 줄씩(글 490~494 「역량 n 점 상승」) — 0 인 것은 뺀다
        var parts = new List<string>();
        if (a > 0) parts.Add($"역량 {a}점 상승");
        if (d > 0) parts.Add($"내력 {d}점 상승");
        if (s > 0) parts.Add($"속도 {s}점 상승");
        if (hp > 0) parts.Add($"MHP {hp}점 상승");
        if (mp > 0) parts.Add($"MMP {mp}점 상승");
        if (parts.Count > 0) notes.Add(new Notice("", Say: parts, Face: u.Icon));
        if (g.SpellList < Tables.SpellLearn.Count)
            foreach (var (level, spell) in Tables.SpellLearn[g.SpellList])
                if (level == u.Level && spell < 40)
                {
                    u.Spells |= 1UL << spell;
                    notes.Add(new Notice($" {SpellNames.Of(spell)} 습득", NameLine(u)));
                }
        Recompute(u);
        return notes;
    }

    /// <summary>
    /// 지금 꼴의 성장표로 한 번 오른다(sub_1E529 다섯 번) — 역량 · 내력 · 속도 · 최대 HP · 최대 MP 에 <c>최소 + 난수 % (최대 − 최소)</c>.
    /// 레벨업과 교회 전직(sub_2AC7D, 새 꼴 표)이 쓴다. 오른 값.
    /// </summary>
    public (int Str, int Def, int Spd, int Hp, int Mp) Grow(Unit u)
    {
        if (Tables == null || u.FormId >= GameTables.Forms) return default;
        var g = Tables.Growths[u.FormId];
        int Roll(int min, int max) => max > min ? min + Rng.Next(max - min) : min;
        int a = Roll(g.StrMin, g.StrMax), d = Roll(g.DefMin, g.DefMax), s = Roll(g.SpdMin, g.SpdMax);
        int hp = Roll(g.HpMin, g.HpMax), mp = Roll(g.MpMin, g.MpMax);
        u.BaseAtk += a;
        u.BaseDef += d;
        u.Speed += s;
        u.MaxHp = Math.Min(u.MaxHp + hp, Math.Max(StatCap, u.MaxHp));
        u.MaxMp = Math.Min(u.MaxMp + mp, Math.Max(StatCap, u.MaxMp));
        return (a, d, s, hp, mp);
    }

    // ── 쉬기 · 상태 ─────────────────────────────────────────────────────────

    /// <summary>쉬기(sub_13FD4) — HP 가 덜 찼고 독 · 마비가 아니면 최대 HP 의 1/5 를 채운다. 채운 양.</summary>
    public int Rest(Unit u)
    {
        if (u.Hp <= 0 || u.Hp >= u.MaxHp || u.Poisoned || u.Paralyzed) return 0;
        int before = u.Hp;
        u.Hp = Math.Min(u.MaxHp, u.Hp + u.MaxHp / 5);
        return u.Hp - before;
    }

    /// <summary>상태 이름 — 풀릴 때 글 481 + 칸.</summary>
    public static readonly string[] StatusNames = ["공격력 증가", "방어력 증가", "속도 증가", "독", "마비", "봉쇄"];

    /// <summary>
    /// 그 편 차례가 시작될 때(sub_1A866) — 독이면 최대 HP / 10 을 깎고(0 까지, 쓰러질 수 있다), 상태 여섯 칸을 1 씩 줄여
    /// 0 이 되면 풀림 글 · 능력 다시 셈. died 에 이번에 쓰러진 사람.
    /// </summary>
    public List<Notice> StatusTick(int team, List<Unit> died)
    {
        var notes = new List<Notice>();
        var mine = Scene.Units.Where(u => u.Team == team && u.MaxHp > 0 && u.Hp > 0).ToList();
        foreach (var u in mine.Where(u => u.Poisoned))
        {
            int n = Math.Min(u.Hp, u.MaxHp / 10);
            u.Hp -= n;
            notes.Add(new Notice($" 독성발작, HP {n} 감소", NameLine(u)));
            if (u.Hp <= 0) died.Add(u);
        }
        foreach (var u in mine.Where(u => u.Hp > 0))
        {
            bool changed = false;
            for (int k = 0; k < 6; k++)
                if (u.Status[k] > 0 && --u.Status[k] == 0)
                {
                    notes.Add(new Notice($" {StatusNames[k]} 풀림", NameLine(u)));
                    changed = true;
                }
            if (changed) Recompute(u);
        }
        return notes;
    }

    // ── 쓰러짐 · 떨굼 ────────────────────────────────────────────────────────

    /// <summary>
    /// 이번에 쓰러진 사람들의 떨굼(sub_1B6B7 → sub_1AA1D) — 0 물건 · 1 돈은 죽인 사람이 우리 편(편 2)일 때만 받고,
    /// 그렇지 않으면 그 자리에서 나머지 처리를 통째로 멈춘다(원작 그대로). 3 은 대사 묶음. 2(사건 함수)는 원작 코드라 옮기지 못했다.
    /// 짐이 가득이면 — shared(공통 가방)면 가방에 자리가 있는 우리 편(가장 빈 사람, 같으면 앞 배열)에게 가고,
    /// 그래도 없으면 full 에 담아 돌려준다(원작처럼 버릴 물건을 고르게 — <see cref="SwapDrop"/>). full 이 없으면 받지 못한 것으로 둔다.
    /// </summary>
    public List<Notice> Drops(IEnumerable<Unit> died, Unit? killer, List<(Unit Who, int Item)>? full = null, bool shared = false)
    {
        var notes = new List<Notice>();
        foreach (var u in died)
        {
            int kind = u.DropKind, value = u.DropValue;
            if (kind == 255) continue;
            if (kind is 0 or 1 && killer?.Team != 2) break;
            u.DropKind = 255;
            switch (kind)
            {
                case 0 when killer!.Bag.Count < 8:
                    killer.Bag.Add((value, false));
                    notes.Add(new Notice(" 획득", 181 + value));
                    break;
                case 0 when shared && Scene.Units.Where(o => o.Team == 2 && o.Hp > 0 && o.Bag.Count < 8)
                                                 .OrderBy(o => o.Bag.Count).ThenBy(o => o.Slot).FirstOrDefault() is { } taker:
                    taker.Bag.Add((value, false));
                    notes.Add(new Notice(" 획득(공통 가방 — 가방이 빈 동료에게)", 181 + value));
                    break;
                case 0 when full != null:
                    full.Add((killer!, value));
                    break;
                case 0:
                    notes.Add(new Notice(" — 짐이 가득해 받지 못함", 181 + value));
                    break;
                case 1:
                    Gold += value;
                    notes.Add(new Notice($"돈 {value} 획득"));
                    break;
                case 2:
                    notes.Add(new Notice("", -1, -1, value));   // 사건 함수 — GameWindow 가 대본으로 건다
                    break;
                case 3:
                    notes.Add(new Notice("", -1, value));
                    break;
            }
        }
        return notes;
    }

    // ── 상자(sub_190AC) ─────────────────────────────────────────────────────

    /// <summary>
    /// 그 사람이 선 칸의 안 연 상자 — 타일 속성 &amp; 0x20 보석상자(글 421 「열까요?」) · 0x40 숨은 보물(글 428 「꺼냅니까?」),
    /// 상자 번호 = 칸 표시(0 도 쓴다). 원작은 쉬기를 고르면 묻는다. 없으면 null.
    /// </summary>
    public (int Index, bool Hidden)? ChestAt(Unit u)
    {
        int flags = Scene.TileFlags(u.X, u.Y) & 0x60;
        if (flags == 0) return null;
        int k = Scene.Mark(u.X, u.Y);
        if (OpenedChests.Contains(k) || k >= Scene.Chests.Count) return null;
        return (k, flags == 0x40);
    }

    /// <summary>
    /// 상자를 연다 — 종류 0 물건(가방이 차면 못 꺼내고 닫힌 채로 둔다, 원작은 바꾸기를 묻는다), 1 돈(0 이면 빈 상자), 2 이상 사건(그 사건 번호를 돌려준다 — 열림 깃발은 사건이 켠다).
    /// 연 상자는 표시하고 보석상자 그림을 연 그림으로 바꾼다.
    /// </summary>
    public (List<Notice> Notes, int Event) OpenChest(Unit u, int k)
    {
        var notes = new List<Notice>();
        var (kind, value) = Scene.Chests[k];
        switch (kind)
        {
            case 0 when u.Bag.Count >= 8:
                notes.Add(new Notice(" — 짐이 가득해 꺼내지 못함", 181 + value));
                return (notes, -1);
            case 0:
                u.Bag.Add((value, false));
                notes.Add(new Notice(" 획득", 181 + value));
                break;
            case 1 when value == 0:
                notes.Add(new Notice("빈 상자"));
                break;
            case 1:
                Gold += value;
                notes.Add(new Notice($"돈 {value} 획득"));
                break;
            default:
                // 사건 상자는 열림 깃발을 켜지 않고 사건만 건다 — 원작 sub_190AC 는 사건을 부를 뿐(0x19511)이고 깃발은 사건이 켠다.
                // 26장 꼭대기 다섯 상자(사건 58)는 가방이 차면 「가득」만 말하고 다섯 다 닫힌 채로 둔다(버그 리포트 #6)
                return (notes, value);
        }
        OpenedChests.Add(k);
        Scene.ShowOpenedChests(OpenedChests);
        return (notes, -1);
    }

    /// <summary>
    /// 가방이 차서 바꾼다(sub_190AC 의 「도구충분, 교환합니까?」) — 가방 칸의 물건을 상자에 넣고 상자 물건을 가방에. 상자는 닫힌 채로 남는다.
    /// </summary>
    public List<Notice> SwapChest(Unit u, int k, int slot)
    {
        var notes = new List<Notice>();
        if (slot < 0 || slot >= u.Bag.Count || k >= Scene.Chests.Count || Scene.Chests[k].Kind != 0) return notes;
        int give = u.Bag[slot].Item, take = Scene.Chests[k].Value;
        u.Bag[slot] = (take, false);
        Scene.SetChest(k, 0, give);
        Recompute(u);
        notes.Add(new Notice(" 획득", 181 + take));
        notes.Add(new Notice(" 을(를) 상자에 넣음", 181 + give));
        return notes;
    }

    /// <summary>떨군 물건을 가방이 차서 바꾼다 — 고른 가방 칸의 물건은 버리고 떨군 물건을 그 칸에.</summary>
    public List<Notice> SwapDrop(Unit u, int item, int slot)
    {
        var notes = new List<Notice>();
        if (slot < 0 || slot >= u.Bag.Count) return notes;
        int give = u.Bag[slot].Item;
        u.Bag[slot] = (item, false);
        Recompute(u);
        notes.Add(new Notice(" 획득", 181 + item));
        notes.Add(new Notice(" 을(를) 버림", 181 + give));
        return notes;
    }

    /// <summary>이름 표(FDTXT 0) 의 그 사람 이름 줄 — 캐릭터 번호 + 1.</summary>
    public static int NameLine(Unit u) => u.NameId + 1;

    // ── 이기고 짐 ────────────────────────────────────────────────────────────

    /// <summary>
    /// 이기고 짐(`[0x53ECC]`: 0 계속 · 1 짐 · 2 이김). 기본 sub_205BE: 살아 있는 편 0 이 없으면 이김, 배열 0 번(사울)이 쓰러지면 짐.
    /// 판마다 함수 표 0x51B19[판](30칸)이 지킬 사람 · 이길 표적을 더한다 — 번호는 전투 배열 번호(<see cref="Unit.Slot"/>).
    /// </summary>
    public int Judge()
    {
        bool Dead(int slot) => Scene.Units.Any(u => u.Slot == slot && u.MaxHp > 0 && u.Hp <= 0) || Scene.Hidden.Any(u => u.Slot == slot);
        bool AllDead(int from, int to) => Enumerable.Range(from, to - from + 1).All(Dead);
        bool AnyDead(params int[] slots) => slots.Any(Dead);
        int Base()
        {
            int r = Scene.Units.Any(u => u.Team == 0 && u.MaxHp > 0 && u.Hp > 0) ? 0 : 2;
            return Dead(0) ? 1 : r;
        }
        int r;
        switch (Scene.Index)
        {
            case 1: r = Base(); if (AllDead(5, 10)) r = 1; break;                                   // 마을 사람 여섯
            case 9: r = Base(); if (AnyDead(50, 51)) r = 1; break;                                   // 소피아 · 카나은 3세
            case 11: r = Base(); if (Dead(14)) r = 1; break;                                         // 미아스튜터
            case 12: r = Base(); if (AllDead(15, 26) || Turn > 5 && Dead(59)) r = 1; break;          // 요정 열둘
            case 14: r = Base(); if (Dead(64)) r = 1; break;                                         // 사이클린
            case 15: r = Base(); if (Dead(65)) r = 1; break;                                         // 미티
            case 16: r = Base(); if (!Scene.Units.Any(u => u.Team == 2 && u.NameId == 18) && Dead(52)) r = 1; break;
            case 17: r = Dead(52) ? 2 : 0; if (AnyDead(0, 16, 17)) r = 1; break;                     // 암흑기사를 쓰러뜨리면 이김
            case 18: r = Base(); if (Turn > 6 && Dead(64)) r = 1; break;                             // 파나로시아
            case 19:
                r = Base();
                if (AllDead(36, 51) && AllDead(61, 82)) r = 2;                                       // 늪 괴물 빼고 다
                if (AllDead(53, 60) || AnyDead(0, 52)) r = 1;
                break;
            case 20: r = Base(); if (AnyDead(16, 17)) r = 1; break;                                  // 롤렌 · 히올프
            case 21 or 26 or 27: r = Base(); if (Dead(1)) r = 1; break;
            case 22: r = Dead(18) ? 2 : 0; if (AnyDead(0, 1, 16, 17)) r = 1; break;                  // 기갑대장
            case 24: r = Base(); if (Dead(16)) r = 1; break;                                         // 샌디라스
            case 25: r = Base(); if (AnyDead(1, 2)) r = 1; break;                                    // 유니 · 아치메치
            case 28: r = OpenedChests.IsSupersetOf([18, 19, 20]) ? 2 : 0; if (AnyDead(0, 1)) r = 1; break;   // 방어 장치 셋(사건이 켬)
            case 29: r = Dead(20) ? 2 : 0; if (AnyDead(0, 1)) r = 1; break;                          // 공마신
            // 0(1장)은 표 칸이 비어 있다 — 원작은 사건이 끝을 정하는 듯하나 못 따라가 기본 판정을 쓴다(짐작)
            default: r = Base(); break;
        }
        return r;
    }
}

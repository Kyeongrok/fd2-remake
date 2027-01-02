using Fd2.Data;
using Fd2.Native;

namespace Fd2;

/// <summary>
/// 전투 — 아군 턴(고르기 → 메뉴: 이동 · 공격 · 마법 · 대기) → 컴퓨터 아군 → 적군 턴, 이동 범위(파랑) · 공격 범위(빨강),
/// 컷인(공격하는 쪽 FIGANI 공격 모션 + 맞는 쪽 서기 모션, 원거리 · 마법은 맞는 쪽 화면으로 넘어간다).
/// </summary>
/// <remarks>
/// 수(능력치 · 명중 · 피해 · 필살 · 두 번 치기 · 되받아치기 · 경험치 · 레벨업 · 상태 · 떨굼 · 이기고 짐)는 원작 규칙
/// <see cref="Battle"/>(FD2.EXE 의 표와 식, 분석-전투)이 셈하고, 컴퓨터 아군 · 적의 생각은 <see cref="BattleAi"/>(분석-AI — 갈래 · 공격/마법/물건 점수 · 길),
/// 여기는 화면 · 차례 흐름만 맡는다.
/// 적은 장면 정보의 등장 차례 k 가 k 턴 시작에 나온다(원작은 판마다 사건 함수가 부른다 — 그 코드는 아직 못 옮겨 차례 번호로 갈음한 짐작).
/// 편 2(나중에 합류하는 아군)는 그때 우리 편으로 든다.
/// </remarks>
internal sealed partial class GameWindow
{
    private enum BattleState { None, Select, Moving, Menu, Target, CutIn, Enemy, Banner, Over, Talk, Script, Fx, March, Phase }

    private const uint ReachLight = 0x58FFFFFF, ReachColor = 0x5A3C78FF, AttackColor = 0x5AFF4646, TargetColor = 0x80FF3030;
    private const double FigTick = 0.055;

    private BattleState _bs = BattleState.None;

    /// <summary>지금 장면의 원작 규칙(LoadScene 이 만든다) — 차례 수 · 돈 · 난수도 여기 있다.</summary>
    private Battle _battle = null!;

    /// <summary>이름 · 물건 글 표(FDTXT 0) — 처음 쓸 때 읽는다.</summary>
    private NameTable? _names;

    private int Turn => _battle.Turn;

    private Unit? _actor;
    private (int X, int Y) _origin;
    private Dictionary<(int X, int Y), (int X, int Y)>? _reach;
    private HashSet<(int X, int Y)> _attackTiles = new();
    private readonly List<(string Label, Action Do, (int X, int Y, int W, int H) Rect)> _menu = new();
    private int _mouseX = -1, _mouseY = -1;

    /// <summary>키보드 커서(칸) — 원본처럼 방향키로 움직이고 Enter · Space · Z 로 고른다. 마우스를 올려도 따라온다.</summary>
    private (int X, int Y) _cursor;
    private int _menuIndex;

    /// <summary>다음 틀에 카메라를 커서 가운데로 한 번 맞춘다(턴이 바뀔 때).</summary>
    private bool _centerCursor;

    private string _banner = "";
    /// <summary>알림 앞에 원본 글꼴로 그릴 이름 줄(FDTXT 0, -1 없음).</summary>
    private int _bannerName = -1;
    private double _bannerLeft;
    private Action? _afterBanner;

    /// <summary>
    /// 한 번 치기 — Spell ≥ 0 이면 그 마법(원작 표), Heal &gt; 0 이면 물건 회복, 둘 다 없으면 무기.
    /// </summary>
    private sealed record Hit(Unit A, Unit D, int Spell = -1, int Heal = 0)
    {
        public bool Magic => Spell >= 0 || Heal > 0;

        /// <summary>기술(24 · 28~31) — 원작은 무기 치기와 같은 sub_2CF30 으로 그린다: 쓰는 사람 셋째 모션(이펙트 컷까지 한 묶음)을 끝까지 틀고 맞는 쪽도 함께 세운다.</summary>
        public bool Skill => Spell is 24 or >= 28 and <= 31;
    }

    // 컷인 — 한 번 치기씩. 두 번 치기는 같은 짝을 한 번 더, 되받아치기는 첫 공격이 다 끝난 뒤, 범위 마법은 대상마다
    private readonly Queue<Hit> _strikes = new();
    private Action? _afterStrikes;
    private Hit _strike = null!;

    /// <summary>지금 컷인이 회복 · 도움 쪽인가(초록 숫자).</summary>
    private bool _strikeFriendly;

    /// <summary>이번에 건 마법(-1 없음)과 건 사람, 대상마다 결과 — 다 끝나면 마법 경험을 셈한다.</summary>
    private int _castSpell = -1;
    private Unit? _castCaster;
    private readonly List<SpellResult> _spellResults = new();
    private Motion? _strikeMotion;

    /// <summary>필살기 몸짓 끝 컷(<see cref="MotionSplit"/>) — 이 뒤 컷은 이펙트라 쓰는 사람은 이 컷에 세워 두고 겹친다. -1 이면 원작 그대로.</summary>
    private int _strikeBodyEnd = -1;

    /// <summary>
    /// 이펙트 구간을 바꿔 끼운 시트(<see cref="MotionSplit.EffectFor"/>, w-161) — 원작 이펙트 컷 대신 이것을 원작 이펙트 자리(아래 가운데)에 원작 키로 맞춰 겹친다.
    /// 원작 이펙트 구간(몇 틱)을 시트 길이(2.5초까지)로 늘려 맞는 컷 때도 같은 비율로 늦춘다. 시트가 더 길면 빨리 튼다.
    /// </summary>
    private FxSheet? _skillSheet;
    private double _skillStretch = 1, _skillSpeed = 1, _skillMs, _skillKx = 1, _skillKy = 1;

    /// <summary>바꿔 끼운 이펙트의 발을 놓을 자리(320x200 점) — <see cref="SkillFx"/> 의 기준점 + 밀기.</summary>
    private (double X, double Y) _skillAnchor;
    private const double SkillSheetMaxMs = 2500;

    /// <summary>바꿔 끼운 이펙트가 원작 이펙트 상자보다 굵어도 되는 만큼(w-162 — 돌린 불기둥이 화면을 다 덮었다).</summary>
    private const double CrossRoom = 1.6;

    private void SetupSkillSheet()
    {
        _skillSheet = null;
        _skillMs = 0;
        if (_strikeBodyEnd < 0 || _strikeMotion is not { } m || MotionSplit.EffectFor(_dir, _strike.A.Icon) is not var (how, sheet)) return;
        var fx = m.Frames.Skip(_strikeBodyEnd + 1).ToList();
        var shown = fx.Where(f => !(f.Width >= Motion.ScreenWidth && f.Height >= Motion.ScreenHeight) && f.Width > 0).ToList();
        if (shown.Count == 0) return;
        int x0 = shown.Min(f => f.X), x1 = shown.Max(f => f.X + f.Width), y0 = shown.Min(f => f.Y), y1 = shown.Max(f => f.Y + f.Height);
        // 기준점 — 원작 이펙트 상자의 자라기 시작하는 변 가운데, 크기 — 자라는 쪽 길이에 맞춤(w-162)
        (double ax, double ay, int len) = how.Dir switch
        {
            FxDir.Left => ((double)x1, (y0 + y1) / 2.0, x1 - x0),
            FxDir.Right => ((double)x0, (y0 + y1) / 2.0, x1 - x0),
            FxDir.Down => ((x0 + x1) / 2.0, (double)y0, y1 - y0),
            _ => ((x0 + x1) / 2.0, (double)y1, y1 - y0),
        };
        _skillAnchor = (ax + how.Dx, ay + how.Dy);
        // 길이(자라는 쪽)와 굵기(가로지르는 쪽)를 원작 이펙트 상자에 따로 맞춘다 — 돌린 불기둥이 화면을 다 덮지 않게(w-162)
        bool upright = how.Dir is FxDir.Up or FxDir.Down;
        var box = sheet.Box;
        double cross = upright ? x1 - x0 : y1 - y0, sheetCross = upright ? box.X1 - box.X0 : box.Y1 - box.Y0;
        double kLen = Math.Min(1.5, Math.Max(8, len) / (double)sheet.Reach(how.Dir)), kCross = Math.Min(kLen, CrossRoom * cross / Math.Max(1, sheetCross));   // 굵기는 길이와 같은 배율로, 원작 상자 굵기의 1.6배를 넘으면 줄임
        double mul = Math.Clamp(how.Scale, 0.1, 5);
        (_skillKx, _skillKy) = upright ? (kCross * mul, kLen * mul) : (kLen * mul, kCross * mul);
        double origMs = fx.Sum(f => f.Hold) * FigTick * 1000, want = Math.Min(sheet.TotalMs, SkillSheetMaxMs);
        _skillStretch = Math.Max(1, want / Math.Max(1, origMs));
        _skillSpeed = sheet.TotalMs / Math.Max(1, origMs * _skillStretch);
        _skillSheet = sheet;
    }
    private int _strikeFrame, _strikeHeld, _strikeDamage = -1;
    /// <summary>이 치기의 모션을 튼 첫 컷 — 범위 마법의 둘째 대상부터는 0 이 아니다(<see cref="FollowStart"/>).</summary>
    private int _strikeStart;
    /// <summary>이번에 건 마법의 쓰는 사람 몸짓을 전투 화면에서 이미 보였나.</summary>
    private bool _castShown;
    private bool _strikeMiss, _strikeCrit;
    private double _strikeClock, _strikeTail;

    /// <summary>첫 공격이 끝나면 되받아칠 짝(맞은 쪽, 친 쪽) — 없으면 null.</summary>
    private (Unit D, Unit A)? _counter;

    /// <summary>이번 무리(한 사람의 치기들)에서 얻은 경험 — 원작은 대입이라 마지막 한 대 몫만 남는다.</summary>
    private (Unit Who, int Exp)? _groupExp;

    /// <summary>이번 공격에서 쓰러진 사람과 쓰러뜨린 사람 — 다 끝나면 떨굼을 처리한다.</summary>
    private readonly List<(Unit Dead, Unit Killer)> _fallen = new();

    /// <summary>공격이 끝나면 보일 알림(레벨업 · 독 · 떨굼).</summary>
    private readonly List<Notice> _strikeNotes = new();

    private readonly Dictionary<int, Motion?> _motions = new(), _stands = new();

    /// <summary>지금 메뉴가 어느 단계인가 — 취소할 때 어디로 돌아갈지.</summary>
    private enum MenuStage { System, Mobile, AfterMove, Spell, Over, Ask, Deploy, Town, Item, ItemCross, ItemPick, Slots }
    private MenuStage _stage;

    /// <summary>이동할 칸을 고르는 중인가(메뉴에서 「이동」을 고른 뒤).</summary>
    private bool _choosingMove;

    /// <summary>대상 고르기에 쓸 마법(-1 이면 보통 공격), 그 앞 메뉴 단계.</summary>
    private int _pendingSpell = -1;
    private MenuStage _targetFrom;

    // 컴퓨터 차례 — 한 명씩(컴퓨터 아군 → 적). 적은 두 번 훑는다: 첫 번은 마법 · 물건 점수 6 이상만, 둘째 번은 남은 모두(sub_1D8BA)
    private BattleAi _ai = null!;
    private readonly List<Unit> _aiOrder = new();
    private int _aiIndex, _aiPass;
    private Unit? _enemyNow;
    private AiPlan? _plan;
    private double _enemyWait;

    /// <summary>지금 도는 컴퓨터 차례가 컴퓨터 아군(편 1) 차례인가 — 끝나면 적 차례로.</summary>
    private bool _alliesPhase;

    private bool InBattle => _bs != BattleState.None;

    /// <summary>적군 차례인가 — 컷인 · 알림 중에도 누구 차례인지 알도록.</summary>
    private bool _enemyPhase;

    // ── 시작 · 끝 ─────────────────────────────────────────────────────────────

    private void StartBattle(int scene)
    {
        PlayEnd("quit");   // 하던 판이 있으면 장면을 바꾸기 전에 닫는다
        SweepRecords();    // 공통 가방(w-114) — 동료 가방의 소모품을 모은 뒤 세운다
        LoadScene(scene, BattleParty);
        if (!UseEvents || _tables == null) _scene.SpreadPlayers();   // 원작은 겹쳐 세우고 시작 대본으로 편다 — 대본을 못 돌리면 여기서 벌린다
        _partyAtStart = _campaign?.Party.Select(r => (byte[])r.Clone()).ToList();   // 지면 되돌릴 동료 표(싸움 중 합류가 겹치지 않게)
        _poolAtStart = Pool.ToList();
        Array.Clear(_flags);
        _battle.Turn = 0;
        _battle.Gold = _campaign?.Gold ?? 0;
        _outcome = 0;
        _enemyPhase = false;
        SetMusic(PlayerMusic);   // 장면에 들어갈 때 곡(byte_51E63[장면])
        // 전투 앞 대사 — 묶음 0. 묶음 k(k ≥ 1)는 등장 차례 k 의 무리가 나올 때 보인다(1장: 1 해적 두목, 2 해적과 마주침,
        // 3 하노 · 하와터, 4 해적 F · G, 5 해적 두목 97, 6 해양순찰대 68 — 대사를 그려 맞춰 본 것).
        _bs = BattleState.Talk;
        if (Controlled.OrderBy(u => u.Slot).FirstOrDefault() is { } lead) { _cursor = (lead.X, lead.Y); _centerCursor = true; }
        _forcedOutcome = 0;
        PlayBegin("new");   // 플레이 통계 — 한 판(w-93)
        RunStart(NextTurn);   // 장면 시작 함수(대본이 없으면 대사 묶음 0)
    }

    private void StopBattle()
    {
        PlayEnd("quit");
        _bs = BattleState.None;
        SetMusic(-1);
        LoadScene(_scene.Index);
    }

    /// <summary>
    /// 그 장면의 우리 차례 곡(byte_51E63[장면]) · 다른 차례 곡(byte_51E81[장면]) — FDMUS 곡 번호, 표가 없으면 -1.
    /// 원작(sub_1A30B)은 컴퓨터 아군 차례 뒤 적 차례 앞에서 다른 차례 곡으로, 차례 수가 오른 뒤 우리 차례 곡으로 바꾼다(둘이 다를 때만 멈췄다 튼다).
    /// </summary>
    private int PlayerMusic => _tables?.SceneMusic(_scene.Index) ?? -1;
    private int EnemyMusic => _tables?.EnemyMusic(_scene.Index) ?? -1;

    private static int Dist(Unit a, Unit b) => Battle.Dist(a, b);

    private IEnumerable<Unit> Living(Side side) => _scene.Units.Where(u => u.Side == side && u.Hp > 0);

    /// <summary>u 가 칠 상대 — 원작의 편으로 편 0 ↔ 편 1 · 2.</summary>
    private IEnumerable<Unit> Opponents(Unit u) => _scene.Units.Where(o => o.Hp > 0 && o.Team == 0 != (u.Team == 0));

    /// <summary>내가 움직이는 아군(컴퓨터가 움직이는 아군은 빼고).</summary>
    private IEnumerable<Unit> Controlled => Living(Side.Player).Where(u => !AiControlled(u) && !_scene.Guardian(u));

    /// <summary>컴퓨터가 움직이는 아군(NPC)인가 — 설정 「NPC 아군도 내가 움직이기」를 켜면 아니다.</summary>
    private bool AiControlled(Unit u) => u.Ai && !_settings.ControlAllies;

    /// <summary>무기로 칠 수 있는 상대(편 0) — 지금 자리에서.</summary>
    private List<Unit> StrikeTargets(Unit u) => Living(Side.Other).Where(e => _battle.CanStrike(u, (u.X, u.Y), e)).ToList();

    /// <summary>
    /// 그 마법을 걸 수 있는 가운데 칸 — 사거리 안 칸 가운데 범위 안에 대상(표 +6 의 편)이 하나라도 있는 칸.
    /// 회복 · 풀기는 다쳤거나 걸린 사람이 없어도 원작은 걸 수 있지만, 헛걸음이 없게 대상이 있는 칸만 보인다.
    /// </summary>
    private List<(int X, int Y)> SpellCenters(Unit u, int spell) =>
        _battle.SpellCenters(u, spell).Where(c => _battle.SpellTargets(u, spell, c).Count > 0).ToList();

    /// <summary>지금 쓸 수 있는 마법 — 아는 마법 가운데 봉쇄가 아니고 MP 가 되며 걸 대상이 있는 것.</summary>
    private List<int> CastableSpells(Unit u) =>
        _battle.KnownSpells(u).Where(m => _battle.CanCast(u, m) && SpellCenters(u, m).Count > 0).ToList();

    // ── 차례(sub_1A30B) ─────────────────────────────────────────────────────

    /// <summary>
    /// 우리 편 차례 시작 — 차례 수 +1, 그 차례의 무리가 나오고, 우리 편 독 · 상태 줄이기(sub_1A866(2)), 이기고 짐 확인.
    /// </summary>
    private void NextTurn()
    {
        _battle.Turn++;
        SetMusic(PlayerMusic);
        int turn = Turn;
        bool heuristic = !UseEvents;   // 대본이 없으면 「등장 차례 k 무리는 k 턴에」
        if (heuristic) SpawnPhase(turn);
        foreach (var u in _scene.Units) u.Acted = false;
        _enemyPhase = false;
        ClearSelection();
        if (Controlled.OrderBy(u => u.Slot).FirstOrDefault() is { } lead) { _cursor = (lead.X, lead.Y); _centerCursor = true; }
        var notes = Tick(2);
        void Banner() => PhaseFx(PhasePlayer, () =>   // 원작처럼 「PLAYER PHASE」 모자이크
        {
            _bs = BattleState.Select;
            AutoSaveBattle();   // 우리 차례가 열릴 때마다 — 최근 3턴(사용자 요청)
            if (!Controlled.Any(u => !u.Paralyzed)) EndPlayerTurn();   // 움직일 우리 편이 모두 마비면 저절로 끝(sub_13565)
        });
        var died = _tickDied;
        void Notes() => PlayDeathFx(died, () => ShowNotices(notes, () => RunTiming(2, () => { if (!CheckOver()) Banner(); })));
        // 원작(sub_1A30B)처럼 차례 수가 오르면 먼저 「TURN 차례 수」 판(사용자 요청 w-92)
        TurnPlate(() =>
        {
            if (heuristic && _scene.Roster.Any(e => e.Phase == turn))
            {
                _bs = BattleState.Talk;
                StartTalk(_scene.Index, [turn], Notes);   // 이 차례의 무리가 나올 때의 대사(없으면 바로 넘어간다)
            }
            else Notes();
        });
    }

    /// <summary>그 편 차례 시작의 독 · 상태 줄이기 — 독으로 쓰러진 사람의 떨굼까지 알림으로.</summary>
    private List<Notice> Tick(int team)
    {
        var died = new List<Unit>();
        var notes = _battle.StatusTick(team, died);
        notes.AddRange(_battle.Drops(died, null));
        _tickDied = died;
        return notes;
    }

    /// <summary>마지막 <see cref="Tick"/> 에서 독으로 쓰러진 사람 — 알림 앞에 죽음 연출(sub_1A866 → sub_1DB65).</summary>
    private List<Unit> _tickDied = new();

    /// <summary>
    /// 우리 편 차례 끝 — 한 번도 안 움직인 우리 편은 쉬어 최대 HP 의 1/5 회복(독 · 마비 빼고), 컴퓨터 아군 독 · 상태 → 컴퓨터 아군 차례.
    /// </summary>
    private void EndPlayerTurn()
    {
        ClearSelection();
        _enemyPhase = true;
        foreach (var u in _scene.Units.Where(u => u.Team == 2 && u.Hp > 0 && !u.Acted)) _battle.Rest(u);
        var notes = Tick(1);
        PlayDeathFx(_tickDied, () => ShowNotices(notes, () => RunTiming(1, () =>
        {
            if (CheckOver()) return;
            StartAi(allies: true);
        })));
    }

    /// <summary>적 차례 — 끝냄 표시를 모두 지우고, 적 독 · 상태(sub_1A866(0)), 「적군 차례」 뒤 배열 차례대로.</summary>
    private void StartEnemyPhase() => RunTiming(0, () => { if (!CheckOver()) BeginEnemyPhase(); });

    private void BeginEnemyPhase()
    {
        foreach (var u in _scene.Units) u.Acted = false;
        SetMusic(EnemyMusic);
        var notes = Tick(0);
        PlayDeathFx(_tickDied, () => ShowNotices(notes, () =>
        {
            if (CheckOver()) return;
            PhaseFx(PhaseEnemy, () => StartAi(allies: false));   // 원작처럼 「ENEMY PHASE」 모자이크(sub_1F1CC · sub_1F30A)
        }));
    }

    /// <summary>컴퓨터 차례 시작 — 그 편 사람들을 배열 차례로. 컴퓨터 아군(sub_1D80B)은 한 번, 적(sub_1D8BA)은 두 번 훑는다.</summary>
    private void StartAi(bool allies)
    {
        _alliesPhase = allies;
        _ai = new BattleAi(_battle);
        _aiOrder.Clear();
        _aiOrder.AddRange(_scene.Units.Where(u => u.Team == (allies ? 1 : 0) && (!allies || !_settings.ControlAllies)).OrderBy(u => u.Slot));
        _aiIndex = 0;
        _aiPass = allies ? 2 : 1;
        _bs = BattleState.Enemy;
        _enemyNow = null;
        _enemyWait = 0.2;
    }

    private void ShowBanner(string text, Action after, double seconds = 1.1)
    {
        _banner = text;
        _bannerName = -1;
        _bannerLeft = seconds;
        _afterBanner = after;
        _bs = BattleState.Banner;
    }

    /// <summary>알림들을 차례로(한 줄씩 짧게, 대사 묶음이면 대사로) 보이고 다 보면 after.</summary>
    private void ShowNotices(List<Notice> notes, Action after)
    {
        if (notes.Count == 0) { after(); return; }
        var n = notes[0];
        var rest = notes.GetRange(1, notes.Count - 1);
        if (n.Talk >= 0)
        {
            _bs = BattleState.Talk;
            StartTalk(_scene.Index, [n.Talk], () => ShowNotices(rest, after));
            return;
        }
        if (n.Say != null)
        {
            _bs = BattleState.Talk;
            StartSay(n.Say, n.Face, () => ShowNotices(rest, after), n.Name, n.SayItem);
            return;
        }
        if (n.Event >= 0)
        {
            RunEvent(n.Event, () => ShowNotices(rest, after));
            return;
        }
        ShowBanner(n.Text, () => ShowNotices(rest, after), 0.9);
        _bannerName = n.Name;
    }

    /// <summary>이기고 졌나 — 원작 판정(<see cref="Battle.Judge"/>: 기본은 적 전멸 = 이김, 사울 쓰러짐 = 짐, 판마다 덧붙인 조건).</summary>
    private bool CheckOver()
    {
        if (_bs == BattleState.Over || _victoryRunning) return true;
        int judge = _forcedOutcome != 0 ? _forcedOutcome : _battle.Judge();
        // 대본 없이(SceneEvents.json 이 빠진 빌드) 등장 차례로 적을 내보낼 때, 아직 나올 적 무리가 남았으면 이긴 것이 아니다
        // (2장처럼 적이 1턴 뒤에 나오는 판이 시작하자마자 「승리」 했다, 사용자 제보)
        // 바로 다음 턴에 나올 무리만 본다 — 255 는 나오지 않는 줄, 먼 차례(1장 10 · 11 처럼 원작에선 사건으로 나오는 무리)는 기다리지 않는다
        if (judge == 2 && _forcedOutcome == 0 && !UseEvents && _scene.Roster.Any(e => e.Type == 0 && e.Phase > Turn && e.Phase <= Turn + 1 && e.Phase < 255)) judge = 0;
        switch (judge)
        {
            case 1:
                _bs = BattleState.Over;
                OnOutcome(1);
                _banner = "패배 — 누르면 메뉴";
                _bannerName = -1;
                return true;
            case 2:
                _bs = BattleState.Over;
                _victoryRunning = true;
                RunVictory(() =>   // 승리 뒤 함수(대사 · 합류) 뒤 동료 표를 고친다
                {
                    _victoryRunning = false;
                    OnOutcome(2);
                    _bs = BattleState.Over;
                    _banner = "승리";   // 이것만(사용자 요청) — 누르면 메뉴가 뜬다
                    _bannerName = -1;
                });
                return true;
        }
        return false;
    }

    private void BattleTick(double dt)
    {
        switch (_bs)
        {
            case BattleState.Banner:
                if ((_bannerLeft -= dt * Math.Clamp(_settings.NoticeSpeed, 100, 400) / 100.0) <= 0) { var a = _afterBanner; _afterBanner = null; a?.Invoke(); }
                break;
            case BattleState.Moving:
                if (_actor is { Moving: false } m && m.Path.Count == 0)
                {
                    // 땅 칸 사건은 여기서 걸지 않는다 — 원작(sub_18890)은 명령을 고른 뒤에 그 자리를 본다(<see cref="AfterPlayerAction"/>)
                    _bs = BattleState.None;
                    if (m.Hp > 0 && !CheckOver()) { _actor = m; OpenMenu(); }
                }
                break;
            case BattleState.CutIn:
                CutInTick(dt);
                break;
            case BattleState.Talk:
                TalkTick(dt);
                break;
            case BattleState.Script:
                BattleScriptTick(dt);
                break;
            case BattleState.Fx:
                FxTick(dt);
                break;
            case BattleState.Enemy:
                EnemyTick(dt * EnemyRate);
                break;
            case BattleState.Select when !_enemyPhase:
                SweepUnits();   // 상자 · 사건으로 들어온 소모품을 공통 가방으로(고르는 중에만 — 가방 칸을 쥔 메뉴가 없을 때)
                break;
            case BattleState.March:
                MarchTick();
                break;
            case BattleState.Phase:
                if ((_phaseT += dt) >= (_phaseWho == PhaseTurn ? PlateLen : PhaseLen)) { _bs = BattleState.None; var a = _phaseAfter; _phaseAfter = null; a?.Invoke(); }
                break;
        }
    }

    // ── 아군: 고르기 · 이동 · 메뉴 · 대상 ─────────────────────────────────────

    /// <summary>범위만 보여 주는 사람(적 · 행동을 마친 아군).</summary>
    private Unit? _rangeOf;

    /// <summary>적 법사를 한 번 더 누르면 — 이번 차례에 걸어가서 공격 마법이 닿는 칸(w-116). null 이면 이동 범위.</summary>
    private HashSet<(int X, int Y)>? _magicTiles;

    /// <summary>
    /// u 가 이번 차례에 갈 수 있는 칸에서 지금 MP 로 걸 수 있는 공격 마법(편 0) 가운데 가장 센 것(위력이 큰 것, 같으면 범위가 넓은 것)이
    /// 맞힐 수 있는 칸 — 사거리 안 가운데 칸 둘레의 범위까지. 여러 마법을 합치면 약한 넓은 마법 범위가 나와 위험한 칸을 잘못 보였다(fb-94).
    /// 공격 마법이 없으면(법사가 아니면) 빈 칸.
    /// </summary>
    private HashSet<(int X, int Y)> MagicTiles(Unit u)
    {
        var set = new HashSet<(int X, int Y)>();
        var spells = _battle.KnownSpells(u).Where(m => _battle.CanCast(u, m) && _battle.SpellOf(m) is { Side: 0, Power: > 0 })
                            .OrderByDescending(m => _battle.SpellOf(m)!.Power).ThenByDescending(m => _battle.SpellOf(m)!.Range * 16 + _battle.SpellOf(m)!.Area % 16)
                            .Take(1).ToList();
        if (spells.Count == 0) return LineItemTiles(u);
        var stops = _scene.Stops(_battle.Reach(u), u).ToList();
        foreach (int m in spells)
        {
            var sp = _battle.SpellOf(m)!;
            int ar = sp.Area < 16 ? sp.Area : sp.Area - 16;
            var centers = new HashSet<(int X, int Y)>();
            foreach (var st in stops) centers.UnionWith(_battle.SpellCenters(u, m, st));
            foreach (var (cx, cy) in centers)
                for (int dy = -ar; dy <= ar; dy++)
                    for (int dx = -ar; dx <= ar; dx++)
                        if (Battle.InArea(dx, dy, sp.Area, 0) && _scene.Inside(cx + dx, cy + dy)) set.Add((cx + dx, cy + dy));
        }
        return set;
    }

    /// <summary>
    /// 공격 마법이 없는 적이 한 줄 물건(쓰는 거리 16 이상 — 27장 광속포좌의 광속포)을 들었으면 그 물건이 닿는 칸 — 선 칸에서 네 쪽으로 (거리 − 16) 칸(원작 sub_1567E · sub_149F8).
    /// 없으면 빈 칸.
    /// </summary>
    private HashSet<(int X, int Y)> LineItemTiles(Unit u)
    {
        var set = new HashSet<(int X, int Y)>();
        if (_tables == null) return set;
        var ai = new BattleAi(_battle);
        foreach (var (id, _) in u.Bag)
        {
            var it = _tables.Items[id];
            if (it.Use is not (20 or 21 or 24) || it.UseRange < 16) continue;
            foreach (var c in ai.ItemCenters(u, it, ai: true)) set.UnionWith(ai.ItemLine(u, it, c));
        }
        return set;
    }

    private void ClearSelection()
    {
        _actor = null;
        _rangeOf = null;
        _magicTiles = null;
        _choosingMove = false;
        _pendingSpell = -1;
        _reach = null;
        _attackTiles.Clear();
        _menu.Clear();
    }

    private void Select(Unit u)
    {
        _actor = u;
        _origin = (u.X, u.Y);
        _reach = _battle.Reach(u);
        _attackTiles = AttackTiles(u, _scene.Stops(_reach, u));
    }

    /// <summary>멈출 수 있는 칸들에서 사거리 안이지만 이동 범위 밖인 칸 — 공격 가능 범위(최대 16 이상은 십자 직선).</summary>
    private HashSet<(int X, int Y)> AttackTiles(Unit u, IEnumerable<(int X, int Y)> stands)
    {
        var set = new HashSet<(int X, int Y)>();
        var reach = stands.ToHashSet();
        int r = u.RangeMax < 16 ? u.RangeMax : u.RangeMax - 16;
        foreach (var (sx, sy) in reach)
            for (int dy = -r; dy <= r; dy++)
                for (int dx = -r; dx <= r; dx++)
                {
                    if ((dx, dy) == (0, 0) || !Battle.InArea(dx, dy, u.RangeMax, u.RangeMin)) continue;
                    var t = (sx + dx, sy + dy);
                    if (_scene.Inside(t.Item1, t.Item2) && !reach.Contains(t)) set.Add(t);
                }
        return set;
    }

    /// <summary>내가 고를 수 있는 우리 편인가 — 편 2, 아직 안 끝냈고 마비가 아님(sub_117E7).</summary>
    private bool Ready(Unit u) => u.Side == Side.Player && !u.Acted && !AiControlled(u) && !_scene.Guardian(u) && !u.Paralyzed;

    private void BattleClick(int tx, int ty, int mx, int my)
    {
        switch (_bs)
        {
            case BattleState.Banner:   // 알림 글 — 누르면 바로 다음(w-115)
                _bannerLeft = 0;
                return;
            case BattleState.CutIn:   // 전투 장면 — 누르면 건너뛴다(w-130). 아직 안 맞았으면 셈부터
                SkipCutIn();
                return;
            case BattleState.Over:
                OpenOverMenu();
                return;
            case BattleState.Menu:
                if (TownTap(mx, my) || ShopTabTap(mx, my)) return;
                foreach (var item in _menu)
                    if (mx >= item.Rect.X && my >= item.Rect.Y && mx < item.Rect.X + item.Rect.W && my < item.Rect.Y + item.Rect.H)
                    {
                        item.Do();
                        return;
                    }
                if (_stage == MenuStage.System) BattleCancel();   // 십자 시스템 메뉴 밖을 누르면 닫는다
                else if (_stage == MenuStage.Mobile) CloseTouchMenu();   // 모바일 메뉴 밖을 누르면 닫는다
                else if (_stage is MenuStage.AfterMove or MenuStage.ItemCross) MoveRangeEmptyTap();   // 사람 둘레 명령 십자 — 지도를 두 번 누르면 Esc 처럼 닫는다(w-107)
                return;
            case BattleState.Target:
            {
                if (_actor == null || !_attackTiles.Contains((tx, ty))) return;
                // 폰: 첫 탭은 그 칸에 커서(겨누기), 같은 칸을 한 번 더 탭하면 건다 — 마법을 고르면 가장 좋은 대상에 미리 겨눠 둔다
                if (TouchUi && _tapAim != (tx, ty))
                {
                    (_tapAim, _cursor) = ((tx, ty), (tx, ty));
                    PlaySfx(Sound.UiBank, Sound.Cursor);
                    return;
                }
                _tapAim = null;
                var a = _actor;
                int spell = _pendingSpell;
                if (_pendingGive >= 0) { GiveItem(a, _pendingGive, (tx, ty)); return; }
                if (_pendingItem >= 0 && _tables != null && _pendingItem < a.Bag.Count
                    && new BattleAi(_battle).ItemTargets(a, _tables.Items[a.Bag[_pendingItem].Item], (tx, ty)).Count == 0)
                {
                    Toast("닿는 대상이 없습니다");   // 원작처럼 대상이 없는 칸은 안 걸린다 — 차례 · 물건은 그대로
                    return;
                }
                if (_pendingItem >= 0 && _tables != null && _pendingItem < a.Bag.Count && _tables.Items[a.Bag[_pendingItem].Item].Use == 23)
                {
                    // 전송법장 — 고른 우리 편을 갈 칸으로(전송술과 같은 2단계, MP 없이)
                    if (_scene.UnitAt(tx, ty) is not { Team: 2 } who) return;
                    BeginTeleportDest(a, who);
                    _teleportByItem = true;
                    return;
                }
                if (_pendingItem >= 0)
                {
                    int slot = _pendingItem;
                    _pendingItem = -1;
                    _sharedBorrow = null;   // 빌려 온 소모품은 쓰면 없어진다
                    _poolBorrow = null;
                    Commit(a);
                    ClearSelection();
                    UsePlayerItem(a, slot, (tx, ty), AfterPlayerAction);
                    return;
                }
                if (spell == 23 && _teleportWho == null)
                {
                    // 전송술 1단계 — 옮길 우리 편을 골랐다, 이제 갈 칸
                    if (_scene.UnitAt(tx, ty) is not { Team: 2 } who) return;
                    BeginTeleportDest(a, who);
                    return;
                }
                if (spell == 23 && _teleportWho is { } moved)
                {
                    Commit(a);
                    ClearSelection();
                    Teleport(a, moved, (tx, ty), AfterPlayerAction);
                    return;
                }
                if (spell >= 0)
                {
                    // 마법 — 고른 칸을 가운데로(사거리 0 이면 자기 칸)
                    Commit(a);
                    ClearSelection();
                    CastSpell(a, spell, (tx, ty), AfterPlayerAction);
                    return;
                }
                if (_scene.UnitAt(tx, ty) is not { } t) return;
                Commit(a);
                ClearSelection();
                Attack(a, t, AfterPlayerAction);
                return;
            }
            case BattleState.Select:
            {
                if (!_scene.Inside(tx, ty)) { if (_choosingMove) MoveRangeEmptyTap(); return; }
                var who = _scene.UnitAt(tx, ty);
                if (_choosingMove && _actor != null && _reach != null && _reach.ContainsKey((tx, ty)) && (who == null || who == _actor))
                {
                    if (who == _actor) { OpenMenu(); return; }   // 제자리를 한 번 더 — 걷지 않고 메뉴
                    // 파란 칸 — 그리로 걷고 다 걸으면 메뉴
                    foreach (var p in Scene.PathTo(_reach, (tx, ty))) _actor.Path.Enqueue(p);
                    _reach = null;
                    _attackTiles.Clear();
                    _choosingMove = false;
                    _bs = BattleState.Moving;
                    return;
                }
                if (_choosingMove && who != null && who != _actor && Ready(who)) { _selected = who; BeginMove(who); return; }   // 다른 아군으로 바꿔 고름
                if (_choosingMove)
                {
                    if (who == null) MoveRangeEmptyTap();   // 범위 밖 빈 칸 — 두 번 누르면 Esc 처럼 물린다
                    return;
                }
                if (who == null)
                {
                    // 빈 칸 — 원작처럼 시스템 십자 메뉴(커서 칸 둘레). PC 마우스 왼쪽 클릭도 같게(사용자 요청), 고른 것이 있으면 푼다
                    // 폰에서 보물상자 목록이 펼쳐져 있으면 먼저 접는다(w-184)
                    if (TouchUi && _chestListShown && _actor == null && _reach == null) { _settings.ShowChests = false; _settings.Save(); PlaySfx(Sound.UiBank, Sound.Cursor); return; }
                    if (_actor == null && _reach == null) OpenSystemMenu();
                    else ClearSelection();
                    return;
                }
                if (Ready(who)) { _selected = who; BeginMove(who); return; }
                // 적이나 행동을 마친 아군 — 처음은 이동 범위, 한 번 더 누르면 법사는 공격 마법 범위(w-116), 또 누르면(법사가 아니면 두 번째에) 자세히 창(fb-101).
                // 자세히 창을 열면 처음으로 — 다음 누르기는 다시 이동 범위
                if (_rangeOf == who)
                {
                    if (who.Team != 2 && _magicTiles == null)
                    {
                        var magic = MagicTiles(who);
                        if (magic.Count > 0) { _magicTiles = magic; PlaySfx(Sound.UiBank, Sound.Cursor); return; }
                    }
                    // 우리 편이면 동료 목록째(w-121), 적이면 그 사람만
                    if (who.Side == Side.Player ? OpenPartyDetailOf(who) : OpenUnitDetail(who)) { _rangeOf = null; return; }
                }
                Select(who);
                _actor = null;
                _rangeOf = who;
                _magicTiles = null;
                return;
            }
        }
    }

    private double _emptyTapAt = -9;

    /// <summary>이동 범위가 떠 있을 때 범위 밖 빈 곳을 눌렀다 — 0.45초 안에 두 번이면 Esc 와 같다(사용자 요청).</summary>
    private void MoveRangeEmptyTap()
    {
        if (_time - _emptyTapAt <= 0.45) { _emptyTapAt = -9; PlaySfx(Sound.UiBank, Sound.Cursor); BattleCancel(); }
        else _emptyTapAt = _time;
    }

    /// <summary>전투 중 키 — 방향키 커서(메뉴면 위아래), Enter · Space · Z 결정, Esc · X 취소. 처리했으면 참.</summary>
    private bool BattleKey(int vk)
    {
        bool confirm = vk is Win32.VK_RETURN or Win32.VK_SPACE;
        bool cancel = vk == Win32.VK_ESCAPE;
        var action = _keyMap.ActionFor(vk);
        if (_bs == BattleState.Banner && (confirm || cancel)) { _bannerLeft = 0; return true; }   // 알림 글은 Enter · Space · Esc 로 바로 다음(곡우 버전처럼, w-115)
        if (_bs == BattleState.Over)
        {
            if (confirm || cancel) OpenOverMenu();
            return true;
        }

        // 단축 동작 — 메뉴에 그 줄이 있으면 바로 고르고, 걷기 전이면 제자리에서
        if (action is KeyAction.Attack or KeyAction.Wait && _bs is BattleState.Menu or BattleState.Select && _actor is { Acted: false } who && who.Side == Side.Player)
        {
            if (_bs == BattleState.Select) OpenMenu();
            string label = action == KeyAction.Attack ? "공격" : "대기";
            int i = _menu.FindIndex(m => m.Label == label);
            if (i >= 0) _menu[i].Do();
            return true;
        }
        if (action == KeyAction.System && _bs == BattleState.Select)
        {
            ClearSelection();
            OpenSystemMenu();
            return true;
        }
        if (action == KeyAction.NextUnit && _bs == BattleState.Select)
        {
            var ready = Controlled.Where(Ready).OrderBy(u => u.Slot).ToList();
            if (ready.Count > 0)
            {
                int at = _actor == null ? -1 : ready.IndexOf(_actor);
                var next = ready[(at + 1) % ready.Count];
                _cursor = (next.X, next.Y);
                _centerCursor = true;
                BeginMove(next);
            }
            return true;
        }

        if (_bs == BattleState.Menu && CrossMenu)
        {
            // 십자 메뉴 — 방향키는 그쪽 단추로, Enter 로 고른다
            if (vk is Win32.VK_UP or Win32.VK_DOWN or Win32.VK_LEFT or Win32.VK_RIGHT)
            {
                var dir = vk switch { Win32.VK_UP => Dir.Up, Win32.VK_DOWN => Dir.Down, Win32.VK_LEFT => Dir.Left, _ => Dir.Right };
                int i = _menu.FindIndex(m => SlotOf(m.Label) == dir);
                if (i >= 0) _menuIndex = i;
            }
            else if (confirm && _menuIndex < _menu.Count) _menu[_menuIndex].Do();
            else if (cancel) BattleCancel();
            else return false;
            return true;
        }
        if (_bs == BattleState.Menu)
        {
            bool townRow = _townTop && _stage == MenuStage.Town;   // 마을 첫 화면 — 건물 사이를 옮긴다
            if (townRow && vk is Win32.VK_LEFT or Win32.VK_RIGHT) vk = vk == Win32.VK_RIGHT ? Win32.VK_UP : Win32.VK_DOWN;   // 마을 건물은 줄 차례가 그림에서 반시계라 오른쪽이 앞 줄 = 시계 방향(사용자 요청)
            else if ((AskBoxOpen || _townButtons) && vk is Win32.VK_LEFT or Win32.VK_RIGHT) vk = vk == Win32.VK_LEFT ? Win32.VK_UP : Win32.VK_DOWN;   // YES · NO · 건물 네 단추는 좌우로
            else if (_sellQty is { } q && vk is Win32.VK_LEFT or Win32.VK_RIGHT) { q(vk == Win32.VK_LEFT ? -1 : +1); return true; }   // 팔 수량(w-168)
            else if (_sellCatTo is { } sc && vk is Win32.VK_LEFT or Win32.VK_RIGHT) { sc(Math.Clamp(_sellCat + (vk == Win32.VK_LEFT ? -1 : 1), 0, SellCats.Length - 1)); return true; }   // 팔기 장비품 · 소모품(w-186)
            if (MemberGrid && vk is (Win32.VK_UP or Win32.VK_DOWN or Win32.VK_LEFT or Win32.VK_RIGHT))
            {
                _menuScrolledByDrag = false;
                MemberGridKey(vk);
                return true;
            }
            if (vk is Win32.VK_UP or Win32.VK_DOWN) _menuScrolledByDrag = false;   // 키로 고르면 고른 줄이 보이게 다시 따라간다
            if (vk is Win32.VK_UP or Win32.VK_DOWN)
            {
                int step = vk == Win32.VK_UP ? _menu.Count - 1 : 1;
                _menuIndex = (_menuIndex + step) % _menu.Count;
                for (int k = 0; k < _menu.Count && _menuHeads.Contains(_menuIndex); k++) _menuIndex = (_menuIndex + step) % _menu.Count;   // 제목 줄은 건너뛴다
                if (townRow && _menuIndex == 0) _menuIndex = (_menuIndex + step) % _menu.Count;   // 0 번은 돈 줄 — 건물이 아니다
            }
            else if (confirm && _menuIndex < _menu.Count) _menu[_menuIndex].Do();
            else if (cancel) BattleCancel();
            else return false;
            return true;
        }
        if (_bs is not (BattleState.Select or BattleState.Target)) return confirm || cancel || vk is Win32.VK_UP or Win32.VK_DOWN or Win32.VK_LEFT or Win32.VK_RIGHT;
        (int dx, int dy) = vk switch
        {
            Win32.VK_UP => (0, -1), Win32.VK_DOWN => (0, 1), Win32.VK_LEFT => (-1, 0), Win32.VK_RIGHT => (1, 0), _ => (0, 0),
        };
        if (dx != 0 || dy != 0)
        {
            var next = (_cursor.X + dx, _cursor.Y + dy);
            if (_scene.Inside(next.Item1, next.Item2)) { _cursor = next; KeepCursorInView(); PlaySfx(Sound.UiBank, Sound.Cursor); }
            return true;
        }
        if (confirm) { BattleClick(_cursor.X, _cursor.Y, -1, -1); return true; }
        if (cancel)
        {
            // 왼쪽 위 보물상자 목록이 펼쳐져 있으면 Esc · 뒤로는 먼저 그 목록을 접는다(사용자 요청 w-165) — 접혀 있으면 하던 대로
            if (_actor == null && _reach == null && _bs == BattleState.Select && _chestListShown)
            {
                _settings.ShowChests = false;
                _settings.Save();
                PlaySfx(Sound.UiBank, Sound.Cursor);
                return true;
            }
            if (_actor == null && _reach == null && _bs == BattleState.Select) { CursorToNextReady(); return true; }   // 고른 것이 없으면 다음 안 움직인 아군으로(원작)
            BattleCancel();
            return true;
        }
        return false;
    }

    /// <summary>Esc 로 마지막에 간 사람 — 다음 Esc 는 그 다음 사람부터.</summary>
    private Unit? _lastReady;

    /// <summary>Esc 를 거듭 누르면 — 커서가 아직 행동하지 않은 아군을 차례로 옮겨 다닌다(지금 커서 칸 다음 사람부터).</summary>
    private void CursorToNextReady()
    {
        var ready = Controlled.Where(Ready).OrderBy(u => u.Slot).ToList();
        if (ready.Count == 0) return;
        int at = ready.FindIndex(u => (u.X, u.Y) == _cursor);
        // 커서가 아군 칸이 아니면(마우스가 살짝 움직였거나 폰에서 단추를 눌러 커서가 옮겨 갔다) 지난번에 간 사람 다음부터(w-131)
        if (at < 0 && _lastReady != null) at = ready.IndexOf(_lastReady);
        var next = ready[(at + 1) % ready.Count];
        _lastReady = next;
        _cursor = (next.X, next.Y);
        _centerCursor = true;
        PlaySfx(Sound.UiBank, Sound.Cursor);
    }

    /// <summary>커서가 화면 가장자리 두 칸 안으로 들어오면 지도를 민다(마우스로 고를 때는 안 민다).</summary>
    private void KeepCursorInView()
    {
        int mapW = _scene.Width * T, mapH = _scene.Height * T, m = 2 * T;
        int cx = _cursor.X * T, cy = _cursor.Y * T;
        if (mapW > _boardW)
        {
            if (cx - _camX < m) _camX = cx - m;
            if (cx + T - _camX > _boardW - m) _camX = cx + T - _boardW + m;
            _camX = Math.Clamp(_camX, -CamOver, mapW - _boardW + CamOver);
        }
        if (mapH > _boardH)
        {
            if (cy - _camY < m) _camY = cy - m;
            if (cy + T - _camY > _boardH - m) _camY = cy + T - _boardH + m;
            _camY = Math.Clamp(_camY, -CamOver, mapH - _boardH + CamOver);
        }
    }

    /// <summary>오른쪽 단추 · Esc — 한 단계 물린다(걸은 뒤 메뉴면 제자리로 돌아간다).</summary>
    private void BattleCancel()
    {
        switch (_bs)
        {
            case BattleState.Menu when _stage == MenuStage.Over:   // 판정 뒤 메뉴 — 물릴 곳이 없다
                break;
            case BattleState.Menu when _stage == MenuStage.Ask:    // 묻는 메뉴 — 물리면 「아니오」
                _menu[^1].Do();
                break;
            case BattleState.Menu when _stage == MenuStage.Deploy: // 편성 — 물릴 곳이 없다
                break;
            case BattleState.Menu when _stage == MenuStage.ItemPick && _partyEquip:   // 파티 창에서 온 장비 — 파티 창으로
                _partyEquip = false;
                ClearSelection();
                _bs = BattleState.Select;
                OpenParty();
                break;
            case BattleState.Menu when _stage == MenuStage.ItemPick && _actor is { } picker:   // 아이템 창 — 물건 십자 메뉴로
                OpenItemCross(picker);
                break;
            case BattleState.Menu when _stage is MenuStage.Item or MenuStage.ItemCross:   // 가방 — 걸은 뒤 메뉴로
                _menuGlyphs.Clear(); _menuIcons.Clear();
                BackTo(_itemFrom);
                break;
            case BattleState.Menu when _stage == MenuStage.Town:   // 마을 — 한 단계 앞 메뉴로
                _townBack?.Invoke();
                break;
            case BattleState.Menu when _stage == MenuStage.Slots:   // 전황 칸 고르기 — 기록 십자 메뉴로
                OpenRecordMenu();
                break;
            case BattleState.Menu when _stage == MenuStage.Mobile && _mobilePage == 3 && !TouchUi:   // PC 메뉴로 연 에디트 — 폰 메뉴 맨 위가 아니라 닫기(w-128)
                CloseTouchMenu();
                break;
            case BattleState.Menu when _stage == MenuStage.Mobile && _mobilePage > 0:   // 모바일 메뉴의 아래 쪽 — 맨 위로(에디트의 사람 쪽은 에디트로)
                if (_mobilePage is >= SetPlay and <= SetControl) OpenTouchMenu(_mobilePage - SetPlay, 2);   // 설정의 묶음은 묶음 고르기로
                else OpenTouchMenu(0, _mobilePage == 4 ? 3 : 0);
                break;
            case BattleState.Menu when _stage == MenuStage.Mobile:
                CloseTouchMenu();
                break;
            case BattleState.Menu when _actor == null || _stage is MenuStage.System:
                _menu.Clear();
                _bs = BattleState.Select;
                break;
            case BattleState.Menu when _stage == MenuStage.Spell:
                BackTo(_targetFrom);
                break;
            case BattleState.Menu:   // 걸은 뒤 메뉴 — 제자리로 돌아가 다시 갈 칸 고르기
                ReturnToOrigin();
                break;
            case BattleState.Target when _pendingGive >= 0 && _actor is { } giver:   // 건네줄 사람 고르기 — 물건 십자 메뉴로
                _pendingGive = -1;
                _attackTiles.Clear();
                OpenItemCross(giver);
                break;
            case BattleState.Target:
                _pendingSpell = -1;
                _pendingItem = -1;
                ReturnSharedBorrow();   // 남의 소모품을 고르고 물렸으면 임자에게
                ReturnPoolBorrow();     // 공통 가방에서 꺼낸 것은 공통 가방으로
                _teleportWho = null;
                _teleportByItem = false;
                BackTo(_targetFrom);
                break;
            case BattleState.Select:
                ClearSelection();
                break;
        }
    }

    private void ReturnToOrigin()
    {
        if (_actor is not { } u) return;
        (u.X, u.Y) = _origin;
        (u.FromX, u.FromY) = _origin;
        u.Path.Clear();
        u.Walked.Clear();
        u.Step = 1;
        _cursor = (u.X, u.Y);
        BeginMove(u);
    }

    private void BackTo(MenuStage stage)
    {
        if (_actor is not { } u) { ClearSelection(); _bs = BattleState.Select; return; }
        OpenMenu();
    }

    /// <summary>
    /// 아군을 처음 고르면 이동 범위(파랑) · 공격 범위(빨강)만 보인다 — 메뉴는 갈 칸을 한 번 더 눌러야 뜬다(원작: 고르고 → 제자리 결정이면 그 자리 메뉴).
    /// </summary>
    private void BeginMove(Unit u)
    {
        PlaySfx(Sound.UiBank, Sound.Cursor);
        Select(u);
        _choosingMove = true;
        _pendingSpell = -1;
        _menu.Clear();
        _bs = BattleState.Select;
    }

    /// <summary>
    /// 공격(무기가 있고 사거리 안에 적이 있으면) · 마법(걸 대상이 있고 봉쇄가 아니면) · 대기 — 메뉴 단계 stage 에서.
    /// 대기는 원작의 쉬기/조사: 안 움직였으면 쉬어 최대 HP 의 1/5 회복(독 · 마비 빼고, sub_13FD4). 상자 조사는 아직 없다.
    /// </summary>
    private void AddActionItems(Unit u, MenuStage stage)
    {
        var targets = StrikeTargets(u);
        if (targets.Count > 0) _menu.Add(("공격", () => BeginTarget(u, targets.Select(t => (t.X, t.Y)).ToList(), -1, stage), default));
        // 걸은 뒤 마법 — 모드 「아군 법사 이동 후 마법」(기본 켬, w-185 · fb-103), 끄면 걸었으면 마법 없음
        bool walked = stage == MenuStage.AfterMove && (u.X, u.Y) != _origin;
        if (!u.Sealed && (_settings.MoveThenCast || !walked) && CastableSpells(u).Count > 0)
            _menu.Add(("마법", () => OpenSpellMenu(u, stage), default));
        if (u.Bag.Count > 0 || SharedItems(u).Count > 0 || SharedItems(u, ItemMode.Equip).Count > 0) _menu.Add(("물건", () => { _itemFrom = stage; OpenItemCross(u); }, default));
        _menu.Add(("대기", () =>
        {
            if ((u.X, u.Y) == _origin) { _battle.Rest(u); u.Facing = Dir.Down; PlaySfx(Sound.UiBank, Sound.Rest); }   // 안 걸었으면 쉬어 회복 — 쉬는 사람은 앞을 본다
            Commit(u);
            if (_battle.ChestAt(u) is { } chest) { AskChest(u, chest.Index, chest.Hidden); return; }
            ClearSelection();
            AfterPlayerAction();
        }, default));
    }

    /// <summary>쉬고 나서 상자 칸이면 묻는다(sub_190AC) — 「예」면 열고, 아니면 그냥 쉰다. 상자가 사건이면 그 사건을 건다.</summary>
    private void AskChest(Unit u, int k, bool hidden)
    {
        PlaySfx(Sound.UiBank, Sound.Chest);
        // 원작처럼 대화창에 연 사람 얼굴 · 「보석상자 열까요?」(글 421) · 숨은 보물은 「꺼냅니까?」(글 428), YES · NO
        AskBox(hidden ? 428 : 421, u.Icon, () =>
        {
            ClearSelection();
            if (_scene.Chests[k].Kind == 0 && u.Bag.Count >= 8) { AskSwap(u, k); return; }
            var (notes, ev) = _battle.OpenChest(u, k);
            ShowNotices(notes, () => { if (ev >= 0) RunEvent(ev, AfterPlayerAction, u.Slot); else AfterPlayerAction(); });
        }, () => { ClearSelection(); AfterPlayerAction(); });
        _selected = u;
    }

    /// <summary>가방이 찼다 — 원작처럼 바꿀 물건을 고르게 한다(고른 물건은 상자에 남는다).</summary>
    private void AskSwap(Unit u, int k)
    {
        _stage = MenuStage.Ask;
        _menu.Clear();
        _menuGlyphs.Clear(); _menuIcons.Clear();
        _menu.Add(("가방이 가득 — 바꿀 물건을 고르세요", () => { }, default));
        _menuGlyphs[0] = 181 + _scene.Chests[k].Value;
        for (int i = 0; i < u.Bag.Count; i++)
        {
            int slot = i;
            _menuGlyphs[_menu.Count] = 181 + u.Bag[i].Item;
            _menu.Add((u.Bag[i].Equipped ? "(장비) " : "", () =>
            {
                _menuGlyphs.Clear(); _menuIcons.Clear();
                ClearSelection();
                ShowNotices(_battle.SwapChest(u, k, slot), AfterPlayerAction);
            }, default));
        }
        _menu.Add(("바꾸지 않는다", () => { _menuGlyphs.Clear(); _menuIcons.Clear(); ClearSelection(); AfterPlayerAction(); }, default));
        _menuIndex = 1;
        _bs = BattleState.Menu;
    }

    /// <summary>메뉴 줄에 붙일 원본 글꼴 이름(이름 표 줄 번호) — 물건 이름처럼 글자로 없는 것.</summary>
    private readonly Dictionary<int, int> _menuGlyphs = new();

    /// <summary>마법 고르기 — 아는 마법(원작 이름 · MP 표) 가운데 지금 걸 수 있는 것.</summary>
    private void OpenSpellMenu(Unit u, MenuStage from)
    {
        _menu.Clear();
        foreach (int m in CastableSpells(u))
        {
            int spell = m;
            _menu.Add(($"{SpellNames.Of(spell)}  MP {_battle.SpellOf(spell)!.Mp}{SpellPreview(u, spell)}", () => BeginTarget(u, SpellCenters(u, spell), spell, from), default));
        }
        _targetFrom = from;
        _stage = MenuStage.Spell;
        _menuIndex = 0;
        _bs = BattleState.Menu;
    }

    /// <summary>
    /// 마법 메뉴 줄의 예상 — 지금 자리에서 걸 수 있는 사람들에게 줄 피해(회복) 범위, 피해가 없는 마법은 명중 %.
    /// 닿는 사람이 없으면 「닿는 대상 없음」.
    /// </summary>
    private string SpellPreview(Unit u, int spell)
    {
        if (_battle.SpellOf(spell) is not { } s) return "";
        var targets = SpellCenters(u, spell).SelectMany(c => _battle.SpellTargets(u, spell, c)).Distinct().ToList();
        var amounts = targets.Select(t => _battle.Expected(u, spell, t)).OfType<(int Min, int Max, bool Heal)>().ToList();
        if (amounts.Count > 0)
        {
            int lo = amounts.Min(a => a.Min), hi = amounts.Max(a => a.Max);
            string what = amounts[0].Heal ? "회복" : "피해";
            return lo == hi ? $"  {what} {hi}" : $"  {what} {lo}~{hi}";
        }
        if (targets.Count == 0) return "  닿는 대상 없음";
        return s.Hit is > 0 and < 100 ? $"  명중 {s.Hit}%" : "";
    }

    /// <summary>칠 · 걸 칸 고르기 — 무기는 상대가 선 칸, 마법은 가운데 칸(spell ≥ 0). 가까운 칸에 커서.</summary>
    private void BeginTarget(Unit u, List<(int X, int Y)> cells, int spell, MenuStage from)
    {
        _menu.Clear();
        _reach = null;
        _pendingItem = -1;
        _teleportWho = null;
        _pendingSpell = spell;
        _targetFrom = from;
        _attackTiles = cells.ToHashSet();
        var first = cells.OrderBy(c => Math.Abs(c.X - u.X) + Math.Abs(c.Y - u.Y) == 0 && spell >= 0 && cells.Count > 1 ? 99 : Math.Abs(c.X - u.X) + Math.Abs(c.Y - u.Y)).First();
        if (spell >= 0 && BestSpellCenter(u, spell, cells) is { } best) first = best;
        _cursor = first;
        _tapAim = first;
        _centerCursor = true;
        _bs = BattleState.Target;
    }

    /// <summary>폰에서 겨눈 칸 — 이 칸을 한 번 더 탭하면 건다.</summary>
    private (int X, int Y)? _tapAim;

    /// <summary>
    /// 마법을 고르면 커서를 보낼 칸 — 공격은 맞는 쪽 점수의 합이 큰 곳: 줄 피해(남은 HP 까지) + 쓰러뜨리면 덤 + 상대 공격력 − 남은 HP 몫
    /// (곧 HP 가 낮고 · 공격력이 세고 · 이 마법에 크게 맞는 상대). 회복은 잃은 HP 를 가장 많이 채우는 곳. 피해 · 회복이 없는 마법이면 null(가까운 칸).
    /// </summary>
    private (int X, int Y)? BestSpellCenter(Unit u, int spell, List<(int X, int Y)> cells)
    {
        (int X, int Y)? best = null;
        double bestScore = 0;
        foreach (var c in cells)
        {
            double score = 0;
            foreach (var t in _battle.SpellTargets(u, spell, c))
            {
                if (_battle.Expected(u, spell, t) is not { } e) continue;
                int dmg = (e.Min + e.Max) / 2;
                score += e.Heal ? dmg
                    : dmg + (e.Min >= t.Hp ? 100 : 0) + t.Atk - t.Hp / 4.0;
            }
            if (score > bestScore) (best, bestScore) = (c, score);
        }
        return best;
    }

    // ── 시스템 메뉴 — 원작(sub_16F55 · sub_19DF7)처럼 커서 칸 둘레 네 단추, 고르면 원작 글(FDTXT)로 묻고 알린다 ─────

    // ── 차례 넘김 효과(sub_1F1CC · sub_1F30A · sub_1F42D) — FDOTHER 5 의 글 그림(80 PLAYER · 82 ENEMY · 81 PHASE)이 양옆에서 밀려 들어와
    //    가운데 서면, 지도가 모자이크(칸 1 → 16, sub_4EB59)로 굵어지며 어두워지고(sub_11D40), 다시 17 → 1 로 풀린 뒤 글이 양옆으로 빠진다.

    private const int PhasePlayer = 80, PhaseEnemy = 82, PhaseWord = 81;
    private const double PhaseSlide = 0.06, PhaseStep = 0.045;
    private static double PhaseLen => 5 * PhaseSlide + 16 * PhaseStep + 0.25 + 17 * PhaseStep + 5 * PhaseSlide;

    private double _phaseT;
    private int _phaseWho;
    private Action? _phaseAfter;
    private EffectFrames? _phaseArt;
    private bool _phaseArtTried;

    /// <summary>모자이크를 하려면 지도도 CPU 로 찍는다(윈도우는 평소 GPU 지도).</summary>
    private bool PhaseFxOn => _bs == BattleState.Phase || _teleLeg != null && !_mapHi;   // 전송 빛기둥도 지도 색을 표로 바꾼다(고해상도 지도는 흰빛만 겹친다)

    private void LoadPhaseArt()
    {
        if (_phaseArtTried) return;
        _phaseArtTried = true;
        try { _phaseArt = new EffectFrames(_dir, 5, _pal); if (_phaseArt.Count <= PlateDigit + 9) _phaseArt = null; }
        catch (Exception e) when (e is IOException or IndexOutOfRangeException or ArgumentOutOfRangeException) { _phaseArt = null; }
    }

    private void PhaseFx(int who, Action after)
    {
        LoadPhaseArt();
        if (_phaseArt == null) { ShowBanner(who == PhaseEnemy ? $"{Turn}턴 — 적군 차례" : $"{Turn}턴 — 아군 차례", after); return; }
        (_phaseWho, _phaseT, _phaseAfter) = (who, 0, after);
        _bs = BattleState.Phase;
    }

    // ── 차례 판(sub_1A30B, 적 차례가 끝나 차례 수가 오른 뒤) — FDOTHER 5 의 83 ~ 91(「TURN·」 판이 한 줄에서 펼쳐진다)을 (120,84)에 70ms 씩,
    //    일곱째 장부터 차례 수 세 자리(sub_187D6 「%03d」, 6 점 간격)를 판 (51,7)에, 다 펴면 0.5초 쉬고 판이 아래로(+4 · 9 · 16 · 81) 빠진다.
    //    숫자 그림은 원작이 다른 묶음(dword_53A81 의 42+)에서 가져오는데, 같은 글꼴의 FDOTHER 5 의 94 ~ 103 을 쓴다(짐작).

    private const int PhaseTurn = -2, PlateFirst = 83, PlateDigit = 94;
    private const double PlateStep = 0.07, PlateHold = 0.5, PlateDrop = 0.05;
    private static readonly int[] PlateFall = [4, 9, 16, 81];
    private static double PlateLen => 9 * PlateStep + PlateHold + PlateFall.Length * PlateDrop + 0.2;

    /// <summary>「TURN 차례 수」 판을 보인 뒤 after(그림이 없으면 바로).</summary>
    private void TurnPlate(Action after)
    {
        LoadPhaseArt();
        if (_phaseArt == null) { after(); return; }
        (_phaseWho, _phaseT, _phaseAfter) = (PhaseTurn, 0, after);
        _bs = BattleState.Phase;
    }

    private void DrawTurnPlate()
    {
        if (_phaseArt == null) return;
        double t = _phaseT;
        int frame = Math.Min(8, (int)(t / PlateStep)), fall = 0;
        double drop = t - 9 * PlateStep - PlateHold;
        if (drop >= 0) { int k = (int)(drop / PlateDrop); if (k >= PlateFall.Length) return; fall = PlateFall[k]; }
        int s = Math.Clamp(_clientW / 90, 1, Math.Max(1, (int)_zoom)), cx = _clientW / 2, cy = _clientH / 2;   // 판(80점쯤)이 좁은 화면에서 잘리지 않게
        int x = cx + (120 - 160) * s, y = cy + (84 + fall - 100) * s;
        var (pp, pw, ph) = _phaseArt[PlateFirst + frame];
        BlitScaled(pp, pw, ph, x, y, s, 0, 0, _fbW, _fbH);
        if (frame < 7) return;
        string n = Math.Clamp(Turn, 0, 999).ToString("000");
        for (int i = 0; i < n.Length; i++)
        {
            var (dp, dw, dh) = _phaseArt[PlateDigit + n[i] - '0'];
            BlitScaled(dp, dw, dh, x + (51 + 6 * i) * s, y + 7 * s, s, 0, 0, _fbW, _fbH);
        }
    }

    private void DrawPhaseFx()
    {
        if (_phaseArt == null) return;
        if (_phaseWho == PhaseTurn) { DrawTurnPlate(); return; }
        double t = _phaseT;
        int slideIn = 5, block = 1, dark = 0, slideOut = 0;
        if ((t -= 5 * PhaseSlide) < 0) slideIn = (int)((t + 5 * PhaseSlide) / PhaseSlide);   // 0..4 — 밀려 들어오는 중
        else if ((t -= 16 * PhaseStep) < 0) { int n = (int)((t + 16 * PhaseStep) / PhaseStep); block = n + 1; dark = n; }
        else if ((t -= 0.25) < 0) { block = 16; dark = 15; }
        else if ((t -= 17 * PhaseStep) < 0) { int n = 16 - (int)((t + 17 * PhaseStep) / PhaseStep); block = Math.Max(1, n + 1); dark = Math.Max(0, n - 1); }
        else slideOut = Math.Min(5, 1 + (int)(t / PhaseSlide));   // 남은 시간 — 글이 양옆으로 빠진다

        int s = Math.Max(1, (int)_zoom), cx = _clientW / 2, cy = _clientH / 2;
        if (block > 1 || dark > 0) Mosaic(block * s, dark);
        int off = slideIn < 5 ? (4 - slideIn) * 25 : slideOut * 25;   // 원작 sub_1F42D 의 25 점씩
        var (wp, ww, wh) = _phaseArt[_phaseWho];
        var (pp, pw, ph) = _phaseArt[PhaseWord];
        s = Math.Clamp(_clientW / 150, 1, s);   // 글(142점쯤)이 폰 세로 화면에서 양옆이 잘리지 않게(w-222)
        int y = cy + (86 - 100) * s;
        BlitScaled(wp, ww, wh, cx + (89 - 160 - off) * s, y, s, 0, 0, _fbW, _fbH);
        BlitScaled(pp, pw, ph, cx + (169 - 160 + off) * s, y, s, 0, 0, _fbW, _fbH);
    }

    /// <summary>판 전체를 size 점 네모로 뭉개고(네모의 왼쪽 위 점 색), dark/16 만큼 어둡게 — 원작 sub_4EB59 · sub_11D40.</summary>
    private void Mosaic(int size, int dark)
    {
        int keep = 16 - dark * 3 / 4;   // 끝까지 가도 1/4 은 남게(원작 사진처럼 어둑하게)
        for (int by = 0; by < _fbH; by += size)
            for (int bx = 0; bx < _fbW; bx += size)
            {
                uint c = _fb[by * _fbW + bx];
                uint r = (c >> 16 & 255) * (uint)keep / 16, g = (c >> 8 & 255) * (uint)keep / 16, b = (c & 255) * (uint)keep / 16;
                uint d = 0xFF000000 | r << 16 | g << 8 | b;
                for (int y = by; y < Math.Min(_fbH, by + size); y++)
                    Array.Fill(_fb, d, y * _fbW + bx, Math.Min(size, _fbW - bx));
            }
    }

    /// <summary>원작 글 줄(sub_15F84 의 FDTXT 번호 = NameTable 줄) — 묻기 · 알림.</summary>
    private const int TxtAskSave = 410, TxtSaved = 411, TxtNever = 412, TxtAskLoad = 413, TxtWait = 414, TxtAskQuit = 415, TxtRest = 416,
                      TxtAskMarch = 417, TxtMarch = 418, TxtAskEnd = 419, TxtEnd = 420;

    /// <summary>지금 띄운 시스템 단추 그림(위 · 왼쪽 · 오른쪽 · 아래) — 못 고르는 단추도 빨강으로 그리려고.</summary>
    private int[] _sysButtons = [7, 5, 6, 4];

    /// <summary>시스템 십자 메뉴의 가운데 칸 — 연 때의 커서 칸.</summary>
    private (int X, int Y) _sysAt;

    /// <summary>
    /// 빈 칸에서 고르면(sub_16F55, 단추 7 · 5 · 6 · 4) — 위 기록(하위 메뉴), 왼쪽 행군, 오른쪽 설정, 아래 END 턴 끝.
    /// 물리기는 Esc · 오른쪽 단추 · 단추 밖 누르기.
    /// </summary>
    private void OpenSystemMenu()
    {
        PlaySfx(Sound.UiBank, Sound.Menu);   // 메뉴가 뜰 때 원작처럼 소리
        _stage = MenuStage.System;
        _menu.Clear();
        _menuGlyphs.Clear(); _menuIcons.Clear();
        _sysAt = _cursor;   // 십자 단추는 연 자리에 고정
        _sysButtons = [7, 5, 6, 4];
        _menu.Add(("기록", OpenRecordMenu, default));
        if (!_enemyPhase) _menu.Add(("행군", AskMarch, default));
        _menu.Add(("설정", () => { if (TouchUi) OpenTouchMenu(0, 2); else { _menu.Clear(); _bs = BattleState.Select; OpenVolume(); } }, default));   // 폰은 설정 쪽(소리 · 단축키)
        _menu.Add(("턴 끝", () => AskSys(TxtAskEnd, () => SysBanner(TxtEnd, "예. 이번 차례 끝냅니다.", EndPlayerTurn)), default));
        _menuIndex = 0;   // 원작 sub_16F55 처럼 처음 고른 것은 위 「기록」(저장 · 불러오기로 곧바로, 카페 제보 w-110)
        _bs = BattleState.Menu;
    }

    /// <summary>기록 하위 메뉴(sub_19DF7, 단추 12 · 13 · 14 · 15) — 위 지도, 왼쪽 전황 기록, 오른쪽 전황 부르기(기록이 없으면 빨강), 아래 전장 이탈.</summary>
    private void OpenRecordMenu()
    {
        PlaySfx(Sound.UiBank, Sound.Menu);
        _stage = MenuStage.System;
        _menu.Clear();
        _sysButtons = [12, 13, 14, 15];
        _menu.Add(("지도 보기", () =>
        {
            if (TouchUi) (_touchMiniOpen, _touchMiniBig) = (true, true);   // 폰 미니맵은 따로 — 「지도」 단추처럼 화면 가득(fb-100)
            else { _settings.ShowMinimap = true; _settings.Save(); }
            _menu.Clear(); _bs = BattleState.Select;
        }, default));
        // 전황은 여러 칸(사용자 요청 — 창세기전3 파트2 처럼): 기록 · 부르기 모두 칸을 고른다. 부르기에는 자동저장(최근 3턴)도
        if (!_enemyPhase) _menu.Add(("전황 기록", () => OpenBattleSlots(save: true), default));
        if (!_enemyPhase && ContinueSlots().Count > 0) _menu.Add(("전황 부르기", OpenLoadFromGame, default));
        _menu.Add(("전장 이탈", () => AskSys(TxtAskQuit, () => SysBanner(TxtRest, "그럼 쉬세요.", ToTitle)), default));
        _menuIndex = 0;
        _bs = BattleState.Menu;
    }

    /// <summary>원작 글로 묻는다(sub_16559 · sub_19953) — 대화창에 YES · NO, 「예」면 yes, 「아니오」 · 물리기면 「그럼 됐습니다.」.</summary>
    private void AskSys(int line, Action yes)
    {
        PlaySfx(Sound.UiBank, Sound.Menu);
        // 얼굴은 원작처럼(sub_1956B) — 행군은 우리 편 첫 사람, 나머지는 0x4B 번 얼굴
        int face = line == TxtAskMarch ? Controlled.OrderBy(u => u.Slot).FirstOrDefault()?.Icon ?? -1 : 0x4B;
        AskBox(line, face, yes, () => SysBanner(TxtNever, "그럼 됐습니다.", () => _bs = BattleState.Select));
    }

    // ── 묻는 대화창 — 원작(sub_16559 · sub_19953)처럼 아래 파란 창에 얼굴 · 원작 글 한 줄 · 오른쪽 아래 YES · NO 단추(FDOTHER 2 의 16 · 17) ──

    private int _askLine = -1, _askFace = -1;

    /// <summary>원작 글 줄이 없는 질문(버리기 같은)의 우리 글.</summary>
    private string _askText = "";

    /// <summary>원작 글 line 으로 묻는다 — face 는 얼굴 그림(캐릭터 번호, 없으면 -1). 물리기(Esc · 오른쪽 단추)는 「NO」.</summary>
    private void AskBox(int line, int face, Action yes, Action no)
    {
        _stage = MenuStage.Ask;
        _menu.Clear();
        _menuGlyphs.Clear(); _menuIcons.Clear();
        (_askLine, _askFace, _askText) = (line, face, "");
        _askOpen = true;
        _menu.Add(("예", () => { _askOpen = false; _menu.Clear(); yes(); }, default));
        _menu.Add(("아니오", () => { _askOpen = false; _menu.Clear(); no(); }, default));
        _menuIndex = 0;
        _bs = BattleState.Menu;
    }

    private bool _askOpen;
    private bool AskBoxOpen => _bs == BattleState.Menu && _stage == MenuStage.Ask && _askOpen && _menu.Count == 2;

    private void DrawAskBox()
    {
        var faces = _askFace >= 0 ? Face(_askFace) : null;
        _names ??= TryNames();
        var codes = _askLine >= 0 ? _names?.Line(_askLine) ?? [] : [];
        int g = Math.Max(2, HudZoom), faceW = 0, faceH = 0, boxW = 0, boxH = 0;
        for (; g >= 1; g--)
        {
            faceW = faces is { Count: > 0 } ? faces[0].W * g : 0;
            faceH = faces is { Count: > 0 } ? faces[0].H * g : 0;
            boxW = Math.Min(_clientW - 40, Math.Max(faceW + Font16.Size * g * 16 + 80, _clientW * 2 / 3));
            boxH = Math.Max(faceH + 40, (Font16.Size + 4) * g * 3 + 70);
            int textW = (_askLine >= 0 ? codes.Length * Font16.Size * g : Text.Render(_askText, Math.Max(14, Font16.Size * g * 3 / 4), 0xFFFFFFFF).W) + faceW + 92;
            if (boxH <= _clientH - 32 && textW <= boxW) break;   // 세로 화면처럼 좁으면 글이 창에 들어가게 줄인다
        }
        g = Math.Max(1, g);
        int bx = (_clientW - boxW) / 2, by = _clientH - boxH - 16;
        FillRect(bx, by, boxW, boxH, 0xFF28458A);
        FillRect(bx, by, boxW, 3, 0xFF8090C0);
        FillRect(bx, by + boxH - 3, boxW, 3, 0xFF8090C0);
        FillRect(bx, by, 3, boxH, 0xFF8090C0);
        FillRect(bx + boxW - 3, by, 3, boxH, 0xFF8090C0);
        int textX = bx + 24;
        if (faces is { Count: > 0 })
        {
            var f = faces[0];
            BlitFrame(f.Px, f.W, f.H, bx + 20, by + (boxH - faceH) / 2, g, false, 0, 0, (0, 0, _clientW, _clientH));
            textX = bx + 20 + faceW + 24;
        }
        _font ??= TryFont();
        int x = textX, glyph = Font16.Size * g;
        foreach (int c in codes) { DrawGlyph(c, x, by + 24, g); x += glyph; }
        if (_askLine < 0 && _askText.Length > 0) DrawText(Text.Render(_askText, Math.Max(14, glyph * 3 / 4), 0xFFFFFFFF), textX, by + 24);

        // YES · NO — 고른 단추는 반짝임 장(원작 sub_17898 처럼 4틱마다)
        if (!_buttonsTried)
        {
            _buttonsTried = true;
            try { _buttons = new Buttons(_dir, _pal); }
            catch (Exception e) when (e is IOException or IndexOutOfRangeException or ArgumentOutOfRangeException) { _buttons = null; }
        }
        int blink = (int)(_time * 18.2 / 4) & 1, right = bx + boxW - 24;
        for (int i = 1; i >= 0; i--)
        {
            int b = i == 0 ? 16 : 17;
            (int X, int Y, int W, int H) rect;
            if (_buttons is { Count: > 3 * 17 + 1 } bank)
            {
                var (px, w, h) = bank.Frame(b, red: false, i == _menuIndex ? blink : 0);
                int bs = TouchUi ? Math.Max(g, Math.Max(3, HudZoom)) : g;   // 폰은 단추를 글 배율과 따로 크게 — 세로 화면에서 글을 줄여도 손가락으로 누르기 쉽게(사용자 요청)
                rect = (right - w * bs, by + boxH - 16 - h * bs, w * bs, h * bs);
                BlitScaled(px, w, h, rect.X, rect.Y, bs, 0, 0, _fbW, _fbH);
            }
            else
            {
                var t = Text.Render(i == 0 ? "YES" : "NO!", Math.Max(14, glyph * 3 / 4), i == _menuIndex ? 0xFFFFE070 : 0xFFFFFFFF);
                rect = (right - t.W - 16, by + boxH - 16 - t.H - 8, t.W + 16, t.H + 8);
                FillRect(rect.X, rect.Y, rect.W, rect.H, i == _menuIndex ? 0xFF405090u : 0xFF203060u);
                DrawText(t, rect.X + 8, rect.Y + 4);
            }
            if (_mouseMoved && _mouseX >= rect.X && _mouseY >= rect.Y && _mouseX < rect.X + rect.W && _mouseY < rect.Y + rect.H) _menuIndex = i;
            _menu[i] = (_menu[i].Label, _menu[i].Do, rect);
            right = rect.X - 6 * Math.Max(g, TouchUi ? 3 : g);
        }
    }

    private NameTable? TryNames()
    {
        try { return new NameTable(_dir); }
        catch (Exception e) when (e is IOException or IndexOutOfRangeException or ArgumentOutOfRangeException) { return null; }
    }

    private Font16? TryFont()
    {
        try { return new Font16(_dir); }
        catch (Exception e) when (e is IOException or IndexOutOfRangeException or ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>원작 글 한 줄을 잠깐 띄운다(sub_15F84 + 0xC8 쉼) — 글꼴이 없으면 같은 뜻의 우리 글.</summary>
    private void SysBanner(int line, string fallback, Action after)
    {
        bool glyph = NameImage(line, 2, 0xFFFFE070) != null;
        ShowBanner(glyph ? "" : fallback, after, 0.8);
        _bannerName = glyph ? line : -1;
    }

    /// <summary>
    /// 행군(sub_16F55 의 왼쪽 단추) — 아직 안 움직인 우리 편이 배열 차례로 하나씩 커서 칸 쪽으로 걷고(sub_14B78, 치지는 않는다),
    /// 멈춘 칸의 땅 사건이 일어난 뒤 끝냄 표시 — 다 걸으면 이번 차례를 끝낸다(sub_1A30B).
    /// </summary>
    private void StartMarch()
    {
        _marchOrder.Clear();
        _marchOrder.AddRange(Controlled.Where(u => !u.Acted && !u.Paralyzed).OrderBy(u => u.Slot));
        _marchNow = null;
        _bs = BattleState.March;
    }

    /// <summary>
    /// 행군할까 묻는다 — 목표는 메뉴를 연 칸으로 여기서 정한다. 전에는 「전원 행군합니다」 알림이 끝날 때의 커서 칸이라, 알림을 넘기려고
    /// 누른 칸(또는 마우스가 지나간 칸)으로 가 버렸다(버그 리포트 #31). 묻는 동안 그 칸이 창에 안 가리게 화면 위쪽에 보인다.
    /// </summary>
    private void AskMarch()
    {
        _marchGoal = _cursor = _sysAt;
        int mw = _scene.Width * T, mh = _scene.Height * T;
        if (mw > _boardW) _camX = Math.Clamp(_marchGoal.X * T + T / 2 - _boardW / 2, -CamOver, mw - _boardW + CamOver);
        if (mh > _boardH) _camY = Math.Clamp(_marchGoal.Y * T + T / 2 - _boardH / 4, -CamOver, mh - _boardH + CamOver);
        AskSys(TxtAskMarch, () => SysBanner(TxtMarch, "전원 행군합니다.", StartMarch));
    }

    private (int X, int Y) _marchGoal;
    private readonly List<Unit> _marchOrder = new();
    private Unit? _marchNow;

    private void MarchTick()
    {
        if (_marchNow is { } m)
        {
            if (m.Moving || m.Path.Count > 0) return;
            _marchNow = null;
            _bs = BattleState.None;
            GroundCheck(m, () => { if (!CheckOver()) _bs = BattleState.March; });
            return;
        }
        while (_marchOrder.Count > 0)
        {
            var u = _marchOrder[0];
            _marchOrder.RemoveAt(0);
            if (u.Hp <= 0 || u.Acted) continue;
            u.Acted = true;
            var path = new BattleAi(_battle).MarchPath(u, _marchGoal);
            if (path.Count == 0) continue;
            foreach (var c in path) u.Path.Enqueue(c);
            _selected = u;
            _cursor = (u.X, u.Y);
            _marchNow = u;
            return;
        }
        _cursor = _marchGoal;
        EndPlayerTurn();
    }

    /// <summary>갈 칸(제자리도)을 정한 뒤 메뉴 — 공격 · 마법 · 물건 · 쉬기(취소하면 제자리로 돌아가 다시 갈 칸 고르기).</summary>
    private void OpenMenu()
    {
        var u = _actor!;
        PlaySfx(Sound.UiBank, Sound.Menu);
        _choosingMove = false;
        _menu.Clear();
        _reach = null;
        _attackTiles.Clear();
        _bs = BattleState.Menu;   // 메뉴를 채우기 전에 — 걸음을 마친 직후(None)면 InBattle 이 아니라서 공통 가방이 빈 것으로 보였다(버그 리포트 #45)
        AddActionItems(u, MenuStage.AfterMove);
        _stage = MenuStage.AfterMove;
        _menuIndex = 0;
    }

    /// <summary>명령을 정해 차례를 끝낸 우리 편 — 행동이 다 끝나면 그 자리의 땅 칸 사건을 본다.</summary>
    private Unit? _groundActor;

    /// <summary>우리 편이 명령을 정했다(행동 끝 표시) — 끝난 뒤 <see cref="AfterPlayerAction"/> 가 땅 칸 사건을 본다.</summary>
    private void Commit(Unit u)
    {
        u.Acted = true;
        _groundActor = u;
    }

    /// <summary>
    /// 우리 편 한 사람의 행동이 끝났다. 원작(sub_18890)처럼 명령(공격 · 마법 · 물건 · 대기)을 고른 뒤 선 자리의 땅 칸 사건을 건다 —
    /// 걷지 않고 제자리에서 골라도(13장 용자훈장: 사울이 그 칸에서 휴식, 버그 리포트 #8). 걸어서 지나간 칸의 사건도 이때.
    /// </summary>
    private void AfterPlayerAction()
    {
        if (_groundActor is { } g)
        {
            _groundActor = null;
            if (g.Hp > 0 && !CheckOver()) { _bs = BattleState.None; GroundCheck(g, AfterPlayerAction); return; }
            g.Walked.Clear();
        }
        if (CheckOver()) return;
        _bs = BattleState.Select;
        if (!Controlled.Any(u => !u.Acted && !u.Paralyzed)) EndPlayerTurn();   // 남은 우리 편이 없거나 모두 마비(sub_13565)
    }


    // ── 공격 · 컷인 ───────────────────────────────────────────────────────────

    /// <summary>
    /// a 가 d 를 친다 — 보통 공격은 칠 횟수(1, 3% 로 2, 무기 특수 3 이면 하나 더)만큼, 상대가 쓰러지면 멈추고,
    /// 다 친 뒤 d 가 되받아칠 수 있으면(바로 옆 · 최소 사거리 1 · 마비 아님) 한 번(그 안에서 다시 두 번 치기 판정). 다 끝나면 after.
    /// </summary>
    private void Attack(Unit a, Unit d, Action after)
    {
        if (a != d)
        {
            a.Facing = FaceTo(a, d);
            d.Facing = FaceTo(d, a);
        }
        BeginStrikes(after);
        for (int n = _battle.StrikeCount(a); n > 0; n--) _strikes.Enqueue(new Hit(a, d));
        _counter = (d, a);
        NextStrike();
    }

    private void BeginStrikes(Action after)
    {
        _strikes.Clear();
        _fallen.Clear();
        _strikeNotes.Clear();
        _spellResults.Clear();
        _groupExp = null;
        _counter = null;
        _castSpell = -1;
        _castCaster = null;
        _castShown = false;
        _afterStrikes = after;
    }

    /// <summary>
    /// 마법을 건다 — MP 를 빼고(물건으로 쓰면 안 뺀다), 가운데 칸 둘레 범위 안 대상마다 컷인 한 번씩. 다 끝나면 마법 경험(우리 편만) 뒤 after.
    /// </summary>
    /// <param name="targets">물건으로 거는 마법이면 물건의 범위로 고른 대상(원작 sub_20C6F 는 물건 쪽 대상 목록에 그 마법을 건다). null 이면 마법 범위.</param>
    private void CastSpell(Unit caster, int spell, (int X, int Y) center, Action after, bool fromItem = false, List<Unit>? targets = null)
    {
        if (center != (caster.X, caster.Y)) caster.Facing = DirOf(center.X - caster.X, center.Y - caster.Y);
        if (!fromItem) _battle.PayMp(caster, spell);
        BeginStrikes(after);
        if (!fromItem) (_castSpell, _castCaster) = (spell, caster);   // 물건으로 쓴 마법은 경험이 없다
        targets ??= _battle.SpellTargets(caster, spell, center);
        if (IsSummon(spell) && targets.Count > 0) { CastSummon(caster, spell, targets); return; }   // 소환은 연출 한 번에 대상 모두(GameWindow.Summon.cs)
        foreach (var t in targets) _strikes.Enqueue(new Hit(caster, t, spell));
        // 원작이 지도에서 보이는 마법이면 대상 칸들 위에 그림을 먼저(FDOTHER 6)
        _strikeOnMap = MapSpell(caster, spell);
        if (_strikeOnMap) PlaySpellFx(spell, targets.Select(t => (t.X, t.Y)), NextStrike);
        else NextStrike();
    }

    /// <summary>
    /// 물건을 쓴다(컴퓨터 · 우리 편) — 회복(쓰임 5 닳음 · 13 안 닳음)은 원작 sub_211A4 처럼 전투 화면 없이 지도에서:
    /// 대상 칸들 위에 마법 13 칸의 그림(FDOTHER 6 의 57~63 장, 소리 12 — sub_1C4CC(…, 13, …)) → 대상 번쩍임(sub_1C2DA) →
    /// 대상마다 수치의 90~99.9% 회복(sub_1C916) · 머리 위 숫자(sub_1E0DB(…, 105, …)). 회복술(sub_21AD9)이 앞에 두는 소리 11 · 빛 기둥(sub_21EB1)은 없다.
    /// 그림은 편집기의 회복술 바깥 이펙트(holy-heal) 짝을 타지 않고 늘 원작 것. 20 · 21 · 24 는 그 마법을 MP 없이, 대상은 마법 범위가 아니라 물건의 범위(+18)로. 경험은 없다.
    /// ai 면 컴퓨터가 쓰는 길(sub_15055) — 쓰는 거리 16 이상(광속포)은 쓰는 사람에게서 뻗는 한 줄.
    /// </summary>
    private void UseItem(Unit u, int slot, (int X, int Y) center, Action after, bool ai = false)
    {
        if (_tables == null || slot < 0 || slot >= u.Bag.Count) { after(); return; }
        var it = _tables.Items[u.Bag[slot].Item];
        var targets = _ai.ItemTargets(u, it, center, ai).ToList();
        if (it.Use is 20 or 21 or 24) { CastSpell(u, it.UseValue, center, after, fromItem: true, targets: targets); return; }
        if (it.Use == 5) u.Bag.RemoveAt(slot);
        BeginStrikes(after);
        foreach (var t in targets) _strikes.Enqueue(new Hit(u, t, Heal: it.UseValue));
        // 원작 sub_211A4 — 지도 위 원작 그림(0.14.65 는 PlaySpellFx 가 회복술 짝 holy-heal 로 바꿔 그려 회복술 이펙트로 보였다, fb-104 는 전투 화면으로 되돌렸었다)
        _strikeOnMap = targets.Count > 0;
        if (_strikeOnMap)
            PlaySpellFx(13, targets.Select(t => (t.X, t.Y)), () => PlayTargetFlash(targets, NextStrike), originalArt: true);
        else NextStrike();
    }

    private static Dir FaceTo(Unit a, Unit b)
    {
        int dx = b.X - a.X, dy = b.Y - a.Y;
        return Math.Abs(dx) >= Math.Abs(dy) ? (dx < 0 ? Dir.Left : Dir.Right) : (dy < 0 ? Dir.Up : Dir.Down);
    }

    private void NextStrike()
    {
        while (true)
        {
            if (_strikes.TryDequeue(out _strike))
            {
                // 친 쪽이나 맞을 쪽이 쓰러졌으면 남은 치기는 없다
                if (_strike.A.Hp <= 0 || _strike.D.Hp <= 0) continue;
                BeginStrike();
                return;
            }
            FlushExp();
            if (_counter is { } pair)
            {
                var (d, a) = pair;
                _counter = null;
                if (_battle.CanCounter(d, a))
                {
                    for (int n = _battle.StrikeCount(d); n > 0; n--) _strikes.Enqueue(new Hit(d, a));
                    continue;
                }
            }
            break;
        }
        // 다 쳤다 — 마법 경험, 쓰러진 사람의 떨굼(쓰러뜨린 사람마다), 레벨업 · 독 알림 뒤 다음으로
        _bs = BattleState.Select;
        _strikeOnMap = false;
        _sfx = null;   // 전투 화면 마법 효과는 전투 화면과 함께 끝난다 — 남으면 지도에서 탭이 빨리 감기에 먹힌다(버그 리포트 #4)
        if (_castSpell >= 0 && _castCaster != null)
            _strikeNotes.AddRange(_battle.GainExp(_castCaster, _battle.SpellExp(_castCaster, _castSpell, _spellResults)));
        _castSpell = -1;
        var notes = new List<Notice>(_strikeNotes);
        var full = new List<(Unit Who, int Item)>();
        foreach (var group in _fallen.GroupBy(f => f.Killer))
            notes.AddRange(_battle.Drops(group.Select(f => f.Dead), group.Key, full, _settings.SharedBag));
        var dead = _fallen.Select(f => f.Dead).ToList();
        _strikeNotes.Clear();
        _fallen.Clear();
        var after = _afterStrikes;
        _afterStrikes = null;
        // 쓰러진 사람은 빙글 돌다 펑(sub_1DB65) 한 뒤 알림
        ShowPops(() => PlayDeathFx(dead, () => ShowNotices(notes, () => AskDropSwaps(full, 0, () => { _bs = BattleState.Select; after?.Invoke(); }))));
    }

    /// <summary>
    /// 떨굼을 받을 가방이 찼다 — 원작처럼 버릴 물건을 고르게 한다(고른 물건은 버리고 떨군 물건을 그 칸에). 「바꾸지 않는다」면 떨군 물건을 버린다.
    /// </summary>
    private void AskDropSwaps(List<(Unit Who, int Item)> full, int i, Action done)
    {
        if (i >= full.Count) { done(); return; }
        var (u, item) = full[i];
        void Next() { _menuGlyphs.Clear(); _menuIcons.Clear(); ClearSelection(); AskDropSwaps(full, i + 1, done); }
        _stage = MenuStage.Ask;
        _menu.Clear();
        _menuGlyphs.Clear(); _menuIcons.Clear();
        // 이름은 글자로 — 원본 글꼴 그림 이름은 판본(곡우 등)에 따라 안 나와 목록이 빈칸이었다(w-87)
        _menu.Add(($"가방이 가득 — {GameNames.Item(item)} 대신 버릴 물건을 고르세요", () => { }, default));
        for (int k = 0; k < u.Bag.Count; k++)
        {
            int slot = k;
            _menu.Add(((u.Bag[k].Equipped ? "(장비) " : "") + GameNames.Item(u.Bag[k].Item), () =>
            {
                var notes = _battle.SwapDrop(u, item, slot);
                _menuGlyphs.Clear(); _menuIcons.Clear(); ClearSelection();
                ShowNotices(notes, () => AskDropSwaps(full, i + 1, done));
            }, default));
        }
        _menu.Add(($"받지 않고 버림 — {GameNames.Item(item)}", Next, default));
        _menuIndex = 1;
        _selected = u;
        _bs = BattleState.Menu;
    }

    /// <summary>한 사람의 치기가 끝났다 — 모은 경험을 넣고(sub_1E292) 레벨업 알림.</summary>
    private void FlushExp()
    {
        if (_groupExp is not { } g) return;
        var (who, exp) = g;
        _groupExp = null;
        _strikeNotes.AddRange(_battle.GainExp(who, exp));
    }

    private void BeginStrike()
    {
        // 무리가 바뀌면(되받아치기) 앞 무리의 경험을 먼저
        if (_groupExp is { } g && g.Who != _strike.A) FlushExp();
        // 마법 · 물건은 셋째 모션(FIGANI 3c+2 — 마법 몸짓, 17 캐릭터만 있다), 없으면 공격 모션
        var skill = _strike.Magic ? MotionOf(_strike.A.Icon, 2) : null;
        _strikeMotion = skill ?? MotionOf(_strike.A.Icon, 1);
        // 필살기 모션 나누기(모드 「몸짓 · 이펙트 따로」, w-160) — 몸짓 끝 컷, 나누지 않으면 -1
        _strikeBodyEnd = skill != null && _settings.SplitSkillMotion ? MotionSplit.BodyEnd(_dir, _strike.A.Icon, skill.Frames.Count) : -1;
        SetupSkillSheet();
        _strikeFriendly = _strike.Heal > 0
                          || _strike.Spell >= 0 && _battle.SpellOf(_strike.Spell) is { Side: not 0 };
        // 범위 마법의 둘째 대상부터는 쓰는 사람 몸짓을 되풀이하지 않는다(버그 리포트 #24)
        _strikeStart = _castShown && _strike.Magic ? FollowStart() : 0;
        (_strikeFrame, _strikeHeld) = (_strikeStart, 0);
        _strikeSounded = -1;
        _strikeClock = 0;
        _strikeTail = 0;
        _strikeDamage = -1;
        (_strikeHitsSeen, _strikeLastFrame) = (0, -1);
        _strikeMiss = _strikeCrit = false;
        if (StrikeOffScreen)
        {
            // 지도 위 마법 · 적 공격 장면 건너뛰기(모드) — 원작처럼 전투 화면 없이 그 자리에서 셈하고 알림만
            FrameSound();
            ResolveStrike();
            var d = _strike.D;
            // 원작처럼 맞은 사람 머리 위에 숫자(오른 · 채운 값 / 피해) · MISS — 다 치고 한꺼번에 튀어 오른다(w-118)
            if (_strikeMiss) AddMiss(d);
            else if (_strikeDamage > 0) AddPop(d, _strikeDamage, damage: !_strikeFriendly);
            NextStrike();
            return;
        }
        _bs = BattleState.CutIn;
        if (_castShown && _strike is { Magic: true, Skill: false })
        {
            // 몸짓 없이 곧바로 이 대상에게 — 쓰는 사람이 한 틀 비치지 않게 여기서 셈한다. 몸짓 소리도 다시 내지 않는다
            _strikeSounded = _strikeFrame;
            FirstHit();
        }
        else FrameSound();
        _castShown |= _strike.Magic;
    }

    /// <summary>
    /// 범위 마법의 둘째 대상부터 모션을 틀 첫 컷 — 원작은 몸짓을 한 번만 하고 대상만 바꿔 가며 효과를 보인다(sub_2FF01).
    /// 마법은 마지막 컷(쓰는 사람은 안 보인다), 기술(sub_2CF30)은 모션의 나눔 컷부터(바꿔 끼운 이펙트가 있으면 그 이펙트 처음부터).
    /// </summary>
    private int FollowStart()
    {
        if (_strikeMotion is not { } m) return _strike.Skill ? 0 : 7;   // 모션이 없으면 8컷으로 센다(CutInTick)
        if (!_strike.Skill) return m.Frames.Count - 1;
        if (_skillSheet != null) return Math.Min(_strikeBodyEnd + 1, m.Frames.Count - 1);
        return m.Split > 0 && m.Split < m.Frames.Count ? m.Split : 0;
    }

    /// <summary>맞는 컷에 닿았다 — 셈하고 나눠 보이기를 시작한다.</summary>
    private void FirstHit()
    {
        int before = _strike.D.Hp;
        ResolveStrike();
        (_strikeHpBefore, _strikeHitsSeen, _strikeLastFrame) = (before, 1, _strikeFrame);
    }

    /// <summary>승리 뒤 함수가 도는 중 — 그동안 다시 판정하지 않는다.</summary>
    private bool _victoryRunning;

    /// <summary>지금 치기들이 지도 위 마법인가(전투 화면을 안 띄운다).</summary>
    private bool _strikeOnMap;

    /// <summary>이 치기를 전투 화면 없이 지도에서 셈하나 — 지도 위 마법이거나, 모드 「적 공격 장면 건너뛰기」의 적 차례.</summary>
    private bool StrikeOffScreen => _strikeOnMap || _settings.SkipEnemyFights && _enemyPhase;

    private int _strikeSounded = -1;

    /// <summary>모션 컷이 바뀌면 그 컷의 소리(컷 +5, 머리 [4] 의 묶음 FDOTHER 48~53)를 한 번.</summary>
    private void FrameSound()
    {
        if (_strikeMotion is not { SoundEntry: >= 0 } m || _strikeFrame == _strikeSounded || _strikeFrame >= m.Frames.Count) return;
        _strikeSounded = _strikeFrame;
        if (m.Frames[_strikeFrame].Sound is var s and > 0) PlaySfx(m.SoundEntry, s);
    }

    /// <summary>
    /// 이 장면에 나오는 사람(지금 선 사람 · 명단 전체 — 사건으로 나오는 무리도 SpawnPhase 가 이 명단에서 꺼낸다)의 모션만 장면을 열 때 읽는다(사용자 요청 — 큰 버전은 싸움 중 처음 칠 때마다 끊겼다).
    /// 장면을 열 때 조금 기다리는 대신 싸움 중에는 안 읽는다. 명단에 없는 사람은 <see cref="MotionOf"/> 가 쓸 때 읽는다.
    /// </summary>
    private void PreloadMotions()
    {
        int figures = Dat.Count(Path.Combine(_dir, "FIGANI.DAT"));
        var icons = _scene.Units.Select(u => u.Icon)
            .Concat(_scene.Roster.Select(e => CharacterNames.SpriteOf(e.Icon, _scene.RoyalsMoved))).Distinct()
            .Where(i => i >= 0 && 3 * i + 2 < figures).ToList();   // 명단에는 그림 번호 없는 줄도 있다
        if (icons.Count == 0) return;
        MotionOf(icons[0], 0);   // 첫 하나는 혼자 — 모션 폴더 · 고르기 표를 채운 뒤 나머지를 나눠서
        var read = new System.Collections.Concurrent.ConcurrentDictionary<int, Motion?>();
        var dir = _dir;
        var pal = _pal;
        Parallel.ForEach(icons.SelectMany(i => new[] { i * 4, i * 4 + 1, i * 4 + 2 }), key =>
        {
            try { read[key] = Motion.Load(dir, key / 4, key % 4, pal); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or IndexOutOfRangeException or ArgumentOutOfRangeException) { }   // 못 읽은 것은 쓸 때 다시
        });
        foreach (var (key, m) in read)
        {
            _motions[key] = m;
            if (key % 4 == 0) _stands[key / 4] = m;   // 맞는 쪽 서기 모션은 따로 찾는다
        }
    }

    private Motion? MotionOf(int icon, int kind)
    {
        if (_motions.TryGetValue(icon * 4 + kind, out var m)) return m;
        try { m = Motion.Load(_dir, icon, kind, _pal); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException) { m = null; }
        return _motions[icon * 4 + kind] = m;
    }

    /// <summary>나눠 보이기 — 친 앞의 HP · 지난 맞는 컷 수 · 마지막으로 본 컷.</summary>
    private int _strikeHpBefore, _strikeHitsSeen, _strikeLastFrame = -1;

    /// <summary>이 모션의 맞는 컷 수(무기 치기 · 기술만 나눈다 — 원작 sub_2CF30, 마법 · 회복은 한 번에).</summary>
    private int StrikeHits => _strike.Spell >= 0 && !_strike.Skill || _strike.Heal > 0 || _strikeMotion == null ? 1 : Math.Max(1, _strikeMotion.Frames.Skip(_strikeStart).Count(f => f.Hit != 0));

    /// <summary>지금까지 보인 피해 — 맞는 컷마다 몫을 더하고 마지막 컷에서 다 보인다(셈은 첫 맞는 컷에 한 번, 원작과 같은 합).</summary>
    private int ShownDamage => _strikeDamage <= 0 ? _strikeDamage : _strikeHitsSeen >= StrikeHits ? _strikeDamage : _strikeDamage * _strikeHitsSeen / StrikeHits;

    /// <summary>맞는 쪽 정보 창에 보일 HP.</summary>
    private int ShownHp(Unit d) => _strikeDamage > 0 && !_strikeFriendly && !_strikeMiss ? Math.Max(d.Hp, _strikeHpBefore - ShownDamage) : d.Hp;

    /// <summary>맞는 컷 — 원작 식으로 한 번 치기 · 마법 · 물건을 셈해 HP 를 바꾼다.</summary>
    private void ResolveStrike()
    {
        var (a, d) = (_strike.A, _strike.D);
        if (_strike.Spell >= 0)
        {
            var r = _battle.CastOn(a, _strike.Spell, d);
            _spellResults.Add(r);
            _strikeDamage = r.Amount;
            _strikeMiss = !r.Hit;
            // 전투 화면 마법 효과(0~8) — 전투 화면을 띄울 때만. 「적 공격 장면 건너뛰기」로 지도에서 셈할 때 켜면 효과를 돌릴 화면(CutInTick)이 없어
            // 끝나지 않고 남아, 마법이 도는 중으로 보여 탭 · 화면 단추가 모두 빨리 감기에 먹혔다(버그 리포트 #4 — 지도 끌기만 됨)
            if (!StrikeOffScreen && r.Hit) StartSpellFx(_strike.Spell, a.Team == 0);
            if (r.Hit && r.Note != null && !_strikeOnMap) _strikeNotes.Add(new Notice(r.Note, Battle.NameLine(d)));   // 지도 위 마법은 머리 위 숫자로(w-118)
        }
        else if (_strike.Heal > 0)
        {
            _strikeDamage = _battle.HealBy(d, _strike.Heal).Amount;
        }
        else
        {
            var r = _battle.Strike(a, d);
            _strikeDamage = r.Damage;
            _strikeMiss = !r.Hit;
            _strikeCrit = r.Critical;
            if (r.Poisoned) _strikeNotes.Add(new Notice(" 독에 걸림", Battle.NameLine(d)));
            if (a.Team == 2) _groupExp = (a, _battle.AttackExp(a, d, r.Damage));
        }
        if (d.Hp <= 0) _fallen.Add((d, a));
    }

    private void CutInTick(double dt)
    {
        if (SummonTick(dt)) return;
        if (_strikeDamage >= 0)
        {
            // 맞은 뒤 — 모션 끝까지 돌리고 조금 쉬었다 넘어간다
            _strikeTail += dt;
        }
        _strikeClock += dt * (_strike.Magic ? SpellRate : StrikeRate);   // 마법이면 쓰는 사람 몸짓도 마법 속도 배율로
        int frames = _strikeMotion?.Frames.Count ?? 8;
        while (_strikeClock >= FigTick)
        {
            _strikeClock -= FigTick;
            int hold = _strikeMotion?.Frames[_strikeFrame].Hold ?? 2;
            if (_skillSheet != null && _strikeFrame > _strikeBodyEnd) hold = Math.Max(1, (int)Math.Round(hold * _skillStretch));   // 바꿔 끼운 이펙트 길이만큼
            if (++_strikeHeld < hold) continue;
            _strikeHeld = 0;
            if (_strikeFrame < frames - 1) _strikeFrame++;
        }
        if (_skillSheet != null && _strikeFrame > _strikeBodyEnd) _skillMs += dt * (_strike.Magic ? SpellRate : StrikeRate) * 1000 * _skillSpeed;
        FrameSound();
        SpellFxTick(dt);
        bool hitFrame = _strikeMotion == null ? _strikeFrame >= frames / 2 : _strikeMotion.Frames[_strikeFrame].Hit != 0 || _strikeFrame == frames - 1;
        if (_strikeDamage < 0 && hitFrame)
        {
            FirstHit();
        }
        else if (_strikeDamage >= 0 && _strikeFrame != _strikeLastFrame)
        {
            // 원작(sub_2CF30)은 모션의 맞는 컷마다 HP 를 나눠 깎는다 — 둘째 맞는 컷에서도 흔들리고 숫자 · HP 막대가 더 줄게
            _strikeLastFrame = _strikeFrame;
            if (_strikeMotion != null && _strikeMotion.Frames[_strikeFrame].Hit != 0 && _strikeHitsSeen < StrikeHits)
            {
                _strikeHitsSeen++;
                if (!_strikeMiss && !_strikeFriendly) _strikeTail = 0;
            }
        }
        if (_strikeDamage >= 0 && _strikeFrame == frames - 1 && _strikeTail > 0.7 && !SpellFxRunning) NextStrike();
    }

    /// <summary>전투 장면을 건너뛴다(w-130) — 남은 치기 · 반격까지 셈만 하고 지도로. 마법 효과도 멈춘다.</summary>
    private void SkipCutIn()
    {
        if (_summon != null) return;   // 소환은 셈이 지도에서 — 건너뛰지 않고 빨리 감기만
        PlaySfx(Sound.UiBank, Sound.Cursor);
        do
        {
            if (_strikeDamage < 0) ResolveStrike();
            _sfx = null;
            NextStrike();
        } while (_bs == BattleState.CutIn);
    }

    // ── 컴퓨터 차례 ───────────────────────────────────────────────────────────

    /// <summary>
    /// 걷고 있는 컴퓨터 쪽 사람을 곧장 갈 칸에 세운다(클릭 · 탭 · 키, 사용자 요청) — 한 사람의 걸음만 건너뛰고 공격 등은 그대로 이어진다. 건너뛰었으면 참.
    /// </summary>
    private bool SkipEnemyWalk()
    {
        if (_bs != BattleState.Enemy || _enemyNow is not { } u || !(u.Moving || u.Path.Count > 0)) return false;
        var dest = u.Path.Reverse().Cast<(int X, int Y)?>().FirstOrDefault(c => CanTread(u, c!.Value.X, c.Value.Y) && _scene.UnitAt(c.Value.X, c.Value.Y) == null) ?? (u.X, u.Y);   // 끝 칸이 막혔으면 그 앞 빈 칸
        var left = u.Path.ToList();
        u.Walked.AddRange(left.Take(left.IndexOf(dest) + 1));   // 건너뛴 칸도 지나간 칸이다 — 땅 칸 사건이 본다
        u.Path.Clear();
        (u.X, u.Y, u.FromX, u.FromY) = (dest.X, dest.Y, dest.X, dest.Y);
        u.Step = 1;
        u.Facing = Dir.Down;
        _enemyWait = 0;
        return true;
    }

    /// <summary>컴퓨터 차례 빠르기 — 걷기와 사람 사이 기다림에 곱한다(1 이 원작).</summary>
    private double EnemyRate => Math.Clamp(_settings.EnemySpeed, 100, 400) / 100.0;

    /// <summary>우리 편 걷기 빠르기 — 내가 움직일 때 · 행군(1 이 원작).</summary>
    private double AllyRate => Math.Clamp(_settings.AllySpeed, 100, 400) / 100.0;

    private void EnemyTick(double dt)
    {
        if ((_enemyWait -= dt) > 0) return;
        if (_enemyNow != null)
        {
            if (_enemyNow.Moving || _enemyNow.Path.Count > 0) return;
            var me = _enemyNow;
            _enemyNow = null;
            var plan = _plan ?? new AiPlan();
            GroundCheck(me, () => { _bs = BattleState.Enemy; Arrive(me, plan); });
            return;
        }
        if (NextAiUnit() is { } next)
        {
            next.Acted = true;
            _selected = next;
            Run(next, _ai.Decide(next));
            return;
        }
        // 다 움직였다 — 컴퓨터 아군 다음은 적, 적 다음은 다음 차례
        _selected = Living(Side.Player).FirstOrDefault();
        if (CheckOver()) return;
        if (_alliesPhase) StartEnemyPhase();
        else NextTurn();
    }

    /// <summary>
    /// 다음에 움직일 컴퓨터 유닛 — 살았고 안 끝냈고 마비가 아닌 사람을 배열 차례로. 적 첫 훑기는 마법 · 물건 점수가 6 이상인 사람만.
    /// </summary>
    private Unit? NextAiUnit()
    {
        while (true)
        {
            if (_aiIndex >= _aiOrder.Count)
            {
                if (_aiPass >= 2) return null;
                _aiPass = 2;
                _aiIndex = 0;
                continue;
            }
            var u = _aiOrder[_aiIndex++];
            if (u.Hp <= 0 || u.Acted || u.Paralyzed) continue;
            if (_aiPass == 1 && _ai.PriorityScore(u) < 6) continue;
            return u;
        }
    }

    /// <summary>계획대로 — 마법 · 물건은 그 자리에서, 걸을 길이 있으면 걸은 뒤 <see cref="Arrive"/>, 쉬기는 바로.</summary>
    private void Run(Unit u, AiPlan plan)
    {
        if (plan.Spell >= 0)
        {
            CastSpell(u, plan.Spell, plan.Center, () =>
            {
                if (plan.ThenAttack && u.Hp > 0 && !CheckOver()) Run(u, _ai.FollowUp(u));
                else AiDone();
            });
            return;
        }
        if (plan.ItemSlot >= 0) { UseItem(u, plan.ItemSlot, plan.Center, AiDone, ai: true); return; }
        if (plan.Rest) { _battle.Rest(u); u.Facing = Dir.Down; AiDone(); return; }
        if (plan.Path.Count > 0)
        {
            foreach (var c in plan.Path) u.Path.Enqueue(c);
            _enemyNow = u;
            _plan = plan;
            _enemyWait = 0.1;
            return;
        }
        Arrive(u, plan);
    }

    /// <summary>다 걸었다 — 칠 상대가 사거리 안이면 치고, 도둑은 상자 칸이면 훔치고, 달아나는 사람은 목표 칸이면 사라진다.</summary>
    private void Arrive(Unit u, AiPlan plan)
    {
        if (plan.Target is { Hp: > 0 } t && _battle.CanStrike(u, (u.X, u.Y), t)) { Attack(u, t, AiDone); return; }
        var notes = new List<Notice>();
        if (plan.StealChest >= 0 && (u.X, u.Y) == plan.Goal) notes.Add(_ai.Steal(u, plan.StealChest));
        if (plan.VanishAtGoal && (u.X, u.Y) == plan.Goal)
        {
            u.DropKind = 255;   // 판에서 사라짐(sub_32975, +5 = 1) — 쓰러뜨린 것이 아니라 떨굼은 없다
            u.Hp = 0;
            notes.Add(new Notice(" 이(가) 사라졌다", Battle.NameLine(u)));
        }
        ShowNotices(notes, AiDone);
    }

    private void AiDone()
    {
        if (CheckOver()) return;
        _bs = BattleState.Enemy;
        _enemyWait = 0.25;
    }

    // ── 그리기 ────────────────────────────────────────────────────────────────

    /// <summary>사람보다 먼저 — 이동 범위(파랑) · 공격 범위(빨강). 전투가 아니면 모드 > 이동·공격 범위 보기일 때 고른 사람 것을.</summary>
    private void DrawRanges()
    {
        if (!InBattle)
        {
            if (!_settings.ShowRange || _selected == null || _selected.Moving || _selected.Path.Count > 0) return;
            if (_freeReachFor != (_selected, _selected.X, _selected.Y))
            {
                _freeReachFor = (_selected, _selected.X, _selected.Y);
                _freeReach = _battle.Reach(_selected);
                _freeStops = _scene.Stops(_freeReach, _selected).ToList();
                _freeAttack = AttackTiles(_selected, _freeStops);
            }
            foreach (var t in _freeStops) FillTile(t, ReachColor);
            foreach (var t in _freeAttack) FillTile(t, AttackColor);
            return;
        }
        // 적 법사의 공격 마법 범위(한 번 더 누름, w-116) — 보라
        if (_magicTiles != null && _rangeOf != null && _actor == null) { foreach (var t in _magicTiles) FillTile(t, MagicRangeColor); return; }
        // 처음 고르면 원작처럼 갈 수 있는 칸만 밝게(공격 범위는 대상 고를 때만)
        if (_reach != null && (_actor ?? _rangeOf) is { } who) foreach (var t in _scene.Stops(_reach, who)) FillTile(t, ReachLight);
        if (_bs != BattleState.Target) return;
        uint target = _pendingSpell >= 0 && _battle.SpellOf(_pendingSpell) is { Side: not 0 } ? 0x8040E060u : TargetColor;
        foreach (var t in _attackTiles) FillTile(t, target);
        foreach (var t in AimArea()) FillTile(t, AimColor);
    }

    private const uint MagicRangeColor = 0x80B040E0;

    /// <summary>
    /// 마법 피해 %(모드, w-151) — 공격 마법 대상을 고르는 동안, 걸 수 있는 가운데 칸 어디서든 닿는 적마다
    /// 그 칸 위에 「최대 HP 의 몇 %」(예상 피해 90~99.9% 의 가운데, 남은 HP 까지)를 쓴다. 쓰러뜨리면 노란 글.
    /// 회복 마법은 닿는 우리 편마다 「+몇 %」(잃은 HP 까지, 초록) — HP 가 가득이면 안 쓴다(fb-85).
    /// </summary>
    private void DrawSpellPct()
    {
        if (!_settings.SpellDamagePct || _bs != BattleState.Target || _pendingSpell < 0 || _actor is not { } a) return;
        if (_battle.SpellOf(_pendingSpell) == null) return;
        var hit = new HashSet<Unit>();
        foreach (var c in _attackTiles) hit.UnionWith(_battle.SpellTargets(a, _pendingSpell, c));
        int cell = Cell, fs = Math.Max(11, cell * 2 / 5);
        foreach (var t in hit)
        {
            if (t.MaxHp <= 0 || _battle.Expected(a, _pendingSpell, t) is not { } e || e.Heal && e.Max <= 0) continue;
            int pct = (int)Math.Round((e.Min + e.Max) * 50.0 / t.MaxHp);
            bool kill = !e.Heal && e.Min >= t.Hp;
            var img = Text.Render(e.Heal ? $"+{pct}%" : $"{pct}%", fs, kill ? 0xFFFFE040 : e.Heal ? 0xFF80FF90 : 0xFFFFFFFF);
            var (sx, sy) = TileScreen(t.X, t.Y);
            int x = sx + (cell - img.W) / 2, y = sy + 1;
            FillRect(x - 2, y - 1, img.W + 4, img.H + 2, kill ? 0xC0A01010 : e.Heal ? 0xC0105020 : 0xB0000000);
            DrawText(img, x, y);
        }
    }

    /// <summary>겨눈 칸에 걸면 실제로 맞는 칸 — 진하게 칠한다(제보: 어디까지 맞는지 알 수 없었다).</summary>
    private const uint AimColor = 0xB0FFC030;

    /// <summary>
    /// 커서 칸을 가운데로 한 마법 · 물건의 범위(<see cref="Battle.InArea"/>, 판정과 같은 꼴). 걸 수 없는 칸이면 비어 있다.
    /// 마법 30 은 쓰는 사람에게서 뻗는 한 줄(<see cref="Battle.SpellTargets"/>).
    /// </summary>
    private List<(int X, int Y)> AimArea()
    {
        var cells = new List<(int X, int Y)>();
        if (!_attackTiles.Contains(_cursor) || _actor is not { } a) return cells;
        int area;
        if (_pendingItem >= 0 && _tables != null && _pendingItem < a.Bag.Count) area = _tables.Items[a.Bag[_pendingItem].Item].UseArea;
        else if (_battle.SpellOf(_pendingSpell) is { } s)
        {
            if (_pendingSpell == 30)
            {
                int sx = Math.Sign(_cursor.X - a.X), sy = Math.Sign(_cursor.Y - a.Y);
                if (sx != 0 && sy != 0 || sx == 0 && sy == 0) return cells;
                for (int k = 1; k <= s.Range - 16; k++) if (_scene.Inside(a.X + sx * k, a.Y + sy * k)) cells.Add((a.X + sx * k, a.Y + sy * k));
                return cells;
            }
            area = s.Area;
        }
        else return cells;
        int r = area < 16 ? area : area - 16;
        for (int dy = -r; dy <= r; dy++)
            for (int dx = -r; dx <= r; dx++)
                if (Battle.InArea(dx, dy, area, 0) && _scene.Inside(_cursor.X + dx, _cursor.Y + dy)) cells.Add((_cursor.X + dx, _cursor.Y + dy));
        return cells;
    }

    private (Unit?, int, int) _freeReachFor;
    private Dictionary<(int X, int Y), (int X, int Y)>? _freeReach;
    private HashSet<(int X, int Y)> _freeAttack = new();
    private List<(int X, int Y)> _freeStops = new();

    private (int X, int Y) TileScreen(int tx, int ty) =>
        (_offX + Z(tx * T - _camX), _offY + Z(ty * T - _camY));

    private void FillTile((int X, int Y) t, uint argb)
    {
        var (sx, sy) = TileScreen(t.X, t.Y);
        int cell = Cell, gap = argb == ReachLight ? 0 : 1;   // 밝히기는 칸 사이 틈 없이(원작)
        FillRect(sx + gap, sy + gap, cell - 2 * gap, cell - 2 * gap, argb);
    }

    /// <summary>사람 위에 — 체력 막대, 정보 창, 메뉴, 턴 알림, 컷인.</summary>
    /// <summary>
    /// 승패 조건 글(sub_1B41D) — 이름 표 FDTXT 0 의 597 + 2n(승리) · 598 + 2n(패배), n = 장면. 원본 글꼴로 제목 줄 밑에.
    /// 17장(장면 16)의 「미티사망」은 원작처럼 미티가 동료가 아닐 때만 — 여기서는 늘 원작 글 그대로 보인다.
    /// </summary>
    private void DrawGoals(int fs, int y)
    {
        if (_scene.Index >= 30) return;
        int g = Math.Max(1, fs / Font16.Size);
        var win = NameImage(597 + 2 * _scene.Index, g, 0xFFFFE070);
        var lose = NameImage(598 + 2 * _scene.Index, g, 0xFFFF9090);
        if (win == null && lose == null) return;
        var l1 = Text.Render("승리 ", fs * 4 / 5, 0xFFFFE070);
        var l2 = Text.Render("  패배 ", fs * 4 / 5, 0xFFFF9090);
        int w = l1.W + (win?.W ?? 0) + l2.W + (lose?.W ?? 0), h = Math.Max(l1.H, Math.Max(win?.H ?? 0, lose?.H ?? 0));
        int x = _clientW / 2 - w / 2;
        FillRect(x - 12, y - 4, w + 24, h + 8, 0x90000000);
        DrawText(l1, x, y + (h - l1.H) / 2); x += l1.W;
        if (win != null) { DrawText(win, x, y + (h - win.H) / 2); x += win.W; }
        DrawText(l2, x, y + (h - l2.H) / 2); x += l2.W;
        if (lose != null) DrawText(lose, x, y + (h - lose.H) / 2);
    }

    /// <summary>
    /// 늪에 숨은 늪지괴물(121, 20장)인가 — 원작은 지도 그림이 빈 그림이고 커서로도 못 고른다(0x118FC · 0x11A00). 체력 막대가 자리를 알려 주던 것(버그 리포트 #38).
    /// 그 그림을 넣은 버전이면 보통 사람처럼 막대를 그린다.
    /// </summary>
    private bool Lurking(Unit u) => u.FormId == 121 && Array.TrueForAll(_icons.Frame(u.Icon, 0), p => p == 0);

    private void DrawBattleHud()
    {
        if (!InBattle) return;
        int cell = Cell;
        bool town = InTownView;   // 마을 그림 위에는 메뉴 · 알림만
        foreach (var u in _scene.Units.Where(u => !town && _showGauges && u.MaxHp > 0 && u.Hp > 0 && u != _teleUnit && !Lurking(u)))
        {
            int sx = _offX + Z(u.DrawX * T - _camX);
            int sy = _offY + Z(u.DrawY * T - _camY);
            int bh = Math.Max(3, (int)_zoom);
            // 우리 편은 체력 막대 아래에 경험치 막대(0~100, 사용자 요청) — 그만큼 체력 막대를 올린다
            int eh = u.Team == 2 ? Math.Max(2, bh * 2 / 3) : 0, hy = sy + cell - bh - eh - 1;
            FillRect(sx + 2, hy, cell - 4, bh, 0xC0000000);
            FillRect(sx + 2, hy, (cell - 4) * u.Hp / u.MaxHp, bh,
                     _scene.Guardian(u) ? 0xFFE04040 : u.Ai ? 0xFFE0C040 : u.Side == Side.Player ? 0xFF40D060 : 0xFFE04040);
            if (eh > 0)
            {
                FillRect(sx + 2, hy + bh, cell - 4, eh, 0xC0000000);
                FillRect(sx + 2, hy + bh, (cell - 4) * Math.Clamp(u.Exp, 0, _battle.LevelUpExp) / Math.Max(1, _battle.LevelUpExp), eh, 0xFF50A8FF);
            }
        }

        if (!town) DrawSpellPct();
        if (_bs == BattleState.Phase) { DrawPhaseFx(); return; }   // 차례 넘김 효과 동안은 다른 창을 그리지 않는다
        int fs = Math.Max(14, 7 * HudZoom);
        // 위 가운데 — 몇 턴 · 누구 차례
        string top = _bs switch
        {
            BattleState.Talk => TouchUi ? $"{ChapterName(_scene.Index)}  (누르면 다음 · 뒤로 대사 건너뛰기)" : $"{ChapterName(_scene.Index)}  (Enter · 클릭 다음 · Esc 대사 건너뛰기)",
            _ when _enemyPhase && _bs != BattleState.Over => $"{ChapterName(_scene.Index)} 전투 · {Turn}턴 · {(_alliesPhase ? "컴퓨터 아군" : "적군")} 차례",
            BattleState.Over => $"{ChapterName(_scene.Index)} 전투 · {Turn}턴",
            _ when TouchUi => $"{ChapterName(_scene.Index)} 전투 · {Turn}턴 · 아군 차례 · 소지금 {_battle.Gold}" + (_settings.TouchHelp ? "   (누르기 고르기 · 길게 누르기/뒤로 물리기 · 빈 칸 누르면 턴 끝)" : ""),
            _ when !_settings.ShowHelp => $"{ChapterName(_scene.Index)} 전투 · {Turn}턴 · 아군 차례 · 소지금 {_battle.Gold}",
            _ => $"{ChapterName(_scene.Index)} 전투 · {Turn}턴 · 아군 차례 · 소지금 {_battle.Gold}   (방향키 커서 · Enter 결정 · Esc 물리기 · {KeyBindings.KeyName(_keyMap[KeyAction.Attack])} 공격 · " +
                 $"{KeyBindings.KeyName(_keyMap[KeyAction.Wait])} 대기 · {KeyBindings.KeyName(_keyMap[KeyAction.System])} 턴 끝 · {KeyBindings.KeyName(_keyMap[KeyAction.KeyHelp])} 단축키)",
        };
        // 폰은 위 가운데 줄을 그리지 않는다(지도를 가리지 않게, 사용자 요청)
        int titleBottom = 0;
        if (!TouchUi && !town)
        {
            var title = Text.Render(top, fs, 0xFFFFFFFF);
            FillRect(_clientW / 2 - title.W / 2 - 12, 8, title.W + 24, title.H + 8, 0xA0000000);
            DrawText(title, _clientW / 2 - title.W / 2, 12);
            titleBottom = 12 + title.H;
        }
        // 폰은 승패 조건 · 보물상자 · 칸 정보 · 사람 정보를 기본으로 숨기고 「메뉴」 단추의 모바일 메뉴에서 켠다
        if (!town && (TouchUi ? _settings.TouchGoals : _settings.ShowGoals)) DrawGoals(fs, titleBottom + 12);

        // 왼쪽 아래 — 마우스 밑 사람(없으면 고른 사람)
        DrawHudToggles(fs);
        if (town)
        {
            if (_bs == BattleState.Menu) DrawMenu(fs);
            DrawBannerBox(fs);
            return;
        }
        _miniBottom = 0;
        if (TouchUi) DrawTouchMinimap();   // 폰은 왼쪽 위 반투명 미니맵, 보물 목록은 그 밑
        bool bigMini = _touchMiniBig && _touchMini.W > 0;   // 화면 가득 미니맵(w-122) — 그 위에 다른 창을 얹지 않는다
        if (!bigMini)
        {
        _chestListShown = false;
        if (!TouchUi || _settings.TouchChests) DrawChestList(fs);
        DrawReadyBelow(fs);
        if (!TouchUi) DrawMinimap();
        int tileH = !TouchUi || _settings.TouchTileInfo ? DrawTileInfo(fs) : 0;
        var hover = HoverUnit() ?? _actor;
        if (hover is { MaxHp: > 0 } && (TouchUi ? _settings.TouchUnitInfo : _settings.ShowUnitInfo)) DrawInfo(hover, fs, tileH);   // PC 는 모드 「캐릭터 정보 창」(기본 끔)
        }

        if (!bigMini && _bs is BattleState.Select or BattleState.Target or BattleState.Moving && !_mouseMoved) DrawCursor();   // 마우스를 쓰는 동안에는 커서를 숨긴다
        if (AskBoxOpen && _askLine == TxtAskMarch) DrawCursor();   // 행군 — 어디로 가는지
        if (_bs == BattleState.Menu) DrawMenu(fs);

        DrawBannerBox(fs);
        if (_bs == BattleState.CutIn) DrawCutIn(fs);
        DrawTalk();
    }

    /// <summary>정보 창에 보일 사람 — 커서 칸의 사람.</summary>
    private Unit? HoverUnit() => _scene.UnitAt(_cursor.X, _cursor.Y);

    /// <summary>마우스가 움직였으면 커서를 그 칸으로.</summary>
    private void MouseToCursor()
    {
        if (!InBattle || _mouseX < 0 || _bs == BattleState.Menu) return;   // 메뉴가 떠 있으면 커서를 옮기지 않는다 — 누르는 사이 메뉴가 손가락 밑에서 달아나지 않게
        int gx = (int)Math.Floor((_mouseX - _offX) / (double)_zoom) + _camX, gy = (int)Math.Floor((_mouseY - _offY) / (double)_zoom) + _camY;
        var t = ((int)Math.Floor(gx / (double)T), (int)Math.Floor(gy / (double)T));
        if (_scene.Inside(t.Item1, t.Item2)) _cursor = t;
    }

    private bool _mouseMoved;

    /// <summary>커서 — 칸 네 귀퉁이에 꺾쇠(깜박이지 않는다 — 눈이 아프다).</summary>
    /// <summary>가운데 알림(배너) — 전투 · 마을 모두.</summary>
    private void DrawBannerBox(int fs)
    {
        if (_bs is BattleState.Banner or BattleState.Over && (_banner.Length > 0 || _bannerName >= 0))
        {
            var b = Text.Render(_banner.Length > 0 ? _banner : " ", fs * 2, 0xFFFFE070);
            var name = _bannerName >= 0 ? NameImage(_bannerName, Math.Max(2, fs * 2 / Font16.Size), 0xFFFFE070) : null;
            int w = b.W + (name?.W ?? 0), h = Math.Max(b.H, name?.H ?? 0);
            if (w > _clientW - 16)
            {
                // 폭을 넘으면(세로 화면) 이름은 윗줄, 글은 폭에 맞춰 줄을 나눈다(사용자 요청)
                var rows = new List<Text.Image>();
                if (name != null) rows.AddRange(NameRows(_bannerName, Math.Max(2, fs * 2 / Font16.Size), 0xFFFFE070, _clientW - 16));   // 원본 글꼴 글도 폭에 맞춰(w-222)
                if (_banner.Trim().Length > 0) rows.AddRange(Wrap(_banner.Trim(), fs * 2, _clientW - 16).Select(l => Text.Render(l, fs * 2, 0xFFFFE070)));
                int total = rows.Sum(r => r.H), ry = _clientH / 2 - total / 2;
                FillRect(0, ry - fs, _clientW, total + fs * 2, 0xA0000000);
                foreach (var r in rows) { DrawText(r, (_clientW - r.W) / 2, ry); ry += r.H; }
                return;
            }
            FillRect(0, _clientH / 2 - h, _clientW, h * 2, 0xA0000000);
            int x = _clientW / 2 - w / 2;
            if (name != null) { DrawText(name, x, _clientH / 2 - name.H / 2); x += name.W; }
            DrawText(b, x, _clientH / 2 - b.H / 2);
        }
    }

    private void DrawCursor()
    {
        var (sx, sy) = TileScreen(_cursor.X, _cursor.Y);
        int cell = Cell, len = cell / 3, t = 2 * Math.Max(2, (int)_zoom);
        uint c = CursorColor;
        FillRect(sx, sy, len, t, c); FillRect(sx, sy, t, len, c);
        FillRect(sx + cell - len, sy, len, t, c); FillRect(sx + cell - t, sy, t, len, c);
        FillRect(sx, sy + cell - t, len, t, c); FillRect(sx, sy + cell - len, t, len, c);
        FillRect(sx + cell - len, sy + cell - t, len, t, c); FillRect(sx + cell - t, sy + cell - len, t, len, c);
    }

    /// <summary>정보 창 — 이름(몬스터는 원본 글꼴 이름) · 레벨 · 경험, HP · MP, 공격 · 방어 · 명중 · 회피, 이동 · 사거리, 상태.</summary>
    /// <summary>MP 막대 색 — 어디서나 파랑(HP 노랑과 헷갈리지 않게, w-124).</summary>
    private const uint MpColor = 0xFF4890F0;

    private void DrawInfo(Unit u, int fs, int below = 0)
    {
        string range = u.RangeMax == 0 ? "-" : u.RangeMax >= 16 ? $"직선 {u.RangeMax - 16}" : u.RangeMin == u.RangeMax ? $"{u.RangeMax}" : $"{u.RangeMin}~{u.RangeMax}";
        string status = string.Join(" ", Enumerable.Range(0, 6).Where(k => u.Status[k] > 0).Select(k => $"{Battle.StatusNames[k]}({u.Status[k]})"));
        bool monster = u.FormId >= CharacterNames.Heroes;
        var lines = new List<string>
        {
            $"{(monster ? "" : CharacterNames.Of(u.Icon))}  Lv {u.Level}{(u.Team == 2 ? $"  경험 {u.Exp}" : "")}",
            u.MaxMp > 0 ? $"HP {u.Hp} / {u.MaxHp}   MP {u.Mp} / {u.MaxMp}" : $"HP {u.Hp} / {u.MaxHp}",
            $"공격 {u.Atk}  방어 {u.Def}  명중 {u.Hit}  회피 {u.Evade}",
            $"이동 {u.Move}  사거리 {range}",
        };
        if (status.Length > 0) lines.Add(status);
        uint nameColor = u.Side == Side.Player ? 0xFF90E0FF : 0xFFFF9090;
        var imgs = lines.Select((l, i) => Text.Render(l, fs, i == 0 ? nameColor : 0xFFFFFFFF)).ToList();
        if (monster && NameImage(Battle.NameLine(u), Math.Max(1, fs / Font16.Size), nameColor) is { } glyphs)
        {
            // 몬스터 이름은 원본 글꼴로 — 레벨 글 앞에 붙인다
            var first = imgs[0];
            int w0 = glyphs.W + first.W, h0 = Math.Max(glyphs.H, first.H);
            var px = new uint[w0 * h0];
            for (int r = 0; r < glyphs.H; r++) Array.Copy(glyphs.Px, r * glyphs.W, px, r * w0, glyphs.W);
            for (int r = 0; r < first.H; r++) Array.Copy(first.Px, r * first.W, px, r * w0 + glyphs.W, first.W);
            imgs[0] = new Text.Image(px, w0, h0);
        }
        // 원작 정보 창(sub_17FC0)처럼 오른 능력은 숫자 색을 바꾼다 — 공격(+34) · 방어(+35) · 명중과 회피(+36)
        if (u.Status[0] > 0 || u.Status[1] > 0 || u.Status[2] > 0)
        {
            const uint up = 0xFFFFD040;
            imgs[2] = HJoin(
                Text.Render("공격 ", fs, 0xFFFFFFFF), Text.Render($"{u.Atk}", fs, u.Status[0] > 0 ? up : 0xFFFFFFFF),
                Text.Render("  방어 ", fs, 0xFFFFFFFF), Text.Render($"{u.Def}", fs, u.Status[1] > 0 ? up : 0xFFFFFFFF),
                Text.Render("  명중 ", fs, 0xFFFFFFFF), Text.Render($"{u.Hit}", fs, u.Status[2] > 0 ? up : 0xFFFFFFFF),
                Text.Render("  회피 ", fs, 0xFFFFFFFF), Text.Render($"{u.Evade}", fs, u.Status[2] > 0 ? up : 0xFFFFFFFF));
        }
        // 상태 줄 — 오른 것은 노랑, 독 · 마비 · 봉쇄는 빨강(괄호 = 남은 차례)
        if (status.Length > 0)
            imgs[^1] = HJoin(Enumerable.Range(0, 6).Where(k => u.Status[k] > 0)
                .Select((k, i) => Text.Render($"{(i > 0 ? " " : "")}{Battle.StatusNames[k]}({u.Status[k]})", fs, k < 3 ? 0xFFFFD040 : 0xFFFF9090)).ToArray());
        int w = imgs.Max(i => i.W) + 24, h = imgs.Sum(i => i.H + 2) + 16;
        int x = 12, y = _clientH - h - 12 - below;
        FillRect(x, y, w, h, 0xC0101020);
        int cy = y + 8;
        foreach (var img in imgs) { DrawText(img, x + 12, cy); cy += img.H + 2; }
    }

    /// <summary>
    /// 왼쪽 위 보물 목록(창세기전3 처럼) — 이 장의 안 연 보석상자(칸 속성 0x20)마다 든 것: 물건은 원본 글꼴 이름, 돈은 액수, 사건 상자는 「?」.
    /// 숨은 보물(0x40, 땅에 묻힌 비밀상자)도 보랏빛 「비밀」을 붙여 아래에(사용자 요청). 커서가 그 상자 칸이면 노랗게.
    /// </summary>
    /// <summary>보물상자 목록 줄 자리와 그 칸 — 줄을 누르면 커서가 그리로(사용자 요청).</summary>
    private readonly List<((int X, int Y, int W, int H) Rect, int X, int Y)> _chestRows = new();

    /// <summary>
    /// 이 장면의 상자 칸 — 장면이 바뀌면 다시.
    /// 땅 종류 5(벽 — 이동비가 모든 직업 20) 칸은 뺀다: 원작 상자(sub_190AC)는 선 칸에서만 열려 아무도 못 연다.
    /// 25장 화룡 자리(10,0) · 26장 벽에 갇힌 워터(1,44)(1,45)는 상자 깃발 타일을 사건이 그림 바꾸기(sub_12263)로 쓰는 것이라
    /// 빈 상자(0, 0)가 「단검」으로 보였다(버그 리포트 #5).
    /// </summary>
    private void BuildChestCells()
    {
        if (_chestCellsFor == _scene) return;
        _chestCellsFor = _scene;
        _chestCells.Clear();
        foreach (int flag in new[] { 0x20, 0x40 })   // 보석상자 먼저, 비밀상자는 뒤에
            for (int y = 0; y < _scene.Height; y++)
                for (int x = 0; x < _scene.Width; x++)
                    if ((_scene.TileFlags(x, y) & 0x60) == flag && _scene.Ground(x, y) != 5 && _scene.Mark(x, y) is var k && k < _scene.Chests.Count) _chestCells.Add((x, y, k));
    }

    /// <summary>미니맵의 안 연 상자 — 보석상자 금색 · 비밀상자 보라(모드, 사용자 요청). 사람이 위에 그려진다.</summary>
    private void DrawMiniChests(int mx, int my, int m)
    {
        if (!_settings.MiniChests || _scene.Index >= 30) return;
        BuildChestCells();
        foreach (var (x, y, k) in _chestCells)
        {
            if (_battle.OpenedChests.Contains(k)) continue;
            FillRect(mx + x * m, my + y * m, m, m, 0xFF000000);
            FillRect(mx + x * m + 1, my + y * m + 1, Math.Max(1, m - 2), Math.Max(1, m - 2), (_scene.TileFlags(x, y) & 0x60) == 0x40 ? 0xFFD070FFu : 0xFFFFD040u);
        }
    }

    /// <summary>이번 그림에서 보물상자 목록이 펼쳐져 보였나 — Esc 가 먼저 접는다(w-165).</summary>
    private bool _chestListShown;

    private void DrawChestList(int fs)
    {
        if (_scene.Index >= 30 || _bs is BattleState.CutIn or BattleState.Talk) return;
        BuildChestCells();
        var rows = new List<Text.Image>();
        var cells = new List<(int X, int Y)>();
        int titleFs = fs;
        if (TouchUi && _settings.ShowChests) fs = fs * 3 / 2;   // 폰은 펼친 목록을 1.5배로(접힌 제목 줄은 그대로, 사용자 요청)
        int g = Math.Max(1, fs / Font16.Size);
        foreach (var (x, y, k) in _chestCells)
        {
            if (_battle.OpenedChests.Contains(k)) continue;
            bool secret = (_scene.TileFlags(x, y) & 0x60) == 0x40;
            uint c = _cursor == (x, y) ? 0xFFFFE070 : 0xFFFFFFFF;
            var (kind, value) = _scene.Chests[k];
            var head = secret ? Join(Text.Render("비밀 ", fs, 0xFFD0A0FF), Text.Render($"({x},{y}) ", fs, c)) : Text.Render($"({x},{y}) ", fs, c);
            var what = kind == 0 ? NameImage(181 + value, g, c) ?? Text.Render($"물건 {value}", fs, c)
                     : kind == 1 ? Text.Render(value == 0 ? "빈 상자" : $"{value} 골드", fs, c)
                     : Text.Render("?", fs, c);
            rows.Add(Join(head, what));
            cells.Add((x, y));
        }
        if (rows.Count == 0) return;
        var title = Text.Render("보물상자", titleFs, 0xFFA8C8FF);
        int btn = title.H;
        bool open = _settings.ShowChests;   // 접으면 제목 줄 + [+] 만
        int w = Math.Max(title.W + (TouchUi ? 0 : btn + 16), open ? rows.Max(r => r.W) : 0) + 20, h = open ? title.H + rows.Sum(r => r.H + 2) + 14 : title.H + 12;
        int bx = 12, by = Math.Max(Math.Max(12, VersionLabelBottom + 4), _miniBottom + 8);
        // 폰 세로는 위 단추 줄과 겹치면 그 밑으로
        int buttonsLeft = new[] { _partyIcon, _mapIcon, _menuIcon, _escIcon }.Where(r => r.W > 0).Select(r => r.X).DefaultIfEmpty(_clientW).Min();
        if (TouchUi && bx + w + 8 > buttonsLeft) by = Math.Max(by, _hudIconBottom);
        FillRect(bx, by, w, h, 0xC0101020);
        DrawText(title, bx + 10, by + 6);
        // 폰은 작은 단추 없이 제목 줄 전체를 눌러 접고 편다(사용자 요청)
        _chestFold = TouchUi ? (bx, by, w, title.H + 12) : FoldButton(bx + w - btn - 6, by + 6, btn, open);
        if (!open) return;
        _chestListShown = true;
        int cy = by + 8 + title.H;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            _chestRows.Add(((bx, cy, w, r.H + 2), cells[i].X, cells[i].Y));
            DrawText(r, bx + 10, cy);
            cy += r.H + 2;
        }

        static Text.Image Join(Text.Image a, Text.Image b)
        {
            int w0 = a.W + b.W, h0 = Math.Max(a.H, b.H);
            var px = new uint[w0 * h0];
            for (int r = 0; r < a.H; r++) Array.Copy(a.Px, r * a.W, px, (r + (h0 - a.H) / 2) * w0, a.W);
            for (int r = 0; r < b.H; r++) Array.Copy(b.Px, r * b.W, px, (r + (h0 - b.H) / 2) * w0 + a.W, b.W);
            return new Text.Image(px, w0, h0);
        }
    }

    private Scene? _chestCellsFor;
    private readonly List<(int X, int Y, int K)> _chestCells = new();

    /// <summary>
    /// 오른쪽 위 미니맵(접기 아이콘 밑) — 칸마다 타일 평균 색, 우리 편 초록 · 컴퓨터 아군 노랑 · 적 빨강 점, 지금 보이는 곳은 흰 테두리.
    /// </summary>
    private void DrawMinimap()
    {
        if (_bs is BattleState.CutIn or BattleState.Talk || TouchUi && !_settings.ShowMinimap) return;
        int fsM = Math.Max(14, 7 * HudZoom);
        if (!_settings.ShowMinimap)
        {
            // 접힌 미니맵 — 제목 줄 + [+] 만
            var label = Text.Render("미니맵", fsM, 0xFFA8C8FF);
            int bw = label.W + label.H + 36, bh = label.H + 12, bx = _clientW - bw - 14, by = _hudIconBottom;
            FillRect(bx, by, bw, bh, 0xC0101020);
            DrawText(label, bx + 10, by + 6);
            _miniFold = FoldButton(bx + bw - label.H - 6, by + 6, label.H, false);
            return;
        }
        if (_miniFor != _scene)
        {
            _miniFor = _scene;
            _mini = new uint[_scene.Width * _scene.Height];
            for (int y = 0; y < _scene.Height; y++)
                for (int x = 0; x < _scene.Width; x++)
                {
                    long r = 0, gg = 0, b = 0;
                    int n = 0;
                    foreach (uint c in _scene.TileAt(x, y)) { if (c == 0) continue; r += c >> 16 & 255; gg += c >> 8 & 255; b += c & 255; n++; }
                    _mini[y * _scene.Width + x] = n == 0 ? 0xFF000000 : 0xFF000000 | (uint)(r / n) << 16 | (uint)(gg / n) << 8 | (uint)(b / n);
                }
        }
        int m = Math.Max(2, Math.Min(260 / _scene.Width, 200 / _scene.Height) * Math.Max(1, _clientW / 1280));
        int mw = _scene.Width * m, mh = _scene.Height * m, mx = _clientW - mw - 14, my = _hudIconBottom + 3;
        FillRect(mx - 3, my - 3, mw + 6, mh + 6, 0xC0101020);
        int fb = Math.Max(14, fsM * 3 / 4);
        for (int y = 0; y < _scene.Height; y++)
            for (int x = 0; x < _scene.Width; x++) FillRect(mx + x * m, my + y * m, m, m, _mini![y * _scene.Width + x]);
        DrawMiniChests(mx, my, m);
        foreach (var u in _scene.Units.Where(u => u.Alive && u.Hp > 0 && !Lurking(u)))
        {
            uint c = _scene.Guardian(u) ? 0xFFFF4040 : u.Ai ? 0xFFF0D040 : u.Side == Side.Player ? 0xFF40F070 : 0xFFFF4040;
            FillRect(mx + u.X * m, my + u.Y * m, m, m, 0xFF000000);
            FillRect(mx + u.X * m + 1, my + u.Y * m + 1, m - 2, m - 2, c);
        }
        int vx = mx + _camX * m / T, vy = my + _camY * m / T;
        int vw = Math.Min(mw, _boardW * m / T), vh = Math.Min(mh, _boardH * m / T);
        FillRect(vx, vy, vw, 1, 0xFFFFFFFF); FillRect(vx, vy + vh - 1, vw, 1, 0xFFFFFFFF);
        FillRect(vx, vy, 1, vh, 0xFFFFFFFF); FillRect(vx + vw - 1, vy, 1, vh, 0xFFFFFFFF);
        _miniFold = FoldButton(mx + mw - fb, my, fb, true);   // 오른쪽 위 [−] — 누르면 접는다
    }

    private Scene? _miniFor;
    private uint[]? _mini;

    /// <summary>폰 미니맵의 자리(누르면 그곳으로 지도를 옮긴다)와 칸 크기 · 아래 끝.</summary>
    private (int X, int Y, int W, int H) _touchMini;

    /// <summary>폰 미니맵이 떠 있나 — 「지도」 단추로 열고 닫는다(저장하지 않음).</summary>
    private bool _touchMiniOpen;

    /// <summary>폰 미니맵이 화면 가득인가 — 「지도」 단추를 누르면 바로 화면 가득 뜨고(w-129), 어디를 누르면 닫힌다(w-122).</summary>
    private bool _touchMiniBig;
    private int _touchMiniCell, _miniBottom;

    /// <summary>칸마다 타일 평균 색 — 미니맵 바탕(장면이 바뀌면 다시).</summary>
    private void BuildMini()
    {
        if (_miniFor == _scene) return;
        _miniFor = _scene;
        _mini = new uint[_scene.Width * _scene.Height];
        for (int y = 0; y < _scene.Height; y++)
            for (int x = 0; x < _scene.Width; x++)
            {
                long r = 0, gg = 0, b = 0;
                int n = 0;
                foreach (uint c in _scene.TileAt(x, y)) { if (c == 0) continue; r += c >> 16 & 255; gg += c >> 8 & 255; b += c & 255; n++; }
                _mini[y * _scene.Width + x] = n == 0 ? 0xFF000000 : 0xFF000000 | (uint)(r / n) << 16 | (uint)(gg / n) << 8 | (uint)(b / n);
            }
    }

    /// <summary>
    /// 폰 — 왼쪽 위 반투명 미니맵(화면 높이의 약 1/3). 우리 편 초록 · 컴퓨터 아군 노랑 · 적 빨강, 보이는 곳은 흰 테두리. 누르면 그곳으로 지도가 간다.
    /// 모바일 메뉴 「미니맵」으로 켜고 끈다.
    /// </summary>
    private void DrawTouchMinimap()
    {
        _touchMini = default;
        if (!_touchMiniOpen || _bs is BattleState.CutIn or BattleState.Talk or BattleState.Phase) { _touchMiniBig = _touchMiniOpen = false; return; }
        BuildMini();
        int m = Math.Max(2, Math.Min(_clientH / 2 / _scene.Height, _clientW / 3 / _scene.Width));
        int mw = _scene.Width * m, mh = _scene.Height * m, mx = 12, my = Math.Max(12, VersionLabelBottom + 4);
        if (_touchMiniBig)
        {
            // 화면 가득 — 가운데, 바깥은 어둡게
            m = Math.Max(2, Math.Min((_clientW - 24) / _scene.Width, (_clientH - 24) / _scene.Height));
            (mw, mh) = (_scene.Width * m, _scene.Height * m);
            (mx, my) = ((_clientW - mw) / 2, (_clientH - mh) / 2);
            FillRect(0, 0, _clientW, _clientH, 0xC0000000);
        }
        FillRect(mx - 3, my - 3, mw + 6, mh + 6, 0x80101020);
        for (int y = 0; y < _scene.Height; y++)
            for (int x = 0; x < _scene.Width; x++) FillRect(mx + x * m, my + y * m, m, m, 0xB0000000 | _mini![y * _scene.Width + x] & 0xFFFFFF);
        DrawMiniChests(mx, my, m);
        foreach (var u in _scene.Units.Where(u => u.Alive && u.Hp > 0 && !Lurking(u)))
        {
            uint c = _scene.Guardian(u) ? 0xFFFF4040 : u.Ai ? 0xFFF0D040 : u.Side == Side.Player ? 0xFF40F070 : 0xFFFF4040;
            FillRect(mx + u.X * m, my + u.Y * m, m, m, 0xFF000000);
            FillRect(mx + u.X * m + 1, my + u.Y * m + 1, m - 2, m - 2, c);
        }
        int vx = mx + _camX * m / T, vy = my + _camY * m / T;
        int vw = Math.Min(mw, _boardW * m / T), vh = Math.Min(mh, _boardH * m / T);
        FillRect(vx, vy, vw, 2, 0xFFFFFFFF); FillRect(vx, vy + vh - 2, vw, 2, 0xFFFFFFFF);
        FillRect(vx, vy, 2, vh, 0xFFFFFFFF); FillRect(vx + vw - 2, vy, 2, vh, 0xFFFFFFFF);
        (_touchMini, _touchMiniCell, _miniBottom) = ((mx, my, mw, mh), m, my + mh + 3);
        // 닫기 ✕ 는 두지 않는다(오른쪽 메뉴를 가렸다, 사용자 요청) — 「지도」 단추를 한 번 더 누르면 닫힌다
    }

    /// <summary>
    /// 폰 미니맵을 눌렀다 — 작은 미니맵이면 화면 가득 키우고, 큰 미니맵이면 어디를 눌러도 작게 되돌린다(w-122).
    /// 큰 미니맵 안을 눌렀으면 그 칸이 가운데 오게 지도도 옮긴다.
    /// </summary>
    private bool TouchMinimapClick(int x, int y)
    {
        var r = _touchMini;
        if (r.W <= 0) { _touchMiniBig = false; return false; }
        bool inside = x >= r.X && y >= r.Y && x < r.X + r.W && y < r.Y + r.H;
        if (!_touchMiniBig)
        {
            if (!inside) return false;
            _touchMiniBig = true;
            PlaySfx(Sound.UiBank, Sound.Cursor);
            return true;
        }
        _touchMiniBig = _touchMiniOpen = false;   // 닫으면 작은 미니맵도 남기지 않는다(w-129)
        PlaySfx(Sound.UiBank, Sound.Cursor);
        if (!inside) return true;
        int tx = (x - r.X) / _touchMiniCell, ty = (y - r.Y) / _touchMiniCell;
        int mw = _scene.Width * T, mh = _scene.Height * T;
        if (mw > _boardW) _camX = Math.Clamp(tx * T + T / 2 - _boardW / 2, -CamOver, mw - _boardW + CamOver);
        if (mh > _boardH) _camY = Math.Clamp(ty * T + T / 2 - _boardH / 2, -CamOver, mh - _boardH + CamOver);
        return true;
    }

    /// <summary>
    /// 왼쪽 아래 칸 정보 창(원작) — 커서 칸 그림(사람이 있으면 그 사람, 아래에 HP 세 자리)과 그 칸 지형의 공격 · 방어 보정(A ±% · D ±%).
    /// 창 높이(위 여백 포함)를 돌려준다 — 캐릭터 정보 창은 그 위에.
    /// </summary>
    private int DrawTileInfo(int fs)
    {
        if (!_scene.Inside(_cursor.X, _cursor.Y) || _bs is BattleState.CutIn or BattleState.Talk) return 0;
        int g = Math.Max(2, HudZoom), pad = 4 * g, img = T * g;
        var (ta, td) = _battle.TerrainPercent(_cursor.X, _cursor.Y);
        var la = Text.Render($"A {(ta < 0 ? "-" : "+")}{Math.Abs(ta):00}", fs * 3 / 2, 0xFFD8E4FF);
        var ld = Text.Render($"D {(td < 0 ? "-" : "+")}{Math.Abs(td):00}", fs * 3 / 2, 0xFFD8E4FF);
        int w = pad * 3 + img + Math.Max(la.W, ld.W) + pad, h = pad * 2 + img;
        int x = 12, y = _clientH - h - 12;
        // 테두리만 칠하고 파란 바탕은 살짝 비치게(사용자 요청)
        FillRect(x, y, w, g, 0xFFA8B8E8); FillRect(x, y + h - g, w, g, 0xFFA8B8E8);
        FillRect(x, y + g, g, h - 2 * g, 0xFFA8B8E8); FillRect(x + w - g, y + g, g, h - 2 * g, 0xFFA8B8E8);
        FillRect(x + g, y + g, w - 2 * g, h - 2 * g, 0xB02C4C9C);
        int ix = x + pad, iy = y + pad;
        BlitScaled(_scene.TileAt(_cursor.X, _cursor.Y), T, T, ix, iy, g, 0, 0, _fbW, _fbH);
        if (_scene.UnitAt(_cursor.X, _cursor.Y) is { } u)
        {
            BlitScaled(_icons.Frame(u.Icon, (int)Dir.Down * 3), T, T, ix, iy, g, 0, 0, _fbW, _fbH);
            var hp = Text.Render($"{Math.Max(0, u.Hp):000}", fs, 0xFFFFFFFF);
            FillRect(ix + (img - hp.W) / 2 - 2, iy + img - hp.H, hp.W + 4, hp.H, 0x80000000);
            DrawText(hp, ix + (img - hp.W) / 2, iy + img - hp.H);
        }
        int tx = ix + img + pad * 2;
        DrawText(la, tx, y + h / 2 - la.H - g);
        DrawText(ld, tx, y + h / 2 + g);
        return h + 8;
    }

    /// <summary>원작처럼 네모 단추 넷으로 보이는 메뉴인가 — 고른 뒤 · 걸은 뒤의 행동 메뉴(사람 둘레), 시스템 메뉴(커서 칸 둘레).</summary>
    private bool CrossMenu => _stage is MenuStage.AfterMove or MenuStage.System or MenuStage.ItemCross;

    /// <summary>
    /// 십자 메뉴의 자리 — 원작 행동(sub_18D8C · sub_179D5): 위 공격, 왼쪽 마법, 오른쪽 물건, 아래 쉬기.
    /// 시스템(sub_16F55, 단추 7 · 5 · 6 · 4): 위 기록, 왼쪽 행군, 오른쪽 설정, 아래 END 턴 끝. 기록(sub_19DF7, 12 · 13 · 14 · 15): 위 지도, 왼쪽 전황 기록, 오른쪽 전황 부르기, 아래 전장 이탈.
    /// </summary>
    private static Dir SlotOf(string label) => label switch
    {
        "공격" or "기록" or "지도 보기" or "사용" => Dir.Up, "마법" or "행군" or "전황 기록" or "건네주기" => Dir.Left,
        "물건" or "설정" or "전황 부르기" or "장비" => Dir.Right, _ => Dir.Down,
    };



    private Buttons? _buttons;
    private bool _buttonsTried;

    /// <summary>
    /// 십자 메뉴 — 원작 단추 그림(FDOTHER 2)을 사람 둘레에: 위는 사람 칸 바로 위 20점, 왼쪽 · 오른쪽은 2점 아래, 아래는 사람 칸 바로 밑(sub_179D5).
    /// 못 쓰는 단추는 빨강으로 두고(원작처럼 고를 수 없다), 고른 단추는 4틱(0.22초)마다 반짝인다. 그림이 없으면 글자 단추.
    /// </summary>
    private void DrawCrossMenu(int fs)
    {
        bool sys = _stage is MenuStage.System or MenuStage.ItemCross;   // 단추 그림을 _sysButtons 에서
        if (_stage != MenuStage.System && _actor == null) return;
        if (!_buttonsTried)
        {
            _buttonsTried = true;
            try { _buttons = new Buttons(_dir, _pal); }
            catch (Exception e) when (e is IOException or IndexOutOfRangeException or ArgumentOutOfRangeException) { _buttons = null; }
        }
        var (sx, sy) = _stage == MenuStage.System ? TileScreen(_sysAt.X, _sysAt.Y) : TileScreen(_actor!.X, _actor.Y);
        if (_buttons is not { Count: > 3 * 15 + 2 } bank) { DrawTextCross(sx, sy); return; }

        int z = (int)_zoom, blink = (int)(_time * 18.2 / 4) & 1;
        // 폰은 단추를 크게(사용자 요청) — 칸 가운데를 두고 벌려 놓고, 화면 밖으로 나가면 안으로 민다
        int s = TouchUi ? Math.Max(z * 3 / 2, Math.Min(_clientW, _clientH) / 150) : z;
        int cx = sx + Cell / 2, cy = sy + Cell / 2;
        var slots = sys
            ? new[] { (Dir.Up, _sysButtons[0], 0, -20), (Dir.Left, _sysButtons[1], -24, 2), (Dir.Right, _sysButtons[2], 24, 2), (Dir.Down, _sysButtons[3], 0, 24) }
            : new[] { (Dir.Up, Buttons.Attack, 0, -20), (Dir.Left, Buttons.Magic, -24, 2), (Dir.Right, Buttons.Item, 24, 2), (Dir.Down, Buttons.Rest, 0, 24) };
        int shiftX = 0, shiftY = 0;
        if (s != z)
        {
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
            foreach (var (_, button, ox, oy) in slots)
            {
                var (_, bw, bh) = bank.Frame(button, red: false);
                int bx = cx + (ox - 12) * s, by = cy + (oy - 12) * s;
                (x0, y0, x1, y1) = (Math.Min(x0, bx), Math.Min(y0, by), Math.Max(x1, bx + bw * s), Math.Max(y1, by + bh * s));
            }
            shiftX = x0 < 4 ? 4 - x0 : x1 > _clientW - 4 ? _clientW - 4 - x1 : 0;
            shiftY = y0 < 4 ? 4 - y0 : y1 > _clientH - 4 ? _clientH - 4 - y1 : 0;
        }
        foreach (var (dir, button, ox, oy) in slots)
        {
            int i = _menu.FindIndex(m => SlotOf(m.Label) == dir);
            int x = s == z ? sx + ox * s : cx + (ox - 12) * s + shiftX, y = s == z ? sy + oy * s : cy + (oy - 12) * s + shiftY;
            if (i < 0)
            {
                var (rp, rw, rh) = bank.Frame(button, red: true);
                BlitScaled(rp, rw, rh, x, y, s, 0, 0, _fbW, _fbH);
                continue;
            }
            var (px, w, h) = bank.Frame(button, red: false, i == _menuIndex ? blink : 0);
            var rect = (X: x, Y: y, W: w * s, H: h * s);
            if (_mouseMoved && _mouseX >= rect.X && _mouseY >= rect.Y && _mouseX < rect.X + rect.W && _mouseY < rect.Y + rect.H) _menuIndex = i;
            BlitScaled(px, w, h, x, y, s, 0, 0, _fbW, _fbH);
            _menu[i] = (_menu[i].Label, _menu[i].Do, rect);
        }
    }

    /// <summary>그림이 없을 때의 십자 메뉴 — 노란 테두리 · 빨강 바탕(고른 단추는 파랑) 글자 단추.</summary>
    private void DrawTextCross(int sx, int sy)
    {
        int cell = Cell, border = Math.Max(2, (int)_zoom);
        for (int i = 0; i < _menu.Count; i++)
        {
            var (dx, dy) = SlotOf(_menu[i].Label) switch { Dir.Up => (0, -1), Dir.Left => (-1, 0), Dir.Right => (1, 0), _ => (0, 1) };
            var rect = (X: sx + dx * cell, Y: sy + dy * cell, W: cell, H: cell);
            if (_mouseMoved && _mouseX >= rect.X && _mouseY >= rect.Y && _mouseX < rect.X + cell && _mouseY < rect.Y + cell) _menuIndex = i;
            bool now = i == _menuIndex;
            FillRect(rect.X, rect.Y, cell, cell, 0xFFF0B020);                                   // 노란 테두리
            FillRect(rect.X + border, rect.Y + border, cell - 2 * border, cell - 2 * border, now ? 0xFF28458Au : 0xFFA01818u);
            var label = Text.Render(_menu[i].Label, Math.Max(12, cell * 3 / 10), now ? 0xFFFFFFFF : 0xFFFFE070);
            DrawText(label, rect.X + (cell - label.W) / 2, rect.Y + (cell - label.H) / 2);
            _menu[i] = (_menu[i].Label, _menu[i].Do, rect);
        }
    }

    private void DrawMenu(int fs)
    {
        if (AskBoxOpen) { DrawAskBox(); return; }
        if (_stage == MenuStage.ItemPick) { DrawItemWindow(); return; }
        if (CrossMenu) { DrawCrossMenu(fs); return; }
        if (_townButtons && InTownView && !_townTop) { DrawTownButtons(fs); return; }   // 건물 안 — 원작 네 단추
        if (TownTop)
        {
            // 마을 첫 화면은 목록 없이 원작처럼 — 좌우 · 건물 누르기로 고른다(이름 상자가 고른 건물을 보인다, 사용자 요청). 돈만 왼쪽 위에
            (_menuBox, _menuFit) = (default, _menu.Count);
            var gold = Text.Render($"소지금 {_campaign?.Gold ?? 0}원", fs, 0xFFFFE070);
            FillRect(8, 8, gold.W + 16, gold.H + 8, 0xA0000000);
            DrawText(gold, 16, 12);
            return;
        }
        if (_stage == MenuStage.Mobile && TouchUi && _clientW < _clientH && _menu.Count > 1) { DrawMobileSheet(); return; }
        var (sx, sy) = _actor is { } u ? TileScreen(u.X, u.Y) : TileScreen(_cursor.X, _cursor.Y);
        if (InTownView) (sx, sy) = (_clientW, 8);   // 마을 그림 위 — 오른쪽 위에(건물 안 목록은 아래에서 가운데로)
        int cell = Cell;
        if (TouchUi) fs = _stage == MenuStage.Mobile ? fs * 2 : fs * 4 / 3;   // 폰은 메뉴 글을 더 크게(모바일 메뉴는 두 배) — 넘치면 줄이지 않고 끌어 넘긴다(사용자 요청)
        // PC 건물 안 목록(사기 · 팔기 · 장비 …) — 글을 키우고(작아 읽기 어렵다, w-125), 줄이 많으면 줄이지 않고 휠 · 방향키로 넘긴다. 폭만 화면에 맞춘다
        bool pcShop = !TouchUi && InTownView && !_townTop;
        if (pcShop) fs = Math.Max(20, fs * 4 / 3);
        var imgs = MenuImages(fs);
        if (pcShop)
            while (fs > 14 && imgs.Max(i => i.W) + fs * 2 + 24 > _clientW - 8) imgs = MenuImages(fs -= 2);
        else if (!TouchUi)
        {
            // 줄이 많아 화면 높이를 넘으면 글을 줄인다
            while (fs > 12 && (imgs.Max(i => i.H) + 12) * imgs.Count > _clientH - 8)
            {
                fs -= 2;
                imgs = MenuImages(fs);
            }
        }
        int pad = TouchUi ? fs / 2 : 12;
        // 폰 세로 건물 안 목록 — 그림을 어둡게 덮고, 위에 돈, 아래 ESC 자리를 비운 사이에 꽉 차게(사용자 요청 — 그림 · 돈 상자 · 단추가 목록과 겹쳤다)
        bool roomy = TouchUi && _clientW < _clientH && InTownView && !_townTop;
        int top = 4, bottom = 4;
        if (roomy)
        {
            // 시안 — 위 띠(건물 이름 · 돈), 사기 · 팔기면 그 밑에 네 칸 탭. 돈은 위 ESC 단추와 겹치지 않게 이름 옆에
            double ui = _clientW / 390.0;
            int barY = VersionLabelBottom, barH = (int)(60 * ui), tabH = (int)(48 * ui);
            FillRect(0, 0, _clientW, _clientH, 0xFF141A33);
            if (GearHead) top = barY;
            else
            {
                FillRect(0, barY, _clientW, barH, 0xFF1C2850);
                FillRect(0, barY + barH, _clientW, Math.Max(2, (int)(2 * ui)), 0xFFC8A040);
                var place = Text.Render(_partyGear ? "파티" : _townSpot switch { 0 => "주점", 1 => "무기점", 3 => "도구점", 4 => "교회", 5 => "비밀상점", _ => "마을" }, (int)(18 * ui), 0xFFEEF0FF);
                var money = Text.Render($"소지금 {_campaign?.Gold ?? 0:N0}원", (int)(18 * ui), 0xFFE8C870);
                int textY = barY + (barH - place.H) / 2;
                int placeX = (int)(16 * ui);
                if (!_partyGear && KeeperFace(_townSpot) is int keeper and >= 0 && FaceImage(keeper, (int)(52 * ui)) is { } kf)
                {
                    // 건물 주인 얼굴 — 어느 건물인지 한눈에(사용자 요청)
                    placeX = (int)(8 * ui);
                    DrawText(kf, placeX, barY + (barH - kf.H) / 2);
                    placeX += kf.W + (int)(2 * ui);
                }
                DrawText(place, placeX, textY);
                DrawText(money, placeX + (int)(16 * ui) + place.W, textY);
                top = barY + barH + Math.Max(2, (int)(2 * ui));
            }
            _shopTabRects.Clear();
            if (_shopTab >= 0)
            {
                FillRect(0, top, _clientW, tabH, 0xFF1C2850);
                for (int k = 0; k < ShopTabs.Length; k++)
                {
                    var tab = (X: _clientW * k / ShopTabs.Length, Y: top, W: _clientW / ShopTabs.Length, H: tabH);
                    _shopTabRects.Add(tab);
                    bool on = k == _shopTab;
                    var word = Text.Render(ShopTabs[k], (int)(15 * ui), on ? 0xFFE8C870 : 0xFFC4CAE6, bold: on);
                    DrawText(word, tab.X + (tab.W - word.W) / 2, tab.Y + (tab.H - word.H) / 2);
                    if (on) FillRect(tab.X, tab.Y + tab.H - 3, tab.W, 3, 0xFFE8C870);
                }
                top += tabH;
            }
            _sellCatRects.Clear();
            if (_sellCatTo != null)
            {
                // 팔기 — 장비품 · 소모품 · 기타 탭(w-186 · w-220)
                FillRect(0, top, _clientW, tabH, 0xFF18213F);
                for (int k = 0; k < SellCats.Length; k++)
                {
                    var tab = (X: _clientW * k / SellCats.Length, Y: top, W: _clientW / SellCats.Length, H: tabH);
                    _sellCatRects.Add(tab);
                    bool on = k == _sellCat;
                    var word = Text.Render($"{SellCats[k]} {_sellCatCount[k]}", (int)(15 * ui), on ? 0xFFE8C870 : 0xFFC4CAE6, bold: on);
                    DrawText(word, tab.X + (tab.W - word.W) / 2, tab.Y + (tab.H - word.H) / 2);
                    if (on) FillRect(tab.X, tab.Y + tab.H - 3, tab.W, 3, 0xFFE8C870);
                }
                top += tabH;
            }
            bottom = _clientW / 6 + 8;
            if (_menuFace >= 0 && _stage == MenuStage.Town && Face(_menuFace) is { Count: > 0 } mf0)
            {
                var (_, fw0, fh0) = mf0[0];
                top += fh0 * MenuFaceScale(fw0, fh0) + 16;
            }
        }
        if (MemberGrid) { DrawMemberGrid(top, bottom); return; }
        // ▶ 자리는 글 크기만큼 — 폰은 글이 커서 예전 16점 자리로는 ▶ 가 첫 글자를 덮었다(사용자 요청)
        var arrow = Text.Render("▶", fs, 0xFFFFE070);
        bool noArrow = InTownView && !_townTop;   // 상점 · 건물 안 목록은 고른 줄 바탕색으로 보인다 — ▶ 는 뺀다(w-134)
        int textX = noArrow ? 12 : arrow.W + 8;
        foreach (int h in _menuHeads.Where(h => h < imgs.Count)) imgs[h] = Text.Render(_menu[h].Label, fs * 4 / 5, 0xFFE8C870);
        int w = imgs.Max(i => i.W) + textX + 16, rowH = imgs.Max(i => i.H) + pad;
        // 보이는 줄 수 — 다 안 들어가면 넘긴다(고른 줄이 보이게 따라가고, 끌거나 휠로 넘기면 그 자리에)
        int fit = Math.Max(1, (_clientH - top - bottom) / rowH);
        int RowH(int i) => _menuHeads.Contains(i) ? Math.Min(rowH, imgs[i].H + pad / 2) : rowH;   // 제목 줄은 낮게
        if (_menuHeads.Count > 0)
        {
            // 줄 높이가 달라 끝에서부터 들어가는 줄을 센다
            int left = _clientH - top - bottom, from = _menu.Count;
            while (from > 0 && left >= RowH(from - 1)) left -= RowH(--from);
            fit = Math.Max(1, _menu.Count - from);
        }
        (_menuRowH, _menuFit) = (rowH, fit);
        var sig = (_stage, _menu.Count, _menu[0].Label);
        if (sig != _menuSig) (_menuSig, _menuScroll, _menuScrolledByDrag) = (sig, 0, false);   // 새 메뉴 — 처음부터
        if (_menu.Count <= fit) _menuScroll = 0;
        else
        {
            if (!_menuScrolledByDrag && _menuIndex >= 0 && _menuIndex < _menu.Count)
            {
                if (_menuIndex < _menuScroll) _menuScroll = _menuIndex;
                else if (_menuIndex >= _menuScroll + fit) _menuScroll = _menuIndex - fit + 1;
            }
            _menuScroll = Math.Clamp(_menuScroll, 0, _menu.Count - fit);
        }
        int shown = Math.Min(fit, _menu.Count);
        int CountFrom(int s) { int n = 0, left = _clientH - top - bottom; while (s + n < _menu.Count && left >= RowH(s + n)) left -= RowH(s + n++); return Math.Max(1, n); }
        if (_menuHeads.Count > 0)
        {
            shown = CountFrom(_menuScroll);
            while (!_menuScrolledByDrag && _menuIndex >= _menuScroll + shown && _menuScroll < _menu.Count - fit) shown = CountFrom(++_menuScroll);
            if (!_menuScrolledByDrag && _menuScroll > 0 && _menuIndex == _menuScroll && _menuHeads.Contains(_menuScroll - 1)) shown = CountFrom(--_menuScroll);   // 제목도 함께 보이게
        }
        int listH = Enumerable.Range(_menuScroll, shown).Sum(RowH);
        // 왼쪽도 화면 안으로 — 커서 칸이 화면 왼쪽 밖이면 sx 가 음수라 메뉴가 통째로 화면 왼쪽 밖에 그려졌다(버그 리포트 #14)
        int x = Math.Max(4, Math.Min(sx + cell + 6, _clientW - w - 4)), y = Math.Max(4, Math.Min(sy, _clientH - listH - 4));
        // 출전 편성(동료가 16명을 넘는 16장에서 처음 뜬다) — 고른 사람이 없으니 커서 자리를 따르지 않고 화면 가운데에(버그 리포트 #14 — 폰에서 목록이 화면 밖이라 지도만 보이고 멈춘 듯했다)
        if (_stage == MenuStage.Deploy) { w = Math.Min(_clientW - 8, Math.Max(w, _clientW / 3)); (x, y) = ((_clientW - w) / 2, Math.Max(4, (_clientH - listH) / 2)); }
        else if (_stage == MenuStage.Mobile) { w = Math.Min(_clientW - 8, Math.Max(w, _clientW / 3)); (x, y) = ((_clientW - w) / 2, Math.Max(4, (_clientH - listH) / 2)); }   // 모바일 메뉴는 화면 가운데에 넓게
        else if (InTownView && !_townTop) { w = Math.Min(_clientW - 8, Math.Max(w, _clientW / 3)); (x, y) = ((_clientW - w) / 2, roomy && !_menuAsk ? top : roomy ? top + Math.Max(0, (_clientH - top - bottom - listH) / 2) : Math.Max(4, (_clientH - listH) / 2)); }   // 건물 안 목록(사기 · 팔기 …) — 화면 가운데에 크게, 폰 세로 목록은 위에서부터(묻는 창은 가운데, w-167)
        if (roomy && !_menuAsk) (x, w) = (0, _clientW);   // 폰 세로 목록은 좌우 여백 없이(사용자 요청)
        _menuBox = (x, y, w, listH);
        if (_menuFace >= 0 && _stage == MenuStage.Town && Face(_menuFace) is { Count: > 0 } mf)
        {
            // 목록 주인 얼굴 — 세로는 목록 위, 위가 모자라면(가로) 목록 왼쪽
            var (fp, fw, fh) = mf[0];
            int fs2 = MenuFaceScale(fw, fh);
            int dw = fw * fs2, dh = fh * fs2, fx = x + 8, fy = y - dh - 8;
            if (fy < 8) (fx, fy) = (Math.Max(4, x - dw - 8), y);
            FillRect(fx - 4, fy - 4, dw + 8, dh + 8, 0xE0101830);
            BlitFit(fp, fw, fh, fx, fy, dw, dh);
            if (roomy && _menuWho is { } who) DrawMenuWho(who, fx + dw + 24, fy, _clientW - (fx + dw + 24) - 12, dh);
        }
        int rowY = y;
        for (int i = 0; i < _menu.Count; i++)
        {
            int row = i - _menuScroll;
            if (row < 0 || row >= shown) { _menu[i] = (_menu[i].Label, _menu[i].Do, default); continue; }   // 가려진 줄은 누를 수 없다
            bool head = _menuHeads.Contains(i);
            int rh = RowH(i);
            var rect = (x, rowY, w, rh);
            rowY += rh;
            if (_mouseX >= rect.x && _mouseY >= rect.Item2 && !head && _mouseX < x + w && _mouseY < rect.Item2 + rh && _mouseMoved && !_menuDragging && _menuPress == null) _menuIndex = i;   // 누르고 있는 동안(끌어 넘기기일 수 있다)은 고른 줄을 안 바꾼다(w-138)
            FillRect(rect.x, rect.Item2, w, rh - 2, head ? 0xFF28356Au : roomy ? (i == _menuIndex ? 0xFF34447Eu : 0xFF1A2140u) : i == _menuIndex ? 0xE0405090u : 0xD0202030u);
            int ty = rect.Item2 + (rh - 2 - imgs[i].H) / 2;
            if (i == _menuIndex && !noArrow) DrawText(arrow, x + 4, ty);
            DrawText(imgs[i], x + textX, ty);
            _menu[i] = (_menu[i].Label, _menu[i].Do, rect);
        }
        if (_menu.Count > shown)
        {
            // 스크롤 막대 — 오른쪽 가장자리에 지금 보이는 몫
            int barH = listH, thumb = Math.Max(fs, barH * shown / _menu.Count), at = (barH - thumb) * _menuScroll / Math.Max(1, _menu.Count - shown);
            FillRect(x + w - 6, y, 6, barH, 0x80000000);
            FillRect(x + w - 6, y + at, 6, thumb, 0xE0FFE070);
        }
    }

    // ── 긴 메뉴 넘기기 — 폰은 글을 크게 두고 넘치면 끌어서(휠 · 방향키도) ─────────────

    private int _menuScroll, _menuRowH = 1, _menuFit = 1;
    private (int X, int Y, int W, int H) _menuBox;
    private (int Y, int Scroll)? _menuPress;
    private bool _menuDragging, _menuScrolledByDrag;
    private (MenuStage, int, string) _menuSig;

    /// <summary>메뉴가 화면을 넘어 넘길 수 있는가.</summary>
    private bool MenuScrollable => InBattle && _bs == BattleState.Menu && !CrossMenu && _menu.Count > _menuFit;

    private bool InMenuBox(int x, int y) => x >= _menuBox.X && y >= _menuBox.Y && x < _menuBox.X + _menuBox.W && y < _menuBox.Y + _menuBox.H;

    /// <summary>넘길 수 있는 메뉴 위를 눌렀다 — 뗄 때까지 기다린다(끌면 넘기기, 안 끌면 그 줄 누르기).</summary>
    private bool MenuPress(int x, int y)
    {
        if (!MenuScrollable || !InMenuBox(x, y)) return false;
        (_menuPress, _menuDragging) = ((y, _menuScroll), false);
        return true;
    }

    private bool MenuMove(int y)
    {
        if (_menuPress is not { } p) return false;
        if (!_menuDragging && Math.Abs(y - p.Y) < DragSlop) return true;
        _menuDragging = _menuScrolledByDrag = true;
        _menuScroll = Math.Clamp(p.Scroll - (y - p.Y) / Math.Max(1, _menuRowH), 0, Math.Max(0, _menu.Count - _menuFit));
        return true;
    }

    /// <summary>뗐다 — 끌었으면 넘기기만, 아니면 누른 줄을 고른다. 처리했으면 true.</summary>
    private bool MenuRelease(int x, int y)
    {
        if (_menuPress == null) return false;
        bool dragged = _menuDragging;
        (_menuPress, _menuDragging) = (null, false);
        if (dragged) _mouseMoved = false;   // 넘기고 뗀 자리의 줄이 골라지지 않게(w-138)
        if (!dragged) PointerDown(x, y);
        return true;
    }

    /// <summary>휠로 메뉴 넘기기.</summary>
    private bool MenuWheel(int notches)
    {
        if (!MenuScrollable) return false;
        _menuScrolledByDrag = true;
        _menuScroll = Math.Clamp(_menuScroll - notches, 0, _menu.Count - _menuFit);
        return true;
    }

    /// <summary>메뉴 줄 i 에 원본 글꼴 이름이 붙어 있으면 글 뒤에 이어 붙인다. 물건 그림(<see cref="_menuIcons"/>)이 있으면 그림 · 이름 · 글 차례로.</summary>
    private Text.Image WithGlyphs(Text.Image text, int i, int fs)
    {
        if (_stage is not (MenuStage.Ask or MenuStage.Deploy or MenuStage.Town or MenuStage.Item or MenuStage.Mobile) || !_menuGlyphs.TryGetValue(i, out int line) || NameImage(line, MenuNameScale(fs), 0xFFFFE070) is not { } g) return text;
        var parts = new List<Text.Image>();
        if (_menuIcons.TryGetValue(i, out int icon) && IconImage(icon, Math.Max(text.H, g.H)) is { } ic)
        {
            // 「누가 받나 — 」처럼 이름으로 이어지는 제목 줄은 글 · 그림 · 이름, 목록 줄은 그림 · 이름 · 글
            if (_menu[i].Label.EndsWith(' ')) { parts.Add(text); parts.Add(ic); parts.Add(g); }
            else { parts.Add(ic); parts.Add(g); parts.Add(text); }
        }
        else
        {
            if (MenuFaceImage(i, 2 * Math.Max(text.H, g.H)) is { } face) parts.Add(face);   // 동료 줄 — 왼쪽에 얼굴(사용자 요청)
            parts.Add(text); parts.Add(g);
        }
        int x = 0;
        return ComposeRow(parts.Select(p => { var at = (p, x); x += p.W; return at; }).ToList(), x);
    }

    /// <summary>메뉴 줄 그림들 — 줄 글에 탭(값	효과)이 있으면 이름 · 값 · 효과를 칸으로 맞춘다(상점 목록, 사용자 지적).</summary>
    private List<Text.Image> MenuImages(int fs)
    {
        if (!_menu.Any(m => m.Label.Contains('	')))
            return _menu.Select((m, i) => MenuRow(m.Label, i, fs)).ToList();
        var rows = _menu.Select((m, i) =>
        {
            var cols = m.Label.Split('	');
            if (cols.Length != 2) return (Plain: MenuRow(m.Label, i, fs), Icon: (Text.Image?)null, Name: (Text.Image?)null, Price: (Text.Image?)null, Effect: (Text.Image?)null, Said: "");
            bool better = _menuBetter.Contains(i);
            var price = better ? Text.Render(cols[0], fs * 3 / 4, BetterColor) : MemberText(cols[0], i, fs);
            var name = _menuGlyphs.TryGetValue(i, out int line) ? NameImage(line, MenuNameScale(fs), 0xFFFFE070) : null;
            var icon = _menuIcons.TryGetValue(i, out int ic) ? IconImage(ic, Math.Max(price.H, name?.H ?? 0)) : MenuFaceImage(i, 2 * Math.Max(price.H, name?.H ?? 0));
            return (Plain: (Text.Image?)null, Icon: icon, Name: name, Price: price, Effect: cols[1].Length > 0 ? EffectText(cols[1], fs, better ? BetterColor : 0xFFFFFFFF, 0xFFFFFFFF) : null, Said: cols[1]);
        }).ToList();
        int gap = Math.Max(8, fs / 2), iconW = rows.Max(r => r.Icon?.W ?? 0), nameW = rows.Max(r => r.Name?.W ?? 0), priceW = rows.Max(r => r.Price?.W ?? 0);
        // 세로 화면에서 옆이 잘리면 효과는 아랫줄로(사용자 요청) — 줄이 길어져도 메뉴는 끌어 넘긴다
        int avail = MenuAvail(fs);
        bool below = _clientW < _clientH && rows.Any(r => r.Effect is { } e && iconW + nameW + 2 * gap + priceW + e.W > avail);
        // 아랫줄 효과는 작은 글로 한 줄에 — 줄 수가 달라지면 모든 줄이 높아져 목록이 성겼다(사용자 요청)
        int small = fs;
        if (below)
        {
            string longest = rows.MaxBy(r => r.Said.Length).Said;
            while (small > fs * 2 / 3 && Text.Render(longest, small, 0xFFFFFFFF).W > avail - iconW) small -= 2;
        }
        return rows.Select((r, i) =>
        {
            if (r.Plain is { } plain) return plain;
            bool face = below && r.Effect != null && _stage == MenuStage.Town && _menuFaces.ContainsKey(i);   // 두 줄짜리 동료 줄 — 얼굴은 두 줄에 걸쳐(줄이 높아지지 않게)
            var parts = new List<(Text.Image, int)>();
            if (r.Icon is { } ic && !face) parts.Add((ic, 0));
            if (r.Name is { } nm) parts.Add((nm, iconW));
            int priceX = below ? Math.Max(iconW + nameW + gap, avail - priceW) : iconW + nameW + gap;   // 아랫줄이면 값은 줄 오른쪽 끝에
            parts.Add((r.Price!, priceX + priceW - r.Price!.W));   // 값은 오른쪽 끝을 맞춘다
            int w = priceX + priceW;
            if (below && r.Effect != null)
            {
                var lines = Wrap(r.Said, small, Math.Max(small, avail - iconW)).Select(l => EffectText(l, small, _menuBetter.Contains(i) ? BetterColor : 0xFFC8D0E0, 0xFFC8D0E0)).ToList();
                var stack = StackRows(ComposeRow(parts, w), lines, iconW);
                return face && r.Icon is { } f ? ComposeRow([(stack, 0), (f, 0)], stack.W) : stack;
            }
            if (r.Effect is { } e) { parts.Add((e, w + gap)); w += gap + e.W; }
            return ComposeRow(parts, w);
        }).ToList();
    }

    /// <summary>효과 글 — ▲(오름) · 「140→148」처럼 오르는 값은 초록, ▼(내림) · 「158→150」은 빨강으로(w-205), 나머지는 plain. 화살표가 없으면 통째로 color.</summary>
    private static Text.Image EffectText(string s, int size, uint color, uint plain)
    {
        if (s.IndexOfAny(['▲', '▼', '→']) < 0) return Text.Render(s, size, color);
        return HJoin(s.Split(' ').Select((w, k) => Text.Render(k == 0 ? w : " " + w, size, Turn(w) switch { > 0 => BetterColor, < 0 => 0xFFFF8080, _ => plain })).ToArray());

        static int Turn(string w) =>
            w.StartsWith('▲') ? 1 : w.StartsWith('▼') ? -1
            : w.Split('→') is [var a, var b] && int.TryParse(a, out int was) && int.TryParse(b, out int now) ? now.CompareTo(was) : 0;
    }

    /// <summary>메뉴 줄 글이 쓸 수 있는 폭 — 화면 폭에서 ▶ 자리와 여백을 뺀 것.</summary>
    private int MenuAvail(int fs) => TouchUi && _clientW < _clientH && InTownView && !_townTop && !_menuAsk ? _clientW - 12 - 20 : _clientW - 8 - Text.Render("▶", fs, 0xFFFFFFFF).W - 8 - 16;

    /// <summary>메뉴 줄 글 — 동료 줄이면 「가방 3/8」의 「가방」을 배낭 그림으로(사용자 요청).</summary>
    private Text.Image MemberText(string label, int i, int fs)
    {
        const string bag = "가방 ";
        int at = _stage == MenuStage.Town && _menuFaces.ContainsKey(i) ? label.IndexOf(bag) : -1;
        var after = Text.Render(at < 0 ? label : label[(at + bag.Length)..], fs, 0xFFFFFFFF);
        if (at < 0 || IconImage(BagIcon, after.H) is not { } icon) return at < 0 ? after : Text.Render(label, fs, 0xFFFFFFFF);
        var before = Text.Render(label[..at], fs, 0xFFFFFFFF);
        return ComposeRow([(before, 0), (icon, before.W), (after, before.W + icon.W)], before.W + icon.W + after.W);
    }

    /// <summary>글 한 줄 메뉴 — 화면 폭을 넘으면 줄을 나눈다(세로 화면 설정 메뉴가 잘렸다, 사용자 요청).</summary>
    private Text.Image MenuRow(string label, int i, int fs)
    {
        // 글 가운데()에 원작 글꼴 이름 — 전황 기록 칸의 「7장 왕성가는길  11-05 14:30」(w-153)
        if (label.IndexOf('') is int cut and >= 0)
        {
            var parts = new List<Text.Image> { Text.Render(label[..cut], fs, 0xFFFFFFFF) };
            if (_menuGlyphs.TryGetValue(i, out int at) && NameImage(at, MenuNameScale(fs), 0xFFFFE070) is { } g) parts.Add(g);
            parts.Add(Text.Render(label[(cut + 1)..], fs, 0xFFFFFFFF));
            int x = 0;
            return ComposeRow(parts.Select(p => { var a = (p, x); x += p.W; return a; }).ToList(), x);
        }
        var row = WithGlyphs(MemberText(label, i, fs), i, fs);
        if (row.W <= MenuAvail(fs)) return row;
        if (_menuGlyphs.TryGetValue(i, out int name))
        {
            // 원작 글꼴 이름이 붙은 줄이 넘치면 이름을 윗줄에, 글은 아랫줄로 — 「누가 받나」 뒤 물건 이름이 잘렸다
            if (_menuFaces.ContainsKey(i) || NameImage(name, MenuNameScale(fs), 0xFFFFE070) is not { } top) return row;
            if (_menuIcons.TryGetValue(i, out int icon) && IconImage(icon, top.H) is { } ic) top = ComposeRow([(ic, 0), (top, ic.W)], ic.W + top.W);
            return StackRows(top, Wrap(label.TrimEnd(' ', '—'), fs, MenuAvail(fs)).Select(l => Text.Render(l, fs, 0xFFFFFFFF)).ToList(), 0);
        }
        var lines = Wrap(label, fs, MenuAvail(fs)).Select(l => Text.Render(l, fs, 0xFFFFFFFF)).ToList();
        return lines.Count < 2 ? row : StackRows(lines[0], lines.GetRange(1, lines.Count - 1), 0);
    }

    /// <summary>윗줄 그림 아래에 글 줄들을 x 만큼 들여 쌓는다.</summary>
    private static Text.Image StackRows(Text.Image top, List<Text.Image> lines, int x)
    {
        int w = Math.Max(top.W, lines.Max(l => x + l.W)), h = top.H + lines.Sum(l => l.H), y = 0;
        var px = new uint[w * h];
        void Put(Text.Image p, int ox) { for (int r = 0; r < p.H; r++) Array.Copy(p.Px, r * p.W, px, (y + r) * w + ox, p.W); y += p.H; }
        Put(top, 0);
        foreach (var l in lines) Put(l, x);
        return new Text.Image(px, w, h);
    }

    /// <summary>원본 글꼴 이름 배율 — 반올림(버리면 글이 24점이어도 이름이 16점으로 작았다).</summary>
    private static int MenuNameScale(int fs) => Math.Max(1, (fs + Font16.Size / 2) / Font16.Size);

    /// <summary>그림들을 한 줄로 — 위아래 여백이 달라도 그려진 부분의 가운데를 맞춘다.</summary>
    private static Text.Image ComposeRow(List<(Text.Image Img, int X)> parts, int w)
    {
        int h = parts.Max(p => p.Img.H);
        var px = new uint[w * h];
        foreach (var (p, x) in parts)
        {
            int top = 0, bottom = p.H - 1;
            bool Blank(int r) => p.Px.AsSpan(r * p.W, p.W).IndexOfAnyExcept(0u) < 0;
            while (top < bottom && Blank(top)) top++;
            while (bottom > top && Blank(bottom)) bottom--;
            int y = Math.Clamp((h - top - bottom - 1) / 2, 0, h - p.H);
            for (int r = 0; r < p.H; r++) Array.Copy(p.Px, r * p.W, px, (r + y) * w + x, p.W);
        }
        return new Text.Image(px, w, h);
    }

    /// <summary>메뉴 줄 앞 물건 그림 — 원작 단추 묶음의 칼(0) · 갑옷(10) · 주머니(2), 아이템 창과 같다.</summary>
    private readonly Dictionary<int, int> _menuIcons = new();

    /// <summary>그림 번호에 더하면 빨간 바탕 — 장비 중인 것(원작 아이템 창처럼).</summary>
    private const int RedIcon = 1000;

    private int ItemIcon(int id, bool worn = false)
    {
        if (worn) return ItemIcon(id) + RedIcon;
        if (_tables == null || id >= _tables.Items.Count) return 2;
        var it = _tables.Items[id];
        return ItemInfo.IconOf(id, it.Kind, it.Atk);
    }

    private readonly Dictionary<(int, int), Text.Image?> _iconImages = new();

    /// <summary>동료 가방 — 원작에는 없는 그림이라 단추와 같은 크기 · 색으로 그린 배낭(원작 주머니 그림은 소모품 표시다).</summary>
    private const int BagIcon = -2;

    private static (uint[] Px, int W, int H) BagArt()
    {
        // b 테두리 · 몸통, c 그늘, d 바탕, e 밝은 가장자리, a 투명 — 원작 단추 그림의 색
        string[] rows =
        [
            "abbbbbbbbbbbbbbbbbbbbbba",
            "bbccccccccccccccccccccbb",
            "bcddddddddbbbedddddddccb",
            "bddddddddbcddcedddddddcb",
            "bddddddbbbbbbbbbedddddcb",
            "bdddddbbbbbbbbbbbeddddcb",
            "bdddddbbbbbbbbbbbeddddcb",
            "bdddddbbbbbbbbbbbeddddcb",
            "bdddddcbbbbbbbbbbcddddcb",
            "bdddddbccccbbccccbddddcb",
            "bdddddbbbbbccbbbbeddddcb",
            "bddbbcbbccccccccbecbbdcb",
            "bddbbcbbcbbbbbecbecbedcb",
            "bddbbcbbcbbbbbecbecbedcb",
            "bddbbcbbcbbbbbecbecbedcb",
            "bddcbcbbccccccccbecbcdcb",
            "bdddddcbbbbbbbbbbcddddcb",
            "bddddddccccccccccdddddcb",
            "bbdddddddddddddddddddcbb",
            "abbbbbbbbbbbbbbbbbbbbbba",
        ];
        return (rows.SelectMany(r => r).Select(ch => ch switch { 'b' => 0xFFFFAA18u, 'c' => 0xFF041851u, 'd' => 0xFF28458Au, 'e' => 0xFFFFCF4Du, _ => 0u }).ToArray(), rows[0].Length, rows.Length);
    }

    /// <summary>단추 그림을 줄 높이 h 에 맞춰(정수 배) 글 그림 꼴로 — 오른쪽에 여백 조금.</summary>
    private Text.Image? IconImage(int icon, int h)
    {
        if (_iconImages.TryGetValue((icon, h), out var got)) return got;
        if (!_buttonsTried)
        {
            _buttonsTried = true;
            try { _buttons = new Buttons(_dir, _pal); }
            catch (Exception e) when (e is IOException or IndexOutOfRangeException or ArgumentOutOfRangeException) { _buttons = null; }
        }
        if (_buttons is not { Count: > 3 * 10 + 2 } bank) return _iconImages[(icon, h)] = null;
        var (src, w, sh) = icon == BagIcon ? BagArt() : bank.Frame(icon % RedIcon, red: icon >= RedIcon, 0);
        int s = Math.Max(1, (h + sh / 2) / Math.Max(1, sh)), gap = Math.Max(4, h / 4), W = w * s + gap;   // 줄 높이에 맞게 반올림
        var px = new uint[W * sh * s];
        for (int y = 0; y < sh * s; y++)
            for (int x = 0; x < w * s; x++) px[y * W + x] = src[(y / s) * w + x / s];
        return _iconImages[(icon, h)] = new Text.Image(px, W, sh * s);
    }

    /// <summary>
    /// 컷인 — 어두운 판 위에 오른쪽에 공격하는 쪽(FIGANI 공격 모션), 왼쪽에 맞는 쪽(FIGANI 서기 모션을 좌우로 뒤집어).
    /// 맞는 순간 맞는 쪽이 흔들리고 번쩍인다(회복은 초록). 원거리 · 마법은 쏘는 장면 다음에 맞는 쪽만 보인다.
    /// </summary>
    private void DrawCutIn(int fs)
    {
        if (DrawSummonVeil()) return;
        FillRect(0, 0, _clientW, _clientH, 0xB0000000);
        if (TouchUi) { DrawCutInFit(fs); return; }   // 폰 가로(960x443)도 — 정수 배는 높이 443 의 7/10 에 200 이 한 번만 들어가 1배(320x200)로 작게 나왔다(버그 리포트 #18)
        int s = Math.Max(1, Math.Min(_clientW * 8 / 10 / Motion.ScreenWidth, _clientH * 7 / 10 / Motion.ScreenHeight));
        int bx = (_clientW - Motion.ScreenWidth * s) / 2, by = (_clientH - Motion.ScreenHeight * s) / 2;
        DrawCutInAt(fs, s, bx, by);
        DrawCutInNames(fs, by);
    }

    private uint[] _cutBuf = [];

    /// <summary>
    /// 폰 화면 — 정수 배로는 세로는 폭의 3/4, 가로는 1배밖에 못 채워서, 장면을 크게 따로 그린 뒤 화면에 꽉 차게 넓이 평균으로 줄여 넣는다(사용자 요청).
    /// 가로는 높이가 모자라 위 이름 줄 자리를 빼고 높이에 맞춘다(버그 리포트 #18).
    /// </summary>
    private void DrawCutInFit(int fs)
    {
        int namesH = fs + 16;
        int tw = Math.Max(Motion.ScreenWidth, Math.Min(_clientW - 8, (_clientH - namesH - 4) * Motion.ScreenWidth / Motion.ScreenHeight)), th = tw * Motion.ScreenHeight / Motion.ScreenWidth;
        int s2 = Math.Max(1, (tw + Motion.ScreenWidth - 1) / Motion.ScreenWidth);
        int w2 = Motion.ScreenWidth * s2, h2 = Motion.ScreenHeight * s2;
        if (_cutBuf.Length != w2 * h2) _cutBuf = new uint[w2 * h2];
        Array.Clear(_cutBuf);
        var save = (_fb, _fbW, _fbH, _clientW, _clientH);
        (_fb, _fbW, _fbH, _clientW, _clientH) = (_cutBuf, w2, h2, w2, h2);
        try { DrawCutInAt(fs, s2, 0, 0); }
        finally { (_fb, _fbW, _fbH, _clientW, _clientH) = save; }
        int tx = (_clientW - tw) / 2, ty = Math.Max(Math.Min(namesH, _clientH - th), (_clientH - th) / 2);
        // 넓이 평균 — 큰 그림의 점들을 줄인 칸에 고르게(글 · 사람 테두리가 들쭉날쭉하지 않게)
        for (int y = 0; y < th; y++)
        {
            int dy = ty + y;
            if ((uint)dy >= (uint)_fbH) continue;
            int sy0 = y * h2 / th, sy1 = Math.Max(sy0 + 1, (y + 1) * h2 / th);
            for (int x = 0; x < tw; x++)
            {
                int dx = tx + x;
                if ((uint)dx >= (uint)_fbW) continue;
                int sx0 = x * w2 / tw, sx1 = Math.Max(sx0 + 1, (x + 1) * w2 / tw);
                uint r = 0, g = 0, b = 0, n = 0;
                for (int yy = sy0; yy < sy1; yy++)
                    for (int xx = sx0; xx < sx1; xx++)
                    {
                        uint c = _cutBuf[yy * w2 + xx];
                        r += c >> 16 & 255; g += c >> 8 & 255; b += c & 255; n++;
                    }
                _fb[dy * _fbW + dx] = 0xFF000000 | r / n << 16 | g / n << 8 | b / n;
            }
        }
        DrawCutInNames(fs, ty);
    }

    /// <summary>컷인 한 장면을 (bx, by) 에 s 배로 — 바탕 · 사람 · 마법 효과 · 정보 창 · 피해 숫자.</summary>
    private void DrawCutInAt(int fs, int s, int bx, int by)
    {
        if (_summon is { } summon) { DrawSummonAt(summon, s, bx, by); return; }
        int bw = Motion.ScreenWidth * s, bh = Motion.ScreenHeight * s;
        FillRect(bx, by, bw, bh, 0xFF181820);
        var clip = (bx, by, bx + bw, by + bh);

        var (a, d) = (_strike.A, _strike.D);
        bool magic = _strike.Magic;
        string? spellName = _strike.Spell >= 0 ? SpellNames.Of(_strike.Spell) : _strike.Heal > 0 ? "물건" : null;
        // 배경 — 공격하는 쪽이 선 칸의 지형으로 BG.DAT 를 골라 50줄부터(원본처럼), 위아래는 BG 0번 줄무늬
        if (Back(0) is { } frame)
        {
            BlitFrame(frame, Motion.ScreenWidth, 50, bx, by, s, false, 0, 0, clip);
            BlitFrame(frame[(50 * Motion.ScreenWidth)..], Motion.ScreenWidth, 50, bx, by + 150 * s, s, false, 0, 0, clip);
        }
        if (Back(_scene.Terrain(a.X, a.Y)) is { } back)
            BlitFrame(back, Motion.ScreenWidth, back.Length / Motion.ScreenWidth, bx, by + 50 * s, s, false, 0, 0, clip);
        bool heal = _strikeFriendly;
        bool hit = _strikeDamage >= 0;
        // 기술(암속인 · 치열도 …)은 원작 sub_2CF30 이 무기 치기처럼 그린다 — 맞는 컷 뒤로도 쓰는 사람 모션(검기 · 불기둥 같은 이펙트 컷)을 끝까지.
        // 전에는 마법으로 보고 맞는 순간 쓰는 사람을 지워, 미티 암속인(맞는 컷 4 / 14컷)의 검기가 안 보였다(버그 리포트 #15)
        bool ranged = magic && !_strike.Skill;   // 무기 공격은 떨어져 쳐도(창 · 활) 두 사람을 한 화면에 — 거리 2 를 따로 나눴더니 맞는 쪽이 안 보였다(사용자 요청)
        bool showAttacker = !ranged || !hit || a == d;
        bool showDefender = (!ranged || hit) && a != d || a == d && hit;

                // 맞는 컷의 번쩍임 — 원작(sub_2FF01)은 바탕 색만 6틱 바꾼다. 사람 위에 덮거나 깜빡이면 아군 · 적이 깜빡여 보인다
        if (_sfxFlash > 0) FillRect(bx, by, bw, bh, SpellFlashColor());
        // 두 캐릭터 정보 창(원작) — 오른쪽에 선 사람은 위 오른쪽, 왼쪽 사람은 아래 왼쪽.
        // 원작(sub_2FACD)은 배경 버퍼에 그려 두고 컷마다 그 위에 사람 · 효과를 그린다 — 사람 뒤에 있어야 말 탄 기사의 머리 · 창이 안 가린다(버그 리포트 #29)
        // 자리는 늘 편으로 정한다 — 우리 편 오른쪽 · 적 왼쪽, 같은 편끼리면 상대를 맞은편에. 전에는 모션 컷들의 평균 x 로 어림해
        // 앞으로 뛰거나 큰 이펙트가 든 공격 모션(모션패치 등)이면 자리가 바뀌거나 겹쳤다(버그 리포트 #35 · #36).
        int aSide = a.Side == Side.Player ? 1 : 0;
        bool aMirror = _strikeMotion != null && StrikeSide(_strikeMotion, a.Icon) != aSide;   // 모션이 반대쪽에 그려져 있으면 이펙트까지 통째로 뒤집는다
        int StrikeX(MotionFrame f) => aMirror ? Motion.ScreenWidth - f.X - f.Width : f.X;
        int defenderSide = a == d ? aSide : 1 - aSide;   // 맞는 쪽이 선 쪽(오른쪽 1) — 피해 숫자를 그 위에
        DrawStrikePanel(a, aSide, bx, by, s);
        if (a != d) DrawStrikePanel(d, defenderSide, bx, by, s, ShownHp(d));
        DrawSpellFx(bx, by, s, clip, back: true);
        if (showDefender)
        {
            int shake = hit && !heal && (_strikeTail < 0.4 || SpellFxRunning) ? (int)(Math.Sin(_strikeTail * 70) * 3 * s) : 0;
            (uint tint, int amount) = hit && _strikeTail < 0.18 ? (heal ? (0xFF60FF80u, 150) : (0xFFFFFFFFu, 170)) : SpellFxTint();
            var stand = StandOf(d.Icon);
            if (stand != null)
            {
                var f = stand.Frames[(int)(_time * 6) % stand.Frames.Count];
                // 원본 모션은 그려진 자리가 정해져 있다(주인공은 오른쪽, 몬스터는 왼쪽) — 서야 할 쪽과 다를 때만 좌우로 뒤집는다.
                bool mirror = SideOf(stand) != defenderSide;
                int fx = mirror ? Motion.ScreenWidth - f.X - f.Width : f.X;
                BlitFrame(f.Pixels, f.Width, f.Height, bx + fx * s + shake, by + f.Y * s, s, mirror, tint, amount, clip);
            }
            else
            {
                var icon = _icons.Frame(d.Icon, (int)(defenderSide == 1 ? Dir.Left : Dir.Right) * 3);
                BlitFrame(icon, T, T, (defenderSide == 1 ? bx + bw * 2 / 3 - T * s : bx + bw / 6) + shake, by + bh / 3, s * 3, false, tint, amount, clip);
            }
        }
        if (showAttacker)
        {
            if (_strikeMotion != null)
            {
                // 몸짓 · 이펙트 따로: 이펙트 컷 동안 쓰는 사람은 몸짓 끝 자세로(원작은 그 동안 사람이 안 보인다)
                if (_strikeBodyEnd >= 0 && _strikeFrame > _strikeBodyEnd)
                {
                    var body = _strikeMotion.Frames[_strikeBodyEnd];
                    BlitFrame(body.Pixels, body.Width, body.Height, bx + StrikeX(body) * s, by + body.Y * s, s, aMirror, 0, 0, clip);
                }
                if (_skillSheet is { } sheet && _strikeFrame > _strikeBodyEnd)
                {
                    // 바꿔 끼운 이펙트 — 원작 이펙트 자리 아래 가운데에 발을, 원작 키에 맞춰
                    if (sheet.FrameAt(_skillMs) is >= 0 and var sf)
                    {
                        var (spx, sw, sh) = sheet.Frames[sf];
                        double kx = s * _skillKx, ky = s * _skillKy;
                        double ex = aMirror ? (Motion.ScreenWidth - _skillAnchor.X) * s - (sw - sheet.PivotX) * kx : _skillAnchor.X * s - sheet.PivotX * kx;
                        BlendFrame(spx, sw, sh, bx + ex, by + _skillAnchor.Y * s - sheet.PivotY * ky, kx, clip, ky, aMirror);
                    }
                }
                else
                {
                    var f = _strikeMotion.Frames[_strikeFrame];
                    BlitFrame(f.Pixels, f.Width, f.Height, bx + StrikeX(f) * s, by + f.Y * s, s, aMirror, 0, 0, clip);
                }
            }
            else
            {
                var big = _icons.Frame(a.Icon, (int)(aSide == 1 ? Dir.Left : Dir.Right) * 3 + _strikeFrame % 3);
                BlitFrame(big, T, T, aSide == 1 ? bx + bw * 2 / 3 - T * s : bx + bw / 6, by + bh / 3, s * 3, false, 0, 0, clip);
            }
        }

        DrawSpellFx(bx, by, s, clip, back: false);
        if (hit)
        {
            int shown = ShownDamage;
            string label = heal ? $"+{_strikeDamage}" : _strikeMiss ? "빗나감"
                         : (_strikeCrit ? "필살! " : "") + (ShownHp(d) == 0 ? $"-{shown}  쓰러짐!" : $"-{shown}");
            uint color = heal ? 0xFF60FF80 : _strikeMiss ? 0xFFE0E0E0 : 0xFFFF4040;
            // 크기는 장면 배율을 따라(세로 화면에서 따로 그려 줄일 때도 같은 비율), 검은 테두리 — 맞는 쪽이 하얗게 번쩍여 글이 묻혔다(사용자 요청)
            int size = Math.Max(fs * 2, 22 * s);
            var dmg = Text.Render(label, size, color);
            var edge = Text.Render(label, size, 0xFF000000);
            int dx = bx + bw * (defenderSide == 1 ? 3 : 1) / 4 - dmg.W / 2, dy = by + 52 * s;
            dx = Math.Clamp(dx, bx + 4, Math.Max(bx + 4, bx + bw - dmg.W - 4));
            int o = Math.Max(2, s);
            for (int ey = -o; ey <= o; ey += o)
                for (int ex = -o; ex <= o; ex += o)
                    if (ex != 0 || ey != 0) DrawText(edge, dx + ex, dy + ey);
            DrawText(dmg, dx, dy);
        }
    }

    /// <summary>컷인 위 글 — 「사울 → 도적 [화염술]」(원본 글꼴 이름), 장면 윗변 by 위에.</summary>
    private void DrawCutInNames(int fs, int by)
    {
        var (a, d) = (_strike.A, _strike.D);
        string? spellName = _strike.Spell >= 0 ? SpellNames.Of(_strike.Spell) : _strike.Heal > 0 ? "물건" : null;
        string what = spellName != null ? $"  [{spellName}]" : "";
        // 위 글 — 「몬스터 0 → 몬스터 28」 대신 원작 이름(원본 글꼴)
        int ng = Math.Max(1, fs / Font16.Size);
        var whoA = NameImage(Battle.NameLine(a), ng, 0xFFFFFFFF) ?? Text.Render(CharacterNames.Of(a.Icon), fs, 0xFFFFFFFF);
        var arrow = Text.Render(a == d ? (what.Length > 0 ? what : " ") : "  →  ", fs, 0xFFFFFFFF);
        var whoD = a == d ? null : NameImage(Battle.NameLine(d), ng, 0xFFFFFFFF) ?? Text.Render(CharacterNames.Of(d.Icon), fs, 0xFFFFFFFF);
        var tail = a == d || what.Length == 0 ? null : Text.Render(what, fs, 0xFFFFFFFF);
        int whoW = whoA.W + arrow.W + (whoD?.W ?? 0) + (tail?.W ?? 0), whoH = Math.Max(whoA.H, arrow.H);
        int wx = _clientW / 2 - whoW / 2, wy = by - whoH - 8;
        foreach (var part in new[] { whoA, arrow, whoD, tail })
        {
            if (part == null) continue;
            DrawText(part, wx, wy + (whoH - part.H) / 2);
            wx += part.W;
        }
    }

    /// <summary>
    /// 컷인 정보 창 — 파란 바탕에 이름(원본 글꼴) · LV, HP(노랑) · MP(초록) 막대와 숫자, 줄어든 몫은 빨강.
    /// side 1 이면 위 오른쪽(320x200 화면의 172~316, 4~46), 0 이면 아래 왼쪽(4~148, 154~196).
    /// </summary>
    private void DrawStrikePanel(Unit u, int side, int bx, int by, int s, int hp = -1)
    {
        if (hp < 0) hp = u.Hp;
        const int W = 144, H = 42;
        int x = bx + (side == 1 ? 172 : 4) * s, y = by + (side == 1 ? 4 : 154) * s;
        FillRect(x, y, W * s, H * s, 0xFFA8B8E8);
        FillRect(x + s, y + s, (W - 2) * s, (H - 2) * s, 0xFF2C4C9C);
        int fs = 9 * s;
        var name = NameImage(Battle.NameLine(u), s, 0xFFFFFFFF) ?? Text.Render(CharacterNames.Of(u.Icon), 14 * s, 0xFFFFFFFF);
        DrawText(name, x + 6 * s, y + 3 * s);
        var lv = Text.Render($"LV·{u.Level}", fs, 0xFFFFFFFF);
        DrawText(lv, x + (W - 6) * s - lv.W, y + 3 * s);
        void Bar(string label, int row, int now, int max, uint color)
        {
            int ry = y + row * s;
            var l = Text.Render(label, fs, 0xFFFFFFFF);
            DrawText(l, x + 6 * s, ry + (8 * s - l.H) / 2);
            var n = Text.Render($"{now}", fs, 0xFFFFFFFF);
            DrawText(n, x + (W - 6) * s - n.W, ry + (8 * s - n.H) / 2);
            int barX = x + 24 * s, barW = (W - 30) * s - Math.Max(n.W, 22 * s), barH = 6 * s;
            FillRect(barX, ry + s, barW, barH, 0xFF3A4670);   // 막대 바탕 — 검정은 너무 짙어 창 바탕보다 조금 어두운 남색으로
            if (max <= 0) return;
            // 빈 몫 — HP 는 빨강, MP 는 어두운 남색(빨강이면 MP 가 빨갛게 보여 헷갈린다, w-124)
            FillRect(barX + s, ry + 2 * s, barW - 2 * s, barH - 2 * s, label == "HP" ? 0xFFC02020 : 0xFF283050);
            FillRect(barX + s, ry + 2 * s, (barW - 2 * s) * Math.Clamp(now, 0, max) / max, barH - 2 * s, color);
        }
        Bar("HP", 21, hp, u.MaxHp, 0xFFF0C030);
        Bar("MP", 31, u.Mp, u.MaxMp, MpColor);
    }

    private readonly Dictionary<(int, int, uint), Text.Image?> _nameImages = new();

    /// <summary>이름 표(FDTXT 0) 줄을 원본 글꼴로 — 한 점을 g 배로, 오른쪽 아래에 그림자 한 점. 빈 줄이면 null.</summary>
    private Text.Image? NameImage(int line, int g, uint color)
    {
        if (_nameImages.TryGetValue((line, g, color), out var img)) return img;
        try
        {
            _names ??= new NameTable(_dir);
            _font ??= new Font16(_dir);
        }
        catch (Exception e) when (e is IOException or IndexOutOfRangeException or ArgumentOutOfRangeException) { return null; }
        var font = _font;
        var codes = _names.Line(line).Where(font.Has).ToArray();
        if (_nameImages.Count > 300) _nameImages.Clear();
        return _nameImages[(line, g, color)] = codes.Length == 0 ? null : GlyphImage(font, codes, g, color);
    }

    /// <summary>이름 표 줄을 width 점 안으로 — 빈칸에서 줄을 나누고, 한 낱말이 넘치면 글자에서 나눈다.</summary>
    private List<Text.Image> NameRows(int line, int g, uint color, int width)
    {
        if (NameImage(line, g, color) is not { } whole) return [];
        if (whole.W <= width || _font is not { } font) return [whole];
        int fit = Math.Max(1, (width - g) / (Font16.Size * g));
        bool Blank(int code) { for (int i = 0; i < 256; i++) if (font.Pixel(code, i & 15, i >> 4)) return false; return true; }
        var rows = new List<Text.Image>();
        var left = _names!.Line(line).Where(font.Has).ToList();
        while (true)
        {
            while (left.Count > 0 && Blank(left[0])) left.RemoveAt(0);
            while (left.Count > 0 && Blank(left[^1])) left.RemoveAt(left.Count - 1);
            if (left.Count == 0) return rows;
            int n = Math.Min(fit, left.Count);
            if (n < left.Count)
                for (int k = n; k > 0; k--) if (Blank(left[k])) { n = k; break; }
            var row = left.Take(n).ToList();
            while (Blank(row[^1])) row.RemoveAt(row.Count - 1);
            rows.Add(GlyphImage(font, row, g, color));
            left.RemoveRange(0, n);
        }
    }

    private static Text.Image GlyphImage(Font16 font, IReadOnlyList<int> codes, int g, uint color)
    {
        int s = Font16.Size * g, w = s * codes.Count + g, h = s + g;
        var px = new uint[w * h];
        for (int pass = 0; pass < 2; pass++)   // 그림자 먼저, 그 위에 글자
            for (int i = 0; i < codes.Count; i++)
                for (int y = 0; y < Font16.Size; y++)
                    for (int x = 0; x < Font16.Size; x++)
                    {
                        if (!font.Pixel(codes[i], x, y)) continue;
                        int off = pass == 0 ? g : 0;
                        uint c = pass == 0 ? 0xFF000000 : color | 0xFF000000;
                        for (int yy = 0; yy < g; yy++)
                            for (int xx = 0; xx < g; xx++) px[(y * g + yy + off) * w + i * s + x * g + xx + off] = c;
                    }
        return new Text.Image(px, w, h);
    }


    private readonly Dictionary<int, uint[]?> _backs = new();

    /// <summary>전투 배경 BG.DAT 번호 i — 320x100 RLE(너비 · 높이 머리). 없으면 null.</summary>
    private uint[]? Back(int i)
    {
        if (_backs.TryGetValue(i, out var px)) return px;
        try
        {
            var e = Dat.Load(Path.Combine(_dir, "BG.DAT"), i);
            px = e.Length > 8 && Dat.U16(e, 0) == Motion.ScreenWidth ? Rle.Decode(e, 4, Motion.ScreenWidth, Dat.U16(e, 2), _pal) : null;
        }
        catch (Exception ex) when (ex is IOException or IndexOutOfRangeException or ArgumentOutOfRangeException) { px = null; }
        return _backs[i] = px;
    }

    /// <summary>
    /// 모션이 화면 어느 쪽에 그려져 있나 — 오른쪽 1, 왼쪽 0. 아직 제자리인 첫 컷의 가운데 x 로 본다.
    /// 컷 평균으로 보면 앞으로 뛰는 공격이 반대쪽으로 잡힌다.
    /// </summary>
    private static int SideOf(Motion m) => m.Frames[0].X + m.Frames[0].Width / 2.0 > Motion.ScreenWidth / 2.0 ? 1 : 0;

    /// <summary>공격 · 마법 모션이 그려진 쪽 — 첫 컷부터 화면만 한 이펙트면 자리를 알 수 없으니 서기 모션을 따른다.</summary>
    private int StrikeSide(Motion m, int icon) =>
        m.Frames[0].Width >= Motion.ScreenWidth * 3 / 4 && StandOf(icon) is { } stand ? SideOf(stand) : SideOf(m);

    private Motion? StandOf(int icon)
    {
        if (_stands.TryGetValue(icon, out var m)) return m;
        try { m = Motion.Load(_dir, icon, 0, _pal); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException) { m = null; }
        return _stands[icon] = m;
    }

    /// <summary>w x h 그림을 s 배로 — 좌우 뒤집기, 색 섞기(amount 0~255), 클립 상자 안에만.</summary>
    /// <summary>알파가 있는 그림을 k 배(실수)로 클립 안에 겹친다 — 바꿔 끼운 필살기 이펙트(w-161).</summary>
    private void BlendFrame(uint[] px, int w, int h, double x, double y, double k, (int X0, int Y0, int X1, int Y1) clip, double ky = 0, bool mirror = false)
    {
        if (ky <= 0) ky = k;
        int y0 = Math.Max(Math.Max(0, clip.Y0), (int)Math.Floor(y)), y1 = Math.Min(Math.Min(_fbH, clip.Y1), (int)Math.Ceiling(y + h * ky));
        int x0 = Math.Max(Math.Max(0, clip.X0), (int)Math.Floor(x)), x1 = Math.Min(Math.Min(_fbW, clip.X1), (int)Math.Ceiling(x + w * k));
        for (int yy = y0; yy < y1; yy++)
        {
            int sy = (int)((yy + 0.5 - y) / ky);
            if (sy < 0 || sy >= h) continue;
            for (int xx = x0; xx < x1; xx++)
            {
                int sx = (int)((xx + 0.5 - x) / k);
                if (sx < 0 || sx >= w) continue;
                if (mirror) sx = w - 1 - sx;
                uint c = px[sy * w + sx], a = c >> 24;
                if (a == 0) continue;
                ref uint d = ref _fb[yy * _fbW + xx];
                if (a == 255) { d = c; continue; }
                uint dv = d, na = 255 - a;
                d = 0xFF000000 | ((c >> 16 & 255) * a + (dv >> 16 & 255) * na) / 255 << 16 | ((c >> 8 & 255) * a + (dv >> 8 & 255) * na) / 255 << 8 | ((c & 255) * a + (dv & 255) * na) / 255;
            }
        }
    }

    private void BlitFrame(uint[] px, int w, int h, int x, int y, int s, bool mirror, uint tint, int amount,
                           (int X0, int Y0, int X1, int Y1) clip)
    {
        int y0 = Math.Max(Math.Max(0, clip.Y0), y), y1 = Math.Min(Math.Min(_fbH, clip.Y1), y + h * s);
        int x0 = Math.Max(Math.Max(0, clip.X0), x), x1 = Math.Min(Math.Min(_fbW, clip.X1), x + w * s);
        uint tr = tint >> 16 & 255, tg = tint >> 8 & 255, tb = tint & 255;
        for (int yy = y0; yy < y1; yy++)
        {
            int srow = (yy - y) / s * w;
            for (int xx = x0; xx < x1; xx++)
            {
                int sx = (xx - x) / s;
                uint c = px[srow + (mirror ? w - 1 - sx : sx)];
                if (c == 0) continue;
                if (amount > 0)
                {
                    uint Mix(uint v, uint t) => (uint)((v * (255 - amount) + t * amount) / 255);
                    c = Mix(c >> 16 & 255, tr) << 16 | Mix(c >> 8 & 255, tg) << 8 | Mix(c & 255, tb);
                }
                _fb[yy * _fbW + xx] = c | 0xFF000000;
            }
        }
    }

    // ── 사람 층에 칠하기(알파 섞기) ────────────────────────────────────────────

    /// <summary>칠하기 · 글을 이 줄 사이에만(파티 목록처럼 반쯤 걸친 카드) — 보통은 화면 전체.</summary>
    private int _clipTop, _clipBottom = int.MaxValue;

    private void FillRect(int x, int y, int w, int h, uint argb)
    {
        int x0 = Math.Max(0, x), y0 = Math.Max(_clipTop, Math.Max(0, y)), x1 = Math.Min(_fbW, x + w), y1 = Math.Min(Math.Min(_fbH, _clipBottom), y + h);
        for (int yy = y0; yy < y1; yy++)
            for (int xx = x0; xx < x1; xx++) Over(ref _fb[yy * _fbW + xx], argb);
    }

    private void DrawText(Text.Image img, int x, int y)
    {
        for (int yy = 0; yy < img.H; yy++)
        {
            int sy = y + yy;
            if ((uint)sy >= (uint)_fbH || sy < _clipTop || sy >= _clipBottom) continue;
            for (int xx = 0; xx < img.W; xx++)
            {
                int sx = x + xx;
                if ((uint)sx >= (uint)_fbW) continue;
                uint c = img.Px[yy * img.W + xx];
                if (c >> 24 != 0) Over(ref _fb[sy * _fbW + sx], c);
            }
        }
    }

    /// <summary>w x h 그림을 s 배로 — 클립 상자(cx0..cx1, cy0..cy1) 안에만.</summary>
    private void BlitScaled(uint[] px, int w, int h, int x, int y, int s, int cx0, int cy0, int cx1, int cy1)
    {
        int y0 = Math.Max(Math.Max(0, cy0), y), y1 = Math.Min(Math.Min(_fbH, cy1), y + h * s);
        int x0 = Math.Max(Math.Max(0, cx0), x), x1 = Math.Min(Math.Min(_fbW, cx1), x + w * s);
        for (int yy = y0; yy < y1; yy++)
        {
            int srow = (yy - y) / s * w;
            for (int xx = x0; xx < x1; xx++)
            {
                uint c = px[srow + (xx - x) / s];
                if (c != 0) _fb[yy * _fbW + xx] = c | 0xFF000000;
            }
        }
    }

    /// <summary>소수 배율(고를 때 확대 0.25배 단위)로 — 정수면 위의 것.</summary>
    private void BlitScaled(uint[] px, int w, int h, int x, int y, double s, int cx0, int cy0, int cx1, int cy1)
    {
        if (s == (int)s) { BlitScaled(px, w, h, x, y, (int)s, cx0, cy0, cx1, cy1); return; }
        int y0 = Math.Max(Math.Max(0, cy0), y), y1 = Math.Min(Math.Min(_fbH, cy1), y + (int)Math.Ceiling(h * s));
        int x0 = Math.Max(Math.Max(0, cx0), x), x1 = Math.Min(Math.Min(_fbW, cx1), x + (int)Math.Ceiling(w * s));
        for (int yy = y0; yy < y1; yy++)
        {
            int srow = (int)((yy - y) / s) * w;
            for (int xx = x0; xx < x1; xx++)
            {
                uint c = px[srow + (int)((xx - x) / s)];
                if (c != 0) _fb[yy * _fbW + xx] = c | 0xFF000000;
            }
        }
    }

    /// <summary>src 를 dst 위에 알파로 겹친다(둘 다 알파가 곱해지지 않은 BGRA).</summary>
    private static void Over(ref uint dst, uint src)
    {
        uint sa = src >> 24;
        if (sa == 255) { dst = src; return; }
        uint d = dst, da = d >> 24;
        uint oa = sa + da * (255 - sa) / 255;
        if (oa == 0) { dst = 0; return; }
        uint Mix(int shift) => Math.Min(255, ((src >> shift & 255) * sa + (d >> shift & 255) * da * (255 - sa) / 255) / oa);   // oa 를 버림해 256 이 될 수 있다(흰빛을 겹치면 검게 뒤집혔다)
        dst = oa << 24 | Mix(16) << 16 | Mix(8) << 8 | Mix(0);
    }
}

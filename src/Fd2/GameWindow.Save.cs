using Fd2.Data;

namespace Fd2;

/// <summary>
/// 장 이어가기와 기록(분석-세이브) — 원작 FD2.SAV 꼴 그대로 버전마다 %LOCALAPPDATA%\Fd2\saves\버전 이름\FD2.SAV 에 쓴다.
/// 새 게임은 사울 · 유니 · 아래스 · 카일로 1장(장면 0)부터, 이기면 동료 표를 고쳐 다음 장면(32 → 31 → 0 → … → 30)으로.
/// 이긴 뒤 원작의 마을처럼 마을 기록 칸 8개(원작 4 + 옆 파일 4) 가운데 하나에 기록할 수 있고, 타이틀의 「이어하기」가 슬롯을 읽는다.
/// 원작 폴더의 FD2.SAV 슬롯도 읽어 온다(쓰지는 않는다).
/// </summary>
internal sealed partial class GameWindow
{
    /// <summary>지금 하고 있는 이야기 — 새 게임 · 이어하기로 생기고, 지도 둘러보기에는 없다.</summary>
    private Campaign? _campaign;

    /// <summary>마지막 판정 — 2 이기면, 1 지면(<see cref="Battle.Judge"/>).</summary>
    private int _outcome;

    /// <summary>
    /// 기록은 버전마다 따로 — %LOCALAPPDATA%\Fd2\saves\버전 이름\FD2.SAV. 그 버전 기록이 아직 없으면
    /// 예전에 모든 버전이 함께 쓰던 %LOCALAPPDATA%\Fd2\FD2.SAV 를 한 번 베껴 온다(예전 것은 그대로 둔다).
    /// </summary>
    private string SavePath => _savePath ??= VersionSavePath();

    private string? _savePath;

    private string VersionSavePath()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fd2");
        string name = string.Concat(VersionName.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        string path = Path.Combine(root, "saves", name, "FD2.SAV"), shared = Path.Combine(root, "FD2.SAV");
        try
        {
            if (!File.Exists(path) && File.Exists(shared))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(shared, path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return path;
    }

    private string OriginalSavePath => Path.Combine(_dir, "FD2.SAV");

    /// <summary>장 번호 — 장면 0 이 1장. 프롤로그 장면(31 · 32)은 0.</summary>
    private static int ChapterOf(int scene) => scene is 31 or 32 ? 0 : scene + 1;

    private string ChapterName(int scene) => scene switch
    {
        31 or 32 => "프롤로그",
        _ => $"{ChapterOf(scene)}장",
    };

    /// <summary>새 이야기 — 프롤로그 끝(sub_3231B)의 넷으로 1장부터.</summary>
    private void NewCampaign()
    {
        _campaign = Campaign.NewGame(_battle);
        _campaign.NextScene = 0;
    }

    /// <summary>이야기의 다음 장면을 시작한다.</summary>
    private void PlayCampaign()
    {
        if (_campaign is null) return;
        PlayOrDeploy();
    }

    /// <summary>판정이 났다 — 이긴 장면이면 동료 표를 고치고 다음 장면으로 넘길 차례를 정한다.</summary>
    /// <summary>싸움을 시작할 때의 동료 표 — 지면 이리로 되돌린다.</summary>
    private List<byte[]>? _partyAtStart;

    private void OnOutcome(int outcome)
    {
        _outcome = outcome;
        PlayEnd(outcome == 2 ? "win" : "lose");
        if (outcome == 1 && _campaign is { } lost && _partyAtStart != null)
        {
            lost.Party.Clear();
            lost.Party.AddRange(_partyAtStart.Select(r => (byte[])r.Clone()));
            if (_poolAtStart != null) { lost.Shared.Clear(); lost.Shared.AddRange(_poolAtStart); }
        }
        if (outcome != 2 || _campaign is not { } c) return;
        c.AfterVictory(_scene.Units, addNew: !UseEvents, reviveAll: _reviveAll);
        c.Gold = _battle.Gold;
        c.NextScene = _scene.Index == Campaign.FinalScene ? Campaign.FinalScene + 1 : Campaign.NextOf(_scene.Index);
    }

    /// <summary>판정 뒤 메뉴 — 이기면 다음 장 · 기록 · 타이틀, 지면 다시 · 타이틀.</summary>
    private void OpenOverMenu()
    {
        _stage = MenuStage.Over;
        _menu.Clear();
        ClearSelection();
        if (_outcome == 2 && _endingKind != 0)
        {
            _menu.Add(("끝 — 엔딩 보기", StartEnding, default));
        }
        else if (_outcome == 2 && _campaign is { } c)
        {
            // 다음 장 앞에 마을이 있으면 묻지 않고 바로 마을로(사용자 요청, 원작처럼) — 기록은 주점, 다음 장은 출구
            if (c.NextScene < _sceneCount && c.NextScene <= Campaign.FinalScene && HasTown && _tables?.ShopFor(c.NextScene) != null)
            {
                OpenTownMenu();
                return;
            }
            if (c.NextScene < _sceneCount && c.NextScene <= Campaign.FinalScene)
            {
                _menu.Add(($"다음 장으로 — {ChapterName(c.NextScene)}", PlayCampaign, default));
                if (HasTown) _menu.Add(($"마을 — 주점 · 상점 · 교회 (소지금 {c.Gold}원)", OpenTownMenu, default));
                _menu.Add(("기록하기", OpenSlotMenu, default));
            }
            else _menu.Add(("끝 — 이야기를 다 했습니다", ToTitle, default));
        }
        else if (_campaign != null) _menu.Add(("이 장 다시 하기", PlayCampaign, default));
        else _menu.Add(("다시 하기", () => StartBattle(_scene.Index), default));
        _menu.Add(("타이틀로", ToTitle, default));
        _menuIndex = 0;
        _bs = BattleState.Menu;
    }

    /// <summary>마을 기록 칸 수 — 원작 FD2.SAV 는 네 칸이 꽉 차서, 5번부터는 같은 꼴의 옆 파일(기록2.SAV)에 둔다.</summary>
    private const int TownSlots = SaveFile.Slots * 2;

    /// <summary>마을 기록 칸 k(0 ~ 7)가 든 파일과 그 파일 안의 칸.</summary>
    private (string Path, int Slot) TownSlotAt(int k) => k < SaveFile.Slots
        ? (SavePath, k)
        : (Path.Combine(Path.GetDirectoryName(SavePath)!, $"기록{k / SaveFile.Slots + 1}.SAV"), k % SaveFile.Slots);

    private Campaign? ReadTownSlot(int k)
    {
        var (path, slot) = TownSlotAt(k);
        return SaveFile.Load(path).ReadSlot(slot);
    }

    private void WriteTownSlot(int k, Campaign c, DateTime? when = null)
    {
        var (path, slot) = TownSlotAt(k);
        var save = SaveFile.Load(path);
        if (File.Exists(path)) save.KeepBattleTime(File.GetLastWriteTime(path));   // 첫 파일에는 전황 1 도 들었다 — 파일 시각이 바뀌기 전에
        save.WriteSlot(slot, c, when ?? DateTime.Now);
        save.Save(path);
        _hasSaves = null;
    }

    /// <summary>기록할 칸 고르기 — 원작 마을의 기록(sub_2968D)처럼, 칸은 여덟.</summary>
    private void OpenSlotMenu()
    {
        _stage = MenuStage.Over;
        _menu.Clear();
        for (int k = 0; k < TownSlots; k++)
        {
            int slot = k;
            _menu.Add((SlotLabel(k), () => WriteSlot(slot), default));
        }
        _menu.Add(("돌아가기", OpenOverMenu, default));
        _menuIndex = 0;
        _bs = BattleState.Menu;
    }

    private void WriteSlot(int k, Action? after = null)
    {
        after ??= OpenOverMenu;
        if (_campaign is not { } c) return;
        c.Music = (byte)(_settings.Music ? 1 : 0);
        try
        {
            WriteTownSlot(k, c);
            ShowBanner($"기록 {k + 1} 에 남겼습니다", after, 0.9);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ShowBanner($"기록하지 못했습니다 — {e.Message}", after, 1.5);
        }
    }

    private static string SlotDetail(Campaign c) => $"동료 {c.Party.Count}명";   // 돈은 안 보인다(w-144)

    private string SlotLabel(int k) => ReadTownSlot(k) is { } c
        ? $"{ChapterName(c.NextScene)} 앞 · 동료 {c.Party.Count}명 · 소지금 {c.Gold}"
        : "빈 칸";

    // ── 타이틀의 이어하기 ────────────────────────────────────────────────────

    // ── 싸움 중 기록(전황기록) ───────────────────────────────────────────────

    /// <summary>손으로 기록하는 전황 칸 수 — 1번은 FD2.SAV 의 전황(원작과 같은 자리), 2번부터는 따로 파일.</summary>
    private const int BattleSlots = 8;

    /// <summary>자동저장 — 우리 차례가 열릴 때마다 턴 번호 % 3 칸에(최근 3턴이 남는다).</summary>
    private const int AutoSlots = 3;

    private string BattleSlotPath(bool auto, int k) =>
        !auto && k == 0 ? SavePath : Path.Combine(Path.GetDirectoryName(SavePath)!, auto ? $"자동{k + 1}.SAV" : $"전황{k + 1}.SAV");

    private static BattleRecord? ReadBattleAt(string path) => File.Exists(path) ? SaveFile.Load(path).ReadBattle() : null;

    private static string When(DateTime at) => at.ToString("MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>싸움 중 기록의 일시 — 기록에 적힌 것, 옛 기록이면 파일 시각.</summary>
    private static DateTime BattleTime(BattleRecord b, string path) => b.SavedAt ?? File.GetLastWriteTime(path);

    /// <summary>전황 칸 고르기 — save 면 기록할 칸(덮어쓰면 묻는다), 아니면 부를 기록.</summary>
    private void OpenBattleSlots(bool save)
    {
        _stage = MenuStage.Slots;
        _menu.Clear();
        _menuGlyphs.Clear(); _menuIcons.Clear();
        if (save)
        {
            for (int k = 0; k < BattleSlots; k++)
            {
                int slot = k;
                var b = ReadBattleAt(BattleSlotPath(false, k));
                // 장 · 장 제목(원작 글 550 + 장면, 원작 글꼴) · 저장한 시간만(사용자 요청 w-153) —  자리에 장 제목 그림
                bool has = b != null && b.Scene < _sceneCount;
                string label = has ? $"{ChapterName(b!.Scene)}   {When(BattleTime(b, BattleSlotPath(false, k)))}" : "빈 칸";
                if (has && b!.Scene < 30) _menuGlyphs[_menu.Count] = 550 + b.Scene;
                _menu.Add((label, () => AskSys(TxtAskSave, () => SaveBattleRecord(BattleSlotPath(false, slot))), default));
            }
        }
        else
        {
            // 전황 · 자동저장에 더해 마을 기록(기록 1~8)과 원작 기록도 — 타이틀 Load 와 같은 목록(사용자 요청)
            foreach (var (label, camp) in ContinueSlots())
                _menu.Add((label, () => AskSys(TxtAskLoad, () => SysBanner(TxtWait, "기다리세요.", () => ContinueFrom(camp))), default));
        }
        _menu.Add(("돌아가기", OpenRecordMenu, default));
        _menuIndex = 0;
        _bs = BattleState.Menu;
    }

    /// <summary>자동저장 — 우리 차례가 열릴 때, 턴 % 3 칸에 말없이(실패해도 놀이는 그대로).</summary>
    private void AutoSaveBattle()
    {
        if (!InBattle || _outcome != 0) return;
        PlaySaveOpen();
        SaveBattleRecord(BattleSlotPath(true, Turn % AutoSlots), quiet: true);
    }

    /// <summary>
    /// 지금 싸움을 기록한다(원작 시스템 메뉴의 전황기록, sub_19DF7) — 우리 차례에만. 마을 슬롯은 그대로 둔다.
    /// path 가 FD2.SAV 면 그 안의 전황 자리에, 아니면 전황만 든 따로 파일에. quiet 면 알림 없이(자동저장).
    /// </summary>
    private void SaveBattleRecord() => SaveBattleRecord(SavePath);

    private void SaveBattleRecord(string path, bool quiet = false)
    {
        var b = new BattleRecord
        {
            Scene = _scene.Index, Turn = Turn, Gold = _battle.Gold, ViewX = Math.Max(0, _camX / T), ViewY = Math.Max(0, _camY / T),
            CursorX = _cursor.X, CursorY = _cursor.Y, Info = InfoNow(), Music = (byte)(_settings.Music ? 1 : 0),
        };
        if (_campaign != null) b.Party.AddRange(_campaign.Party);
        else b.Party.AddRange(_scene.Units.Where(u => u.Side == Side.Player && !u.Ai).Select(HeroRecord.From));
        var bySlot = _scene.Units.Where(u => u.Slot >= 0).ToDictionary(u => u.Slot);
        for (int i = 0; i < _scene.SlotCount; i++) b.Units.Add(bySlot.TryGetValue(i, out var u) ? HeroRecord.From(u) : null);
        b.Chests.UnionWith(_battle.OpenedChests);
        b.Shared.AddRange(Pool);   // 공통 가방(세이브 옆 파일)
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var save = SaveFile.Load(path);
            save.WriteBattle(b, DateTime.Now);
            save.Save(path);
            _hasSaves = null;
            if (!quiet) SysBanner(TxtSaved, "전황을 기록했습니다", () => _bs = BattleState.Select);   // 원작 「전황기록완료」
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!quiet) ShowBanner($"기록하지 못했습니다 — {e.Message}", () => _bs = BattleState.Select, 1.5);
        }
    }

    /// <summary>지금 장면 정보 — 사건이 켠 사건 줄 차례를 넣는다(원작은 장면 정보를 그 자리에서 고친다).</summary>
    private byte[] InfoNow()
    {
        var info = (byte[])_scene.Info.Clone();
        for (int k = 0; k < _scene.EventLines.Count && 3 + 3 * k < info.Length; k++) info[3 + 3 * k] = (byte)_scene.EventLines[k].Turn;
        return info;
    }

    /// <summary>싸움 중 기록을 불러온다(sub_10010) — 그 장면을 띄우고 사람들을 기록대로, 우리 차례부터.</summary>
    private void LoadBattleRecord(BattleRecord b)
    {
        PlayEnd("quit");   // 하던 판이 있으면 장면을 바꾸기 전에 닫는다
        _continueOpen = false;
        if (!_icons.RoyalsMoved) foreach (var r in b.Party.Concat(b.Units)) if (r != null) HeroRecord.FixKaras(r);
        _campaign = new Campaign { NextScene = b.Scene, Gold = b.Gold };
        _campaign.Party.AddRange(b.Party);
        _campaign.Shared.AddRange(b.Shared);
        SweepRecords();   // 옛 기록이면 동료 가방의 소모품을 공통 가방으로
        _partyAtStart = _campaign.Party.Select(r => (byte[])r.Clone()).ToList();
        _screen = Screen.Game;
        LoadScene(b.Scene, new List<byte[]>());
        var units = b.Units.Select((r, i) => (r, i))
            .Where(x => x.r != null && !HeroRecord.Gone(x.r))
            .Select(x => HeroRecord.Restore(x.r!, x.i, _scene.RoyalsMoved, _battle))
            .Where(u => _scene.Inside(u.X, u.Y) && u.Icon < _icons.Characters)
            .ToList();
        _scene.Restore(units, b.Units.Count);
        // 기록의 장면 정보에서 상자 내용(바꾼 물건)과 사건 줄을 되살린다
        for (int k = 0; k < _scene.Chests.Count && 85 + 3 * k < b.Info.Length; k++)
            _scene.SetChest(k, b.Info[83 + 3 * k], b.Info[84 + 3 * k] | b.Info[85 + 3 * k] << 8);
        for (int k = 0; k < _scene.EventLines.Count && 5 + 3 * k < b.Info.Length; k++) _scene.EventLines[k].Turn = b.Info[3 + 3 * k];
        _battle.Turn = Math.Max(1, b.Turn);
        _battle.Gold = b.Gold;
        _battle.OpenedChests.Clear();
        _battle.OpenedChests.UnionWith(b.Chests);
        _scene.ShowOpenedChests(_battle.OpenedChests);
        _forcedOutcome = 0;
        _enemyPhase = false;
        _outcome = 0;
        SetMusic(PlayerMusic);
        _selected = units.Find(u => u.Side == Side.Player);
        _cursor = (b.CursorX, b.CursorY);
        _centerCursor = true;
        _bs = BattleState.Select;
        SweepUnits();
        _poolAtStart = Pool.ToList();
        PlayBegin("load");   // 플레이 통계 — 불러온 판(w-93)
    }

    /// <summary>이어 할 수 있는 기록 — 리메이크 전황 · 자동 · 마을 기록을 새것부터, 그다음 원작 폴더의 기록(있는 것만).</summary>
    private List<(string Label, Campaign Campaign)> ContinueSlots()
    {
        var list = new List<(string Label, Campaign Campaign, DateTime? At)>();
        _slotFiles.Clear();
        void Add(string label, Campaign c, DateTime? at, string file, int slot = -1)
        {
            list.Add((at is { } t ? $"{label} · {When(t)}" : label, c, at));
            _slotFiles[c] = (file, slot);
        }
        // 카드 큰 글은 장(전황은 「3장」, 기록은 「3장 앞」), 아랫줄에 어느 칸인지 · 턴 · 동료 · 돈(사용자 요청 w-105)
        for (int k = 0; k < BattleSlots; k++) AddBattle(false, k, $"전황 {k + 1}");
        for (int k = 0; k < AutoSlots; k++) AddBattle(true, k, "자동");
        void AddBattle(bool auto, int k, string kind)
        {
            string path = BattleSlotPath(auto, k);
            if (ReadBattleAt(path) is not { } b || b.Scene >= _sceneCount) return;
            b.SavedAt = BattleTime(b, path);
            Add($"{ChapterName(b.Scene)} — {kind} · {b.Turn}턴", BattleCampaign(b), b.SavedAt, path);
        }
        for (int k = 0; k < TownSlots; k++)
            if (ReadTownSlot(k) is { } c && c.NextScene < _sceneCount)
                Add($"{ChapterName(c.NextScene)} 앞 — 기록 {k + 1} · {SlotDetail(c)}", c, c.SavedAt, TownSlotAt(k).Path, TownSlotAt(k).Slot);
        // 새것부터(w-211) — 일시를 모르는 옛 마을 기록은 칸 차례로 그 뒤, 원작 기록은 맨 끝
        list = list.OrderByDescending(x => x.At ?? DateTime.MinValue).ToList();
        if (File.Exists(OriginalSavePath))
        {
            var orig = SaveFile.Load(OriginalSavePath);
            if (orig.ReadBattle() is { } ob && ob.Scene < _sceneCount) Add($"{ChapterName(ob.Scene)} — 원작 전황 · {ob.Turn}턴", BattleCampaign(ob), null, OriginalSavePath);
            for (int k = 0; k < SaveFile.Slots; k++)
                if (orig.ReadSlot(k) is { } c && c.NextScene < _sceneCount) Add($"{ChapterName(c.NextScene)} 앞 — 원작 기록 {k + 1} · {SlotDetail(c)}", c, null, OriginalSavePath, k);
        }
        return list.Select(x => (x.Label, x.Campaign)).ToList();
    }

    private bool _continueOpen;
    private bool? _hasSaves;
    private int _continueRow;
    private List<(string Label, Campaign Campaign)> _continueList = new();

    /// <summary>싸움 중 「전황 부르기」 — 타이틀 Load 와 똑같은 불러오기 화면(전황 · 자동 · 기록 · 원작, 사용자 요청 w-105). 돌아가기면 싸움으로.</summary>
    private bool _loadFromGame;

    /// <summary>주점 「불러오기」에서 열었나(w-210) — 싸움 중 기록(전황 · 자동 · 원작 전황)은 뺀다.</summary>
    private bool _loadTownOnly;

    /// <summary>불러오기 화면에 보일 기록.</summary>
    private List<(string Label, Campaign Campaign)> LoadList() =>
        _loadTownOnly ? ContinueSlots().Where(s => s.Campaign.Battle == null).ToList() : ContinueSlots();

    /// <summary>주점의 불러오기 — 타이틀 Load 와 같은 화면, 돌아가기면 주점으로(w-210).</summary>
    private void OpenTavernLoad()
    {
        _loadTownOnly = true;
        OpenLoadFromGame();
    }

    private void OpenLoadFromGame()
    {
        PlaySfx(Sound.UiBank, Sound.Menu);
        _menu.Clear();
        _bs = BattleState.Select;
        _titleBack ??= TitleImage();
        _loadFromGame = true;
        _screen = Screen.Title;
        OpenContinue();
        _titleIndex = 0;
    }

    /// <summary>불러오기 화면을 닫는다 — 싸움에서 왔으면 싸움으로, 아니면 타이틀 첫 메뉴로.</summary>
    private void CloseContinue()
    {
        if (_shareMode) { _shareMode = false; return; }   // 보낼 기록 고르기 중이면 그것만 그만
        _continueOpen = false;
        _titleIndex = 0;
        if (_loadFromGame) { _loadFromGame = false; _screen = Screen.Game; }
        if (_loadTownOnly) { _loadTownOnly = false; OpenTavern(); }
    }

    // ── 세이브 보내기(폰, 사용자 요청 w-169) — 불러오기 화면 아래 「세이브 보내기」를 누르고 카드를 고르면
    // 그 기록이 든 파일(+ 공통 가방 옆 파일)을 압축 없이 그대로 안드로이드 공유 창(카톡 · 이메일 · 메신저 …)에 넘긴다
    // (처음엔 .zip 으로 묶었다 — 받는 쪽이 풀어야 해서 파일 그대로, fb-89) ──

    /// <summary>파일 공유 창 띄우기(파일들, 제목, 함께 갈 글) — 안드로이드 MainActivity 가 채운다. PC 는 없음(단추도 안 보인다).</summary>
    internal static Action<string[], string, string>? SaveSharer = null;

    /// <summary>불러오기 카드마다 그 기록이 든 파일과 마을 기록 칸(−1 이면 싸움 중 기록).</summary>
    private readonly Dictionary<Campaign, (string Path, int Slot)> _slotFiles = new(ReferenceEqualityComparer.Instance);

    /// <summary>보낼 기록 고르기 중 — 카드를 누르면 불러오지 않고 보낸다.</summary>
    private bool _shareMode;

    /// <summary>고르기 중 카드를 누르면 지운다(버그 리포트 #33) — 여러 개를 이어 지울 수 있게 「고르기 그만」까지 남는다.</summary>
    private bool _pickForDelete;

    private void OpenDeletePick()
    {
        PlaySfx(Sound.UiBank, Sound.Menu);
        _shareMode = _pickForDelete = !(_shareMode && _pickForDelete);
    }

    /// <summary>고른 기록을 묻고 지운다 — 원작 폴더의 기록은 읽기만 하므로 안 지운다.</summary>
    private void AskDeleteSave(string label, Campaign c)
    {
        if (!_slotFiles.TryGetValue(c, out var at)) return;
        if (at.Path == OriginalSavePath) { Toast("원작 폴더의 기록은 지우지 않습니다"); return; }
        AskChoice("이 기록을 지울까요? 되돌릴 수 없습니다", [$"지우기: {label}"], _ =>
        {
            try
            {
                var save = SaveFile.Load(at.Path);
                if (at.Slot >= 0) save.ClearSlot(at.Slot); else save.ClearBattle();
                save.Save(at.Path);
                _hasSaves = null;
                _continueDirty = true;
                Toast("지웠습니다");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Toast($"지우지 못했습니다 — {e.Message}"); }
        });
    }

    private void PickSlot(string label, Campaign c)
    {
        if (!_shareMode) { ContinueFrom(c); return; }
        if (_pickForDelete) { AskDeleteSave(label, c); return; }
        _shareMode = false;
        if (_pickForCode) { UploadSaveCode(label, c); return; }   // 코드로 올리기(w-171, GameWindow.SaveCode.cs)
        if (!_slotFiles.TryGetValue(c, out var from) || from.Path is var path && !File.Exists(path)) { Toast("보낼 파일을 찾지 못했습니다"); return; }
        try
        {
            // 다른 앱에 내는 곳(안드로이드 SaveShare.Files 가 이 폴더만 낸다)에 원래 이름 그대로 베낀다 — 받은 쪽은 기록 폴더에 넣기만
            string dir = Path.Combine(Path.GetTempPath(), "fd2-share");
            Directory.CreateDirectory(dir);
            foreach (var old in Directory.GetFiles(dir)) try { File.Delete(old); } catch (IOException) { }
            var files = new List<string>();
            foreach (var f in new[] { path, path + ".공통가방.json" })
                if (File.Exists(f))
                {
                    string to = Path.Combine(dir, Path.GetFileName(f));
                    File.Copy(f, to, true);
                    files.Add(to);
                }
            string title = $"용의기사2 세이브 — {label}";
            string note = $"{title}\n버전 {VersionName} · 게임 {AppVersion}\n받은 파일을 같은 이름 그대로 기록 폴더(saves/{VersionName}/)에 넣으면 됩니다.";
            SaveSharer?.Invoke(files.ToArray(), title, note);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Toast($"보내지 못했습니다 — {e.Message}");
        }
    }

    private void OpenContinue()
    {
        _shareMode = false;
        _continueList = LoadList();
        _continueRow = 0;
        _loadTop = 0;
        _loadFollow = true;
        _continueOpen = true;
    }

    /// <summary>싸움 중 기록을 이어하기 목록에 넣는 꼴 — <see cref="Campaign.Battle"/> 이 있으면 그 싸움부터.</summary>
    private static Campaign BattleCampaign(BattleRecord b)
    {
        var c = new Campaign { NextScene = b.Scene, Gold = b.Gold, Battle = b };
        c.Shared.AddRange(b.Shared);
        return c;
    }

    private void ContinueFrom(Campaign c)
    {
        _loadFromGame = _loadTownOnly = false;
        // 마을에서 불렀으면 그 마을을 닫는다 — 마을 없는 장이면 바로 싸움이다
        (_town, _townBack, _townTop, _townButtons) = (null, null, false, false);
        _menuGlyphs.Clear(); _menuIcons.Clear();
        if (c.Battle is { } b) { LoadBattleRecord(b); return; }
        PlayEnd("quit");   // 싸움 중에 마을 기록을 부르면 하던 판은 그만둔 판으로
        _continueOpen = false;
        _campaign = c;
        if (!_icons.RoyalsMoved) foreach (var r in c.Party) HeroRecord.FixKaras(r);
        // 다음 장 앞에 마을이 있으면 마을에서 이어 간다(기록은 마을 주점에서 한다, 사용자 제보) — 전장은 출구로
        if (c.NextScene < _sceneCount && HasTown && _tables?.ShopFor(c.NextScene) != null)
        {
            _screen = Screen.Game;
            LoadScene(c.NextScene, c.Ready.ToList());   // 마을 그림에 세울 앞장선 사람까지
            _battle.Gold = c.Gold;
            _outcome = 2;   // 마을 화면은 이긴 뒤 화면이다
            _endingKind = 0;
            _shopAt = 1;
            OpenTownMenu();
            return;
        }
        PlayCampaign();
    }
}

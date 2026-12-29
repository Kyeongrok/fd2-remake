using System.Buffers.Binary;
using System.Text.Json;

namespace Fd2.Data;

/// <summary>
/// 원작 세이브 FD2.SAV(분석-세이브) — 22987 바이트 고정, 통째로 XOR(sub_4DF28), 끝 4바이트 앞까지의 바이트 합(sub_4DF09).
/// 0 ~ 12500 은 싸움 중 기록(전황기록) 하나, 12587 + 2600k 는 마을 기록 슬롯 4개(k = 0..3).
/// </summary>
/// <remarks>
/// 리메이크는 같은 꼴로 %LOCALAPPDATA%\Fd2 에 쓴다 — 원작 폴더의 FD2.SAV 는 읽기만 한다(원작으로 이어 할 수 있게 꼴을 지킨다).
/// </remarks>
public sealed class SaveFile
{
    public const int Size = 22987, SumAt = 22983, Slots = 4, SlotBase = 12587, SlotSize = 2600;
    public const int Empty = 255;

    // 싸움 중 기록 자리
    public const int BattleInfo = 0, BattleInfoSize = 2211, BattleParty = 2211, BattleUnits = 4771, BattleUnitMax = 96,
        BattleChests = 12451, BattleTurn = 12483, BattleUnitCount = 12484, BattleScene = 12485, BattleView = 12486,
        BattleCursor = 12488, BattlePartyCount = 12492, BattleGold = 12493;

    /// <summary>풀린 자료 22987 바이트.</summary>
    public byte[] Data { get; }

    /// <summary>
    /// 공통 가방(리메이크 모드, w-114) — 원작 꼴은 크기가 정해져 있어 세이브 옆 파일(이름 + 「.공통가방.json」)에 둔다.
    /// 「0」~「3」 마을 슬롯, 「battle」 싸움 중 기록. 원작 폴더 세이브처럼 옆 파일이 없으면 비어 있다.
    /// </summary>
    private Dictionary<string, List<int>> _shared = new();

    private static string SharedPath(string path) => path + ".공통가방.json";

    private SaveFile(byte[] plain) => Data = plain;

    /// <summary>빈 세이브 — 원작처럼 0xFF 로 채운다(슬롯 4개 · 싸움 중 기록 모두 빔).</summary>
    public static SaveFile New()
    {
        var d = new byte[Size];
        Array.Fill(d, (byte)0xFF);
        return new SaveFile(d);
    }

    /// <summary>파일을 읽어 푼다 — 없거나 크기가 다르면 빈 세이브.</summary>
    public static SaveFile Load(string path)
    {
        try
        {
            var raw = File.ReadAllBytes(path);
            if (raw.Length != Size) return New();
            Crypt(raw);
            var f = new SaveFile(raw);
            try
            {
                if (File.Exists(SharedPath(path)))
                    f._shared = JsonSerializer.Deserialize<Dictionary<string, List<int>>>(File.ReadAllText(SharedPath(path))) ?? new();
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            return f;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return New(); }
    }

    /// <summary>검사합을 넣고 걸어서 쓴다(sub_19DF7 · sub_2968D 차례).</summary>
    public void Save(string path)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(Data.AsSpan(SumAt), Sum(Data));
        var raw = (byte[])Data.Clone();
        Crypt(raw);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, raw);
        File.Move(tmp, path, overwrite: true);
        var keep = _shared.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (keep.Count > 0) File.WriteAllText(SharedPath(path), JsonSerializer.Serialize(keep));
        else if (File.Exists(SharedPath(path))) File.Delete(SharedPath(path));
    }

    /// <summary>파일에 쓸 바이트(검사합 · 걸기까지) — 세이브 코드로 올릴 때(w-171).</summary>
    public byte[] ToBytes()
    {
        BinaryPrimitives.WriteUInt32LittleEndian(Data.AsSpan(SumAt), Sum(Data));
        var raw = (byte[])Data.Clone();
        Crypt(raw);
        return raw;
    }

    /// <summary>공통 가방 옆 파일 내용 — 비었으면 null.</summary>
    public string? SharedJson
    {
        get
        {
            var keep = _shared.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key, kv => kv.Value);
            return keep.Count > 0 ? JsonSerializer.Serialize(keep) : null;
        }
    }

    /// <summary>파일 바이트와 공통 가방 옆 파일 내용에서 — 크기가 다르면 null.</summary>
    public static SaveFile? FromBytes(byte[] raw, string? sharedJson)
    {
        if (raw.Length != Size) return null;
        raw = (byte[])raw.Clone();
        Crypt(raw);
        var f = new SaveFile(raw);
        if (sharedJson is { Length: > 0 })
            try { f._shared = JsonSerializer.Deserialize<Dictionary<string, List<int>>>(sharedJson) ?? new(); }
            catch (JsonException) { }
        return f;
    }

    /// <summary>XOR — 열쇠 165 에서 바이트마다 k = rol16(k − 28652, 3), b ^= k &amp; 0xFF. 걸기 = 풀기.</summary>
    public static void Crypt(byte[] b)
    {
        int k = 165;
        for (int i = 0; i < b.Length; i++)
        {
            k = (k - 28652) & 0xFFFF;
            k = ((k << 3) | (k >> 13)) & 0xFFFF;
            b[i] ^= (byte)k;
        }
    }

    public static uint Sum(byte[] plain)
    {
        uint s = 0;
        for (int i = 0; i < SumAt; i++) s += plain[i];
        return s;
    }

    /// <summary>검사합이 맞나 — 싸움 중 기록을 불러오기 전에 본다(sub_10010, 틀리면 글 436).</summary>
    public bool SumOk => BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(SumAt)) == Sum(Data);

    // ── 저장한 일시(w-211) — 원작이 안 쓰는 자리에 「FD2T」 + 유닉스 초 4바이트. 원작 파일은 찌꺼기가 있을 수 있어 표시가 맞을 때만 읽는다 ──

    private const int BattleStamp = 12501, SlotStamp = 2570;

    private DateTime? StampAt(int at) =>
        Data.AsSpan(at, 4).SequenceEqual("FD2T"u8) ? DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(at + 4))).LocalDateTime : null;

    private void Stamp(int at, DateTime when)
    {
        "FD2T"u8.CopyTo(Data.AsSpan(at));
        BinaryPrimitives.WriteUInt32LittleEndian(Data.AsSpan(at + 4), (uint)new DateTimeOffset(when).ToUnixTimeSeconds());
    }

    /// <summary>일시가 없는 옛 싸움 중 기록에 적는다 — 같은 파일의 마을 칸을 쓰면 파일 시각이 바뀌므로 그 전에.</summary>
    public void KeepBattleTime(DateTime when)
    {
        if (BattleSceneIndex != null && StampAt(BattleStamp) == null) Stamp(BattleStamp, when);
    }

    // ── 마을 기록 슬롯 ──────────────────────────────────────────────────────

    private static int SlotAt(int k) => SlotBase + SlotSize * k;

    /// <summary>슬롯 k 의 다음에 할 장면 — 빈 슬롯이면 null.</summary>
    public int? SlotScene(int k) => Data[SlotAt(k) + 2560] is var s and not Empty ? s : null;

    public Campaign? ReadSlot(int k)
    {
        int at = SlotAt(k);
        if (SlotScene(k) is not { } scene) return null;
        int n = Math.Min(Campaign.MaxParty, (int)Data[at + 2561]);
        var c = new Campaign { NextScene = scene, Gold = BinaryPrimitives.ReadInt32LittleEndian(Data.AsSpan(at + 2562)) };
        for (int i = 0; i < n; i++) c.Party.Add(Data.AsSpan(at + HeroRecord.Size * i, HeroRecord.Size).ToArray());
        (c.TerrainWindow, c.Option3, c.Music, c.Sound) = (Data[at + 2566], Data[at + 2567], Data[at + 2568], Data[at + 2569]);
        if (_shared.TryGetValue(k.ToString(), out var pool)) c.Shared.AddRange(pool);
        c.SavedAt = StampAt(at + SlotStamp);
        return c;
    }

    /// <summary>슬롯 k 에 쓴다 — when 은 저장한 일시, null 이면 모름(안 적는다).</summary>
    public void WriteSlot(int k, Campaign c, DateTime? when)
    {
        int at = SlotAt(k);
        Array.Clear(Data, at, 2560);
        for (int i = 0; i < c.Party.Count && i < Campaign.MaxParty; i++) c.Party[i].CopyTo(Data, at + HeroRecord.Size * i);
        Data[at + 2560] = (byte)c.NextScene;
        Data[at + 2561] = (byte)Math.Min(c.Party.Count, Campaign.MaxParty);
        BinaryPrimitives.WriteInt32LittleEndian(Data.AsSpan(at + 2562), c.Gold);
        (Data[at + 2566], Data[at + 2567], Data[at + 2568], Data[at + 2569]) = (c.TerrainWindow, c.Option3, c.Music, c.Sound);
        Array.Clear(Data, at + SlotStamp, 30);
        if (when is { } w) Stamp(at + SlotStamp, w);
        _shared[k.ToString()] = c.Shared.ToList();
    }

    /// <summary>슬롯 k 를 비운다(기록 지우기, 버그 리포트 #33).</summary>
    public void ClearSlot(int k)
    {
        Array.Fill(Data, (byte)Empty, SlotAt(k), SlotSize);
        _shared.Remove(k.ToString());
    }

    /// <summary>싸움 중 기록을 비운다 — 마을 슬롯은 그대로.</summary>
    public void ClearBattle()
    {
        Array.Fill(Data, (byte)Empty, 0, SlotBase);
        _shared.Remove("battle");
    }

    // ── 싸움 중 기록 ────────────────────────────────────────────────────────

    /// <summary>싸움 중 기록의 장면 — 없으면 null.</summary>
    public int? BattleSceneIndex => Data[BattleScene] is var s and not Empty ? s : null;

    /// <summary>
    /// 싸움 중 기록을 쓴다(sub_19DF7) — 슬롯은 그대로 두고 0 ~ 12500 만. 처음 쓰는 파일이면 슬롯 장면 넷은 0xFF(빈 칸) 그대로.
    /// </summary>
    public void WriteBattle(BattleRecord b, DateTime? when)
    {
        Array.Clear(Data, 0, SlotBase);
        b.Info.AsSpan(0, Math.Min(b.Info.Length, BattleInfoSize)).CopyTo(Data.AsSpan(BattleInfo));
        for (int i = 0; i < b.Party.Count && i < Campaign.MaxParty; i++) b.Party[i].CopyTo(Data, BattleParty + HeroRecord.Size * i);
        int n = Math.Min(b.Units.Count, BattleUnitMax);
        for (int i = 0; i < n; i++)
        {
            var r = b.Units[i] ?? HeroRecord.Absent();
            r.CopyTo(Data, BattleUnits + HeroRecord.Size * i);
        }
        foreach (int k in b.Chests) if (k is >= 0 and < 32) Data[BattleChests + k] = 1;
        Data[BattleTurn] = (byte)b.Turn;
        Data[BattleUnitCount] = (byte)n;
        Data[BattleScene] = (byte)b.Scene;
        (Data[BattleView], Data[BattleView + 1]) = ((byte)b.ViewX, (byte)b.ViewY);
        (Data[BattleCursor], Data[BattleCursor + 1]) = ((byte)b.CursorX, (byte)b.CursorY);
        (Data[BattleCursor + 2], Data[BattleCursor + 3]) = ((byte)Math.Max(0, b.CursorX - b.ViewX), (byte)Math.Max(0, b.CursorY - b.ViewY));
        Data[BattlePartyCount] = (byte)Math.Min(b.Party.Count, Campaign.MaxParty);
        BinaryPrimitives.WriteInt32LittleEndian(Data.AsSpan(BattleGold), b.Gold);
        (Data[12497], Data[12498], Data[12499], Data[12500]) = (b.Option3, b.TerrainWindow, b.Music, b.Sound);
        if (when is { } w) Stamp(BattleStamp, w);
        _shared["battle"] = b.Shared.ToList();
    }

    /// <summary>싸움 중 기록을 읽는다(sub_10010) — 없거나 검사합이 틀리면 null(원작은 글 436 「전황기록훼손됨」).</summary>
    public BattleRecord? ReadBattle()
    {
        if (BattleSceneIndex is not { } scene || !SumOk) return null;
        var b = new BattleRecord
        {
            Scene = scene, Turn = Data[BattleTurn], Gold = BinaryPrimitives.ReadInt32LittleEndian(Data.AsSpan(BattleGold)),
            ViewX = Data[BattleView], ViewY = Data[BattleView + 1], CursorX = Data[BattleCursor], CursorY = Data[BattleCursor + 1],
            Info = Data.AsSpan(BattleInfo, BattleInfoSize).ToArray(),
            Option3 = Data[12497], TerrainWindow = Data[12498], Music = Data[12499], Sound = Data[12500],
        };
        int party = Math.Min(Campaign.MaxParty, (int)Data[BattlePartyCount]);
        for (int i = 0; i < party; i++) b.Party.Add(Data.AsSpan(BattleParty + HeroRecord.Size * i, HeroRecord.Size).ToArray());
        int n = Math.Min(BattleUnitMax, (int)Data[BattleUnitCount]);
        for (int i = 0; i < n; i++) b.Units.Add(Data.AsSpan(BattleUnits + HeroRecord.Size * i, HeroRecord.Size).ToArray());
        for (int k = 0; k < 32; k++) if (Data[BattleChests + k] == 1) b.Chests.Add(k);
        if (_shared.TryGetValue("battle", out var pool)) b.Shared.AddRange(pool);
        b.SavedAt = StampAt(BattleStamp);
        return b;
    }
}

/// <summary>싸움 중 기록(「전황기록」) 한 벌 — 장면 · 차례 · 지도 위 사람(배열 번호 차례) · 동료 표 · 연 상자 · 돈 · 화면 · 커서.</summary>
public sealed class BattleRecord
{
    public int Scene, Turn, Gold, ViewX, ViewY, CursorX, CursorY;

    /// <summary>저장한 일시 — 적기 전(w-211) 기록이나 원작 기록이면 null.</summary>
    public DateTime? SavedAt;

    /// <summary>장면 정보(FDFIELD 3n+1) — 원작은 실행 중 바뀐 값(상자 내용 · 사건 줄)까지 담는다.</summary>
    public byte[] Info = [];

    public readonly List<byte[]> Party = new();

    /// <summary>배열 번호 i 의 사람 칸 — 없는 번호(못 세운 줄)는 null 로 써도 된다(쓸 때 「없음」 칸으로).</summary>
    public readonly List<byte[]?> Units = new();

    public readonly HashSet<int> Chests = new();
    public byte TerrainWindow = 1, Option3 = 1, Music = 1, Sound = 1;

    /// <summary>공통 가방(물건 번호들) — 세이브 옆 파일에.</summary>
    public readonly List<int> Shared = new();
}

/// <summary>장 사이에 이어지는 것 — 동료 표(80바이트 × 32), 돈, 다음에 할 장면, 설정 네 바이트.</summary>
public sealed class Campaign
{
    public const int MaxParty = 32;

    /// <summary>새 게임 차례(분석-장면): 프롤로그 32 → 31 → 0 → 1 → … → 29 → 30(끝).</summary>
    public static int NextOf(int scene) => scene switch { 32 => 31, 31 => 0, _ => scene + 1 };

    /// <summary>마지막 장면(엔딩 연출) — 이 장면을 이기면 끝.</summary>
    public const int FinalScene = 30;

    public readonly List<byte[]> Party = new();
    public int Gold;
    public int NextScene;

    /// <summary>읽어 온 마을 기록이 저장된 일시 — 적기 전(w-211) 기록이나 원작 기록이면 null.</summary>
    public DateTime? SavedAt;

    /// <summary>공통 가방(리메이크 모드, w-114) — 소모품 물건 번호들, 칸 제한 없음.</summary>
    public readonly List<int> Shared = new();
    public byte TerrainWindow = 1, Option3 = 1, Music = 1, Sound = 1;

    /// <summary>싸움 중 기록에서 왔으면 그 기록(이어하기가 장면 처음이 아니라 그 차례부터 연다).</summary>
    public BattleRecord? Battle;

    /// <summary>처음 동료 — 프롤로그 끝(sub_3231B)에 넣는 사울(0) · 유니(9) · 아래스(4) · 카일(30), 합류 레벨 그대로.</summary>
    public static Campaign NewGame(Battle battle)
    {
        var c = new Campaign { NextScene = 0 };
        foreach (int f in Scene.PartyOrder.Take(4))
        {
            var u = new Unit { Icon = f, Form = f, Id = f, Side = Side.Player };
            battle.Setup(u);
            c.Party.Add(HeroRecord.From(u));
        }
        return c;
    }

    /// <summary>
    /// 이긴 뒤 동료 표를 지도의 사람들로 고친다 — 나갔던 사람은 그 상태(레벨 · 경험 · 가방 · 마법)로, 이번에 합류한 우리 편(유닛 표 편 2)은 끝에 붙인다(sub_112A5).
    /// 원작처럼 산 사람은 HP 가득, 모두 MP 가득, 쓰러진 사람은 쓰러진 채(분석-캐릭터). 상태 이상은 지운다.
    /// 대본으로 돌면 합류는 대본의 join(sub_112A5)뿐이라 addNew 는 끈다 — 1장 하와터처럼 싸움에만 함께하는 편 2 가 동료 표에 들어가면 안 된다.
    /// reviveAll 이면 쓰러진 사람까지 모두 되살린다(sub_25089 — 27장 승리 뒤 유니가 모두를 지킬 때와 30장 뒤, 버그 리포트 #40).
    /// </summary>
    public void AfterVictory(IEnumerable<Unit> units, bool addNew = true, bool reviveAll = false)
    {
        foreach (var u in units.Where(u => u.Side == Side.Player && !u.Ai))
        {
            int i = Party.FindIndex(r => HeroRecord.Id(r) == u.NameId);
            if (i < 0 && (!addNew || Party.Count >= MaxParty)) continue;
            var r = HeroRecord.From(u);
            if (i >= 0) Party[i] = r; else Party.Add(r);
        }
        foreach (var r in Party)
        {
            bool down = !reviveAll && HeroRecord.Hp(r) == 0;
            HeroRecord.Rest(r, down);
        }
    }

    /// <summary>
    /// 30장(장면 29) 앞이면 쓰러진 동료를 모두 되살린다 — 원작에는 없는 리메이크 규칙(버그 리포트 #40, 사용자 결정). 28장부터는 마을이 없어 살릴 길이 없고,
    /// 30장 첫 대사가 「입은 상처가 다 나았어」다. 출전 직전에 하므로 이미 30장 앞에 저장한 기록에도 든다.
    /// </summary>
    public void ReviveForLast()
    {
        if (NextScene != FinalScene - 1) return;
        foreach (var r in Party) HeroRecord.Rest(r, down: false);
    }

    /// <summary>
    /// 예전 빌드가 1장 뒤 동료 표에 잘못 넣은 하와터(3)를 뺀다 — 원작은 13장 뒤에 합류한다(그 앞에 있으면 출전 자리를 차지해 시리아가 못 나왔다).
    /// </summary>
    public void DropEarlyJoiners()
    {
        if (NextScene <= 12) Party.RemoveAll(r => HeroRecord.Id(r) == 3);
    }

    /// <summary>캐릭터 id 를 동료 표 둘째 자리(사울 다음)로 옮긴다(sub_2B843) — 나머지는 차례대로 밀린다.</summary>
    public void MoveToSecond(int id)
    {
        int i = Party.FindIndex(1, r => HeroRecord.Id(r) == id);
        if (i < 1) return;
        var r = Party[i];
        Party.RemoveAt(i);
        Party.Insert(1, r);
    }

    /// <summary>출전자 — 동료 표 앞에서부터 쓰러지지 않은 사람(원작은 출전 편성 sub_2AF28 에서 고른다).</summary>
    public IEnumerable<byte[]> Ready => Party.Where(r => HeroRecord.Hp(r) > 0);
}

/// <summary>
/// 80바이트 사람 칸(분석-캐릭터 §5) — 동료 표 · 지도 유닛 공통. <see cref="Unit"/> 와 오간다.
/// </summary>
public static class HeroRecord
{
    public const int Size = 80;

    /// <summary>
    /// 전직한 카라스(16)의 꼴 48 · 66 을 16 으로 되돌린다 — 그 자리에 왕 · 왕비가 있는 판(원본 · 곡우)에서 v0.15.7 까지 교회가 전직시킨
    /// 기록을 고친다(버그 리포트 fd2 #42). 레벨 · 능력치 · 직업은 그대로 둔다.
    /// </summary>
    public static void FixKaras(byte[] r)
    {
        if (r[8] == 16 && r[7] is 48 or 66) r[7] = 16;
    }

    /// <summary>
    /// 레벨 — 원작은 +33 한 바이트(최대 255). 리메이크는 999 까지라(w-123) 256 이상이면 원작이 안 쓰는 +40 에 윗바이트,
    /// +41 에 표식 0x4C 를 둔다(표식이 없으면 +40 은 보지 않는다 — 원작 세이브의 찌꺼기를 레벨로 읽지 않게).
    /// </summary>
    public static int Level(byte[] r) => Math.Max(1, r[33] | (r[41] == LevelMark ? r[40] << 8 : 0));

    public static void SetLevel(byte[] r, int level)
    {
        level = Math.Clamp(level, 1, 0xFFFF);
        r[33] = (byte)level;
        if (level > 255) (r[40], r[41]) = ((byte)(level >> 8), LevelMark);
        else if (r[41] == LevelMark) (r[40], r[41]) = (0, 0);
    }

    private const byte LevelMark = 0x4C;

    public static int Id(byte[] r) => r[8];
    public static int Form(byte[] r) => r[7];
    public static int Hp(byte[] r) => Word(r, 64, 42);

    /// <summary>
    /// HP · 최대 HP · MP · 최대 MP(+64 · +66 · +68 · +70, 16비트) — 리메이크 상한 99999(<see cref="Battle.StatCap"/>, 버그 리포트 #13)라 65536 이상은
    /// 원작이 안 쓰는 +42 · +43 · +44 · +45 에 셋째 바이트를 두고 +46 에 표식 0x48 을 둔다(표식이 없으면 윗자리를 안 본다 — 원작 세이브의 찌꺼기를 읽지 않게).
    /// </summary>
    private static int Word(byte[] r, int at, int high) =>
        BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(at)) | (r[46] == StatMark ? r[high] << 16 : 0);

    private static void SetWord(byte[] r, int at, int high, int v)
    {
        v = Math.Clamp(v, 0, 0xFFFFFF);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(at), (ushort)v);
        r[high] = (byte)(v >> 16);
        bool any = r[42] != 0 || r[43] != 0 || r[44] != 0 || r[45] != 0;
        r[46] = any ? StatMark : (byte)0;
    }

    private const byte StatMark = 0x48;

    public static int MaxHp(byte[] r) => Word(r, 66, 43);
    public static void SetHp(byte[] r, int v) => SetWord(r, 64, 42, v);
    public static void SetMaxHp(byte[] r, int v) => SetWord(r, 66, 43, v);
    public static int Mp(byte[] r) => Word(r, 68, 44);
    public static int MaxMp(byte[] r) => Word(r, 70, 45);
    public static void SetMp(byte[] r, int v) => SetWord(r, 68, 44, v);
    public static void SetMaxMp(byte[] r, int v) => SetWord(r, 70, 45, v);

    /// <summary>쓰러져 없는 칸(+5 비트 0, HP 0) — 싸움 중 기록에서 못 세운 배열 번호를 채운다.</summary>
    public static byte[] Absent()
    {
        var r = new byte[Size];
        r[5] = 1;
        for (int k = 0; k < 8; k++) (r[10 + 2 * k], r[11 + 2 * k]) = (0x80, 0xFF);
        r[49] = 255;
        return r;
    }

    /// <summary>쓰러졌거나 없는 칸인가(+5 비트 0 이고 HP 0).</summary>
    public static bool Gone(byte[] r) => (r[5] & 1) != 0 && Hp(r) == 0;

    /// <summary>싸움 중 기록의 사람을 되살린다 — 표로 채우고(<see cref="Battle.Setup"/>) 세이브 값으로 덮은 뒤 자리 · 편 · AI · 떨굼 · 행동 끝까지.</summary>
    public static Unit Restore(byte[] r, int slot, bool royalsMoved, Battle battle)
    {
        int team = r[6];
        var u = new Unit
        {
            Icon = CharacterNames.SpriteOf(r[7], royalsMoved), Form = r[7], Id = r[8], Side = team == 0 ? Side.Other : Side.Player, Ai = team == 1,
            Slot = slot, Level = Level(r), X = r[0], Y = r[1], Facing = Enum.IsDefined((Dir)r[3]) ? (Dir)r[3] : Dir.Down,
        };
        battle.Setup(u);
        Apply(r, u);
        (u.DropKind, u.DropValue) = (r[49], BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(50)));
        (u.AiByte, u.AiX, u.AiY, u.Chest) = (r[52], r[53], r[54], r[61]);
        u.Acted = (r[5] & 0x80) != 0;
        battle.Recompute(u);
        (u.FromX, u.FromY) = (u.X, u.Y);
        return u;
    }

    public static byte[] From(Unit u)
    {
        var r = new byte[Size];
        r[0] = (byte)u.X;
        r[1] = (byte)u.Y;
        r[3] = (byte)u.Facing;
        r[5] = (byte)((u.Hp <= 0 ? 1 : 0) | (u.Acted ? 0x80 : 0));
        r[6] = (byte)u.Team;
        r[7] = (byte)u.FormId;
        r[8] = (byte)u.NameId;
        for (int k = 0; k < 8; k++)
        {
            if (k < u.Bag.Count) (r[10 + 2 * k], r[11 + 2 * k]) = ((byte)(u.Bag[k].Equipped ? 0x40 : 0), (byte)u.Bag[k].Item);
            else (r[10 + 2 * k], r[11 + 2 * k]) = (0x80, 0xFF);
        }
        for (int k = 0; k < 5; k++) r[26 + k] = (byte)(u.Spells >> (8 * k));
        (r[31], r[32]) = ((byte)u.Race, (byte)u.Class);
        SetLevel(r, u.Level);
        for (int k = 0; k < 6; k++) r[34 + k] = (byte)u.Status[k];
        r[49] = (byte)u.DropKind;
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(50), (ushort)u.DropValue);
        (r[52], r[53], r[54], r[61]) = ((byte)u.AiByte, (byte)u.AiX, (byte)u.AiY, (byte)u.Chest);
        BinaryPrimitives.WriteInt16LittleEndian(r.AsSpan(55), (short)u.BaseAtk);
        BinaryPrimitives.WriteInt16LittleEndian(r.AsSpan(57), (short)u.BaseDef);
        r[59] = (byte)u.Move;
        r[60] = (byte)u.Exp;
        BinaryPrimitives.WriteInt16LittleEndian(r.AsSpan(62), (short)u.Speed);
        SetHp(r, u.Hp);
        SetMaxHp(r, u.MaxHp);
        SetMp(r, u.Mp);
        SetMaxMp(r, u.MaxMp);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(72), (ushort)u.Atk);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(74), (ushort)u.Def);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(76), (ushort)u.Hit);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(78), (ushort)u.Evade);
        return r;
    }

    /// <summary>
    /// 칸을 사람에 옮긴다 — 표에서 채운 뒤(<see cref="Battle.Setup"/>) 레벨 · 능력 · 가방 · 마법 · HP · MP 를 세이브 값으로 덮는다.
    /// 자리 · 편은 지도가 정하므로 건드리지 않는다.
    /// </summary>
    public static void Apply(byte[] r, Unit u)
    {
        u.Form = r[7];
        u.Id = r[8];
        u.Bag.Clear();
        for (int k = 0; k < 8; k++)
            if ((r[10 + 2 * k] & 0x80) == 0) u.Bag.Add((r[11 + 2 * k], (r[10 + 2 * k] & 0x40) != 0));
        u.Spells = 0;
        for (int k = 0; k < 5; k++) u.Spells |= (ulong)r[26 + k] << (8 * k);
        (u.Race, u.Class, u.Level) = (r[31], r[32], Level(r));
        for (int k = 0; k < 6; k++) u.Status[k] = r[34 + k];
        u.BaseAtk = BinaryPrimitives.ReadInt16LittleEndian(r.AsSpan(55));
        u.BaseDef = BinaryPrimitives.ReadInt16LittleEndian(r.AsSpan(57));
        u.Move = r[59];
        u.Exp = r[60];
        u.Speed = BinaryPrimitives.ReadInt16LittleEndian(r.AsSpan(62));
        u.Hp = Hp(r);
        u.MaxHp = MaxHp(r);
        u.Mp = Mp(r);
        u.MaxMp = MaxMp(r);
    }

    /// <summary>장이 끝난 뒤 — 산 사람은 HP 가득, 모두 MP 가득, 상태 이상은 지운다. 쓰러진 사람은 HP 0 으로 남는다.</summary>
    public static void Rest(byte[] r, bool down)
    {
        r[5] = (byte)(down ? 1 : 0);
        if (!down) SetHp(r, MaxHp(r));
        SetMp(r, MaxMp(r));
        Array.Clear(r, 34, 6);
    }
}

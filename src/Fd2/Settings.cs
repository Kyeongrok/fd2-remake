using System.Text.Json;

namespace Fd2;

/// <summary>설정 > 화면에서 고른 값 — %LOCALAPPDATA%\Fd2\settings.json 에 둔다.</summary>
internal sealed class Settings
{
    /// <summary>해상도 = 창 안쪽 크기(화면 픽셀).</summary>
    public int ViewW { get; set; } = 1920;
    public int ViewH { get; set; } = 1080;

    /// <summary>배율(정수 배). 0 = 자동(원본 화면 480x312 가 창에 들어가는 가장 큰 배율).</summary>
    public int Zoom { get; set; }

    public bool Fullscreen { get; set; }

    /// <summary>게임 > 판 고르기로 고른 게임 폴더 — 인자 · FD2_DIR 가 없을 때 쓴다. 비면 바탕화면의 원본 판 폴더.</summary>
    public string GameDir { get; set; } = "";

    /// <summary>「+ 버전 더하기」 · 폴더 고르기로 고른 게임 폴더들(PC) — 바탕화면 · 다운로드 · 문서 밖이어도 버전 목록에 남는다(버그 리포트 #25).</summary>
    public List<string> VersionDirs { get; set; } = [];

    /// <summary>고른 게임 폴더를 버전 목록에 남긴다(이미 있으면 그대로).</summary>
    public void RememberVersion(string dir)
    {
        if (dir.Length > 0 && !VersionDirs.Contains(dir, StringComparer.OrdinalIgnoreCase)) VersionDirs.Add(dir);
    }

    /// <summary>설치할 때 만든 무작위 번호 — 버그 리포트에 붙는다(누구인지는 모른다).</summary>
    public string InstallId { get; set; } = "";

    /// <summary>익명 플레이 통계(전투마다 장 · 승패 · 턴 수 · 논 시간) 보내기 — 기본 켬, 설정에서 끈다(w-93).</summary>
    public bool SendStats { get; set; } = true;

    /// <summary>모드 > 고해상도 — 기본 켬. 처음에는 이 PC 에서 차례로 만들어 다 된 것부터 갈아 끼운다.</summary>
    public bool HiRes { get; set; } = true;

    /// <summary>폰의 고해상도 — 폰 CPU 로 만들어 느리고 배터리를 먹으므로 기본 끔(w-104).</summary>
    public bool HiResPhone { get; set; }

    /// <summary>모드 > 배경음악 — 기본 켬.</summary>
    public bool Music { get; set; } = true;

    /// <summary>효과음(원작 FDOTHER 소리 묶음).</summary>
    public bool Sound { get; set; } = true;

    /// <summary>설정 > 소리 크기 — 배경음 · 효과음 크기(0~100%).</summary>
    public int MusicVolume { get; set; } = 35;   // 기본 35%(사용자 요청)
    public int SoundVolume { get; set; } = 100;

    /// <summary>모드 > 이동 · 공격 범위 보기 — 전투 밖에서도 고른 사람의 이동(파랑) · 공격(빨강) 범위를 보인다.</summary>
    public bool ShowRange { get; set; } = true;

    /// <summary>전투 위 줄의 조작법 · 그 밑 승패 조건 — 설정에서 켜고 끈다(윈도우판, 기본 보임).</summary>
    public bool ShowHelp { get; set; } = true;
    public bool ShowGoals { get; set; } = true;

    /// <summary>NPC 아군(컴퓨터가 움직이는 우리 편)도 내가 움직인다 — 설정(사용자 요청). 끄면 원작처럼 컴퓨터 아군 차례에 컴퓨터가.</summary>
    public bool ControlAllies { get; set; }

    /// <summary>폰 지도 배율(1~4, 두 손가락으로 바꾼다) — 기본 2.</summary>
    public int TouchZoom { get; set; } = 2;

    /// <summary>폰 「고를 때 확대」 — 우리 편을 고르면 행동을 마칠 때까지 지도를 한 단계 당긴다(사용자 요청). 기본 켬 — 기본이 끔이던 때 저장된 값(TouchFocusZoom)을 읽지 않게 이름을 바꿨다.</summary>
    public bool TouchPickZoom { get; set; } = true;

    /// <summary>「고를 때 확대」가 당기는 배수(0.25~3, 0.25 단위) — 지금 지도 배율에 더한다(사용자 요청). 기본 1.</summary>
    public double TouchPickStep { get; set; } = 1;

    /// <summary>윈도우판을 폰과 같은 화면으로(큰 글 · ESC · 메뉴 단추 · 지도 끌기) — 설정 「모바일 화면으로 보기」(사용자 요청). 폰은 늘 이 화면.</summary>
    public bool MobileView { get; set; }

    /// <summary>폰에서 보일 것 — 기본은 모두 숨김, 화면의 메뉴 단추 → 모바일 메뉴에서 켠다(사용자 요청). 윈도우판은 늘 보인다.</summary>
    public bool TouchTileInfo { get; set; }
    public bool TouchUnitInfo { get; set; }

    /// <summary>PC 전투 왼쪽 아래 캐릭터 정보 창(이름 · 레벨 · HP · 능력치) — 모드에서 켜고 끈다, 기본 끔(사용자 요청).</summary>
    public bool ShowUnitInfo { get; set; }

    /// <summary>
    /// 공통 가방(모드, 기본 켬, 사용자 요청) — 싸움터의 우리 편 가방에 든 소모품을 누구나 「사용」할 수 있다(쓰는 사람에게 옮겨 와 쓴다).
    /// 끄면 원작처럼 제 가방 것만.
    /// </summary>
    public bool SharedBag { get; set; } = true;

    /// <summary>적 차례의 치기는 전투 장면 없이 지도에서 바로 결과만(모드, 기본 끔, 사용자 요청 — 빠른 진행).</summary>
    public bool SkipEnemyFights { get; set; }

    /// <summary>우리 편 법사가 걸은 뒤에도 마법 메뉴가 열린다(모드, 기본 켬, w-185 · fb-103) — 끄면 걸은 뒤에는 마법이 없다(제자리에서만).</summary>
    public bool MoveThenCast { get; set; } = true;

    /// <summary>필살기 모션 「몸짓 · 이펙트 따로」(모드, 기본 켬 — 끄면 원작 그대로, w-160 · 사용자 요청) — 몸짓이 끝나면 그 자세로 세워 두고 이펙트 컷을 겹친다.</summary>
    public bool SplitSkillMotion { get; set; } = true;

    /// <summary>지도를 줄여 아래가 비면 그 빈 곳에 아직 안 움직인 아군 줄(모드, 기본 켬, 사용자 요청 w-166).</summary>
    public bool ReadyBelowMap { get; set; } = true;

    /// <summary>폰 ESC 단추 자리 — 0 오른쪽 위, 1 오른쪽 아래, 2 위 · 오른쪽 아래 둘 다(기본), 3 왼쪽 아래(사용자 요청 — 위는 손이 멀다).</summary>
    public int EscSpot { get; set; } = 2;

    /// <summary>마법 속도(%) — 100 이 원작. 모드에서 고른다(사용자 요청).</summary>
    public int SpellSpeed { get; set; } = 100;

    /// <summary>전투 모션(무기 치기) 속도 % — 100 이 원작(한 틱 0.055초), 사용자 요청.</summary>
    public int StrikeSpeed { get; set; } = 100;

    /// <summary>난이도 — 적 능력치(최대 HP · MP · 공격 · 방어) % — 100 이 원작(제보 — 1.5배 · 2배로 올리고 싶다). 다음 전투부터 든다.</summary>
    public int EnemyStat { get; set; } = 100;

    /// <summary>레벨 제한 — 40 · 45 · 50 · 999 · 0(원래대로, EXE 값 — 기본, 버그 리포트 #32 · #37). 이미 넘은 동료는 그대로 두고 경험만 안 받는다.</summary>
    public int LevelCap { get; set; } = Fd2.Data.Battle.OriginalCap;

    /// <summary>예전 기본값 40 을 「원래대로」로 옮겼나 — 한 번만 옮겨, 그 뒤에 고른 40 은 그대로 둔다.</summary>
    public bool LevelCapMoved { get; set; }

    private static Settings MoveLevelCap(Settings s)
    {
        if (!s.LevelCapMoved && s.LevelCap == 40) s.LevelCap = Fd2.Data.Battle.OriginalCap;
        s.LevelCapMoved = true;
        return s;
    }

    /// <summary>적 · 컴퓨터 아군 차례의 이동 속도 % — 100 이 원작(제보 — 뒤쪽 장은 적이 많아 기다림이 길다).</summary>
    public int EnemySpeed { get; set; } = 100;

    /// <summary>우리 편이 걷는 속도 % — 100 이 원작(내가 움직일 때 · 행군, 사용자 요청 w-113).</summary>
    public int AllySpeed { get; set; } = 100;

    /// <summary>가운데 알림 글(속도술 · 공격력 증가 결과, 상자 · 떨굼 …)이 지나가는 속도 % — 100 이 원작(제보 w-115).</summary>
    public int NoticeSpeed { get; set; } = 100;

    /// <summary>폰 화면 방향 — 0 폰 설정 따름, 1 세로 고정, 2 가로 고정(제보).</summary>
    public int ScreenLock { get; set; }

    /// <summary>미니맵에 안 연 보물상자 · 비밀상자 표시(모드, 사용자 요청) — 기본 켬.</summary>
    public bool MiniChests { get; set; } = true;

    /// <summary>마법을 고르면 닿는 적 칸마다 최대 HP 의 몇 % 를 깎는지(모드, 기본 켬, 사용자 요청 w-151).</summary>
    public bool SpellDamagePct { get; set; } = true;

    /// <summary>폰 남은 아군 표시 자리 — 0 아래 가운데 · 1 아래 왼쪽 · 2 아래 오른쪽(ESC 위) · 3 위 가운데 · 4 숨김(사용자 요청).</summary>
    public int ReadySpot { get; set; }
    /// <summary>
    /// 폰 겹쳐 보이는 단추(ESC · 메뉴 · 지도 · 파티 · 남은 아군)를 3초 눌러 옮긴 자리 — 「단추이름:세로|가로」 → 단추 가운데의 화면 비율 [x, y](사용자 요청).
    /// 없으면 기본 자리.
    /// </summary>
    public Dictionary<string, double[]> HudSpots { get; set; } = new();

    /// <summary>폰 조작법 안내를 다 봤나(닫았나) — 처음 시작할 때 한 번만 저절로 연다.</summary>
    public bool TouchTutorialSeen { get; set; }

    /// <summary>이번이 완전 처음 실행인가 — 설정 파일이 없었다(저장하지 않는다). 조작법 안내는 이때만 저절로(fb-85).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool FirstRun { get; private set; }

    /// <summary>릴리즈 노트를 보인 게임 버전(「v0.14.33」) — 다르면 업데이트한 것이라 타이틀에서 노트를 띄운다(w-101).</summary>
    public string NotesSeenVersion { get; set; } = "";

    /// <summary>켤 때 오프닝 — 타이틀 Setup 에서 끈다(w-102, 기본 켬).</summary>
    public bool ShowOpening { get; set; } = true;

    /// <summary>시작 화면(타이틀) 뒤 그림 — 타이틀 Setup 에서 끄면 검은 바탕에 메뉴만(w-127, 기본 켬).</summary>
    public bool ShowTitleImage { get; set; } = true;

    public bool TouchChests { get; set; }
    public bool TouchGoals { get; set; }
    public bool TouchHelp { get; set; }


    /// <summary>전투 미니맵(오른쪽 위, M 키 · 아이콘) — 기본은 접음(사용자 요청).</summary>
    public bool ShowMinimap { get; set; }

    /// <summary>안 연 보물상자 목록(왼쪽 위, T 키) — 창세기전3 처럼 상자마다 든 것을 보인다.</summary>
    public bool ShowChests { get; set; } = true;

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fd2", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (GameWindow.Offscreen) return new();
            if (File.Exists(FilePath)) return MoveLevelCap(JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new());
            return MoveLevelCap(new() { FirstRun = true });
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    public void Save()
    {
        if (GameWindow.Offscreen) return;   // 화면 밖 시험은 쓰는 사람의 설정을 안 건드린다
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

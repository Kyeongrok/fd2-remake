namespace Fd2.Data;

/// <summary>
/// 캐릭터마다의 패시브 — 곡우 EXE 는 이름 번호(기록 +8)를 견주는 코드를 곳곳에 붙여 캐릭터마다 다르게 군다. 표 자료는 없고 코드뿐이라 뜻을 여기 적어 두고,
/// 그 자리의 바이트가 똑같은 EXE 에서만 내놓는다(원본 · 다른 버전은 빈 목록).
/// </summary>
/// <param name="Applied">리메이크 전투에 들어 있나 — 거짓이면 아직 글로만 보인다.</param>
public sealed record Passive(int NameId, uint Va, string Code, string Text, bool Applied)
{
    private static string Id(int n) => n.ToString("X2");
    private static Passive Move(int id, uint va, int add) => new(id, va, "83 FA " + Id(id), $"이동력 상한 +{add}", false);

    private static readonly Passive[] All =
    [
        // 사울 — sub_22D1B 차례, sub_2D2C8 기술 피해(꼴로 견줌)
        new(0, 0x21C2B, "80 7F 08 00", "공격↑ · 방어↑ · 속도↑ 중 하나라도 걸려 있으면 마비 · 봉쇄에 걸리지 않음", true),
        new(0, 0x368B8, "80 7D 07 20", "검성: HP가 가득이고 시리아(신사수)도 HP가 가득일 때, 둘 다 공격↑ · 방어↑이면 파룡술 피해 1.25배", false),
        new(0, 0x3690C, "80 7D 07 32", "영웅: 유니(소환사)와 둘 다 HP 25% 이하 · 속도↑이면 31번 기술 피해 1.5배", false),
        new(1, 0x1F3BE, "80 78 08 01", "역량을 올리는 물건 효과 1.5배", false),
        Move(2, 0x4EB6C, 1),
        new(3, 0x21C70, "80 7E 08 03", "방어↑가 2차례 더 감", true),
        new(4, 0x367FE, "80 7B 08 04", "번개 마법(뇌격 · 낙뇌 · 횡뇌 · 신뇌) 피해를 크게 덜 받음", false),
        new(4, 0x1F32C, "83 FA 04", "용기사: 이동력 상한 +1", false),
        new(6, 0x1F3D4, "80 78 08 06", "최대 HP를 올리는 물건 효과 1.5배", false),
        Move(7, 0x1F31E, 1),
        Move(8, 0x4EB71, 1),
        new(9, 0x21BF7, "80 7F 08 09", "마비가 1차례 만에 풀림", true),
        new(9, 0x21C0A, "80 7F 08 09", "약점: 봉쇄가 2차례 더 감", true),
        new(10, 0x366ED, "80 78 08 0A", "Lv40부터 신은술 위력 570 → 750", false),
        new(11, 0x21BD0, "80 78 08 0B", "마법 MP를 절반만 씀", true),
        new(11, 0x21BEE, "80 7F 08 0B", "약점: 마비가 3차례 더 감", true),
        new(12, 0x21C4A, "80 7E 08 0C", "공격↑가 2차례 더 감", true),
        Move(12, 0x4EB95, 2),
        new(12, 0x1F338, "83 FA 0C", "HP가 적어도 이동력이 줄지 않음", false),
        new(13, 0x1F2F1, "80 7E 08 0D", "무기 최대 사거리 +1", false),
        new(13, 0x21C20, "80 7F 08 0D", "약점: 독이 2차례 더 감", true),
        new(14, 0x36751, "80 78 08 0E", "Lv45부터 신뇌술 피해 증가(상대 배율 +30%p)", false),
        new(14, 0x1F2D1, "80 7E 08 0E", "약점: HP 25% 이하면 마법을 못 씀", false),
        Move(15, 0x4EB76, 1),
        new(15, 0x1F37E, "83 FA 0F", "속도↑이면 이동력 +1", false),
        Move(18, 0x4EB7B, 1),
        new(18, 0x1F3EF, "80 78 08 12", "속도를 올리는 물건 효과 2배", false),
        new(18, 0x368AC, "80 7D 08 12", "약점: HP 50% 이하면 기술 피해 절반", false),
        new(19, 0x1F3C9, "80 78 08 13", "내력을 올리는 물건 효과 1.5배", false),
        new(19, 0x368A0, "80 7D 08 13", "약점: 독에 걸리면 기술 피해 절반", false),
        Move(20, 0x1F30E, 3),
        new(20, 0x1F2C9, "80 7E 08 14", "약점: HP 25% 이하면 공격을 못 함", false),
        new(21, 0x21D02, "80 7A 08 15", "마법 사거리 +2", false),
        new(21, 0x21C13, "80 7F 08 15", "봉쇄가 1차례 만에 풀림", true),
        Move(22, 0x4EB80, 1),
        Move(23, 0x4EB85, 1),
        new(24, 0x21CF1, "80 7A 08 18", "해독술 · 치마술 범위 +1", false),
        new(24, 0x366D9, "80 78 08 18", "Lv30부터 치료술 위력 130 → 1350", false),
        new(25, 0x22A44, "80 7E 08 19", "속도↑가 2차례 더 감", true),
        Move(25, 0x4EB90, 2),
        Move(26, 0x4EB9A, 2),
        new(26, 0x367D6, "80 7B 08 1A", "불 마법(화염 · 열염 · 염룡 · 천화) 피해를 크게 덜 받음", false),
        new(26, 0x3677B, "80 78 08 1A", "Lv35부터 천화술 피해 증가(상대 배율 +30%p)", false),
        new(28, 0x18ECE, "80 7E 08 1C", "봉쇄에 걸려도 공격할 수 있음", false),
        new(28, 0x36727, "80 78 08 1C", "Lv50부터 열지술 피해 증가(상대 배율 +30%p)", false),
        Move(29, 0x4EB8A, 1),
        new(29, 0x1F3DF, "80 78 08 1D", "최대 MP를 올리는 물건 효과 1.5배", false),
        new(30, 0x1F38A, "83 FA 1E", "5 · 15 · 25차례에 이동력 +1", false),
        new(31, 0x1F296, "80 7B 07 1F", "10 · 20 · 30차례가 될 때 HP 25% 회복", false),
    ];

    /// <summary>
    /// 이 EXE 에 있는 패시브 — 곡우인지는 붙인 코드로 뛰는 자리(이동 sub_18890 0x188E1 · 걸기 sub_22D1B 0x22DFC)와 비교마다의 바이트로 안다.
    /// </summary>
    public static IReadOnlyList<Passive> Read(byte[] exe) =>
        X86Cpu.CodeAt(exe, 0x188E1, "E9 73 62 03 00") && X86Cpu.CodeAt(exe, 0x22DFC, "E9")
            ? All.Where(p => X86Cpu.CodeAt(exe, p.Va, p.Code)).ToList() : [];

    /// <summary>적어 둔 수 — 시험용.</summary>
    public static int Known => All.Length;
}

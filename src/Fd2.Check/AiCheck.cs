using Fd2.Data;
using static Fd2.Check.Program;

namespace Fd2.Check;

/// <summary>컴퓨터의 생각 · 마법 — 분석-AI 4~8절 · 분석-마법 3~5절 식이 그대로 나오는지.</summary>
internal static class AiCheck
{
    /// <summary>행군(sub_14B78) — 1장 첫 장면, 사울 왼쪽 9칸으로 모두. 멈출 칸 중 목표와 맨해튼 거리가 가장 짧은 칸(w-108).</summary>
    public static void March(string dir, GameTables t)
    {
        var pal = GameFolder.Palette(dir);
        var icons = new IconBank(Path.Combine(dir, "FDICON.B24"), pal);
        foreach (var (dx, dy) in new[] { (9, 0), (0, -9), (5, -5), (-6, 0) })
        {
            var scene = new Scene(dir, 0, pal, icons);
            var b = new Battle(scene, t, seed: 77);
            foreach (var u in scene.Units) b.Setup(u);
            var ai = new BattleAi(b);
            var saul = scene.Units.First(u => u.Slot == 0);
            var goal = (saul.X + dx, saul.Y + dy);
            Console.WriteLine($"\n[행군 — 1장 사울 ({saul.X},{saul.Y}) 에서 {goal} 로]");
            foreach (var u in scene.Units.Where(u => u.Team == 2 && u.Hp > 0).OrderBy(u => u.Slot))
            {
                var from = (u.X, u.Y);
                var path = ai.MarchPath(u, goal);
                if (path.Count > 0) (u.X, u.Y) = path[^1];
                Console.WriteLine($"  {CharacterNames.Of(u.Icon).Split('-')[0]}  {from} → ({u.X},{u.Y})  거리 {Math.Abs(u.X - goal.Item1) + Math.Abs(u.Y - goal.Item2)}");
            }
            var mine = scene.Units.Where(u => u.Team == 2 && u.Hp > 0).ToList();
            Same("행군 뒤 두 사람이 한 칸에 서지 않음", mine.Select(u => (u.X, u.Y)).Distinct().Count(), mine.Count);
        }
    }

    /// <summary>7장 — 갈 수 있는 모든 칸으로 되풀이해 행군하면 닿나(버그 리포트 #31: 이동비 28 보다 멀면 벽 앞에 끼였다).</summary>
    public static void March7(string dir, GameTables t)
    {
        Console.WriteLine("\n[7장 — 먼 칸으로 행군]");
        var pal = GameFolder.Palette(dir);
        var scene = new Scene(dir, 6, pal, new IconBank(Path.Combine(dir, "FDICON.B24"), pal));
        var b = new Battle(scene, t, seed: 77);
        foreach (var x in scene.Units) b.Setup(x);
        var u = scene.Units.Where(x => x.Team == 2 && x.Hp > 0).OrderBy(x => x.Slot).First();
        foreach (var x in scene.Units) if (x != u) x.Hp = 0;
        var home = (u.X, u.Y);
        var ai = new BattleAi(b);
        var costs = b.MoveCosts(u);
        var land = new HashSet<(int X, int Y)> { home };   // 걸어서 닿는 땅
        var q = new Queue<(int X, int Y)>(land);
        while (q.TryDequeue(out var c))
            foreach (var (dx, dy) in new[] { (0, 1), (1, 0), (0, -1), (-1, 0) })
                if (scene.MoveCost(c.X + dx, c.Y + dy, costs) is >= 0 and < 20 && land.Add((c.X + dx, c.Y + dy))) q.Enqueue((c.X + dx, c.Y + dy));
        (int X, int Y) March((int X, int Y) goal)
        {
            (u.X, u.Y) = home;
            for (int turn = 0; turn < 80 && ai.MarchPath(u, goal) is { Count: > 0 } path; turn++) (u.X, u.Y) = path[^1];
            return (u.X, u.Y);
        }
        Same($"닿지 못한 칸(갈 수 있는 {land.Count}칸 가운데)", land.Count(g => March(g) != g), 0);
        int far = 0, walls = 0;
        for (int y = 0; y < scene.Height; y++)
            for (int x = 0; x < scene.Width; x++)
            {
                if (land.Contains((x, y))) continue;
                walls++;
                var at = March((x, y));
                if (Math.Abs(at.X - x) + Math.Abs(at.Y - y) > land.Min(c => Math.Abs(c.X - x) + Math.Abs(c.Y - y))) far++;
            }
        Same($"못 가는 칸({walls})을 고르면 가장 가까운 땅에 서지 않은 수", far, 0);
    }

    /// <summary>레벨 제한(버그 리포트 #32) · 기록 지우기(#33).</summary>
    public static void CapAndClear(string dir, GameTables t)
    {
        Console.WriteLine("\n[레벨 제한 · 기록 지우기]");
        var pal = GameFolder.Palette(dir);
        var scene = new Scene(dir, 0, pal, new IconBank(Path.Combine(dir, "FDICON.B24"), pal));
        var b = new Battle(scene, t, seed: 77);
        foreach (var x in scene.Units) b.Setup(x);
        var u = scene.Units.First(x => x.Slot == 0);
        int keep = Battle.LevelCap;
        Battle.LevelCap = 40;
        (u.Level, u.Exp) = (39, 0);
        b.GainExp(u, b.LevelUpExp * 5);
        Same("제한 40 — 39 에서 다섯 레벨치 경험", (u.Level, u.Exp), (40, 0));
        (u.Level, u.Exp) = (47, 30);
        b.GainExp(u, b.LevelUpExp);
        Same("제한 40 — 이미 47 이면 그대로", (u.Level, u.Exp), (47, 30));
        Battle.LevelCap = 50;
        b.GainExp(u, b.LevelUpExp);
        Same("제한을 50 으로 올리면 다시 오름", (u.Level, u.Exp), (48, 30));
        // 「원래대로」 — 원본 규칙(40, 카일 · 워터 99, 30 이 되면 남은 경험만 버림)
        Battle.LevelCap = Battle.OriginalCap;
        var rules = typeof(GameTables).GetProperty(nameof(GameTables.Rules))!;
        var own = t.Rules;
        rules.SetValue(t, ExeRules.Original);   // 돌리는 폴더가 어느 버전이든 원본 규칙으로 본다
        var plain = new Battle(scene, t, seed: 77);
        (u.Level, u.Exp) = (28, 0);
        plain.GainExp(u, plain.LevelUpExp * 5);
        Same("원래대로 — 30 이 되면 남은 경험을 버림", (u.Level, u.Exp), (30, 0));
        plain.GainExp(u, plain.LevelUpExp);
        Same("원래대로 — 30 뒤에도 계속 오름", (u.Level, u.Exp), (31, 0));
        (u.Level, u.Exp) = (39, 0);
        plain.GainExp(u, plain.LevelUpExp); plain.GainExp(u, plain.LevelUpExp);
        Same("원래대로 — 40 에서 멈춤", (u.Level, u.Exp), (40, 0));
        var kyle = new Unit { Icon = 30, Form = 30, Id = 30, Side = Side.Player };
        plain.Setup(kyle);
        (kyle.Level, kyle.Exp) = (40, 0);
        plain.GainExp(kyle, plain.LevelUpExp);
        Same("원래대로 — 카일은 40 을 넘음", (kyle.Level, plain.MaxLevel(kyle)), (41, 99));
        rules.SetValue(t, own);
        Battle.LevelCap = keep;

        // 모두 되살리기(sub_25089, 버그 리포트 #40) — 27장 뒤 · 30장 뒤에만, 보통 장은 쓰러진 채
        var party = Campaign.NewGame(b);
        foreach (var r in party.Party.Skip(2)) HeroRecord.SetHp(r, 0);
        party.AfterVictory([]);
        Same("보통 승리 뒤 출전할 수 있는 동료", party.Ready.Count(), 2);
        party.AfterVictory([], reviveAll: true);
        Same("모두 되살린 뒤 출전할 수 있는 동료 · HP 가득", (party.Ready.Count(), party.Party.All(r => HeroRecord.Hp(r) == HeroRecord.MaxHp(r) && !HeroRecord.Gone(r))), (4, true));
        foreach (int next in new[] { 28, 29 })
        {
            foreach (var r in party.Party.Skip(2)) HeroRecord.SetHp(r, 0);
            party.NextScene = next;
            party.ReviveForLast();
            Same($"{next + 1}장 앞 출전할 수 있는 동료", party.Ready.Count(), next == 29 ? 4 : 2);
        }
        var ev = SceneEvents.Load();
        Seq("승리 뒤 함수에 되살리기가 있는 장면", Enumerable.Range(0, 30).Where(i => ev?.Victory(i) is { } ops && ops.Any(o => o.GetArrayLength() > 1 && o[1].ToString() == "sub_25089()")), [26, 29]);

        var f = SaveFile.New();
        for (int k = 0; k < SaveFile.Slots; k++) f.WriteSlot(k, new Campaign { NextScene = k + 1, Gold = 100 * k }, null);
        f.WriteBattle(new BattleRecord { Scene = 6, Turn = 3 }, null);
        f.ClearSlot(1);
        f = SaveFile.FromBytes(f.ToBytes(), f.SharedJson)!;
        Seq("기록 2 만 지움 — 남은 장면", Enumerable.Range(0, 4).Select(k => f.SlotScene(k) ?? -1), [1, -1, 3, 4]);
        Same("그래도 전황은 남음", f.ReadBattle()?.Turn, 3);
        f.ClearBattle();
        f = SaveFile.FromBytes(f.ToBytes(), f.SharedJson)!;
        Same("전황만 지움", (f.ReadBattle() == null, f.SlotScene(0), f.SlotScene(3)), (true, 1, 4));
    }

    /// <summary>
    /// 12장 북산길(장면 11) 남쪽 왼쪽 무리(버그 리포트 #21 · #22) — 우리 편이 (12,19) 언저리로 앞서 나가면, 예전에는 맨해튼으로만 다가가
    /// x = 4 막다른 골목에 모두 끼였다. 원작(sub_14B78)처럼 이번 이동력으로 못 닿으면 이동비 28 길을 따라 걸으니 대부분 빠져나온다.
    /// </summary>
    public static void North12(string dir, GameTables t)
    {
        Console.WriteLine("\n[12장 남쪽 무리 — 길을 따라 걷기(sub_14B78)]");
        var pal = GameFolder.Palette(dir);
        var icons = new IconBank(Path.Combine(dir, "FDICON.B24"), pal);
        var scene = new Scene(dir, 11, pal, icons);
        var b = new Battle(scene, t, seed: 77);
        foreach (var e in scene.Roster.ToList()) scene.Spawn(e);
        foreach (var u in scene.Units) b.Setup(u);
        var party = scene.Units.Where(u => u.Team == 2).ToList();
        (int, int)[] at = [(12, 19), (13, 19), (12, 20)];
        for (int i = 0; i < party.Count; i++)
            if (i < at.Length) (party[i].X, party[i].Y) = at[i];
            else party[i].Hp = 0;
        var left = scene.Units.Where(u => u.Team == 0 && u.Alive && u.X <= 3 && u.Y is >= 29 and <= 32 && (u.AiByte & 15) == 0).ToList();
        var ai = new BattleAi(b);
        for (int turn = 0; turn < 8; turn++)
            foreach (var u in scene.Units.Where(u => u.Team == 0 && u.Alive).ToList())
                if (ai.Decide(u).Path is { Count: > 0 } path) (u.X, u.Y) = path[^1];
        int outCount = left.Count(u => u.Y < 26);
        Console.WriteLine($"  왼쪽 무리 {left.Count} 가운데 8턴 뒤 골목을 나온 수 {outCount}");
        Same("왼쪽 무리 절반 넘게 골목을 빠져나옴", left.Count >= 4 && outCount * 2 > left.Count, true);
    }

    public static void Run(string dir, GameTables t)
    {
        var pal = GameFolder.Palette(dir);
        var icons = new IconBank(Path.Combine(dir, "FDICON.B24"), pal);
        var scene = new Scene(dir, 0, pal, icons);
        var b = new Battle(scene, t, seed: 77);
        foreach (var u in scene.Units) b.Setup(u);
        var ai = new BattleAi(b);
        var saul = scene.Units.First(u => u.Slot == 0);
        var yuni = scene.Units.First(u => u.Slot == 1);
        // 다른 출전자는 멀리 치운다 — 사울 하나만 상대로
        foreach (var u in scene.Units.Where(u => u.Team == 2 && u != saul && u != yuni)) u.Hp = 0;

        Console.WriteLine("\n[AI 공격 점수 — 분석-AI 5절]");
        var thief = scene.Spawn(scene.Roster[0])!;
        b.Setup(thief);
        Same("도적 AI 갈래(유닛 표 +17)", thief.AiByte & 15, 0);
        (thief.X, thief.Y) = (saul.X + 1, saul.Y);
        yuni.Hp = 0;
        var a = ai.AttackScore(thief);
        // v = 24 − 12 = 12 > 2 → 8, 되받아침이 있어 v += 4 − 16, 사울이라 × 3 / 2 → 0
        Same("곁의 사울을 칠 점수 · v", (a.Score, a.V, a.Target == saul), (8, 0, true));
        var plan = ai.Decide(thief);
        Same("갈래 0 → 사울을 친다", plan.Target == saul, true);
        (thief.X, thief.Y) = FreeNear(scene, saul, 9);
        int before = Math.Abs(thief.X - saul.X) + Math.Abs(thief.Y - saul.Y);
        plan = ai.Decide(thief);
        var end = plan.Path.Count > 0 ? plan.Path[^1] : (thief.X, thief.Y);
        Same("멀면 사울 쪽으로 걷는다", plan.Target == null && Math.Abs(end.Item1 - saul.X) + Math.Abs(end.Item2 - saul.Y) < before, true);
        thief.AiByte = 2;
        Same("갈래 2(제자리 지킴)는 닿지 않으면 쉼", ai.Decide(thief).Rest, true);
        thief.AiByte = 8;
        var none = ai.Decide(thief);
        Same("갈래 8(꼼짝 안 함)은 아무것도 안 함", none.Path.Count == 0 && none.Target == null && !none.Rest && none.Spell < 0, true);
        thief.Hp = 0;

        Console.WriteLine("\n[AI 마법 점수 — 분석-AI 6절: HP < 세기면 24, 사울이면 × 1.5]");
        var mage = new Unit { Icon = 90, Form = 90, Side = Side.Other, Level = 2 };
        scene.Units.Add(mage);
        b.Setup(mage);
        mage.Spells = 1;               // 화염술
        mage.Mp = mage.MaxMp = 10;
        (mage.X, mage.Y) = FreeNear(scene, saul, 3);
        var power = t.Spells[0].Power;
        var m = ai.SpellScore(mage);
        Same("화염술 점수(사울 HP 42 · 세기 " + power + ")", (m.Spell, m.Score), (0, (saul.Hp < power ? 24 : 8) * 3 / 2));
        Same("마법 점수가 6 이상이면 먼저 움직이는 유닛", ai.PriorityScore(mage) >= 6, true);
        mage.Status[5] = 2;
        Same("봉쇄면 마법을 안 본다", ai.SpellScore(mage).Score, 0);
        mage.Status[5] = 0;

        Console.WriteLine("\n[마법 피해 · 회복 — 분석-마법 3절]");
        var dmg = new HashSet<int>();
        for (int i = 0; i < 300; i++)
        {
            saul.Hp = saul.MaxHp;
            var r = b.CastOn(mage, 0, saul);
            if (r.Hit) dmg.Add(r.Amount);
        }
        int a0 = 10 * power / 10;
        Same($"화염술 → 검사(배율 10): {9 * a0 / 10} ~ {9 * a0 / 10 + a0 * 99 / 1000}", dmg.Min() >= 9 * a0 / 10 && dmg.Max() <= 9 * a0 / 10 + a0 * 99 / 1000, true);
        saul.Hp = 1;
        saul.MaxHp = 200;
        var heal = b.HealBy(saul, 70);
        saul.MaxHp = saul.Hp = 42;
        Same("치료술 70 → 63 ~ 69 채움", heal.Amount is >= 63 and <= 69, true);
        int poisoned = 0;
        for (int i = 0; i < 2000; i++) { saul.Status[3] = 0; saul.Hp = saul.MaxHp; if (b.CastOn(mage, 26, saul).Hit) poisoned++; }
        Same("시독술 — 늘 50% 언저리(표 명중은 안 씀)", Math.Abs(poisoned / 20.0 - 50) < 4, true);
        saul.Status[3] = 2;
        Same("이미 걸렸으면 빗나감", b.CastOn(mage, 26, saul).Hit, false);
        saul.Status[3] = 0;

        Console.WriteLine("\n[마법 범위 — 분석-마법 4절: 범위 1 = 5칸, 2 = 13칸]");
        Same("범위 1 · 2 칸 수", (Cells(1), Cells(2)), (5, 13));
        Same("지진술(사거리 0) 가운데는 자기 칸뿐", b.SpellCenters(mage, 11).Count, 1);
        Same("화염술(사거리 5) 가운데 칸 수(지도 안)", b.SpellCenters(mage, 0).Count <= 61, true);

        Console.WriteLine("\n[마법 경험 — 대상 Lv × 몬스터 경험 / (시전자 Lv + 직업 > 8 ? 30)]");
        var victim = scene.Spawn(scene.Roster[1])!;
        b.Setup(victim);
        yuni.Hp = yuni.MaxHp;
        victim.Hp = 0;
        Same("유니가 도적 Lv2 를 쓰러뜨림 = 2 × 21 / 1", b.SpellExp(yuni, 0, [new SpellResult(victim, true, 28, false)]), 42);
        // 파괴신(34)은 원본이 올리기 셋을 따로 불러 걸린 것마다 2 × 대상 Lv′ 를 더한다(sub_2D80D, 버그 리포트 #10) — 한 번만 세면 셋 중 하나 몫이다.
        int one = b.SpellExp(yuni, 17, [new SpellResult(saul, true, 1, true)]);
        for (int k = 0; k < 3; k++) saul.Status[k] = 0;
        var destroy = b.CastOn(yuni, 34, saul);
        Same("파괴신 — 처음 걸면 셋 다 걸림", destroy.Times, 3);
        Same("파괴신 경험 = 공격술 경험 × 3 (나누기 전 합)", b.SpellExp(yuni, 34, [destroy]) >= 3 * one && b.SpellExp(yuni, 34, [destroy]) <= 3 * one + 2, true);
        Same("파괴신 — 이미 셋 다 걸렸으면 빗나감 · 경험 0", b.SpellExp(yuni, 34, [b.CastOn(yuni, 34, saul)]), 0);
        for (int k = 0; k < 3; k++) saul.Status[k] = 0;
    }

    private static int Cells(int area)
    {
        int n = 0;
        for (int dy = -area; dy <= area; dy++)
            for (int dx = -area; dx <= area; dx++)
                if (Battle.InArea(dx, dy, area, 0)) n++;
        return n;
    }

    /// <summary>
    /// 27장(장면 26) 광속포좌의 광속포(물건 79, 쓰임 24 · 쓰는 거리 31 = 한 줄 15 · 범위 4) — 컴퓨터가 쓰면 원작 sub_1567E · sub_15055 처럼
    /// 곁 네 칸 가운데 하나를 골라 그쪽으로 15칸 한 줄 위의 우리 편 모두(범위 4 마름모는 안 봄).
    /// </summary>
    public static void Cannon(string dir, GameTables t)
    {
        Console.WriteLine("\n[27장 광속포좌 — 광속포 한 줄 15칸]");
        var it = t.Items[79];
        Same("광속포 쓰임 · 마법 · 쓰는 거리 · 편 · 범위", (it.Use, it.UseValue, it.UseRange, it.UseSide, it.UseArea), (24, 3, 31, 0, 4));
        var pal = GameFolder.Palette(dir);
        var icons = new IconBank(Path.Combine(dir, "FDICON.B24"), pal);
        var scene = new Scene(dir, 26, pal, icons);
        var b = new Battle(scene, t, seed: 77);
        foreach (var u in scene.Units) b.Setup(u);
        var ai = new BattleAi(b);
        var cannon = scene.Units.FirstOrDefault(u => u.Team == 0 && u.Bag.Any(x => x.Item == 79));
        if (cannon == null)
        {
            var e = scene.Roster.FirstOrDefault(r => r.Icon == 113);
            cannon = e == null ? null : scene.Spawn(e);
            if (cannon != null) b.Setup(cannon);
        }
        Same("27장에 광속포를 든 적이 있음", cannon != null && cannon.Bag.Any(x => x.Item == 79), true);
        if (cannon == null) return;
        foreach (var u in scene.Units.Where(u => u.Team != 0)) u.Hp = 0;
        Same("컴퓨터가 고르는 가운데 칸은 곁 네 칸", ai.ItemCenters(cannon, it, ai: true).All(c => Math.Abs(c.X - cannon.X) + Math.Abs(c.Y - cannon.Y) == 1), true);
        Unit Put(int dx, int dy)
        {
            var o = new Unit { Icon = 0, Form = 0, Side = Side.Player };
            scene.Units.Add(o);
            b.Setup(o);
            (o.X, o.Y) = (cannon.X + dx, cannon.Y + dy);
            return o;
        }
        int dir1 = cannon.X + 15 < scene.Width ? 1 : -1;
        var far = Put(15 * dir1, 0);
        var off = Put(10 * dir1, 1);      // 원래(범위 4 마름모)라면 10칸 앞 가운데 칸 둘레로 맞던 자리
        var beyond = Put(16 * dir1, 0);
        var near = Put(3 * dir1, 0);
        var hit = ai.ItemTargets(cannon, it, (cannon.X + dir1, cannon.Y), ai: true);
        Same("한 줄 3 · 15칸은 맞고 16칸 · 줄 밖은 안 맞음", (hit.Contains(near), hit.Contains(far), hit.Contains(beyond), hit.Contains(off)), (true, true, false, false));
        var plan = ai.ItemScore(cannon);
        Same("점수 — 한 줄에 둘(HP > 세기 3 이라 8 + 8), 그쪽 곁 칸", (plan.Score, plan.Center), (16, (cannon.X + dir1, cannon.Y)));
    }

    private static (int, int) FreeNear(Scene s, Unit u, int d)
    {
        for (int dy = -d; dy <= d; dy++)
            for (int dx = -d; dx <= d; dx++)
                if (Math.Abs(dx) + Math.Abs(dy) == d && s.Free(u.X + dx, u.Y + dy) && s.Ground(u.X + dx, u.Y + dy) == 0) return (u.X + dx, u.Y + dy);
        return (u.X, u.Y);
    }
}

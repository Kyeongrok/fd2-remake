using Fd2.Data;
using static Fd2.Check.Program;

namespace Fd2.Check;

/// <summary>전투 규칙 — 1장(장면 0)을 세워 분석-전투의 식대로 나오는지 본다(값은 이 EXE 의 표로 손셈한 것).</summary>
internal static class Rules
{
    public static void Run(string dir, GameTables t)
    {
        var pal = GameFolder.Palette(dir);
        var icons = new IconBank(Path.Combine(dir, "FDICON.B24"), pal);
        var scene = new Scene(dir, 0, pal, icons);
        var b = new Battle(scene, t, seed: 1234);
        foreach (var u in scene.Units) b.Setup(u);

        Console.WriteLine("\n[1장 출전 — 분석-장면 2.4: 우리 자리 0 사울 · 1 유니 · 2 아래스 · 3 카일]");
        var party = scene.Units.Where(u => u.Team == 2).OrderBy(u => u.Slot).ToList();
        Seq("배열 0~3 의 캐릭터", party.Select(u => u.FormId), [0, 9, 4, 30]);
        var saul = party[0];
        Same("사울 Lv · HP · 공격 · 방어 · 명중 · 회피 · 이동 · 사거리", (saul.Level, saul.MaxHp, saul.Atk, saul.Def, saul.Hit, saul.Evade, saul.Move, saul.RangeMax),
             (1, 42, 16, 12, 97, 2, 4, 1));
        Same("유니 MP · 화염술 비트", (party[1].MaxMp, (int)(party[1].Spells & 1)), (8, 1));
        Same("아래스 자창 사거리 1~2 · 이동 7", (party[2].RangeMin, party[2].RangeMax, party[2].Move), (1, 2, 7));

        // 레벨업으로 배우기(버그 리포트 #30) — 전직 꼴까지, 레벨마다 세이브 칸을 오가며 끝 레벨까지 올려 배움 표의 마법을 다 갖나
        Console.WriteLine("\n[레벨에 배우는 마법 — 동료 꼴 모두]");
        var school = new Battle(scene, t, seed: 30);   // 따로 — 아래 점검들의 난수 차례를 안 흔든다
        for (int f = 0; f < GameTables.Forms; f++)
        {
            if (t.Growths[f].SpellList >= t.SpellLearn.Count) continue;
            var pupil = new Unit { Icon = f, Form = f, Id = f, Side = Side.Player };
            school.Setup(pupil);
            (pupil.Level, pupil.Spells) = (1, 0);
            for (int guard = 0; guard < 200 && pupil.Level < school.MaxLevel(pupil); guard++)
            {
                school.GainExp(pupil, school.LevelUpExp);
                HeroRecord.Apply(HeroRecord.From(pupil), pupil);
            }
            var want = t.SpellLearn[t.Growths[f].SpellList].Where(p => p.Level > 1 && p.Level <= pupil.Level && p.Spell < Battle.SpellCount).Select(p => p.Spell).Distinct().Order();
            Seq($"{f} {CharacterNames.Of(f)}", school.KnownSpells(pupil), want);
        }

        // HP · MP 상한 99999(버그 리포트 #13) — 65536 이상도 세이브 칸을 오가고, 표식 없는 원작 칸의 +42~+45 찌꺼기는 안 읽는다
        Console.WriteLine("\n[HP · MP 상한 99999 — 세이브 칸 +42~+46]");
        {
            var big = saul;
            var keep = (big.Hp, big.MaxHp, big.Mp, big.MaxMp);
            (big.Hp, big.MaxHp, big.Mp, big.MaxMp) = (88888, 99999, 70000, 65536);
            var rec = HeroRecord.From(big);
            (big.Hp, big.MaxHp, big.Mp, big.MaxMp) = (0, 0, 0, 0);
            HeroRecord.Apply(rec, big);
            Same("99999 까지 오감(HP · 최대 HP · MP · 최대 MP)", (big.Hp, big.MaxHp, big.Mp, big.MaxMp), (88888, 99999, 70000, 65536));
            HeroRecord.Rest(rec, down: false);
            Same("장 끝 쉬기 — HP · MP 가득", (HeroRecord.Hp(rec), HeroRecord.Mp(rec)), (99999, 65536));
            (big.Hp, big.MaxHp, big.Mp, big.MaxMp) = (500, 999, 20, 30);
            var small = HeroRecord.From(big);
            Same("65535 이하면 표식 없음(원작 칸 그대로)", (small[42], small[43], small[44], small[45], small[46]), ((byte)0, (byte)0, (byte)0, (byte)0, (byte)0));
            small[42] = 7; small[43] = 7;
            Same("표식 없으면 +42 · +43 찌꺼기를 안 읽음", (HeroRecord.Hp(small), HeroRecord.MaxHp(small)), (500, 999));
            (big.Hp, big.MaxHp) = (99990, 99990);
            Battle.RaiseMaxHp(big, 50);
            Same("최대 HP 올리기는 99999 에서 멈춤", (big.Hp, big.MaxHp), (99999, 99999));
            (big.Hp, big.MaxHp, big.Mp, big.MaxMp) = keep;
        }

        // 원작 sub_10C50 은 땅을 보지 않고 빈 칸이면 그대로 세운다 — 25장 꼭대기 화룡(편 1, 못 가는 칸)은 (10,0) 에 남는다(w-150)
        var s25 = new Scene(dir, 24, pal, icons);
        // 26장 꼭대기 다섯 상자(버그 리포트 #6) — 상자 0~4 가 모두 사건 58 이고, 사건이 연 칸의 상자 번호로 표 0x5274E 의 물건을 준다.
        // 사건 상자는 열 때 깃발을 켜지 않는다(sub_190AC) — 깃발 0~4 는 사건 58 이 물건을 준 뒤 한꺼번에 켠다
        var s26 = new Scene(dir, 25, pal, icons);
        Seq("26장 상자 0~4 사건 번호", s26.Chests.Take(5).Select(c => c.Kind >= 2 ? c.Value : -1), [58, 58, 58, 58, 58]);
        Seq("26장 다섯 상자 물건 표 0x5274E(전신재 · 마신부 · 바람궁 · 용장대 · 마룡조)", t.Bytes(0x5274E, 5).Select(b => (int)b), [29, 43, 51, 61, 71]);
        var cell26 = Enumerable.Range(0, s26.Width * s26.Height).Select(i => (X: i % s26.Width, Y: i / s26.Width))
            .First(c => (s26.TileFlags(c.X, c.Y) & 0x20) != 0 && s26.Mark(c.X, c.Y) == 2 && s26.Ground(c.X, c.Y) != 5);
        var b26 = new Battle(s26, t, seed: 1);
        var opener = scene.Units.First(u => u.Team == 2);
        (opener.X, opener.Y) = cell26;
        var (_, ev26) = b26.OpenChest(opener, 2);
        Same("26장 상자 2 를 열면 사건 58 만 걸고 열림 깃발은 사건에 맡긴다", (ev26, b26.OpenedChests.Count), (58, 0));
        // 지도 위 마법 이펙트 시트(pixelfx holy/heal, 실행 파일에 넣어 둔 것) — 58컷 80x104, 발 (40,92), 컷 33ms(w-158)
        var heal = SpellFxMap.Sheet(dir, "holy-heal");
        Same("회복술 이펙트 시트 컷 수 · 크기 · 발 · 첫 컷 ms", heal is { } hs ? (hs.Frames.Count, hs.Frames[0].W, hs.Frames[0].H, hs.PivotX, hs.PivotY, hs.Durations[0]) : default,
             (58, 80, 104, 40, 92, 33));
        Same("회복술 이펙트 가운데 컷에 보이는 점이 있음", heal != null && heal.Frames[20].Px.Any(c => c >> 24 != 0), true);
        // 회복 물건(sub_211A4)은 sub_1C4CC(…, 13, …) — 마법 13 칸의 원작 그림 FDOTHER 6 의 57~63 장 · 첫 장 소리 12, 장마다 보이는 점이 있어야
        var fx6 = new EffectFrames(dir, 6, pal);
        Same("회복 물건 지도 그림 — 마법 13 칸 시작 장 · 장 수 · 소리", t.MapSpellFx(13), (57, 7, 12));
        Same("회복 물건 지도 그림 57~63 장에 모두 보이는 점", fx6.Count >= 64 && Enumerable.Range(57, 7).All(i => fx6[i].Px.Any(c => c != 0)), true);
        // 필살기 이펙트 돌리기(w-162) — 위로 자라는 불기둥을 왼쪽으로: 크기가 가로세로 바뀌고, 발이 오른쪽 가운데쯤, 왼쪽으로 닿는 길이 = 위로 닿던 길이
        if (SpellFxMap.Sheet(dir, "fire-flame-pillar") is { } pillar)
        {
            var left = pillar.Turned(FxDir.Left);
            Same("불기둥 왼쪽으로 돌림 — 크기 · 발 · 닿는 길이", (left.Frames[0].W, left.Frames[0].H, left.PivotX, left.PivotY, left.Reach(FxDir.Left)),
                 (pillar.Frames[0].H, pillar.Frames[0].W, pillar.PivotY, pillar.Frames[0].W - 1 - pillar.PivotX, pillar.Reach(FxDir.Up)));
        }
        // 세이브 코드(w-171) — 기록 하나만 든 세이브를 바이트로 올렸다 받아도 같은 기록 · 공통 가방
        var one = SaveFile.New();
        var camp = new Campaign { NextScene = 7, Gold = 12345 };
        camp.Party.Add(new byte[HeroRecord.Size]);
        camp.Shared.AddRange([192, 193]);
        one.WriteSlot(0, camp, null);
        var back1 = SaveFile.FromBytes(one.ToBytes(), one.SharedJson)?.ReadSlot(0);
        Same("세이브 코드 바이트 왕복 — 다음 장 · 돈 · 동료 수 · 공통 가방", back1 is { } bc ? (bc.NextScene, bc.Gold, bc.Party.Count, string.Join(",", bc.Shared)) : default,
             (7, 12345, 1, "192,193"));
        Same("25장 화룡(유닛 표 1) 자리",s25.Units.Find(u => u.Form == 104) is { } dragon ? (dragon.X, dragon.Y) : (-1, -1), (10, 0));
        // 지키는 짐승(편 1 인데 못 가는 땅) — 30장 처음 사람들 가운데 25장 화룡 하나뿐, 아군으로 그리지 않는다(버그 리포트 #19)
        Seq("지키는 짐승(장 × 1000 + 모습)", Enumerable.Range(0, 30).SelectMany(i => new Scene(dir, i, pal, icons) is var sc ? sc.Units.Where(sc.Guardian).Select(u => i * 1000 + u.Form) : []),
            [24104]);
        Scene30(dir, pal, icons);
        Scene9(dir, t, pal, icons);

        // 등장 차례 1 의 도적(몬스터 96, Lv 2) — 유닛 표 0 번은 배열 4 번
        var e0 = scene.Roster[0];
        var thief = scene.Spawn(e0)!;
        b.Setup(thief);
        Console.WriteLine("\n[도적 Lv2 — 몬스터 표 × 2 + 단검 · 포의]");
        Same("배열 번호(출전 4명 뒤)", thief.Slot, 4);
        Same("도적 HP · 공격 · 방어 · 명중 · 회피 · 떨굼", (thief.MaxHp, thief.Atk, thief.Def, thief.Hit, thief.Evade, thief.DropKind, thief.DropValue),
             (28, 24, 4, 97, 2, 0, 192));

        Console.WriteLine("\n[한 번 치기 — 분석-전투 5절 식, 평지(공격 +5%)]");
        // 사울 → 도적: 공 16 + 16×5/100 = 16, 방 4 → 9×12/10 = 10, 10/9 = 1 → 흔들기 % 1 = 0. 필살이면 방 2 → 12
        // 도적 → 사울: 공 24 + 1 = 25, 방 12 → 9×13/10 = 11
        Place(scene, saul, thief);
        var dmg = new HashSet<int>();
        int hits = 0, crits = 0, n = 4000;
        for (int i = 0; i < n; i++)
        {
            thief.Hp = thief.MaxHp;
            thief.Status[3] = 0;
            var r = b.Strike(saul, thief);
            if (r.Hit) { hits++; dmg.Add(r.Damage); if (r.Critical) crits++; }
        }
        Same("사울 → 도적 땅 종류(평지 0)", (scene.Ground(saul.X, saul.Y), scene.Ground(thief.X, thief.Y)), (0, 0));
        Same("명중 률 95% 언저리(97 − 2)", Math.Abs(hits * 100.0 / n - 95) < 2, true);
        Seq("피해 값들(보통 10 · 필살 12)", dmg.OrderBy(x => x), [10, 12]);
        Same("필살 률 5% 언저리(검사)", Math.Abs(crits * 100.0 / hits - 5) < 1.5, true);
        saul.Hp = saul.MaxHp;
        var back = b.Strike(thief, saul);
        Same("도적 → 사울 피해(맞았으면 11)", back.Hit ? back.Damage : 11, 11);

        Console.WriteLine("\n[되받아치기 · 두 번 치기]");
        Same("바로 옆 · 단검(최소 1) → 되받아침", b.CanCounter(thief, saul), true);
        thief.Status[4] = 3;
        Same("마비면 되받아치지 않음", b.CanCounter(thief, saul), false);
        thief.Status[4] = 0;
        int doubles = 0;
        for (int i = 0; i < 10000; i++) if (b.StrikeCount(saul) == 2) doubles++;
        Same("두 번 치기 3% 언저리", Math.Abs(doubles / 100.0 - 3) < 0.7, true);

        Console.WriteLine("\n[경험치 — 분석-전투 7절: 2 × 21 / 1 = 42, 살면 × 피해 / 최대 HP]");
        thief.Hp = 0;
        Same("죽이면", b.AttackExp(saul, thief, 10), 42);
        thief.Hp = 18;
        Same("10 피해만(10 × 42 / 28)", b.AttackExp(saul, thief, 10), 15);
        Same("적이 치면 0", b.AttackExp(thief, saul, 11), 0);

        Console.WriteLine("\n[레벨업 — 성장표 최소 + 난수 % (최대 − 최소), 지금 HP 는 그대로]");
        int hpBefore = saul.Hp, maxBefore = saul.MaxHp, atkBefore = saul.BaseAtk;
        var notes = b.GainExp(saul, 130);
        Same("Lv 2 · 경험 30", (saul.Level, saul.Exp), (2, 30));
        Same("역량 +6~7", saul.BaseAtk - atkBefore is >= 6 and <= 7, true);
        Same("최대 HP +8~11, 지금 HP 그대로", (saul.MaxHp - maxBefore is >= 8 and <= 11, saul.Hp == hpBefore), (true, true));
        Same("알림 줄 수(등급상승 · 오른 값)", notes.Count, 2);

        Console.WriteLine("\n[상태 — 독은 그 편 차례 시작에 최대 HP / 10]");
        saul.Status[3] = 2;
        saul.Hp = 30;
        var died = new List<Unit>();
        b.StatusTick(2, died);
        Same("HP 30 → 30 − 최대/10, 독 남은 차례 1", (saul.Hp, saul.Status[3]), (30 - saul.MaxHp / 10, 1));
        saul.Status[3] = 0;
        Same("쉬기 — 최대 HP / 5", b.Rest(saul), saul.MaxHp / 5);

        Console.WriteLine("\n[이동 — ZOC: 적 곁 칸에 들어가면 멈춤, 적 칸은 못 감]");
        var reach = b.Reach(saul);
        var foes = new HashSet<(int, int)> { (thief.X, thief.Y) };
        bool Beside((int X, int Y) c) => foes.Contains((c.X + 1, c.Y)) || foes.Contains((c.X - 1, c.Y)) || foes.Contains((c.X, c.Y + 1)) || foes.Contains((c.X, c.Y - 1));
        thief.Hp = thief.MaxHp;
        reach = b.Reach(saul);
        Same("적 칸은 범위 밖", reach.ContainsKey((thief.X, thief.Y)), false);
        Same("적 곁 칸을 지나서 간 칸이 없음", reach.Any(kv => kv.Value != kv.Key && kv.Value != (saul.X, saul.Y) && Beside(kv.Value)), false);

        Console.WriteLine("\n[이기고 짐 — 기본: 사울 쓰러지면 짐, 적이 없으면 이김]");
        Same("적이 살아 있으면 계속", b.Judge(), 0);
        thief.Hp = 0;
        Same("적이 다 쓰러지면 이김", b.Judge(), 2);
        saul.Hp = 0;
        Same("사울이 쓰러지면 짐", b.Judge(), 1);

        Console.WriteLine("\n[떨굼 — 우리 편이 쓰러뜨렸을 때만]");
        saul.Hp = 10;
        var drop = b.Drops([thief], saul);
        Same("약초(192) 를 받음", saul.Bag.Any(x => x.Item == 192 && !x.Equipped) && drop.Count == 1 && drop[0].Name == 181 + 192, true);

        Console.WriteLine("\n[떨굼 — 가방이 차면 바꾸기 / 공통 가방이면 빈 동료에게]");
        while (saul.Bag.Count < 8) saul.Bag.Add((192, false));
        var others = b.Scene.Units.Where(o => o != saul && o.Team == 2 && o.Hp > 0).ToList();
        thief.DropKind = 0; thief.DropValue = 193;
        var full = new List<(Unit Who, int Item)>();
        b.Drops([thief], saul, full, shared: false);
        Same("공통 가방 끔 — 바꿀 거리로 남음", full.Count == 1 && full[0].Item == 193 && saul.Bag.Count == 8, true);
        b.SwapDrop(saul, 193, 0);
        Same("바꾸면 그 칸에 들어감", saul.Bag[0].Item, 193);
        if (others.Count > 0)
        {
            thief.DropKind = 0; thief.DropValue = 194;
            full.Clear();
            b.Drops([thief], saul, full, shared: true);
            Same("공통 가방 켬 — 빈 동료가 받음", full.Count == 0 && others.Any(o => o.Bag.Any(x => x.Item == 194)), true);
        }
    }

    /// <summary>
    /// 30장 사건 82(0x362E8, 버그 리포트 #7) — 우두머리를 쓰러뜨리면 사건 81 이 깃발 16 을 올리고, 사건 82 가 다음 우두머리 24−f 를 (22,18) 로,
    /// 등장 차례 f 졸개 2f+25 · 2f+26 을 (21,18) · (23,18) 로 전송한다(sub_33F78). f = 4 면 공마신(20) 만 옮기고 AI 11.
    /// 대본의 warp · ai 가 셈 꼴이라 숫자만 받던 때는 다 넘어갔다.
    /// </summary>
    private static void Scene30(string dir, uint[] pal, IconBank icons)
    {
        Console.WriteLine("\n[30장 사건 82 — 다음 우두머리 · 졸개 전송]");
        var ops = SceneEvents.Load()?.Event(82) ?? [];
        var raws = new List<string>();
        void Walk(IEnumerable<System.Text.Json.JsonElement> list)
        {
            foreach (var op in list)
            {
                if (op.GetArrayLength() < 2) continue;
                if (op[0].GetString() == "raw") raws.Add(op[1].GetString() ?? "");
                if (op[0].GetString() == "if")
                    for (int k = 2; k < op.GetArrayLength(); k++) Walk(op[k].EnumerateArray());
            }
        }
        Walk(ops);
        var s = new Scene(dir, 29, pal, icons);
        Seq("우두머리 유닛 24 · 23 · 22 · 21 의 떨굼 = 사건 81(깃발 16 올리고 사건 82 를 켬)",
            new[] { 24, 23, 22, 21 }.Select(n => s.Units.Find(u => u.Slot == n)?.Entry is { DropKind: 2 } e ? e.DropValue : -1), [81, 81, 81, 81]);
        var moved = new List<string>();
        for (int f = 1; f <= 4; f++)
        {
            var born = f < 4 ? s.Roster.Where(e => e.Phase == f).Select(e => s.Spawn(e)?.Slot ?? -1).ToList() : [];
            int? Ev(string x) => ScriptExpr.Eval(x, 0, 0, s.SlotCount, k => k == 16 ? f : 0);
            var warps = raws.Select(r => ScriptExpr.Warp(r, Ev)).OfType<(int Unit, int X, int Y)>().ToList();
            var boss = warps.First();
            var bu = s.Units.Find(u => u.Slot == boss.Unit);
            moved.Add($"{boss.Unit}:{bu?.Form}@{boss.X},{boss.Y}");
            if (f < 4)
            {
                Seq($"f={f} 졸개 전송 번호 = 등장 차례 {f} 로 선 번호", warps.Skip(1).Take(2).Select(w => w.Unit), born);
                Same($"f={f} 우두머리 AI 0 으로", ScriptExpr.Ai(raws.First(r => r.Contains("flag(16)") && r.StartsWith("ai(")), Ev), (24 - f, 24 - f, 0));
            }
        }
        Seq("우두머리 전송 번호(f = 1 ~ 4)", moved.Select(m => int.Parse(m.Split(':')[0])), [23, 22, 21, 20]);
        Console.WriteLine("  우두머리 번호:캐릭터@칸 " + string.Join(" · ", moved));
        Same("공마신(유닛 20) 은 몬스터 126", s.Units.Find(u => u.Slot == 20)?.Form, 126);
    }

    /// <summary>
    /// 9장 사건 30(버그 리포트 #8) — 래터(유닛 표 0 = 배열 11, 몬스터 50 꼴)의 떨굼이 사건 30 이고, 사건은 쓰러진 래터의 칸을 고쳐
    /// 꼴 · 캐릭터 6(래터-기사), 편 1(컴퓨터 아군), 떨굼 없음, AI 128, HP 1 로 되세운다. 산 사람만 찾던 때는 다 넘어가 래터가 그냥 사라졌다.
    /// </summary>
    private static void Scene9(string dir, GameTables t, uint[] pal, IconBank icons)
    {
        Console.WriteLine("\n[9장 사건 30 — 쓰러진 래터가 임시 동료로]");
        var s = new Scene(dir, 8, pal, icons);
        var b = new Battle(s, t, seed: 1);
        foreach (var u in s.Units) b.Setup(u);
        var letter = s.Units.Find(u => u.Slot == 11);
        Same("배열 11 = 몬스터 50 꼴 · 떨굼 사건 30", letter is { } l0 ? (l0.FormId, l0.DropKind, l0.DropValue) : default, (118, 2, 30));
        if (letter == null) return;
        letter.Hp = 0;   // 쓰러뜨림
        var ops = SceneEvents.Load()?.Event(30) ?? [];
        foreach (var op in ops)
        {
            string name = op[0].GetString() ?? "";
            int A(int k) => op.GetArrayLength() > k && op[k].ValueKind == System.Text.Json.JsonValueKind.Number ? op[k].GetInt32() : 0;
            if (name == "ally" && ScriptUnit.Slot(s, A(1)) is { } au) ScriptUnit.Ally(au);
            if (name == "setunit" && A(2) != 5 && ScriptUnit.Slot(s, A(1)) is { } su) ScriptUnit.Set(s, su, A(2), A(3));
        }
        Same("사건 30 뒤 래터 — 섰나 · HP · 편 · 꼴 · 캐릭터 · 떨굼 · AI", (letter.Alive, letter.Hp, letter.Team, letter.FormId, letter.NameId, letter.DropKind, letter.AiByte),
             (true, 1, 1, 6, 6, 255, 128));
        Same("이름", CharacterNames.Of(letter.NameId), "래터-기사");
    }

    /// <summary>두 사람을 평지에 나란히 — 1장 지도에서 지형 0 이 둘 이어진 첫 자리.</summary>
    private static void Place(Scene s, Unit a, Unit d)
    {
        for (int y = 0; y < s.Height; y++)
            for (int x = 0; x + 1 < s.Width; x++)
                if (s.Ground(x, y) == 0 && s.Ground(x + 1, y) == 0 && s.Units.All(u => (u.X, u.Y) != (x, y) && (u.X, u.Y) != (x + 1, y) || u == a || u == d))
                {
                    (a.X, a.Y, d.X, d.Y) = (x, y, x + 1, y);
                    return;
                }
    }
}

using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace Fd2;

/// <summary>
/// 버그 리포트(창세기전3 처럼, 사용자 요청) — 메뉴의 「버그 리포트」가 글 쓰는 창을 띄우고(PC 는 WinForms 창, 폰은 안드로이드 대화 상자),
/// 쓴 글과 게임이 저절로 붙인 것(<see cref="BugContext"/>)을 Cloudflare Worker(<c>tools/bug-worker</c> 의 <c>POST /v1/bug</c>)로 보낸다.
/// </summary>
/// <remarks>
/// 못 보내면 <see cref="BugQueue"/> 에 두었다가 다음에 켤 때 다시 보낸다. 누가 보냈는지는 설치할 때 만든 무작위 번호(<see cref="Settings.InstallId"/>)뿐이고,
/// 경로의 사용자 이름은 지워 보낸다(<see cref="Scrub"/>). 받는 곳은 <c>FD2_BUG_URL</c> 로 바꿀 수 있다(시험용 — https 나 로컬 주소만).
/// </remarks>
internal sealed partial class GameWindow
{
    private const string BugUrlDefault = "https://fd2-remake.oceanfog1.workers.dev";
    private const int BugMaxText = 8000;

    private static string BugUrl
    {
        get
        {
            string over = Environment.GetEnvironmentVariable("FD2_BUG_URL")?.Trim() ?? "";
            if (over.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || over.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase) || over.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase))
                return over;
            return BugUrlDefault;
        }
    }

    private static string BugQueue => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fd2", "bug-queue");

    /// <summary>게임 버전(「0.14.67」) — 빌드 때 붙는 커밋 꼬리(+해시)는 뺀다. 버전으로 충분하고 보기만 불편했다(fb-95).</summary>
    private static string AppVersion
    {
        get
        {
            string v = typeof(GameWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
            int plus = v.IndexOf('+');
            return plus < 0 ? v : v[..plus];
        }
    }

    /// <summary>제목 줄 · 폰 시작 화면의 게임 버전 — 릴리즈는 「v0.14.21」, 버전을 안 넣고 빌드한 것(csproj 기본 1.0.0)은 「dev」.</summary>
    private static string TitleVersion
    {
        get
        {
            string v = AppVersion.Split('+')[0];
            return v is "1.0.0" or "0.0.0" or "?" ? "dev" : $"v{v}";
        }
    }

    /// <summary>글 쓰는 창 — 플랫폼마다(PC WinForms · 안드로이드 AlertDialog). 보내기를 누르면 send(글).</summary>
    private partial void AskBugText(string summary, Action<string> send);

    /// <summary>「내 리포트」 창 — 바로 뜨고, 글은 받는 대로 채운다(플랫폼마다).</summary>
    private partial void ShowMyBugs(Task<string> text);

    /// <summary>메뉴의 「버그 리포트」.</summary>
    private void OpenBugReport()
    {
        var context = BugContext();
        AskBugText(BugSummary(context), text => SubmitBug(text, context));
    }

    /// <summary>글 하나를 줄에 세우고 뒤에서 보낸다(창의 스레드에서 불려도 된다 — 게임 상태는 건드리지 않는다).</summary>
    private void SubmitBug(string text, Dictionary<string, object?> context)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        if (text.Length > BugMaxText) text = text[..BugMaxText];
        try
        {
            Directory.CreateDirectory(BugQueue);
            lock (BugGate) { var seen = LoadBugSeen(); seen.None = false; SaveBugSeen(seen); }   // 이제 보낸 것이 있다 — 켤 때 답을 본다
            var body = new { v = 1, install = InstallId(), version = AppVersion, text, context };
            File.WriteAllText(Path.Combine(BugQueue, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.json"), JsonSerializer.Serialize(body));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Toast("버그 리포트를 적어 두지 못했습니다");
            return;
        }
        UploadBugs(announce: true);
    }

    private static readonly object BugGate = new();
    private static bool _bugUploading, _bugAgain, _bugAnnounce;

    /// <summary>줄에 선 리포트를 뒤에서 보낸다 — 켤 때와 보내기를 누른 뒤. 받은 것 · 받는 쪽이 못 쓴다고 한 것(4xx, 429 빼고)은 지우고 나머지는 다음에.</summary>
    private void UploadBugs(bool announce = false)
    {
        if (!Directory.Exists(BugQueue)) { if (announce) Toast("나중에 다시 보냅니다"); return; }
        lock (BugGate)
        {
            _bugAnnounce |= announce;
            if (_bugUploading) { _bugAgain = true; return; }
            _bugUploading = true;
        }
        string url = BugUrl;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                bool sent = await UploadBugQueue(url);
                bool tell;
                lock (BugGate)
                {
                    if (_bugAgain) { _bugAgain = false; continue; }
                    tell = _bugAnnounce;
                    _bugAnnounce = _bugUploading = false;
                }
                if (tell) Toast(sent ? "보냈습니다 — 고맙습니다" : "지금은 못 보냈습니다 — 다음에 켤 때 다시 보냅니다");
                return;
            }
        });
    }

    private static async Task<bool> UploadBugQueue(string url)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            var files = new DirectoryInfo(BugQueue).GetFiles("*.json").OrderBy(f => f.Name).ToList();
            foreach (var old in files.SkipLast(30)) old.Delete();   // 오래 못 보낸 것이 쌓이지 않게 새 것 30 개만
            bool all = true;
            foreach (var file in files.TakeLast(30))
            {
                using var content = new StringContent(await File.ReadAllTextAsync(file.FullName), Encoding.UTF8, "application/json");
                using var reply = await http.PostAsync(url.TrimEnd('/') + "/v1/bug", content);
                int code = (int)reply.StatusCode;
                if (reply.IsSuccessStatusCode || code is >= 400 and < 500 and not 429) file.Delete();
                if (code is 429 or >= 500) { all = false; break; }
            }
            return all;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ── 내 리포트(w-198) — 이 설치가 보낸 리포트의 상태와, 만든 사람이 단 답 ──

    /// <summary>받는 곳 <c>GET /v1/bugs/mine</c> 이 주는 한 건.</summary>
    private sealed record MyBug(int Id, DateTime CreatedAt, string Version, string Text, string Status, string Reply);

    /// <summary>본 답 — 리포트 번호 → 그때 본 답. <see cref="None"/> 이면 보낸 리포트가 없어 켤 때 묻지 않는다.</summary>
    private sealed class BugSeen
    {
        public bool None { get; set; }
        public Dictionary<int, string> Replies { get; set; } = new();
    }

    private static string BugSeenFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fd2", "bug-replies.json");

    /// <summary>아직 안 본 답의 수 — 메뉴와 「내 리포트」 단추에 붙는다.</summary>
    private volatile int _bugUnread;

    private string MyBugsLabel => _bugUnread > 0 ? $"내 리포트 (새 답 {_bugUnread})" : "내 리포트";

    private static BugSeen LoadBugSeen()
    {
        try { if (File.Exists(BugSeenFile)) return JsonSerializer.Deserialize<BugSeen>(File.ReadAllText(BugSeenFile)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    private static void SaveBugSeen(BugSeen seen)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(BugSeenFile)!);
            File.WriteAllText(BugSeenFile, JsonSerializer.Serialize(seen));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>이 설치가 보낸 리포트(새것부터) — 못 받으면 null.</summary>
    private static async Task<List<MyBug>?> FetchMyBugs(string url, string install)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            using var doc = JsonDocument.Parse(await http.GetStringAsync($"{url.TrimEnd('/')}/v1/bugs/mine?install={Uri.EscapeDataString(install)}"));
            return doc.RootElement.GetProperty("bugs").EnumerateArray().Select(b => new MyBug(
                b.GetProperty("id").GetInt32(), b.GetProperty("created_at").GetDateTime().ToLocalTime(), b.GetProperty("version").GetString() ?? "",
                b.GetProperty("text").GetString() ?? "", b.GetProperty("status").GetString() ?? "", b.GetProperty("reply").GetString() ?? "")).ToList();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>켤 때 — 보낸 리포트에 안 본 답이 있으면 알린다(볼 때까지 켤 때마다). 보낸 것이 없는 설치는 한 번만 묻고 만다.</summary>
    private void CheckBugReplies()
    {
        if (Offscreen || !Guid.TryParse(_settings.InstallId, out _)) return;
        lock (BugGate) if (LoadBugSeen().None) return;
        string url = BugUrl, install = _settings.InstallId;
        _ = Task.Run(async () =>
        {
            if (await FetchMyBugs(url, install) is not { } bugs) return;
            int unread;
            lock (BugGate)
            {
                var seen = LoadBugSeen();
                // 못 보내고 줄에 서 있는 것이 있으면 아직 「없음」이 아니다
                if (bugs.Count == 0 && !(Directory.Exists(BugQueue) && Directory.EnumerateFiles(BugQueue, "*.json").Any())) { seen.None = true; SaveBugSeen(seen); }
                unread = bugs.Count(b => IsNewReply(b, seen));
            }
            _bugUnread = unread;
            if (unread > 0) Toast("버그 리포트에 답이 왔습니다 — 메뉴 「버그 리포트」 → 「내 리포트」");
        });
    }

    private static bool IsNewReply(MyBug b, BugSeen seen) => b.Reply.Length > 0 && seen.Replies.GetValueOrDefault(b.Id) != b.Reply;

    /// <summary>「내 리포트」를 연다 — 보여 준 답은 본 것으로 적는다.</summary>
    private void OpenMyBugs()
    {
        string url = BugUrl, install = InstallId();
        ShowMyBugs(Task.Run(async () =>
        {
            if (await FetchMyBugs(url, install) is not { } bugs) return "지금은 불러오지 못했습니다. 인터넷 연결을 확인하고 다시 열어 주세요.";
            if (bugs.Count == 0) return "보낸 리포트가 없습니다.";
            string text;
            lock (BugGate)
            {
                var seen = LoadBugSeen();
                text = string.Join("\n\n────────────\n\n", bugs.Select(b => MyBugText(b, IsNewReply(b, seen))));
                foreach (var b in bugs.Where(b => b.Reply.Length > 0)) seen.Replies[b.Id] = b.Reply;
                SaveBugSeen(seen);
            }
            _bugUnread = 0;
            return text;
        }));
    }

    private static string MyBugText(MyBug b, bool fresh)
    {
        string status = b.Status switch { "new" => "보냄", "seen" => "확인함", "fixed" => "고침", "wontfix" => "고치지 않음", "dup" => "같은 제보 있음", _ => b.Status };
        return $"#{b.Id} · {b.CreatedAt:yyyy-MM-dd HH:mm} · v{b.Version} · {status}\n{b.Text}" + (b.Reply.Length > 0 ? $"\n\n▶ {(fresh ? "새 답" : "답")}: {b.Reply}" : "");
    }

    /// <summary>설치할 때 만든 무작위 번호 — 설정에 둔다.</summary>
    private string InstallId()
    {
        if (!Guid.TryParse(_settings.InstallId, out _))
        {
            _settings.InstallId = Guid.NewGuid().ToString();
            try { _settings.Save(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return _settings.InstallId;
    }

    /// <summary>게임이 저절로 붙이는 것 — 받는 곳의 <c>bug_reports.context</c> 에 JSON 으로.</summary>
    private Dictionary<string, object?> BugContext()
    {
        bool battle = _screen == Screen.Game && InBattle;
        var c = new Dictionary<string, object?>
        {
            ["game"] = AppVersion,
            ["os"] = $"{Environment.OSVersion.VersionString}{(Environment.Is64BitOperatingSystem ? " x64" : "")}",
            ["platform"] = OperatingSystem.IsAndroid() ? "android" : "windows",
            ["mobileView"] = TouchUi,
            ["frame"] = $"{_clientW}x{_clientH}",
            ["data"] = Scrub(VersionName),
            ["screen"] = _screen.ToString(),
            ["chapter"] = _scene != null && _screen == Screen.Game ? _scene.Index + 1 : null,
            ["battle"] = battle,
            ["turn"] = battle ? Turn : null,
            ["state"] = battle ? $"{_bs}{(_enemyPhase ? " · 적 차례" : "")}" : null,
        };
        c["music"] = $"{(_settings.Music ? "켬" : "끔")} · 크기 {_settings.MusicVolume} · {MusicStatus()}";
        if (MusicLogTail() is { } music) c["musicLog"] = music;
        if (CrashTail() is { } crash) c["crashLog"] = crash;
        return c;
    }

    /// <summary>지금 음악 상태 — 플랫폼마다(PC MCI · 안드로이드 미디어 플레이어).</summary>
    private partial string MusicStatus();

    private static string MusicLog => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fd2", "music.txt");

    private string? _musicFailLast;

    /// <summary>음악을 못 튼 까닭을 기록에 남긴다(MusicTick 이 되풀이해도 같은 줄은 한 번만) — 게임은 계속.</summary>
    private void MusicFail(string what)
    {
        if (what == _musicFailLast) return;
        _musicFailLast = what;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MusicLog)!);
            if (File.Exists(MusicLog) && new FileInfo(MusicLog).Length > 32 * 1024) File.Delete(MusicLog);
            File.AppendAllText(MusicLog, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {AppVersion} {what}\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>음악 기록의 끝 — 마지막 20 줄.</summary>
    private static string? MusicLogTail()
    {
        try
        {
            if (!File.Exists(MusicLog)) return null;
            var lines = File.ReadAllLines(MusicLog);
            return Scrub(string.Join('\n', lines.Skip(Math.Max(0, lines.Length - 20))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>창 아래에 보일 요약 — 무엇이 함께 가는지.</summary>
    private static string BugSummary(Dictionary<string, object?> c) =>
        $"함께 보내는 것: {TitleVersion} · {c["platform"]} · 화면 {c["frame"]} · 자료 {c["data"]}" +
        (c["chapter"] is int ch ? $" · {ch}장" : "") + (c["turn"] is int t ? $" {t}턴" : "") + " · 음악 상태" + (c.ContainsKey("musicLog") ? " · 음악 기록" : "") + (c.ContainsKey("crashLog") ? " · 오류 기록 끝" : "") +
        "\n이름 · 계정 · IP 는 보내지 않습니다.";

    /// <summary>오류 기록(crash.txt)의 끝 — 마지막 100 줄 · 16KB 까지.</summary>
    private static string? CrashTail()
    {
        try
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (string path in new[] { Path.Combine(local, "Fd2", "crash.txt"), Path.Combine(local, "crash.txt") })
            {
                if (!File.Exists(path)) continue;
                string text = File.ReadAllText(path);
                if (text.Length > 16 * 1024) text = text[^(16 * 1024)..];
                var lines = text.Split('\n');
                return Scrub(string.Join('\n', lines.Skip(Math.Max(0, lines.Length - 100))));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>사용자 폴더 · 사용자 이름을 지운다.</summary>
    private static string Scrub(string s)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 3) s = s.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        string user = Environment.UserName;
        if (user.Length > 1) s = s.Replace(user, "<user>", StringComparison.OrdinalIgnoreCase);
        return s;
    }

    // ── 알림 한 줄(토스트) — 아무 화면에서나 아래 가운데에 잠깐. 다른 스레드에서 불려도 된다. ──

    private volatile string? _toastNext;
    private string _toastText = "";
    private double _toastUntil;

    private void Toast(string text) => _toastNext = text;

    private void DrawToast()
    {
        if (_toastNext is { } next) { _toastNext = null; (_toastText, _toastUntil) = (next, _time + 2.5); }
        if (_time >= _toastUntil || _toastText.Length == 0) return;
        int fs = Math.Max(14, 7 * HudZoom);
        var t = Text.Render(_toastText, fs, 0xFFFFFFFF);
        int x = (_clientW - t.W) / 2, y = _clientH - t.H - 40;
        FillRect(x - 16, y - 8, t.W + 32, t.H + 16, 0xE0182040);
        DrawText(t, x, y);
    }
}

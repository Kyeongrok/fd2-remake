using Android.Content;
using Android.Content.PM;
using Android.Provider;
using Android.Views;
using Fd2.Data;

// 원본 자료(fd2-assets 릴리즈)와 새 판 APK 를 받는다
[assembly: UsesPermission(Android.Manifest.Permission.Internet)]

namespace Fd2;

/// <summary>
/// 안드로이드 시작 화면 — 게임 파일이 앱 안에 없으면 원본 자료를 받아 풀고(<see cref="DownloadOriginal"/>), 있으면 바로 게임.
/// 다른 버전(모션패치 …)은 폴더를 골라(문서 트리) .DAT · .B24 를 앱 안으로 베낀다. 켤 때마다 새 판이 나왔는지 본다(<see cref="AppUpdate"/>).
/// </summary>
/// <remarks>
/// 판(원본 · 모션패치 …)은 가져온 폴더마다 files/versions/폴더이름 에 따로 둔다. 게임의 타이틀 「판:」 줄에서 고르거나 더 가져온다.
/// 고른 판은 설정(Settings.GameDir)에 남아 다음에 켤 때도 그 판으로 시작한다.
/// </remarks>
/// <remarks>원작 자료는 앱에 들어 있지 않다 — 갖고 계신 용의기사2 폴더(FDFIELD.DAT 가 있는 곳)를 폰에 넣고 고르면 된다.</remarks>
[Activity(Label = "용의기사2", MainLauncher = true, Icon = "@mipmap/appicon", Theme = "@android:style/Theme.Black.NoTitleBar.Fullscreen",
          ScreenOrientation = ScreenOrientation.FullUser,   // 가로 · 세로 모두, 폰의 자동 회전 잠금을 따른다(FullSensor 는 잠금을 무시해 누워서 하면 돌아갔다, 제보)
          ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.KeyboardHidden | ConfigChanges.Keyboard | ConfigChanges.Navigation,
          LaunchMode = LaunchMode.SingleTask)]
// 파일 앱 · 브라우저에서 받은 .zip 을 「용의기사2로 열기」 — 버전 묶음이면 풀어서 그 버전으로(MainActivity.Zips.cs)
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault], DataMimeTypes = ["application/zip", "application/x-zip-compressed"])]
public partial class MainActivity : Activity
{
    private const int PickFolder = 1;

    private GameView? _view;
    private TextView? _message;

    /// <summary>앱 안의 옛 게임 폴더(0.5.1 이 가져온 곳) — 판 하나로 친다.</summary>
    private string GameDir => System.IO.Path.Combine(FilesDir!.AbsolutePath, "game");

    /// <summary>가져온 판들이 쌓이는 곳.</summary>
    private string VersionsDir => System.IO.Path.Combine(FilesDir!.AbsolutePath, "versions");

    /// <summary>
    /// 앱 바깥 저장소의 게임 폴더(Android/data/com.kyeongrok.fd2remake/files/game) — USB 로 여기에 넣어도 된다.
    /// 다 있으면 고르기 없이 이것을 쓴다.
    /// </summary>
    private string? ExternalGameDir => GetExternalFilesDir(null) is { } d ? System.IO.Path.Combine(d.AbsolutePath, "game") : null;

    /// <summary>화면 방향 — 0 폰 설정 따름 · 1 세로 고정 · 2 가로 고정.</summary>
    private void LockScreen(int kind) => RequestedOrientation = kind switch
    {
        1 => ScreenOrientation.UserPortrait,
        2 => ScreenOrientation.UserLandscape,
        _ => ScreenOrientation.FullUser,
    };

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        HideBars();
        HookBack();
        GameWindow.VersionsProvider = Versions;
        GameWindow.VersionSwitcher = dir => RunOnUiThread(() => StartGame(dir));
        GameWindow.ScreenLocker = kind => RunOnUiThread(() => LockScreen(kind));
        LockScreen(Settings.Load().ScreenLock);
        GameWindow.VersionAdder = () => RunOnUiThread(ShowAddVersion);
        GameWindow.VersionDeletable = IsAppVersion;
        GameWindow.VersionDeleter = (name, dir, done) => RunOnUiThread(() => AskDeleteVersion(name, dir, done));
        GameWindow.BugAsker = (summary, send, mine, openMine) => RunOnUiThread(() => AskBug(summary, send, mine, openMine));
        GameWindow.MyBugsShower = text => RunOnUiThread(() => ShowMyBugs(text));   // 내 리포트(w-198)
        GameWindow.SaveSharer = (files, title, note) => RunOnUiThread(() => SaveShare.Share(this, files, title, note));   // 불러오기 「세이브 보내기」(w-169)
        GameWindow.LineAsker = (title, message, hint, done) => RunOnUiThread(() => AskLine(title, message, hint, done));   // 코드로 받기(w-171)
        GameWindow.CodeShower = (code, message) => RunOnUiThread(() => ShowCode(code, message));
        GameWindow.ChoiceAsker = (title, items, pick) => RunOnUiThread(() =>
            new AlertDialog.Builder(this).SetTitle(title)!.SetItems(items, (_, e) => pick(e.Which))!.SetNegativeButton("닫기", (_, _) => { })!.Show());
        if (OpenedZip(Intent)) return;
        string chosen = Settings.Load().GameDir;
        var versions = Versions();
        if (chosen.Length > 0 && GameFolder.Missing(chosen) == null) StartGame(chosen);
        else if (versions.Count > 0) StartGame(versions[0].Dir);
        else DownloadOriginal();
        AppUpdate.Check(this);
        if (_view != null) OfferDownloadedZips(auto: true);
    }

    /// <summary>원본 자료 묶음 — 리메이크가 읽는 .DAT · .B24 · FD2.EXE 와 수치 표 tables/*.json(GitHub 릴리즈 fd2-assets).</summary>
    private const string OriginalUrl = "https://github.com/Kyeongrok/fd2-remake/releases/download/fd2-assets/fd2-original.zip";

    /// <summary>
    /// 가져온 버전이 하나도 없으면 원본 자료를 받아 versions/용의기사2_original 에 풀고 바로 시작한다(대항해시대3 리메이크가 음악 · 동영상을 받듯).
    /// 못 받으면 예전처럼 폰의 게임 폴더를 고르게 한다.
    /// </summary>
    private void DownloadOriginal()
    {
        ShowPicker("용의기사2 원본 자료를 받는 중… (약 8MB)");
        Task.Run(async () =>
        {
            string target = System.IO.Path.Combine(VersionsDir, "용의기사2_original"), part = target + ".part";
            string zip = System.IO.Path.Combine(CacheDir!.AbsolutePath, "fd2-original.zip");
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
                using (var res = await http.GetAsync(OriginalUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    res.EnsureSuccessStatusCode();
                    long total = res.Content.Headers.ContentLength ?? 0, got = 0;
                    await using var input = await res.Content.ReadAsStreamAsync();
                    await using var output = File.Create(zip);
                    var buf = new byte[81920];
                    int n, shown = -1;
                    while ((n = await input.ReadAsync(buf)) > 0)
                    {
                        await output.WriteAsync(buf.AsMemory(0, n));
                        got += n;
                        int pct = total > 0 ? (int)(got * 100 / total) : -1;
                        if (pct == shown) continue;
                        shown = pct;
                        string text = $"용의기사2 원본 자료를 받는 중… {(pct >= 0 ? $"{pct}%" : $"{got / 1024}KB")}";
                        RunOnUiThread(() => _message!.Text = text);
                    }
                }
                RunOnUiThread(() => _message!.Text = "푸는 중…");
                if (Directory.Exists(part)) Directory.Delete(part, recursive: true);
                System.IO.Compression.ZipFile.ExtractToDirectory(zip, part);
                if (GameFolder.Missing(part) is { } missing) throw new IOException($"{missing} 이(가) 묶음에 없습니다");
                if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
                Directory.Move(part, target);
                File.Delete(zip);
                RunOnUiThread(() =>
                {
                    var s = Settings.Load();
                    s.GameDir = target;
                    s.Save();
                    StartGame(target);
                });
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or InvalidDataException or UnauthorizedAccessException)
            {
                RunOnUiThread(() => _message!.Text = $"원본 자료를 받지 못했습니다({e.Message}).\n인터넷을 확인하고 앱을 다시 켜거나, 폰에 넣어 둔 용의기사2 게임 폴더(FDFIELD.DAT · FIGANI.DAT 가 있는 곳)를 골라 주세요.");
            }
        });
    }

    /// <summary>쓸 수 있는 판들 — 가져온 판들, 옛 game 폴더, USB 로 넣은 폴더.</summary>
    private List<(string Name, string Dir)> Versions()
    {
        var list = new List<(string, string)>();
        if (Directory.Exists(VersionsDir))
            foreach (var d in Directory.GetDirectories(VersionsDir).OrderBy(d => d))
                if (GameFolder.Missing(d) == null) list.Add((System.IO.Path.GetFileName(d), d));
        if (GameFolder.Missing(GameDir) == null) list.Add(("처음 가져온 버전", GameDir));
        if (ExternalGameDir is { } ext && GameFolder.Missing(ext) == null) list.Add(("USB 로 넣은 버전", ext));
        return list;
    }

    /// <summary>앱이 가진 판 폴더인가 — versions 아래 · 옛 game · USB 로 넣은 game. 그 밖(사용자 폴더)은 지우지 않는다.</summary>
    private bool IsAppVersion(string dir)
    {
        string full = System.IO.Path.GetFullPath(dir).TrimEnd('/');
        string versions = System.IO.Path.GetFullPath(VersionsDir).TrimEnd('/') + "/";
        return full.StartsWith(versions, StringComparison.Ordinal) && full.Length > versions.Length
            || full == System.IO.Path.GetFullPath(GameDir).TrimEnd('/')
            || ExternalGameDir is { } ext && full == System.IO.Path.GetFullPath(ext).TrimEnd('/');
    }

    /// <summary>
    /// 판 지우기 — 확인 받고 그 폴더를 통째로 지운다. 세이브(버전마다 따로 둔 기록)는 남긴다.
    /// 다운로드 폴더에 같은 이름의 묶음(.zip)이 있으면 켤 때 다시 묻지 않게 「나중에」 목록에 넣는다(「+ 버전 더하기」에서는 보인다).
    /// </summary>
    private void AskDeleteVersion(string name, string dir, Action done)
    {
        if (!IsAppVersion(dir) || SameVersionDir(dir, Settings.Load().GameDir)) return;
        new AlertDialog.Builder(this)
            .SetTitle("버전 지우기")!
            .SetMessage($"「{name}」 버전을 지울까요?\n\n앱 안에 복사해 둔 게임 파일({SizeText(dir)})을 지웁니다. 이 버전의 세이브 기록은 남습니다.")!
            .SetPositiveButton("지우기", (_, _) => Task.Run(() =>
            {
                string? error = null;
                try { Directory.Delete(dir, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = e.Message; }
                if (error == null && HasFileAccess)
                    try
                    {
                        var zips = DownloadedZips().Where(z => VersionZip.VersionName(z) == name).ToList();
                        if (zips.Count > 0) File.AppendAllLines(SkippedFile, zips);
                    }
                    catch (IOException) { }
                RunOnUiThread(() => Toast.MakeText(this, error == null ? $"「{name}」 버전을 지웠습니다." : $"못 지웠습니다: {error}", ToastLength.Long)?.Show());
                done();
            }))!
            .SetNegativeButton("그만두기", (_, _) => { })!
            .Show();
    }

    private static bool SameVersionDir(string a, string b) =>
        b.Length > 0 && System.IO.Path.GetFullPath(a).TrimEnd('/') == System.IO.Path.GetFullPath(b).TrimEnd('/');

    private static string SizeText(string dir)
    {
        try
        {
            long bytes = new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
            return bytes >= 1 << 20 ? $"약 {bytes / (double)(1 << 20):0.#}MB" : $"약 {Math.Max(1, bytes >> 10)}KB";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "크기 모름"; }
    }

    private void PickNewFolder() => StartActivityForResult(new Intent(Intent.ActionOpenDocumentTree), PickFolder);

    private void HideBars()
    {
        if (Window?.DecorView is { } v)
#pragma warning disable CA1422
            v.SystemUiFlags = SystemUiFlags.Fullscreen | SystemUiFlags.HideNavigation | SystemUiFlags.ImmersiveSticky;
#pragma warning restore CA1422
    }

    private void ShowPicker(string text)
    {
        var layout = new LinearLayout(this) { Orientation = Orientation.Vertical };
        layout.SetPadding(48, 48, 48, 48);
        _message = new TextView(this) { Text = text, TextSize = 18 };
        var button = new Button(this) { Text = "게임 폴더 고르기" };
        button.Click += (_, _) => PickNewFolder();
        layout.AddView(_message);
        layout.AddView(button);
        SetContentView(layout);
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == FileAccessRequest) { if (HasFileAccess) OfferDownloadedZips(auto: false); return; }
        if (requestCode != PickFolder || resultCode != Result.Ok || data?.Data is not { } tree) return;
        ShowPicker("복사하는 중…");
        Task.Run(() =>
        {
            string target = NewVersionDir(tree), result;
            try { result = Import(tree, target); }
            catch (Exception e) { result = $"못 가져왔습니다: {e.Message}"; }
            RunOnUiThread(() =>
            {
                if (GameFolder.Missing(target) == null)
                {
                    var s = Settings.Load();
                    s.GameDir = target;
                    s.Save();
                    StartGame(target);
                }
                else
                {
                    try { Directory.Delete(target, recursive: true); } catch (IOException) { }
                    _message!.Text = result + "\n빠진 파일이 있어 버전으로 쓸 수 없습니다 — 다른 폴더를 골라 주세요.";
                }
            });
        });
    }

    /// <summary>새 판 폴더 이름 — 고른 폴더 이름(겹치면 뒤에 (2) …).</summary>
    private string NewVersionDir(Android.Net.Uri tree)
    {
        string id = DocumentsContract.GetTreeDocumentId(tree) ?? "버전";
        string name = id.Split(':', '/').LastOrDefault(p => p.Length > 0) ?? "버전";
        foreach (char c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        string dir = System.IO.Path.Combine(VersionsDir, name);
        for (int k = 2; Directory.Exists(dir); k++) dir = System.IO.Path.Combine(VersionsDir, $"{name} ({k})");
        return dir;
    }

    /// <summary>고른 폴더(바로 아래 폴더 하나까지)에서 .DAT · .B24 · FD2.EXE 를 target 으로.</summary>
    private string Import(Android.Net.Uri tree, string target)
    {
        Directory.CreateDirectory(target);
        string root = DocumentsContract.GetTreeDocumentId(tree)!;
        int copied = CopyFrom(tree, root, target);
        if (copied == 0 || GameFolder.Missing(target) != null)
            foreach (var (id, _, mime) in Children(tree, root))
                if (mime == DocumentsContract.Document.MimeTypeDir) copied += CopyFrom(tree, id, target);
        return $"{copied}개 파일을 가져왔습니다.";
    }

    private int CopyFrom(Android.Net.Uri tree, string dirId, string target)
    {
        int n = 0;
        foreach (var (id, name, mime) in Children(tree, dirId))
        {
            if (mime == DocumentsContract.Document.MimeTypeDir) continue;
            string ext = System.IO.Path.GetExtension(name).ToUpperInvariant();
            if (ext is not (".DAT" or ".B24") && !name.Equals("FD2.EXE", StringComparison.OrdinalIgnoreCase)) continue;   // 실행 파일은 규칙 표(GameTables)만 읽는다
            var uri = DocumentsContract.BuildDocumentUriUsingTree(tree, id)!;
            using var input = ContentResolver!.OpenInputStream(uri)!;
            using var output = File.Create(System.IO.Path.Combine(target, name.ToUpperInvariant()));
            input.CopyTo(output);
            n++;
        }
        return n;
    }

    private List<(string Id, string Name, string Mime)> Children(Android.Net.Uri tree, string dirId)
    {
        var list = new List<(string, string, string)>();
        var uri = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, dirId)!;
        string[] cols = [DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName, DocumentsContract.Document.ColumnMimeType];
        using var c = ContentResolver!.Query(uri, cols, null, null, null);
        while (c != null && c.MoveToNext()) list.Add((c.GetString(0)!, c.GetString(1)!, c.GetString(2) ?? ""));
        return list;
    }

    private void StartGame(string dir)
    {
        _view = new GameView(this, dir);
        SetContentView(_view);
        _view.RequestFocus();
    }

    public override bool OnKeyDown(Keycode keyCode, KeyEvent? e) => keyCode == Keycode.Back && BackJustDone() || _view?.Key(keyCode, true) == true || base.OnKeyDown(keyCode, e);
    public override bool OnKeyUp(Keycode keyCode, KeyEvent? e) => keyCode == Keycode.Back && BackJustDone() || _view?.Key(keyCode, false) == true || base.OnKeyUp(keyCode, e);

    // ── 폰의 뒤로 가기 = Esc(w-172) ──
    // 안드로이드 16(S25 One UI 8 …)에 새 SDK 로 빌드한 앱은 뒤로 가기가 키(KEYCODE_BACK)로 오지 않고 OnBackInvokedCallback 으로만 온다
    // — 그래서 뒤로 가기가 듣지 않았다(제보: 세로 화면 파티 · 설정 창을 닫을 여백이 없다). 13 부터 콜백을 걸고, 옛 방식 키와 겹치면 한 번만.

    private long _backAt = -10_000;

    /// <summary>방금 콜백으로 뒤로 가기를 했나 — 같은 누르기가 키로도 오면 버린다.</summary>
    private bool BackJustDone() => Environment.TickCount64 - _backAt < 400;

    private void HookBack()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return;   // 그 아래는 키로 온다(OnKeyDown)
        OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(0, new BackToEsc(this));   // 0 = PRIORITY_DEFAULT
    }

    private sealed class BackToEsc(MainActivity a) : Java.Lang.Object, Android.Window.IOnBackInvokedCallback
    {
        public void OnBackInvoked()
        {
            if (a._view == null) { a.MoveTaskToBack(true); return; }   // 게임 전(자료 받기 · 폴더 고르기)은 보통 뒤로 가기처럼
            a._view.Key(Keycode.Back, true);
            a._view.Key(Keycode.Back, false);
            a._backAt = Environment.TickCount64;
        }
    }

    protected override void OnPause()
    {
        base.OnPause();
        _view?.Background(true);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _view?.Background(false);
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus) HideBars();
    }
}

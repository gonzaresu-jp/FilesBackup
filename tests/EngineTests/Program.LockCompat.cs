using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using FilesBackup.Models;
using FilesBackup.Services;

namespace EngineTests;

// #56 更新の途中で、以前の版（3.0.0 以前）と混在したときのロックとパイプ。
// ミューテックスはスレッドに紐づくので、別のプロセスは別のスレッドで代用する。
// 本物のアプリに影響しないよう、名前は毎回違うものを使う
internal static partial class Program
{
    private static readonly TimeSpan TestWait = TimeSpan.FromSeconds(30);

    private static LockNames NewLockNames()
    {
        string id = Guid.NewGuid().ToString("N");
        return new LockNames($@"Global\FilesBackupTestNew_{id}", $"FilesBackupTestOld_{id}");
    }

    /// <summary>3.0.0 の SharedMutex.Open と同じ開き方（既にあっても全権限で開こうとする）</summary>
    private static Mutex OpenAsOldVersion(string name)
    {
        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            MutexRights.Synchronize | MutexRights.Modify, AccessControlType.Allow));
        security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            MutexRights.FullControl, AccessControlType.Allow));
        return MutexAcl.Create(false, name, out _, security);
    }

    /// <summary>別のスレッドで、1つの名前だけを取ったままにする（Dispose で放す）</summary>
    private sealed class Holder : IDisposable
    {
        private readonly ManualResetEventSlim _release = new();
        private readonly Thread _thread;

        public Holder(string name)
        {
            using var held = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                using var m = OpenAsOldVersion(name);
                m.WaitOne();
                held.Set();
                _release.Wait();
                m.ReleaseMutex();
            }) { IsBackground = true };
            _thread.Start();
            if (!held.Wait(TestWait)) throw new TimeoutException(name);
        }

        public void Dispose()
        {
            _release.Set();
            _thread.Join();
        }
    }

    /// <summary>以前の版が、別のスレッドからその名前を取れるか</summary>
    private static bool OldVersionCanTake(string name) => Task.Run(() =>
    {
        using var m = OpenAsOldVersion(name);
        bool got = m.WaitOne(0);
        if (got) m.ReleaseMutex();
        return got;
    }).Result;

    /// <summary>新しい版と同じ開き方で、別のスレッドからその名前を取れるか</summary>
    private static bool CanTake(string name) => Task.Run(() =>
    {
        using var m = SharedMutex.Open(name);
        bool got = m.WaitOne(0);
        if (got) m.ReleaseMutex();
        return got;
    }).Result;

    private static bool MutexExists(string name)
    {
        if (!Mutex.TryOpenExisting(name, out var m)) return false;
        m.Dispose();
        return true;
    }

    private static void LegacyNamesPinned()
    {
        foreach (string name in new[] { "FilesBackupRunLock", "FilesBackupHistoryLock" })
        {
            var names = SharedMutex.NamesFor(name, SharedMutex.ScopedName(name), overridden: false);
            Check(names.Current.StartsWith($@"Global\{name}_") && names.Legacy == name, $"今の名前と以前の版の名前の両方を使う（{name}）");
        }
        // 名前の元（以前の版の名前）を変えると混在時に共有できなくなるので、実際に使う名前で確かめる
        Check(RunLock.Names.Current == SharedMutex.ScopedName("FilesBackupRunLock") &&
              Logger.HistoryLockNames.Current == SharedMutex.ScopedName("FilesBackupHistoryLock"), "ロックの名前の元は以前の版と同じ");
        Check(RunLock.Names.Legacy == null && Logger.HistoryLockNames.Legacy == null,
            "保存先を差し替えているときは、本物のアプリと共有する以前の名前を使わない");
        Check(SharedMutex.NamesFor("Lock", "Lock", overridden: false) == new LockNames("Lock", null, CurrentIsLegacy: true),
            "今の名前が以前の名前と同じなら二重に取らず、以前の版と共有する名前として扱う");

        Check(AppInstance.MutexName == "FilesBackupSingletonMutex", "ウィンドウを1つにするミューテックスの名前は以前の版と同じ");
        Check(AppInstance.PipeNames(3).SequenceEqual(new[] { "FilesBackupPipe_3", "FilesBackupPipe" }),
            "パイプは、セッションごとの名前、以前の版の名前の順に使う");
    }

    private static void SharedLockExcludesOldVersions()
    {
        var names = NewLockNames();
        string old = names.Legacy!;

        using (var held = SharedLock.Acquire(names, TimeSpan.Zero))
        {
            Check(held.Acquired, "両方の名前を取得");
            Exception? error = null;
            bool taken = true;
            try { taken = OldVersionCanTake(old); }
            catch (AggregateException ex) { error = ex.InnerException; }
            Check(error == null, $"以前の版からも（標準権限でも）開いて待てる（{error?.GetType().Name}）");
            Check(!taken, "新しい版が持っている間、以前の版は取れない");
            Check(!CanTake(names.Current), "今の名前だけを使う版（3.0.1）も取れない");
        }
        Check(!MutexExists(names.Current) && !MutexExists(old), "放したあとは、どちらの名前のハンドルも残さない");

        using (new Holder(old))
        {
            using var blocked = SharedLock.Acquire(names, TimeSpan.Zero);
            Check(!blocked.Acquired, "以前の版が持っている間は取れない");
            Check(!MutexExists(names.Current), "取れなかったら、先に取った今の名前も放す");
        }
        using (new Holder(names.Current))
        {
            using var blocked = SharedLock.Acquire(names, TimeSpan.Zero);
            Check(!blocked.Acquired && !MutexExists(old), "今の名前を取れなければ、以前の名前には触れない");
        }

        // 別の権限のプロセスが作っていて開けない（拒否のアクセス許可で再現する）
        var deny = new MutexSecurity();
        deny.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null), MutexRights.FullControl, AccessControlType.Deny));
        using (MutexAcl.Create(false, old, out _, deny))
        {
            using var denied = SharedLock.Acquire(names, TimeSpan.FromSeconds(5));
            Check(!denied.Acquired && !MutexExists(names.Current), "以前の名前を開けなければ、例外にせず取れなかったことにする");
        }

        using var again = SharedLock.Acquire(names, TimeSpan.Zero);
        Check(again.Acquired, "空けば取れる");
        again.Dispose();
        again.Dispose();
        Check(OldVersionCanTake(old), "二重に Dispose しても問題ない");
    }

    /// <summary>今のユーザー自身に全権限があるか（テストが管理者権限で動いていて、管理者として開けるだけの場合と区別する）</summary>
    private static bool UserHasFullControl(string name, SecurityIdentifier? sid = null)
    {
        sid ??= WindowsIdentity.GetCurrent().User!;
        using var m = MutexAcl.OpenExisting(name, MutexRights.ReadPermissions);
        return m.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<MutexAccessRule>()
            .Any(r => r.AccessControlType == AccessControlType.Allow && sid.Equals(r.IdentityReference) && r.MutexRights == MutexRights.FullControl);
    }

    private static void SharedLockWhenOldVersionCreatedFirst()
    {
        // 以前の版が作る → 新しい版が開く → 以前の版が閉じて開き直す（拒否されると、以前の版は履歴をロック無しで書く）
        string name = NewLockNames().Legacy!;
        var old = OpenAsOldVersion(name);
        Check(!UserHasFullControl(name), "（準備）以前の版が作ったものには、ユーザー自身の全権限が無い");
        using (SharedMutex.Open(name, legacy: true))
        {
            old.Dispose();
            Check(UserHasFullControl(name), "新しい版が開いたら、ユーザー自身の全権限を足す");
            Exception? error = null;
            try { OpenAsOldVersion(name).Dispose(); }
            catch (Exception ex) { error = ex; }
            Check(error == null, $"以前の版が全権限で開き直せる（{error?.GetType().Name}）");
        }

        // ロック全体の流れでも同じ。今の名前が以前の名前と同じになった場合も含む
        var pair = NewLockNames();
        foreach (var names in new[] { pair, new LockNames(NewLockNames().Legacy!, null, CurrentIsLegacy: true) })
        {
            string shared = names.Legacy ?? names.Current;
            var holder = new Holder(shared);
            using var acquired = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var waiter = Task.Run(() =>
            {
                using var l = SharedLock.Acquire(names, TestWait);
                acquired.Set();
                release.Wait();
                return l.Acquired;
            });
            bool upgraded = SpinWait.SpinUntil(() => UserHasFullControl(shared), TestWait);
            holder.Dispose();
            acquired.Wait();
            bool? taken = null;
            try { taken = OldVersionCanTake(shared); } catch (AggregateException) { }
            release.Set();
            Check(upgraded && waiter.Result && taken == false,
                $"先に使っていた以前の版が開き直しても、拒否されずに待つ（{(names.Legacy != null ? "両方の名前" : "以前と同じ名前だけ")}）");
        }

        // 別のユーザーに付いている許可は消さない
        var other = new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);
        name = NewLockNames().Legacy!;
        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            MutexRights.Synchronize | MutexRights.Modify, AccessControlType.Allow));
        security.AddAccessRule(new MutexAccessRule(other, MutexRights.FullControl, AccessControlType.Allow));
        using (MutexAcl.Create(false, name, out _, security))
        using (SharedMutex.Open(name, legacy: true))
            Check(UserHasFullControl(name) && UserHasFullControl(name, other), "別のユーザーの許可を残したまま足す");

        // 許可を変えられないもの（昇格した以前の版が作った場合など。所有者の権限を絞って再現する）も、ロックとしては使える
        name = NewLockNames().Legacy!;
        security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            MutexRights.Synchronize | MutexRights.Modify, AccessControlType.Allow));
        security.AddAccessRule(new MutexAccessRule(new SecurityIdentifier("S-1-3-4"), MutexRights.ReadPermissions, AccessControlType.Allow));
        using (MutexAcl.Create(false, name, out _, security))
        using (var l = SharedLock.Acquire(new LockNames(NewLockNames().Current, name), TimeSpan.Zero))
            Check(l.Acquired && !UserHasFullControl(name), "許可を変えられなくても、開ければロックは取れる");
        Check(!MutexExists(name), "そのあとハンドルを残さない");
    }

    private static void SharedLockOrderAndTimeout()
    {
        var names = NewLockNames();
        string old = names.Legacy!;

        // 取得順序：今の名前を待っている間、以前の名前は持たない（以前の版の履歴のロックは 5 秒しか待たない）
        Task<bool> waiter;
        using (new Holder(names.Current))
        {
            waiter = Task.Run(() => { using var l = SharedLock.Acquire(names, TestWait); return l.Acquired; });
            Thread.Sleep(300);
            Check(!waiter.IsCompleted && !MutexExists(old), "今の名前を待っている間は、以前の名前を持たない");
        }
        Check(waiter.Result, "空いたら取れる");

        using (new Holder(old))
        {
            waiter = Task.Run(() => { using var l = SharedLock.Acquire(names, TestWait); return l.Acquired; });
            bool currentTaken = SpinWait.SpinUntil(() => MutexExists(names.Current) && !CanTake(names.Current), TestWait);
            Check(currentTaken && !waiter.IsCompleted, "今の名前を取ってから、以前の名前を待つ");
        }
        Check(waiter.Result, "以前の版が放したら取れる");

        // 待ち時間は、両方を合わせた時間（名前ごとに最初から数え直さない）
        using (new Holder(old))
        {
            var current = new Holder(names.Current);
            var releaser = Task.Run(() => { Thread.Sleep(2000); current.Dispose(); });
            var watch = Stopwatch.StartNew();
            using var late = SharedLock.Acquire(names, TimeSpan.FromSeconds(3));
            watch.Stop();
            releaser.Wait();
            Check(!late.Acquired && watch.Elapsed < TimeSpan.FromSeconds(4.5), $"待ち時間は合わせて数える（{watch.ElapsedMilliseconds} ms）");
        }

        // 以前の版・新しい版が、ロックを持ったまま異常終了した
        foreach (string name in new[] { old, names.Current })
        {
            using var keep = OpenAsOldVersion(name);   // 持ち主が消えてもミューテックスが残るようにする
            var crashed = new Thread(() => keep.WaitOne());
            crashed.Start();
            crashed.Join();
            using (var l = SharedLock.Acquire(names, TimeSpan.Zero))
                Check(l.Acquired, $"持ったまま異常終了していれば取れる（{(name == old ? "以前の名前" : "今の名前")}）");
            Check(CanTake(name), "そのあと正しく放す");
        }
    }

    private static void SharedLockMixedContention()
    {
        var names = NewLockNames();
        // ミューテックスを残しておかないので、以前の版が先に作る場合も新しい版が先に作る場合も通る。
        // 以前の版どうしは、新しい版が開いていない間は互いに開けない（以前の版の制限）ので、以前の版は1つにする。
        // 新しい版が開いてから許可を足すまでのごく短い間は、以前の版が拒否されることがある（ここでは入らずに数えるだけにする。
        // 許可を足すこと自体は SharedLockWhenOldVersionCreatedFirst で確かめる）
        int inside = 0, overlaps = 0, done = 0, denied = 0;
        const int perThread = 100;

        void Critical()
        {
            if (Interlocked.Increment(ref inside) != 1) Interlocked.Increment(ref overlaps);
            Thread.SpinWait(2000);
            Interlocked.Decrement(ref inside);
            Interlocked.Increment(ref done);
        }

        var threads = Enumerable.Range(0, 5).Select(i => new Thread(() =>
        {
            for (int n = 0; n < perThread; n++)
            {
                if (i < 4)
                {
                    using var l = SharedLock.Acquire(names, TestWait);   // 新しい版
                    if (l.Acquired) Critical();
                }
                else
                {
                    try
                    {
                        using var m = OpenAsOldVersion(names.Legacy!);    // 以前の版（以前の名前だけ）
                        if (!m.WaitOne(TestWait)) continue;
                        Critical();
                        m.ReleaseMutex();
                    }
                    catch (UnauthorizedAccessException) { Interlocked.Increment(ref denied); }
                }
            }
        }) { IsBackground = true }).ToList();
        threads.ForEach(t => t.Start());
        bool finished = threads.All(t => t.Join(TimeSpan.FromSeconds(60)));
        Check(finished, "新旧が混在して競合してもデッドロックしない");
        Check(overlaps == 0 && done + denied == threads.Count * perThread && done >= 4 * perThread, $"同時に入らず、新しい版は全員が取れる（重なり {overlaps}、{done} 回、拒否 {denied} 回）");
    }

    private static void RunLockExcludesOldVersions()
    {
        var saved = RunLock.Names;
        try
        {
            RunLock.Names = NewLockNames();
            string old = RunLock.Names.Legacy!;
            using (new Holder(old))
            {
                using var blocked = RunLock.TryAcquire();
                Check(!blocked.Acquired && RunLock.IsBackupRunning(), "以前の版がバックアップ中なら、実行中と判定する");
            }
            Check(!RunLock.IsBackupRunning(), "以前の版が終われば、実行中でない");
            using (var held = RunLock.TryAcquire())
                Check(held.Acquired && !OldVersionCanTake(old), "新しい版がバックアップ中なら、以前の版は実行できない");
            Check(OldVersionCanTake(old), "新しい版が終われば、以前の版も実行できる");
        }
        finally
        {
            RunLock.Names = saved;
        }
    }

    private static void HistoryWaitsForOldVersions()
    {
        var savedHistory = Logger.LoadHistory();
        var savedNames = Logger.HistoryLockNames;
        var savedTimeout = Logger.WriteLockTimeout;
        try
        {
            Logger.SaveHistory(new());
            Logger.HistoryLockNames = NewLockNames();
            string old = Logger.HistoryLockNames.Legacy!;

            Task append;
            using (new Holder(old))
            {
                append = Task.Run(() => Logger.AppendHistory(new BackupResult { Timestamp = DateTime.Now, Trigger = "manual" }));
                Thread.Sleep(300);
                Check(!append.IsCompleted && File.ReadAllText(AppPaths.HistoryPath).Trim() == "[]", "以前の版が履歴を使用中なら、書かずに待つ");
            }
            append.Wait();
            Check(Logger.LoadHistory().Count == 1, "以前の版が放したら書く");

            Logger.WriteLockTimeout = TimeSpan.FromMilliseconds(200);
            using (new Holder(old))
                Logger.AppendHistory(new BackupResult { Timestamp = DateTime.Now, Trigger = "manual" });
            Check(Logger.LoadHistory().Count == 1, "以前の版が放さなければ、履歴を更新しない");
            Check(!MutexExists(Logger.HistoryLockNames.Current) && !MutexExists(old), "履歴のロックを残さない");
        }
        finally
        {
            Logger.WriteLockTimeout = savedTimeout;
            Logger.HistoryLockNames = savedNames;
            Logger.SaveHistory(savedHistory);
        }
    }

    private static void ShowPipeAcrossVersions()
    {
        string[] NewNames()
        {
            string id = "FilesBackupTestPipe_" + Guid.NewGuid().ToString("N");
            return new[] { id + "_1", id };
        }

        // 新しい版が常駐：両方の名前で受け取る
        var names = NewNames();
        using var shown = new SemaphoreSlim(0);
        AppInstance.Listen(names, () => shown.Release());
        Check(AppInstance.TrySendShow(names, 5000) && shown.Wait(5000), "新しい版どうしで呼び出せる");
        for (int i = 0; i < 2; i++)
        {
            // 3.0.0 の2つ目の起動と同じ送り方
            using (var client = new NamedPipeClientStream(".", names[1], PipeDirection.Out))
            {
                client.Connect(5000);
                using var writer = new StreamWriter(client) { AutoFlush = true };
                writer.WriteLine("SHOW");
            }
            Check(shown.Wait(5000), $"以前の版から、起動中の新しい版を呼び出せる（{i + 1} 回目）");
        }
        using (var client = new NamedPipeClientStream(".", names[1], PipeDirection.Out))
        {
            client.Connect(5000);
            client.Write("HIDE\n"u8);
        }
        Check(!shown.Wait(500), "SHOW 以外は無視する。1回の送信で2回表示しない");

        // 以前の版が常駐：以前の名前だけで待ち受けている
        var oldNames = NewNames();
        var received = new BlockingCollection<string>();
        new Thread(() =>
        {
            // 3.0.0 の待ち受けと同じ作り・読み方
            using var server = new NamedPipeServerStream(oldNames[1], PipeDirection.In, 1);
            server.WaitForConnection();
            var buffer = new char[16];
            using var reader = new StreamReader(server);
            int read = reader.Read(buffer, 0, buffer.Length);
            received.Add(new string(buffer, 0, Math.Max(0, read)).Trim());
        }) { IsBackground = true }.Start();
        Check(AppInstance.TrySendShow(oldNames) && received.TryTake(out string? command, 5000) && command == "SHOW",
            "新しい版から、起動中の以前の版を呼び出せる");

        // 以前の名前を別のアプリ（別のユーザーの以前の版など）が使っていても、今の名前は使える
        var busyNames = NewNames();
        using (new NamedPipeServerStream(busyNames[1], PipeDirection.In, 1))
        {
            using var shownBusy = new SemaphoreSlim(0);
            AppInstance.Listen(busyNames, () => shownBusy.Release());
            Check(AppInstance.TrySendShow(busyNames, 5000) && shownBusy.Wait(5000), "以前の名前で待ち受けられなくても、今の名前で呼び出せる");
        }

        Check(!AppInstance.TrySendShow(NewNames(), 200), "どちらの名前でも待ち受けていなければ失敗を返す");
    }
}

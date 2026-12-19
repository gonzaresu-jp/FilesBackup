using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;

namespace FilesBackup.Services
{
    /// <summary>
    /// 待機中のメモリを減らす。トレイ常駐中はほとんど何もしないので、
    /// 画面を閉じたときやバックアップの後に、使わなくなったメモリを OS に返す。
    /// </summary>
    public static class MemoryTrimmer
    {
        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);

        private static int _running;

        /// <param name="workingSet">true なら、物理メモリ上の作業領域も手放す（再び使うときはディスクから読み戻す）</param>
        public static void Trim(bool workingSet = true)
        {
            // UI（STA）スレッドではファイナライザーの完了を待たない（COM・WinRT のオブジェクトの解放で
            // UI スレッドへの呼び出しを待つことがあり、画面が固まるのを避ける）。スレッドプールで行う
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                _ = Task.Run(() => TrimCore(workingSet));
                return;
            }
            TrimCore(workingSet);
        }

        private static void TrimCore(bool workingSet)
        {
            // 重ねて実行しない
            if (Interlocked.Exchange(ref _running, 1) == 1) return;
            try
            {
                GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();

                if (workingSet)
                {
                    using var self = Process.GetCurrentProcess();
                    SetProcessWorkingSetSize(self.Handle, (IntPtr)(-1), (IntPtr)(-1));
                }
            }
            catch { }
            finally
            {
                Volatile.Write(ref _running, 0);
            }
        }
    }
}

using System.Net;
using System.Net.Sockets;
using System.Text;
using IdmClone.Core.Manager;
using IdmClone.Core.Models;
using IdmClone.Core.Persistence;

namespace IdmClone.Core.Tests;

public class QueueSchedulerTests
{
    [Fact]
    public void Evaluator_OneTimeDate_AndRepeatDays_WorkCorrectly()
    {
        var oneTime = new DownloadQueue
        {
            StartAtEnabled = true,
            StartTime = "02:30",
            StartOnceOnDate = true,
            StartDate = "2026-12-15"
        };

        Assert.False(QueueScheduleEvaluator.ShouldTriggerStart(oneTime, new DateTime(2026, 12, 14, 2, 30, 0)));
        Assert.False(QueueScheduleEvaluator.ShouldTriggerStart(oneTime, new DateTime(2026, 12, 15, 2, 31, 0)));
        Assert.True(QueueScheduleEvaluator.ShouldTriggerStart(oneTime, new DateTime(2026, 12, 15, 2, 30, 12)));

        // Dedupe same minute
        oneTime.LastTriggeredStartMinute = new DateTime(2026, 12, 15, 2, 30, 0);
        Assert.False(QueueScheduleEvaluator.ShouldTriggerStart(oneTime, new DateTime(2026, 12, 15, 2, 30, 45)));

        // Periodic weekday
        var weekday = new DownloadQueue
        {
            StartAtEnabled = true,
            StartTime = "23:15",
            StartOnceOnDate = false,
            RepeatDaysOfWeek = new List<int> { (int)DayOfWeek.Monday, (int)DayOfWeek.Friday }
        };

        // 2026-12-14 is Monday
        Assert.True(QueueScheduleEvaluator.ShouldTriggerStart(weekday, new DateTime(2026, 12, 14, 23, 15, 0)));
        // 2026-12-15 is Tuesday
        Assert.False(QueueScheduleEvaluator.ShouldTriggerStart(weekday, new DateTime(2026, 12, 15, 23, 15, 0)));
    }

    [Fact]
    public void Evaluator_StopTime_WorksAndDeduplicates()
    {
        var q = new DownloadQueue { StopAtEnabled = true, StopTime = "06:00" };
        Assert.False(QueueScheduleEvaluator.ShouldTriggerStop(q, new DateTime(2026, 12, 12, 5, 59, 0)));
        Assert.True(QueueScheduleEvaluator.ShouldTriggerStop(q, new DateTime(2026, 12, 12, 6, 0, 5)));
        q.LastTriggeredStopMinute = new DateTime(2026, 12, 12, 6, 0, 0);
        Assert.False(QueueScheduleEvaluator.ShouldTriggerStop(q, new DateTime(2026, 12, 12, 6, 0, 45)));
    }

    [Fact]
    public async Task QueueCrud_Ordering_AndSqlitePersistence_Work()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "IdmCloneTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string dbPath = Path.Combine(tempRoot, "test.db");

        try
        {
            using (var repo = new SqliteDownloadRepository(dbPath))
            using (var mgr = new DownloadManager(repo, tempRootDirectory: Path.Combine(tempRoot, "tmp")))
            {
                var night = mgr.CreateQueue("NightBatch");
                night.MaxConcurrentDownloads = 2;
                night.StartAtEnabled = true;
                night.StartTime = "01:30";
                night.CompletionAction = CompletionPowerAction.Sleep;
                mgr.SaveQueue(night);

                var a = await mgr.AddDownloadAsync("http://127.0.0.1/a.bin", "a.bin", tempRoot, startImmediately: false, queueName: "NightBatch");
                var b = await mgr.AddDownloadAsync("http://127.0.0.1/b.bin", "b.bin", tempRoot, startImmediately: false, queueName: "NightBatch");

                mgr.MoveItemInQueue("NightBatch", b.Id, -1);
                var ordered = mgr.GetQueueItems("NightBatch");
                Assert.Equal(new[] { b.Id, a.Id }, ordered.Select(x => x.Id).ToArray());
            }

            // Reopen from disk and verify persisted queue & order
            using (var repo2 = new SqliteDownloadRepository(dbPath))
            using (var mgr2 = new DownloadManager(repo2, tempRootDirectory: Path.Combine(tempRoot, "tmp")))
            {
                var loaded = mgr2.GetQueue("NightBatch");
                Assert.NotNull(loaded);
                Assert.True(loaded!.StartAtEnabled);
                Assert.Equal("01:30", loaded.StartTime);
                Assert.Equal(CompletionPowerAction.Sleep, loaded.CompletionAction);
                Assert.Equal(2, loaded.MaxConcurrentDownloads);

                var ordered2 = mgr2.GetQueueItems("NightBatch");
                Assert.Equal(2, ordered2.Count);
                Assert.Equal("b.bin", ordered2[0].FileName);
                Assert.Equal("a.bin", ordered2[1].FileName);

                Assert.True(mgr2.DeleteQueue("NightBatch"));
                Assert.Null(mgr2.GetQueue("NightBatch"));
                Assert.Equal(2, mgr2.GetQueueItems(DownloadQueue.MainQueueName).Count);
            }
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task ScheduledQueue_TriggersAndDownloadsQueuedItems_AndFiresCompletionAction()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "IdmCloneTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string dbPath = Path.Combine(tempRoot, "sched.db");

        byte[] payload = Encoding.UTF8.GetBytes("IDM_SCHEDULED_QUEUE_PAYLOAD_" + new string('X', 2048));
        int port = GetFreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        var serverCts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.Token.IsCancellationRequested)
            {
                HttpListenerContext? ctx = null;
                try
                {
                    ctx = await listener.GetContextAsync();
                    ctx.Response.ContentLength64 = payload.Length;
                    ctx.Response.StatusCode = 200;
                    if (!string.Equals(ctx.Request.HttpMethod, "HEAD", StringComparison.OrdinalIgnoreCase))
                    {
                        await ctx.Response.OutputStream.WriteAsync(payload);
                    }
                    ctx.Response.Close();
                }
                catch (HttpListenerException) when (serverCts.Token.IsCancellationRequested) { break; }
                catch (ObjectDisposedException) { break; }
                catch { try { ctx?.Response.Abort(); } catch { } }
            }
        });

        try
        {
            using var repo = new SqliteDownloadRepository(dbPath);
            using var mgr = new DownloadManager(repo, tempRootDirectory: Path.Combine(tempRoot, "tmp"));

            var schedDone = new TaskCompletionSource<(DownloadQueue Q, CompletionPowerAction Action, bool Force)>();
            mgr.QueueCompletedWithAction += (q, act, force) => schedDone.TrySetResult((q, act, force));

            var q = mgr.CreateQueue("Morning");
            q.StartAtEnabled = true;
            q.StartTime = "09:45";
            q.StartOnceOnDate = true;
            q.StartDate = "2026-12-12";
            q.CompletionAction = CompletionPowerAction.Hibernate;
            mgr.SaveQueue(q);

            var dl = await mgr.AddDownloadAsync($"http://127.0.0.1:{port}/item.dat", "item.dat", tempRoot,
                startImmediately: false, queueName: "Morning");

            mgr.EvaluateSchedules(new DateTime(2026, 12, 12, 9, 45, 10));

            var completed = await schedDone.Task.WaitAsync(TimeSpan.FromSeconds(8));
            Assert.Equal("Morning", completed.Q.Name);
            Assert.Equal(CompletionPowerAction.Hibernate, completed.Action);
            Assert.Equal(DownloadStatus.Completed, mgr.GetDownload(dl.Id)!.Status);
            Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(tempRoot, "item.dat")));
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
            await serverTask;
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    private static int GetFreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }
}
// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend.Interface;
using Moba.Backend.Service;
using Moba.Common.IO;
using Moba.Domain;
using Moba.Sound;
using Moq;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

[TestFixture]
[Category("Unit")]
internal static class ProductionWorkflowEffectAdapterTests
{
    [Test]
    public static async Task ExecuteAsync_GuardsNullAndCancellation()
    {
        var adapter = CreateAdapter(out _, out _);
        var context = CreateContext(out _, out _);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync().ConfigureAwait(false);

        await Assert.ThrowsAsync<ArgumentNullException>(() => adapter.ExecuteAsync(null!, context, CancellationToken.None)).ConfigureAwait(false);
        await Assert.ThrowsAsync<ArgumentNullException>(() => adapter.ExecuteAsync(new WorkflowDisplayEffectRequest(Guid.NewGuid(), "D", Guid.NewGuid(), false), null!, CancellationToken.None)).ConfigureAwait(false);
        await Assert.ThrowsAsync<OperationCanceledException>(() => adapter.ExecuteAsync(new WorkflowDisplayEffectRequest(Guid.NewGuid(), "D", Guid.NewGuid(), false), context, cts.Token)).ConfigureAwait(false);
    }

    [Test]
    public static async Task ExecuteAsync_DispatchesCommandSignalDisplayAndUnsupportedRequests()
    {
        var adapter = CreateAdapter(out _, out _);
        var context = CreateContext(out var z21, out _);
        byte[] payload = [0x01, 0x02, 0x03];

        await adapter.ExecuteAsync(new WorkflowCommandEffectRequest(Guid.NewGuid(), "Cmd", payload), context, CancellationToken.None).ConfigureAwait(false);
        await adapter.ExecuteAsync(
            new WorkflowSignalEffectRequest(Guid.NewGuid(), "Sig", SignalAspect.Ks1, new ResolvedMultiplexerCommand(12, 1, true, 0, true)),
            context,
            CancellationToken.None).ConfigureAwait(false);
        await adapter.ExecuteAsync(new WorkflowDisplayEffectRequest(Guid.NewGuid(), "Disp", Guid.NewGuid(), true), context, CancellationToken.None).ConfigureAwait(false);

        z21.Verify(z => z.SendCommandAsync(It.Is<byte[]>(b => b.SequenceEqual(payload)), CancellationToken.None), Times.Once);
        z21.Verify(z => z.SetTurnoutAsync(12, 1, true, false, CancellationToken.None), Times.Once);
        await Assert.ThrowsAsync<NotSupportedException>(() => adapter.ExecuteAsync(new UnknownEffectRequest(Guid.NewGuid(), "Unknown"), context, CancellationToken.None)).ConfigureAwait(false);
    }

    [Test]
    public static async Task ExecuteAsync_AudioAndAnnouncement_HandleValidAndMissingDependencies()
    {
        var adapter = CreateAdapter(out var announcements, out var fileSystem);
        var contextWithoutSound = new ActionExecutionContext
        {
            Z21 = new Mock<IZ21>().Object,
            SoundPlayer = null,
        };
        var context = CreateContext(out _, out var soundPlayer);

        await Assert.ThrowsAsync<ArgumentException>(() => adapter.ExecuteAsync(
            new WorkflowAudioEffectRequest(Guid.NewGuid(), "Audio", "a.wav"),
            contextWithoutSound,
            CancellationToken.None)).ConfigureAwait(false);

        fileSystem.Setup(fs => fs.FileExists("missing.wav")).Returns(false);
        var missingAudioEx = await Assert.ThrowsAsync<FileNotFoundException>(() => adapter.ExecuteAsync(
            new WorkflowAudioEffectRequest(Guid.NewGuid(), "Audio", "missing.wav"),
            context,
            CancellationToken.None)).ConfigureAwait(false);
        Assert.That(missingAudioEx!.FileName, Is.EqualTo("missing.wav"));

        fileSystem.Setup(fs => fs.FileExists("exists.wav")).Returns(true);
        await adapter.ExecuteAsync(new WorkflowAudioEffectRequest(Guid.NewGuid(), "Audio", "exists.wav"), context, CancellationToken.None).ConfigureAwait(false);
        soundPlayer.Verify(sp => sp.PlayAsync("exists.wav", CancellationToken.None), Times.Once);

        await adapter.ExecuteAsync(
            new WorkflowAnnouncementEffectRequest(Guid.NewGuid(), "Ann", "Hi {StationName}") { Station = null },
            context,
            CancellationToken.None).ConfigureAwait(false);
        announcements.VerifyNoOtherCalls();

        var station = new Station { Name = "Berlin" };
        await adapter.ExecuteAsync(
            new WorkflowAnnouncementEffectRequest(Guid.NewGuid(), "Ann", "Hi {StationName}")
            {
                Station = station,
                StationIndex = 2,
                RenderedText = "Hi Berlin"
            },
            context,
            CancellationToken.None).ConfigureAwait(false);
        announcements.Verify(a => a.GenerateAndSpeakAnnouncementAsync("Hi {StationName}", station, 2, CancellationToken.None, "Ann"), Times.Once);
    }

    [Test]
    [Category("Integration")]
    public static async Task ExecuteAsync_Script_HandlesMissingFileSuccessAndFailureExitCode()
    {
        var adapter = CreateAdapter(out _, out var fileSystem);
        var context = CreateContext(out _, out _);
        using var scriptTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        fileSystem.Setup(fs => fs.FileExists("missing.ps1")).Returns(false);
        await Assert.ThrowsAsync<FileNotFoundException>(() => adapter.ExecuteAsync(
            new WorkflowScriptEffectRequest(Guid.NewGuid(), "Script", "missing.ps1", null),
            context,
            scriptTimeout.Token)).ConfigureAwait(false);

        var tempDir = Path.Combine(Path.GetTempPath(), $"mobaflow-ps-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var markerPath = Path.Combine(tempDir, "marker.txt");
            var okScript = Path.Combine(tempDir, "ok.ps1");
            await File.WriteAllTextAsync(okScript, "param([string]$v = '')\nSet-Content -LiteralPath (Join-Path $PSScriptRoot 'marker.txt') -Value $v\nWrite-Output \"ok:$v\"").ConfigureAwait(false);
            fileSystem.Setup(fs => fs.FileExists(okScript)).Returns(true);

            await adapter.ExecuteAsync(
                new WorkflowScriptEffectRequest(Guid.NewGuid(), "OkScript", okScript, "-v 42"),
                context,
                scriptTimeout.Token).ConfigureAwait(false);

            var markerValue = (await File.ReadAllTextAsync(markerPath).ConfigureAwait(false)).Trim();
            Assert.That(markerValue, Is.EqualTo("42"));

            var failScript = Path.Combine(tempDir, "fail.ps1");
            await File.WriteAllTextAsync(failScript, "[Console]::Error.WriteLine('bad'); exit 3").ConfigureAwait(false);
            fileSystem.Setup(fs => fs.FileExists(failScript)).Returns(true);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => adapter.ExecuteAsync(
                new WorkflowScriptEffectRequest(Guid.NewGuid(), "FailScript", failScript, null),
                context,
                scriptTimeout.Token)).ConfigureAwait(false);
            Assert.That(ex!.Message, Does.Contain("exit code 3"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    [Category("Integration")]
    public static async Task ExecuteAsync_Script_CancellationTerminatesRunningProcess()
    {
        var adapter = CreateAdapter(out _, out var fileSystem);
        var context = CreateContext(out _, out _);
        var tempDir = Path.Combine(Path.GetTempPath(), $"mobaflow-ps-cancel-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        using var runningCts = new CancellationTokenSource();
        Process? childProcess = null;
        var hasRetainedHandle = false;
        Task? execution = null;
        var startedPath = Path.Combine(tempDir, "started.txt");
        try
        {
            var finishedPath = Path.Combine(tempDir, "finished.txt");
            var slowScript = Path.Combine(tempDir, "slow.ps1");
            await File.WriteAllTextAsync(
                slowScript,
                "$tmp = Join-Path $PSScriptRoot 'started.tmp'\n" +
                "$dst = Join-Path $PSScriptRoot 'started.txt'\n" +
                "[IO.File]::WriteAllText($tmp, [string]$PID)\n" +
                "Move-Item -LiteralPath $tmp -Destination $dst -Force\n" +
                "Start-Sleep -Seconds 30\n" +
                "[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'finished.txt'), '1')").ConfigureAwait(false);
            fileSystem.Setup(fs => fs.FileExists(slowScript)).Returns(true);

            execution = adapter.ExecuteAsync(
                new WorkflowScriptEffectRequest(Guid.NewGuid(), "SlowScript", slowScript, null),
                context,
                runningCts.Token);

            var startupDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (!File.Exists(startedPath) && DateTime.UtcNow < startupDeadline && !execution.IsCompleted)
            {
                await Task.Delay(25).ConfigureAwait(false);
            }

            Assert.That(File.Exists(startedPath), Is.True, "Script did not reach startup marker before timeout.");

            var pidText = (await File.ReadAllTextAsync(startedPath).ConfigureAwait(false)).Trim();
            var childPid = int.Parse(pidText, CultureInfo.InvariantCulture);
            childProcess = Process.GetProcessById(childPid);
            if (OperatingSystem.IsWindows())
            {
                _ = childProcess.SafeHandle;
                hasRetainedHandle = true;
            }

            Assert.That(childProcess.HasExited, Is.False, "PowerShell child process exited unexpectedly before cancellation.");

            await runningCts.CancelAsync().ConfigureAwait(false);
            await Assert.CatchAsync<OperationCanceledException>(() => execution.WaitAsync(TimeSpan.FromSeconds(10))).ConfigureAwait(false);

            var childExited = true;
            using var exitTimeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await childProcess.WaitForExitAsync(exitTimeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                childExited = false;
            }

            using (Assert.EnterMultipleScope())
            {
                Assert.That(childExited, Is.True, "Cancelled PowerShell child process did not exit within 5 seconds.");
                Assert.That(File.Exists(finishedPath), Is.False);
            }
        }
        finally
        {
            try
            {
                await runningCts.CancelAsync().ConfigureAwait(false);
                if (execution is not null)
                {
                    try
                    {
                        await execution.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Expected on cancellation cleanup.
                    }
                    catch (TimeoutException)
                    {
                        // Child cleanup below handles any lingering process.
                    }
                }
            }
            finally
            {
                try
                {
                    if (childProcess is not null)
                    {
                        try
                        {
                            if (hasRetainedHandle && !childProcess.HasExited)
                            {
                                childProcess.Kill(entireProcessTree: true);
                                using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                                await childProcess.WaitForExitAsync(cleanupCts.Token).ConfigureAwait(false);
                            }
                        }
                        catch (InvalidOperationException)
                        {
                            // Child exited concurrently.
                        }
                        catch (Win32Exception)
                        {
                            // Process handle denied or terminating concurrently.
                        }
                        catch (OperationCanceledException)
                        {
                            // Cleanup timeout expired; proceed with handle disposal.
                        }
                        finally
                        {
                            childProcess.Dispose();
                        }
                    }
                }
                finally
                {
                    if (Directory.Exists(tempDir))
                    {
                        Directory.Delete(tempDir, recursive: true);
                    }
                }
            }
        }
    }

    private static ProductionWorkflowEffectAdapter CreateAdapter(
        out Mock<IAnnouncementService> announcements,
        out Mock<IFileSystem> fileSystem)
    {
        announcements = new Mock<IAnnouncementService>();
        fileSystem = new Mock<IFileSystem>();
        return new ProductionWorkflowEffectAdapter(
            announcements.Object,
            fileSystem.Object,
            NullLogger<ProductionWorkflowEffectAdapter>.Instance);
    }

    private static ActionExecutionContext CreateContext(out Mock<IZ21> z21, out Mock<ISoundPlayer> soundPlayer)
    {
        z21 = new Mock<IZ21>();
        soundPlayer = new Mock<ISoundPlayer>();
        return new ActionExecutionContext
        {
            Z21 = z21.Object,
            SoundPlayer = soundPlayer.Object,
        };
    }

    private sealed record UnknownEffectRequest(Guid ActionId, string ActionName)
        : WorkflowEffectRequest(ActionId, ActionName);
}

// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Simulation;
using Moba.Test.Helpers;

using Moq;

using System.Diagnostics;
using System.Text.Json;

/// <summary>
/// The opt-in log file of the simulated Z21 (#476 S4c): one new file per run in a fixed folder, in capture order, and
/// any failure ends the log without disturbing the simulator.
/// </summary>
[TestFixture]
internal static partial class SimulatedZ21LogFileTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly DateTimeOffset Start = new(2026, 12, 16, 15, 10, 0, 123, TimeSpan.Zero);
    private static readonly byte[] Handshake = [0x04, 0x00, 0x85, 0x00];
    private static readonly byte[] GetSerialNumber = [0x04, 0x00, 0x10, 0x00];
    private static readonly byte[] Malformed = [0x07, 0x00, 0x40, 0x00, 0x21, 0x81, 0xA1];
    private static readonly Z21TransportPolicy WithLog = new(Z21TransportMode.SimulatorOnly) { WritesSimulatorLog = true };
    private static readonly string[] SwitchWithoutSimulator = ["--z21-simulator-log"];
    private static readonly string[] SwitchWithSimulator = ["--z21-simulator", "--Z21-Simulator-LOG"];
    private static readonly string[] SwitchWithSimulatorOnly = ["--z21-simulator-only", "--z21-simulator-log"];
    private static readonly string[] SwitchWithAValue = ["--z21-simulator", "--z21-simulator-log=true"];

    private static string _root = string.Empty;
    private static SimulatedZ21LogFileStatus _status = new(WithLog);

    [SetUp]
    public static void CreateRoot()
    {
        _root = Directory.CreateTempSubdirectory("moba-sim-log-").FullName;
        _status = new SimulatedZ21LogFileStatus(WithLog);
    }

    [TearDown]
    public static void DeleteRoot()
    {
        // A link is removed itself, never what it points to.
        foreach (var folder in (string[])[Path.Combine(_root, "MOBAflow", "simulator"), Path.Combine(_root, "MOBAflow")])
        {
            if (new DirectoryInfo(folder).LinkTarget is not null)
            {
                Directory.Delete(folder);
            }
        }

        Directory.Delete(_root, recursive: true);
    }

    private static IEnumerable<TestCaseData> Switches()
    {
        yield return new TestCaseData(SwitchWithoutSimulator, false).SetArgDisplayNames("without simulator");
        yield return new TestCaseData(SwitchWithSimulator, true).SetArgDisplayNames("with simulator, other case");
        yield return new TestCaseData(SwitchWithSimulatorOnly, true).SetArgDisplayNames("simulator only");
        yield return new TestCaseData(SwitchWithAValue, false).SetArgDisplayNames("with a value");
    }

    [TestCaseSource(nameof(Switches))]
    public static void TheSwitch_CountsOnlyExactly_AndOnlyWithASimulator(string[] arguments, bool expected) =>
        Assert.That(
            Z21TransportPolicy.FromStartup(settingEnabled: false, arguments).WritesSimulatorLog, Is.EqualTo(expected));

    [Test]
    public static async Task WithoutTheSwitch_ThereIsNoSink_AndNoFile()
    {
        var log = new SimulatedZ21LogFile(
            new SimulatedZ21LogFileStatus(new Z21TransportPolicy(Z21TransportMode.SimulatorEnabled)),
            TimeProvider.System,
            NullLogger<SimulatedZ21LogFile>.Instance,
            _root,
            CreateFile);
        await using var lifetime = log.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(log.CreateSink(), Is.Null);
            Assert.That(Files(), Is.Empty);
        }
    }

    [Test]
    public static async Task WithoutACommand_NoFileIsCreated()
    {
        var log = CreateLog();
        log.CreateSink();

        await log.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Files(), Is.Empty);
            Assert.That(_status.EndReason, Is.Null);
        }
    }

    [Test]
    public static async Task EveryCommand_IsOneLineWithItsRawBytes_AlsoARefusedAndAnEmptyOne()
    {
        var log = CreateLog();
        using (var transport = await ConnectAsync(log).ConfigureAwait(false))
        {
            await transport.SendAsync(Handshake).ConfigureAwait(false);
            await transport.SendAsync(Malformed).ConfigureAwait(false);
            await transport.SendAsync([]).ConfigureAwait(false);
        }

        await log.DisposeAsync().ConfigureAwait(false);

        var lines = ReadLines();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Path.GetFileName(_status.FilePath), Does.Match(@"^z21-simulator-\d{8}-\d{6}-123-\d+\.jsonl$"));
            Assert.That(lines.Select(line => Text(line, "hex")), Is.EqualTo(
                (string[])["04 00 85 00", "07 00 40 00 21 81 A1", string.Empty]));
            Assert.That(lines.Select(line => Text(line, "outcome")), Is.EqualTo((string[])["Accepted", "Rejected", "Rejected"]));
            Assert.That(lines.Select(Sequence), Is.EqualTo((long[])[1, 2, 3]));
            Assert.That(lines[0].GetProperty("receivedAt").GetDateTimeOffset(), Is.EqualTo(Start));
            Assert.That(Text(lines[1], "description"), Is.Not.Empty);
        }
    }

    [Test]
    public static async Task AReconnect_KeepsTheSimulatorNumber_AndASecondSimulatorHasItsOwn()
    {
        var log = CreateLog();
        using (var first = await ConnectAsync(log).ConfigureAwait(false))
        using (var second = await ConnectAsync(log).ConfigureAwait(false))
        {
            await first.SendAsync(Handshake).ConfigureAwait(false);
            await first.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
            await first.SendAsync(Handshake).ConfigureAwait(false);
            await second.SendAsync(Handshake).ConfigureAwait(false);
        }

        await log.DisposeAsync().ConfigureAwait(false);

        Assert.That(
            ReadLines().Select(line => (line.GetProperty("simulator").GetInt32(), Sequence(line))),
            Is.EqualTo(((int, long)[])[(1, 1L), (1, 2L), (2, 1L)]));
    }

    [Test]
    public static async Task ConcurrentSends_AreWrittenInCaptureOrder()
    {
        var log = CreateLog();
        using (var transport = await ConnectAsync(log).ConfigureAwait(false))
        {
            await Parallel.ForAsync(0, 200, async (_, _) =>
                await transport.SendAsync(GetSerialNumber).ConfigureAwait(false)).ConfigureAwait(false);
        }

        await log.DisposeAsync().ConfigureAwait(false);

        Assert.That(ReadLines().Select(Sequence), Is.EqualTo(Enumerable.Range(1, 200).Select(value => (long)value)));
    }

    [Test]
    public static async Task TheFile_CanBeReadWhileTheLogIsStillOpen()
    {
        var log = CreateLog();
        await using var lifetime = log.ConfigureAwait(false);
        using var transport = await ConnectAsync(log).ConfigureAwait(false);

        await transport.SendAsync(Handshake).ConfigureAwait(false);

        await WaitUntilAsync(() => _status.FilePath is not null && ReadText(_status.FilePath).EndsWith('\n')).ConfigureAwait(false);
        Assert.That(_status.EndReason, Is.Null);
    }

    [TestCase("MOBAflow")]
    [TestCase("simulator")]
    public static async Task ALinkedFolder_EndsTheLog_AndNothingIsWrittenBehindIt(string linked)
    {
        var target = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        var link = linked == "MOBAflow" ? Path.Combine(_root, linked) : Path.Combine(_root, "MOBAflow", linked);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        CreateLink(link, target);

        await SendAndDisposeAsync(CreateLog()).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(_status.EndReason, Does.Contain("is a link"));
            Assert.That(_status.FilePath, Is.Null);
            Assert.That(Directory.EnumerateFileSystemEntries(target), Is.Empty);
        }
    }

    [Test]
    public static async Task AFolderReplacedByALinkWhileTheFileIsCreated_GetsNoLine()
    {
        var target = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        var folder = Path.Combine(_root, "MOBAflow", "simulator");
        var log = CreateLog(path =>
        {
            Directory.Delete(folder);
            CreateLink(folder, target);
            return CreateFile(path);
        });

        await SendAndDisposeAsync(log).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(_status.EndReason, Does.Contain("is a link"));
            Assert.That(Directory.EnumerateFiles(target).Select(file => new FileInfo(file).Length), Is.All.Zero);
        }
    }

    [Test]
    public static async Task AFolderLinkedOnlyWhileTheFileIsCreated_GetsNoLine()
    {
        var target = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        var folder = Path.Combine(_root, "MOBAflow", "simulator");
        var log = CreateLog(path =>
        {
            Directory.Delete(folder);
            CreateLink(folder, target);
            var stream = CreateFile(path);
            Directory.Delete(folder);
            return stream;
        });

        await SendAndDisposeAsync(log).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(_status.EndReason, Does.Contain("is missing"));
            Assert.That(Directory.EnumerateFiles(target).Select(file => new FileInfo(file).Length), Is.All.Zero);
        }
    }

    [TestCase("")]
    [TestCase("  ")]
    public static async Task AnUnknownRootFolder_EndsTheLog(string root)
    {
        var log = CreateLog(root: root);

        await SendAndDisposeAsync(log).ConfigureAwait(false);

        Assert.That(_status.EndReason, Does.Contain("unknown"));
    }

    [Test]
    public static async Task AnExistingFile_IsNeverOverwritten()
    {
        string? existing = null;
        var log = CreateLog(path =>
        {
            File.WriteAllText(path, "kept");
            existing = path;
            return CreateFile(path);
        });

        await SendAndDisposeAsync(log).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(_status.EndReason, Is.Not.Null);
            Assert.That(await File.ReadAllTextAsync(existing!).ConfigureAwait(false), Is.EqualTo("kept"));
        }
    }

    [Test]
    public static async Task AWriteError_EndsTheLog_AndTheSimulatorKeepsWorking()
    {
        var log = CreateLog(_ => new FaultyStream());
        using var transport = await ConnectAsync(log).ConfigureAwait(false);

        await transport.SendAsync(Handshake).ConfigureAwait(false);
        await WaitUntilAsync(() => _status.EndReason is not null).ConfigureAwait(false);
        await transport.SendAsync(GetSerialNumber).ConfigureAwait(false);
        await log.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(_status.EndReason, Is.EqualTo("Disk full."));
            Assert.That(transport.GetLog(), Has.Count.EqualTo(2));
        }
    }

    [Test]
    public static async Task AFullQueue_EndsTheLog_AndDisposalStopsWaitingForAHangingWriter()
    {
        using var stream = new HangingStream();
        var clock = new ManualTimeProvider(Start);
        var log = CreateLog(_ => stream, clock: clock);
        using var transport = await ConnectAsync(log).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        await stream.WriteStarted.WaitAsync(Timeout).ConfigureAwait(false);
        for (var index = 0; index <= SimulatedZ21LogFile.QueueCapacity; index++)
        {
            await transport.SendAsync(GetSerialNumber).ConfigureAwait(false);
        }

        var reason = _status.EndReason;
        var disposal = log.DisposeAsync().AsTask();
        var waitedForTheWriter = !disposal.IsCompleted;
        clock.Advance(SimulatedZ21LogFile.DisposeTimeout);
        await disposal.WaitAsync(Timeout).ConfigureAwait(false);
        var closedTooEarly = stream.Closed.IsCompleted;
        stream.Release();
        await stream.Closed.WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reason, Does.Contain("faster"));
            Assert.That(waitedForTheWriter, Is.True);
            Assert.That(closedTooEarly, Is.False, "Only the writer closes the file, after its current write.");
            Assert.That(stream.WriteCount, Is.EqualTo(1), "The queued rest is dropped after the deadline.");
            Assert.That(transport.GetLog(), Has.Count.EqualTo(SimulatedZ21LogFile.QueueCapacity + 2));
        }
    }

    [Test]
    public static async Task AFullQueue_IsReportedWhileTheWriterHangs_AndOutsideTheSend_AndTheRestIsStillWritten()
    {
        using var stream = new HangingStream();
        var logger = new Mock<ILogger<SimulatedZ21LogFile>>();
        logger.Setup(value => value.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var reported = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sendingThread = 0;
        _status.Changed += (_, _) =>
        {
            if (_status.EndReason is not null)
            {
                reported.TrySetResult(Volatile.Read(ref sendingThread) == Environment.CurrentManagedThreadId);
            }
        };
        var log = CreateLog(_ => stream, logger: logger.Object);
        using var transport = await ConnectAsync(log).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        await stream.WriteStarted.WaitAsync(Timeout).ConfigureAwait(false);
        for (var index = 0; index <= SimulatedZ21LogFile.QueueCapacity; index++)
        {
            Volatile.Write(ref sendingThread, Environment.CurrentManagedThreadId);
            var sent = transport.SendAsync(GetSerialNumber);
            Volatile.Write(ref sendingThread, 0);
            await sent.ConfigureAwait(false);
        }

        var reportedInsideTheSend = await reported.Task.WaitAsync(Timeout).ConfigureAwait(false);
        var writesWhenReported = stream.WriteCount;
        stream.Release();
        await log.DisposeAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(reportedInsideTheSend, Is.False, "No callback may run inside the simulator's serialized section.");
            Assert.That(writesWhenReported, Is.EqualTo(1), "The writer still hangs when the end is reported.");
            Assert.That(LogCount(logger), Is.EqualTo(1));
            Assert.That(stream.WriteCount, Is.EqualTo(SimulatedZ21LogFile.QueueCapacity + 1));
        }
    }

    [Test]
    public static async Task TheDisposal_WaitsForTheReportOfAFullQueue()
    {
        using var stream = new HangingStream();
        using var reporting = new SemaphoreSlim(0);
        using var mayReport = new ManualResetEventSlim();
        _status.Changed += (_, _) =>
        {
            if (_status.EndReason is not null)
            {
                reporting.Release();
                mayReport.Wait(Timeout);
            }
        };
        var log = CreateLog(_ => stream);
        using var transport = await ConnectAsync(log).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        await stream.WriteStarted.WaitAsync(Timeout).ConfigureAwait(false);
        for (var index = 0; index <= SimulatedZ21LogFile.QueueCapacity; index++)
        {
            await transport.SendAsync(GetSerialNumber).ConfigureAwait(false);
        }

        var isReporting = await reporting.WaitAsync(Timeout).ConfigureAwait(false);
        stream.Release();
        await stream.Closed.WaitAsync(Timeout).ConfigureAwait(false);
        var disposal = log.DisposeAsync().AsTask();
        var first = await Task.WhenAny(disposal, Task.Delay(200)).ConfigureAwait(false);
        mayReport.Set();
        await disposal.WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(isReporting, Is.True);
            Assert.That(first, Is.Not.SameAs(disposal), "The app must not exit before the lost commands are reported.");
        }
    }

    [Test]
    public static async Task ACommandAfterTheDisposal_IsIgnored()
    {
        var log = CreateLog();
        using var transport = await ConnectAsync(log).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        await log.DisposeAsync().ConfigureAwait(false);

        await transport.SendAsync(GetSerialNumber).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ReadLines(), Has.Count.EqualTo(1));
            Assert.That(_status.EndReason, Is.Null);
        }
    }

    [Test]
    public static async Task AFailingSink_CostsTheAppNoReply_AndIsDropped()
    {
        var sink = new FailingSink();
        using var transport = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System, captureSink: sink);
        using var replies = new SemaphoreSlim(0);
        transport.Received += (_, _) => replies.Release();
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);

        await transport.SendAsync(GetSerialNumber).ConfigureAwait(false);
        var firstReply = await replies.WaitAsync(Timeout).ConfigureAwait(false);
        await transport.SendAsync(GetSerialNumber).ConfigureAwait(false);
        var secondReply = await replies.WaitAsync(Timeout).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(firstReply, Is.True);
            Assert.That(secondReply, Is.True);
            Assert.That(sink.Calls, Is.EqualTo(1));
        }
    }

    private static int LogCount(Mock<ILogger<SimulatedZ21LogFile>> logger) =>
        logger.Invocations.Count(invocation => invocation.Method.Name == nameof(ILogger.Log));

    private static FileStream CreateFile(string path) => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);

    private static void CreateLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }

        // A junction needs no administrator rights, unlike a symbolic link.
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", (string[])["/c", "mklink", "/J", link, target])
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true
        })!;
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.Zero, "The junction for the test could not be created.");
    }

    private static string ReadText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string? Text(JsonElement line, string name) => line.GetProperty(name).GetString();

    private static long Sequence(JsonElement line) => line.GetProperty("sequence").GetInt64();

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.That(clock.Elapsed, Is.LessThan(Timeout), "The log file did not get there in time.");
            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    private static async Task<SimulatedZ21Transport> ConnectAsync(SimulatedZ21LogFile log)
    {
        var transport = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance,
            new SimulatedZ21Device(),
            new ManualTimeProvider(Start),
            captureSink: log.CreateSink());
        await transport.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        return transport;
    }

    private static async Task SendAndDisposeAsync(SimulatedZ21LogFile log)
    {
        using var transport = await ConnectAsync(log).ConfigureAwait(false);
        await transport.SendAsync(Handshake).ConfigureAwait(false);
        await log.DisposeAsync().ConfigureAwait(false);
    }

    private static SimulatedZ21LogFile CreateLog(
        Func<string, Stream>? createFile = null,
        string? root = null,
        TimeProvider? clock = null,
        ILogger<SimulatedZ21LogFile>? logger = null) =>
        new(
            _status,
            clock ?? new ManualTimeProvider(Start),
            logger ?? NullLogger<SimulatedZ21LogFile>.Instance,
            root ?? _root,
            createFile ?? CreateFile);

    private static string[] Files() => Directory.GetFiles(_root, "*", SearchOption.AllDirectories);

    private static List<JsonElement> ReadLines() =>
        [.. File.ReadAllLines(Files().Single()).Select(line => JsonDocument.Parse(line).RootElement)];

    private sealed class FailingSink : ISimulatedZ21CaptureSink
    {
        public int Calls { get; private set; }

        public void Capture(SimulatedZ21WireFrame frame, SimulatedZ21LogEntry entry)
        {
            Calls++;
            throw new InvalidOperationException("Broken sink.");
        }
    }

    private sealed partial class FaultyStream : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            ValueTask.FromException(new IOException("Disk full."));
    }

    private sealed partial class HangingStream : MemoryStream
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task WriteStarted => _started.Task;

        public Task Closed => _closed.Task;

        public int WriteCount { get; private set; }

        public void Release() => _released.TrySetResult();

        public override async ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteCount++;
            _started.TrySetResult();
            await _released.Task.ConfigureAwait(false);
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync().ConfigureAwait(false);
            _closed.TrySetResult();
        }
    }
}

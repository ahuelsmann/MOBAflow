// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using Microsoft.Extensions.Logging;

using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Channels;

/// <summary>
/// Writes what the app sent to the simulated Z21 into one new JSONL file per run, for scripts and agents (#476). It
/// exists only with <see cref="Z21TransportPolicy.SimulatorLogSwitch"/> and never disturbs the simulator: captures are
/// only queued, one background writer owns the file, and any failure ends the log for this run with a visible reason.
/// </summary>
public sealed class SimulatedZ21LogFile : IAsyncDisposable
{
    /// <summary>The number of captures that may wait for the writer before the log ends.</summary>
    internal const int QueueCapacity = 1_000;

    /// <summary>How long the disposal waits for the writer.</summary>
    internal static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(2);

    private static readonly Action<ILogger, string, Exception?> LogEnded = LoggerMessage.Define<string>(
        LogLevel.Warning, new EventId(1, nameof(LogEnded)), "The log file of the simulated Z21 ended: {Reason}");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly ILogger<SimulatedZ21LogFile> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly SimulatedZ21LogFileStatus _status;
    private readonly string _rootFolder;
    private readonly Func<string, Stream> _createFile;
    private readonly Channel<Line> _queue = Channel.CreateBounded<Line>(
        new BoundedChannelOptions(QueueCapacity) { SingleReader = true });
    private readonly Task _writer;
    private volatile Task _overflowReport = Task.CompletedTask;
    private int _simulatorCount;
    private volatile bool _isAbandoned;

    /// <summary>Initializes a new instance of the <see cref="SimulatedZ21LogFile"/> class.</summary>
    /// <param name="status">Says whether this run writes a log file and tells the UI how it goes.</param>
    /// <param name="timeProvider">The clock of the file name and of the disposal deadline.</param>
    /// <param name="logger">Logs why the log ended early.</param>
    public SimulatedZ21LogFile(
        SimulatedZ21LogFileStatus status, TimeProvider timeProvider, ILogger<SimulatedZ21LogFile> logger)
        : this(
            status,
            timeProvider,
            logger,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            CreateFile)
    {
    }

    /// <summary>Initializes a new instance with another root folder and file factory; for tests.</summary>
    internal SimulatedZ21LogFile(
        SimulatedZ21LogFileStatus status,
        TimeProvider timeProvider,
        ILogger<SimulatedZ21LogFile> logger,
        string rootFolder,
        Func<string, Stream> createFile)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _status = status;
        _timeProvider = timeProvider;
        _logger = logger;
        _rootFolder = rootFolder;
        _createFile = createFile;
        _writer = status.IsEnabled ? Task.Run(WriteAsync) : Task.CompletedTask;
    }

    /// <summary>
    /// Returns the sink of one simulated Z21, or null when this run writes no log file. Every simulated Z21 counts its
    /// own sequence, so each sink has its own number in the file.
    /// </summary>
    public ISimulatedZ21CaptureSink? CreateSink() =>
        _status.IsEnabled ? new Sink(this, Interlocked.Increment(ref _simulatorCount)) : null;

    /// <summary>
    /// Writes the queued rest. After <see cref="DisposeTimeout"/> the rest is dropped; the writer still closes the file
    /// once its current write ends.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        try
        {
            await Task.WhenAll(_writer, _overflowReport).WaitAsync(DisposeTimeout, _timeProvider).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            _isAbandoned = true;
            End("the file could not be completed in time and may be incomplete", ex);
        }
    }

    private static FileStream CreateFile(string path) =>
        new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);

    private void Enqueue(Line line)
    {
        // Only the first refused entry ends the log; after that, and after the disposal, entries are ignored.
        // The end is reported on another thread: this runs inside the simulator's section, and the writer may hang.
        const string reason = "commands arrived faster than the file could be written";
        if (!_queue.Writer.TryWrite(line) && _queue.Writer.TryComplete())
        {
            _status.SetEndReason(reason);
            _overflowReport = Task.Run(() => End(reason, null));
        }
    }

    private async Task WriteAsync()
    {
        try
        {
            if (!await _queue.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                return;
            }

            var stream = Open();
            await using var lifetime = stream.ConfigureAwait(false);
            do
            {
                while (!_isAbandoned && _queue.Reader.TryRead(out var line))
                {
                    await stream.WriteAsync(Serialize(line)).ConfigureAwait(false);
                }

                await stream.FlushAsync().ConfigureAwait(false);
            }
            while (!_isAbandoned && await _queue.Reader.WaitToReadAsync().ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _queue.Writer.TryComplete();
            End(ex.Message, ex);
        }
    }

    /// <summary>Creates the file in the fixed folder; a link on the way there is refused.</summary>
    private Stream Open()
    {
        if (string.IsNullOrWhiteSpace(_rootFolder))
        {
            throw new IOException("The folder for local application data is unknown.");
        }

        var applicationFolder = Path.Combine(_rootFolder, "MOBAflow");
        var folder = Path.Combine(applicationFolder, "simulator");
        ThrowIfLink(applicationFolder);
        ThrowIfLink(folder);
        Directory.CreateDirectory(folder);
        ThrowIfNotPlainFolder(applicationFolder);
        ThrowIfNotPlainFolder(folder);

        var time = _timeProvider.GetLocalNow().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var path = Path.Combine(
            folder, string.Create(CultureInfo.InvariantCulture, $"z21-simulator-{time}-{Environment.ProcessId}.jsonl"));
        var stream = _createFile(path);
        try
        {
            // Nothing is written if a folder was replaced by a link or removed meanwhile.
            ThrowIfNotPlainFolder(applicationFolder);
            ThrowIfNotPlainFolder(folder);
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        _status.SetFilePath(path);
        return stream;
    }

    private static void ThrowIfNotPlainFolder(string folder)
    {
        ThrowIfLink(folder);
        if (!Directory.Exists(folder))
        {
            throw new IOException($"The folder '{folder}' is missing.");
        }
    }

    private static void ThrowIfLink(string folder)
    {
        var info = new DirectoryInfo(folder);
        if (info.LinkTarget is not null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)))
        {
            throw new IOException($"The folder '{folder}' is a link.");
        }
    }

    private static byte[] Serialize(Line line)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                line.Simulator,
                line.Frame.Sequence,
                line.Frame.ReceivedAt,
                Hex = BitConverter.ToString(line.Frame.Data.ToArray()).Replace('-', ' '),
                Outcome = line.Entry.Outcome.ToString(),
                line.Entry.Description
            },
            JsonOptions);
        return [.. json, (byte)'\n'];
    }

    /// <summary>Keeps the first reason for the UI, logs this one and tells the UI.</summary>
    private void End(string reason, Exception? exception)
    {
        _status.SetEndReason(reason);
        LogEnded(_logger, reason, exception);
        _status.RaiseChanged();
    }

    private sealed record Line(int Simulator, SimulatedZ21WireFrame Frame, SimulatedZ21LogEntry Entry);

    private sealed class Sink(SimulatedZ21LogFile file, int simulator) : ISimulatedZ21CaptureSink
    {
        public void Capture(SimulatedZ21WireFrame frame, SimulatedZ21LogEntry entry) =>
            file.Enqueue(new Line(simulator, frame, entry));
    }
}

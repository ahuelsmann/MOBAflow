// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

using Timer = System.Timers.Timer;

namespace Moba.MOBAflow.Service;

using Common.Extension;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

using Speech.Base;

/// <summary>
/// Centralized health check service that monitors the selected speech service and provides
/// periodic status updates for UI display.
/// </summary>
public partial class HealthCheckService : IDisposable
{
    private readonly SpeechHealthCheck _speechHealthCheck;
    private readonly ILogger<HealthCheckService> _logger;
    private readonly IConfiguration _configuration;
    private Timer? _healthCheckTimer;
    private bool _disposed;

    public HealthCheckService(
        SpeechHealthCheck speechHealthCheck,
        ILogger<HealthCheckService> logger,
        IConfiguration configuration)
    {
        _speechHealthCheck = speechHealthCheck;
        _logger = logger;
        _configuration = configuration;

        // Initialize status
        SpeechServiceStatus = "⏳ Initializing...";
    }

    /// <summary>
    /// Current status of the speech service.
    /// Can be bound to UI elements to display health status.
    /// </summary>
    public string SpeechServiceStatus { get; private set; }

    /// <summary>
    /// Indicates whether the speech service is healthy.
    /// </summary>
    public bool IsSpeechServiceHealthy { get; private set; }

    /// <summary>
    /// Event raised when a health check of the current provider completes.
    /// </summary>
    public event EventHandler<HealthStatusChangedEventArgs>? HealthStatusChanged;

    /// <summary>
    /// Starts periodic health checks based on configuration.
    /// 
    /// NOTE: Initial health check is executed asynchronously without await.
    /// This is intentional - we don't want to block service initialization.
    /// If the check fails, it's logged but doesn't prevent app startup.
    /// </summary>
    public void StartPeriodicChecks()
    {
        // Perform initial check immediately (even if periodic checks are disabled).
        // Fire-and-forget: we don't want to block service initialization.
        // Periodic checks (if enabled) will retry soon anyway.
        PerformHealthCheckAsync()
            .SafeFireAndForget(ex => _logger.LogError(ex, "Initial health check failed"));

        var enabled = _configuration.GetValue("HealthCheck:Enabled", true);
        if (!enabled)
        {
            Console.WriteLine("ℹ️ Periodic health checks disabled in configuration");
            _logger.LogInformation("Periodic health checks disabled in configuration (initial check performed)");
            return;
        }

        var intervalSeconds = _configuration.GetValue("HealthCheck:IntervalSeconds", 60);
        Console.WriteLine($"🔄 Starting periodic health checks every {intervalSeconds} seconds");
        _logger.LogInformation("Starting periodic health checks every {Interval} seconds", intervalSeconds);

        _healthCheckTimer = new Timer(intervalSeconds * 1000);
        _healthCheckTimer.Elapsed += (_, _) =>
            PerformHealthCheckAsync().SafeFireAndForget(ex => _logger.LogError(ex, "Periodic health check failed"));
        _healthCheckTimer.AutoReset = true;
        _healthCheckTimer.Start();
    }

    // A skipped announcement means nothing was spoken; a fallback still speaks, so only the status text changes.
    private static (string Status, bool IsHealthy) DescribeSpeechHealth(SpeechHealthStatus health) =>
        (health.IsAvailable, health.RecentIssue) switch
        {
            (_, SpeechDiagnosticKind.AnnouncementSkipped) => ("⚠️ Announcement skipped", false),
            (true, SpeechDiagnosticKind.FallbackUsed) => ("⚠️ Ready (fallback used)", true),
            (false, SpeechDiagnosticKind.FallbackUsed) => ("⚠️ Unavailable (fallback active)", true),
            (true, _) => ("✅ Ready", true),
            _ => ("⚠️ Unavailable", false)
        };

    /// <summary>
    /// Performs a health check of all monitored services.
    /// </summary>
    public async Task PerformHealthCheckAsync()
    {
        Console.WriteLine("🔍 Performing health check...");
        _logger.LogDebug("Performing health check...");
        var providerId = _speechHealthCheck.ProviderId;
        try
        {
            var health = await _speechHealthCheck.CheckAsync();
            // Ignore a completed check for a provider that is no longer selected.
            if (providerId != _speechHealthCheck.ProviderId) return;
            var previousStatus = SpeechServiceStatus;
            var previousHealthy = IsSpeechServiceHealthy;
            (SpeechServiceStatus, IsSpeechServiceHealthy) = DescribeSpeechHealth(health);
            Console.WriteLine($"Speech provider: {SpeechServiceStatus}");
            if (SpeechServiceStatus != previousStatus || IsSpeechServiceHealthy != previousHealthy)
            {
                Console.WriteLine($"📊 Health status changed: {SpeechServiceStatus}");
                _logger.LogInformation("Health status changed: {Status}", SpeechServiceStatus);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"❌ Speech health check failed with exception: {ex.Message}");
            _logger.LogError(ex, "Speech health check failed with exception");
            if (providerId != _speechHealthCheck.ProviderId) return;
            SpeechServiceStatus = "❌ Check Failed";
            IsSpeechServiceHealthy = false;
        }

        // Publish every completed check, even when the value repeats: a provider switch resets the UI to pending.
        OnHealthStatusChanged(new HealthStatusChangedEventArgs
        {
            ServiceName = "Speech",
            IsHealthy = IsSpeechServiceHealthy,
            StatusMessage = SpeechServiceStatus
        });
    }

    /// <summary>
    /// Stops periodic health checks.
    /// </summary>
    public void StopPeriodicChecks()
    {
        _healthCheckTimer?.Stop();
        Console.WriteLine("⏸️ Periodic health checks stopped");
        _logger.LogInformation("Periodic health checks stopped");
    }

    protected virtual void OnHealthStatusChanged(HealthStatusChangedEventArgs e)
    {
        HealthStatusChanged?.Invoke(this, e);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (_disposed) return;

        if (disposing)
        {
            // Dispose managed resources
            StopPeriodicChecks();
            _healthCheckTimer?.Dispose();
        }

        _disposed = true;
    }
}

/// <summary>
/// Event args for health status changes.
/// </summary>
public class HealthStatusChangedEventArgs : EventArgs
{
    public string ServiceName { get; set; } = string.Empty;
    public bool IsHealthy { get; set; }
    public string StatusMessage { get; set; } = string.Empty;
}

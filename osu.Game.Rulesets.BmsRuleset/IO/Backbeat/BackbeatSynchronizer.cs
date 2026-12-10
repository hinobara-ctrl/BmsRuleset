using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Localisation;
using osu.Framework.Platform;
using osu.Framework.Screens;
using osu.Framework.Threading;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Overlays;
using osu.Game.Overlays.Notifications;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.IO.Import;
using osu.Game.Rulesets.BmsRuleset.Localisation;
using osu.Game.Screens;
using osu.Game.Screens.Menu;
using osu.Game.Screens.Select;

namespace osu.Game.Rulesets.BmsRuleset.IO.Backbeat;

internal sealed partial class BackbeatSynchronizer(
    OsuGame game, BmsFileImporter importer, string cachePath, BmsRulesetConfigManager config,
    INotificationOverlay? notifications) : Component
{
    private const double poll_interval = 10_000;
    private static readonly double[] retry_delays = [60_000, 120_000, 240_000];
    private static readonly ConditionalWeakTable<OsuGame, BackbeatSynchronizer> instances = new();
    private readonly IBindable<bool> integrationEnabled = config.GetBindable<bool>(BmsRulesetSetting.BackbeatEnabled);
    private readonly IBindable<string> storeDirectory = config.GetBindable<string>(BmsRulesetSetting.BackbeatDirectory);
    private ScheduledDelegate? polling;
    private ScheduledDelegate? completion;
    private Task<SyncResult?>? active;
    private CancellationTokenSource? cancellation;
    private OsuScreenStack? screens;
    private FileSystemWatcher? databaseWatcher;
    private long replacementGeneration;
    private long attemptedGeneration;
    private long processedGeneration;
    private BackbeatStoreReader.StoreRevision? observed;
    private double? retryAt;
    private int retryCount;
    private bool requested;
    private bool manualAttempt;
    private string? lastError;
    private volatile bool stopped;

    public Bindable<LocalisableString> Status { get; } = new(BmsStrings.BackbeatDisabled);

    internal static BackbeatSynchronizer GetOrCreate(OsuGame game, GameHost host, RealmAccess realm, Storage storage,
                                                   BmsRulesetConfigManager config, INotificationOverlay? notifications,
                                                   BeatmapManager? beatmaps)
    {
        lock (instances)
        {
            if (instances.TryGetValue(game, out var existing))
                return existing;

            var component = new BackbeatSynchronizer(game, new BmsFileImporter(realm, storage, notifications, beatmaps),
                storage.GetFullPath(BackbeatCache.DIRECTORY_NAME), config, notifications);
            instances.Add(game, component);

            // The settings panel loads its contents on first open. The game owns the worker for the entire session.
            host.UpdateThread.Scheduler.Add(() => game.Add(component));
            return component;
        }
    }

    protected override void LoadComplete()
    {
        base.LoadComplete();
        if (stopped)
            return;

        screens = game.ScreenStack;
        screens.ScreenPushed += screenChanged;
        screens.ScreenExited += screenChanged;
        integrationEnabled.BindValueChanged(_ => configurationChanged());
        storeDirectory.BindValueChanged(_ => configurationChanged());
        configurationChanged();
    }

    public void RequestSync()
    {
        if (!integrationEnabled.Value || stopped)
            return;

        requested = true;
        retryCount = 0;
        Status.Value = IsSafeScreen(screens?.CurrentScreen) ? BmsStrings.BackbeatChecking : BmsStrings.BackbeatWaiting;
        Scheduler.AddOnce(poll);
    }

    internal static bool IsSafeScreen(IScreen? screen) => screen is MainMenu or ISongSelect;

    private void screenChanged(IScreen? previous, IScreen? next)
    {
        if (!integrationEnabled.Value)
            return;

        if (!IsSafeScreen(next))
            cancellation?.Cancel();
        else if (!IsSafeScreen(previous))
            Scheduler.AddOnce(poll);
    }

    private void configurationChanged()
    {
        cancellation?.Cancel();
        databaseWatcher?.Dispose();
        databaseWatcher = null;
        observed = null;
        retryAt = null;
        retryCount = 0;
        lastError = null;
        requested = false;
        manualAttempt = false;
        Status.Value = integrationEnabled.Value ? BmsStrings.BackbeatWaiting : BmsStrings.BackbeatDisabled;
        if (!integrationEnabled.Value)
        {
            polling?.Cancel();
            polling = null;
            return;
        }

        polling ??= Scheduler.AddDelayed(poll, poll_interval, repeat: true);
        Scheduler.AddOnce(poll);
    }

    private void watchForReplacement(string path)
    {
        if (databaseWatcher != null || !Path.IsPathFullyQualified(path) || !Directory.Exists(path))
            return;

        try
        {
            databaseWatcher = new FileSystemWatcher(path, "backbeat.db") { NotifyFilter = NotifyFilters.FileName };
            databaseWatcher.Created += (_, _) => Interlocked.Increment(ref replacementGeneration);
            databaseWatcher.Deleted += (_, _) => Interlocked.Increment(ref replacementGeneration);
            databaseWatcher.Renamed += (_, _) => Interlocked.Increment(ref replacementGeneration);
            databaseWatcher.Error += (_, _) => Interlocked.Increment(ref replacementGeneration);
            databaseWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // The revision and database creation time still work on volumes without change notifications.
            databaseWatcher?.Dispose();
            databaseWatcher = null;
        }
    }

    private void poll()
    {
        if (stopped || !integrationEnabled.Value || active != null || !IsSafeScreen(screens?.CurrentScreen))
            return;

        var path = storeDirectory.Value;
        watchForReplacement(path);
        var previous = observed;
        attemptedGeneration = Interlocked.Read(ref replacementGeneration);
        manualAttempt = requested;
        var force = manualAttempt || attemptedGeneration != processedGeneration || retryAt is { } retry && Time.Current >= retry;
        requested = false;
        cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        active = Task.Run(() => Reconcile(path, cachePath, importer, previous, force, token), token);
        completion = Scheduler.AddDelayed(checkCompletion, 250, repeat: true);
    }

    private void checkCompletion()
    {
        if (active is not { IsCompleted: true } finished)
            return;

        completion?.Cancel();
        completion = null;
        var cancelled = cancellation!.IsCancellationRequested;
        cancellation.Dispose();
        cancellation = null;
        active = null;

        try
        {
            var result = finished.GetAwaiter().GetResult();
            if (cancelled || stopped || result == null)
                return;

            if (observed != result.Revision || processedGeneration != attemptedGeneration)
                retryCount = 0;

            observed = result.Revision;
            processedGeneration = attemptedGeneration;
            retryAt = null;
            if (result.Retry && retryCount < retry_delays.Length)
                retryAt = Time.Current + retry_delays[retryCount++];

            lastError = null;
            var summary = BmsStrings.BackbeatFinished(result.Imported, result.Skipped);
            Status.Value = result.CopyLimited ? BmsStrings.BackbeatCopyLimited(summary, BackbeatCache.COPY_LIMIT_MIB)
                : retryAt != null ? BmsStrings.BackbeatRetry(summary)
                : result.Retry ? BmsStrings.BackbeatRetryPaused(summary) : summary;
            if (result.Imported > 0)
                notifications?.Post(new SimpleNotification { Text = summary });
        }
        catch (OperationCanceledException) when (cancelled)
        {
        }
        catch (Exception ex)
        {
            if (cancelled || stopped)
                return;

            // Keep pending work across a transient SQLite failure during a forced reconciliation.
            if (manualAttempt || retryAt != null)
                retryAt = Time.Current + poll_interval;
            Status.Value = ex switch
            {
                FileNotFoundException or ArgumentException => BmsStrings.BackbeatStoreMissing,
                SqliteException { SqliteErrorCode: 5 or 6 } => BmsStrings.BackbeatStoreBusy,
                _ => BmsStrings.BackbeatStoreError,
            };

            if (lastError != ex.Message)
                BmsLogger.Error(ex, "Backbeat synchronisation failed");
            lastError = ex.Message;
        }
        finally
        {
            requested |= cancelled && manualAttempt;
            manualAttempt = false;
            if (!stopped && (cancelled || requested))
                Scheduler.AddOnce(poll);
        }
    }

    protected override void Dispose(bool isDisposing)
    {
        stopped = true;
        polling?.Cancel();
        completion?.Cancel();
        databaseWatcher?.Dispose();
        if (screens != null)
        {
            screens.ScreenPushed -= screenChanged;
            screens.ScreenExited -= screenChanged;
        }

        if (cancellation is { } source && active is { } task)
        {
            source.Cancel();
            _ = task.ContinueWith(finished =>
            {
                _ = finished.Exception;
                source.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        integrationEnabled.UnbindAll();
        storeDirectory.UnbindAll();
        base.Dispose(isDisposing);
    }

    internal static async Task<SyncResult?> Reconcile(string path, string cachePath, BmsFileImporter importer,
                                                     BackbeatStoreReader.StoreRevision? previous, bool force, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new FileNotFoundException("Select a directory containing backbeat.db.");

        var store = new BackbeatStoreReader(path);
        var revision = store.ReadRevision();
        if (revision == previous && !force)
            return null;

        if (previous == null && Directory.Exists(Path.Combine(cachePath, BackbeatCache.STAGING_DIRECTORY)))
        {
            using var recovery = new BackbeatCache(cachePath, store.Root);
        }

        var bundles = store.ReadReadyBundles(cancellationToken);
        if (bundles.Count == 0)
            return new SyncResult(revision, 0, 0, false, false, default);

        var (knownSha, knownMd5) = importer.GetImportedChartHashes();
        var charts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var skipped = 0;
        var retry = false;
        var copyLimited = false;
        BackbeatCache.CacheUsage usage = default;
        BackbeatCache? cache = null;
        try
        {
            foreach (var group in bundles.GroupBy(bundle => bundle.AssetSet))
            {
                string? files = null;
                var failedGroup = false;
                foreach (var bundle in group)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (knownSha.Contains(bundle.Sha256))
                        continue;
                    if (failedGroup)
                    {
                        skipped++;
                        continue;
                    }

                    var preparingGroup = false;
                    try
                    {
                        BackbeatCache.ValidateChartName(bundle.Filename);
                        var chart = store.ReadChart(bundle, cancellationToken);
                        if (knownMd5.ContainsKey(chart.Md5) || charts.ContainsKey(chart.Md5))
                            continue;

                        cache ??= new BackbeatCache(cachePath, store.Root);
                        if (files == null)
                        {
                            preparingGroup = true;
                            files = cache.PrepareGroup(store, group.Key, cancellationToken);
                            preparingGroup = false;
                        }
                        charts.Add(chart.Md5, cache.PublishChart(files, bundle, chart, cancellationToken));
                        knownSha.Add(bundle.Sha256);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
                    {
                        skipped++;
                        // A bad filename or chart must leave other charts in the group eligible.
                        failedGroup = preparingGroup;
                        copyLimited |= ex is BackbeatCache.CopyLimitException;
                        retry |= ex is not (InvalidDataException or BackbeatCache.CopyLimitException);
                        BmsLogger.Log($"Backbeat skipped bundle {bundle.Id}: {ex.Message}");
                    }
                }
            }

            usage = cache?.Usage ?? default;
        }
        finally
        {
            cache?.Dispose();
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (charts.Count == 0)
            return new SyncResult(revision, 0, skipped, retry, copyLimited, usage);

        var rejected = await importer.ImportBackbeat(charts, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var published = importer.GetImportedChartHashes().Md5Sources;
        var missing = charts.Count(chart => !published.ContainsKey(chart.Key) && !rejected.Contains(chart.Value));
        var invalid = charts.Count(chart => !published.ContainsKey(chart.Key) && rejected.Contains(chart.Value));
        var imported = charts.Count(chart => published.TryGetValue(chart.Key, out var source) && source == Path.GetDirectoryName(chart.Value));
        return new SyncResult(revision, imported, skipped + missing + invalid, retry || missing != 0, copyLimited, usage);
    }

    internal sealed record SyncResult(BackbeatStoreReader.StoreRevision Revision, int Imported, int Skipped, bool Retry,
                                      bool CopyLimited, BackbeatCache.CacheUsage CacheUsage);
}

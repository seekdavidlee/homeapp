using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

namespace HomeApp;

internal sealed record BackupSettings(string ProtectedUrl, TimeOnly? DailyAt, int? RetentionDays = null, string? Prefix = null)
{
    internal const int DefaultRetentionDays = 60;
    internal int EffectiveRetentionDays => RetentionDays ?? DefaultRetentionDays;
    internal string Folder => BlobDestination.Prefix(Prefix);

    internal void ValidateRetention()
    {
        if (RetentionDays is < 1 or > 90)
            throw new InvalidDataException("Backup retention must be between 1 and 90 days.");
    }

    internal bool Due(DateTimeOffset local) => DailyAt is { } time
        ? local.Hour == time.Hour && local.Minute == time.Minute
        : local.Minute == 0;
}

internal sealed record DatabaseBackup(string Name, DateTimeOffset Uploaded, long Size, ETag Tag, BackupSettings Settings);

internal sealed class DatabaseBackups(DeviceStore store, string root, IDataProtector protector,
    ILogger<DatabaseBackups> logger, BlobClientOptions? options = null) : BackgroundService
{
    private const long MaxBytes = 64 * 1024 * 1024;
    private static readonly Regex BackupName = new(
        @"^[0-9]{4}/[0-9]{2}/[0-9]{2}/devices-[0-9]{6}-[a-f0-9]{32}\.db\.protected\z");
    private readonly string settingsFile = Path.Combine(root, "database-backup.json");
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly IDataProtector credentials = protector.CreateProtector("Container");
    private volatile BackupSettings? settings;
    private volatile string? status;

    internal BackupSettings? Settings => settings;
    internal string? Status => status;

    /// <inheritdoc/>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        if (File.Exists(settingsFile))
        {
            try
            {
                settings = JsonSerializer.Deserialize<BackupSettings>(await File.ReadAllTextAsync(settingsFile, cancellationToken))
                    ?? throw new JsonException();
                Container(settings);
            }
            catch (Exception ex) when (IsExpected(ex) || ex is JsonException)
            {
                settings = null;
                status = "Cannot load backup settings. Check storage and keys or enter a new SAS URL.";
                logger.LogError("{Status} ({Reason})", status, ex.GetType().Name);
            }
        }
        await base.StartAsync(cancellationToken);
    }

    internal async Task SaveAsync(string url, TimeOnly? dailyAt, int? retentionDays = null, string? prefix = null)
    {
        await gate.WaitAsync();
        try
        {
            var secret = string.IsNullOrWhiteSpace(url) ? settings?.ProtectedUrl : credentials.Protect(url.Trim());
            if (string.IsNullOrEmpty(secret)) throw new InvalidDataException("Enter a container SAS URL.");
            var next = new BackupSettings(secret, dailyAt, retentionDays, BlobDestination.Prefix(prefix));
            Container(next);
            await File.WriteAllTextAsync(settingsFile + ".tmp", JsonSerializer.Serialize(next));
            File.Move(settingsFile + ".tmp", settingsFile, overwrite: true);
            settings = next;
            status = "Backup schedule saved.";
        }
        finally { gate.Release(); }
    }

    private BlobContainerClient Container(BackupSettings current)
    {
        current.ValidateRetention();
        _ = current.Folder;
        if (string.IsNullOrEmpty(current.ProtectedUrl)) throw new InvalidDataException("Enter a container SAS URL.");
        var uri = BlobDestination.ContainerSas(credentials.Unprotect(current.ProtectedUrl));
        return new BlobContainerClient(new Uri(uri.GetLeftPart(UriPartial.Path)),
            new AzureSasCredential(uri.Query[1..]), options ?? new BlobClientOptions());
    }

    internal async Task<List<DatabaseBackup>> ListAsync(CancellationToken token)
    {
        var current = settings ?? throw new InvalidDataException("Set up a backup container first.");
        List<DatabaseBackup> results = [];
        var folder = current.Folder;
        await foreach (var item in Container(current).GetBlobsAsync(BlobTraits.None, BlobStates.None, folder, token))
        {
            if (IsBackup(item.Name, folder) &&
                item.Properties is { LastModified: { } uploaded, ContentLength: { } size, ETag: { } tag })
                results.Add(new(item.Name, uploaded.ToLocalTime(), size, tag, current));
        }
        return [.. results.OrderByDescending(item => item.Uploaded)];
    }

    internal async Task PruneAsync(DateTimeOffset now, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (settings is not { } current) return;
            var container = Container(current);
            var cutoff = now.ToUniversalTime().AddDays(-current.EffectiveRetentionDays);
            // Folder dates reflect the upload server's local time, not UTC.
            var lastFolderDate = DateOnly.FromDateTime(cutoff.UtcDateTime.AddHours(14));
            await PrunePrefixesAsync(container, current.Folder, "", 0, lastFolderDate, cutoff, token);
        }
        finally { gate.Release(); }
    }

    private static bool IsBackup(string name, string folder) =>
        name.StartsWith(folder, StringComparison.Ordinal) && BackupName.IsMatch(name[folder.Length..]);

    private async Task PrunePrefixesAsync(BlobContainerClient container, string folder, string datePrefix, int depth,
        DateOnly lastFolderDate, DateTimeOffset cutoff, CancellationToken token)
    {
        if (depth == 3)
        {
            await foreach (var item in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, folder + datePrefix + "devices-", token))
            {
                if (!IsBackup(item.Name, folder) ||
                    !item.Name.StartsWith(folder + datePrefix, StringComparison.Ordinal) ||
                    item.Properties is not { LastModified: { } modified, ETag: { } tag } || modified >= cutoff)
                    continue;

                try
                {
                    await container.GetBlobClient(item.Name).DeleteIfExistsAsync(
                        conditions: new BlobRequestConditions { IfMatch = tag }, cancellationToken: token);
                }
                catch (RequestFailedException ex) when (ex.Status == 412)
                {
                    logger.LogWarning("Skipped backup {BackupName} because its delete precondition failed.", item.Name);
                }
            }
            return;
        }

        var dateText = lastFolderDate.ToString("yyyy'/'MM'/'dd'/'", CultureInfo.InvariantCulture);
        var length = depth switch { 0 => 5, 1 => 8, _ => 11 };
        await foreach (var item in container.GetBlobsByHierarchyAsync(BlobTraits.None, BlobStates.None,
            delimiter: "/", prefix: folder + datePrefix, cancellationToken: token))
        {
            if (!item.IsPrefix || !item.Prefix.StartsWith(folder + datePrefix, StringComparison.Ordinal))
                continue;
            var relative = item.Prefix[folder.Length..];
            if (relative.Length != length || string.CompareOrdinal(relative, dateText[..length]) > 0)
                continue;
            var firstDay = depth switch
            {
                0 => relative + "01/01",
                1 => relative + "01",
                _ => relative[..^1]
            };
            if (DateOnly.TryParseExact(firstDay, "yyyy'/'MM'/'dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _))
                await PrunePrefixesAsync(container, folder, relative, depth + 1, lastFolderDate, cutoff, token);
        }
    }

    internal async Task RestoreAsync(DatabaseBackup backup, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (backup.Settings != settings)
                throw new InvalidDataException("Backup settings changed. Refresh the list before restoring.");
            if (backup.Size is <= 0 or > MaxBytes)
                throw new InvalidDataException("Invalid backup size. The limit is 64 MiB.");
            var blob = Container(backup.Settings).GetBlobClient(backup.Name);
            var download = await blob.DownloadContentAsync(new BlobDownloadOptions
            {
                Conditions = new BlobRequestConditions { IfMatch = backup.Tag }
            }, token);
            var bytes = protector.CreateProtector(backup.Name).Unprotect(download.Value.Content.ToArray());
            var path = Path.Combine(root, Path.GetRandomFileName());
            try
            {
                await File.WriteAllBytesAsync(path, bytes, token);
                store.Restore(path);
            }
            finally { File.Delete(path); }
        }
        finally { gate.Release(); }
    }

    internal async Task BackupAsync(DateTimeOffset local, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var current = settings ?? throw new InvalidDataException("Set up a backup container first.");
            var name = current.Folder + local.ToString("yyyy'/'MM'/'dd'/devices-'HHmmss", CultureInfo.InvariantCulture)
                + $"-{Guid.NewGuid():N}.db.protected";
            var path = Path.Combine(root, Path.GetRandomFileName());
            byte[] bytes;
            try
            {
                store.Snapshot(path);
                if (new FileInfo(path).Length >= MaxBytes)
                    throw new InvalidDataException("Database exceeds the 64 MiB protected backup limit.");
                bytes = protector.CreateProtector(name).Protect(await File.ReadAllBytesAsync(path, token));
            }
            finally { File.Delete(path); }
            if (bytes.Length > MaxBytes)
                throw new InvalidDataException("Protected backup exceeds 64 MiB.");
            await Container(current).GetBlobClient(name).UploadAsync(new BinaryData(bytes), overwrite: false, cancellationToken: token);
            status = $"Last backup: {local:g} ({name})";
        }
        finally { gate.Release(); }
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        (DateOnly Date, TimeOnly Time)? lastDaily = null;
        DateTimeOffset nextPrune = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = DateTimeOffset.UtcNow;
            var next = DateTimeOffset.FromUnixTimeSeconds((now.ToUnixTimeSeconds() / 60 + 1) * 60);
            // Task.Delay truncates fractional milliseconds. Never wake before the boundary.
            await Task.Delay((int)Math.Ceiling((next - now).TotalMilliseconds), stoppingToken);
            var local = DateTimeOffset.Now;
            if (local < next) continue;
            if (settings != null && local >= nextPrune)
            {
                nextPrune = local.AddHours(1);
                try { await PruneAsync(local, stoppingToken); }
                catch (Exception ex) when (IsExpected(ex) && !stoppingToken.IsCancellationRequested)
                {
                    logger.LogError("Backup cleanup failed. {Message} ({Reason})", Message(ex), ex.GetType().Name);
                }
            }
            var today = DateOnly.FromDateTime(local.DateTime);
            if (settings is not { } current || !current.Due(local)) continue;
            if (current.DailyAt is { } time)
            {
                if (lastDaily == (today, time)) continue;
                lastDaily = (today, time);
            }
            try { await BackupAsync(local, stoppingToken); }
            catch (Exception ex) when (IsExpected(ex) && !stoppingToken.IsCancellationRequested)
            {
                status = $"Backup failed at {local:g}. {Message(ex)}";
                logger.LogError("{Status} ({Reason})", status, ex.GetType().Name);
            }
        }
    }

    internal static bool IsExpected(Exception ex) => ex is IOException or InvalidDataException or
        UnauthorizedAccessException or CryptographicException or SqliteException or InvalidOperationException or
        RequestFailedException or HttpRequestException or OperationCanceledException or ArgumentException or TimeoutException;

    internal static string Message(Exception ex) => ex switch
    {
        InvalidDataException invalid => invalid.Message,
        CryptographicException => "Cannot verify this backup or credential. Check the original HomeApp keys.",
        RequestFailedException request => $"Azure Blob request failed (HTTP {request.Status}). Check SAS permissions and expiry, then refresh.",
        SqliteException or InvalidOperationException => "Check database integrity, migration compatibility and active writes.",
        _ => "Check network access, container settings and local storage."
    };
}

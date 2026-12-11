using System.Diagnostics;
using Microsoft.Win32;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using System.Runtime.Versioning;
using TFMChatLogger.Core;

namespace TFMChatLogger.Infrastructure;

public sealed class ProcessMonitor : IProcessMonitor
{
    private readonly ILogger<ProcessMonitor> _logger; private CancellationTokenSource? _cts; private Task? _loop;
    public bool IsGameRunning { get; private set; } public event EventHandler<bool>? GameRunningChanged;
    public bool IsMonitoring => _cts is not null && _loop is { IsCompleted: false };
    public ProcessMonitor(ILogger<ProcessMonitor>? logger = null) => _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ProcessMonitor>.Instance;
    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_cts is not null) return _loop ?? Task.CompletedTask;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cts = cts;
        return _loop = RunAsync(cts);
    }
    private async Task RunAsync(CancellationTokenSource cts)
    {
        try
        {
            while (!cts.IsCancellationRequested)
            {
                Poll();
                try { await Task.Delay(1000, cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            }
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) { _cts = null; _loop = null; }
            cts.Dispose();
        }
    }
    private void Poll()
    {
        bool running;
        try
        {
            var processes = Process.GetProcessesByName("Transformice");
            running = processes.Length > 0;
            foreach (var process in processes) process.Dispose();
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Unable to inspect Transformice process."); return; }
        if (running == IsGameRunning) return;
        IsGameRunning = running;
        GameRunningChanged?.Invoke(this, running);
    }
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        var loop = _loop;
        _cts?.Cancel();
        if (loop is not null) await loop.WaitAsync(cancellationToken).ConfigureAwait(false);
    }
}
public sealed class GameSessionService : IGameSessionService
{
    private readonly IGameSessionStore _store; private long _nextId; public GameSession? CurrentSession { get; private set; }
    public GameSessionService(IGameSessionStore store) => _store = store;
    public GameSession StartSession(DateTimeOffset? startedAt = null) { if (CurrentSession is not null) return CurrentSession; var s = new GameSession(Interlocked.Increment(ref _nextId), startedAt ?? DateTimeOffset.UtcNow, null); var id = _store.Add(s); return CurrentSession = s with { Id = id }; }
    public GameSession? EndSession(DateTimeOffset? endedAt = null) { if (CurrentSession is null) return null; var ended = CurrentSession with { EndedAt = endedAt ?? DateTimeOffset.UtcNow }; _store.End(ended.Id, ended.EndedAt!.Value); CurrentSession = null; return ended; }
}
public sealed class SqliteDatabase : IDisposable
{
    private readonly SqliteConnection _connection;
    public string Path { get; }
    internal object SyncRoot { get; } = new();
    public static string DefaultDatabasePath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TFMChatLogger", "tfm-chat-logger.db");
    public SqliteDatabase(string? path = null) { Path = path ?? DefaultDatabasePath; Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!); _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path, Pooling = false }.ToString()); _connection.Open(); EnsureSchema(); JournalSchema.Migrate(_connection); RecoverInterruptedSessions(); }
    private void RecoverInterruptedSessions() { using var command = _connection.CreateCommand(); command.CommandText = "UPDATE GameSessions SET EndedAt=$ended WHERE EndedAt IS NULL"; command.Parameters.AddWithValue("$ended", DateTimeOffset.UtcNow.ToString("O")); command.ExecuteNonQuery(); }
    private void EnsureSchema() { using var c = _connection.CreateCommand(); c.CommandText = "PRAGMA foreign_keys=ON; PRAGMA secure_delete=ON; CREATE TABLE IF NOT EXISTS GameSessions(Id INTEGER PRIMARY KEY,StartedAt TEXT NOT NULL,EndedAt TEXT NULL); CREATE TABLE IF NOT EXISTS ChatMessages(Id INTEGER PRIMARY KEY AUTOINCREMENT,SessionId INTEGER NOT NULL,Username TEXT NOT NULL,Message TEXT NOT NULL,Timestamp TEXT NOT NULL,Channel INTEGER NOT NULL,Direction INTEGER NOT NULL,FOREIGN KEY(SessionId) REFERENCES GameSessions(Id)); CREATE TABLE IF NOT EXISTS ApplicationSettings(Key TEXT PRIMARY KEY,Value TEXT NOT NULL);"; c.ExecuteNonQuery(); }
    public SqliteConnection Connection => _connection; public void Dispose() => _connection.Dispose();
}
public sealed class SqliteSettingsStore : ISettingsStore
{
    private readonly SqliteDatabase _db; public SqliteSettingsStore(SqliteDatabase db) => _db = db;
    public AppSettings Load()
    {
        lock (_db.SyncRoot)
        {
            var values = Read();
            bool Get(string key) => values.TryGetValue(key, out var value) && bool.TryParse(value, out var result) && result;
            bool DefaultTrue(string key) => !values.ContainsKey(key) || Get(key);
            DateTimeOffset? ConsentTime(string key) =>
                values.TryGetValue(key, out var value) && DateTimeOffset.TryParseExact(value, "O",
                    System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var timestamp)
                    ? timestamp : null;
            var days = values.TryGetValue("retention-days", out var text) && int.TryParse(text, out var count) && count >= 0 ? count : 0;
            ChatRegion? region = null;
            if (values.TryGetValue("region", out var json))
            {
                try { region = System.Text.Json.JsonSerializer.Deserialize<ChatRegion>(json); }
                catch (System.Text.Json.JsonException) { }
            }
            var privateConsent = ConsentTime("private-consent-v1");
            return new(Get("consent"), Get("startup"), Get("open-launch"), Get("paused"),
                region, Get("recording-enabled"), DefaultTrue("record-room"), Get("record-private") && privateConsent.HasValue,
                DefaultTrue("record-tribe"), days, Get("journal-consent"), Get("region-confirmed"), Get("light-theme"),
                ConsentTime("capture-consent-v1"), ConsentTime("journal-consent-v1"), privateConsent,
                Get("capture-consent-withdrawn"), Get("record-in-background"), DefaultTrue("show-patreon-link"));
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_db.SyncRoot)
        {
            using var transaction = _db.Connection.BeginTransaction();
            var values = new (string Key, string Value)[]
            {
                ("consent", settings.HasAcceptedConsent.ToString()),
                ("startup", settings.StartWithWindows.ToString()),
                ("open-launch", settings.OpenOnGameLaunch.ToString()),
                ("paused", settings.IsPaused.ToString()),
                ("region", System.Text.Json.JsonSerializer.Serialize(settings.Region)),
                ("recording-enabled", settings.RecordingEnabled.ToString()),
                ("record-in-background", settings.RecordInBackground.ToString()),
                ("record-room", settings.RecordRoom.ToString()),
                ("record-private", (settings.RecordPrivate && settings.PrivateConsentAt.HasValue).ToString()),
                ("record-tribe", settings.RecordTribe.ToString()),
                ("retention-days", settings.RetentionDays.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ("journal-consent", settings.JournalConsent.ToString()),
                ("region-confirmed", settings.RecordingRegionConfirmed.ToString()),
                ("light-theme", settings.UseLightTheme.ToString()),
                ("show-patreon-link", settings.ShowPatreonLink.ToString()),
                ("capture-consent-withdrawn", settings.CaptureConsentWithdrawn.ToString()),
                ("capture-consent-v1", settings.HasAcceptedConsent ? settings.CaptureConsentAt?.ToString("O") ?? "" : ""),
                ("journal-consent-v1", settings.JournalConsent ? settings.JournalConsentAt?.ToString("O") ?? "" : ""),
                ("private-consent-v1", settings.RecordPrivate ? settings.PrivateConsentAt?.ToString("O") ?? "" : "")
            };
            using var command = _db.Connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO ApplicationSettings(Key,Value) VALUES($key,$value) ON CONFLICT(Key) DO UPDATE SET Value=$value";
            var key = command.Parameters.Add("$key", SqliteType.Text);
            var value = command.Parameters.Add("$value", SqliteType.Text);
            foreach (var entry in values)
            {
                key.Value = entry.Key;
                value.Value = entry.Value;
                command.ExecuteNonQuery();
            }
            transaction.Commit();
        }
    }
    private Dictionary<string,string> Read() { using var c=_db.Connection.CreateCommand(); c.CommandText="SELECT Key,Value FROM ApplicationSettings"; using var r=c.ExecuteReader(); var d=new Dictionary<string,string>(); while(r.Read()) d[r.GetString(0)]=r.GetString(1); return d; }
}
public sealed class SqliteGameSessionStore : IGameSessionStore
{
    private readonly SqliteDatabase _db; public SqliteGameSessionStore(SqliteDatabase db)=>_db=db;
    public long Add(GameSession s) { lock(_db.SyncRoot) { using var c=_db.Connection.CreateCommand(); c.CommandText="INSERT INTO GameSessions(StartedAt) VALUES($start); SELECT last_insert_rowid();"; c.Parameters.AddWithValue("$start",s.StartedAt.ToString("O")); return (long)c.ExecuteScalar()!; } }
    public void End(long id,DateTimeOffset endedAt) { lock(_db.SyncRoot) { using var c=_db.Connection.CreateCommand(); c.CommandText="UPDATE GameSessions SET EndedAt=$end WHERE Id=$id"; c.Parameters.AddWithValue("$id",id); c.Parameters.AddWithValue("$end",endedAt.ToString("O")); c.ExecuteNonQuery(); } }
    public IReadOnlyList<GameSession> GetAll() { lock(_db.SyncRoot) { using var c=_db.Connection.CreateCommand(); c.CommandText="SELECT Id,StartedAt,EndedAt FROM GameSessions ORDER BY StartedAt"; using var r=c.ExecuteReader(); var l=new List<GameSession>(); while(r.Read()) l.Add(new(r.GetInt64(0),DateTimeOffset.Parse(r.GetString(1)),r.IsDBNull(2)?null:DateTimeOffset.Parse(r.GetString(2)))); return l; } }
}
public sealed class SqliteChatMessageStore : IChatMessageStore
{
    private readonly SqliteDatabase _db; public SqliteChatMessageStore(SqliteDatabase db)=>_db=db;
    public long Add(ChatMessage m) { lock(_db.SyncRoot) { using var c=_db.Connection.CreateCommand(); c.CommandText="INSERT INTO ChatMessages(SessionId,Username,Message,Timestamp,Channel,Direction) VALUES($s,$u,$m,$t,$c,$d); SELECT last_insert_rowid();"; c.Parameters.AddWithValue("$s",m.SessionId); c.Parameters.AddWithValue("$u",m.Username); c.Parameters.AddWithValue("$m",m.Message); c.Parameters.AddWithValue("$t",m.Timestamp.ToString("O")); c.Parameters.AddWithValue("$c",(int)m.Channel); c.Parameters.AddWithValue("$d",(int)m.Direction); return (long)c.ExecuteScalar()!; } }
    public IReadOnlyList<ChatMessage> GetForSession(long id) { lock(_db.SyncRoot) { using var c=_db.Connection.CreateCommand(); c.CommandText="SELECT Id,SessionId,Username,Message,Timestamp,Channel,Direction FROM ChatMessages WHERE SessionId=$s ORDER BY Timestamp"; c.Parameters.AddWithValue("$s",id); using var r=c.ExecuteReader(); var l=new List<ChatMessage>(); while(r.Read()) l.Add(new(r.GetInt64(0),r.GetInt64(1),r.GetString(2),r.GetString(3),DateTimeOffset.Parse(r.GetString(4)),(ChatChannel)r.GetInt32(5),(ChatDirection)r.GetInt32(6))); return l; } }
}
[SupportedOSPlatform("windows")]
public sealed class WindowsStartupManager : IStartupManager
{
    private const string KeyPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Run";
    private readonly string _valueName;
    private readonly string _executablePath;
    public WindowsStartupManager(string valueName = "TFMChatLogger", string? executablePath = null)
    {
        _valueName = valueName;
        _executablePath = executablePath ?? Environment.ProcessPath ?? throw new InvalidOperationException("Application path is unavailable.");
    }
    public void SetEnabled(bool enabled)
    {
        if (enabled && IsDevelopmentBuildPath(_executablePath))
            throw new InvalidOperationException("Launch with Windows requires the published executable. Open the installed release and enable this setting there.");
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        if (enabled) key?.SetValue(_valueName, "\"" + _executablePath + "\" --tray");
        else key?.DeleteValue(_valueName, false);
    }
    public static bool IsDevelopmentBuildPath(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(path, @"(?:^|[\\/])bin[\\/](?:Debug|Release)(?:[\\/]|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}

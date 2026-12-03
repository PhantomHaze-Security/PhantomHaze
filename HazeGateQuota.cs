using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PhantomHaze;

internal readonly record struct LoadWindow(int Used, int Limit, DateTimeOffset NextExpiry)
{
    public bool Full => Used >= Limit;
    public DateTimeOffset BlockedUntil => Full ? NextExpiry : DateTimeOffset.MinValue;

    public LoadWindow Combine(LoadWindow other, DateTimeOffset now)
    {
        if (other.NextExpiry <= now || other.Used < Used) return this;
        return other.Used > Used || other.NextExpiry > NextExpiry ? other : this;
    }
}

internal sealed record HazeGateUsage(LoadWindow Short, LoadWindow Long)
{
    public DateTimeOffset BlockedUntil => Short.BlockedUntil > Long.BlockedUntil ? Short.BlockedUntil : Long.BlockedUntil;
    public static string Countdown(DateTimeOffset expiry)
    {
        var left = TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling((expiry - DateTimeOffset.UtcNow).TotalSeconds)));
        return left.ToString(left.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss");
    }
}

// Shared by tabs, profiles, restarts and simultaneous PhantomHaze windows on the Windows account.
// Only timestamps are persisted. Resource downloads and redirect hops never reserve a second local load.
internal sealed class HazeGateQuota
{
    internal const int ShortLimit = 10, LongLimit = 80;
    internal static readonly TimeSpan ShortPeriod = TimeSpan.FromMinutes(3), LongPeriod = TimeSpan.FromHours(3);
    private readonly string _path;
    private readonly string _mutexName;
    private HazeGateUsage? _gateway;
    public event Action<HazeGateUsage>? UsageChanged;

    public HazeGateQuota(string root)
    {
        _path = Path.Combine(root, "hazegate-usage.json");
        _mutexName = @"Local\PhantomHaze-quota-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_path.ToUpperInvariant())));
    }

    internal static HazeGateUsage Measure(IReadOnlyList<long> sorted, DateTimeOffset now)
    {
        LoadWindow Window(TimeSpan period, int limit)
        {
            long cutoff = (now - period).UtcTicks;
            int first = 0;
            while (first < sorted.Count && sorted[first] <= cutoff) first++;
            int used = sorted.Count - first;
            var next = used == 0 ? DateTimeOffset.MinValue : new DateTimeOffset(sorted[first], TimeSpan.Zero) + period;
            return new LoadWindow(used, limit, next);
        }
        return new(Window(ShortPeriod, ShortLimit), Window(LongPeriod, LongLimit));
    }

    // All callers run on their window's UI thread. The named mutex covers only local file operations.
    private HazeGateUsage Access(bool reserve, long refund, out long reservation)
    {
        reservation = 0;
        using var gate = new Mutex(false, _mutexName);
        try
        {
            try { if (!gate.WaitOne(TimeSpan.FromSeconds(2))) throw new IOException("HazeGate usage is busy. Try again."); }
            catch (AbandonedMutexException) { /* Atomic replacement leaves a complete snapshot. */ }
            try
            {
                var now = DateTimeOffset.UtcNow;
                var times = File.Exists(_path) ? JsonSerializer.Deserialize<List<long>>(File.ReadAllText(_path))
                    ?? throw new IOException("Missing page-load timestamps.") : [];
                times.Sort();
                int removed = times.RemoveAll(t => t <= (now - LongPeriod).UtcTicks || (refund != 0 && t == refund));
                HazeGateUsage Effective()
                {
                    var local = Measure(times, now);
                    return _gateway is null ? local : new(local.Short.Combine(_gateway.Short, now), local.Long.Combine(_gateway.Long, now));
                }

                var usage = Effective();
                if (reserve && usage.BlockedUntil <= now)
                {
                    reservation = times.Count == 0 ? now.UtcTicks : Math.Max(now.UtcTicks, times[^1] + 1);
                    times.Add(reservation);
                    usage = Effective();
                }
                if (reservation != 0 || removed != 0)
                {
                    if (times.Count == 0) File.Delete(_path);
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                        string tmp = _path + ".tmp";
                        try
                        {
                            File.WriteAllText(tmp, JsonSerializer.Serialize(times));
                            File.Move(tmp, _path, overwrite: true);
                        }
                        finally { File.Delete(tmp); }
                    }
                }
                return usage;
            }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentOutOfRangeException)
        {
            throw new IOException($"HazeGate could not check the page-load limits: {ex.Message}", ex);
        }
    }

    public HazeGateUsage Read() => Access(false, 0, out _);

    public long Reserve(PageRequest request)
    {
        var usage = Access(true, 0, out long reservation);
        UsageChanged?.Invoke(usage);
        if (reservation == 0) throw new HazeGateWaitException(usage, request);
        return reservation;
    }

    public void ObserveGateway(HazeGateUsage usage, long refund = 0)
    {
        _gateway = usage;
        UsageChanged?.Invoke(Access(false, refund, out _));
    }
}

internal sealed class HazeGateWaitException(HazeGateUsage usage, PageRequest request) : Exception("HazeGate page-load limit reached.")
{
    public HazeGateUsage Usage { get; } = usage;
    public PageRequest Request { get; } = request;
}

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

/// <summary>
/// Pembatas pencarian kode 6 angka di halaman publik. Kode hanya punya 1 juta kombinasi, jadi tanpa batas
/// orang bisa mencoba semua kode dengan skrip dan melihat foto semua tamu.
/// Yang dihitung hanya percobaan GAGAL (kode tidak valid / tidak ditemukan), jadi tamu yang mengetik
/// kodenya dengan benar tidak terganggu.
/// </summary>
sealed class SearchLimiter
{
    private const int MaxFailuresPerClient = 10;
    private const int MaxFailuresTotal = 300;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, Queue<DateTime>> _perClient = new();
    private readonly Queue<DateTime> _total = new();
    private readonly Lock _lock = new();

    public bool IsBlocked(HttpContext ctx)
    {
        lock (_lock)
        {
            var cutoff = DateTime.UtcNow - Window;
            Trim(_total, cutoff);
            if (_total.Count >= MaxFailuresTotal) return true;
            if (!_perClient.TryGetValue(ClientKey(ctx), out var failures)) return false;
            Trim(failures, cutoff);
            return failures.Count >= MaxFailuresPerClient;
        }
    }

    public void RecordFailure(HttpContext ctx)
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            _total.Enqueue(now);
            _perClient.GetOrAdd(ClientKey(ctx), _ => new Queue<DateTime>()).Enqueue(now);

            // Bersihkan klien yang sudah lama tidak mencoba, supaya memori tidak terus bertambah.
            var cutoff = now - Window;
            foreach (var (key, queue) in _perClient)
            {
                Trim(queue, cutoff);
                if (queue.Count == 0) _perClient.TryRemove(key, out _);
            }
        }
    }

    private static void Trim(Queue<DateTime> queue, DateTime cutoff)
    {
        while (queue.Count > 0 && queue.Peek() < cutoff) queue.Dequeue();
    }

    /// <summary>
    /// Alamat IP pengunjung. Di VPS koneksi datang dari Caddy (jaringan Docker), di laptop dari agen tunnel
    /// (localhost); keduanya mengirim IP asli di X-Forwarded-For. Header itu hanya dipercaya jika koneksi
    /// berasal dari alamat lokal/privat (proxy kita sendiri), dan yang dipakai entri terakhir (ditambahkan
    /// oleh proxy terdekat, bukan oleh pengunjung).
    /// </summary>
    private static string ClientKey(HttpContext ctx)
    {
        var remote = ctx.Connection.RemoteIpAddress;
        if (remote is not null && IsLocalOrPrivate(remote))
        {
            var forwarded = ctx.Request.Headers["X-Forwarded-For"].ToString();
            var last = forwarded.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
            if (last is not null && IPAddress.TryParse(last, out var client)) return client.ToString();
        }
        return remote?.ToString() ?? "unknown";
    }

    private static bool IsLocalOrPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6UniqueLocal || address.IsIPv6LinkLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168);
    }
}
